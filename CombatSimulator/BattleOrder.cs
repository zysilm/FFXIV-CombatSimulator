using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

// The order Fight Only lists battles in, computed from the sheets by row id (never by text).
//
// Story order (all battles, quest groups): the main scenario position from ScenarioTree
// (its Unknown0 is the scenario guide's running order). A quest outside the main scenario
// sits right after the latest main scenario quest it requires (PreviousQuest, followed
// through its whole chain), then by its depth in its own chain, then level, then journal
// row. A chain without a main scenario prerequisite starts after the last main scenario quest
// of its expansion at or below its first quest's level. A duty sits right after the quest that unlocks it
// (Quest.InstanceContentUnlock), or by its required level the same way when none does.
// A duty's rooms run Boss 1, Boss 2, ... then the final boss; the earlier fights of a quest battle or of a duty's
// room (or final boss) Pre 1, Pre 2, ... then that entry.
//
// Duty order (Dungeon, Trial and Raid filters): the Duty Finder's own order,
// ContentFinderCondition.SortKey, then the rooms as above.
//
// The caller groups by expansion first; these ranks only order within it.
internal sealed class BattleOrder
{
    private readonly Dictionary<uint, int> story = new();
    private readonly Dictionary<uint, int> duty = new();

    internal int Story(QuestRoster roster) => story.GetValueOrDefault(roster.Battle, int.MaxValue);
    internal int Duty(QuestRoster roster) => duty.GetValueOrDefault(roster.Battle, int.MaxValue);

    private readonly record struct Key(int Anchor, int Step, int Level, int Journal, uint Owner, long Room, uint Battle) : IComparable<Key>
    {
        public int CompareTo(Key o)
        {
            int c = Anchor.CompareTo(o.Anchor);
            if (c == 0) c = Step.CompareTo(o.Step);
            if (c == 0) c = Level.CompareTo(o.Level);
            if (c == 0) c = Journal.CompareTo(o.Journal);
            if (c == 0) c = Owner.CompareTo(o.Owner);
            if (c == 0) c = Room.CompareTo(o.Room);
            if (c == 0) c = Battle.CompareTo(o.Battle);
            return c;
        }
    }

    // The final boss after every numbered room.
    // Each earlier fight (Pre N) of a room sits directly before it, in number order (the main entry is part 255).
    // The instance leads, so two duties with the same Duty Finder sort key keep their own rooms and earlier fights together.
    private static long RoomOrder(DutyBattle d, PreBattle? pre) =>
        ((long)d.Instance << 41) + (d.RoomNumber == 0 ? int.MaxValue : (long)d.RoomNumber) * 256 + (pre?.Number ?? 255);

    internal static BattleOrder Build(IEnumerable<QuestRoster> rosters, ExcelSheet<Quest> quests, ExcelSheet<QuestBattle> battles,
        ExcelSheet<ScenarioTree> scenario, ExcelSheet<ContentFinderCondition> duties, ExcelSheet<CompleteJournal> journal)
    {
        // Main scenario position per quest, and per expansion by level for the fallback.
        var msq = new Dictionary<uint, int>();
        foreach (var row in scenario)
            if (quests.GetRowOrDefault(row.RowId) is { } q && q.Name.ExtractText().Length > 0)
                msq[row.RowId] = (int)Math.Min(row.Unknown0, int.MaxValue - 1);
        var byLevel = new Dictionary<uint, List<(int Level, int Order)>>();
        foreach (var (id, order) in msq)
        {
            var q = quests.GetRow(id);
            if (!byLevel.TryGetValue(q.Expansion.RowId, out var list)) byLevel[q.Expansion.RowId] = list = new();
            list.Add((q.ClassJobLevel[0], order));
        }
        int AtLevel(uint expansion, int level) =>
            byLevel.TryGetValue(expansion, out var list) ? list.Where(m => m.Level <= level).Select(m => m.Order).DefaultIfEmpty(0).Max() : 0;

        // Journal (CompleteJournal) row per quest: the order of the Unending Journey.
        var journalRow = new Dictionary<uint, int>();
        foreach (var row in journal)
            if (row.Unknown0 != 0) journalRow.TryAdd(row.Unknown0 + 65536u, (int)row.RowId);

        // Latest main scenario prerequisite and depth in the quest's own chain. A chain that starts
        // outside the main scenario starts at its level's place, so a quest never sorts before one it requires.
        var memo = new Dictionary<uint, (int Anchor, int Depth)>();
        (int Anchor, int Depth) Chain(uint id, int guard)
        {
            if (msq.TryGetValue(id, out var own)) return (own, 0);
            if (memo.TryGetValue(id, out var known)) return known;
            if (guard > 400 || quests.GetRowOrDefault(id) is not { } q) return (-1, 0);
            memo[id] = (-1, 0);
            int anchor = -1, depth = 0;
            foreach (var prev in q.PreviousQuest)
            {
                if (prev.RowId == 0) continue;
                var (a, d) = Chain(prev.RowId, guard + 1);
                anchor = Math.Max(anchor, a);
                depth = Math.Max(depth, d);
            }
            if (anchor < 0) anchor = AtLevel(q.Expansion.RowId, q.ClassJobLevel[0]);
            return memo[id] = (anchor, depth + 1);
        }
        Key QuestKey(uint id, int extraStep, uint battle, long room)
        {
            if (quests.GetRowOrDefault(id) is not { } q) return new(int.MaxValue, 0, 0, int.MaxValue, id, room, battle);
            var (anchor, depth) = Chain(id, 0);
            int level = q.ClassJobLevel[0];
            return new(anchor, depth + extraStep, level, journalRow.GetValueOrDefault(id, int.MaxValue), id, room, battle);
        }

        // Duty finder rows by instance, and the quest that unlocks each instance.
        var finder = new Dictionary<uint, ContentFinderCondition>();
        foreach (var row in duties)
            if (row.ContentLinkType == 1 && row.Content.RowId != 0) finder.TryAdd(row.Content.RowId, row);
        // Save the Queen: duty finder rows of ContentType 29 link to a PublicContent row (link type 3).
        var publics = new Dictionary<uint, ContentFinderCondition>();
        foreach (var row in duties)
            if (row.ContentType.RowId == 29 && row.ContentLinkType == 3) publics.TryAdd(row.Content.RowId, row);
        var unlock = new Dictionary<uint, uint>();
        foreach (var q in quests)
            if (q.InstanceContentUnlock.RowId != 0 && q.Name.ExtractText().Length > 0 &&
                (!unlock.TryGetValue(q.InstanceContentUnlock.RowId, out var other) || Chain(q.RowId, 0).CompareTo(Chain(other, 0)) < 0))
                unlock[q.InstanceContentUnlock.RowId] = q.RowId;

        var storyKeys = new List<(uint Battle, Key Key)>();
        var dutyKeys = new List<(uint Battle, (int Sort, long Room, uint Battle) Key)>();
        foreach (var roster in rosters)
        {
            var pre = PreBattle.Find(roster.Battle);
            if (DutyBattle.Find(pre?.Battle ?? roster.Battle) is { } d)
            {
                // Save the Queen's duty finder row links to a PublicContent row (link 3, ContentType 29), not to an instance.
                ContentFinderCondition cfc = default;
                if (d.Type == DutyType.SaveTheQueen) publics.TryGetValue(d.ContentRow, out cfc);
                else finder.TryGetValue(d.Instance, out cfc);
                long room = RoomOrder(d, pre);
                // Duties unlocked together keep their duty finder order; the fights of one field operation their scene order.
                uint order = cfc.RowId == 0 || d.Type == DutyType.SaveTheQueen ? d.Instance : cfc.SortKey;
                Key key;
                // The Carnivale's stages are opened by a quest of their own expansion (DutyBattle.UnlockQuest).
                var opener = d.Type == DutyType.SaveTheQueen ? 0 : unlock.TryGetValue(d.Instance, out var by) ? by : d.UnlockQuest;
                if (opener != 0) key = QuestKey(opener, 1, roster.Battle, room) with { Owner = order };
                else
                {
                    var expansion = cfc.TerritoryType.ValueNullable?.ExVersion.RowId ?? 0;
                    int level = cfc.ClassJobLevelRequired;
                    key = new(AtLevel(expansion, level), 1, level, int.MaxValue, order, room, roster.Battle);
                }
                storyKeys.Add((roster.Battle, key));
                dutyKeys.Add((roster.Battle, (cfc.RowId == 0 ? int.MaxValue : d.Type == DutyType.SaveTheQueen ? (int)d.Instance : cfc.SortKey, room, roster.Battle)));
                continue;
            }
            var quest = QuestCategory.QuestOf(roster.Battle, id => battles.GetRowOrDefault(id));
            int part = pre != null ? (int)pre.Number : int.MaxValue;
            storyKeys.Add((roster.Battle, quest == 0 ? new(int.MaxValue, 0, 0, int.MaxValue, 0, 0, roster.Battle)
                : QuestKey(quest, 0, roster.Battle, part)));
        }
        var result = new BattleOrder();
        int i = 0;
        foreach (var (battle, _) in storyKeys.OrderBy(k => k.Key)) result.story[battle] = i++;
        i = 0;
        foreach (var (battle, _) in dutyKeys.OrderBy(k => k.Key)) result.duty[battle] = i++;
        return result;
    }
}
