// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>Where spawned characters appear and the weapon they are given (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface INpcSpawnerSettings
{
    float SpawnDistance { get; }
    float MapSpawnRadius { get; }
    /// <summary>0: their own weapon.</summary>
    uint SpawnWeaponOverride { get; }
    /// <summary>For the spawn-size log line of the non-public build.</summary>
    bool EnableNpcScale { get; }
}
