// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using System.Threading;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace CombatSimulator.Camera;

/// <summary>
/// Keep-visible, second gate: the view-frustum culling of a character draw object. The game culls a character by
/// one bounding sphere (CharacterBase +0x1E0; <c>DrawObject.ComputeSphereBounds</c> returns it), which it computes
/// every frame from the render skeleton's root (CharacterBase vf5 → this function; when it reports a change, vf5
/// calls vf6 <c>UpdateCulling</c>, which registers the sphere with the culling manager). A body whose bones are drawn
/// away from the root falls out of that sphere: after a mounted death the rider's root stays at the saddle (the attach,
/// <c>Attach.ExecuteType == 3</c>, rewrites it), the ragdoll lies on the ground 3 m below, and a camera framing the body
/// puts the saddle-height sphere outside the view, so the body is not drawn although <c>ShouldDrawGameObject</c>
/// answered "draw" (the draw object's "submitted to the main pass" bit, <c>DrawObject.Flags</c> 0x08, stays clear).
/// <para>
/// While enabled, for the watched draw objects (the local player's and their mount's) the hook lets the game compute
/// its sphere, then widens it to also enclose the bones as the plugin last drew them (root × model pose captured in
/// <see cref="CaptureDrawnPose"/> after every bone writer, the ragdoll's write-back included, i.e. the previous frame:
/// the bounds function itself runs before the ragdoll writes, when the skeleton still holds the saddle pose; plus a
/// margin for the mesh around the bones) and reports a change, so the game registers the widened sphere. Culling still runs, only
/// with bounds that contain the body. Nothing needs undoing: the game recomputes the sphere from the skeleton every
/// frame, so once the hook stops widening, the next frame's own sphere replaces ours and is registered again.
/// Client render state only; nothing is sent to the server.
/// </para>
/// </summary>
public sealed unsafe class CullingBoundsKeepVisible : IDisposable
{
    // CharacterBase's bounding-sphere update (vf5 calls it; returns true when +0x1E0 changed). Game version of 2026-11:
    // ffxiv_dx11.exe+0x43CB80. Starts by reading the skeleton (+0xA0) and its root-bone index (+0x1DC).
    private const string UpdateBoundsSignature =
        "4C 8B DC 49 89 7B 18 55 49 8D 6B A1 48 81 EC 00 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 45 27 " +
        "48 8B F9 48 8B 89 A0 00 00 00 48 85 C9 0F 84 ?? ?? ?? ?? 44 0F B7 87 DC 01 00 00";

    /// <summary>CharacterBase: the culling sphere (centre x, y, z, radius).</summary>
    private const int SphereOffset = 0x1E0;
    /// <summary>Mesh around the bones (limbs, hair, clothes beyond the bone positions), metres.</summary>
    private const float BoneMargin = 0.6f;
    /// <summary>Widen only when the bones reach this far outside the game's sphere, metres.</summary>
    private const float MinGrowth = 0.02f;
    private const int MaxBones = 512;

    private delegate byte UpdateBoundsDelegate(CharacterBase* characterBase);

    private readonly IPluginLog log;
    private readonly Hook<UpdateBoundsDelegate>? hook;
    private bool enabled;

    // Written on the framework thread, read by the detour (the game's scene update).
    private nint targetA;
    private nint targetB;
    private readonly Watch watchA = new();
    private readonly Watch watchB = new();

    /// <summary>The sphere around the bones as the plugin last drew them (captured after every bone writer, the
    /// ragdoll's write-back included). The bounds function runs earlier in the frame, when the skeleton still holds
    /// the animation pose (for a rider: the saddle pose), so it uses this capture from the previous frame.</summary>
    private sealed record Drawn(nint Draw, Vector3 Center, float Radius, long Ticks);
    private Drawn? drawnA;
    private Drawn? drawnB;
    /// <summary>A capture older than this is not used (the pose writers stopped, or the object changed).</summary>
    private const long MaxCaptureAgeMs = 250;
    private volatile bool disposed;

    public CullingBoundsKeepVisible(IGameInteropProvider gameInterop, ISigScanner sigScanner, IPluginLog log)
    {
        this.log = log;
        try
        {
            if (sigScanner.TryScanText(UpdateBoundsSignature, out var address) && address != nint.Zero)
            {
                hook = gameInterop.HookFromAddress<UpdateBoundsDelegate>(address, Detour);
                log.Info($"ActiveCamera: culling-bounds hook ready at 0x{address:X}");
            }
            else
            {
                log.Warning("ActiveCamera: culling-bounds function not found; a body drawn away from its skeleton root can still be culled");
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "ActiveCamera: failed to create the culling-bounds hook");
        }
    }

    /// <summary>True when the game function was found.</summary>
    public bool Available => hook != null;

    /// <summary>True while the hook is on (keep-visible wanted).</summary>
    public bool Enabled => enabled;

    /// <summary>Framework thread, every frame: on while <paramref name="want"/>, for these two draw objects (zero for none).</summary>
    public void Update(bool want, nint drawA, nint drawB)
    {
        if (hook == null) return;
        Volatile.Write(ref targetA, want ? drawA : nint.Zero);
        Volatile.Write(ref targetB, want ? drawB : nint.Zero);
        if (want && !enabled)
        {
            hook.Enable();
            enabled = true;
            log.Info("ActiveCamera: culling-bounds hook enabled");
        }
        else if (!want && enabled)
        {
            hook.Disable();
            enabled = false;
            log.Info("ActiveCamera: culling-bounds hook disabled");
        }
    }

    /// <summary>Read-only diagnostic (Camera/MountProbe.cs): what the hook did for a draw object since the last call.</summary>
    public string TakeStats(nint draw)
    {
        if (hook == null) return "bounds=unavailable";
        var watch = draw != nint.Zero && draw == Volatile.Read(ref targetA) ? watchA
            : draw != nint.Zero && draw == Volatile.Read(ref targetB) ? watchB : null;
        if (watch == null) return enabled ? "bounds=on(not watched)" : "bounds=off";
        return watch.Take();
    }

    private byte Detour(CharacterBase* characterBase)
    {
        var changed = hook!.Original(characterBase);
        var address = (nint)characterBase;
        if (address == nint.Zero) return changed;
        var watch = address == Volatile.Read(ref targetA) ? watchA
            : address == Volatile.Read(ref targetB) ? watchB : null;
        if (watch == null) return changed;
        try
        {
            var sphere = (float*)((byte*)characterBase + SphereOffset);
            var gameCenter = new Vector3(sphere[0], sphere[1], sphere[2]);
            var gameRadius = sphere[3];
            var drawn = Volatile.Read(ref watch == watchA ? ref drawnA : ref drawnB);
            Vector3 boneCenter;
            float boneRadius;
            if (drawn != null && drawn.Draw == address && Environment.TickCount64 - drawn.Ticks <= MaxCaptureAgeMs)
            {
                boneCenter = drawn.Center;
                boneRadius = drawn.Radius;
            }
            else if (!TryBoneSphere(characterBase, out boneCenter, out boneRadius))
            {
                watch.Note(false, gameCenter, gameRadius, default, 0);
                return changed;
            }
            Union(gameCenter, gameRadius, boneCenter, boneRadius, out var center, out var radius);
            if (!float.IsFinite(gameRadius) || radius <= gameRadius + MinGrowth)
            {
                watch.Note(false, gameCenter, gameRadius, center, radius);
                return changed;
            }
            sphere[0] = center.X;
            sphere[1] = center.Y;
            sphere[2] = center.Z;
            sphere[3] = radius;
            watch.Note(true, gameCenter, gameRadius, center, radius);
            return 1; // changed: vf5 now registers the widened sphere (UpdateCulling)
        }
        catch
        {
            return changed;
        }
    }

    /// <summary>The sphere around the bones of the main skeleton as they are drawn now (root × model pose), plus the margin.</summary>
    private static bool TryBoneSphere(CharacterBase* characterBase, out Vector3 center, out float radius)
    {
        center = default;
        radius = 0;
        var skeleton = characterBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount < 1 || skeleton->PartialSkeletons == null) return false;
        var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->ModelPose.Data == null) return false;
        var count = Math.Min(pose->ModelPose.Length, MaxBones);
        if (count <= 0) return false;

        var t = skeleton->Transform;
        var rootPosition = new Vector3(t.Position.X, t.Position.Y, t.Position.Z);
        var rootRotation = new Quaternion(t.Rotation.X, t.Rotation.Y, t.Rotation.Z, t.Rotation.W);
        var rootScale = new Vector3(t.Scale.X, t.Scale.Y, t.Scale.Z);
        if (!Finite(rootPosition) || !Finite(rootScale) || rootRotation.LengthSquared() < 1e-6f) return false;
        rootRotation = Quaternion.Normalize(rootRotation);

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        var any = false;
        for (var i = 0; i < count; i++)
        {
            ref var bone = ref pose->ModelPose.Data[i];
            var model = new Vector3(bone.Translation.X, bone.Translation.Y, bone.Translation.Z);
            if (!Finite(model)) continue;
            var world = rootPosition + Vector3.Transform(model * rootScale, rootRotation);
            if (!Finite(world)) continue;
            min = Vector3.Min(min, world);
            max = Vector3.Max(max, world);
            any = true;
        }
        if (!any) return false;
        center = (min + max) * 0.5f;
        radius = (max - min).Length() * 0.5f + BoneMargin;
        return Finite(center) && float.IsFinite(radius);
    }

    /// <summary>The smallest sphere enclosing both.</summary>
    private static void Union(Vector3 c1, float r1, Vector3 c2, float r2, out Vector3 center, out float radius)
    {
        var d = Vector3.Distance(c1, c2);
        if (d + r2 <= r1) { center = c1; radius = r1; return; }
        if (d + r1 <= r2) { center = c2; radius = r2; return; }
        radius = (d + r1 + r2) * 0.5f;
        center = d > 1e-6f ? c1 + (c2 - c1) * ((radius - r1) / d) : c1;
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>BoneTransformService.OnPosePrepared (render thread, after every bone writer): remember the sphere around
    /// the bones as they are drawn this frame, for the watched draw objects.</summary>
    public void CaptureDrawnPose()
    {
        if (disposed || !enabled) return;
        try
        {
            // A pointer kept from the framework update can be freed by now (the mount despawns on
            // dismount or revive) and touching it crashed the game, so only a draw object that the live
            // player or mount still holds is read.
            ResolveLocalDraws(out var playerDraw, out var mountDraw);
            var a = Volatile.Read(ref targetA);
            var b = Volatile.Read(ref targetB);
            Capture(a != nint.Zero && (a == playerDraw || a == mountDraw) ? a : nint.Zero, ref drawnA);
            Capture(b != nint.Zero && (b == playerDraw || b == mountDraw) ? b : nint.Zero, ref drawnB);
        }
        catch
        {
        }
    }

    /// <summary>The local player's draw object and their mount's, read from the live game objects (zero for none).</summary>
    public static void ResolveLocalDraws(out nint playerDraw, out nint mountDraw)
    {
        playerDraw = nint.Zero;
        mountDraw = nint.Zero;
        if (CombatSimulator.Core.Services.ObjectTable.LocalPlayer is not { } player || player.Address == nint.Zero)
            return;
        var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)player.Address;
        playerDraw = (nint)((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)character)->DrawObject;
        var mount = character->Mount.MountObject;
        if (mount != null)
            mountDraw = (nint)((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)mount)->DrawObject;
    }

    private static void Capture(nint draw, ref Drawn? slot)
    {
        if (draw == nint.Zero) { Volatile.Write(ref slot, null); return; }
        var obj = (DrawObject*)draw;
        if (obj->Object.GetObjectType() != ObjectType.CharacterBase) { Volatile.Write(ref slot, null); return; }
        if (TryBoneSphere((CharacterBase*)draw, out var center, out var radius))
            Volatile.Write(ref slot, new Drawn(draw, center, radius, Environment.TickCount64));
    }

    /// <summary>Read-only diagnostic: the sphere the hook last registered for a draw object (false when it did not widen).</summary>
    public bool TryGetLastWidened(nint draw, out Vector3 center, out float radius)
    {
        center = default;
        radius = 0;
        var watch = draw != nint.Zero && draw == Volatile.Read(ref targetA) ? watchA
            : draw != nint.Zero && draw == Volatile.Read(ref targetB) ? watchB : null;
        return watch != null && watch.TryLast(out center, out radius);
    }

    public void Dispose()
    {
        disposed = true;
        hook?.Dispose();
        enabled = false;
    }

    /// <summary>Calls and widenings of one watched draw object (written by the detour, read by the probe).</summary>
    private sealed class Watch
    {
        private int calls, widened;
        private Vector3 gameCenter, center;
        private float gameRadius, radius;
        private volatile bool lastWidened;

        public void Note(bool didWiden, Vector3 game, float gameR, Vector3 result, float resultR)
        {
            Interlocked.Increment(ref calls);
            if (didWiden) Interlocked.Increment(ref widened);
            gameCenter = game;
            gameRadius = gameR;
            center = result;
            radius = resultR;
            lastWidened = didWiden;
        }

        public bool TryLast(out Vector3 c, out float r)
        {
            c = center;
            r = radius;
            return lastWidened;
        }

        public string Take()
        {
            var c = Interlocked.Exchange(ref calls, 0);
            var w = Interlocked.Exchange(ref widened, 0);
            static string V(Vector3 v) => FormattableString.Invariant($"({v.X:F3},{v.Y:F3},{v.Z:F3})");
            return FormattableString.Invariant(
                $"bounds calls={c} widened={w} last={(lastWidened ? "WIDENED" : "game")} gameSphere={V(gameCenter)} r={gameRadius:F2} withBones={V(center)} r={radius:F2}");
        }
    }
}
