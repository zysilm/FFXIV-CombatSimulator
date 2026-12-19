using System.Numerics;
using CombatSimulator.Animation;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;

/// <summary>One collision triangle of a map, with the material the game tests and where it came from.</summary>
internal readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, ulong Material, string Source);

/// <summary>The collision of a map read from the game files: the streamed terrain meshes (collision/list.pcb) and the
/// collision of the background parts, boxes and shared groups placed by bg.lgb.</summary>
internal sealed unsafe class CollisionScene : GroundQuery.IRays
{
    public readonly List<Tri> Triangles = new();
    public int Skipped;
    private readonly Lumina.GameData game;
    private readonly Dictionary<string, List<(Vector3, Vector3, Vector3, ulong)>> meshes = new();
    private readonly Dictionary<(int, int), List<int>> cells = new();
    private const float Cell = 8f;

    public CollisionScene(Lumina.GameData game, string bg)
    {
        this.game = game;
        var root = "bg/" + bg[..bg.IndexOf("/level/", StringComparison.Ordinal)];
        var list = game.GetFile(root + "/collision/list.pcb")?.Data;
        if (list != null)
            fixed (byte* p = list)
            {
                var count = ((ColliderStreamed.FileHeader*)p)->NumMeshes;
                var entries = (ColliderStreamed.FileEntry*)(p + sizeof(ColliderStreamed.FileHeader));
                for (var i = 0; i < count; i++) Add($"{root}/collision/tr{entries[i].MeshId:d4}.pcb", Matrix4x4.Identity, 0, 0);
            }
        var lgb = game.GetFile<LgbFile>(root + "/level/bg.lgb");
        if (lgb != null)
            foreach (var layer in lgb.Layers) Walk(layer.InstanceObjects, Matrix4x4.Identity, 0);
        for (var i = 0; i < Triangles.Count; i++)
        {
            var t = Triangles[i];
            var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C)); var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
            for (var x = (int)MathF.Floor(lo.X / Cell); x <= (int)MathF.Floor(hi.X / Cell) && hi.X - lo.X < 20000; x++)
            for (var z = (int)MathF.Floor(lo.Z / Cell); z <= (int)MathF.Floor(hi.Z / Cell) && hi.Z - lo.Z < 20000; z++)
            {
                if (!cells.TryGetValue((x, z), out var c)) cells[(x, z)] = c = new();
                c.Add(i);
            }
        }
    }

    private static Matrix4x4 World(Lumina.Data.Parsing.Common.Transformation t)
        => Matrix4x4.CreateScale(t.Scale.X, t.Scale.Y, t.Scale.Z) * Matrix4x4.CreateRotationX(t.Rotation.X) *
           Matrix4x4.CreateRotationY(t.Rotation.Y) * Matrix4x4.CreateRotationZ(t.Rotation.Z) *
           Matrix4x4.CreateTranslation(t.Translation.X, t.Translation.Y, t.Translation.Z);

    private void Walk(IEnumerable<LayerCommon.InstanceObject> objects, Matrix4x4 parent, int depth)
    {
        if (depth > 8) return;
        foreach (var o in objects)
        {
            var world = World(o.Transform) * parent;
            switch (o.Object)
            {
                case LayerCommon.BGInstanceObject part when !string.IsNullOrEmpty(part.CollisionAssetPath):
                    Add(part.CollisionAssetPath, world, part.Attribute, part.AttributeMask);
                    break;
                case LayerCommon.CollisionBoxInstanceObject box:
                    if (!string.IsNullOrEmpty(box.CollisionAssetPath)) Add(box.CollisionAssetPath, world, box.Attribute, box.AttributeMask);
                    else if (box.ParentData.TriggerBoxShape == TriggerBoxShape.TriggerBoxShapeBox) AddBox(world, box.Attribute);
                    else Skipped++;
                    break;
                case LayerCommon.SharedGroupInstanceObject group when !string.IsNullOrEmpty(group.AssetPath):
                    SgbFile? sgb = null;
                    try { sgb = game.GetFile<SgbFile>(group.AssetPath); } catch { Skipped++; }
                    if (sgb?.LayerGroups == null) break;
                    foreach (var g in sgb.LayerGroups) foreach (var l in g.Layers) Walk(l.InstanceObjects, world, depth + 1);
                    break;
            }
        }
    }

    private void AddBox(Matrix4x4 w, ulong material)
    {
        Vector3 P(int i) => Vector3.Transform(new((i & 1) != 0 ? 1 : -1, (i & 2) != 0 ? 1 : -1, (i & 4) != 0 ? 1 : -1), w);
        foreach (var (a, b, c) in new[] { (0,4,6),(0,6,2),(1,3,7),(1,7,5),(0,1,5),(0,5,4),(2,6,7),(2,7,3),(0,2,3),(0,3,1),(4,5,7),(4,7,6) })
            Triangles.Add(new(P(a), P(b), P(c), material, "box"));
    }

    private void Add(string path, Matrix4x4 world, ulong value, ulong mask)
    {
        if (!meshes.TryGetValue(path, out var mesh))
        {
            meshes[path] = mesh = new();
            var data = game.GetFile(path)?.Data;
            if (data == null) Skipped++;
            else fixed (byte* p = data) Node((MeshPCB.FileNode*)(p + sizeof(MeshPCB.FileHeader)), mesh, 0);
        }
        foreach (var (a, b, c, m) in mesh)
            Triangles.Add(new(Vector3.Transform(a, world), Vector3.Transform(b, world), Vector3.Transform(c, world),
                mask == 0 ? m : (m & ~mask) | value, path));
    }

    private static void Node(MeshPCB.FileNode* n, List<(Vector3, Vector3, Vector3, ulong)> mesh, int depth)
    {
        if (n == null || depth > 64) return;
        for (var i = 0; i < n->NumPrims; i++)
        {
            var q = n->PrimitivesPtr[i];
            mesh.Add((n->Vertex(q.V1), n->Vertex(q.V2), n->Vertex(q.V3), q.Material));
        }
        Node(n->Child1, mesh, depth + 1);
        Node(n->Child2, mesh, depth + 1);
    }

    /// <summary>Rays cast so far.</summary>
    public int Rays;

    /// <summary>The game's material ray, for rays straight down (the only ones the ground queries cast).</summary>
    public bool Cast(Vector3 origin, Vector3 direction, float maxDistance, ulong mask, ulong value, out RaycastHit hit)
    {
        if (direction != -Vector3.UnitY) throw new ArgumentException("only straight down");
        Rays++;
        hit = default;
        foreach (var (y, t) in Column(origin.X, origin.Z))
        {
            if (y > origin.Y || (t.Material & mask) != value) continue;
            if (origin.Y - y > maxDistance) return false;
            hit.Point = new Vector3(origin.X, y, origin.Z);
            hit.Distance = origin.Y - y;
            hit.Material = t.Material;
            hit.V1 = t.A; hit.V2 = t.B; hit.V3 = t.C;
            var n = Vector3.Normalize(Vector3.Cross(t.B - t.A, t.C - t.A));
            hit.Normal = n.Y < 0f ? -n : n;
            return true;
        }
        return false;
    }

    /// <summary>Everything a vertical line meets, from the top down.</summary>
    public List<(float Y, Tri Tri)> Column(float x, float z)
    {
        var found = new List<(float, Tri)>();
        if (!cells.TryGetValue(((int)MathF.Floor(x / Cell), (int)MathF.Floor(z / Cell)), out var c)) return found;
        foreach (var i in c)
        {
            var t = Triangles[i];
            var d = (t.B.Z - t.C.Z) * (t.A.X - t.C.X) + (t.C.X - t.B.X) * (t.A.Z - t.C.Z);
            if (MathF.Abs(d) < 1e-9f) continue;
            var u = ((t.B.Z - t.C.Z) * (x - t.C.X) + (t.C.X - t.B.X) * (z - t.C.Z)) / d;
            var v = ((t.C.Z - t.A.Z) * (x - t.C.X) + (t.A.X - t.C.X) * (z - t.C.Z)) / d;
            if (u < 0 || v < 0 || u + v > 1) continue;
            found.Add((u * t.A.Y + v * t.B.Y + (1 - u - v) * t.C.Y, t));
        }
        found.Sort((a, b) => b.Item1.CompareTo(a.Item1));
        return found;
    }
}
