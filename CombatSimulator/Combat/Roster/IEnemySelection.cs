// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CombatSimulator.Npcs;

namespace CombatSimulator.Combat;

/// <summary>The enemies on the field for the engine, which also takes them off it.</summary>
public interface IEnemySelection : IEnemyRoster
{
    /// <summary>Takes one enemy off the field; a map enemy gets its game state back.</summary>
    void DeselectNpc(SimulatedNpc npc);

    void DeselectAll();
}
