// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Dev;

/// <summary>Whose armour comes off, when, and which slots (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface IKoStripSettings
{
    ArmorDetachmentTrigger KoStripTrigger { get; }
    bool KoStripAllies { get; }
    bool KoStripEnemies { get; }
    bool KoStripHead { get; }
    bool KoStripBody { get; }
    bool KoStripHands { get; }
    bool KoStripLegs { get; }
    bool KoStripFeet { get; }
    bool KoStripEars { get; }
    bool KoStripNeck { get; }
    bool KoStripWrists { get; }
    bool KoStripRFinger { get; }
    bool KoStripLFinger { get; }
}
