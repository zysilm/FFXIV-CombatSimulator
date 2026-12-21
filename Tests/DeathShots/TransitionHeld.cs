using System.Numerics;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// The death transitions Follow and Zoom follow on a held body (the recordings have no grabs): a body hanging from a
/// grab is dragged 1 m sideways or lifted 1 m in 0.5 s, or swings ±20°. Follow carries a held body as it carries a
/// falling one: the look-at trails the shot no further than with the same motion on a body that is not held. Zoom
/// follow's lens keeps the held body (the head top and the middle of both thighs, what the held framing shows) inside
/// the picture on every frame. Default (and Zoom's camera) still frames a held body on its slower springs: printed for
/// comparison, the "before" of Follow while held.
/// </summary>
internal static partial class Transitions
{
    /// <summary>A body hanging from a grab at the neck (feet 0.65 m off the ground), swinging forward and back by
    /// <paramref name="swingDeg"/> at 0.5 Hz about the grip, and moved by <paramref name="move"/> over 0.5 s from 3 s
    /// (a smoothstep: up to 3 m/s for 1 m).</summary>
    private static Func<float, Body> HeldBody(float swingDeg, Vector3 move) => t =>
    {
        var grip = new Vector3(0f, 2.0f, 0f);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitX, swingDeg * Deg * MathF.Sin(MathF.Tau * 0.5f * t));
        var shift = move * DeathShotMath.SmoothStep((t - 3f) / 0.5f);
        return Map(StandingBody(), v => grip + Vector3.Transform(v + new Vector3(0f, 0.6f, 0f) - grip, q) + shift);
    };

    private sealed record HeldRun(float[] Lag, float[] Reach, float[] KneeReach, float[] Fov, float MaxViewRate, int Cuts);

    /// <summary>One run: the solver (held all along, or never), and the zoom on its output; per frame the look-at's
    /// distance from where the shot wants it, and how far the head top and the middle of the thighs (and the knees)
    /// reach toward the frame's edge in the picture handed out (1 = the edge).</summary>
    private static HeldRun RunHeld(Func<float, Body> body, float azimuth, Func<float, bool> held, bool follow, float seconds = 5f)
    {
        var solver = new DeathShotSolver(new Flat());
        var zoom = new DeathShotZoom { HeldToMidThigh = follow };
        var (eye0, look0) = DuelStart(azimuth, 2.2f);
        solver.Begin(eye0, look0, 0.72f);
        const float dt = 1f / 60f;
        var n = (int)(seconds / dt);
        var lag = new float[n];
        var reach = new float[n];
        var kneeReach = new float[n];
        var fovs = new float[n];
        var maxRate = 0f;
        var cuts = 0;
        Vector3 lastDir = default;
        for (var i = 0; i < n; i++)
        {
            var b = body(i * dt);
            var o = solver.Step(new DeathShotInput
            {
                Dt = dt, Points = b.P, Extra = b.Extra, Profile = DeathShotProfile.LowClose, Aspect = Aspect, UserSize = 1f, Follow = follow,
                Grabbed = held(i * dt), GrabbedFraming = DeathShotGrabbedFraming.Level,
            });
            lag[i] = Vector3.Distance(o.LookAt, o.GoalLookAt);
            var fov = zoom.Step(o, b.P, b.Extra[0], b.Extra[1], solver.BodyScale, Aspect, 1f, dt, new Flat());
            var look = zoom.LookAt;
            fovs[i] = fov;
            var top = DeathShotZoom.HeadTopOf(b.P, solver.BodyScale);
            var thighL = Vector3.Lerp(b.Extra[0], b.P.Hips, 0.5f);
            var thighR = Vector3.Lerp(b.Extra[1], b.P.Hips, 0.5f);
            reach[i] = MathF.Max(Reach(o.Eye, look, fov, top), MathF.Max(Reach(o.Eye, look, fov, thighL), Reach(o.Eye, look, fov, thighR)));
            kneeReach[i] = MathF.Max(Reach(o.Eye, look, fov, b.Extra[0]), Reach(o.Eye, look, fov, b.Extra[1]));
            if (o.Cut) cuts++;
            var dir = Vector3.Normalize(o.LookAt - o.Eye);
            if (i > 0) maxRate = MathF.Max(maxRate, MathF.Acos(Math.Clamp(Vector3.Dot(dir, lastDir), -1f, 1f)) / dt);
            lastDir = dir;
        }
        return new HeldRun(lag, reach, kneeReach, fovs, maxRate, cuts);
    }

    private static float Reach(Vector3 eye, Vector3 look, float fov, Vector3 p) =>
        DeathShotSolver.BodyReachOf(eye, look, fov, Aspect, new BodyPoints(p, p, p, p, p, p, p), null);

    private static void Held()
    {
        Console.WriteLine("  a held body (grabbed at the neck, feet 0.65 m up, Level; 8 start azimuths at 2.2 m): look-at off the shot's goal, mean / most (m),");
        Console.WriteLine("  over the move (3.0-4.0 s; the swing: 2.5-5 s): held Default (= Follow before) → held Follow, against the same motion not held with Follow;");
        Console.WriteLine("  Zoom follow: how far the head top and the middle of the thighs reach toward the frame's edge (1 = the edge), most over 2.5-5 s; the knees for comparison;");
        Console.WriteLine("  Zoom (Default's held camera), the same.");
        var cases = new (string Name, Func<float, Body> Body, float From, float To)[]
        {
            ("dragged 1 m sideways in 0.5 s", HeldBody(5f, new Vector3(1f, 0f, 0f)), 3f, 4f),
            ("dragged 1 m forward in 0.5 s", HeldBody(5f, new Vector3(0f, 0f, 1f)), 3f, 4f),
            ("lifted 1 m in 0.5 s", HeldBody(5f, new Vector3(0f, 1f, 0f)), 3f, 4f),
            ("swinging ±20° at 0.5 Hz", HeldBody(20f, Vector3.Zero), 2.5f, 5f),
            ("hanging, twitching ±1.5 cm at 9 Hz", t => Map(HeldBody(0f, Vector3.Zero)(t), v => v + new Vector3(0.015f * MathF.Sin(MathF.Tau * 9f * t), 0.01f * MathF.Sin(MathF.Tau * 7f * t + 1f), 0.015f * MathF.Cos(MathF.Tau * 9f * t))), 2.5f, 5f),
        };
        foreach (var (name, body, from, to) in cases)
        {
            double sumD = 0, sumF = 0, sumN = 0;
            float mostD = 0f, mostF = 0f, mostN = 0f, reachF = 0f, reachZ = 0f, kneeF = 0f, rate = 0f, lensLeast = float.MaxValue, lensMost = 0f;
            int frames = 0, cuts = 0, outF = 0, outZ = 0, spanFrames = 0, reversals = 0;
            var wobble = 0f;
            for (var k = 0; k < 8; k++)
            {
                var d = RunHeld(body, k * 45f * Deg, held: _ => true, follow: false);
                var f = RunHeld(body, k * 45f * Deg, held: _ => true, follow: true);
                var free = RunHeld(body, k * 45f * Deg, held: _ => false, follow: true);
                cuts += f.Cuts;
                rate = MathF.Max(rate, f.MaxViewRate);
                if (Verbose)
                {
                    // Zoom's held lens, bit for bit: one hash per run (compare with a build of the code before the change).
                    var h = 14695981039346656037UL;
                    foreach (var v in d.Fov.Concat(d.Lag)) h = (h ^ BitConverter.SingleToUInt32Bits(v)) * 1099511628211UL;
                    Console.WriteLine($"      zoom-hash {name} {k} {h:X16}");
                }
                if (Verbose && k == 0)
                    for (var i = 0; i < f.Reach.Length; i += 6)
                        Console.WriteLine($"      t {i / 60f:0.0} reach {f.Reach[i]:0.00} knees {f.KneeReach[i]:0.00} lens {f.Fov[i] / Deg:0.0} lag {f.Lag[i]:0.00} | Zoom reach {d.Reach[i]:0.00} lens {d.Fov[i] / Deg:0.0}");
                for (var i = (int)(from * 60f); i < Math.Min((int)(to * 60f), f.Lag.Length); i++)
                {
                    sumD += d.Lag[i];
                    sumF += f.Lag[i];
                    sumN += free.Lag[i];
                    mostD = MathF.Max(mostD, d.Lag[i]);
                    mostF = MathF.Max(mostF, f.Lag[i]);
                    mostN = MathF.Max(mostN, free.Lag[i]);
                    frames++;
                }
                // The lens breathing: reversals (it turns one way, then the other, both faster than 0.5°/s), and its
                // range over the last 2 s (a body that stays put: how much the lens moves for nothing).
                float runLeast = float.MaxValue, runMost = 0f;
                for (var i = (int)(3f * 60f); i < f.Fov.Length; i++)
                {
                    runLeast = MathF.Min(runLeast, f.Fov[i]);
                    runMost = MathF.Max(runMost, f.Fov[i]);
                }
                wobble = MathF.Max(wobble, runMost - runLeast);
                for (var i = (int)(2.5f * 60f) + 2; i < f.Fov.Length; i++)
                {
                    var r1 = (f.Fov[i] - f.Fov[i - 1]) * 60f;
                    var r0 = (f.Fov[i - 1] - f.Fov[i - 2]) * 60f;
                    if (MathF.Abs(r1) > 0.5f * Deg && MathF.Abs(r0) > 0.5f * Deg && MathF.Sign(r1) != MathF.Sign(r0)) reversals++;
                }
                for (var i = (int)(2.5f * 60f); i < f.Reach.Length; i++)
                {
                    reachF = MathF.Max(reachF, f.Reach[i]);
                    reachZ = MathF.Max(reachZ, d.Reach[i]);
                    kneeF = MathF.Max(kneeF, f.KneeReach[i]);
                    if (f.Reach[i] > 1f) outF++;
                    if (d.Reach[i] > 1f) outZ++;
                    lensLeast = MathF.Min(lensLeast, f.Fov[i]);
                    lensMost = MathF.Max(lensMost, f.Fov[i]);
                    spanFrames++;
                }
            }
            Console.WriteLine($"    {name,-31} {sumD / frames:0.000} / {mostD:0.00} → {sumF / frames:0.000} / {mostF:0.00} (not held {sumN / frames:0.000} / {mostN:0.00});  " +
                              $"Zoom follow reach {reachF:0.00} (knees {kneeF:0.00}), out {100.0 * outF / spanFrames:0.0}% of frames, lens {lensLeast / Deg:0.0}-{lensMost / Deg:0.0}° " +
                              $"(reversals {reversals / (spanFrames / 60.0 / 60.0):0.0}/min, range after 3 s up to {wobble / Deg:0.00}°);  " +
                              $"Zoom reach {reachZ:0.00}, out {100.0 * outZ / spanFrames:0.0}%;  view ≤ {rate / Deg:0} °/s, cuts {cuts}");
            Check($"held, {name}: Follow's look-at trails the shot no further than with the same motion not held (mean within 1 cm, most within 2 cm), no cut, view ≤ 60°/s",
                sumF / frames <= sumN / frames + 0.01 && mostF <= mostN + 0.02f && cuts == 0 && rate <= 60.5f * Deg);
            Check($"held, {name}: Zoom follow keeps the head top and the middle of the thighs inside the frame on every frame (2.5-5 s)", outF == 0, $"most {reachF:0.00}");
            if (name.StartsWith("hanging", StringComparison.Ordinal))
                Check("held, twitching: Zoom follow's lens does not breathe with the twitch (no reversal)", reversals == 0, $"{reversals} reversals");
        }

        // Caught from the ground: lying at rest, grabbed at 3 s and lifted to hanging in 0.5 s (the shot changes to the
        // held framing at the same moment and eases over to it), then swinging ±5°. Per 0.5 s after the grab: how far
        // the head top and the middle of the thighs reach toward the edge, most over the 8 azimuths, Zoom → Zoom follow.
        {
            var lying = Topple(+1, 0.8f)(5f);
            var hanging = HeldBody(5f, Vector3.Zero);
            Func<float, Body> caught = t => t < 3f ? lying : Lerp(lying, hanging(t), DeathShotMath.SmoothStep((t - 3f) / 0.5f));
            var bins = new float[2, 6];
            var cuts = 0;
            for (var k = 0; k < 8; k++)
            {
                var d = RunHeld(caught, k * 45f * Deg, held: t => t >= 3f, follow: false, seconds: 6f);
                var f = RunHeld(caught, k * 45f * Deg, held: t => t >= 3f, follow: true, seconds: 6f);
                cuts += f.Cuts;
                if (Verbose && k == 0)
                    for (var i = 3 * 60; i < f.Reach.Length; i += 6)
                        Console.WriteLine($"      t {i / 60f:0.0} reach {f.Reach[i]:0.00} knees {f.KneeReach[i]:0.00} lens {f.Fov[i] / Deg:0.0} lag {f.Lag[i]:0.00} | Zoom reach {d.Reach[i]:0.00} lens {d.Fov[i] / Deg:0.0} lag {d.Lag[i]:0.00}");
                for (var i = 3 * 60; i < f.Reach.Length; i++)
                {
                    var b = Math.Min(5, (i - 3 * 60) / 30);
                    bins[0, b] = MathF.Max(bins[0, b], d.Reach[i]);
                    bins[1, b] = MathF.Max(bins[1, b], f.Reach[i]);
                }
            }
            Console.WriteLine("    caught from the ground, lifted in 0.5 s: head top and mid-thighs reach, most per 0.5 s from the grab (Zoom → Zoom follow): " +
                              string.Join(", ", Enumerable.Range(0, 6).Select(b => $"{3f + b * 0.5f:0.0}s {bins[0, b]:0.00}→{bins[1, b]:0.00}")) + $"; cuts {cuts}");
            // (The grab also changes the shot, from the lying body's to the held framing, and a change of shot is eased
            // by the springs: the frame is not reached at once. What is asked: never further out than Zoom's camera,
            // and inside the frame from 2 s after the grab.)
            var notWorse = true;
            for (var b = 0; b < 6; b++) notWorse &= bins[1, b] <= bins[0, b];
            Check("caught from the ground: Zoom follow never further out than Zoom; the head top and the middle of the thighs inside the frame from 2 s after the grab; no cut",
                notWorse && bins[1, 4] <= 1f && bins[1, 5] <= 1f && cuts == 0);
        }
    }
}
