// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using System.Text;
using AdvancedRagdoll;
using CombatSimulator.Animation;

namespace RagdollReplay;

/// <summary>A bone of the written pose: its model-space position and the rotation that carries it from the reference
/// pose to the live one (false: the skeleton has no such bone).</summary>
internal delegate bool PoseBone(string name, out Vector3 position, out Quaternion carry);

/// <summary>
/// How far each joint of a what-if run is past its anatomical range, measured on the pose the controller wrote every
/// frame (fed by LimbNumbers). Every joint is measured on its parent: the model's axes (+Z forward, +Y up, +X the
/// character's left) as the parent bone carries them from the reference pose, so the measure holds in any body
/// orientation. Ranges are the plugin's skeleton profile (FfxivHumanoidProfile.RangeOfMotion) where it has them:
///   shoulder  the upper arm on the clavicle, from hanging: flexion, extension, abduction, adduction and axial twist;
///   hip       the thigh on the pelvis, the same way;
///   knee      the shin (lower knee to ankle) against the thigh: flexion and hyperextension, the two knee hinges' ranges
///             added up; twist of the calf on the thigh;
///   elbow     the forearm against the upper arm: flexion and hyperextension; twist (pronation) of the forearm;
///   ankle     the foot on the shin: dorsiflexion and plantarflexion in the sagittal plane; twist about the foot.
/// The profile has none for the neck and the spine (the library keeps their own cones), so these use the clinical
/// normal ranges (American Academy of Orthopaedic Surgeons): the head on the chest (cervical) and the chest on the
/// pelvis (thoracolumbar, the cumulative bend and twist of the whole spine).
/// A swing range is the star-shaped region around the neutral direction bounded by the ellipse through the four
/// clinical limits; "past" is the angle on the sphere from the segment's direction to the nearest point of that region
/// (0 inside), so it stays a true distance near the overhead pole, where the old "elevation minus the range in that
/// azimuth" of LimbNumbers made a few degrees past full flexion read as 130 degrees past.
/// For the shoulder the library's own model is measured as well (its bounding cone and its directional caps, see the
/// library's AddDirectionalSwingLimits), to tell a library limit that is not held from one the library does not have.
/// </summary>
internal sealed class JointRanges
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const float Deg = 180f / MathF.PI;

    /// <summary>The bones the measures need (the caller looks them up once).</summary>
    public static readonly string[] Bones =
    {
        "j_kosi", "j_sebo_c", "j_kubi", "j_kao",
        "j_sako_l", "j_sako_r", "j_ude_a_l", "j_ude_a_r", "j_ude_b_l", "j_ude_b_r", "j_te_l", "j_te_r",
        "j_asi_a_l", "j_asi_a_r", "j_asi_b_l", "j_asi_b_r", "j_asi_c_l", "j_asi_c_r", "j_asi_d_l", "j_asi_d_r", "j_asi_e_l", "j_asi_e_r",
    };

    /// <summary>A range in degrees: flexion, extension, abduction, adduction (lateral bend for the trunk), axial twist.</summary>
    private readonly record struct Range(float Flex, float Ext, float Abd, float Add, float TwistMin, float TwistMax, bool Profile);

    private static Range FromProfile(string bone, Range fallback)
    {
        if (!FfxivHumanoidProfile.Profile.TryGetRangeOfMotion(bone, out var rom)) return fallback;
        return new Range(rom.FlexionMax * Deg, rom.ExtensionMax * Deg, rom.AbductionMax * Deg, rom.AdductionMax * Deg,
            rom.AxialMin * Deg, rom.AxialMax * Deg, true);
    }

    private static readonly Range Shoulder = FromProfile("j_ude_a", new Range(170, 50, 170, 40, -90, 90, false));
    private static readonly Range Hip = FromProfile("j_asi_a", new Range(95, 20, 45, 25, -40, 40, false));
    private static readonly Range Elbow = FromProfile("j_ude_b", new Range(145, 5, 0, 0, -80, 80, false));
    private static readonly Range Ankle = FromProfile("j_asi_d", new Range(20, 45, 0, 0, -20, 20, false));
    private static readonly Range Knee = KneeRange();
    // Not in the profile: AAOS normal ranges (cervical; thoracolumbar).
    private static readonly Range Neck = new(45, 45, 45, 45, -60, 60, false);
    private static readonly Range Spine = new(80, 25, 35, 35, -45, 45, false);

    private static Range KneeRange()
    {
        var upper = FromProfile("j_asi_b", new Range(50, 5, 0, 0, -10, 10, false));
        var lower = FromProfile("j_asi_c", new Range(85, 5, 0, 0, -10, 10, false));
        return new Range(upper.Flex + lower.Flex, upper.Ext + lower.Ext, 0, 0, upper.TwistMin + lower.TwistMin,
            upper.TwistMax + lower.TwistMax, upper.Profile && lower.Profile);
    }

    /// <summary>The joints of the rest check, in the order they are written; sided ones have a left and a right.</summary>
    public static readonly (string Key, bool Sided)[] Joints =
    {
        ("shoulder", true), ("hip", true), ("knee", true), ("elbow", true), ("ankle", true), ("neck", false), ("spine", false),
    };

    private sealed class Track
    {
        public float Past = float.NaN, TwistPast = float.NaN, Twist = float.NaN, Angle = float.NaN;
        public float Max, HeldMax, HeldTwist, HeldTwistPast;
        public bool Seen;

        public void Add(float past, float twist, float twistPast, float angle, bool held)
        {
            if (float.IsNaN(past)) return;
            Seen = true;
            Past = past;
            Twist = twist;
            TwistPast = twistPast;
            Angle = angle;
            Max = MathF.Max(Max, MathF.Max(past, twistPast));
            if (!held) return;
            HeldMax = MathF.Max(HeldMax, past);
            HeldTwist = MathF.Max(HeldTwist, MathF.Abs(twist));
            HeldTwistPast = MathF.Max(HeldTwistPast, twistPast);
        }
    }

    private readonly Dictionary<string, Track[]> tracks = new();
    private readonly Track[] shoulderChest = { new(), new() };
    private readonly Track[] libraryShoulder = { new(), new() }; // Past = the library's cap or cone violation, Angle = its cone angle
    private bool anyHeld;

    public JointRanges()
    {
        foreach (var (key, sided) in Joints) tracks[key] = sided ? new[] { new Track(), new Track() } : new[] { new Track() };
    }

    /// <summary>One written frame. <paramref name="held"/>: a grip holds the body in this frame.</summary>
    public void Frame(bool held, PoseBone bone)
    {
        anyHeld |= held;
        for (var side = 0; side < 2; side++)
        {
            var s = side == 0 ? "_l" : "_r";
            var outward = side == 0 ? Vector3.UnitX : -Vector3.UnitX;

            // Shoulder: on the clavicle (the library's parent body), and on the chest (LimbNumbers' arm).
            if (bone("j_ude_a" + s, out var shoulder, out var upperArm) && bone("j_ude_b" + s, out var elbow, out var foreArm))
            {
                var hasClavicle = bone("j_sako" + s, out _, out var clavicle);
                if (!hasClavicle && !bone("j_sebo_c", out _, out clavicle)) clavicle = Quaternion.Identity;
                var arm = elbow - shoulder;
                var onClavicle = OnParent(arm, clavicle);
                var twist = Twist(Quaternion.Normalize(Quaternion.Inverse(clavicle) * upperArm), OnParent(arm, upperArm));
                tracks["shoulder"][side].Add(PastEnvelope(onClavicle, -Vector3.UnitY, Vector3.UnitZ, outward, Shoulder),
                    twist, TwistPast(twist, Shoulder), Angle(onClavicle, -Vector3.UnitY), held);
                var (cone, capPast) = LibraryShoulder(onClavicle, outward);
                libraryShoulder[side].Add(capPast, 0f, 0f, cone, held);
                if (bone("j_sebo_c", out _, out var chest))
                {
                    var onChest = OnParent(arm, chest);
                    shoulderChest[side].Add(PastEnvelope(onChest, -Vector3.UnitY, Vector3.UnitZ, outward, Shoulder), 0f, 0f,
                        Angle(onChest, -Vector3.UnitY), held);
                }

                // Elbow: the forearm against the upper arm, bending to the upper arm's front.
                if (bone("j_te" + s, out var wrist, out _))
                {
                    var upper = Vector3.Normalize(arm);
                    var fore = Vector3.Normalize(wrist - elbow);
                    var front = Perpendicular(Vector3.Transform(Vector3.UnitZ, upperArm), upper);
                    var flexion = MathF.Atan2(Vector3.Dot(fore, front), Vector3.Dot(fore, upper)) * Deg;
                    var forearmTwist = Twist(Quaternion.Normalize(Quaternion.Inverse(upperArm) * foreArm), OnParent(wrist - elbow, foreArm));
                    tracks["elbow"][side].Add(MathF.Max(0f, MathF.Max(flexion - Elbow.Flex, -flexion - Elbow.Ext)),
                        forearmTwist, TwistPast(forearmTwist, Elbow), flexion, held);
                }
            }

            // Hip: the thigh on the pelvis.
            if (bone("j_kosi", out _, out var pelvis) && bone("j_asi_a" + s, out var hip, out var thigh) && bone("j_asi_b" + s, out var knee, out _))
            {
                var onPelvis = OnParent(knee - hip, pelvis);
                var twist = Twist(Quaternion.Normalize(Quaternion.Inverse(pelvis) * thigh), OnParent(knee - hip, thigh));
                tracks["hip"][side].Add(PastEnvelope(onPelvis, -Vector3.UnitY, Vector3.UnitZ, outward, Hip),
                    twist, TwistPast(twist, Hip), Angle(onPelvis, -Vector3.UnitY), held);

                // Knee: the shin (lower knee to ankle) against the thigh, in the thigh's front-back plane (positive:
                // bent forward, the wrong way).
                if (bone("j_asi_c" + s, out var lowerKnee, out var calf) && bone("j_asi_d" + s, out var ankle, out var foot))
                {
                    var thighAxis = Vector3.Normalize(knee - hip);
                    var shin = Vector3.Normalize(ankle - lowerKnee);
                    var front = Perpendicular(Vector3.Transform(Vector3.UnitZ, thigh), thighAxis);
                    var reversed = MathF.Atan2(Vector3.Dot(shin, front), Vector3.Dot(shin, thighAxis)) * Deg;
                    var shank = Twist(Quaternion.Normalize(Quaternion.Inverse(thigh) * calf), OnParent(ankle - lowerKnee, calf));
                    tracks["knee"][side].Add(MathF.Max(0f, MathF.Max(-reversed - Knee.Flex, reversed - Knee.Ext)),
                        shank, TwistPast(shank, Knee), -reversed, held);

                    // Ankle: the foot (ankle to toe) on the shin, in the sagittal plane (positive: dorsiflexion).
                    if (bone("j_asi_e" + s, out var toe, out _))
                    {
                        var onShin = OnParent(toe - ankle, calf);
                        var reference = OnParent(toe - ankle, foot);
                        var dorsi = Wrap((MathF.Atan2(onShin.Y, onShin.Z) - MathF.Atan2(reference.Y, reference.Z)) * Deg);
                        var footTwist = Twist(Quaternion.Normalize(Quaternion.Inverse(calf) * foot), reference);
                        tracks["ankle"][side].Add(MathF.Max(0f, MathF.Max(dorsi - Ankle.Flex, -dorsi - Ankle.Ext)),
                            footTwist, TwistPast(footTwist, Ankle), dorsi, held);
                    }
                }
            }
        }

        // Neck (the head on the chest) and spine (the chest on the pelvis): where the reference "up" went, and the twist
        // about it.
        void Trunk(string key, string parentName, string childName, Range range)
        {
            if (!bone(parentName, out _, out var parent) || !bone(childName, out _, out var child)) return;
            var turn = Quaternion.Normalize(Quaternion.Inverse(parent) * child);
            var up = Vector3.Transform(Vector3.UnitY, turn);
            var twist = Twist(turn, Vector3.UnitY);
            tracks[key][0].Add(PastEnvelope(up, Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX, range), twist, TwistPast(twist, range),
                Angle(up, Vector3.UnitY), held);
        }
        Trunk("neck", "j_sebo_c", "j_kao", Neck);
        Trunk("spine", "j_kosi", "j_sebo_c", Spine);
    }

    public void WriteTo(StringBuilder text)
    {
        void Line(string key, IEnumerable<float> values) =>
            text.Append(key).Append('=').Append(string.Join(",", values.Select(v => float.IsNaN(v) ? "" : v.ToString("F2", Inv)))).Append('\n');
        string restJoint = "", heldJoint = "";
        float restWorst = 0f, heldWorst = 0f;
        foreach (var (key, _) in Joints)
        {
            var t = tracks[key];
            Line($"rom_{key}_End", t.Select(x => x.Past));
            Line($"rom_{key}_TwistEnd", t.Select(x => x.TwistPast));
            Line($"rom_{key}_Max", t.Select(x => x.Max));
            Line($"angle_{key}_End", t.Select(x => x.Angle));
            Line($"twist_{key}_End", t.Select(x => x.Twist));
            if (anyHeld)
            {
                Line($"rom_{key}_HeldMax", t.Select(x => x.HeldMax));
                Line($"rom_{key}_HeldTwistPast", t.Select(x => x.HeldTwistPast));
                Line($"twist_{key}_HeldMax", t.Select(x => x.HeldTwist));
            }
            for (var i = 0; i < t.Length; i++)
            {
                if (!t[i].Seen) continue;
                var name = key + (t.Length == 2 ? (i == 0 ? "_l" : "_r") : "");
                var rest = MathF.Max(t[i].Past, t[i].TwistPast);
                if (rest > restWorst) { restWorst = rest; restJoint = name + (t[i].TwistPast > t[i].Past ? " twist" : ""); }
                var heldPast = MathF.Max(t[i].HeldMax, t[i].HeldTwistPast);
                if (heldPast > heldWorst) { heldWorst = heldPast; heldJoint = name + (t[i].HeldTwistPast > t[i].HeldMax ? " twist" : ""); }
            }
        }
        text.Append("restPastMax=").Append(restWorst.ToString("F2", Inv)).Append('\n');
        text.Append("restPastJoint=").Append(restJoint).Append('\n');
        if (anyHeld)
        {
            text.Append("heldPastMax=").Append(heldWorst.ToString("F2", Inv)).Append('\n');
            text.Append("heldPastJoint=").Append(heldJoint).Append('\n');
            text.Append("heldTwistMax=").Append(tracks.Values.SelectMany(t => t).Select(t => t.HeldTwist).DefaultIfEmpty(0f).Max().ToString("F2", Inv)).Append('\n');
        }
        Line("rom_shoulderChest_End", shoulderChest.Select(x => x.Past));
        Line("rom_shoulderChest_Max", shoulderChest.Select(x => x.Max));
        Line("shoulderLibConeEnd", libraryShoulder.Select(x => x.Angle));
        Line("shoulderLibPastEnd", libraryShoulder.Select(x => x.Past));
        Line("shoulderLibPastMax", libraryShoulder.Select(x => x.Max));
        text.Append("romSource=profile:shoulder,hip,knee,elbow,ankle;AAOS:neck,spine\n");
    }

    // --- Geometry (degrees) ---

    private static Vector3 OnParent(Vector3 v, Quaternion parentCarry) => Vector3.Normalize(Vector3.Transform(v, Quaternion.Inverse(parentCarry)));

    private static Vector3 Perpendicular(Vector3 v, Vector3 axis) => Vector3.Normalize(v - axis * Vector3.Dot(v, axis));

    private static float Angle(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1f, 1f)) * Deg;

    private static float Wrap(float degrees) => MathF.IEEERemainder(degrees, 360f);

    /// <summary>The twist of a rotation about an axis (swing-twist decomposition, the twist applied first), degrees.</summary>
    private static float Twist(Quaternion q, Vector3 axis)
    {
        var along = q.X * axis.X + q.Y * axis.Y + q.Z * axis.Z;
        return Wrap(2f * MathF.Atan2(along, q.W) * Deg);
    }

    private static float TwistPast(float twist, Range range) => MathF.Max(0f, MathF.Max(twist - range.TwistMax, range.TwistMin - twist));

    /// <summary>The allowed angle from neutral toward one azimuth (unit components along forward and outward): the ellipse
    /// through the four clinical limits, one quadrant at a time.</summary>
    private static float Allowed(float forward, float outward, Range range)
    {
        var f = forward / (forward >= 0f ? range.Flex : range.Ext);
        var o = outward / (outward >= 0f ? range.Abd : range.Add);
        return MathF.Min(179.9f, 1f / MathF.Max(1e-6f, MathF.Sqrt(f * f + o * o)));
    }

    /// <summary>How far (the angle on the sphere) a direction is outside the swing range around <paramref name="neutral"/>.</summary>
    internal static float PastEnvelope(Vector3 direction, Vector3 neutral, Vector3 forward, Vector3 outward, float flex, float ext, float abd, float add)
        => PastEnvelope(direction, neutral, forward, outward, new Range(flex, ext, abd, add, 0, 0, false));

    private static float PastEnvelope(Vector3 direction, Vector3 neutral, Vector3 forward, Vector3 outward, Range range)
    {
        var elevation = Angle(direction, neutral);
        float f = Vector3.Dot(direction, forward), o = Vector3.Dot(direction, outward);
        var flat = MathF.Sqrt(f * f + o * o);
        if (flat > 1e-5f && elevation <= Allowed(f / flat, o / flat, range)) return 0f;
        if (flat <= 1e-5f && elevation < 90f) return 0f;
        var best = 180f;
        for (var step = 0; step < 360; step++)
        {
            var azimuth = step * MathF.PI / 180f;
            float cf = MathF.Cos(azimuth), co = MathF.Sin(azimuth);
            var limit = Allowed(cf, co, range) / Deg;
            var edge = neutral * MathF.Cos(limit) + (forward * cf + outward * co) * MathF.Sin(limit);
            best = MathF.Min(best, Angle(direction, edge));
        }
        return best;
    }

    /// <summary>The library's shoulder model on the clavicle: the angle from hanging (its bounding cone is the largest of
    /// the four limits) and how far the arm is past the cone or any of the directional caps it builds (a cap toward a
    /// direction d with tilt t: the arm at most 90 + t degrees from -d; caps of 171.4 degrees or more are not built).</summary>
    private static (float Cone, float Past) LibraryShoulder(Vector3 arm, Vector3 outward)
    {
        var range = Shoulder;
        var cone = Angle(arm, -Vector3.UnitY);
        var past = MathF.Max(0f, cone - MathF.Max(MathF.Max(range.Flex, range.Ext), MathF.Max(range.Abd, range.Add)));
        var forward = Vector3.UnitZ;
        var diagonal = 1f / MathF.Sqrt(2f);
        foreach (var (direction, tilt) in new[]
                 {
                     (forward, range.Flex), (-forward, range.Ext), (outward, range.Abd), (-outward, range.Add),
                     ((forward + outward) * diagonal, (range.Flex + range.Abd) * 0.5f), ((forward - outward) * diagonal, (range.Flex + range.Add) * 0.5f),
                     ((-forward + outward) * diagonal, (range.Ext + range.Abd) * 0.5f), ((-forward - outward) * diagonal, (range.Ext + range.Add) * 0.5f),
                 })
        {
            var max = 90f + tilt;
            if (max >= 180f - 0.15f * Deg) continue;
            past = MathF.Max(past, Angle(arm, -direction) - max);
        }
        return (cone, past);
    }
}
