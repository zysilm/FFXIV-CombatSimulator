using System.Numerics;
using CombatSimulator;
using Lumina.Excel.Sheets;

// Landing points on the game's own collision files: standing floor under the point and level room around it.
// The navmesh check (Landing.cs) needs vnavmesh's cache, which exists for few maps; this one reads the same
// scene the plugin's ground query uses, so it also covers the rest. Same measure: of 36 probes at 3, 7 and 10 m,
// at least 30 must find standing floor within 1.1 m of the point's height.
internal static class CollisionLanding
{
    // The floor characters stand on by the game's own movement rule: material 0x2000 and not 0x800.
    private static bool Standing(ulong material) => (material & 0x2800) == 0x2000;

    private static float? Floor(CollisionScene scene, float x, float z, float y)
    {
        float? best = null;
        foreach (var (height, tri) in scene.Column(x, z))
            if (Standing(tri.Material) && MathF.Abs(height - y) < 1.1f && (best == null || MathF.Abs(height - y) < MathF.Abs(best.Value - y)))
                best = height;
        return best;
    }

    internal static (bool Floor, int Score) Probe(CollisionScene scene, Vector3 p)
    {
        if (Floor(scene, p.X, p.Z, p.Y) is not { } y) return (false, 0);
        int open = 0;
        foreach (int r in new[] { 3, 7, 10 })
            for (int j = 0; j < 12; j++)
            {
                var a = MathF.PI * j / 6;
                if (Floor(scene, p.X + r * MathF.Cos(a), p.Z + r * MathF.Sin(a), y) != null) open++;
            }
        return (true, open);
    }

    // Every battle given: its resolved map's point stands on collision floor with room around it.
    internal static int CheckAll(Lumina.GameData game, IEnumerable<uint> battles, Func<uint, QuestMap?> map, Action<bool, string> check)
    {
        var territories = game.GetExcelSheet<TerritoryType>()!;
        var scenes = new Dictionary<string, CollisionScene>();
        int n = 0;
        foreach (var battle in battles)
        {
            var at = map(battle)!;
            var bg = territories.GetRow(at.Zone).Bg.ExtractText();
            if (!scenes.TryGetValue(bg, out var scene)) scenes[bg] = scene = new(game, bg);
            var (floor, score) = Probe(scene, at.Position);
            check(floor && score >= 30, $"battle {battle}: collision landing {at.Position} on {bg} (floor {floor}, score {score}/36)");
            Console.WriteLine($"  collision {battle & 0x7FFFFFFF} {at.Position}: floor {floor}, {score}/36 ({bg})");
            n++;
        }
        return n;
    }

    // The earlier fights of duties: collision floor, or where the collision files lack the arena (Emanation) the cached navmesh.
    internal static int CheckEither(Lumina.GameData game, IEnumerable<uint> battles, Func<uint, QuestMap?> map, Func<string, Vector3, bool> navmesh, Action<bool, string> check)
    {
        var territories = game.GetExcelSheet<TerritoryType>()!;
        var scenes = new Dictionary<string, CollisionScene>();
        int n = 0, onNavmesh = 0;
        foreach (var battle in battles)
        {
            var at = map(battle)!;
            var bg = territories.GetRow(at.Zone).Bg.ExtractText();
            if (!scenes.TryGetValue(bg, out var scene)) scenes[bg] = scene = new(game, bg);
            var (floor, score) = Probe(scene, at.Position);
            var viaCollision = floor && score >= 30;
            var viaNavmesh = !viaCollision && navmesh(bg, at.Position);
            if (viaNavmesh) { onNavmesh++; Console.WriteLine($"  navmesh only: battle {battle & 0xFFFFFF} Pre {(battle >> 24) & 0x7F} {at.Position} ({bg})"); }
            check(viaCollision || viaNavmesh, $"battle {battle}: landing {at.Position} on {bg} (collision floor {floor}, {score}/36; navmesh {viaNavmesh})");
            n++;
        }
        Console.WriteLine($"  {n} earlier fights of duties stand on floor ({onNavmesh} on the navmesh only)");
        return n;
    }
}
