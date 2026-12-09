using System.Collections.Concurrent;
using System.Numerics;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// The death transitions Zoom (docs/DEATH_SHOTS.md §5.3) and Zoom follow (§5.4) against Default and Follow: on
/// synthetic falls and over the recorded deaths (every trajectory × 16 start cameras: 8 azimuths × near / far). Per
/// variant: the head top and each knee in the picture, the head top to the knees as a part of the frame's height
/// (mean, p10, p90; all frames and at rest), the lens (least / mean / most), how fast the lens turns (p99 / most, °/s)
/// and how much it shakes (acceleration p99, reversals), how fast the zoom's goal moves and how far the lens is
/// behind it, how far the look-at trails the shot while the body moves, cuts, and how far the eye and the look-at are
/// from the camera the variant is built on (Zoom: Default's; Zoom follow: Follow's; both must be 0) and from Follow's.
///   dotnet run -c Release -- zoom [--verbose]
/// </summary>
internal static partial class Transitions
{
    // ------------------------------------------------------------------ per-frame record of a run

    /// <summary>One frame: the pose and lens handed out, … , the look-at's lag behind the shot's goal (m) and the lens
    /// the zoom is heading for (the variants without a zoom: their own lens).</summary>
    private readonly record struct ZoomFrame(Vector3 Eye, Vector3 Look, float Fov, bool Cut, bool Holding, float Dt,
        BodyPoints P, Vector3 KneeL, Vector3 KneeR, float Scale, bool Fitted, float LookLag, float Target);

    private sealed class ZoomStat
    {
        public long Frames, Head, KneeL, KneeR, All, Cuts, LensJumps, Reversals, Runs, Fitted, Measured, RestFrames, AllRest, Moving, Capped;
        public readonly List<float> Span = new(), SpanRest = new(), Clip = new(), ClipRest = new(), Reach = new(), ReachRest = new(), Fov = new(), FovRest = new(), Rate = new(), OwnRate = new(), Accel = new();
        /// <summary>While the body moves: the look-at's lag (m), how fast the zoom's goal moves (°/s, as the lens' own
        /// turn), how far the lens is behind its goal (zoom space: 0.1 ≈ 10 % of the size).</summary>
        public readonly List<float> Lag = new(), GoalRate = new(), Behind = new();
        public float EyeOff, LookOff, FollowEyeOff, FollowLookOff;
        public long Differs, FollowDiffers, EyeDiffers, FollowEyeDiffers;
        /// <summary>The view turned off the base camera's (a close, §5.3): the angle (°) every frame, and how fast it changes (°/s).</summary>
        public readonly List<float> Turn = new(), TurnRate = new();
        public double Seconds;

        public void Add(ZoomStat o)
        {
            Frames += o.Frames; Head += o.Head; KneeL += o.KneeL; KneeR += o.KneeR; All += o.All; Cuts += o.Cuts; LensJumps += o.LensJumps;
            Reversals += o.Reversals; Runs += o.Runs; Fitted += o.Fitted; Measured += o.Measured; Seconds += o.Seconds; Differs += o.Differs;
            Span.AddRange(o.Span); SpanRest.AddRange(o.SpanRest); Clip.AddRange(o.Clip); ClipRest.AddRange(o.ClipRest); ReachRest.AddRange(o.ReachRest); FovRest.AddRange(o.FovRest); RestFrames += o.RestFrames; AllRest += o.AllRest; Reach.AddRange(o.Reach); Fov.AddRange(o.Fov); Rate.AddRange(o.Rate); OwnRate.AddRange(o.OwnRate); Accel.AddRange(o.Accel);
            Lag.AddRange(o.Lag); GoalRate.AddRange(o.GoalRate); Behind.AddRange(o.Behind); Moving += o.Moving; Capped += o.Capped; FollowDiffers += o.FollowDiffers;
            EyeDiffers += o.EyeDiffers; FollowEyeDiffers += o.FollowEyeDiffers; Turn.AddRange(o.Turn); TurnRate.AddRange(o.TurnRate);
            EyeOff = MathF.Max(EyeOff, o.EyeOff);
            LookOff = MathF.Max(LookOff, o.LookOff);
            FollowEyeOff = MathF.Max(FollowEyeOff, o.FollowEyeOff);
            FollowLookOff = MathF.Max(FollowLookOff, o.FollowLookOff);
        }
    }

    /// <summary>A lens that turns faster than this in a frame is counted as a jump (a hard cut of the lens).</summary>
    private const float LensJumpRate = 60f * Deg;

    /// <summary>The numbers of one run, against the run of the camera it is built on, on the same body
    /// (<paramref name="reference"/>: Default's, or Follow's for Zoom follow), and against Follow's (<paramref name="follow"/>).</summary>
    private static ZoomStat Measure(ZoomFrame[] run, ZoomFrame[] reference, ZoomFrame[] follow)
    {
        var s = new ZoomStat { Runs = 1 };
        float lastRate = float.NaN;
        for (var i = 0; i < run.Length; i++)
        {
            var f = run[i];
            s.Frames++;
            s.Seconds += f.Dt;
            if (f.Fitted) s.Fitted++;
            var head = DeathShotZoom.HeadTopOf(f.P, f.Scale);
            var h = InFrame(f.Eye, f.Look, f.Fov, head);
            var l = InFrame(f.Eye, f.Look, f.Fov, f.KneeL);
            var r = InFrame(f.Eye, f.Look, f.Fov, f.KneeR);
            if (h) s.Head++;
            if (l) s.KneeL++;
            if (r) s.KneeR++;
            if (h && l && r) s.All++;
            DeathShotZoom.Measure(f.Eye, f.Look, f.Fov, f.P, f.KneeL, f.KneeR, f.Scale, Aspect, out var span, out var reach);
            if (float.IsFinite(span))
            {
                s.Measured++;
                s.Span.Add(span);
                s.Reach.Add(reach);
                var clip = Clipped(f.Eye, f.Look, f.Fov, f);
                s.Clip.Add(clip);
                if (f.Holding)
                {
                    s.SpanRest.Add(span);
                    s.ClipRest.Add(clip);
                    s.ReachRest.Add(reach);
                }
            }
            s.Fov.Add(f.Fov / Deg);
            if (f.Holding)
            {
                s.RestFrames++;
                s.FovRest.Add(f.Fov / Deg);
                if (h && l && r) s.AllRest++;
            }
            if (f.Cut) s.Cuts++;
            s.EyeOff = MathF.Max(s.EyeOff, Vector3.Distance(f.Eye, reference[i].Eye));
            s.LookOff = MathF.Max(s.LookOff, Vector3.Distance(f.Look, reference[i].Look));
            if (f.Eye != reference[i].Eye || f.Look != reference[i].Look) s.Differs++;
            if (f.Eye != reference[i].Eye) s.EyeDiffers++;
            if (f.Eye != follow[i].Eye) s.FollowEyeDiffers++;
            var turn = ViewAngle(f, reference[i]);
            s.Turn.Add(turn / Deg);
            if (i > 0 && f.Dt > 1e-4f) s.TurnRate.Add(MathF.Abs(turn - ViewAngle(run[i - 1], reference[i - 1])) / f.Dt / Deg);
            s.FollowEyeOff = MathF.Max(s.FollowEyeOff, Vector3.Distance(f.Eye, follow[i].Eye));
            s.FollowLookOff = MathF.Max(s.FollowLookOff, Vector3.Distance(f.Look, follow[i].Look));
            if (f.Eye != follow[i].Eye || f.Look != follow[i].Look) s.FollowDiffers++;
            var moving = !f.Holding;
            if (moving)
            {
                s.Moving++;
                s.Lag.Add(f.LookLag);
                s.Behind.Add(MathF.Abs(ZoomOf(f.Fov) - ZoomOf(f.Target)));
            }
            if (i == 0 || f.Dt < 1e-4f) continue;
            var rate = (f.Fov - run[i - 1].Fov) / f.Dt;
            s.Rate.Add(MathF.Abs(rate) / Deg);
            // The zoom's own turn: the change of its offset from Default's lens (in zoom space), as degrees of FoV.
            // (As the zoom caps it: in zoom space, at the lens of Default's this frame with last frame's offset.)
            var lastOffset = ZoomOf(run[i - 1].Fov) - ZoomOf(reference[i - 1].Fov);
            var own = ZoomOf(f.Fov) - ZoomOf(reference[i].Fov) - lastOffset;
            var ownRate = MathF.Abs(own) * MathF.Sin(2f * MathF.Atan(MathF.Exp(ZoomOf(reference[i].Fov) + lastOffset))) / f.Dt / Deg;
            s.OwnRate.Add(ownRate);
            if (ownRate >= 0.98f * DeathShotZoom.MaxRate / Deg) s.Capped++;
            if (moving && !run[i - 1].Holding)
            {
                // The goal's own move: the change of its offset from the base camera's lens, as the lens' own turn.
                var goal = ZoomOf(f.Target) - ZoomOf(reference[i].Fov) - (ZoomOf(run[i - 1].Target) - ZoomOf(reference[i - 1].Fov));
                s.GoalRate.Add(MathF.Abs(goal) * MathF.Sin(f.Target) / f.Dt / Deg);
            }
            if (MathF.Abs(rate) > LensJumpRate) s.LensJumps++;
            if (float.IsFinite(lastRate))
            {
                s.Accel.Add(MathF.Abs(rate - lastRate) / f.Dt / Deg);
                // A reversal: the lens turns one way, then the other, both faster than 0.5°/s.
                if (MathF.Abs(rate) > 0.5f * Deg && MathF.Abs(lastRate) > 0.5f * Deg && MathF.Sign(rate) != MathF.Sign(lastRate)) s.Reversals++;
            }
            lastRate = rate;
        }
        return s;
    }

    private static float ZoomOf(float fov) => MathF.Log(MathF.Tan(fov * 0.5f));

    /// <summary>The angle between two frames' views (radians).</summary>
    private static float ViewAngle(in ZoomFrame a, in ZoomFrame b)
    {
        var u = a.Look - a.Eye;
        var v = b.Look - b.Eye;
        if (u.LengthSquared() < 1e-12f || v.LengthSquared() < 1e-12f) return 0f;
        return MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(u), Vector3.Normalize(v)), -1f, 1f));
    }

    /// <summary>The head top to the knees, vertical, as a part of the frame's height, counting only what is inside the
    /// frame (a body cut off by the edge fills no more than the frame).</summary>
    private static float Clipped(Vector3 eye, Vector3 look, float fov, in ZoomFrame f)
    {
        var fwd = Vector3.Normalize(look - eye);
        CombatSimulator.Camera.DynamicCameraSolver.BasisFromForward(fwd, out _, out var up);
        var tanV = MathF.Tan(fov * 0.5f);
        float low = float.MaxValue, high = float.MinValue;
        foreach (var p in new[] { DeathShotZoom.HeadTopOf(f.P, f.Scale), f.KneeL, f.KneeR })
        {
            var v = p - eye;
            var y = Vector3.Dot(v, up) / (Vector3.Dot(v, fwd) * tanV);
            low = MathF.Min(low, y);
            high = MathF.Max(high, y);
        }
        return MathF.Max(0f, MathF.Min(high, 1f) - MathF.Max(low, -1f)) * 0.5f;
    }

    private static bool InFrame(Vector3 eye, Vector3 look, float fov, Vector3 p) =>
        DeathShotSolver.BodyReachOf(eye, look, fov, Aspect, new BodyPoints(p, p, p, p, p, p, p), null) <= 1f;

    /// <summary>Default's frames with Zoom's lens on them: the zoom fed exactly what the plugin feeds it.</summary>
    private static ZoomFrame[] Zoomed(ZoomFrame[] reference, IReadOnlyList<DeathShotOutput> outputs, float aspect, Func<int, (Vector3? L, Vector3? R)>? knees = null,
        IDeathShotWorld? world = null, float userSize = 1f)
    {
        var zoom = new DeathShotZoom();
        var run = new ZoomFrame[reference.Length];
        for (var i = 0; i < run.Length; i++)
        {
            var f = reference[i];
            var (kl, kr) = knees?.Invoke(i) ?? ((Vector3?)f.KneeL, (Vector3?)f.KneeR);
            var fov = zoom.Step(outputs[i], f.P, kl, kr, f.Scale, aspect, userSize, f.Dt, world);
            run[i] = f with { Fov = fov, Look = zoom.LookAt, Fitted = zoom.Fitted, Target = zoom.TargetFov };
        }
        return run;
    }

    // ------------------------------------------------------------------ synthetic

    private static (ZoomFrame[] Frames, DeathShotOutput[] Outputs) RunSyntheticZoom(Func<float, Body> body, float azimuth, DeathShotProfile profile, bool follow, float startDistance, float seconds = 9f)
    {
        var solver = new DeathShotSolver(new Flat());
        var (eye0, look0) = DuelStart(azimuth, startDistance);
        solver.Begin(eye0, look0, 0.72f);
        const float dt = 1f / 60f;
        var n = (int)(seconds / dt);
        var frames = new ZoomFrame[n];
        var outputs = new DeathShotOutput[n];
        for (var i = 0; i < n; i++)
        {
            var b = body(i * dt);
            var o = solver.Step(new DeathShotInput { Dt = dt, Points = b.P, Extra = b.Extra, Profile = profile, Aspect = Aspect, UserSize = 1f, Follow = follow });
            outputs[i] = o;
            // (The synthetic bodies carry the knees as their first two extra points. A shot zoomed to the feet is
            // measured on the feet in their place: the "knees" of these runs are the lower end of what the zoom fits.)
            var feet = ShotRecipe.Of(profile).ZoomSpan == ZoomSpan.HeadToFeet;
            frames[i] = new ZoomFrame(o.Eye, o.LookAt, o.Fov, o.Cut, o.Holding, dt, b.P, feet ? b.P.FootL : b.Extra[0], feet ? b.P.FootR : b.Extra[1], solver.BodyScale, false, o.LookLag, o.Fov);
        }
        return (frames, outputs);
    }

    /// <summary>A body lying on its back far from where the camera starts: the shot comes in to its own distance,
    /// and the zoom narrows the lens on it.</summary>
    private static Func<float, Body> LyingStill() => _ => Topple(-1, 0.8f)(5f);

    public static int ZoomUnit()
    {
        failures = 0;
        Console.WriteLine("death transition Zoom — unit checks");
        var still = StandingBody();
        var lying = LyingStill();

        // Eye and look-at are the base camera's by construction (Zoom: Default's; Zoom follow: Follow's); the lens moves
        // within its bounds, smoothly. A lying body and a body that falls (Follow carries the camera with it).
        foreach (var follow in new[] { false, true })
        {
            var (name, baseName) = follow ? ("Zoom follow", "Follow") : ("Zoom", "Default");
            var ok = true;
            float most = 0f, least = float.MaxValue, rate = 0f, turnMost = 0f, turnRate = 0f;
            foreach (var body in new[] { lying, Topple(+1, 0.8f), KnockedBack() })
            foreach (var profile in DeathShotProfiles.Choices)
            for (var k = 0; k < 8; k++)
            {
                var (d, o) = RunSyntheticZoom(body, k * 45f * Deg, profile, follow, 2.2f, 6f);
                var z = Zoomed(d, o, Aspect, world: new Flat());
                var aims = DeathShotZoom.Aims(ShotRecipe.Of(profile));
                for (var i = 0; i < z.Length; i++)
                {
                    // (A close turns the view from the base camera's eye onto the head-to-knees span, §5.3.)
                    ok &= z[i].Eye == d[i].Eye && (aims || z[i].Look == d[i].Look);
                    var turn = ViewAngle(z[i], d[i]);
                    turnMost = MathF.Max(turnMost, turn);
                    if (i > 0) turnRate = MathF.Max(turnRate, MathF.Abs(turn - ViewAngle(z[i - 1], d[i - 1])) / z[i].Dt);
                    // (The zoom's own turn: the change of its offset from the base camera's lens, in degrees as the zoom
                    // caps it: at the lens of the base camera's this frame with last frame's offset; as Measure.)
                    if (i > 0)
                    {
                        var lastOffset = ZoomOf(z[i - 1].Fov) - ZoomOf(d[i - 1].Fov);
                        rate = MathF.Max(rate, MathF.Abs(ZoomOf(z[i].Fov) - ZoomOf(d[i].Fov) - lastOffset) *
                                               MathF.Sin(2f * MathF.Atan(MathF.Exp(ZoomOf(d[i].Fov) + lastOffset))) / z[i].Dt);
                    }
                    most = MathF.Max(most, MathF.Tan(z[i].Fov * 0.5f) / MathF.Tan(o[i].Fov * 0.5f));
                    least = MathF.Min(least, z[i].Fov);
                }
            }
            Check($"{name}: eye bit for bit {baseName}'s, the look-at too on every shot but the closes (every shot, 8 azimuths, a lying, a toppling and a knocked-back body)", ok);
            Check($"{name}: a close's view turned off {baseName}'s by at most 30°, the turn never faster than 15°/s (+1%)",
                turnMost <= MathF.Atan(DeathShotZoom.MaxAim) + 1e-3f && turnRate <= DeathShotZoom.MaxRate * 1.01f,
                $"most {turnMost / Deg:0.0}°, fastest {turnRate / Deg:0.0}°/s");
            Check($"{name}: the lens never narrower than 15°, never wider than ×1.35 of {baseName}'s (tan), its own turn never faster than 15°/s (+1%)",
                least >= DeathShotZoom.MinFov - 1e-4f && most <= DeathShotZoom.WidenLimit + 1e-3f && rate <= DeathShotZoom.MaxRate * 1.01f,
                $"narrowest {least / Deg:0.0}°, widest ×{most:0.000}, fastest {rate / Deg:0.0}°/s");
        }

        // Knees not readable: the base camera's lens, bit for bit (a shot zoomed to the feet needs no knees: it is fitted all the same).
        foreach (var follow in new[] { false, true })
        {
            var ok = true;
            foreach (var profile in DeathShotProfiles.Choices)
            {
                var (d, o) = RunSyntheticZoom(Topple(+1, 0.8f), 0.7f, profile, follow, 2.2f, 4f);
                var z = Zoomed(d, o, Aspect, _ => (null, null));
                ok &= ShotRecipe.Of(profile).ZoomSpan == ZoomSpan.HeadToFeet
                    ? z.All(f => f.Fitted)
                    : z.Select(f => f.Fov).SequenceEqual(d.Select(f => f.Fov)) && z.All(f => !f.Fitted);
            }
            Check($"{(follow ? "Zoom follow" : "Zoom")}: knees not readable: the lens is {(follow ? "Follow" : "Default")}'s, bit for bit (every shot zoomed to the knees; Low-mid full body, zoomed to the feet, still fitted)", ok);
        }

        // A lying body seen from Low close: the body fills more of the frame than with Default's lens, and at rest the
        // head top and both knees sit inside the safe frame.
        {
            double spanD = 0, spanZ = 0;
            var n = 0;
            var inside = true;
            for (var k = 0; k < 8; k++)
            {
                var (d, o) = RunSyntheticZoom(lying, k * 45f * Deg, DeathShotProfile.LowFullBody, false, 5f, 9f);
                var z = Zoomed(d, o, Aspect, world: new Flat());
                var last = z[^1];
                DeathShotZoom.Measure(d[^1].Eye, d[^1].Look, d[^1].Fov, d[^1].P, d[^1].KneeL, d[^1].KneeR, d[^1].Scale, Aspect, out var sd, out _);
                DeathShotZoom.Measure(last.Eye, last.Look, last.Fov, last.P, last.KneeL, last.KneeR, last.Scale, Aspect, out var sz, out var rz);
                spanD += sd;
                spanZ += sz;
                n++;
                inside &= rz <= 0.95f || last.Fov <= DeathShotZoom.MinFov + 1e-3f;
                if (Verbose) Console.WriteLine($"      azimuth {k * 45}°: Default lens {d[^1].Fov / Deg:0.0}° span {sd:0.000}; Zoom lens {last.Fov / Deg:0.0}° span {sz:0.000} reach {rz:0.000}");
            }
            Console.WriteLine($"    lying body, Low full body from 5 m, 8 azimuths, at 9 s: head top to knees {100 * spanD / n:0.0}% → {100 * spanZ / n:0.0}% of the frame's height");
            Check("a lying body (Low full body): Zoom fills more of the frame than Default, head top and knees inside 0.95 of the way to the edge at rest", spanZ > spanD && inside);
        }

        // A body that does not move: the lens settles and stays.
        {
            var drift = 0f;
            for (var k = 0; k < 8; k++)
            {
                var (d, o) = RunSyntheticZoom(_ => still, k * 45f * Deg, DeathShotProfile.LowClose, false, 2.2f, 16f);
                var z = Zoomed(d, o, Aspect, world: new Flat());
                for (var i = z.Length - 120; i < z.Length; i++) drift = MathF.Max(drift, MathF.Abs(z[i].Fov - z[^1].Fov));
            }
            Check("a body that does not move: the lens stands still once arrived (last 2 s)", drift < 0.01f * Deg, $"{drift / Deg:0.0000}°");
        }

        // A twitching body: the lens does not breathe with it.
        {
            var wobble = 0f;
            for (var k = 0; k < 8; k++)
            {
                var (d, o) = RunSyntheticZoom(Twitching(), k * 45f * Deg, DeathShotProfile.LowClose, false, 2.2f, 8f);
                var z = Zoomed(d, o, Aspect, world: new Flat());
                var from = 5 * 60;
                var mean = z.Skip(from).Average(f => f.Fov);
                for (var i = from; i < z.Length; i++) wobble = MathF.Max(wobble, MathF.Abs(z[i].Fov - (float)mean));
            }
            Check("a twitching body (±1.5 cm, 9 Hz): the lens moves less than ±0.1° after 5 s", wobble < 0.1f * Deg, $"±{wobble / Deg:0.000}°");
        }
        return failures;
    }

    /// <summary>The synthetic falls: Default, Follow, Zoom, Zoom follow side by side.</summary>
    public static int ZoomSynthetic()
    {
        failures = 0;
        var falls = new (string Name, Func<float, Body> Body)[]
        {
            ("stiff forward 0.8 s", Topple(+1, 0.8f)),
            ("stiff backward 0.8 s", Topple(-1, 0.8f)),
            ("knees then face", Collapse()),
            ("in place", Crumple()),
            ("knocked back 3 m", KnockedBack()),
            ("twitching", Twitching()),
        };
        var profiles = new[] { DeathShotProfile.LowClose, DeathShotProfile.LowFullBody, DeathShotProfile.LowMidClose, DeathShotProfile.LowMidFullBody, DeathShotProfile.MidClose, DeathShotProfile.GroundLineClose, DeathShotProfile.GroundLineFullBody };
        Console.WriteLine("death transition Zoom — synthetic falls (flat ground, 8 start azimuths × start 2.2 / 3.4 m, lens 41°, 9 s), every shot below pooled");
        Header();
        foreach (var (name, body) in falls)
        {
            var stats = NewStats();
            foreach (var start in new[] { 2.2f, 3.4f })
            foreach (var profile in profiles)
            for (var k = 0; k < 8; k++)
            {
                var (d, o) = RunSyntheticZoom(body, k * 45f * Deg, profile, false, start);
                var (f, fo) = RunSyntheticZoom(body, k * 45f * Deg, profile, true, start);
                var z = Zoomed(d, o, Aspect, world: new Flat());
                var zf = Zoomed(f, fo, Aspect, world: new Flat());
                stats[0].Add(Measure(d, d, f));
                stats[1].Add(Measure(f, d, f));
                stats[2].Add(Measure(z, d, f));
                stats[3].Add(Measure(zf, f, f));
                if (Verbose) Missed(name, profile, start, k, zf, f);
            }
            Rows(name, stats);
            Gates(name, stats, followSlack: 2.0, aims: profiles.Any(p => DeathShotZoom.Aims(ShotRecipe.Of(p))));
        }
        return failures;
    }

    /// <summary>--verbose: the frames where the zoomed run loses the head top or a knee that its base camera's lens
    /// keeps in the picture (when, and how far the lens is from its goal then).</summary>
    private static void Missed(string name, DeathShotProfile profile, float start, int k, ZoomFrame[] run, ZoomFrame[] reference)
    {
        bool All(in ZoomFrame f) => InFrame(f.Eye, f.Look, f.Fov, DeathShotZoom.HeadTopOf(f.P, f.Scale)) && InFrame(f.Eye, f.Look, f.Fov, f.KneeL) && InFrame(f.Eye, f.Look, f.Fov, f.KneeR);
        var lost = new List<int>();
        for (var i = 0; i < run.Length; i++)
            if (!All(run[i]) && All(reference[i])) lost.Add(i);
        if (lost.Count == 0) return;
        var worst = lost.MaxBy(i => ZoomOf(run[i].Target) - ZoomOf(run[i].Fov));
        Console.WriteLine($"      {name}, {DeathShotProfiles.Label(profile)}, start {start} m, azimuth {k * 45}°: {lost.Count} frames lost, " +
                          $"{lost[0] * run[0].Dt:0.00}–{lost[^1] * run[0].Dt:0.00} s; at {worst * run[0].Dt:0.00} s lens {run[worst].Fov / Deg:0.0}° → target {run[worst].Target / Deg:0.0}° (base {reference[worst].Fov / Deg:0.0}°)");
    }

    // ------------------------------------------------------------------ the recordings

    public static int ZoomRecorded(List<Trajectory> all)
    {
        failures = 0;
        var usable = all.Where(t => t.Humanoid && t.Frames.Length >= 2).ToList();
        if (usable.Count == 0) return 0;
        // Which bone is the knee: the lengths along the leg (hips → j_asi_a → j_asi_b → j_asi_c → j_asi_d), first frames.
        {
            var names = new[] { "j_kosi", "j_asi_a_l", "j_asi_b_l", "j_asi_c_l", "j_asi_d_l" };
            var sums = new double[names.Length - 1];
            var count = 0;
            foreach (var t in usable)
            {
                var idx = names.Select(t.BoneIndex).ToArray();
                if (idx.Any(i => i < 0)) continue;
                var b = t.Frames[0].Bone;
                for (var j = 0; j + 1 < idx.Length; j++) sums[j] += Vector3.Distance(b[idx[j]], b[idx[j + 1]]);
                count++;
            }
            Console.WriteLine($"leg bones, mean length over {count} recordings: " + string.Join(", ", sums.Select((s, j) => $"{names[j]}→{names[j + 1]} {s / count:0.000} m")));
        }
        var profiles = new[] { DeathShotProfile.GroundLineClose, DeathShotProfile.GroundLineFullBody, DeathShotProfile.LowClose, DeathShotProfile.LowFullBody, DeathShotProfile.LowMidClose, DeathShotProfile.MidClose, DeathShotProfile.HighClose, DeathShotProfile.LowMidFullBody };
        Console.WriteLine($"death transitions Zoom, Zoom follow — Default, Follow, Zoom, Zoom follow over the recorded deaths: {usable.Count} trajectories × 16 start cameras (8 azimuths × near 2.2 m / far 5 m)");
        Console.WriteLine("  head / knee L / knee R / all three = frames with the point inside the picture (%); span = head top to knees, vertical, as a part of the frame's height:");
        Console.WriteLine("  mean / p10 / p90 over every frame, and the mean at rest; reach = how far the furthest of the three reaches toward the edge (mean; 1 = the edge);");
        Console.WriteLine("  lens = least / mean / most (°); rate = how fast the lens turns, p99 / most (°/s); accel p99 (°/s²); rev = reversals of the lens a minute;");
        Console.WriteLine("  jumps = frames the lens turns faster than 60°/s; cuts = cut frames of the pose; eye/look = most distance from the base camera's (Default's; Zoom follow: Follow's) (m), and frames that differ at all;");
        Console.WriteLine("  while the body moves: lag = the look-at behind the shot's goal, mean / p90 (m); goal = how fast the zoom's goal moves, p99 (°/s); behind = the lens behind its goal, mean / p90 (zoom space: 0.10 ≈ 10 % of the size);");
        Console.WriteLine("  cap = frames the zoom turns at its 15°/s cap (%); vsFollow = most distance of the eye / look-at from Follow's (m), and frames that differ.");
        Header();
        var totals = NewStats();
        foreach (var profile in profiles)
        {
            var bag = new ConcurrentBag<(int V, ZoomStat S)>();
            Parallel.ForEach(usable, t =>
            {
                var world = new RecordedWorld(t);
                int kl = t.BoneIndex(DeathShotZoom.KneeBones[0]), kr = t.BoneIndex(DeathShotZoom.KneeBones[1]);
                for (var k = 0; k < 16; k++)
                {
                    var start = k < 8 ? StartCamera.Near(t, k) : StartCamera.For(t, k - 8);
                    var (d, o) = RunRecorded(t, world, start, profile, false, kl, kr);
                    var (f, fo) = RunRecorded(t, world, start, profile, true, kl, kr);
                    var noKnees = kl < 0 || kr < 0 ? (Func<int, (Vector3?, Vector3?)>)(_ => (null, null)) : null;
                    var z = Zoomed(d, o, Aspect, noKnees, world);
                    var zf = Zoomed(f, fo, Aspect, noKnees, world);
                    bag.Add((0, Measure(d, d, f)));
                    bag.Add((1, Measure(f, d, f)));
                    bag.Add((2, Measure(z, d, f)));
                    bag.Add((3, Measure(zf, f, f)));
                }
            });
            var stats = NewStats();
            foreach (var (v, s) in bag) stats[v].Add(s);
            for (var v = 0; v < stats.Length; v++) totals[v].Add(stats[v]);
            Rows(DeathShotProfiles.Label(profile), stats);
            // (A shot zoomed to the feet: 1.5 points. The feet are the far ends of the body: while Follow carries the
            // look-at with the falling body the feet cross the edge a little more often than with Zoom: 1.2–1.3 points
            // on Low full body and Ground line full body.)
            Gates(DeathShotProfiles.Label(profile), stats, zoomSlack: ShotRecipe.Of(profile).ZoomSpan == ZoomSpan.HeadToFeet ? 1.5 : 1.0, aims: DeathShotZoom.Aims(ShotRecipe.Of(profile)));
        }
        Rows("all shots", totals);
        return failures;
    }

    /// <summary>One run of the solver over a recording (as <see cref="Runners.New"/>, no input), kept with its outputs.</summary>
    private static (ZoomFrame[] Frames, DeathShotOutput[] Outputs) RunRecorded(Trajectory t, RecordedWorld world, StartCamera start, DeathShotProfile profile, bool follow, int kneeL, int kneeR)
    {
        var solver = new DeathShotSolver(world);
        solver.Begin(start.Eye, start.LookAt, start.Fov);
        var frames = new ZoomFrame[t.Frames.Length];
        var outputs = new DeathShotOutput[t.Frames.Length];
        var extra = new Vector3[t.Bones.Length - Runners.CoreBones];
        var wasPhysics = false;
        for (var i = 0; i < t.Frames.Length; i++)
        {
            var f = t.Frames[i];
            Array.Copy(f.Runtime, Runners.CoreBones, extra, 0, extra.Length);
            var switching = f.PhysicsStarted && !wasPhysics;
            wasPhysics = f.PhysicsStarted;
            var p = t.Points(f.Runtime);
            var o = solver.Step(new DeathShotInput
            {
                PreviousSource = switching ? t.Points(f.Bone) : null,
                PreviousSourceExtra = switching ? f.Bone.Skip(Runners.CoreBones).ToArray() : null,
                Dt = f.Dt, Points = p, Extra = extra, PhysicsStarted = f.PhysicsStarted, ExpectRagdoll = true,
                Profile = profile, Aspect = Aspect, UserSize = 1f, Follow = follow,
            });
            outputs[i] = o;
            var nan = new Vector3(float.NaN);
            // (A shot zoomed to the feet: the feet in the knees' place, as in RunSyntheticZoom.)
            var feet = ShotRecipe.Of(profile).ZoomSpan == ZoomSpan.HeadToFeet;
            frames[i] = new ZoomFrame(o.Eye, o.LookAt, o.Fov, o.Cut, o.Holding, f.Dt, p,
                feet ? p.FootL : kneeL >= 0 ? f.Runtime[kneeL] : nan, feet ? p.FootR : kneeR >= 0 ? f.Runtime[kneeR] : nan, solver.BodyScale, false, o.LookLag, o.Fov);
        }
        return (frames, outputs);
    }

    // ------------------------------------------------------------------ table

    private static readonly string[] VariantNames = { "Default", "Follow", "Zoom", "Zoom follow" };

    private static ZoomStat[] NewStats() => VariantNames.Select(_ => new ZoomStat()).ToArray();

    private static void Header() =>
        Console.WriteLine($"  {"",-22} {"variant",-11} {"head/kneeL/kneeR/all %",24} {"span mean/p10/p90",19} {"rest",5} {"clip",5} {"rest",5} {"all@rest",8} {"reach@rest",10} {"lens@rest",9} {"reach",6} {"lens °",17} {"rate °/s",12} {"own",5} {"acc",5} {"rev",5} {"jumps",5} {"cuts",4} {"eye/look m, frames",22} " +
                          $"{"lag m",11} {"goal",5} {"behind",11} {"cap",4} {"vsFollow m, frames",22} {"turn ° mean/most, °/s",22}");

    private static void Rows(string name, ZoomStat[] stats)
    {
        for (var v = 0; v < stats.Length; v++)
        {
            var s = stats[v];
            string Pct(long n) => s.Frames > 0 ? (100.0 * n / s.Frames).ToString("0.0") : "–";
            var minutes = s.Seconds / 60.0;
            Console.WriteLine($"  {name,-22} {VariantNames[v],-11} {Pct(s.Head),5}/{Pct(s.KneeL),5}/{Pct(s.KneeR),5}/{Pct(s.All),5} " +
                              $"{Mean(s.Span),5:0.000}/{P(s.Span, 0.1f),5:0.000}/{P(s.Span, 0.9f),5:0.000} {Mean(s.SpanRest),5:0.000} {Mean(s.Clip),5:0.000} {Mean(s.ClipRest),5:0.000} {(s.RestFrames > 0 ? 100.0 * s.AllRest / s.RestFrames : double.NaN),8:0.0} {Mean(s.ReachRest),10:0.00} {Mean(s.FovRest),9:0.0} {Mean(s.Reach),6:0.00} " +
                              $"{(s.Fov.Count > 0 ? s.Fov.Min() : float.NaN),5:0.0}/{Mean(s.Fov),5:0.0}/{Most(s.Fov),5:0.0} {P(s.Rate, 0.99f),5:0.0}/{Most(s.Rate),5:0.0} {Most(s.OwnRate),5:0.0} " +
                              $"{P(s.Accel, 0.99f),5:0} {(minutes > 0 ? s.Reversals / minutes : 0),5:0.0} {s.LensJumps,5} {s.Cuts,4} {s.EyeOff,7:0.000}/{s.LookOff,6:0.000} {s.Differs,7} " +
                              $"{Mean(s.Lag),5:0.000}/{P(s.Lag, 0.9f),5:0.000} {P(s.GoalRate, 0.99f),5:0.0} {Mean(s.Behind),5:0.000}/{P(s.Behind, 0.9f),5:0.000} {(s.Frames > 0 ? 100.0 * s.Capped / s.Frames : 0),4:0.0} " +
                              $"{s.FollowEyeOff,7:0.000}/{s.FollowLookOff,6:0.000} {s.FollowDiffers,7} {Mean(s.Turn),6:0.00}/{Most(s.Turn),6:0.00} {Most(s.TurnRate),6:0.0}");
        }
    }

    /// <summary>The gates of Zoom (against Default) and of Zoom follow (against Follow): the base camera exactly; the
    /// lens inside its bounds, under its rate, without jumps; the head top to the knees filling no less of the frame
    /// than the base camera's lens on average; the three points in the picture no less often than with it (within a
    /// point). Zoom follow also against Zoom: the three points in the picture no less often (within a point).
    /// <paramref name="followSlack"/>: the points Zoom follow may fall below Follow in the picture (1; on the synthetic
    /// falls 2: the crumple in place on the ground-line shots, where Follow's eye keeps closing in after the body lies
    /// down and the lens' 0.5 s spring trails the widening goal, docs/DEATH_SHOTS.md §5.4). <paramref name="aims"/>: the
    /// shot is a close, which also turns the view from the base camera's eye onto the head-to-knees span (§5.3): its
    /// eye is the base camera's, its look-at is not; the turn is held under the zoom's rate.</summary>
    private static void Gates(string name, ZoomStat[] stats, double followSlack = 1.0, double zoomSlack = 1.0, bool aims = false)
    {
        double Frac(long n, ZoomStat s) => s.Frames > 0 ? 100.0 * n / s.Frames : 100.0;
        Check($"{name}: Zoom follow: head top and both knees (feet) in the picture no less than {zoomSlack:0.0} point(s) below Zoom's",
            Frac(stats[3].All, stats[3]) >= Frac(stats[2].All, stats[2]) - zoomSlack, $"{Frac(stats[2].All, stats[2]):0.0} → {Frac(stats[3].All, stats[3]):0.0}%");
        foreach (var (b, z, zoomName, baseName, slack) in new[] { (stats[0], stats[2], "Zoom", "Default", 1.0), (stats[1], stats[3], "Zoom follow", "Follow", followSlack) })
        {
            if (aims)
                Check($"{name}: {zoomName}'s eye is {baseName}'s, every frame; the view turned onto the span no faster than 15°/s (+1%)",
                    z.EyeDiffers == 0 && z.EyeOff == 0f && Most(z.TurnRate) <= DeathShotZoom.MaxRate / Deg * 1.01f,
                    $"turn mean {Mean(z.Turn):0.00}°, most {Most(z.Turn):0.00}°, fastest {Most(z.TurnRate):0.0}°/s; look-at at most {z.LookOff:0.000} m off");
            else
                Check($"{name}: {zoomName}'s eye and look-at are {baseName}'s, every frame", z.Differs == 0 && z.EyeOff == 0f && z.LookOff == 0f);
            Check($"{name}: {zoomName}'s lens ≥ 15°, its own turn ≤ 15°/s (+1%), no jump, no more cuts than {baseName}",
                (z.Fov.Count == 0 || z.Fov.Min() >= DeathShotZoom.MinFov / Deg - 1e-3f) && Most(z.OwnRate) <= DeathShotZoom.MaxRate / Deg * 1.01f && z.LensJumps == 0 && z.Cuts <= b.Cuts,
                $"least {(z.Fov.Count > 0 ? z.Fov.Min() : float.NaN):0.0}°, own turn at most {Most(z.OwnRate):0.0}°/s (with {baseName}'s own {Most(z.Rate):0.0}°/s), jumps {z.LensJumps}, cuts {b.Cuts} → {z.Cuts}");
            Check($"{name}: {zoomName}: head top to knees fill no less of the frame than with {baseName} (mean span inside the frame, within 0.01)", Mean(z.Clip) >= Mean(b.Clip) - 0.01f,
                $"{Mean(b.Clip):0.000} → {Mean(z.Clip):0.000}");
            Check($"{name}: {zoomName}: head top and both knees in the picture no less than {slack:0} point{(slack > 1 ? "s" : "")} below {baseName}'s",
                Frac(z.All, z) >= Frac(b.All, b) - slack, $"{Frac(b.All, b):0.0} → {Frac(z.All, z):0.0}%");
        }
        var zf = stats[3];
        Check($"{name}: Zoom follow's eye{(aims ? "" : " and look-at")} {(aims ? "is" : "are")} Follow's, every frame (against the Follow run itself)",
            aims ? zf.FollowEyeDiffers == 0 && zf.FollowEyeOff == 0f : zf.FollowDiffers == 0 && zf.FollowEyeOff == 0f && zf.FollowLookOff == 0f);
    }
}
