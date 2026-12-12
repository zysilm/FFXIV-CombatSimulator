// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using CombatSimulator.Camera;
using Dalamud.Bindings.ImGui;

namespace CombatSimulator.Gui;

/// <summary>
/// Dynamic Camera controls, shown in the Camera page after Active Camera.
/// </summary>
public partial class MainWindow
{
    private static readonly string[] DynCamBodySizeLabels = { "Close", "Medium", "Wide" };
    private static readonly float[] DynCamBodySizes = { 0.65f, 0.55f, 0.45f };
    private static readonly string[] DynCamEnemiesLabels = { "Off", "Some", "All" };
    private static readonly (bool FitVolume, float CrowdRelief)[] DynCamEnemies = { (false, 0f), (false, 0.5f), (true, 0.5f) };
    private static readonly string[] DynCamPositionLabels = { "Centre", "Auto (opposite the enemy)", "Left", "Right" };
    private static readonly (float Frac, int Side)[] DynCamPositions = { (0f, 0), (0.15f, 0), (0.15f, 1), (0.15f, 2) };
    private static readonly string[] DynCamResponseLabels = { "Smooth", "Normal", "Snappy" };
    private static readonly (float Follow, float Zoom)[] DynCamResponses = { (3f, 1.5f), (6f, 3f), (12f, 6f) };

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 0.005f;

    public void DrawDynamicCamSection()
    {
        if (!config.EnableDynamicCamera || config.EnableActiveCamera)
            return;
        if (!ImGui.CollapsingHeader("Directed Camera", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        ImGui.Indent();
        ImGui.TextWrapped("Over-the-shoulder framing during combat.");
        DrawDynamicCamStatus();
        var combat = config.DynCamCombatFraming;
        if (ImGui.Checkbox("Combat framing##dyncam", ref combat))
        {
            config.DynCamCombatFraming = combat;
            config.Save();
        }

        if (config.DynCamCombatFraming)
        {
            var size = Array.FindIndex(DynCamBodySizes, s => Near(s, config.DynCamSubjectScreenShare));
            ImGui.SetNextItemWidth(CameraItemWidth());
            if (PresetCombo("Character size##dyncam", DynCamBodySizeLabels, size, out var pickedSize))
            {
                config.DynCamSubjectScreenShare = DynCamBodySizes[pickedSize];
                config.Save();
            }
            HelpMarker("How much of the screen height your character fills in combat. Scroll-wheel zoom still works and is remembered.");

            var enemies = Array.FindIndex(DynCamEnemies, e => e.FitVolume == config.DynCamEnemyVolumeFitting && Near(e.CrowdRelief, config.DynCamCrowdingRelief));
            ImGui.SetNextItemWidth(CameraItemWidth());
            if (PresetCombo("Keep enemies in frame##dyncam", DynCamEnemiesLabels, enemies, out var pickedEnemies))
            {
                (config.DynCamEnemyVolumeFitting, config.DynCamCrowdingRelief) = DynCamEnemies[pickedEnemies];
                config.Save();
            }
            HelpMarker("Some: pull back when several enemies spread wider than the frame. All: also keep every engaged enemy fully in view.");

            var position = Array.FindIndex(DynCamPositions, p => Near(p.Frac, config.DynCamShoulderScreenFrac) &&
                (p.Frac == 0f || p.Side == config.DynCamShoulderSide));
            ImGui.SetNextItemWidth(CameraItemWidth());
            if (PresetCombo("Character position##dyncam", DynCamPositionLabels, position, out var pickedPosition))
            {
                (config.DynCamShoulderScreenFrac, config.DynCamShoulderSide) = DynCamPositions[pickedPosition];
                config.Save();
            }
            HelpMarker("Where the character sits on screen. Auto keeps them on the far side from whatever they are fighting.");

            var response = Array.FindIndex(DynCamResponses, r => Near(r.Follow, config.DynCamPivotSmoothing) && Near(r.Zoom, config.DynCamDistanceSmoothing));
            ImGui.SetNextItemWidth(CameraItemWidth());
            if (PresetCombo("Responsiveness##dyncam", DynCamResponseLabels, response, out var pickedResponse))
            {
                (config.DynCamPivotSmoothing, config.DynCamDistanceSmoothing) = DynCamResponses[pickedResponse];
                config.Save();
            }
            HelpMarker("How quickly the camera follows the body and settles its distance.");
        }


        if (ImGui.Button("Reset to Defaults##dyncam"))
            config.ResetDynamicCameraDefaults();
        ImGui.Unindent();
    }

    private void DrawDynamicCamStatus()
    {
        var phase = dynamicCameraController.CurrentPhase;
        var color = phase switch
        {
            DynamicCameraController.Phase.Combat => new Vector4(0.4f, 1f, 0.5f, 1f),
            _ => new Vector4(0.6f, 0.6f, 0.6f, 1f),
        };
        ImGui.TextColored(color, $"Status: {dynamicCameraController.StatusText}");
    }

}
