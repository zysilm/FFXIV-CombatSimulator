// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Npcs;

/// <summary>
/// Human/DemiHuman/Monster are real ModelChara categories. BNpc and ENpc remain as legacy recipe
/// filters so existing JSON continues to mean "use this source sheet" rather than a model kind.
/// </summary>
public enum NpcCatalogType
{
    BNpc,
    ENpc,
    Human,
    DemiHuman,
    Monster,
}

public enum NpcCatalogSource
{
    BNpcBase,
    ENpcBase,
    ModelChara,
}
