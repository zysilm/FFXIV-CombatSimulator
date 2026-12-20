// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Trees;
using CombatSimulator.Animation;
using BepuSimulation = BepuPhysics.Simulation;

namespace CombatSimulator.Npcs;

/// <summary>One body under a ray: whose rig, which bone's body, where the ray met its collision shape.</summary>
internal readonly record struct DragControlHit(Ragdoll Ragdoll, string Bone, BodyHandle Body, Vector3 Point, Vector3 Normal, float Distance);

/// <summary>
/// Drag control's physics side (docs/ENEMY_CONTROL_GRAB.md §5), with no game types, so Tests/RagdollReplay --drag runs it
/// on the real controller offline. Picking is an exact ray test against the rigs' own collision shapes (capsules,
/// boxes, fitted hulls, mesh bodies: whatever each body was built with), through the library's extension context; the
/// hold is the library's anchored grab (<c>CreateGrabConstraintAt</c>) with a moving target.
/// </summary>
internal static class DragControlPicker
{
    /// <summary>
    /// The nearest body any of <paramref name="ragdolls"/> has on the ray (<paramref name="direction"/> need not be unit
    /// length), within <paramref name="maxDistance"/>. Only bodies that carry the skeleton are candidates: on a humanoid
    /// rig the jiggle bodies (soft springs) and cloth bodies are passed through, so the ray goes on to the body under
    /// them (a soft spring cannot hold the body up; the grab would only stretch it).
    /// </summary>
    public static bool TryPick(IEnumerable<Ragdoll> ragdolls, Vector3 origin, Vector3 direction, float maxDistance, out DragControlHit hit)
    {
        hit = default;
        if (!Finite(origin) || !Finite(direction) || direction.LengthSquared() < 1e-10f || !(maxDistance > 0f))
            return false;
        var dir = Vector3.Normalize(direction);
        var best = maxDistance;
        var found = false;
        foreach (var ragdoll in ragdolls)
        {
            if (ragdoll == null || !TryPickOne(ragdoll, origin, dir, best, null, out var candidate)) continue;
            if (candidate.Distance >= best && found) continue;
            best = candidate.Distance;
            hit = candidate;
            found = true;
        }
        return found;
    }

    /// <summary>The nearest pickable body of one rig on the ray (unit <paramref name="direction"/>).
    /// <paramref name="onlyBody"/>: test that one body alone (the offline check's brute force).</summary>
    public static bool TryPickOne(Ragdoll ragdoll, Vector3 origin, Vector3 direction, float maxDistance, int? onlyBody, out DragControlHit hit)
    {
        hit = default;
        if (!ragdoll.IsActive || !ragdoll.PhysicsStarted) return false;
        var ctx = ragdoll.ExtensionContext;
        var simulation = ctx.Simulation;
        if (simulation == null) return false;

        var bodies = PickableBodies(ctx, simulation);
        if (onlyBody is { } only)
        {
            if (!bodies.TryGetValue(only, out var name)) return false;
            bodies = new Dictionary<int, string> { [only] = name };
        }
        if (bodies.Count == 0) return false;

        var handler = new RigRay { Bodies = bodies };
        simulation.RayCast(origin, direction, maxDistance, ref handler);
        if (!handler.Hit) return false;

        var normal = handler.Normal.LengthSquared() > 1e-10f ? Vector3.Normalize(handler.Normal) : -direction;
        if (Vector3.Dot(normal, direction) > 0f) normal = -normal;
        hit = new DragControlHit(ragdoll, bodies[handler.Handle], new BodyHandle(handler.Handle),
            origin + direction * handler.T, normal, handler.T);
        return true;
    }

    /// <summary>Body handle → bone name of every body a pick may take on this rig (see <see cref="TryPick"/>).</summary>
    public static Dictionary<int, string> PickableBodies(RagdollExtensionContext ctx, BepuSimulation simulation)
    {
        var all = new Dictionary<string, BodyHandle>(StringComparer.Ordinal);
        for (var i = 0; i < ctx.BoneCount; i++)
        {
            var bone = ctx.GetBone(i);
            if (!string.IsNullOrEmpty(bone.Name) && simulation.Bodies.BodyExists(bone.BodyHandle))
                all[bone.Name] = bone.BodyHandle;
        }

        var profile = FfxivHumanoidProfile.Profile;
        var humanoid = all.Count > 0;
        foreach (var signature in profile.SignatureBones)
            humanoid &= all.ContainsKey(signature);

        var result = new Dictionary<int, string>(all.Count);
        foreach (var (name, handle) in all)
        {
            if (humanoid && !CarriesSkeleton(profile, name)) continue;
            result[handle.Value] = name;
        }
        return result;
    }

    /// <summary>A body of the humanoid profile's own rig that is not a jiggle or cloth body. Bodies the rig added on top
    /// of the profile (soft tissue found on the skeleton) are jiggle bodies by construction.</summary>
    private static bool CarriesSkeleton(SkeletonProfile profile, string name)
    {
        if (profile.Classes.Cloth.Matches(name) || profile.Classes.SoftTissue.Matches(name)) return false;
        foreach (var def in profile.BoneDefinitions)
            if (def.Name == name) return !def.SoftBody;
        return false;
    }

    private struct RigRay : IRayHitHandler
    {
        public Dictionary<int, string> Bodies;
        public bool Hit;
        public float T;
        public Vector3 Normal;
        public int Handle;

        public bool AllowTest(CollidableReference collidable)
            => collidable.Mobility != CollidableMobility.Static && Bodies.ContainsKey(collidable.BodyHandle.Value);

        public bool AllowTest(CollidableReference collidable, int childIndex) => AllowTest(collidable);

        public void OnRayHit(in RayData ray, ref float maximumT, float t, Vector3 normal, CollidableReference collidable, int childIndex)
        {
            if (!float.IsFinite(t) || t < 0f || t > maximumT) return;
            maximumT = t;
            Hit = true;
            T = t;
            Normal = normal;
            Handle = collidable.BodyHandle.Value;
        }
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// <summary>
/// One held body: the library's anchored grab on the picked body at the picked point (the point is fixed in that
/// body's frame, so the body hangs and turns about it), its target moved every frame. The servo is the library's:
/// finite force (at least enough to carry the whole rig, scaled by its weight), a capped approach speed, and joints,
/// weight, ground and other bodies all still in play, so nothing is teleported.
/// </summary>
internal sealed class DragControlGrab
{
    /// <summary>The servo's approach speed cap (m/s); the library caps it at its own limit too.</summary>
    public const float ServoMaxSpeed = 4f;
    /// <summary>The servo's spring frequency (Hz): firm enough to lift, soft enough not to snap the limb.</summary>
    public const float ServoSpringFrequency = 30f;
    /// <summary>The force asked for (the library's own default); the library raises it to what carrying this rig takes
    /// (its weight × headroom).</summary>
    public const float ServoForce = 1000f;

    private readonly RagdollExtensionContext ctx;
    private readonly BepuSimulation simulation;
    private readonly int generation;
    private readonly int slot;
    private readonly Vector3 localOffset;

    public Ragdoll Ragdoll { get; }
    public string Bone { get; }
    public BodyHandle Body { get; }
    /// <summary>The point caught, in the world, at the press.</summary>
    public Vector3 CaughtAt { get; }
    /// <summary>The last target handed to the servo.</summary>
    public Vector3 Target { get; private set; }

    private DragControlGrab(Ragdoll ragdoll, RagdollExtensionContext ctx, BepuSimulation simulation, int generation, int slot,
        string bone, BodyHandle body, Vector3 localOffset, Vector3 caughtAt)
    {
        Ragdoll = ragdoll;
        this.ctx = ctx;
        this.simulation = simulation;
        this.generation = generation;
        this.slot = slot;
        Bone = bone;
        Body = body;
        this.localOffset = localOffset;
        CaughtAt = caughtAt;
        Target = caughtAt;
    }

    /// <summary>Takes hold of <paramref name="hit"/> where the ray met it. Null when the rig is gone or refuses.</summary>
    public static DragControlGrab? TryStart(DragControlHit hit)
    {
        var ragdoll = hit.Ragdoll;
        if (!ragdoll.IsActive || !ragdoll.PhysicsStarted) return null;
        var ctx = ragdoll.ExtensionContext;
        var simulation = ctx.Simulation;
        if (simulation == null || !simulation.Bodies.BodyExists(hit.Body)) return null;

        var slot = ragdoll.CreateGrabConstraintAt(hit.Bone, hit.Point, hit.Point, 0, ServoForce, ServoMaxSpeed, ServoSpringFrequency);
        if (slot is not { } id) return null;
        var pose = simulation.Bodies.GetBodyReference(hit.Body).Pose;
        var local = Vector3.Transform(hit.Point - pose.Position, Quaternion.Inverse(pose.Orientation));
        return new DragControlGrab(ragdoll, ctx, simulation, ctx.ExternalBodyGeneration, id, hit.Bone, hit.Body, local, hit.Point);
    }

    /// <summary>The rig is still the one the grab was made on (not deactivated, not rebuilt).</summary>
    public bool Valid => Ragdoll.IsActive && ctx.Simulation == simulation && ctx.ExternalBodyGeneration == generation &&
                         simulation.Bodies.BodyExists(Body);

    /// <summary>Where the held point is now (the caught point, carried by its body).</summary>
    public Vector3 HeldPoint
    {
        get
        {
            if (!Valid) return Target;
            var pose = simulation.Bodies.GetBodyReference(Body).Pose;
            return pose.Position + Vector3.Transform(localOffset, pose.Orientation);
        }
    }

    public void SetTarget(Vector3 target)
    {
        if (!Valid || !float.IsFinite(target.X) || !float.IsFinite(target.Y) || !float.IsFinite(target.Z)) return;
        Target = target;
        Ragdoll.UpdateGrabTarget(slot, target);
    }

    /// <summary>Lets go. The bodies keep the velocity they have (the servo's cap bounds it); the library puts the rig's
    /// sleep back once its last grab is gone.</summary>
    public void Release()
    {
        if (Valid) Ragdoll.RemoveGrabConstraint(slot);
    }

    /// <summary>The fastest any body of the rig moves now (m/s), for the log and the offline check.</summary>
    public float TopSpeed() => Valid ? TopSpeed(ctx, simulation) : 0f;

    public static float TopSpeed(RagdollExtensionContext ctx, BepuSimulation simulation)
    {
        var top = 0f;
        for (var i = 0; i < ctx.BoneCount; i++)
        {
            var handle = ctx.GetBone(i).BodyHandle;
            if (!simulation.Bodies.BodyExists(handle)) continue;
            top = MathF.Max(top, simulation.Bodies.GetBodyReference(handle).Velocity.Linear.Length());
        }
        return top;
    }
}
