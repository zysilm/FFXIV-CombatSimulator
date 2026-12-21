// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using AdvancedRagdoll.Recording;
using AdvancedRagdoll.Hosting;

namespace RagdollReplay;

/// <summary>
/// Numbers of one what-if run read from the pose the controller wrote every frame (PoseOut records): which way the
/// knees bend and how the arms fly. The knee is measured against the thigh bone itself: the reference pose (facing +Z)
/// says where the thigh's front is, the thigh's live rotation carries it, and the shin (lower knee to ankle) leaning to
/// that front is a knee bent the wrong way, by that angle. The angle is followed from frame to frame, so a knee folded
/// backward past the thigh (over 180 degrees) reads as a deep fold and not as a reversed one; a lean to the thigh's side
/// is reported apart from it. The upper arm is measured on the chest: how far it is raised from hanging, and how far
/// past the shoulder's range (170 forward and outward, 50 backward, 40 inward, an ellipse between them; the angle on the
/// sphere to the nearest allowed direction). Every frame also goes to the joint range check (JointRanges.cs).
/// </summary>
internal static class LimbNumbers
{
    /// <summary>A knee counts as bent the wrong way beyond this many degrees.</summary>
    private const float Reversed = 10f;
    private const int Thigh = 0, UpperKnee = 1, LowerKnee = 2, Ankle = 3, Pelvis = 8, Chest = 9, UpperArm = 10, Hand = 12, Forearm = 14;

    private static readonly string[] Names =
    {
        "j_asi_a_l", "j_asi_b_l", "j_asi_c_l", "j_asi_d_l", "j_asi_a_r", "j_asi_b_r", "j_asi_c_r", "j_asi_d_r",
        "j_kosi", "j_sebo_c", "j_ude_a_l", "j_ude_a_r", "j_te_l", "j_te_r", "j_ude_b_l", "j_ude_b_r",
    };

    private sealed class Knee
    {
        public float Worst, Side, Seconds, Longest, Run, End, Start = float.NaN, Bend, EndSeconds, Deepest, Angle, SideNow;
    }

    private sealed class Arm
    {
        public float Raised, Past, PastWorst, PeakSpeed, PeakAt, LastMove, StartRaised = float.NaN;
        public Vector3 Upper, Lower;
    }

    // The pose bones whose motion is "the body moves" (frames in which the fastest of them moves).
    private static readonly string[] Moving = { "j_kosi", "j_sebo_c", "j_kao", "j_te_l", "j_te_r", "j_ude_b_l", "j_ude_b_r", "j_asi_b_l", "j_asi_b_r", "j_asi_d_l", "j_asi_d_r" };

    /// <param name="series">Where to write the frame-by-frame values (null: nowhere).</param>
    public static void WriteTo(string recording, StringBuilder text, string? series = null)
    {
        var rows = new StringBuilder("t,kneeL,kneeR,bendL,bendR,sideL,sideR,armL,armR,fastest,speed\n");
        var movingIndex = Enumerable.Repeat(-1, Moving.Length).ToArray();
        var movingAt = new Vector3[Moving.Length];
        var arms = new[] { new Arm(), new Arm() };
        float lastMove = 0f, shaking = 0f;
        var velocity = new Vector3[Moving.Length];
        var inv = CultureInfo.InvariantCulture;
        ulong actor = 0;
        var index = Enumerable.Repeat(-1, Names.Length).ToArray();
        var bind = Enumerable.Repeat(Quaternion.Identity, Names.Length).ToArray();
        var last = new Dictionary<int, byte[]>();
        var knees = new[] { new Knee(), new Knee() };
        var startArm = new Quaternion[2];
        var previousHand = new Vector3[2];
        var haveStart = false;
        float dt = 0f, seconds = 0f, handSpeed = 0f, armTurn = 0f;
        // The joint range check (JointRanges.cs): its bones, their reference rotation, and whether a grip holds the body.
        var ranges = new JointRanges();
        var rangeIndex = new Dictionary<string, int>();
        var rangeBind = new Dictionary<string, Quaternion>();
        var holding = false;
        using var reader = RagdollRecordingReader.Open(recording);
        foreach (var r in reader.ReadAll())
        {
            switch (r.Type)
            {
                case RecordType.Activate:
                    actor = r[0].AsULong;
                    break;
                case RecordType.SkeletonTopology when r[0].AsULong == actor && r[1].AsInt == 0:
                {
                    var names = r[6].Count;
                    var parents = r[7 + names];
                    var reference = MemoryMarshal.Cast<byte, float>(r[8 + names].Data);
                    for (var i = 0; i < names; i++)
                        if (Array.IndexOf(Names, r[7 + i].AsString) is >= 0 and var at && index[at] < 0) index[at] = i;
                    for (var i = 0; i < names; i++)
                        if (Array.IndexOf(Moving, r[7 + i].AsString) is >= 0 and var at && movingIndex[at] < 0) movingIndex[at] = i;
                    for (var n = 0; n < Names.Length; n++)
                    {
                        bind[n] = Quaternion.Identity;
                        for (int b = index[n], guard = 0; b >= 0 && (b + 1) * 12 <= reference.Length && guard < 512; guard++)
                        {
                            bind[n] = Quaternion.Normalize(new Quaternion(reference[b * 12 + 4], reference[b * 12 + 5], reference[b * 12 + 6], reference[b * 12 + 7]) * bind[n]);
                            b = b < parents.Count ? parents.IntAt(b) : -1;
                        }
                    }
                    foreach (var name in JointRanges.Bones)
                    {
                        var at = -1;
                        for (var i = 0; i < names && at < 0; i++) if (r[7 + i].AsString == name) at = i;
                        if (at < 0) continue;
                        var rotation = Quaternion.Identity;
                        for (int b = at, guard = 0; b >= 0 && (b + 1) * 12 <= reference.Length && guard < 512; guard++)
                        {
                            rotation = Quaternion.Normalize(new Quaternion(reference[b * 12 + 4], reference[b * 12 + 5], reference[b * 12 + 6], reference[b * 12 + 7]) * rotation);
                            b = b < parents.Count ? parents.IntAt(b) : -1;
                        }
                        rangeIndex[name] = at;
                        rangeBind[name] = rotation;
                    }
                    break;
                }
                case RecordType.ApiCall when r[0].AsInt == 0:
                    // The run's grips (WhatIfGrips): held from the grab to the release.
                    if (r[1].AsString is "CreateGrabConstraint" or "CreateGrabConstraintAt") holding = true;
                    else if (r[1].AsString == "RemoveGrabConstraint") holding = false;
                    break;
                case RecordType.RenderFrame:
                    dt = r[1].AsFloat;
                    break;
                case RecordType.PoseOut when r[0].AsULong == actor && r[2].AsBool && index.All(i => i >= 0):
                {
                    var bytes = TrajectoryExport.PartialZero(r, r[1].AsInt, last, out _);
                    if (bytes == null) break;
                    var floats = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
                    var scale = r[5].AsVector3;
                    Vector3 P(int n) => new Vector3(floats[index[n] * 12], floats[index[n] * 12 + 1], floats[index[n] * 12 + 2]) * scale;
                    Quaternion Q(int n) => Quaternion.Normalize(new Quaternion(floats[index[n] * 12 + 4], floats[index[n] * 12 + 5], floats[index[n] * 12 + 6], floats[index[n] * 12 + 7]));
                    Quaternion Carry(int n) => Quaternion.Normalize(Q(n) * Quaternion.Inverse(bind[n]));
                    seconds += dt;
                    for (var side = 0; side < 2; side++)
                    {
                        var at = side * 4;
                        var knee = knees[side];
                        var thigh = Vector3.Normalize(P(at + UpperKnee) - P(at + Thigh));
                        var shin = Vector3.Normalize(P(at + Ankle) - P(at + LowerKnee));
                        var front = Vector3.Transform(Vector3.UnitZ, Carry(at + Thigh));
                        front = Vector3.Normalize(front - thigh * Vector3.Dot(front, thigh));
                        float along = Vector3.Dot(shin, thigh), forward = Vector3.Dot(shin, front);
                        // The turn in the thigh's front-back plane, followed so that it does not jump at 180 degrees.
                        var reversed = MathF.Atan2(forward, along) * 180f / MathF.PI;
                        if (haveStart) reversed = knee.Angle + MathF.IEEERemainder(reversed - knee.Angle, 360f);
                        knee.Angle = reversed;
                        var sideways = MathF.Asin(Math.Clamp(MathF.Abs(Vector3.Dot(shin, Vector3.Cross(thigh, front))), 0f, 1f)) * 180f / MathF.PI;
                        knee.Bend = MathF.Acos(Math.Clamp(along, -1f, 1f)) * 180f / MathF.PI;
                        knee.Deepest = MathF.Max(knee.Deepest, -reversed);
                        knee.End = reversed;
                        if (float.IsNaN(knee.Start)) knee.Start = reversed;
                        knee.Worst = MathF.Max(knee.Worst, reversed);
                        knee.SideNow = sideways;
                        knee.Side = MathF.Max(knee.Side, sideways);
                        knee.Run = reversed > Reversed ? knee.Run + dt : 0f;
                        if (reversed > Reversed) knee.Seconds += dt;
                        knee.Longest = MathF.Max(knee.Longest, knee.Run);
                        knee.EndSeconds = knee.Run;

                        // The arm: the upper arm's turn against the chest since the hand-off, the hand's speed against the pelvis.
                        var arm = Quaternion.Normalize(Quaternion.Inverse(Q(Chest)) * Q(UpperArm + side));
                        var hand = P(Hand + side) - P(Pelvis);
                        var a = arms[side];
                        var upper = Vector3.Normalize(P(Forearm + side) - P(UpperArm + side));
                        var lower = Vector3.Normalize(P(Hand + side) - P(Forearm + side));
                        var onChest = Vector3.Transform(upper, Quaternion.Inverse(Carry(Chest)));
                        a.Raised = MathF.Acos(Math.Clamp(-onChest.Y, -1f, 1f)) * 180f / MathF.PI;
                        // +X is the character's left in the reference pose.
                        // Past the range: the angle on the sphere to the nearest allowed direction (JointRanges.PastEnvelope);
                        // the elevation minus the range in the arm's azimuth, used before, is no distance near the overhead pole.
                        var outward = side == 0 ? Vector3.UnitX : -Vector3.UnitX;
                        a.Past = JointRanges.PastEnvelope(onChest, -Vector3.UnitY, Vector3.UnitZ, outward, 170f, 50f, 170f, 40f);
                        a.PastWorst = MathF.Max(a.PastWorst, a.Past);
                        if (float.IsNaN(a.StartRaised)) a.StartRaised = a.Raised;
                        if (haveStart && dt > 0f)
                        {
                            float Speed(Vector3 x, Vector3 y) => MathF.Acos(Math.Clamp(Vector3.Dot(x, y), -1f, 1f)) * 180f / MathF.PI / dt;
                            if (MathF.Max(Speed(a.Upper, upper), Speed(a.Lower, lower)) > 20f) a.LastMove = seconds;
                            var speed = Vector3.Distance(hand, previousHand[side]) / dt;
                            if (speed > a.PeakSpeed) { a.PeakSpeed = speed; a.PeakAt = seconds; }
                        }
                        a.Upper = upper;
                        a.Lower = lower;
                        if (!haveStart) startArm[side] = arm;
                        else
                        {
                            armTurn = MathF.Max(armTurn, 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(startArm[side], arm)), 0f, 1f)) * 180f / MathF.PI);
                            if (dt > 0f) handSpeed = MathF.Max(handSpeed, Vector3.Distance(hand, previousHand[side]) / dt);
                        }
                        previousHand[side] = hand;
                    }
                    // The whole body: its fastest bone, and how long bones went on reversing their direction at speed.
                    var root = r[3].AsVector3;
                    var turned = r[4].AsQuaternion;
                    var (fastest, top, reversing) = (-1, 0f, false);
                    for (var m = 0; m < Moving.Length; m++)
                    {
                        if (movingIndex[m] < 0) continue;
                        var i = movingIndex[m] * 12;
                        var world = root + Vector3.Transform(new Vector3(floats[i], floats[i + 1], floats[i + 2]) * scale, turned);
                        if (haveStart && dt > 0f)
                        {
                            var v = (world - movingAt[m]) / dt;
                            if (v.Length() > top) { top = v.Length(); fastest = m; }
                            reversing |= v.Length() > 0.1f && velocity[m].Length() > 0.1f && Vector3.Dot(v, velocity[m]) < 0f;
                            velocity[m] = v;
                        }
                        movingAt[m] = world;
                    }
                    if (top > 0.05f) lastMove = seconds;
                    if (reversing) shaking += dt;
                    rows.Append(string.Create(inv, $"{seconds:F3},{knees[0].Angle:F1},{knees[1].Angle:F1},{knees[0].Bend:F1},{knees[1].Bend:F1},{knees[0].SideNow:F1},{knees[1].SideNow:F1},{arms[0].Raised:F1},{arms[1].Raised:F1},{(fastest < 0 ? "-" : Moving[fastest])},{top:F3}\n"));
                    ranges.Frame(holding, (string name, out Vector3 position, out Quaternion carry) =>
                    {
                        position = default;
                        carry = Quaternion.Identity;
                        if (!rangeIndex.TryGetValue(name, out var b) || (b + 1) * 12 > floats.Length) return false;
                        position = new Vector3(floats[b * 12], floats[b * 12 + 1], floats[b * 12 + 2]) * scale;
                        carry = Quaternion.Normalize(Quaternion.Normalize(new Quaternion(floats[b * 12 + 4], floats[b * 12 + 5], floats[b * 12 + 6], floats[b * 12 + 7]))
                                                     * Quaternion.Inverse(rangeBind[name]));
                        return true;
                    });
                    haveStart = true;
                    break;
                }
            }
        }
        if (!haveStart) return; // not a humanoid skeleton
        void Line(string key, Func<Knee, float> value) => text.Append(key).Append('=')
            .Append(string.Join(",", knees.Select(k => value(k).ToString("F3", inv)))).Append('\n');
        Line("kneeWrongStart", k => k.Start);
        Line("kneeWrongMax", k => k.Worst);
        Line("kneeWrongSeconds", k => k.Seconds);
        Line("kneeWrongLongest", k => k.Longest);
        Line("kneeWrongEnd", k => k.End);
        Line("kneeWrongAtEndFor", k => k.EndSeconds);
        Line("kneeSideMax", k => k.Side);
        Line("kneeSideEnd", k => k.SideNow);
        Line("kneeBendEnd", k => k.Bend);
        Line("kneeFoldMax", k => k.Deepest);
        void ArmLine(string key, Func<Arm, float> value) => text.Append(key).Append('=')
            .Append(string.Join(",", arms.Select(a => value(a).ToString("F3", inv)))).Append('\n');
        ArmLine("armRaisedStart", a => a.StartRaised);
        ArmLine("armRaisedEnd", a => a.Raised);
        ArmLine("armPastRangeMax", a => a.PastWorst);
        ArmLine("armPastRangeEnd", a => a.Past);
        ArmLine("armLastMove", a => a.LastMove);
        ArmLine("handPeakSpeed", a => a.PeakSpeed);
        ArmLine("handPeakAt", a => a.PeakAt);
        text.Append("bodyLastMove=").Append(lastMove.ToString("F3", inv)).Append('\n');
        text.Append("shakingSeconds=").Append(shaking.ToString("F3", inv)).Append('\n');
        text.Append("poseSeconds=").Append(seconds.ToString("F3", inv)).Append('\n');
        if (series != null) File.WriteAllText(series, rows.ToString());
        text.Append("handSpeedMax=").Append(handSpeed.ToString("F3", inv)).Append('\n');
        text.Append("armTurnMax=").Append(armTurn.ToString("F3", inv)).Append('\n');
        ranges.WriteTo(text);
    }
}
