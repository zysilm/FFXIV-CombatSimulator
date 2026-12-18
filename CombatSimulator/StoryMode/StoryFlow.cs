// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;

namespace CombatSimulator.StoryMode;

/// <summary>
/// What one Fight Only battle in story mode goes through: asked (popup), confirmed (travelling), fighting,
/// and after a defeat the story, a moment after the banner. Pure state; the first outcome of a fight stands.
/// </summary>
internal sealed class StoryFlow
{
    internal const long DefeatDelayMs = 2500;

    internal enum Step { Idle, Asking, Waiting, Fighting }

    private Action? start;
    private bool decided;
    private long lostAt;

    internal Step Now { get; private set; }
    internal uint Battle { get; private set; }
    internal uint Zone { get; private set; }
    /// <summary>The fight is lost and its banner is up: the story's words replace the normal ones.</summary>
    internal bool Lost { get; private set; }
    internal bool DefeatOpen { get; private set; }

    internal void Offer(uint battle, uint zone, Action begin)
    {
        Clear();
        (Battle, Zone, start, Now) = (battle, zone, begin, Step.Asking);
    }

    internal void Confirm()
    {
        if (Now != Step.Asking || start is not { } begin) return;
        start = null;
        Now = Step.Waiting;
        begin(); // may start the battle at once
    }

    internal void Cancel() { if (Now == Step.Asking) Clear(); }
    internal void CloseDefeat() => DefeatOpen = false;

    internal void Clear()
    {
        start = null;
        Now = Step.Idle;
        decided = Lost = DefeatOpen = false;
    }

    /// <summary>A battle started: this one, or any other (0: not from the battle list).</summary>
    internal void Started(uint battle)
    {
        if (Now == Step.Waiting && battle == Battle) Now = Step.Fighting;
        else Clear();
    }

    internal void Outcome(bool won, long now)
    {
        if (Now != Step.Fighting || decided) return;
        decided = true;
        if (won) return;
        Lost = true;
        lostAt = now;
    }

    /// <summary>The battle was reset (still active: the same fight again) or stopped. An open story stays readable after a stop.</summary>
    internal void Reset(bool active)
    {
        decided = Lost = false;
        if (active) DefeatOpen = false;
        else if (Now == Step.Fighting) Now = Step.Idle;
    }

    /// <summary>Every frame: opens the defeat story when it is due and forgets a start that came to nothing.</summary>
    internal void Tick(long now, bool travelling, bool active)
    {
        if (Now == Step.Waiting && !travelling && !active) Clear();
        if (Lost && lostAt != 0 && now - lostAt >= DefeatDelayMs) { DefeatOpen = true; lostAt = 0; }
    }
}
