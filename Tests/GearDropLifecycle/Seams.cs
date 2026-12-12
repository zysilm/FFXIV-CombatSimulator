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
internal static partial class Seams
{
    private sealed class Stats
    {
        public readonly List<float> Displacement = new();
        public int Triangles, Stretched;
    }

    private static System.Reflection.MethodInfo? rawParser;

    internal static void Cloth(string file)
    {
        object?[] parameters = { File.ReadAllBytes(file), null };
        if (!(bool)RawParser().Invoke(null, parameters)!) throw new InvalidDataException(file);
        var data = new ModelGeometryData();
        foreach (var field in typeof(ModelGeometryData).GetFields())
            field.SetValue(data, parameters[1]!.GetType().GetField(field.Name)!.GetValue(parameters[1]));
        var (vertices, triangles) = Decode(data);
        var names = data.BoneNameOffsets.Select(o => RenderedGeometryDecoder.StringAt(data.Strings, o)).ToArray();
        Console.WriteLine($"{Path.GetFileName(file)} vertices={vertices.Count} faces={triangles.Count/3} bones={names.Length}");
        Console.WriteLine(string.Join(" ", names));
        Console.WriteLine(string.Join(" ", data.Meshes.Take(data.Lods[0].MeshCount).Select(m => $"mat{m.MaterialIndex}={m.VertexCount}")));
        var mobility = names.Select((_,i)=>i==0 ? .06f : 1f).ToArray();
        var cloth = new GarmentMeshConstraints(vertices,triangles,mobility);
        if (cloth.Count==0 || cloth.EdgeCount==0) throw new Exception("No cloth topology");
        float maxLag = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int frame=0;frame<120;frame++)
        {
            float t = Math.Min(1,frame/45f);
            var transform = Matrix4x4.CreateRotationZ(t*1.57f)*Matrix4x4.CreateTranslation(.8f*t+(frame>=90 ? 2 : 0),0,0);
            Array.Fill(cloth.Skin,transform);
            cloth.Advance(1f/60,[],float.NegativeInfinity);
            for (int i=0;i<names.Length;i++)
            {
                if (cloth.Skin[i]!=transform) throw new Exception("Slide input altered");
                float lag = cloth.Correction[i].Length();
                if (!(lag<.226f)) throw new Exception("Non-finite or stranded cloth");
                maxLag=Math.Max(maxLag,lag);
            }
        }
        if (!cloth.Correction.Any(v=>v.Y<-.001f)) throw new Exception("No gravity response");
        Console.WriteLine($"particles={cloth.Count} edges={cloth.EdgeCount} max correction={maxLag*1000:F1} mm {timer.Elapsed.TotalMilliseconds/120:F2} ms/frame");
        var center = vertices[triangles[0]].WorldPosition;
        var body = new GarmentMeshConstraints.Capsule(center-Vector3.UnitY,center+Vector3.UnitY,.16f);
        Array.Fill(cloth.Skin,Matrix4x4.Identity);
        var control = new GarmentMeshConstraints(vertices,triangles,mobility);
        Array.Fill(control.Skin,Matrix4x4.Identity);
        for (int i=0;i<20;i++)
        {
            cloth.Advance(1f/60,[body],float.NegativeInfinity);
            control.Advance(1f/60,[],float.NegativeInfinity);
        }
        if (!cloth.Correction.Where((v,i)=>Vector3.Distance(v,control.Correction[i])>.001f).Any())
            throw new Exception("No collision response");
    }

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
        var inward = new[] { "seam", "seam, chest + belly merged", "joint", "axial", "axial seam", "partial 0.25", "partial 0.5" }.Select(r => (Rule: r, Sink: new List<float>())).ToArray();
        var inwardArea = inward.ToDictionary(r => r.Rule, _ => new double[2]);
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

                    // Pieces that stay on the body (torso / chest / waist, as if held): how far their boundary
                    // vertices are pulled toward the body's bone axes by the collapsed foreign bones.
                    foreach (var (rule, sink) in inward)
                        HangingInward(slot, skeleton, positions, vertices, triangles, toSkeleton,
                            rule.Contains("merged") ? plan.Where(r => r != GarmentRegion.Chest).ToList() : plan, chestSplit,
                            rule.Contains("merged") ? "seam" : rule, sink, inwardArea[rule]);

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
        Console.WriteLine("  pieces that stay on (torso / chest / waist), boundary vertices (some weight on a hidden bone): inward pull toward the body's bone axes");
        foreach (var (rule, sink) in inward)
        {
            var d = sink.OrderBy(x => x).ToArray();
            float P(double q) => d.Length == 0 ? 0 : d[Math.Min(d.Length - 1, (int)(q * d.Length))] * 1000f;
            Console.WriteLine($"    {rule,-28} n={d.Length,6}  p50 {P(.5),5:F1}  p95 {P(.95),5:F1}  p99 {P(.99),5:F1} mm  >10mm {100.0 * d.Count(x => x > .01f) / Math.Max(1, d.Length),5:F1}%" +
                              $"  hidden regions still drawn: {100.0 * inwardArea[rule][1] / Math.Max(1e-9, inwardArea[rule][0]):F1}% of their area");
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

    // Pieces that stay on (anchor / chest), as drawn with the hidden bones collapsed by `rule`: inward pull of
    // their boundary vertices (some weight on a hidden bone) toward the nearest body bone axis, and the area
    // the hidden regions' own triangles still cover on that clone, as a share of their worn area.
    private static void HangingInward(int slot, Skeleton skeleton, Vector3[] positions, List<RenderedGeometryVertex> vertices,
        List<int> triangles, int[] toSkeleton, IReadOnlyList<GarmentRegion> plan, string? chestSplit, string rule,
        List<float> sink, double[] area)
    {
        var mask = GarmentBreak.RegionMask(plan);
        var anchor = GarmentBreak.AnchorRegion(slot);
        var raw = GarmentBreak.BuildRegionMap(slot, skeleton.Names, skeleton.Parents, mask, GarmentRegion.Whole, chestSplit).Map;
        var axes = new List<(Vector3 A, Vector3 B)>();
        for (var i = 0; i < skeleton.Names.Length; i++)
        {
            var p = skeleton.Parents[i];
            if (p >= 0 && skeleton.Names[i].StartsWith("j_") && skeleton.Names[p].StartsWith("j_") &&
                Vector3.Distance(positions[i], positions[p]) > 0.01f)
                axes.Add((positions[p], positions[i]));
        }
        static float SegmentDistance(Vector3 v, Vector3 a, Vector3 b)
        {
            var ab = b - a;
            var t = Math.Clamp(Vector3.Dot(v - a, ab) / ab.LengthSquared(), 0f, 1f);
            return Vector3.Distance(v, a + ab * t);
        }
        var partial = rule.StartsWith("partial") ? float.Parse(rule[8..], System.Globalization.CultureInfo.InvariantCulture) : 0f;
        var owner = vertices.Select(v => (int)raw[toSkeleton[v.Influences.MaxBy(i => i.Weight).BoneIndex]]).ToArray();
        foreach (var region in plan.Where(r => r is GarmentRegion.Torso or GarmentRegion.Chest or GarmentRegion.Waist))
        {
            var (map, rootOf, shown) = GarmentBreak.BuildRegionMap(slot, skeleton.Names, skeleton.Parents, mask, region, chestSplit);
            var host = GarmentBreak.HostRegion(slot, region, mask);
            var bones = skeleton.Names.Length;
            var target = new Vector3[bones];
            var axis = new int[bones];
            var rotation = new Quaternion[bones];
            for (var b = 0; b < bones; b++)
            {
                if (map[b] == region) continue;
                target[b] = positions[GarmentBreak.SeamBone(b, map, rootOf, shown, anchor, host)];
                Matrix4x4.Decompose(skeleton.Model[b], out _, out rotation[b], out _);
                var adjacent = skeleton.Parents[b] >= 0 && map[skeleton.Parents[b]] == region;
                axis[b] = rule == "axial" || (rule == "axial seam" && adjacent) ? AlongAxis(skeleton.Names, skeleton.Parents, positions, rotation, b) : -1;
            }
            var drawn = new Vector3[vertices.Count];
            for (var v = 0; v < vertices.Count; v++)
            {
                var influences = vertices[v].Influences;
                var p = vertices[v].WorldPosition;
                var total = influences.Sum(i => i.Weight);
                var q = Vector3.Zero;
                foreach (var influence in influences)
                {
                    var bone = toSkeleton[influence.BoneIndex];
                    Vector3 d;
                    if (map[bone] == region) d = p;
                    else if (rule == "joint") d = positions[bone];
                    else if (partial > 0f) d = positions[bone] + (p - positions[bone]) * partial;
                    else if (axis[bone] >= 0) d = CollapseAlongAxis(p, positions[bone], rotation[bone], axis[bone], target[bone]);
                    else d = target[bone];
                    q += d * (influence.Weight / total);
                }
                drawn[v] = q;
                if (owner[v] != (int)region || !influences.Any(i => map[toSkeleton[i.BoneIndex]] != region)) continue;
                var nearest = axes.MinBy(a => SegmentDistance(p, a.A, a.B));
                sink.Add(SegmentDistance(p, nearest.A, nearest.B) - SegmentDistance(q, nearest.A, nearest.B));
            }
            for (var t = 0; t + 2 < triangles.Count; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (owner[a] == (int)region || owner[b] == (int)region || owner[c] == (int)region) continue;
                area[0] += Vector3.Cross(vertices[b].WorldPosition - vertices[a].WorldPosition, vertices[c].WorldPosition - vertices[a].WorldPosition).Length() / 2;
                area[1] += Vector3.Cross(drawn[b] - drawn[a], drawn[c] - drawn[a]).Length() / 2;
            }
        }
    }

    /// <summary>
    /// The bone-local axis (0 X, 1 Y, 2 Z) that runs along bone <paramref name="bone"/> (toward its first child
    /// at least 1 cm away, else away from its parent), or -1 when no local axis lies within ~25° of it.
    /// <paramref name="positions"/> / <paramref name="rotations"/>: model-space pose of every bone.
    /// </summary>
    private static int AlongAxis(IReadOnlyList<string> names, IReadOnlyList<int> parents,
        IReadOnlyList<System.Numerics.Vector3> positions, IReadOnlyList<System.Numerics.Quaternion> rotations, int bone)
    {
        var direction = System.Numerics.Vector3.Zero;
        for (var i = 0; i < parents.Count && i < positions.Count; i++)
            if (parents[i] == bone && System.Numerics.Vector3.Distance(positions[i], positions[bone]) > 0.01f)
            {
                direction = positions[i] - positions[bone];
                break;
            }
        if (direction == System.Numerics.Vector3.Zero && parents[bone] >= 0 && parents[bone] < positions.Count)
            direction = positions[bone] - positions[parents[bone]];
        if (direction.LengthSquared() < 1e-8f) return -1;
        var local = System.Numerics.Vector3.Normalize(System.Numerics.Vector3.Transform(direction,
            System.Numerics.Quaternion.Inverse(System.Numerics.Quaternion.Normalize(rotations[bone]))));
        var ax = MathF.Abs(local.X);
        var ay = MathF.Abs(local.Y);
        var az = MathF.Abs(local.Z);
        var k = ax >= ay && ax >= az ? 0 : ay >= az ? 1 : 2;
        return MathF.Max(ax, MathF.Max(ay, az)) >= 0.9f ? k : -1;
    }

    /// <summary>
    /// Where a point skinned to a hidden bone is drawn when the bone collapses flat along its own length
    /// (<paramref name="axis"/>, from <see cref="AlongAxis"/>) onto the seam joint <paramref name="target"/> instead of to
    /// a point: the point keeps its offset around the bone's axis. A tube (sleeve, trouser leg, skirt panel) folds
    /// into the ring it has at the seam, so the vertices blended across the seam stay on the surface instead of
    /// being pulled to the joint inside the body.
    /// </summary>
    private static System.Numerics.Vector3 CollapseAlongAxis(System.Numerics.Vector3 point, System.Numerics.Vector3 bonePosition,
        System.Numerics.Quaternion boneRotation, int axis, System.Numerics.Vector3 target)
    {
        var rotation = System.Numerics.Quaternion.Normalize(boneRotation);
        var local = System.Numerics.Vector3.Transform(point - bonePosition, System.Numerics.Quaternion.Inverse(rotation));
        if (axis == 0) local.X = 0f; else if (axis == 1) local.Y = 0f; else local.Z = 0f;
        return target + System.Numerics.Vector3.Transform(local, rotation);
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

    private static (List<RenderedGeometryVertex> Vertices, List<int> Triangles) Decode(ModelGeometryData data, Matrix4x4[]? skin = null)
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
            RenderedGeometryDecoder.Append(data, 0, meshIndex, 0, uint.MaxValue, new bool[data.Shapes.Length], map, skin ?? identity,
                null, Matrix4x4.Identity, vertices, triangles);
        }
        return (vertices, triangles);
    }
}
