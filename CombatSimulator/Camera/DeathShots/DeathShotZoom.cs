// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using static CombatSimulator.Camera.DeathShots.DeathShotMath;

namespace CombatSimulator.Camera.DeathShots;

/// <summary>
/// The death transition <see cref="DeathShotTransition.Zoom"/>: Default's camera with the
/// lens changed so the body from the top of the head to the knees fills the picture's safe frame (a shot whose recipe
/// asks for <see cref="ZoomSpan.HeadToFeet"/>: the head top to the feet into the shot's own safe frame; "the knees"
/// below then reads as the feet; under Zoom follow (<see cref="HeldToMidThigh"/>) a held body's framing,
/// <see cref="ZoomSpan.HeadToMidThigh"/>: the head top to the middle of the thighs into <see cref="SafeFrame"/>, widening on <see cref="HeldWidenSmoothTime"/>; the knees below then read as the middle of the thighs). A body that is far or small is zoomed in on (a narrower lens); one that overfills the
/// picture gets a wider lens, but never much wider than Default's own. Game-free: it reads the solver's output and
/// the bones, and hands back a vertical FoV and a look-at point. <see cref="DeathShotTransition.ZoomFollow"/> is
/// this same lens fed Follow's output instead of Default's: below, "Default" reads as whichever camera it is fed.
///
/// The eye is always Default's. A whole-body shot (<see cref="ZoomSpan.HeadToFeet"/>, and the framings of a held body)
/// keeps Default's look-at as well and zooms about the view axis. The closes (<see cref="Aims"/>: the whole body's
/// distance, the zoom fitted to the head top and the knees) also turn the view, from the eye, toward the head-to-knees
/// span: Default aims at the whole body's middle (about the hips), so seen from the side the head
/// stands about twice as far from the view axis as the knees and a zoom about that axis stops at nearly the whole body.
/// Turned onto the span, the head top and the knees fill the safe frame from any side. A shot placed by the body's
/// lowest point (<see cref="ShotAnchor.Lowest"/>, Ground line close) keeps its composition: the span's lowest point
/// (each point less its radius, as the solver places the body) on <see cref="ShotRecipe.AnchorAt"/> of the frame, the
/// span in <see cref="ShotRecipe.AnchorSpan"/> of its height above that.
///
/// Smooth: the zoom is an offset from Default's lens in zoom space (ln tan(fov / 2): the same step is the same change
/// of size at any lens), the turn an offset from Default's view (in the plane one unit in front of the eye, in
/// Default's own frame: a change of Default's view carries it along). Each follows its goal on a critically damped
/// spring (<see cref="SmoothTime"/>), its own speed held under <see cref="MaxRate"/> (degrees of FoV, or of turn, a
/// second) and opened over <see cref="RampSeconds"/> at the start; each goal answers only when it leaves a
/// <see cref="DeadBand"/> (a twitching body neither breathes the lens nor sways the view), and exactly once the body
/// rests. Default's own changes of lens and view pass through.
///
/// At rest the zoom keeps framing the head to the knees (it does not go back to the shot's own lens: the picture
/// looked at longest is the one this was chosen for). The shot's own slow push-in is kept on top of it: the zoom
/// frames the body as it would be without the push-in, so the push-in still reads as a push-in, up to where the
/// head or a knee would come within <see cref="PushInSafeFrame"/> of the edge.
/// </summary>
public sealed class DeathShotZoom
{
    /// <summary>The narrowest lens (vertical FoV). Narrower, the picture magnifies every tremor of the body and of
    /// the camera's own springs, and the perspective flattens into a telephoto look; at 15° a body 5 m away (the far
    /// fight camera) still has its head to knees (about 1.1 m) in the picture.</summary>
    public const float MinFov = 15f * Deg;
    /// <summary>The widest lens, against Default's lens of the same frame (as tan(fov / 2)): the same cap the shot
    /// itself takes when a wall pulls the eye in (<see cref="DeathShotSolver.MaxFovWiden"/>). 35.5° → 46.9°.</summary>
    public const float WidenLimit = DeathShotSolver.MaxFovWiden;
    /// <summary>The head top and the knees (a held body: the middle of the thighs) are kept within this of the way to
    /// the frame edge (1 = the edge).</summary>
    public const float SafeFrame = 0.85f;
    /// <summary>While the shot pushes in at rest, the head top and the knees may come this near the edge, no nearer.</summary>
    public const float PushInSafeFrame = 0.92f;
    /// <summary>The lens' and the turn's spring (in zoom space / in the view plane), their speed cap (FoV or turn,
    /// radians a second) and the ramp of that cap.</summary>
    public const float SmoothTime = 0.5f, MaxRate = 15f * Deg, RampSeconds = 0.6f;
    /// <summary>A held body (<see cref="ZoomSpan.HeadToMidThigh"/>): the lens widens on this quicker spring (it narrows
    /// on <see cref="SmoothTime"/>, under the same <see cref="MaxRate"/>). A grab lifts or drags the body over half a
    /// second, the eye comes in to the held framing's distance and the body keeps swinging: on the 0.5 s spring the
    /// lens trailed a widening goal and the middle of the thighs left the frame (offline: a held body moved 1 m in
    /// 0.5 s, 0.85 of the frame and 0.5 s: up to 1.02 of the way to the edge; 0.2 s: 0.99).</summary>
    public const float HeldWidenSmoothTime = 0.2f;
    /// <summary>The goal moves only once it is this far from where it was (in zoom space: 2 % of the size; the turn:
    /// 2 % of the half frame's height).</summary>
    public const float DeadBand = 0.02f;
    /// <summary>The top of the head: <c>j_kao</c> this far (× body size) out along the neck (as the solver's).</summary>
    public const float HeadTop = 0.18f;
    /// <summary>The knees: <c>j_asi_b_l</c> / <c>j_asi_b_r</c>.</summary>
    public static readonly string[] KneeBones = { "j_asi_b_l", "j_asi_b_r" };
    /// <summary>The farthest the view is turned from Default's (tan: about 30°).</summary>
    public const float MaxAim = 0.58f;
    /// <summary>A shot placed by its lowest point: the radius under each point that is placed on the line (× body size;
    /// the solver's: 0.10 for a joint, half that for the head top).</summary>
    public const float LowRadius = 0.10f;
    /// <summary>With the turn, the knees are given up for the middle of the thighs only when the head top and the knees
    /// would need a lens wider than the widest (<see cref="WidenLimit"/>), and taken back below this part of it.</summary>
    public const float ThighBack = 0.95f;

    private bool has, midThigh;
    private float offset, velocity, held, age;
    private Vector3 aim, aimVelocity, aimHeld;

    /// <summary>The lens handed out (vertical FoV, radians), and the lens it is heading for.</summary>
    public float Fov { get; private set; }
    public float TargetFov { get; private set; }
    /// <summary>The look-at point handed out: Default's, or turned toward the head-to-knees span (<see cref="Aims"/>),
    /// at Default's distance from the eye.</summary>
    public Vector3 LookAt { get; private set; }
    /// <summary>How far the look-at was moved off Default's (m), and the turn of the view (radians).</summary>
    public float AimShift { get; private set; }
    public float AimAngle { get; private set; }
    /// <summary>This frame the turn's goal was let go because the view of the span is blocked where Default's is not.</summary>
    public bool AimBlocked { get; private set; }
    /// <summary>The head top and the knees could not be fitted into the widest lens: the middle of the thighs instead.</summary>
    public bool MidThigh { get; private set; }
    /// <summary>Whether this frame's goal came from the body (false: the head top or a knee could not be read or
    /// stood behind the eye, and the goal is Default's lens).</summary>
    public bool Fitted { get; private set; }
    /// <summary>Whether this frame's shot fits the head top to the feet (<see cref="ZoomSpan.HeadToFeet"/>): then
    /// <see cref="Span"/> and <see cref="Reach"/> are of the head top and the feet.</summary>
    public bool ToFeet { get; private set; }
    /// <summary>Whether this frame's shot is a held body's (<see cref="ZoomSpan.HeadToMidThigh"/>): then <see cref="Span"/>
    /// and <see cref="Reach"/> are of the head top and the middle of the thighs.</summary>
    public bool ToMidThigh { get; private set; }
    /// <summary>Zoom follow (set by the caller; kept across <see cref="Reset"/>): a held body's framing is fitted to the
    /// head top and the middle of the thighs and widens on <see cref="HeldWidenSmoothTime"/>. False (Zoom): a held body
    /// is fitted to the head top and the knees on <see cref="SmoothTime"/>, as every other shot.</summary>
    public bool HeldToMidThigh { get; set; }
    /// <summary>The head top to the knees (or the feet, <see cref="ToFeet"/>) in the picture handed out: their vertical spread as a part of the frame's
    /// height, and how far the furthest of them reaches toward the frame edge (1 = the edge). NaN when not fitted.</summary>
    public float Span { get; private set; } = float.NaN;
    public float Reach { get; private set; } = float.NaN;

    /// <summary>Whether a shot turns the view toward its span: the closes (the whole body's distance, the zoom fitted
    /// to the head top and the knees). Not the whole-body shots (head to feet) nor a held body's framings.</summary>
    public static bool Aims(ShotRecipe recipe) => recipe.ZoomSpan == ZoomSpan.HeadToKnees && recipe.Subject == ShotSubject.WholeBody;

    public void Reset()
    {
        has = midThigh = false;
        offset = velocity = held = age = 0f;
        aim = aimVelocity = aimHeld = default;
        Fov = TargetFov = 0f;
        LookAt = default;
        AimShift = AimAngle = 0f;
        AimBlocked = MidThigh = false;
        Fitted = ToFeet = ToMidThigh = false;
        Span = Reach = float.NaN;
    }

    /// <summary>
    /// One frame: Default's output <paramref name="o"/> (its eye, look-at, lens and push-in), the body's points of this
    /// frame, the knees (none = not readable), the body's size, the view's aspect and the player's wheel (1 = the
    /// shot's own size; larger = wider), and the world (for the view of a turned shot: none = not asked). Returns the
    /// lens to hand out in place of <c>o.Fov</c>; <see cref="LookAt"/> is the look-at to hand out in place of <c>o.LookAt</c>.
    ///
    /// The zoom is kept as an offset from Default's lens (in zoom space): Default's own changes of lens (the ease from
    /// the fight camera's, the widening when a wall pulls the eye in) pass straight through, and with nothing to fit
    /// (the knees not read) the offset eases back to none and the lens is Default's, bit for bit. The turn likewise:
    /// with nothing to aim at it eases back to none, and the look-at is Default's, bit for bit.
    /// </summary>
    public float Step(in DeathShotOutput o, in BodyPoints p, Vector3? kneeL, Vector3? kneeR, float scale, float aspect, float userSize, float dt,
        IDeathShotWorld? world = null)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        aspect = aspect > 0.1f ? aspect : 16f / 9f;
        var lens = Math.Clamp(o.Fov, 1f * Deg, 170f * Deg);
        var size = userSize > 0.01f ? Math.Clamp(userSize, 0.5f, 3f) : 1f;
        var baseZoom = ZoomOf(lens);
        // (A shot whose own lens were narrower than the narrowest is not widened for it.)
        var least = MathF.Min(ZoomOf(MinFov), baseZoom);
        var widest = MathF.Log(WidenLimit);

        // The shot's span: the head top to the knees (into SafeFrame), or to the feet (into the shot's own safe frame),
        // or on a held body to the middle of the thighs (into SafeFrame).
        var recipe = ShotRecipe.Of(o.Shot);
        ToFeet = recipe.ZoomSpan == ZoomSpan.HeadToFeet;
        ToMidThigh = HeldToMidThigh && recipe.ZoomSpan == ZoomSpan.HeadToMidThigh;
        var safe = ToFeet ? recipe.SafeFrame : SafeFrame;
        if (ToFeet)
        {
            kneeL = p.FootL;
            kneeR = p.FootR;
        }
        else if (ToMidThigh)
        {
            // A held body: the middle of the thighs (from the knees: a knee not read leaves the shot's own lens, as ever).
            if (kneeL is { } l) kneeL = Vector3.Lerp(l, p.Hips, 0.5f);
            if (kneeR is { } r) kneeR = Vector3.Lerp(r, p.Hips, 0.5f);
        }
        var pushIn = o.PushIn is > 0.5f and <= 1f ? o.PushIn : 1f;

        // ---- the turn (closes only): toward the span, from Default's eye ----
        var fwd0 = o.LookAt - o.Eye;
        var reachOut = fwd0.Length();
        var aims = Aims(recipe) && reachOut > 1e-4f && p.IsFinite && kneeL is { } kl0 && kneeR is { } kr0 && Finite(kl0) && Finite(kr0);
        Vector3 right0 = default, up0 = default;
        if (reachOut > 1e-4f)
        {
            fwd0 /= reachOut;
            DynamicCameraSolver.BasisFromForward(fwd0, out right0, out up0);
        }
        var anchored = recipe.Anchor == ShotAnchor.Lowest;
        var aimGoal = Vector3.Zero;
        AimBlocked = false;
        if (aims)
        {
            var tanLeast = MathF.Exp(least);
            var tanMost = MathF.Exp(baseZoom + widest);
            var placed = anchored ? recipe : null;
            // The head top and the knees. Given up for the middle of the thighs only when they cannot be fitted: they
            // would need a lens wider than the widest (framed as without the push-in), or a knee is behind the eye; the
            // knees come back once they fit with room to spare (ThighBack).
            Span<Vector3> pts = stackalloc Vector3[3];
            Span<Vector3> thighPts = stackalloc Vector3[3];
            pts[0] = thighPts[0] = HeadTopOf(p, scale);
            pts[1] = kneeL!.Value;
            pts[2] = kneeR!.Value;
            thighPts[1] = Vector3.Lerp(kneeL.Value, p.Hips, 0.5f);
            thighPts[2] = Vector3.Lerp(kneeR.Value, p.Hips, 0.5f);
            var kneesOk = AimAt(o.Eye, fwd0, pts, scale, aspect, placed, safe, size, tanLeast, tanMost, out var goalDir, out var need);
            var ok = kneesOk && need * pushIn <= tanMost * (midThigh ? ThighBack : 1f);
            if (ok) midThigh = false;
            else if (AimAt(o.Eye, fwd0, thighPts, scale, aspect, placed, safe, size, tanLeast, tanMost, out var thighDir, out var thighNeed) &&
                     (thighNeed * pushIn <= tanMost || !kneesOk))
            {
                ok = true;
                midThigh = true;
                goalDir = thighDir;
                thighPts.CopyTo(pts);
            }
            else if (kneesOk)
            {
                // Neither fits: the head top and the knees, as near as the widest lens gets.
                ok = true;
                midThigh = false;
            }
            else midThigh = false;
            if (ok)
            {
                var along = Vector3.Dot(goalDir, fwd0);
                if (along > 0.1f)
                {
                    aimGoal = new Vector3(Vector3.Dot(goalDir, right0) / along, Vector3.Dot(goalDir, up0) / along, 0f);
                    var length = aimGoal.Length();
                    if (length > MaxAim) aimGoal *= MaxAim / length;
                }
                // The view of the span: the solver keeps the view of its own aim clear of walls (a blocked view pulls the
                // eye in on its line; a rise in the ground the view skims is let be, as here). A turned view whose middle
                // is behind a wall (what stops the ray does not face up, or the world gives no normal) where Default's
                // view is clear is let go: the turn eases back to Default's view.
                if (world != null && aimGoal != Vector3.Zero)
                {
                    var depth = 0f;
                    foreach (var q in pts) depth += Vector3.Dot(q - o.Eye, goalDir);
                    var middle = o.Eye + goalDir * MathF.Max(0.1f, depth / 3f);
                    if (world.Blocked(middle, o.Eye, out _, out var normal) &&
                        !(normal.LengthSquared() > 0.25f && normal.Y / normal.Length() >= 0.7f) &&
                        !world.Blocked(o.LookAt, o.Eye, out _))
                    {
                        aimGoal = Vector3.Zero;
                        AimBlocked = true;
                    }
                }
            }
        }
        MidThigh = aims && midThigh;
        if (!aims) midThigh = false;

        // The turn's spring (as the lens' below; in the view plane, about radians at these angles).
        if (has)
        {
            var rampNow = Math.Clamp((age + dt) / RampSeconds, 0.02f, 1f);
            var aimRate = MaxRate * rampNow;
            var dead = DeadBand * MathF.Tan(lens * 0.5f);
            var away = aimGoal - aimHeld;
            var far = away.Length();
            if (o.Holding) aimHeld = aimGoal;
            else if (far > dead) aimHeld += away * ((far - dead) / far);
            if (aim != aimHeld || aimVelocity != Vector3.Zero)
            {
                var before = aim;
                aim = Spring(aim, aimHeld, ref aimVelocity, SmoothTime, aimRate, dt);
                var step = aim - before;
                var stepLength = step.Length();
                if (stepLength > aimRate * dt)
                {
                    aim = before + step * (aimRate * dt / stepLength);
                    aimVelocity = dt > 0f ? (aim - before) / dt : Vector3.Zero;
                }
            }
        }
        else
        {
            // From the view the shot starts with: nothing jumps.
            aim = aimVelocity = Vector3.Zero;
            aimHeld = aimGoal;
        }
        var look = o.LookAt;
        var aimed = aim != Vector3.Zero && reachOut > 1e-4f;
        if (aimed) look = o.Eye + Vector3.Normalize(fwd0 + right0 * aim.X + up0 * aim.Y) * reachOut;
        LookAt = look;
        AimShift = aimed ? Vector3.Distance(look, o.LookAt) : 0f;
        AimAngle = aimed ? MathF.Atan(aim.Length()) : 0f;

        // The goal: the lens that puts the head top and the lower pair just inside the safe frame, seen from the view
        // handed out (Default's, or turned).
        var goal = 0f;
        float raw;
        if (aims)
        {
            Span<Vector3> pts = stackalloc Vector3[3];
            pts[0] = HeadTopOf(p, scale);
            pts[1] = midThigh ? Vector3.Lerp(kneeL!.Value, p.Hips, 0.5f) : kneeL!.Value;
            pts[2] = midThigh ? Vector3.Lerp(kneeR!.Value, p.Hips, 0.5f) : kneeR!.Value;
            raw = anchored ? BandNeed(o.Eye, look, pts, scale, aspect, recipe, safe) : Raw(o.Eye, look, pts, aspect);
        }
        else raw = Raw(o.Eye, look, p, kneeL, kneeR, scale, aspect);
        Fitted = float.IsFinite(raw) && raw > 1e-4f;
        if (Fitted)
        {
            // (At rest, with the push-in under way: framed as without it, so it still pushes in, but not past PushInSafeFrame.)
            // (A shot placed by its lowest point is fitted into its band already, and has no push-in.)
            var tan = aims && anchored ? raw * size : raw * MathF.Max(pushIn / safe, 1f / PushInSafeFrame) * size;
            goal = MathF.Max(MathF.Min(MathF.Log(tan), baseZoom + widest), least) - baseZoom;
        }

        if (!has)
        {
            // From the lens the shot starts with (the fight camera's): nothing jumps.
            has = true;
            offset = velocity = age = 0f;
            held = goal;
        }
        else
        {
            // The goal answers only when it leaves the dead band (exactly once the body rests).
            var away = goal - held;
            if (o.Holding) held = goal;
            else if (MathF.Abs(away) > DeadBand) held += away - MathF.Sign(away) * DeadBand;
            age += dt;
            // The speed cap in degrees of FoV a second, in zoom space at the present lens (d zoom = d fov / sin fov),
            // opened over the first RampSeconds; the spring's own cap is a soft one, so the step is held to it as well.
            var ramp = Math.Clamp(age / RampSeconds, 0.02f, 1f);
            var rate = MaxRate * ramp / MathF.Max(0.05f, MathF.Sin(FovOf(baseZoom + offset)));
            var before = offset;
            // (A held body: widening answers on a quicker spring, see HeldWidenSmoothTime.)
            var smoothTime = ToMidThigh && held > offset ? HeldWidenSmoothTime : SmoothTime;
            offset = Spring(offset, held, ref velocity, smoothTime, rate, dt);
            var step = offset - before;
            if (MathF.Abs(step) > rate * dt)
            {
                offset = before + MathF.Sign(step) * rate * dt;
                velocity = dt > 0f ? (offset - before) / dt : 0f;
            }
        }
        // Default's lens moves under the offset: the bounds hold for what is handed out.
        if (offset > widest) offset = widest;
        if (baseZoom + offset < least) offset = least - baseZoom;
        Fov = offset == 0f ? o.Fov : FovOf(baseZoom + offset);
        TargetFov = held == 0f ? o.Fov : FovOf(baseZoom + held);
        Measure(o.Eye, look, Fov, p, kneeL, kneeR, scale, aspect, out var span, out var reach);
        Span = span;
        Reach = reach;
        return Fov;
    }

    private static float ZoomOf(float fov) => MathF.Log(MathF.Tan(fov * 0.5f));
    private static float FovOf(float zoom) => 2f * MathF.Atan(MathF.Exp(zoom));

    /// <summary>
    /// The view from <paramref name="eye"/> that frames the span best, and the tan(fov / 2) it needs (before the
    /// bounds; with the wheel). Centred: the view turned onto the middle of the span's picture, the lens the least that
    /// keeps every point inside <paramref name="safe"/>. Placed by the lowest point (<paramref name="anchor"/>): the
    /// span across the middle, its lowest point (less its radius) on the shot's AnchorAt, the lens the least that keeps
    /// it inside the shot's AnchorSpan of the height (and the safe frame across). A turn moves every point's place in
    /// the picture a little unevenly (perspective): a few passes. False when a point is not in front of the eye.
    /// </summary>
    private static bool AimAt(Vector3 eye, Vector3 fwd0, ReadOnlySpan<Vector3> pts, float scale, float aspect, ShotRecipe? anchor, float safe, float size,
        float tanLeast, float tanMost, out Vector3 dir, out float need)
    {
        dir = fwd0;
        need = float.NaN;
        for (var pass = 0; pass < 4; pass++)
        {
            if (!Picture(eye, dir, pts, scale, anchor != null, out var uMin, out var uMax, out var vMin, out var vMax, out var vLow)) return false;
            DynamicCameraSolver.BasisFromForward(dir, out var right, out var up);
            var across = (uMax - uMin) * 0.5f / (safe * aspect);
            if (anchor == null)
            {
                need = MathF.Max((vMax - vMin) * 0.5f / safe, across);
                dir = Vector3.Normalize(dir + right * ((uMin + uMax) * 0.5f) + up * ((vMin + vMax) * 0.5f));
            }
            else
            {
                var band = anchor.AnchorSpan > 0f ? anchor.AnchorSpan : anchor.SafeFrame;
                need = MathF.Max((vMax - vLow) * 0.5f / band, across) * size;
                var tan = Math.Clamp(need, tanLeast, tanMost);
                // The lowest point at AnchorAt of the height (0 = the bottom edge): at (2 · AnchorAt − 1) · tan.
                dir = Vector3.Normalize(dir + right * ((uMin + uMax) * 0.5f) + up * (vLow - (2f * anchor.AnchorAt - 1f) * tan));
                need /= size;
            }
        }
        // (The need of the view finally taken.)
        if (!Picture(eye, dir, pts, scale, anchor != null, out var a, out var b, out var c, out var d, out var e)) return false;
        need = anchor == null
            ? MathF.Max(MathF.Max(MathF.Abs(c), MathF.Abs(d)) / safe, MathF.Max(MathF.Abs(a), MathF.Abs(b)) / (safe * aspect))
            : MathF.Max((d - e) * 0.5f / (anchor.AnchorSpan > 0f ? anchor.AnchorSpan : anchor.SafeFrame), (b - a) * 0.5f / (safe * aspect));
        return float.IsFinite(need);
    }

    /// <summary>The span's picture from a view (one unit in front of the eye): across, up, and the lowest of the points
    /// less their radius (<paramref name="low"/>: a shot placed by its lowest point; else the lowest point).</summary>
    private static bool Picture(Vector3 eye, Vector3 dir, ReadOnlySpan<Vector3> pts, float scale, bool low,
        out float uMin, out float uMax, out float vMin, out float vMax, out float vLow)
    {
        uMin = vMin = vLow = float.MaxValue;
        uMax = vMax = float.MinValue;
        DynamicCameraSolver.BasisFromForward(dir, out var right, out var up);
        for (var i = 0; i < pts.Length; i++)
        {
            var v = pts[i] - eye;
            var z = Vector3.Dot(v, dir);
            if (z < 0.1f) return false;
            var x = Vector3.Dot(v, right) / z;
            var y = Vector3.Dot(v, up) / z;
            uMin = MathF.Min(uMin, x);
            uMax = MathF.Max(uMax, x);
            vMin = MathF.Min(vMin, y);
            vMax = MathF.Max(vMax, y);
            var under = low ? (i == 0 ? 0.5f : 1f) * LowRadius * scale : 0f;
            var w = v - Vector3.UnitY * under;
            var zw = Vector3.Dot(w, dir);
            vLow = MathF.Min(vLow, zw > 0.05f ? Vector3.Dot(w, up) / zw : y);
        }
        return true;
    }

    /// <summary>The least tan(fov / 2) that has the points inside the safe frame from a view (centred about it), without the safe frame (1 = the edge).</summary>
    private static float Raw(Vector3 eye, Vector3 lookAt, ReadOnlySpan<Vector3> pts, float aspect)
    {
        var fwd = lookAt - eye;
        if (fwd.LengthSquared() < 1e-8f) return float.NaN;
        fwd = Vector3.Normalize(fwd);
        DynamicCameraSolver.BasisFromForward(fwd, out var right, out var up);
        var most = 0f;
        foreach (var point in pts)
        {
            var v = point - eye;
            var z = Vector3.Dot(v, fwd);
            if (z < 0.1f) return float.NaN;
            most = MathF.Max(most, MathF.Max(MathF.Abs(Vector3.Dot(v, up)) / z, MathF.Abs(Vector3.Dot(v, right)) / (z * aspect)));
        }
        return most;
    }

    /// <summary>A shot placed by its lowest point, from the view handed out: the least tan(fov / 2) that keeps the span's
    /// lowest point (less its radius) no lower than AnchorAt, its top inside the band above it, and its sides inside the
    /// safe frame. At the view <see cref="AimAt"/> chose, the lens it chose; while the turn is still on its way, what
    /// keeps the span in the band from where the view is.</summary>
    private static float BandNeed(Vector3 eye, Vector3 lookAt, ReadOnlySpan<Vector3> pts, float scale, float aspect, ShotRecipe r, float safe)
    {
        var fwd = lookAt - eye;
        if (fwd.LengthSquared() < 1e-8f) return float.NaN;
        fwd = Vector3.Normalize(fwd);
        if (!Picture(eye, fwd, pts, scale, true, out var uMin, out var uMax, out _, out var vMax, out var vLow)) return float.NaN;
        var bottom = 2f * r.AnchorAt - 1f;
        var top = bottom + 2f * (r.AnchorSpan > 0f ? r.AnchorSpan : r.SafeFrame);
        var need = MathF.Max(MathF.Abs(uMin), MathF.Abs(uMax)) / (safe * aspect);
        if (vLow < 0f && bottom < 0f) need = MathF.Max(need, vLow / bottom);
        if (vMax > 0f && top > 0f) need = MathF.Max(need, vMax / top);
        return need;
    }

    /// <summary>The head top: <c>j_kao</c> out along the neck (chest → head).</summary>
    public static Vector3 HeadTopOf(in BodyPoints p, float scale)
    {
        var axis = p.Head - p.Chest;
        return axis.LengthSquared() > 1e-6f ? p.Head + Vector3.Normalize(axis) * (HeadTop * scale) : p.Head;
    }

    /// <summary>The least tan(fov / 2) that has the head top and both knees inside the whole frame (1 = the edge)
    /// from a pose, about its view axis. NaN when a point is missing or not in front of the eye.</summary>
    public static float Raw(Vector3 eye, Vector3 lookAt, in BodyPoints p, Vector3? kneeL, Vector3? kneeR, float scale, float aspect)
    {
        if (kneeL is not { } kl || kneeR is not { } kr || !Finite(kl) || !Finite(kr) || !p.IsFinite) return float.NaN;
        var fwd = lookAt - eye;
        if (fwd.LengthSquared() < 1e-8f) return float.NaN;
        fwd = Vector3.Normalize(fwd);
        DynamicCameraSolver.BasisFromForward(fwd, out var right, out var up);
        var most = 0f;
        foreach (var point in stackalloc[] { HeadTopOf(p, scale), kl, kr })
        {
            var v = point - eye;
            var z = Vector3.Dot(v, fwd);
            if (z < 0.1f) return float.NaN;
            most = MathF.Max(most, MathF.Max(MathF.Abs(Vector3.Dot(v, up)) / z, MathF.Abs(Vector3.Dot(v, right)) / (z * aspect)));
        }
        return most;
    }

    /// <summary>The head top and the knees in a picture: their vertical spread as a part of the frame's height, and
    /// how far the furthest reaches toward the edge (1 = the edge). NaN when a point is missing or behind the eye.</summary>
    public static void Measure(Vector3 eye, Vector3 lookAt, float fov, in BodyPoints p, Vector3? kneeL, Vector3? kneeR, float scale, float aspect,
        out float span, out float reach)
    {
        span = reach = float.NaN;
        var raw = Raw(eye, lookAt, p, kneeL, kneeR, scale, aspect);
        if (!float.IsFinite(raw)) return;
        var tanV = MathF.Tan(fov * 0.5f);
        reach = raw / tanV;
        var fwd = Vector3.Normalize(lookAt - eye);
        DynamicCameraSolver.BasisFromForward(fwd, out _, out var up);
        float low = float.MaxValue, high = float.MinValue;
        foreach (var point in stackalloc[] { HeadTopOf(p, scale), kneeL!.Value, kneeR!.Value })
        {
            var v = point - eye;
            var y = Vector3.Dot(v, up) / (Vector3.Dot(v, fwd) * tanV);
            low = MathF.Min(low, y);
            high = MathF.Max(high, y);
        }
        // (−1..1 is the frame's height: a spread of 2 is the whole of it.)
        span = (high - low) * 0.5f;
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
