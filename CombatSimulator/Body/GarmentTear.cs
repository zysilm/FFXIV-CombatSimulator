// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace CombatSimulator.Animation;

[Flags]
internal enum TearLocation { Front = 1, Back = 2, Left = 4, Right = 8 }

internal static partial class GarmentRemesh
{
    // Partition faces, not individual vertices. Only vertices incident to both
    // sides need a second copy. The original index order and submesh ranges stay intact.
    private static void CutGarment(object model, ModelGeometryData data, List<int> meshes, List<Vertex> vertices, bool lower, Dictionary<int, bool[]> activeFaces, TearLocation preferred, bool straight, bool[]? protectedShapes)
    {
        dynamic mdl = model;
        if (mdl.EnableEdgeGeometry || mdl.Lods[0].EdgeGeometrySize != 0 || mdl.VertexOffset[0] != 0 ||
           mdl.IndexOffset[0] != mdl.VertexBufferSize[0]) return;
        // A shape can span several meshes. Keep any range referenced by an
        // active or unresolved key, even when another key shares that range.
        var protect = new bool[data.ShapeMeshes.Length];
        if (protectedShapes == null || protectedShapes.Length != data.Shapes.Length)
            Array.Fill(protect, true);
        else
        {
            for (int i = 0; i < data.Shapes.Length; i++)
            {
                if (!protectedShapes[i]) continue;
                var shape = data.Shapes[i];
                Array.Fill(protect, true, shape.ShapeMeshStartIndex[0], shape.ShapeMeshCount[0]);
            }
        }

        var selected = Enum.GetValues<TearLocation>().Where(x => (preferred & x) != 0).ToArray();
        if (selected.Length > 1)
        {
            foreach (var location in selected)
                TryCut(model, data, meshes, vertices, activeFaces, protect, straight, lower, location, true);
            return;
        }
        // Retry only when no mesh was cut. A successful opening never gets a second seam.
        foreach (var location in new[] { preferred, TearLocation.Front, TearLocation.Left, TearLocation.Right, TearLocation.Back }.Distinct())
            if (TryCut(model, data, meshes, vertices, activeFaces, protect, straight, lower, location)) break;
    }

    private static bool TryCut(object model, ModelGeometryData data, List<int> meshes, List<Vertex> vertices,
        Dictionary<int, bool[]> activeFaces, bool[] protect, bool straight, bool lower, TearLocation location, bool multiple = false)
    {
        dynamic mdl = model;
        byte[] source = mdl.RemainingData;
        int indexStart = checked((int)mdl.IndexOffset[0]);
        using var expanded = new MemoryStream();
        expanded.Write(source, 0, indexStart);
        var byWeight = vertices.ToDictionary(v => v.W);
        // Side sign distinguishes the two lips. Magnitude encodes the plane and propagation direction.
        int lip = location switch
        {
            TearLocation.Left => 3,
            TearLocation.Right => 4,
            TearLocation.Back => lower ? 6 : 5,
            _ => lower ? 2 : 1
        };
        bool lateral = location is TearLocation.Left or TearLocation.Right;
        float Facing(Vector3 p) => location switch
        {
            TearLocation.Left => p.X,
            TearLocation.Right => -p.X,
            TearLocation.Back => -p.Z,
            _ => p.Z
        };
        // Exclude extended sleeves when estimating the side of the torso in bind pose.
        float limit = lower ? float.PositiveInfinity : .26f;
        float outer = lateral ? vertices.Select(v => Facing(v.Point)).Where(x => x <= limit).DefaultIfEmpty().Max() : 0;
        if (lateral && outer < .015f) return false;
        var rim = lateral ? vertices.Where(v => Facing(v.Point) >= outer * .75f && Facing(v.Point) <= limit)
            .Select(v => v.Point.Z).ToArray() : Array.Empty<float>();
        float middle = lateral && rim.Length > 0 ? (rim.Min() + rim.Max()) * .5f : 0;
        float Across(Vector3 p) => lateral ? p.Z - middle : p.X;
        foreach (int mi in meshes)
        {
            var mesh = data.Meshes[mi];
            var w = data.VertexDeclarations[mi].VertexElements.First(e => e.Usage == 1);
            var b = data.VertexDeclarations[mi].VertexElements.First(e => e.Usage == 2);
            // Earlier seams can move the streams and append vertices. Index ranges stay fixed.
            dynamic target = mdl.Meshes[mi];
            int[] current = { (int)target.VertexBufferOffset1, (int)target.VertexBufferOffset2, (int)target.VertexBufferOffset3 };
            int At(int v, int stream, int offset) => checked(current[stream] + v * mesh.VertexBufferStride[stream] + offset);
            Vertex? Get(int i) => byWeight.GetValueOrDefault(At(i, w.Stream, w.Offset));
            int start = checked(indexStart + (int)mesh.StartIndex * 2);
            int Id(int i) => BitConverter.ToUInt16(source, start + i * 2);
            var mask = new byte[(int)target.VertexCount];
            // Shape keys replace individual index entries. Preserve both the base
            // vertices and replacements used by protected shapes across all passes.
            var protectedVertices = new bool[mask.Length];
            for (int si = 0; si < data.ShapeMeshes.Length; si++)
            {
                if (!protect[si]) continue;
                var shape = data.ShapeMeshes[si];
                if (shape.MeshIndexOffset != mesh.StartIndex) continue;
                if ((ulong)shape.ShapeValueOffset + shape.ShapeValueCount > (ulong)data.ShapeValues.Length)
                    throw new InvalidDataException("Invalid garment shape range");
                for (uint j = 0; j < shape.ShapeValueCount; j++)
                {
                    var value = data.ShapeValues[shape.ShapeValueOffset + j];
                    if (value.BaseIndicesIndex >= mesh.IndexCount || value.ReplacingVertexIndex >= mesh.VertexCount)
                        throw new InvalidDataException("Invalid garment shape index");
                    protectedVertices[Id(value.BaseIndicesIndex)] = true;
                    protectedVertices[value.ReplacingVertexIndex] = true;
                }
            }
            var right = new List<int>();
            activeFaces.TryGetValue(mi, out var active);
            for (int i = 0; i < mesh.IndexCount; i += 3)
            {
                if (active != null && !active[i]) continue;
                var a = Get(Id(i)); var mid = Get(Id(i + 1)); var end = Get(Id(i + 2));
                if (a == null || mid == null || end == null) continue;
                var p = (a.Point + mid.Point + end.Point) / 3;
                if (lateral ? Facing(p) < outer * .55f || Facing(p) > limit : Facing(p) < .015f || Math.Abs(p.X) > .14f) continue;
                float offset = straight ? 0 : .004f * MathF.Sin(92 * p.Y);
                int side = Across(p) > offset ? 2 : 1;
                for (int k = i; k < i + 3; k++)
                {
                    if (protectedVertices[Id(k)]) continue;
                    mask[Id(k)] |= (byte)side;
                    if (side == 2) right.Add(k);
                }
            }
            var shared = Enumerable.Range(0, mask.Length).Where(i => mask[i] == 3 && Get(i)!.Side == 0 && Math.Abs(Across(Get(i)!.Point)) < .045f).ToArray();
            if (shared.Length < 3 || shared.Length + mask.Length > ushort.MaxValue ||
               shared.Max(i => Get(i)!.Point.Y) - shared.Min(i => Get(i)!.Point.Y) < .012f) continue;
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
                // Give each seam a narrow band of cloth so edge tension does not
                // pull it closed. Reserve corners for the nearest opening.
                if (multiple && !copy.ContainsKey(i) &&
                    (v.Side != 0 || Math.Abs(Across(v.Point)) > .07f ||
                     Math.Abs(Across(v.Point)) >= Facing(v.Point))) continue;
                if (mask[i] == 3 || (mask[i] != 0 && (lateral ? Facing(v.Point) > outer * .65f : Facing(v.Point) > .01f && Math.Abs(v.Point.X) < .115f)))
                    v.Side = mask[i] == 2 ? lip : -lip;
                if (copy.TryGetValue(i, out int j))
                {
                    v.Seam = true;
                    vertices.Add(new Vertex(W(j), B(j), v.Width, v.Host, v.Point, v.Table) { Side = lip, Seam = true });
                }
            }
        }
        if (expanded.Length == indexStart) return false;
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
        return true;
    }

    internal static float OpeningFraction(Control control, float time, float high, float low)
    {
        if (control.Side == 0) return default;
        float t = Math.Clamp((time - OpeningStart(control, high, low)) / .3f, 0, 1);
        return t * t * (3 - 2 * t);
    }

    // The seam runs open from one end to the other.
    private static float OpeningStart(Control control, float high, float low)
    {
        float phase = (high - control.Center.Y) / Math.Max(.05f, high - low);
        int kind = Math.Abs(control.Side);
        if (kind is 2 or 6) phase = 1 - phase;
        return phase * .42f;
    }

    // Even progress (0..1) of a control toward fully open, its wait for the seam to reach it included.
    internal static float OpeningProgress(Control control, float time, float high, float low) =>
        Math.Clamp(time / (OpeningStart(control, high, low) + .3f), 0, 1);

    // "Tear width" (Configuration.KoStripTearWidth): how far the lips are pulled apart, times the Normal opening.
    private static readonly float[] TearWidths = [.5f, 1, 1.5f, 2];
    internal static readonly string[] TearWidthLabels = ["Narrow", "Normal", "Wide", "Very wide"];
    internal static float TearWidth(int step) => TearWidths[Math.Clamp(step, 0, TearWidths.Length - 1)];

    // The lift off the body does not grow with the width: measured, it neither widens the gap nor keeps the lips
    // out of the skin (Tests/GearDropLifecycle, tear-width).
    internal static Vector3 Opening(Control control, float fraction, float width = 1)
    {
        if (control.Side == 0) return default;
        int kind = Math.Abs(control.Side);
        float spread = Math.Sign(control.Side) * .19f * width;
        var offset = kind switch
        {
            3 => new Vector3(.045f, 0, spread),
            4 => new Vector3(-.045f, 0, spread),
            5 or 6 => new Vector3(spread, 0, -.045f),
            _ => new Vector3(spread, 0, .045f)
        };
        return offset * fraction;
    }
}
