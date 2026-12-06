using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// Every dropdown shot side by side, under Default and under Zoom follow (docs/DEATH_SHOTS.md §4): over the recordings
/// (every trajectory × 16 start cameras: 8 azimuths × far 5 m / near 2.2 m, no input), split into a lying body at rest
/// and a body in motion. Per shot: distance (eye to look-at), the eye above the ground, the eye's elevation about the
/// look-at point, the shot's own lens and the lens handed out, the head top to the knees and the head top to the feet as
/// a part of the frame's height, and the frames with the head top / both knees / both feet in the picture. Then, under
/// Zoom follow on a lying body at rest, the same by where the camera stands about the body's long axis (0° = beyond
/// the head, 90° = side on, 180° = beyond the feet): how the lens and the fill change as the player orbits.
///   dotnet run -c Release -- compare
/// </summary>
internal static class Compare
{
    private const float Deg = MathF.PI / 180f;
    private static readonly int[] Bins = { 0, 45, 90, 135, 180 };

    private sealed class Acc
    {
        public readonly List<float> Distance = new(), Height = new(), Elevation = new(), Own = new(), Lens = new(), Knees = new(), Feet = new();
        public long Frames, Head, KneesIn, FeetIn;

        public void Add(Acc o)
        {
            Distance.AddRange(o.Distance); Height.AddRange(o.Height); Elevation.AddRange(o.Elevation); Own.AddRange(o.Own); Lens.AddRange(o.Lens);
            Knees.AddRange(o.Knees); Feet.AddRange(o.Feet);
            Frames += o.Frames; Head += o.Head; KneesIn += o.KneesIn; FeetIn += o.FeetIn;
        }
    }

    public static int Run(List<Trajectory> all)
    {
        var usable = all.Where(t => t.Humanoid && t.Frames.Length >= 2).ToList();
        var profiles = DeathShotProfiles.Choices;
        // (profile, zoom follow?, phase 0 = lying at rest / 1 = moving, or 2 + bin = Zoom follow lying at rest by orbit bin)
        var bag = new ConcurrentBag<(int P, bool Z, int Phase, Acc A)>();
        Parallel.ForEach(usable, t =>
        {
            var world = new RecordedWorld(t);
            int kl = t.BoneIndex("j_asi_b_l"), kr = t.BoneIndex("j_asi_b_r");
            if (kl < 0 || kr < 0) return;
            for (var pi = 0; pi < profiles.Length; pi++)
            foreach (var zoom in new[] { false, true })
            {
                var accs = new Acc[2 + Bins.Length];
                for (var a = 0; a < accs.Length; a++) accs[a] = new Acc();
                for (var k = 0; k < 16; k++)
                {
                    var start = k < 8 ? StartCamera.For(t, k) : StartCamera.Near(t, k - 8);
                    var cams = Runners.New(t, world, start, profiles[pi], out var scale, follow: zoom, zoom: zoom);
                    for (var i = 0; i < cams.Length; i++)
                    {
                        var c = cams[i];
                        var f = t.Frames[i];
                        var p = t.Points(f.Runtime);
                        var lying = c.Pose is PoseClass.Supine or PoseClass.Prone or PoseClass.Side;
                        int phase = c.Holding ? (lying ? 0 : -1) : 1;
                        if (phase < 0) continue;
                        Take(accs[phase], world, c, p, f.Runtime[kl], f.Runtime[kr], scale);
                        if (phase == 0 && zoom)
                        {
                            var along = p.Head - p.FeetMid;
                            var toEye = c.Eye - p.Hips;
                            along.Y = 0f;
                            toEye.Y = 0f;
                            if (along.LengthSquared() < 1e-4f || toEye.LengthSquared() < 1e-4f) continue;
                            var angle = MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(along), Vector3.Normalize(toEye)), -1f, 1f)) / Deg;
                            Take(accs[2 + (int)MathF.Round(angle / 45f)], world, c, p, f.Runtime[kl], f.Runtime[kr], scale);
                        }
                    }
                }
                for (var a = 0; a < accs.Length; a++) bag.Add((pi, zoom, a, accs[a]));
            }
        });

        var inv = CultureInfo.InvariantCulture;
        Acc Sum(int pi, bool z, int phase)
        {
            var s = new Acc();
            foreach (var x in bag.Where(x => x.P == pi && x.Z == z && x.Phase == phase)) s.Add(x.A);
            return s;
        }
        string M(List<float> v, string f = "F2") => v.Count == 0 ? "-" : v.Average().ToString(f, inv);
        string R(List<float> v, string f = "F2") => v.Count == 0 ? "-" : $"{Stats.P(v, .1f).ToString(f, inv)}–{Stats.P(v, .9f).ToString(f, inv)}";
        string Pc(long n, long d) => d == 0 ? "-" : (100.0 * n / d).ToString("F1", inv);

        Console.WriteLine($"every dropdown shot over the recordings: {usable.Count} trajectories × 16 start cameras (8 azimuths × far 5 m / near 2.2 m), no input");
        Console.WriteLine("dist = eye to look-at (m); eye = above the ground under it (m); elev = the eye about the look-at (°, + = above); own / lens = the shot's lens / the lens handed out (vertical FoV °);");
        Console.WriteLine("H→K / H→F = head top to the knees / to the feet, vertical, as a part of the frame's height; in % = frames with the head top / both knees / both feet in the picture");
        foreach (var (phase, title) in new[] { (0, "lying, at rest"), (1, "in motion") })
        foreach (var z in new[] { false, true })
        {
            Console.WriteLine($"-- {(z ? "Zoom follow" : "Default")}, {title}");
            Console.WriteLine($"   {"shot",-22} {"dist mean (p10–p90)",-21} {"eye mean (p10–p90)",-20} {"elev mean",9} {"own",5} {"lens mean (p10–p90)",-21} {"H→K",5} {"H→F",5} {"in % head/knees/feet",-20}");
            for (var pi = 0; pi < profiles.Length; pi++)
            {
                var a = Sum(pi, z, phase);
                Console.WriteLine($"   {DeathShotProfiles.Label(profiles[pi]),-22} {M(a.Distance) + " (" + R(a.Distance) + ")",-21} {M(a.Height) + " (" + R(a.Height) + ")",-20} {M(a.Elevation, "F1"),9} {M(a.Own, "F1"),5} " +
                                  $"{M(a.Lens, "F1") + " (" + R(a.Lens, "F1") + ")",-21} {M(a.Knees),5} {M(a.Feet),5} {Pc(a.Head, a.Frames) + "/" + Pc(a.KneesIn, a.Frames) + "/" + Pc(a.FeetIn, a.Frames),-20}");
            }
        }
        Console.WriteLine("-- Zoom follow, lying at rest, by where the camera stands about the body's long axis (0° beyond the head, 90° side on, 180° beyond the feet; ±22.5°):");
        Console.WriteLine("   lens mean ° / H→K / H→F / dist m / eye m");
        Console.WriteLine($"   {"shot",-22} " + string.Join(" ", Bins.Select(b => $"{b + "°",-30}")));
        for (var pi = 0; pi < profiles.Length; pi++)
        {
            var cells = Bins.Select((_, bi) =>
            {
                var a = Sum(pi, true, 2 + bi);
                return a.Frames == 0 ? "-" : $"{M(a.Lens, "F1")}/{M(a.Knees)}/{M(a.Feet)}/{M(a.Distance)}/{M(a.Height)}";
            });
            Console.WriteLine($"   {DeathShotProfiles.Label(profiles[pi]),-22} " + string.Join(" ", cells.Select(c => $"{c,-30}")));
        }
        return 0;
    }

    private static void Take(Acc a, RecordedWorld world, in Cam c, in BodyPoints p, Vector3 kneeL, Vector3 kneeR, float scale)
    {
        var away = c.Eye - c.LookAt;
        var reach = MathF.Max(1e-4f, away.Length());
        var ground = world.GroundBelow(c.Eye + new Vector3(0f, DeathShotSolver.GroundRayLift, 0f)) ?? world.FieldHeight(c.Eye.X, c.Eye.Z);
        a.Frames++;
        a.Distance.Add(reach);
        a.Height.Add(c.Eye.Y - ground);
        a.Elevation.Add(MathF.Asin(Math.Clamp(away.Y / reach, -1f, 1f)) / Deg);
        a.Own.Add(c.OwnFov / Deg);
        a.Lens.Add(c.Fov / Deg);
        var fwd = Vector3.Normalize(-away);
        DynamicCameraSolver.BasisFromForward(fwd, out var right, out var up);
        var tanV = MathF.Tan(c.Fov * 0.5f);
        var tanH = tanV * Runners.Aspect;
        var eye = c.Eye;
        (float X, float Y, bool Front) Ndc(Vector3 q)
        {
            var v = q - eye;
            var zz = Vector3.Dot(v, fwd);
            return zz < 0.05f ? (0f, 0f, false) : (Vector3.Dot(v, right) / (zz * tanH), Vector3.Dot(v, up) / (zz * tanV), true);
        }
        bool In(Vector3 q) => Ndc(q) is var n && n.Front && MathF.Abs(n.X) <= 1f && MathF.Abs(n.Y) <= 1f;
        float Span(params Vector3[] q)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var x in q)
            {
                var n = Ndc(x);
                if (!n.Front) return float.NaN;
                lo = MathF.Min(lo, n.Y);
                hi = MathF.Max(hi, n.Y);
            }
            return (hi - lo) * 0.5f;
        }
        var head = DeathShotZoom.HeadTopOf(p, scale);
        if (In(head)) a.Head++;
        if (In(kneeL) && In(kneeR)) a.KneesIn++;
        if (In(p.FootL) && In(p.FootR)) a.FeetIn++;
        var k = Span(head, kneeL, kneeR);
        var f = Span(head, p.FootL, p.FootR);
        if (float.IsFinite(k)) a.Knees.Add(k);
        if (float.IsFinite(f)) a.Feet.Add(f);
    }
}
