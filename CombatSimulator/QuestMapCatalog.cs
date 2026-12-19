using System;
using System.Collections.Generic;
using System.Numerics;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

// Resolve only explicitly listed maps and verify both the scene and the content type.
internal sealed record QuestMap(uint Zone, Vector3 Position, string Name, bool Estimated, bool TaskMap)
{
    internal static QuestMap? Resolve(uint battle, Func<uint, TerritoryType?> territory, Func<uint, Level?> level, bool eventMap = false)
    {
        // An earlier fight happens on its quest battle's maps, at its own place.
        if (PreBattle.Find(battle) is { } pre)
            return Resolve(pre.Battle, territory, level, eventMap) is { } shared
                ? shared with { Position = pre.Point, Estimated = true } : null;
        if (FieldBattle.Find(battle) is { Point: { } landing } solo)
        {
            // The duty map is the only map. Both requests land on it.
            if (territory(solo.EventZone) is not { } own || own.RowId != solo.EventZone ||
                own.TerritoryIntendedUse.RowId != 29 || own.IsPvpZone ||
                own.ContentFinderCondition.ValueNullable is not { } entry ||
                entry.ContentLinkType != 1 || entry.Content.RowId != solo.Instance ||
                entry.TerritoryType.RowId != solo.EventZone || own.Bg.ExtractText().Length == 0 ||
                !float.IsFinite(landing.X + landing.Y + landing.Z)) return null;
            return new(own.RowId, landing, own.PlaceName.Value.Name.ExtractText(), true, true);
        }
        if (FieldBattle.Find(battle) is { } field)
        {
            if (territory(field.EventZone) is not { } sourceZone || sourceZone.RowId != field.EventZone ||
                sourceZone.TerritoryIntendedUse.RowId != 29 ||
                sourceZone.ContentFinderCondition.ValueNullable is not { } finderRow ||
                finderRow.ContentLinkType != 1 || finderRow.Content.RowId != field.Instance ||
                finderRow.TerritoryType.RowId != field.EventZone ||
                territory(field.Field) is not { } dest || dest.RowId != field.Field ||
                dest.TerritoryIntendedUse.RowId != 1 || dest.ExclusiveType != 0 ||
                dest.ContentFinderCondition.RowId != 0 || !dest.IsInUse || dest.IsPvpZone ||
                dest.Bg.ExtractText().Length == 0 || dest.Bg.ExtractText() != sourceZone.Bg.ExtractText() ||
                level(field.Anchor) is not { Type: 40 or 45 } start || start.Territory.RowId != dest.RowId ||
                !float.IsFinite(start.X + start.Y + start.Z)) return null;
            // The duty map shares the field's layout, so the same point is on its floor.
            var spot = QuestMapAnchors.Landing(battle) ?? new Vector3(start.X, start.Y, start.Z);
            if (eventMap)
                return sourceZone.IsPvpZone ? null
                    : new(sourceZone.RowId, spot, sourceZone.PlaceName.Value.Name.ExtractText(), true, true);
            return new(dest.RowId, spot, dest.PlaceName.Value.Name.ExtractText(), true, false);
        }
        if (DutyBattle.Find(battle) is { } duty)
        {
            // Instance content (link 1): dungeons, trials, raids, Variant dungeons (4, or 57 and 58 for the criterion
            // versions) and the Masked Carnivale arena (45). Save the Queen is public content (link 3, ContentType 29):
            // the field operation maps (48) and the Delubrum Reginae duties (52, 53); its content row is the PublicContent row.
            bool queen = duty.Type == DutyType.SaveTheQueen;
            if (territory(duty.Zone) is not { } zoneRow || zoneRow.RowId != duty.Zone ||
                zoneRow.TerritoryIntendedUse.RowId is not (3 or 4 or 8 or 10 or 16 or 17 or 45 or 48 or 52 or 53 or 57 or 58) ||
                queen != (zoneRow.TerritoryIntendedUse.RowId is 48 or 52 or 53) || !zoneRow.IsInUse || zoneRow.IsPvpZone ||
                zoneRow.ContentFinderCondition.ValueNullable is not { } content ||
                content.ContentLinkType != (queen ? 3 : 1) || (content.Content.RowId != duty.ContentRow && !SharedArena(duty, content)) ||
                queen != (content.ContentType.RowId == 29) ||
                content.TerritoryType.RowId != duty.Zone || zoneRow.Bg.ExtractText().Length == 0) return null;

            Vector3 position;
            if (duty.LayoutPoint is { } point) position = point;
            else if (level(duty.Anchor) is { Type: 51 } marker &&
                marker.Territory.ValueNullable is { } origin &&
                origin.Bg.ExtractText() == zoneRow.Bg.ExtractText())
                position = new(marker.X, marker.Y, marker.Z);
            else return null;
            if (duty.LandingY is float floor) position.Y = floor;
            if (!float.IsFinite(position.X + position.Y + position.Z)) return null;
            return new(duty.Zone, position, zoneRow.PlaceName.Value.Name.ExtractText(), true, true);
        }
        if (QuestMapAnchors.EventOnly(battle) is { } only)
        {
            // The event map is the only map: it must carry this quest battle and its duty finder entry.
            if (territory(only.Zone) is not { } alone || alone.RowId != only.Zone || alone.TerritoryIntendedUse.RowId != 9 ||
                alone.QuestBattle.RowId != battle || alone.Bg.ExtractText().Length == 0 ||
                alone.ContentFinderCondition.ValueNullable is not { } link || link.ContentLinkType != 5 || link.Content.RowId != battle ||
                !float.IsFinite(only.Point.X + only.Point.Y + only.Point.Z)) return null;
            return new(alone.RowId, only.Point, alone.PlaceName.Value.Name.ExtractText(), true, true);
        }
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

        var at = QuestMapAnchors.Landing(battle) ?? new Vector3(l.X, l.Y, l.Z);
        bool placed = QuestMapAnchors.Landing(battle) != null;
        // Yanxia (163, 178) and the Fringes (159) have no duty Level rows. Use the NPC of the quest on the same map.
        var anchored = QuestMapAnchors.FieldAnchored(battle);
        if (anchored is { } npc)
        {
            if (source.RowId != zone || l.Object.RowId != npc.Object) return null;
        }
        else if (source.QuestBattle.RowId != battle || l.Type is not (40 or 8 or 9)) return null;
        if (eventMap && !taskMap)
        {
            // A field-anchored battle names its event map, all other anchors belong to the duty.
            var eventZone = anchored?.EventZone ?? source.RowId;
            if (territory(eventZone) is not { } target || target.RowId != eventZone ||
                target.QuestBattle.RowId != battle || target.TerritoryIntendedUse.RowId != 9 ||
                target.Bg.ExtractText() != t.Bg.ExtractText() ||
                target.ContentFinderCondition.ValueNullable is not { } finder ||
                finder.ContentLinkType != 5 || finder.Content.RowId != battle) return null;
            return new(eventZone, at, target.PlaceName.Value.Name.ExtractText(), placed || l.Type != 40, true);
        }
        return new(zone, at, t.PlaceName.Value.Name.ExtractText(), placed || l.Type != 40, taskMap);
    }

    // The Masked Carnivale's 32 stages are fought in one territory (796), whose own duty finder row is the first stage:
    // any stage of the arena stands on it (Tests/QuestBattle checks each stage's own duty finder row).
    private static bool SharedArena(DutyBattle duty, ContentFinderCondition content)
        => duty.Type == DutyType.Carnivale && content.ContentType.RowId == 27 && content.Content.RowId is >= 35001 and <= 35032;

    // What Fight Only can offer: the open-world map, the event map, either or both.
    internal static (QuestMap? Normal, QuestMap? Event) ResolveBoth(uint battle, Func<uint, TerritoryType?> territory, Func<uint, Level?> level)
    {
        var normal = Resolve(battle, territory, level);
        var special = Resolve(battle, territory, level, true);
        return (normal is { TaskMap: false } ? normal : null, special is { TaskMap: true } ? special : null);
    }
}

// The journal groups quests the same way: section, then category, then genre.
internal static class QuestCategory
{
    internal static readonly string[] Names = ["All battles", "Main Scenario", "Side Quests", "Class & Job Quests", "Role Quests"];

    // Sections 0 and 1 hold the main scenario and section 6 class and job quests,
    // where category 95 is the role quests. Everything else is a side quest.
    internal static int Classify(Quest quest)
    {
        if (quest.JournalGenre.ValueNullable?.JournalCategory.ValueNullable is not { } category) return 2;
        var section = category.JournalSection.RowId;
        return section is 0 or 1 ? 1 : section != 6 ? 2 : category.RowId == 95 ? 4 : 3;
    }

    // QuestBattle rows whose Quest column names no quest row (the sheet holds 852184 and the like), and the quest
    // that starts each. A second quest row of the same name shares the battle (19 with 65824, 50 with 65993, 54 with
    // 65683, 13 with 66276): the listed one carries the main scenario or class journal group, so the battle stands under it.
    internal static readonly Dictionary<uint, uint> QuestOverrides = new() { [13] = 69398, [19] = 65797, [50] = 65992, [54] = 65627 };

    // The quest a QuestBattle row stands for: every reader of the row's Quest column goes through here.
    internal static uint QuestOfRow(uint battle, uint rowQuest) => QuestOverrides.GetValueOrDefault(battle, rowQuest);

    // Zero for dungeons, trials and unknown rows.
    internal static uint QuestOf(uint battle, Func<uint, QuestBattle?> row)
    {
        // An earlier fight belongs to its main entry's quest.
        battle = PreBattle.QuestBattleOf(battle);
        if (FieldBattle.Find(battle) is { } field) return field.Quest;
        if (DutyBattle.Find(battle) != null || row(battle) is not { } quest) return 0;
        return QuestOverrides.GetValueOrDefault(battle, quest.Quest.RowId);
    }
}
