// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using CombatSimulator.Animation.CollapseProfiles;
using CombatSimulator.Animation.Hosting;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace CombatSimulator.Animation;

/// <summary>
/// The plugin's ragdoll: the library's <see cref="Ragdoll"/> (AdvancedRagdoll) on the FFXIV host. The
/// simulation lives in the library; this thin shell keeps what touches the game and every name the plugin uses: the
/// constructors that build the FFXIV host (<see cref="FfxivRagdollHost"/>) and subscribe the render hook and the
/// framework tick, the guided-collapse profiles embedded in the plugin, the FFXIV humanoid profile, and the members
/// whose signatures carry game types or FFXIV bone names. Everything else (including the nested types, reachable as
/// <c>RagdollController.X</c>) is inherited unchanged.
/// </summary>
public unsafe partial class RagdollController : Ragdoll, IPlayerRagdoll
{
    // Only the render-hook subscription uses it; null offline.
    private readonly BoneTransformService? boneService;
    // The plugin log (null offline): the load correction's summary line (RagdollController.CharacterLoad.cs).
    private readonly IPluginLog? pluginLog;

    /// <summary>
    /// Registers the FFXIV humanoid profile with the library when the plugin assembly loads, before any plugin code
    /// can create a ragdoll or read <see cref="Ragdoll.AllBoneDefaults"/> (the tables were static initializers of this
    /// class before the library was split off).
    /// </summary>
#pragma warning disable CA2255 // The plugin is loaded as a library, but this is exactly a module-load registration.
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void RegisterHumanoidProfile() => UseHumanoidProfile(FfxivHumanoidProfile.Profile);

    /// <param name="colliderCandidates">Adds the characters this ragdoll collides with per bone (the combat simulator:
    /// its combat targets).</param>
    internal RagdollController(BoneTransformService boneService, Action<List<ColliderCandidate>> colliderCandidates,
        Safety.MovementBlockHook movementBlockHook, IHostSettingsSource settings, IPluginLog log,
        Func<IReadOnlyList<nint>>? extraCollisionProvider = null)
        : this(FfxivRagdollHost.Create(boneService, settings, log, colliderCandidates, movementBlockHook, extraCollisionProvider), boneService)
    {
        boneService.OnRenderFrame += OnRenderFrameOutsideAreaChange;
        pluginLog = log;
        Core.Services.Framework.Update += ApplyDeferredFollowTransform;
    }

    /// <summary>Lightweight constructor for NPC ragdolls (no NPC collision volumes or movement blocking).</summary>
    // Internal, not public: IHostSettingsSource is internal to the library.
    internal RagdollController(BoneTransformService boneService, IHostSettingsSource settings, IPluginLog log)
        : this(FfxivRagdollHost.Create(boneService, settings, log, null, null, null), boneService)
    {
        boneService.OnRenderFrame += OnRenderFrameOutsideAreaChange;
        Core.Services.Framework.Update += ApplyDeferredFollowTransform;
    }

    /// <summary>
    /// A controller on the given host services. The caller drives it: <see cref="Ragdoll.OnRenderFrame"/> once per
    /// rendered frame (the plugin subscribes it to the render hook) and the public methods. Offline
    /// (<paramref name="boneService"/> null) nothing is subscribed.
    /// </summary>
    internal RagdollController(RagdollHostServices host, BoneTransformService? boneService = null)
        : base(host, new CollapseProfileBook(host.Log), FfxivHumanoidProfile.Profile)
    {
        this.boneService = boneService;
        skeletons = host.Skeletons;
        if (host.Settings is IRagdollRigSettings rigSettings) rigSettings.TargetIsCreature = TargetIsCreature;
    }

    // Whether the target has no humanoid skeleton, by the library's own rule (a signature bone is missing). Asked by
    // the settings at the start of every frame; looked up once per target and skeleton size while physics is still to
    // start, and kept after that.
    private readonly IHostSkeletonSource skeletons;
    private (nint Target, int Bones, bool Creature) targetRig;

    private bool TargetIsCreature()
    {
        if (!IsActive) { targetRig = default; return false; }
        if (PhysicsStarted) return targetRig.Creature;
        if (skeletons.TryGetSkeleton(TargetCharacterAddress) is not { } skeleton) return targetRig.Creature;
        if (targetRig.Target == TargetCharacterAddress && targetRig.Bones == skeleton.BoneCount) return targetRig.Creature;
        var creature = false;
        foreach (var bone in FfxivHumanoidProfile.Profile.SignatureBones)
            creature |= ResolveBoneIndex(skeleton, bone) < 0;
        targetRig = (TargetCharacterAddress, skeleton.BoneCount, creature);
        return creature;
    }

    private void ApplyDeferredFollowTransform(IFramework _) => OnFrameworkTick();

    /// <summary>The render-hook step, paused while the game changes area: it reads the target's skeleton and writes the
    /// ragdoll pose and the animation speed into it, and the game frees actors and draw objects then while the local
    /// player is still there (<see cref="Core.AreaChange"/>). The step clock does not catch up afterwards.</summary>
    private void OnRenderFrameOutsideAreaChange()
    {
        if (Core.AreaChange.InProgress)
        {
            if (IsActive) Core.AreaChange.NoteSkipped("ragdoll steps paused");
            characterLoadEntries.Clear(); // nothing is posed across an area change; the correction starts over
            return;
        }
        // The local player's ragdoll also poses the characters its corpse rests on (RagdollController.CharacterLoad.cs).
        OnRenderFrameWithCharacterLoad();
    }

    public override void Dispose()
    {
        base.Dispose();
        if (boneService != null)
        {
            boneService.OnRenderFrame -= OnRenderFrameOutsideAreaChange;
            characterLoadEntries.Clear();
            Core.Services.Framework.Update -= ApplyDeferredFollowTransform;
        }
    }

    /// <summary>The validated model parser, which lives in the mesh source (FfxivMeshSource). Kept here
    /// under its old name for callers outside the ragdoll that still use it.</summary>
    internal static bool TryReadModelGeometryData(byte[] bytes, out ModelGeometryData data)
        => FfxivMeshSource.TryReadModelGeometryData(bytes, out data);

    /// <summary>A dropped weapon's collision hulls from the model it is drawn with, or null when mesh collision for
    /// weapons is off or the model is unsupported.</summary>
    internal WeaponMeshGeometry? TryBuildWeaponMesh(DrawObject* draw) => TryBuildWeaponMesh((nint)draw);

    // IPlayerRagdoll: the library's IsActive and Deactivate are public and implement it as inherited; these are
    // internal to the library, so they need a forward each.
    nint IPlayerRagdoll.TargetCharacterAddress => TargetCharacterAddress;
    void IPlayerRagdoll.Activate(nint characterAddress) => Activate(characterAddress);
    void IPlayerRagdoll.Activate(nint characterAddress, float delayOverride) => Activate(characterAddress, delayOverride);
    void IPlayerRagdoll.SetDismemberedBones(IEnumerable<string> bones) => SetDismemberedBones(bones);

    /// <inheritdoc cref="Ragdoll.CreateStandingSupport"/>
    public new bool CreateStandingSupport(Vector3 anchorWorldPos, Quaternion uprightRot, string anchorBoneName = FfxivHumanoidProfile.PelvisBoneName)
        => base.CreateStandingSupport(anchorWorldPos, uprightRot, anchorBoneName);

    /// <inheritdoc cref="Ragdoll.UpdateStandingSupport"/>
    public new bool UpdateStandingSupport(Vector3 anchorWorldPos, Quaternion uprightRot, string anchorBoneName = FfxivHumanoidProfile.PelvisBoneName)
        => base.UpdateStandingSupport(anchorWorldPos, uprightRot, anchorBoneName);
}
