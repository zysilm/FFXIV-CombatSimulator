// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using CombatSimulator.Simulation;

namespace CombatSimulator.ActionCombat;

/// <summary>How an enemy telegraph ended for its primary target (or, as <see cref="ActiveTelegraph.PlayerOutcome"/>, for the player).</summary>
public enum TelegraphOutcome
{
    Pending,
    Guarded,
    Hit,
    Dodged,
}

/// <summary>What a telegraph does at a tick of its strike moment (<see cref="TelegraphGuardRules"/>).</summary>
public enum TelegraphStrikeStep
{
    /// <summary>Nothing yet: the late-guard grace is still running.</summary>
    Wait,
    /// <summary>The player guards: everyone in the area but the player is struck.</summary>
    PlayerGuards,
    /// <summary>Open the late-guard grace before the strike lands.</summary>
    OpenGrace,
    /// <summary>The strike lands; the primary is inside.</summary>
    Hit,
    /// <summary>The strike lands on whoever is inside; the primary is not.</summary>
    Dodge,
}

/// <summary>
/// Who an enemy telegraph threatens and how it resolves against the player's guard, free of the game so it
/// tests offline (<c>Tests/ParryGuard</c>). An attack aimed at the player is the player's to guard, as it always
/// was. An attack aimed at someone else (a companion) reaches the player only through its area
/// (<see cref="EnemyAttackArea.HitArea"/>: a skill's area, a borrowed row's, a melee swing's frontal cone):
/// while the player stands in it (the centre point, <see cref="TelegraphShape.Contains"/>) the player gets its
/// guard ring and may guard it, on the same window and grace. A guard protects the player alone: the primary and
/// everyone else in the area are still struck. A ranged or magic single-target attack on someone else has no area,
/// so it never reaches the player.
/// </summary>
public static class TelegraphGuardRules
{
    /// <summary>Whether the strike, as the player stands now, reaches the player (so a guard of it counts).</summary>
    public static bool PlayerInStrike(bool targetIsPlayer, in TelegraphShape shape, bool playerAlive, Vector3 player)
        => playerAlive && (targetIsPlayer || EnemyAttackArea.HitArea(shape) != null) && shape.Contains(player);

    /// <summary>
    /// Whether the player is threatened by this telegraph and is shown its guard ring: it is aimed at the
    /// player (the ring shows even while the player stands outside, to step out of), or the player stands in its
    /// area (<paramref name="playerInStrike"/>).
    /// </summary>
    public static bool PlayerThreatened(bool targetIsPlayer, bool playerInStrike)
        => targetIsPlayer || playerInStrike;

    /// <summary>
    /// The perfect moment (the outer ring has closed): guard if the player is in the strike with the guard up;
    /// nobody to strike or guard ⇒ dodge at once; else the late-guard grace (<paramref name="grace"/> seconds;
    /// none ⇒ the strike lands now).
    /// </summary>
    public static TelegraphStrikeStep AtStrike(bool primaryInside, bool playerInStrike, bool guardActive, float grace)
    {
        if (playerInStrike && guardActive)
            return TelegraphStrikeStep.PlayerGuards;
        if (!primaryInside && !playerInStrike)
            return TelegraphStrikeStep.Dodge;
        if (grace <= 0f)
            return primaryInside ? TelegraphStrikeStep.Hit : TelegraphStrikeStep.Dodge;
        return TelegraphStrikeStep.OpenGrace;
    }

    /// <summary>A tick of the late-guard grace: a guard still counts while the player is in the strike.</summary>
    public static TelegraphStrikeStep InGrace(bool primaryInside, bool playerInStrike, bool guardActive, bool graceOver)
    {
        if (playerInStrike && guardActive)
            return TelegraphStrikeStep.PlayerGuards;
        if (!graceOver)
            return TelegraphStrikeStep.Wait;
        return primaryInside ? TelegraphStrikeStep.Hit : TelegraphStrikeStep.Dodge;
    }

    /// <summary>
    /// The attack's own outcome for its primary when the player guarded it: the player's guard when the player is
    /// the primary; otherwise the primary is still struck if it stands in the area (<see cref="TelegraphOutcome.Hit"/>).
    /// </summary>
    public static TelegraphOutcome GuardedOutcome(bool targetIsPlayer, bool primaryInside)
        => targetIsPlayer ? TelegraphOutcome.Guarded
            : primaryInside ? TelegraphOutcome.Hit : TelegraphOutcome.Dodged;

    /// <summary>
    /// The outcome the player sees on the guard ring once the attack has resolved: the guard; the attack's own
    /// outcome when aimed at the player; struck when it reached the player in its area; else
    /// <see cref="TelegraphOutcome.Pending"/> (the player was not involved, nothing to show).
    /// </summary>
    public static TelegraphOutcome PlayerOutcome(TelegraphOutcome outcome, bool playerGuarded, bool targetIsPlayer, bool playerInStrike)
        => playerGuarded ? TelegraphOutcome.Guarded
            : targetIsPlayer ? outcome
            : playerInStrike ? TelegraphOutcome.Hit : TelegraphOutcome.Pending;

    /// <summary>
    /// Who a guarded strike spares: the player alone (the primary when it is the player). Everyone else standing in
    /// the area, a companion it was aimed at included, is still struck.
    /// </summary>
    public static ulong GuardSpares(bool targetIsPlayer, ulong targetId, ulong playerId)
        => targetIsPlayer ? targetId : playerId;
}
