// Snapshot of the production file before the enemy-area change (git HEAD 16e500a), renamed into the Old namespace
// so the A/B metric can run the old rules beside the new ones. Not production code.
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Numerics;
using CombatSimulator.Npcs;
using Old.Simulation;

namespace Old.ActionCombat;

/// <summary>The area columns of one Action row (shape, cast type, size), free of Lumina so it tests offline.</summary>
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
/// family (<c>NpcModelActionTimelineProvider</c>'s attack pool) when that row is an area of a sane size;
/// otherwise — a single-target row, a family timeline with no row (ActionId 0), a plain auto-attack — it
/// stays the small circle on the target. One path for both: <see cref="TelegraphShape.Build"/>.
/// </summary>
public static class EnemyAttackArea
{
    /// <summary>
    /// Widest rectangle a borrowed row may draw. The sheet's lengths and radii are already bounded by the
    /// kit's rule (<see cref="MonsterKitBuilder.MaxAreaRadius"/>, <see cref="MonsterKitBuilder.MaxLineLength"/>),
    /// its widths are not: two m0934 rows are 40 m wide (arena sweeps).
    /// </summary>
    public const float MaxBorrowedLineWidth = 15f;

    /// <summary>Whether a borrowed row's area replaces an auto-attack's circle.</summary>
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
    /// the borrowed row (<paramref name="borrowed"/>) when <see cref="IsBorrowable"/>; null ⇒ the circle.
    /// </summary>
    public static ActionArea? Source(bool isAutoAttack, ActionArea? skill, ActionArea? borrowed)
        => !isAutoAttack ? skill : borrowed is { } b && IsBorrowable(b) ? b : null;

    /// <summary>
    /// Snapshot of an attack's area against the target. A sized single-target skill
    /// (<paramref name="requestRadius"/>) becomes a caster circle, as <c>ProcessNpcAction</c> reads it.
    /// </summary>
    public static TelegraphShape Snapshot(
        ActionArea? source,
        float requestRadius,
        Vector3 caster,
        float casterHitbox,
        Vector3 target,
        float fallbackRadius)
    {
        var shape = source?.Shape ?? AoeShape.Single;
        var radius = requestRadius > 0f ? requestRadius : source?.Radius ?? 0f;
        if (requestRadius > 0f && shape == AoeShape.Single)
            shape = AoeShape.CircleSelf;

        return TelegraphShape.Build(
            shape,
            source?.CastType ?? 1,
            radius,
            source?.Width ?? 0f,
            source?.ConeAngleDeg ?? CastTypeMapping.DefaultConeAngleDeg,
            source?.InnerRadius ?? 0f,
            caster,
            casterHitbox,
            target,
            requestRadius > 0f ? requestRadius : fallbackRadius);
    }

    /// <summary>The area the strike resolves against: the snapshot when it is a real area, else none (the primary only).</summary>
    public static TelegraphShape? HitArea(bool hasShape, in TelegraphShape shape)
        => hasShape && shape.IsArea ? shape : null;
}
