// Frozen copy of CombatSimulator/Animation/NpcStrikeTiming.cs with the projectile strike frame but before the
// strike-frame range was widened from 9..45 to 9..60 (working tree on ea8d00c): the baseline of the 45 → 60 A/B. Do not edit.
using System;
using System.Collections.Generic;

namespace RangedTimingBaseline;

// The strike is the authored impact: the timeline's single fly text (C011), frames 9..45.
// Fly text is a timing hint, not a collision event, so a target effect within four frames of
// it marks the exact contact, and conflicting target effects make the timing ambiguous. A
// projectile's target effects belong to its flight (spawned with the launch or on arrival), not
// to the contact: they neither move nor void the fly-text frame, and such a timeline is never
// read as a multi-contact burst or a hand-measured motion cue.
internal struct Max45NpcStrikeTiming
{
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
            if (frame < 9 || frame > 90 || (i == 0 ? frame > 60 : frame - impacts[i - 1] < 10) ||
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

    internal readonly int Frame => unreadable || flyCount != 1 || fly is < 9 or > 45 ? 0
        : projectile ? fly
        : !ambiguous && (impact == 0 || impact is >= 9 and <= 45 && Math.Abs(impact - fly) <= 4)
            ? (impact == 0 ? fly : impact) : 0;

    internal static float Rate(float speed) =>
        float.IsFinite(speed) && speed is >= 0f and <= 100f ? speed : 1f;

    internal static (float Windup, float LeadIn) Plan(int frame, float fallback, float cast, float speed = 1f, bool motionCue = false)
    {
        float windup = frame >= 9 && frame <= (motionCue ? 60 : 45) ? frame / 30f : MathF.Max(.01f, fallback);
        return (windup, MathF.Max(0, cast - windup / (speed > 0 ? speed : 1f)));
    }
}
