// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace CombatSimulator.Voice;

/// <summary>
/// The settings of the enemies' voices (docs/PLUGIN_ARCHITECTURE.md §7). Read-only but for
/// <see cref="EnemyVoicePersonaOverrides"/>, which a hand-picked voice changes and saves.
/// </summary>
public interface IVoiceSettings
{
    bool EnableEnemyVoices { get; }
    bool EnemyVoiceBubbles { get; }
    float EnemyVoiceLineGap { get; }
    float EnemyVoiceVolume { get; }
    float EnemyVoiceAllyDeathRadius { get; }
    bool EnemyVoiceGuaranteeKills { get; }
    bool EnemyVoiceDefeatTaunts { get; }
    float EnemyVoiceDefeatTauntInterval { get; }
    bool EnemyVoiceAllowStoryCharacters { get; }
    /// <summary>The stored dictionary itself: edited in place, then <see cref="Save"/>.</summary>
    Dictionary<string, string> EnemyVoicePersonaOverrides { get; }
    /// <summary>The stored labels; only read.</summary>
    IReadOnlyDictionary<string, Dictionary<string, List<int>>> EnemyVoiceEntryLabels { get; }
    void Save();
}
