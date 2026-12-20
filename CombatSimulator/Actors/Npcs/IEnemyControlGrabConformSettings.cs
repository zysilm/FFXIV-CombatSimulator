// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>How the creature's digits close on a grabbed body (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface IEnemyControlGrabConformSettings
{
    float EnemyControlGrabGripReach { get; }
    bool EnemyControlGrabConformFingers { get; }
    float EnemyControlGrabFingerStrength { get; }
    float EnemyControlGrabFingerMaxAngle { get; }
    float EnemyControlGrabFingerClearance { get; }
}
