// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using AdvancedRagdoll.Recording;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace CombatSimulator.Animation.Hosting;

// The FFXIV side of the ragdoll's host interfaces (docs/RAGDOLL_LIBRARY_ARCHITECTURE.md §3.2). Each member
// is the game access the controller used to make itself, moved here unchanged: same reads, same writes,
// same order within a call.

/// <summary>Builds the host of a controller from the plugin's services.</summary>
internal static class FfxivRagdollHost
{
    /// <param name="colliderCandidates">Adds the characters the ragdoll builds per-bone collision for (null: none, and
    /// the options that need them stay off). The combat simulator passes its combat targets.</param>
    public static RagdollHostServices Create(BoneTransformService boneService, IHostSettingsSource settings, IPluginLog log,
        Action<List<ColliderCandidate>>? colliderCandidates, Safety.MovementBlockHook? movementBlockHook,
        Func<IReadOnlyList<nint>>? extraCollisionProvider)
    {
        var actors = new FfxivRagdollActor(movementBlockHook);
        var ragdollLog = new DalamudRagdollLog(log);
        // One scheduler for the controller and its mesh source (the background fits and the hair load).
        var scheduler = TaskRagdollScheduler.Instance;
        return new RagdollHostServices
        {
            Skeletons = new FfxivSkeletonSource(boneService),
            World = FfxivWorldQuery.Instance,
            Actors = actors,
            Colliders = new FfxivColliderActors(colliderCandidates, movementBlockHook, extraCollisionProvider),
            Settings = settings,
            Log = ragdollLog,
            Scheduler = scheduler,
            Meshes = new FfxivMeshSource(boneService, actors, ragdollLog, scheduler),
            PoseBoard = PoseBoard,
            Build = ThisBuild,
        };
    }

    /// <summary>The one board every controller of the plugin publishes its written pose on and reads other ragdolled
    /// characters from (mesh collider pieces, docs/MESH_COLLIDERS.md §3.3). Render thread only.</summary>
    internal static readonly RagdollPoseBoard PoseBoard = new();

    /// <summary>This plugin build, for the library (compiled once): written into recordings (with the plugin's version);
    /// the build with the optional module also resets and restores the follow position per activation (the conditional
    /// code the controller had).</summary>
    internal static readonly RagdollBuildInfo ThisBuild = new(
#if DEV_EXPERIMENTAL
        RestoresFollowPosition: true,
#else
        RestoresFollowPosition: false,
#endif
#if PUBLIC_BUILD
        PublicBuild: true,
#else
        PublicBuild: false,
#endif
        HostVersion: typeof(FfxivRagdollHost).Assembly.GetName().Version?.ToString());
}

internal sealed class FfxivSkeletonSource : IHostSkeletonSource
{
    private readonly BoneTransformService boneService;

    // One reusable wrapper per character and thread: the controller asks for skeletons many times a frame
    // (its own and those of every collider), from the render hook and from framework-tick calls.
    [ThreadStatic] private static Dictionary<nint, FfxivSkeletonPose>? wrappers;

    public FfxivSkeletonSource(BoneTransformService boneService) => this.boneService = boneService;

    public BoneTransformService BoneService => boneService;

    public IHostSkeleton? TryGetSkeleton(nint actor, PosePurpose site = PosePurpose.Other)
    {
        var access = boneService.TryGetSkeleton(actor);
        if (access == null) return null;
        var map = wrappers ??= new Dictionary<nint, FfxivSkeletonPose>();
        if (map.TryGetValue(actor, out var wrapper))
        {
            wrapper.Access = access.Value;
            return wrapper;
        }
        if (map.Count > 512) map.Clear();
        return map[actor] = new FfxivSkeletonPose(actor, access.Value);
    }

    public Vector3? GetBoneWorldPosition(nint actor, string boneName) => boneService.GetBoneWorldPos(actor, boneName);
}

internal sealed class FfxivWorldQuery : IHostWorldQuery
{
    public static readonly FfxivWorldQuery Instance = new();

    public bool Raycast(RaycastSite site, Vector3 origin, Vector3 direction, float maxDistance, out RayHit hit)
    {
        var result = GroundQuery.Raycast(origin, direction, out var raw, maxDistance);
        hit = new RayHit
        {
            Point = raw.Point,
            Normal = raw.Normal,
            Distance = raw.Distance,
            Material = raw.Material,
            V1 = raw.V1,
            V2 = raw.V2,
            V3 = raw.V3,
        };
        return result;
    }

    public bool TryCollectGroundTriangles(Vector3 min, Vector3 max, List<Vector3> triangles, int maxTriangles)
        => WorldCollisionMesh.TryCollectGround(min, max, triangles, maxTriangles);

    public bool TryFindWaterSurface(Vector3 position, float searchAbove, float searchBelow, out float surfaceY)
        => WorldCollisionMesh.TryFindWaterSurface(position, searchAbove, searchBelow, out surfaceY);
}

internal sealed unsafe class FfxivRagdollActor : IHostActors
{
    private readonly Safety.MovementBlockHook? movementBlockHook;

    public FfxivRagdollActor(Safety.MovementBlockHook? movementBlockHook) => this.movementBlockHook = movementBlockHook;

    /// <summary>False at logout / game close and during an area change (<see cref="Core.AreaChange"/>): the library
    /// then skips its writes into the character (animation speed restore, follow position, soft-tissue scales).</summary>
    public bool GameRunning
    {
        get
        {
            if (Core.Services.ObjectTable.LocalPlayer == null) return false;
            if (!Core.AreaChange.InProgress) return true;
            Core.AreaChange.NoteSkipped("character writes skipped");
            return false;
        }
    }

    public nint LocalPlayer => Core.Services.ObjectTable.LocalPlayer?.Address ?? 0;

    /// <summary>Matches against the object table rather than dereferencing the address — once the actor is
    /// freed, its memory often still reads back the stale EntityId.</summary>
    public bool IsAlive(nint actor, uint entityId)
    {
        var live = LiveObject(actor);
        return live != null && (entityId == 0 || live->EntityId == entityId);
    }

    /// <summary>
    /// The actor when its address is a live object-table entry, else null. The table is the game's own
    /// (<c>GameObjectManager.Objects.IndexSorted</c>, what Dalamud's object table reads): first the slot the actor's
    /// own ObjectIndex names (a live object sits at its index: one read, no scan), then the whole table (819
    /// pointer compares, about a microsecond) only when that slot holds something else — an actor that is gone, or
    /// one whose index field no longer matches. Reading ObjectIndex of a freed actor is a plain read of the same
    /// memory EntityId used to be read from; the verdict never rests on it.
    /// </summary>
    internal static GameObject* LiveObject(nint actor)
    {
        if (actor == nint.Zero) return null;
        var manager = GameObjectManager.Instance();
        if (manager == null) return null;
        var table = manager->Objects.IndexSorted;
        var index = ((GameObject*)actor)->ObjectIndex;
        if (index < table.Length && (nint)table[index].Value == actor) return (GameObject*)actor;
        for (var i = 0; i < table.Length; i++)
            if ((nint)table[i].Value == actor)
                return (GameObject*)actor;
        return null;
    }

    public Vector3 GetPosition(nint actor, ActorSite site)
    {
        var go = (GameObject*)actor;
        return new Vector3(go->Position.X, go->Position.Y, go->Position.Z);
    }

    public float GetFacing(nint actor, ActorSite site) => ((GameObject*)actor)->Rotation;
    /// <summary>The actor's EntityId, or 0 when the address is not a live object-table entry: the ragdoll's per-step
    /// guard compares this with the id taken at activation, and a freed actor's memory often still reads back the
    /// stale id, which let the step go on to write the animation speed into freed memory (RagdollSystem 5c3d9dc).</summary>
    public uint GetEntityId(nint actor)
    {
        var live = LiveObject(actor);
        return live == null ? 0 : live->EntityId;
    }

    /// <summary>The Dalamud game object id (only asked of the local player, as before).</summary>
    public ulong GetGameObjectId(nint actor)
        => Core.Services.ObjectTable.LocalPlayer is { } player && player.Address == actor ? player.GameObjectId : 0;
    public int GetObjectIndex(nint actor) => ((GameObject*)actor)->ObjectIndex;

    /// <summary>The scale the character is rendered with (<see cref="FfxivRenderScale"/>): what the library converts
    /// between world and model space with, builds the bodies with and writes the pose back with.</summary>
    public bool TryGetDrawScale(nint actor, out Vector3 scale) => FfxivRenderScale.TryGet((GameObject*)actor, out scale);

    public void ReadAppearance(nint actor, Span<byte> customize, out int modelCharaId)
    {
        var character = (Character*)actor;
        new ReadOnlySpan<byte>(&character->DrawData.CustomizeData, 0x1A).CopyTo(customize);
        modelCharaId = character->ModelContainer.ModelCharaId;
    }

    public void ReadModelType(nint actor, IHostSkeleton? skeleton, out int modelType, out int raceSexId)
    {
        modelType = -1;
        raceSexId = -1;
        if (skeleton is not FfxivSkeletonPose game) return;
        var cb = game.Access.CharBase;
        if (cb != null && cb->Models != null && game.Access.HavokSkeleton != null)
        {
            var type = cb->GetModelType();
            modelType = (int)type;
            if (type == CharacterBase.ModelType.Human) raceSexId = ((Human*)cb)->RaceSexId;
        }
    }

    public float GetAnimationSpeed(nint actor) => ((Character*)actor)->Timeline.OverallSpeed;
    public void SetAnimationSpeed(nint actor, float speed) => ((Character*)actor)->Timeline.OverallSpeed = speed;

    public void SetDrawPosition(nint actor, Vector3 position)
    {
        var drawObject = ((GameObject*)actor)->DrawObject;
        if (drawObject == null) return;
        ((FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object*)drawObject)->Position = position;
        drawObject->NotifyTransformChanged();
    }

    public bool SetApproachPosition(nint actor, Vector3 position)
    {
        if (movementBlockHook == null) return false;
        movementBlockHook.SetApproachPosition((GameObject*)actor, position.X, position.Y, position.Z);
        return true;
    }
}

internal sealed unsafe class FfxivColliderActors : IHostColliders
{
    private readonly Action<List<ColliderCandidate>>? colliderCandidates;
    private readonly Safety.MovementBlockHook? movementBlockHook;
    private readonly Func<IReadOnlyList<nint>>? extraCollisionProvider;

    public FfxivColliderActors(Action<List<ColliderCandidate>>? colliderCandidates, Safety.MovementBlockHook? movementBlockHook,
        Func<IReadOnlyList<nint>>? extraCollisionProvider)
    {
        this.colliderCandidates = colliderCandidates;
        this.movementBlockHook = movementBlockHook;
        this.extraCollisionProvider = extraCollisionProvider;
    }

    public bool HasSelector => colliderCandidates != null;
    public bool HasExtraColliders => extraCollisionProvider != null;
    public bool HasMovementBlock => movementBlockHook != null;

    public void GetSelectedNpcs(List<ColliderCandidate> destination)
    {
        destination.Clear();
        colliderCandidates?.Invoke(destination);
    }

    public IReadOnlyList<nint> GetExtraColliders() => extraCollisionProvider?.Invoke() ?? Array.Empty<nint>();

    public bool TryGetWeaponTransform(nint actor, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = default;
        var gameObj = (GameObject*)actor;
        if (gameObj->DrawObject == null) return false;
        var character = (Character*)actor;
        var weaponDraw = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).DrawObject;
        if (weaponDraw == null) return false;
        var sk = ((CharacterBase*)weaponDraw)->Skeleton;
        if (sk == null) return false;
        position = new Vector3(sk->Transform.Position.X, sk->Transform.Position.Y, sk->Transform.Position.Z);
        rotation = new Quaternion(sk->Transform.Rotation.X, sk->Transform.Rotation.Y, sk->Transform.Rotation.Z, sk->Transform.Rotation.W);
        return true;
    }
}

internal sealed class DalamudRagdollLog : IRagdollLog
{
    private readonly IPluginLog log;
    public DalamudRagdollLog(IPluginLog log) => this.log = log;
    public void Info(string message) => log.Info(message);
    public void Warning(string message) => log.Warning(message);
    public void Warning(Exception exception, string message) => log.Warning(exception, message);
    public void Error(string message) => log.Error(message);
    public void Error(Exception exception, string message) => log.Error(exception, message);
}
