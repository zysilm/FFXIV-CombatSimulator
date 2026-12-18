// Frozen copy of CombatSimulator/Animation/NpcStrikeTiming.cs before the projectile strike frame (git HEAD ea8d00c):
// the A/B baseline. Do not edit.
using System;
using System.Collections.Generic;

namespace RangedTimingBaseline;

// Fly text is an authored timing hint, not a collision event. Restrict its use
// to readable single strikes and prefer a nearby target effect when present.
internal struct OldNpcStrikeTiming
{
    private int flyCount, fly, impact;
    private bool ambiguous;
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
    internal bool Rejected { get; private set; }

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

    internal void Reject() => Rejected = ambiguous = true;

    internal int Frame => !ambiguous && flyCount == 1 && fly is >= 9 and <= 45 &&
        (impact == 0 || impact is >= 9 and <= 45 && Math.Abs(impact - fly) <= 4)
        ? (impact == 0 ? fly : impact) : 0;

    internal static float Rate(float speed) =>
        float.IsFinite(speed) && speed is >= 0f and <= 100f ? speed : 1f;

    internal static (float Windup, float LeadIn) Plan(int frame, float fallback, float cast, float speed = 1f, bool motionCue = false)
    {
        float windup = frame >= 9 && frame <= (motionCue ? 60 : 45) ? frame / 30f : MathF.Max(.01f, fallback);
        return (windup, MathF.Max(0, cast - windup / (speed > 0 ? speed : 1f)));
    }
}
