using System.Reflection;
using CombatSimulator;
using CombatSimulator.Npcs;
using Lumina.Excel.Sheets;

// Checks every catalogue entry against the installed game: the plugin's own map
// resolution, its NPC name links, the quest that owns each battle and its journal group.
internal static class GameData
{
    internal static void Run()
    {
        var sqpack = Environment.GetEnvironmentVariable("FFXIV_SQPACK") ??
            @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
        if (!Directory.Exists(sqpack))
        {
            Console.WriteLine("Game data not found. Map and name checks skipped.");
            return;
        }
        using var game = new Lumina.GameData(sqpack);
        int checks = 0;
        void Check(bool ok, string what)
        {
            if (!ok) throw new Exception("Game data check failed: " + what);
            checks++;
        }
        var territories = game.GetExcelSheet<TerritoryType>()!;
        var levels = game.GetExcelSheet<Level>()!;
        var bases = game.GetExcelSheet<BNpcBase>()!;
        var models = game.GetExcelSheet<ModelChara>()!;
        var quests = game.GetExcelSheet<Quest>()!;
        var battles = game.GetExcelSheet<QuestBattle>()!;
        var names = game.GetExcelSheet<BNpcName>()!.Where(n => n.Singular.ExtractText().Trim().Length > 0)
            .ToDictionary(n => n.RowId, n => n.Singular.ExtractText());
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(BattleNpcNameResolver.ResourceName)
            ?? throw new Exception("Bundled name links missing");
        var links = BattleNpcNameResolver.ReadCatalogLinks(stream);

        QuestMap? Map(uint battle) => QuestMap.Resolve(battle, id => territories.GetRowOrDefault(id), id => levels.GetRowOrDefault(id));
        // The catalogue lists an appearance under exactly one name id per distinct name.
        void Actor(QuestRoster roster, QuestActor actor)
        {
            var row = bases.GetRowOrDefault(actor.BaseId);
            Check(row != null && models.GetRowOrDefault(row.Value.ModelChara.RowId) is { Type: 1 or 2 or 3 },
                $"{roster.Title}: {actor.Name} has no spawnable model");
            Check(BattleNpcNameResolver.Resolve(actor.BaseId, links, names).Any(n => n.NameId == actor.NameId && n.Name == actor.Name),
                $"{roster.Title}: {actor.Name} ({actor.BaseId}/{actor.NameId}) is not in the name catalogue");
        }

        var added = QuestBattleCatalog.Rosters.Concat(QuestBattleCatalog.SoloDuties.Select(f => f.Roster)).ToArray();
        foreach (var roster in added)
        {
            var map = Map(roster.Battle);
            Check(map != null && float.IsFinite(map.Position.X + map.Position.Y + map.Position.Z), $"{roster.Title}: map does not resolve");
            foreach (var actor in roster.Enemies.Concat(roster.Allies)) Actor(roster, actor);
        }
        // Earlier entries keep resolving through the same path.
        foreach (var roster in QuestRosterMap.Profiles) Check(Map(roster.Battle) != null, $"{roster.Title}: map does not resolve");

        foreach (var roster in QuestBattleCatalog.Rosters)
        {
            var battle = battles.GetRowOrDefault(roster.Battle);
            Check(battle != null && quests.GetRowOrDefault(battle.Value.Quest.RowId) is { } quest &&
                quest.Name.ExtractText().Length > 0 && roster.Title.StartsWith(quest.Name.ExtractText().Trim(), StringComparison.Ordinal),
                $"{roster.Title}: quest row");
            Check(QuestCategory.QuestOf(roster.Battle, id => battles.GetRowOrDefault(id)) == battle!.Value.Quest.RowId, $"{roster.Title}: quest lookup");
            Check(QuestBattleCatalog.Rosters.Count(r => battles.GetRow(r.Battle).Quest.RowId == battle.Value.Quest.RowId) == 1 &&
                QuestRosterMap.All.All(r => battles.GetRow(r.Battle).Quest.RowId != battle.Value.Quest.RowId),
                $"{roster.Title}: repeated phase");
            var map = Map(roster.Battle)!;
            Check(map.TaskMap == QuestBattleCatalog.IsTaskMap(roster.Battle), $"{roster.Title}: task map flag");
            if (roster.Cut != 0)
                Check(battle.Value.QuestBattleParams.Any(p => p.ScriptValue == roster.Cut &&
                    BattleSceneFilter.Classify(p.ScriptInstruction.ToString()) != BattleSceneKind.None) &&
                    game.GetExcelSheet<CompleteJournal>()!.Any(j => j.Unknown0 + 65536u == battle.Value.Quest.RowId &&
                        j.Cutscene.Any(c => c.RowId == roster.Cut)), $"{roster.Title}: journal scene");
        }
        foreach (var field in FieldBattle.All)
        {
            var quest = quests.GetRowOrDefault(field.Quest);
            Check(quest != null && quest.Value.QuestParams.Any(p => p.ScriptArg == field.Instance &&
                p.ScriptInstruction.ToString().StartsWith("QUESTBATTLE", StringComparison.Ordinal)), $"{field.Roster.Title}: quest does not start this duty");
            Check(QuestCategory.QuestOf(field.Roster.Battle, id => battles.GetRowOrDefault(id)) == field.Quest, $"{field.Roster.Title}: quest lookup");
            Check(Map(field.Roster.Battle) is { } map && map.TaskMap == (field.Point != null) &&
                map.Zone == (field.Point != null ? field.EventZone : field.Field), $"{field.Roster.Title}: landing map");
            Check(QuestMap.Resolve(field.Roster.Battle, id => territories.GetRowOrDefault(id), id => levels.GetRowOrDefault(id), true) is
                { TaskMap: true } duty && duty.Zone == field.EventZone, $"{field.Roster.Title}: event map");
        }

        // Fight Only offers a normal and an event map. Count what each entry can use.
        var kinds = new Dictionary<string, int[]>();
        foreach (var roster in QuestRosterMap.Profiles)
        {
            var (normal, special) = QuestMap.ResolveBoth(roster.Battle, id => territories.GetRowOrDefault(id), id => levels.GetRowOrDefault(id));
            Check(normal == null || !normal.TaskMap, $"{roster.Title}: normal resolution returned an event map");
            Check(special != null && special.TaskMap, $"{roster.Title}: no event map");
            Check((normal ?? special) == Map(roster.Battle) || Map(roster.Battle) == special, $"{roster.Title}: default map changed");
            foreach (var map in new[] { normal, special })
                Check(map == null || float.IsFinite(map.Position.X + map.Position.Y + map.Position.Z) && map.Name.Length > 0 &&
                    territories.GetRowOrDefault(map.Zone) is { } zone && zone.Bg.ExtractText().Length > 0, $"{roster.Title}: landing");
            Check(normal == null || special == null || normal.Zone != special.Zone &&
                territories.GetRow(normal.Zone).Bg.ExtractText() == territories.GetRow(special.Zone).Bg.ExtractText(), $"{roster.Title}: maps differ in layout");
            var duty = DutyBattle.Find(roster.Battle);
            var group = duty != null ? duty.Kind : FieldBattle.Find(roster.Battle) != null ? "Solo duty" : "Quest battle";
            if (!kinds.TryGetValue(group, out var row)) kinds[group] = row = new int[4];
            row[normal != null ? special != null ? 0 : 1 : special != null ? 2 : 3]++;
        }
        foreach (var (group, row) in kinds.OrderBy(k => k.Key))
            Console.WriteLine($"  {group}: both {row[0]}, normal only {row[1]}, event only {row[2]}, none {row[3]}");
        Check(kinds["Quest battle"].SequenceEqual(new[] { 144, 0, 14, 0 }) && kinds["Solo duty"].SequenceEqual(new[] { 9, 0, 39, 0 }) &&
            kinds["Dungeon"].SequenceEqual(new[] { 0, 0, 301, 0 }) && kinds["Trial"].SequenceEqual(new[] { 0, 0, 104, 0 }), "map kind counts");

        // The filter reads the journal's own grouping.
        var sections = game.GetExcelSheet<JournalSection>()!;
        Check(sections.GetRow(0).Name.ExtractText().StartsWith("Main Scenario") && sections.GetRow(1).Name.ExtractText().StartsWith("Main Scenario") &&
            sections.GetRow(6).Name.ExtractText() == "Class & Job Quests" &&
            game.GetExcelSheet<JournalCategory>()!.GetRow(95) is { } role && role.Name.ExtractText() == "Role Quests" && role.JournalSection.RowId == 6,
            "journal sections moved");
        Check(QuestCategory.Classify(quests.GetRow(68098)) == 3 && QuestCategory.Classify(quests.GetRow(68051)) == 1 &&
            QuestCategory.Classify(quests.GetRow(70359)) == 4 && QuestCategory.Classify(quests.GetRow(70255)) == 2, "category samples");
        var counts = new int[QuestCategory.Names.Length];
        foreach (var roster in QuestRosterMap.Profiles)
            if (QuestCategory.QuestOf(roster.Battle, id => battles.GetRowOrDefault(id)) is var id and not 0)
                counts[QuestCategory.Classify(quests.GetRow(id))]++;
        Check(counts[0] == 0 && counts.Skip(1).All(c => c > 0), "empty category");

        // Shown names come from the sheets by row id. English shows exactly the catalogue's
        // literals; Japanese resolves every title and every character.
        BattleNames Names(Lumina.Data.Language l) => BattleNames.Build(QuestRosterMap.Profiles,
            game.GetExcelSheet<Quest>(l)!, game.GetExcelSheet<QuestBattle>(l)!, game.GetExcelSheet<ContentFinderCondition>(l)!,
            game.GetExcelSheet<BNpcName>(l)!, game.GetExcelSheet<ENpcResident>(l)!);
        var english = Names(Lumina.Data.Language.English);
        var japanese = Names(Lumina.Data.Language.Japanese);
        int shownActors = 0;
        foreach (var roster in QuestRosterMap.Profiles)
        {
            Check(english.Title(roster) == roster.Title, $"{roster.Title}: English title shows '{english.Title(roster)}'");
            var ja = japanese.Title(roster);
            Check(ja.Length > 0 && ja != roster.Title, $"{roster.Title}: Japanese title '{ja}'");
            foreach (var actor in roster.Enemies.Concat(roster.Allies))
            {
                shownActors++;
                Check(english.Actor(actor) == actor.Name, $"{roster.Title}: {actor.Name} shows '{english.Actor(actor)}' in English");
                var name = japanese.Actor(actor);
                Check(name.Length > 0 && name != actor.Name, $"{roster.Title}: {actor.Name} has no Japanese name");
            }
        }
        var room = DutyBattle.Intermediate[0].Roster;
        Console.WriteLine($"  Japanese: {japanese.Title(QuestRosterMap.All[0])} / {japanese.Title(room)} / {japanese.Actors(QuestRosterMap.All[0].Allies, ", ")}");
        Check(japanese.Title(room).Contains(" - Boss 1: ") && japanese.Title(room).StartsWith(japanese.Title(DutyBattle.All.Single(d => d.Instance == DutyBattle.Intermediate[0].Instance).Roster)),
            "boss room title");
        // Filter labels and the death emote, read by row id.
        Check(game.GetExcelSheet<Addon>(Lumina.Data.Language.English)!.GetRow(13357).Text.ExtractText() == "Main Scenario" &&
            game.GetExcelSheet<Addon>(Lumina.Data.Language.Japanese)!.GetRow(13357).Text.ExtractText().Length > 0 &&
            game.GetExcelSheet<JournalSection>(Lumina.Data.Language.Japanese)!.GetRow(3).Name.ExtractText().Length > 0 &&
            game.GetExcelSheet<ExVersion>(Lumina.Data.Language.English)!.Select(v => v.Name.ExtractText()).Take(6)
                .SequenceEqual(new[] { "A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail" }),
            "filter label rows moved");
        var playDead = game.GetExcelSheet<Emote>(Lumina.Data.Language.English)!.GetRow(143);
        Check(playDead.Name.ExtractText() == "Play Dead" &&
            playDead.ActionTimeline[0].Value.Key.ExtractText() == "emote/loop_emot07_loop" &&
            playDead.ActionTimeline[1].Value.Key.ExtractText() == "emote/loop_emot07_start", "Play Dead emote row moved");
        Console.WriteLine($"  Shown names: {QuestRosterMap.Profiles.Length} titles and {shownActors} characters, English unchanged, Japanese all resolved.");
        Console.WriteLine($"Passed {checks} game data checks: {added.Length} added battles, " +
            string.Join(", ", QuestCategory.Names.Skip(1).Select((n, i) => $"{n} {counts[i + 1]}")) + ".");
    }
}
