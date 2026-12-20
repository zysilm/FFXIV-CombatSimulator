using System;
using System.Collections.Generic;

namespace CombatSimulator.Animation;

// The strike is the authored impact: the timeline's single fly text (C011), frames 9..60.
// Fly text is a timing hint, not a collision event, so a target effect within four frames of
// it marks the exact contact, and conflicting target effects make the timing ambiguous. A
// projectile's target effects belong to its flight (spawned with the launch or on arrival), not
// to the contact: they neither move nor void the fly-text frame, and such a timeline is never
// read as a multi-contact burst or a hand-measured motion cue.
internal struct NpcStrikeTiming
{
    /// <summary>The frames a strike may be authored on (30 fps): 0.3 s to 2.0 s into the timeline.</summary>
    internal const int FirstStrikeFrame = 9, LastStrikeFrame = 60;

    internal static bool IsStrikeFrame(int frame) => frame is >= FirstStrikeFrame and <= LastStrikeFrame;

    private int flyCount, fly, impact;
    private bool ambiguous, unreadable, projectile;
    private List<int>? impacts;
    private List<int>? attacks;

    internal void Attack(int frame)
    {
        if (frame > 0) (attacks ??= new()).Add(frame);
    }

    // Distinct target effects alone can be lingering visuals. Require a
    // separate caster cue for each contact and a damage cue for the sequence.
    internal int[] Contacts()
    {
        if (Rejected || flyCount != 1 || impacts == null || attacks == null ||
            impacts.Count is < 2 or > 5 || !impacts.Exists(NearDamage)) return [];
        impacts.Sort();
        for (int i = 0; i < impacts.Count; i++)
        {
            int frame = impacts[i];
            if (frame < FirstStrikeFrame || frame > 90 || (i == 0 ? frame > 45 : frame - impacts[i - 1] < 10) ||
                !attacks.Exists(x => Math.Abs(x - frame) <= 4)) return [];
        }
        return impacts.ToArray();
    }

    private readonly bool NearDamage(int frame) => Math.Abs(frame - fly) <= 4;

    /// <summary>No burst and no motion cue: the timeline is unreadable or launches a projectile.</summary>
    internal readonly bool Rejected => unreadable || projectile;

    /// <summary>The timeline launches a caster-to-target flight (projectile or beam).</summary>
    internal readonly bool IsProjectile => projectile;

    internal void FlyText(int frame)
    {
        flyCount++;
        fly = frame;
    }

    internal void Impact(int frame)
    {
        if (frame <= 0 || (impact != 0 && impact != frame)) ambiguous = true;
        impact = frame;
        impacts ??= new();
        if (!impacts.Contains(frame)) impacts.Add(frame);
    }

    /// <summary>The timeline could not be read to its end.</summary>
    internal void Reject() => unreadable = ambiguous = true;

    /// <summary>An effect of the timeline flies from the caster to the target.</summary>
    internal void Projectile() => projectile = true;

    internal readonly int Frame => unreadable || flyCount != 1 || !IsStrikeFrame(fly) ? 0
        : projectile ? fly
        : fly <= 45 && !ambiguous && (impact == 0 || impact is >= FirstStrikeFrame and <= 45 && Math.Abs(impact - fly) <= 4)
            ? (impact == 0 ? fly : impact) : 0;

    internal static float Rate(float speed) =>
        float.IsFinite(speed) && speed is >= 0f and <= 100f ? speed : 1f;

    internal static (float Windup, float LeadIn) Plan(int frame, float fallback, float cast, float speed = 1f, bool motionCue = false)
    {
        float windup = (IsStrikeFrame(frame) || motionCue && frame is >= 9 and <= 60) ? frame / 30f : MathF.Max(.01f, fallback);
        return (windup, MathF.Max(0, cast - windup / (speed > 0 ? speed : 1f)));
    }

    /// <summary>
    /// An attack whose animation is not the windup (a humanoid's ranged or magic skill, a bow or gun shot) still
    /// strikes at its authored impact: its release animation starts <paramref name="impact"/> seconds before the
    /// strike, which stays <paramref name="leadIn"/> + <paramref name="windup"/> after the commit. An impact longer
    /// than that lengthens the lead-in by the difference (the attack is committed, the ring has not appeared yet);
    /// the ring itself stays the windup. Returns the new lead-in and when, after the commit, the release starts.
    /// </summary>
    internal static (float LeadIn, float ReleaseAt) Release(float impact, float windup, float leadIn)
    {
        leadIn += MathF.Max(0f, impact - (leadIn + windup));
        return (leadIn, MathF.Max(0f, leadIn + windup - impact));
    }
}
