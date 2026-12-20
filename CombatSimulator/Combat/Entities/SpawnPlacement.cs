// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>Where a spawned opponent is put.</summary>
public enum SpawnPlacement
{
    /// <summary>In a loose ring around the player.</summary>
    Surround,
    /// <summary>Fanned out in front of the player.</summary>
    Front,
    /// <summary>Somewhere on the map, away from the player: a post it holds until it notices the party.</summary>
    Map,
}
