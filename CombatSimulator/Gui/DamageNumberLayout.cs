// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;

namespace CombatSimulator.Gui;

/// <summary>
/// Where a damage number goes on screen and how big it is (<see cref="DamageNumberOverlay"/>), kept apart from the
/// game so it can be checked offline (Tests/DamageNumberLayout).
///
/// Size: the number's own size, except that a principal number (one on or by the player: the duel's two sides)
/// shrinks to <see cref="CloseShrink"/> while the camera comes from <see cref="FarDistance"/> to
/// <see cref="CloseDistance"/> of it, and no number grows past a share of the screen's height
/// (<see cref="PrincipalMaxShare"/>, <see cref="OtherMaxShare"/>). A principal number therefore stays at least
/// min(<see cref="CloseShrink"/> × 5.2 / 2.1, <see cref="PrincipalMaxShare"/> / <see cref="OtherMaxShare"/>) ≈ 1.98×
/// any other number at the same age, at every distance and screen size.
///
/// Place: where the game projects it, unless that is off screen or behind the camera (a close camera puts the
/// head-top anchor above the frame): then it is slid into the screen near the actor, still rising over the top band.
/// A number whose actor is out of the frame altogether is not drawn, as before.
/// </summary>
public static class DamageNumberLayout
{
    /// <summary>Camera this far from the actor or more: the principal number keeps its own size.</summary>
    public const float FarDistance = 4f;
    /// <summary>Camera this near or nearer: the principal number is at <see cref="CloseShrink"/> of its size.</summary>
    public const float CloseDistance = 1.5f;
    public const float CloseShrink = 0.8f;
    /// <summary>Largest font size, as a share of the screen's height: principal numbers and the others.</summary>
    public const float PrincipalMaxShare = 0.22f;
    public const float OtherMaxShare = 0.11f;
    /// <summary>Gap kept from the screen's edges, as a share of its height.</summary>
    public const float EdgeShare = 0.03f;
    /// <summary>A number held at the top edge still rises this share of the screen's height over its life.</summary>
    public const float RiseShare = 0.08f;
    /// <summary>Pixels of sideways spread per unit of a number's drift (the overlay's old constant).</summary>
    public const float DriftPixels = 28f;

    /// <summary>A world point as the game projects it.</summary>
    public readonly record struct Projected(Vector2 Screen, bool InFront, bool InView);

    /// <summary>
    /// The font size of a number of natural size <paramref name="size"/> (font × scale × pop), with the camera
    /// <paramref name="cameraDistance"/> metres from it (infinity when unknown) on a screen
    /// <paramref name="screenHeight"/> pixels tall.
    /// </summary>
    public static float FontSize(float size, bool principal, float cameraDistance, float screenHeight)
    {
        if (principal)
            size *= Closeness(cameraDistance);
        if (screenHeight > 0f)
            size = MathF.Min(size, screenHeight * (principal ? PrincipalMaxShare : OtherMaxShare));
        return size;
    }

    /// <summary>1 from <see cref="FarDistance"/> out, <see cref="CloseShrink"/> at <see cref="CloseDistance"/> and in, linear between.</summary>
    public static float Closeness(float cameraDistance)
    {
        if (!float.IsFinite(cameraDistance) || cameraDistance >= FarDistance)
            return 1f;
        var u = Math.Clamp((cameraDistance - CloseDistance) / (FarDistance - CloseDistance), 0f, 1f);
        return CloseShrink + (1f - CloseShrink) * u;
    }

    /// <summary>
    /// Top-left of the number's text. <paramref name="number"/> is the projected float point (head plus rise),
    /// <paramref name="body"/> the actor's upper body, <paramref name="extent"/> the number's text size and
    /// <paramref name="labelHeight"/> how far a word over it reaches above its top (0 for none).
    /// <paramref name="rise"/> runs 0→1 over the number's life. The screen is <paramref name="screenOrigin"/> +
    /// <paramref name="screenSize"/>. False when the actor is out of the frame.
    /// </summary>
    public static bool Place(Projected number, Projected body, Vector2 extent, float labelHeight, float drift, float rise,
        Vector2 screenOrigin, Vector2 screenSize, out Vector2 topLeft)
    {
        topLeft = default;
        if (!(number.InFront && number.InView) && !(body.InFront && body.InView))
            return false;

        var margin = screenSize.Y * EdgeShare;
        var minX = screenOrigin.X + margin + extent.X / 2f;
        var maxX = screenOrigin.X + screenSize.X - margin - extent.X / 2f;
        var minY = screenOrigin.Y + margin + labelHeight + extent.Y / 2f;
        var maxY = screenOrigin.Y + screenSize.Y - margin - extent.Y / 2f;

        // The centre the game gives; behind the camera the head is above the frame, over the body.
        float cx, cy;
        if (number.InFront && Finite(number.Screen))
            (cx, cy) = (number.Screen.X, number.Screen.Y);
        else
            (cx, cy) = (body.Screen.X, float.NegativeInfinity);
        cx += drift * DriftPixels;

        // Held off the top edge by a band it rises through, so a pinned number still floats up.
        cy = MathF.Max(cy, minY + screenSize.Y * RiseShare * (1f - Math.Clamp(rise, 0f, 1f)));
        cy = maxY >= minY ? MathF.Min(cy, maxY) : (minY + maxY) / 2f;
        cx = maxX >= minX ? Math.Clamp(cx, minX, maxX) : screenOrigin.X + screenSize.X / 2f;
        topLeft = new Vector2(cx - extent.X / 2f, cy - extent.Y / 2f);
        return true;
    }

    private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
}
