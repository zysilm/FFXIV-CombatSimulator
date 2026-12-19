using CombatSimulator;
using Lumina.Excel.Sheets;

// Fight Only's list order (BattleOrder) against the game's own orders.
internal static class Ordering
{
    internal static void Run(Lumina.GameData game, Action<bool, string> check)
    {
        var quests = game.GetExcelSheet<Quest>()!;
        var battles = game.GetExcelSheet<QuestBattle>()!;
        var scenario = game.GetExcelSheet<ScenarioTree>()!;
        var order = BattleOrder.Build(QuestRosterMap.Profiles, quests, battles, scenario,
            game.GetExcelSheet<ContentFinderCondition>()!, game.GetExcelSheet<CompleteJournal>()!);
        var profiles = QuestRosterMap.Profiles;
        QuestRoster Duty(uint instance, uint room = 0) => DutyBattle.Find(instance | 0x80000000u | room << 16)!.Roster;
        bool Before(Func<QuestRoster, int> rank, params QuestRoster[] list) =>
            list.Zip(list.Skip(1)).All(p => rank(p.First) < rank(p.Second));

        // Every entry has a rank in both orders it can be listed in; ranks are unique.
        check(profiles.All(r => order.Story(r) != int.MaxValue) && profiles.Select(order.Story).Distinct().Count() == profiles.Length, "story ranks");
        var duties = profiles.Where(r => DutyBattle.Find(r.Battle) != null).ToArray();
        check(duties.All(r => order.Duty(r) != int.MaxValue) && duties.Select(order.Duty).Distinct().Count() == duties.Length, "duty ranks");

        // Duty Finder order and room order, in both orders.
        foreach (var rank in new Func<QuestRoster, int>[] { order.Duty, order.Story })
        {
            check(Before(rank, Duty(4), Duty(2), Duty(3)), "Sastasha, Tam-Tara, Copperbell");
            check(Before(rank, Duty(4, 1), Duty(4, 2), Duty(4)), "Sastasha boss 1, boss 2, final");
            check(Before(rank, Duty(38, 1), Duty(38, 2), Duty(38, 3), Duty(38)), "Aetherochemical Research Facility rooms");
            check(Before(rank, Duty(30058, 1), Duty(30058, 2), Duty(30058, 3), Duty(30058)), "Rabanastre rooms");
            check(Before(rank, Duty(30017), Duty(30018), Duty(30019)), "Final Coil turns 2, 3, 4");
            check(Before(rank, Duty(30030), Duty(30031), Duty(30032), Duty(30033)), "Alexander Midas turns");
            check(Before(rank, Duty(30078), Duty(30082), Duty(30080), Duty(30084)), "Eden's Gate turns");
            check(Before(rank, Duty(20001), Duty(20002), Duty(20003)), "Ifrit, Titan, Garuda");
            // Round 4 rooms and turns.
            check(Before(rank, Duty(17, 1), Duty(17, 2), Duty(17, 3), Duty(17)), "Pharos Sirius Symond, Zu, Tyrant, siren");
            check(Before(rank, Duty(8, 1), Duty(8, 2), Duty(8, 3), Duty(8)), "Brayflox's Longstop rooms");
            check(Before(rank, Duty(45, 1), Duty(45)), "Hullbreaker Isle (Hard) Sanguine Sirens, final");
            check(Before(rank, Duty(30011, 1), Duty(30011, 2), Duty(30011, 3), Duty(30011)), "Syrcus Tower Scylla, Glasya Labolas, Amon, Xande");
            check(Before(rank, Duty(30115, 1), Duty(30115, 2), Duty(30115, 3), Duty(30115)), "Aglaia rooms");
            check(Before(rank, Duty(30087, 1), Duty(30087, 2), Duty(30087, 3), Duty(30087)), "Copied Factory rooms");
            check(Before(rank, Duty(30134, 1), Duty(30134, 2), Duty(30134, 3), Duty(30134)), "Thaleia rooms");
            check(Before(rank, Duty(30002), Duty(30003)), "Binding Coil turns 1, 2");
            check(Before(rank, Duty(30016), Duty(30017)), "Final Coil turns 1, 2");
            // The raids added from the full list: rooms before the final boss, turns in order.
            foreach (var instance in new uint[] { 30001, 30020, 30029, 30038, 30153, 30163 })
                check(Before(rank, Duty(instance, 1), Duty(instance, 2), Duty(instance, 3), Duty(instance)), $"raid {instance} rooms");
            check(Before(rank, Duty(30047, 1), Duty(30047, 2), Duty(30047, 3), Duty(30047, 4), Duty(30047)), "Dun Scaith rooms");
        }
        check(Before(order.Duty, Duty(30001), Duty(30011), Duty(30020)), "Crystal Tower raids");
        check(Before(order.Duty, Duty(30003), Duty(30005), Duty(30006), Duty(30007), Duty(30008), Duty(30009), Duty(30010)), "Binding and Second Coil turns");
        check(Before(order.Duty, Duty(30029), Duty(30038), Duty(30047), Duty(30021), Duty(30022), Duty(30023), Duty(30024)), "Heavensward raids");
        check(Before(order.Duty, Duty(30049), Duty(30050), Duty(30051), Duty(30052)), "Deltascape turns");
        check(Before(order.Duty, Duty(30126), Duty(30128), Duty(30130)), "Anabaseios circles");
        check(Before(order.Duty, Duty(30135), Duty(30137)), "AAC Light-heavyweight M1, M2");
        check(Before(order.Duty, Duty(30144), Duty(30153), Duty(30163)), "Jeuno, San d'Oria, Windurst");
        check(Before(order.Duty, Duty(30003), Duty(30007)), "Binding Coil before Second Coil");
        check(Before(order.Duty, Duty(30007), Duty(30017)), "Second Coil before Final Coil");

        // The duty finder order is ContentFinderCondition.SortKey within each kind.
        var sortKey = game.GetExcelSheet<ContentFinderCondition>()!.Where(c => c.ContentLinkType == 1 && c.Content.RowId != 0)
            .GroupBy(c => c.Content.RowId).ToDictionary(g => g.Key, g => (int)g.First().SortKey);
        foreach (var kind in new[] { DutyType.Dungeon, DutyType.Trial, DutyType.Raid })
        {
            var listed = DutyBattle.All.Where(d => d.Type == kind).Select(d => d.Roster).OrderBy(order.Duty).ToArray();
            check(listed.Select(r => sortKey[DutyBattle.Find(r.Battle)!.Instance]).Zip(listed.Select(r => sortKey[DutyBattle.Find(r.Battle)!.Instance]).Skip(1))
                .All(p => p.First < p.Second), $"{kind} duty finder order");
        }

        // A quest battle's earlier fights stand right before it, in order.
        foreach (var group in PreBattle.All.GroupBy(p => p.Battle))
        {
            var ranks = group.OrderBy(p => p.Number).Select(p => order.Story(p.Roster)).Append(order.Story(group.First().Main)).ToArray();
            check(ranks.Zip(ranks.Skip(1)).All(p => p.Second == p.First + 1), $"{group.First().Main.Title}: Pre 1, Pre 2, ... then the quest battle");
        }

        // The earlier fights of a duty's room stand directly before it, in number order, in both orders; Boss 1 before them, the final boss after.
        foreach (var rank in new Func<QuestRoster, int>[] { order.Duty, order.Story })
            foreach (var group in PreBattle.All.Where(p => DutyBattle.Find(p.Battle) != null).GroupBy(p => p.Battle))
            {
                var main = DutyBattle.Find(group.Key)!;
                var chain = group.OrderBy(p => p.Number).Select(p => p.Roster).Append(main.Roster).ToArray();
                check(chain.Zip(chain.Skip(1)).All(p => rank(p.Second) == rank(p.First) + 1), $"{main.Title}: Pre 1, Pre 2, ... then the room");
                if (main.RoomNumber > 1) check(rank(Duty(main.Instance, main.RoomNumber - 1)) < rank(chain[0]), $"{main.Title}: after the room before it");
                if (main.RoomNumber != 0) check(rank(chain[^1]) < rank(Duty(main.Instance)), $"{main.Title}: before the final boss");
            }

        // The battles of the missing-quest list sit in their expansion's story order, each earlier fight right before its main entry.
        var inOrder = profiles.OrderBy(order.Story).ToList();
        foreach (var key in new uint[] { 62, 158, 159, 178, 186, 192 }.Concat(new uint[] { 5001, 5003, 5017, 5024, 5032, 5038, 5042, 5046, 5047, 5063, 5068, 5075 }.Select(i => 0x80000000u | i)))
        {
            var at = inOrder.FindIndex(r => r.Battle == key);
            check(at >= 0 && order.Story(inOrder[at]) != int.MaxValue, $"battle {key}: ranked");
            Console.WriteLine($"  Story order of {inOrder[at].Title}: after {string.Join(" / ", inOrder.Skip(Math.Max(0, at - 2)).Take(Math.Min(2, at)).Select(r => r.Title))}, before {string.Join(" / ", inOrder.Skip(at + 1).Take(2).Select(r => r.Title))}");
        }

        // The story's own sequence, within each expansion, and the earlier fight right before its main entry.
        QuestRoster Story(uint key) => profiles.Single(r => r.Battle == key);
        uint Solo(uint instance) => 0x80000000u | instance;
        foreach (var chain in new[] { new[] { Solo(5001), Solo(5003) }, new[] { 158u, Solo(5017) },
                     new[] { Solo(5032), 186u, 192u, Solo(5038), Solo(5042) }, new[] { Solo(5046), Solo(5047) }, new[] { Solo(5068), Solo(5075) } })
            check(Before(order.Story, chain.Select(Story).ToArray()), "story order " + string.Join(", ", chain.Select(k => Story(k).Title)));
        check(order.Story(Story(Solo(5001) + 65536)) + 1 == order.Story(Story(Solo(5001))) && order.Story(Story(Solo(5075) + 65536)) + 1 == order.Story(Story(Solo(5075))) &&
            order.Story(Story(158 + 65536)) + 1 == order.Story(Story(158)), "earlier fights of the missing-quest list stand right before their main entry");

        // The disciple, role and side quest battles are ranked in their expansion's story order: a main scenario quest
        // among the main scenario, the others right after the quests they follow.
        var listKeys = new uint[] { 13, 19, 50, 54, 83, 153, 154, 156, 161, 164, 165, 166, 169, 170, 176, 182, 183, 187, 189, 190, 193, 194, 196 }
            .Concat(new uint[] { 5007, 5012, 5014, 5016, 5018, 5019, 5020, 5027, 5029, 5030, 5033, 5034, 5036, 5066, 5078, 5082 }.Select(i => 0x80000000u | i));
        foreach (var key in listKeys)
        {
            var at = inOrder.FindIndex(r => r.Battle == key);
            check(at >= 0 && order.Story(inOrder[at]) != int.MaxValue, $"battle {key}: ranked");
            Console.WriteLine($"  Story order of {inOrder[at].Title}: after {string.Join(" / ", inOrder.Skip(Math.Max(0, at - 1)).Take(Math.Min(1, at)).Select(r => r.Title))}, before {string.Join(" / ", inOrder.Skip(at + 1).Take(1).Select(r => r.Title))}");
        }
        // Main scenario battles follow the scenario guide (ScenarioTree) order.
        uint QuestId(QuestRoster r) => QuestCategory.QuestOf(r.Battle, id => battles.GetRowOrDefault(id));
        var msq = profiles.Select(r => (Roster: r, Quest: QuestId(r)))
            .Where(x => x.Quest != 0 && scenario.GetRowOrDefault(x.Quest) != null)
            .OrderBy(x => order.Story(x.Roster)).ToArray();
        check(msq.Length > 40, "main scenario sample");
        check(msq.Zip(msq.Skip(1)).All(p => scenario.GetRow(p.First.Quest).Unknown0 <= scenario.GetRow(p.Second.Quest).Unknown0),
            "main scenario order");
        // Across expansions too (the list groups by expansion; the scenario order agrees).
        var firsts = msq.GroupBy(x => quests.GetRow(x.Quest).Expansion.RowId).OrderBy(g => g.Key).Select(g => g.First()).ToArray();
        check(firsts.Length == 6 && firsts.Zip(firsts.Skip(1)).All(p => order.Story(p.First.Roster) < order.Story(p.Second.Roster)),
            "main scenario ARR to Dawntrail");
        Console.WriteLine("  First main scenario battle per expansion: " + string.Join(" / ", firsts.Select(x => x.Roster.Title)));

        // A quest's battle comes after the battles of every quest it requires.
        var prereq = new Dictionary<uint, HashSet<uint>>();
        HashSet<uint> Before2(uint id, int depth)
        {
            if (prereq.TryGetValue(id, out var known)) return known;
            var set = prereq[id] = new HashSet<uint>();
            if (depth > 400 || quests.GetRowOrDefault(id) is not { } q) return set;
            foreach (var p in q.PreviousQuest)
                if (p.RowId != 0 && set.Add(p.RowId)) set.UnionWith(Before2(p.RowId, depth + 1));
            return set;
        }
        var questBattles = profiles.Select(r => (Roster: r, Quest: QuestId(r))).Where(x => x.Quest != 0).ToArray();
        int pairs = 0;
        foreach (var later in questBattles)
            foreach (var earlier in questBattles)
                if (earlier.Quest != later.Quest && Before2(later.Quest, 0).Contains(earlier.Quest))
                {
                    pairs++;
                    check(order.Story(earlier.Roster) < order.Story(later.Roster), $"{earlier.Roster.Title} before {later.Roster.Title}");
                }
        var territories = game.GetExcelSheet<TerritoryType>()!;
        uint Expansion(QuestRoster r) => DutyBattle.Find(r.Battle) is { } d ? territories.GetRow(d.Zone).ExVersion.RowId
            : quests.GetRowOrDefault(QuestId(r))?.Expansion.RowId ?? 99;
        Console.WriteLine("  A Realm Reborn in story order begins: " + string.Join(" / ", profiles.Where(r => Expansion(r) == 0).OrderBy(order.Story).Take(30).Select(r => r.Title)));
        Console.WriteLine($"  Ordering: {msq.Length} main scenario battles in scenario order, {pairs} prerequisite pairs in order.");
    }
}
