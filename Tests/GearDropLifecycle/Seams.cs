using System.Numerics;
using AdvancedRagdoll;
using CombatSimulator.Animation;
using CombatSimulator.Dev;
using Lumina;


/// <summary>
/// Break apart, offline (argument `seams [sqpack]`): real body tops and lower garments from the game data, broken
/// into their regions in the reference pose. For each region clone, every vertex of that region (its
/// strongest bone is in the region) is skinned with the region's hidden bones collapsed, and its
/// displacement measured, for three collapse points:
///   seam    - production (GarmentBreak.SeamBone): another side region at its own first bone, the anchor at the
///             sleeve's / leg's first bone, or at its own joint for tails / skirts (several chain heads);
///   joint   - every hidden bone at its own joint;
///   subtree - every hidden part at its subtree root (the skeleton root for the anchor), as the older
///             "hide a part" code collapses a subtree.
/// Also reports how the garments split and how many triangles straddle a seam (drawn squashed).
/// </summary>
internal static class Seams
{
    private sealed class Stats
    {
        public readonly List<float> Displacement = new();
        public int Triangles, Stretched;
    }

    private static System.Reflection.MethodInfo? rawParser;

    // The production raw .mdl parser (Lumina's misreads version 6 bone tables), from a built plugin:
    // COMBATSIM_PLUGIN_DIR, never a bin/Release a running game hot-reloads. Loaded once.
    private static System.Reflection.MethodInfo RawParser()
    {
        if (rawParser != null) return rawParser;
        var pluginDirectory = Environment.GetEnvironmentVariable("COMBATSIM_PLUGIN_DIR")
            ?? throw new Exception("set COMBATSIM_PLUGIN_DIR to a CombatSimulator build output");
        var devDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher/addon/Hooks/dev");
        System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            foreach (var directory in new[] { pluginDirectory, devDirectory })
            {
                var file = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(file)) return System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
            }
            return null;
        };
        var plugin = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(pluginDirectory, "CombatSimulator.dll"));
        return rawParser = plugin.GetType("CombatSimulator.Animation.RagdollController", true)!
            .GetMethod("TryReadModelGeometryData", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    }

    public static int Run(string sqpack, string? chestSplit, bool topsOnly)
    {
        var parse = RawParser();
        using var game = new GameData(sqpack);
        var rules = new[] { "seam", "joint", "subtree" };
        var stats = rules.ToDictionary(r => r, _ => new Stats());
        var torso = new Stats();
        Stats pairedWhole = new(), pairedSplit = new();
        int chestTops = 0, brokenTops = 0;
        var splits = new Dictionary<string, int>();
        var perRegion = new Dictionary<(string, GarmentRegion), List<float>>();
        int models = 0, unreadable = 0, whole = 0, seamTriangles = 0, allTriangles = 0, skippedVertices = 0, allVertices = 0;

        foreach (var race in new[] { 101, 201 })
        {
            var sklb = game.GetFile($"chara/human/c{race:D4}/skeleton/base/b0001/skl_c{race:D4}b0001.sklb")?.Data;
            if (sklb == null) { Console.WriteLine($"c{race:D4}: no skeleton"); continue; }
            var skeleton = Skeleton.Read(sklb);
            var positions = skeleton.Model.Select(m => m.Translation).ToArray();
            foreach (var (slot, suffix) in topsOnly ? new[] { (1, "top") } : new[] { (1, "top"), (3, "dwn") })
            {
                var paths = new List<string>();
                for (var id = 1; id < 10000 && paths.Count < 60; id += 7)
                {
                    var path = $"chara/equipment/e{id:D4}/model/c{race:D4}e{id:D4}_{suffix}.mdl";
                    if (game.FileExists(path)) paths.Add(path);
                }
                foreach (var path in paths)
                {
                    ModelGeometryData data;
                    var bytes = game.GetFile(path)?.Data;
                    object?[] parameters = { bytes, null };
                    if (bytes == null || !(bool)parse.Invoke(null, parameters)!) { unreadable++; continue; }
                    data = new ModelGeometryData();
                    foreach (var field in typeof(ModelGeometryData).GetFields())
                        field.SetValue(data, parameters[1]!.GetType().GetField(field.Name)!.GetValue(parameters[1]));
                    models++;
                    var boneNames = data.BoneNameOffsets.Select(o => RenderedGeometryDecoder.StringAt(data.Strings, o)).ToArray();
                    var plan = GarmentBreak.PlanRegions(slot, skeleton.Names, skeleton.Parents, GarmentRegionWeights.Read(data, skeleton.Names), chestSplit);
                    var key = $"{suffix}: {string.Join("+", plan)}";
                    splits[key] = splits.GetValueOrDefault(key) + 1;
                    if (plan.Count < 2) { whole++; continue; }
                    if (slot == 1) { brokenTops++; if (plan.Contains(GarmentRegion.Chest)) chestTops++; }

                    var (vertices, triangles) = Decode(data);
                    var toSkeleton = boneNames.Select(skeleton.Index).ToArray();
                    var mask = GarmentBreak.RegionMask(plan);
                    var anchor = GarmentBreak.AnchorRegion(slot);
                    var rawMap = GarmentBreak.BuildRegionMap(slot, skeleton.Names, skeleton.Parents, mask, GarmentRegion.Whole, chestSplit).Map;
                    // The region each vertex belongs to: its strongest bone's; -1 when a bone is not in the skeleton.
                    var owner = vertices.Select(v =>
                    {
                        if (v.Influences.Any(i => toSkeleton[i.BoneIndex] < 0)) return -1;
                        var strongest = v.Influences.MaxBy(i => i.Weight);
                        return (int)rawMap[toSkeleton[strongest.BoneIndex]];
                    }).ToArray();
                    allVertices += vertices.Count;
                    skippedVertices += owner.Count(o => o < 0);
                    for (var t = 0; t + 2 < triangles.Count; t += 3)
                    {
                        allTriangles++;
                        int a = owner[triangles[t]], b = owner[triangles[t + 1]], c = owner[triangles[t + 2]];
                        if (a >= 0 && (a != b || b != c)) seamTriangles++;
                    }

                    // Paired comparison on the tops that get a chest piece: their torso pieces split (torso +
                    // chest) against the same top with the torso whole.
                    if (plan.Contains(GarmentRegion.Chest))
                    {
                        var wholeTorso = plan.Where(r => r != GarmentRegion.Chest).ToList();
                        TorsoSeams(slot, skeleton, positions, vertices, triangles, toSkeleton, wholeTorso, chestSplit, pairedWhole);
                        TorsoSeams(slot, skeleton, positions, vertices, triangles, toSkeleton, plan, chestSplit, pairedSplit);
                    }

                    foreach (var region in plan)
                    {
                        var (map, rootOf, shown) = GarmentBreak.BuildRegionMap(slot, skeleton.Names, skeleton.Parents, mask, region, chestSplit);
                        foreach (var rule in rules)
                        {
                            var target = new Vector3[positions.Length];
                            for (var i = 0; i < positions.Length; i++)
                                if (map[i] != region)
                                    target[i] = rule switch
                                    {
                                        "seam" => positions[GarmentBreak.SeamBone(i, map, rootOf, shown, anchor, GarmentBreak.HostRegion(slot, region, mask))],
                                        "joint" => positions[i],
                                        _ => positions[map[i] == anchor ? 0 : rootOf[i]],
                                    };
                            var moved = new Vector3[vertices.Count];
                            for (var v = 0; v < vertices.Count; v++)
                            {
                                if (owner[v] != (int)region) continue;
                                var p = vertices[v].WorldPosition;
                                var total = vertices[v].Influences.Sum(i => i.Weight);
                                var q = Vector3.Zero;
                                foreach (var influence in vertices[v].Influences)
                                {
                                    var bone = toSkeleton[influence.BoneIndex];
                                    q += (map[bone] == region ? p : target[bone]) * (influence.Weight / total);
                                }
                                moved[v] = q;
                                stats[rule].Displacement.Add(Vector3.Distance(p, q));
                                if (rule == "seam" && region is GarmentRegion.Torso or GarmentRegion.Chest) torso.Displacement.Add(Vector3.Distance(p, q));
                                perRegion.TryAdd((rule, region), new List<float>()); perRegion[(rule, region)].Add(Vector3.Distance(p, q));
                            }
                            for (var t = 0; t + 2 < triangles.Count; t += 3)
                            {
                                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                                if (owner[a] != (int)region || owner[b] != (int)region || owner[c] != (int)region) continue;
                                stats[rule].Triangles++;
                                var torsoPiece = rule == "seam" && region is GarmentRegion.Torso or GarmentRegion.Chest;
                                if (torsoPiece) torso.Triangles++;
                                if (Stretch(vertices[a].WorldPosition, vertices[b].WorldPosition, moved[a], moved[b]) ||
                                    Stretch(vertices[b].WorldPosition, vertices[c].WorldPosition, moved[b], moved[c]) ||
                                    Stretch(vertices[c].WorldPosition, vertices[a].WorldPosition, moved[c], moved[a]))
                                {
                                    stats[rule].Stretched++;
                                    if (torsoPiece) torso.Stretched++;
                                }
                            }
                        }
                    }
                }
            }
        }

        Console.WriteLine($"== chest split at {chestSplit ?? "(none: torso whole)"}");
        Console.WriteLine($"models read {models} (unreadable {unreadable}); drop whole {whole}");
        if (chestSplit != null)
        {
            Console.WriteLine($"  tops with a chest piece, torso whole: {Summary(pairedWhole)}");
            Console.WriteLine($"  tops with a chest piece, split      : {Summary(pairedSplit)}");
        }
        {
            var d = torso.Displacement.OrderBy(x => x).ToArray();
            float P(double q) => d.Length == 0 ? 0 : d[Math.Min(d.Length - 1, (int)(q * d.Length))] * 1000f;
            Console.WriteLine($"tops broken {brokenTops}, of them with a chest piece {chestTops}; torso pieces (torso + chest, seam rule): " +
                              $"{d.Length} vertices p95 {P(.95):F1} mm p99 {P(.99):F1} mm max {(d.Length > 0 ? d[^1] * 1000 : 0):F0} mm, >10mm {100.0 * d.Count(x => x > .01f) / Math.Max(1, d.Length):F2}%, " +
                              $"triangles with an edge changed >25% {100.0 * torso.Stretched / Math.Max(1, torso.Triangles):F2}% of {torso.Triangles}");
        }
        foreach (var (key, count) in splits.OrderBy(k => k.Key)) Console.WriteLine($"  {count,3}  {key}");
        Console.WriteLine($"triangles straddling a seam (drawn squashed in both pieces): {seamTriangles}/{allTriangles} = {100.0 * seamTriangles / Math.Max(1, allTriangles):F1}%");
        Console.WriteLine($"vertices on bones the base skeleton lacks (not measured): {skippedVertices}/{allVertices}");
        Console.WriteLine("rule     region vertices  p50 mm  p95 mm  p99 mm  max mm  >10mm   >30mm   triangles with an edge changed >25%");
        foreach (var rule in rules)
        {
            var d = stats[rule].Displacement.OrderBy(x => x).ToArray();
            float P(double q) => d.Length == 0 ? 0 : d[Math.Min(d.Length - 1, (int)(q * d.Length))] * 1000f;
            Console.WriteLine($"{rule,-8} {d.Length,15}  {P(.5),6:F1}  {P(.95),6:F1}  {P(.99),6:F1}  {(d.Length > 0 ? d[^1] * 1000 : 0),6:F0}  " +
                              $"{100.0 * d.Count(x => x > .01f) / Math.Max(1, d.Length),5:F2}%  {100.0 * d.Count(x => x > .03f) / Math.Max(1, d.Length),5:F2}%  " +
                              $"{100.0 * stats[rule].Stretched / Math.Max(1, stats[rule].Triangles):F2}% of {stats[rule].Triangles}");
        }
        foreach (var ((rule, region), list) in perRegion.OrderBy(k => k.Key.Item2).ThenBy(k => k.Key.Item1))
        {
            var s = list.OrderBy(x => x).ToArray();
            Console.WriteLine($"  {region,-12} {rule,-8} n={s.Length,6}  p50 {s[s.Length / 2] * 1000,6:F1}  p95 {s[(int)(s.Length * .95)] * 1000,6:F1} mm  >10mm {100.0 * s.Count(x => x > .01f) / s.Length,5:F1}%");
        }
        return 0;
    }

    // Seam rule only: displacement of the torso pieces' own vertices and their stretched triangles.
    private static void TorsoSeams(int slot, Skeleton skeleton, Vector3[] positions, List<RenderedGeometryVertex> vertices,
        List<int> triangles, int[] toSkeleton, IReadOnlyList<GarmentRegion> plan, string? chestSplit, Stats sink)
    {
        var mask = GarmentBreak.RegionMask(plan);
        var anchor = GarmentBreak.AnchorRegion(slot);
        var raw = GarmentBreak.BuildRegionMap(slot, skeleton.Names, skeleton.Parents, mask, GarmentRegion.Whole, chestSplit).Map;
        var owner = vertices.Select(v => (int)raw[toSkeleton[v.Influences.MaxBy(i => i.Weight).BoneIndex]]).ToArray();
        foreach (var region in plan.Where(r => r is GarmentRegion.Torso or GarmentRegion.Chest))
        {
            var (map, rootOf, shown) = GarmentBreak.BuildRegionMap(slot, skeleton.Names, skeleton.Parents, mask, region, chestSplit);
            var moved = new Vector3[vertices.Count];
            for (var v = 0; v < vertices.Count; v++)
            {
                if (owner[v] != (int)region) continue;
                var p = vertices[v].WorldPosition;
                var total = vertices[v].Influences.Sum(i => i.Weight);
                var q = Vector3.Zero;
                foreach (var influence in vertices[v].Influences)
                {
                    var bone = toSkeleton[influence.BoneIndex];
                    q += (map[bone] == region ? p : positions[GarmentBreak.SeamBone(bone, map, rootOf, shown, anchor, GarmentBreak.HostRegion(slot, region, mask))]) * (influence.Weight / total);
                }
                moved[v] = q;
                sink.Displacement.Add(Vector3.Distance(p, q));
            }
            for (var t = 0; t + 2 < triangles.Count; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (owner[a] != (int)region || owner[b] != (int)region || owner[c] != (int)region) continue;
                sink.Triangles++;
                if (Stretch(vertices[a].WorldPosition, vertices[b].WorldPosition, moved[a], moved[b]) ||
                    Stretch(vertices[b].WorldPosition, vertices[c].WorldPosition, moved[b], moved[c]) ||
                    Stretch(vertices[c].WorldPosition, vertices[a].WorldPosition, moved[c], moved[a]))
                    sink.Stretched++;
            }
        }
    }

    private static string Summary(Stats s)
    {
        var d = s.Displacement.OrderBy(x => x).ToArray();
        float P(double q) => d.Length == 0 ? 0 : d[Math.Min(d.Length - 1, (int)(q * d.Length))] * 1000f;
        return $"{d.Length} vertices p95 {P(.95):F1} mm p99 {P(.99):F1} mm max {(d.Length > 0 ? d[^1] * 1000 : 0):F0} mm, " +
               $">10mm {100.0 * d.Count(x => x > .01f) / Math.Max(1, d.Length):F2}%, triangles with an edge changed >25% " +
               $"{100.0 * s.Stretched / Math.Max(1, s.Triangles):F2}% of {s.Triangles}";
    }

    private static bool Stretch(Vector3 a, Vector3 b, Vector3 a2, Vector3 b2)
    {
        var before = Vector3.Distance(a, b);
        return before > 1e-5f && MathF.Abs(Vector3.Distance(a2, b2) - before) > 0.25f * before;
    }

    private static (List<RenderedGeometryVertex> Vertices, List<int> Triangles) Decode(ModelGeometryData data)
    {
        var vertices = new List<RenderedGeometryVertex>();
        var triangles = new List<int>();
        if (data.Lods.Length == 0) return (vertices, triangles);
        var identity = new Matrix4x4[Math.Max(1, data.BoneNameOffsets.Length)];
        Array.Fill(identity, Matrix4x4.Identity);
        var lod = data.Lods[0];
        for (var meshIndex = lod.MeshIndex; meshIndex < Math.Min(data.Meshes.Length, lod.MeshIndex + lod.MeshCount); meshIndex++)
        {
            var mesh = data.Meshes[meshIndex];
            if (mesh.BoneTableIndex >= data.BoneTables.Length) continue;
            var palette = data.BoneTables[mesh.BoneTableIndex].BoneIndex;
            var map = palette.Select(p => p < data.BoneNameOffsets.Length ? (int)p : -1).ToArray();
            RenderedGeometryDecoder.Append(data, 0, meshIndex, 0, uint.MaxValue, new bool[data.Shapes.Length], map, identity,
                null, Matrix4x4.Identity, vertices, triangles);
        }
        return (vertices, triangles);
    }
}
