// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;

namespace CombatSimulator.Camera.DeathShots;

/// <summary>
/// The Duel Camera header's "Death transition": how the death shot takes the camera from the fight when the player
/// goes down (docs/DEATH_SHOTS.md §5.2, §5.3, §5.4). All take over at the moment of death, from the picture as it is,
/// and ease in to the same shot; Default and Follow differ in how the camera keeps up with a body that is still
/// falling, Zoom is Default's camera with the lens alone fitted to the body, Zoom follow is Follow's camera with the
/// same lens. The numbers are what is saved. 1, 2 and 3 were Focused, Delayed and Focused (self), removed on
/// 2026-12-06: a saved one reads as Default (<see cref="DeathShotTransitions.Of"/>), and they are not used again.
/// </summary>
public enum DeathShotTransition
{
    /// <summary>The shot's springs follow the body: a fast fall is answered a moment late.</summary>
    Default = 0,
    /// <summary>The same shot, but the camera (look-at point and eye alike) is carried with the body as it moves
    /// (<see cref="DeathShotInput.Follow"/>): the springs only ease the framing, not the body's own motion.</summary>
    Follow = 4,
    /// <summary>Default's camera exactly (eye and look-at point), with only the lens changed: it zooms so the body from
    /// the top of the head to the knees fills the picture (<see cref="DeathShotZoom"/>).</summary>
    Zoom = 5,
    /// <summary>Follow's camera exactly (eye and look-at point), with Zoom's lens fitted to it.</summary>
    ZoomFollow = 6,
}

public static class DeathShotTransitions
{
    /// <summary>The dropdown, in order.</summary>
    public static readonly DeathShotTransition[] Choices =
        { DeathShotTransition.Default, DeathShotTransition.Follow, DeathShotTransition.Zoom, DeathShotTransition.ZoomFollow };

    public static readonly string[] Labels = { "Default", "Follow", "Zoom", "Zoom follow" };

    /// <summary>A saved value as a transition: Follow, Zoom and Zoom follow are themselves; anything else (the removed
    /// 1, 2, 3 included) is Default.</summary>
    public static DeathShotTransition Of(DeathShotTransition saved) => saved switch
    {
        DeathShotTransition.Follow => DeathShotTransition.Follow,
        DeathShotTransition.Zoom => DeathShotTransition.Zoom,
        DeathShotTransition.ZoomFollow => DeathShotTransition.ZoomFollow,
        _ => DeathShotTransition.Default,
    };

    public static string Label(DeathShotTransition kind) => Labels[Array.IndexOf(Choices, Of(kind))];

    /// <summary>Whether the camera is carried with the body (<see cref="DeathShotInput.Follow"/>): Follow, Zoom follow.</summary>
    public static bool Follows(DeathShotTransition kind) => Of(kind) is DeathShotTransition.Follow or DeathShotTransition.ZoomFollow;

    /// <summary>Whether the lens is fitted to the body (<see cref="DeathShotZoom"/>): Zoom, Zoom follow.</summary>
    public static bool Zooms(DeathShotTransition kind) => Of(kind) is DeathShotTransition.Zoom or DeathShotTransition.ZoomFollow;
}
