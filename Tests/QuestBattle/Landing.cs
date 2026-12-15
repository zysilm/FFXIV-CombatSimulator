#if VNAVMESH
using System.Numerics;
using CombatSimulator;

// Landing points must stand on vnavmesh's cached mesh for the arena (every cached mesh of the
// layout), with open floor around them: at least 30 of 36 probes at 3, 7 and 10 m.
internal static class Landing
{
    private static readonly string Cache = Environment.ExpandEnvironmentVariables(@"%APPDATA%/XIVLauncher/pluginConfigs/vnavmesh/meshcache");
    private static readonly Dictionary<string, List<DotRecast.Detour.DtNavMeshQuery>> Meshes = new();
    private static readonly DotRecast.Detour.DtQueryDefaultFilter Filter = new();

    private static List<DotRecast.Detour.DtNavMeshQuery> Load(string bg)
    {
        if (Meshes.TryGetValue(bg, out var list)) return list;
        list = new();
        if (Directory.Exists(Cache))
            foreach (var file in Directory.GetFiles(Cache, bg.Replace('/', '_') + "__*.navmesh").Where(f => new FileInfo(f).Length > 12))
            {
                try
                {
                    using var reader = new BinaryReader(File.OpenRead(file));
                    reader.BaseStream.Position = 8;
                    int version = reader.ReadInt32();
                    reader.BaseStream.Position = 0;
                    list.Add(new DotRecast.Detour.DtNavMeshQuery(Navmesh.Navmesh.Deserialize(reader, version).Mesh));
                }
                catch (Exception) { /* another cache version: not readable here */ }
            }
        return Meshes[bg] = list;
    }

    private static bool On(DotRecast.Detour.DtNavMeshQuery q, Vector3 p, out float y)
    {
        q.FindNearestPoly(new(p.X, p.Y, p.Z), new(.3f, 1.3f, .3f), Filter, out var poly, out var hit, out var over);
        y = hit.Y;
        return poly != 0 && over && MathF.Abs(hit.Y - p.Y) < 1.1f;
    }

    internal static (int Meshes, int Standing, int Score) Probe(string bg, Vector3 p)
    {
        var meshes = Load(bg);
        int standing = 0, score = 99;
        foreach (var q in meshes)
        {
            if (!On(q, p, out var y) || MathF.Abs(y - p.Y) > .6f) continue;
            standing++;
            int open = 0;
            foreach (int r in new[] { 3, 7, 10 })
                for (int j = 0; j < 12; j++)
                {
                    var a = MathF.PI * j / 6;
                    if (On(q, new(p.X + r * MathF.Cos(a), y, p.Z + r * MathF.Sin(a)), out _)) open++;
                }
            score = Math.Min(score, open);
        }
        return (meshes.Count, standing, standing == 0 ? 0 : score);
    }

    internal static int CheckAll(IEnumerable<DutyBattle> duties, Func<DutyBattle, (string Bg, Vector3 Point)> where, Action<bool, string> check)
    {
        int n = 0;
        foreach (var d in duties)
        {
            var (bg, p) = where(d);
            var (meshes, standing, score) = Probe(bg, p);
            check(meshes > 0 && standing == meshes && score >= 30, $"{d.Title}: landing {p} on {bg} ({standing}/{meshes} meshes, score {score}/36)");
            n++;
        }
        return n;
    }
}
#endif
