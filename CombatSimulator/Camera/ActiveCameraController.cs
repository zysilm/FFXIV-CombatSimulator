// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using GameCameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;

namespace CombatSimulator.Camera;

/// <summary>
/// Active Camera: hooks getCameraPosition (vtable 15) to replace the camera's
/// orbit center with a bone world position. The user retains full camera rotation
/// and zoom control.
/// </summary>
public unsafe class ActiveCameraController : IDisposable
{
    public static readonly (string Label, string BoneName)[] CenterBones =
    {
        ("Waist (n_hara)", "n_hara"),
        ("Hips (j_kosi)", "j_kosi"),
        ("Lower Spine (j_sebo_a)", "j_sebo_a"),
        ("Mid Spine (j_sebo_b)", "j_sebo_b"),
        ("Upper Spine (j_sebo_c)", "j_sebo_c"),
        ("Neck (j_kubi)", "j_kubi"),
        ("Head (j_kao)", "j_kao"),
    };

    private readonly IClientState clientState;
    private readonly IGameInteropProvider gameInterop;
    private readonly ISigScanner sigScanner;
    private readonly IActiveCameraSettings config;
    private readonly IPluginLog log;

    // getCameraPosition hook (resolved by sig-anchoring against setCameraLookAt) — replaces orbit center
    private delegate void GetCameraPositionDelegate(nint camera, nint target, Vector3* position, nint swapPerson);
    private Hook<GetCameraPositionDelegate>? getCameraPosHook;
    private delegate void SetCameraLookAtDelegate(nint camera, Vector3* lookAt, Vector3* cameraPosition, Vector3* scratch);
    private Hook<SetCameraLookAtDelegate>? setCameraLookAtHook;

    public delegate bool CameraPoseOverride(ref Vector3 lookAt, ref Vector3 eye);

    /// <summary>Replaces the main camera's eye and look-at point inside the game's camera update, whether or not this
    /// controller is active. Three levels behind the one delegate (Composition/CameraModule): the duel camera writes
    /// first, the automatic death shot (Directed and Duel) over it, a cutscene shot over both. Returns true when it changed
    /// them; must not throw.</summary>
    public CameraPoseOverride? PoseOverride { get; set; }

    /// <summary>True while <see cref="PoseOverride"/> may move the eye close to a character: models are kept drawn.</summary>
    public Func<bool>? PoseOverrideActive { get; set; }

    /// <summary>True while camera mode Directed is selected and a simulation runs: every character except the local
    /// player (and their mount) is kept drawn through the same ShouldDrawGameObject gate the pose hand-over uses. The
    /// game hides a character once the camera comes inside its own radius, so a large monster vanished as soon as the
    /// over-the-shoulder camera came near it; the player keeps the game's own close-camera fade in this mode.</summary>
    public Func<bool>? KeepOthersDrawn { get; set; }
    // Hypostasis-known signature for Camera::SetCameraLookAt — getCameraPosition lives at vtable[setLookAtIdx + 1]
    private const string SetCameraLookAtSig = "40 53 48 83 EC 30 44 8B 89 ?? ?? ?? ?? 48 8B DA";

    // Camera collision patch (same mechanism used by the other camera modes)
    private nint collisionPatchAddress;
    private byte[]? collisionOriginalBytes;
    private static readonly byte[] CollisionPatchBytes = { 0x30, 0xC0, 0x90, 0x90, 0x90 };
    private bool collisionPatchActive;

    // ShouldDrawGameObject hook — prevents model fade at close zoom
    private delegate bool ShouldDrawGameObjectDelegate(
        FFXIVClientStructs.FFXIV.Client.Game.CameraBase* thisPtr,
        FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* gameObject,
        Vector3* sceneCameraPos, Vector3* lookAtVector);
    private Hook<ShouldDrawGameObjectDelegate>? shouldDrawHook;
    private bool shouldDrawHookActive;
    // True while keep-visible is wanted: the detour answers true. While the hook is on only for an observer
    // (ShouldDrawObserveRequested) it answers what the game's own function answers.
    private volatile bool shouldDrawForceTrue;
    // True while every character but the local player and their mount is kept drawn (KeepOthersDrawn); those two game
    // objects get the game's own answer. Refreshed every frame on the framework thread.
    private volatile bool shouldDrawForceOthers;
    private nint shouldDrawOwnPlayer;
    private nint shouldDrawOwnMount;
    private string keepVisibleState = "off";

    /// <summary>Read-only diagnostic (Camera/MountProbe.cs): told every ShouldDrawGameObject call the detour sees, as
    /// (game object, the answer returned, true when the answer was the forced keep-visible one). Must not throw.</summary>
    public Action<nint, bool, bool>? ShouldDrawObserver { get; set; }

    /// <summary>Set by the mount probe while it runs: the hook stays on even when keep-visible is not wanted, and then
    /// passes every call to the game's own function unchanged, so the observer sees the game's answer.</summary>
    public bool ShouldDrawObserveRequested { get; set; }

    /// <summary>True while the ShouldDrawGameObject hook is installed and enabled.</summary>
    public bool ShouldDrawHookEnabled => shouldDrawHookActive;

    /// <summary>True while the hook forces "draw" (keep-visible wanted).</summary>
    public bool ShouldDrawForcing => shouldDrawHookActive && shouldDrawForceTrue;

    /// <summary>True while the local player is dead in the simulation and ragdolled as a rider (their draw object is
    /// attached to the mount, so its skeleton root stays at the saddle while the body lies elsewhere): keep-visible is
    /// on then too.</summary>
    public Func<bool>? RiderRagdollActive { get; set; }

    /// <summary>The second keep-visible gate: the culling bounds of the player's and the mount's draw objects (null
    /// when the hook could not be made).</summary>
    public CullingBoundsKeepVisible? CullingBounds { get; private set; }

    /// <summary>True while keep-visible is wanted (both gates).</summary>
    public bool KeepVisibleWanted { get; private set; }

    // Camera distance override — allow closer zoom when active
    private float savedMinDistance;
    private bool distanceOverridden;
    private readonly Dictionary<(nint Address, string BoneName), int> boneIndexCache = new();

    private bool userActive;
    private bool modeActive;
    private bool effectiveActive;

    public bool IsActive => effectiveActive;
    public bool IsUserActive => userActive;
    public Func<bool>? DynamicCameraEnabledOverride { get; set; }
    public Func<bool>? ExternalOwnsAngles { get; set; }
    public Func<ActiveCameraInputs?>? TemporaryInputs { get; set; }
    private ActiveCameraInputs? Inputs => TemporaryInputs?.Invoke();
    private static float Input(float? value, float fallback) => value.HasValue && float.IsFinite(value.Value) ? value.Value : fallback;
    private bool DynamicCameraEnabled => DynamicCameraEnabledOverride?.Invoke() ?? config.EnableDynamicCamera;
    /// <summary>Camera mode Duel (the duel camera, and the automatic death shot, which runs in this mode only).</summary>
    private bool DuelCameraEnabled => config.EnableDuelCamera && !config.EnableActiveCamera;
    /// <summary>A mode that places its own eye and keeps it clear of terrain itself: the game's camera collision is off.</summary>
    private bool DirectedOrDuel => DynamicCameraEnabled || DuelCameraEnabled;
    public void ReleaseDistanceOverride() => RestoreMinDistance();

    /// <summary>Resolved orbit center from the CameraModeCoordinator (highest-priority
    /// live request that supplied one). When it has a value it replaces the orbit
    /// center wholesale; when null the user's configured bone follow applies.</summary>
    public Func<Vector3?>? CoordinatorOrbitCenter;

    /// <summary>Current camera write authority, from the CameraModeCoordinator. The
    /// min-distance/vertical-lock overrides only apply when an active-camera
    /// personality (user bone follow or monster follow) is in charge — not when the
    /// Directed camera, a death shot, a cutscene shot or an external provider drive angles and zoom themselves.</summary>
    public Func<CameraOwner>? GetCurrentOwner;

    public ActiveCameraController(IGameInteropProvider gameInterop, IClientState clientState,
        ISigScanner sigScanner, IActiveCameraSettings config, IPluginLog log)
    {
        this.gameInterop = gameInterop;
        this.clientState = clientState;
        this.sigScanner = sigScanner;
        this.config = config;
        this.log = log;

        InitCollisionPatch(sigScanner);
        InitShouldDrawHook(gameInterop);
        CullingBounds = new CullingBoundsKeepVisible(gameInterop, sigScanner, log);
    }

    private void InitShouldDrawHook(IGameInteropProvider gameInterop)
    {
        try
        {
            var addr = (nint)FFXIVClientStructs.FFXIV.Client.Game.CameraBase.MemberFunctionPointers.ShouldDrawGameObject;
            if (addr != nint.Zero)
            {
                shouldDrawHook = gameInterop.HookFromAddress<ShouldDrawGameObjectDelegate>(
                    addr, ShouldDrawGameObjectDetour);
                log.Info($"ActiveCamera: ShouldDrawGameObject hook ready at 0x{addr:X}");
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "ActiveCamera: Failed to create ShouldDrawGameObject hook");
        }
    }

    private bool ShouldDrawGameObjectDetour(
        FFXIVClientStructs.FFXIV.Client.Game.CameraBase* thisPtr,
        FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject* gameObject,
        Vector3* sceneCameraPos, Vector3* lookAtVector)
    {
        // Keep-visible: always return true — prevents character/NPC models from disappearing at close zoom
        if (shouldDrawForceTrue)
        {
            if (ShouldDrawObserver is { } forcedObserver)
            {
                try { forcedObserver((nint)gameObject, true, true); }
                catch { }
            }
            return true;
        }

        // Directed camera: every character but the player and their mount.
        if (shouldDrawForceOthers && gameObject != null)
        {
            var address = (nint)gameObject;
            if (address != Volatile.Read(ref shouldDrawOwnPlayer) && address != Volatile.Read(ref shouldDrawOwnMount))
            {
                if (ShouldDrawObserver is { } othersObserver)
                {
                    try { othersObserver(address, true, true); }
                    catch { }
                }
                return true;
            }
        }

        // The game's own answer, unchanged (the player and their mount under the Directed camera; the mount probe).
        var result = shouldDrawHook!.Original(thisPtr, gameObject, sceneCameraPos, lookAtVector);
        if (ShouldDrawObserver is { } observer)
        {
            try { observer((nint)gameObject, result, false); }
            catch { }
        }
        return result;
    }

    private void InitCollisionPatch(ISigScanner sigScanner)
    {
        try
        {
            collisionPatchAddress = sigScanner.ScanModule("E8 ?? ?? ?? ?? 84 C0 0F 84 ?? ?? ?? ?? F3 0F 10 44 24 ?? 41 B7 01");
            if (collisionPatchAddress != nint.Zero)
            {
                collisionOriginalBytes = new byte[CollisionPatchBytes.Length];
                Marshal.Copy(collisionPatchAddress, collisionOriginalBytes, 0, collisionOriginalBytes.Length);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "ActiveCamera: Failed to find collision patch address.");
        }
    }

    public void SetActive(bool on)
    {
        userActive = on;
        UpdateEffectiveActive();
    }

    public void SetModeActive(bool on)
    {
        modeActive = on;
        UpdateEffectiveActive();
    }

    private void UpdateEffectiveActive()
    {
        var on = userActive || modeActive;
        if (effectiveActive == on)
            return;

        effectiveActive = on;
        if (!effectiveActive)
        {
            DisableCollisionPatch();
            RestoreMinDistance();
        }
        log.Info($"ActiveCamera: {(effectiveActive ? "ON" : "OFF")} (user={userActive}, mode={modeActive})");
    }

    private void RestoreMinDistance()
    {
        if (!distanceOverridden) return;
        try
        {
            var camMgr = GameCameraManager.Instance();
            if (camMgr != null && camMgr->Camera != null)
                camMgr->Camera->MinDistance = savedMinDistance;
        }
        catch { }
        distanceOverridden = false;
    }

    /// <summary>
    /// Lazily create the getCameraPosition hook once the camera is available.
    /// Resolution is sig-anchored, not by hardcoded vtable index — SE shifts the
    /// Camera vtable on game patches (most recently 7.5 inserted a new virtual
    /// before the orbit fns, pushing getCameraPosition from vtable[15] to [16]).
    /// We sig-scan setCameraLookAt's body to locate it in the vtable, then take
    /// the next slot.
    /// </summary>
    public void EnsureHook()
    {
        if (getCameraPosHook != null)
            return;

        try
        {
            var camMgr = GameCameraManager.Instance();
            if (camMgr == null || camMgr->Camera == null)
                return;

            var setLookAtAddr = sigScanner.ScanText(SetCameraLookAtSig);
            if (setLookAtAddr == nint.Zero)
            {
                log.Error("ActiveCamera: setCameraLookAt sig not found — cannot resolve getCameraPosition.");
                return;
            }

            var camera = (nint)camMgr->Camera;
            var vtable = *(nint**)camera;

            int setLookAtIdx = -1;
            for (int i = 0; i < 64; i++)
            {
                if (vtable[i] == setLookAtAddr)
                {
                    setLookAtIdx = i;
                    break;
                }
            }
            if (setLookAtIdx < 0)
            {
                log.Error($"ActiveCamera: setCameraLookAt (0x{setLookAtAddr:X}) not found in camera vtable.");
                return;
            }

            var getCamPosAddr = vtable[setLookAtIdx + 1];

            getCameraPosHook = gameInterop.HookFromAddress<GetCameraPositionDelegate>(getCamPosAddr, GetCameraPositionDetour);
            getCameraPosHook.Enable();

            try
            {
                setCameraLookAtHook = gameInterop.HookFromAddress<SetCameraLookAtDelegate>(setLookAtAddr, SetCameraLookAtDetour);
                setCameraLookAtHook.Enable();
                log.Info("ActiveCamera: mode look-at hook created.");
            }
            catch (Exception ex)
            {
                setCameraLookAtHook?.Dispose();
                setCameraLookAtHook = null;
                log.Warning(ex, "ActiveCamera: mode look-at hook unavailable; orbit hook remains active.");
            }

            log.Info($"ActiveCamera: setCameraLookAt resolved at vtable[{setLookAtIdx}] → getCameraPosition hook at 0x{getCamPosAddr:X}");
        }
        catch (Exception ex)
        {
            log.Error(ex, "ActiveCamera: Failed to create hook.");
        }
    }

    /// <summary>
    /// getCameraPosition detour: replaces the orbit center with the bone position + offsets.
    /// The game applies rotation/zoom on top, so the user retains full camera control.
    /// </summary>
    private void GetCameraPositionDetour(nint camera, nint target, Vector3* position, nint swapPerson)
    {
        getCameraPosHook!.Original(camera, target, position, swapPerson);

        if (!IsActive)
            return;

        try
        {
            // A mode-supplied center (monster follow, an external provider) replaces the
            // orbit center wholesale — priority was already resolved by the coordinator.
            var focus = Inputs?.Focus;
            if (focus.HasValue && (!float.IsFinite(focus.Value.X) || !float.IsFinite(focus.Value.Y) || !float.IsFinite(focus.Value.Z))) focus = null;
            // A temporary Active focus is the current native personality's input. Do not
            // let a lower-priority possession-follow pivot replace it while that actor grabs.
            var modeCenter = focus.HasValue ? null : CoordinatorOrbitCenter?.Invoke();
            if (modeCenter.HasValue)
            {
                *position = modeCenter.Value;
                return;
            }

            // Default: the user's configured bone on the local player.
            var bonePos = focus ?? GetBoneWorldPosition(config.ActiveCameraBoneName);
            if (bonePos == null) return;

            var pos = bonePos.Value;

            // Height offset
            pos.Y += Input(Inputs?.Height, config.ActiveCameraHeightOffset);
            pos = ApplyActiveCameraSideOffset(pos);

            *position = pos;
        }
        catch { }
    }

    private void SetCameraLookAtDetour(nint camera, Vector3* lookAt, Vector3* cameraPosition, Vector3* scratch)
    {
        var isMain = false;
        try
        {
            var manager = GameCameraManager.Instance();
            isMain = manager != null && (nint)manager->Camera == camera && lookAt != null && cameraPosition != null;
        }
        catch { }

        setCameraLookAtHook!.Original(camera, lookAt, cameraPosition, scratch);

        // The camera update stores these two buffers (its locals) as the scene camera's position and look-at
        // point right after this call, and builds its view from them: a pose written here is the one rendered.
        if (isMain && PoseOverride != null)
        {
            var target = *lookAt;
            var eye = *cameraPosition;
            if (PoseOverride(ref target, ref eye))
            {
                *lookAt = target;
                *cameraPosition = eye;
            }
        }
    }

    private Vector3 ApplyActiveCameraSideOffset(Vector3 pos)
    {
        // Side offset is view-relative, so apply it in the camera hook rather than
        // baking it into smoothed mode-supplied centers computed in Tick.
        var sideOffset = Input(Inputs?.Side, config.ActiveCameraSideOffset);
        if (sideOffset == 0)
            return pos;

        var camMgr = GameCameraManager.Instance();
        if (camMgr == null || camMgr->Camera == null)
            return pos;

        float a = camMgr->Camera->DirH - MathF.PI / 2f;
        pos.X += -sideOffset * MathF.Sin(a);
        pos.Z += -sideOffset * MathF.Cos(a);
        return pos;
    }

    /// <summary>The local player's game object and their mount's, left to the game's own answer by the Directed
    /// keep-visible gate (zero for none).</summary>
    private void UpdateOwnObjects()
    {
        nint player = nint.Zero, mount = nint.Zero;
        try
        {
            if (CombatSimulator.Core.Services.ObjectTable.LocalPlayer is { } local && local.Address != nint.Zero)
            {
                player = local.Address;
                var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)local.Address;
                mount = (nint)character->Mount.MountObject;
            }
        }
        catch
        {
        }
        Volatile.Write(ref shouldDrawOwnPlayer, player);
        Volatile.Write(ref shouldDrawOwnMount, mount);
    }

    /// <summary>
    /// Called each frame. Manages collision patch and vertical angle lock.
    /// </summary>
    public void Tick(float deltaTime)
    {
        EnsureHook();
        // Modes that write their own angles/zoom borrow this controller's getCameraPosition
        // hook to place their orbit centre, which switches us on via SetModeActive. Do not
        // stack the active-cam min-distance/vertical-lock overrides on top of them — the
        // vertical lock in particular would overwrite the pitch they just solved for.
        var owner = GetCurrentOwner?.Invoke() ?? CameraOwner.None;
        var modeOwnsAngles = owner is CameraOwner.DynamicCam or CameraOwner.Duel or CameraOwner.DynamicDeath or CameraOwner.CutsceneShot ||
            owner == CameraOwner.External && (ExternalOwnsAngles?.Invoke() ?? true);
        // A death shot over the user's own Active Camera: the pitch is the shot's, but the configured minimum distance
        // stays. The shot holds the user's zoom for them, and the game would clamp a closer one to its own minimum.
        var underDeathShot = userActive && owner == CameraOwner.DynamicDeath;

        UpdateCollisionPolicy();

        // Keep-visible: wanted when prevent fade is (the user's option, or a camera mode that may put the eye close to
        // a character), and while the player lies ragdolled as a rider. Two gates: the ShouldDrawGameObject hook
        // (the game hides a character when the camera comes close) and the culling bounds of the player and the
        // mount (CullingBoundsKeepVisible).
        bool wantPreventFade = (IsActive && config.ActiveCameraPreventFade) || (PoseOverrideActive?.Invoke() ?? false);
        bool keepVisible = wantPreventFade || (RiderRagdollActive?.Invoke() ?? false);
        // Camera mode Directed during a simulation: the same gate for every character but the player and their mount.
        bool keepOthers = !keepVisible && (KeepOthersDrawn?.Invoke() ?? false);
        if (keepOthers) UpdateOwnObjects();
        KeepVisibleWanted = keepVisible;
        shouldDrawForceTrue = keepVisible;
        shouldDrawForceOthers = keepOthers;
        UpdateCullingBounds(keepVisible);
        var keepState = keepVisible ? "every character"
            : keepOthers ? "every character but the player and their mount (Directed)" : "off";
        if (keepState != keepVisibleState)
        {
            log.Info($"ActiveCamera: keep-visible {keepVisibleState} -> {keepState} (camera owner {owner})");
            keepVisibleState = keepState;
        }
        // The mount probe keeps the hook on as a pass-through (the game's own answer) while it observes.
        bool wantHook = keepVisible || keepOthers || ShouldDrawObserveRequested;
        if (wantHook && !shouldDrawHookActive && shouldDrawHook != null)
        {
            shouldDrawHook.Enable();
            shouldDrawHookActive = true;
            log.Info(keepVisible
                ? "ActiveCamera: ShouldDrawGameObject hook enabled"
                : "ActiveCamera: ShouldDrawGameObject hook enabled (pass-through, for the mount probe)");
        }
        else if (!wantHook && shouldDrawHookActive && shouldDrawHook != null)
        {
            shouldDrawHook.Disable();
            shouldDrawHookActive = false;
            log.Info("ActiveCamera: ShouldDrawGameObject hook disabled");
        }

        // Camera distance + vertical angle overrides
        if (IsActive && (!modeOwnsAngles || underDeathShot))
        {
            try
            {
                var camMgr = GameCameraManager.Instance();
                if (camMgr != null && camMgr->Camera != null)
                {
                    var gameCam = camMgr->Camera;

                    // Apply configured min zoom distance
                    if (!distanceOverridden)
                    {
                        savedMinDistance = gameCam->MinDistance;
                        distanceOverridden = true;
                    }
                    gameCam->MinDistance = Input(Inputs?.MinDistance, config.ActiveCameraMinZoomDistance);

                    // Lock vertical angle if configured
                    if (!modeOwnsAngles && (Inputs?.LockVertical ?? config.ActiveCameraLockVertical))
                    {
                        gameCam->DirV = Input(Inputs?.VerticalAngle, config.ActiveCameraVerticalAngle);
                        gameCam->InputDeltaV = 0;
                        gameCam->InputDeltaVAdjusted = 0;
                    }
                }
            }
            catch { }
        }
        else if (distanceOverridden)
        {
            // Restore original min distance
            try
            {
                var camMgr = GameCameraManager.Instance();
                if (camMgr != null && camMgr->Camera != null)
                    camMgr->Camera->MinDistance = savedMinDistance;
            }
            catch { }
            distanceOverridden = false;
        }
    }


    private Vector3? GetBoneWorldPosition(string boneName)
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null) return null;
        return GetBoneWorldPosition(boneName, player.Address);
    }

    private Vector3? GetBoneWorldPosition(string boneName, nint characterAddress)
    {
        try
        {
            if (characterAddress == nint.Zero) return null;

            var gameObj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)characterAddress;
            if (gameObj == null) return null;

            var drawObject = gameObj->DrawObject;
            if (drawObject == null) return null;

            var characterBase = (CharacterBase*)drawObject;
            var skeleton = characterBase->Skeleton;
            if (skeleton == null || skeleton->PartialSkeletonCount == 0) return null;

            var partialSkeleton = &skeleton->PartialSkeletons[0];
            var pose = partialSkeleton->GetHavokPose(0);
            if (pose == null) return null;

            var havokSkeleton = pose->Skeleton;
            if (havokSkeleton == null) return null;

            var cacheKey = (characterAddress, boneName);
            if (!boneIndexCache.TryGetValue(cacheKey, out var boneIndex) ||
                boneIndex < 0 ||
                boneIndex >= havokSkeleton->Bones.Length ||
                havokSkeleton->Bones[boneIndex].Name.String != boneName)
            {
                boneIndex = -1;
                for (int i = 0; i < havokSkeleton->Bones.Length; i++)
                {
                    if (havokSkeleton->Bones[i].Name.String == boneName)
                    {
                        boneIndex = i;
                        boneIndexCache[cacheKey] = i;
                        break;
                    }
                }
            }
            if (boneIndex < 0) return null;

            var modelPose = pose->GetSyncedPoseModelSpace();
            if (modelPose == null || modelPose->Length <= boneIndex) return null;

            var boneTransform = modelPose->Data[boneIndex];
            var boneModelPos = new Vector3(
                boneTransform.Translation.X,
                boneTransform.Translation.Y,
                boneTransform.Translation.Z);

            var skeletonPos = new Vector3(
                skeleton->Transform.Position.X,
                skeleton->Transform.Position.Y,
                skeleton->Transform.Position.Z);
            var skeletonRot = new Quaternion(
                skeleton->Transform.Rotation.X,
                skeleton->Transform.Rotation.Y,
                skeleton->Transform.Rotation.Z,
                skeleton->Transform.Rotation.W);

            return skeletonPos + Vector3.Transform(boneModelPos, skeletonRot);
        }
        catch
        {
            return null;
        }
    }

    // The Directed camera and the duel camera always supply their own terrain clearance. This controller is
    // the sole owner of the shared native patch, including when a mode resets.
    // (So the game's camera collision is off for the whole of an automatic death shot. A
    // below-ground death shot does not depend on it: its eye is written after the game's collision has run, into the
    // buffers the game stores without another check. The patch only keeps the game's own orbit camera, which is
    // what the shot blends back to, from being pulled about meanwhile. The duel camera hands its eye over the same
    // way; in Duel mode the patch also stays on while the camera is back with the game for want of an opponent.
    // A death shot over the user's Active Camera leaves that camera's own collision setting alone: the shot blends back
    // to the camera the user then gets, so nothing changes on the frame it ends.)
    public void UpdateCollisionPolicy()
    {
        if (DirectedOrDuel || (IsActive && config.ActiveCameraDisableCollision))
            EnableCollisionPatch();
        else
            DisableCollisionPatch();
    }

    private void EnableCollisionPatch()
    {
        if (collisionPatchAddress == nint.Zero) return;
        for (var i = 0; i < CollisionPatchBytes.Length; i++)
        {
            if (((byte*)collisionPatchAddress)[i] == CollisionPatchBytes[i]) continue;
            WriteMemory(collisionPatchAddress, CollisionPatchBytes);
            break;
        }
        collisionPatchActive = true;
    }

    private void DisableCollisionPatch(bool force = false)
    {
        if (!force && DirectedOrDuel) return;
        if (!collisionPatchActive || collisionOriginalBytes == null) return;
        WriteMemory(collisionPatchAddress, collisionOriginalBytes);
        collisionPatchActive = false;
    }

    private static void WriteMemory(nint address, byte[] bytes)
    {
        VirtualProtect(address, (nuint)bytes.Length, 0x40, out uint oldProtect);
        Marshal.Copy(bytes, 0, address, bytes.Length);
        VirtualProtect(address, (nuint)bytes.Length, oldProtect, out _);
    }

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(nint lpAddress, nuint dwSize, uint flNewProtect, out uint lpflOldProtect);

    /// <summary>The culling-bounds gate for the local player's draw object and their mount's (framework thread).</summary>
    private void UpdateCullingBounds(bool keepVisible)
    {
        var bounds = CullingBounds;
        if (bounds == null) return;
        nint playerDraw = nint.Zero, mountDraw = nint.Zero;
        if (keepVisible)
            CullingBoundsKeepVisible.ResolveLocalDraws(out playerDraw, out mountDraw);
        bounds.Update(keepVisible && (playerDraw != nint.Zero || mountDraw != nint.Zero), playerDraw, mountDraw);
    }

    public void Dispose()
    {
        DisableCollisionPatch(force: true);
        userActive = false;
        modeActive = false;
        UpdateEffectiveActive();
        RestoreMinDistance();
        CullingBounds?.Dispose();
        shouldDrawHook?.Dispose();
        getCameraPosHook?.Dispose();
        setCameraLookAtHook?.Dispose();
    }
}
