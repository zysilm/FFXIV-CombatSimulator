// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using CombatSimulator.Npcs;

namespace CombatSimulator.Combat;

/// <summary>The enemies on the field, read-only (the allies' side is <see cref="CombatRoster"/>).</summary>
public interface IEnemyRoster
{
    /// <summary>Every enemy, in the order they joined. The live list, not a copy.</summary>
    IReadOnlyList<SimulatedNpc> SelectedNpcs { get; }

    SimulatedNpc? GetSelectedNpc(uint entityId);
}
