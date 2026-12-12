using System.Numerics;
using System.Reflection;
using Lumina;
using CombatSimulator.Animation;


internal static partial class Seams
{
    internal static void Remesh(string[] args)
    {
        if (args.Length < 3) throw new ArgumentException("cloth-remesh <Penumbra plugin directory> <models...>");
        using var game = new GameData(Environment.GetEnvironmentVariable("FFXIV_SQPACK") ?? @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        var skeleton = Skeleton.Read(game.GetFile("chara/human/c0201/skeleton/base/b0001/skl_c0201b0001.sklb")!.Data);
        var writer = Assembly.LoadFrom(Path.Combine(args[1], "Penumbra.GameData.dll")).GetType("Penumbra.GameData.Files.MdlFile", true)!;
        foreach (var path in args.Skip(2))
        {
            var data = ReadProbe(File.ReadAllBytes(path));
            if (GarmentRemesh.Generate(writer, data, [], new()) != null) throw new Exception("Missing skeleton accepted");
            var root = Path.Combine(Path.GetTempPath(), "CombatSimulator", "remesh-tests");
            var result = GarmentModelCache.Get(root, writer, data.Data, skeleton.Names, new(), ReadProbe) ?? throw new Exception("Unsupported model");
            var cached = GarmentModelCache.Get(root, writer, data.Data, skeleton.Names, new(), _ => throw new Exception("Cache miss"));
            if (cached == null || !cached.Controls.SequenceEqual(result.Controls)) throw new Exception("Invalid cache");
            var output = ReadProbe(File.ReadAllBytes(result.File));
            var (original, faces) = Decode(data);
            var (rest, indices) = Decode(output);
            if (!faces.SequenceEqual(indices) || rest.Count != original.Count ||
                rest.Where((v, i) => Vector3.DistanceSquared(v.WorldPosition, original[i].WorldPosition) > 1e-10f).Any())
                throw new InvalidDataException("Changed rest geometry");
            Console.Write($"{rest.Count} vertices, {output.BoneTables.Length} tables, ");
            var cloth = new GarmentMeshConstraints(rest, indices, Enumerable.Repeat(.6f, output.BoneNameOffsets.Length).ToArray(), result.First);
            Array.Fill(cloth.Skin, Matrix4x4.Identity);
            float peak = 0;
            for (int frame = 0; frame < 30; frame++)
            {
                cloth.Advance(1f / 60, [new(Vector3.UnitY, Vector3.UnitY * 1.4f, .18f)], 0);
                for (int b = result.First; b < cloth.Skin.Length; b++)
                {
                    var (center, angle) = cloth.Patch(b);
                    if (!(angle.Length() <= .15001f && float.IsFinite(center.LengthSquared()))) throw new Exception("Invalid rotation");
                    peak = Math.Max(peak, angle.Length());
                }
            }
            Console.Write($"rotation={peak:F3} ");
            CheckMotion(output, result.First, result.Controls.Select(x => x.Bone).ToArray(), skeleton);
        }
    }

    private static ModelGeometryData ReadProbe(byte[] bytes)
    {
        object?[] parameters = { bytes, null };
        if (!(bool)RawParser().Invoke(null, parameters)!) throw new InvalidDataException("Parser rejected model");
        var data = new ModelGeometryData();
        foreach (var f in typeof(ModelGeometryData).GetFields())
            f.SetValue(data, parameters[1]!.GetType().GetField(f.Name)!.GetValue(parameters[1]));
        return data;
    }
    private static void CheckMotion(ModelGeometryData data, int start, string[] spare, Skeleton skeleton)
    {
        var (rest, _) = Decode(data);
        var skin = Enumerable.Repeat(Matrix4x4.Identity, start + spare.Length).ToArray();
        int min = int.MaxValue, max = 0;
        for (int i = 0; i < spare.Length; i++)
        {
            var reference = skeleton.Model[skeleton.Index(spare[i])];
            if (!Matrix4x4.Invert(reference, out var inverse)) throw new InvalidDataException("Singular reference");
            skin[start + i] = inverse * reference * Matrix4x4.CreateTranslation(0, .16f, 0);
            var (posed, _) = Decode(data, skin);
            int moved = 0;
            float peak = 0;
            if (posed.Count != rest.Count) throw new InvalidDataException("Vertex count changed");
            for (int j = 0; j < rest.Count; j++)
            {
                var delta = posed[j].WorldPosition - rest[j].WorldPosition;
                float expected = .16f * rest[j].Influences.Where(x => x.BoneIndex == start + i).Sum(x => x.Weight);
                if (!(Vector3.Distance(delta, Vector3.UnitY * expected) < 1e-5f)) throw new InvalidDataException("Unexpected movement");
                if (delta.Y > .001f) moved++;
                peak = Math.Max(peak, delta.Y);
            }
            if (peak < .0399f) throw new InvalidDataException("No independent control point");
            min = Math.Min(min, moved);
            max = Math.Max(max, moved);
            skin[start + i] = Matrix4x4.Identity;
        }
        Console.WriteLine($"passed={spare.Length} peak=40mm moved>1mm per bone={min}..{max}");
    }
}
