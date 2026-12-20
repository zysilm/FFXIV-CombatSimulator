// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Animation;

/// <summary>How a separated garment holds on, slides, tears and expires (docs/PLUGIN_ARCHITECTURE.md §7).
/// Read-only.</summary>
public interface IDismembermentSettings
{
    /// <summary>The parts that stay on the body: sums of the GarmentTether.Top* bits.</summary>
    int KoStripTopHolds { get; }
    /// <summary>The same of the GarmentTether.Lower* bits.</summary>
    int KoStripLowerHolds { get; }
    int KoStripHoldSlip { get; }
    float KoStripTopSlideDistance { get; }
    float KoStripLowerSlideDistance { get; }
    bool KoStripTearing { get; }
    bool KoStripLowerTearing { get; }
    bool KoStripStraightTear { get; }
    int KoStripTearWidth { get; }
    /// <summary>A sum of <see cref="TearLocation"/> bits.</summary>
    int KoStripTearLocations { get; }
    bool KoStripCloneAutoExpireEnabled { get; }
    float KoStripCloneAutoExpireSeconds { get; }
}
