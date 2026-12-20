using System.Numerics;
using AdvancedRagdoll;
using Lumina;
using CombatSimulator.Animation;

// Dropped gear chooses its physics path from the bones its mesh is skinned to (GearCoverage), not from the slot.
internal static partial class Seams
{
    static void Expect(bool value, string reason) { if (!value) throw new Exception(reason); }

    static Dictionary<string, float> W(params (string Bone, float Weight)[] bones)
        => bones.ToDictionary(b => b.Bone, b => b.Weight);

    /// <summary>Synthetic skin weights of typical pieces, worn in a slot that does not match what they cover.</summary>
    internal static void CoverageRules()
    {
        // A modded "necklace" that is not one: an armour top with a skirt, skinned to torso, arm, skirt and leg bones.
        var armourNecklace = GearCoverage.Classify(W(("j_kosi", 120), ("j_sebo_a", 90), ("j_sebo_b", 110), ("j_sebo_c", 80),
            ("j_mune_l", 40), ("j_mune_r", 40), ("j_sako_l", 15), ("j_sako_r", 15), ("j_ude_a_l", 30), ("j_ude_a_r", 30),
            ("j_sk_f_a_l", 60), ("j_sk_f_a_r", 60), ("j_sk_b_a_l", 60), ("j_sk_b_a_r", 60), ("j_asi_a_l", 40), ("j_asi_a_r", 40), ("j_kubi", 10)));
        Expect(armourNecklace.Kind == GearKind.Top && armourNecklace.Anchor == "j_kosi", $"torso-skinned accessory: {armourNecklace}");
        // Only a skirt and leggings in an accessory slot: the lower-garment path.
        var skirt = GearCoverage.Classify(W(("j_kosi", 100), ("j_sebo_a", 15), ("j_sk_f_a_l", 80), ("j_sk_f_a_r", 80),
            ("j_sk_b_a_l", 80), ("j_sk_b_a_r", 80), ("j_asi_a_l", 50), ("j_asi_a_r", 50)));
        Expect(skirt.Kind == GearKind.Lower && skirt.Anchor == "j_asi_b_l", $"skirt-skinned accessory: {skirt}");
        // A real necklace lies on the neck and the upper chest: a rigid trinket on j_kubi.
        var necklace = GearCoverage.Classify(W(("j_kubi", 60), ("j_sebo_c", 40), ("j_sako_l", 5), ("j_sako_r", 5)));
        Expect(necklace.Kind == GearKind.Necklace && necklace.Anchor == "j_kubi", $"real necklace: {necklace}");
        var pendant = GearCoverage.Classify(W(("j_kubi", 30), ("j_sebo_c", 60), ("j_mune_l", 5), ("j_mune_r", 5)));
        Expect(pendant.Kind == GearKind.Necklace, $"pendant on the chest: {pendant}");
        var earrings = GearCoverage.Classify(W(("j_mimi_l", 50), ("j_mimi_r", 50), ("j_kao", 10)));
        Expect(earrings.Kind == GearKind.Earrings && earrings.Anchor == "j_kao", $"earrings: {earrings}");
        var hat = GearCoverage.Classify(W(("j_kao", 100), ("j_kami_a", 10)));
        Expect(hat.Kind == GearKind.Hat && hat.Anchor == "j_kao", $"hat: {hat}");
        var ring = GearCoverage.Classify(W(("j_kusu_a_r", 80), ("j_kusu_b_r", 20)));
        Expect(ring.Kind == GearKind.Ring && ring.Anchor == "j_te_r", $"right ring: {ring}");
        var leftRing = GearCoverage.Classify(W(("j_kusu_a_l", 100)));
        Expect(leftRing.Kind == GearKind.Ring && leftRing.Anchor == "j_te_l", $"left ring: {leftRing}");
        var bracelets = GearCoverage.Classify(W(("j_te_l", 40), ("j_ude_b_l", 60), ("j_te_r", 40), ("j_ude_b_r", 60)));
        Expect(bracelets.Kind == GearKind.Bracelets && bracelets.Anchor == "j_te_l", $"bracelets: {bracelets}");
        // Gloves and boots: a pair (one cloth piece per side), whatever slot they are worn in.
        var gloves = GearCoverage.Classify(W(("j_te_l", 60), ("j_te_r", 60), ("j_hito_a_l", 10), ("j_hito_a_r", 10),
            ("j_naka_a_l", 10), ("j_naka_a_r", 10), ("j_oya_a_l", 10), ("j_oya_a_r", 10), ("j_ude_b_l", 40), ("j_ude_b_r", 40)));
        Expect(gloves.Kind == GearKind.Hands && GearCoverage.PairedSides(gloves.Kind).Length == 2 &&
               GearCoverage.IsClothing(gloves.Kind), $"gloves: {gloves}");
        var boots = GearCoverage.Classify(W(("j_asi_d_l", 60), ("j_asi_d_r", 60), ("j_asi_e_l", 20), ("j_asi_e_r", 20),
            ("j_asi_c_l", 70), ("j_asi_c_r", 70), ("j_asi_b_l", 20), ("j_asi_b_r", 20)));
        Expect(boots.Kind == GearKind.Feet && GearCoverage.PairedSides(boots.Kind).Length == 2 &&
               GearCoverage.IsClothing(boots.Kind), $"boots: {boots}");
        // Tights with feet reach the hips: the lower garment, not a pair of boots.
        var tights = GearCoverage.Classify(W(("j_kosi", 80), ("j_asi_a_l", 60), ("j_asi_a_r", 60), ("j_asi_c_l", 50),
            ("j_asi_c_r", 50), ("j_asi_d_l", 30), ("j_asi_d_r", 30)));
        Expect(tights.Kind == GearKind.Lower, $"tights with feet: {tights}");
        // Gauntlets up to the elbow are gloves, not a top (no torso).
        var gauntlets = GearCoverage.Classify(W(("j_te_l", 50), ("j_te_r", 50), ("j_ude_b_l", 70), ("j_ude_b_r", 70),
            ("j_naka_a_l", 10), ("j_naka_a_r", 10), ("j_oya_a_l", 6), ("j_oya_a_r", 6), ("j_hito_a_l", 6), ("j_hito_a_r", 6)));
        Expect(gauntlets.Kind == GearKind.Hands, $"gauntlets: {gauntlets}");
        Expect(GearCoverage.Classify(new Dictionary<string, float>()).Kind == GearKind.Necklace, "an empty mesh is not a garment");
        foreach (var kind in Enum.GetValues<GearKind>())
            Expect(GearCoverage.IsClothing(kind) != GearCoverage.IsTrinket(kind) || kind == GearKind.Hat, $"{kind} is both or neither");
        Expect(GearCoverage.GarmentCode(GearKind.Top) == 1 && GearCoverage.GarmentCode(GearKind.Lower) == 3, "library garment codes");
    }

    /// <summary>Classify model files (e.g. a mod's) and print the shares and the heaviest bones.</summary>
    internal static void CoverageFiles(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            var weights = GearCoverage.BoneWeights(ReadProbe(File.ReadAllBytes(file)));
            Console.WriteLine($"{file}\n  {GearCoverage.Classify(weights)}\n  {GearCoverage.TopBones(weights, 10)}");
        }
    }

    /// <summary>
    /// Every vanilla equipment and accessory model of a race in the game data: what the classifier makes of it
    /// against the kind its slot had before (the old slot path). Prints the table and every disagreement.
    /// </summary>
    internal static void CoverageScan(string race)
    {
        using var game = new GameData(Environment.GetEnvironmentVariable("FFXIV_SQPACK") ?? @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        var slots = new (string Suffix, bool Accessory, GearKind Old)[]
        {
            ("met", false, GearKind.Hat), ("top", false, GearKind.Top), ("glv", false, GearKind.Hands),
            ("dwn", false, GearKind.Lower), ("sho", false, GearKind.Feet), ("ear", true, GearKind.Earrings),
            ("nek", true, GearKind.Necklace), ("wrs", true, GearKind.Bracelets), ("rir", true, GearKind.Ring), ("ril", true, GearKind.Ring),
        };
        using var csv = Environment.GetEnvironmentVariable("COVERAGE_CSV") is { } csvPath ? new StreamWriter(csvPath) : null;
        var kinds = Enum.GetValues<GearKind>();
        Console.WriteLine($"race {race}: rows = slot (old path), columns = new kind");
        Console.WriteLine("slot  models  " + string.Join(" ", kinds.Select(k => k.ToString()[..Math.Min(6, k.ToString().Length)].PadLeft(6))) + "  same");
        foreach (var (suffix, accessory, old) in slots)
        {
            var counts = new int[kinds.Length];
            var odd = new List<string>();
            int total = 0;
            for (int id = 1; id < 10000; id++)
            {
                var path = accessory
                    ? $"chara/accessory/a{id:D4}/model/{race}a{id:D4}_{suffix}.mdl"
                    : $"chara/equipment/e{id:D4}/model/{race}e{id:D4}_{suffix}.mdl";
                if (!game.FileExists(path)) continue;
                var raw = game.GetFile(path)?.Data;
                if (raw == null) continue;
                Dictionary<string, float> weights;
                try { weights = GearCoverage.BoneWeights(ReadProbe(raw)); }
                catch (Exception ex) { if (Environment.GetEnvironmentVariable("COVERAGE_DEBUG") == "1") Console.WriteLine($"  {path}: {ex.GetBaseException().Message}"); continue; }
                if (weights.Count == 0) continue;
                var result = GearCoverage.Classify(weights);
                counts[(int)result.Kind]++;
                total++;
                csv?.WriteLine($"{suffix},{id},{result.Kind},{result.Torso:F3},{result.Wrap:F3},{result.Lower:F3},{result.Hands:F3},{result.Feet:F3},{result.Head:F3},{result.Ear:F3},{result.Hips:F3},{result.Arm:F3},{result.Fingers},{result.Area:F4},{result.Chest:F4}");
                if (result.Kind != old) odd.Add($"    {Path.GetFileName(path)} -> {result}  [{GearCoverage.TopBones(weights)}]");
            }
            Console.WriteLine($"{suffix,-4} {total,7}  " + string.Join(" ", counts.Select(n => n.ToString().PadLeft(6))) +
                              $"  {(total == 0 ? 0 : 100.0 * counts[(int)old] / total),5:F1}%");
            foreach (var line in odd.Take(int.Parse(Environment.GetEnvironmentVariable("COVERAGE_SHOW") ?? "12"))) Console.WriteLine(line);
            if (odd.Count > 12) Console.WriteLine($"    ... {odd.Count} in all");
        }
    }
}
internal static partial class Seams
{
    /// <summary>
    /// Offline A/B of a dropped piece at rest on the ground, 3 s of the production cloth (GarmentMeshConstraints)
    /// with the mobility the plugin gives it, against the old path (rigid: no deformation). Gloves and boots keep
    /// the left side (the right is the hidden opposite side); they are measured as worn and lying on their side.
    /// Reports how far the piece settles (height of its bounds, mean drop) and the worst edge stretch.
    /// </summary>
    internal static void ClothPieces(string[] files)
    {
        foreach (var file in files)
        {
            var data = ReadProbe(File.ReadAllBytes(file));
            var names = data.BoneNameOffsets.Select(o => RenderedGeometryDecoder.StringAt(data.Strings, o)).ToArray();
            var coverage = GearCoverage.Classify(GearCoverage.BoneWeights(data));
            var (vertices, triangles) = Decode(data);
            bool paired = GearCoverage.PairedSides(coverage.Kind).Length > 0;
            if (paired)
            {
                // KeepVisibleSide: drop triangles touching the hidden (right) side.
                var kept = new List<int>();
                for (int t = 0; t + 2 < triangles.Count; t += 3)
                    if (!Enumerable.Range(0, 3).Any(k => vertices[triangles[t + k]].Influences.Any(w => w.Weight > 0 && names[w.BoneIndex].EndsWith("_r"))))
                        kept.AddRange(triangles.Skip(t).Take(3));
                triangles = kept;
            }
            // Mobility as the plugin binds it: held waist .06 (a hanging top/lower garment, default holds), other
            // skeleton bones .45, extra/skirt bones 1; a glove's/boot's bones outside its two rig bodies limp.
            string[] rigBones = coverage.Kind == GearKind.Hands ? ["j_ude_b_l", "j_te_l"] : ["j_asi_b_l", "j_asi_d_l"];
            var mobility = names.Select(n =>
                n.StartsWith("j_ex_") || n.StartsWith("j_sk_") ? 1f :
                paired ? (rigBones.Contains(n) ? .45f : DismembermentControllerPairedMobility) :
                GearCoverage.IsClothing(coverage.Kind) && n == "j_kosi" ? .06f : .45f).ToArray();
            Console.WriteLine($"{Path.GetFileName(file)}: {coverage.Kind} triangles={triangles.Count / 3}");
            if (GearCoverage.IsTrinket(coverage.Kind)) { Console.WriteLine("  rigid trinket in both: no cloth"); continue; }
            foreach (var (label, rotation) in new[] { ("as worn", Quaternion.Identity), ("on its side", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)) })
            {
                if (!paired && label != "as worn") continue;
                var posed = vertices.Select(v => new RenderedGeometryVertex(Vector3.Transform(v.WorldPosition, rotation), v.Influences, v.SourceSlot)).ToList();
                var used = triangles.Distinct().ToArray();
                float ground = used.Min(i => posed[i].WorldPosition.Y);
                var cloth = new GarmentMeshConstraints(posed, triangles, mobility);
                Array.Fill(cloth.Skin, Matrix4x4.Identity);
                for (int frame = 0; frame < 180; frame++) cloth.Advance(1f / 60, [], ground);
                Vector3 Moved(int i) => posed[i].WorldPosition + posed[i].Influences.Aggregate(Vector3.Zero, (s, w) => s + cloth.Correction[w.BoneIndex] * w.Weight);
                float top0 = used.Max(i => posed[i].WorldPosition.Y), top1 = used.Max(i => Moved(i).Y);
                float drop = used.Average(i => posed[i].WorldPosition.Y - Moved(i).Y);
                float below = used.Min(i => Moved(i).Y) - ground;
                float stretch = 0;
                for (int t = 0; t + 2 < triangles.Count; t += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        int a = triangles[t + k], b = triangles[t + (k + 1) % 3];
                        float rest = Vector3.Distance(posed[a].WorldPosition, posed[b].WorldPosition);
                        if (rest > 1e-4f) stretch = Math.Max(stretch, Math.Abs(Vector3.Distance(Moved(a), Moved(b)) / rest - 1));
                    }
                Console.WriteLine($"  {label,-12} rigid: height={(top0 - ground) * 100:F1} cm drop=0.0 cm | cloth: height={(top1 - ground) * 100:F1} cm " +
                                  $"meanDrop={drop * 100:F2} cm lowest={below * 100:+0.0;-0.0} cm maxEdgeStretch={stretch * 100:F0}%");
            }
        }
    }

    // Mirrors DismembermentController.PairedClothLimpMobility (the plugin class is not linked into this test).
    private static readonly float DismembermentControllerPairedMobility = float.Parse(Environment.GetEnvironmentVariable("PAIRED_MOBILITY") ?? ".75", System.Globalization.CultureInfo.InvariantCulture);
}
internal static partial class Seams
{
    /// <summary>Copy vanilla models out of the game data (for the cloth A/B).</summary>
    internal static void Extract(string directory, IEnumerable<string> paths)
    {
        using var game = new GameData(Environment.GetEnvironmentVariable("FFXIV_SQPACK") ?? @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        Directory.CreateDirectory(directory);
        foreach (var path in paths)
            if (game.GetFile(path)?.Data is { } bytes) File.WriteAllBytes(Path.Combine(directory, Path.GetFileName(path)), bytes);
            else Console.WriteLine($"missing {path}");
    }
}
