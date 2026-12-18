// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.Gui;

/// <summary>
/// Sizes of the parry circle on screen (<see cref="OsuParryOverlay"/>), free of the game so it tests offline
/// (<c>Tests/ParryGuard</c>). The inner ring follows the character's size on screen but never drops below
/// <see cref="MinInnerRadiusPx"/>, so it reads at a far camera; every other size (outer ring, chain-guard ring,
/// "xN" count, guard-confirm ticks, backing) is relative to it. Strokes are thick, with a dark outline under each,
/// so the rings read over bright skill effects. Constants, not settings.
/// </summary>
public static class ParryRingLayout
{
    /// <summary>The inner ring's smallest radius on screen, in pixels.</summary>
    public const float MinInnerRadiusPx = 46f;

    /// <summary>The ring stroke the overlay's thicknesses were authored around (the old inner/outer rings, 2.2–2.6 px).</summary>
    public const float AuthoredStrokePx = 2.4f;

    /// <summary>The stroke an authored <see cref="AuthoredStrokePx"/> is drawn with.</summary>
    public const float StrokePx = 4f;

    /// <summary>How much wider the dark outline under a stroke is than the stroke.</summary>
    public const float OutlineExtraPx = 5f;

    /// <summary>The dark outline's opacity, at a fully opaque ring.</summary>
    public const float OutlineAlpha = 0.8f;

    /// <summary>How much wider the soft coloured glow is than the stroke (it shows just outside the outline).</summary>
    public const float GlowExtraPx = 9f;

    /// <summary>How far the dark backing disk reaches past the outermost ring drawn.</summary>
    public const float BackingMarginPx = 10f;

    /// <summary>The backing disk's colour (r, g, b, a).</summary>
    public static readonly (float R, float G, float B, float A) BackingColor = (8f / 255f, 10f / 255f, 16f / 255f, 0.6f);

    /// <summary>The inner ring's radius: the world radius at the anchor's scale, at least <see cref="MinInnerRadiusPx"/>.</summary>
    public static float InnerRadius(float worldRadius, float pixelsPerYalm)
        => MathF.Max(MinInnerRadiusPx, worldRadius * pixelsPerYalm);

    /// <summary>The approach ring's radius: <paramref name="outerStart"/> × inner, shrinking linearly onto the inner ring.</summary>
    public static float OuterRadius(float innerR, float outerStart, float progress)
        => innerR * (outerStart - (outerStart - 1f) * Math.Clamp(progress, 0f, 1f));

    /// <summary>The stroke for an authored thickness (all strokes scale alike: 2.4 → <see cref="StrokePx"/>).</summary>
    public static float Stroke(float authored) => authored * (StrokePx / AuthoredStrokePx);

    /// <summary>The dark outline under a stroke.</summary>
    public static float OutlineStroke(float stroke) => stroke + OutlineExtraPx;

    /// <summary>The dark outline's opacity under a ring of <paramref name="alpha"/>.</summary>
    public static float OutlineOpacity(float alpha) => OutlineAlpha * Math.Clamp(alpha, 0f, 1f);

    /// <summary>The chain-guard ring's radius (it pops outward by <paramref name="absorbPop"/> on each absorb).</summary>
    public static float ChainGuardRadius(float innerR, float absorbPop) => innerR * (1.25f + 0.18f * absorbPop);

    /// <summary>How far above the centre the "xN" count sits.</summary>
    public static float CountOffset(float innerR) => innerR * 2.1f;

    /// <summary>The backing disk's radius behind rings whose outermost is <paramref name="outermostR"/>.</summary>
    public static float BackingRadius(float outermostR) => outermostR + BackingMarginPx;

    /// <summary>How long a telegraph's ring takes to fade out when it stops threatening the player, and back in.</summary>
    public const float ThreatFadeSeconds = 0.1f;

    /// <summary>
    /// A telegraph's ring opacity factor after <paramref name="dt"/> seconds (<see cref="OsuParryOverlay"/>): it moves
    /// linearly toward 1 while the telegraph threatens the player and toward 0 while it does not, over
    /// <see cref="ThreatFadeSeconds"/>. <paramref name="previous"/> null is the first frame the ring could show:
    /// it starts where it stands (shown at once when threatening, hidden when not), as rings always appeared.
    /// </summary>
    public static float ThreatFade(float? previous, bool threatened, float dt)
    {
        if (previous is not { } alpha)
            return threatened ? 1f : 0f;
        var step = (float.IsFinite(dt) ? MathF.Max(0f, dt) : 0f) / ThreatFadeSeconds;
        return Math.Clamp(threatened ? alpha + step : alpha - step, 0f, 1f);
    }
}
