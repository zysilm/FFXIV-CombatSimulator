// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using System.Text;
using CombatSimulator.Animation;

namespace RagdollReplay;

/// <summary>
/// The grips of a "what if" run (--grip &lt;case&gt;): the plugin's grab constraint (CreateGrabConstraint with its
/// default servo, as Enemy Control's grab uses it) on one or two bones, taken at --grip-at seconds of physics and let go
/// at --release-at. Cases:
///   head, head-neck  the head (and the neck) pulled to a point 0.55 m aside, 0.5 m up (the older --head-grips 1|2;
///                    the two targets have the same offset, so they agree);
///   wrist, ankle     the right wrist / the left ankle lifted to 0.6 m above where it was;
///   wrists           both wrists lifted 0.6 m (two grips that agree);
///   drag             the left ankle held 0.3 m above where it was and dragged along the ground at 1 m/s, away from
///                    the pelvis (a moving target);
///   lift             the right wrist lifted at 1 m/s for 1.5 s, then held (a moving target);
///   pull-apart       both wrists pulled away from their middle at 0.5 m/s each until the targets are 1.2 times the
///                    chain between the two bones apart (the bone-to-bone lengths along the skeleton in its reference
///                    pose): two grips that cannot both be met.
/// The numbers measured while held and after the release come from the recording the run writes (PhysicsNumbers,
/// JointRanges), which finds the grab and the release by their calls.
/// </summary>
internal sealed class WhatIfGrips
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly string[] Cases = { "none", "head", "head-neck", "wrist", "ankle", "wrists", "drag", "lift", "pull-apart" };

    private sealed class Grip
    {
        public string Bone = "";
        public int Slot;
        public Func<float, Vector3> Target = _ => default;
        public bool Moving;
    }

    private readonly string kind;
    private readonly float at, release;
    private readonly List<Grip> grips = new();
    private bool started, released;
    private float chain = float.NaN, spanStart = float.NaN, spanEnd = float.NaN;

    public WhatIfGrips(string kind, float at, float release)
    {
        this.kind = kind;
        this.at = at;
        this.release = release;
    }

    /// <summary>The bones held.</summary>
    public string[] Bones => kind switch
    {
        "head" => new[] { "j_kao" },
        "head-neck" => new[] { "j_kubi", "j_kao" },
        "wrist" or "lift" => new[] { "j_te_r" },
        "ankle" or "drag" => new[] { "j_asi_d_l" },
        "wrists" or "pull-apart" => new[] { "j_te_l", "j_te_r" },
        _ => Array.Empty<string>(),
    };

    public string Note => string.Create(Inv,
        $"grip {kind} on {string.Join("+", Bones)} {at:F1}-{release:F1} s{(float.IsNaN(chain) ? "" : $" (chain {chain:F2} m, targets {spanStart:F2} -> {spanEnd:F2} m apart)")}");

    /// <summary>Called after every render frame from physics start on, with the physics seconds so far.</summary>
    public void Frame(RagdollController controller, ReplaySkeleton? skeleton, float seconds)
    {
        if (!started && seconds >= at)
        {
            started = true;
            Take(controller, skeleton);
        }
        if (!started || released) return;
        if (seconds >= release)
        {
            foreach (var grip in grips) controller.RemoveGrabConstraint(grip.Slot);
            released = true;
            return;
        }
        foreach (var grip in grips)
            if (grip.Moving) controller.UpdateGrabTarget(grip.Slot, grip.Target(seconds - at));
        if (grips.Count == 2) spanEnd = Vector3.Distance(grips[0].Target(seconds - at), grips[1].Target(seconds - at));
    }

    private void Take(RagdollController controller, ReplaySkeleton? skeleton)
    {
        var ctx = controller.ExtensionContext;
        var bodies = new Dictionary<string, Vector3>();
        var order = new List<string>();
        for (var i = 0; i < ctx.BoneCount; i++)
        {
            var bone = ctx.GetBone(i);
            if (bodies.ContainsKey(bone.Name)) continue;
            bodies[bone.Name] = ctx.Simulation!.Bodies.GetBodyReference(bone.BodyHandle).Pose.Position;
            order.Add(bone.Name);
        }
        var held = Bones;
        foreach (var name in held)
            if (!bodies.ContainsKey(name)) throw new InvalidOperationException($"grip {kind}: no body for {name}");
        var pelvis = bodies.TryGetValue("j_kosi", out var p) ? p : bodies[held[0]];
        if (held.Length == 2 && skeleton != null) chain = ChainLength(skeleton, held[0], held[1]);
        var middle = held.Length == 2 ? (bodies[held[0]] + bodies[held[1]]) * 0.5f : default;

        // In the rig's bone order, as the first head grips were made.
        foreach (var name in order.Where(held.Contains))
        {
            var from = bodies[name];
            var grip = new Grip { Bone = name };
            switch (kind)
            {
                case "head":
                case "head-neck":
                    grip.Target = _ => from + new Vector3(-.55f, .5f, -.15f);
                    break;
                case "wrist":
                case "ankle":
                case "wrists":
                    grip.Target = _ => from + new Vector3(0f, .6f, 0f);
                    break;
                case "drag":
                {
                    var away = new Vector3(from.X - pelvis.X, 0f, from.Z - pelvis.Z);
                    away = away.LengthSquared() > 1e-6f ? Vector3.Normalize(away) : Vector3.UnitX;
                    grip.Target = t => from + new Vector3(0f, .3f, 0f) + away * t;
                    grip.Moving = true;
                    break;
                }
                case "lift":
                    grip.Target = t => from + new Vector3(0f, MathF.Min(t, 1.5f), 0f);
                    grip.Moving = true;
                    break;
                case "pull-apart":
                {
                    var outward = from - middle;
                    var d0 = outward.Length();
                    outward = d0 > 1e-4f ? outward / d0 : (name.EndsWith("_l", StringComparison.Ordinal) ? Vector3.UnitX : -Vector3.UnitX);
                    var far = MathF.Max(d0, 0.6f * (float.IsNaN(chain) ? 1.5f : chain));
                    grip.Target = t => middle + outward * MathF.Min(d0 + 0.5f * t, far);
                    grip.Moving = true;
                    break;
                }
            }
            var slot = controller.CreateGrabConstraint(name, grip.Target(0f));
            if (!slot.HasValue) throw new InvalidOperationException($"grip {kind}: the grab on {name} was refused");
            grip.Slot = slot.Value;
            grips.Add(grip);
        }
        if (grips.Count == 2) spanStart = spanEnd = Vector3.Distance(grips[0].Target(0f), grips[1].Target(0f));
    }

    /// <summary>The length of the skeleton between two bones in its reference pose: the bone-to-parent distances along
    /// the path through their nearest common ancestor, at the character's scale.</summary>
    private static float ChainLength(ReplaySkeleton skeleton, string a, string b)
    {
        var part = skeleton.At(0);
        int Index(string name) => Array.IndexOf(part.Names, name);
        List<int> Up(int bone)
        {
            var path = new List<int>();
            for (var guard = 0; bone >= 0 && guard < 512; guard++)
            {
                path.Add(bone);
                bone = bone < part.Parents.Length ? part.Parents[bone] : -1;
            }
            return path;
        }
        int ia = Index(a), ib = Index(b);
        if (ia < 0 || ib < 0 || part.Reference.Length == 0) return float.NaN;
        var upA = Up(ia);
        var upB = Up(ib);
        var common = upA.FirstOrDefault(upB.Contains, -1);
        if (common < 0) return float.NaN;
        float Length(List<int> path)
        {
            var sum = 0f;
            foreach (var bone in path)
            {
                if (bone == common) break;
                var t = part.Reference[bone].Translation;
                sum += new Vector3(t.X, t.Y, t.Z).Length();
            }
            return sum;
        }
        var scale = WhatIf.RenderScale ? skeleton.RootValue.Scale.Y : skeleton.DrawScaleValid ? skeleton.DrawScale.Y : 1f;
        return (Length(upA) + Length(upB)) * MathF.Abs(scale);
    }

    public void WriteTo(StringBuilder text)
    {
        void Line(string key, string value) => text.Append(key).Append('=').Append(value).Append('\n');
        Line("gripBones", string.Join(",", grips.Select(g => g.Bone)));
        Line("gripAt", at.ToString("R", Inv));
        Line("releaseAt", release.ToString("R", Inv));
        Line("gripChain", chain.ToString("F3", Inv));
        Line("gripSpanStart", spanStart.ToString("F3", Inv));
        Line("gripSpanEnd", spanEnd.ToString("F3", Inv));
    }
}
