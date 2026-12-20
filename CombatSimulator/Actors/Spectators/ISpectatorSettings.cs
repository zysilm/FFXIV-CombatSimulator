// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace CombatSimulator.Spectators;

/// <summary>The crowd's chatter, emotes and reactions (docs/PLUGIN_ARCHITECTURE.md §7). The lists are the stored ones:
/// the controller repairs and converts old settings once at the start (replacing lists or editing them in place),
/// then calls <see cref="Save"/>; after that it only reads.</summary>
public interface ISpectatorSettings
{
    bool SpectatorChatterEnabled { get; }
    bool SpectatorChatterTtsBridge { get; }
    float SpectatorChatterChancePerSecond { get; }
    bool SpectatorOutcomeChatter { get; }
    bool SpectatorReactionEmotes { get; }

    List<uint> SpectatorEmoteIds { get; set; }
    List<string> SpectatorBattleChatterLines { get; set; }
    List<string> SpectatorDecisiveChatterLines { get; set; }
    List<string> SpectatorVictoryChatterLines { get; set; }
    List<string> SpectatorDefeatChatterLines { get; set; }
    /// <summary>The single pool of old versions; set to null once converted.</summary>
    List<string>? SpectatorChatterLines { get; set; }
    bool SpectatorCollectionReplaceRepairApplied { get; set; }
    void Save();
}
