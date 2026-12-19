using System.Numerics;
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
        // A quest stands under one key only: no quest battle, solo duty or older entry repeats another's quest.
        var mainQuests = QuestRosterMap.Mains.Select(r => (Roster: r, Quest: QuestCategory.QuestOf(r.Battle, id => battles.GetRowOrDefault(id)))).ToArray();
        Check(mainQuests.All(m => m.Quest != 0), "a main entry without a quest");
        foreach (var group in mainQuests.GroupBy(m => m.Quest).Where(g => g.Count() > 1))
            Check(false, $"quest {group.Key} ({quests.GetRow(group.Key).Name.ExtractText()}) stands under two keys: {string.Join(", ", group.Select(m => m.Roster.Title))}");
        // Earlier entries keep resolving through the same path.
        foreach (var roster in QuestRosterMap.Profiles) Check(Map(roster.Battle) != null, $"{roster.Title}: map does not resolve");

        // The override table holds exactly the rows whose Quest column names no quest, and names a quest that starts the battle.
        foreach (var (row, questOfRow) in QuestCategory.QuestOverrides)
        {
            Check(quests.GetRowOrDefault(battles.GetRow(row).Quest.RowId) is not { } named || named.Name.ExtractText().Length == 0, $"qb{row}: the Quest column names a quest, no override needed");
            Check(quests.GetRow(questOfRow).QuestParams.Any(p => p.ScriptArg == row && p.ScriptInstruction.ToString().StartsWith("QUESTBATTLE", StringComparison.Ordinal)), $"qb{row}: quest {questOfRow} does not start it");
        }
        foreach (var roster in QuestBattleCatalog.Rosters)
        {
            var battle = battles.GetRowOrDefault(roster.Battle);
            // The quest of a row is its Quest column, or the override table where that column names no quest row.
            uint questId = QuestCategory.QuestOf(roster.Battle, id => battles.GetRowOrDefault(id));
            Check(battle != null && quests.GetRowOrDefault(questId) is { } quest &&
                quest.Name.ExtractText().Length > 0 && roster.Title.StartsWith(quest.Name.ExtractText().Trim(), StringComparison.Ordinal),
                $"{roster.Title}: quest row");
            Check(questId == QuestCategory.QuestOfRow(roster.Battle, battle!.Value.Quest.RowId), $"{roster.Title}: quest lookup");
            Check(QuestBattleCatalog.Rosters.Count(r => QuestCategory.QuestOf(r.Battle, id => battles.GetRowOrDefault(id)) == questId) == 1 &&
                QuestRosterMap.All.All(r => QuestCategory.QuestOf(r.Battle, id => battles.GetRowOrDefault(id)) != questId),
                $"{roster.Title}: repeated phase");
            var map = Map(roster.Battle)!;
            Check(map.TaskMap == QuestBattleCatalog.IsTaskMap(roster.Battle), $"{roster.Title}: task map flag");
            if (roster.Cut != 0)
                Check(battle.Value.QuestBattleParams.Any(p => p.ScriptValue == roster.Cut &&
                    BattleSceneFilter.Classify(p.ScriptInstruction.ToString()) != BattleSceneKind.None) &&
                    game.GetExcelSheet<CompleteJournal>()!.Any(j => j.Unknown0 + 65536u == questId &&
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

        // Earlier fights of a main entry (quest battle or solo duty): its maps, own place, music and characters.
        // The main entries that changed with them are checked the same way.
        var bgms = game.GetExcelSheet<BGM>()!;
        var situations = game.GetExcelSheet<BGMSituation>()!;
        var instances = game.GetExcelSheet<InstanceContent>()!;
        uint Song(uint battle, uint zone) => CombatSimulator.Effects.BattleMusicSelection.Choose(battle, territories.GetRow(zone), territories,
            i => bgms.GetRowOrDefault(i), i => situations.GetRowOrDefault(i), i => instances.GetRowOrDefault(i));
        // Quest battles whose enemies or place were corrected without a Pre are listed here.
        var changed = new uint[] { 64, 104, 106, 110, 111, 181 };
        // A duty's main entry is checked by its own tests (FieldDuties, RaidBattles).
        var mains = PreBattle.All.Where(p => DutyBattle.Find(p.Battle) == null).Select(p => p.Main).Distinct().Concat(QuestRosterMap.All.Where(r => changed.Contains(r.Battle))).ToArray();
        // The main entry's music, where a main is fixed by the catalogue (everything else must only play something).
        var mainMusic = new Dictionary<uint, uint> { [155] = 207, [191] = 173, [36] = 94, [160] = 406, [12] = 94, [38] = 94 };
        foreach (var roster in mains.Concat(PreBattle.All.Select(p => p.Roster)))
        {
            foreach (var actor in roster.Enemies.Concat(roster.Allies)) Actor(roster, actor);
            var pre = PreBattle.Find(roster.Battle);
            var main = PreBattle.QuestBattleOf(roster.Battle);
            var (field, duty) = QuestMap.ResolveBoth(roster.Battle, id => territories.GetRowOrDefault(id), id => levels.GetRowOrDefault(id));
            var (mainField, mainDuty) = QuestMap.ResolveBoth(main, id => territories.GetRowOrDefault(id), id => levels.GetRowOrDefault(id));
            Check((field ?? duty) != null && (field?.Zone, duty?.Zone) == (mainField?.Zone, mainDuty?.Zone) &&
                (field == null || duty == null || field.Position == duty.Position), $"{roster.Title}: maps");
            if (pre != null) Check((field ?? duty)!.Position == pre.Point && (duty ?? field)!.Position == pre.Point, $"{roster.Title}: place");
            Check(QuestCategory.QuestOf(roster.Battle, id => battles.GetRowOrDefault(id)) == QuestCategory.QuestOf(main, id => battles.GetRowOrDefault(id)) &&
                (QuestCategory.QuestOf(main, id => battles.GetRowOrDefault(id)) != 0 || DutyBattle.Find(main) != null), $"{roster.Title}: quest lookup");
            foreach (var zone in new[] { field?.Zone, duty?.Zone }.OfType<uint>())
            {
                var song = Song(roster.Battle, zone);
                // A Pre plays its main entry's track unless it names one: the scripted track of A Feast of Lies, or none.
                uint expected = roster.Battle == 131263 ? 206u : pre?.Music == PreBattle.NormalTrack ? 0 : pre != null ? Song(main, zone) : mainMusic.GetValueOrDefault(roster.Battle);
                Check(song > 1 && (expected == 0 || song == expected) && (pre?.Music != PreBattle.NormalTrack || song != mainMusic[main]), $"{roster.Title}: music {song}");
                Check(CombatSimulator.Effects.SceneClimate.Resolve(roster.Battle, territories.GetRow(zone), territories) is var climate &&
                    (climate != default || main is not (155 or 191)) &&
                    climate == CombatSimulator.Effects.SceneClimate.Resolve(main, territories.GetRow(zone), territories), $"{roster.Title}: climate {climate}");
            }
#if VNAVMESH
            // The earlier fights of duties are checked on collision floor or navmesh below (a cached layout may lack the arena).
            if (DutyBattle.Find(main) != null) continue;
            var at = field ?? duty!;
            var (meshes, standing, score) = Landing.Probe(territories.GetRow(at.Zone).Bg.ExtractText(), at.Position);
            Check(meshes > 0 && standing == meshes && score >= 30, $"{roster.Title}: landing ({standing}/{meshes} meshes, score {score}/36)");
            Console.WriteLine($"  {roster.Battle} {roster.Title}: {at.Position} {standing}/{meshes} meshes, {score}/36");
#endif
        }

        // The battles of the missing-quest list stand on the game's collision files (maps without a cached navmesh too).
        var missing = new uint[] { 62, 158, 159, 178, 186, 192, 158 + 65536 }
            .Concat(new uint[] { 5001, 5003, 5017, 5024, 5032, 5038, 5042, 5046, 5047, 5063, 5068, 5075 }.Select(i => 0x80000000u | i))
            .Concat(new uint[] { 0x80000000u | 5001, 0x80000000u | 5075 }.Select(i => i + 65536))
            .ToArray();
        Check(missing.All(k => QuestRosterMap.Resolve(k, 0) != null), "a battle of the missing-quest list is not in the catalogue");
        CollisionLanding.CheckAll(game, missing, Map, Check);
        // The earlier fights of duties: collision floor, or the cached navmesh where the collision files lack the arena.
        var dutyPreKeys = PreBattle.All.Where(p => DutyBattle.Find(p.Battle) != null).Select(p => p.Key).ToArray();
        Check(dutyPreKeys.All(k => QuestRosterMap.Resolve(k, 0) != null), "an earlier fight of a duty is not in the catalogue");
#if VNAVMESH
        CollisionLanding.CheckEither(game, dutyPreKeys, Map, (bg, p) => Landing.Probe(bg, p) is var (meshes, standing, score) && meshes > 0 && standing == meshes && score >= 30, Check);
#else
        CollisionLanding.CheckEither(game, dutyPreKeys, Map, (_, _) => false, Check);
#endif
        // The disciple, role and side quest battles stand on collision floor the same way.
        var listed = new uint[] { 13, 19, 50, 54, 83, 153, 154, 156, 161, 164, 165, 166, 169, 170, 176, 182, 183, 187, 189, 190, 193, 194, 196 }
            .Concat(new uint[] { 5007, 5012, 5014, 5016, 5018, 5019, 5020, 5027, 5029, 5030, 5033, 5034, 5036, 5066, 5078, 5082 }.Select(i => 0x80000000u | i)).ToArray();
        Check(listed.All(k => QuestRosterMap.Resolve(k, 0) != null), "a battle of the quest list is not in the catalogue");
        CollisionLanding.CheckAll(game, listed, Map, Check);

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
            var duty = DutyBattle.Find(PreBattle.QuestBattleOf(roster.Battle));
            var group = duty != null ? duty.Kind : FieldBattle.Find(PreBattle.QuestBattleOf(roster.Battle)) != null ? "Solo duty" : "Quest battle";
            if (!kinds.TryGetValue(group, out var row)) kinds[group] = row = new int[4];
            row[normal != null ? special != null ? 0 : 1 : special != null ? 2 : 3]++;
        }
        foreach (var (group, row) in kinds.OrderBy(k => k.Key))
            Console.WriteLine($"  {group}: both {row[0]}, normal only {row[1]}, event only {row[2]}, none {row[3]}");
        Check(kinds["Quest battle"].SequenceEqual(new[] { 185, 0, 20, 0 }) && kinds["Solo duty"].SequenceEqual(new[] { 25, 0, 68, 0 }) &&
            kinds["Dungeon"].SequenceEqual(new[] { 0, 0, 307 + 2 /* the two earlier fights of Paglth'an Boss 2 */ + 4, 0 }) && kinds["Trial"].SequenceEqual(new[] { 0, 0, 104 + 18, 0 }) &&
            kinds["Raid"].SequenceEqual(new[] { 0, 0, 96 + 19 + 22 + 15, 0 }), "map kind counts");
        Check(kinds["Masked Carnivale"].SequenceEqual(new[] { 0, 0, FieldDuties.Stages, 0 }) && kinds["Save the Queen"].SequenceEqual(new[] { 0, 0, FieldDuties.Queen, 0 }) &&
            kinds["Variant Dungeon"].SequenceEqual(new[] { 0, 0, FieldDuties.Variants + FieldDuties.VariantRooms, 0 }), "map kind counts of the field duties");

        // Duty kind = the duty finder's ContentType (2 dungeon, 4 trial, 5 raid), never the id range.
        var finder = game.GetExcelSheet<ContentFinderCondition>()!.Where(c => c.ContentLinkType == 1 && c.Content.RowId != 0)
            .GroupBy(c => c.Content.RowId).ToDictionary(g => g.Key, g => g.First());
        foreach (var d in DutyBattle.All.Concat(DutyBattle.Intermediate).Where(d => d.Type != DutyType.SaveTheQueen))
            Check(finder.TryGetValue(d.Instance, out var cfc) && cfc.ContentType.RowId == (uint)d.Type &&
                cfc.TerritoryType.RowId == d.Zone, $"{d.Title}: content type {(uint)d.Type}");
        // Round 4 additions (instance, room; 0 = final): dungeon and raid rooms, four raid openings, and
        // Syrcus Tower boss 1, whose position moved out of Xande's arena under the same key.
        static uint KeyOf(uint instance, uint room) => instance | 0x80000000u | room << 16;
        var round4Keys = new HashSet<uint>
        {
            KeyOf(17, 3), KeyOf(8, 3), KeyOf(45, 1), KeyOf(30011, 1), KeyOf(30011, 2), KeyOf(30011, 3), KeyOf(30115, 2),
            KeyOf(30087, 3), KeyOf(30134, 0), KeyOf(30134, 1), KeyOf(30134, 2), KeyOf(30134, 3), KeyOf(30002, 0),
            KeyOf(30003, 0), KeyOf(30016, 0),
        };
        var round4 = round4Keys.Select(k => DutyBattle.Find(k)!).ToArray();
        Check(round4.All(d => d != null), "round 4 entries listed");
        Check(DutyBattle.Find(KeyOf(30011, 1))!.LayoutPoint is { } scylla && scylla.Y < -500f &&
            Vector3.Distance(scylla, new Vector3(0f, -590f, -156f)) < 1f, "Syrcus Tower boss 1 stands at Scylla's marker");
        // Round 3 additions: raids, their rooms and three dungeon rooms.
        var newRooms = new HashSet<uint> { 38 | 3u << 16, 53 | 2u << 16, 88 | 1u << 16 };
        var round3 = DutyBattle.All.Where(d => d.Type == DutyType.Raid && !RaidBattles.Is(d))
            .Concat(DutyBattle.Intermediate.Where(d => !RaidBattles.Is(d) && (d.Type == DutyType.Raid || newRooms.Contains(d.Key & 0xFFFFFFu))))
            .Where(d => d.Key == KeyOf(30011, 1) || !round4Keys.Contains(d.Key)).ToArray();
        Check(round3.Length == 67 + 18 + 3, "round 3 entry count");
        foreach (var d in round3.Concat(round4).Distinct())
        {
            Check(Map(d.Key) is { TaskMap: true } m && m.Zone == d.Zone, $"{d.Title}: map");
            foreach (var actor in d.Bosses) Actor(d.Roster, actor);
            // A raid opening's title is its duty finder name.
            if (d.RoomNumber == 0) Check(finder[d.Instance].Name.ExtractText() == d.Title, $"{d.Title}: duty finder name");
        }
#if VNAVMESH
        int landed = Landing.CheckAll(round3.Concat(round4).Distinct(), d => (territories.GetRow(d.Zone).Bg.ExtractText(), Map(d.Key)!.Position), Check);
        Console.WriteLine($"  Landing: {landed} round 3 and round 4 entries stand on the cached navmesh.");
#else
        Console.WriteLine("  Landing: vnavmesh not installed, navmesh checks skipped.");
#endif

        // The raids added from the full list: collision landing, ground around the spawn, bases.
        RaidBattles.Run(game, Map, Check, Actor);
        // The Masked Carnivale, Save the Queen and the Variant dungeons.
        FieldDuties.Run(game, Map, Check, Actor);

        // The filter reads the journal's own grouping.
        var sections = game.GetExcelSheet<JournalSection>()!;
        Check(sections.GetRow(0).Name.ExtractText().StartsWith("Main Scenario") && sections.GetRow(1).Name.ExtractText().StartsWith("Main Scenario") &&
            sections.GetRow(6).Name.ExtractText() == "Class & Job Quests" &&
            game.GetExcelSheet<JournalCategory>()!.GetRow(95) is { } role && role.Name.ExtractText() == "Role Quests" && role.JournalSection.RowId == 6,
            "journal sections moved");
        Check(QuestCategory.Classify(quests.GetRow(68098)) == 3 && QuestCategory.Classify(quests.GetRow(68051)) == 1 &&
            QuestCategory.Classify(quests.GetRow(70359)) == 4 && QuestCategory.Classify(quests.GetRow(70255)) == 2, "category samples");
        // Each battle of the disciple, role and side quest list stands in its quest's own journal group
        // (1 main scenario, 2 side quests, 3 class and job quests, 4 role quests), whichever map it is fought on.
        var groups = new Dictionary<uint, int>
        {
            [13] = 1, [183] = 2, [182] = 2, [0x80000000u | 5036] = 2, [0x80000000u | 5027] = 2, [0x80000000u | 5066] = 2,
            [187] = 4, [190] = 4, [196] = 4,
        };
        foreach (var key in new uint[] { 19, 50, 54, 83, 153, 154, 156, 161, 164, 165, 166, 169, 170, 176, 189, 193, 194 }
                     .Concat(new uint[] { 5007, 5012, 5014, 5016, 5018, 5019, 5020 }.Select(i => 0x80000000u | i))) groups[key] = 3;
        foreach (var key in new uint[] { 5029, 5030, 5033, 5034, 5078, 5082 }.Select(i => 0x80000000u | i)) groups[key] = 4;
        foreach (var (key, group) in groups)
            Check(QuestCategory.Classify(quests.GetRow(QuestCategory.QuestOf(key, id => battles.GetRowOrDefault(id)))) == group,
                $"battle {key & 0x7FFFFFFF}: journal group {group}");
        var counts = new int[QuestCategory.Names.Length];
        foreach (var roster in QuestRosterMap.Profiles)
            if (QuestCategory.QuestOf(roster.Battle, id => battles.GetRowOrDefault(id)) is var id and not 0)
                counts[QuestCategory.Classify(quests.GetRow(id))]++;
        Check(counts[0] == 0 && counts.Skip(1).All(c => c > 0), "empty category");

        // Shown names come from the sheets by row id. English shows exactly the catalogue's
        // literals; Japanese resolves every title and every character.
        BattleNames Names(Lumina.Data.Language l) => BattleNames.Build(QuestRosterMap.Profiles,
            game.GetExcelSheet<Quest>(l)!, game.GetExcelSheet<QuestBattle>(l)!, game.GetExcelSheet<ContentFinderCondition>(l)!,
            game.GetExcelSheet<BNpcName>(l)!, game.GetExcelSheet<ENpcResident>(l)!, game.GetExcelSheet<Addon>(l)!);
        var english = Names(Lumina.Data.Language.English);
        var japanese = Names(Lumina.Data.Language.Japanese);
        // Every client language reads the same rows: all titles and characters come from the sheets.
        foreach (var language in new[] { Lumina.Data.Language.Japanese, Lumina.Data.Language.German, Lumina.Data.Language.French })
        {
            var shown = language == Lumina.Data.Language.Japanese ? japanese : Names(language);
            foreach (var roster in QuestRosterMap.Profiles)
            {
                Check(shown.HasTitle(roster) && shown.Title(roster).Length > 0, $"{roster.Title}: no {language} title");
                foreach (var actor in roster.Enemies.Concat(roster.Allies))
                    Check(shown.HasActor(actor) && shown.Actor(actor).Length > 0, $"{roster.Title}: {actor.Name} has no {language} name");
            }
        }
        int shownActors = 0;
        foreach (var roster in QuestRosterMap.Profiles)
        {
            Check(english.Title(roster) == roster.Title, $"{roster.Title}: English title shows '{english.Title(roster)}'");
            var ja = japanese.Title(roster);
            // The sheet's own text counts, even where it matches the English (e.g. 'Shadow Lord').
            Check(japanese.HasTitle(roster) && ja.Length > 0, $"{roster.Title}: Japanese title '{ja}'");
            foreach (var actor in roster.Enemies.Concat(roster.Allies))
            {
                shownActors++;
                Check(english.Actor(actor) == actor.Name, $"{roster.Title}: {actor.Name} shows '{english.Actor(actor)}' in English");
                var name = japanese.Actor(actor);
                Check(japanese.HasActor(actor) && name.Length > 0, $"{roster.Title}: {actor.Name} has no Japanese name");
            }
        }
        // Earlier fights: the quest battle's shown title, then the label (English) or the lead enemies.
        foreach (var shown in new[] { english, japanese })
            foreach (var pre in PreBattle.All)
            {
                var title = shown.Title(pre.Roster);
                // A duty's boss room is named without its boss ("<duty> - Boss N - Pre M: ...").
                var shownMain = DutyBattle.Find(pre.Battle) is { RoomNumber: not 0, Type: DutyType.Dungeon or DutyType.Trial or DutyType.Raid } boss
                    ? $"{shown.Title(DutyBattle.All.Single(d => d.Instance == boss.Instance).Roster)} - Boss {boss.RoomNumber}" : shown.Title(pre.Main);
                Check(title == $"{shownMain} - Pre {pre.Number}: {(shown == english ? pre.Who : shown.Actors(pre.Enemies.Take(pre.Leads), " & "))}", title);
                Console.WriteLine("  " + title);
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
        Console.WriteLine($"  Shown names: {QuestRosterMap.Profiles.Length} titles and {shownActors} characters, English unchanged, Japanese, German and French all resolved.");
        Ordering.Run(game, Check);
        Console.WriteLine($"Passed {checks} game data checks: {added.Length} added battles, " +
            string.Join(", ", QuestCategory.Names.Skip(1).Select((n, i) => $"{n} {counts[i + 1]}")) + ".");
    }
}
