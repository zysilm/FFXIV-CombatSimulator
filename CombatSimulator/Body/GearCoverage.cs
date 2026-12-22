// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using AdvancedRagdoll;

namespace CombatSimulator.Animation;

/// <summary>What a dropped equipment piece physically is, decided from the body it covers.</summary>
internal enum GearKind
{
    /// <summary>A hat: one rigid body on the head.</summary>
    Hat,
    /// <summary>Covers the torso (and maybe arms, a skirt): the body-garment cloth rig that hangs and slides.</summary>
    Top,
    /// <summary>Gloves: one cloth piece per hand.</summary>
    Hands,
    /// <summary>Covers the hips and legs: the lower-garment cloth rig that hangs and slides.</summary>
    Lower,
    /// <summary>Shoes and boots: one cloth piece per foot.</summary>
    Feet,
    // Small rigid pieces (trinkets). The kind picks the authored proxy shape of that kind of trinket.
    /// <summary>On the head, at the ears.</summary>
    Earrings,
    /// <summary>On the neck or the chest (a real necklace), or another small piece on the torso.</summary>
    Necklace,
    /// <summary>On the wrists (or the ankles).</summary>
    Bracelets,
    /// <summary>On a finger.</summary>
    Ring,
}

/// <summary>
/// Classifies a dropped piece by the body it covers: the surface of its visible mesh, shared out to the bones
/// each vertex is skinned to, summed per body region. Not by the equipment slot it is worn in: a mod can put a
/// whole outfit in the necklace slot; it covers the torso and a skirt, so it takes the body-garment path.
/// </summary>
internal static class GearCoverage
{
    internal enum Region { Other, Head, Ear, Neck, Chest, Breast, Abdomen, Arm, Hand, Finger, Hips, Leg, Foot, Toe }

    internal readonly record struct Result(GearKind Kind, string Anchor, float Torso, float Wrap, float Lower,
        float Hands, float Feet, float Head, float Area, int Fingers = 0, float Hips = 0, float Ear = 0, float Arm = 0, float Chest = 0)
    {
        /// <summary>The model was read and shows nothing besides skin (the bare body): there is no piece to drop.</summary>
        public bool NothingToDetach { get; init; }

        public override string ToString() => NothingToDetach ? "skin only, nothing to detach" :
            $"{Kind} anchor={Anchor} torso={Torso:F2} wrap={Wrap:F2} lower={Lower:F2} hands={Hands:F2} feet={Feet:F2} " +
            $"head={Head:F2} ear={Ear:F2} hips={Hips:F2} arm={Arm:F2} fingers={Fingers} area={Area * 1e4f:F0}cm2";
    }

    // Shares of the covered surface. Checked against every vanilla model of two races (GearDropLifecycle
    // coverage-scan): no legs model reaches the chest; no necklace covers more than 13% beyond the neck and chest.
    internal const float TopChestShare = 0.015f;     // it reaches the upper chest, the collar or the breasts
    internal const float TopBodyShare = 0.30f;       // and covers the belly, the arms or a skirt as well: it is worn, not hung
    internal const float LowerShare = 0.35f;         // hips + legs
    internal const float HandsShare = 0.10f;         // hand + fingers
    internal const float HandsArmShare = 0.60f;      // hand + fingers + arm: nothing else
    internal const float FingerPresence = 0.003f;    // a finger counts once it carries this share
    internal const float FeetShare = 0.10f;          // foot + toes
    internal const float FeetHipsLimit = 0.05f;      // reaching the hips (tights with feet) is a lower garment
    internal const float PairSideShare = 0.25f;      // each side carries a quarter of a pair
    internal const float HatShare = 0.50f;
    internal const float HatEarLimit = 0.25f;        // of the head share: more on the ears is earrings

    /// <summary>The body region a bone belongs to, and its side (-1 left, 1 right, 0 centre).</summary>
    internal static Region RegionOf(string bone, out int side)
    {
        side = bone.EndsWith("_l", StringComparison.Ordinal) ? -1 : bone.EndsWith("_r", StringComparison.Ordinal) ? 1 : 0;
        static bool P(string b, string prefix) => b.StartsWith(prefix, StringComparison.Ordinal);
        if (P(bone, "j_mimi") || P(bone, "j_zera") || P(bone, "n_ear")) return Region.Ear;
        if (bone == "j_kao" || P(bone, "j_ago") || P(bone, "j_f_") || P(bone, "j_kami") || P(bone, "j_ex_h") ||
            P(bone, "j_ex_met") || P(bone, "n_kao")) return Region.Head;
        if (P(bone, "j_kubi")) return Region.Neck;
        if (P(bone, "j_mune") || P(bone, "iv_c_mune")) return Region.Breast;
        if (P(bone, "j_sebo_c") || P(bone, "j_sako")) return Region.Chest;
        if (P(bone, "j_sebo_a") || P(bone, "j_sebo_b") || P(bone, "n_hara") || P(bone, "iv_hara")) return Region.Abdomen;
        if (P(bone, "j_ude") || P(bone, "n_hkata") || P(bone, "n_kataarmor") || P(bone, "n_hhiji") ||
            P(bone, "n_hijisoubi") || P(bone, "j_kata") || P(bone, "n_hude")) return Region.Arm;
        if (P(bone, "j_oya_") || P(bone, "j_hito_") || P(bone, "j_naka_") || P(bone, "j_kusu_") ||
            P(bone, "j_ko_a_") || P(bone, "j_ko_b_") || P(bone, "j_ko_c_")) return Region.Finger;
        if (P(bone, "j_te_") || P(bone, "n_hte")) return Region.Hand;
        if (bone == "j_kosi" || P(bone, "j_sk_") || P(bone, "j_shiri") || P(bone, "iv_shiri") || P(bone, "iv_kosi"))
            return Region.Hips;
        if (P(bone, "j_asi_e")) return Region.Toe;
        if (P(bone, "j_asi_d") || P(bone, "n_hasi")) return Region.Foot;
        if (P(bone, "j_asi_") || P(bone, "n_hizasoubi") || P(bone, "n_hhiza") || P(bone, "iv_asi")) return Region.Leg;
        return Region.Other;
    }

    // Which finger a finger bone belongs to (thumb, index, middle, ring, little), or -1.
    private static int Finger(string bone)
    {
        string[] fingers = { "j_oya_", "j_hito_", "j_naka_", "j_kusu_", "j_ko_" };
        for (int i = 0; i < fingers.Length; i++)
            if (bone.StartsWith(fingers[i], StringComparison.Ordinal)) return i;
        return -1;
    }

    /// <summary>Classify from the covered surface (m²) per bone name.</summary>
    internal static Result Classify(IReadOnlyDictionary<string, float> weights)
    {
        var share = new float[Enum.GetValues<Region>().Length];
        var fingers = new float[5];
        float left = 0, right = 0, total = 0;
        float handL = 0, handR = 0, footL = 0, footR = 0;
        foreach (var (bone, weight) in weights)
        {
            if (!(weight > 0) || !float.IsFinite(weight)) continue;
            var region = RegionOf(bone, out var side);
            share[(int)region] += weight;
            total += weight;
            if (side < 0) left += weight; else if (side > 0) right += weight;
            if (region is Region.Hand or Region.Finger) { if (side < 0) handL += weight; else if (side > 0) handR += weight; }
            if (region is Region.Foot or Region.Toe) { if (side < 0) footL += weight; else if (side > 0) footR += weight; }
            if (region == Region.Finger) fingers[Finger(bone)] += weight;
        }
        if (total <= 0) return new(GearKind.Necklace, "j_kosi", 0, 0, 0, 0, 0, 0, 0);
        float S(Region r) => share[(int)r] / total;
        float torso = S(Region.Chest) + S(Region.Breast) + S(Region.Abdomen);
        float wrap = S(Region.Abdomen) + S(Region.Breast) + S(Region.Arm);
        float lower = S(Region.Hips) + S(Region.Leg);
        float hands = S(Region.Hand) + S(Region.Finger);
        float feet = S(Region.Foot) + S(Region.Toe);
        float head = S(Region.Head) + S(Region.Ear);
        int fingerCount = fingers.Count(f => f / total >= FingerPresence);
        bool Pair(float l, float r) => l + r > 0 && Math.Min(l, r) >= PairSideShare * (l + r);
        float chest = S(Region.Chest) + S(Region.Breast);
        float arm = S(Region.Arm);
        var result = new Result(default, "", torso, wrap, lower, hands, feet, head, total, fingerCount, S(Region.Hips),
            S(Region.Ear), arm, chest);

        // A piece on the chest that also covers the belly, the arms or a skirt is a body garment, whatever else it
        // covers (a dress, a coat, a top with a skirt). Legs models never reach the chest; a necklace stays on it.
        if (chest >= TopChestShare && wrap + lower + hands >= TopBodyShare) return result with { Kind = GearKind.Top, Anchor = "j_kosi" };
        // Gloves, long gloves and a lone gauntlet: hands and arms only, and they reach the fingers (bracelets
        // do not); a ring reaches one finger and no arm.
        if (hands >= HandsShare && hands + arm >= HandsArmShare && (fingerCount >= 2 || (fingerCount >= 1 && arm >= HandsShare)))
            return result with { Kind = GearKind.Hands, Anchor = "j_te_l" };
        // Shoes and boots up to the thigh; anything reaching the hips is a lower garment.
        if (feet >= FeetShare && S(Region.Hips) < FeetHipsLimit && Pair(footL, footR))
            return result with { Kind = GearKind.Feet, Anchor = "j_asi_d_l" };
        if (lower >= LowerShare) return result with { Kind = GearKind.Lower, Anchor = "j_asi_b_l" };
        if (head >= HatShare && S(Region.Ear) < HatEarLimit * head)
            return result with { Kind = GearKind.Hat, Anchor = "j_kao" };

        // A small rigid piece: its kind and the bone it drops from, from the region carrying most of it.
        var best = Region.Other;
        float bestWeight = 0;
        for (int i = 1; i < share.Length; i++)
            if (share[i] > bestWeight) { bestWeight = share[i]; best = (Region)i; }
        // On both sides (bracelets on both wrists) it drops from the left; a one-sided piece from its side.
        bool both = Pair(left, right);
        string s = right > left && !both ? "r" : "l";
        var (kind, anchor) = best switch
        {
            Region.Head or Region.Ear => (GearKind.Earrings, "j_kao"),
            Region.Neck or Region.Chest or Region.Breast => (GearKind.Necklace, "j_kubi"),
            Region.Finger => (GearKind.Ring, "j_te_" + s),
            Region.Arm or Region.Hand => (GearKind.Bracelets, "j_te_" + s),
            Region.Leg => (GearKind.Bracelets, "j_asi_b_" + s),
            Region.Foot or Region.Toe => (GearKind.Bracelets, "j_asi_d_" + s),
            _ => (GearKind.Necklace, "j_kosi"),
        };
        return result with { Kind = kind, Anchor = anchor };
    }

    /// <summary>
    /// The body's own underwear, not an item: model id 0 (nothing worn) and 9903, the same smallclothes as NPCs wear
    /// them (no item has that model). Such a slot is empty.
    /// </summary>
    internal static bool IsEmptySlotModel(ushort modelId) => modelId is 0 or 9903;

    /// <summary>
    /// Is this material (its resource path: a game path, or a mod's file on disk) the skin of the body? Skin lies
    /// under chara/human/cXXXX/obj/body/, also in a mod's folder; a worn item's own material lies under
    /// equipment/ or accessory/, wherever the mod itself is kept.
    /// </summary>
    internal static bool IsSkinMaterial(string path)
    {
        path = path.Replace('\\', '/');
        int Last(string folder) => path.LastIndexOf(folder, StringComparison.OrdinalIgnoreCase);
        var body = Last("/body/");
        return body >= 0 && body > Last("/equipment/") && body > Last("/accessory/");
    }

    /// <summary>
    /// Classify a model that was read: its visible surface without the skin materials. Nothing to detach when no
    /// other surface is visible at all.
    /// </summary>
    internal static Result ClassifyModel(ModelGeometryData data, uint attributes, ISet<int> skinMaterials,
        out Dictionary<string, float> weights)
    {
        weights = BoneWeights(data, attributes, skinMaterials);
        var result = Classify(weights);
        return result.Area <= 0 && ShowsOnlySkin(data, attributes, skinMaterials) ? result with { NothingToDetach = true } : result;
    }

    // No visible surface outside the skin materials, also in the meshes the weights leave out (glass, crest). A mesh
    // whose vertices cannot be read may show something: then it is not "only skin".
    private static bool ShowsOnlySkin(ModelGeometryData data, uint attributes, ISet<int> skinMaterials)
    {
        if (data.Lods.Length == 0) return false;
        var ranges = new List<(int Start, int Count)> { (data.Lods[0].MeshIndex, data.Lods[0].MeshCount) };
        if (data.ExtraLodEnabled && data.ExtraLods.Length > 0)
        {
            var extra = data.ExtraLods[0];
            ranges.Add((extra.GlassMeshIndex, extra.GlassMeshCount));
            ranges.Add((extra.MaterialChangeMeshIndex, extra.MaterialChangeMeshCount));
            ranges.Add((extra.CrestChangeMeshIndex, extra.CrestChangeMeshCount));
        }
        foreach (var (start, count) in ranges)
            for (int m = start; m < Math.Min(data.Meshes.Length, start + count); m++)
            {
                var mesh = data.Meshes[m];
                if (skinMaterials.Contains(mesh.MaterialIndex) || mesh.IndexCount == 0) continue;
                if (mesh.SubMeshCount > 0)
                {
                    if (mesh.SubMeshIndex + mesh.SubMeshCount > data.Submeshes.Length) return false;
                    var visible = false;
                    for (int s = mesh.SubMeshIndex; s < mesh.SubMeshIndex + mesh.SubMeshCount; s++)
                        visible |= data.Submeshes[s].IndexCount > 0 &&
                                   (data.Submeshes[s].AttributeIndexMask & attributes) == data.Submeshes[s].AttributeIndexMask;
                    if (!visible) continue;
                }
                // Decoded, but every triangle without area: a hidden leftover. Anything else is something to see.
                if (!DecodeMesh(data, m, attributes, out var vertices, out var triangles) ||
                    vertices.Count == 0 || triangles.Count > 0) return false;
            }
        return true;
    }

    // One mesh of LOD 0 in bind pose, its influences numbered by the model's bone names. False: no bone table.
    private static bool DecodeMesh(ModelGeometryData data, int m, uint attributes,
        out List<RenderedGeometryVertex> vertices, out List<int> triangles)
    {
        vertices = new List<RenderedGeometryVertex>();
        triangles = new List<int>();
        var mesh = data.Meshes[m];
        if (mesh.BoneTableIndex >= data.BoneTables.Length) return false;
        int bones = data.BoneNameOffsets.Length;
        var map = Array.ConvertAll(data.BoneTables[mesh.BoneTableIndex].BoneIndex, b => b < bones ? b : -1);
        var identity = new Matrix4x4[Math.Max(1, bones)];
        Array.Fill(identity, Matrix4x4.Identity);
        RenderedGeometryDecoder.Append(data, 0, m, -1, attributes, new bool[data.Shapes.Length], map, identity, null,
            Matrix4x4.Identity, vertices, triangles);
        return true;
    }

    /// <summary>A small rigid piece (earrings, a necklace, bracelets, a ring).</summary>
    internal static bool IsTrinket(GearKind kind) => kind >= GearKind.Earrings;

    /// <summary>The bone a side of a paired piece (gloves, boots) drops from, and the opposite limb root it hides.</summary>
    internal static (string Attach, string HiddenOppositeRoot)[] PairedSides(GearKind kind) => kind switch
    {
        GearKind.Hands => new[] { ("j_te_l", "j_ude_a_r"), ("j_te_r", "j_ude_a_l") },
        GearKind.Feet => new[] { ("j_asi_d_l", "j_asi_a_r"), ("j_asi_d_r", "j_asi_a_l") },
        _ => Array.Empty<(string, string)>(),
    };

    /// <summary>Whether the piece is cloth (deforms and weighs as cloth).</summary>
    internal static bool IsClothing(GearKind kind) => kind is GearKind.Top or GearKind.Lower or GearKind.Hands or GearKind.Feet;

    /// <summary>The library's garment code (GarmentTether): 1 = top, 3 = lower garment, else 0.</summary>
    internal static int GarmentCode(GearKind kind) => kind switch { GearKind.Top => 1, GearKind.Lower => 3, _ => 0 };

    /// <summary>
    /// The surface (m², bind pose) of the visible meshes of LOD 0 (submeshes whose attributes are all enabled;
    /// materials in <paramref name="skipMaterials"/> left out), shared out per bone name: each triangle's area
    /// goes a third to each corner, and a corner's share to its bones by skin weight. Uses the cloth's decoder.
    /// </summary>
    internal static Dictionary<string, float> BoneWeights(ModelGeometryData data, uint attributes = uint.MaxValue,
        ISet<int>? skipMaterials = null)
    {
        var result = new Dictionary<string, float>(StringComparer.Ordinal);
        if (data.Lods.Length == 0) return result;
        var names = new string[data.BoneNameOffsets.Length];
        for (int i = 0; i < names.Length; i++) names[i] = RenderedGeometryDecoder.StringAt(data.Strings, data.BoneNameOffsets[i]);
        var lod = data.Lods[0];
        for (int m = lod.MeshIndex; m < Math.Min(data.Meshes.Length, lod.MeshIndex + lod.MeshCount); m++)
        {
            if (skipMaterials?.Contains(data.Meshes[m].MaterialIndex) == true ||
                !DecodeMesh(data, m, attributes, out var vertices, out var triangles)) continue;
            for (int t = 0; t + 2 < triangles.Count; t += 3)
            {
                var a = vertices[triangles[t]]; var b = vertices[triangles[t + 1]]; var c = vertices[triangles[t + 2]];
                float third = Vector3.Cross(b.WorldPosition - a.WorldPosition, c.WorldPosition - a.WorldPosition).Length() / 6f;
                if (!float.IsFinite(third)) continue;
                foreach (var corner in new[] { a, b, c })
                    foreach (var w in corner.Influences)
                        if ((uint)w.BoneIndex < names.Length)
                            result[names[w.BoneIndex]] = result.GetValueOrDefault(names[w.BoneIndex]) + w.Weight * third;
            }
        }
        return result;
    }

    /// <summary>The bones carrying most of the surface, for a log line.</summary>
    internal static string TopBones(IReadOnlyDictionary<string, float> weights, int count = 6)
    {
        float total = weights.Values.Sum();
        return total <= 0 ? "-" : string.Join(" ", weights.OrderByDescending(w => w.Value).Take(count)
            .Select(w => $"{w.Key}:{w.Value / total:F2}"));
    }
}
