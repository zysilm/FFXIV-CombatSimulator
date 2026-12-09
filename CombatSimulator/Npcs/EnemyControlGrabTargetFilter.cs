using System;
using System.Numerics;

namespace CombatSimulator.Npcs;

/// <summary>
/// Smooths one grab pair's target (where the enemy's hand or picked point is) before it reaches the ragdoll.
///
/// The target is read from the enemy's animated bones every frame, so the idle sway, breathing and tremor of the
/// animation went straight into the held body. This is a one-euro filter (Casiez et al. 2012): a low-pass whose
/// cutoff rises with the target's speed. A still or idling hand is smoothed over about a quarter of a second; a hand
/// that is really moving (a swing, a turn, walking) raises the cutoff and is followed with a few milliseconds of lag.
///
/// The first sample passes unchanged (no lag at grab start), and so does a jump longer than
/// <see cref="ResetDistance"/> (a teleport or a re-resolved bone, which smoothing would only drag across the world).
/// Pure maths: no game state, so the offline grab harness compiles this file as it is.
/// </summary>
public sealed class EnemyControlGrabTargetFilter
{
    /// <summary>Cutoff of a still target (Hz). 0.6 Hz is a time constant of about 0.27 s.</summary>
    public const float MinCutoff = 0.6f;

    /// <summary>How much the cutoff rises per m/s of target speed (Hz per m/s).</summary>
    public const float SpeedCoefficient = 8f;

    /// <summary>Cutoff of the speed estimate itself (Hz), so jitter does not read as movement.</summary>
    public const float SpeedCutoff = 1.5f;

    /// <summary>A target this far from the last output (m) is taken as it is.</summary>
    public const float ResetDistance = 1.5f;

    private Vector3 value;
    private Vector3 velocity;
    private bool primed;

    /// <summary>The last output (the raw sample before anything was filtered).</summary>
    public Vector3 Value => value;

    /// <summary>Forget the history; the next sample passes unchanged.</summary>
    public void Reset() => primed = false;

    /// <summary>Feed this frame's raw target; <paramref name="dt"/> is the time since the last sample (s).</summary>
    public Vector3 Step(Vector3 raw, float dt)
    {
        if (!primed || !float.IsFinite(dt) || dt <= 0f || !IsFinite(raw) || Vector3.Distance(raw, value) > ResetDistance)
        {
            if (IsFinite(raw))
            {
                value = raw;
                velocity = Vector3.Zero;
                primed = true;
            }
            return raw;
        }

        dt = MathF.Min(dt, 0.25f);
        var rawVelocity = (raw - value) / dt;
        velocity = Vector3.Lerp(velocity, rawVelocity, Alpha(dt, SpeedCutoff));
        var cutoff = MinCutoff + SpeedCoefficient * velocity.Length();
        value = Vector3.Lerp(value, raw, Alpha(dt, cutoff));
        return value;
    }

    private static float Alpha(float dt, float cutoff)
    {
        var tau = 1f / (2f * MathF.PI * cutoff);
        return 1f / (1f + tau / dt);
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
