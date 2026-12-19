using System;
using System.Collections.Generic;
using System.Linq;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

// What the battle catalogue shows, in the client's language. The catalogue's English
// literals stay the keys (saved profiles, logs, tests); the shown names are read from the
// sheets by row id, never by text. Anything a sheet lacks keeps its English literal.
internal sealed class BattleNames
{
    private readonly Dictionary<uint, string> titles = new();
    private readonly Dictionary<(uint BaseId, uint NameId), string> actors = new();

    internal string Title(QuestRoster roster) =>
        titles.TryGetValue(roster.Battle, out var shown) ? Keep(shown, roster.Title) : roster.Title;
    internal string Actor(QuestActor actor) =>
        actors.TryGetValue((actor.BaseId, actor.NameId), out var shown) ? Keep(shown, actor.Name) : actor.Name;
    internal string Actors(IEnumerable<QuestActor> list, string separator) => string.Join(separator, list.Select(Actor));
    // Whether the sheets supplied the shown text (otherwise the English literal is shown).
    internal bool HasTitle(QuestRoster roster) => titles.ContainsKey(roster.Battle);
    internal bool HasActor(QuestActor actor) => actors.ContainsKey((actor.BaseId, actor.NameId));

    // The same name in other letter case keeps the catalogue's capitalisation (English only).
    private static string Keep(string shown, string literal) =>
        string.Equals(shown, literal, StringComparison.OrdinalIgnoreCase) ? literal : shown;

    private static string? Text(Lumina.Text.ReadOnly.ReadOnlySeString text)
    {
        var s = text.ExtractText().Trim();
        return s.Length > 0 ? s : null;
    }

    // Quest battles: the owning quest's name. Solo duties and duty openings: the duty finder
    // name of their instance. Boss rooms: that duty name and the room's bosses. Earlier fights of a
    // quest battle: the quest's name and its lead enemies (their English label on English clients). Actors: the
    // battle NPC name, or the event NPC resident when NameId is zero.
    internal static BattleNames Build(IEnumerable<QuestRoster> rosters, ExcelSheet<Quest> quests, ExcelSheet<QuestBattle> battles,
        ExcelSheet<ContentFinderCondition> duties, ExcelSheet<BNpcName> battleNames, ExcelSheet<ENpcResident> residents)
    {
        var names = new BattleNames();
        // Duty finder rows that open an instance: ContentLinkType 1, Content = InstanceContent row.
        var dutyNames = new Dictionary<uint, string>();
        foreach (var row in duties)
            if (row.ContentLinkType == 1 && row.Content.RowId != 0 && Text(row.Name) is { } name)
                dutyNames.TryAdd(row.Content.RowId, name);

        var list = rosters.ToArray();
        foreach (var actor in list.SelectMany(r => r.Enemies.Concat(r.Allies)))
        {
            var name = actor.NameId != 0
                ? battleNames.GetRowOrDefault(actor.NameId) is { } b ? Text(b.Singular) : null
                : residents.GetRowOrDefault(actor.BaseId) is { } r ? Text(r.Singular) : null;
            if (name != null) names.actors[(actor.BaseId, actor.NameId)] = name;
        }
        foreach (var roster in list)
        {
            string? title = null;
            // An earlier fight is named after its main entry.
            var pre = PreBattle.Find(roster.Battle);
            var main = pre?.Battle ?? roster.Battle;
            if (DutyBattle.Find(main) is { } duty)
            {
                if (dutyNames.TryGetValue(duty.Instance, out var dutyName))
                    title = duty.RoomNumber == 0 ? dutyName
                        : $"{dutyName} - Boss {duty.RoomNumber}: {names.Actors(duty.Bosses, " & ")}";
            }
            else if (FieldBattle.Find(main) is { } field)
                title = dutyNames.GetValueOrDefault(field.Instance);
            else if (QuestCategory.QuestOf(main, id => battles.GetRowOrDefault(id)) is var questId and not 0 &&
                quests.GetRowOrDefault(questId) is { } quest)
                title = Text(quest.Name);
            if (title != null && pre != null)
                title = $"{title} - Pre {pre.Number}: {(string.Equals(title, pre.Main.Title, StringComparison.OrdinalIgnoreCase)
                    ? pre.Who : names.Actors(pre.Enemies.Take(pre.Leads), " & "))}";
            if (title != null) names.titles[roster.Battle] = title;
        }
        return names;
    }
}
