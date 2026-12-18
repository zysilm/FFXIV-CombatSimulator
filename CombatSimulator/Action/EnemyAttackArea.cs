// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;

namespace CombatSimulator.ActionCombat;

/// <summary>
/// The area columns of one Action row (shape, cast type, size), free of Lumina so it tests offline. Cone angle,
/// donut hole and rectangle width are the ones the row's omen draws (<see cref="CastTypeMapping.Details"/>).
/// </summary>
public readonly record struct ActionArea(
    AoeShape Shape,
    byte CastType,
    float Radius,
    float Width,
    float ConeAngleDeg,
    float InnerRadius);

/// <summary>
/// The area an enemy attack is drawn with and resolved against (<see cref="TelegraphSystem"/>).
/// A skill uses its own row. An auto-attack uses the row whose animation it borrowed from the monster's
/// family (<c>NpcModelActionTimelineProvider</c>'s attack pool) when that row is an area of a sane size.
/// Everything else is a melee swing's frontal cone (<see cref="TelegraphShape.Swing"/>) when the attack is a
/// melee one, and the circle on the target (the target alone is hit) when it is ranged or magic.
/// One path for all: <see cref="TelegraphShape.Build"/> / <see cref="TelegraphShape.Swing"/>.
/// </summary>
public static class EnemyAttackArea
{
    /// <summary>
    /// Widest rectangle a borrowed row may draw. The sheet's lengths and radii are already bounded by the
    /// kit's rule (<see cref="MonsterKitBuilder.MaxAreaRadius"/>, <see cref="MonsterKitBuilder.MaxLineLength"/>),
    /// its widths are not: two m0934 rows are 40 m wide (arena sweeps).
    /// </summary>
    public const float MaxBorrowedLineWidth = 15f;

    /// <summary>The circle on the target a ranged or magic single-target attack is drawn with (the target alone is hit).</summary>
    public const float SingleTargetRadius = 2.5f;

    /// <summary>Whether a borrowed row's area replaces an auto-attack's swing.</summary>
    public static bool IsBorrowable(in ActionArea area)
    {
        if (area.Shape is AoeShape.Single or AoeShape.GroundCircle || CastTypeMapping.IsCharge(area.CastType))
            return false;
        if (area.Radius <= 0f)
            return false;
        return area.Shape == AoeShape.Line
            ? area.Radius <= MonsterKitBuilder.MaxLineLength && area.Width <= MaxBorrowedLineWidth
            : area.Radius <= MonsterKitBuilder.MaxAreaRadius;
    }

    /// <summary>
    /// The row whose area an attack takes: the skill's own (<paramref name="skill"/>), or for an auto-attack
    /// the borrowed row (<paramref name="borrowed"/>) when <see cref="IsBorrowable"/>; null ⇒ no row area.
    /// </summary>
    public static ActionArea? Source(bool isAutoAttack, ActionArea? skill, ActionArea? borrowed)
        => !isAutoAttack ? skill : borrowed is { } b && IsBorrowable(b) ? b : null;

    /// <summary>
    /// Whether an attack of this style is a melee swing (its fallback area is the frontal cone): Melee, or an
    /// auto-attack whose style follows the enemy's auto-attack style when that is not Ranged or Magic.
    /// </summary>
    public static bool IsMeleeSwing(NpcAttackStyle requestStyle, NpcAttackStyle autoAttackStyle)
    {
        var style = requestStyle == NpcAttackStyle.Auto ? autoAttackStyle : requestStyle;
        return style is NpcAttackStyle.Melee or NpcAttackStyle.Auto;
    }

    /// <summary>
    /// Snapshot of an attack's area against the target. A sized single-target skill (<paramref name="requestRadius"/>)
    /// becomes a caster circle, as <c>ProcessNpcAction</c> reads it. With no area at all, a melee swing
    /// (<paramref name="meleeSwing"/>) is the frontal cone reaching <paramref name="swingReach"/> (the auto-attack
    /// range) past the caster's hitbox; a ranged or magic one is the circle on the target, hitting it alone.
    /// </summary>
    public static TelegraphShape Snapshot(
        ActionArea? source,
        float requestRadius,
        Vector3 caster,
        float casterHitbox,
        Vector3 target,
        bool meleeSwing,
        float swingReach)
    {
        var shape = source?.Shape ?? AoeShape.Single;
        var radius = requestRadius > 0f ? requestRadius : source?.Radius ?? 0f;
        if (requestRadius > 0f && shape == AoeShape.Single)
            shape = AoeShape.CircleSelf;

        var built = TelegraphShape.Build(
            shape,
            source?.CastType ?? 1,
            radius,
            source?.Width ?? 0f,
            source?.ConeAngleDeg ?? CastTypeMapping.DefaultConeAngleDeg,
            source?.InnerRadius ?? 0f,
            caster,
            casterHitbox,
            target,
            SingleTargetRadius);
        return !built.IsArea && meleeSwing
            ? TelegraphShape.Swing(caster, casterHitbox, target, swingReach)
            : built;
    }

    /// <summary>The area the strike resolves against: the snapshot when it is a real area, else none (the primary only).</summary>
    public static TelegraphShape? HitArea(in TelegraphShape shape)
        => shape.IsArea ? shape : null;
}
