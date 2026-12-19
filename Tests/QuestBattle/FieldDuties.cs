using System.Numerics;
using CombatSimulator;
using CombatSimulator.Animation;
using Lumina.Excel.Sheets;

// The Masked Carnivale (32 stages), Save the Queen (40 fights) and the Variant dungeons (4 last bosses, 16 rooms), added 2026-12-19.
// Offline: keys, titles, counts. With the game data: duty finder rows, territories, bases and models, ground under the
// landing point and around the spawn on the game's own collision files, the opener quest of each stage.
internal static class FieldDuties
{
    internal const int Stages = 32, Queen = 40, Variants = 4, VariantRooms = 16;
    private static readonly uint[] QueenRows = [27, 30, 31, 33];
    private static readonly uint[] QueenZones = [920, 936, 937, 975];

    internal static bool Is(DutyBattle d) => d.Type is DutyType.Carnivale or DutyType.SaveTheQueen or DutyType.VariantDungeon;
    private static IEnumerable<DutyBattle> Entries => DutyBattle.All.Concat(DutyBattle.Intermediate).Where(Is);

    internal static void CheckCatalogue(Action<bool> checkAll)
    {
        void check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0) { if (!ok) Console.WriteLine($"  FieldDuties.cs line {line} failed"); checkAll(ok); }
        var stages = DutyBattle.All.Where(d => d.Type == DutyType.Carnivale).OrderBy(d => d.Instance).ToArray();
        check(stages.Length == Stages && stages.Select(d => d.Instance).SequenceEqual(Enumerable.Range(35001, Stages).Select(i => (uint)i)));
        foreach (var d in stages)
        {
            check(d.Key == (0x80000000u | d.Instance) && d.Kind == "Masked Carnivale" && d.Zone == 796 && d.Journal == 0 && d.Cut == 0 && d.Anchor == 0);
            check(d.Title.StartsWith($"Stage {d.Instance - 35000}: ") && d.LayoutPoint == new Vector3(100f, 2f, 100f) && d.UnlockQuest != 0);
            check(d.Bosses.Length is >= 1 and <= 5 && d.Bosses.All(a => a.BaseId > 0 && a.NameId > 0));
            check(d.Roster.Cut == 0 && d.Roster.Allies.Length == 0 && QuestRosterMap.Resolve(d.Key, 0)?.Enemies == d.Bosses);
        }
        // The stages are opened by four quests, in expansion order.
        check(stages.Select(d => d.UnlockQuest).Distinct().SequenceEqual(new uint[] { 68734, 69272, 69529, 70313 }));

        var queen = DutyBattle.All.Where(d => d.Type == DutyType.SaveTheQueen).ToArray();
        check(queen.Length == Queen && queen.Select(d => d.Key).Distinct().Count() == Queen);
        foreach (var d in queen)
        {
            check(d.Kind == "Save the Queen" && d.Instance is >= 50000 and < 65536 && QueenRows.Contains(d.ContentRow) && QueenZones.Contains(d.Zone));
            check((d.Instance - 50000) % 100 is > 0 and < 50 && d.Journal == 0 && d.Cut == 0 && d.Anchor == 0 && d.RoomNumber == 0 && d.UnlockQuest == 0);
            check(d.LayoutPoint is { } p && float.IsFinite(p.X + p.Y + p.Z) && d.Bosses.Length is >= 1 and <= 5 && d.Bosses.Any(a => a.Boss));
            check(d.Roster.Allies.Length == 0 && QuestRosterMap.Resolve(d.Key, 0)?.Enemies == d.Bosses && DutyBattle.Find(d.Key) == d);
            // The record's title: the Savage duel is listed without the version word.
            check(!d.Title.Contains("(Savage)") && !d.Title.Contains("(solo duel)"));
        }
        // "Breaching the Dalriada" appears twice: each title carries its enemy.
        check(queen.Count(d => d.Title.Contains("Breaching the Dalriada")) == 2 && queen.Select(d => d.Title).Distinct().Count() == Queen);
        check(queen.Count(d => d.Zone == 975 && d.ContentRow == 33) == 16 && queen.Count(d => d.ContentRow == 27) == 17 && queen.Count(d => d.Zone == 936) == 6);

        var openings = DutyBattle.All.Where(d => d.Type == DutyType.VariantDungeon).ToArray();
        var rooms = DutyBattle.Intermediate.Where(d => d.Type == DutyType.VariantDungeon).ToArray();
        check(openings.Length == Variants && rooms.Length == VariantRooms);
        check(openings.Select(d => d.Instance).OrderBy(i => i).SequenceEqual(new uint[] { 36001, 36002, 36003, 36004 }));
        foreach (var d in openings.Concat(rooms))
        {
            check(d.Kind == "Variant Dungeon" && d.Journal == 0 && d.Cut == 0 && d.Anchor == 0 && d.LayoutPoint is { } p && float.IsFinite(p.X + p.Y + p.Z));
            check(d.Title.Contains(" - ") && d.Bosses.Length is >= 1 and <= 5 && d.Bosses.All(a => a.Boss || d.Bosses.Length > 1) && d.Bosses.Any(a => a.Boss));
            check(DutyBattle.Find(d.Key) == d && QuestRosterMap.Resolve(d.Key, 0)?.Enemies == d.Bosses);
            // The room number is part of the key; rooms 1 to 5, 0 is the opening entry (the hidden last boss).
            check(d.Key == (d.Instance | 0x80000000u | d.RoomNumber << 16) && d.RoomNumber <= 5);
        }
        // The room numbers: 1-4 everywhere, The Merchant's Tale has five rooms; Quaqua's room (Aloalo room 1) is left out, its place is unknown.
        check(rooms.GroupBy(d => d.Instance).OrderBy(g => g.Key).Select(g => string.Join("", g.Select(r => r.RoomNumber).Order())).SequenceEqual(["1234", "1234", "234", "12345"]));
        check(DutyBattle.HasRooms(36004) && !DutyBattle.All.Any(d => d.Type == DutyType.VariantDungeon && d.Title.Contains("Boss ")));
    }

    internal static void Run(Lumina.GameData game, Func<uint, QuestMap?> map, Action<bool, string> check, Action<QuestRoster, QuestActor> actor)
    {
        var entries = Entries.ToArray();
        check(entries.Length == Stages + Queen + Variants + VariantRooms, "field duty entry count");
        var territories = game.GetExcelSheet<TerritoryType>()!;
        var bases = game.GetExcelSheet<BNpcBase>()!;
        var models = game.GetExcelSheet<ModelChara>()!;
        var quests = game.GetExcelSheet<Quest>()!;
        var finders = game.GetExcelSheet<ContentFinderCondition>()!;
        var scenes = new Dictionary<string, CollisionScene>();
        int ground = 0, worst = 24;
        foreach (var d in entries)
        {
            var row = d.Type == DutyType.SaveTheQueen
                ? finders.Single(c => c.ContentType.RowId == 29 && c.ContentLinkType == 3 && c.Content.RowId == d.ContentRow && c.TerritoryType.RowId == d.Zone)
                : finders.First(c => c.ContentLinkType == 1 && c.Content.RowId == d.Instance);
            var zone = territories.GetRow(d.Zone);
            check(row.ContentType.RowId == (uint)d.Type && row.TerritoryType.RowId == d.Zone, $"{d.Title}: duty finder row");
            // The Carnivale arena (796) is one territory for 32 duty finder rows: its own row is the first stage.
            check(d.Type == DutyType.Carnivale ? zone.ContentFinderCondition.Value.ContentType.RowId == 27 : zone.ContentFinderCondition.RowId == row.RowId, $"{d.Title}: the territory's duty finder row");
            check(zone.TerritoryIntendedUse.RowId == d.Type switch
            {
                DutyType.Carnivale => 45u, DutyType.VariantDungeon => 4u, _ => d.Zone is 936 ? 52u : d.Zone is 937 ? 53u : 48u,
            }, $"{d.Title}: territory intended use {zone.TerritoryIntendedUse.RowId}");
            var at = map(d.Key);
            check(at is { TaskMap: true } && at.Zone == d.Zone && at.Position == d.LayoutPoint, $"{d.Title}: map");
            foreach (var boss in d.Bosses)
            {
                actor(d.Roster, boss);
                var b = bases.GetRow(boss.BaseId);
                var model = models.GetRow(b.ModelChara.RowId);
                check(model.Type is 1 or 2 or 3 && b.ModelChara.RowId != 480 && b.Scale is > 0.3f and < 10f, $"{d.Title}: {boss.Name} model {b.ModelChara.RowId} type {model.Type} scale {b.Scale}");
                if (model.Type is 1 or 2) check(b.NpcEquip.RowId != 0 && b.NpcEquip.Value.ModelBody != 0, $"{d.Title}: {boss.Name} has no body equipment");
            }
            if (d.Type == DutyType.Carnivale)
            {
                check(d.Title == $"Stage {d.Instance - 35000}: {row.Name.ExtractText()}", $"{d.Title}: stage title");
                check(quests.GetRow(d.UnlockQuest).Expansion.RowId == (d.Instance <= 35025 ? 0u : d.Instance <= 35030 ? 1u : d.Instance == 35031 ? 2u : 3u), $"{d.Title}: expansion of its opener quest");
            }
            // The player's spot and the opponent's spot, all around, by the plugin's own ground query.
            var bg = zone.Bg.ExtractText();
            if (!scenes.TryGetValue(bg, out var scene)) scenes[bg] = scene = new(game, bg);
            bool Floor(Vector3 p) => GroundQuery.Raycast(scene, p + Vector3.UnitY * 2, -Vector3.UnitY, 5f, out var hit) &&
                float.IsFinite(hit.Point.Y) && MathF.Abs(hit.Point.Y - at!.Position.Y) <= 1.5f;
            int around = 0;
            for (int j = 0; j < 24; j++)
            {
                var a = MathF.PI * j / 12;
                if (Floor(at!.Position + new Vector3(MathF.Sin(a), 0, MathF.Cos(a)) * 5f)) around++;
            }
            worst = Math.Min(worst, around);
            Console.WriteLine($"  {d.Kind} {d.Title}: ground {(Floor(at!.Position) ? "yes" : "NO")}, {around}/24 spawn directions");
            check(Floor(at!.Position) && around >= 18, $"{d.Title}: ground at {at.Position}, {around}/24 spawn directions");
            ground++;
        }
        CollisionLanding.CheckAll(game, entries.Select(d => d.Key), map, check);
        Console.WriteLine($"  Field duties: {entries.Length} entries ({ground} ground-checked, at least {worst}/24 spawn directions) stand on collision floor.");
    }
}
