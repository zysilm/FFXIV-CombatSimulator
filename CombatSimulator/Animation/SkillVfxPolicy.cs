namespace CombatSimulator.Animation;

// All simulated non-player emitters share the same interval, including delayed impacts.
internal sealed class SkillVfxPolicy
{
    private long next;
    internal bool Allow(bool enabled, bool player, int mode, bool near, long now)
    {
        if (!enabled) return false;
        if (player || mode <= 0) return true;
        if (mode >= 2 || !near || now < next) return false;
        next = now + 500;
        return true;
    }

    internal static bool UseBasicFeedback(bool enabled, bool player, int mode)
        => !enabled || (!player && mode > 0);

    internal void Reset() => next = 0;
}
