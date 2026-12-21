// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.Camera.DeathShots;

/// <summary>
/// The death-shot dropdown (shots told apart by subject, distance, height and vertical placement only: the horizontal direction is
/// the player's), and the two framings of a body that is held up. The numbers are what is saved. The values no longer
/// in the dropdown keep theirs unused, so a saved choice of one of them is not read as something else: Auto 0 (dropped
/// with the automatic side choice: there is nothing left for it to decide), Face 2, Along the body 3, Overhead 4,
/// Ground profile 5, and the three that differed from the others only by direction: Hips up to the face 11, Low from
/// the feet 12, Low from behind 13; Level close 15 (no different enough from the others); Low on the face 10 (the
/// head alone, close) (<see cref="DeathShotProfiles.Migrate"/>).
/// </summary>
public enum DeathShotProfile
{
    /// <summary>The whole body fitted close, from below looking up (the former "Low three-quarter").</summary>
    LowClose = 1,
    /// <summary>The whole body, farther, low.</summary>
    LowFullBody = 14,

    /// <summary>The whole body fitted close, from above.</summary>
    HighClose = 16,
    /// <summary>The whole body from high above (not straight down).</summary>
    HighFullBody = 17,
    /// <summary>The whole body fitted close, low, its lowest point on the frame's bottom edge.</summary>
    GroundLineClose = 18,
    /// <summary>The whole body, low, its lowest point on the frame's bottom edge, the surroundings above.</summary>
    GroundLineFullBody = 19,
    /// <summary>A held-up body, camera level with it (not in the dropdown: "When grabbed").</summary>
    GrabbedLevel = 20,
    /// <summary>A held-up body, from slightly above.</summary>
    GrabbedAbove = 21,
    /// <summary>The whole body fitted close, from a little above.</summary>
    MidClose = 22,
    /// <summary>The whole body from a little above.</summary>
    MidFullBody = 23,
    /// <summary>The whole body fitted close, the eye half low: with the zoom, a telephoto head-to-knees picture.</summary>
    LowMidClose = 24,
    /// <summary>The whole body with room around it, the eye half low; the zoom keeps it head to feet.</summary>
    LowMidFullBody = 25,
}

/// <summary>The "When grabbed" dropdown.</summary>
public enum DeathShotGrabbedFraming
{
    Level = 0,
    SlightlyAbove = 1,
}

public static class DeathShotProfiles
{
    /// <summary>The dropdown, in order.</summary>
    public static readonly DeathShotProfile[] Choices =
    {
        DeathShotProfile.LowClose, DeathShotProfile.LowFullBody,
        DeathShotProfile.LowMidClose, DeathShotProfile.LowMidFullBody,
        DeathShotProfile.MidClose, DeathShotProfile.MidFullBody, DeathShotProfile.HighClose, DeathShotProfile.HighFullBody,
        DeathShotProfile.GroundLineClose, DeathShotProfile.GroundLineFullBody,
    };

    public static readonly string[] ChoiceLabels =
    {
        "Low close", "Low full body", "Low-mid close", "Low-mid full body", "Mid close", "Mid full body",
        "High close", "High full body", "Ground line close", "Ground line full body",
    };

    public static readonly string[] GrabbedLabels = { "Level", "Slightly above" };

    /// <summary>Whether a saved value is one of the dropdown's choices (a removed shot, or anything else, is not).</summary>
    public static bool IsChoice(DeathShotProfile profile) => Array.IndexOf(Choices, profile) >= 0;

    /// <summary>
    /// A saved value → a choice of the dropdown. Every removed shot goes to Low close: Low on the face (10) and Hips
    /// up to the face (11, which went to Low on the face while it was there), Low from the feet (12) and Low from
    /// behind (13), Auto (0) and everything else.
    /// </summary>
    public static DeathShotProfile Migrate(DeathShotProfile saved) => IsChoice(saved) ? saved : DeathShotProfile.LowClose;

    public static string Label(DeathShotProfile profile)
    {
        var i = Array.IndexOf(Choices, profile);
        return i >= 0 ? ChoiceLabels[i] : profile switch
        {
            DeathShotProfile.GrabbedLevel => "Grabbed, level",
            DeathShotProfile.GrabbedAbove => "Grabbed, slightly above",
            _ => profile.ToString(),
        };
    }
}

public enum ShotSubject
{
    /// <summary>Hips and chest (the old Death Cam's subject).</summary>
    HipsToChest,
    /// <summary>A body that is held up: sized on chest and head, aimed so the head is near the top of the frame.</summary>
    HeldBody,
    /// <summary>Every body point given, head top to feet.</summary>
    WholeBody,
}

/// <summary>What the death transitions Zoom / Zoom follow fit the lens to, from the top of the head down.</summary>
public enum ZoomSpan
{
    /// <summary>The head top and both knees, into <see cref="DeathShotZoom.SafeFrame"/> of the frame.</summary>
    HeadToKnees,
    /// <summary>The head top and both feet, into the shot's own <see cref="ShotRecipe.SafeFrame"/>: the room the shot
    /// keeps around the whole body is kept with the zoom as well.</summary>
    HeadToFeet,
    /// <summary>A held body (the framings of a grab), under Zoom follow (<see cref="DeathShotZoom.HeldToMidThigh"/>; under
    /// Zoom it reads as <see cref="HeadToKnees"/>): the head top and the middle of both thighs (halfway from each knee
    /// to the hips: what the held framing shows), into <see cref="DeathShotZoom.SafeFrame"/>; the lens widens on the
    /// quicker <see cref="DeathShotZoom.HeldWidenSmoothTime"/>. Its eye is at the
    /// upper body's distance (about 1.3–1.5 m), where the head top to the knees would need a lens wider than the widest
    /// (<see cref="DeathShotZoom.WidenLimit"/>): fitted to them, the lens sat on that cap and the knees, and with them
    /// the body as it swung, went out of the picture.</summary>
    HeadToMidThigh,
}

/// <summary>What the frame's vertical placement is solved from (the distance and the orbit are the subject's either way).</summary>
public enum ShotAnchor
{
    /// <summary>The subject's centre in the middle of the frame.</summary>
    Centre,
    /// <summary>The top of the head at <see cref="ShotRecipe.AnchorAt"/>.</summary>
    HeadTop,
    /// <summary>The subject's lowest point in the frame at <see cref="ShotRecipe.AnchorAt"/>.</summary>
    Lowest,
}

/// <summary>
/// One shot = subject + size + height. Lengths are for the reference body (a midlander); the solver scales them by
/// the body's size. Angles in radians. Every shot is a free orbit about its subject: the azimuth is the player's, the
/// elevation and the distance are the shot's; it pushes in slowly once the body rests.
/// </summary>
public sealed record ShotRecipe(
    DeathShotProfile Profile,
    ShotSubject Subject,
    /// <summary>Vertical field of view.</summary>
    float Fov,
    /// <summary>Height of world the frame spans at the subject, metres; 0 = as close as keeps the subject inside
    /// <see cref="SafeFrame"/>.</summary>
    float FrameHeight,
    /// <summary>How far toward the frame edge (1 = the edge) the subject's points may reach.</summary>
    float SafeFrame,
    /// <summary>Elevation of the eye about the look-at point: positive = above it, looking down.</summary>
    float Elevation,
    float MinDistance,
    float MaxDistance,
    /// <summary>The eye sits below the subject looking up: with "Allow below ground" it may go under the ground.</summary>
    bool Low = true,
    /// <summary>What sets the frame's vertical placement: the subject's centre in the middle, or one point at
    /// <see cref="AnchorAt"/>.</summary>
    ShotAnchor Anchor = ShotAnchor.Centre,
    /// <summary>Where the anchor sits up the frame: 0 = the bottom edge, 1 = the top edge.</summary>
    float AnchorAt = 0.5f,
    /// <summary>With <see cref="ShotAnchor.Lowest"/>: the part of the frame's height the subject may take (0 = <see cref="SafeFrame"/>).</summary>
    float AnchorSpan = 0f,
    /// <summary>The lowest the shot puts the eye above the ground under it, metres (0 = the solver's 10 cm clearance).
    /// On a body lying on the ground the elevation gives way to it, so the eye is not pressed down to the ground.</summary>
    float EyeFloor = 0f,
    /// <summary>What the death transitions Zoom / Zoom follow fit the lens to (<see cref="DeathShotZoom"/>).</summary>
    ZoomSpan ZoomSpan = ZoomSpan.HeadToKnees)
{
    public const float Deg = MathF.PI / 180f;

    /// <summary>The closes (Low, Mid, High, Ground line close) are shot the way Low-mid close is (2026-12-06): the
    /// whole body's distance (as far as keeps all of it in 0.85 of the frame; on a body lying on the ground about
    /// 1.9 m), each at its own height, and with Zoom / Zoom follow the lens fitted to the head top and the knees, which
    /// turns into a telephoto close-up as the player orbits toward the feet. Until then they framed hips to chest at
    /// 1.25 m (frame 0.80 m high).
    ///
    /// Low close: from below looking up 22° (the old Death Cam's height). On a body on the ground the eye cannot go
    /// below it, so the shot ends at ground level (unless "Allow below ground").</summary>
    public static readonly ShotRecipe LowClose = new(DeathShotProfile.LowClose, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: -22f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f);

    /// <summary>The whole body, head to feet, low (looking up 12°) on the same narrow lens, as far as it takes to
    /// keep all of it in the frame from where the player has put the camera. The full bodies (Low, Mid, High, Ground
    /// line full body) fit the zoom to the head top and the feet (<see cref="ZoomSpan.HeadToFeet"/>, 2026-12-06), so
    /// with Zoom / Zoom follow they stay whole-body shots where the closes turn into close-ups.</summary>
    public static readonly ShotRecipe LowFullBody = new(DeathShotProfile.LowFullBody, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: -12f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, ZoomSpan: ZoomSpan.HeadToFeet);

    /// <summary>The recipe that was "Low-mid full body" until 2026-12-06, renamed and kept number for number (its
    /// look suits a close shot): the whole body, as far as it takes to keep all of it in 0.85 of the frame,
    /// looking down 2°, the eye at least 0.38 m above the ground. On a body lying on the ground the whole body is
    /// fitted by the frame's width, so the shot ends close (about 1.9 m), the eye half low (the floor lifts it to about
    /// 9–13° above the look-at). With Zoom / Zoom follow, which fit the head top to the knees, this is a telephoto
    /// head-to-knees picture whose lens narrows (to 15°) as the player orbits toward the feet, where the head and the
    /// knees line up along the view. Not a low shot: "Allow below ground" does not apply.</summary>
    public static readonly ShotRecipe LowMidClose = new(DeathShotProfile.LowMidClose, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: 2f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false, EyeFloor: 0.38f);

    /// <summary>The whole body at Low-mid close's height (looking down 2°, the eye at least 0.38 m above the ground),
    /// farther: the body reaches 0.55 of the way to the frame edge (Low-mid close: 0.85), so a body lying on the ground is
    /// whole with room around it, about 2.7 m away (1.4 times Low-mid close's; 0.62 would be 1.27 times, 0.50 1.5 times
    /// and over 5 m on a standing body). With Zoom / Zoom follow the lens is fitted to the head top and the feet into
    /// that same 0.55 (<see cref="ZoomSpan.HeadToFeet"/>), so the zoom keeps the whole body and the room, and orbiting
    /// toward the feet does not turn it into a telephoto close-up. Not a low shot.</summary>
    public static readonly ShotRecipe LowMidFullBody = new(DeathShotProfile.LowMidFullBody, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.55f, Elevation: 2f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false, EyeFloor: 0.38f, ZoomSpan: ZoomSpan.HeadToFeet);

    /// <summary>A close (see Low close) looking down 16°. Not a low shot: "Allow below ground" does
    /// not apply (nor to the high and ground-line shots below).</summary>
    public static readonly ShotRecipe MidClose = new(DeathShotProfile.MidClose, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: 16f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false);

    /// <summary>The whole body looking down 25°, as far as it takes to keep all of it in the frame.</summary>
    public static readonly ShotRecipe MidFullBody = new(DeathShotProfile.MidFullBody, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: 25f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false, ZoomSpan: ZoomSpan.HeadToFeet);

    /// <summary>A close (see Low close) looking down 35°.</summary>
    public static readonly ShotRecipe HighClose = new(DeathShotProfile.HighClose, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: 35f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false);

    /// <summary>The whole body looking down 50° (not straight down: the frame keeps the world's up), as far as it
    /// takes to keep all of it in the frame.</summary>
    public static readonly ShotRecipe HighFullBody = new(DeathShotProfile.HighFullBody, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: 50f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false, ZoomSpan: ZoomSpan.HeadToFeet);

    /// <summary>A close (see Low close), low (looking up 14°), the frame raised so the body's lowest point sits on the
    /// bottom edge (4% above it), the body in the lower 70% of the frame and the rest showing what is above. The eye stays above
    /// the ground ("Allow below ground" does not apply: under the ground the bottom edge would be the ground's underside).</summary>
    public static readonly ShotRecipe GroundLineClose = new(DeathShotProfile.GroundLineClose, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: -14f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false, Anchor: ShotAnchor.Lowest, AnchorAt: 0.04f, AnchorSpan: 0.70f);

    /// <summary>The whole body, low (looking up 12°), its lowest point on the bottom edge (4% above it), the body in the
    /// lower 60% of the frame.</summary>
    public static readonly ShotRecipe GroundLineFullBody = new(DeathShotProfile.GroundLineFullBody, ShotSubject.WholeBody,
        Fov: 0.62f, FrameHeight: 0f, SafeFrame: 0.85f, Elevation: -12f * Deg,
        MinDistance: 1.2f, MaxDistance: 9f, Low: false, Anchor: ShotAnchor.Lowest, AnchorAt: 0.04f, AnchorSpan: 0.60f, ZoomSpan: ZoomSpan.HeadToFeet);

    /// <summary>A held-up body, camera level with it: the distance of the upper body (chest to head, frame 0.95 m
    /// high), aimed down so the top of the head sits <see cref="HeldHeadroom"/> below the frame's top edge and the
    /// frame runs on down the body as far as that distance shows.</summary>
    public static readonly ShotRecipe GrabbedLevel = new(DeathShotProfile.GrabbedLevel, ShotSubject.HeldBody,
        Fov: 0.62f, FrameHeight: 0.95f, SafeFrame: 0.80f, Elevation: 0f,
        MinDistance: 1.0f, MaxDistance: 4f, Low: false, Anchor: ShotAnchor.HeadTop, AnchorAt: 1f - HeldHeadroom, ZoomSpan: ZoomSpan.HeadToMidThigh);

    /// <summary>The same, looking down 17°.</summary>
    public static readonly ShotRecipe GrabbedAbove = new(DeathShotProfile.GrabbedAbove, ShotSubject.HeldBody,
        Fov: 0.62f, FrameHeight: 0.95f, SafeFrame: 0.80f, Elevation: 17f * Deg,
        MinDistance: 1.0f, MaxDistance: 4f, Low: false, Anchor: ShotAnchor.HeadTop, AnchorAt: 1f - HeldHeadroom, ZoomSpan: ZoomSpan.HeadToMidThigh);

    /// <summary>A held body: the room above the top of the head, as a fraction of the frame's height.</summary>
    public const float HeldHeadroom = 0.09f;

    public static ShotRecipe Of(DeathShotProfile profile) => profile switch
    {
        DeathShotProfile.LowFullBody => LowFullBody,
        DeathShotProfile.LowMidClose => LowMidClose,
        DeathShotProfile.LowMidFullBody => LowMidFullBody,
        DeathShotProfile.MidClose => MidClose,
        DeathShotProfile.MidFullBody => MidFullBody,
        DeathShotProfile.HighClose => HighClose,
        DeathShotProfile.HighFullBody => HighFullBody,
        DeathShotProfile.GroundLineClose => GroundLineClose,
        DeathShotProfile.GroundLineFullBody => GroundLineFullBody,
        DeathShotProfile.GrabbedLevel => GrabbedLevel,
        DeathShotProfile.GrabbedAbove => GrabbedAbove,
        _ => LowClose,
    };

    public static ShotRecipe Of(DeathShotGrabbedFraming framing) =>
        framing == DeathShotGrabbedFraming.SlightlyAbove ? GrabbedAbove : GrabbedLevel;

    public const float PushInAmount = 0.12f;
    public const float PushInSeconds = 8f;
}
