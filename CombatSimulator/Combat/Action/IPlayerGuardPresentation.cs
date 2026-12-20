// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.ActionCombat;

/// <summary>How the player's guard looks, and how long its motion lasts.</summary>
public interface IPlayerGuardPresentation
{
    /// <summary>In seconds: one guard cycle (<see cref="GuardTimers"/>).</summary>
    float GuardAnimationDuration { get; }

    void PlayPlayerGuardAnimation();

    /// <summary>The guard has stopped a strike.</summary>
    void PlayPlayerGuardSuccess();
}
