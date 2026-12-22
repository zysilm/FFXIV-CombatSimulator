using System.Numerics;
using AdvancedRagdoll;
using Lumina;
using Lumina.Data.Parsing;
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
        // What weighs as cloth: exactly these (a piece's mass follows its kind, not whether it has skin to hide).
        Expect(Enum.GetValues<GearKind>().Where(GearCoverage.IsClothing)
            .SequenceEqual([GearKind.Top, GearKind.Hands, GearKind.Lower, GearKind.Feet]), "clothing kinds");
    }

    /// <summary>Which models are an empty slot, and which materials are the body's skin (game paths, a mod's files on disk).</summary>
    internal static void SkinMaterials()
    {
        Expect(Enumerable.Range(0, 65536).Where(id => GearCoverage.IsEmptySlotModel((ushort)id)).SequenceEqual([0, 9903]), "empty slot models");
        foreach (var skin in new[]
        {
            "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl",
            "|3_0_x|D:/Mods/Equipment/Skin/chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_x.mtrl",
            @"D:\Mods\equipment\chara\human\c1401\obj\body\b0101\material\v0001\mt_c1401b0101_a.mtrl",
        })
            Expect(GearCoverage.IsSkinMaterial(skin), $"not recognised as skin: {skin}");
        foreach (var item in new[]
        {
            "", "chara/equipment/e0103/material/v0001/mt_c0201e0103_top_a.mtrl",
            "chara/accessory/a0001/material/v0001/mt_c0101a0001_nek_a.mtrl",
            "D:/Mods/Body/Outfit/chara/equipment/e0103/material/v0001/mt_c0201e0103_top_a.mtrl",
            "D:/Mods/body/chara/accessory/a0001/material/v0001/mt_c0101a0001_nek_a.mtrl",
        })
            Expect(!GearCoverage.IsSkinMaterial(item), $"taken for skin: {item}");
    }

    // A model with one mesh per entry: a material, the bone it is skinned to and the size of its one triangle (m).
    // A weight of 0 makes the vertices unreadable for the decoder, as an unknown vertex format would.
    static ModelGeometryData Model(params (ushort Material, string Bone, float Size, uint Attribute, byte Weight)[] meshes)
    {
        const int stride = 20;
        var bytes = new byte[meshes.Length * (3 * stride + 6)];
        var indexStart = meshes.Length * 3 * stride;
        var strings = new List<byte>();
        var offsets = new List<uint>();
        for (int m = 0; m < meshes.Length; m++)
        {
            offsets.Add((uint)strings.Count);
            strings.AddRange(System.Text.Encoding.UTF8.GetBytes(meshes[m].Bone + "\0"));
            for (int v = 0; v < 3; v++)
            {
                int at = (m * 3 + v) * stride;
                BitConverter.TryWriteBytes(bytes.AsSpan(at), v == 1 ? meshes[m].Size : 0f);
                BitConverter.TryWriteBytes(bytes.AsSpan(at + 4), v == 2 ? meshes[m].Size : 0f);
                bytes[at + 12] = meshes[m].Weight;
                bytes[at + 16] = (byte)m;
                BitConverter.TryWriteBytes(bytes.AsSpan(indexStart + (m * 3 + v) * 2), (ushort)v);
            }
        }
        var elements = new MdlStructs.VertexElement[]
        {
            new() { Offset = 0, Type = 2, Usage = 0 }, new() { Offset = 12, Type = 8, Usage = 1 }, new() { Offset = 16, Type = 5, Usage = 2 },
        };
        return new ModelGeometryData
        {
            Data = bytes,
            FileHeader = new() { VertexOffset = [0, 0, 0], IndexOffset = [(uint)indexStart, 0, 0] },
            Lods = [new() { MeshIndex = 0, MeshCount = (ushort)meshes.Length }],
            Strings = strings.ToArray(), BoneNameOffsets = offsets.ToArray(),
            BoneTables = [new() { BoneIndex = Enumerable.Range(0, meshes.Length).Select(i => (ushort)i).ToArray(), BoneCount = (byte)meshes.Length }],
            VertexDeclarations = meshes.Select(_ => new MdlStructs.VertexDeclarationStruct { VertexElements = elements }).ToArray(),
            Meshes = meshes.Select((mesh, m) => new MdlStructs.MeshStruct
            {
                VertexCount = 3, IndexCount = 3, MaterialIndex = mesh.Material, SubMeshIndex = (ushort)m, SubMeshCount = 1,
                StartIndex = (uint)m * 3, VertexBufferOffset = [(uint)(m * 3 * stride), 0, 0], VertexBufferStride = [stride, 0, 0],
            }).ToArray(),
            Submeshes = meshes.Select((mesh, m) => new MdlStructs.SubmeshStruct
                { IndexOffset = (uint)m * 3, IndexCount = 3, AttributeIndexMask = mesh.Attribute }).ToArray(),
        };
    }

    /// <summary>A model that was read and shows only skin has nothing to detach; any other surface is a piece.</summary>
    internal static void SkinOnlyModels()
    {
        ISet<int> skin = new HashSet<int> { 0 };
        GearCoverage.Result Of(ModelGeometryData data, uint attributes = 1) => GearCoverage.ClassifyModel(data, attributes, skin, out _);
        var body = ((ushort)0, "j_sebo_b", .4f, 0u, (byte)255);
        Expect(Of(Model(body, (0, "j_kosi", .4f, 0, 255))).NothingToDetach, "the bare body has something to detach");
        // Unreadable: the old fallback (a small rigid piece at the waist), never "nothing".
        var unreadable = GearCoverage.Classify(new Dictionary<string, float>());
        Expect(!unreadable.NothingToDetach && unreadable is { Kind: GearKind.Necklace, Anchor: "j_kosi" }, "unreadable model");
        Expect(!Of(new ModelGeometryData()).NothingToDetach, "a model without geometry counted as read");
        Expect(!Of(Model(body, (1, "j_kosi", .4f, 0, 0))).NothingToDetach, "an unreadable mesh counted as skin");
        // Skin and a small decoration (a few cm²): the decoration alone decides.
        var decorated = Of(Model(body, (1, "j_kubi", .03f, 0, 255)));
        Expect(decorated is { NothingToDetach: false, Kind: GearKind.Necklace, Anchor: "j_kubi" } &&
               MathF.Abs(decorated.Area - .00045f) < 1e-6f, $"skin with a decoration: {decorated}");
        // A hidden part (its attribute off) and a leftover without area are nothing to see; switched on, a piece.
        var hidden = Model(body, (1, "j_kubi", .03f, 2, 255));
        Expect(Of(hidden).NothingToDetach && !Of(hidden, 3).NothingToDetach, "attribute of a hidden part ignored");
        Expect(Of(Model(body, (1, "j_kubi", 0, 0, 255))).NothingToDetach, "a triangle without area counted as a piece");
        // Cloth only in the extra meshes (glass): the weights leave them out, but it is not a bare body.
        var glass = Model(body, (1, "j_kubi", .03f, 0, 255));
        glass.Lods[0].MeshCount = 1; glass.ExtraLodEnabled = true;
        glass.ExtraLods = [new() { GlassMeshIndex = 1, GlassMeshCount = 1 }];
        Expect(!Of(glass).NothingToDetach, "a glass part counted as nothing");
        // Cloth over skin: the same result as for the cloth alone.
        var cloth = Of(Model(body, (1, "j_sebo_c", .3f, 0, 255), (1, "j_ude_a_l", .3f, 0, 255)));
        Expect(cloth == Of(Model((1, "j_sebo_c", .3f, 0, 255), (1, "j_ude_a_l", .3f, 0, 255))) && cloth.Kind == GearKind.Top, $"cloth over skin: {cloth}");
    }

    // The path the game resolves a model's material name to, and what is left over (neither item nor body).
    static string MaterialPath(string name, string model)
    {
        var m = System.Text.RegularExpressions.Regex.Match(name, @"mt_(c\d{4})([a-z])(\d{4})");
        if (!m.Success) return model[..model.LastIndexOf("/model/")] + "/material/v0001" + name;
        var (race, type, id) = (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value);
        return type switch
        {
            "e" => $"chara/equipment/e{id}/material/v0001{name}",
            "a" => $"chara/accessory/a{id}/material/v0001{name}",
            _ => $"chara/human/{race}/obj/{type switch { "b" => "body", "f" => "face", "h" => "hair", "t" => "tail", "z" => "zear", _ => type }}/{type}{id}/material/v0001{name}",
        };
    }

    static string[] MaterialNames(ModelGeometryData data) => System.Text.Encoding.UTF8.GetString(data.Strings)
        .Split('\0').Where(s => s.EndsWith(".mtrl", StringComparison.Ordinal)).ToArray();

    static readonly string[] Races = Enumerable.Range(1, 18).Select(i => $"c{i:D2}01").Append("c0104").Append("c0204").Append("c9104").Append("c9204").ToArray();

    /// <summary>
    /// Every vanilla equipment and accessory model of every race with its skin materials left out, as in game:
    /// which have nothing to detach, which other materials than the item's own and the body's occur, and whether
    /// leaving the skin out changes the kind. All attributes on (an item's variant can only hide parts).
    /// </summary>
    internal static void SkinScan(IEnumerable<string> races)
    {
        using var game = new GameData(Environment.GetEnvironmentVariable("FFXIV_SQPACK") ?? @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        var only = races.ToArray();
        var others = new SortedDictionary<string, int>();
        int total = 0, unparsed = 0, fallback = 0, mismatch = 0;
        foreach (var race in only.Length > 0 ? only : Races)
        {
            int models = 0, withSkin = 0;
            var nothing = new List<string>();
            foreach (var suffix in new[] { "met", "top", "glv", "dwn", "sho", "ear", "nek", "wrs", "rir", "ril" })
            for (int id = 0; id < 10000; id++)
            {
                var path = suffix is "ear" or "nek" or "wrs" or "rir" or "ril"
                    ? $"chara/accessory/a{id:D4}/model/{race}a{id:D4}_{suffix}.mdl" : $"chara/equipment/e{id:D4}/model/{race}e{id:D4}_{suffix}.mdl";
                if (!game.FileExists(path) || game.GetFile(path)?.Data is not { } raw) continue;
                models++;
                ModelGeometryData data;
                try { data = ReadProbe(raw); }
                catch (Exception ex) { unparsed++; Console.WriteLine($"  unparsed {path}: {ex.GetBaseException().Message}"); continue; }
                var names = MaterialNames(data);
                if (data.Meshes.Any(m => m.MaterialIndex >= names.Length)) { mismatch++; Console.WriteLine($"  material names {path}"); }
                var skin = new HashSet<int>();
                for (int i = 0; i < names.Length; i++)
                {
                    var material = MaterialPath(names[i], path);
                    if (GearCoverage.IsSkinMaterial(material)) skin.Add(i);
                    else if (!material.StartsWith("chara/equipment/") && !material.StartsWith("chara/accessory/"))
                        others[$"{names[i]} ({path})"] = 1;
                }
                if (skin.Count > 0) withSkin++;
                var result = GearCoverage.ClassifyModel(data, uint.MaxValue, skin, out _);
                if (id == 0) Console.WriteLine($"  {Path.GetFileName(path)} [{string.Join(" ", names)}] -> {result}");
                if (result.NothingToDetach) nothing.Add($"e/a{id:D4}_{suffix}({(data.Meshes.Length == 0 ? "no mesh" : skin.Count > 0 ? "skin" : "empty")})");
                else if (result.Area <= 0) { fallback++; Console.WriteLine($"  no readable surface {path}"); }
            }
            total += models;
            Console.WriteLine($"{race}: {models} models, {withSkin} with skin; nothing to detach {nothing.Count}: {string.Join(" ", nothing)}");
        }
        Console.WriteLine($"total {total}, unparsed {unparsed}, without readable surface {fallback}, material name mismatch {mismatch}; other materials: {others.Count}");
        foreach (var other in others.Keys.Take(40)) Console.WriteLine($"  {other}");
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
