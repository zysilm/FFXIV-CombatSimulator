// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.Effects;

/// <summary>The game's "mute background music" switch, as the state machine below sees it.</summary>
public interface IMusicMuteSwitch
{
    /// <summary>Reads whether the game's BGM is muted; false when it cannot be read.</summary>
    bool TryRead(out bool muted);

    /// <summary>Mutes or unmutes the game's BGM; false when it could not be written.</summary>
    bool TryWrite(bool muted);
}

/// <summary>
/// "Stop music while you are down": mutes the game's BGM while the player is down in the simulation and
/// gives the user's own setting back afterwards. It never touches the game itself, only the switch, and it
/// only ever undoes a mute it made:
/// <list type="bullet">
/// <item>BGM already muted when the player goes down: left alone, and left muted afterwards;</item>
/// <item>the user turns BGM back on while down: theirs from then on; not muted again until the next time down;</item>
/// <item>the user mutes it again later while down: still theirs, left muted;</item>
/// <item>anything that ends "down" (revive, reset, new battle, stop, option off, zone change, logout,
/// unload) unmutes, if the mute is still ours.</item>
/// </list>
/// Level-triggered: the caller says every frame whether the player should be in silence; no event is needed.
/// Free of game types so it runs offline (Tests/DeathMusic).
/// </summary>
public sealed class DeathMusicMute
{
    private readonly IMusicMuteSwitch musicSwitch;
    private readonly Action<string> log;

    // We muted the BGM and it is still muted: ours to undo.
    private bool ownsMute;
    // This time down has been dealt with (muted, found muted, or handed to the user); cleared once up again.
    private bool handledThisDown;

    public DeathMusicMute(IMusicMuteSwitch musicSwitch, Action<string> log)
    {
        this.musicSwitch = musicSwitch;
        this.log = log;
    }

    /// <summary>True while the BGM is muted by us (and not yet given back).</summary>
    public bool OwnsMute => ownsMute;

    /// <summary>
    /// Called every frame. <paramref name="shouldBeSilent"/>: the option is on, a simulated battle runs and the
    /// player is down in it. <paramref name="releaseReason"/> names why silence ends, for the log.
    /// </summary>
    public void Update(bool shouldBeSilent, string releaseReason)
    {
        if (ownsMute)
        {
            if (!musicSwitch.TryRead(out var muted))
                return;
            if (!muted)
            {
                // The user turned the music back on themselves: their choice stands.
                ownsMute = false;
                log("DeathMusic: BGM unmuted by the user while down; leaving it to them until the next time down.");
                return;
            }
            if (!shouldBeSilent)
                Release(releaseReason);
            return;
        }

        if (!shouldBeSilent)
        {
            handledThisDown = false;
            return;
        }
        if (handledThisDown)
            return;

        if (!musicSwitch.TryRead(out var wasMuted))
            return; // try again next frame
        handledThisDown = true;
        if (wasMuted)
        {
            log("DeathMusic: player down, BGM was already muted (IsSndBgm=1); left alone.");
            return;
        }
        if (!musicSwitch.TryWrite(true))
        {
            log("DeathMusic: player down, BGM was on (IsSndBgm=0) but muting it failed; left alone.");
            return;
        }
        ownsMute = true;
        log("DeathMusic: player down — BGM muted (it was on, IsSndBgm=0).");
    }

    /// <summary>
    /// Gives the music back now if the mute is ours (zone change, logout, unload); the next time down starts afresh.
    /// </summary>
    public void Release(string reason)
    {
        handledThisDown = false;
        if (!ownsMute)
            return;
        ownsMute = false;
        if (musicSwitch.TryRead(out var muted) && !muted)
        {
            log($"DeathMusic: {reason} — BGM already back on (changed by the user); nothing to restore.");
            return;
        }
        if (musicSwitch.TryWrite(false))
            log($"DeathMusic: {reason} — BGM restored (unmuted; it was on before the player went down).");
        else
            log($"DeathMusic: {reason} — restoring BGM failed; it stays muted (IsSndBgm=1).");
    }
}
