// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.ActionCombat;

// The rules of the player's guard and of the counter a guard earns during a skill, free of the game
// (Tests/PlayerCounter, Tests/CombatReplay): the guard's timers, the skill in progress, how the guard ring's
// speed becomes the counter's damage multiplier.

/// <summary>What a guard press did.</summary>
public enum GuardPress
{
    /// <summary>The guard opened.</summary>
    Opened,
    /// <summary>A guard cycle is running: the press is remembered and the guard opens when the cycle ends.</summary>
    Buffered,
    /// <summary>As <see cref="Buffered"/>, and a press was already waiting (it is the latest that counts; nothing changes).</summary>
    AlreadyBuffered,
    /// <summary>The player is down: nothing.</summary>
    Dead,
}

/// <summary>
/// The guard's own clock. One guard cycle lasts as long as the guard animation: a press opens a short active
/// window at its start, then the guard recovers until the animation is over. Each attack absorbed in the window
/// replays the animation and keeps the window open for the chain window, up to the chain's cap; so after a chain
/// too the guard is free again when the pose it last showed has ended. A press during a cycle (active or
/// recovering) is not lost: it is remembered, one at most, and the guard opens by itself on the frame the cycle
/// ends. Nothing else locks a guard out: it may be pressed during the player's own attacks.
/// </summary>
public sealed class GuardTimers
{
    /// <summary>Seconds the guard still absorbs attacks.</summary>
    public float Active { get; private set; }
    /// <summary>Seconds of guard animation left (from the press, or from the last attack absorbed).</summary>
    public float Animation { get; private set; }
    /// <summary>A press is waiting for the cycle to end.</summary>
    public bool Buffered { get; private set; }
    /// <summary>Attacks absorbed by the chain in progress.</summary>
    public int ChainCount { get; private set; }
    /// <summary>Attacks absorbed by the last chain that ended.</summary>
    public int LastChainCount { get; private set; }

    public bool IsActive => Active > 0f;
    /// <summary>Seconds until a new guard can open (0: now).</summary>
    public float CycleRemaining => MathF.Max(Active, Animation);
    /// <summary>The window has shut and the animation is still playing.</summary>
    public bool IsRecovering => Active <= 0f && Animation > 0f;

    /// <summary>
    /// The guard is pressed (a real press: a held key does not repeat). Free: it opens, for
    /// <paramref name="activeWindow"/> seconds of a cycle of <paramref name="animationSeconds"/>. In a cycle: the
    /// press waits for its end.
    /// </summary>
    public GuardPress Press(bool canGuard, float activeWindow, float animationSeconds)
    {
        if (!canGuard)
            return GuardPress.Dead;
        if (CycleRemaining > 0f)
        {
            var already = Buffered;
            Buffered = true;
            return already ? GuardPress.AlreadyBuffered : GuardPress.Buffered;
        }
        Open(activeWindow, animationSeconds);
        return GuardPress.Opened;
    }

    /// <summary>The guard opens: the active window, at the start of one guard animation.</summary>
    public void Open(float activeWindow, float animationSeconds)
    {
        Active = MathF.Max(0.01f, activeWindow);
        Animation = MathF.Max(Active, animationSeconds);
        ChainCount = 0;
        Buffered = false;
    }

    /// <summary>
    /// Time passes. Returns how many attacks the chain absorbed if its window shut in this step, else -1.
    /// <paramref name="openBuffered"/>: the cycle ended in this step with a press waiting; the caller opens the
    /// guard now (<see cref="Open"/>).
    /// </summary>
    public int Tick(float dt, out bool openBuffered)
    {
        openBuffered = false;
        var ended = -1;
        var inCycle = CycleRemaining > 0f;
        if (Active > 0f)
        {
            Active = MathF.Max(0f, Active - dt);
            if (Active <= 0f)
                ended = EndChain();
        }
        if (Animation > 0f)
            Animation = MathF.Max(0f, Animation - dt);
        if (Buffered && CycleRemaining <= 0f)
        {
            Buffered = false;
            openBuffered = inCycle;
        }
        return ended;
    }

    /// <summary>
    /// An attack is absorbed: the guard animation plays again from its start (<paramref name="animationSeconds"/>).
    /// The window stays open for the chain window, unless this was the chain's last (<paramref name="maxChain"/>):
    /// then the window shuts now. Returns the chain's count if it ended, else -1.
    /// </summary>
    public int Absorb(int maxChain, float chainWindow, float animationSeconds)
    {
        ChainCount++;
        Animation = MathF.Max(Animation, animationSeconds);
        if (maxChain > 0 && ChainCount >= maxChain)
            return EndChain();
        Active = MathF.Max(Active, MathF.Max(0.01f, chainWindow));
        return -1;
    }

    private int EndChain()
    {
        Active = 0f;
        var count = LastChainCount = ChainCount;
        ChainCount = 0;
        return count;
    }

    public void Reset()
    {
        Active = 0f;
        Animation = 0f;
        Buffered = false;
        ChainCount = 0;
    }

    /// <summary>
    /// The authored length of an action timeline in seconds, from its TMB file (the header's duration in frames
    /// at 30 a second), or null when the file is not a readable timeline.
    /// </summary>
    public static float? TimelineSeconds(byte[]? tmb)
    {
        // "TMLB" size count, then the header item: "TMDH" size id(2) pad(2) duration(2).
        if (tmb == null || tmb.Length < 28 ||
            tmb[0] != (byte)'T' || tmb[1] != (byte)'M' || tmb[2] != (byte)'L' || tmb[3] != (byte)'B' ||
            tmb[12] != (byte)'T' || tmb[13] != (byte)'M' || tmb[14] != (byte)'D' || tmb[15] != (byte)'H')
            return null;
        var frames = BitConverter.ToInt16(tmb, 24);
        return frames > 0 ? frames / 30f : null;
    }
}

/// <summary>
/// The skill of the player's in progress: from its key press to the end of its animation. A guard that succeeds
/// meanwhile earns one counter, the first only. A basic attack is not a skill and opens nothing.
/// </summary>
public sealed class PlayerSkillWindow
{
    public uint ActionId { get; private set; }
    public float Duration { get; private set; }
    public float Remaining { get; private set; }
    public bool CounterTaken { get; private set; }

    public bool InProgress => Remaining > 0f;

    /// <summary>A skill is pressed (it replaces whatever was in progress).</summary>
    public void Begin(uint actionId, float duration)
    {
        ActionId = actionId;
        Duration = MathF.Max(0f, duration);
        Remaining = Duration;
        CounterTaken = false;
    }

    public void Tick(float dt)
    {
        if (Remaining > 0f)
            Remaining = MathF.Max(0f, Remaining - dt);
    }

    public void Clear()
    {
        ActionId = 0;
        Duration = 0f;
        Remaining = 0f;
        CounterTaken = false;
    }

    /// <summary>A guard has just succeeded: does it earn a counter (a skill in progress that has not had one)?</summary>
    public bool CounterAvailable => InProgress && !CounterTaken;

    /// <summary>The skill's one counter is used.</summary>
    public void TakeCounter() => CounterTaken = true;
}

/// <summary>
/// The counter's damage multiplier from the guard ring. The ring (Gui/OsuParryOverlay) shrinks linearly onto its
/// target over the enemy strike's windup, played at the enemy's animation speed; its speed is how many times a
/// second it would close: animation speed / windup. The faster the ring, the bigger the reward, linearly, between
/// the slowest and the fastest ring an attack can have.
/// </summary>
public static class GuardRing
{
    /// <summary>The slowest ring: a strike cued at frame 60 of its animation (the latest cue a windup takes).</summary>
    public const float SlowestShrinkSeconds = 60f / 30f;
    /// <summary>The fastest ring: a strike cued at frame 9 (the earliest), which is also the shortest uncued windup.</summary>
    public const float FastestShrinkSeconds = 9f / 30f;
    public const float MinMultiplier = 1.5f;
    public const float MaxMultiplier = 4.0f;
    /// <summary>The word drawn over a counter's damage number.</summary>
    public const string CounterLabel = "Counter";

    /// <summary>Closes per second of a ring that shrinks over <paramref name="windupSeconds"/> of animation played at <paramref name="animationSpeed"/>.</summary>
    public static float ShrinkSpeed(float windupSeconds, float animationSpeed)
    {
        if (!float.IsFinite(windupSeconds) || windupSeconds <= 0f)
            return 1f / FastestShrinkSeconds;
        var speed = float.IsFinite(animationSpeed) && animationSpeed > 0f ? animationSpeed : 1f;
        return speed / windupSeconds;
    }

    public static float CounterMultiplier(float shrinkSpeed)
    {
        const float slow = 1f / SlowestShrinkSeconds;
        const float fast = 1f / FastestShrinkSeconds;
        if (!float.IsFinite(shrinkSpeed))
            return MinMultiplier;
        var t = Math.Clamp((shrinkSpeed - slow) / (fast - slow), 0f, 1f);
        return MinMultiplier + (MaxMultiplier - MinMultiplier) * t;
    }
}
