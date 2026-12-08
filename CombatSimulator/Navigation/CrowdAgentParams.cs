// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using DotRecast.Detour.Crowd;

namespace CombatSimulator.Navigation;

/// <summary>
/// The DetourCrowd parameters of an actor <see cref="CrowdMover"/> moves. Pure (DotRecast only), so the
/// offline navigation test (Tests/Navigation) runs the crowd with exactly these.
/// </summary>
public static class CrowdAgentParams
{
    /// <summary>
    /// An actor walking (or standing and allowed to be shoved), or one holding its ground.
    /// <para>
    /// DetourCrowd resolves overlapping bodies every update (DtCrowd's collision pass, whatever the update
    /// flags): each agent is pushed out of every neighbour within its collision query range until the two
    /// are a radius sum apart. The player is in the crowd as an obstacle agent, so an enemy standing to
    /// fight was shoved away as the player stood in or walked into it. In the game nobody is shoved: bodies
    /// overlap. One holding its ground (<paramref name="holdGround"/>) has no neighbours (a collision query
    /// range of 0), so nothing displaces it; those walking still find it among their neighbours, steer round
    /// it and are pushed out of it themselves.
    /// </para>
    /// </summary>
    public static DtCrowdAgentParams For(float radius, float speed, bool holdGround = false)
    {
        return new DtCrowdAgentParams
        {
            radius = radius,
            height = 2f,
            maxAcceleration = MathF.Max(8f, speed * 4f),
            maxSpeed = MathF.Max(0.5f, speed),
            collisionQueryRange = holdGround ? 0f : MathF.Max(3f, radius * 8f),
            pathOptimizationRange = MathF.Max(6f, radius * 30f),
            separationWeight = 1.5f,
            updateFlags = DtCrowdAgentUpdateFlags.DT_CROWD_ANTICIPATE_TURNS | DtCrowdAgentUpdateFlags.DT_CROWD_OBSTACLE_AVOIDANCE |
                          DtCrowdAgentUpdateFlags.DT_CROWD_SEPARATION | DtCrowdAgentUpdateFlags.DT_CROWD_OPTIMIZE_VIS |
                          DtCrowdAgentUpdateFlags.DT_CROWD_OPTIMIZE_TOPO,
            obstacleAvoidanceType = 2,
        };
    }
}
