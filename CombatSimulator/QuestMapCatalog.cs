using System;
using System.Numerics;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

// Resolve only explicitly listed maps and verify both the scene and the content type.
internal sealed record QuestMap(uint Zone, Vector3 Position, string Name, bool Estimated, bool TaskMap)
{
    internal static QuestMap? Resolve(uint battle, Func<uint, TerritoryType?> territory, Func<uint, Level?> level)
    {
        var (zone, anchor) = QuestMapAnchors.Lookup(battle);
        if (zone == 0 || territory(zone) is not { } t || t.RowId != zone ||
            level(anchor) is not { } l || !float.IsFinite(l.X + l.Y + l.Z) ||
            l.Territory.ValueNullable is not { } source || t.Bg.ExtractText().Length == 0 ||
            source.Bg.ExtractText() != t.Bg.ExtractText()) return null;

        bool taskMap = QuestMapAnchors.IsTaskMap(battle);
        if (taskMap)
        {
            if (t.TerritoryIntendedUse.RowId != 9 || source.RowId != zone ||
                t.ContentFinderCondition.ValueNullable is not { } cfc ||
                cfc.ContentLinkType != 5 || cfc.Content.RowId != battle) return null;
        }
        else if (t.TerritoryIntendedUse.RowId is not (0 or 1) || !t.IsInUse || t.IsPvpZone ||
            t.ExclusiveType != 0 || t.Map.RowId == 0 || t.QuestBattle.RowId != 0 ||
            t.ContentFinderCondition.RowId != 0 || t.ContentFinderCondition.ValueNullable?.Content.RowId != 0)
            return null;

        // Yanxia has no duty Level rows. Use the pre-battle objective on the same map.
        if (battle == 163)
        {
            if (source.RowId != zone || l.Object.RowId != 1020056) return null;
        }
        else if (source.QuestBattle.RowId != battle || l.Type is not (40 or 8 or 9)) return null;
        return new(zone, new(l.X, l.Y, l.Z), t.PlaceName.Value.Name.ExtractText(), l.Type != 40, taskMap);
    }
}
