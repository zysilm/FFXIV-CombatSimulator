// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.ActionCombat;

/// <summary>What the player's hits do to the struck character on screen. Characters are passed by address.</summary>
public interface IHitFeedbackPresentation
{
    void SpawnHitSpark(nint targetAddress);

    /// <summary>0 = frozen, 1 = normal; the caller restores it.</summary>
    void SetActorAnimationSpeed(nint actorAddress, float speed);
}
