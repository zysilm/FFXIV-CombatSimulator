// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using AdvancedRagdoll;
using CombatSimulator.Dev;

namespace CombatSimulator.Animation;

/// <summary>
/// Break apart: how a garment model's vertices are skinned to the wearer's skeleton (first LOD, every
/// mesh), for <see cref="GarmentBreak.PlanRegions"/>. Shared with the offline test.
/// </summary>
internal static class GarmentRegionWeights
{
    internal static List<GarmentBreak.VertexWeights> Read(ModelGeometryData data, IReadOnlyList<string> skeletonNames)
    {
        var result = new List<GarmentBreak.VertexWeights>();
        if (data.Lods.Length == 0) return result;

        var toSkeleton = new int[data.BoneNameOffsets.Length];
        var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < skeletonNames.Count; i++)
            if (skeletonNames[i] != null) indexOf.TryAdd(skeletonNames[i], i);
        for (var i = 0; i < toSkeleton.Length; i++)
            toSkeleton[i] = indexOf.TryGetValue(RenderedGeometryDecoder.StringAt(data.Strings, data.BoneNameOffsets[i]), out var bone)
                ? bone : -1;

        // The reference pose: every skin matrix is the identity.
        var identity = new Matrix4x4[Math.Max(1, data.BoneNameOffsets.Length)];
        Array.Fill(identity, Matrix4x4.Identity);
        var vertices = new List<RenderedGeometryVertex>();
        var triangles = new List<int>();
        var lod = data.Lods[0];
        for (var meshIndex = lod.MeshIndex; meshIndex < Math.Min(data.Meshes.Length, lod.MeshIndex + lod.MeshCount); meshIndex++)
        {
            var mesh = data.Meshes[meshIndex];
            if (mesh.BoneTableIndex >= data.BoneTables.Length) continue;
            var palette = data.BoneTables[mesh.BoneTableIndex].BoneIndex;
            var map = new int[palette.Length];
            for (var i = 0; i < palette.Length; i++)
                map[i] = palette[i] < data.BoneNameOffsets.Length ? palette[i] : -1;
            RenderedGeometryDecoder.Append(data, 0, meshIndex, 0, uint.MaxValue, new bool[data.Shapes.Length], map, identity,
                null, Matrix4x4.Identity, vertices, triangles);
        }

        foreach (var vertex in vertices)
        {
            var bones = new int[vertex.Influences.Length];
            var weights = new float[vertex.Influences.Length];
            for (var i = 0; i < bones.Length; i++)
            {
                var influence = vertex.Influences[i];
                bones[i] = influence.BoneIndex >= 0 && influence.BoneIndex < toSkeleton.Length ? toSkeleton[influence.BoneIndex] : -1;
                weights[i] = influence.Weight;
            }
            result.Add(new GarmentBreak.VertexWeights(bones, weights));
        }
        return result;
    }
}
