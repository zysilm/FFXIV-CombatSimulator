// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Text.RegularExpressions;

namespace CombatSimulator.Simulation;

/// <summary>
/// Geometry of an action's effect area, derived from the game's CastType column (see
/// <see cref="CastTypeMapping"/>). Single is the safe default for anything we don't recognise.
/// Serialized by name in Actions.json, so new members may only be appended.
/// </summary>
public enum AoeShape
{
    Single,        // one target only
    Circle,        // circle centred on the (hostile) target
    Cone,          // cone from the caster toward the target
    Line,          // rectangle from the caster toward the target (width = XAxisModifier)
    CircleSelf,    // circle centred on the caster (PBAoE)
    GroundCircle,  // circle placed at a ground location
    Donut,         // ring centred on the caster
}

/// <summary>
/// Pure CastType → shape rules, verified against the Action sheet (scratchpad experiment over
/// the 5,138 monster-family rows plus every player damage action):
/// <list type="bullet">
/// <item>1 single target.</item>
/// <item>2 circle. Centred on the target only when the action can be aimed at a hostile and has
/// a range; the 636 self-targeted monster rows and player PBAoEs (Overpower, Holy: Range 0,
/// CanTargetHostile false) are centred on the caster.</item>
/// <item>3 / 13 cone from the caster (450/360 rows carry a <c>gl_fan###</c> omen; the digits
/// are the full angle). 3 adds the caster's hitbox to the reach, 13 does not.</item>
/// <item>4 / 12 rectangle from the caster, EffectRange long, XAxisModifier wide (4 adds hitbox).</item>
/// <item>5 circle on the caster plus its hitbox — every one of the 617 rows is self-targeted.
/// (The old comment calling only this type self-centred was right about 5 and wrong about 2.)</item>
/// <item>7 ground circle, 8 charge (rectangle from caster to target, EffectRange 0), 10 donut.</item>
/// <item>6 (custom, mostly room-wide r100) and 11 (cross) stay Single: their real area needs
/// per-encounter data we do not have.</item>
/// </list>
/// </summary>
public static partial class CastTypeMapping
{
    /// <summary>
    /// Full cone angle when nothing says: a cone row without a fan omen (the game draws no marker for it and
    /// keeps the angle on the server). 90° is the commonest fan omen on monster cones.
    /// </summary>
    public const float DefaultConeAngleDeg = 90f;

    /// <summary>Donut hole as a fraction of the outer radius when the omen names no radii.</summary>
    public const float DonutInnerFraction = 0.4f;

    /// <summary>Rectangle width when the row has no XAxisModifier (the old fixed 4 m).</summary>
    public const float DefaultLineWidth = 4f;

    public static AoeShape Map(byte castType, float range, bool canTargetHostile) => castType switch
    {
        1 => AoeShape.Single,
        2 => canTargetHostile && range > 0f ? AoeShape.Circle : AoeShape.CircleSelf,
        3 or 13 => AoeShape.Cone,
        4 or 12 or 8 => AoeShape.Line,
        5 => AoeShape.CircleSelf,
        7 => AoeShape.GroundCircle,
        10 => AoeShape.Donut,
        _ => AoeShape.Single,
    };

    /// <summary>
    /// Context-free mapping kept for callers that only have the column (the database exporter's
    /// reference field). Type 2 assumes the common aimed form here.
    /// </summary>
    public static AoeShape Map(byte castType) => Map(castType, 1f, true);

    /// <summary>Cast types whose reach is measured from the caster's hitbox edge, not its centre.</summary>
    public static bool AddsCasterHitbox(byte castType) => castType is 3 or 4 or 5;

    /// <summary>Charges reach the target, wherever it stands; their EffectRange is 0.</summary>
    public static bool IsCharge(byte castType) => castType == 8;

    /// <summary>
    /// Full cone angle the omen draws, from its name: <c>gl_fan090_1bf</c>, <c>er_gl_fan120_1bf</c>, <c>m0070_fan180_0h</c>,
    /// <c>x6d3_b1_fan240_p1</c>, <c>gl_fan270_0100af</c>. Null when the name carries no fan angle.
    /// </summary>
    public static float? ParseConeAngleDeg(string? omenPath)
    {
        if (string.IsNullOrEmpty(omenPath))
            return null;
        var m = FanAngle().Match(omenPath);
        if (!m.Success || !int.TryParse(m.Groups[1].ValueSpan, out var deg) || deg < 10 || deg > 360)
            return null;
        return deg;
    }

    /// <summary>
    /// Donut hole as a fraction of the outer radius, from the omen's name. A donut omen is one texture scaled by
    /// EffectRange whose name gives its two radii: <c>gl_sircle_2010bf</c> (20 / 10 → 0.5, on r20 rows),
    /// <c>gl_sircle_6005at1</c> (60 / 5, r60), <c>gl_sircle_1203bf</c> (12 / 3, r12), <c>er_sicle_4010_n1</c>,
    /// <c>gl_circle4006_o0g</c>, <c>m0237_don3010_o0m1</c>, <c>m0830_donut50_7_dark_01k1</c> (50 / 7). Null otherwise.
    /// </summary>
    public static float? ParseDonutInnerFraction(string? omenPath)
    {
        if (string.IsNullOrEmpty(omenPath))
            return null;
        var m = DonutRadii().Match(omenPath);
        if (!m.Success)
            m = DonutRadiiSplit().Match(omenPath);
        if (!m.Success || !int.TryParse(m.Groups[1].ValueSpan, out var outer) || !int.TryParse(m.Groups[2].ValueSpan, out var inner))
            return null;
        return outer > 0 && inner > 0 && inner < outer ? (float)inner / outer : null;
    }

    /// <summary>
    /// What an omen's name says the area is, to cross-check the CastType: a fan → cone, donut radii → donut,
    /// <c>general02…</c> → rectangle, <c>general_1…</c> → circle; null for a bespoke omen.
    /// </summary>
    public static AoeShape? OmenKind(string? omenPath)
    {
        if (string.IsNullOrEmpty(omenPath))
            return null;
        if (ParseDonutInnerFraction(omenPath) != null)
            return AoeShape.Donut;
        if (ParseConeAngleDeg(omenPath) != null)
            return AoeShape.Cone;
        if (omenPath.Contains("general02", StringComparison.OrdinalIgnoreCase))
            return AoeShape.Line;
        if (omenPath.Contains("general_1", StringComparison.OrdinalIgnoreCase))
            return AoeShape.Circle;
        return null;
    }

    /// <summary>
    /// The area details an Action row's columns leave open, as the game draws them: the cone angle and the donut
    /// hole from the row's omen, the rectangle width from XAxisModifier (<paramref name="width"/>). Where nothing
    /// says, the defaults above stand in and <see cref="OmenDetails.Fallback"/> names what was made up (the caller
    /// logs it once per row).
    /// </summary>
    public static OmenDetails Details(AoeShape shape, float radius, float width, string? omenPath)
    {
        switch (shape)
        {
            case AoeShape.Cone:
                return ParseConeAngleDeg(omenPath) is { } angle
                    ? new OmenDetails(angle, 0f, width, null)
                    : new OmenDetails(DefaultConeAngleDeg, 0f, width,
                        $"cone angle {DefaultConeAngleDeg:0} deg (omen '{omenPath}' has no fan angle)");
            case AoeShape.Donut:
                return ParseDonutInnerFraction(omenPath) is { } fraction
                    ? new OmenDetails(DefaultConeAngleDeg, radius * fraction, width, null)
                    : new OmenDetails(DefaultConeAngleDeg, radius * DonutInnerFraction, width,
                        $"donut hole {DonutInnerFraction:0.0#} x radius (omen '{omenPath}' names no radii)");
            case AoeShape.Line:
                return width > 0f
                    ? new OmenDetails(DefaultConeAngleDeg, 0f, width, null)
                    : new OmenDetails(DefaultConeAngleDeg, 0f, DefaultLineWidth, $"width {DefaultLineWidth:0} m (XAxisModifier 0)");
            default:
                return new OmenDetails(DefaultConeAngleDeg, 0f, width, null);
        }
    }

    [GeneratedRegex(@"fan_?(\d{2,3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex FanAngle();

    [GeneratedRegex(@"(?:sircle|sicle|circle|don)_?(\d{2})(\d{2})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex DonutRadii();

    [GeneratedRegex(@"donut(\d{1,3})_(\d{1,3})(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex DonutRadiiSplit();
}

/// <summary>
/// An Action row's area details (<see cref="CastTypeMapping.Details"/>): full cone angle (degrees), donut hole
/// radius, rectangle width, and what was made up for lack of data (null when nothing was).
/// </summary>
public readonly record struct OmenDetails(float ConeAngleDeg, float InnerRadius, float Width, string? Fallback);
