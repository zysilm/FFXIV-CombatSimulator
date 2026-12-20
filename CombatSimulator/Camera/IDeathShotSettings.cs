// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CombatSimulator.Camera.DeathShots;

namespace CombatSimulator.Camera;

/// <summary>When the automatic death shot runs and how it frames the body (docs/PLUGIN_ARCHITECTURE.md §7).
/// Read-only but for <see cref="DuelDeathShotAngle"/>.</summary>
public interface IDeathShotSettings
{
    bool EnableDeathCamera { get; }
    bool EnableActiveCamera { get; }
    bool EnableDynamicCamera { get; }
    bool EnableDuelCamera { get; }
    bool EnableRagdoll { get; }

    DeathShotProfile DuelDeathShot { get; }
    DeathShotTransition DuelDeathShotTransition { get; }
    bool DuelDeathShotBelowGround { get; }
    DeathShotGrabbedFraming DuelDeathShotGrabbed { get; }

    /// <summary>The remembered direction, radians; null: none. Written by the shot and by "Forget angle", then
    /// <see cref="Save"/>.</summary>
    float? DuelDeathShotAngle { get; set; }
    void Save();
}
