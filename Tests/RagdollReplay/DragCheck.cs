// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using AdvancedRagdoll;
using AdvancedRagdoll.Bepu;
using CombatSimulator.Animation;
using CombatSimulator.Npcs;

namespace RagdollReplay;

/// <summary>
/// Enemy Control's "On death: Drag control" (docs/ENEMY_CONTROL_GRAB.md §5), offline:
///   RagdollReplay &lt;file.rgdrec | folder&gt; --drag [--only text] [--max N] [--no-drag]
/// First the screen-to-plane maths alone (DragControlPlane against an exact pinhole camera, random cameras and cursors).
/// Then, per recording, the "what if" re-simulation (WhatIf.cs, profile limp, physics from the recorded start) with the
/// plugin's own Drag control code driving it, on the real controller with its real rig and the recorded ground:
///   - 2.5 s: the body settles;
///   - picking: a ray from a camera 2.5 m off, aimed at the centre of every body that may be picked, must take the body
///     a brute force over the bodies one at a time finds nearest, at the same distance; the hit point must lie on that
///     body's surface (a ray from 1 cm before it meets the body after 1 cm; on a capsule, its distance from the axis is
///     the radius);
///   - drag (3.6 s): a body part (a hand, a forearm, the head, a calf or the pelvis, by recording) is taken where the
///     ray meets it and the cursor goes up 220 px over 1.2 s, right 260 px over 1.5 s, then holds, the wheel two notches
///     nearer at 2.8 s; target and plane exactly as in the game (DragControlTarget, DragControlPlane);
///   - release, then 3.4 s more.
/// Measured: the held point's distance to the cursor's point at the end of each stage, the fastest body, non-finite
/// poses, and how far any joint opened (the written pose's distance from each body's bone to its nearest simulated
/// ancestor's, against the same distance at the press). --no-drag runs the same frames without taking hold (the
/// baseline for the joint and speed numbers). Exit code 0 when every check passed.
/// </summary>
internal static class DragCheck
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] DragBones = { "j_te_r", "j_ude_b_l", "j_kao", "j_asi_c_l", "j_te_l", "j_kosi" };

    private const float SettleSeconds = 2.5f;
    private const float LiftSeconds = 1.2f, SideSeconds = 1.5f, HoldSeconds = 0.9f;
    private const float WheelAt = 2.8f;
    private const float AfterSeconds = 3.4f;
    private const float LiftPixels = 220f, SidePixels = 260f;
    private const float Focal = 800f;
    private const float StepPixels = 40f;

    public static int Run(string[] args)
    {
        var failures = MathCheck();

        var only = Value(args, "--only");
        var max = int.Parse(Value(args, "--max") ?? "12", Inv);
        var noDrag = args.Contains("--no-drag");
        var target = args[0];
        var files = Directory.Exists(target)
            ? Directory.GetFiles(target, "*" + AdvancedRagdoll.Recording.RagdollRecordingFormat.FileExtension).OrderBy(p => p, StringComparer.Ordinal).ToArray()
            : new[] { target };
        if (only != null) files = files.Where(f => Path.GetFileName(f).Contains(only, StringComparison.OrdinalIgnoreCase)).ToArray();

        var folder = Path.Combine(Path.GetTempPath(), "DragControlCheck", noDrag ? "baseline" : "drag");
        Directory.CreateDirectory(folder);
        var run = 0;
        var totals = new Totals();
        foreach (var file in files)
        {
            if (run >= max) break;
            var state = new RunState(DragBones[run % DragBones.Length], noDrag);
            WhatIf.AfterFrame = state.OnFrame;
            string note;
            try
            {
                note = WhatIf.RunOne(file, "limp", 100, SettleSeconds + LiftSeconds + SideSeconds + HoldSeconds + AfterSeconds, false, folder);
            }
            catch (Exception ex)
            {
                note = $"ERROR {ex.GetType().Name}: {ex.Message}";
                state.Fail(note);
            }
            finally
            {
                WhatIf.AfterFrame = null;
            }
            if (note.StartsWith("SKIPPED", StringComparison.Ordinal)) { Console.WriteLine($"{Path.GetFileName(file)}: {note}"); continue; }
            run++;
            state.Finish();
            totals.Add(state);
            Console.WriteLine($"{Path.GetFileName(file)}: {state.Summary()}");
            if (state.Failures.Count > 0)
            {
                failures += state.Failures.Count;
                foreach (var f in state.Failures) Console.WriteLine("    FAIL " + f);
            }
        }
        Console.WriteLine(totals.Summary(noDrag));
        Console.WriteLine(failures == 0 ? "== drag check: PASS" : $"== drag check: {failures} FAILURE(S)");
        return failures == 0 ? 0 : 1;
    }

    private static string? Value(string[] args, string name)
    {
        var at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    // ---- the screen-to-plane maths against an exact pinhole camera ----

    private readonly record struct Pinhole(Vector3 Eye, Vector3 Forward, Vector3 Right, Vector3 Up, float Focal)
    {
        public static Pinhole Looking(Vector3 eye, Vector3 at, float focal)
        {
            var f = Vector3.Normalize(at - eye);
            var r = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
            var u = Vector3.Cross(r, f);
            return new Pinhole(eye, f, r, u, focal);
        }

        /// <summary>The ray through a screen offset from the centre (x right, y down, px). The origin is 1 m out along
        /// the ray, like ScreenRay's near point.</summary>
        public (Vector3 Origin, Vector3 Dir) Ray(Vector2 screen)
        {
            var dir = Vector3.Normalize(Forward + Right * (screen.X / Focal) - Up * (screen.Y / Focal));
            return (Eye + dir, dir);
        }

        public Vector2 Project(Vector3 p)
        {
            var d = p - Eye;
            var z = Vector3.Dot(d, Forward);
            return new Vector2(Focal * Vector3.Dot(d, Right) / z, -Focal * Vector3.Dot(d, Up) / z);
        }
    }

    private static DragControlPlane MakePlane(Pinhole cam, Vector3 anchor, Vector2 press)
    {
        var c = cam.Ray(press);
        var x = cam.Ray(press + new Vector2(StepPixels, 0f));
        var y = cam.Ray(press + new Vector2(0f, StepPixels));
        if (!DragControlPlane.TryCreate(anchor, cam.Forward, press, c.Origin, c.Dir, StepPixels, x.Origin, x.Dir, StepPixels, y.Origin, y.Dir, out var plane))
            throw new InvalidOperationException("no plane");
        return plane;
    }

    /// <summary>DragControlPlane.PointAt against the exact ray–plane intersection, and the wheel and the target step.</summary>
    private static int MathCheck()
    {
        var random = new Random(20261213);
        float Next(float a, float b) => a + (float)random.NextDouble() * (b - a);
        var worst = 0f;
        var wheelWorst = 0f;
        var failures = 0;
        for (var i = 0; i < 2000; i++)
        {
            var eye = new Vector3(Next(-50, 50), Next(-5, 30), Next(-50, 50));
            var at = eye + Vector3.Normalize(new Vector3(Next(-1, 1), Next(-0.9f, 0.6f), Next(-1, 1))) * Next(1.5f, 25f);
            var cam = Pinhole.Looking(eye, at, Next(400f, 1600f));
            var press = new Vector2(Next(-600, 600), Next(-350, 350));
            var pressRay = cam.Ray(press);
            var anchor = pressRay.Origin + pressRay.Dir * Next(0.5f, 20f);
            var plane = MakePlane(cam, anchor, press);
            for (var k = 0; k < 4; k++)
            {
                var notches = k == 0 ? 0f : Next(-3f, 3f);
                plane.Scroll(notches);
                var planePoint = anchor + cam.Forward * plane.DepthOffset;
                for (var j = 0; j < 5; j++)
                {
                    var screen = new Vector2(Next(-900, 900), Next(-500, 500));
                    var ray = cam.Ray(screen);
                    var exact = DragControlPlane.Intersect(ray.Origin, ray.Dir, planePoint, cam.Forward);
                    var error = Vector3.Distance(plane.PointAt(screen), exact) / MathF.Max(1f, Vector3.Distance(cam.Eye, exact));
                    if (k == 0) worst = MathF.Max(worst, error); else wheelWorst = MathF.Max(wheelWorst, error);
                }
            }
        }
        Console.WriteLine($"plane maths: 2000 cameras x 20 cursors: worst error {worst * 1000f:F4} mm per m from the camera, " +
                          $"after wheel steps {wheelWorst * 1000f:F4} mm/m");
        if (worst > 1e-3f || wheelWorst > 1e-3f) { failures++; Console.WriteLine("    FAIL plane maths beyond 1 mm per m"); }

        // The wheel: notches toward the camera shorten the depth by 8 % each, within its limits.
        {
            var cam = Pinhole.Looking(Vector3.Zero, new Vector3(0, 0, 10), 800f);
            var plane = MakePlane(cam, new Vector3(0, 0, 10), Vector2.Zero);
            plane.Scroll(1f);
            var ok1 = MathF.Abs(plane.DepthOffset - (-0.08f * 9f)) < 1e-4f; // depth from the ray origin (1 m out) is 9
            for (var i = 0; i < 200; i++) plane.Scroll(1f);
            var ok2 = MathF.Abs(9f + plane.DepthOffset - DragControlPlane.MinDepth) < 1e-4f;
            for (var i = 0; i < 400; i++) plane.Scroll(-1f);
            var ok3 = MathF.Abs(plane.DepthOffset - DragControlPlane.MaxExtraDepth) < 1e-4f;
            Console.WriteLine($"wheel: one notch {(ok1 ? "ok" : "WRONG")}, nearest limit {(ok2 ? "ok" : "WRONG")}, farthest limit {(ok3 ? "ok" : "WRONG")}");
            if (!(ok1 && ok2 && ok3)) failures++;
        }

        // The target step: speed cap, then the leash.
        {
            var held = Vector3.Zero;
            var t1 = DragControlTarget.Step(Vector3.Zero, new Vector3(10, 0, 0), held, 1f / 60f);
            var ok1 = MathF.Abs(t1.X - DragControlTarget.MaxTargetSpeed / 60f) < 1e-5f;
            var t2 = DragControlTarget.Step(new Vector3(2, 0, 0), new Vector3(3, 0, 0), held, 1f / 60f);
            var ok2 = MathF.Abs(t2.Length() - DragControlTarget.Leash) < 1e-5f;
            var t3 = DragControlTarget.Step(new Vector3(0.1f, 0, 0), new Vector3(0.11f, 0, 0), held, 1f / 60f);
            var ok3 = t3 == new Vector3(0.11f, 0, 0);
            Console.WriteLine($"target step: speed cap {(ok1 ? "ok" : "WRONG")}, leash {(ok2 ? "ok" : "WRONG")}, small move exact {(ok3 ? "ok" : "WRONG")}");
            if (!(ok1 && ok2 && ok3)) failures++;
        }
        return failures;
    }

    // ---- one recording ----

    private sealed class RunState
    {
        private readonly string wantedBone;
        private readonly bool noDrag;
        public readonly List<string> Failures = new();

        private bool pickedChecked, started, released;
        public int Picks, PickAgree, SurfaceChecks, SurfaceOk, CapsuleChecks;
        public float PickWorstSurface;
        public string Bone = "";
        private DragControlGrab? grab;
        private DragControlPlane? plane;
        private Pinhole cam;
        private Vector2 press;
        private float startTime;
        private Dictionary<string, float>? restLengths;
        private Dictionary<string, string>? simulatedParent;
        public float JointOpenHold, JointOpenAfter, TopSpeedHold, TopSpeedAfter, EndSpeed, JointOpenEnd;
        public string TopSpeedWhere = "";
        public float GapLift = float.NaN, GapSide = float.NaN, GapHold = float.NaN;
        public float HeldTravel, DesiredTravel;
        public bool NonFinite;
        private Vector3 caught;
        private int heldFrames;
        private bool wheelDone;

        public RunState(string bone, bool noDrag) { wantedBone = bone; this.noDrag = noDrag; }

        public void Fail(string text) => Failures.Add(text);

        public bool OnFrame(RagdollController controller, ReplaySkeleton? skeleton, float t)
        {
            var ctx = controller.ExtensionContext;
            var sim = ctx.Simulation;
            if (sim == null || !controller.PhysicsStarted) return true;

            // Non-finite bodies, any time.
            for (var i = 0; i < ctx.BoneCount; i++)
            {
                var h = ctx.GetBone(i).BodyHandle;
                if (!sim.Bodies.BodyExists(h)) continue;
                var b = sim.Bodies.GetBodyReference(h);
                if (!Finite(b.Pose.Position) || !Finite(b.Velocity.Linear)) NonFinite = true;
            }

            if (t < SettleSeconds) return true;
            var pickable = DragControlPicker.PickableBodies(ctx, sim);

            if (!pickedChecked)
            {
                pickedChecked = true;
                CheckPicks(controller, ctx, sim, pickable);
                MeasureJoints(skeleton, pickable, ctx, rest: true);
                startTime = t;
                if (!StartDrag(controller, ctx, sim, pickable)) return false;
                return true;
            }

            var s = t - startTime;
            var speed = DragControlGrab.TopSpeed(ctx, sim);
            var open = MeasureJoints(skeleton, pickable, ctx, rest: false);
            var holding = s <= LiftSeconds + SideSeconds + HoldSeconds;
            if (holding && speed > TopSpeedHold)
            {
                // Which body, and when (for reading a spike).
                var fastest = "";
                for (var i = 0; i < ctx.BoneCount; i++)
                {
                    var b = ctx.GetBone(i);
                    if (sim.Bodies.BodyExists(b.BodyHandle) && sim.Bodies.GetBodyReference(b.BodyHandle).Velocity.Linear.Length() >= speed - 1e-4f) { fastest = b.Name; break; }
                }
                TopSpeedWhere = $"{fastest} at {s:F2} s";
            }
            if (holding) { TopSpeedHold = MathF.Max(TopSpeedHold, speed); JointOpenHold = MathF.Max(JointOpenHold, open); }
            else { TopSpeedAfter = MathF.Max(TopSpeedAfter, speed); JointOpenAfter = MathF.Max(JointOpenAfter, open); EndSpeed = speed; JointOpenEnd = open; }

            if (grab != null && holding)
            {
                var screen = press + CursorPath(s);
                if (!wheelDone && s >= WheelAt) { plane!.Scroll(2f); wheelDone = true; }
                var desired = plane!.PointAt(screen);
                var heldPoint = grab.HeldPoint;
                grab.SetTarget(DragControlTarget.Step(grab.Target, desired, heldPoint, 1f / 60f));
                heldFrames++;
                var gap = Vector3.Distance(heldPoint, desired);
                if (s >= LiftSeconds && float.IsNaN(GapLift)) GapLift = gap;
                if (s >= LiftSeconds + SideSeconds && float.IsNaN(GapSide)) GapSide = gap;
                GapHold = gap;
                HeldTravel = Vector3.Distance(caught, heldPoint);
                DesiredTravel = Vector3.Distance(caught, desired);
            }
            else if (grab != null && !released)
            {
                released = true;
                grab.Release();
            }
            return true;
        }

        /// <summary>The cursor's offset from the press (px, y down): up, then right, then still.</summary>
        private static Vector2 CursorPath(float s)
        {
            static float Ease(float x) { x = Math.Clamp(x, 0f, 1f); return x * x * (3f - 2f * x); }
            var up = Ease(s / LiftSeconds) * LiftPixels;
            var side = Ease((s - LiftSeconds) / SideSeconds) * SidePixels;
            return new Vector2(side, -up);
        }

        private static Vector3 BodyCentre(BepuPhysics.Simulation sim, BepuPhysics.BodyHandle h) => sim.Bodies.GetBodyReference(h).Pose.Position;

        private static Vector3 RigCentre(RagdollExtensionContext ctx, BepuPhysics.Simulation sim)
        {
            var sum = Vector3.Zero;
            var n = 0;
            for (var i = 0; i < ctx.BoneCount; i++)
            {
                var h = ctx.GetBone(i).BodyHandle;
                if (!sim.Bodies.BodyExists(h)) continue;
                sum += BodyCentre(sim, h);
                n++;
            }
            return n > 0 ? sum / n : Vector3.Zero;
        }

        /// <summary>A camera 2.5 m off the point, on the side away from the rig's centre and above.</summary>
        private static Vector3 EyeFor(Vector3 point, Vector3 centre)
        {
            var away = point - centre;
            away.Y = 0f;
            away = away.LengthSquared() < 1e-4f ? Vector3.UnitX : Vector3.Normalize(away);
            return point + Vector3.Normalize(away + new Vector3(0f, 1.2f, 0f) + new Vector3(0.3f, 0f, 0.2f)) * 2.5f;
        }

        private void CheckPicks(RagdollController controller, RagdollExtensionContext ctx, BepuPhysics.Simulation sim, Dictionary<int, string> pickable)
        {
            var centre = RigCentre(ctx, sim);
            var list = new Ragdoll[] { controller };
            foreach (var (handle, name) in pickable)
            {
                var aim = BodyCentre(sim, new BepuPhysics.BodyHandle(handle));
                var eye = EyeFor(aim, centre);
                var dir = Vector3.Normalize(aim - eye);
                Picks++;
                if (!DragControlPicker.TryPick(list, eye, dir, 60f, out var hit))
                {
                    Fail($"pick at '{name}': nothing hit (the ray runs through that body's centre)");
                    continue;
                }
                // Brute force: every pickable body alone.
                var bestT = float.MaxValue;
                var bestHandle = -1;
                foreach (var other in pickable.Keys)
                    if (DragControlPicker.TryPickOne(controller, eye, dir, 60f, other, out var single) && single.Distance < bestT)
                    { bestT = single.Distance; bestHandle = other; }
                if (bestHandle == hit.Body.Value && MathF.Abs(bestT - hit.Distance) < 1e-4f) PickAgree++;
                else Fail($"pick at '{name}': took '{hit.Bone}' at {hit.Distance:F4} m, nearest alone is '{(bestHandle >= 0 ? pickable[bestHandle] : "none")}' at {bestT:F4} m");

                // The hit point is on that body's surface.
                SurfaceChecks++;
                var ok = DragControlPicker.TryPickOne(controller, hit.Point - dir * 0.01f, dir, 0.05f, hit.Body.Value, out var again) &&
                         MathF.Abs(again.Distance - 0.01f) < 1e-3f;
                // The capsule check only where the body's actual shape is a capsule (fitted hulls keep the capsule as
                // their nominal volume).
                var shape = sim.Bodies.GetBodyReference(hit.Body).Collidable.Shape;
                if (shape.Type == BepuPhysics.Collidables.Capsule.Id)
                {
                    var capsule = sim.Shapes.GetShape<BepuPhysics.Collidables.Capsule>(shape.Index);
                    var pose = sim.Bodies.GetBodyReference(hit.Body).Pose;
                    var axis = Vector3.Transform(Vector3.UnitY, pose.Orientation);
                    var along = Math.Clamp(Vector3.Dot(hit.Point - pose.Position, axis), -capsule.HalfLength, capsule.HalfLength);
                    var off = MathF.Abs(Vector3.Distance(hit.Point, pose.Position + axis * along) - capsule.Radius);
                    CapsuleChecks++;
                    PickWorstSurface = MathF.Max(PickWorstSurface, off);
                    ok &= off < 2e-3f;
                }
                if (ok) SurfaceOk++;
                else Fail($"pick at '{name}': the hit point on '{hit.Bone}' is not on its surface");
            }
        }

        private bool StartDrag(RagdollController controller, RagdollExtensionContext ctx, BepuPhysics.Simulation sim, Dictionary<int, string> pickable)
        {
            var handle = pickable.FirstOrDefault(p => p.Value == wantedBone).Key;
            if (!pickable.ContainsValue(wantedBone))
            {
                // A rig without that bone (a monster): the body farthest from the centre.
                var c = RigCentre(ctx, sim);
                handle = pickable.Keys.OrderByDescending(h => Vector3.DistanceSquared(BodyCentre(sim, new BepuPhysics.BodyHandle(h)), c)).First();
            }
            var aim = BodyCentre(sim, new BepuPhysics.BodyHandle(handle));
            var eye = EyeFor(aim, RigCentre(ctx, sim));
            // The camera looks a little past the point, so the press is off the screen's centre (the general case).
            cam = Pinhole.Looking(eye, aim + new Vector3(0.15f, -0.1f, 0.05f), Focal);
            press = cam.Project(aim);
            var ray = cam.Ray(press);
            if (!DragControlPicker.TryPick(new Ragdoll[] { controller }, ray.Origin, ray.Dir, 60f, out var hit))
            {
                Fail("drag: the press ray hit nothing");
                return false;
            }
            Bone = hit.Bone;
            caught = hit.Point;
            plane = MakePlane(cam, hit.Point, press);
            if (noDrag) return true;
            grab = DragControlGrab.TryStart(hit);
            if (grab == null) { Fail($"drag: no hold on '{hit.Bone}'"); return false; }
            return true;
        }

        /// <summary>The widest any joint is open now against the press (m): each simulated bone's distance to its
        /// nearest simulated ancestor in the pose the controller wrote.</summary>
        private float MeasureJoints(ReplaySkeleton? skeleton, Dictionary<int, string> pickable, RagdollExtensionContext ctx, bool rest)
        {
            if (skeleton == null) return 0f;
            var part = skeleton.At(0);
            if (part.Pose == null) return 0f;
            var names = part.Names;
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < names.Length; i++) if (names[i] is { } n) index.TryAdd(n, i);
            var simulated = new HashSet<string>(pickable.Values, StringComparer.Ordinal);

            if (simulatedParent == null)
            {
                simulatedParent = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var name in simulated)
                {
                    if (!index.TryGetValue(name, out var i)) continue;
                    var p = i < part.Parents.Length ? part.Parents[i] : (short)-1;
                    for (var guard = 0; p >= 0 && guard < 256; guard++)
                    {
                        if (names[p] is { } pn && simulated.Contains(pn)) { simulatedParent[name] = pn; break; }
                        p = p < part.Parents.Length ? part.Parents[p] : (short)-1;
                    }
                }
            }

            Vector3 Pos(string n) { var q = part.Pose![index[n]].Translation; return new Vector3(q.X, q.Y, q.Z); }
            var worst = 0f;
            if (rest) restLengths = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var (child, parent) in simulatedParent)
            {
                var d = Vector3.Distance(Pos(child), Pos(parent));
                if (!float.IsFinite(d)) { NonFinite = true; continue; }
                if (rest) restLengths![child] = d;
                else if (restLengths != null && restLengths.TryGetValue(child, out var d0)) worst = MathF.Max(worst, MathF.Abs(d - d0));
            }
            return worst;
        }

        public void Finish()
        {
            if (!pickedChecked) { Fail("never reached the drag (physics too short?)"); return; }
            if (NonFinite) Fail("a body pose or speed became non-finite");
            if (noDrag) return;
            // The ceiling is the library's own body speed limit (12 m/s, ClassConstants.MaxLinearVelocity), with 5 % for
            // what reads over it at the end of a frame (one finger read 12.36 m/s); the servo approaches at 4 m/s, and
            // fingers and feet whip faster.
            if (TopSpeedHold > 12.6f) Fail($"a body moved at {TopSpeedHold:F1} m/s while held");
            if (TopSpeedAfter > 12.6f) Fail($"a body moved at {TopSpeedAfter:F1} m/s after the release");
            if (JointOpenHold > 0.10f) Fail($"a joint opened {JointOpenHold * 100f:F1} cm while held");
            if (JointOpenAfter > 0.05f) Fail($"a joint stayed open {JointOpenAfter * 100f:F1} cm after the release");
            if (!(HeldTravel > 0.25f)) Fail($"the held point moved only {HeldTravel:F2} m (the cursor's point {DesiredTravel:F2} m)");
        }

        public string Summary()
        {
            var picks = $"picks {PickAgree}/{Picks} nearest, {SurfaceOk}/{SurfaceChecks} on the surface ({CapsuleChecks} on capsules, within {PickWorstSurface * 1000f:F2} mm of the radius)";
            if (noDrag)
                return $"{picks}; no hold ('{Bone}'): top speed {TopSpeedHold:F2} / after {TopSpeedAfter:F2} m/s, joints {JointOpenHold * 100f:F2} / {JointOpenAfter * 100f:F2} cm, end speed {EndSpeed:F2} m/s";
            return $"{picks}; held '{Bone}' {heldFrames} frames: gap to the cursor's point after lift {GapLift:F2} m, after side {GapSide:F2} m, " +
                   $"end {GapHold:F2} m (held point moved {HeldTravel:F2} m of {DesiredTravel:F2} m); top speed held {TopSpeedHold:F2} ({TopSpeedWhere}) / after {TopSpeedAfter:F2} m/s; " +
                   $"joints open held {JointOpenHold * 100f:F2} / after {JointOpenAfter * 100f:F2} / end {JointOpenEnd * 100f:F2} cm; end speed {EndSpeed:F2} m/s";
        }
    }

    private sealed class Totals
    {
        private readonly List<RunState> runs = new();
        public void Add(RunState s) => runs.Add(s);

        public string Summary(bool noDrag)
        {
            if (runs.Count == 0) return "== no runs";
            static float Median(IEnumerable<float> v) { var a = v.Where(float.IsFinite).OrderBy(x => x).ToArray(); return a.Length == 0 ? float.NaN : a[a.Length / 2]; }
            var picks = runs.Sum(r => r.Picks);
            var agree = runs.Sum(r => r.PickAgree);
            var surface = runs.Sum(r => r.SurfaceOk);
            var text = $"== {runs.Count} run(s): picks {agree}/{picks} nearest, {surface}/{runs.Sum(r => r.SurfaceChecks)} on the surface; " +
                       $"top speed held max {runs.Max(r => r.TopSpeedHold):F2} m/s, after max {runs.Max(r => r.TopSpeedAfter):F2} m/s; " +
                       $"joints open held max {runs.Max(r => r.JointOpenHold) * 100f:F2} cm (median {Median(runs.Select(r => r.JointOpenHold)) * 100f:F2}), " +
                       $"after max {runs.Max(r => r.JointOpenAfter) * 100f:F2} cm, at the end max {runs.Max(r => r.JointOpenEnd) * 100f:F2} cm (median {Median(runs.Select(r => r.JointOpenEnd)) * 100f:F2}); end speed median {Median(runs.Select(r => r.EndSpeed)):F2} m/s";
            if (!noDrag)
                text += $"; gap at end median {Median(runs.Select(r => r.GapHold)):F2} m, max {runs.Max(r => r.GapHold):F2} m";
            return text;
        }
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
