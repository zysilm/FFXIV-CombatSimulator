using System.Numerics;
using CombatSimulator.Animation;

// The release of a garment with nothing ticked, driven as DriveGarmentTetherPins and DriveCloth drive it: the real
// slip, slide, seam and release state, frame by frame.
internal static partial class Seams
{
    private static readonly GarmentRemesh.Control[] ReleaseControls =
        [new("a", "host", Vector3.UnitY * .5f, 1), new("b", "host", Vector3.UnitY * .2f, 1), new("c", "host", Vector3.Zero, -1), new("d", "host", Vector3.Zero)];

    private sealed class Worn(int holdSlip, bool tears, Vector3 axis, float pull, float tearSpeed, bool route = true)
    {
        private readonly GarmentMeshConstraints cloth = new([new(Vector3.Zero, [new(0, 1, Vector3.Zero)], 1)], [0, 0, 0],
            [.06f, 1, 1, 1, 1], 1, tears ? ReleaseControls : [ReleaseControls[3]]);
        // Held segments: along the axis, half as long, and one lying level.
        private readonly Vector3[] axes = [axis, axis * .5f, Vector3.UnitX * .3f];
        private readonly float[] fraction = new float[3], speed = new float[3];
        private readonly GarmentRelease release = new();
        private float tearTime, slide;
        public int Mode => GarmentRelease.Mode(holdSlip, cloth.SeamProgress != null);
        public float Slide => slide;
        public float? Seam => cloth.SeamProgress;
        public float Elapsed => release.Elapsed;
        public bool SeamOpen => !tears || ReleaseControls.All(c => c.Side == 0 || GarmentRemesh.OpeningFraction(c, tearTime, .5f, 0) == 1);
        public Vector3[] Offsets = new Vector3[3];
        public float StepSpeed;

        public GarmentRelease.State Frame(float dt)
        {
            var slip = new GarmentRelease.Slip();
            var seam = cloth.SeamProgress;
            float before = Offsets[0].Length(), slideBefore = slide;
            if (Mode == 4)
            {
                if (route) Offsets[0] = GarmentSlide.AlongBody(Vector3.UnitY * 1.5f, Vector3.UnitY * .9f, Vector3.UnitY * .5f,
                    Vector3.UnitY * .1f, pull, dt, ref slide, seam ?? 1);
                if (!(slide <= (seam ?? 1))) throw new Exception("slide ahead of the tear");
            }
            else if (Mode != 0)
                for (int i = 0; i < axes.Length; i++)
                {
                    float f = fraction[i];
                    Offsets[i] = GarmentSlide.Advance(axes[i], Mode, pull, dt, ref fraction[i], ref speed[i]);
                    slip.Add(axes[i], f, fraction[i], dt);
                }
            var state = release.Advance(Mode, slide, slip, seam, dt);
            if (state == GarmentRelease.State.Running)
            {
                StepSpeed = (Offsets[0].Length() - before) / dt;
                tearTime += dt * tearSpeed;
                Array.Fill(cloth.Skin, Matrix4x4.Identity);
                cloth.OpenSeam(tears ? ReleaseControls : [ReleaseControls[3]], tearTime, .5f, 0);
            }
            return state;
        }
    }

    internal static void ReleaseAfterEffects()
    {
        int cases = 0;
        foreach (int holdSlip in new[] { 0, 1, 2, 4 })
        foreach (float tearSpeed in new[] { 0, 1, .1f })     // no tear, the real one, one ten times slower
        foreach (float pull in new[] { 0, .5f, 1, 1.5f })
        foreach (var axis in new[] { -Vector3.UnitY * .5f, Vector3.UnitX * .5f, new(.5f, -.2f, 0), new(.5f, -.0425f, 0) }) // upright, level, sloped, barely driven
        foreach (float dt in new[] { 1f / 144, 1f / 60, 1f / 20 })
        {
            string name = $"slip {holdSlip} tear {tearSpeed} pull {pull} axis {axis} dt {dt:F3}";
            var worn = new Worn(holdSlip, tearSpeed > 0, axis, pull, tearSpeed);
            if (worn.Mode != (holdSlip == 0 && tearSpeed == 0 ? 4 : holdSlip)) throw new Exception($"{name}: Hold slip overridden");
            var state = GarmentRelease.State.Running;
            while (state == GarmentRelease.State.Running && worn.Elapsed < 60) state = worn.Frame(dt);
            if (state != GarmentRelease.State.Finished) throw new Exception($"{name}: {state} after {worn.Elapsed} s");
            if (!worn.SeamOpen) throw new Exception($"{name}: released with the seam closed");
            if (worn.Mode == 4 && worn.Slide != 1) throw new Exception($"{name}: released before the feet");
            if (worn.Mode == 4)
            {
                // Let go on the move: at the slide's own speed, or the slower one the tear allows.
                float path = 1.62f, expected = .65f + .45f * pull;
                if (tearSpeed > 0) expected = Math.Min(expected, path * tearSpeed / .72f);
                if (Math.Abs(worn.StepSpeed - expected) > expected * .1f) throw new Exception($"{name}: let go at {worn.StepSpeed} of {expected} m/s");
            }
            if (worn.Mode is 1 or 2 && axis.Y is 0 or -.5f)
            {
                // Nothing was cut short: left on, the holds would not have moved on.
                var at = (Vector3[])worn.Offsets.Clone();
                for (int i = 0; i < 600; i++) worn.Frame(dt);
                for (int i = 0; i < at.Length; i++)
                    if (Vector3.Distance(at[i], worn.Offsets[i]) > .002f) throw new Exception($"{name}: released while still slipping");
            }
            cases++;
        }
        if (cases != 576) throw new Exception($"{cases} cases");
    }

    internal static void ReleaseWhenBroken()
    {
        // No route to the feet, a hold whose bones cannot be read, a tear that is not being driven.
        foreach (var worn in new[] { new Worn(4, false, default, 1, 0, route: false), new Worn(2, false, new(float.NaN), 1, 0), new Worn(0, true, -Vector3.UnitY, 1, 0) })
        {
            var state = GarmentRelease.State.Running;
            while (state == GarmentRelease.State.Running && worn.Elapsed < 60) state = worn.Frame(1f / 60);
            if (state != GarmentRelease.State.Broken || worn.Elapsed is < GarmentRelease.BrokenTime or > 4) throw new Exception($"broken: {state} after {worn.Elapsed} s");
        }
    }
}
