// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using DotRecast.Detour.Crowd;

namespace CombatSimulator.Navigation;

/// <summary>
/// The player pushing into an actor the crowd moves: the actor gives way with weight. Pure (DotRecast only), so the
/// offline navigation test (Tests/Navigation) runs exactly this.
/// <para>
/// The player is not a crowd agent. DetourCrowd's collision pass (DtCrowd.HandleCollisions: four passes, each moving
/// an agent's position by half the overlap × 0.7 per overlapping neighbour, averaged, its velocity untouched) shoved
/// whoever the player walked into at the player's own speed, at once, with no walk. Instead each actor keeps a push
/// velocity: it heads for "away from the player, faster the deeper the overlap" with a limited acceleration and a
/// top speed, both lower the bigger (heavier) the actor; with no overlap it brakes to a stop. The push moves the
/// actor along the floor of its corridor (the same surface walk the crowd's own move uses: it slides along walls and
/// never leaves the mesh), before the crowd's step, which then keeps actors apart from each other as before.
/// </para>
/// </summary>
public static class CrowdPush
{
    /// <summary>The player (or whoever pushes): where it is, how wide, and how it moves.</summary>
    public readonly record struct Pusher(Vector3 Position, float Radius, Vector3 Velocity);

    // An actor of this radius weighs 1; weight grows with the square of the radius (its footprint).
    public const float ReferenceRadius = 0.5f;
    // At weight 1: the fastest it is pushed, and how quickly it gets there (m/s, m/s²). Top speed falls with the
    // square root of the weight (r 1.5: 1.67 m/s), acceleration with the weight (r 1.5: 2.2 m/s²).
    public const float ReferenceMaxSpeed = 5f;
    public const float ReferenceAcceleration = 20f;
    // Light actors (r 0.3) are never pushed faster than a run.
    public const float SpeedLimit = 6f;
    // Slowing down (less overlap, or none) is this much quicker than speeding up: it stops within a short slide.
    public const float BrakeScale = 2f;
    // The speed it heads for per metre of overlap (1/s): walking into it at 2.4 m/s, a light actor gives way at the
    // walk with about 0.3 m of overlap; the player can stand in it a little, as in the game.
    public const float Stiffness = 8f;
    // Bodies this far apart in height (the player on a ledge above) do not push.
    public const float VerticalReach = 2f;

    public static float Mass(float radius)
    {
        var scale = MathF.Max(radius, 0.3f) / ReferenceRadius;
        return scale * scale;
    }

    public static float MaxSpeed(float radius) => MathF.Min(SpeedLimit, ReferenceMaxSpeed / MathF.Sqrt(Mass(radius)));

    public static float Acceleration(float radius) => ReferenceAcceleration / Mass(radius);

    /// <summary>
    /// The push velocity an actor at <paramref name="position"/> heads for: straight away from the pusher, the deeper the
    /// overlap the faster, up to <see cref="MaxSpeed"/>; zero when the bodies do not overlap. Centred on the pusher, it
    /// keeps going the way it was pushed (or the way the pusher walks).
    /// </summary>
    public static Vector3 Target(Vector3 position, float radius, in Pusher pusher, Vector3 current)
    {
        if (MathF.Abs(position.Y - pusher.Position.Y) >= VerticalReach)
            return Vector3.Zero;
        var away = new Vector3(position.X - pusher.Position.X, 0f, position.Z - pusher.Position.Z);
        var distance = away.Length();
        var depth = radius + pusher.Radius - distance;
        if (depth <= 0f)
            return Vector3.Zero;
        Vector3 direction;
        if (distance > 0.05f)
            direction = away / distance;
        else
        {
            var was = new Vector3(current.X, 0f, current.Z);
            var walks = new Vector3(pusher.Velocity.X, 0f, pusher.Velocity.Z);
            direction = was.LengthSquared() > 1e-4f ? Vector3.Normalize(was)
                : walks.LengthSquared() > 1e-4f ? Vector3.Normalize(walks)
                : Vector3.UnitX;
        }
        return direction * MathF.Min(MaxSpeed(radius), Stiffness * depth);
    }

    /// <summary>
    /// The push velocity one step on: toward <paramref name="target"/> at most at the actor's acceleration (braking
    /// twice that). Within one step of the target it is exactly the target (zero: stopped).
    /// </summary>
    public static Vector3 Step(Vector3 push, Vector3 target, float radius, float deltaTime)
    {
        var rate = Acceleration(radius) * (target.LengthSquared() >= push.LengthSquared() ? 1f : BrakeScale);
        var change = target - push;
        var length = change.Length();
        var most = rate * deltaTime;
        return length > most ? push + change * (most / length) : target;
    }

    /// <summary>
    /// Move the agent by its push for one step along the floor of its corridor (DtPathCorridor.MovePosition, as the
    /// crowd's own move does: it slides along walls and stays on the mesh). Returns the push it really made: against a
    /// wall only the slide, so no speed builds up into it.
    /// </summary>
    public static Vector3 Move(DtCrowd crowd, DtCrowdAgent agent, Vector3 push, float deltaTime)
    {
        if (push == Vector3.Zero || deltaTime <= 0f || agent.state != DtCrowdAgentState.DT_CROWDAGENT_STATE_WALKING)
            return push;
        var from = NavMeshBuild.ToVector(agent.npos);
        var wanted = from + push * deltaTime;
        agent.corridor.MovePosition(NavMeshBuild.ToRc(wanted), crowd.GetNavMeshQuery(), crowd.GetFilter(agent.option.queryFilterType));
        agent.npos = agent.corridor.GetPos();
        // Standing (no goal): its corridor is just where it stands now, as the crowd's own move leaves it.
        if (agent.targetState is DtMoveRequestState.DT_CROWDAGENT_TARGET_NONE or DtMoveRequestState.DT_CROWDAGENT_TARGET_VELOCITY)
        {
            agent.corridor.Reset(agent.corridor.GetFirstPoly(), agent.npos);
            agent.partial = false;
        }
        var moved = NavMeshBuild.ToVector(agent.npos) - from;
        moved = new Vector3(moved.X, 0f, moved.Z) / deltaTime;
        return moved.LengthSquared() < push.LengthSquared() ? moved : push;
    }

    /// <summary>One step of an actor's push: its new push velocity, the agent moved by it.</summary>
    public static Vector3 Advance(DtCrowd crowd, DtCrowdAgent agent, float radius, Vector3 push, in Pusher? pusher, float deltaTime)
    {
        if (deltaTime <= 0f)
            return push;
        var target = pusher is { } p ? Target(NavMeshBuild.ToVector(agent.npos), radius, p, push) : Vector3.Zero;
        push = Step(push, target, radius, deltaTime);
        return Move(crowd, agent, push, deltaTime);
    }
}
