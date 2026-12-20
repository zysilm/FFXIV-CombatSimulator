// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Numerics;
using AdvancedRagdoll.Attachment;

namespace CombatSimulator.Animation;

internal static class GarmentSlide
{
    // Every part in the two "stays on at" tables (KoStripTopHolds, KoStripLowerHolds), and nothing else.
    internal const int AllTopHolds =
        GarmentTether.TopWaist | GarmentTether.TopBelly | GarmentTether.TopChest | GarmentTether.TopCollar |
        GarmentTether.TopLeftUpperArm | GarmentTether.TopLeftForearm |
        GarmentTether.TopRightUpperArm | GarmentTether.TopRightForearm;
    internal const int AllLowerHolds =
        GarmentTether.LowerWaist | GarmentTether.LowerLeftThigh | GarmentTether.LowerLeftShin |
        GarmentTether.LowerRightThigh | GarmentTether.LowerRightShin;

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

    // What stays on the body, decided once when a top or a lower garment is queued: the ticked holds, or with
    // none ticked every hold, so the garment starts fully worn; GarmentRelease says when it comes off.
    public static (int Holds, bool NothingTicked) Holds(int ticked, int all) =>
        (ticked & all) == 0 ? (all, true) : (ticked & all, false);

    // Sample one shared route for all holds so the shoulders and waist do not diverge. The slide does not
    // run ahead of limit (the progress of a tear it has to wait for).
    public static Vector3 AlongBody(Vector3 start, Vector3 hip, Vector3 knee, Vector3 ankle,
        float pull, float dt, ref float progress, float limit = 1)
    {
        Vector3 end = ankle + (ankle - knee) * .55f;
        float first = Vector3.Distance(start, hip);
        float second = Vector3.Distance(hip, knee);
        float length = first + second + Vector3.Distance(knee, end);
        if (!float.IsFinite(length) || length < .001f) return default;
        float next = Math.Clamp(progress + dt * (.65f + .45f * Math.Clamp(pull, 0, 2)) / length, 0, 1);
        progress = Math.Max(progress, Math.Min(next, limit));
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

// A garment with nothing ticked plays the configured effects (Hold slip, Tearing) fully worn and comes off the
// body when all of them have finished. Read every frame from their live state; no duration is assumed.
internal sealed class GarmentRelease
{
    public enum State { Running, Finished, Broken }

    // A hold moving slower than this along the body has stopped (a level body stops it before its end) ...
    public const float StillSpeed = .005f;
    // ... once it has stayed so this long.
    public const float StillTime = .25f;
    // Nothing moves, yet an effect is unfinished (no route to the feet, a pose that cannot be read).
    public const float BrokenTime = 2;

    private float still, stuck, slide, tear;
    public float Elapsed { get; private set; }

    // Fixed without a tear plays nothing: slide off instead of vanishing.
    public static int Mode(int holdSlip, bool tears) => holdSlip == 0 && !tears ? 4 : holdSlip;

    // What the held segments did this frame (Loose, Slide and catch).
    public struct Slip()
    {
        public bool Ended = true, Readable = true;
        public float Speed;

        public void Add(Vector3 axis, float before, float after, float dt)
        {
            if (after >= 1) { Speed = Math.Max(Speed, Moved(before, after) / dt); return; }
            Ended = false;
            float length = axis.Length();
            if (float.IsFinite(length) && length >= .001f) Speed = Math.Max(Speed, Moved(before, after) / dt);
            else Readable = false;
        }

        // Advance's eased travel, at its longest.
        private static float Moved(float before, float after) => .16f * (after * (2 - after) - before * (2 - before));
    }

    // seam: how far the tear has opened (GarmentMeshConstraints.SeamProgress), null without one.
    public State Advance(int mode, float slideProgress, in Slip slip, float? seam, float dt)
    {
        Elapsed += dt;
        bool slips = mode is not (0 or 4), moving = slips && slip.Readable && slip.Speed > StillSpeed;
        still = slips && slip.Readable && !moving ? still + dt : 0;
        bool slipDone = mode == 0 || (mode == 4 ? slideProgress >= 1 : slip.Ended || still >= StillTime);
        float open = seam ?? 1;
        if (slipDone && open >= 1) return State.Finished;

        bool progress = moving || slideProgress > slide || open > tear;
        (slide, tear) = (slideProgress, open);
        stuck = progress ? 0 : stuck + dt;
        return stuck >= BrokenTime ? State.Broken : State.Running;
    }
}
