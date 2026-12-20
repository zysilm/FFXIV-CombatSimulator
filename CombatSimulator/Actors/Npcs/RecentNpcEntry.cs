// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator;

[Serializable]
public class RecentNpcEntry
{
    public uint BNpcBaseId { get; set; }
    public uint BNpcNameId { get; set; }
    public uint ModelCharaId { get; set; }
    public Npcs.NpcCatalogType Type { get; set; } = Npcs.NpcCatalogType.BNpc;
    public Npcs.NpcCatalogSource Source { get; set; } = Npcs.NpcCatalogSource.BNpcBase;
}
