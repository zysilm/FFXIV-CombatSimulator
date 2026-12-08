// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;

namespace CombatSimulator.Combat;

/// <summary>
/// The corpses a walker may step onto, answered by the ragdolls (the plugin's corpse module; the offline test
/// <c>tests/CorpseOnEnemy</c> of AdvancedRagdoll answers it from its own ragdoll).
/// </summary>
public interface ICorpseStepSurface
{
    /// <summary>
    /// The root height at which the walker's own lowest colliders rest on a corpse lying low on the ground, were its
    /// root at <paramref name="root"/>, sampled along the way from <paramref name="from"/> (<paramref name="pathSamples"/>
    /// points, the last at <paramref name="root"/>). <paramref name="terrainY"/> is the ground there. False when no
    /// lying corpse is under those colliders within the walker's step limit, or the walker does not collide with one.
    /// </summary>
    bool TryStepHeight(nint walker, Vector3 from, Vector3 root, float terrainY, int pathSamples, out float rootY);
}

/// <summary>
/// One walker stepping onto a corpse that lies on the ground, for every crowd-driven actor (enemies and allies alike).
/// The root rises before the walker's legs reach the body (the height is looked up where the walker will be a moment
/// from now, with its real colliders), holds while it stands on it, and comes down smoothly once it has walked off.
/// A walker that is not moving is never lifted onto a body (a corpse landing on it or beside it lifts nothing); one
/// already standing on a body keeps standing on it.
/// Pure: no game state; the caller adds <see cref="Lift"/> to the root's ground height.
/// </summary>
public sealed class CorpseStep
{
    /// <summary>Faster than this (m/s, horizontal) is walking.</summary>
    public const float MovingSpeed = 0.2f;
    /// <summary>How far ahead the height is looked up: this many seconds of travel, at least <see cref="MinLookAhead"/>.</summary>
    public const float LookAheadSeconds = 0.35f;
    public const float MinLookAhead = 0.3f;
    /// <summary>Path samples per metre of look-ahead (at most 8).</summary>
    private const float SamplesPerMetre = 10f;
    // Rising: quick and early (reached well before the legs arrive); coming down: slower and soft.
    private const float RiseTime = 0.06f, FallTime = 0.12f;
    private const float MinRiseSpeed = 1.2f, FallSpeed = 1.0f;
    private const float Held = 0.005f;

    /// <summary>How far the root is held above its ground for a corpse now (m, never negative).</summary>
    public float Lift { get; private set; }
    /// <summary>The height last asked for (m above ground).</summary>
    public float Target { get; private set; }
    private float liftSpeed;

    /// <summary>
    /// One frame. <paramref name="ground"/>: where the crowd has the walker (its ground height); <paramref name="rootOffset"/>:
    /// what the caller adds to that for every actor (a configured height offset); <paramref name="footLift"/>: the stance
    /// height a foot solver asks for on its own (0 for none), held to the same rule (only while walking or already up).
    /// Returns <see cref="Lift"/>.
    /// </summary>
    public float Update(ICorpseStepSurface? surface, nint walker, Vector3 ground, Vector3 velocity, float rootOffset,
        float footLift, float deltaTime)
    {
        if (!(deltaTime > 0f) || !float.IsFinite(ground.X + ground.Y + ground.Z))
            return Lift;
        var flat = new Vector2(velocity.X, velocity.Z);
        var speed = float.IsFinite(flat.X + flat.Y) ? flat.Length() : 0f;
        var moving = speed > MovingSpeed;
        var target = 0f;
        if (surface != null && (moving || Lift > Held))
        {
            var root = ground + new Vector3(0f, rootOffset, 0f);
            if (surface.TryStepHeight(walker, root, root, ground.Y, 1, out var here))
                target = MathF.Max(target, here - root.Y);
            if (moving)
            {
                var distance = MathF.Max(speed * LookAheadSeconds, MinLookAhead);
                var dir = flat / speed;
                var ahead = root + new Vector3(dir.X, 0f, dir.Y) * distance;
                var samples = Math.Clamp((int)MathF.Ceiling(distance * SamplesPerMetre), 1, 8);
                if (surface.TryStepHeight(walker, root, ahead, ground.Y, samples, out var next))
                    target = MathF.Max(target, next - root.Y);
            }
        }
        if ((moving || Lift > Held) && float.IsFinite(footLift))
            target = MathF.Max(target, footLift);
        Target = target = float.IsFinite(target) ? MathF.Max(0f, target) : 0f;

        var rising = target > Lift;
        var lift = SmoothDamp(Lift, target, ref liftSpeed, rising ? RiseTime : FallTime,
            rising ? MathF.Max(MinRiseSpeed, 2f * speed) : FallSpeed, deltaTime);
        if (lift < 0f || (target <= 0f && lift < 0.0005f)) { lift = 0f; liftSpeed = 0f; }
        Lift = lift;
        return Lift;
    }

    /// <summary>Back on the ground at once (the walker stopped being moved by the crowd, or collision is off).</summary>
    public void Clear()
    {
        Lift = Target = liftSpeed = 0f;
    }

    // Critically damped approach (the usual game "SmoothDamp"), its speed capped.
    private static float SmoothDamp(float current, float target, ref float speed, float smoothTime, float maxSpeed, float dt)
    {
        smoothTime = MathF.Max(0.0001f, smoothTime);
        var omega = 2f / smoothTime;
        var x = omega * dt;
        var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        var change = current - target;
        var maxChange = maxSpeed * smoothTime;
        change = Math.Clamp(change, -maxChange, maxChange);
        var to = current - change;
        var temp = (speed + omega * change) * dt;
        speed = (speed - omega * temp) * exp;
        var result = to + (change + temp) * exp;
        if ((target - current > 0f) == (result > target))
        {
            result = target;
            speed = (result - target) / dt;
        }
        return result;
    }
}
