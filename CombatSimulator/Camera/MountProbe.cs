// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using System.Threading;
using AdvancedRagdoll;
using AdvancedRagdoll.Hosting;
using CombatSimulator.Animation;
using CombatSimulator.Animation.Hosting;
using CombatSimulator.Simulation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Common.Math;
using GameCameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;
using GameCharacter = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using HkaPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;
using Quaternion = System.Numerics.Quaternion;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;
using Vector3 = System.Numerics.Vector3;

namespace CombatSimulator.Camera;

/// <summary>
/// Read-only diagnostic of the mounted player (<c>/combatsim mountprobe [start|stop]</c>), written to dalamud.log as
/// <c>MountProbe:</c> lines: why a rider (and the mount) vanish when the camera zooms in, and where the rider's body is
/// drawn after a mounted death (both bodies ragdolled; the rider's draw object is attached to the mount's saddle bone,
/// <c>Attach.ExecuteType == 3</c>).
/// <para>
/// It writes no game memory. Besides field reads it calls two of the draw object's own getters (GetTransparency,
/// ComputeSphereBounds, which fills a local struct). While it runs the ShouldDrawGameObject hook
/// (<see cref="ActiveCameraController"/>) stays on: as before it answers true while keep-visible is wanted; otherwise
/// it passes every call to the game's function and returns that answer unchanged, so the probe sees the game's own
/// verdict for the player and the mount. The ragdolls' internal state (the root the library converts with, its ground
/// height, the pelvis body) is read by reflection inside the render hook's read-only observer
/// (<see cref="BoneTransformService.OnPosePrepared"/>), on the thread the physics steps on.
/// </para>
/// <para>
/// Once a second: a sample of several lines. Between samples: one line whenever a visibility-related value of the
/// player or the mount changes, and on the player's death, the rider ragdoll's activation / physics start, and the
/// mount ragdoll's appearance (at most <see cref="MaxExtraLinesPerSecond"/> such lines a second; the rest are counted).
/// Stops by itself after <see cref="MaxSeconds"/> s.
/// </para>
/// </summary>
public sealed unsafe class MountProbe : IDisposable
{
    private const int MaxSeconds = 900;
    private const int MaxExtraLinesPerSecond = 10;
    private const string Prefix = "MountProbe: ";
    private const string RiderHipBone = "j_kosi";
    private static readonly string[] MountSpineBones = { "j_sebo_b", "j_sebo_a", "j_kosi", "n_hara" };

    private readonly IFramework framework;
    private readonly ICondition condition;
    private readonly IPluginLog log;
    private readonly BoneTransformService bones;
    private readonly ActiveCameraController activeCamera;
    private readonly Func<RagdollController?> playerRagdoll;
    private readonly Func<IEnumerable<RagdollController>> mountRagdollSource;
    private readonly CombatEvents events;

    private bool sampling;
    private long startTicks;
    private long nextSampleTicks;
    private int samples;

    // Extra-line budget (change / event lines).
    private long budgetWindowTicks;
    private int budgetUsed;
    private int suppressedLines;

    // The objects being watched; written on the framework thread, read by the hooks.
    private nint playerAddress;
    private nint mountAddress;
    private nint playerDraw;
    private nint mountDraw;

    // ShouldDrawGameObject calls since the last sample (detour thread).
    private readonly DrawCounter playerDrawCalls = new();
    private readonly DrawCounter mountDrawCalls = new();
    private int otherDrawCalls;

    private string lastPlayerVisibility = string.Empty;
    private string lastMountVisibility = string.Empty;
    private string lastGlobalVisibility = string.Empty;
    private bool lastRiderActive;
    private bool lastRiderPhysics;
    private int lastMountRagdollCount;
    private bool lastMountRagdollPhysics;

    private readonly FfxivSkeletonPose.RootReadWatch rootWatch = new();
    private int lastRootReadsA;
    private int lastRootReadsB;

    // Ragdoll state captured in the render hook's read-only observer (render thread), read on the framework thread.
    private RagdollController?[] mountRagdolls = Array.Empty<RagdollController?>();
    private readonly RagdollSnapshot riderSnap = new();
    private readonly RagdollSnapshot mountSnap = new();

    private readonly Dictionary<(nint Skeleton, string Bone), int> boneIndexCache = new();

    public MountProbe(IFramework framework, ICondition condition, IPluginLog log, BoneTransformService bones,
        ActiveCameraController activeCamera, Func<RagdollController?> playerRagdoll, Func<IEnumerable<RagdollController>> mountRagdollSource,
        CombatEvents events)
    {
        this.framework = framework;
        this.condition = condition;
        this.log = log;
        this.bones = bones;
        this.activeCamera = activeCamera;
        this.playerRagdoll = playerRagdoll;
        this.mountRagdollSource = mountRagdollSource;
        this.events = events;
    }

    public bool Sampling => sampling;

    public string Status() => sampling
        ? $"sampling ({samples} samples, {F1((Environment.TickCount64 - startTicks) / 1000f)} s); /combatsim mountprobe stop"
        : "off; /combatsim mountprobe start";

    public string Start()
    {
        if (sampling) return "already sampling. " + Status();
        sampling = true;
        samples = 0;
        startTicks = Environment.TickCount64;
        nextSampleTicks = startTicks;
        budgetWindowTicks = startTicks;
        budgetUsed = 0;
        suppressedLines = 0;
        lastPlayerVisibility = lastMountVisibility = lastGlobalVisibility = string.Empty;
        lastRiderActive = lastRiderPhysics = false;
        lastMountRagdollCount = 0;
        lastMountRagdollPhysics = false;
        playerDrawCalls.Take();
        mountDrawCalls.Take();
        Interlocked.Exchange(ref otherDrawCalls, 0);

        activeCamera.ShouldDrawObserver = OnShouldDraw;
        activeCamera.ShouldDrawObserveRequested = true;
        FfxivSkeletonPose.RootWatch = rootWatch;
        bones.OnPosePrepared += OnPosePrepared;
        events.BeforePlayerDeath += OnBeforePlayerDeath;
        events.PlayerDied += OnPlayerDied;
        framework.Update += OnUpdate;
        log.Info(Prefix + $"sampling started (a sample a second, change/event lines at most {MaxExtraLinesPerSecond}/s, at most {MaxSeconds} s).");
        return $"sampling into dalamud.log (prefix \"MountProbe:\"; stops by itself after {MaxSeconds} s; /combatsim mountprobe stop)";
    }

    public string Stop() => StopSampling("stopped");

    private string StopSampling(string why)
    {
        if (!sampling) return "not sampling";
        sampling = false;
        framework.Update -= OnUpdate;
        events.BeforePlayerDeath -= OnBeforePlayerDeath;
        events.PlayerDied -= OnPlayerDied;
        bones.OnPosePrepared -= OnPosePrepared;
        if (ReferenceEquals(FfxivSkeletonPose.RootWatch, rootWatch)) FfxivSkeletonPose.RootWatch = null;
        activeCamera.ShouldDrawObserveRequested = false;
        activeCamera.ShouldDrawObserver = null;
        var seconds = (Environment.TickCount64 - startTicks) / 1000f;
        log.Info(Prefix + $"sampling {why}, {samples} samples in {F1(seconds)} s.");
        return $"{why}, {samples} samples in {F1(seconds)} s (dalamud.log, prefix \"MountProbe:\")";
    }

    public void Dispose() => StopSampling("disposed");

    // ---- Hooks (read-only) ----

    private void OnShouldDraw(nint gameObject, bool result, bool forced)
    {
        if (gameObject == nint.Zero) return;
        if (gameObject == playerAddress) playerDrawCalls.Note(result, forced);
        else if (gameObject == mountAddress) mountDrawCalls.Note(result, forced);
        else Interlocked.Increment(ref otherDrawCalls);
    }

    private void OnBeforePlayerDeath() => Event("event: BeforePlayerDeath (death animation about to start)", sampleNow: true);

    private void OnPlayerDied(nint address) => Event($"event: PlayerDied 0x{address:X}", sampleNow: true);

    /// <summary>Render hook, after every plugin bone writer (the ragdolls have stepped and written this frame).</summary>
    private void OnPosePrepared()
    {
        try { CaptureRagdoll(playerRagdoll(), riderSnap, new[] { RiderHipBone }); }
        catch (Exception ex) { riderSnap.Error = ex.GetType().Name + ": " + ex.Message; }
        try
        {
            RagdollController? mount = null;
            foreach (var r in mountRagdolls)
                if (r != null && r.IsActive) { mount = r; break; }
            CaptureRagdoll(mount, mountSnap, MountSpineBones);
        }
        catch (Exception ex) { mountSnap.Error = ex.GetType().Name + ": " + ex.Message; }
    }

    // ---- Framework tick ----

    private void OnUpdate(IFramework fw)
    {
        if (!sampling) return;
        try
        {
            var now = Environment.TickCount64;
            if (now - startTicks > MaxSeconds * 1000L)
            {
                var text = StopSampling("time limit reached");
                try { Core.Services.ChatGui.Print($"[CombatSim] Mount probe: {text}"); } catch { }
                return;
            }
            if (now - budgetWindowTicks >= 1000) { budgetWindowTicks = now; budgetUsed = 0; }

            ResolveObjects();
            WatchEvents();
            WatchVisibility();

            if (now < nextSampleTicks) return;
            nextSampleTicks = now + 1000;
            samples++;
            WriteSample($"sample {samples} t={F1((now - startTicks) / 1000f)}s");
        }
        catch (Exception ex)
        {
            log.Warning(ex, Prefix + "tick failed; sampling stopped.");
            StopSampling("failed");
        }
    }

    private void ResolveObjects()
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        var p = player?.Address ?? nint.Zero;
        playerAddress = p;
        nint m = nint.Zero;
        if (p != nint.Zero)
        {
            var ch = (GameCharacter*)p;
            m = (nint)ch->Mount.MountObject;
        }
        mountAddress = m;
        playerDraw = p != nint.Zero ? (nint)((GameObjectStruct*)p)->DrawObject : nint.Zero;
        mountDraw = m != nint.Zero ? (nint)((GameObjectStruct*)m)->DrawObject : nint.Zero;
        rootWatch.TargetA = playerDraw;
        rootWatch.TargetB = mountDraw;

        // The mount ragdolls of mounted deaths (Composition/MountRagdolls.cs).
        mountRagdolls = ReadMountRagdolls();
    }

    private RagdollController?[] ReadMountRagdolls()
    {
        var list = new List<RagdollController?>();
        foreach (var r in mountRagdollSource()) list.Add(r);
        return list.Count == 0 ? Array.Empty<RagdollController?>() : list.ToArray();
    }

    private void WatchEvents()
    {
        var rider = playerRagdoll();
        var active = rider?.IsActive ?? false;
        var physics = rider?.PhysicsStarted ?? false;
        if (active != lastRiderActive)
            Event($"event: rider ragdoll {(active ? "activated" : "deactivated")}", sampleNow: true);
        if (physics != lastRiderPhysics)
            Event($"event: rider ragdoll physics {(physics ? "started" : "ended")}", sampleNow: true);
        lastRiderActive = active;
        lastRiderPhysics = physics;

        var count = 0;
        var mountPhysics = false;
        foreach (var r in mountRagdolls)
        {
            if (r == null || !r.IsActive) continue;
            count++;
            mountPhysics |= r.PhysicsStarted;
        }
        if (count != lastMountRagdollCount)
            Event($"event: active mount ragdolls {lastMountRagdollCount} -> {count}", sampleNow: true);
        if (mountPhysics != lastMountRagdollPhysics)
            Event($"event: mount ragdoll physics {(mountPhysics ? "started" : "ended")}", sampleNow: true);
        lastMountRagdollCount = count;
        lastMountRagdollPhysics = mountPhysics;
    }

    private void WatchVisibility()
    {
        var global = GlobalVisibilitySignature();
        var player = ObjectVisibilitySignature(playerAddress, playerDrawCalls);
        var mount = ObjectVisibilitySignature(mountAddress, mountDrawCalls);
        if (global != lastGlobalVisibility && lastGlobalVisibility.Length > 0)
            Extra($"change global: {lastGlobalVisibility} -> {global}");
        if (player != lastPlayerVisibility && lastPlayerVisibility.Length > 0)
            Extra($"change player: {lastPlayerVisibility} -> {player} | {EyeDistances(playerAddress)}");
        if (mount != lastMountVisibility && lastMountVisibility.Length > 0)
            Extra($"change mount: {lastMountVisibility} -> {mount} | {EyeDistances(mountAddress)}");
        lastGlobalVisibility = global;
        lastPlayerVisibility = player;
        lastMountVisibility = mount;
    }

    private string GlobalVisibilitySignature()
    {
        var sb = new StringBuilder(96);
        sb.Append("mounted=").Append(B(condition[ConditionFlag.Mounted]))
          .Append(" pillion=").Append(B(condition[ConditionFlag.RidingPillion]))
          .Append(" flight=").Append(B(condition[ConditionFlag.InFlight]))
          .Append(" hook=").Append(activeCamera.ShouldDrawHookEnabled ? activeCamera.ShouldDrawForcing ? "forcing" : "passthrough" : "off");
        sb.Append(" keepVisible=").Append(B(activeCamera.KeepVisibleWanted))
          .Append(" cullBounds=").Append(activeCamera.CullingBounds is { } bounds
              ? bounds.Available ? bounds.Enabled ? "on" : "off" : "unavailable"
              : "none");
        var manager = GameCameraManager.Instance();
        if (manager != null && manager->Camera != null)
            sb.Append(" camMode=").Append(manager->Camera->ControlMode);
        return sb.ToString();
    }

    /// <summary>The values that decide whether an object is drawn, compact (compared every frame).</summary>
    private string ObjectVisibilitySignature(nint address, DrawCounter calls)
    {
        if (address == nint.Zero) return "none";
        var go = (GameObjectStruct*)address;
        var ch = (GameCharacter*)address;
        var sb = new StringBuilder(160);
        sb.Append("0x").Append(address.ToString("X"))
          .Append(" render=0x").Append(((ulong)go->RenderFlags).ToString("X"))
          .Append(" vis=").Append(go->Visibility)
          .Append(" alpha=").Append(F2(ch->Alpha))
          .Append(" sd=").Append(calls.LastText);
        var draw = go->DrawObject;
        if (draw == null) return sb.Append(" draw=null").ToString();
        sb.Append(" drawVis=").Append(B(draw->IsVisible))
          .Append(" drawFlags=0x").Append(draw->Flags.ToString("X"))
          .Append(" objFlags=0x").Append(draw->Object.ObjectFlags.ToString("X"));
        if (IsCharacterBase(draw))
        {
            var cb = (CharacterBase*)draw;
            sb.Append(" state=0x").Append(((ulong)cb->StateFlags).ToString("X"))
              .Append(" tDelta=").Append(F2(CbFloat(cb, 0x2A8)))
              .Append(" attach=").Append(cb->Attach.ExecuteType);
        }
        return sb.ToString();
    }

    private static bool IsCharacterBase(DrawObject* draw)
    {
        try { return draw->Object.GetObjectType() == ObjectType.CharacterBase; }
        catch { return false; }
    }

    // ---- The sample ----

    private void WriteSample(string label)
    {
        var lines = new List<string>(8);
        Section(lines, "head", () => HeadLine(label));
        Section(lines, "player", () => ObjectLine("player", playerAddress, playerDrawCalls.Take()));
        Section(lines, "mount", () => ObjectLine("mount", mountAddress, mountDrawCalls.Take()));
        Section(lines, "nearest", NearestMountLine);
        Section(lines, "attach", AttachLine);
        Section(lines, "rider-ragdoll", () => RagdollLine("rider ragdoll", riderSnap, playerAddress, rootWatch.LastA, ref lastRootReadsA, rootWatch.ReadsA, rootWatch.LastTicksA));
        Section(lines, "mount-ragdoll", () => RagdollLine("mount ragdoll", mountSnap, mountAddress, rootWatch.LastB, ref lastRootReadsB, rootWatch.ReadsB, rootWatch.LastTicksB));
        foreach (var line in lines)
            if (line.Length > 0) log.Info(Prefix + line);
    }

    private static void Section(List<string> lines, string name, Func<string> build)
    {
        try { lines.Add(build()); }
        catch (Exception ex) { lines.Add($"{name}: failed ({ex.GetType().Name}: {ex.Message})"); }
    }

    private string HeadLine(string label)
    {
        var sb = new StringBuilder(320);
        sb.Append("=== ").Append(label).Append(" === ").Append(GlobalVisibilitySignature())
          .Append(" mounting=").Append(B(condition[ConditionFlag.Mounting]));
        var manager = GameCameraManager.Instance();
        if (manager != null && manager->Camera != null)
        {
            var cam = manager->Camera;
            var eye = cam->CameraBase.SceneCamera.Object.Position;
            sb.Append(" | cam active=").Append(manager->ActiveCameraIndex)
              .Append(" firstPerson=").Append(B(cam->ControlMode is CameraControlMode.FirstPerson or CameraControlMode.LockonFirstPerson or CameraControlMode.FirstPersonUnk))
              .Append(" zoomMode=").Append(cam->ZoomMode)
              .Append(" dist=").Append(F2(cam->Distance)).Append(" interp=").Append(F2(cam->InterpDistance))
              .Append(" min=").Append(F2(cam->MinDistance)).Append(" max=").Append(F2(cam->MaxDistance))
              .Append(" eye=").Append(V(eye.X, eye.Y, eye.Z))
              .Append(" lookAt=").Append(V(cam->CameraBase.SceneCamera.LookAtVector.X, cam->CameraBase.SceneCamera.LookAtVector.Y, cam->CameraBase.SceneCamera.LookAtVector.Z));
        }
        sb.Append(" | shouldDraw hookOn=").Append(B(activeCamera.ShouldDrawHookEnabled))
          .Append(" forcing=").Append(B(activeCamera.ShouldDrawForcing))
          .Append(" otherCalls=").Append(Interlocked.Exchange(ref otherDrawCalls, 0));
        if (suppressedLines > 0)
        {
            sb.Append(" | suppressed extra lines=").Append(suppressedLines);
            suppressedLines = 0;
        }
        return sb.ToString();
    }

    private bool TryEye(out Vector3 eye)
    {
        eye = default;
        var manager = GameCameraManager.Instance();
        if (manager == null || manager->Camera == null) return false;
        var p = manager->Camera->CameraBase.SceneCamera.Object.Position;
        eye = new Vector3(p.X, p.Y, p.Z);
        return true;
    }

    private string EyeDistances(nint address)
    {
        if (address == nint.Zero || !TryEye(out var eye)) return "eye n/a";
        var go = (GameObjectStruct*)address;
        var sb = new StringBuilder(96);
        sb.Append("eye->pos=").Append(F2(Vector3.Distance(eye, Pos(go->Position.X, go->Position.Y, go->Position.Z))));
        var draw = go->DrawObject;
        if (draw != null)
        {
            sb.Append(" eye->draw=").Append(F2(Vector3.Distance(eye, Pos(draw->Object.Position.X, draw->Object.Position.Y, draw->Object.Position.Z))));
            if (TrySphere(draw, out var center, out var radius))
                sb.Append(" eye->sphereSurface=").Append(F2(Vector3.Distance(eye, center) - radius));
        }
        return sb.ToString();
    }

    private static bool TrySphere(DrawObject* draw, out Vector3 center, out float radius)
    {
        center = default;
        radius = 0;
        if (draw == null) return false;
        try
        {
            SphereBounds bounds;
            var result = draw->ComputeSphereBounds(&bounds);
            if (result == null) return false;
            var c = result->CenterPoint;
            center = new Vector3(c.X, c.Y, c.Z);
            radius = result->Radius;
            return true;
        }
        catch { return false; }
    }

    private string ObjectLine(string role, nint address, string drawCalls)
    {
        if (address == nint.Zero) return $"{role}: none";
        var go = (GameObjectStruct*)address;
        var ch = (GameCharacter*)address;
        var sb = new StringBuilder(640);
        var pos = Pos(go->Position.X, go->Position.Y, go->Position.Z);
        sb.Append(role).Append(": 0x").Append(address.ToString("X"))
          .Append(" kind=").Append(go->ObjectKind).Append(" idx=").Append(go->ObjectIndex)
          .Append(" hp=").Append(ch->Health).Append('/').Append(ch->MaxHealth)
          .Append(" mode=").Append(ch->Mode)
          .Append(" pos=").Append(V(pos))
          .Append(" hitbox=").Append(F2(go->HitboxRadius)).Append(" height=").Append(F2(go->Height))
          .Append(" render=0x").Append(((ulong)go->RenderFlags).ToString("X"))
          .Append(" vis=").Append(go->Visibility)
          .Append(" alpha=").Append(F2(ch->Alpha))
          .Append(" | shouldDraw ").Append(drawCalls);
        if (TryEye(out var eye)) sb.Append(" | eye->pos=").Append(F2(Vector3.Distance(eye, pos)));

        var draw = go->DrawObject;
        if (draw == null) return sb.Append(" | draw=null").ToString();
        var drawPos = Pos(draw->Object.Position.X, draw->Object.Position.Y, draw->Object.Position.Z);
        sb.Append(" | draw 0x").Append(((nint)draw).ToString("X"))
          .Append(" pos=").Append(V(drawPos))
          .Append(" rot=").Append(Q(draw->Object.Rotation.X, draw->Object.Rotation.Y, draw->Object.Rotation.Z, draw->Object.Rotation.W))
          .Append(" scale=").Append(V(draw->Object.Scale.X, draw->Object.Scale.Y, draw->Object.Scale.Z))
          .Append(" isVisible=").Append(B(draw->IsVisible))
          .Append(" flags=0x").Append(draw->Flags.ToString("X"))
          .Append(" objFlags=0x").Append(draw->Object.ObjectFlags.ToString("X"))
          .Append(" parent=0x").Append(((nint)draw->Object.ParentObject).ToString("X"));
        if (TryEye(out eye)) sb.Append(" eye->draw=").Append(F2(Vector3.Distance(eye, drawPos)));
        try { sb.Append(" transparency=").Append(F2(draw->GetTransparency())); } catch { sb.Append(" transparency=n/a"); }
        if (TrySphere(draw, out var center, out var radius))
        {
            sb.Append(" sphere=").Append(V(center)).Append(" r=").Append(F2(radius))
              .Append(" sphereCenter-pos=").Append(V(center - pos));
            if (TryEye(out eye)) sb.Append(" eye->sphereCenter=").Append(F2(Vector3.Distance(eye, center)))
                                  .Append(" eye->sphereSurface=").Append(F2(Vector3.Distance(eye, center) - radius));
        }
        // The culling sphere above is the one the game registered (after the keep-visible widening, when it ran); the
        // main-pass bit (Flags 0x08) is set when the draw object was submitted to the main pass in the last frame.
        sb.Append(" drawnMainPass=").Append(B((draw->Flags & 0x08) != 0));
        if (activeCamera.CullingBounds is { } cullingBounds)
        {
            sb.Append(" | ").Append(cullingBounds.TakeStats((nint)draw));
            // Does the registered (widened) sphere enclose the ragdoll? Its centre against the physics position of the
            // ragdoll's hip / spine bone (captured in the render hook).
            var snap = role == "player" ? riderSnap : role == "mount" ? mountSnap : null;
            if (snap is { Active: true, HasPhysicsOrigin: true } && cullingBounds.TryGetLastWidened((nint)draw, out var wc, out var wr))
            {
                var d = Vector3.Distance(wc, snap.PhysicsOrigin);
                sb.Append(" widenedCentre->").Append(snap.Bone).Append("Phys=").Append(F2(d))
                  .Append(" r=").Append(F2(wr)).Append(" encloses=").Append(B(d < wr));
            }
        }
        else
            sb.Append(" | bounds=none");

        if (!IsCharacterBase(draw)) return sb.Append(" (not a CharacterBase)").ToString();
        var cb = (CharacterBase*)draw;
        sb.Append(" state=0x").Append(((ulong)cb->StateFlags).ToString("X"))
          .Append(" tDelta=").Append(F2(CbFloat(cb, 0x2A8)))
          .Append(" scaleG=").Append(F2(CbFloat(cb, 0x2A0))).Append(" scaleM=").Append(F2(CbFloat(cb, 0x2A4)));
        var skel = cb->Skeleton;
        if (skel == null) return sb.Append(" skel=null").ToString();
        var root = SkeletonRoot(skel);
        sb.Append(" | skel pos=").Append(V(root.Position)).Append(" rot=").Append(Q(root.Rotation))
          .Append(" scale=").Append(V(root.Scale))
          .Append(" skel-draw=").Append(V(root.Position - drawPos))
          .Append(" skel-pos=").Append(V(root.Position - pos));
        if (TryEye(out eye)) sb.Append(" eye->skel=").Append(F2(Vector3.Distance(eye, root.Position)));
        return sb.ToString();
    }

    private string NearestMountLine()
    {
        if (playerAddress == nint.Zero) return string.Empty;
        var go = (GameObjectStruct*)playerAddress;
        var p = Pos(go->Position.X, go->Position.Y, go->Position.Z);
        nint best = nint.Zero;
        var bestDist = float.MaxValue;
        foreach (var obj in Core.Services.ObjectTable)
        {
            if (obj == null || obj.Address == nint.Zero) continue;
            if (obj.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Mount) continue;
            var d = Vector3.Distance(obj.Position, p);
            if (d < bestDist) { bestDist = d; best = obj.Address; }
        }
        if (best == nint.Zero) return mountAddress == nint.Zero ? string.Empty : "nearest Mount-kind object: none in the object table";
        if (best == mountAddress) return string.Empty;
        return $"nearest Mount-kind object 0x{best:X} at {F2(bestDist)} m differs from the player's own mount 0x{mountAddress:X} | " +
               ObjectLine("nearest", best, "n/a");
    }

    private string AttachLine()
    {
        if (playerDraw == nint.Zero) return "attach: no player draw object";
        var draw = (DrawObject*)playerDraw;
        if (!IsCharacterBase(draw)) return "attach: player draw object is not a CharacterBase";
        var cb = (CharacterBase*)draw;
        ref var attach = ref cb->Attach;
        var sb = new StringBuilder(480);
        sb.Append("attach: executeType=").Append(attach.ExecuteType).Append(" unk=").Append(*(int*)((byte*)cb + 0xD8 + 0x54))
          .Append(" target=0x").Append(((nint)attach.TargetSkeleton).ToString("X"))
          .Append(" ownerSkel=0x").Append(((nint)attach.OwnerSkeleton).ToString("X"))
          .Append(" count=").Append(attach.AttachmentCount);
        var target = attach.TargetSkeleton;
        if (target == null) return sb.ToString();
        var targetOwner = (nint)target->Owner;
        sb.Append(" targetOwner=0x").Append(targetOwner.ToString("X"))
          .Append(targetOwner == mountDraw && mountDraw != nint.Zero ? " (= mount draw)" : " (not the mount draw)");
        if (attach.AttachmentCount <= 0 || attach.SkeletonBoneAttachments == null) return sb.ToString();

        var att = attach.SkeletonBoneAttachments;
        var partIdx = att->BoneIndexMask.PartialSkeletonIdx;
        var boneIdx = att->BoneIndexMask.BoneIdx;
        var child = att->ChildTransform;
        var childT = new Vector3(child.Translation.X, child.Translation.Y, child.Translation.Z);
        var childR = new Quaternion(child.Rotation.X, child.Rotation.Y, child.Rotation.Z, child.Rotation.W);
        sb.Append(" bone=(part ").Append(partIdx).Append(", bone ").Append(boneIdx).Append(')')
          .Append(" child T=").Append(V(childT)).Append(" R=").Append(Q(childR))
          .Append(" S=").Append(V(child.Scale.X, child.Scale.Y, child.Scale.Z));

        if (partIdx >= target->PartialSkeletonCount || target->PartialSkeletons == null) return sb.Append(" saddle: partial out of range").ToString();
        var pose = target->PartialSkeletons[partIdx].GetHavokPose(0);
        if (pose == null || pose->ModelPose.Data == null || boneIdx >= pose->ModelPose.Length)
            return sb.Append(" saddle: pose unreadable").ToString();
        if (pose->Skeleton != null && boneIdx < pose->Skeleton->Bones.Length)
            sb.Append(" boneName=").Append(pose->Skeleton->Bones[boneIdx].Name.String);
        var tRoot = SkeletonRoot(target);
        ref var mt = ref pose->ModelPose.Data[boneIdx];
        var saddle = ToWorld(tRoot, new Vector3(mt.Translation.X, mt.Translation.Y, mt.Translation.Z));
        var saddleRot = Quaternion.Normalize(tRoot.Rotation * new Quaternion(mt.Rotation.X, mt.Rotation.Y, mt.Rotation.Z, mt.Rotation.W));
        var expected = saddle + Vector3.Transform(childT, saddleRot);
        sb.Append(" inSync=").Append(B(pose->ModelInSync != 0))
          .Append(" saddle=").Append(V(saddle)).Append(" saddleRot=").Append(Q(saddleRot))
          .Append(" saddle(x)child=").Append(V(expected));
        if (TryEye(out var eye)) sb.Append(" eye->saddle=").Append(F2(Vector3.Distance(eye, saddle)));
        if (cb->Skeleton != null)
        {
            var riderRoot = SkeletonRoot(cb->Skeleton);
            sb.Append(" riderSkel-saddle=").Append(V(riderRoot.Position - saddle))
              .Append(" riderSkel-saddle(x)child=").Append(V(riderRoot.Position - expected));
        }
        return sb.ToString();
    }

    private string RagdollLine(string role, RagdollSnapshot snap, nint address, RootTransform hostRoot,
        ref int lastReads, int reads, long lastReadTicks)
    {
        var readsSince = reads - lastReads;
        lastReads = reads;
        if (!snap.Active)
            return snap.Error != null ? $"{role}: inactive (last capture error {snap.Error})" : string.Empty;
        var sb = new StringBuilder(720);
        sb.Append(role).Append(": target=0x").Append(snap.Target.ToString("X"))
          .Append(snap.Target == address ? "" : $" (not the watched object 0x{address:X})")
          .Append(" physics=").Append(B(snap.Physics))
          .Append(" captured ").Append(Environment.TickCount64 - snap.Ticks).Append(" ms ago");
        if (snap.Error != null) sb.Append(" error=").Append(snap.Error);
        sb.Append(" | libRoot pos=").Append(V(snap.LibRoot.Position)).Append(" rot=").Append(Q(snap.LibRoot.Rotation))
          .Append(" scale=").Append(V(snap.LibRoot.Scale))
          .Append(" | hostLastRead pos=").Append(V(hostRoot.Position)).Append(" rot=").Append(Q(hostRoot.Rotation))
          .Append(" reads=").Append(readsSince).Append(" lastRead ").Append(Environment.TickCount64 - lastReadTicks).Append(" ms ago")
          .Append(" | skelAtPose pos=").Append(V(snap.SkelAtPose.Position)).Append(" rot=").Append(Q(snap.SkelAtPose.Rotation))
          .Append(" libRoot-skelAtPose=").Append(V(snap.LibRoot.Position - snap.SkelAtPose.Position));

        // The same skeleton now (framework tick, after the game drew the previous frame).
        RootTransform? skelNow = null;
        Vector3? hipNow = null;
        if (address != nint.Zero)
        {
            var go = (GameObjectStruct*)address;
            var draw = go->DrawObject;
            if (draw != null && IsCharacterBase(draw) && ((CharacterBase*)draw)->Skeleton != null)
            {
                var skel = ((CharacterBase*)draw)->Skeleton;
                skelNow = SkeletonRoot(skel);
                if (snap.Bone != null && TryModelBone(skel, snap.Bone, out var model, out _))
                    hipNow = ToWorld(skelNow.Value, model);
            }
        }
        if (skelNow is { } now)
            sb.Append(" | skelNow pos=").Append(V(now.Position)).Append(" rot=").Append(Q(now.Rotation))
              .Append(" libRoot-skelNow=").Append(V(snap.LibRoot.Position - now.Position));

        sb.Append(" | bone=").Append(snap.Bone ?? "none").Append(" ground=").Append(F2(snap.GroundY))
          .Append(" realGround=").Append(F2(snap.RealGroundY));
        if (snap.HasPhysicsOrigin)
            sb.Append(" phys=").Append(V(snap.PhysicsOrigin)).Append(" (above ground ").Append(F2(snap.PhysicsOrigin.Y - snap.GroundY)).Append(')');
        if (snap.HasBodyCenter) sb.Append(" bodyCenter=").Append(V(snap.BodyCenter));
        if (snap.HasModel)
        {
            sb.Append(" libRoot(x)model=").Append(V(snap.LibModelWorld))
              .Append(" renderedAtPose=").Append(V(snap.RenderedAtPose))
              .Append(" (above ground ").Append(F2(snap.RenderedAtPose.Y - snap.GroundY)).Append(')');
            if (snap.HasPhysicsOrigin)
                sb.Append(" phys-renderedAtPose=").Append(V(snap.PhysicsOrigin - snap.RenderedAtPose));
        }
        if (hipNow is { } h)
        {
            sb.Append(" renderedNow=").Append(V(h)).Append(" (above ground ").Append(F2(h.Y - snap.GroundY)).Append(')');
            if (snap.HasPhysicsOrigin) sb.Append(" phys-renderedNow=").Append(V(snap.PhysicsOrigin - h));
        }
        return sb.ToString();
    }

    // ---- Ragdoll capture (render thread) ----

    private sealed class RagdollSnapshot
    {
        public bool Active;
        public bool Physics;
        public nint Target;
        public long Ticks;
        public string? Error;
        public RootTransform LibRoot;
        public RootTransform SkelAtPose;
        public float GroundY;
        public float RealGroundY;
        public string? Bone;
        public bool HasPhysicsOrigin;
        public Vector3 PhysicsOrigin;
        public bool HasBodyCenter;
        public Vector3 BodyCenter;
        public bool HasModel;
        public Vector3 LibModelWorld;
        public Vector3 RenderedAtPose;
    }

    private static FieldInfo? ctxField, groundField, rootPosField, rootRotField, rootScaleField, groundYField, realGroundYField;
    private static MethodInfo? boneOriginMethod;

    private static void ResolveReflection(object ragdoll)
    {
        if (ctxField != null) return;
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var type = typeof(Ragdoll);
        ctxField = type.GetField("ctx", Any) ?? throw new MissingFieldException("Ragdoll.ctx");
        groundField = type.GetField("ground", Any);
        var ctxType = ctxField.FieldType;
        rootPosField = ctxType.GetField("RootPosition", Any);
        rootRotField = ctxType.GetField("RootRotation", Any);
        rootScaleField = ctxType.GetField("RootScale", Any);
        boneOriginMethod = ctxType.GetMethod("TryGetBoneOriginPosition", Any);
        if (groundField != null)
        {
            groundYField = groundField.FieldType.GetField("GroundY", Any);
            realGroundYField = groundField.FieldType.GetField("RealGroundY", Any);
        }
    }

    private void CaptureRagdoll(RagdollController? ragdoll, RagdollSnapshot snap, string[] boneCandidates)
    {
        if (ragdoll == null || !ragdoll.IsActive)
        {
            snap.Active = false;
            return;
        }
        snap.Error = null;
        snap.Active = true;
        snap.Physics = ragdoll.PhysicsStarted;
        snap.Target = ragdoll.TargetCharacterAddress;
        snap.Ticks = Environment.TickCount64;

        ResolveReflection(ragdoll);
        var ctx = ctxField!.GetValue(ragdoll);
        if (ctx != null)
        {
            snap.LibRoot = new RootTransform(
                rootPosField?.GetValue(ctx) is Vector3 p ? p : default,
                rootRotField?.GetValue(ctx) is Quaternion q ? q : default,
                rootScaleField?.GetValue(ctx) is Vector3 s ? s : default);
        }
        var ground = groundField?.GetValue(ragdoll);
        if (ground != null)
        {
            snap.GroundY = groundYField?.GetValue(ground) is float g ? g : float.NaN;
            snap.RealGroundY = realGroundYField?.GetValue(ground) is float rg ? rg : float.NaN;
        }

        // The bone: the first candidate with a physics body.
        snap.Bone = null;
        snap.HasPhysicsOrigin = false;
        if (ctx != null && boneOriginMethod != null)
        {
            foreach (var name in boneCandidates)
            {
                var args = new object?[] { name, null };
                if (boneOriginMethod.Invoke(ctx, args) is true && args[1] is Vector3 origin)
                {
                    snap.Bone = name;
                    snap.HasPhysicsOrigin = true;
                    snap.PhysicsOrigin = origin;
                    break;
                }
            }
        }
        snap.Bone ??= boneCandidates[0];

        // The body's centre, through the library's extension context (read-only).
        snap.HasBodyCenter = false;
        var ext = ragdoll.ExtensionContext;
        var sim = ext.Simulation;
        if (sim != null)
        {
            for (var i = 0; i < ext.BoneCount; i++)
            {
                var bone = ext.GetBone(i);
                if (bone.Name != snap.Bone) continue;
                if (sim.Bodies.BodyExists(bone.BodyHandle))
                {
                    var pose = sim.Bodies.GetBodyReference(bone.BodyHandle).Pose;
                    snap.BodyCenter = pose.Position;
                    snap.HasBodyCenter = true;
                }
                break;
            }
        }

        // The skeleton as it stands now, after this frame's write-back, and the bone in it.
        snap.HasModel = false;
        var go = (GameObjectStruct*)snap.Target;
        if (snap.Target == nint.Zero || go->DrawObject == null || !IsCharacterBase(go->DrawObject)) return;
        var skel = ((CharacterBase*)go->DrawObject)->Skeleton;
        if (skel == null) return;
        snap.SkelAtPose = SkeletonRoot(skel);
        if (TryModelBone(skel, snap.Bone, out var model, out _))
        {
            snap.HasModel = true;
            snap.LibModelWorld = ToWorld(snap.LibRoot, model);
            snap.RenderedAtPose = ToWorld(snap.SkelAtPose, model);
        }
    }

    // ---- Skeleton reads ----

    private static RootTransform SkeletonRoot(RenderSkeleton* skel) => new(
        new Vector3(skel->Transform.Position.X, skel->Transform.Position.Y, skel->Transform.Position.Z),
        new Quaternion(skel->Transform.Rotation.X, skel->Transform.Rotation.Y, skel->Transform.Rotation.Z, skel->Transform.Rotation.W),
        new Vector3(skel->Transform.Scale.X, skel->Transform.Scale.Y, skel->Transform.Scale.Z));

    private static Vector3 ToWorld(RootTransform root, Vector3 model)
    {
        var scale = root.Scale == Vector3.Zero ? Vector3.One : root.Scale;
        return root.Position + Vector3.Transform(model * scale, root.Rotation);
    }

    /// <summary>A bone's model-space translation from partial 0's pose, as the game holds it (no sync).</summary>
    private bool TryModelBone(RenderSkeleton* skel, string boneName, out Vector3 model, out bool inSync)
    {
        model = default;
        inSync = false;
        if (skel->PartialSkeletonCount < 1 || skel->PartialSkeletons == null) return false;
        HkaPose* pose = skel->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null || pose->ModelPose.Data == null) return false;
        var key = ((nint)pose->Skeleton, boneName);
        if (!boneIndexCache.TryGetValue(key, out var idx))
        {
            idx = -1;
            var names = pose->Skeleton->Bones;
            for (var i = 0; i < names.Length; i++)
            {
                if (names[i].Name.String == boneName) { idx = i; break; }
            }
            if (boneIndexCache.Count > 64) boneIndexCache.Clear();
            boneIndexCache[key] = idx;
        }
        if (idx < 0 || idx >= pose->ModelPose.Length) return false;
        ref var t = ref pose->ModelPose.Data[idx];
        model = new Vector3(t.Translation.X, t.Translation.Y, t.Translation.Z);
        inSync = pose->ModelInSync != 0;
        return true;
    }

    // ---- Lines outside the sample ----

    private void Event(string text, bool sampleNow)
    {
        Extra(text);
        if (sampleNow) nextSampleTicks = 0;
    }

    private void Extra(string text)
    {
        if (budgetUsed >= MaxExtraLinesPerSecond)
        {
            suppressedLines++;
            return;
        }
        budgetUsed++;
        log.Info(Prefix + text);
    }

    // ---- ShouldDrawGameObject calls of one object ----

    private sealed class DrawCounter
    {
        private int calls, drawn, hidden, forced;
        private volatile int last = -1;   // -1 none yet, 0 hidden, 1 drawn
        private volatile bool lastForced;

        public void Note(bool result, bool wasForced)
        {
            Interlocked.Increment(ref calls);
            if (result) Interlocked.Increment(ref drawn); else Interlocked.Increment(ref hidden);
            if (wasForced) Interlocked.Increment(ref forced);
            last = result ? 1 : 0;
            lastForced = wasForced;
        }

        /// <summary>The last answer (compared every frame).</summary>
        public string LastText => last < 0 ? "-" : (last == 1 ? "draw" : "HIDE") + (lastForced ? "(forced)" : "");

        /// <summary>The counts since the last call, and resets them.</summary>
        public string Take()
        {
            var c = Interlocked.Exchange(ref calls, 0);
            var d = Interlocked.Exchange(ref drawn, 0);
            var h = Interlocked.Exchange(ref hidden, 0);
            var f = Interlocked.Exchange(ref forced, 0);
            return $"calls={c} draw={d} hide={h} forced={f} last={LastText}";
        }
    }

    // ---- Formatting ----

    // CharacterBase fields ClientStructs keeps private: TransparencyDelta 0x2A8, GlobalScale 0x2A0, ModelScale 0x2A4.
    private static float CbFloat(CharacterBase* cb, int offset) => *(float*)((byte*)cb + offset);
    private static Vector3 Pos(float x, float y, float z) => new(x, y, z);
    private static string B(bool value) => value ? "1" : "0";
    private static string F1(float value) => value.ToString("F1", CultureInfo.InvariantCulture);
    private static string F2(float value) => value.ToString("F2", CultureInfo.InvariantCulture);
    private static string F3(float value) => value.ToString("F3", CultureInfo.InvariantCulture);
    private static string V(Vector3 v) => $"({F3(v.X)},{F3(v.Y)},{F3(v.Z)})";
    private static string V(float x, float y, float z) => V(new Vector3(x, y, z));
    private static string Q(Quaternion q) => $"({F3(q.X)},{F3(q.Y)},{F3(q.Z)},{F3(q.W)})";
    private static string Q(float x, float y, float z, float w) => Q(new Quaternion(x, y, z, w));
}
