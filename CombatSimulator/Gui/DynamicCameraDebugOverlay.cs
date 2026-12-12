// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using CombatSimulator.Camera;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using GameCameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;

namespace CombatSimulator.Gui;

/// <summary>
/// Directed combat framing and measured camera diagnostics.
/// </summary>
public sealed unsafe class DynamicCameraDebugOverlay
{
    private readonly DynamicCameraController dynamicCam;
    private readonly IGameGui gameGui;
    private readonly IDynamicCameraDebugSettings config;

    public DynamicCameraDebugOverlay(DynamicCameraController dynamicCam, IGameGui gameGui, IDynamicCameraDebugSettings config)
    {
        this.dynamicCam = dynamicCam;
        this.gameGui = gameGui;
        this.config = config;
    }

    public void Draw()
    {
        if (!config.DynCamDebugOverlay || !config.EnableDynamicCamera)
            return;

        var io = ImGui.GetIO();
        var screen = io.DisplaySize;
        if (screen.X < 1f || screen.Y < 1f)
            return;

        var haveView = GameCameraView.TryRead(out var view);

        DrawReadout(screen, haveView, in view);
    }

    private void DrawReadout(Vector2 screen, bool haveView, in GameCameraView view)
    {
        ImGui.SetNextWindowPos(new Vector2(20f, screen.Y * 0.35f), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowBgAlpha(0.7f);
        if (!ImGui.Begin("Dynamic Cam##dyncamdebug",
                ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.End();
            return;
        }

        ImGui.TextColored(new Vector4(0.7f, 0.85f, 1f, 1f), dynamicCam.CurrentPhase.ToString());
        ImGui.TextUnformatted(dynamicCam.StatusText);
        ImGui.Separator();

        if (dynamicCam.LastSolveOk)
            ImGui.TextColored(new Vector4(0.4f, 1f, 0.4f, 1f), "solve: ok");
        else
            ImGui.TextColored(new Vector4(1f, 0.4f, 0.4f, 1f), "solve: FAILED (holding last frame)");

        ImGui.TextUnformatted($"distance {dynamicCam.SolvedDistance:F2}   chi {dynamicCam.SolvedChi:F3}");
        ImGui.TextUnformatted($"fov {dynamicCam.SolvedFov:F3}   yaw {dynamicCam.SolvedYaw:F3}");

        if (haveView)
        {
            ImGui.Separator();

            // The convention report. chiReal is measured off the actual view direction;
            // whichever ±DirV column tracks it is the game's mapping. Same for the lens:
            // whichever tan column matches TanHalfV says what the FoV field means.
            DynamicCameraSolver.MeasureAngles(view.Forward, out var yawReal, out var chiReal);
            ImGui.TextUnformatted($"chi(real) {chiReal:+0.000;-0.000}   -DirV {-view.DirV:+0.000;-0.000}");
            var tanGame = MathF.Tan(Math.Clamp(view.GameFov, 0.05f, 2.8f) * 0.5f);
            var aspect = MathF.Abs(view.TanHalfV) > 1e-4f ? view.TanHalfH / view.TanHalfV : 0f;
            ImGui.TextUnformatted($"tanHalfV {view.TanHalfV:F3}   tan(fov/2) {tanGame:F3}   tan/aspect {(aspect != 0f ? tanGame / MathF.Abs(aspect) : 0f):F3}");
            ImGui.TextUnformatted($"tanHalfH {view.TanHalfH:F3}   aspect {aspect:F2}");
        }

        ImGui.Separator();
        if (ImGui.Button("Copy all diagnostics##dyncam"))
            ImGui.SetClipboardText(BuildDiagnostics(screen, haveView, in view));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copies every number on this panel plus the per-anchor projections (game vs ours, with deltas) to the clipboard.");

        ImGui.End();
    }

    /// <summary>Everything the panel knows, as text — one click instead of reading numbers
    /// off the screen mid-death.</summary>
    private string BuildDiagnostics(Vector2 screen, bool haveView, in GameCameraView view)
    {
        var sb = new System.Text.StringBuilder(2048);
        sb.AppendLine("=== Dynamic Camera diagnostics ===");
        sb.AppendLine($"phase {dynamicCam.CurrentPhase} | {dynamicCam.StatusText}");
        sb.AppendLine($"solve ok={dynamicCam.LastSolveOk} distance={dynamicCam.SolvedDistance:F3} chi={dynamicCam.SolvedChi:F4} fov={dynamicCam.SolvedFov:F4} yaw={dynamicCam.SolvedYaw:F4}");
        sb.AppendLine($"screen={screen.X:F0}x{screen.Y:F0}");

        if (haveView)
        {
            DynamicCameraSolver.MeasureAngles(view.Forward, out var yawReal, out var chiReal);
            var tanGame = MathF.Tan(Math.Clamp(view.GameFov, 0.05f, 2.8f) * 0.5f);
            sb.AppendLine("--- measured view ---");
            sb.AppendLine($"pos=({view.Position.X:F2},{view.Position.Y:F2},{view.Position.Z:F2}) fwd=({view.Forward.X:F3},{view.Forward.Y:F3},{view.Forward.Z:F3})");
            sb.AppendLine($"yawReal={yawReal:F4} chiReal={chiReal:F4} | DirH={view.DirH:F4} DirV={view.DirV:F4} (-DirV={-view.DirV:F4})");
            sb.AppendLine($"tanHalfH={view.TanHalfH:F4} tanHalfV={view.TanHalfV:F4} | gameFov={view.GameFov:F4} tan(fov/2)={tanGame:F4}");
            sb.AppendLine($"viewMatrixAxes={(view.AxesAreRows ? "rows" : "cols")} axisScore={view.AxisScore:F3}");

        }
        else
        {
            sb.AppendLine("no render camera view available");
        }

        sb.AppendLine("--- config ---");
        sb.AppendLine($"share={config.DynCamSubjectScreenShare:F2} shoulder={config.DynCamShoulderScreenFrac:F2}");
        return sb.ToString();
    }

}