using System.Numerics;
using CombatSimulator;
using CombatSimulator.Animation;
using Lumina.Excel.Sheets;

// The raids added from the full list (2026-12-19): 19 openings and 22 boss rooms. Most of these maps have no
// cached navmesh, so their landing points are checked on the game's own collision files, the files the plugin's
// ground query reads: the point stands on floor with room around it (CollisionLanding, 30 of 36), and the player's
// spot and every spot a single opponent can be placed at (the spawn distance, all around) are floor by
// GroundQuery.Raycast, with the same tolerance as the landing check in Plugin.QuestMaps.cs.
internal static class RaidBattles
{
    // Instance -> number of boss rooms.
    internal static readonly Dictionary<uint, int> Added = new()
    {
        [30001] = 3, [30020] = 3, [30005] = 0, [30006] = 0, [30008] = 0, [30009] = 0, [30010] = 0, [30022] = 0, [30023] = 0,
        [30024] = 0, [30029] = 3, [30038] = 3, [30047] = 4, [30050] = 0, [30052] = 0, [30128] = 0, [30135] = 0, [30153] = 3, [30163] = 3,
    };
    internal static bool Is(DutyBattle duty) => Added.ContainsKey(duty.Instance);

    // Configuration.SpawnDistance default: where a single opponent is placed in front of the player (facing is free).
    private const float SpawnDistance = 5f;

    internal static void Run(Lumina.GameData game, Func<uint, QuestMap?> map, Action<bool, string> check, Action<QuestRoster, QuestActor> actor)
    {
        var entries = DutyBattle.All.Concat(DutyBattle.Intermediate).Where(Is).ToArray();
        check(DutyBattle.All.Count(Is) == 19 && entries.Length == 19 + 22, "added raid entry counts");
        check(Added.All(a => DutyBattle.Intermediate.Count(d => d.Instance == a.Key) == a.Value), "added raid room counts");
        var territories = game.GetExcelSheet<TerritoryType>()!;
        var bases = game.GetExcelSheet<BNpcBase>()!;
        var models = game.GetExcelSheet<ModelChara>()!;
        var finder = game.GetExcelSheet<ContentFinderCondition>()!.Where(c => c.ContentLinkType == 1 && c.Content.RowId != 0)
            .GroupBy(c => c.Content.RowId).ToDictionary(g => g.Key, g => g.First());
        var scenes = new Dictionary<string, CollisionScene>();
        int ground = 0;
        foreach (var d in entries)
        {
            var at = map(d.Key);
            check(at is { TaskMap: true } && at.Zone == d.Zone, $"{d.Title}: map");
            check(finder[d.Instance].ContentType.RowId == 5 && finder[d.Instance].TerritoryType.RowId == d.Zone, $"{d.Title}: duty finder row");
            foreach (var boss in d.Bosses)
            {
                actor(d.Roster, boss);
                // A model the plugin can show, not a dummy, a helper or an invisible base, at a sane size.
                var row = bases.GetRow(boss.BaseId);
                var model = models.GetRow(row.ModelChara.RowId);
                check(model.Type is 1 or 2 or 3 && row.ModelChara.RowId != 480 && row.Scale is > 0.3f and < 10f, $"{d.Title}: {boss.Name} model {row.ModelChara.RowId} type {model.Type} scale {row.Scale}");
                // A demihuman or human base brings its own body (equipment row with a body model), or it would draw invisible.
                if (model.Type is 1 or 2)
                    check(row.NpcEquip.RowId != 0 && row.NpcEquip.Value.ModelBody != 0, $"{d.Title}: {boss.Name} has no body equipment");
            }
            // The player's spot and the opponent's spot, all around, by the plugin's own ground query.
            var bg = territories.GetRow(d.Zone).Bg.ExtractText();
            if (!scenes.TryGetValue(bg, out var scene)) scenes[bg] = scene = new(game, bg);
            bool Floor(Vector3 p) => GroundQuery.Raycast(scene, p + Vector3.UnitY * 2, -Vector3.UnitY, 5f, out var hit) &&
                float.IsFinite(hit.Point.Y) && MathF.Abs(hit.Point.Y - at!.Position.Y) <= 1.5f;
            int around = 0;
            for (int j = 0; j < 24; j++)
            {
                var a = MathF.PI * j / 12;
                if (Floor(at!.Position + new Vector3(MathF.Sin(a), 0, MathF.Cos(a)) * SpawnDistance)) around++;
            }
            check(Floor(at!.Position) && around == 24, $"{d.Title}: ground at {at.Position}, {around}/24 spawn directions");
            ground++;
        }
        // Landing: floor with open ground around, on the game's collision files.
        CollisionLanding.CheckAll(game, entries.Select(d => d.Key), map, check);
        Console.WriteLine($"  Added raids: {entries.Length} entries ({ground} ground-checked) stand on collision floor.");
    }
}
