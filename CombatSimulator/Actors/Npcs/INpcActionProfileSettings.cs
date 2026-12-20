// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>How many real skills an enemy's kit gets (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface INpcActionProfileSettings
{
    int EnemyMaxRealSkills { get; }
    bool EnemyMonsterRealSkills { get; }
    int EnemyMaxMonsterSkills { get; }
}
