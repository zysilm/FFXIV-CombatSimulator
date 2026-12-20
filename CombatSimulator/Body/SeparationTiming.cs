// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator;

/// <summary>When a separated part comes off (PC and enemy separation alike).</summary>
public enum SeparationTiming
{
    /// <summary>At the death itself: the part comes off and is hidden on the body while the death animation still plays.</summary>
    OnDeath = 0,
    /// <summary>The moment the body's ragdoll physics starts.</summary>
    OnRagdollActivated = 1,
}
