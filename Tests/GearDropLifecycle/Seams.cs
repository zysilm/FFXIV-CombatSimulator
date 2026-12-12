using System.Numerics;
using AdvancedRagdoll;
using CombatSimulator.Animation;
internal static partial class Seams
{
    private static System.Reflection.MethodInfo? rawParser;

    internal static void BodyContact()
    {
        RenderedGeometryVertex Body(Vector3 p) => new(p,[new(0,.5f,p),new(1,.5f,p)],1);
        var surface = new GarmentBodySurface([Body(new(-1,-1,0)),Body(new(1,-1,0)),Body(new(0,1,0))],[0,1,2]);
        if (!surface.Update([Matrix4x4.Identity,Matrix4x4.CreateTranslation(0,0,.02f)]) ||
            !surface.Nearest(Vector3.Zero,out var hit) || Math.Abs(hit.Depth(Vector3.Zero)-.013f)>.0001f ||
            surface.Nearest(Vector3.UnitZ,out _)) throw new Exception("Skin contact mismatch");
        var vertices = new List<RenderedGeometryVertex>();
        foreach (int side in new[] {1,2})
            foreach (var p in new[] {Vector3.Zero,.04f*Vector3.UnitX,.04f*Vector3.UnitY})
                vertices.Add(new(p,[new(0,.75f,p),new(side,.25f,p)],1));
        var cloth = new GarmentMeshConstraints(vertices,[0,1,2,3,4,5],[.06f,1,1],1,
            [new("left","host",default,1),new("right","host",default,-1)]);
        Array.Fill(cloth.Skin,Matrix4x4.Identity);
        cloth.Advance(1f/60,[],float.NegativeInfinity,surface);
        if (cloth.Correction[1].Z < .0129f) throw new Exception("No surface response");
        cloth.Skin[2] = Matrix4x4.CreateTranslation(0,0,.08f);
        cloth.CheckSeams(surface);
        if (cloth.SeamCorrection[0]!=default || cloth.SeamCorrection[2]!=default ||
            Math.Abs(cloth.SeamCorrection[1].Z*.25f-.013f)>.0001f) throw new Exception("Seam correction mismatch");
        if (!surface.Update([Matrix4x4.Identity,Matrix4x4.CreateTranslation(0,0,.022f)]) ||
            !surface.Contact(Vector3.Zero,ref hit,false) || Math.Abs(hit.Depth(Vector3.Zero)-.014f)>.0001f)
            throw new Exception("Stale contact plane");
        if (surface.Update([Matrix4x4.Identity])) throw new Exception("Invalid skin accepted");
    }

    internal static void BodyModel(string file)
    {
        var data = ReadProbe(File.ReadAllBytes(file));
        var (vertices,ids) = Decode(data);
        var surface = new GarmentBodySurface(vertices.ToArray(),ids.ToArray());
        var skin = Enumerable.Repeat(Matrix4x4.Identity,data.BoneNameOffsets.Length).ToArray();
        foreach (bool cached in new[] { false, true })
        {
            var planes = new GarmentBodySurface.Plane[1000];
            var timer = System.Diagnostics.Stopwatch.StartNew();
            int hits=0;
            for (int frame=0;frame<65;frame++)
            {
                if (frame==5) timer.Restart();
                Array.Fill(skin,Matrix4x4.CreateTranslation(frame*.0001f,0,0));
                if (!surface.Update(skin)) throw new Exception("Invalid body pose");
                for (int i=0;i<1000;i++)
                {
                    var point = vertices[ids[i*ids.Count/1000]].WorldPosition + Vector3.UnitX*(frame*.0001f);
                    if (!surface.Contact(point,ref planes[i],!cached || ((i+frame)&15)==0) || Math.Abs(planes[i].Depth(point)-.003f)>.0001f)
                        throw new Exception("Body refit mismatch");
                    hits++;
                }
            }
            Console.WriteLine($"body cached={cached} triangles={surface.FaceCount} hits={hits} refit + 1000 queries={timer.Elapsed.TotalMilliseconds/60:F2} ms");
        }
    }

    internal static void TornCloth()
    {
        GarmentRemesh.Control[] controls = [new("patch","host",Vector3.Zero,1)];
        var vertices = new List<RenderedGeometryVertex>();
        foreach (var p in new[] { Vector3.Zero, Vector3.UnitZ*.06f, Vector3.UnitX*.06f })
            vertices.Add(new(p, [new(0,191f/255,p),new(1,64f/255,p)], 1));
        var cloth = new GarmentMeshConstraints(vertices,[0,1,2],[.06f,1],1,controls);
        Vector3 Tick(float time, float dt, float shift, float ground, bool contact = false)
        {
            Array.Fill(cloth.Skin,Matrix4x4.CreateTranslation(shift,0,0));
            cloth.OpenSeam(controls,time,0,0);
            var cap = new GarmentMeshConstraints.Capsule(new(.09f,-1,0),new(.09f,1,0),.09f);
            cloth.Advance(dt,contact ? [cap] : [],ground);
            return cloth.Correction[1];
        }
        for (int i=0;i<120;i++) Tick(0,1f/60,0,-1);
        float closed = cloth.Correction[1].Y;
        for (int i=0;i<180;i++) Tick(i/60f,1f/60,0,-1);
        var open = cloth.Correction[1];
        if (!(open.Y < closed-.015f && open.Y > -.08f)) throw new Exception($"Sag {closed} -> {open.Y}");
        for (int i=0;i<120;i++) Tick(3,1f/60,.1f,-.012f);
        var settled = cloth.Correction[1];
        if (!(Math.Abs(settled.X)<.001f && settled.Y>=-.0121f)) throw new Exception("Lost attachment or floor");
        for (int i=0;i<120;i++)
            if (!(Vector3.Distance(Tick(3,i%2==0 ? .010f : .021f,.1f,-.012f), settled)<.0001f))
                throw new Exception($"Contact jitter {settled} -> {cloth.Correction[1]}");
        for (int i=0;i<240;i++) Tick(3,1f/60,.1f,-1,true);
        var supported = cloth.Correction[1];
        if (!(supported.X > .005f)) throw new Exception("Missing body response");
        for (int i=0;i<120;i++)
            if (!(Vector3.Distance(Tick(3,i%2==0 ? .010f : .021f,.1f,-1,true),supported)<.0001f))
                throw new Exception($"Capsule drift {supported} -> {cloth.Correction[1]}");
        Console.WriteLine($"Sag mm: closed={-closed*1000:F1} open={-open.Y*1000:F1} supported={-settled.Y*1000:F1}");
    }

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

    private static (List<RenderedGeometryVertex> Vertices, List<int> Triangles) Decode(ModelGeometryData data, Matrix4x4[]? skin = null, uint attributes = uint.MaxValue, int shape = -1)
    {
        var vertices = new List<RenderedGeometryVertex>();
        var triangles = new List<int>();
        if (data.Lods.Length == 0) return (vertices, triangles);
        var identity = new Matrix4x4[Math.Max(1, data.BoneNameOffsets.Length)];
        Array.Fill(identity, Matrix4x4.Identity);
        var activeShapes = new bool[data.Shapes.Length];
        if (shape >= 0) activeShapes[shape] = true;
        var lod = data.Lods[0];
        for (var meshIndex = lod.MeshIndex; meshIndex < Math.Min(data.Meshes.Length, lod.MeshIndex + lod.MeshCount); meshIndex++)
        {
            var mesh = data.Meshes[meshIndex];
            if (mesh.BoneTableIndex >= data.BoneTables.Length) continue;
            var palette = data.BoneTables[mesh.BoneTableIndex].BoneIndex;
            var map = palette.Select(p => p < data.BoneNameOffsets.Length ? (int)p : -1).ToArray();
            RenderedGeometryDecoder.Append(data, 0, meshIndex, 0, attributes, activeShapes, map, skin ?? identity,
                null, Matrix4x4.Identity, vertices, triangles);
        }
        return (vertices, triangles);
    }
}
