// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.Camera.DeathShots;

/// <summary>
/// The Duel Camera header's "Death transition": how the camera goes from the fight to the death shot when the player
/// goes down. The numbers are what is saved.
/// </summary>
public enum DeathShotTransition
{
    /// <summary>The death shot takes over at the moment of death and eases in to its shot (as it always has).</summary>
    Default = 0,
    /// <summary>The death shot takes over at the moment of death, but until the body comes to rest it frames the
    /// space the falling body takes up (<see cref="FallEnvelope"/>), widening with the fall from the camera's distance
    /// at the death, so little of it leaves the picture while it falls; then it eases to its shot.</summary>
    Focused = 1,
    /// <summary>The fight camera keeps the picture until the death pose holds (the death animation in its loop, or
    /// the ragdoll at rest: <see cref="DeathRestGate"/>); the death shot then takes over as it does at once otherwise.</summary>
    Delayed = 2,
    /// <summary>As <see cref="Focused"/>, framed tighter on the dying body alone (<see cref="FallFraming.Self"/>): the
    /// body fills more of the picture, and less of the opponent the fight camera was looking toward is in it.</summary>
    FocusedSelf = 3,
}

/// <summary>What a transition is told about the body on a frame between the death and the start of the shot.</summary>
public readonly record struct DeathWait(
    BodyPoints Points,
    float Dt,
    /// <summary>The death animation has started (deaths resolve a moment after the killing blow).</summary>
    bool DeathAnimationStarted,
    /// <summary>A ragdoll is armed for the body, or still to come.</summary>
    bool ExpectRagdoll,
    /// <summary>The positions come from the ragdoll's rigid bodies (its physics runs).</summary>
    bool PhysicsStarted);

/// <summary>
/// One way of going from the fight to the death shot, chosen by <see cref="DeathShotTransition"/> once per death. It
/// answers two questions at the death shot's one hand-over point: whether the shot may take the camera yet (asked
/// every frame from the death until it says yes), and whether the shot frames the whole fall before its own shot.
/// </summary>
public interface IDeathShotTransition
{
    DeathShotTransition Kind { get; }

    /// <summary>Whether it may hold the shot off at all. Only then is it asked (and fed the body): the others let the
    /// shot take the camera at the moment of death, untouched.</summary>
    bool CanWait { get; }

    /// <summary>How the shot frames the space the falling body takes up until the body rests
    /// (<see cref="DeathShotInput.FrameFall"/>); null: it does not.</summary>
    FallFraming? FramesFall { get; }

    /// <summary>Whether the death shot may take the camera now.</summary>
    bool MayBegin(in DeathWait wait);

    /// <summary>How long it has held the shot off so far, seconds.</summary>
    float Waited { get; }

    /// <summary>Why it let the shot begin (null while it holds it off, or when it never did).</summary>
    string? Why { get; }
}

public static class DeathShotTransitions
{
    /// <summary>The dropdown, in order.</summary>
    public static readonly DeathShotTransition[] Choices =
        { DeathShotTransition.Default, DeathShotTransition.Focused, DeathShotTransition.FocusedSelf, DeathShotTransition.Delayed };

    public static readonly string[] Labels = { "Default", "Focused", "Focused (self)", "Delayed" };

    /// <summary>The transition for one death (a saved value that is not a choice is Default).</summary>
    public static IDeathShotTransition Create(DeathShotTransition kind) => kind switch
    {
        DeathShotTransition.Focused => new ImmediateTransition(DeathShotTransition.Focused, FallFraming.Whole),
        DeathShotTransition.FocusedSelf => new ImmediateTransition(DeathShotTransition.FocusedSelf, FallFraming.Self),
        DeathShotTransition.Delayed => new DelayedTransition(),
        _ => new ImmediateTransition(DeathShotTransition.Default, null),
    };

    public static string Label(DeathShotTransition kind)
    {
        var i = Array.IndexOf(Choices, kind);
        return i >= 0 ? Labels[i] : Labels[0];
    }

    /// <summary>Default, Focused and Focused (self): the shot takes the camera at the moment of death.</summary>
    private sealed class ImmediateTransition : IDeathShotTransition
    {
        public ImmediateTransition(DeathShotTransition kind, FallFraming? framesFall)
        {
            Kind = kind;
            FramesFall = framesFall;
        }

        public DeathShotTransition Kind { get; }
        public bool CanWait => false;
        public FallFraming? FramesFall { get; }
        public float Waited => 0f;
        public string? Why => null;
        public bool MayBegin(in DeathWait wait) => true;
    }

    /// <summary>Delayed: the shot takes the camera once the death pose holds (<see cref="DeathRestGate"/>).</summary>
    private sealed class DelayedTransition : IDeathShotTransition
    {
        private readonly DeathRestGate gate = new();
        public DeathShotTransition Kind => DeathShotTransition.Delayed;
        public bool CanWait => true;
        public FallFraming? FramesFall => null;
        public float Waited => gate.Waited;
        public string? Why => gate.Why;
        public bool MayBegin(in DeathWait wait) => gate.Update(in wait);
    }
}

/// <summary>
/// "The death pose holds": the Delayed transition's start condition. After the death animation has started, the body
/// comes to rest — every one of the seven body points slower than <see cref="SettleDetector.Speed"/> for
/// <see cref="SettleDetector.Hold"/> s (the death shot's own "settled"): a death animation in its loop (a held pose),
/// or, when a ragdoll is armed for the body, its rigid bodies at rest (the animation coming to rest before the
/// ragdoll takes over does not count). Never later than <see cref="MaxWait"/> after the death (a body that never
/// comes to rest: dragged, twitching).
/// </summary>
public sealed class DeathRestGate
{
    /// <summary>The most it waits after the death, seconds.</summary>
    public const float MaxWait = 12f;

    private readonly SettleDetector settle = new();
    private bool lastPhysics, ready;

    public float Waited { get; private set; }
    public string? Why { get; private set; }

    public void Reset()
    {
        settle.Reset();
        lastPhysics = ready = false;
        Waited = 0f;
        Why = null;
    }

    /// <summary>Feeds one frame; true from the frame the shot may begin.</summary>
    public bool Update(in DeathWait wait)
    {
        if (ready) return true;
        var dt = float.IsFinite(wait.Dt) ? Math.Clamp(wait.Dt, 0f, 0.1f) : 0f;
        Waited += dt;
        if (Waited >= MaxWait)
            return Pass($"waited the most ({MaxWait:0} s)");
        // Before the death animation, and while the ragdoll is still to take over, a body at rest is not the death pose.
        if (!wait.DeathAnimationStarted || wait.ExpectRagdoll && !wait.PhysicsStarted)
        {
            settle.Reset();
            lastPhysics = wait.PhysicsStarted;
            return false;
        }
        // The positions change source (bones → rigid bodies): the rest is counted again on the new source.
        if (wait.PhysicsStarted != lastPhysics) settle.Reset();
        lastPhysics = wait.PhysicsStarted;
        if (settle.Update(wait.Points, dt))
            return Pass(wait.PhysicsStarted ? "ragdoll at rest" : "death pose holds (loop)");
        return false;
    }

    private bool Pass(string why)
    {
        ready = true;
        Why = why;
        return true;
    }
}
