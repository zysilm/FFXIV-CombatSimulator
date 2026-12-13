// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Camera;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace CombatSimulator.Npcs;

/// <summary>
/// Enemy Control's "Drag control" switch (docs/ENEMY_CONTROL_GRAB.md §5; may be on together with On death: Control
/// killer: a left press over a ragdoll grabs it, any other left press is left to the game — Enemy Control's own grab is a
/// key, never the mouse). While it is on and the battle is lost with
/// you down, every body that is simulating (yours, enemies', allies') can be taken with the left mouse button and
/// dragged: the body part under the cursor is found by an exact ray test against the bodies' collision shapes, held at
/// the point the ray met, and pulled towards the cursor by the library's grab servo (Npcs/DragControlPhysics.cs); the
/// wheel moves it nearer or farther while held; letting go drops it.
///
/// The mouse is taken from the game only over a body: a small invisible ImGui window sits under the cursor while it is
/// over one (and covers the screen while a body is held), created at the back of ImGui's window order so any other
/// window above the cursor keeps the click. ImGui taking the mouse is what keeps the click from the game's targeting and
/// camera (as the grab anchor picker does). Everything runs in the draw callback, on the thread that steps the bodies.
/// </summary>
internal sealed class DragControlController
{
    /// <summary>How far from the camera a body can be taken (m).</summary>
    private const float MaxPickDistance = 60f;
    /// <summary>Half the side of the window under the cursor while it is over a body (px).</summary>
    private const float CatcherHalfSize = 24f;
    /// <summary>The screen offset of the two extra rays read at the press (px).</summary>
    private const float PressRayStep = 40f;

    private const ImGuiWindowFlags CatcherFlags =
        ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoFocusOnAppearing;

    private readonly Func<bool> enabled;
    private readonly Func<IReadOnlyList<RagdollController>> ragdolls;
    private readonly Func<Ragdoll, bool> isPlayerBody;
    private readonly IGameGui gameGui;
    private readonly IPluginLog log;

    private DragControlGrab? held;
    private DragControlPlane? plane;
    private float heldSeconds;
    private float heldTopSpeed;
    private float heldMaxLead;

    public DragControlController(Func<bool> enabled, Func<IReadOnlyList<RagdollController>> ragdolls,
        Func<Ragdoll, bool> isPlayerBody, IGameGui gameGui, IPluginLog log)
    {
        this.enabled = enabled;
        this.ragdolls = ragdolls;
        this.isPlayerBody = isPlayerBody;
        this.gameGui = gameGui;
        this.log = log;
    }

    public bool IsHolding => held != null;

    /// <summary>Once per ImGui frame.</summary>
    public void Draw()
    {
        if (!enabled())
        {
            Release("drag control ended");
            return;
        }

        var io = ImGui.GetIO();
        if (held != null)
        {
            DrawHeld(io);
            return;
        }

        if (!ScreenRay.TryGet(gameGui, io.MousePos, io.DisplaySize, out var origin, out var direction, out _) ||
            !DragControlPicker.TryPick(ragdolls(), origin, direction, MaxPickDistance, out var hit))
            return;

        ImGui.SetNextWindowPos(io.MousePos - new Vector2(CatcherHalfSize));
        ImGui.SetNextWindowSize(new Vector2(CatcherHalfSize * 2f));
        if (ImGui.Begin("##DragControlCatcher", CatcherFlags))
        {
            // Hovered only when no other window is above the cursor: this one is always at the back.
            if (ImGui.IsWindowHovered())
            {
                DrawMarker(hit.Point, new Vector4(1f, 0.85f, 0.35f, 0.95f), 4f);
                if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    Start(hit, origin, direction, io);
            }
        }
        ImGui.End();
    }

    private void Start(DragControlHit hit, Vector3 origin, Vector3 direction, ImGuiIOPtr io)
    {
        var view = GameCameraView.TryRead(out var camera) ? camera.Forward : direction;
        var mouse = io.MousePos;
        if (!ScreenRay.TryGet(gameGui, mouse + new Vector2(PressRayStep, 0f), io.DisplaySize, out var xOrigin, out var xDir, out _) ||
            !ScreenRay.TryGet(gameGui, mouse + new Vector2(0f, PressRayStep), io.DisplaySize, out var yOrigin, out var yDir, out _) ||
            !DragControlPlane.TryCreate(hit.Point, view, mouse, origin, direction, PressRayStep, xOrigin, xDir, PressRayStep, yOrigin, yDir, out var newPlane))
        {
            log.Info("DragControl: no drag plane for this press (camera rays did not resolve).");
            return;
        }

        var grab = DragControlGrab.TryStart(hit);
        if (grab == null)
        {
            log.Info($"DragControl: the body refused a hold on '{hit.Bone}'.");
            return;
        }
        held = grab;
        plane = newPlane;
        heldSeconds = 0f;
        heldTopSpeed = 0f;
        heldMaxLead = 0f;
        log.Info($"DragControl: holding '{hit.Bone}' of {(isPlayerBody(hit.Ragdoll) ? "your body" : "another body")} " +
                 $"at ({hit.Point.X:F2},{hit.Point.Y:F2},{hit.Point.Z:F2}), {hit.Distance:F1} m along the ray.");
    }

    private void DrawHeld(ImGuiIOPtr io)
    {
        var grab = held!;
        if (!grab.Valid)
        {
            Release("the body is gone");
            return;
        }
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            Release("released");
            return;
        }

        // The whole screen while held: the press began on this window, so ImGui keeps the mouse until the button is up;
        // the window only has to exist for the wheel to come here instead of to the camera.
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(io.DisplaySize);
        ImGui.Begin("##DragControlCatcher", CatcherFlags);
        ImGui.End();

        if (io.MouseWheel != 0f) plane!.Scroll(io.MouseWheel);
        var dt = Math.Clamp(io.DeltaTime, 0f, 0.1f);
        var desired = plane!.PointAt(io.MousePos);
        var heldPoint = grab.HeldPoint;
        var target = DragControlTarget.Step(grab.Target, desired, heldPoint, dt);
        grab.SetTarget(target);

        heldSeconds += dt;
        heldTopSpeed = MathF.Max(heldTopSpeed, grab.TopSpeed());
        heldMaxLead = MathF.Max(heldMaxLead, Vector3.Distance(target, heldPoint));
        DrawMarker(heldPoint, new Vector4(1f, 0.6f, 0.2f, 0.95f), 5f);
    }

    /// <summary>Lets go of a held body (button up, option off, battle over, reset, zone change, body gone).</summary>
    public void Release(string why)
    {
        if (held == null) return;
        var grab = held;
        var moved = grab.Valid ? Vector3.Distance(grab.CaughtAt, grab.HeldPoint) : 0f;
        grab.Release();
        held = null;
        plane = null;
        log.Info($"DragControl: let go of '{grab.Bone}' ({why}) after {heldSeconds:F1} s; the held point moved {moved:F2} m, " +
                 $"top body speed {heldTopSpeed:F1} m/s, target lead up to {heldMaxLead:F2} m.");
    }

    private void DrawMarker(Vector3 world, Vector4 color, float radius)
    {
        if (!gameGui.WorldToScreen(world, out var screen)) return;
        var draw = ImGui.GetForegroundDrawList();
        draw.AddCircleFilled(screen, radius, ImGui.GetColorU32(color));
        draw.AddCircle(screen, radius + 2.5f, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.7f)), 16, 1.5f);
    }
}
