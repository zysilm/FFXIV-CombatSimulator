using System.Collections.Concurrent;
using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// The death transition (docs/DEATH_SHOTS.md §5.2): unit checks of the Delayed start condition and of the two Focused
/// framings on synthetic fast falls, and the A/B of Focused and Focused (self) against Default over the recorded deaths
/// (how much of the fall the whole body spends inside the picture, how large it is, whether a duel opponent is in the
/// picture), and of Delayed's start against the recorded rest.
///   dotnet run -c Release -- transition        unit checks + recorded A/B (exit code 0 = all gates pass)
///   dotnet run -c Release -- transition --scan  the same, with the Focused (self) candidates its numbers were chosen from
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

    /// <summary>A duel-like camera at the death: 3.4 m from the body's 74% height, 10° above, FoV 0.72.</summary>
    private static (Vector3 Eye, Vector3 Look) DuelStart(float azimuth, float distance = 3.4f)
    {
        var look = new Vector3(0f, 0.74f * 1.65f, 0f);
        return (look + DeathShotMath.OrbitDirection(azimuth, 10f * Deg) * distance, look);
    }

    private sealed record SynthRun(float[] Reach, float[] Size, bool[] Focusing, bool[] Holding, Vector3[] Eye, Vector3[] Look, float[] Fov, float MaxViewRate, int Cuts);

    private static SynthRun RunSynthetic(Func<float, Body> body, float azimuth, DeathShotProfile profile, FallFraming? focused, float seconds = 9f, bool ragdoll = false,
        float startDistance = 3.4f)
    {
        var solver = new DeathShotSolver(new Flat());
        var (eye0, look0) = DuelStart(azimuth, startDistance);
        solver.Begin(eye0, look0, 0.72f);
        const float dt = 1f / 60f;
        var n = (int)(seconds / dt);
        var reach = new float[n];
        var size = new float[n];
        var focusing = new bool[n];
        var holding = new bool[n];
        var eyes = new Vector3[n];
        var looks = new Vector3[n];
        var fovs = new float[n];
        var maxRate = 0f;
        var cuts = 0;
        Vector3? lastDir = null;
        for (var i = 0; i < n; i++)
        {
            var b = body(i * dt);
            var o = solver.Step(new DeathShotInput
            {
                Dt = dt, Points = b.P, Extra = b.Extra, PhysicsStarted = ragdoll && i * dt > 1.2f, ExpectRagdoll = ragdoll, Profile = profile,
                Aspect = Aspect, UserSize = 1f, FrameFall = focused,
            });
            reach[i] = DeathShotSolver.BodyReachOf(o.Eye, o.LookAt, o.Fov, Aspect, b.P, b.Extra);
            size[i] = BodySize(o.Eye, o.LookAt, o.Fov, b.P, b.Extra);
            focusing[i] = o.Focusing;
            holding[i] = o.Holding;
            eyes[i] = o.Eye;
            looks[i] = o.LookAt;
            fovs[i] = o.Fov;
            if (o.Cut) cuts++;
            var dir = Vector3.Normalize(o.LookAt - o.Eye);
            if (lastDir is { } d && i > 0) maxRate = MathF.Max(maxRate, MathF.Acos(Math.Clamp(Vector3.Dot(d, dir), -1f, 1f)) / dt);
            lastDir = dir;
        }
        return new SynthRun(reach, size, focusing, holding, eyes, looks, fovs, maxRate, cuts);
    }

    // ------------------------------------------------------------------ unit checks

    public static int Unit()
    {
        failures = 0;
        Console.WriteLine("death transition — unit checks");
        GateChecks();
        FocusedChecks();
        CloseStartChecks();
        return failures;
    }

    private static void GateChecks()
    {
        var still = StandingBody().P;
        const float dt = 1f / 60f;
        float Run(DeathRestGate gate, Func<float, DeathWait> wait, float seconds)
        {
            for (var t = 0f; t < seconds; t += dt)
                if (gate.Update(wait(t))) return t;
            return float.NaN;
        }

        foreach (var kind in new[] { DeathShotTransition.Default, DeathShotTransition.Focused, DeathShotTransition.FocusedSelf })
        {
            var tr = DeathShotTransitions.Create(kind);
            Check($"{kind}: the shot takes the camera at the moment of death (never waits)", !tr.CanWait && tr.MayBegin(new DeathWait(still, dt, false, true, false)) && tr.Waited == 0f,
                $"CanWait {tr.CanWait}, frames the fall {tr.FramesFall?.Kind.ToString() ?? "no"}");
        }
        Check("Focused frames the fall as Whole, Focused (self) as Self; Default and Delayed do not",
            DeathShotTransitions.Create(DeathShotTransition.Focused).FramesFall == FallFraming.Whole &&
            DeathShotTransitions.Create(DeathShotTransition.FocusedSelf).FramesFall == FallFraming.Self &&
            DeathShotTransitions.Create(DeathShotTransition.Default).FramesFall == null && DeathShotTransitions.Create(DeathShotTransition.Delayed).FramesFall == null);
        Check("an unknown saved value is Default", DeathShotTransitions.Create((DeathShotTransition)7).Kind == DeathShotTransition.Default);
        Check("the saved numbers keep their meaning (Default 0, Focused 1, Delayed 2, Focused (self) 3); the dropdown lists all four",
            (int)DeathShotTransition.Default == 0 && (int)DeathShotTransition.Focused == 1 && (int)DeathShotTransition.Delayed == 2 && (int)DeathShotTransition.FocusedSelf == 3 &&
            DeathShotTransitions.Choices.Length == 4 && DeathShotTransitions.Labels.Length == 4 && DeathShotTransitions.Label(DeathShotTransition.FocusedSelf) == "Focused (self)");

        // Before the death animation starts, a still body is not the death pose; the limit still applies.
        var gate = new DeathRestGate();
        var at = Run(gate, _ => new DeathWait(still, dt, false, false, false), 20f);
        Check("Delayed: a still body before the death animation does not count; the limit ends the wait",
            MathF.Abs(at - DeathRestGate.MaxWait) < 0.05f && gate.Why!.StartsWith("waited the most"), $"ready at {at:0.00} s ({gate.Why})");

        // No ragdoll: the death animation falls for 1.5 s, then holds its loop pose.
        gate = new DeathRestGate();
        var fall = Topple(+1, 1.5f);
        at = Run(gate, t => new DeathWait(fall(t).P, dt, true, false, false), 20f);
        Check("Delayed, no ragdoll: begins once the death pose holds (0.8 s still after the fall ends at 1.5 s)",
            at > 1.5f + SettleDetector.Hold - 0.1f && at < 1.5f + SettleDetector.Hold + 0.4f && gate.Why!.Contains("death pose"), $"ready at {at:0.00} s ({gate.Why})");

        // Ragdoll armed: the animation comes to rest at 1.5 s, the physics starts at 3 s, moves the body for 1 s, rests.
        gate = new DeathRestGate();
        at = Run(gate, t =>
        {
            var p = fall(t).P;
            if (t > 3f) p = p.Offset(new BodyPoints(default, default, default, default, default, default, default) with
            {
                Hips = new Vector3(0f, 0f, 0.3f * DeathShotMath.SmoothStep((t - 3f) / 1f)),
                Head = new Vector3(0f, 0f, 0.3f * DeathShotMath.SmoothStep((t - 3f) / 1f)),
            });
            return new DeathWait(p, dt, true, true, t > 3f);
        }, 20f);
        Check("Delayed, ragdoll: the animation at rest before the physics does not count; begins once the ragdoll rests (moves until 4 s)",
            at > 4f + SettleDetector.Hold - 0.1f && at < 4f + SettleDetector.Hold + 0.5f && gate.Why == "ragdoll at rest", $"ready at {at:0.00} s ({gate.Why})");

        // A body that never comes to rest: the limit.
        gate = new DeathRestGate();
        at = Run(gate, t => new DeathWait(still.Offset(new BodyPoints(new Vector3(0.2f * MathF.Sin(t * 3f), 0f, 0f), default, default, default, default, default, default)), dt, true, false, false), 20f);
        Check("Delayed: a body that never rests is waited for at most the limit", MathF.Abs(at - DeathRestGate.MaxWait) < 0.05f, $"ready at {at:0.00} s ({gate.Why})");

        // Unreadable frames (NaN) only count toward the limit.
        gate = new DeathRestGate();
        var nan = new BodyPoints(new(float.NaN), new(float.NaN), new(float.NaN), new(float.NaN), new(float.NaN), new(float.NaN), new(float.NaN));
        at = Run(gate, _ => new DeathWait(nan, dt, true, false, false), 20f);
        Check("Delayed: a body that cannot be read is waited for at most the limit", MathF.Abs(at - DeathRestGate.MaxWait) < 0.05f, $"ready at {at:0.00} s");
    }

    /// <summary>The two Focused framings, as they are compared with Default.</summary>
    private static readonly FallFraming[] Framings = { FallFraming.Whole, FallFraming.Self };

    /// <summary>Where the opponent of a duel stands for a start camera on <paramref name="azimuth"/>: the duel camera
    /// is behind the player as seen from the opponent, turned 36° to a side (docs/DUEL_CAMERA.md §2, two fighters
    /// ≤ 2.5 m apart), so the opponent is 2.5 m from the hips on the far side, 36° off the line of sight. Its head,
    /// chest and low point (20% of its height). The opponent is behind the body on the line of sight, so some of it
    /// is in nearly every picture of the body (Default's too); what tells the framings apart is whether all of it is:
    /// its head and its low point both inside the picture (the whole figure, as in a two-shot). (The body in front
    /// is not taken to hide it.)</summary>
    private static Vector3[] Opponent(Vector3 hips, float ground, float azimuth)
    {
        var at = new Vector3(hips.X, ground, hips.Z) + DeathShotMath.OrbitDirection(azimuth + MathF.PI - 36f * Deg, 0f) * OpponentDistance;
        return new[] { at + new Vector3(0f, 1.60f, 0f), at + new Vector3(0f, 1.20f, 0f), at + new Vector3(0f, 0.34f, 0f) };
    }

    private const float OpponentDistance = 2.5f;

    /// <summary>The eye going back out this far (m) after it has come in counts as the framing breathing.</summary>
    private const float Rewiden = 0.5f;

    /// <summary>How many of the opponent's three points are inside the picture.</summary>
    private static int OpponentIn(Vector3 eye, Vector3 lookAt, float fov, Vector3[] opponent)
    {
        var n = 0;
        foreach (var o in opponent)
            if (DeathShotSolver.BodyReachOf(eye, lookAt, fov, Aspect, new BodyPoints(o, o, o, o, o, o, o), null) <= 1f) n++;
        return n;
    }

    /// <summary>How large the body is in the picture: the larger of its projected width and height (every point, the
    /// top of the head included) as a part of the frame's width and height (1 = edge to edge, more = it does not fit;
    /// capped at 3). Unlike the reach it does not depend on where in the frame the body sits.</summary>
    private static float BodySize(Vector3 eye, Vector3 lookAt, float fov, in BodyPoints p, IReadOnlyList<Vector3>? extra)
    {
        var fwd = lookAt - eye;
        if (fwd.LengthSquared() < 1e-8f) return 0f;
        fwd = Vector3.Normalize(fwd);
        DynamicCameraSolver.BasisFromForward(fwd, out var right, out var up);
        var tanV = MathF.Tan(fov * 0.5f);
        var tanH = tanV * Aspect;
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        void Of(Vector3 v)
        {
            var q = v - eye;
            var z = Vector3.Dot(q, fwd);
            if (z < 0.05f || !float.IsFinite(z)) return;
            var x = Vector3.Dot(q, right) / (z * tanH);
            var y = Vector3.Dot(q, up) / (z * tanV);
            minX = MathF.Min(minX, x);
            maxX = MathF.Max(maxX, x);
            minY = MathF.Min(minY, y);
            maxY = MathF.Max(maxY, y);
        }
        Of(p.Hips); Of(p.Chest); Of(p.Head); Of(p.ShoulderL); Of(p.ShoulderR); Of(p.FootL); Of(p.FootR);
        var axis = p.Head - p.Chest;
        if (axis.LengthSquared() > 1e-6f) Of(p.Head + Vector3.Normalize(axis) * 0.18f);
        if (extra != null) foreach (var e in extra) Of(e);
        if (minX > maxX) return 0f;
        return MathF.Min(3f, MathF.Max((maxX - minX) * 0.5f, (maxY - minY) * 0.5f));
    }

    private static void FocusedChecks()
    {
        var falls = new (string Name, Func<float, Body> Body, float FallEnd)[]
        {
            ("topple forward 0.5 s", Topple(+1, 0.5f), 0.5f),
            ("topple backward 0.5 s", Topple(-1, 0.5f), 0.5f),
            ("knees then face 0.8 s", Collapse(), 0.8f),
        };
        foreach (var framing in Framings)
        foreach (var profile in new[] { DeathShotProfile.LowClose, DeathShotProfile.LowFace, DeathShotProfile.LowFullBody, DeathShotProfile.HighClose })
        {
            var label = framing.Kind == DeathShotTransition.Focused ? "" : $"{framing.Kind} ";
            foreach (var (name, body, rest) in falls)
            {
                int inDefault = 0, inFocused = 0, frames = 0, cutsF = 0, opponentF = 0, opponentWhole = 0;
                float worstF = 0f, rateF = 0f, endGap = 0f;
                double sizeF = 0, sizeWhole = 0;
                for (var k = 0; k < 8; k++)
                {
                    var az = k * 45f * Deg;
                    var d = RunSynthetic(body, az, profile, null);
                    var f = RunSynthetic(body, az, profile, framing);
                    var w = framing == FallFraming.Whole ? f : RunSynthetic(body, az, profile, FallFraming.Whole);
                    var opponent = Opponent(Vector3.Zero, 0f, az);
                    // The fall: from the death until the body has rested (Default's hold begins), the same frames for both.
                    var end = Array.IndexOf(d.Holding, true);
                    if (end < 0) end = d.Holding.Length;
                    for (var i = 0; i < end; i++)
                    {
                        frames++;
                        if (d.Reach[i] <= 1f) inDefault++;
                        if (f.Reach[i] <= 1f) inFocused++;
                        worstF = MathF.Max(worstF, f.Reach[i]);
                        sizeF += f.Size[i];
                        sizeWhole += w.Size[i];
                        if (OpponentIn(f.Eye[i], f.Look[i], f.Fov[i], opponent) == 3) opponentF++;
                        if (OpponentIn(w.Eye[i], w.Look[i], w.Fov[i], opponent) == 3) opponentWhole++;
                    }
                    if (Verbose)
                    {
                        string Out(float[] r) => string.Join(",", Enumerable.Range(0, end).Where(i => r[i] > 1f).Select(i => i / 60f).GroupBy(x => MathF.Floor(x * 10f) / 10f).Select(g => $"{g.Key:0.0}x{g.Count()}"));
                        Console.WriteLine($"      {label}{name} {DeathShotProfiles.Label(profile)} k{k}: out D [{Out(d.Reach)}] F [{Out(f.Reach)}]");
                    }
                    cutsF += f.Cuts;
                    rateF = MathF.Max(rateF, f.MaxViewRate);
                    endGap = MathF.Max(endGap, Vector3.Distance(d.Eye[^1], f.Eye[^1]) + Vector3.Distance(d.Look[^1], f.Look[^1]));
                    if (k == 0 && profile == DeathShotProfile.LowClose)
                    {
                        var handOver = Array.IndexOf(f.Focusing, false);
                        Check($"{framing.Kind} {name}: frames the fall from the first frame and hands over to the shot when the body rests",
                            f.Focusing[0] && handOver > 0 && f.Holding[handOver], $"hand-over at {handOver / 60f:0.00} s (fall ends {rest:0.0} s)");
                    }
                }
                var pd = 100f * inDefault / frames;
                var pf = 100f * inFocused / frames;
                // A stiff 0.5 s topple straight at the camera outruns any camera held to 3 m/s for a few frames (the
                // two azimuths facing the fall, about 0.4–0.6 s after the death): there it has to beat Default and keep
                // 95% (Focused (self), framed tighter on purpose: 90%); a collapse onto the knees stays in the picture
                // all the way.
                var least = rest < 0.6f ? framing == FallFraming.Whole ? 95f : 90f : 99.5f;
                Check($"{DeathShotProfiles.Label(profile)}, {name}: whole body in the picture during the fall — {framing.Kind} {pf:0.0}% vs Default {pd:0.0}% (8 azimuths)",
                    pf >= least && pf >= pd, $"at least {least:0.0}% and Default's; farthest reach {worstF:0.00}");
                if (framing != FallFraming.Whole)
                    Check($"{DeathShotProfiles.Label(profile)}, {name}: {framing.Kind} frames the body larger than Focused and shows less of the opponent",
                        sizeF > sizeWhole && opponentF <= opponentWhole,
                        $"mean size {sizeF / frames:0.00} vs {sizeWhole / frames:0.00}; the whole opponent in the picture {100f * opponentF / frames:0.0}% vs {100f * opponentWhole / frames:0.0}% of the frames");
                Check($"{DeathShotProfiles.Label(profile)}, {name}: {framing.Kind} has no cut and turns the view at most 60°/s", cutsF == 0 && rateF <= 60f * Deg + 1e-3f,
                    $"cuts {cutsF}, view up to {rateF / Deg:0.0}°/s");
                Check($"{DeathShotProfiles.Label(profile)}, {name}: 8 s after the rest {framing.Kind} is on the same shot as Default", endGap < 0.05f, $"eye + look-at apart by {endGap * 100f:0.0} cm");
            }
        }
    }

    // ------------------------------------------------------------------ the recordings

    /// <summary>What one variant measured for one shot on one recording (over the 8 start azimuths).</summary>
    private sealed class Row
    {
        public int Profile, Variant;
        /// <summary>Opponent: frames with all of the opponent in the picture; OpponentPart: with any of it.</summary>
        public long Frames, In, HeadFeet, Opponent, OpponentPart, Runs, Bad, Compared, Slow, NotLanded;
        /// <summary>Frames with part of the body out of the picture, by time since the death: under 1 s, 1–3 s, later.</summary>
        public readonly long[] Out = new long[3];
        public double Size, Distance;
        /// <summary>Mean size by time since the death (< 1 s, 1–3 s, later): the frames, the sum.</summary>
        public readonly long[] FramesBy = new long[3];
        public readonly double[] SizeBy = new double[3];
        public int Cuts, Pops;
        /// <summary>Runs where, after the first second of the fall, the eye went back out more than <see cref="Rewiden"/>
        /// after it had come in (the framing breathing).</summary>
        public long Rewidened;
        public float Rate, Handover;
    }

    /// <summary>--scan: Focused (self) candidates beside the chosen one (how its numbers were picked).</summary>
    public static bool Scan;

    public static int Recorded(List<Trajectory> all)
    {
        failures = 0;
        var usable = all.Where(t => t.Humanoid && t.Frames.Length >= 2).ToList();
        Console.WriteLine($"death transition — recorded deaths: {usable.Count} trajectories × 8 start azimuths");
        var profiles = new[] { DeathShotProfile.LowClose, DeathShotProfile.LowFace, DeathShotProfile.LowFullBody, DeathShotProfile.MidClose, DeathShotProfile.HighClose, DeathShotProfile.GroundLineClose };
        var variants = new List<(string Name, FallFraming? Framing)> { ("Default", null), ("Focused", FallFraming.Whole), ("FocusedSelf", FallFraming.Self) };
        if (Scan)
            foreach (var memory in new[] { float.PositiveInfinity, 1.5f, 1.0f, 0.8f, 0.5f })
            foreach (var reach in new[] { FallFraming.Self.FootprintReach })
            foreach (var safe in new[] { 0.85f, 0.92f, 0.95f })
            foreach (var keep in new[] { true, false })
            {
                var c = FallFraming.Self with { FootprintReach = reach, SafeFrame = safe, MinDistance = 1.0f, KeepsStartLens = keep, Memory = memory };
                if (c != FallFraming.Self && (float.IsFinite(memory) || safe == 0.85f && keep))
                    variants.Add(($"mem {(float.IsFinite(memory) ? $"{memory:0.0}" : "∞")} reach {reach:0.00} safe {safe:0.00} {(keep ? "start" : "shot")} lens", c));
            }
        var rows = new ConcurrentBag<Row>();
        Parallel.ForEach(usable, t =>
        {
            var world = new RecordedWorld(t);
            var extra = new Vector3[t.Bones.Length - Runners.CoreBones];
            var hips0 = t.Points(t.Frames[0].Runtime).Hips;
            var ground0 = world.GroundBelow(hips0 + new Vector3(0f, 1f, 0f)) ?? hips0.Y - 0.9f;
            for (var p = 0; p < profiles.Length; p++)
            {
                var row = variants.Select((_, v) => new Row { Profile = p, Variant = v }).ToArray();
                for (var k = 0; k < 8; k++)
                {
                    var start = StartCamera.For(t, k);
                    var opponent = Opponent(hips0, ground0, start.Azimuth);
                    var runs = variants.Select(v => Runners.New(t, world, start, profiles[p], out _, frameFall: v.Framing)).ToArray();
                    var d = runs[0];
                    // The fall: from the death until the body first rests (Default's hold), the same frames for all.
                    var end = Array.FindIndex(d, c => c.Holding);
                    if (end < 0) end = d.Length;
                    var restAt = Array.FindIndex(d, c => c.Holding);
                    var later = restAt >= 0 ? Array.FindIndex(t.Frames, x => x.Time >= t.Frames[restAt].Time + 6f) : -1;
                    for (var v = 0; v < runs.Length; v++)
                    {
                        var f = runs[v];
                        var r = row[v];
                        long inRun = 0;
                        // Breathing: after the first second, how far the eye goes back out after it has come in.
                        float least = float.MaxValue, rise = 0f;
                        for (var i = 0; i < end; i++)
                        {
                            var fr = t.Frames[i];
                            if (fr.Time >= 1f)
                            {
                                var dist = Vector3.Distance(f[i].Eye, f[i].LookAt);
                                least = MathF.Min(least, dist);
                                rise = MathF.Max(rise, dist - least);
                            }
                            Array.Copy(fr.Runtime, Runners.CoreBones, extra, 0, extra.Length);
                            var points = t.Points(fr.Runtime);
                            var reach = DeathShotSolver.BodyReachOf(f[i].Eye, f[i].LookAt, f[i].Fov, Aspect, points, extra);
                            r.Frames++;
                            if (reach <= 1f) { r.In++; inRun++; }
                            else r.Out[fr.Time < 1f ? 0 : fr.Time < 3f ? 1 : 2]++;
                            if (HeadAndFeetIn(f[i], points)) r.HeadFeet++;
                            var seen = OpponentIn(f[i].Eye, f[i].LookAt, f[i].Fov, opponent);
                            if (seen > 0) r.OpponentPart++;
                            if (seen == 3) r.Opponent++;
                            var size = BodySize(f[i].Eye, f[i].LookAt, f[i].Fov, points, extra);
                            r.Size += size;
                            var phase = fr.Time < 1f ? 0 : fr.Time < 3f ? 1 : 2;
                            r.FramesBy[phase]++;
                            r.SizeBy[phase] += size;
                            r.Distance += Vector3.Distance(f[i].Eye, f[i].LookAt);
                        }
                        if (end > 0)
                        {
                            r.Runs++;
                            if (inRun < 0.9 * end) r.Bad++;
                            if (rise > Rewiden) r.Rewidened++;
                        }
                        for (var i = 1; i < f.Length; i++)
                        {
                            if (f[i].Cut) r.Cuts++;
                            var dtt = t.Frames[i].Dt;
                            if (dtt > 1e-4f && !f[i].Cut)
                            {
                                var a = Vector3.Normalize(f[i - 1].LookAt - f[i - 1].Eye);
                                var b = Vector3.Normalize(f[i].LookAt - f[i].Eye);
                                r.Rate = MathF.Max(r.Rate, MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1f, 1f)) / dtt);
                            }
                        }
                        r.Pops += f[^1].Pops;
                        var h = Array.FindIndex(f, c => !c.Focusing);
                        if (h > 0) r.Handover = MathF.Max(r.Handover, t.Frames[h].Time);
                        // After the rest a Focused framing is to be on Default's shot: compared where both rest from the
                        // same frame to the end of the recording; "slow" = still more than 5 cm apart 6 s after the rest.
                        if (v > 0 && restAt >= 0 && Array.FindIndex(f, c => c.Holding) == restAt && later >= 0)
                        {
                            r.Compared++;
                            var g6 = Vector3.Distance(d[later].Eye, f[later].Eye);
                            var gEnd = Vector3.Distance(d[^1].Eye, f[^1].Eye) + Vector3.Distance(d[^1].LookAt, f[^1].LookAt);
                            if (g6 > 0.05f) r.Slow++;
                            if (gEnd > 0.05f) r.NotLanded++;
                            if (Verbose && (g6 > 0.05f || gEnd > 0.05f))
                                lock (Console.Out)
                                    Console.WriteLine($"    {variants[v].Name} {DeathShotProfiles.Label(profiles[p])} {t.Name} k{k}: rest {t.Frames[restAt].Time:0.0} s, apart {g6:0.00} m 6 s later, " +
                                                      $"{gEnd:0.00} m at the end ({t.Frames[^1].Time:0.0} s); eye at the rest D {Vector3.Distance(d[restAt].Eye, d[restAt].LookAt):0.0} m / F {Vector3.Distance(f[restAt].Eye, f[restAt].LookAt):0.0} m from the look-at; " +
                                                      $"eye found inside terrain D {d[^1].Pops} F {f[^1].Pops}");
                        }
                    }
                }
                foreach (var r in row) rows.Add(r);
            }
        });

        Console.WriteLine("  fall = from the death until the body first rests (Default's hold), same frames for all; in the picture = every point (22 bones + head top) inside the frame;");
        Console.WriteLine($"  size = the body's extent on the picture, the larger of its width and height as a part of the frame's (1 = edge to edge; more = it does not fit); opponent = a duel opponent {OpponentDistance:0.0} m behind the body, 36° off the line of sight: all of it (head to low point) / any of it in the picture");
        Console.WriteLine($"  {"shot",-18} {"variant",-40} {"fall frames",11} {"whole body",10} {"head+feet",9} {"size",6} {"eye m",6} {"opp. whole",10} {"part",6} {"runs<90%",8} {"rewiden",7} {"cuts-pops",9} {"view max",8} {"size <1s/1-3s/later",15} {"after rest: slow / not on D's shot",34}");
        for (var p = 0; p < profiles.Length; p++)
        {
            double Pct(Row r, long n) => 100.0 * n / Math.Max(1, r.Frames);
            Row Sum(int v)
            {
                var r = rows.Where(x => x.Profile == p && x.Variant == v).ToList();
                var s = new Row { Profile = p, Variant = v, Frames = r.Sum(x => x.Frames), In = r.Sum(x => x.In), HeadFeet = r.Sum(x => x.HeadFeet), Opponent = r.Sum(x => x.Opponent), OpponentPart = r.Sum(x => x.OpponentPart),
                    Runs = r.Sum(x => x.Runs), Bad = r.Sum(x => x.Bad), Compared = r.Sum(x => x.Compared), Slow = r.Sum(x => x.Slow), NotLanded = r.Sum(x => x.NotLanded),
                    Size = r.Sum(x => x.Size), Distance = r.Sum(x => x.Distance), Cuts = r.Sum(x => x.Cuts), Pops = r.Sum(x => x.Pops), Rate = r.Max(x => x.Rate), Rewidened = r.Sum(x => x.Rewidened) };
                for (var i = 0; i < 3; i++)
                {
                    s.Out[i] = r.Sum(x => x.Out[i]);
                    s.FramesBy[i] = r.Sum(x => x.FramesBy[i]);
                    s.SizeBy[i] = r.Sum(x => x.SizeBy[i]);
                }
                return s;
            }
            var sums = Enumerable.Range(0, variants.Count).Select(Sum).ToArray();
            for (var v = 0; v < variants.Count; v++)
            {
                var s = sums[v];
                Console.WriteLine($"  {(v == 0 ? DeathShotProfiles.Label(profiles[p]) : ""),-18} {variants[v].Name,-40} {s.Frames,11} {Pct(s, s.In),9:0.0}% {Pct(s, s.HeadFeet),8:0.0}% " +
                                  $"{s.Size / Math.Max(1, s.Frames),6:0.00} {s.Distance / Math.Max(1, s.Frames),6:0.0} {Pct(s, s.Opponent),9:0.0}% {Pct(s, s.OpponentPart),5:0.0}% {s.Bad,8} {s.Rewidened,7} {s.Cuts - s.Pops,9} {s.Rate / Deg,7:0}° " +
                                  $"{string.Join("/", Enumerable.Range(0, 3).Select(i => $"{s.SizeBy[i] / Math.Max(1, s.FramesBy[i]):0.00}")),15} " +
                                  (v == 0 ? "" : $"{s.Slow,16} / {s.NotLanded} of {s.Compared}"));
            }
            var (dd, ff, ss) = (sums[0], sums[1], sums[2]);
            var label = DeathShotProfiles.Label(profiles[p]);
            // (Since 2026-12-06 both widen with the fall from the camera's distance at the death and leave a quarter of
            // the height of ground, not three quarters laid down at once: the user took a body now and then at the
            // edge for a camera that does not first pull back. Before: ≥ 95%, and Focused above Default.)
            // (Low full body already frames the whole body in Default: there they are to stay within a point of it.)
            Check($"{label}: Focused keeps the whole body in the picture during the fall on ≥ 94% of the frames, not below Default's by more than a point",
                Pct(ff, ff.In) >= 94.0 && Pct(ff, ff.In) >= Pct(dd, dd.In) - 1.0, $"{Pct(ff, ff.In):0.0}% vs {Pct(dd, dd.In):0.0}%");
            Check($"{label}: FocusedSelf keeps the whole body in the picture during the fall on ≥ 94% of the frames, not below Default's by more than a point",
                Pct(ss, ss.In) >= 94.0 && Pct(ss, ss.In) >= Pct(dd, dd.In) - 1.0, $"{Pct(ss, ss.In):0.0}% vs Default {Pct(dd, dd.In):0.0}%, Focused {Pct(ff, ff.In):0.0}%");
            Check($"{label}: FocusedSelf frames the body at least 1.4 × as large as Focused, with the whole opponent in the picture less often",
                ss.Size >= 1.4 * ff.Size && ss.Opponent < ff.Opponent,
                $"size {ss.Size / ss.Frames:0.00} vs {ff.Size / ff.Frames:0.00} (after 3 s {ss.SizeBy[2] / Math.Max(1, ss.FramesBy[2]):0.00} vs {ff.SizeBy[2] / Math.Max(1, ff.FramesBy[2]):0.00}), " +
                $"eye {ss.Distance / ss.Frames:0.0} vs {ff.Distance / ff.Frames:0.0} m, whole opponent {Pct(ss, ss.Opponent):0.0}% vs {Pct(ff, ff.Opponent):0.0}%; breathing (> {Rewiden:0.0} m back out) in {ss.Rewidened} vs {ff.Rewidened} of {ss.Runs} runs");
            foreach (var (s, name) in new[] { (ff, "Focused"), (ss, "FocusedSelf") })
            {
                Check($"{label}: {name} adds no cut (other than the eye found inside terrain)", s.Cuts - s.Pops == 0, $"{s.Cuts - s.Pops}");
                Check($"{label}: {name} ends on Default's shot (≤ 1% of the compared runs apart at the end of the recording)", s.NotLanded <= s.Compared / 100,
                    $"{s.NotLanded} of {s.Compared}");
            }
        }

        string OutBy(int v) => string.Join(" / ", Enumerable.Range(0, 3).Select(i => rows.Where(x => x.Variant == v).Sum(x => x.Out[i])));
        Console.WriteLine($"  frames with part of the body out of the picture, by time since the death (< 1 s / 1-3 s / later), all shots: Default {OutBy(0)}, Focused {OutBy(1)}, FocusedSelf {OutBy(2)}");
        DelayedRecorded(usable);
        return failures;
    }

    /// <summary>Head (top) and both feet inside the picture.</summary>
    private static bool HeadAndFeetIn(in Cam c, in BodyPoints p)
    {
        var axis = p.Head - p.Chest;
        var top = axis.LengthSquared() > 1e-6f ? p.Head + Vector3.Normalize(axis) * 0.18f : p.Head;
        return DeathShotSolver.BodyReachOf(c.Eye, c.LookAt, c.Fov, Aspect, new BodyPoints(top, top, top, p.FootL, p.FootR, p.FootL, p.FootR), null) <= 1f;
    }

    /// <summary>Delayed's start on the recordings: when it lets the shot begin, why, and whether the body was really at
    /// rest then (how far any of its seven points moves over the next second).</summary>
    private static void DelayedRecorded(List<Trajectory> usable)
    {
        var waits = new List<(float Waited, string Why, float MoveAfter, float PhysicsAt, bool BeforePhysics)>();
        foreach (var t in usable)
        {
            var gate = new DeathRestGate();
            var physicsAt = Array.FindIndex(t.Frames, f => f.PhysicsStarted);
            for (var i = 0; i < t.Frames.Length; i++)
            {
                var f = t.Frames[i];
                if (!gate.Update(new DeathWait(t.Points(f.Runtime), f.Dt, true, true, f.PhysicsStarted))) continue;
                var p0 = t.Points(f.Runtime);
                var move = 0f;
                for (var j = i + 1; j < t.Frames.Length && t.Frames[j].Time <= f.Time + 1f; j++)
                    move = MathF.Max(move, t.Points(t.Frames[j].Runtime).MaxDistance(p0));
                waits.Add((gate.Waited, gate.Why!, move, physicsAt >= 0 ? t.Frames[physicsAt].Time : float.NaN, !f.PhysicsStarted));
                break;
            }
        }
        var rested = waits.Where(w => w.Why == "ragdoll at rest").ToList();
        static float Q(List<float> v, float q) => v.Count == 0 ? float.NaN : v.OrderBy(x => x).ElementAt(Math.Min(v.Count - 1, (int)(q * v.Count)));
        Console.WriteLine($"  Delayed on {usable.Count} recordings (death animation from the first frame, ragdoll expected): began in {waits.Count} " +
                          $"({string.Join(", ", waits.GroupBy(w => w.Why).Select(g => $"{g.Key} {g.Count()}"))}); the rest never began inside the recording.");
        if (rested.Count > 0)
            Console.WriteLine($"  ragdoll at rest: waited median {Q(rested.Select(w => w.Waited).ToList(), 0.5f):0.0} s, p90 {Q(rested.Select(w => w.Waited).ToList(), 0.9f):0.0} s " +
                              $"(physics started median {Q(rested.Select(w => w.PhysicsAt).ToList(), 0.5f):0.0} s); the next second the body moved median " +
                              $"{Q(rested.Select(w => w.MoveAfter).ToList(), 0.5f) * 100f:0.0} cm, p95 {Q(rested.Select(w => w.MoveAfter).ToList(), 0.95f) * 100f:0.0} cm.");
        Check("Delayed never begins on a resting animation while a ragdoll is still to come", waits.All(w => !w.BeforePhysics || w.Why.StartsWith("waited")),
            $"{waits.Count(w => w.BeforePhysics && !w.Why.StartsWith("waited"))}");
        Check("Delayed begins with the body at rest (p95 of the next second's movement < 25 cm, the settle detector's 'moved again')",
            rested.Count == 0 || Q(rested.Select(w => w.MoveAfter).ToList(), 0.95f) < SettleDetector.MovedAgain);
    }
}
