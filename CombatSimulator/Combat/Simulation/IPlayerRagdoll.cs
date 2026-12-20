// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace CombatSimulator.Simulation;

/// <summary>The player's death ragdoll, as far as the engine drives it.</summary>
public interface IPlayerRagdoll
{
    bool IsActive { get; }

    /// <summary>The character it was last armed for.</summary>
    nint TargetCharacterAddress { get; }

    /// <summary>Arms it with the delay and trigger mode of the settings.</summary>
    void Activate(nint characterAddress);

    /// <summary>Arms it to start a fixed time from now.</summary>
    void Activate(nint characterAddress, float delayOverride);

    void Deactivate();

    void SetDismemberedBones(IEnumerable<string> bones);
}
