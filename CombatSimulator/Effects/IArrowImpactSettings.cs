// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace CombatSimulator.Effects;

/// <summary>The settings of the arrows lodged in bodies (docs/PLUGIN_ARCHITECTURE.md §7). Read-only but for
/// <see cref="ArrowImpactPreferredSpots"/>, whose old entries are converted once and saved.</summary>
public interface IArrowImpactSettings
{
    bool ArrowImpactEnabled { get; }
    /// <summary>The stored list itself: edited in place, then <see cref="Save"/>.</summary>
    List<string> ArrowImpactPreferredSpots { get; }
    int ArrowImpactMaxPerTarget { get; }
    bool ArrowImpactFallAway { get; }
    float ArrowImpactLingerSeconds { get; }
    bool ArrowImpactBleed { get; }
    void Save();
}
