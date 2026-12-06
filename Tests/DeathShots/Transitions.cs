using System.Collections.Concurrent;
using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// The death transition (docs/DEATH_SHOTS.md §5.2): Default against Follow, on synthetic fast falls and over the
/// recorded deaths, from a near (2.2 m) and a far (5 m) start camera. Per variant: how far the look-at point and the
/// eye trail where the shot wants them while the body falls (mean, p90, most; and as a time lag), how much of the body
/// (head, hips, all of it) is in the picture, how fast and how sharply the eye and the look-at move, the cuts, and how
/// far Follow ends up from Default once the body rests.
///   dotnet run -c Release -- transition            unit checks + recorded A/B (exit code 0 = all gates pass)
///   dotnet run -c Release -- transition --verbose  the same, every shot (otherwise the summary rows only)
/// "Default unchanged" is the hash: dotnet run -c Release -- hash --against &lt;list saved before the change&gt;.
/// </summary>
internal static partial class Transitions
{
    private const float Deg = MathF.PI / 180f;
    private const float Aspect = 16f / 9f;
    private static int failures;
    public static bool Verbose;

    private static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) failures++;
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {name}{(detail.Length > 0 ? ": " + detail : "")}");
    }

    private sealed class Flat : IDeathShotWorld
    {
        public float? GroundBelow(Vector3 from) => 0f;
        public float? WaterBelow(Vector3 from) => null;
        public bool Blocked(Vector3 from, Vector3 to, out float distance)
        {
            distance = 0f;
            return false;
        }
    }

    // ------------------------------------------------------------------ synthetic bodies

    /// <summary>A body as 7 core points + 4 extra (knees, hands): standing 1.7 m-ish, facing +Z, feet on y = 0.</summary>
    private readonly record struct Body(BodyPoints P, Vector3[] Extra);

    private static Body StandingBody() => new(
        new BodyPoints(
            Hips: new(0f, 1.00f, 0f), Chest: new(0f, 1.24f, 0f), Head: new(0f, 1.46f, 0f),
            ShoulderL: new(0.18f, 1.36f, 0f), ShoulderR: new(-0.18f, 1.36f, 0f), FootL: new(0.1f, 0.05f, 0f), FootR: new(-0.1f, 0.05f, 0f)),
        new[] { new Vector3(0.1f, 0.52f, 0.02f), new Vector3(-0.1f, 0.52f, 0.02f), new Vector3(0.25f, 0.85f, 0f), new Vector3(-0.25f, 0.85f, 0f) });

    private static Body Map(Body b, Func<Vector3, Vector3> f) => new(
        new BodyPoints(f(b.P.Hips), f(b.P.Chest), f(b.P.Head), f(b.P.ShoulderL), f(b.P.ShoulderR), f(b.P.FootL), f(b.P.FootR)),
        b.Extra.Select(f).ToArray());

    private static Body Lerp(Body a, Body b, float t) => new(BodyPoints.Lerp(a.P, b.P, t), a.Extra.Zip(b.Extra, (x, y) => Vector3.Lerp(x, y, t)).ToArray());

    /// <summary>A stiff fall: the standing body turned about the line through its feet, forward (+1) or backward (−1),
    /// by 85° over <paramref name="seconds"/>, then lying still 0.1 m up.</summary>
    private static Func<float, Body> Topple(int way, float seconds) => t =>
    {
        var s = DeathShotMath.SmoothStep(t / seconds);
        var angle = way * 85f * Deg * s * s;
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle);
        var lift = 0.1f * s;
        return Map(StandingBody(), v => Vector3.Transform(v, q) + new Vector3(0f, lift, 0f));
    };

    /// <summary>A collapse: down onto the knees in 0.35 s (hips 1.0 → 0.6, knees forward onto the ground), then
    /// forward onto the face in 0.45 s more; still from 0.8 s.</summary>
    private static Func<float, Body> Collapse() => t =>
    {
        var stand = StandingBody();
        var kneel = Map(stand, v => v.Y > 0.6f ? v + new Vector3(0f, -0.42f, 0.08f) : v);
        kneel = new Body(kneel.P with { FootL = new(0.1f, 0.08f, -0.35f), FootR = new(-0.1f, 0.08f, -0.35f) },
            new[] { new Vector3(0.1f, 0.06f, 0.15f), new Vector3(-0.1f, 0.06f, 0.15f), new Vector3(0.25f, 0.45f, 0.1f), new Vector3(-0.25f, 0.45f, 0.1f) });
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 70f * Deg);
        var pivot = new Vector3(0f, 0.06f, 0.15f);
        var down = Map(kneel, v => v.Y > 0.3f ? pivot + Vector3.Transform(v - pivot, q) : v);
        down = Map(down, v => new Vector3(v.X, MathF.Max(v.Y, 0.08f), v.Z));
        return t < 0.35f ? Lerp(stand, kneel, DeathShotMath.SmoothStep(t / 0.35f)) : Lerp(kneel, down, DeathShotMath.SmoothStep((t - 0.35f) / 0.45f));
    };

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

    /// <summary>Lying on the ground and twitching: the whole body shivers ±1.5 cm at 9 Hz, never coming to rest.</summary>
    private static Func<float, Body> Twitching() => t =>
    {
        var lying = Topple(+1, 0.8f)(5f);
        var shake = new Vector3(0.015f * MathF.Sin(MathF.Tau * 9f * t), 0.01f * MathF.Sin(MathF.Tau * 7f * t + 1f), 0.015f * MathF.Cos(MathF.Tau * 9f * t));
        return Map(lying, v => v + shake);
    };

    /// <summary>A duel-like camera at the death: <paramref name="distance"/> from the body's 74% height, 10° above, lens 0.72.</summary>
    private static (Vector3 Eye, Vector3 Look) DuelStart(float azimuth, float distance)
    {
        var look = new Vector3(0f, 0.74f * 1.65f, 0f);
        return (look + DeathShotMath.OrbitDirection(azimuth, 10f * Deg) * distance, look);
    }

    private sealed record SynthRun(Vector3[] Eye, Vector3[] Look, Vector3[] GoalLook, float[] Fov, bool[] Holding, Body[] Bodies, float MaxViewRate, float MaxEyeSpeed, int Cuts);

    private static SynthRun RunSynthetic(Func<float, Body> body, float azimuth, DeathShotProfile profile, bool follow, float startDistance, float seconds = 9f,
        Func<float, bool>? grabbed = null)
    {
        var solver = new DeathShotSolver(new Flat());
        var (eye0, look0) = DuelStart(azimuth, startDistance);
        solver.Begin(eye0, look0, 0.72f);
        const float dt = 1f / 60f;
        var n = (int)(seconds / dt);
        var eyes = new Vector3[n];
        var looks = new Vector3[n];
        var goals = new Vector3[n];
        var fovs = new float[n];
        var holding = new bool[n];
        var bodies = new Body[n];
        float maxRate = 0f, maxSpeed = 0f;
        var cuts = 0;
        for (var i = 0; i < n; i++)
        {
            var b = body(i * dt);
            var o = solver.Step(new DeathShotInput
            {
                Dt = dt, Points = b.P, Extra = b.Extra, Profile = profile, Aspect = Aspect, UserSize = 1f, Follow = follow,
                Grabbed = grabbed?.Invoke(i * dt) ?? false,
            });
            eyes[i] = o.Eye;
            looks[i] = o.LookAt;
            goals[i] = o.GoalLookAt;
            fovs[i] = o.Fov;
            holding[i] = o.Holding;
            bodies[i] = b;
            if (o.Cut) cuts++;
            if (i > 0)
            {
                var a = Vector3.Normalize(looks[i - 1] - eyes[i - 1]);
                var d = Vector3.Normalize(o.LookAt - o.Eye);
                maxRate = MathF.Max(maxRate, MathF.Acos(Math.Clamp(Vector3.Dot(a, d), -1f, 1f)) / dt);
                maxSpeed = MathF.Max(maxSpeed, Vector3.Distance(eyes[i - 1], o.Eye) / dt);
            }
        }
        return new SynthRun(eyes, looks, goals, fovs, holding, bodies, maxRate, maxSpeed, cuts);
    }

    // ------------------------------------------------------------------ unit checks

    public static int Unit()
    {
        failures = 0;
        Console.WriteLine("death transition — unit checks");
        Check("saved numbers: Default 0, Follow 4, Zoom 5, Zoom follow 6; the dropdown is Default, Follow, Zoom, Zoom follow",
            (int)DeathShotTransition.Default == 0 && (int)DeathShotTransition.Follow == 4 && (int)DeathShotTransition.Zoom == 5 && (int)DeathShotTransition.ZoomFollow == 6 &&
            DeathShotTransitions.Choices.SequenceEqual(new[] { DeathShotTransition.Default, DeathShotTransition.Follow, DeathShotTransition.Zoom, DeathShotTransition.ZoomFollow }) &&
            DeathShotTransitions.Labels.SequenceEqual(new[] { "Default", "Follow", "Zoom", "Zoom follow" }) &&
            DeathShotTransitions.Of(DeathShotTransition.Zoom) == DeathShotTransition.Zoom && DeathShotTransitions.Label(DeathShotTransition.Zoom) == "Zoom" &&
            DeathShotTransitions.Of(DeathShotTransition.ZoomFollow) == DeathShotTransition.ZoomFollow && DeathShotTransitions.Label(DeathShotTransition.ZoomFollow) == "Zoom follow");
        Check("which transitions carry the camera with the body (Follow, Zoom follow) and which fit the lens (Zoom, Zoom follow)",
            DeathShotTransitions.Choices.Select(DeathShotTransitions.Follows).SequenceEqual(new[] { false, true, false, true }) &&
            DeathShotTransitions.Choices.Select(DeathShotTransitions.Zooms).SequenceEqual(new[] { false, false, true, true }) &&
            !DeathShotTransitions.Follows((DeathShotTransition)7) && !DeathShotTransitions.Zooms((DeathShotTransition)7));
        Check("the removed transitions (saved 1 Focused, 2 Delayed, 3 Focused (self)) and anything unknown read as Default",
            new[] { 1, 2, 3, 7, 8, -1 }.All(v => DeathShotTransitions.Of((DeathShotTransition)v) == DeathShotTransition.Default) &&
            DeathShotTransitions.Of(DeathShotTransition.Follow) == DeathShotTransition.Follow &&
            DeathShotTransitions.Label((DeathShotTransition)1) == "Default" && DeathShotTransitions.Label(DeathShotTransition.Follow) == "Follow");

        // A body that never moves: Follow is Default, bit for bit (nothing to carry).
        var still = StandingBody();
        var identical = true;
        foreach (var profile in DeathShotProfiles.Choices)
        for (var k = 0; k < 8; k++)
        {
            var d = RunSynthetic(_ => still, k * 45f * Deg, profile, false, 2.2f, 4f);
            var f = RunSynthetic(_ => still, k * 45f * Deg, profile, true, 2.2f, 4f);
            identical &= d.Eye.SequenceEqual(f.Eye) && d.Look.SequenceEqual(f.Look) && d.Fov.SequenceEqual(f.Fov);
        }
        Check("a body that does not move: Follow gives Default's output bit for bit (every shot, 8 azimuths)", identical);

        // Fast falls from a near and a duel-distance start: the look-at trails where the shot wants it far less,
        // nothing jumps, the view stays under its cap, and once the body rests the picture is Default's.
        var falls = new (string Name, Func<float, Body> Body)[]
        {
            ("stiff forward 0.8 s", Topple(+1, 0.8f)),
            ("stiff backward 0.8 s", Topple(-1, 0.8f)),
            ("knees then face", Collapse()),
            ("in place", Crumple()),
            ("knocked back 3 m", KnockedBack()),
        };
        var profiles = new[] { DeathShotProfile.LowClose, DeathShotProfile.LowFace, DeathShotProfile.LowFullBody, DeathShotProfile.LowMidClose, DeathShotProfile.LowMidFullBody, DeathShotProfile.MidClose, DeathShotProfile.HighClose, DeathShotProfile.GroundLineClose };
        Console.WriteLine($"  synthetic falls (flat ground, 8 start azimuths, lens 41°, 10° above): look-at off the shot's goal during the fall, mean / most (m), Default → Follow");
        foreach (var start in new[] { 2.2f, 3.4f })
        foreach (var (name, body) in falls)
        {
            double dSum = 0, fSum = 0;
            float dMost = 0f, fMost = 0f, rate = 0f, endGap = 0f, speedD = 0f, speedF = 0f;
            int frames = 0, cuts = 0, inD = 0, inF = 0;
            foreach (var profile in profiles)
            for (var k = 0; k < 8; k++)
            {
                var d = RunSynthetic(body, k * 45f * Deg, profile, false, start);
                var f = RunSynthetic(body, k * 45f * Deg, profile, true, start);
                var end = Array.IndexOf(d.Holding, true);
                if (end < 0) end = d.Holding.Length;
                for (var i = 0; i < end; i++)
                {
                    var ld = Vector3.Distance(d.Look[i], d.GoalLook[i]);
                    var lf = Vector3.Distance(f.Look[i], f.GoalLook[i]);
                    dSum += ld;
                    fSum += lf;
                    dMost = MathF.Max(dMost, ld);
                    fMost = MathF.Max(fMost, lf);
                    frames++;
                    if (HeadAndHipsIn(d.Eye[i], d.Look[i], d.Fov[i], d.Bodies[i].P)) inD++;
                    if (HeadAndHipsIn(f.Eye[i], f.Look[i], f.Fov[i], f.Bodies[i].P)) inF++;
                }
                cuts += f.Cuts;
                rate = MathF.Max(rate, f.MaxViewRate);
                speedD = MathF.Max(speedD, d.MaxEyeSpeed);
                speedF = MathF.Max(speedF, f.MaxEyeSpeed);
                endGap = MathF.Max(endGap, MathF.Max(Vector3.Distance(d.Eye[^1], f.Eye[^1]), Vector3.Distance(d.Look[^1], f.Look[^1])));
            }
            Console.WriteLine($"    {start:0.0} m {name,-21} {dSum / frames:0.000} / {dMost:0.00} → {fSum / frames:0.000} / {fMost:0.00};  head+hips in {100.0 * inD / frames:0.0} → {100.0 * inF / frames:0.0}%;  " +
                              $"eye up to {speedD:0.0} → {speedF:0.0} m/s;  view ≤ {rate / Deg:0} °/s;  cuts {cuts};  at 9 s {endGap * 100f:0.0} cm from Default");
            Check($"{start:0.0} m, {name}: Follow trails the shot at most half as far as Default, no cut, view ≤ 60°/s, at rest within 1 cm of Default, head and hips in the picture no less",
                fSum <= 0.5 * dSum && cuts == 0 && rate <= 60.5f * Deg && endGap < 0.01f && inF >= inD - frames / 100);
        }

        // A body twitching on the ground (never at rest): the camera is not shaken by it.
        {
            float shakeD = 0f, shakeF = 0f;
            for (var k = 0; k < 8; k++)
            {
                var d = RunSynthetic(Twitching(), k * 45f * Deg, DeathShotProfile.LowClose, false, 2.2f, 6f);
                var f = RunSynthetic(Twitching(), k * 45f * Deg, DeathShotProfile.LowClose, true, 2.2f, 6f);
                shakeD = MathF.Max(shakeD, Wobble(d.Look, 3f));
                shakeF = MathF.Max(shakeF, Wobble(f.Look, 3f));
            }
            Console.WriteLine($"    twitching ±1.5 cm at 9 Hz, from 3 s: look-at moves ±{shakeD * 100f:0.00} cm (Default) → ±{shakeF * 100f:0.00} cm (Follow)");
            Check("a twitching body: the look-at shakes less than a third of the twitch (±0.5 cm)", shakeF < 0.005f, $"±{shakeF * 100f:0.00} cm");
        }

        // A held body: Follow leaves the held framing to Default's slow springs (the carry fades out with the grab).
        {
            var gap = 0f;
            Func<float, Body> swing = t =>
            {
                var a = 20f * Deg * MathF.Sin(MathF.Tau * 0.5f * t);
                var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, a);
                var hang = new Vector3(0f, 0.6f, 0f);
                return Map(StandingBody(), v => Vector3.Transform(v - new Vector3(0f, 1.5f, 0f), q) + new Vector3(0f, 1.5f, 0f) + hang);
            };
            for (var k = 0; k < 8; k++)
            {
                var d = RunSynthetic(swing, k * 45f * Deg, DeathShotProfile.LowClose, false, 2.2f, 8f, _ => true);
                var f = RunSynthetic(swing, k * 45f * Deg, DeathShotProfile.LowClose, true, 2.2f, 8f, _ => true);
                for (var i = d.Eye.Length - 60; i < d.Eye.Length; i++)
                    gap = MathF.Max(gap, MathF.Max(Vector3.Distance(d.Eye[i], f.Eye[i]), Vector3.Distance(d.Look[i], f.Look[i])));
            }
            Check("a held, swinging body: after the first seconds Follow frames it as Default does (within 2 cm)", gap < 0.02f, $"{gap * 100f:0.00} cm");
        }
        return failures;
    }

    /// <summary>The largest distance of a path from its own mean after <paramref name="from"/> s (60 frames a second).</summary>
    private static float Wobble(Vector3[] path, float from)
    {
        var start = (int)(from * 60f);
        var mean = Vector3.Zero;
        for (var i = start; i < path.Length; i++) mean += path[i];
        mean /= path.Length - start;
        var most = 0f;
        for (var i = start; i < path.Length; i++) most = MathF.Max(most, Vector3.Distance(path[i], mean));
        return most;
    }

    private static bool In(Vector3 eye, Vector3 lookAt, float fov, Vector3 p) =>
        DeathShotSolver.BodyReachOf(eye, lookAt, fov, Aspect, new BodyPoints(p, p, p, p, p, p, p), null) <= 1f;

    private static bool HeadAndHipsIn(Vector3 eye, Vector3 lookAt, float fov, in BodyPoints p) => In(eye, lookAt, fov, p.Head) && In(eye, lookAt, fov, p.Hips);

    // ------------------------------------------------------------------ the recordings

    private sealed class Stat
    {
        public readonly List<float> Lag = new(), EyeLag = new(), TimeLag = new(), EyeSpeed = new(), LookSpeed = new(), EyeAccel = new(), LookAccel = new();
        public long Frames, Head, Hips, Whole, Cuts, Pops, Runs, Rested, RestedOff;
        public float RestGap;
        public readonly List<float> RestGaps = new();
    }

    private readonly record struct RunResult(int V, float[] Lag, float[] EyeLag, float TimeLag, float[] EyeSpeed, float[] LookSpeed, float[] EyeAccel, float[] LookAccel,
        long Frames, long Head, long Hips, long Whole, long Cuts, long Pops, float RestGap);

    public static int Recorded(List<Trajectory> all)
    {
        failures = 0;
        var usable = all.Where(t => t.Humanoid && t.Frames.Length >= 2).ToList();
        if (usable.Count == 0) return 0;
        Console.WriteLine($"death transition — Default against Follow over the recorded deaths: {usable.Count} trajectories × 8 start azimuths");
        Console.WriteLine("  near = 2.2 m from the chest, 10° above, lens 41°; far = 5 m from the chest, 15° above, lens 45°.");
        Console.WriteLine("  fall = from the death until the body first rests (Default's hold; the same frames for both).");
        Console.WriteLine("  lag = the look-at point's distance from where the shot wants it (its subject, undamped) on each frame of the fall: mean / p90 / most (m);");
        Console.WriteLine("  eye lag the same for the eye; time lag = the delay (s) that best lines the look-at's path up with the goal's, per run: mean / p90 / most;");
        Console.WriteLine("  in = frames of the fall with the head / the hips / every bone and the head top inside the picture; speed, accel = frame to frame, p99 / most (cuts left out);");
        Console.WriteLine("  at rest = runs whose body has been at rest for the last 3 s or more of the recording: how far Follow's eye or look-at is from Default's at the end (median / most), and how many > 5 cm.");
        var profiles = new[] { DeathShotProfile.LowClose, DeathShotProfile.LowFace, DeathShotProfile.LowFullBody, DeathShotProfile.LowMidClose, DeathShotProfile.LowMidFullBody, DeathShotProfile.MidClose, DeathShotProfile.HighClose, DeathShotProfile.GroundLineClose };
        Console.WriteLine($"  {"start",-5} {"shot",-17} {"variant",-8} {"lag mean/p90/most",19} {"eye lag mean/p90",17} {"time lag",17} {"in head/hips/all",19} " +
                          $"{"eye m/s",11} {"look m/s",11} {"eye m/s²",13} {"look m/s²",13} {"cuts-pops",9} {"at rest",18}");
        foreach (var near in new[] { true, false })
        foreach (var profile in profiles)
        {
            var bag = new ConcurrentBag<RunResult>();
            Parallel.ForEach(usable, t =>
            {
                var world = new RecordedWorld(t);
                var extra = new Vector3[t.Bones.Length - Runners.CoreBones];
                for (var k = 0; k < 8; k++)
                {
                    var start = near ? StartCamera.Near(t, k) : StartCamera.For(t, k);
                    var d = Runners.New(t, world, start, profile, out _);
                    var f = Runners.New(t, world, start, profile, out _, follow: true);
                    var end = Array.FindIndex(d, c => c.Holding);
                    var restAt = end;
                    if (end < 0) end = d.Length;
                    // At rest at the end: held (Default's hold) for the last 3 s of the recording, the same rest all along.
                    var lastRest = Array.FindLastIndex(d, c => !c.Holding) + 1;
                    var rested = lastRest > 0 && lastRest < d.Length && t.Frames[^1].Time - t.Frames[lastRest].Time >= 3f;
                    for (var v = 0; v < 2; v++)
                    {
                        var c = v == 0 ? d : f;
                        var lag = new float[end];
                        var eyeLag = new float[end];
                        long head = 0, hips = 0, whole = 0;
                        for (var i = 0; i < end; i++)
                        {
                            lag[i] = Vector3.Distance(c[i].LookAt, c[i].GoalLookAt);
                            eyeLag[i] = Vector3.Distance(c[i].Eye, c[i].GoalEye);
                            var p = t.Points(t.Frames[i].Runtime);
                            if (In(c[i].Eye, c[i].LookAt, c[i].Fov, p.Head)) head++;
                            if (In(c[i].Eye, c[i].LookAt, c[i].Fov, p.Hips)) hips++;
                            Array.Copy(t.Frames[i].Runtime, Runners.CoreBones, extra, 0, extra.Length);
                            if (DeathShotSolver.BodyReachOf(c[i].Eye, c[i].LookAt, c[i].Fov, Aspect, p, extra) <= 1f) whole++;
                        }
                        var eyeSpeed = new List<float>();
                        var lookSpeed = new List<float>();
                        var eyeAccel = new List<float>();
                        var lookAccel = new List<float>();
                        Vector3? lastEyeV = null, lastLookV = null;
                        for (var i = 1; i < c.Length; i++)
                        {
                            var dt = t.Frames[i].Dt;
                            if (c[i].Cut || dt < 1e-4f)
                            {
                                lastEyeV = lastLookV = null;
                                continue;
                            }
                            var ev = (c[i].Eye - c[i - 1].Eye) / dt;
                            var lv = (c[i].LookAt - c[i - 1].LookAt) / dt;
                            eyeSpeed.Add(ev.Length());
                            lookSpeed.Add(lv.Length());
                            if (lastEyeV is { } pe && lastLookV is { } pl)
                            {
                                eyeAccel.Add(Vector3.Distance(ev, pe) / dt);
                                lookAccel.Add(Vector3.Distance(lv, pl) / dt);
                            }
                            lastEyeV = ev;
                            lastLookV = lv;
                        }
                        long cuts = c.Count(x => x.Cut);
                        var restGap = rested ? MathF.Max(Vector3.Distance(f[^1].Eye, d[^1].Eye), Vector3.Distance(f[^1].LookAt, d[^1].LookAt)) : float.NaN;
                        if (Verbose && v == 1 && (restGap > 0.05f || c[^1].Pops > d[^1].Pops))
                            Console.WriteLine($"    {t.Name} start {k}: {(c[^1].Pops > d[^1].Pops ? $"eye put on terrain {c[^1].Pops} (Default {d[^1].Pops}) at {t.Frames[Array.FindIndex(c, x => x.Cut)].Time:0.00} s; " : "")}" +
                                              $"at the end {restGap * 100f:0.0} cm from Default (rests at {(restAt >= 0 ? t.Frames[restAt].Time : float.NaN):0.0} s of {t.Frames[^1].Time:0.0} s)");
                        bag.Add(new RunResult(v, lag, eyeLag, TimeLag(t, c, end), eyeSpeed.ToArray(), lookSpeed.ToArray(), eyeAccel.ToArray(), lookAccel.ToArray(),
                            end, head, hips, whole, cuts, c[^1].Pops, restGap));
                    }
                }
            });
            var stats = new[] { new Stat(), new Stat() };
            foreach (var r in bag)
            {
                var s = stats[r.V];
                s.Runs++;
                s.Lag.AddRange(r.Lag);
                s.EyeLag.AddRange(r.EyeLag);
                if (float.IsFinite(r.TimeLag)) s.TimeLag.Add(r.TimeLag);
                s.EyeSpeed.AddRange(r.EyeSpeed);
                s.LookSpeed.AddRange(r.LookSpeed);
                s.EyeAccel.AddRange(r.EyeAccel);
                s.LookAccel.AddRange(r.LookAccel);
                s.Frames += r.Frames;
                s.Head += r.Head;
                s.Hips += r.Hips;
                s.Whole += r.Whole;
                s.Cuts += r.Cuts;
                s.Pops += r.Pops;
                if (float.IsFinite(r.RestGap))
                {
                    s.Rested++;
                    s.RestGaps.Add(r.RestGap);
                    if (r.RestGap > 0.05f) s.RestedOff++;
                }
            }
            for (var v = 0; v < 2; v++)
            {
                var s = stats[v];
                string Pct(long n) => s.Frames > 0 ? (100.0 * n / s.Frames).ToString("0.0") : "–";
                var rest = v == 0 ? "–" : $"{P(s.RestGaps, 0.5f) * 100f:0.0}/{Most(s.RestGaps) * 100f:0.0} cm {s.RestedOff}/{s.Rested}";
                Console.WriteLine($"  {(near ? "near" : "far"),-5} {DeathShotProfiles.Label(profile),-17} {(v == 0 ? "Default" : "Follow"),-8} " +
                                  $"{Mean(s.Lag),5:0.000}/{P(s.Lag, 0.9f),5:0.000}/{Most(s.Lag),5:0.00} {Mean(s.EyeLag),8:0.000}/{P(s.EyeLag, 0.9f),5:0.000} " +
                                  $"{Mean(s.TimeLag),5:0.00}/{P(s.TimeLag, 0.9f),4:0.00}/{Most(s.TimeLag),4:0.00} s " +
                                  $"{Pct(s.Head),5}/{Pct(s.Hips),5}/{Pct(s.Whole),5}% " +
                                  $"{P(s.EyeSpeed, 0.99f),5:0.0}/{Most(s.EyeSpeed),5:0.0} {P(s.LookSpeed, 0.99f),5:0.0}/{Most(s.LookSpeed),5:0.0} " +
                                  $"{P(s.EyeAccel, 0.99f),6:0}/{Most(s.EyeAccel),6:0} {P(s.LookAccel, 0.99f),6:0}/{Most(s.LookAccel),6:0} " +
                                  $"{s.Cuts - s.Pops,4}-{s.Pops,-4} {rest,18}");
            }
            var (dS, fS) = (stats[0], stats[1]);
            double Frac(long n, Stat s) => s.Frames > 0 ? 100.0 * n / s.Frames : 100.0;
            var label = $"{(near ? "near" : "far")} {DeathShotProfiles.Label(profile)}";
            Check($"{label}: Follow's look-at trails the shot at most half as far as Default's on average (and its eye no further)",
                Mean(fS.Lag) <= 0.5f * Mean(dS.Lag) && Mean(fS.EyeLag) <= Mean(dS.EyeLag) + 0.01f,
                $"look-at {Mean(dS.Lag):0.000} → {Mean(fS.Lag):0.000} m, eye {Mean(dS.EyeLag):0.000} → {Mean(fS.EyeLag):0.000} m");
            Check($"{label}: head, hips and the whole body in the picture no less than 1 point below Default's",
                Frac(fS.Head, fS) >= Frac(dS.Head, dS) - 1.0 && Frac(fS.Hips, fS) >= Frac(dS.Hips, dS) - 1.0 && Frac(fS.Whole, fS) >= Frac(dS.Whole, dS) - 1.0);
            // (An eye found inside the terrain is put on top of it: a cut, reported apart. Follow keeps the eye's
            // distance from a body that falls toward the camera, so the eye may back up a bank Default's lagging eye
            // never reaches; on the recordings' coarse ground grid far from the body that can end inside a cliff.)
            Check($"{label}: no more cuts than Default, and the eye found inside the terrain at most once per 500 runs more",
                fS.Cuts - fS.Pops <= dS.Cuts - dS.Pops && fS.Pops <= dS.Pops + fS.Runs / 500, $"cuts {dS.Cuts - dS.Pops} → {fS.Cuts - fS.Pops}, eye in terrain {dS.Pops} → {fS.Pops} in {fS.Runs} runs");
            Check($"{label}: once the body rests, Follow ends within 5 cm of Default", fS.RestedOff == 0, $"{fS.RestedOff} of {fS.Rested} further");
        }
        return failures;
    }

    /// <summary>The delay (s, 0..1.5 in steps of 0.01) that best lines the look-at's path up with the shot's goal over
    /// the fall: the τ that makes the look-at at t nearest, on average, to the goal at t − τ. NaN for a fall under 0.5 s.</summary>
    private static float TimeLag(Trajectory t, Cam[] c, int end)
    {
        if (end < 2 || t.Frames[end - 1].Time < 0.5f) return float.NaN;
        var times = new float[end];
        for (var i = 0; i < end; i++) times[i] = t.Frames[i].Time;
        Vector3 GoalAt(float time)
        {
            if (time <= times[0]) return c[0].GoalLookAt;
            var j = Array.BinarySearch(times, time);
            if (j >= 0) return c[j].GoalLookAt;
            j = ~j;
            if (j >= end) return c[end - 1].GoalLookAt;
            var w = (time - times[j - 1]) / MathF.Max(1e-5f, times[j] - times[j - 1]);
            return Vector3.Lerp(c[j - 1].GoalLookAt, c[j].GoalLookAt, w);
        }
        var best = 0f;
        var bestCost = double.MaxValue;
        for (var tau = 0f; tau <= 1.5f + 1e-4f; tau += 0.01f)
        {
            double cost = 0;
            var n = 0;
            for (var i = 0; i < end; i++)
            {
                if (times[i] < tau) continue;
                cost += Vector3.Distance(c[i].LookAt, GoalAt(times[i] - tau));
                n++;
            }
            if (n == 0) continue;
            cost /= n;
            if (cost < bestCost - 1e-7)
            {
                bestCost = cost;
                best = tau;
            }
        }
        return best;
    }

    private static float Mean(List<float> v) => v.Count > 0 ? (float)v.Average() : float.NaN;
    private static float Most(List<float> v) => v.Count > 0 ? v.Max() : float.NaN;

    private static float P(List<float> v, float q)
    {
        if (v.Count == 0) return float.NaN;
        var sorted = v.ToArray();
        Array.Sort(sorted);
        return sorted[Math.Clamp((int)(q * (sorted.Length - 1)), 0, sorted.Length - 1)];
    }
}
