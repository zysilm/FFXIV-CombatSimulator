// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.UpdateLog;

/// <summary>The settings of the update log window (docs/PLUGIN_ARCHITECTURE.md §7): shown once per version.</summary>
public interface IUpdateLogSettings
{
    bool ShowUpdateLogOnUpdate { get; }
    /// <summary>Written when the window was shown, then <see cref="Save"/>.</summary>
    string LastSeenUpdateLogVersion { get; set; }
    void Save();
}
