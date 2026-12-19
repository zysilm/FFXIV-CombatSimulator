using System.Numerics;
using AdvancedRagdoll;
using CombatSimulator.Animation;
using Sample = AdvancedRagdoll.StructuralMeshFitter.Sample;

/// <summary>
/// The soft tissue in front of the trunk hull, flattened by the ground as the ragdoll flattens it
/// (the library's SoftFlattening places the bones; here they carry the skin).
/// </summary>
internal sealed class SoftSkin
{
    private sealed record Bone(Vector3 Position, Quaternion Rotation, int Pad);

    public readonly string Trunk;
    private readonly float give;
    private readonly float hullFront;      // along the body's forward axis, reference pose
    private readonly Vector3[] pivots;     // the tissue's root bones
    private readonly Vector3 center;
    private readonly Vector3[][] hull;     // for each root, the hull's corners in front on its side
    private readonly Dictionary<string, Bone> bones = new();
    private readonly Dictionary<Vector3, List<(Bone Bone, float Weight)>> weights = new();

    private static Vector3 Forward => StructuralMeshSampler.SoftTissue.Forward;

    private SoftSkin(string trunk, float give, Volume volume, Skeleton skeleton, StructuralMeshSampler.SoftTissue soft,
        Dictionary<string, List<Sample>> samples)
    {
        (Trunk, this.give, this.hullFront) = (trunk, give, volume.Support(Forward));
        pivots = soft.Bones.Values.Where(b => b.Trunk == trunk).Select(b => b.Pivot).Distinct().ToArray();
        center = pivots.Aggregate(Vector3.Zero, (a, b) => a + b) / pivots.Length;
        hull = pivots.Select(pivot => volume.Hull!.Select(p => volume.Center + Vector3.Transform(p, volume.Rotation))
            .Where(p => Vector3.Dot(p - center, Forward) > 0f && (p.X - center.X) * (pivot.X - center.X) >= 0f).ToArray()).ToArray();
        foreach (var (name, (on, pivot)) in soft.Bones)
        {
            if (on != trunk || !samples.TryGetValue(name, out var list)) continue;
            var model = skeleton.Model[skeleton.Index(name)];
            Matrix4x4.Decompose(model, out _, out var rotation, out _);
            var bone = bones[name] = new Bone(model.Translation, rotation, Array.IndexOf(pivots, pivot));
            // A mesh stores one vertex once for every triangle group that uses it: one entry of a bone each.
            foreach (var group in list.GroupBy(s => s.Position))
            {
                if (!weights.TryGetValue(group.Key, out var entry)) weights[group.Key] = entry = new();
                entry.Add((bone, group.First().Influence));
            }
        }
    }

    /// <summary>Null when the body has no soft tissue worth flattening.</summary>
    public static SoftSkin? Create(Dictionary<string, StructuralMeshFitter.Fit> fits, List<Volume> volumes, Skeleton skeleton,
        StructuralMeshSampler.SoftTissue soft, Dictionary<string, List<Sample>> samples)
    {
        foreach (var (trunk, fit) in fits)
            if (fit.SoftGive > 0.005f)
                return new SoftSkin(trunk, fit.SoftGive, volumes.First(v => v.Bone == trunk), skeleton, soft, samples);
        return null;
    }

    /// <summary>Skin that mostly moves with the tissue.</summary>
    public IEnumerable<Vector3> Surface => weights.Where(w => w.Value.Sum(b => b.Weight) >= 0.3f).Select(w => w.Key);

    /// <summary>How hard the settled trunk presses the tissue on each side, and the ground's normal in the reference pose's space.</summary>
    /// <param name="world">Reference pose to world, as the trunk has carried it; the ground is y = 0.</param>
    public (float[] Press, Vector3 Normal) Pressed(Func<Vector3, Vector3> world)
    {
        var origin = world(Vector3.Zero);
        var normal = new Vector3((world(Vector3.UnitX) - origin).Y, (world(Vector3.UnitY) - origin).Y, (world(Vector3.UnitZ) - origin).Y);
        var facing = -Vector3.Dot(Forward, normal);
        return (hull.Select(side => side.Length == 0 ? 0f : SoftFlattening.Press(side.Min(p => world(p).Y), give, facing)).ToArray(), normal);
    }

    /// <summary>Where a skin point lies (reference pose) once the tissue under it is pressed.</summary>
    public Vector3 Flatten(Vector3 point, float[] press, Vector3 normal)
    {
        if (!weights.TryGetValue(point, out var carried)) return point;
        var moved = point;
        foreach (var (bone, weight) in carried)
        {
            var pivot = pivots[bone.Pad];
            var frame = SoftFlattening.Frame.Make(normal, Vector3.Cross(Vector3.UnitY, Forward), center with { Y = pivot.Y },
                pivot + Forward * (hullFront - Vector3.Dot(pivot, Forward)));
            var (position, rotation, scale) = SoftFlattening.Place(bone.Position, bone.Rotation, frame, press[bone.Pad]);
            var local = Vector3.Transform(point - bone.Position, Quaternion.Inverse(bone.Rotation));
            moved += weight * (position + Vector3.Transform(scale * local, rotation) - point);
        }
        return moved;
    }

    /// <summary>Growth of the tissue's width, and the most its skin is stretched between two
    /// neighbouring points (1 = not at all): a seam torn where the tissue meets the trunk would show there.</summary>
    public (float Width, float Stretch, Vector3 At) Shape(float[] press, Vector3 normal)
    {
        var surface = Surface.ToArray();
        var width = Width(surface.Select(p => Flatten(p, press, normal))) / Width(surface) - 1f;
        var cells = weights.Keys.GroupBy(p => Cell(p)).ToDictionary(g => g.Key, g => g.ToArray());
        var stretches = new List<(float Stretch, Vector3 At)>();
        foreach (var p in weights.Keys)
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            for (var z = -1; z <= 1; z++)
                if (cells.TryGetValue(Cell(p) + new Vector3(x, y, z), out var near))
                    foreach (var q in near)
                    {
                        var apart = Vector3.Distance(p, q);
                        if (apart is < 0.004f or > 0.01f) continue;
                        stretches.Add((Vector3.Distance(Flatten(p, press, normal), Flatten(q, press, normal)) / apart, p));
                    }
        // Not the very largest: a model keeps alternative parts on top of each other, weighted differently.
        stretches.Sort((a, b) => a.Stretch.CompareTo(b.Stretch));
        if (stretches.Count == 0) return (width, 1f, default);
        var (stretch, at) = stretches[(int)(stretches.Count * 0.995f)];
        return (width, stretch, at);
    }

    private static float Width(IEnumerable<Vector3> points)
    {
        var x = points.Select(p => p.X).ToArray();
        return x.Max() - x.Min();
    }

    private static Vector3 Cell(Vector3 p) => new(MathF.Floor(p.X * 100f), MathF.Floor(p.Y * 100f), MathF.Floor(p.Z * 100f));
}
