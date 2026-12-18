// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.Gui;

/// <summary>
/// The reward drawn on the parry circle (<see cref="OsuParryOverlay"/>) when a guard succeeds, and its gold upgrade
/// when that guard also lands a counter: every phase as a function of the seconds since the guard, free of the game
/// so it tests offline (<c>Tests/ParryGuard</c>). Radii are in units of the inner ring's radius R
/// (<see cref="ParryRingLayout.InnerRadius"/>); strokes in pixels. Everything is gone by <see cref="GuardEnd"/> (a
/// guard) or <see cref="CounterShapesEnd"/> (a counter's shapes; only its text lasts to <see cref="CounterEnd"/>),
/// so no shape lingers that could be read as an incoming telegraph. A counter's strength follows its multiplier
/// (<see cref="Intensity"/>, ×1.5 … ×4.0). Constants, not settings.
/// </summary>
public static class ParryRewardLayout
{
    public const float MinMultiplier = 1.5f;
    public const float MaxMultiplier = 4.0f;

    // ---- Guard ----
    /// <summary>A guard's reward is over (inner ring and "GUARD" gone).</summary>
    public const float GuardEnd = 0.35f;
    public const float FlashEnd = 0.10f;
    public const float GuardFlashAlpha = 0.55f;
    public const float CounterFlashAlpha = 0.70f;
    public const float GuardWaveEnd = 0.25f;
    public const float GuardWaveReach = 2.1f;
    public const float WaveStartStroke = 5f;
    public const float WaveEndStroke = 2f;
    public const float WaveStartAlpha = 0.95f;
    public const int GuardShards = 10;
    public const float ShardStart = 1.15f;
    public const float GuardShardReach = 2.4f;
    public const float GuardShardEnd = 0.25f;
    public const float ShardStroke = 3f;

    // ---- Counter ----
    /// <summary>A counter's shapes (rings, shards, streak, burst, screen edge) are gone.</summary>
    public const float CounterShapesEnd = 0.35f;
    /// <summary>A counter's reward is over ("COUNTER ×N" gone).</summary>
    public const float CounterEnd = 0.50f;
    public const float CounterWaveEnd = 0.30f;
    public const float CounterWaveReachMin = 2.4f;   // at ×1.5
    public const float CounterWaveReachMax = 3.2f;   // at ×4.0
    /// <summary>The white second wave starts this much behind the gold one and reaches this share of it.</summary>
    public const float SecondWaveDelay = 0.04f;
    public const float SecondWaveShare = 0.8f;
    public const int CounterShardsMin = 14;
    public const int CounterShardsMax = 22;
    public const float CounterShardReachMin = 2.8f;
    public const float CounterShardReachMax = 3.2f;
    public const float CounterShardEnd = 0.30f;
    public const float StreakTravel = 0.07f;
    public const float StreakEnd = 0.30f;
    public const float StreakStartStroke = 6f;
    public const float StreakEndStroke = 2f;
    public const int BurstRays = 8;
    public const float BurstEnd = 0.32f;             // since the guard: 0.25 s after the streak arrives
    public const float EdgeEnd = 0.25f;
    /// <summary>From this multiplier on the screen-edge flash steps up (brighter and wider).</summary>
    public const float StrongEdgeMultiplier = 3.0f;
    public const float CounterTextHold = 0.30f;
    public const float GuardTextHold = 0.20f;

    // ---- Hit feedback on the countered enemy ----
    public const float HitstopPerMultiplier = 0.25f;
    public const float MaxCounterHitstopMs = 200f;
    public const float MaxCounterShake = 0.4f;

    /// <summary>A counter's strength, 0 at ×1.5 … 1 at ×4.0.</summary>
    public static float Intensity(float multiplier)
        => float.IsFinite(multiplier) ? Math.Clamp((multiplier - MinMultiplier) / (MaxMultiplier - MinMultiplier), 0f, 1f) : 0f;

    public static float End(bool counter) => counter ? CounterEnd : GuardEnd;

    /// <summary>The filled flash disk inside the ring: opacity, gone by <see cref="FlashEnd"/>.</summary>
    public static float FlashAlpha(float t, bool counter)
        => (counter ? CounterFlashAlpha : GuardFlashAlpha) * Fade(t, 0f, FlashEnd);

    /// <summary>The inner ring (white, or gold-white on a counter) at R: opacity, from 1 to 0 by the shapes' end.</summary>
    public static float InnerRingAlpha(float t, bool counter)
        => Fade(t, 0f, counter ? CounterShapesEnd : GuardEnd);

    /// <summary>A shockwave ring at <paramref name="t"/> (null when not showing): radius in R, stroke px, opacity.</summary>
    /// <param name="second">A counter's white second wave (behind the gold one).</param>
    public static (float Radius, float Stroke, float Alpha)? Shockwave(float t, bool counter, float multiplier, bool second = false)
    {
        if (second && !counter)
            return null;
        var end = counter ? CounterWaveEnd : GuardWaveEnd;
        var reach = WaveReach(counter, multiplier);
        var start = 0f;
        if (second)
        {
            start = SecondWaveDelay;
            reach = 1f + (reach - 1f) * SecondWaveShare;
        }
        if (t < start || t >= end)
            return null;
        var p = (t - start) / (end - start);
        var alpha = WaveStartAlpha * (1f - p);
        if (alpha <= 0f)
            return null;
        return (1f + (reach - 1f) * EaseOut(p), Lerp(WaveStartStroke, WaveEndStroke, p), alpha);
    }

    /// <summary>The radius in R the (first) shockwave reaches: 2.1 on a guard; 2.4 … 3.2 on a counter, by the multiplier.</summary>
    public static float WaveReach(bool counter, float multiplier)
        => counter ? Lerp(CounterWaveReachMin, CounterWaveReachMax, Intensity(multiplier)) : GuardWaveReach;

    /// <summary>How many radial shards fly out: 10 on a guard; 14 … 22 on a counter, by the multiplier.</summary>
    public static int ShardCount(bool counter, float multiplier)
        => counter ? CounterShardsMin + (int)MathF.Round((CounterShardsMax - CounterShardsMin) * Intensity(multiplier)) : GuardShards;

    /// <summary>The radius in R the shards reach.</summary>
    public static float ShardReach(bool counter, float multiplier)
        => counter ? Lerp(CounterShardReachMin, CounterShardReachMax, Intensity(multiplier)) : GuardShardReach;

    /// <summary>Every shard's span along its ray at <paramref name="t"/>, in R, and opacity (null when gone).</summary>
    public static (float Inner, float Outer, float Alpha)? Shard(float t, bool counter, float multiplier)
    {
        var end = counter ? CounterShardEnd : GuardShardEnd;
        if (t < 0f || t >= end)
            return null;
        var p = t / end;
        var reach = ShardReach(counter, multiplier);
        var outer = ShardStart + (reach - ShardStart) * EaseOut(p);
        var inner = ShardStart + (reach - ShardStart) * EaseOut(MathF.Max(0f, p - 0.35f) / 0.65f) * 0.92f;
        return (MathF.Min(inner, outer), outer, 1f - p);
    }

    /// <summary>The angle of shard <paramref name="i"/> of <paramref name="count"/>: evenly spread, jittered by the guard's seed.</summary>
    public static float ShardAngle(int i, int count, uint seed)
    {
        var h = (uint)i * 2654435761u ^ seed * 40503u;
        h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
        var jitter = (h & 0xFFFF) / 65535f - 0.5f;   // -0.5 … 0.5
        var step = MathF.Tau / Math.Max(1, count);
        return i * step + (seed & 0xFF) / 255f * step + jitter * step * 0.5f;
    }

    /// <summary>The "GUARD" / "COUNTER ×N" text: scale (pop), how far above its rest point it has risen (in R), opacity.</summary>
    public static (float Scale, float Rise, float Alpha) Text(float t, bool counter)
    {
        var end = End(counter);
        if (t < 0f || t >= end)
            return (1f, 0f, 0f);
        var peak = counter ? 1.25f : 1.15f;
        float scale;
        if (t < 0.05f) scale = Lerp(0.8f, peak, t / 0.05f);
        else if (t < 0.12f) scale = Lerp(peak, 1f, (t - 0.05f) / 0.07f);
        else scale = 1f;
        var hold = counter ? CounterTextHold : GuardTextHold;
        var alpha = MathF.Min(1f, t / 0.03f + 0.4f) * Fade(t, hold, end);
        return (scale, 0.25f * EaseOut(t / end), alpha);
    }

    /// <summary>The text a counter writes: "COUNTER ×2.4" (the multiplier to one decimal).</summary>
    public static string CounterText(float multiplier)
        => $"COUNTER \u00D7{multiplier.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>
    /// The gold streak from the ring's edge to the countered enemy: how far along the way its head is (0…1), its
    /// stroke px, and opacity (null when gone). It arrives at <see cref="StreakTravel"/> and fades by <see cref="StreakEnd"/>.
    /// </summary>
    public static (float Head, float Stroke, float Alpha)? Streak(float t)
    {
        if (t < 0f || t >= StreakEnd)
            return null;
        var head = EaseOut(Math.Clamp(t / StreakTravel, 0f, 1f));
        var p = t / StreakEnd;
        return (head, Lerp(StreakStartStroke, StreakEndStroke, p), Fade(t, StreakTravel, StreakEnd));
    }

    /// <summary>
    /// The small gold burst on the enemy once the streak arrives: the flash disk's opacity, and the rays' span in
    /// units of the burst's size (null before the arrival and after <see cref="BurstEnd"/>).
    /// </summary>
    public static (float FlashAlpha, float RayInner, float RayOuter, float RayAlpha)? Burst(float t)
    {
        if (t < StreakTravel || t >= BurstEnd)
            return null;
        var u = (t - StreakTravel) / (BurstEnd - StreakTravel);
        var outer = 0.35f + 0.65f * EaseOut(u);
        return (0.8f * Fade(u, 0f, 0.55f), 0.35f + 0.5f * EaseOut(MathF.Max(0f, u - 0.3f) / 0.7f), outer, 1f - u);
    }

    /// <summary>The gold screen-edge flash: opacity and border width px (zero when gone). Steps up at ×3.0.</summary>
    public static (float Alpha, float Width) EdgeFlash(float t, float multiplier)
    {
        if (t < 0f || t >= EdgeEnd)
            return (0f, 0f);
        var k = Intensity(multiplier);
        var strong = float.IsFinite(multiplier) && multiplier >= StrongEdgeMultiplier;
        var peak = 0.30f + 0.30f * k + (strong ? 0.20f : 0f);
        var width = (8f + 8f * k) * (strong ? 1.5f : 1f);
        return (MathF.Min(1f, peak) * Fade(t, 0f, EdgeEnd), width);
    }

    /// <summary>The countered enemy's hitstop and camera punch scale: 1 + 0.25·(×N − 1.5), so ×1.5 → 1, ×4.0 → 1.625.</summary>
    public static float CounterFeedbackScale(float multiplier)
        => 1f + HitstopPerMultiplier * (MaxMultiplier - MinMultiplier) * Intensity(multiplier);

    /// <summary>A counter's hitstop in ms from the configured one, at most <see cref="MaxCounterHitstopMs"/> (never below the configured).</summary>
    public static float CounterHitstopMs(float configuredMs, float multiplier)
        => configuredMs <= 0f ? 0f : MathF.Max(configuredMs, MathF.Min(configuredMs * CounterFeedbackScale(multiplier), MaxCounterHitstopMs));

    /// <summary>A counter's camera punch from the configured one, at most <see cref="MaxCounterShake"/> (never below the configured).</summary>
    public static float CounterShake(float configured, float multiplier)
        => configured <= 0f ? 0f : MathF.Max(configured, MathF.Min(configured * CounterFeedbackScale(multiplier), MaxCounterShake));

    private static float Fade(float t, float holdUntil, float end)
    {
        if (t <= holdUntil) return 1f;
        if (t >= end) return 0f;
        return 1f - (t - holdUntil) / (end - holdUntil);
    }

    private static float EaseOut(float p)
    {
        p = Math.Clamp(p, 0f, 1f);
        var q = 1f - p;
        return 1f - q * q * q;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
}
