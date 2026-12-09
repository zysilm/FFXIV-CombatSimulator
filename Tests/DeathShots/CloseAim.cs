using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Camera.DeathShots;

namespace DeathShots;

/// <summary>
/// The closes under Zoom follow (docs/DEATH_SHOTS.md §5.3, 2026-12-09): the view turned from the eye onto the
/// head-to-knees span against the zoom about the view axis alone ("before": the lens the zoom settles on about
/// Follow's own look-at, its goal at rest, which is where the old zoom ended). Synthetic bodies at rest on flat ground
/// (on the back, on the front, on the side, curled on the side), the camera at the head end (0°), 45°, side on (90°),
/// 135° and the feet end (180°) about the body's long axis, after 12 s (the push-in done). Per case: the head top to the
/// knees across the frame's height and width, how far the head top and the knees reach toward the edge (1 = the edge),
/// the lens, and how far the look-at moved (m, °). Then the player's wheel, a far camera (the 15° lens), and the
/// ground-line placement.
///   dotnet run -c Release -- closeaim
/// </summary>
internal static partial class Transitions
{
    private static readonly DeathShotProfile[] Closes =
        { DeathShotProfile.LowClose, DeathShotProfile.LowMidClose, DeathShotProfile.MidClose, DeathShotProfile.HighClose, DeathShotProfile.GroundLineClose };

    /// <summary>A curled body, standing frame: knees drawn up to the hips' height, feet back under them, the back bent.</summary>
    private static Body CurledStanding() => new(
        new BodyPoints(
            Hips: new(0f, 1.00f, 0f), Chest: new(0f, 1.22f, 0.08f), Head: new(0f, 1.41f, 0.18f),
            ShoulderL: new(0.18f, 1.33f, 0.10f), ShoulderR: new(-0.18f, 1.33f, 0.10f), FootL: new(0.1f, 0.58f, 0.30f), FootR: new(-0.1f, 0.58f, 0.30f)),
        new[] { new Vector3(0.1f, 0.92f, 0.46f), new Vector3(-0.1f, 0.92f, 0.46f), new Vector3(0.22f, 1.0f, 0.35f), new Vector3(-0.22f, 1.0f, 0.35f) });

    /// <summary>A standing-frame body laid on the ground: turned about the horizontal <paramref name="axis"/> by 90°,
    /// set down so its lowest point is 0.06 m up.</summary>
    private static Body Laid(Body standing, Vector3 axis, float angle)
    {
        var q = Quaternion.CreateFromAxisAngle(axis, angle);
        var b = Map(standing, v => Vector3.Transform(v - new Vector3(0f, 0.5f, 0f), q));
        var low = new[] { b.P.Hips, b.P.Chest, b.P.Head, b.P.ShoulderL, b.P.ShoulderR, b.P.FootL, b.P.FootR }.Concat(b.Extra).Min(v => v.Y);
        return Map(b, v => v + new Vector3(0f, 0.06f - low, 0f));
    }

    private static (string Name, Body Body)[] RestPoses() => new[]
    {
        ("on the back", Laid(StandingBody(), Vector3.UnitX, -90f * Deg)),
        ("on the front", Laid(StandingBody(), Vector3.UnitX, 90f * Deg)),
        ("on the side", Laid(StandingBody(), Vector3.UnitZ, 90f * Deg)),
        ("curled, side", Laid(CurledStanding(), Vector3.UnitZ, 90f * Deg)),
    };

    private readonly record struct Shot(float SpanH, float SpanW, float HeadReach, float KneeReach, float Fov, float Low, float High, float Shift, float Turn, bool Thigh);

    /// <summary>The picture of the head top and the knees from a pose.</summary>
    private static Shot Picture(Vector3 eye, Vector3 look, float fov, in Body b, float scale, float shift = 0f, float turn = 0f, bool thigh = false)
    {
        var fwd = Vector3.Normalize(look - eye);
        DynamicCameraSolver.BasisFromForward(fwd, out var right, out var up);
        var tanV = MathF.Tan(fov * 0.5f);
        var tanH = tanV * Aspect;
        (float X, float Y) Ndc(Vector3 q)
        {
            var v = q - eye;
            var z = Vector3.Dot(v, fwd);
            return (Vector3.Dot(v, right) / (z * tanH), Vector3.Dot(v, up) / (z * tanV));
        }
        var head = Ndc(DeathShotZoom.HeadTopOf(b.P, scale));
        var kl = Ndc(b.Extra[0]);
        var kr = Ndc(b.Extra[1]);
        float R((float X, float Y) n) => MathF.Max(MathF.Abs(n.X), MathF.Abs(n.Y));
        var lo = MathF.Min(head.Y, MathF.Min(kl.Y, kr.Y));
        var hi = MathF.Max(head.Y, MathF.Max(kl.Y, kr.Y));
        var left = MathF.Min(head.X, MathF.Min(kl.X, kr.X));
        var rightmost = MathF.Max(head.X, MathF.Max(kl.X, kr.X));
        return new Shot((hi - lo) * 0.5f, (rightmost - left) * 0.5f, R(head), MathF.Max(R(kl), R(kr)), fov, lo, hi, shift, turn, thigh);
    }

    /// <summary>Follow's camera on a resting body from an angle about its long axis (0° beyond the head), and the zoom
    /// on it after <paramref name="seconds"/>: (before, after).</summary>
    private static (Shot Before, Shot After) RestCase(Body b, DeathShotProfile profile, float angle, float start = 2.2f, float userSize = 1f, float seconds = 12f)
    {
        var along = b.P.Head - b.P.FeetMid;
        var axisAz = MathF.Atan2(along.X, along.Z);
        var solver = new DeathShotSolver(new Flat());
        var centre = (b.P.Hips + b.P.Chest) * 0.5f;
        solver.Begin(centre + DeathShotMath.OrbitDirection(axisAz + angle, 10f * Deg) * start, centre, 0.72f);
        var zoom = new DeathShotZoom();
        const float dt = 1f / 60f;
        DeathShotOutput o = default;
        var fov = 0f;
        for (var i = 0; i < (int)(seconds / dt); i++)
        {
            o = solver.Step(new DeathShotInput { Dt = dt, Points = b.P, Extra = b.Extra, Profile = profile, Aspect = Aspect, UserSize = userSize, Follow = true });
            fov = zoom.Step(o, b.P, b.Extra[0], b.Extra[1], solver.BodyScale, Aspect, userSize, dt, new Flat());
        }
        var scale = solver.BodyScale;
        // Before: the old zoom's goal at rest (about Follow's look-at; the spring is long arrived after 12 s).
        var raw = DeathShotZoom.Raw(o.Eye, o.LookAt, b.P, b.Extra[0], b.Extra[1], scale, Aspect);
        var pushIn = o.PushIn is > 0.5f and <= 1f ? o.PushIn : 1f;
        var baseZoom = MathF.Log(MathF.Tan(o.Fov * 0.5f));
        var tan = raw * MathF.Max(pushIn / DeathShotZoom.SafeFrame, 1f / DeathShotZoom.PushInSafeFrame) * userSize;
        var goal = Math.Clamp(MathF.Log(tan), MathF.Min(MathF.Log(MathF.Tan(DeathShotZoom.MinFov * 0.5f)), baseZoom), baseZoom + MathF.Log(DeathShotZoom.WidenLimit));
        var before = Picture(o.Eye, o.LookAt, 2f * MathF.Atan(MathF.Exp(goal)), b, scale);
        var after = Picture(o.Eye, zoom.LookAt, fov, b, scale, zoom.AimShift, zoom.AimAngle, zoom.MidThigh);
        return (before, after);
    }

    public static int CloseAim()
    {
        failures = 0;
        var angles = new[] { 0f, 45f, 90f, 135f, 180f };
        Console.WriteLine("the closes, Zoom follow, a body at rest on flat ground (synthetic, reference size), camera started 2.2 m out at each angle about the long axis");
        Console.WriteLine("(0° = beyond the head, 90° = side on, 180° = beyond the feet), after 12 s (push-in done). before = zoom about Follow's look-at; after = the view turned onto the span.");
        Console.WriteLine("H / W = head top to knees as a part of the frame's height / width; head / knee = reach toward the edge (1 = edge); lens = vertical FoV °; shift = look-at moved m / turn °");
        var worstAfter = 0f;
        foreach (var profile in Closes)
        {
            Console.WriteLine($"-- {DeathShotProfiles.Label(profile)}");
            Console.WriteLine($"   {"pose",-13} {"angle",5}  {"before H / W  head knee  lens",-34} {"after H / W  head knee  lens  shift m / turn °",-48}");
            foreach (var (name, body) in RestPoses())
            foreach (var a in angles)
            {
                var (b, z) = RestCase(body, profile, a * Deg);
                Console.WriteLine($"   {name,-13} {a,4:0}°  {b.SpanH,4:0.00} / {b.SpanW,4:0.00}  {b.HeadReach,4:0.00} {b.KneeReach,4:0.00}  {b.Fov / Deg,4:0.0}      " +
                                  $"{z.SpanH,4:0.00} / {z.SpanW,4:0.00}  {z.HeadReach,4:0.00} {z.KneeReach,4:0.00}  {z.Fov / Deg,4:0.0}  {z.Shift,4:0.00} / {z.Turn / Deg,4:0.0}" +
                                  (profile == DeathShotProfile.GroundLineClose ? $"   span bottom {(z.Low + 1f) * 50f:0}% → top {(z.High + 1f) * 50f:0}% of the height (before {(b.Low + 1f) * 50f:0}–{(b.High + 1f) * 50f:0}%)" : "") +
                                  (z.Thigh ? "  (mid-thigh)" : ""));
                worstAfter = MathF.Max(worstAfter, MathF.Max(z.HeadReach, z.KneeReach));
            }
        }
        Check("the closes, every pose and angle: the head top and the knees inside the frame after the turn (reach ≤ 0.96)", worstAfter <= 0.96f, $"most {worstAfter:0.000}");

        // Centred closes: the furthest of the head top and the knees on the safe frame (0.85; pushed in at rest up to 0.92), or the lens at 15°.
        {
            var off = new List<string>();
            foreach (var profile in Closes.Where(p => p != DeathShotProfile.GroundLineClose))
            foreach (var (name, body) in RestPoses())
            foreach (var a in angles)
            {
                var (_, z) = RestCase(body, profile, a * Deg);
                var reach = MathF.Max(z.HeadReach, z.KneeReach);
                if (!(reach >= 0.84f && reach <= 0.93f) && z.Fov > DeathShotZoom.MinFov + 1e-3f) off.Add($"{DeathShotProfiles.Label(profile)} {name} {a}° reach {reach:0.00} lens {z.Fov / Deg:0.0}°");
            }
            Check("centred closes: the furthest of the head top and the knees at 0.85–0.92 of the way to the edge from every angle (or the lens at 15°)", off.Count == 0, string.Join("; ", off));
        }

        // The wheel: wider / narrower about the same view.
        Console.WriteLine("-- the wheel (Low-mid close, on the back, side on): size ×0.7 / ×1 / ×1.5");
        foreach (var size in new[] { 0.7f, 1f, 1.5f })
        {
            var (b, z) = RestCase(RestPoses()[0].Body, DeathShotProfile.LowMidClose, 90f * Deg, userSize: size);
            Console.WriteLine($"   ×{size:0.0}: before reach {MathF.Max(b.HeadReach, b.KneeReach):0.00} lens {b.Fov / Deg:0.0}°; after reach {MathF.Max(z.HeadReach, z.KneeReach):0.00} lens {z.Fov / Deg:0.0}°, H {z.SpanH:0.00}");
        }

        // Far: the zoom from the start camera 5 m out, while the shot is still on its way in (1 s), and where 15° binds.
        Console.WriteLine("-- the narrowest lens: cases above where the lens is at 15° with the span short of the safe frame (cannot get tighter)");
        foreach (var profile in Closes)
        foreach (var (name, body) in RestPoses())
        foreach (var a in angles)
        {
            var (_, z) = RestCase(body, profile, a * Deg);
            if (z.Fov <= DeathShotZoom.MinFov + 1e-3f && MathF.Max(z.HeadReach, z.KneeReach) < 0.84f)
                Console.WriteLine($"   {DeathShotProfiles.Label(profile)}, {name}, {a:0}°: reach {MathF.Max(z.HeadReach, z.KneeReach):0.00}, H {z.SpanH:0.00}");
        }

        // The fallbacks, on a pose handed to the zoom directly: a standing body side on, the eye at hip height.
        {
            var stand = StandingBody();
            var lying = RestPoses()[0].Body;
            // (Side on, the eye level with the hips; a lying body: from 0.4 m up, as the closes put it.)
            DeathShotOutput At(Body b, float distance) => new()
            {
                Eye = b.P.Hips + new Vector3(distance, b.P.Hips.Y < 0.5f ? 0.4f : 0f, 0f), LookAt = b.P.Hips, Fov = 0.62f, Shot = DeathShotProfile.LowClose, PushIn = 1f,
            };
            (DeathShotZoom Zoom, float Fov) Run(Body b, DeathShotOutput o, IDeathShotWorld? world, float seconds = 4f, DeathShotZoom? zoom = null, bool noKnees = false)
            {
                zoom ??= new DeathShotZoom();
                var fov = 0f;
                for (var i = 0; i < (int)(seconds * 60f); i++)
                    fov = zoom.Step(o, b.P, noKnees ? null : b.Extra[0], noKnees ? null : b.Extra[1], 1f, Aspect, 1f, 1f / 60f, world);
                return (zoom, fov);
            }

            // Head top to knees cannot fit 1.4 m from a standing body (even at ×1.35 of the lens): the middle of the
            // thighs; at 3 m the knees again.
            var (near, nearFov) = Run(stand, At(stand, 1.4f), new Flat());
            var wasThigh = near.MidThigh;
            var thighs = new Body(stand.P, new[] { Vector3.Lerp(stand.Extra[0], stand.P.Hips, 0.5f), Vector3.Lerp(stand.Extra[1], stand.P.Hips, 0.5f) });
            var nearShot = Picture(At(stand, 1.4f).Eye, near.LookAt, nearFov, thighs, 1f);
            var (back, _) = Run(stand, At(stand, 3f), new Flat(), 4f, near);
            Check("the knees cannot be fitted (a standing body 1.4 m away): the middle of the thighs, inside the frame; 3 m away, the knees again",
                wasThigh && MathF.Max(nearShot.HeadReach, nearShot.KneeReach) <= 0.86f && !back.MidThigh,
                $"mid-thigh {wasThigh}, head / thighs reach {nearShot.HeadReach:0.00} / {nearShot.KneeReach:0.00}, lens {nearFov / Deg:0.0}°; at 3 m mid-thigh {back.MidThigh}");

            // A wall in front of the span's middle that Default's view passes: the turn is let go (back to Default's view).
            // (Aimed as the closes aim: at the whole body's middle, between the head top and the feet.)
            var o = At(lying, 1.9f) with { LookAt = Vector3.Lerp(lying.P.FeetMid, DeathShotZoom.HeadTopOf(lying.P, 1f), 0.5f) };
            var (free, _) = Run(lying, o, new Flat());
            var middle = o.Eye + Vector3.Normalize(free.LookAt - o.Eye) * 1.2f;
            var plain = o.Eye + Vector3.Normalize(o.LookAt - o.Eye) * 1.2f;
            var (walled, _) = Run(lying, o, new Ball(middle, 0.35f * Vector3.Distance(middle, plain)));
            Check("a wall in the turned view's way, not in Default's: the view stays Default's (the turn let go)",
                free.AimAngle > 2f * Deg && walled.AimAngle < 1e-4f && walled.AimBlocked && walled.LookAt == o.LookAt,
                $"turn {free.AimAngle / Deg:0.0}° free, {walled.AimAngle / Deg:0.000}° walled");

            // Knees not readable: Default's look-at and lens, bit for bit.
            var (blind, blindFov) = Run(lying, o, new Flat(), noKnees: true);
            Check("knees not readable: the look-at and the lens are the base camera's, bit for bit", blind.LookAt == o.LookAt && blindFov == o.Fov && !blind.Fitted);
        }

        return failures;
    }

    /// <summary>A world whose only obstacle is a ball (a wall seen end on; no normal given).</summary>
    private sealed class Ball(Vector3 centre, float radius) : IDeathShotWorld
    {
        public float? GroundBelow(Vector3 from) => 0f;
        public float? WaterBelow(Vector3 from) => null;
        public bool Blocked(Vector3 from, Vector3 to, out float distance)
        {
            var d = to - from;
            var t = Math.Clamp(Vector3.Dot(centre - from, d) / MathF.Max(1e-8f, d.LengthSquared()), 0f, 1f);
            distance = t * d.Length();
            return Vector3.Distance(from + d * t, centre) < radius;
        }
    }
}
