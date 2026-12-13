// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Numerics;

namespace CombatSimulator.Animation;

internal static class GarmentSlide
{
    // Only permanently held segments have a fully prescribed pose. Slide off
    // needs live rigid bodies to carry the release velocity past the feet.
    public static bool CanFollowDirectly(int mode, int pinned, int count) =>
        mode is 0 or 1 or 2 && count > 0 && pinned == count;

    // A dropped piece reads the body it came off (the player's, an ally's, an enemy's) only while the
    // object now in that body's table slot is the same actor, with a draw object. liveAddress is zero
    // when the slot is empty.
    public static bool CanFollowSource(bool sessionAlive, nint source, uint sourceEntityId,
        nint liveAddress, uint liveEntityId, bool liveHasDrawObject) =>
        sessionAlive && source != 0 && liveAddress == source && liveEntityId == sourceEntityId && liveHasDrawObject;

    // Sample one shared route for all holds so the shoulders and waist do not diverge.
    public static Vector3 AlongBody(Vector3 start, Vector3 hip, Vector3 knee, Vector3 ankle,
        float pull, float dt, ref float progress)
    {
        Vector3 end = ankle + (ankle - knee) * .55f;
        float first = Vector3.Distance(start, hip);
        float second = Vector3.Distance(hip, knee);
        float length = first + second + Vector3.Distance(knee, end);
        if (!float.IsFinite(length) || length < .001f) return default;
        progress = Math.Clamp(progress + dt * (.65f + .45f * Math.Clamp(pull, 0, 2)) / length, 0, 1);
        float distance = length * progress;
        if (distance < first) return (hip - start) * (distance / first);
        if (distance < first + second) return Vector3.Lerp(hip, knee, (distance - first) / second) - start;
        if (progress >= 1 || length <= first + second) return end - start;
        return Vector3.Lerp(knee, end, (distance - first - second) / (length - first - second)) - start;
    }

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
