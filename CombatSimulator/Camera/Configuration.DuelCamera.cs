// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator;

/// <summary>Duel camera settings (docs/DUEL_CAMERA.md): the mode itself, its framing and distance, and the automatic
/// death shot's options (docs/DEATH_SHOTS.md), which runs in this mode only.</summary>
public partial class Configuration
{
    /// <summary>Camera mode "Duel": a two-shot of the player and one opponent while a simulation runs. Exclusive with
    /// Follow bone (<see cref="EnableActiveCamera"/>) and Directed (<see cref="EnableDynamicCamera"/>); the Camera
    /// tab's mode dropdown keeps at most one of the three on.</summary>
    public bool EnableDuelCamera { get; set; } = false;

    /// <summary>How close the two-shot sits.</summary>
    public Camera.Duel.DuelFraming DuelCameraFraming { get; set; } = Camera.Duel.DuelFraming.Standard;

    /// <summary>"Distance": steps from the framing's own distance (0, the default: as before the setting existed).
    /// Below 0 closer, down to −<see cref="Camera.Duel.DuelCameraSolver.DistanceSteps"/>, where the player is framed
    /// from the top of the head to the bottom of the hips; above 0 further, a wheel notch's worth a step. The mouse
    /// wheel still adjusts on top of it for the session.</summary>
    public int DuelCameraDistance { get; set; } = 0;

    /// <summary>"Duel death shot": what the death shot frames and from how far and how low (the horizontal direction
    /// is the player's own). (Named apart from the Directed camera's own "Death shot" option, which is its death
    /// framing's angle.)</summary>
    public Camera.DeathShots.DeathShotProfile DuelDeathShot { get; set; } = Camera.DeathShots.DeathShotProfile.LowClose;

    /// <summary>"Death transition": how the camera goes from the fight to the death shot — at once (Default), at once
    /// but keeping the whole falling body in the picture until it rests (Focused; Focused (self) framed tighter on the
    /// body alone), or only once the death pose holds, the fight camera keeping the picture meanwhile (Delayed). The
    /// saved numbers: Default 0, Focused 1, Delayed 2, Focused (self) 3. Read at each death.</summary>
    public Camera.DeathShots.DeathShotTransition DuelDeathShotTransition { get; set; } = Camera.DeathShots.DeathShotTransition.Default;

    /// <summary>"Allow below ground": the low shots keep their from-below placement on a body on the ground, with the
    /// eye under it looking up through the one-sided ground — the look of the old Death Cam with camera collision
    /// off. Off: the eye never goes under the ground.</summary>
    public bool DuelDeathShotBelowGround { get; set; } = false;

    /// <summary>"When grabbed": how a body that is held up (Enemy Control's grab, a corpse being carried off) is
    /// framed.</summary>
    public Camera.DeathShots.DeathShotGrabbedFraming DuelDeathShotGrabbed { get; set; } = Camera.DeathShots.DeathShotGrabbedFraming.Level;

    /// <summary>The direction the player left the last death shot on: the azimuth of the eye about the body minus the
    /// body's facing at death, radians. The next death's shot turns to it. Null: nothing remembered (the shot stays
    /// where the camera is). Written by the death shot when the player turned the camera; "Forget angle" clears it.</summary>
    public float? DuelDeathShotAngle { get; set; }
}
