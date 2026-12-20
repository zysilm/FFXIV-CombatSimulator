// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.ActionCombat;

/// <summary>What bringing the player's weapon out takes right now.</summary>
public enum WeaponDrawStep
{
    /// <summary>Nothing: it is already out, a draw is on its way, or the player may not draw now.</summary>
    None,
    /// <summary>The game's own draw (the Draw/Sheathe command's), told to the server like a key press.</summary>
    GameDraw,
    /// <summary>The game already counts the weapon as out and only the model shows it sheathed: show it drawn.</summary>
    ShowDrawn,
}

/// <summary>
/// The player's weapon comes out during a fight when they guard, attack or are hit, and stays out for the rest of
/// it (AnimationController.DrawPlayerWeaponForFight). The user may sheathe it again by hand; the next guard, attack
/// or hit draws it again. Pure rules, checked offline in Tests/PlayerCounter.
/// </summary>
public static class PlayerWeaponDraw
{
    /// <summary>
    /// What to do for a guard, attack or hit. <paramref name="canDraw"/>: a fight is running and the player is up
    /// (alive, not held captive, not a ragdoll); <paramref name="busyReason"/>: the game owns the player's state
    /// (mounted, sitting, ...); <paramref name="drawnOnModel"/>: the character shows the weapon drawn;
    /// <paramref name="gameHoldsDrawn"/>: the game's weapon state says unsheathed; <paramref name="drawPending"/>:
    /// a game draw was asked for and has not shown yet.
    /// </summary>
    public static WeaponDrawStep Decide(bool canDraw, string? busyReason, bool drawnOnModel, bool gameHoldsDrawn, bool drawPending)
    {
        if (!canDraw || busyReason != null || drawnOnModel || drawPending)
            return WeaponDrawStep.None;
        return gameHoldsDrawn ? WeaponDrawStep.ShowDrawn : WeaponDrawStep.GameDraw;
    }

    /// <summary>
    /// After a game draw: show the weapon drawn ourselves when the model still has it sheathed: at once for a guard
    /// or attack (<paramref name="instant"/>: its own animation plays now, there is no draw animation to wait for),
    /// otherwise once <paramref name="waited"/> has reached <see cref="DrawShowsWithin"/> seconds.
    /// </summary>
    public static bool ShowAfterGameDraw(bool instant, bool drawnOnModel, float waited)
        => !drawnOnModel && (instant || waited >= DrawShowsWithin);

    /// <summary>How long a game draw may take to show on the model before it is shown by hand.</summary>
    public const float DrawShowsWithin = 1.0f;

    /// <summary>
    /// When the player's state is put back (simulation stopped or reset, revived, released): sheathe through the game
    /// when the weapon was sheathed before the fight and the game now holds it drawn, so the game, the server and the
    /// model agree (writing only the model's flag would leave the game believing it out).
    /// </summary>
    public static bool SheatheOnRestore(bool drawnBeforeFight, bool gameHoldsDrawn)
        => !drawnBeforeFight && gameHoldsDrawn;
}
