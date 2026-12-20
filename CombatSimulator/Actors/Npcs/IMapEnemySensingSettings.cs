// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>Which characters on the map become enemies, how many, how near and how strong
/// (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface IMapEnemySensingSettings
{
    bool EnableMapEnemySensing { get; }
    bool EnableMapPlayerEnemySensing { get; }
    int MapEnemyMaxCount { get; }
    float MapEnemySenseRange { get; }
    int EnemyStrength { get; }
    int EnemyLevel { get; }
}
