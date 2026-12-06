using System.Numerics;
using CombatSimulator.Camera.DeathShots;
using CombatSimulator.Camera.Duel;

namespace DuelCamera;

/// <summary>
/// The "Distance" setting at its closest (docs/DUEL_CAMERA.md §2.1): a player standing still, an opponent standing at
/// a range of separations (or none), the camera settled. Reports how far the eye is and which part of the player's
/// body the picture shows (the picture's top and bottom edges where they cross the player's upright axis), and gates
/// the closest setting on "the top of the head to the hips".
/// </summary>
public static class Closest
{
    private const float Dt = 1f / 60f;
    private const float Deg = DeathShotMath.Deg;

    /// <summary>The body the check is for: feet to the head bone (j_kao) as in the game's bind pose of the reference
    /// male skeleton (c0101, 1.614 m), and the reference height of the solver's recipes.</summary>
    private static readonly float[] Heights = { DuelCameraSolver.ReferenceHeight, 1.614f };

    /// <summary>Where on the body (fractions of feet → head bone) the landmarks are, from the bind poses of c0101 and
    /// c0201 read from the game's .sklb: the top of the head about 0.20 m above j_kao (≈ 1.12), the bottom of the
    /// hips a little under the hip joint j_asi_a (0.60–0.62): 0.53–0.56.</summary>
    public const float HeadTop = 1.12f, HipsBottomLow = 0.50f, HipsBottomHigh = 0.58f;

    private const int Lowest = -DuelCameraSolver.DistanceSteps;

    public readonly record struct Shot(float EyeDistance, float Lens, float Top, float Bottom, bool OpponentHeadIn, float BeatEyeDistance, float BeatBottom, bool BeatHeadsIn);

    public static Shot Settle(DuelFraming framing, int setting, float? separation, float height, int wheel = 0)
    {
        var world = new TestWorld();
        var solver = new DuelCameraSolver(world);
        var player = new DuelSubject(new Vector3(0f, 0f, -3f), new Vector3(0f, height, -3f), 0.4f);
        DuelSubject? opponent = separation is { } s ? new DuelSubject(new Vector3(0f, 0f, -3f + s), new Vector3(0f, 1.5f, -3f + s), 0.4f) : null;
        var chest = player.At(0.74f);
        solver.Begin(chest + DeathShotMath.OrbitDirection(MathF.PI, 15f * Deg) * 5f, chest, 0.78f);
        DuelOutput Step(float w = 0f) => solver.Step(new DuelInput
        {
            Dt = Dt, Player = player, Opponent = opponent, OpponentId = 1, Aspect = Runner.Aspect, Framing = framing, Distance = setting, WheelInput = w,
        });
        var o = Step(wheel);
        for (var i = 0; i < 300; i++) o = Step();
        var (top, bottom) = Edges(o, player);
        var oppIn = opponent is not { } opp || Metrics.Inside(Project(o, opp.Head));
        var settled = o;

        // A push-in (a heavy hit of the player's) at its peak.
        solver.Beat(DuelBeat.HitGiven);
        var peak = o;
        for (var i = 0; i < 60; i++)
        {
            o = Step();
            if (o.Beat > peak.Beat) peak = o;
        }
        var (_, beatBottom) = Edges(peak, player);
        var headsIn = Metrics.Inside(Project(peak, player.Head)) && (opponent is not { } op || Metrics.Inside(Project(peak, op.Head)));
        return new Shot(Vector3.Distance(settled.Eye, chest), settled.Fov, top / height, bottom / height, oppIn,
            Vector3.Distance(peak.Eye, chest), beatBottom / height, headsIn);
    }

    private static Vector3 Project(DuelOutput o, Vector3 p) => DuelView.Project(o.Eye, Vector3.Normalize(o.LookAt - o.Eye), o.Fov, Runner.Aspect, p);

    /// <summary>Heights above the player's feet where the picture's top and bottom edges cross the player's axis.</summary>
    private static (float Top, float Bottom) Edges(DuelOutput o, DuelSubject player)
    {
        float Y(float h) => Project(o, player.Feet + new Vector3(0f, h, 0f)).Y;
        float Solve(float edge)
        {
            float lo = -2f, hi = 5f;
            for (var i = 0; i < 40; i++)
            {
                var mid = (lo + hi) * 0.5f;
                if (Y(mid) < edge) lo = mid;
                else hi = mid;
            }
            return (lo + hi) * 0.5f;
        }
        return (Solve(1f), Solve(-1f));
    }

    public static int Run()
    {
        var failures = 0;
        int twoShots = 0, exactTwoShots = 0;
        (float Heads, float Both, float toPlayerWalls, float toPlayer, float ground, int cuts, int wall, int crossings) wheelRow = default;
        Console.WriteLine();
        Console.WriteLine($"== Distance at its closest (step {Lowest}) and at the framing's own (step 0): a player standing still, settled; " +
                          "the picture's top / bottom edge on the player's axis as fractions of feet → head bone (head top ≈ 1.12, bottom of the hips ≈ 0.53–0.56)");
        Console.WriteLine("| framing | player height m | opponent | setting | eye to the player m | lens ° | picture top | picture bottom | opponent's head in | push-in peak: eye m / bottom / heads in |");
        Console.WriteLine("|---|---:|---|---:|---:|---:|---:|---:|---|---|");
        foreach (var framing in new[] { DuelFraming.Tight, DuelFraming.Standard, DuelFraming.Wide })
        foreach (var height in Heights)
        foreach (var separation in new float?[] { null, 2f, 3f, 5f, 9f, 14f })
        foreach (var setting in new[] { Lowest, 0 })
        {
            if (height != DuelCameraSolver.ReferenceHeight && setting == 0) continue;
            var s = Settle(framing, setting, separation, height);
            Console.WriteLine($"| {framing} | {height:0.000} | {(separation is { } d ? $"{d:0} m" : "none")} | {setting:+0;-0;0} | {s.EyeDistance:0.00} | {s.Lens / Deg:0.0} | {s.Top:0.00} | {s.Bottom:0.00} | {(s.OpponentHeadIn ? "yes" : "NO")} | " +
                              $"{s.BeatEyeDistance:0.00} / {s.BeatBottom:0.00} / {(s.BeatHeadsIn ? "yes" : "NO")} |");
            if (setting != Lowest) continue;
            // The closest: the whole head in and the hips' bottom in, never closer than that; exactly that (the top
            // of the head near the top edge, the bottom edge at the bottom of the hips) when the opponent does not
            // hold the camera back (alone always; with an opponent counted and reported).
            var name = $"{framing}, {height:0.000} m, opponent {(separation is { } x ? $"{x:0} m" : "none")}";
            if (s.Top < HeadTop || s.Bottom > HipsBottomHigh)
                failures += Fail($"{name}: the closest shows {s.Bottom:0.00}..{s.Top:0.00} of the player: closer than the head to the hips");
            var exact = s.Top <= HeadTop + 0.12f && s.Bottom >= HipsBottomLow;
            if (separation == null && !exact) failures += Fail($"{name}: alone, the closest shows {s.Bottom:0.00}..{s.Top:0.00} of the player, not the head to the hips");
            if (separation != null)
            {
                twoShots++;
                if (exact) exactTwoShots++;
            }
            if (!s.OpponentHeadIn) failures += Fail($"{framing}, opponent {separation:0} m: the closest loses the opponent's head");
            if (!s.BeatHeadsIn) failures += Fail($"{framing}, opponent {separation:0} m: the push-in at the closest loses a head");
            if (s.BeatEyeDistance > s.EyeDistance + 1e-3f) failures += Fail($"{framing}, opponent {separation:0} m: the push-in pushes the eye out ({s.EyeDistance:0.00} → {s.BeatEyeDistance:0.00} m)");
        }

        // What the closest was before the setting: Tight with the wheel all the way in.
        foreach (var separation in new float?[] { null, 3f, 9f })
        {
            var today = Settle(DuelFraming.Tight, 0, separation, DuelCameraSolver.ReferenceHeight, wheel: 6);
            Console.WriteLine($"before the setting, the closest there was (Tight, wheel all the way in), opponent {(separation is { } d ? $"{d:0} m" : "none")}: " +
                              $"eye {today.EyeDistance:0.00} m, picture {today.Bottom:0.00}..{today.Top:0.00} of the player");
        }

        // The wheel on top of the closest: no closer than the head to the hips; wheeled out, further.
        var at = Settle(DuelFraming.Standard, Lowest, 9f, DuelCameraSolver.ReferenceHeight);
        var wheeledIn = Settle(DuelFraming.Standard, Lowest, 9f, DuelCameraSolver.ReferenceHeight, wheel: 5);
        var wheeledOut = Settle(DuelFraming.Standard, Lowest, 9f, DuelCameraSolver.ReferenceHeight, wheel: -5);
        Console.WriteLine($"wheel on top of the closest (Standard, opponent 9 m): 5 notches in {wheeledIn.EyeDistance:0.00} m ({wheeledIn.Bottom:0.00}..{wheeledIn.Top:0.00}), " +
                          $"none {at.EyeDistance:0.00} m, 5 notches out {wheeledOut.EyeDistance:0.00} m ({wheeledOut.Bottom:0.00}..{wheeledOut.Top:0.00})");
        if (MathF.Abs(wheeledIn.EyeDistance - at.EyeDistance) > 0.05f) failures += Fail("the wheel takes the closest closer than the head to the hips");
        if (wheeledOut.EyeDistance < at.EyeDistance + 0.3f) failures += Fail("the wheel does not take the closest further");

        // The setting is monotonic: each step out is no closer than the one before.
        Console.Write("eye to the player by step (Standard, opponent 3 m): ");
        var previous = 0f;
        for (var setting = Lowest; setting <= DuelCameraSolver.DistanceSteps; setting++)
        {
            var d = Settle(DuelFraming.Standard, setting, 3f, DuelCameraSolver.ReferenceHeight).EyeDistance;
            Console.Write($"{setting:+0;-0;0}: {d:0.00}  ");
            if (d < previous + 0.05f) failures += Fail($"step {setting} is not further than the step before");
            previous = d;
        }
        Console.WriteLine();
        Console.WriteLine($"closest with an opponent: exactly the head to the hips in {exactTwoShots} of {twoShots} cases (the rest: further back, to keep the opponent in)");

        // The scripted duels at both ends of the setting, against what the wheel alone gives today at the same end
        // (all the way in: 6 notches; out: 5 notches, the same factor as step +5): the setting must be no worse for
        // the camera's safety and for keeping the heads in. "Both in" counts the player's middle (half way up), which
        // the closest leaves out on purpose: reported, not gated.
        Console.WriteLine("| run | framing | ordinary duels: heads in % / both in % (settled) | eye to the player min m (walls / none) | eye above ground min m | cuts | eye behind a wall frames | line crossings |");
        Console.WriteLine("|---|---|---:|---:|---:|---:|---:|---:|");
        foreach (var framing in new[] { DuelFraming.Tight, DuelFraming.Standard, DuelFraming.Wide })
        foreach (var (label, setting, wheel, baseline) in new[]
                 {
                     ("wheel all the way in (today)", 0, 6f, true), ($"step {Lowest} (closest)", Lowest, 0f, false),
                     ("wheel 5 notches out (today)", 0, -5f, true), ($"step +{DuelCameraSolver.DistanceSteps}", DuelCameraSolver.DistanceSteps, 0f, false),
                 })
        {
            int two = 0, heads = 0, both = 0, cuts = 0, wall = 0, crossings = 0;
            float toPlayerWalls = float.PositiveInfinity, toPlayer = float.PositiveInfinity, ground = float.PositiveInfinity;
            foreach (var sc in Scenarios.All())
            {
                var r = Metrics.Measure(sc, Runner.Run(sc, framing, Camera.Duel, out var world, distanceSetting: setting, wheelAtStart: wheel), world);
                if (sc.Ordinary)
                {
                    two += r.SettledTwoFrames;
                    heads += r.SettledHeadsIn;
                    both += r.SettledBothIn;
                }
                if (sc.World().Walls.Count > 0) toPlayerWalls = MathF.Min(toPlayerWalls, r.MinToPlayer);
                else toPlayer = MathF.Min(toPlayer, r.MinToPlayer);
                ground = MathF.Min(ground, r.MinGround);
                cuts += r.Cuts;
                wall += r.BehindWall;
                crossings += r.LineCrossings;
                if (!r.Finite) failures += Fail($"{label}, {framing}, {sc.Name}: output not finite");
            }
            var row = (Heads: 100f * heads / Math.Max(1, two), Both: 100f * both / Math.Max(1, two), toPlayerWalls, toPlayer, ground, cuts, wall, crossings);
            Console.WriteLine($"| {label} | {framing} | {row.Heads:0.0} / {row.Both:0.0} | {toPlayerWalls:0.00} / {toPlayer:0.00} | {ground:0.00} | {cuts} | {wall} | {crossings} |");
            if (baseline)
            {
                wheelRow = row;
                continue;
            }
            var b = wheelRow;
            if (row.Heads < MathF.Min(99f, b.Heads - 0.5f)) failures += Fail($"{label}, {framing}: heads in {row.Heads:0.0} % (the wheel: {b.Heads:0.0} %)");
            if (row.toPlayerWalls < MathF.Min(0.3f, b.toPlayerWalls - 0.05f) || row.toPlayer < MathF.Min(0.6f, b.toPlayer - 0.05f))
                failures += Fail($"{label}, {framing}: the eye comes nearer the player ({row.toPlayerWalls:0.00} / {row.toPlayer:0.00} m) than with the wheel ({b.toPlayerWalls:0.00} / {b.toPlayer:0.00} m)");
            if (row.ground < DuelCameraSolver.GroundHardFloor - 1e-3f || row.cuts > 0 || row.wall > 0 || row.crossings > b.crossings)
                failures += Fail($"{label}, {framing}: eye {row.ground:0.00} m above ground, {row.cuts} cut(s), {row.wall} frame(s) behind a wall, {row.crossings} crossing(s) (the wheel: {b.crossings})");
        }
        Console.WriteLine(failures == 0 ? "closest: all pass" : $"closest: {failures} failure(s)");
        return failures;
    }

    private static int Fail(string what)
    {
        Console.WriteLine($"  FAIL  {what}");
        return 1;
    }
}
