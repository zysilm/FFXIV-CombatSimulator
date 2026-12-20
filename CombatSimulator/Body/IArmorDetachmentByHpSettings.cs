// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Dev;

/// <summary>The piece that comes off at each HP line (docs/PLUGIN_ARCHITECTURE.md §7);
/// <see cref="HitStripLines.NoSlot"/> = none. Read-only.</summary>
public interface IArmorDetachmentByHpSettings
{
    int ArmorDetachSlotAt75 { get; }
    int ArmorDetachSlotAt50 { get; }
    int ArmorDetachSlotAt25 { get; }
}
