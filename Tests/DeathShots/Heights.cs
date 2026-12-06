using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// Low / Low-mid / Mid side by side (docs/DEATH_SHOTS.md §4; both Low-mid shots against the full-body ones): on the synthetic bodies (<see cref="UnitChecks.LowMid"/>)
/// and over the recordings (8 start azimuths, far and near start camera, Default and Follow, no input): eye height above
/// the ground, elevation of the eye about the look-at point, distance, head and hips in the picture, the eye down at
/// the ground or the elevation given way to it, cuts.
/// </summary>
internal static class Heights
{
    private const float Deg = MathF.PI / 180f;
    /// <summary>"Down at the ground": an eye this close to the ground under it (the 10 cm clearance plus the soft
    /// landing's 5.5 cm is where a shot pressed onto the ground rests).</summary>
    private const float Hug = 0.20f;

    private sealed class Acc
    {
        public readonly List<float> Height = new(), Elevation = new(), Distance = new(), RestHeight = new(), RestElevation = new(), RestDistance = new();
        public long Frames, HeadIn, HipsIn, Hugging, GaveWay, RestFrames, RestHugging, RestGaveWay;
        public int Runs, RunsHugging, Cuts, Pops;

        public void Merge(Acc o)
        {
            Height.AddRange(o.Height); Elevation.AddRange(o.Elevation); Distance.AddRange(o.Distance);
            RestHeight.AddRange(o.RestHeight); RestElevation.AddRange(o.RestElevation); RestDistance.AddRange(o.RestDistance);
            Frames += o.Frames; HeadIn += o.HeadIn; HipsIn += o.HipsIn; Hugging += o.Hugging; GaveWay += o.GaveWay;
            RestFrames += o.RestFrames; RestHugging += o.RestHugging; RestGaveWay += o.RestGaveWay;
            Runs += o.Runs; RunsHugging += o.RunsHugging; Cuts += o.Cuts; Pops += o.Pops;
        }
    }

    public static int Run(List<Trajectory> all)
    {
        UnitChecks.LowMid(print: true);
        Console.WriteLine();
        var usable = all.Where(t => t.Humanoid && t.Frames.Length >= 2).ToList();
        var profiles = new[]
        {
            // (Both Low-mid shots are whole-body shots since 2026-12-06: they sit with the full-body ones.)
            DeathShotProfile.LowClose, DeathShotProfile.MidClose,
            DeathShotProfile.LowFullBody, DeathShotProfile.LowMidClose, DeathShotProfile.LowMidFullBody, DeathShotProfile.MidFullBody,
        };
        var parts = new ConcurrentBag<(int Profile, bool Follow, Acc A)>();
        Parallel.ForEach(usable, t =>
        {
            var world = new RecordedWorld(t);
            for (var pi = 0; pi < profiles.Length; pi++)
            foreach (var follow in new[] { false, true })
            {
                var acc = new Acc();
                for (var k = 0; k < 16; k++)
                {
                    var start = k < 8 ? StartCamera.For(t, k) : StartCamera.Near(t, k - 8);
                    var cams = Runners.New(t, world, start, profiles[pi], out var scale, follow: follow);
                    Measure(t, world, cams, scale, ShotRecipe.Of(profiles[pi]), acc);
                }
                parts.Add((pi, follow, acc));
            }
        });
        var inv = CultureInfo.InvariantCulture;
        Console.WriteLine($"over the recordings: {usable.Count} trajectories x 16 start cameras (8 azimuths x far 5 m / near 2.2 m), no input");
        Console.WriteLine("eye height = above the ground under the eye; elevation = the eye about the look-at point (+ = above, looking down); distance = eye to look-at;");
        Console.WriteLine($"down at the ground = eye < {Hug:F2} m above it; gave way = the goal's elevation raised above the recipe's by the ground (or by the shot's own eye floor) > 0.5 deg");
        foreach (var follow in new[] { false, true })
        {
            Console.WriteLine($"-- {(follow ? "Follow" : "Default")}");
            Console.WriteLine($"{"shot",-18} {"eye height m mean/p10/p90",-26} {"(at rest)",-18} {"elevation deg mean/p10/p90",-27} {"(at rest)",-20} {"distance m mean/p10/p90",-24} {"head/hips in %",-15} {"down at ground % (rest) runs",-30} {"gave way % (rest)",-18} cuts/pops");
            for (var pi = 0; pi < profiles.Length; pi++)
            {
                var a = new Acc();
                foreach (var p in parts.Where(p => p.Profile == pi && p.Follow == follow)) a.Merge(p.A);
                string Three(List<float> v, string f) => v.Count == 0 ? "-" : $"{v.Average().ToString(f, inv)}/{Stats.P(v, .1f).ToString(f, inv)}/{Stats.P(v, .9f).ToString(f, inv)}";
                string Pct(long x, long n) => n == 0 ? "-" : (100.0 * x / n).ToString("F1", inv);
                Console.WriteLine($"{DeathShotProfiles.Label(profiles[pi]),-18} {Three(a.Height, "F2"),-26} {Three(a.RestHeight, "F2"),-18} {Three(a.Elevation, "F1"),-27} {Three(a.RestElevation, "F1"),-20} " +
                                  $"{Three(a.Distance, "F2"),-24} {Pct(a.HeadIn, a.Frames) + "/" + Pct(a.HipsIn, a.Frames),-15} " +
                                  $"{Pct(a.Hugging, a.Frames) + " (" + Pct(a.RestHugging, a.RestFrames) + ") " + a.RunsHugging + "/" + a.Runs,-30} {Pct(a.GaveWay, a.Frames) + " (" + Pct(a.RestGaveWay, a.RestFrames) + ")",-18} {a.Cuts}/{a.Pops}");
            }
        }
        return 0;
    }

    private static void Measure(Trajectory t, RecordedWorld world, Cam[] cams, float scale, ShotRecipe recipe, Acc a)
    {
        a.Runs++;
        var settle = new SettleDetector();
        var wasPhysics = false;
        var hugged = false;
        for (var i = 0; i < cams.Length; i++)
        {
            var f = t.Frames[i];
            var cam = cams[i];
            var p = t.Points(f.Runtime);
            if (f.PhysicsStarted && !wasPhysics) settle.Reset();
            wasPhysics = f.PhysicsStarted;
            var rest = f.PhysicsStarted && settle.Update(p, f.Dt);

            var ground = world.GroundBelow(cam.Eye + new Vector3(0f, DeathShotSolver.GroundRayLift, 0f)) ?? world.FieldHeight(cam.Eye.X, cam.Eye.Z);
            var height = cam.Eye.Y - ground;
            var away = cam.Eye - cam.LookAt;
            var reach = MathF.Max(1e-4f, away.Length());
            var elevation = MathF.Asin(Math.Clamp(away.Y / reach, -1f, 1f)) / Deg;
            a.Frames++;
            a.Height.Add(height); a.Elevation.Add(elevation); a.Distance.Add(reach);
            if (rest) { a.RestFrames++; a.RestHeight.Add(height); a.RestElevation.Add(elevation); a.RestDistance.Add(reach); }
            if (height < Hug) { a.Hugging++; hugged = true; if (rest) a.RestHugging++; }
            var goal = cam.GoalEye - cam.GoalLookAt;
            var goalElevation = MathF.Asin(Math.Clamp(goal.Y / MathF.Max(1e-4f, goal.Length()), -1f, 1f));
            if (goalElevation > recipe.Elevation + 0.5f * Deg && !cam.PulledIn) { a.GaveWay++; if (rest) a.RestGaveWay++; }

            // head and hips in the picture
            var dir = Vector3.Normalize(-away);
            DynamicCameraSolver.BasisFromForward(dir, out var right, out var up);
            var tanV = MathF.Tan(cam.Fov * 0.5f);
            var lens = new DynamicCameraSolver.Lens(tanV * Runners.Aspect, tanV);
            var headAxis = p.Head - p.Chest;
            headAxis = headAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(headAxis) : Vector3.UnitY;
            bool In(Vector3 v)
            {
                var ndc = DynamicCameraSolver.Project(v, cam.Eye, dir, right, up, lens);
                return ndc.Z > 0.05f && MathF.Abs(ndc.X) <= 1f && MathF.Abs(ndc.Y) <= 1f;
            }
            if (In(p.Head + headAxis * (0.09f * scale))) a.HeadIn++;
            if (In(p.Hips)) a.HipsIn++;
            if (cam.Cut && i > 0) a.Cuts++;
        }
        if (hugged) a.RunsHugging++;
        a.Pops += cams[^1].Pops;
        a.Cuts -= cams[^1].Pops;
    }
}
