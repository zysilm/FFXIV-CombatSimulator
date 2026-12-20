// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>How many enemies can be active at once (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface INpcSelectorSettings
{
    int MaxTargets { get; }
}
