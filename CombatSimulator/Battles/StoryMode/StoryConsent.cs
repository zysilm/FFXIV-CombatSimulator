// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
namespace CombatSimulator.StoryMode;

/// <summary>
/// The "Story mode" checkbox: ticking it on asks first (spoilers, texts written by AI), every time; unticking is at once.
/// Pure state: the setting stays off until the answer is "Turn on".
/// </summary>
internal sealed class StoryConsent
{
    /// <summary>The confirmation popup is up.</summary>
    internal bool Asking { get; private set; }

    /// <summary>The checkbox was clicked to <paramref name="on"/>. Returns the setting's value now: off either way,
    /// since on waits for <see cref="Answer"/>.</summary>
    internal bool Ticked(bool on)
    {
        Asking = on;
        return false;
    }

    /// <summary>"Turn on" (true) or "Cancel" / the popup closed (false). Returns the setting's new value, null when nothing was asked.</summary>
    internal bool? Answer(bool turnOn)
    {
        if (!Asking) return null;
        Asking = false;
        return turnOn;
    }
}
