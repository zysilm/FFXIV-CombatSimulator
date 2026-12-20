// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.ActionCombat;

/// <summary>
/// How strong a counter is by its multiplier (<see cref="Intensity"/>, ×1.5 … ×4.0), and the hitstop and camera
/// punch the countered enemy gets from it. Free of the game (<c>Tests/ParryGuard</c>). Constants, not settings.
/// </summary>
public static class CounterFeedback
{
    public const float MinMultiplier = 1.5f;
    public const float MaxMultiplier = 4.0f;

    public const float HitstopPerMultiplier = 0.25f;
    public const float MaxCounterHitstopMs = 200f;
    public const float MaxCounterShake = 0.4f;

    /// <summary>A counter's strength, 0 at ×1.5 … 1 at ×4.0.</summary>
    public static float Intensity(float multiplier)
        => float.IsFinite(multiplier) ? Math.Clamp((multiplier - MinMultiplier) / (MaxMultiplier - MinMultiplier), 0f, 1f) : 0f;

    /// <summary>The countered enemy's hitstop and camera punch scale: 1 + 0.25·(×N − 1.5), so ×1.5 → 1, ×4.0 → 1.625.</summary>
    public static float CounterFeedbackScale(float multiplier)
        => 1f + HitstopPerMultiplier * (MaxMultiplier - MinMultiplier) * Intensity(multiplier);

    /// <summary>A counter's hitstop in ms from the configured one, at most <see cref="MaxCounterHitstopMs"/> (never below the configured).</summary>
    public static float CounterHitstopMs(float configuredMs, float multiplier)
        => configuredMs <= 0f ? 0f : MathF.Max(configuredMs, MathF.Min(configuredMs * CounterFeedbackScale(multiplier), MaxCounterHitstopMs));

    /// <summary>A counter's camera punch from the configured one, at most <see cref="MaxCounterShake"/> (never below the configured).</summary>
    public static float CounterShake(float configured, float multiplier)
        => configured <= 0f ? 0f : MathF.Max(configured, MathF.Min(configured * CounterFeedbackScale(multiplier), MaxCounterShake));
}
