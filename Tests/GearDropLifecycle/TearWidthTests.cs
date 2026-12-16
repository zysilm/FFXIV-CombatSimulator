using System.Numerics;
using Lumina;
using CombatSimulator.Animation;

internal static partial class Seams
{
    /// <summary>The "Tear width" steps on a small panel: Normal is the opening there always was, each step opens the
    /// cloth itself visibly wider, all of them finish, hold still and follow a moving body.</summary>
    internal static void TearWidths()
    {
        foreach (int side in new[] { -6, -5, -4, -3, -2, -1, 1, 2, 3, 4, 5, 6 })
        {
            float spread = Math.Sign(side) * .19f;
            var before = Math.Abs(side) switch
            {
                3 => new Vector3(.045f, 0, spread), 4 => new Vector3(-.045f, 0, spread),
                5 or 6 => new Vector3(spread, 0, -.045f), _ => new Vector3(spread, 0, .045f),
            };
            if (GarmentRemesh.Opening(new("a", "b", default, side), 1, GarmentRemesh.TearWidth(1)) != before) throw new Exception("Normal opening changed");
        }
        if (GarmentRemesh.TearWidth(-3) != GarmentRemesh.TearWidth(0) || GarmentRemesh.TearWidth(99) != GarmentRemesh.TearWidth(3)) throw new Exception("Width not clamped");

        // 36 x 40 cm of cloth cut down the middle; each lip has four controls carrying 64/255 of its vertices.
        var controls = Enumerable.Range(0, 8).Select(k => new GarmentRemesh.Control("c" + k, "host", new(0, .05f + .1f * (k / 2), 0), k % 2 == 0 ? -1 : 1)).ToArray();
        var vertices = new List<AdvancedRagdoll.RenderedGeometryVertex>();
        var faces = new List<int>();
        foreach (int side in new[] { -1, 1 })
        {
            int start = vertices.Count;
            for (int y = 0; y <= 10; y++)
                for (int x = 0; x <= 4; x++)
                {
                    var p = new Vector3(side * x * .045f, y * .04f, 0);
                    int control = 1 + Math.Min(3, y * 4 / 10) * 2 + (side > 0 ? 1 : 0);
                    vertices.Add(new(p, x <= 1 && y is > 0 and < 10 ? [new(0, 191f / 255, p), new(control, 64f / 255, p)] : [new(0, 1, p)], 1));
                }
            for (int y = 0; y < 10; y++)
                for (int x = 0; x < 4; x++)
                {
                    int a = start + y * 5 + x;
                    faces.AddRange([a, a + 1, a + 5, a + 1, a + 6, a + 5]);
                }
        }
        float previous = 0, previousMoving = 0;
        for (int step = 0; step < GarmentRemesh.TearWidthLabels.Length; step++)
        {
            var cloth = new GarmentMeshConstraints(vertices, faces, [.06f, 1, 1, 1, 1, 1, 1, 1, 1], 1, controls);
            float time = 0, done = 0, gap = 0, still = 0, moving = 0, settled = 0;
            for (int frame = 0; frame < 360; frame++)
            {
                time += 1f / 60;
                Array.Fill(cloth.Skin, Matrix4x4.CreateTranslation(Math.Max(0, time - 4) * 1.5f, 0, 0)); // from 4 s on the body moves at 1.5 m/s
                cloth.OpenSeam(controls, time, .35f, .05f, GarmentRemesh.TearWidth(step));
                cloth.Advance(1f / 60, [], float.NegativeInfinity);
                if (cloth.SeamProgress == 1 && done == 0) done = time;
                Vector3 At(int v)
                {
                    var sum = Vector3.Zero;
                    foreach (var w in vertices[v].Influences)
                    {
                        var d = cloth.Correction[w.BoneIndex];
                        if (w.BoneIndex > 0) { d *= 3; if (d.Length() > .16f) d = Vector3.Normalize(d) * .16f; }
                        sum += (Vector3.Transform(vertices[v].WorldPosition, cloth.Skin[w.BoneIndex]) + d) * w.Weight;
                    }
                    return sum;
                }
                float now = Vector3.Distance(At(5 * 5), At(55 + 5 * 5)) * 1000;
                if (!float.IsFinite(now)) throw new Exception("Non-finite gap");
                if (frame is > 180 and < 240 or > 320) still = Math.Max(still, Math.Abs(now - gap));
                if (frame == 239) settled = now;
                if (frame > 240) moving = Math.Max(moving, Math.Abs(now - settled));
                gap = now;
            }
            Console.WriteLine($"Tear width {GarmentRemesh.TearWidthLabels[step]}: gap {settled:F0} mm, open after {done:F2} s, steady to {still:F2} mm a frame; jolted to 1.5 m/s: ±{moving:F0} mm, then {gap:F0} mm on the move");
            if (!(settled > previous + 15)) throw new Exception($"{GarmentRemesh.TearWidthLabels[step]} is not visibly wider");
            if (Math.Abs(done - .72f) > .04f) throw new Exception("Opening time depends on the width");
            if (still > .5f || moving > 60 || !(gap > previousMoving + 15)) throw new Exception("Unstable tear");
            (previous, previousMoving) = (settled, gap);
        }
    }

    /// <summary>tear-width &lt;torn models…&gt;: the gap, the edge stretch and the steadiness of real garments' tears at
    /// several widths, drawn as DriveCloth draws them, over the vanilla body. The models are entries of the plugin's
    /// garment-cache (a .mdl with its .mdl.json, read only).</summary>
    internal static void TearWidthModels(IEnumerable<string> files)
    {
        using var game = new GameData(Environment.GetEnvironmentVariable("FFXIV_SQPACK") ?? @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        var bodyVertices = new List<AdvancedRagdoll.RenderedGeometryVertex>();
        var bodyFaces = new List<int>();
        foreach (var part in new[] { "top", "dwn" })
        {
            var (v, f) = Decode(ReadProbe(game.GetFile($"chara/equipment/e0000/model/c0201e0000_{part}.mdl")!.Data));
            bodyFaces.AddRange(f.Select(i => i + bodyVertices.Count));
            bodyVertices.AddRange(v);
        }
        float[] steps = Enumerable.Range(0, GarmentRemesh.TearWidthLabels.Length).Select(GarmentRemesh.TearWidth).ToArray();
        var results = new System.Collections.Concurrent.ConcurrentBag<(string File, float[][] Steps)>();
        Parallel.ForEach(files, file =>
        {
            var manifest = System.Text.Json.JsonSerializer.Deserialize<TornManifest>(File.ReadAllText(file + ".json"), new System.Text.Json.JsonSerializerOptions { IncludeFields = true })!;
            if (manifest.Controls.All(c => c.Side == 0)) return;
            var cut = new GarmentRemesh.Output(File.ReadAllBytes(file), manifest.First, manifest.Controls);
            try
            {
                var data = ReadProbe(cut.Bytes);
                var measured = steps.Select(step => MeasureTear(data, cut, step, bodyVertices, bodyFaces)).ToArray();
                if (measured.All(r => r != null)) results.Add((Path.GetFileName(file)[..8], measured!));
            }
            catch (InvalidDataException) { } // over the decoder's face budget with every variant shown
        });
        Console.WriteLine($"{results.Count} torn models; median of each figure (worst 10%)");
        for (int s = 0; s < steps.Length; s++)
            Console.WriteLine($"width x{steps[s]}: " + string.Join(", ", Figures.Select((name, i) =>
            {
                var all = results.Select(r => r.Steps[s][i]).Order().ToArray();
                return $"{name} {all[all.Length / 2]:F1} ({all[all.Length * 9 / 10]:F1})";
            })));
        int normal = Array.IndexOf(steps, 1f);
        for (int s = 0; s < steps.Length; s++)
        {
            var ratio = results.Select(r => r.Steps[s][0] / r.Steps[normal][0]).Order().ToArray();
            Console.WriteLine($"width x{steps[s]}: gap x{ratio[ratio.Length / 2]:F2} of Normal (10% {ratio[ratio.Length / 10]:F2}, 90% {ratio[ratio.Length * 9 / 10]:F2})");
        }
    }

    private static readonly string[] Figures = ["gap mm", "widest mm", "edges >1.5x %", "edges >3x %", "longest edge mm", "edge p99 x", "jitter mm", "lips under skin %", "depth mm"];

    private sealed record TornManifest(int First, GarmentRemesh.Control[] Controls, string Digest);

    private static float[]? MeasureTear(ModelGeometryData torn, GarmentRemesh.Output cut, float width,
        List<AdvancedRagdoll.RenderedGeometryVertex> bodyVertices, List<int> bodyFaces)
    {
        var (closed, ids) = Decode(torn);
        int channels = cut.First + cut.Controls.Length;
        var names = torn.BoneNameOffsets.Select(o => RenderedGeometryDecoder.StringAt(torn.Strings, o)).ToArray();
        var mobility = Enumerable.Range(0, channels).Select(i => i >= cut.First || names[i].StartsWith("j_ex_") || names[i].StartsWith("j_sk_") ? 1f : .06f).ToArray();
        var surface = new GarmentBodySurface(bodyVertices.ToArray(), bodyFaces.ToArray());
        var bodySkin = Enumerable.Repeat(Matrix4x4.Identity, bodyVertices.Max(v => v.Influences.Max(w => w.BoneIndex)) + 1).ToArray();
        if (!surface.Update(bodySkin)) throw new Exception("No body surface");
        var cloth = new GarmentMeshConstraints(closed, ids, mobility, cut.First, cut.Controls);
        var seam = cut.Controls.Where(c => c.Side != 0).Select(c => c.Center.Y).ToArray();
        float time = 0, jitter = 0;
        Matrix4x4[] Draw(float dt)
        {
            time += dt;
            Array.Fill(cloth.Skin, Matrix4x4.Identity);
            cloth.OpenSeam(cut.Controls, time, seam.Max(), seam.Min(), width);
            cloth.Advance(dt, [], float.NegativeInfinity, surface);
            for (int i = 0; i < channels; i++)
            {
                var d = cloth.Correction[i];
                var turn = Matrix4x4.Identity;
                if (i >= cut.First)
                {
                    d *= 3;
                    if (d.Length() > .16f) d = Vector3.Normalize(d) * .16f;
                    d += cloth.OpeningOffset[i];
                    var (center, angle) = cloth.Patch(i);
                    if (angle.Length() > 1e-5f)
                        turn = Matrix4x4.CreateTranslation(-center) * Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(angle), angle.Length()) * Matrix4x4.CreateTranslation(center);
                }
                cloth.Skin[i] = turn * Matrix4x4.CreateTranslation(d);
            }
            cloth.CheckSeams(surface);
            for (int i = cut.First; i < channels; i++) cloth.Skin[i].Translation += cloth.SeamCorrection[i];
            return (Matrix4x4[])cloth.Skin.Clone();
        }
        Matrix4x4[] skin = [];
        for (int frame = 0; frame < 180; frame++)
        {
            var next = Draw(frame % 3 == 0 ? .010f : frame % 3 == 1 ? .0167f : .0233f);
            if (frame >= 120)
                for (int i = cut.First; i < channels; i++) jitter = Math.Max(jitter, Vector3.Distance(skin[i].Translation, next[i].Translation) * 64 / 255 * 1000);
            skin = next;
        }
        if (cloth.SeamProgress != 1) throw new Exception("Tear did not complete");
        var (open, _) = Decode(torn, skin);
        if (open.Any(v => !float.IsFinite(v.WorldPosition.LengthSquared()))) throw new Exception("Non-finite tear");
        int SideOf(int v) => closed[v].Influences.Where(w => w.BoneIndex >= cut.First).Select(w => Math.Sign(cut.Controls[w.BoneIndex - cut.First].Side)).FirstOrDefault();
        var used = ids.Distinct().ToArray();
        // Two copies of one point on opposite lips.
        var lips = used.Where(v => SideOf(v) != 0).GroupBy(v => closed[v].WorldPosition)
            .Where(g => g.Any(v => SideOf(v) > 0) && g.Any(v => SideOf(v) < 0)).ToArray();
        var gaps = lips.Select(g => Vector3.Distance(open[g.First(v => SideOf(v) > 0)].WorldPosition, open[g.First(v => SideOf(v) < 0)].WorldPosition) * 1000).Order().ToArray();
        if (gaps.Length == 0) return null;
        var stretch = new List<float>();
        float longest = 0;
        for (int t = 0; t + 2 < ids.Count; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = ids[t + k], b = ids[t + (k + 1) % 3];
                float rest = Vector3.Distance(closed[a].WorldPosition, closed[b].WorldPosition);
                float now = Vector3.Distance(open[a].WorldPosition, open[b].WorldPosition);
                if (rest > .004f) stretch.Add(now / rest);
                if (now > rest * 1.5f) longest = Math.Max(longest, now * 1000);
            }
        stretch.Sort();
        // Pushed into the body by opening: deeper than it was when closed.
        var depths = lips.SelectMany(g => g).Select(v =>
        {
            GarmentBodySurface.Plane plane = default;
            if (!surface.Contact(open[v].WorldPosition, ref plane, true)) return 0;
            return Math.Max(0, plane.Depth(open[v].WorldPosition) * 1000);
        }).ToArray();
        float Over(float ratio) => 100f * stretch.Count(x => x > ratio) / stretch.Count;
        return [gaps[gaps.Length / 2], gaps[^1], Over(1.5f), Over(3), longest, stretch[stretch.Count * 99 / 100], jitter,
            100f * depths.Count(x => x > 3) / depths.Length, depths.Max()];
    }
}
