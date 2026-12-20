// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Camera;

/// <summary>Camera mode "Directed": the mode switches, its framing and smoothing (docs/PLUGIN_ARCHITECTURE.md §7).
/// Read-only but for what it remembers of the fight.</summary>
public interface IDynamicCameraSettings
{
    bool EnableDynamicCamera { get; }
    bool EnableActiveCamera { get; }

    bool DynCamCombatFraming { get; }
    bool DynCamEnemyVolumeFitting { get; }
    string DynCamPivotBoneName { get; }
    float DynCamHeightOffset { get; }
    float DynCamSubjectScreenShare { get; }
    float DynCamShoulderScreenFrac { get; }
    int DynCamShoulderSide { get; }
    float DynCamCrowdingRelief { get; }
    float DynCamPivotSmoothing { get; }
    float DynCamDistanceSmoothing { get; }
    float DynCamInputHold { get; }

    // The player's own zoom and pitch in combat: written when a gesture or the combat ends, then Save.
    float DynCamCombatZoomMemory { get; set; }
    float DynCamCombatPitchMemory { get; set; }
    bool DynCamCombatPitchMemoryValid { get; set; }
    void Save();
}
