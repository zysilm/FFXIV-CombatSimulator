// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.ActionCombat;

/// <summary>How the player's own attacks look, and how long their motions last.</summary>
public interface IPlayerActionPresentation
{
    /// <summary>In seconds.</summary>
    float ResolveActionAnimationDuration(uint actionId);

    /// <summary>The action's motion as a miss: it hits nobody.</summary>
    void PlayPlayerActionAnimationOnly(uint actionId);
}
