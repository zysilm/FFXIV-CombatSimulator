// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;

namespace CombatSimulator.Npcs;

/// <summary>
/// Where Drag control (docs/ENEMY_CONTROL_GRAB.md §5) wants the held point: pure maths, no game and no physics, so the
/// offline check (Tests/RagdollReplay --drag) runs it as is.
///
/// The cursor moves the target on a plane through the point caught at the press, facing the camera (normal = the view
/// direction). The camera is read once, at the press: three exact screen rays (the cursor, and the cursor a few
/// pixels right and down) are kept, and the cursor's later position is mapped through them. For a pinhole camera and a
/// plane perpendicular to its view direction, screen position to plane point is exactly affine, so three rays define
/// it for the whole screen. A camera that moves by itself during the drag (a death camera following the body) then
/// cannot feed the body's own motion back into the target and carry it off.
/// </summary>
public sealed class DragControlPlane
{
    /// <summary>The nearest the plane may come to the press ray's origin (m).</summary>
    public const float MinDepth = 0.75f;
    /// <summary>How much farther than at the press the wheel may push the plane (m).</summary>
    public const float MaxExtraDepth = 6f;
    /// <summary>One wheel notch moves the plane by this fraction of its distance from the camera.</summary>
    public const float WheelStepFraction = 0.08f;

    private readonly Vector3 normal;
    private readonly Vector3 anchor;
    private readonly Vector3 centerOrigin, centerDir, xOrigin, xDir, yOrigin, yDir;
    private readonly Vector2 pressScreen;
    private readonly float stepX, stepY;
    private readonly float pressDepth;

    /// <summary>How far the wheel has moved the plane along the view direction (m; positive = away from the camera).</summary>
    public float DepthOffset { get; private set; }

    private DragControlPlane(Vector3 normal, Vector3 anchor, Vector2 pressScreen, float stepX, float stepY,
        Vector3 centerOrigin, Vector3 centerDir, Vector3 xOrigin, Vector3 xDir, Vector3 yOrigin, Vector3 yDir, float pressDepth)
    {
        this.normal = normal;
        this.anchor = anchor;
        this.pressScreen = pressScreen;
        this.stepX = stepX;
        this.stepY = stepY;
        this.centerOrigin = centerOrigin;
        this.centerDir = centerDir;
        this.xOrigin = xOrigin;
        this.xDir = xDir;
        this.yOrigin = yOrigin;
        this.yDir = yDir;
        this.pressDepth = pressDepth;
    }

    /// <summary>
    /// The plane of a press. <paramref name="anchor"/>: the point caught (on the press ray). <paramref name="viewDirection"/>:
    /// the camera's view direction. The rays: through the press position, through it moved <paramref name="stepX"/>
    /// pixels along the screen's X, and through it moved <paramref name="stepY"/> pixels along Y. False when the rays do
    /// not meet the plane in front of the camera.
    /// </summary>
    public static bool TryCreate(Vector3 anchor, Vector3 viewDirection, Vector2 pressScreen,
        Vector3 centerOrigin, Vector3 centerDir, float stepX, Vector3 xOrigin, Vector3 xDir, float stepY, Vector3 yOrigin, Vector3 yDir,
        out DragControlPlane plane)
    {
        plane = null!;
        if (!Finite(anchor) || !Finite(viewDirection) || viewDirection.LengthSquared() < 1e-8f ||
            MathF.Abs(stepX) < 1e-3f || MathF.Abs(stepY) < 1e-3f)
            return false;
        var n = Vector3.Normalize(viewDirection);
        // The rays must run into the plane (forward), or the mapping has no meaning.
        if (Vector3.Dot(centerDir, n) < 0.05f || Vector3.Dot(xDir, n) < 0.05f || Vector3.Dot(yDir, n) < 0.05f)
            return false;
        var depth = Vector3.Dot(anchor - centerOrigin, n);
        if (!float.IsFinite(depth) || depth < 0.05f)
            return false;
        plane = new DragControlPlane(n, anchor, pressScreen, stepX, stepY, centerOrigin, Vector3.Normalize(centerDir),
            xOrigin, Vector3.Normalize(xDir), yOrigin, Vector3.Normalize(yDir), depth);
        return true;
    }

    /// <summary>The wheel: <paramref name="notches"/> &gt; 0 pulls the plane towards the camera (as the game's zoom in).</summary>
    public void Scroll(float notches)
    {
        if (!float.IsFinite(notches) || notches == 0f) return;
        var depth = pressDepth + DepthOffset;
        depth -= notches * WheelStepFraction * depth;
        depth = Math.Clamp(depth, MathF.Min(MinDepth, pressDepth), pressDepth + MaxExtraDepth);
        DepthOffset = depth - pressDepth;
    }

    /// <summary>The point under the screen position <paramref name="screen"/> on the plane (wheel included).</summary>
    public Vector3 PointAt(Vector2 screen)
    {
        var planePoint = anchor + normal * DepthOffset;
        var q0 = Intersect(centerOrigin, centerDir, planePoint, normal);
        var qx = Intersect(xOrigin, xDir, planePoint, normal);
        var qy = Intersect(yOrigin, yDir, planePoint, normal);
        var d = screen - pressScreen;
        return q0 + (qx - q0) * (d.X / stepX) + (qy - q0) * (d.Y / stepY);
    }

    /// <summary>Where the ray (origin, unit direction) meets the plane; the ray's origin when it runs parallel to it.</summary>
    public static Vector3 Intersect(Vector3 origin, Vector3 direction, Vector3 planePoint, Vector3 planeNormal)
    {
        var denominator = Vector3.Dot(direction, planeNormal);
        if (MathF.Abs(denominator) < 1e-6f) return origin;
        return origin + direction * (Vector3.Dot(planePoint - origin, planeNormal) / denominator);
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// <summary>How the target handed to the physics follows the cursor: never faster than a cap, never farther than a
/// leash from where the held point actually is. The pull itself is the library's finite-force grab servo.</summary>
public static class DragControlTarget
{
    /// <summary>The fastest the target moves (m/s).</summary>
    public const float MaxTargetSpeed = 4f;
    /// <summary>The farthest the target may lead the held point (m): a body that is stuck (on the ground, against
    /// something) is pulled, not yanked.</summary>
    public const float Leash = 0.8f;

    /// <summary>The next target: <paramref name="previous"/> moved towards <paramref name="desired"/> by at most
    /// <see cref="MaxTargetSpeed"/> × <paramref name="dt"/>, then kept within <see cref="Leash"/> of
    /// <paramref name="heldPoint"/>.</summary>
    public static Vector3 Step(Vector3 previous, Vector3 desired, Vector3 heldPoint, float dt,
        float maxSpeed = MaxTargetSpeed, float leash = Leash)
    {
        if (!float.IsFinite(dt) || dt < 0f) dt = 0f;
        var next = MoveTowards(previous, desired, maxSpeed * dt);
        var lead = next - heldPoint;
        var length = lead.Length();
        if (length > leash && length > 1e-6f)
            next = heldPoint + lead * (leash / length);
        return next;
    }

    public static Vector3 MoveTowards(Vector3 from, Vector3 to, float maxDistance)
    {
        var delta = to - from;
        var length = delta.Length();
        if (length <= maxDistance || length < 1e-6f) return to;
        return from + delta * (maxDistance / length);
    }
}
