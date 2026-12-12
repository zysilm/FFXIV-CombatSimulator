// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace CombatSimulator.Animation;

internal static partial class GarmentRemesh
{
    // Partition faces, not individual vertices. Only vertices incident to both
    // sides need a second copy. The original index order and submesh ranges stay intact.
    private static void CutGarment(object model, ModelGeometryData data, List<int> meshes, List<Vertex> vertices, bool lower, Dictionary<int, bool[]> activeFaces)
    {
        dynamic mdl = model;
        if (mdl.EnableEdgeGeometry || mdl.Lods[0].EdgeGeometrySize != 0 || mdl.VertexOffset[0] != 0 ||
           mdl.IndexOffset[0] != mdl.VertexBufferSize[0]) return;
        byte[] source = mdl.RemainingData;
        int indexStart = checked((int)mdl.IndexOffset[0]);
        using var expanded = new MemoryStream();
        expanded.Write(source, 0, indexStart);
        var byWeight = vertices.ToDictionary(v => v.W);
        // A continuous front panel below the crotch can open upward from the hem.
        // On separate legs, cut the outer side of one leg instead.
        float waist = vertices.Max(v => v.Point.Y);
        bool panel = lower && vertices.Count(v => v.Point.Y < waist - .28f &&
            Math.Abs(v.Point.X) < .035f && v.Point.Z > .04f) >= 8;
        bool lateral = lower && !panel;
        int lip = lateral ? 3 : panel ? 2 : 1;
        float outer = lateral ? vertices.Max(v => v.Point.X) : 0;
        var rim = lateral ? vertices.Where(v => v.Point.X >= outer * .75f).Select(v => v.Point.Z).ToArray() : Array.Empty<float>();
        float middle = lateral && rim.Length > 0 ? (rim.Min() + rim.Max()) * .5f : 0;
        float Across(Vector3 p) => lateral ? p.Z - middle : p.X;
        foreach (int mi in meshes)
        {
            var mesh = data.Meshes[mi];
            if (data.ShapeMeshes.Any(s => s.MeshIndexOffset == mesh.StartIndex && s.ShapeValueCount > 0)) continue;
            var w = data.VertexDeclarations[mi].VertexElements.First(e => e.Usage == 1);
            var b = data.VertexDeclarations[mi].VertexElements.First(e => e.Usage == 2);
            int At(int v, int stream, int offset) => checked((int)mesh.VertexBufferOffset[stream] + v * mesh.VertexBufferStride[stream] + offset);
            Vertex? Get(int i) => byWeight.GetValueOrDefault(At(i, w.Stream, w.Offset));
            int start = checked(indexStart + (int)mesh.StartIndex * 2);
            int Id(int i) => BitConverter.ToUInt16(source, start + i * 2);
            var mask = new byte[mesh.VertexCount];
            var right = new List<int>();
            activeFaces.TryGetValue(mi, out var active);
            for (int i = 0; i < mesh.IndexCount; i += 3)
            {
                if (active != null && !active[i]) continue;
                var a = Get(Id(i)); var mid = Get(Id(i + 1)); var end = Get(Id(i + 2));
                if (a == null || mid == null || end == null) continue;
                var p = (a.Point + mid.Point + end.Point) / 3;
                if (lateral ? p.X < outer * .55f : p.Z < .015f || Math.Abs(p.X) > .14f) continue;
                int side = Across(p) > .004f * MathF.Sin(92 * p.Y) ? 2 : 1;
                for (int k = i; k < i + 3; k++)
                {
                    mask[Id(k)] |= (byte)side;
                    if (side == 2) right.Add(k);
                }
            }
            var shared = Enumerable.Range(0, mask.Length).Where(i => mask[i] == 3 && Math.Abs(Across(Get(i)!.Point)) < .045f).ToArray();
            if (shared.Length < 3 || shared.Length + mask.Length > ushort.MaxValue ||
               shared.Max(i => Get(i)!.Point.Y) - shared.Min(i => Get(i)!.Point.Y) < .012f) continue;
            dynamic target = mdl.Meshes[mi];
            int streams = target.VertexStreamCount;
            if (streams < 1 || streams > 3 || w.Stream >= streams || b.Stream >= streams) throw new InvalidDataException();
            var offsets = new int[streams];
            for (int s = 0; s < streams; s++)
            {
                while (expanded.Position % 4 != 0) expanded.WriteByte(0);
                offsets[s] = checked((int)expanded.Position);
                int stride = mesh.VertexBufferStride[s];
                expanded.Write(source, At(0, s, 0), mask.Length * stride);
                foreach (int v in shared) expanded.Write(source, At(v, s, 0), stride);
            }
            target.VertexBufferOffset1 = (uint)offsets[0];
            if (streams > 1) target.VertexBufferOffset2 = (uint)offsets[1];
            if (streams > 2) target.VertexBufferOffset3 = (uint)offsets[2];
            target.VertexCount = checked((ushort)(mask.Length + shared.Length));
            mdl.Meshes[mi] = target;
            var copy = new Dictionary<int, int>();
            for (int i = 0; i < shared.Length; i++) copy.Add(shared[i], mask.Length + i);
            foreach (int k in right)
                if (copy.TryGetValue(Id(k), out int replacement))
                    BitConverter.TryWriteBytes(source.AsSpan(start + 2 * k, 2), (ushort)replacement);
            int W(int i) => offsets[w.Stream] + i * mesh.VertexBufferStride[w.Stream] + w.Offset;
            int B(int i) => offsets[b.Stream] + i * mesh.VertexBufferStride[b.Stream] + b.Offset;
            for (int i = 0; i < mask.Length; i++)
            {
                if (Get(i) is not { } v) continue;
                v.W = W(i); v.B = B(i);
                if (mask[i] == 3 || (mask[i] != 0 && (lateral ? v.Point.X > outer * .65f : v.Point.Z > .01f && Math.Abs(v.Point.X) < .115f)))
                    v.Side = mask[i] == 2 ? lip : -lip;
                if (copy.TryGetValue(i, out int j)) vertices.Add(new Vertex(W(j), B(j), v.Width, v.Host, v.Point, v.Table) { Side = lip });
            }
        }
        if (expanded.Length == indexStart) return;
        while (expanded.Position % 4 != 0) expanded.WriteByte(0);
        uint size = checked((uint)expanded.Length);
        expanded.Write(source, indexStart, source.Length - indexStart);
        mdl.RemainingData = expanded.ToArray();
        mdl.VertexBufferSize[0] = size;
        mdl.IndexOffset[0] = size;
        dynamic lod = mdl.Lods[0];
        lod.VertexBufferSize = size;
        lod.IndexDataOffset = size;
        lod.EdgeGeometryDataOffset = checked((uint)(lod.EdgeGeometryDataOffset + size - indexStart));
        mdl.Lods[0] = lod;
    }

    internal static Vector3 Opening(Control control, float time, float high, float low)
    {
        if (control.Side == 0) return default;
        float phase = (high - control.Center.Y) / Math.Max(.05f, high - low);
        int kind = Math.Abs(control.Side);
        if (kind == 2) phase = 1 - phase;
        float t = Math.Clamp((time - phase * .42f) / .3f, 0, 1);
        float spread = Math.Sign(control.Side) * .19f;
        var offset = kind == 3 ? new Vector3(.045f, -.018f, spread) : new Vector3(spread, -.018f, .045f);
        return offset * (t * t * (3 - 2 * t));
    }
}
