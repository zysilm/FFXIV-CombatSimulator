// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Numerics;

namespace CombatSimulator.Animation;

internal static class GarmentSlide
{
    // Store progress along the live limb, never a frozen world-space displacement.
    public static Vector3 Advance(Vector3 axis, int mode, float pull, float dt, ref float fraction, ref float speed)
    {
        float length = axis.Length();
        if (mode == 0 || !float.IsFinite(length) || length < .001f) return Vector3.Zero;
        float travel = Math.Min(length * .38f, .16f) * (mode == 1 ? .35f : 1f);
        float drive = Math.Max(0, -axis.Y / length - .08f);
        if (fraction == 0 && speed == 0 && pull > 0) speed = pull * 2.5f;
        // Damped motion with a one-way catch. Ease the last part to avoid a hard stop.
        float decay = MathF.Exp(-5f * dt);
        float terminal = drive * 2.8f;
        fraction = Math.Min(1, fraction + terminal * dt + (speed - terminal) * (1 - decay) / 5f);
        speed = terminal + (speed - terminal) * decay;
        return axis / length * (travel * fraction * (2 - fraction));
    }
}
