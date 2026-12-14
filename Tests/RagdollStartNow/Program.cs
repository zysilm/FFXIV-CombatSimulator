// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// Ragdoll tab > Ragdoll Trigger > "Now" (CombatSimulator/Animation/RagdollStartNow.cs): the delay kept from a wait,
// the body chosen, and a waiting ragdoll started on its next frame by its normal start. The ragdoll is the library's
// own (public API, a hand-made humanoid on a flat ground, as in the library's tests/LibrarySample). Exit code 0 = pass.

using System.Numerics;
using AdvancedRagdoll;
using AdvancedRagdoll.Hosting;
using AdvancedRagdoll.SkeletonProfiles;
using CombatSimulator.Animation;

const float Dt = 1f / 60f;
var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) failures++;
}

Console.WriteLine("Delay kept:");
Check(RagdollStartNow.DelayFor(1.234f, 30f) == 1.2f, "1.234 s -> 1.2 s");
Check(RagdollStartNow.DelayFor(2.96f, 30f) == 3.0f, "2.96 s -> 3.0 s");
Check(RagdollStartNow.DelayFor(0.04f, 30f) == 0f, "0.04 s -> 0 s");
Check(RagdollStartNow.DelayFor(-1f, 30f) == 0f, "negative -> 0 s");
Check(RagdollStartNow.DelayFor(45f, 30f) == 30f, "past the maximum -> the maximum");
Check(RagdollStartNow.DelayFor(float.NaN, 30f) == 0f, "not a number -> 0 s");

Console.WriteLine("Body chosen:");
Check(RagdollStartNow.Choose(Array.Empty<(bool, float)>()) == -1, "nothing waits -> none");
Check(RagdollStartNow.Choose(new[] { (false, 2f), (false, 0.5f), (false, 1f) }) == 1, "most recent death (shortest wait)");
Check(RagdollStartNow.Choose(new[] { (false, 0.2f), (true, 3f), (false, 0.1f) }) == 1, "the player first, whatever the others");

Console.WriteLine("Library fields:");
Check(RagdollStartNow.Available, "elapsed / trigger / triggerStagger found in the AdvancedRagdoll package");

Console.WriteLine("Starting a waiting ragdoll:");
{
    using var r = NewRagdoll(out var actor);
    Check(!RagdollStartNow.IsWaiting(null, out _) && !RagdollStartNow.IsWaiting(r, out _), "inactive: not waiting");
    r.Activate(new RagdollActivation(RagdollTriggerMode.FixedDelay, Delay: 5f));
    for (var i = 0; i < 30; i++) { r.Step(Dt); r.WritePose(); }
    var waiting = RagdollStartNow.IsWaiting(r, out var waited);
    Check(r.Phase == RagdollPhase.Waiting && waiting && MathF.Abs(waited - 0.5f) < 0.02f,
        $"waiting after 30 frames of a 5 s delay (phase {r.Phase}, waited {waited:F3} s)");
    Check(RagdollStartNow.Start(r), "started");
    var phase = r.Step(Dt);
    r.WritePose();
    Check(phase is RagdollPhase.Running or RagdollPhase.Resting && r.PhysicsStarted, $"physics on the next frame ({phase})");
    Check(actor.Started == 1, $"OnPhysicsStarted once ({actor.Started})");
    Check(!RagdollStartNow.IsWaiting(r, out _) && !RagdollStartNow.Start(r), "running: not waiting, not started again");
}
{
    using var r = NewRagdoll(out _);
    r.Activate(new RagdollActivation(RagdollTriggerMode.FixedDelay, Delay: 0f, Stagger: 5f));
    for (var i = 0; i < 10; i++) { r.Step(Dt); r.WritePose(); }
    Check(r.Phase == RagdollPhase.Waiting && RagdollStartNow.IsWaiting(r, out _), "delay reached, held by its stagger: waiting");
    RagdollStartNow.Start(r);
    Check(r.Step(Dt) is RagdollPhase.Running or RagdollPhase.Resting, "the stagger is cleared too");
}
{
    using var r = NewRagdoll(out _);
    r.Activate(new RagdollActivation(RagdollTriggerMode.AnimationLastFrame, Delay: 5f));
    r.Step(Dt);
    r.WritePose();
    Check(r.Phase == RagdollPhase.Waiting && !RagdollStartNow.IsWaiting(r, out _) && !RagdollStartNow.Start(r),
        "a start found from the animation is not a fixed delay: left alone");
}

Console.WriteLine(failures == 0 ? "RagdollStartNow: all checks passed." : $"RagdollStartNow: {failures} check(s) failed.");
return failures == 0 ? 0 : 1;

static Ragdoll NewRagdoll(out SampleActor actor)
{
    var (names, parents, reference) = Humanoid();
    var skeleton = new ArraySkeleton(names, parents, reference);
    skeleton.SetRoot(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.12f), Vector3.One);
    actor = new SampleActor(new ActorId(42));
    var host = new RagdollHost { Skeleton = skeleton, World = DelegateWorldQuery.FlatGround(0f), Actor = actor };
    return new Ragdoll(host, SkeletonProfile.Auto());
}

// A 22-bone humanoid, about 1.75 m tall (the library's tests/LibrarySample).
static (string[] Names, short[] Parents, BoneTransform[] Reference) Humanoid()
{
    var bones = new (string Name, string? Parent, Vector3 Offset)[]
    {
        ("pelvis", null, new(0f, 1.00f, 0f)),
        ("spine", "pelvis", new(0f, 0.12f, 0f)),
        ("chest", "spine", new(0f, 0.20f, 0f)),
        ("neck", "chest", new(0f, 0.20f, 0f)),
        ("head", "neck", new(0f, 0.10f, 0f)),
        ("head_end", "head", new(0f, 0.20f, 0f)),
        ("upperarm_l", "chest", new(0.20f, 0.15f, 0f)),
        ("forearm_l", "upperarm_l", new(0f, -0.30f, 0f)),
        ("hand_l", "forearm_l", new(0f, -0.26f, 0f)),
        ("hand_end_l", "hand_l", new(0f, -0.15f, 0f)),
        ("upperarm_r", "chest", new(-0.20f, 0.15f, 0f)),
        ("forearm_r", "upperarm_r", new(0f, -0.30f, 0f)),
        ("hand_r", "forearm_r", new(0f, -0.26f, 0f)),
        ("hand_end_r", "hand_r", new(0f, -0.15f, 0f)),
        ("thigh_l", "pelvis", new(0.10f, -0.05f, 0f)),
        ("shin_l", "thigh_l", new(0f, -0.45f, 0f)),
        ("foot_l", "shin_l", new(0f, -0.42f, 0f)),
        ("toe_end_l", "foot_l", new(0f, -0.06f, 0.16f)),
        ("thigh_r", "pelvis", new(-0.10f, -0.05f, 0f)),
        ("shin_r", "thigh_r", new(0f, -0.45f, 0f)),
        ("foot_r", "shin_r", new(0f, -0.42f, 0f)),
    };
    var names = bones.Select(b => b.Name).Append("toe_end_r").ToArray();
    var parents = new short[names.Length];
    var reference = new BoneTransform[names.Length];
    for (var i = 0; i < bones.Length; i++)
    {
        parents[i] = bones[i].Parent == null ? (short)-1 : (short)Array.IndexOf(names, bones[i].Parent);
        reference[i] = new BoneTransform(bones[i].Offset, Quaternion.Identity, Vector3.One);
    }
    parents[^1] = (short)Array.IndexOf(names, "foot_r");
    reference[^1] = new BoneTransform(new Vector3(0f, -0.06f, 0.16f), Quaternion.Identity, Vector3.One);
    return (names, parents, reference);
}

sealed class SampleActor(ActorId id) : IRagdollActor
{
    public int Started;
    public ActorId Id { get; } = id;
    public bool Exists => true;
    public RagdollFidelity Fidelity => RagdollFidelity.Primary;
    public float FacingYaw => 0f;
    public bool TryGetAnimationSample(out AnimationSample sample) { sample = default; return false; }
    public void OnPhysicsStarted() => Started++;
    public void OnPhysicsFrame(Vector3 rootBodyPosition) { }
    public void OnDeactivated() { }
}
