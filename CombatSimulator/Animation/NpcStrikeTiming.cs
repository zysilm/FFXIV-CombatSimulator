using System;

namespace CombatSimulator.Animation;

// Fly text is an authored timing hint, not a collision event. Restrict its use
// to readable single strikes and prefer a nearby target effect when present.
internal struct NpcStrikeTiming
{
    private int flyCount, fly, impact;
    private bool ambiguous;

    internal void FlyText(int frame)
    {
        flyCount++;
        fly = frame;
    }

    internal void Impact(int frame)
    {
        if (frame <= 0 || (impact != 0 && impact != frame)) ambiguous = true;
        impact = frame;
    }

    internal void Reject() => ambiguous = true;

    internal int Frame => !ambiguous && flyCount == 1 && fly is >= 9 and <= 45 &&
        (impact == 0 || impact is >= 9 and <= 45 && Math.Abs(impact - fly) <= 4)
        ? (impact == 0 ? fly : impact) : 0;

    internal static (float Windup, float LeadIn) Plan(int frame, float fallback, float cast)
    {
        float windup = frame is >= 9 and <= 45 ? frame / 30f : MathF.Max(.01f, fallback);
        return (windup, MathF.Max(0, cast - windup));
    }
}
