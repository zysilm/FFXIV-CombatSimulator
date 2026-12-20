// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.ActionCombat;

/// <summary>How one attack is shown, as far as its telegraph tells it what the strike does.</summary>
public interface ISkillShow
{
    /// <summary>A basic attack, not a skill.</summary>
    bool Auto { get; }

    /// <summary>A contact of the strike, before its effects are asked for; <paramref name="last"/>: none follows.</summary>
    void Contact(bool reachesPlayer, bool last);

    /// <summary>Every frame of the windup: whether the player stands in the strike now.</summary>
    void Hold(bool reachesPlayer);
}
