// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;

namespace CombatSimulator.Effects;

/// <summary>
/// The game's own BGM mute (System config <c>IsSndBgm</c>, a UInt: 1 = muted; the "Mute" box next to the BGM
/// volume in System Configuration → Sound Settings), read and written through Dalamud's <see cref="IGameConfig"/>.
/// Muting silences the track; the game keeps playing it, so unmuting resumes from where it is now.
/// </summary>
public sealed class GameMusicMuteSwitch : IMusicMuteSwitch
{
    private readonly IGameConfig gameConfig;

    public GameMusicMuteSwitch(IGameConfig gameConfig) => this.gameConfig = gameConfig;

    public bool TryRead(out bool muted)
    {
        muted = false;
        try
        {
            if (!gameConfig.TryGet(SystemConfigOption.IsSndBgm, out uint value))
                return false;
            muted = value != 0;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool TryWrite(bool muted)
    {
        try
        {
            gameConfig.Set(SystemConfigOption.IsSndBgm, muted ? 1u : 0u);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
