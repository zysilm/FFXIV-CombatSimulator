// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Camera;

/// <summary>Camera mode "Follow bone", and which of the other modes is on (docs/PLUGIN_ARCHITECTURE.md §7).
/// Read-only.</summary>
public interface IActiveCameraSettings
{
    bool EnableActiveCamera { get; }
    bool EnableDynamicCamera { get; }
    bool EnableDuelCamera { get; }

    string ActiveCameraBoneName { get; }
    float ActiveCameraHeightOffset { get; }
    float ActiveCameraSideOffset { get; }
    float ActiveCameraVerticalAngle { get; }
    bool ActiveCameraLockVertical { get; }
    bool ActiveCameraDisableCollision { get; }
    float ActiveCameraMinZoomDistance { get; }
    bool ActiveCameraPreventFade { get; }
}
