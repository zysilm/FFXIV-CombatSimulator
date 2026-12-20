// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CombatSimulator.Animation;

internal static class GarmentModelCache
{
    internal record Entry(string File, int First, GarmentRemesh.Control[] Controls);
    private record Manifest(int First, GarmentRemesh.Control[] Controls, string Digest);
    private static readonly JsonSerializerOptions Options = new() { IncludeFields = true };
    private static readonly object Gate = new();

    internal static Entry? Get(string root, Type writer, byte[] source, string[] skeleton, HashSet<int> hidden,
        Func<byte[], ModelGeometryData?> parse, bool tear = false, bool lower = false, uint attributes = uint.MaxValue, TearLocation preferred = TearLocation.Front, bool straight = false, bool[]? protectedShapes = null)
    {
        if (source.Length is 0 or > 67108864) return null;
        string shapes = protectedShapes == null ? "all" : string.Concat(protectedShapes.Select(x => x ? '1' : '0'));
        string config = (tear ? $"v12|{preferred}|{straight}|{shapes}|" : "v5|") + attributes + "|" + lower + "|" + tear + "|" + writer.Module.ModuleVersionId + "|" + string.Join(",", hidden.Order()) + "|" + string.Join("|", skeleton);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(source);
        hash.AppendData(Encoding.UTF8.GetBytes(config));
        string key = Convert.ToHexString(hash.GetHashAndReset());
        string file = Path.Combine(root, key + ".mdl");
        string manifest = file + ".json";
        lock (Gate)
        {
            if (File.Exists(file) && File.Exists(manifest))
            {
                try
                {
                    var item = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifest), Options);
                    if (item is { First: > 0 and < 256, Controls.Length: >= 4 and <= 32 } &&
                        item.Controls.All(c => c != null && skeleton.Contains(c.Bone) && skeleton.Contains(c.Host)) &&
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) == item.Digest)
                        return new(file, item.First, item.Controls);
                }
                catch (JsonException) { }
            }
            var input = parse(source);
            if (input == null) return null;
            GarmentRemesh.Output? result = null;
            if (tear)
            {
                try { result = GarmentRemesh.Generate(writer, input, skeleton, hidden, true, lower, attributes, preferred, straight, protectedShapes); }
                catch (Exception) { result = null; }
            }
            result ??= GarmentRemesh.Generate(writer, input, skeleton, hidden, attributes: attributes);
            if (result == null) return null;
            var verified = parse(result.Bytes);
            if (verified == null || verified.BoneNameOffsets.Length != result.First + result.Controls.Length ||
                verified.Meshes.Length != input.Meshes.Length || verified.Submeshes.Length != input.Submeshes.Length ||
                verified.ShapeValues.Length != input.ShapeValues.Length) return null;
            for (int i = 0; i < result.Controls.Length; i++)
                if (RenderedGeometryDecoder.StringAt(verified.Strings, verified.BoneNameOffsets[result.First + i]) != result.Controls[i].Bone) return null;
            Directory.CreateDirectory(root);
            var info = new Manifest(result.First, result.Controls, Convert.ToHexString(SHA256.HashData(result.Bytes)));
            File.WriteAllBytes(file + ".tmp", result.Bytes);
            File.Move(file + ".tmp", file, true);
            File.WriteAllText(manifest + ".tmp", JsonSerializer.Serialize(info, Options));
            File.Move(manifest + ".tmp", manifest, true);
            return new(file, result.First, result.Controls);
        }
    }
}
