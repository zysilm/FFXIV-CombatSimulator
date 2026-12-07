// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;

namespace CombatSimulator.Dev;

/// <summary>
/// A region of a body top or a lower garment that comes off as its own piece when Armor Detachment's
/// "Removed pieces" is "Break apart". Each region is its own helper clone that shows only the vertices
/// skinned to its bones.
/// </summary>
public enum GarmentRegion
{
    /// <summary>The whole garment, one piece (no break).</summary>
    Whole = 0,
    // Body top (model slot 1).
    Torso = 1,
    LeftSleeve = 2,
    RightSleeve = 3,
    /// <summary>Coat tails / a skirt hanging from the top (the j_sk_* chains).</summary>
    Tail = 4,
    // Lower garment (model slot 3).
    Waist = 5,
    LeftLeg = 6,
    RightLeg = 7,
    /// <summary>Skirt panels of a lower garment (the j_sk_* chains).</summary>
    Skirt = 8,
    /// <summary>The upper half of a top's torso (from <see cref="GarmentBreak.ChestSplitBone"/> up: chest,
    /// collar, neck, shoulder caps). When it is a piece, <see cref="Torso"/> is the belly half.</summary>
    Chest = 9,
}

/// <summary>
/// The game-independent part of breaking a garment apart: which skeleton bone belongs to which region,
/// which regions a given model actually has, the helper-clone budget, and reading a model's bone names.
/// The rendering and physics live in DismembermentController; the request in KoStripController.
/// </summary>
public static class GarmentBreak
{
    /// <summary>A side region (sleeve, leg, tail, skirt) becomes a piece of its own only if at least this share
    /// of the garment's vertices belongs to it (their strongest bone is in it): a sleeveless top that barely
    /// touches the upper arm keeps that sliver on the torso, so nothing small flies off.</summary>
    public const float MinSideShare = 0.03f;

    /// <summary>...and if at least this share of its vertices is skinned almost only inside it
    /// (<see cref="CleanInside"/>). Below that the region is mostly blend across the seam and would come
    /// off as a squashed strip; it stays with the anchor instead.</summary>
    public const float MinSideClean = 0.7f;
    public const float CleanInside = 0.9f;

    /// <summary>Where a top's torso splits into chest (this bone and up) and belly. Chosen by measurement on
    /// real tops (GearDropLifecycle `seams`, GARMENT_BREAK_APART.md).</summary>
    public const string ChestSplitBone = "j_sebo_b";

    internal const int RegionCount = (int)GarmentRegion.Chest + 1;

    /// <summary>The player's helper clones (armour pieces and separated parts together) a break may bring
    /// the total up to. Equal to the clone slots reserved for the player.</summary>
    public const int PlayerCloneBudget = 16;

    public static bool CanBreakSlot(int modelSlot) => modelSlot is 1 or 3;

    /// <summary>The region the rest of the garment belongs to: the part that may stay hanging on the body.</summary>
    public static GarmentRegion AnchorRegion(int modelSlot) => modelSlot == 3 ? GarmentRegion.Waist : GarmentRegion.Torso;

    public static bool IsAnchor(GarmentRegion region) => region is GarmentRegion.Torso or GarmentRegion.Waist;

    /// <summary>A region that is torn off and always falls away from the rest (sleeves, legs, tails, skirt); the
    /// anchor and the chest can hang on the body by their own holds.</summary>
    public static bool IsDetached(GarmentRegion region) => region != GarmentRegion.Whole && region != GarmentRegion.Chest && !IsAnchor(region);

    public static int Bit(GarmentRegion region) => 1 << (int)region;

    /// <summary>The bone the region is attached at (its clone's attach bone).</summary>
    public static string AttachBone(GarmentRegion region, string wholeAttachBone) => region switch
    {
        GarmentRegion.LeftSleeve => "j_ude_a_l",
        GarmentRegion.RightSleeve => "j_ude_a_r",
        GarmentRegion.LeftLeg => "j_asi_a_l",
        GarmentRegion.RightLeg => "j_asi_a_r",
        GarmentRegion.Chest => ChestSplitBone,
        GarmentRegion.Whole => wholeAttachBone,
        _ => "j_kosi",
    };

    public static string Name(GarmentRegion region) => region switch
    {
        GarmentRegion.LeftSleeve => "left sleeve",
        GarmentRegion.RightSleeve => "right sleeve",
        GarmentRegion.LeftLeg => "left leg",
        GarmentRegion.RightLeg => "right leg",
        _ => region.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// The raw region of every skeleton bone for a garment in <paramref name="modelSlot"/>: a bone belongs
    /// to the side region of its nearest ancestor-or-self that starts one (an upper arm starts a sleeve, a
    /// thigh a leg, the first j_sk_ bone of a chain a tail/skirt), otherwise to the anchor region.
    /// <paramref name="parents"/>[i] is bone i's parent index (-1 for a root).
    /// </summary>
    public static GarmentRegion[] Classify(int modelSlot, IReadOnlyList<string> names, IReadOnlyList<int> parents,
        string? chestSplit = ChestSplitBone)
    {
        var count = Math.Min(names.Count, parents.Count);
        var regions = new GarmentRegion[count];
        for (var i = 0; i < count; i++)
        {
            var region = AnchorRegion(modelSlot);
            var bone = i;
            for (var guard = 0; bone >= 0 && bone < count && guard < 256; guard++)
            {
                if (StartsRegion(modelSlot, names[bone] ?? "", chestSplit) is { } found)
                {
                    region = found;
                    break;
                }
                bone = parents[bone];
            }
            regions[i] = region;
        }
        return regions;
    }

    private static GarmentRegion? StartsRegion(int modelSlot, string name, string? chestSplit)
    {
        if (modelSlot == 1)
        {
            if (name == "j_ude_a_l") return GarmentRegion.LeftSleeve;
            if (name == "j_ude_a_r") return GarmentRegion.RightSleeve;
            if (name.StartsWith("j_sk_", StringComparison.Ordinal)) return GarmentRegion.Tail;
            if (chestSplit != null && name == chestSplit) return GarmentRegion.Chest;
        }
        else if (modelSlot == 3)
        {
            if (name == "j_asi_a_l") return GarmentRegion.LeftLeg;
            if (name == "j_asi_a_r") return GarmentRegion.RightLeg;
            if (name.StartsWith("j_sk_", StringComparison.Ordinal)) return GarmentRegion.Skirt;
        }
        return null;
    }

    /// <summary>One vertex's skinning: skeleton bone indices (-1: a bone the skeleton lacks) and weights.</summary>
    public readonly record struct VertexWeights(int[] Bones, float[] Weights);

    /// <summary>
    /// Which regions this garment breaks into, in a fixed order (anchor first), from the skeleton and how
    /// the model's vertices are skinned. A vertex belongs to the region of its strongest bone; a side region
    /// becomes a piece if it has <see cref="MinSideShare"/> of the vertices and <see cref="MinSideClean"/>
    /// of them skinned (nearly) only inside it; otherwise it stays with the anchor. A top's torso then splits
    /// into chest and belly (at <paramref name="chestSplit"/>) only if both halves, as they would be drawn,
    /// pass the same test. Fewer than two regions: no break (a single <see cref="GarmentRegion.Whole"/>).
    /// Bones the skeleton lacks count for the anchor.
    /// </summary>
    public static IReadOnlyList<GarmentRegion> PlanRegions(int modelSlot, IReadOnlyList<string> names,
        IReadOnlyList<int> parents, IReadOnlyList<VertexWeights> vertices, string? chestSplit = ChestSplitBone)
    {
        var whole = new[] { GarmentRegion.Whole };
        if (!CanBreakSlot(modelSlot) || vertices.Count == 0) return whole;

        var raw = Classify(modelSlot, names, parents, chestSplit);
        var anchor = AnchorRegion(modelSlot);
        GarmentRegion RegionOf(int bone) => bone >= 0 && bone < raw.Length ? raw[bone] : anchor;

        var all = 0;
        foreach (var vertex in vertices)
            if (vertex.Bones.Length > 0) all++;
        bool Passes(int count, int cleanCount) => all > 0 && count >= MinSideShare * all && cleanCount >= MinSideClean * count;

        // Per region: vertices whose strongest bone is in it, and those of them skinned (nearly) only inside it,
        // with each bone's region as given by `map`.
        (int[] Own, int[] Clean) Count(Func<GarmentRegion, GarmentRegion> map)
        {
            var own = new int[RegionCount];
            var clean = new int[RegionCount];
            foreach (var vertex in vertices)
            {
                int strongest = -1;
                float best = -1f, total = 0f;
                for (var i = 0; i < vertex.Bones.Length && i < vertex.Weights.Length; i++)
                {
                    total += vertex.Weights[i];
                    if (vertex.Weights[i] > best) { best = vertex.Weights[i]; strongest = i; }
                }
                if (strongest < 0 || total <= 0f) continue;
                var region = map(RegionOf(vertex.Bones[strongest]));
                own[(int)region]++;
                var inside = 0f;
                for (var i = 0; i < vertex.Bones.Length && i < vertex.Weights.Length; i++)
                    if (map(RegionOf(vertex.Bones[i])) == region) inside += vertex.Weights[i];
                if (inside >= CleanInside * total) clean[(int)region]++;
            }
            return (own, clean);
        }

        // Side regions first, with the chest counted as torso.
        var (own, clean) = Count(r => r == GarmentRegion.Chest ? anchor : r);
        var sides = modelSlot == 1
            ? new[] { GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve, GarmentRegion.Tail }
            : new[] { GarmentRegion.LeftLeg, GarmentRegion.RightLeg, GarmentRegion.Skirt };
        // Left and right are decided together (both pieces or neither): one sleeve torn off and the other
        // left on the torso reads as a mistake.
        var pieces = new List<GarmentRegion>(5);
        var anchorVertices = own[(int)anchor];
        int left = (int)sides[0], right = (int)sides[1], hip = (int)sides[2];
        if (Passes(own[left], clean[left]) && Passes(own[right], clean[right]))
        {
            pieces.Add(sides[0]);
            pieces.Add(sides[1]);
        }
        else
            anchorVertices += own[left] + own[right];
        if (Passes(own[hip], clean[hip]))
            pieces.Add(sides[2]);
        else
            anchorVertices += own[hip];

        // Then the torso along the spine, counted as the two halves would be drawn (sleeves that are not pieces
        // belong to the chest, a tail that is not one to the belly).
        var chest = false;
        if (modelSlot == 1 && chestSplit != null && anchorVertices > 0)
        {
            var (torsoOwn, torsoClean) = Count(r => Effective(r, RegionMask(pieces) | Bit(GarmentRegion.Chest), modelSlot));
            chest = Passes(torsoOwn[(int)GarmentRegion.Chest], torsoClean[(int)GarmentRegion.Chest]) &&
                    Passes(torsoOwn[(int)anchor], torsoClean[(int)anchor]);
        }
        if (chest) pieces.Insert(0, GarmentRegion.Chest);
        if (anchorVertices > 0) pieces.Insert(0, anchor);
        return pieces.Count >= 2 ? pieces : whole;
    }

    public static int RegionMask(IReadOnlyList<GarmentRegion> regions)
    {
        var mask = 0;
        foreach (var region in regions) mask |= Bit(region);
        return mask;
    }

    /// <summary>The region a bone is shown in: its raw region if that region is a piece of this break; a sleeve
    /// that is not a piece stays on the chest when the chest is one (it hangs from the shoulder); else the anchor.</summary>
    public static GarmentRegion Effective(GarmentRegion raw, int regionMask, int modelSlot)
        => (regionMask & Bit(raw)) != 0 ? raw
            : raw is GarmentRegion.LeftSleeve or GarmentRegion.RightSleeve && (regionMask & Bit(GarmentRegion.Chest)) != 0
                ? GarmentRegion.Chest
                : AnchorRegion(modelSlot);

    /// <summary>
    /// What a clone showing <paramref name="shown"/> needs to hide the rest: every bone's effective region,
    /// every bone's region root (the first bone of its chain within its region), and the shown region's roots.
    /// </summary>
    public static (GarmentRegion[] Map, int[] RootOf, int[] ShownRoots) BuildRegionMap(int modelSlot,
        IReadOnlyList<string> names, IReadOnlyList<int> parents, int regionMask, GarmentRegion shown,
        string? chestSplit = ChestSplitBone)
    {
        var map = Classify(modelSlot, names, parents, chestSplit);
        var n = map.Length;
        for (var i = 0; i < n; i++)
            map[i] = Effective(map[i], regionMask, modelSlot);
        var rootOf = new int[n];
        var shownRoots = new List<int>();
        for (var i = 0; i < n; i++)
        {
            var root = i;
            for (var guard = 0; guard < 256; guard++)
            {
                var parent = parents[root];
                if (parent < 0 || parent >= n || map[parent] != map[i]) break;
                root = parent;
            }
            rootOf[i] = root;
            if (map[i] == shown && root == i)
                shownRoots.Add(i);
        }
        return (map, rootOf, shownRoots.ToArray());
    }

    /// <summary>
    /// The joint a hidden bone collapses to, chosen so that a vertex skinned partly across the seam is pulled
    /// toward where it already is: a bone of another side region at the first bone of its own region (that
    /// sleeve's shoulder, that leg's hip, the chest's mid-spine); a bone of the anchor or of the region the
    /// shown one hangs from (<paramref name="host"/>: the chest for a sleeve when the chest is a piece), for a
    /// region with one first bone (sleeve, leg, chest), at that first bone (the joint on the seam); for coat
    /// tails or a skirt (a ring of chain heads around the hip) at its own joint, since the nearest chain head
    /// may sit on the far side of the body. Measured on real garments (GearDropLifecycle `seams`).
    /// </summary>
    public static int SeamBone(int bone, GarmentRegion[] map, int[] rootOf, int[] shownRoots, GarmentRegion anchor,
        GarmentRegion? host = null)
    {
        if (map[bone] != anchor && map[bone] != (host ?? anchor)) return rootOf[bone];
        return shownRoots.Length == 1 ? shownRoots[0] : bone;
    }

    /// <summary>The region a shown region hangs from: a sleeve from the chest when the chest is a piece of this
    /// break, everything else from the anchor.</summary>
    public static GarmentRegion HostRegion(int modelSlot, GarmentRegion shown, int regionMask)
        => shown is GarmentRegion.LeftSleeve or GarmentRegion.RightSleeve && (regionMask & Bit(GarmentRegion.Chest)) != 0
            ? GarmentRegion.Chest
            : AnchorRegion(modelSlot);

    /// <summary>
    /// How many more helper clones this actor's pieces may take: the free clone slots, and what is left
    /// of its budget (<paramref name="cap"/>) after the clones it already has (<paramref name="own"/>).
    /// </summary>
    public static int Room(int free, int own, int cap) => Math.Max(0, Math.Min(free, cap - own));

    /// <summary>Break the piece only if every region gets its own clone; otherwise it drops whole.</summary>
    public static bool FitsBudget(int regionCount, int room) => regionCount >= 2 && regionCount <= room;

    /// <summary>
    /// Pieces that both stay on the body are not split: when the chest and the belly (torso) would both hang,
    /// they are one torso piece. Splitting them only adds a seam whose blended vertices the collapse pulls in to
    /// the spine, i.e. into the body, on both pieces (GearDropLifecycle `seams`: 24 % of the hanging pieces'
    /// boundary vertices). <paramref name="willHang"/>: does a region hang, given the break's region mask.
    /// Fewer than two pieces left: the whole garment (a single <see cref="GarmentRegion.Whole"/>).
    /// </summary>
    public static IReadOnlyList<GarmentRegion> MergeHangingNeighbours(IReadOnlyList<GarmentRegion> regions,
        Func<GarmentRegion, int, bool> willHang)
    {
        if (!regions.Contains(GarmentRegion.Chest) || !regions.Contains(GarmentRegion.Torso)) return regions;
        var mask = RegionMask(regions);
        if (!willHang(GarmentRegion.Chest, mask) || !willHang(GarmentRegion.Torso, mask)) return regions;
        var merged = new List<GarmentRegion>(regions.Count);
        foreach (var region in regions)
            if (region != GarmentRegion.Chest) merged.Add(region);
        return merged.Count >= 2 ? merged : new[] { GarmentRegion.Whole };
    }

    // The segments of the top (slot 1) and lower (slot 3) garment rigs, by the bone each starts at.
    private static readonly string[] TopRigBones =
        { "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l", "j_sako_r", "j_ude_a_l", "j_ude_b_l", "j_ude_a_r", "j_ude_b_r" };
    private static readonly string[] LowerRigBones = { "j_kosi", "j_asi_a_l", "j_asi_b_l", "j_asi_a_r", "j_asi_b_r" };

    /// <summary>
    /// Does a garment (or one region of it) hang on the body: is one of its own rig segments held
    /// (<paramref name="isHeld"/>: by the bone the segment starts at)? A region torn off never hangs; nothing
    /// held means the garment slides straight off.
    /// </summary>
    public static bool WillHang(int modelSlot, GarmentRegion region, int regionMask, Func<string, bool> isHeld,
        string? chestSplit = ChestSplitBone)
    {
        if (!CanBreakSlot(modelSlot) || IsDetached(region)) return false;
        // The top's spine from the bottom: everything from the split up (and the shoulder caps) is chest.
        var spine = new[] { "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c" };
        var split = chestSplit == null ? -1 : Array.IndexOf(spine, chestSplit);
        foreach (var bone in modelSlot == 1 ? TopRigBones : LowerRigBones)
        {
            if (!isHeld(bone)) continue;
            if (region == GarmentRegion.Whole) return true;
            var raw = bone.StartsWith("j_ude_", StringComparison.Ordinal)
                ? bone.EndsWith("_l", StringComparison.Ordinal) ? GarmentRegion.LeftSleeve : GarmentRegion.RightSleeve
                : bone.StartsWith("j_asi_", StringComparison.Ordinal)
                    ? bone.EndsWith("_l", StringComparison.Ordinal) ? GarmentRegion.LeftLeg : GarmentRegion.RightLeg
                    : modelSlot == 1 && split >= 0 &&
                      (bone.StartsWith("j_sako_", StringComparison.Ordinal) || Array.IndexOf(spine, bone) >= split)
                        ? GarmentRegion.Chest
                        : AnchorRegion(modelSlot);
            if (Effective(raw, regionMask, modelSlot) == region) return true;
        }
        return false;
    }
}
