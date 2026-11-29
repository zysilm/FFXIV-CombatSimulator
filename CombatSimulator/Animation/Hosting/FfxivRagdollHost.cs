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
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using HkaPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;

namespace CombatSimulator.Animation.Hosting;

// The FFXIV side of the ragdoll's host interfaces (docs/RAGDOLL_LIBRARY_ARCHITECTURE.md §3.2). Each member
// is the game access the controller used to make itself, moved here unchanged: same reads, same writes,
// same order within a call.

/// <summary>Builds the host of a controller from the plugin's services.</summary>
internal static class FfxivRagdollHost
{
    /// <param name="colliderCandidates">Adds the characters the ragdoll builds per-bone collision for (null: none, and
    /// the options that need them stay off). The combat simulator passes its combat targets.</param>
    public static RagdollHostServices Create(BoneTransformService boneService, Configuration config, IPluginLog log,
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
            Settings = new ConfigRagdollSettings(config),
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

/// <summary>A character's skeleton read straight from the game's memory, valid for the current frame.</summary>
internal sealed unsafe class FfxivSkeletonPose : IHostSkeleton
{
    public SkeletonAccess Access;

    public nint Actor { get; set; }

    public FfxivSkeletonPose(nint actor, SkeletonAccess access)
    {
        Actor = actor;
        Access = access;
    }

    /// <summary>The raw game skeleton behind a pose, for the mesh source (FfxivMeshSource), which reads the models.</summary>
    public static SkeletonAccess Of(IHostSkeleton skeleton) => skeleton is FfxivSkeletonPose game
        ? game.Access
        : throw new NotSupportedException("Only a skeleton read from the game has the game's models behind it.");

    private FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton* GameRoot => Access.CharBase->Skeleton;

    private HkaPose* PartPose(int part) => part == 0 ? Access.Pose : GameRoot->PartialSkeletons[part].GetHavokPose(0);

    public nint DrawIdentity => (nint)Access.CharBase;

    public int BoneCount => Access.BoneCount;
    public int ParentCount => Access.ParentCount;
    public Span<BoneQs> ModelPose => new(Access.Pose->ModelPose.Data, Access.Pose->ModelPose.Length);
    public short Parent(int bone) => Access.HavokSkeleton->ParentIndices[bone];
    public int BoneNameCount => Access.HavokSkeleton->Bones.Length;
    public string? BoneName(int bone) => Access.HavokSkeleton->Bones[bone].Name.String;

    public ReadOnlySpan<BoneQs> ReferencePose => Access.HavokSkeleton->ReferencePose.Data == null
        ? ReadOnlySpan<BoneQs>.Empty
        : new(Access.HavokSkeleton->ReferencePose.Data, Access.HavokSkeleton->ReferencePose.Length);

    public bool HasRoot => Access.CharBase->Skeleton != null;

    public RootTransform Root
    {
        get
        {
            var skeleton = Access.CharBase->Skeleton;
            var root = new RootTransform(
                new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z),
                new Quaternion(skeleton->Transform.Rotation.X, skeleton->Transform.Rotation.Y,
                    skeleton->Transform.Rotation.Z, skeleton->Transform.Rotation.W),
                new Vector3(skeleton->Transform.Scale.X, skeleton->Transform.Scale.Y, skeleton->Transform.Scale.Z));
            // Read-only diagnostic (Camera/MountProbe.cs): the last root handed to the library for a watched draw object.
            var watch = RootWatch;
            if (watch != null) watch.Note((nint)Access.CharBase, root);
            return root;
        }
    }

    /// <summary>Set only while the mount probe runs (Camera/MountProbe.cs); null otherwise (one null check per read).</summary>
    internal static RootReadWatch? RootWatch;

    /// <summary>Remembers the last skeleton root the library read for up to two draw objects (rider, mount).</summary>
    internal sealed class RootReadWatch
    {
        public nint TargetA;
        public nint TargetB;
        public RootTransform LastA;
        public RootTransform LastB;
        public int ReadsA;
        public int ReadsB;
        public long LastTicksA;
        public long LastTicksB;

        public void Note(nint charBase, RootTransform root)
        {
            if (charBase == nint.Zero) return;
            if (charBase == TargetA) { LastA = root; ReadsA++; LastTicksA = Environment.TickCount64; }
            else if (charBase == TargetB) { LastB = root; ReadsB++; LastTicksB = Environment.TickCount64; }
        }
    }

    public bool TryGetDominantAnimation(out RagdollAnimationSample sample)
    {
        sample = default;
        var found = false;
        var skeleton = Access.CharBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount < 1 || skeleton->PartialSkeletons == null) return false;
        var animated = skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(0);
        if (animated == null) return false;

        // The animation with the most weight is the one the pose mostly comes from.
        var bestWeight = 0f;
        for (var i = 0; i < animated->AnimationControls.Length; i++)
        {
            var control = animated->AnimationControls[i].Value;
            if (control == null) continue;
            var binding = control->hkaAnimationControl.Binding.ptr;
            if (binding == null || binding->Animation.ptr == null) continue;
            var weight = control->hkaAnimationControl.Weight;
            var duration = binding->Animation.ptr->Duration;
            if (!(weight > bestWeight) || !(duration > 0f)) continue;
            bestWeight = weight;
            sample = new RagdollAnimationSample((nint)binding->Animation.ptr, control->hkaAnimationControl.LocalTime, duration);
            found = true;
        }
        return found;
    }

    public int PartCount => GameRoot->PartialSkeletons == null ? 0 : GameRoot->PartialSkeletonCount;

    public bool PartAvailable(int part)
    {
        var pose = PartPose(part);
        return pose != null && pose->Skeleton != null;
    }

    public bool PartHasPose(int part)
    {
        var pose = PartPose(part);
        return pose != null && pose->ModelPose.Data != null;
    }

    public bool PartInSync(int part) => PartPose(part)->ModelInSync != 0;
    public nint PartIdentity(int part) => (nint)PartPose(part)->Skeleton;
    public nint PartPoseIdentity(int part) => (nint)PartPose(part);

    public Span<BoneQs> PartModelPose(int part)
    {
        var pose = PartPose(part);
        return pose->ModelPose.Data == null ? Span<BoneQs>.Empty : new(pose->ModelPose.Data, pose->ModelPose.Length);
    }

    public int PartModelPoseLength(int part) => PartPose(part)->ModelPose.Length;

    public int PartBoneNameCount(int part) => PartPose(part)->Skeleton->Bones.Length;
    public string? PartBoneName(int part, int bone) => PartPose(part)->Skeleton->Bones[bone].Name.String;
    public int PartParentCount(int part) => PartPose(part)->Skeleton->ParentIndices.Length;
    public short PartParent(int part, int bone) => PartPose(part)->Skeleton->ParentIndices[bone];

    public ReadOnlySpan<BoneQs> PartReferencePose(int part)
    {
        var skeleton = PartPose(part)->Skeleton;
        return skeleton->ReferencePose.Data == null
            ? ReadOnlySpan<BoneQs>.Empty
            : new(skeleton->ReferencePose.Data, skeleton->ReferencePose.Length);
    }

    public int PartReferenceCount(int part) => PartPose(part)->Skeleton->ReferencePose.Length;

    public void ResyncPartModelPose(int part)
    {
        var pose = PartPose(part);
        pose->ModelInSync = 0;
        pose->SyncModelSpace();
    }

    public int PartConnectedBone(int part) => GameRoot->PartialSkeletons[part].ConnectedBoneIndex;
    public int PartConnectedParentBone(int part) => GameRoot->PartialSkeletons[part].ConnectedParentBoneIndex;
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
        var result = BGCollisionModule.RaycastMaterialFilter(origin, direction, out var raw, maxDistance);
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

/// <summary>
/// The scale the game renders a character with. The render skeleton's root transform (<c>Skeleton-&gt;Transform</c>) is
/// what the game multiplies the model pose by when it draws: its scale is the draw object's scale
/// (<c>DrawObject.Scale</c>, which the NPC Scale effect writes) times the character's race / height scale
/// (CharacterBase ModelScale, +0x2A4). <c>DrawObject.Scale</c> alone leaves the height scale out (a player of
/// height scale 1.04 reads 1.00), so a ragdoll converted with it is drawn scaled by that factor about the skeleton
/// root: ~3–4 cm off on a body lying near its feet, 13 cm into the ground for a rider whose root stays at the saddle.
/// </summary>
internal static unsafe class FfxivRenderScale
{
    /// <summary>The skeleton root's scale when the actor has a character draw object with a skeleton and a usable
    /// scale; otherwise the draw object's scale (what was read before). False without a draw object.</summary>
    public static bool TryGet(GameObject* actor, out Vector3 scale)
    {
        scale = Vector3.One;
        if (actor == null || actor->DrawObject == null) return false;
        var draw = actor->DrawObject;
        if (draw->Object.GetObjectType() == FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType.CharacterBase && TryGet((CharacterBase*)draw, out scale))
            return true;
        var s = draw->Scale;
        scale = new Vector3(s.X, s.Y, s.Z);
        return true;
    }

    /// <summary>The render skeleton root's scale, when there is a skeleton and its scale is finite and non-zero.</summary>
    public static bool TryGet(CharacterBase* characterBase, out Vector3 scale)
    {
        scale = Vector3.One;
        if (characterBase == null || characterBase->Skeleton == null) return false;
        var t = characterBase->Skeleton->Transform.Scale;
        var s = new Vector3(t.X, t.Y, t.Z);
        if (!float.IsFinite(s.X) || !float.IsFinite(s.Y) || !float.IsFinite(s.Z) ||
            MathF.Abs(s.X) < 1e-6f || MathF.Abs(s.Y) < 1e-6f || MathF.Abs(s.Z) < 1e-6f)
            return false;
        scale = s;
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
