# Ragdoll joint model: frames and range of motion

How the ragdoll decides where a joint's limits sit, and what is still open.

The code is in the [AdvancedRagdoll](https://github.com/zysilm/AdvancedRagdoll) library
(`src/AdvancedRagdoll/Ragdoll/Ragdoll.Joints.cs` and `Ragdoll.RigBuild.cs`); the numbers are in this repository, in
`CombatSimulator/GameData/FfxivHumanoidProfile.cs` (`BoneDefinitions`, `RangeOfMotion`, `HingeFrameTargets`). Tests
named `tests/...` are the library's, `Tests/...` the plugin's. Of the commits the measurements name, `0e2340a` (elbows
given hinge frames from the reference pose, and a heavier clavicle) and `88a937c` are the plugin's, `138cde8` and
`d370736` the library's.

## 1. The problem this solves

A ragdoll takes over a body in whatever pose the death animation left it: standing, mid-fall, or already lying.
Two things used to be built from that moment's pose or from the world:

- With the anatomical range of motion **off** (the default), every ball joint's cone and twist range is centred
  on the hand-off pose. A shoulder handed over raised 100 degrees may then swing a further 77 degrees (its
  cone) in any direction, including straight through its real limit.
- With it **on**, the limits were anatomical, but their directions came from the character's facing yaw and from
  world up: "forward" was the flattened facing direction, "down" was world down. That is only the body's own
  forward and down while the body is upright. For a body handed over lying down, the caps pointed the wrong way
  and the solver had to tear the pose apart on the first step. Measured on 9 player recordings started lying:
  peak energy 1800 (median) against 20 with the option off, 61 energy spikes against 6, torso 78 degrees away
  from the hand-off pose, clavicle twisted 98 degrees.

## 2. Joint frames

Every joint has a frame carried by its **parent bone**, built from the skeleton's reference pose:

```
carry       = parentLive * inverse(parentReference)      // how the parent bone has turned since the reference pose
Forward/Up/Lateral = carry applied to the skeleton's forward / up / lateral axes
restChild   = carry * childReference                     // where the child sits when the joint is at rest
RestToLive  = childLive * inverse(restChild)             // how far the joint is from rest right now
RestSegment = the child's segment direction, turned back by RestToLive
Side        = which side of the midline the joint is on in the reference pose
```

`JointModel.ResolveJointFrame` builds it once per joint at activation. Nothing in it reads the facing yaw or the
world axes, so a limit means the same thing standing, falling, lying, or upside down. A bone with no reference
pose (a generic skeleton) falls back to the skeleton root's axes, with rest = the hand-off pose.

Limits built from the frame, when the option is on:

| Joint | Swing | Twist |
|---|---|---|
| Hip, shoulder (entries in `RangeOfMotion`) | per-direction caps (flexion / extension / abduction / adduction, plus four diagonals) along the frame's forward and lateral-out axes; a bounding cone around the frame's "down" | table range, zero at the reference pose |
| Hip only | kneecap-facing caps (internal / external rotation that survive any flexion) | |
| Clavicle, spine, neck, head (no entry) | the bone's own cone from `BoneDefinitions`, centred on `RestSegment` instead of the hand-off pose | the bone's own range, zero at the reference pose |
| Knee | fold cap from the table; the signed hinge limit (always on) owns the hyperextension stop | |
| Elbow | hinge axis from the hand-off bend plane (below); its own always-on walls (flexion, hyperextension, pronation). The hyperextension wall is fixed on the upper arm: its fold direction is `Cross(hinge axis, upper-arm segment)`, and it opens to hold the hand-off pose (`ContainStart`). No rest servo: inside the walls the angle is decided by gravity, contact and joint friction alone | |
| Ankle | its own cone around the **hand-off** pose | table range around the hand-off pose |
| Cloth, soft tissue, weapons | unchanged: centred on the hand-off pose | |

**The start pose is always inside.** Death animations do leave joints outside a textbook range. Each limit is
measured against the hand-off pose when it is built, and a limit the pose is already past is opened on that side
only, by the overshoot plus 0.05 rad (`ContainStart`, `ContainStartTwist`). So turning the option on never
produces a first-step correction. The twist measured for this (`MeasureTwist`) is the same measurement BEPU's
`TwistLimit` makes; `tests/JointFrames` checks that against the solver, sign included.

One line per activation reports it:
`[Ragdoll Init] Joint frames: N from the reference pose, M from the skeleton root; anatomical range of motion on/off; K limit(s) opened to hold the start pose, most X deg (<limit>)`.

Hinge axes are not part of this: knees take theirs from the reference pose through
`HingeFrameTargets` (always on); elbows take theirs from the hand-off bend plane (below), with the reference pose as the
straight-arm fallback. A hinge without such an entry falls back to the joint frame's forward axis,
where it used to read the facing yaw.

**A direction a limit is measured against must ride the parent.** The reference-pose hinge frame is stored in the
hinge bone's own (child) frame. That is right for the axis, which a rotation about itself does not move, and it is
wrong for the fold direction: carried by the forearm, it turns with the elbow's own flexion. The elbow's
hyperextension wall is the one limit that reads the fold direction, and with 0e2340a (elbows added to
`HingeFrameTargets`) that wall started 75.5–77.5 degrees from the forearm in every activation, whatever the real
bend (all 582 elbows of 97 recordings x 3 start points), 17.5–19.5 degrees inside its 95-degree limit. An elbow
handed over bent could fold further but could not open more than that: it "froze at one angle", most visibly on
a body hanging from a grab. The library (0.1.0-beta.8) now takes the elbow's fold direction from the hinge axis and
the upper arm's live segment, `Cross(axis, parent segment)`: the same direction in the reference pose, unmoved by
flexion. The wall is then anatomical, and a hand-off pose can be past it (12 of 194 elbows in standing starts, all
left arms of a combat stance, by 3–60 degrees), so it opens to hold the start pose like the other limits. Only
elbows with a `HingeFrameTargets` entry take this path; a rig without one is unchanged (library golden tests byte
for byte). `tests/ElbowHinge` in the library checks it on the real rig build: an elbow handed over at 90 degrees,
body hanging from a grab on the chest, straightens to under 10 degrees (it stops at 70 without the change).

**The elbow's hinge axis is the plane the arm is bent in at hand-off.** The axis is
`Cross(upper-arm segment, forearm segment)` of the pose the body is handed over in
(`ResolveElbowHingeAxis`, `Ragdoll.Joints.cs`). The hand-off bend is then plain flexion about the axis, whatever
the bones' own rotations are, and the forearm can swing all the way to straight. The reference-pose hinge frame
(or the profile axis, for a rig without one) is only the fallback for a nearly straight arm, whose bend has no
plane: under 6 degrees of bend the reference axis is used as is, from 15 degrees the bend-plane axis, and in
between the axis turns from one to the other about the forearm (smoothstep). Both ends are perpendicular to the
forearm, so the swivel hinge starts satisfied and the first step moves nothing.

Neither bone's own frame can say where the axis is. The reference frame is stored in the forearm bone's frame, and
an animation turns that bone about more than the hinge (pronation, or a roll that belongs to the shoulder). The
axis then stays perpendicular to the forearm but not to the upper arm, and the smallest bend the hinge allows is
`|90 - angle(axis, upper arm)|`. In the recording 20261206-105501-001 the right elbow's axis was 42.5 degrees from
the upper arm: the forearm could only circle the upper arm and never came closer than 47.5 degrees, with no limit
at its bound and no servo. Carrying the same axis on the upper arm instead leaves that forearm 45 degrees out of
the hinge plane; the first step throws it in (bend 49.9 to 26.2 in one frame).

The fold direction is `Cross(axis, upper-arm segment)` for every elbow, so the hyperextension wall (95 degrees
from it) is consistent with the axis: a bent elbow starts `90 - bend` degrees from the fold direction, inside the
wall by construction. `ContainStart` stays on that wall for one case only: a nearly straight elbow keeps the
reference axis, and an animation may hand it over a few degrees past straight by that axis (8 degrees the wrong
way moved 4.8 degrees on the first frame without it, 0.0 with it).

Blend range, from 970 hand-off elbows (97 recordings, starts 0/25/50/75/100), angle between the reference axis
and the bend-plane axis on plain flexions:

| Hand-off bend | elbows | mean | max | opposite sign |
|---|---|---|---|---|
| 0-3 | 4 | 10.5 | 14 | 2 |
| 3-6 | 7 | 4.7 | 10 | 1 |
| 6-10 | 7 | 2.0 | 4 | 2 |
| 10-15 | 7 | 0.7 | 1 | 0 |
| 15-20 | 11 | 0.5 | 2 | 0 |
| 20+ | 934 | 0.0 | 1 | 10 (twisted forearms) |

Under 6 degrees the bend plane is noise; from 10 degrees the two axes agree within 2 degrees wherever the forearm
is not twisted, so turning between 6 and 15 degrees changes nothing for those and frees the twisted ones.

**The elbow has no passive rest.** Knees and elbows both used to carry a servo about the hinge axis that pulls
the joint straight (`AddAnatomicalHingeRestBias`: target 0, 10 Hz, torque budget 200; always on
since its option was removed in 88a937c). On a knee that is wanted and stays. On an elbow the budget is
far above the forearm's own weight, so the arm was one rod: an elbow handed over bent was straight a third of a
second after physics started and stayed straight while the body was carried or swung. While the hyperextension
wall was misplaced (0e2340a) the wall hid the servo and the elbow sat at the hand-off bend minus 18 degrees; with
the wall fixed the servo was free and held the elbow at 0 to 8 degrees, which read as "still stiff, at a smaller
angle". The library (0.1.0-beta.8) now gives the servo to knees only (`HasPassiveHingeRest`); a dead elbow has no
torque of its own. `tests/ElbowHinge` checks it: a body held at the chest and swung half a metre forward and back
must flex each elbow past 20 degrees (29.8 now; 9.8 with the servo). All 34 humanoid golden files of the library
changed with it (every scenario has two elbows; the weapon-drop goldens, which have no elbow, are byte for byte).

## 3. What was measured

Offline, `Tests/RagdollReplay --what-if limp`, 8 s, 9 player recordings,
started at 100 % of the death animation (lying), 50 % (falling) and 0 % (standing). "Today" is the option off on
the arm fixes of 0e2340a (elbow hinge frames, clavicle mass) with library 0.1.0-beta.7; "old" is the same build
with the option on; "new" is this change (library 0.1.0-beta.8) with the option on. Median / maximum over the
9 runs.

| | Lying: today | old option on | new option on | Falling: today | old | new | Standing: today | old | new |
|---|---|---|---|---|---|---|---|---|---|
| Peak energy | 19.9 / 678 | 1800 / 2234 | 19.9 / 678 | 62 / 676 | 198 / 623 | 64 / 676 | 142 / 726 | 170 / 737 | 168 / 726 |
| Energy spikes (late) | 6 (0) | 61 (17) | 4 (0) | 6 (0) | 7 (6) | 6 (0) | 14 (0) | 16 (7) | 7 (4) |
| Arm kick, first 3 ticks, rad/s | 9.3 / 27.3 | 26.2 / 26.7 | 9.3 / 25.3 | 7.5 / 16.5 | 21.0 / 21.9 | 7.5 / 15.8 | 6.4 / 8.3 | 22.7 / 23.7 | 6.4 / 8.3 |
| Runs hitting the arm speed cap | 3/9 | 9/9 | 3/9 | 8/9 | 9/9 | 8/9 | 8/9 | 9/9 | 8/9 |
| Arms off the hand-off pose at the end, deg | 56.1 / 85.1 | 135.2 / 149.1 | 55.2 / 156.8 | 67.2 / 84.6 | 103.2 / 157.8 | 89.6 / 167.3 | 82.6 / 85.0 | 139.0 / 179.1 | 78.7 / 131.2 |
| Torso off the hand-off pose, deg | 14.2 / 14.4 | 77.7 / 80.7 | 14.3 / 15.4 | 14.1 / 14.7 | 18.1 / 45.0 | 14.1 / 16.3 | 14.3 / 14.4 | 43.5 / 63.5 | 22.8 / 31.7 |
| Knees off the hand-off pose, deg | 27.1 / 53.0 | 23.4 / 86.5 | 33.9 / 53.7 | 31.1 / 70.4 | 34.2 / 81.1 | 27.9 / 58.2 | 35.3 / 43.0 | 14.8 / 88.9 | 69.1 / 85.6 |
| Head and neck off the hand-off pose, deg | 29.8 / 34.7 | 88.5 / 109.2 | 24.1 / 47.1 | 33.5 / 34.1 | 110.8 / 139.6 | 28.4 / 68.7 | 30.5 / 33.4 | 55.1 / 80.5 | 60.7 / 100.9 |
| Clavicle off its rest on the chest, run max, deg | 52.2 / 53.3 | 61.9 / 67.8 | 41.2 / 46.6 | 30.7 / 34.9 | 30.4 / 39.0 | 22.8 / 29.5 | 33.4 / 43.3 | 31.3 / 43.6 | 28.9 / 34.8 |
| Clavicle twist, run max, deg | 10.4 / 13.9 | 97.6 / 137.2 | 8.7 / 11.0 | 11.8 / 19.5 | 89.3 / 90.7 | 8.8 / 24.6 | 18.5 / 46.2 | 91.7 / 94.1 | 19.1 / 47.4 |
| Clavicle limit stress (angle / limit) | 1.00 / 1.08 | 1.18 / 1.42 | 1.03 / 1.06 | 1.03 / 1.11 | 1.04 / 1.13 | 1.02 / 1.11 | 1.07 / 1.15 | 1.07 / 1.10 | 1.08 / 1.12 |
| Upper arm past its anatomical range, run max, deg | 0.0 / 0.0 | 0.0 / 37.9 | 0.0 / 2.8 | 0.0 / 0.0 | 0.0 / 26.7 | 0.0 / 33.5 | 35.0 / 44.7 | 0.7 / 22.3 | 23.1 / 40.8 |
| Upper arm twist, run max, deg | 70.5 / 80.5 | 128.8 / 179.1 | 71.4 / 91.6 | 55.3 / 67.0 | 82.8 / 178.3 | 61.0 / 93.1 | 96.1 / 112.4 | 141.9 / 165.1 | 90.9 / 97.5 |
| Hip past its anatomical range, run max, deg | 1.2 / 33.0 | 17.0 / 18.7 | 0.0 / 2.1 | 13.0 / 36.6 | 26.3 / 43.4 | 0.0 / 3.0 | 55.7 / 64.2 | 17.6 / 20.2 | 1.5 / 4.0 |
| Knee bent the wrong way, run max, deg | 0.0 / 14.7 | 88.8 / 90.8 | 0.0 / 15.9 | 0.0 / 0.0 | 0.0 / 154.9 | 0.0 / 0.0 | 30.4 / 38.0 | 68.6 / 156.9 | 0.4 / 118.6 |
| Neck off its rest, run max, deg | 22.5 / 42.9 | 109.7 / 127.7 | 27.4 / 33.3 | 58.5 / 60.1 | 103.9 / 105.0 | 35.2 / 39.4 | 46.2 / 60.7 | 51.6 / 86.4 | 30.8 / 48.0 |
| Runs at rest within 8 s | 4/9 | 2/9 | 6/9 | 3/9 | 0/9 | 1/9 | 1/9 | 2/9 | 1/9 |

**The "today" and "new" columns above were measured with the elbows locked** (the fold-direction fault of §2, fixed
afterwards in the same library version). The arm numbers in them (arms off the hand-off pose, upper arm twist) are
lower than a free elbow gives; the table has not been re-measured. What the elbow change itself does, option off,
97 recordings (all of them, NPCs included), median / maximum, lying / falling / standing starts:

| | Before 0e2340a | 0e2340a (elbow locked) | Elbow fixed |
|---|---|---|---|
| Arm body against its parent, first 3 ticks, rad/s | 23.3 / 27.7, 19.3 / 27.9, 17.0 / 27.9 | 10.0 / 27.3, 8.3 / 27.7, 7.4 / 11.4 | 10.0 / 27.3, 8.3 / 28.0, 7.4 / 11.4 |
| Runs with an arm body at the 14 rad/s cap | 97, 95, 97 | 73, 90, 95 | 79, 90, 96 |
| Runs at rest within 8 s | 34, 41, 48 | 31, 44, 47 | 53, 49, 47 |
| Energy spikes (after 4 s) | 40 (15), 55 (3), 58 (0) | 36 (0), 56 (3), 49 (4) | 66 (8), 56 (16), 27 (1) |
| Elbows handed over bent 30 degrees or more that never opened 20 degrees | 22/189, 4/186, 6/117 | 188/189, 186/186, 110/117 | 0/189, 0/186, 1/117 |
| The same elbows, bend at the end, median (start 54 / 39 / 58) | 10.0, 6.7, 5.3 | 41.3, 28.1, 42.1 | 5.0, 5.0, 5.0 |
| Arms off the hand-off pose at the end, deg | 97.4 / 137.8, 80.6 / 137.8, 82.6 / 143.3 | 63.4 / 87.5, 74.2 / 90.7, 74.1 / 96.8 | 100.9 / 139.1, 83.0 / 139.1, 84.4 / 139.7 |
| Legs, hips, knees, torso, head and neck off the hand-off pose | | | within 1.5 degrees (median) of 0e2340a at every start |

The first-tick kick, which was the flinging, keeps the whole gain of 0e2340a. The drop of "arms off the hand-off
pose" from 97 to 63 degrees that 0e2340a reported was the locked elbow, not a calmer arm: a free arm lying on the
ground ends about as far from its hand-off pose as before. The late energy spikes of the fixed build are mostly one
recording (7 of 8 lying, 11 of 16 falling; the same recording had 9 before 0e2340a): feet in the lying start, one
hand at the wrist in the falling start.

**Without the elbow's rest servo.** The same 97 recordings, option off, lying / falling / standing starts;
"servo" is the "Elbow fixed" column above (library 138cde8), "no servo" the same plugin build with the elbows'
servo removed:

| | Servo | No servo |
|---|---|---|
| Arm body against its parent, first 3 ticks, rad/s, median / max | 10.0 / 27.3, 8.3 / 28.0, 7.4 / 11.4 | 7.6 / 27.4, 3.5 / 27.7, 0.1 / 5.2 |
| Runs with an arm body at the 14 rad/s cap | 79, 90, 96 | 64, 92, 94 |
| Runs at rest within 8 s (median rest tick) | 53 (241), 49 (275), 47 (302) | 38 (285), 37 (284), 41 (288) |
| Energy spikes (after 4 s) | 66 (8), 56 (16), 27 (1) | 55 (12), 51 (3), 43 (4) |
| Runs with an angular speed above 3 rad/s after 4 s | 2, 9, 10 | 4, 11, 2 |
| Elbows handed over bent 30 degrees or more: bend at the end, median (start 54 / 39 / 58) | 5.0, 5.0, 5.0 | 51.6, 31.5, 30.5 |
| The same elbows that never opened 20 degrees | 0/189, 0/186, 1/117 | 121/189, 73/186, 20/117 |
| Arms off the hand-off pose at the end, deg, median / max | 100.9 / 139.1, 83.0 / 139.1, 84.4 / 139.7 | 81.7 / 133.5, 77.6 / 133.5, 80.0 / 150.2 |
| Knee bend at the end, change per knee (paired), median / mean, deg | | -0.3 / 0.0, -0.1 / -3.7, +0.5 / +1.8 |
| Legs, torso off the hand-off pose, change per run (paired), median, deg | | 0.0, -0.1, 0.0 (legs); 0.0, 0.0, 0.0 (torso) |

The servo was also most of what was left of the first-tick arm kick: snapping a bent elbow straight is a kick.
The price is rest: fewer runs come to rest within 8 s. An elbow that lies on the ground now keeps the bend it
fell with (lying start: 121 of 189 never open 20 degrees). That is a supported arm, not a locked joint: the same
elbows move as soon as the body is lifted. The knee servo is untouched; the knee and leg differences are the
run-to-run spread of a changed fall (the paired medians are within 0.5 degrees, as they were between 0e2340a and
the elbow fix, where no leg joint changed either); the falling start's mean of -3.7 degrees is a tail of runs that
land differently.

Held body (a grab on the head, 20 physics frames after the start, lifted 0.9 m; 97 recordings, 194 elbows;
lying / standing starts):

| | Servo | No servo |
|---|---|---|
| Elbow bend when the grab starts (0.33 s after the hand-off), median | 5, 1 | 55, 36 |
| Elbows at 8 degrees or less at that moment | 122, 171 | 5, 50 |
| Elbows at 8 degrees or less 4 s into the lift | 190, 190 | 146, 153 |
| Upper arm 25 degrees or more off vertical 4 s into the lift: elbows still at 8 degrees or less | 50/54, 40/44 | 22/35, 19/46 |
| Held point swung 0.5 m to each side, once every 2 s: largest elbow bend during the swing, median | 8, 6 | 34, 22 |
| Elbows that stayed at 8 degrees or less through the swing | 103, 128 | 13, 23 |

A body hanging from its head has its arms hanging straight either way (146 to 153 of 194 elbows within 8 degrees
without the servo): "straight" is the correct picture of a held arm at rest. The difference is in motion, and where
the upper arm is not vertical: without the servo the forearm hangs and swings on its own.

With the option off, this change on library 0.1.0-beta.8 gives the same what-if result files as 0e2340a on
0.1.0-beta.7 in all 27 runs, byte for byte (apart from the line that holds the run's label). Without the elbow
hinge frames of 0e2340a it would not: an elbow without a reference-pose frame now takes its fallback axis from
the joint frame instead of the facing yaw.

Reading it:

- The frames fix what they were meant to fix. The lying-start blow-up is gone (energy, spikes, first-tick kick,
  torso and clavicle all back at the option-off level), and the option now does what it claims: hips stay inside
  their range instead of running up to 56 degrees (median, standing starts) past it, the neck no longer folds 58
  degrees off its rest, the clavicle stays nearer its rest and does not twist.
- It is not a clean win over option off. A few single runs end far from the hand-off pose (one arm at 157–167
  degrees against 85; one knee transiently 119 degrees the wrong way in a standing start; four late energy spikes
  in standing starts against none). Arms end further from the hand-off pose in falling starts (90 against 67
  degrees median), and head and neck in standing starts (61 against 31): a joint no longer has a cone around the
  pose it died in to hold it there. Knees fold deeper in standing starts (69 against 35 degrees off the hand-off
  pose), because the hips no longer absorb the collapse by leaving their range.
- "Knee bent the wrong way" is a sideways buckle, not a reversed limit: in a standing start the leg is handed over
  straight, the knee hinge sits at dead centre under the body's weight, and the two knee hinges are driven up to
  50 degrees out of their plane for about 0.3 s before the leg folds properly. It happens today as well (30
  degrees median). Fixing the ankle on the shin's reference pose made it much worse (79 degrees median in an
  earlier build of this change), which is why the ankle keeps its hand-off range (§2).

**Elbow axis from the bend plane.** Recording 20261206-105501-001 (player, two grabs), right / left elbow bend in
degrees, d370736 against the new axis (the new run diverges from the recording, as expected):

| Phase (frames) | Right, d370736 mean / min / max | Right, new | Left, d370736 | Left, new |
|---|---|---|---|---|
| before the grab (248-439) | 50.3 / 41.4 / 59.7 | 57.6 / 43.8 / 65.5 | 40.6 / 28.8 / 46.5 | 39.4 / 31.8 / 44.2 |
| grab 1 (440-751) | 49.7 / 37.0 / 65.0 | 8.3 / 0.0 / 67.3 | 7.1 / 3.9 / 48.0 | 9.0 / 0.4 / 48.7 |
| grab 2 (769-1042) | 48.5 / 34.5 / 67.9 | 8.7 / 0.4 / 69.7 | 8.5 / 3.6 / 48.0 | 12.3 / 0.1 / 51.5 |

Right elbow axis against the upper arm: 42.5 degrees before, 89.8 now; first frame 50.2 to 50.7 degrees.

97 recordings, lying / falling / standing starts, d370736 against the new axis:

| | d370736 | new axis |
|---|---|---|
| Arm against parent, ticks 1-3, rad/s, median | 7.6, 3.5, 0.1 | 7.6, 3.5, 0.0 |
| Runs hitting the 14 rad/s cap | 64, 92, 94 | 63, 92, 95 |
| Rested within 8 s | 38, 37, 41 | 40, 35, 38 |
| Energy spikes (late) | 55 (12), 51 (3), 43 (4) | 51 (14), 47 (7), 32 (0) |
| Runs with late angular speed over 3 rad/s | 4, 11, 2 | 3, 10, 3 |
| Bent elbows (30+): never opened 20 degrees | 121/189, 73/186, 20/117 | 121/189, 74/186, 18/117 |
| Knee bend at the end, paired difference, median | | 0.0, 0.0, 0.0 |

Grab proxy (lift by the head, 194 elbows): elbows at 8 degrees or less 4 s into the lift 146 / 153 before and
after; swung, elbows that stayed at 8 degrees or less 13 / 23 before, 13 / 34 after.

## 4. Status and what is open

- **The option stays off by default.** The numbers above are mixed, and in the game an earlier version of
  this option looked wrong (knees folding forward, bending too far). These metrics have not predicted looks well
  before, so it needs an in-game look first. Players reach it by choosing "Biomechanics" under
  Ragdoll tab > Ragdoll Trigger > "Death guidance", which turns it on for humanoid bodies;
  `RagdollAnatomicalRom` in the plugin configuration turns it on under every other choice.
- The elbow's passive rest servo is gone and its axis comes from the hand-off bend plane (both since library
  0.1.0-beta.8); the knee's servo stays. What to look for in the game: a carried body's forearms swing and straighten,
  also when the forearm is pronated; a lying body's elbows keep the bend they fell with.
- The late-spike counts move by a few runs in either direction between builds. The runs involved are ones that
  are already thrashing at the 14 rad/s cap in both builds; this is an open stability item of its own, not an
  elbow item.
- Open, in order of how much they matter:
  1. The straight-leg knee buckle in standing starts (above). It is a property of the knee hinge under load, with
     or without this option.
  2. The single-run outliers with the option on (one arm, one hip twist) have not been traced.
  3. Shoulder twist is one range for every arm position. A real shoulder's axial range depends on elevation.
  4. The shoulder's bounding cone is centred on the frame's "down", which follows the chest, not the clavicle.
     The per-direction caps do the real work; the cone is only a backstop.

## 5. What became of the earlier approaches

| Approach | What it was | Now |
|---|---|---|
| Data | per-joint anatomical ranges in the profile | Kept, trimmed. The clavicle entry was a copy of the shoulder's ranges (±90 degrees of twist for a clavicle) and is gone; the spine and neck entries were direction-less cones wider than the bones' own cones and are gone; the two knee hinges' fold caps summed to 160 degrees against the table's own stated 135–145 and are now 50 + 85. |
| Hinge axes | knee axis from the pose, not from a guess | Superseded: knee axes come from the reference pose (`HingeFrameTargets`), always on. The pose-derived fallback remains for hinges without an entry and now reads the joint frame. |
| Range of motion | directional caps, kneecap caps, axial ranges, a signed hinge flexion limit | Directional and kneecap caps and axial ranges are kept, on the joint frames of §2 instead of facing yaw and world up. The signed hinge flexion limit is deleted: it duplicated the knee's always-on signed limit with the opposite sign convention. |
| Articulation | replace the maximal-coordinate rig with an articulated one | Never started and not planned. Nothing measured here points at the solver formulation. |
