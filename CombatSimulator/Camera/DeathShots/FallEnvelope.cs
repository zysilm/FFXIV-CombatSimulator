// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;

namespace CombatSimulator.Camera.DeathShots;

/// <summary>
/// How a Focused transition frames the fall (docs/DEATH_SHOTS.md §5.2): the envelope's ground margin, how it widens
/// with the fall and its memory, and the fit of <see cref="ShotRecipe.FallOf"/>. Both frame the dying body alone (the
/// solver knows of no one else); they differ in how much room they leave around it, and so in how large the body is
/// and how much of what stands behind it (the opponent the fight camera was looking toward) is in the picture.
/// </summary>
public sealed record FallFraming(
    /// <summary>The transition it belongs to (for the log).</summary>
    DeathShotTransition Kind,
    /// <summary>How far in front of and behind the hips a fall is expected to reach on the ground, as a fraction of
    /// the body's standing height (head top above the ground), once the fall has gone <see cref="WidensOver"/>.</summary>
    float FootprintReach,
    /// <summary>How far the body has to have come down (the top of its head below where it stood) or moved across
    /// (the hips), as a fraction of its standing height, for the framing to have widened all the way (the fall's
    /// progress, 0..1, <see cref="FallEnvelope.Progress"/>). Until then the ground margin is that part of
    /// <see cref="FootprintReach"/>, and the distance that part of the way from the camera's at the death to the fit.</summary>
    float WidensOver,
    /// <summary>How far toward the frame's edge the envelope's points may reach (1 = the edge).</summary>
    float SafeFrame,
    /// <summary>The least distance on the reference body.</summary>
    float MinDistance,
    /// <summary>The lens is no narrower than the camera's at the death (up to 1 rad); otherwise it is the shot's own.</summary>
    bool KeepsStartLens,
    /// <summary>How long the envelope keeps what it has taken in (the prediction and the body's points), seconds.
    /// Infinite: for good, and the fitted distance never shrinks. Finite: the space the body has left that long ago
    /// is let go, so the framing closes in again on a body that has come down (eased by the shot's damping).</summary>
    float Memory)
{
    /// <summary>Focused: room for a fall forward or backward of a quarter of the standing height, widening with the fall
    /// (all of it once the head is three quarters of the height down, or the hips have moved that far), inside 0.85 of
    /// the frame, on the lens of the camera at the death where it is wider than the shot's; it never closes in.</summary>
    public static readonly FallFraming Whole = new(DeathShotTransition.Focused, FootprintReach: 0.25f, WidensOver: 0.75f, SafeFrame: 0.85f, MinDistance: 1.2f,
        KeepsStartLens: true, Memory: float.PositiveInfinity);

    /// <summary>Focused (self): the body fills the picture — the same room for the fall, but the space the body has
    /// left is let go after a second, so once it is down the framing closes in on the body itself; its points closer
    /// to the frame's edge (0.92); the shot's own lens. (The opponent stands behind the body on the line of sight the
    /// fight camera left, so it drops out of the picture only as the body fills it; a narrower lens leaves less room
    /// around the body for it. Offline: docs/DEATH_SHOTS.md §5.2.)</summary>
    public static readonly FallFraming Self = new(DeathShotTransition.FocusedSelf, FootprintReach: 0.25f, WidensOver: 0.75f, SafeFrame: 0.92f, MinDistance: 1.2f,
        KeepsStartLens: false, Memory: 1.0f);

    /// <summary>The envelope forgets (and the fitted distance may shrink).</summary>
    public bool Forgets => float.IsFinite(Memory);
}

/// <summary>
/// The space a dying body takes up over its fall, as the Focused transitions frame it (docs/DEATH_SHOTS.md §5.2).
/// Game-free. Two parts:
/// - laid down ahead of the fall, so the shot is not left chasing it: the column the body stands in (the top of its
///   head down to the ground under its hips, on the first frame) and the ground in front of and behind the hips,
///   which widens with the fall (<see cref="Progress"/>) up to <see cref="FallFraming.FootprintReach"/> of the
///   standing height;
/// - seen: every point of the body on every frame since, kept as the six points that reach furthest along ±x, ±y,
///   ±z.
/// It never shrinks, unless the framing forgets (<see cref="FallFraming.Memory"/>): then what was taken in is kept in
/// slices of <see cref="Slice"/> s, and the slices older than the memory are dropped (the ground margin with the
/// slice it last widened in). The shot fits the body as it is now plus these points (<see cref="Points"/>); the box
/// around all of them is <see cref="Min"/>..<see cref="Max"/>.
/// </summary>
public sealed class FallEnvelope
{
    /// <summary>The length of one slice of a forgetting envelope, seconds.</summary>
    public const float Slice = 0.1f;

    private readonly Vector3[] extremes = new Vector3[6];
    private readonly List<Vector3> points = new(10);
    // a forgetting envelope: the six extremes of each earlier slice, with the time it began
    private readonly Queue<(float Start, Vector3[] Extremes)> slices = new();
    private float sliceStart;
    // the fall's start: the hips, the ground under them, the top of the head, the height, the body's horizontal front
    private Vector3 hips0, under, front;
    private float top0, standing;

    public bool Has { get; private set; }
    public Vector3 Min { get; private set; }
    public Vector3 Max { get; private set; }
    /// <summary>The ground under the body when the fall began, and the top of the head then.</summary>
    public float Ground { get; private set; }
    public float StandingTop { get; private set; }
    /// <summary>How far the fall has gone, 0..1 (it never goes back): the most the top of the head has come down
    /// from where it stood, or the hips have moved across, as a part of <see cref="FallFraming.WidensOver"/> of the
    /// standing height.</summary>
    public float Progress { get; private set; }

    /// <summary>The predicted points and the six extremes seen so far (or within the memory).</summary>
    public IReadOnlyList<Vector3> Points => points;

    public void Reset()
    {
        Has = false;
        Progress = 0f;
        points.Clear();
        slices.Clear();
    }

    /// <summary>
    /// Takes one frame of the body: the seven points, the rest (may be null), the top of the head, the ground under
    /// the body, the time since the shot began. The first frame lays down the column; the ground margin in front of
    /// and behind the hips (along the body's horizontal front then) widens as the fall goes.
    /// </summary>
    public void Add(in BodyPoints p, IReadOnlyList<Vector3>? extra, Vector3 headTop, float ground, Vector3 frontHorizontal, FallFraming framing, float time)
    {
        if (!p.IsFinite || !Finite(headTop) || !float.IsFinite(ground)) return;
        var forgets = framing.Forgets;
        var widened = false;
        if (!Has)
        {
            Has = true;
            Ground = ground;
            StandingTop = top0 = headTop.Y;
            Min = Max = p.Hips;
            for (var i = 0; i < 6; i++) extremes[i] = p.Hips;
            sliceStart = time;
            standing = MathF.Max(0.3f, headTop.Y - ground);
            front = frontHorizontal.LengthSquared() > 1e-6f ? Vector3.Normalize(new Vector3(frontHorizontal.X, 0f, frontHorizontal.Z)) : Vector3.UnitZ;
            hips0 = p.Hips;
            under = new Vector3(p.Hips.X, ground, p.Hips.Z);
            Take(new Vector3(p.Hips.X, headTop.Y, p.Hips.Z));
            Take(under);
        }
        else if (forgets && time - sliceStart >= Slice)
        {
            // A new slice: the one that ends goes into the past, the ones older than the memory are let go.
            slices.Enqueue((sliceStart, (Vector3[])extremes.Clone()));
            sliceStart = time;
            for (var i = 0; i < 6; i++) extremes[i] = p.Hips;
            while (slices.Count > 0 && time - (slices.Peek().Start + Slice) > framing.Memory) slices.Dequeue();
        }
        // The fall's progress: how far the head has come down, or the hips have moved across.
        var across = new Vector2(p.Hips.X - hips0.X, p.Hips.Z - hips0.Z).Length();
        var now = Math.Clamp(MathF.Max(top0 - headTop.Y, across) / MathF.Max(1e-3f, framing.WidensOver * standing), 0f, 1f);
        if (now > Progress)
        {
            Progress = now;
            widened = true;
        }
        // The ground margin, as far as the fall has gone. (Taken again only when it widens: a forgetting envelope
        // lets it go with the slice it last widened in, once the fall stops.)
        if (widened)
        {
            var margin = framing.FootprintReach * standing * Progress;
            Take(under + front * margin);
            Take(under - front * margin);
        }
        Take(p.Hips);
        Take(p.Chest);
        Take(p.Head);
        Take(headTop);
        Take(p.ShoulderL);
        Take(p.ShoulderR);
        Take(p.FootL);
        Take(p.FootR);
        if (extra != null)
            for (var i = 0; i < extra.Count; i++)
                if (Finite(extra[i])) Take(extra[i]);
        StandingTop = MathF.Max(StandingTop, headTop.Y);

        points.Clear();
        points.AddRange(extremes);
        if (!forgets) return;
        foreach (var (_, past) in slices) points.AddRange(past);
        Min = Max = points[0];
        foreach (var v in points)
        {
            Min = Vector3.Min(Min, v);
            Max = Vector3.Max(Max, v);
        }
    }

    private void Take(Vector3 v)
    {
        if (v.X < extremes[0].X) extremes[0] = v;
        if (v.X > extremes[1].X) extremes[1] = v;
        if (v.Y < extremes[2].Y) extremes[2] = v;
        if (v.Y > extremes[3].Y) extremes[3] = v;
        if (v.Z < extremes[4].Z) extremes[4] = v;
        if (v.Z > extremes[5].Z) extremes[5] = v;
        Min = Vector3.Min(Min, v);
        Max = Vector3.Max(Max, v);
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
