// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace CombatSimulator.Npcs;

/// <summary>Enemy Control: movement, camera, the grab and the arm pose (docs/PLUGIN_ARCHITECTURE.md §7). It includes the
/// conform settings because the controller creates those solvers. Read-only but for
/// <see cref="EnemyControlCameraFollowsControlledTarget"/>.</summary>
public interface IEnemyControlSettings : IEnemyControlGrabConformSettings
{
    float EnemyControlMoveSpeed { get; }
    float EnemyControlVerticalSpeed { get; }
    bool EnemyControlGroundWalk { get; }
    int EnemyControlAttackKey { get; }

    /// <summary>Toggled from the Enemy Control window, then <see cref="Save"/>.</summary>
    bool EnemyControlCameraFollowsControlledTarget { get; set; }
    float ActiveCameraHeightOffset { get; }
    float ActiveCameraSideOffset { get; }

    /// <summary>The stored list, only read here (a List because ResolveExternalGripPairs takes it by ref).</summary>
    List<EnemyControlGrabPairConfig> EnemyControlGrabPairs { get; }
    uint EnemyControlGrabEmoteId { get; }
    bool EnemyControlGrabSoftContact { get; }
    bool EnemyControlGrabRigid { get; }
    float EnemyControlGrabServoForce { get; }
    float EnemyControlGrabServoSpeed { get; }
    float EnemyControlGrabServoFrequency { get; }
    /// <summary>The bones severed from the player's body: nothing below them can be grabbed.</summary>
    IReadOnlyCollection<string> DismemberPocBones { get; }
    bool NpcCollisionActive { get; }

    bool EnemyControlArmPoseEnabled { get; }
    float EnemyControlLeftArmUpperPitch { get; }
    float EnemyControlLeftArmUpperYaw { get; }
    float EnemyControlLeftArmUpperRoll { get; }
    float EnemyControlLeftArmLowerPitch { get; }
    float EnemyControlLeftArmLowerYaw { get; }
    float EnemyControlLeftArmLowerRoll { get; }
    float EnemyControlRightArmUpperPitch { get; }
    float EnemyControlRightArmUpperYaw { get; }
    float EnemyControlRightArmUpperRoll { get; }
    float EnemyControlRightArmLowerPitch { get; }
    float EnemyControlRightArmLowerYaw { get; }
    float EnemyControlRightArmLowerRoll { get; }

    void Save();
}
