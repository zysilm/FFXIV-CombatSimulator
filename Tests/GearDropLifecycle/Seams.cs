using System.Numerics;
using AdvancedRagdoll;
using CombatSimulator.Animation;
internal static partial class Seams
{
    private static System.Reflection.MethodInfo? rawParser;

    internal static void Cloth(string file)
    {
        object?[] parameters = { File.ReadAllBytes(file), null };
        if (!(bool)RawParser().Invoke(null, parameters)!) throw new InvalidDataException(file);
        var data = new ModelGeometryData();
        foreach (var field in typeof(ModelGeometryData).GetFields())
            field.SetValue(data, parameters[1]!.GetType().GetField(field.Name)!.GetValue(parameters[1]));
        var (vertices, triangles) = Decode(data);
        var names = data.BoneNameOffsets.Select(o => RenderedGeometryDecoder.StringAt(data.Strings, o)).ToArray();
        Console.WriteLine($"{Path.GetFileName(file)} vertices={vertices.Count} faces={triangles.Count/3} bones={names.Length}");
        Console.WriteLine(string.Join(" ", names));
        Console.WriteLine(string.Join(" ", data.Meshes.Take(data.Lods[0].MeshCount).Select(m => $"mat{m.MaterialIndex}={m.VertexCount}")));
        var mobility = names.Select((_,i)=>i==0 ? .06f : 1f).ToArray();
        var cloth = new GarmentMeshConstraints(vertices,triangles,mobility);
        if (cloth.Count==0 || cloth.EdgeCount==0) throw new Exception("No cloth topology");
        float maxLag = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int frame=0;frame<120;frame++)
        {
            float t = Math.Min(1,frame/45f);
            var transform = Matrix4x4.CreateRotationZ(t*1.57f)*Matrix4x4.CreateTranslation(.8f*t+(frame>=90 ? 2 : 0),0,0);
            Array.Fill(cloth.Skin,transform);
            cloth.Advance(1f/60,[],float.NegativeInfinity);
            for (int i=0;i<names.Length;i++)
            {
                if (cloth.Skin[i]!=transform) throw new Exception("Slide input altered");
                float lag = cloth.Correction[i].Length();
                if (!(lag<.226f)) throw new Exception("Non-finite or stranded cloth");
                maxLag=Math.Max(maxLag,lag);
            }
        }
        if (!cloth.Correction.Any(v=>v.Y<-.001f)) throw new Exception("No gravity response");
        Console.WriteLine($"particles={cloth.Count} edges={cloth.EdgeCount} max correction={maxLag*1000:F1} mm {timer.Elapsed.TotalMilliseconds/120:F2} ms/frame");
        var center = vertices[triangles[0]].WorldPosition;
        var body = new GarmentMeshConstraints.Capsule(center-Vector3.UnitY,center+Vector3.UnitY,.16f);
        Array.Fill(cloth.Skin,Matrix4x4.Identity);
        var control = new GarmentMeshConstraints(vertices,triangles,mobility);
        Array.Fill(control.Skin,Matrix4x4.Identity);
        for (int i=0;i<20;i++)
        {
            cloth.Advance(1f/60,[body],float.NegativeInfinity);
            control.Advance(1f/60,[],float.NegativeInfinity);
        }
        if (!cloth.Correction.Where((v,i)=>Vector3.Distance(v,control.Correction[i])>.001f).Any())
            throw new Exception("No collision response");
    }

    // The production raw .mdl parser (Lumina's misreads version 6 bone tables), from a built plugin:
    // COMBATSIM_PLUGIN_DIR, never a bin/Release a running game hot-reloads. Loaded once.
    private static System.Reflection.MethodInfo RawParser()
    {
        if (rawParser != null) return rawParser;
        var pluginDirectory = Environment.GetEnvironmentVariable("COMBATSIM_PLUGIN_DIR")
            ?? throw new Exception("set COMBATSIM_PLUGIN_DIR to a CombatSimulator build output");
        var devDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher/addon/Hooks/dev");
        System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            foreach (var directory in new[] { pluginDirectory, devDirectory })
            {
                var file = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(file)) return System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(file);
            }
            return null;
        };
        var plugin = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(pluginDirectory, "CombatSimulator.dll"));
        return rawParser = plugin.GetType("CombatSimulator.Animation.RagdollController", true)!
            .GetMethod("TryReadModelGeometryData", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    }

    private static (List<RenderedGeometryVertex> Vertices, List<int> Triangles) Decode(ModelGeometryData data, Matrix4x4[]? skin = null, uint attributes = uint.MaxValue)
    {
        var vertices = new List<RenderedGeometryVertex>();
        var triangles = new List<int>();
        if (data.Lods.Length == 0) return (vertices, triangles);
        var identity = new Matrix4x4[Math.Max(1, data.BoneNameOffsets.Length)];
        Array.Fill(identity, Matrix4x4.Identity);
        var lod = data.Lods[0];
        for (var meshIndex = lod.MeshIndex; meshIndex < Math.Min(data.Meshes.Length, lod.MeshIndex + lod.MeshCount); meshIndex++)
        {
            var mesh = data.Meshes[meshIndex];
            if (mesh.BoneTableIndex >= data.BoneTables.Length) continue;
            var palette = data.BoneTables[mesh.BoneTableIndex].BoneIndex;
            var map = palette.Select(p => p < data.BoneNameOffsets.Length ? (int)p : -1).ToArray();
            RenderedGeometryDecoder.Append(data, 0, meshIndex, 0, attributes, new bool[data.Shapes.Length], map, skin ?? identity,
                null, Matrix4x4.Identity, vertices, triangles);
        }
        return (vertices, triangles);
    }
}
