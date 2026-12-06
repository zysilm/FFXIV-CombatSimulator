using System.Collections.Concurrent;
using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// How far the Focused transitions pull the camera back at the death (docs/DEATH_SHOTS.md §5.2, "retreat"): the
/// duel camera may be close (the Distance slider at its closest: about 2.2 m) or farther (3.4 m; the recordings' game
/// camera 5 m), and the falls differ (in place, forward, backward, knocked away). Per case: the most the eye goes
/// back (its distance from the look-at, the most while the fall is framed less the camera's at the death), the frames
/// of the fall with the whole body in the picture, the farthest reach (1 = the frame's edge) and the cuts.
///   dotnet run -c Release -- retreat              synthetic falls + the recordings from a near and a far start
/// </summary>
internal static partial class Transitions
{
    /// <summary>In place: the knees give and the body sinks into a heap in 0.5 s, then tips onto its side in 0.6 s.</summary>
    private static Func<float, Body> Crumple() => t =>
    {
        var stand = StandingBody();
        var heap = Map(stand, v => new Vector3(v.X * 1.15f, 0.08f + v.Y * 0.45f, v.Z + (v.Y < 0.6f ? 0.15f : 0f)));
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 80f * Deg);
        var pivot = new Vector3(0.15f, 0.08f, 0f);
        var side = Map(heap, v => pivot + Vector3.Transform(v - pivot, q));
        side = Map(side, v => new Vector3(v.X, MathF.Max(v.Y, 0.08f), v.Z));
        return t < 0.5f ? Lerp(stand, heap, DeathShotMath.SmoothStep(t / 0.5f)) : Lerp(heap, side, DeathShotMath.SmoothStep((t - 0.5f) / 0.6f));
    };

    /// <summary>Knocked away: thrown 3 m backward in a 0.6 m arc over 0.9 s, turning onto the back, then sliding 0.3 m.</summary>
    private static Func<float, Body> KnockedBack() => t =>
    {
        var s = Math.Clamp(t / 0.9f, 0f, 1f);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -85f * Deg * DeathShotMath.SmoothStep(s));
        var slide = Math.Clamp((t - 0.9f) / 0.4f, 0f, 1f);
        var z = -3f * (1f - (1f - s) * (1f - s)) - 0.3f * (1f - (1f - slide) * (1f - slide));
        var lift = 0.6f * 4f * s * (1f - s) + 0.1f * s;
        return Map(StandingBody(), v =>
        {
            var w = Vector3.Transform(v, turn) + new Vector3(0f, lift, z);
            return new Vector3(w.X, MathF.Max(w.Y, 0.05f), w.Z);
        });
    };

    private sealed class RetreatStat
    {
        public long Frames, In, Runs, Cuts;
        public float MaxRetreat, Reach;
        public double SumRetreat;
        public readonly List<float> Retreats = new(), EarlyRetreats = new();
        public long Early, EarlyIn;
    }

    public static int Retreat(List<Trajectory> all)
    {
        Console.WriteLine("death transition — the pull back at the death (eye distance from the look-at, most while the fall is framed, less the camera's at the death)");
        Console.WriteLine("  fall = from the death until the body first rests (Default's hold); in = every point of the body inside the frame; reach = farthest point (1 = the edge)");
        var framings = new List<(string Name, FallFraming? Framing)> { ("Default", null), ("Focused", FallFraming.Whole), ("FocusedSelf", FallFraming.Self) };
        if (Scan)
            foreach (var b in new[] { FallFraming.Whole, FallFraming.Self })
            foreach (var reach in new[] { 0.15f, 0.25f, 0.35f })
            foreach (var over in new[] { 0.5f, 0.75f, 1.0f })
            {
                var c = b with { FootprintReach = reach, WidensOver = over };
                if (c != b) framings.Add(($"{(b == FallFraming.Whole ? "F" : "S")} r{reach:0.00} w{over:0.00}", c));
            }
        var profiles = new[] { DeathShotProfile.MidClose, DeathShotProfile.LowClose, DeathShotProfile.HighClose, DeathShotProfile.LowFullBody };

        // ---- synthetic
        var falls = new (string Name, Func<float, Body> Body)[]
        {
            ("in place", Crumple()),
            ("forward 0.8 s", Topple(+1, 0.8f)),
            ("backward 0.8 s", Topple(-1, 0.8f)),
            ("knees then face", Collapse()),
            ("knocked back 3 m", KnockedBack()),
        };
        Console.WriteLine("  synthetic (flat ground, 8 start azimuths, lens at the death 41°, the camera 10° above the body's 74% height)");
        Console.WriteLine($"  {"start",-6} {"fall",-17} {"shot",-14} {"variant",-16} {"retreat max",11} {"mean",6} {"in",7} {"reach",6} {"cuts",4}");
        foreach (var start in new[] { 2.2f, 3.4f })
        foreach (var (name, body) in falls)
        foreach (var profile in profiles)
        foreach (var (vName, framing) in framings)
        {
            var s = new RetreatStat();
            for (var k = 0; k < 8; k++)
            {
                var az = k * 45f * Deg;
                var d = RunSynthetic(body, az, profile, null, startDistance: start);
                var f = framing == null ? d : RunSynthetic(body, az, profile, framing, startDistance: start);
                var end = Array.IndexOf(d.Holding, true);
                if (end < 0) end = d.Holding.Length;
                var most = 0f;
                for (var i = 0; i < f.Eye.Length; i++)
                    if (framing == null ? i < end : f.Focusing[i])
                        most = MathF.Max(most, Vector3.Distance(f.Eye[i], f.Look[i]) - start);
                for (var i = 0; i < end; i++)
                {
                    s.Frames++;
                    if (f.Reach[i] <= 1f) s.In++;
                    s.Reach = MathF.Max(s.Reach, MathF.Min(9.99f, f.Reach[i]));
                }
                s.Runs++;
                s.MaxRetreat = MathF.Max(s.MaxRetreat, most);
                s.SumRetreat += most;
                s.Cuts += f.Cuts;
            }
            Console.WriteLine($"  {start,4:0.0} m {name,-17} {DeathShotProfiles.Label(profile),-14} {vName,-16} {s.MaxRetreat,9:0.00} m {s.SumRetreat / s.Runs,6:0.00} {100.0 * s.In / s.Frames,6:0.0}% {s.Reach,6:0.00} {s.Cuts,4}");
        }

        // ---- the recordings
        var usable = all.Where(t => t.Humanoid && t.Frames.Length >= 2).ToList();
        if (usable.Count == 0) return 0;
        Console.WriteLine($"  recorded deaths: {usable.Count} trajectories × 8 start azimuths; near = 2.2 m from the chest, 10° above, lens 41°; far = the game camera 5 m from the chest, 15° above, lens 45°");
        Console.WriteLine($"  {"start",-6} {"shot",-14} {"variant",-16} {"retreat max",11} {"p90",6} {"mean",6} {"first 2 s: p90",14} {"mean",6} {"in",7} {"in <2 s",8} {"reach max",9} {"cuts-pops",9}");
        foreach (var near in new[] { true, false })
        foreach (var profile in profiles)
        {
            var stats = framings.Select(_ => new RetreatStat()).ToArray();
            var bag = new ConcurrentBag<(int V, long Frames, long In, long Early, long EarlyIn, float Reach, float Retreat, float EarlyRetreat, long Cuts)>();
            Parallel.ForEach(usable, t =>
            {
                var world = new RecordedWorld(t);
                var extra = new Vector3[t.Bones.Length - Runners.CoreBones];
                for (var k = 0; k < 8; k++)
                {
                    var start = near ? NearStart(t, k) : StartCamera.For(t, k);
                    var startDistance = Vector3.Distance(start.Eye, start.LookAt);
                    var runs = framings.Select(v => Runners.New(t, world, start, profile, out _, frameFall: v.Framing)).ToArray();
                    var end = Array.FindIndex(runs[0], c => c.Holding);
                    if (end < 0) end = runs[0].Length;
                    for (var v = 0; v < runs.Length; v++)
                    {
                        var f = runs[v];
                        long frames = 0, inn = 0, cuts = 0, early = 0, earlyIn = 0;
                        float reachMax = 0f, most = 0f, mostEarly = 0f;
                        for (var i = 0; i < f.Length; i++)
                        {
                            if (v == 0 ? i < end : f[i].Focusing)
                            {
                                var back = Vector3.Distance(f[i].Eye, f[i].LookAt) - startDistance;
                                most = MathF.Max(most, back);
                                if (t.Frames[i].Time < 2f) mostEarly = MathF.Max(mostEarly, back);
                            }
                            if (f[i].Cut) cuts++;
                        }
                        for (var i = 0; i < end; i++)
                        {
                            Array.Copy(t.Frames[i].Runtime, Runners.CoreBones, extra, 0, extra.Length);
                            var reach = DeathShotSolver.BodyReachOf(f[i].Eye, f[i].LookAt, f[i].Fov, Aspect, t.Points(t.Frames[i].Runtime), extra);
                            frames++;
                            if (reach <= 1f) inn++;
                            if (t.Frames[i].Time < 2f)
                            {
                                early++;
                                if (reach <= 1f) earlyIn++;
                            }
                            reachMax = MathF.Max(reachMax, float.IsFinite(reach) ? MathF.Min(9.99f, reach) : 9.99f);
                        }
                        bag.Add((v, frames, inn, early, earlyIn, reachMax, most, mostEarly, cuts - f[^1].Pops));
                    }
                }
            });
            for (var v = 0; v < framings.Count; v++)
            {
                var s = stats[v];
                foreach (var r in bag.Where(x => x.V == v))
                {
                    s.Frames += r.Frames;
                    s.In += r.In;
                    s.Reach = MathF.Max(s.Reach, r.Reach);
                    s.MaxRetreat = MathF.Max(s.MaxRetreat, r.Retreat);
                    s.SumRetreat += r.Retreat;
                    s.Retreats.Add(r.Retreat);
                    s.EarlyRetreats.Add(r.EarlyRetreat);
                    s.Early += r.Early;
                    s.EarlyIn += r.EarlyIn;
                    s.Cuts += r.Cuts;
                    s.Runs++;
                }
                s.Retreats.Sort();
                var p90 = s.Retreats.Count == 0 ? 0f : s.Retreats[Math.Min(s.Retreats.Count - 1, (int)(0.9 * s.Retreats.Count))];
                s.EarlyRetreats.Sort();
                var p90Early = s.EarlyRetreats.Count == 0 ? 0f : s.EarlyRetreats[Math.Min(s.EarlyRetreats.Count - 1, (int)(0.9 * s.EarlyRetreats.Count))];
                Console.WriteLine($"  {(near ? "near" : "far"),-6} {DeathShotProfiles.Label(profile),-14} {framings[v].Name,-16} {s.MaxRetreat,9:0.00} m {p90,6:0.00} {s.SumRetreat / Math.Max(1, s.Runs),6:0.00} {p90Early,14:0.00} {s.EarlyRetreats.Average(),6:0.00} " +
                                  $"{100.0 * s.In / Math.Max(1, s.Frames),6:0.0}% {100.0 * s.EarlyIn / Math.Max(1, s.Early),7:0.0}% {s.Reach,9:0.00} {s.Cuts,9}");
            }
        }
        return 0;
    }

    /// <summary>From a close camera (2.2 m, the Distance slider near its closest) a body that comes down where it
    /// stands is not first pulled back from: over the 8 start azimuths the eye goes back at most 1 m on average (before
    /// 2026-12-06, three quarters of the height of ground and the whole standing body framed at once: 0.9–1.8 m), with
    /// no cut.</summary>
    private static void CloseStartChecks()
    {
        foreach (var framing in Framings)
        foreach (var profile in new[] { DeathShotProfile.MidClose, DeathShotProfile.LowClose, DeathShotProfile.HighClose, DeathShotProfile.LowFullBody })
        foreach (var (name, body) in new[] { ("in place", Crumple()), ("knees then face", Collapse()) })
        {
            float sum = 0f, most = 0f;
            var cuts = 0;
            for (var k = 0; k < 8; k++)
            {
                var f = RunSynthetic(body, k * 45f * Deg, profile, framing, startDistance: 2.2f);
                var back = 0f;
                for (var i = 0; i < f.Eye.Length; i++)
                    if (f.Focusing[i]) back = MathF.Max(back, Vector3.Distance(f.Eye[i], f.Look[i]) - 2.2f);
                sum += back;
                most = MathF.Max(most, back);
                cuts += f.Cuts;
            }
            Check($"{framing.Kind} {DeathShotProfiles.Label(profile)}, {name}, from a camera 2.2 m away: the eye goes back at most 1 m on average, no cut",
                sum / 8f <= 1f && cuts == 0, $"mean {sum / 8f:0.00} m, most {most:0.00} m, cuts {cuts}");
        }
    }

    /// <summary>A close duel camera at the death: 2.2 m from the chest, 10° above, lens 0.72.</summary>
    private static StartCamera NearStart(Trajectory t, int k)
    {
        var p = t.Points(t.Frames[0].Runtime);
        var azimuth = k * MathF.PI / 4f;
        const float elevation = 10f * MathF.PI / 180f;
        const float distance = 2.2f;
        return new StartCamera(p.Chest + DeathShotMath.OrbitDirection(azimuth, elevation) * distance, p.Chest, 0.72f, azimuth, elevation, distance);
    }
}
