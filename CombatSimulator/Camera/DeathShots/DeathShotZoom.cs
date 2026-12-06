// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using static CombatSimulator.Camera.DeathShots.DeathShotMath;

namespace CombatSimulator.Camera.DeathShots;

/// <summary>
/// The death transition <see cref="DeathShotTransition.Zoom"/> (docs/DEATH_SHOTS.md §5.3): Default's camera, eye and
/// look-at point untouched, with only the lens changed so the body from the top of the head to the knees fills the
/// picture's safe frame (a shot whose recipe asks for <see cref="ZoomSpan.HeadToFeet"/>: the head top to the feet
/// into the shot's own safe frame; "the knees" below then reads as the feet). A body that is far or small is zoomed in on (a narrower lens); one that overfills the
/// picture gets a wider lens, but never much wider than Default's own. Game-free: it reads the solver's output and
/// the bones, and hands back a vertical FoV. <see cref="DeathShotTransition.ZoomFollow"/> (§5.4) is this same lens fed
/// Follow's output instead of Default's: below, "Default" reads as whichever camera it is fed.
///
/// The zoom is about the view axis (the camera does not move), so a body away from the middle of the picture (the
/// ground-line shots put it on the bottom edge) can only be zoomed in on until its far end reaches the safe frame.
///
/// Smooth: the zoom is an offset from Default's lens in zoom space (ln tan(fov / 2): the same step is the same change
/// of size at any lens). The offset follows its goal on a critically damped spring, its own speed held under
/// <see cref="MaxRate"/> (in degrees of FoV a second) and opened over <see cref="RampSeconds"/> at the start; the goal
/// answers only when it leaves a <see cref="DeadBand"/> (a twitching body does not breathe the lens), and exactly once
/// the body rests. Default's own changes of lens pass through it.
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
    /// <summary>The head top and the knees are kept within this of the way to the frame edge (1 = the edge).</summary>
    public const float SafeFrame = 0.85f;
    /// <summary>While the shot pushes in at rest, the head top and the knees may come this near the edge, no nearer.</summary>
    public const float PushInSafeFrame = 0.92f;
    /// <summary>The lens' spring (in zoom space), its speed cap (FoV, radians a second) and the ramp of that cap.</summary>
    public const float SmoothTime = 0.5f, MaxRate = 15f * Deg, RampSeconds = 0.6f;
    /// <summary>The goal moves only once it is this far from where it was (in zoom space: 2 % of the size).</summary>
    public const float DeadBand = 0.02f;
    /// <summary>The top of the head: <c>j_kao</c> this far (× body size) out along the neck (as the solver's).</summary>
    public const float HeadTop = 0.18f;
    /// <summary>The knees: <c>j_asi_b_l</c> / <c>j_asi_b_r</c>.</summary>
    public static readonly string[] KneeBones = { "j_asi_b_l", "j_asi_b_r" };

    private bool has;
    private float offset, velocity, held, age;

    /// <summary>The lens handed out (vertical FoV, radians), and the lens it is heading for.</summary>
    public float Fov { get; private set; }
    public float TargetFov { get; private set; }
    /// <summary>Whether this frame's goal came from the body (false: the head top or a knee could not be read or
    /// stood behind the eye, and the goal is Default's lens).</summary>
    public bool Fitted { get; private set; }
    /// <summary>Whether this frame's shot fits the head top to the feet (<see cref="ZoomSpan.HeadToFeet"/>): then
    /// <see cref="Span"/> and <see cref="Reach"/> are of the head top and the feet.</summary>
    public bool ToFeet { get; private set; }
    /// <summary>The head top to the knees (or the feet, <see cref="ToFeet"/>) in the picture handed out: their vertical spread as a part of the frame's
    /// height, and how far the furthest of them reaches toward the frame edge (1 = the edge). NaN when not fitted.</summary>
    public float Span { get; private set; } = float.NaN;
    public float Reach { get; private set; } = float.NaN;

    public void Reset()
    {
        has = false;
        offset = velocity = held = age = 0f;
        Fov = TargetFov = 0f;
        Fitted = ToFeet = false;
        Span = Reach = float.NaN;
    }

    /// <summary>
    /// One frame: Default's output <paramref name="o"/> (its eye, look-at, lens and push-in), the body's points of this
    /// frame, the knees (none = not readable), the body's size, the view's aspect and the player's wheel (1 = the
    /// shot's own size; larger = wider). Returns the lens to hand out in place of <c>o.Fov</c>.
    ///
    /// The zoom is kept as an offset from Default's lens (in zoom space): Default's own changes of lens (the ease from
    /// the fight camera's, the widening when a wall pulls the eye in) pass straight through, and with nothing to fit
    /// (the knees not read) the offset eases back to none and the lens is Default's, bit for bit.
    /// </summary>
    public float Step(in DeathShotOutput o, in BodyPoints p, Vector3? kneeL, Vector3? kneeR, float scale, float aspect, float userSize, float dt)
    {
        dt = Math.Clamp(dt, 0f, 0.1f);
        aspect = aspect > 0.1f ? aspect : 16f / 9f;
        var lens = Math.Clamp(o.Fov, 1f * Deg, 170f * Deg);
        var size = userSize > 0.01f ? Math.Clamp(userSize, 0.5f, 3f) : 1f;
        var baseZoom = ZoomOf(lens);
        // (A shot whose own lens were narrower than the narrowest is not widened for it.)
        var least = MathF.Min(ZoomOf(MinFov), baseZoom);
        var widest = MathF.Log(WidenLimit);

        // The shot's span: the head top to the knees (into SafeFrame), or to the feet (into the shot's own safe frame).
        var recipe = ShotRecipe.Of(o.Shot);
        ToFeet = recipe.ZoomSpan == ZoomSpan.HeadToFeet;
        var safe = ToFeet ? recipe.SafeFrame : SafeFrame;
        if (ToFeet)
        {
            kneeL = p.FootL;
            kneeR = p.FootR;
        }

        // The goal: the lens that puts the head top and the lower pair just inside the safe frame, seen from Default's pose.
        var goal = 0f;
        var raw = Raw(o.Eye, o.LookAt, p, kneeL, kneeR, scale, aspect);
        Fitted = float.IsFinite(raw) && raw > 1e-4f;
        if (Fitted)
        {
            // (At rest, with the push-in under way: framed as without it, so it still pushes in, but not past PushInSafeFrame.)
            var pushIn = o.PushIn is > 0.5f and <= 1f ? o.PushIn : 1f;
            var tan = raw * MathF.Max(pushIn / safe, 1f / PushInSafeFrame) * size;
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
            offset = Spring(offset, held, ref velocity, SmoothTime, rate, dt);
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
        Measure(o.Eye, o.LookAt, Fov, p, kneeL, kneeR, scale, aspect, out var span, out var reach);
        Span = span;
        Reach = reach;
        return Fov;
    }

    private static float ZoomOf(float fov) => MathF.Log(MathF.Tan(fov * 0.5f));
    private static float FovOf(float zoom) => 2f * MathF.Atan(MathF.Exp(zoom));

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
