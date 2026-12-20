// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace CombatSimulator.Animation;

// All inputs are managed snapshots. Never edit a live or shared vertex buffer.
internal static partial class GarmentRemesh
{
    internal record Control(string Bone, string Host, Vector3 Center, int Side = 0);
    internal record Output(byte[] Bytes, int First, Control[] Controls);
    private record Vertex(int WeightOffset, int BoneOffset, int Width, int Host, Vector3 Point, int Table)
    {
        public bool Seam;
        public int W = WeightOffset, B = BoneOffset, Side;
    }
    private static readonly string[] SparePrefixes = ["j_oya_", "j_hito_", "j_naka_", "j_kusu_", "j_ko_", "j_sk_"];

    // Each split needs both lips on the same host. Reserve the largest split
    // per direction before spending channels on smaller patches and nearby cloth.
    private static void FitSeamBudget(List<Vertex> vertices, int budget)
    {
        var groups = vertices.Where(v => v.Side != 0)
            .GroupBy(v => (v.Host, Direction: Math.Abs(v.Side)))
            .Select(g => new { Vertices = g, g.Key.Direction, Split = g.Count(v => v.Seam),
                Cost = g.Select(v => v.Side).Distinct().Count() })
            .OrderByDescending(g => g.Split).ThenByDescending(g => g.Vertices.Count()).ToList();
        if (groups.Sum(g => g.Cost) <= budget) return;

        var primary = groups.DistinctBy(g => g.Direction).ToHashSet();
        foreach (var group in groups.OrderByDescending(g => primary.Contains(g)))
        {
            if (group.Cost <= budget) budget -= group.Cost;
            else foreach (var vertex in group.Vertices) vertex.Side = 0;
        }
    }

    internal static Output? Generate(Type writer, ModelGeometryData data, string[] skeleton, HashSet<int> hidden, bool tear = false, bool lower = false, uint attributes = uint.MaxValue, TearLocation preferred = TearLocation.Front, bool straight = false, bool[]? protectedShapes = null)
    {
        if (data.FileHeader.Version != 0x01000006 || data.Lods.Length == 0 || data.BoneTables.Length == 0) return null;
        dynamic mdl = Activator.CreateInstance(writer, data.Data)!;
        if (!mdl.Valid || mdl.LodCount != 1 || mdl.BoneBoundingBoxes.Length != mdl.Bones.Length) return null;
        string[] names = mdl.Bones;
        string[] materials = mdl.Materials;
        int first = names.Length;
        var available = skeleton.Where(n => SparePrefixes.Any(p => n.StartsWith(p, StringComparison.Ordinal)))
            .Except(names).Take(32).ToArray();
        if (available.Length < 4 || first + available.Length > 255) return null;
        byte[] buffer = mdl.RemainingData;
        var vertices = new List<Vertex>();
        var meshes = new List<int>();
        var activeFaces = new Dictionary<int, bool[]>();
        var tables = new Dictionary<int, List<ushort>>();
        var lod = data.Lods[0];
        for (int mi = lod.MeshIndex; mi < lod.MeshIndex + lod.MeshCount; mi++)
        {
            var mesh = data.Meshes[mi];
            if (hidden.Contains(mesh.MaterialIndex) || Regex.IsMatch(materials[mesh.MaterialIndex], @"mt_c\d{4}b\d{4}", RegexOptions.IgnoreCase)) continue;
            // The MDL may contain several mutually exclusive outfits in one mesh.
            // Allocate controls only to vertices referenced by enabled submeshes.
            bool[]? visible = null;
            if (attributes != uint.MaxValue && mesh.SubMeshCount > 0)
            {
                visible = new bool[mesh.VertexCount];
                var active = new bool[mesh.IndexCount];
                int indexBase = checked((int)mdl.IndexOffset[0]);
                for (int i = mesh.SubMeshIndex; i < mesh.SubMeshIndex + mesh.SubMeshCount; i++)
                {
                    var sub = data.Submeshes[i];
                    if ((sub.AttributeIndexMask & attributes) != sub.AttributeIndexMask) continue;
                    Array.Fill(active, true, checked((int)(sub.IndexOffset - mesh.StartIndex)), checked((int)sub.IndexCount));
                    for (int k = 0; k < sub.IndexCount; k++)
                    {
                        int offset = checked(indexBase + ((int)sub.IndexOffset + k) * 2);
                        visible[BitConverter.ToUInt16(buffer, offset)] = true;
                    }
                }
                if (!visible.Contains(true)) continue;
                if (tear) activeFaces.Add(mi, active);
            }
            int table = mesh.BoneTableIndex;
            if (table >= data.BoneTables.Length || mesh.VertexCount == 0) continue;
            var palette = data.BoneTables[table].BoneIndex;
            var elements = data.VertexDeclarations[mi].VertexElements;
            var pos = elements.First(e => e.Usage == 0);
            var weight = elements.First(e => e.Usage == 1);
            var bone = elements.First(e => e.Usage == 2);
            int width = weight.Type == 17 && bone.Type == 17 ? 8 : weight.Type is 5 or 8 && bone.Type == 5 ? 4 : 0;
            if (width == 0 || pos.Type is not (2 or 3 or 14)) return null;
            int baseOffset = (int)mdl.VertexOffset[0];
            int At(int v, int stream, int offset, int size)
            {
                if (offset + size > mesh.VertexBufferStride[stream]) throw new InvalidDataException("Invalid vertex stride");
                return checked(baseOffset + (int)mesh.VertexBufferOffset[stream] + v * mesh.VertexBufferStride[stream] + offset);
            }
            for (int v = 0; v < mesh.VertexCount; v++)
            {
                if (visible != null && !visible[v]) continue;
                int w = At(v, weight.Stream, weight.Offset, width), b = At(v, bone.Stream, bone.Offset, width);
                int dominant = -1;
                for (int k = 0; k < width; k++)
                {
                    if (buffer[w + k] == 0) continue;
                    if (buffer[b + k] >= palette.Length) return null;
                    if (tear && !skeleton.Contains(names[palette[buffer[b + k]]])) continue;
                    if (dominant < 0 || buffer[w + k] > buffer[w + dominant]) dominant = k;
                }
                if (dominant < 0) continue;
                int host = palette[buffer[b + dominant]];
                // Partial-only bones cannot be used as a model-space host.
                if (!skeleton.Contains(names[host])) continue;
                int size = pos.Type == 14 ? 2 : 4;
                int p = At(v, pos.Stream, pos.Offset, 3 * size);
                float Read(int i) => size == 2 ? (float)BitConverter.ToHalf(buffer, p + i * size) : BitConverter.ToSingle(buffer, p + i * size);
                var point = new Vector3(Read(0), Read(1), Read(2));
                if (!(point.LengthSquared() < 100)) return null;
                vertices.Add(new(w, b, width, host, point, table));
            }
            meshes.Add(mi);
            tables.TryAdd(table, palette.ToList());
        }
        if (vertices.Count < 32 || vertices.Count > 300000) return null;
        if (tear)
        {
            CutGarment((object)mdl, data, meshes, vertices, lower, activeFaces, preferred, straight, protectedShapes);
            buffer = mdl.RemainingData;
        }
        if (tear) FitSeamBudget(vertices, available.Length);
        // Reserve one patch for each dominant host, then split the widest remaining patches.
        var seeds = vertices.GroupBy(v => (v.Host, v.Side)).OrderByDescending(g => g.Key.Side != 0).ThenByDescending(g => g.Count()).Take(available.Length).Select(g => g.First()).ToList();
        var distances = Enumerable.Repeat(float.PositiveInfinity, vertices.Count).ToArray();
        int limit = Math.Min(available.Length, Math.Max(seeds.Count, Math.Max(8, (int)Math.Sqrt(vertices.Count / 10))));
        for (int i = 0; i < seeds.Count && seeds.Count < limit; i++)
        {
            int best = -1; float farthest = .0004f;
            for (int j = 0; j < vertices.Count; j++)
            {
                var v = vertices[j];
                if (v.Host == seeds[i].Host && v.Side == seeds[i].Side) distances[j] = Math.Min(distances[j], Vector3.DistanceSquared(v.Point, seeds[i].Point));
                if (distances[j] < float.PositiveInfinity && distances[j] > farthest) { best = j; farthest = distances[j]; }
            }
            if (i == seeds.Count - 1 && best >= 0) seeds.Add(vertices[best]);
        }
        if (seeds.Count < 4) return null;
        var controls = seeds.Select((v, i) => new Control(available[i], names[v.Host], v.Point, v.Side)).ToArray();
        foreach (var v in vertices)
        {
            int a = -1, b = -1;
            float da = float.MaxValue, db = float.MaxValue;
            for (int k = 0; k < seeds.Count; k++)
            {
                if (seeds[k].Host != v.Host || seeds[k].Side != v.Side) continue;
                float d = Vector3.DistanceSquared(v.Point, seeds[k].Point);
                if (d < da) { b = a; db = da; a = k; da = d; }
                else if (d < db) { b = k; db = d; }
            }
            if (a < 0) { if (v.Side != 0) return null; continue; }
            int second = b < 0 || v.Width == 4 ? 0 : (int)Math.Round(64 * da / Math.Max(1e-10f, da + db));
            Rewrite(buffer, v, tables[v.Table], first + a, first + b, second);
        }
        mdl.Bones = names.Concat(controls.Select(c => c.Bone)).ToArray();
        foreach (var (index, palette) in tables)
        {
            if (palette.Count > 255) return null;
            dynamic t = mdl.BoneTables[index];
            t.BoneCount = (uint)palette.Count;
            t.BoneIndex = palette.ToArray();
            mdl.BoneTables[index] = t;
        }
        Array boxes = mdl.BoneBoundingBoxes;
        Array extended = Array.CreateInstance(boxes.GetType().GetElementType()!, first + controls.Length);
        boxes.CopyTo(extended, 0);
        for (int i = 0; i < controls.Length; i++) extended.SetValue(mdl.ModelBoundingBoxes, first + i);
        mdl.BoneBoundingBoxes = (dynamic)extended;
        var map = new List<ushort>((ushort[])mdl.SubMeshBoneMap);
        foreach (int mi in meshes)
        {
            var mesh = data.Meshes[mi];
            var palette = tables[mesh.BoneTableIndex];
            for (int i = mesh.SubMeshIndex; i < mesh.SubMeshIndex + mesh.SubMeshCount; i++)
            {
                if (map.Count + palette.Count > ushort.MaxValue) return null;
                dynamic sub = mdl.SubMeshes[i];
                sub.BoneStartIndex = (ushort)map.Count;
                sub.BoneCount = (ushort)palette.Count;
                map.AddRange(palette);
                mdl.SubMeshes[i] = sub;
            }
        }
        mdl.SubMeshBoneMap = map.ToArray();
        byte[] bytes = mdl.Write();
        dynamic check = Activator.CreateInstance(writer, bytes)!;
        if (!check.Valid || !((string[])check.Bones).SequenceEqual((string[])mdl.Bones) ||
            !((string[])check.Materials).SequenceEqual(materials)) return null;
        return new(bytes, first, controls);
    }

    private static void Rewrite(byte[] buffer, Vertex v, List<ushort> palette, int first, int second, int share)
    {
        byte Local(int global)
        {
            int local = palette.IndexOf((ushort)global);
            if (local < 0) { local = palette.Count; palette.Add((ushort)global); }
            return checked((byte)local);
        }
        Span<(byte Bone, int Weight)> weights = stackalloc (byte, int)[8];
        int n = 0;
        for (int k = 0; k < v.Width; k++)
        {
            int weight = buffer[v.W + k];
            if (weight == 0) continue;
            int j = n++;
            while (j > 0 && weights[j - 1].Weight < weight) { weights[j] = weights[j - 1]; j--; }
            weights[j] = (buffer[v.B + k], weight);
        }
        n = Math.Min(n, v.Width - (share > 0 ? 2 : 1));
        int sum = 0;
        for (int k = 0; k < n; k++) sum += weights[k].Weight;
        Array.Clear(buffer, v.W, v.Width);
        Array.Clear(buffer, v.B, v.Width);
        int left = 191;
        for (int k = n - 1; k >= 0; k--)
        {
            int value = k == 0 ? left : (int)Math.Round(191.0 * weights[k].Weight / sum);
            buffer[v.W + k] = (byte)value;
            buffer[v.B + k] = weights[k].Bone;
            left -= value;
        }
        buffer[v.W + n] = (byte)(64 - share);
        buffer[v.B + n] = Local(first);
        if (share > 0) { buffer[v.W + n + 1] = (byte)share; buffer[v.B + n + 1] = Local(second); }
    }
}
