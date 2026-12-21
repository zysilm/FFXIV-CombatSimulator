// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Camera.Cutscene;
using CombatSimulator.Camera.DeathShots;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using GameCameraManager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager;

namespace CombatSimulator.Camera;

/// <summary>What a death shot is asked for on a frame one is wanted.</summary>
public readonly record struct DeathShotRequest(
    /// <summary>The body to frame: the player's (the first version frames the body only).</summary>
    nint Subject,
    DeathShotProfile Profile,
    /// <summary>A ragdoll is still to be armed for this body (the player between the killing blow and the death
    /// animation).</summary>
    bool RagdollToCome);

/// <summary>
/// The automatic death shot in the game: runs <see cref="DeathShotSolver"/> on the fallen body
/// every frame and hands its eye and look-at point to the game.
///
/// Positions: the animated bones (<see cref="BoneTransformService"/>) until the body's ragdoll says its physics has
/// started, the ragdoll's rigid bodies from then on. The solver is told which of the two produced the frame, and on
/// the frame of the change it also gets the bones of that same frame, so the difference between the two sources is
/// absorbed instead of shown. The world it asks about is the game's collision (<see cref="CameraCollisionWorld"/>).
///
/// Camera: owner <see cref="CameraOwner.DynamicDeath"/> in the coordinator (the FoV, through the measured ratio of the
/// game's FoV field to the lens it renders; the game's zoom held where it was), and the pose through the same
/// SetCameraLookAt hand-over the cutscene shots use (<see cref="OverridePose"/>). A cutscene shot (owner 60) wins: while
/// one plays this shot waits, and starts again from the camera the cutscene left. The solver's pose is written as
/// it is (it eases every change itself); nothing here blends except the 0.3 s back to the game's camera when the
/// player is revived.
///
/// The horizontal direction is the player's: the shot starts on the azimuth the camera has and stays there; what
/// the player turns the game camera left or right (mouse, stick: the change of the game camera's own yaw, which only
/// the player's hand moves while this owns the camera) is the shot's orbit, one to one. Nothing here or in the solver
/// picks a side. The wheel is the shot's size; the pitch is the shot's.
///
/// Directed and Duel share the same automatic death shot. While Enemy Control's grab holds
/// the body (a carried corpse included) the solver is told, and frames it as a held body ("When grabbed").
///
/// The "Death transition" setting is read once per death: Default and Follow both
/// take over at the moment of death and ease in to the same shot; with Follow the solver also carries the camera with
/// the body as it moves (<see cref="DeathShotInput.Follow"/>), so a fast fall is not answered late (nor a grab that
/// lifts or drags the body).
/// Zoom hands the game Default's eye unchanged and changes the lens (<see cref="DeathShotZoom"/>): it
/// fits the body from the top of the head to the knees (to the feet on a shot that asks for it; a held body to the
/// middle of the thighs); on a close it also
/// turns the view from that eye onto the head-to-knees span. Zoom follow is the same on Follow's pose.
/// </summary>
public sealed unsafe class DeathShotDirector : IDisposable
{
    public const float BlendOutSeconds = 0.3f;
    /// <summary>Overridden camera updates checked (once per shot) against the scene camera the game ended with.</summary>
    private const int CheckFrames = 60;
    /// <summary>The camera writes stop when the director has not been advanced for this long.</summary>
    private const long TickStallMs = 500;
    private const long SummaryMs = 5000;
    /// <summary>A change of the game camera's yaw larger than this in one frame is not the player's hand.</summary>
    private const float MaxYawStep = 1.0f;
    /// <summary>One wheel notch changes the shot size by about 10 %.</summary>
    private const float WheelStep = 0.10f;
    /// <summary>Frames without a readable body before the shot gives up.</summary>
    private const int MaxUnreadableFrames = 120;

    /// <summary>The seven points of the body frame, then the rest of the body for whole-body framing: the same bones,
    /// in the same order, as the offline trajectories (Tests/RagdollReplay/TrajectoryExport).</summary>
    public static readonly string[] Bones =
    {
        "j_kosi", "j_sebo_c", "j_kao", "j_sako_l", "j_sako_r", "j_asi_d_l", "j_asi_d_r",
        "j_sebo_a", "j_sebo_b", "j_kubi",
        "j_ude_a_l", "j_ude_a_r", "j_ude_b_l", "j_ude_b_r", "j_te_l", "j_te_r",
        "j_asi_a_l", "j_asi_a_r", "j_asi_b_l", "j_asi_b_r", "j_asi_c_l", "j_asi_c_r",
    };
    private const int CoreBones = 7;
    /// <summary>The knees among <see cref="Bones"/>, for the death transitions Zoom and Zoom follow (<see cref="DeathShotZoom"/>).</summary>
    private static readonly int[] KneeBones = { Array.IndexOf(Bones, DeathShotZoom.KneeBones[0]), Array.IndexOf(Bones, DeathShotZoom.KneeBones[1]) };

    private static string Label(DeathShotProfile profile) => DeathShotProfiles.Label(profile);

    private enum State { Idle, Waiting, Running, BlendOut }

    private readonly IDeathShotSettings config;
    private readonly CameraModeCoordinator coordinator;
    private readonly BoneTransformService bones;
    private readonly Func<nint, Ragdoll?> ragdollFor;
    private readonly Simulation.CombatEngine combatEngine;
    /// <summary>Enemy Control's grab holds the player's body now (the plugin's one way of catching it: a corpse being
    /// carried off goes through it too).</summary>
    private readonly Func<bool> bodyGrabbed;
    private readonly Func<bool> sceneActive;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IPluginLog log;
    private readonly CameraCollisionWorld world = new();
    private readonly DeathShotSolver solver;
    /// <summary>The death transitions Zoom / Zoom follow: Default's / Follow's camera with the lens fitted to the head
    /// top and the knees.</summary>
    private readonly DeathShotZoom zoom = new();

    /// <summary>True while a cutscene shot holds the camera (not while it blends out): the death shot waits.</summary>
    public Func<bool>? CutsceneOwnsCamera { get; set; }

    /// <summary>The shot also runs over the user's Active Camera (it then does not ask EnableDeathCamera).</summary>
    public Func<bool>? AllowOverActiveCamera { get; set; }

    // ---- shot state ----
    private State state = State.Idle;
    private bool ranThisFrame;
    private bool failed;
    private nint subject;
    private DeathShotProfile profile;
    private float shotTime;
    private bool resumed;
    private string status = "off";
    private int statusKey = -1;
    private DeathShotRequest lastRequest;
    private bool haveRequest;
    private string? beginFailure;

    // positions
    private readonly Vector3[] boneNow = new Vector3[Bones.Length];
    private readonly Vector3[] bodyNow = new Vector3[Bones.Length];
    private readonly bool[] boneKnown = new bool[Bones.Length];
    private readonly int[] boneIndex = new int[Bones.Length];
    private nint indexedSkeleton;
    private int indexedBoneCount;
    private readonly Vector3[] extra = new Vector3[Bones.Length - CoreBones];
    private readonly Vector3[] extraBones = new Vector3[Bones.Length - CoreBones];
    private bool lastPhysics, hadFrame;
    private int unreadable;
    private float bodyScale;

    // camera
    private Vector3 poseEye, poseLook;
    private float poseFov;
    private bool havePose;
    private float fovRatio = 1f;
    private float aspect = 16f / 9f;
    private float heldDistance, heldDirV;
    private bool haveHeldDistance, haveHeldDirV;

    // the player's hand
    private float userYaw, userSize = 1f, lastDirH, pendingWheel;
    private bool haveDirH;

    // The remembered direction (config.DuelDeathShotAngle): the shot's azimuth relative to the body's facing at
    // death. Of this death: the facing (the character's root yaw when its shot first started), the shot's angle
    // from it as last seen (kept here every frame, so it is there to store whenever and however the shot ends),
    // whether the player turned the camera, whether a stored angle was used, and what the player turned while the
    // body was held (left out of what is stored).
    private float deathFacing, shotAngle, grabYaw, turnedTotal;
    private bool haveDeathFacing, haveShotAngle, usedRemembered;
    /// <summary>The player has turned the camera when they have turned it this far in all.</summary>
    private const float TurnedAtAll = 2f * MathF.PI / 180f;

    // The transition from the fight to the shot ("Death transition", config.DuelDeathShotTransition): read when this
    // death's shot first starts and kept for the death (a shot that starts again after a cutscene keeps it).
    private DeathShotTransition transition;
    private bool transitionChosen;
    // the transition's log: how far the look-at trails the shot while the body moves (per second with Follow and Zoom
    // follow; a summary for each when the body comes to rest)
    private int lagFrames, secondFrames;
    private float lagSum, lagMost, secondLagMost, secondLagSum, secondEyeLagMost, secondCarried;
    private bool lagReported;
    private long nextLagLogAt;
    private const long LagLogMs = 1000;
    // Zoom's and Zoom follow's lines: the start line waits for the first frame; per second, the narrowest and widest lens handed out and
    // the head top to the knees as a part of the frame's height (mean over the frames it could be measured)
    private bool zoomStartPending;
    private float secondLensLeast, secondLensMost, secondSpanSum;
    private int secondSpanFrames;

    // blend back to the game's camera
    private float blendOutTime;

    // hand-over bookkeeping
    private long lastAdvanceAt;
    private int updatesSinceAdvance;
    private bool wroteThisUpdate, supersededThisUpdate, loggedOverrideError;
    private int overrideCount, checkCount;
    private float checkEye, checkLook, checkFov;

    // log state
    private bool lastSettled, lastPulled, lastExpect;
    private int lastPops;
    private bool lastGrabbed;
    private bool deathAnimationStarted;
    private DeathShotOutput last;
    private Vector3 lastOutEye, lastOutDir;
    private bool haveLastOut;
    private long nextSummaryAt;
    private float windowEyeSpeed, windowViewRate, windowYaw;
    private int windowFrames, windowRays, windowRaysMax, skippedFrames;

    public DeathShotDirector(
        IDeathShotSettings config,
        CameraModeCoordinator coordinator,
        Simulation.CombatEngine combatEngine,
        BoneTransformService bones,
        Func<nint, Ragdoll?> ragdollFor,
        Func<bool> bodyGrabbed,
        Func<bool> sceneActive,
        ICondition condition,
        IClientState clientState,
        IPluginLog log)
    {
        this.config = config;
        this.coordinator = coordinator;
        this.combatEngine = combatEngine;
        this.bones = bones;
        this.ragdollFor = ragdollFor;
        this.bodyGrabbed = bodyGrabbed;
        this.sceneActive = sceneActive;
        this.condition = condition;
        this.clientState = clientState;
        this.log = log;
        solver = new DeathShotSolver(world);
    }

    /// <summary>A shot is writing the camera (or blending back from one): models near the eye are kept drawn.</summary>
    public bool IsRunning => state is State.Running or State.BlendOut;

    /// <summary>One line for the Camera tab.</summary>
    public string Status => status;

    /// <summary>Raw mouse wheel from the plugin's draw pass (the game's zoom is held during the shot).</summary>
    public void NotifyMouseWheel(float wheel)
    {
        if (state == State.Running && wheel != 0f && float.IsFinite(wheel))
            pendingWheel += wheel;
    }

    // ------------------------------------------------------------------
    // Per frame
    // ------------------------------------------------------------------

    private bool OverActiveCamera => config.EnableActiveCamera && AllowOverActiveCamera?.Invoke() == true;

    private bool DeathCameraEnabled => config.EnableActiveCamera ? OverActiveCamera
        : config.EnableDeathCamera && (config.EnableDynamicCamera || config.EnableDuelCamera);

    /// <summary>The Active Camera makes way now (CameraModeCoordinator.ActiveCameraStepsAside): a shot runs or blends
    /// out over it. Never in a scene, whose own camera must not be let through by it.</summary>
    public bool ActiveCameraStepsAside => IsRunning && OverActiveCamera && !sceneActive();

    /// <summary>CombatEvents.BeforePlayerDeath: the player's death animation starts now, and with it the ragdoll is
    /// armed (when ragdolls are on). Until then a shot that already runs (the player has been down since the killing
    /// blow; deaths resolve on a delay) knows a ragdoll is still to come.</summary>
    public void OnDeathAnimation() => deathAnimationStarted = true;

    /// <summary>
    /// Stores the direction the player left this death's shot on (relative to the facing at death), so the next
    /// death's shot turns to it. Called at the top of every <see cref="Stop"/>, whatever state the shot is in, with
    /// values kept up to date while it ran. Stored on the ordinary ends: the simulation is reset or restarted
    /// ("simulation reset"), stopped ("no simulation"), the player is revived, the camera mode is changed, a scene
    /// takes the camera, the plugin unloads, the shot is no longer asked for. Not stored, and forgotten for this
    /// death, where the view may be garbage: zone change, logout, an error, a stalled tick, an unreadable body, no
    /// player. Where the game takes the camera for a while (its own cutscene, group pose) nothing is stored yet and
    /// the death's angle is kept for when the shot comes back.
    /// Only when the player turned the camera during the shot, or a stored angle was in use.
    /// </summary>
    private void RememberAngle(string reason)
    {
        if (!haveDeathFacing && !haveShotAngle) return;
        var store = reason is "simulation reset" or "no simulation" or "revived" or "death camera disabled" or "a scene has the camera"
            or "no longer wanted" or "unloaded" or "stopped";
        var discard = reason is "zone change" or "logged out" or "error" or "tick stalled" or "the body cannot be read" or "no player";
        if (!store && !discard) return;
        if (store && haveShotAngle && float.IsFinite(shotAngle))
        {
            var turned = turnedTotal > TurnedAtAll;
            var before = config.DuelDeathShotAngle;
            if (turned || usedRemembered && before.HasValue)
            {
                if (before is not { } old || MathF.Abs(DeathShotMath.AngleDelta(old, shotAngle)) > 0.002f)
                {
                    config.DuelDeathShotAngle = shotAngle;
                    config.Save();
                }
                log.Info($"DeathShot: remembered {Degrees(shotAngle):+0;-0}° from the facing at death ({reason}; " +
                         $"{(before is { } was ? $"was {Degrees(was):+0;-0}°" : "nothing was remembered before")}" +
                         $"{(MathF.Abs(grabYaw) > TurnedAtAll ? $"; {Degrees(grabYaw):+0;-0}° turned while the body was held is left out" : "")}).");
            }
            else
            {
                log.Info($"DeathShot: no angle remembered ({reason}) — the camera was not turned during the shot.");
            }
        }
        else if (discard && turnedTotal > TurnedAtAll)
        {
            log.Info($"DeathShot: the angle of this death is not remembered ({reason}).");
        }
        haveDeathFacing = haveShotAngle = usedRemembered = false;
        grabYaw = turnedTotal = 0f;
    }

    /// <summary>The Death Camera header's "Forget angle": the next death shot stays where the camera is again.</summary>
    public void ForgetAngle()
    {
        config.DuelDeathShotAngle = null;
        config.Save();
        usedRemembered = false;
        turnedTotal = 0f;
        log.Info("DeathShot: the remembered angle is forgotten.");
    }

    /// <summary>CombatEvents.SimulationReset: everyone is put back; the shot ends at once.</summary>
    public void OnSimulationReset() => Stop("simulation reset");

    /// <summary>
    /// Every framework tick (before the coordinator applies): where <see cref="DeathCameraEnabled"/>, with a simulation running and the player
    /// down, the death shot runs; a player back on their feet gets the camera back over 0.3 s; anything else ends it
    /// at once.
    /// </summary>
    public void Tick(float dt)
    {
        var alive = !combatEngine.IsActive || combatEngine.State.PlayerState.IsAlive;
        if (alive)
        {
            deathAnimationStarted = false;
            // The next death reads its transition again.
            transitionChosen = false;
        }
        Advance(dt);
        if (!DeathCameraEnabled || !combatEngine.IsActive || sceneActive())
        {
            if (state is State.Running or State.Waiting) Stop(!DeathCameraEnabled ? "death camera disabled" : !combatEngine.IsActive ? "no simulation" : "a scene has the camera");
            failed = false;
            return;
        }
        if (alive)
        {
            if (state is State.Running or State.Waiting) Stop("revived", blend: true);
            else RememberAngle("revived"); // (a death whose shot had already given way to the game's own cutscene)
            failed = false;
            return;
        }
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
        {
            if (state is State.Running or State.Waiting) Stop("no player");
            return;
        }
        Run(dt, new DeathShotRequest(player.Address, config.DuelDeathShot, RagdollToCome: !deathAnimationStarted));
    }

    /// <summary>Before <see cref="Run"/>: the blend back to the game's camera, and the end of a shot nobody asked
    /// for on the frame before.</summary>
    private void Advance(float dt)
    {
        lastAdvanceAt = Environment.TickCount64;
        updatesSinceAdvance = 0;
        // ranThisFrame still holds the frame before this one.
        if (state is State.Running or State.Waiting && !ranThisFrame)
            Stop("no longer wanted");
        ranThisFrame = false;
        if (state == State.BlendOut)
        {
            blendOutTime += dt;
            if (blendOutTime >= BlendOutSeconds)
            {
                EndBlendOut();
                return;
            }
            // The lens goes back with the pose: from the shot's to the game's own (what the coordinator restores
            // when the request is released at the end), instead of snapping on the first frame.
            float? field = null;
            if (CutsceneView.GameFovFor(poseFov, fovRatio) is { } shot && coordinator.SavedFov is { } own && float.IsFinite(own))
                field = shot + (own - shot) * CutPose.Ease(blendOutTime / BlendOutSeconds);
            coordinator.Submit(CameraOwner.DynamicDeath, new CameraRequest
            {
                Fov = field,
                Distance = haveHeldDistance ? heldDistance : null,
                DirV = haveHeldDirV ? heldDirV : null,
            });
        }
    }

    private void EndBlendOut()
    {
        coordinator.Release(CameraOwner.DynamicDeath);
        state = State.Idle;
        havePose = false;
        haveHeldDistance = haveHeldDirV = false;
        SetStatus(-1, "off");
    }

    private void SetStatus(int key, string text)
    {
        statusKey = key;
        status = text;
    }

    /// <summary>A death shot is wanted this frame: start one (from the camera as it is), or carry on.</summary>
    private void Run(float dt, in DeathShotRequest request)
    {
        ranThisFrame = true;
        lastRequest = request;
        haveRequest = true;
        if (failed)
            return;
        try
        {
            RunCore(dt, in request);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "DeathShot: frame failed; the shot ends and the camera goes back to the game.");
            Stop("error");
            failed = true;
            SetStatus(-2, "death shot stopped after an error (see the log)");
        }
    }

    /// <summary>
    /// A cutscene shot starts blending out (CutsceneShotDirector.HandingBack, inside its tick, before the coordinator
    /// applies): a waiting death shot starts now, from the camera the cutscene last rendered, and asks for its lens in
    /// this same frame. Otherwise the coordinator would restore the game's own FoV for the one frame between the two.
    /// </summary>
    public void ResumeNow()
    {
        if (state != State.Waiting || !haveRequest || failed) return;
        try
        {
            if (GameOwnsCamera() != null) return;
            var camMgr = GameCameraManager.Instance();
            if (camMgr == null || camMgr->Camera == null) return;
            var request = lastRequest;
            if (Begin(camMgr->Camera, in request, true))
                Step(camMgr->Camera, 0f, in request);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "DeathShot: could not take the camera back from the cutscene shot; the shot ends.");
            Stop("error");
            failed = true;
        }
    }

    private void RunCore(float dt, in DeathShotRequest request)
    {
        // The game's own cutscene or group pose takes the camera: let go at once, and do not start under it.
        if (GameOwnsCamera() is { } gameReason)
        {
            if (state != State.Idle) Stop(gameReason);
            if (statusKey != -3) SetStatus(-3, "death shot waits — " + gameReason);
            return;
        }

        var camMgr = GameCameraManager.Instance();
        if (camMgr == null || camMgr->Camera == null)
        {
            CannotBegin("no game camera");
            return;
        }
        var game = camMgr->Camera;

        // A cutscene shot (or anything else above the death shot) has the camera: wait, and start again from the
        // camera it leaves.
        var above = CutsceneOwnsCamera?.Invoke() == true ? CameraOwner.CutsceneShot : coordinator.CurrentOwner;
        // The Active Camera has it until the shot runs, and makes way then.
        if (above > CameraOwner.DynamicDeath && !(above == CameraOwner.UserActiveCam && OverActiveCamera))
        {
            if (state != State.Waiting)
            {
                if (state == State.Running)
                    log.Info($"DeathShot: waits at {shotTime:0.0} s — {above} has the camera.");
                else
                    log.Info($"DeathShot: armed, waiting — {above} has the camera.");
                coordinator.Release(CameraOwner.DynamicDeath);
                resumed = state == State.Running || resumed;
                state = State.Waiting;
                havePose = false;
                SetStatus(-4, $"death shot waits — {above} has the camera");
            }
            return;
        }

        if (state != State.Running)
        {
            var wasWaiting = state == State.Waiting;
            if (!Begin(game, in request, wasWaiting))
                return;
        }

        Step(game, dt, in request);
    }

    /// <summary>Why the game's own camera work is on (its cutscene, group pose), or null.</summary>
    private string? GameOwnsCamera()
    {
        if (condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.WatchingCutscene78])
            return "the game's cutscene took the camera";
        if (clientState.IsGPosing)
            return "group pose took the camera";
        return null;
    }

    /// <summary>A shot that cannot start says why, once per reason and death (it keeps trying every frame).</summary>
    private bool CannotBegin(string reason)
    {
        if (beginFailure == reason) return false;
        beginFailure = reason;
        log.Info($"DeathShot: cannot start yet — {reason}; trying again every frame.");
        SetStatus(-5, "death shot cannot start — " + reason);
        return false;
    }

    /// <summary>Starts the solver from the camera as the game last rendered it, and measures how the game's FoV field
    /// maps to the lens it renders.</summary>
    private bool Begin(FFXIVClientStructs.FFXIV.Client.Game.Camera* game, in DeathShotRequest request, bool afterWaiting)
    {
        var sc = &game->CameraBase.SceneCamera;
        var rc = sc->RenderCamera;
        if (rc == null) return CannotBegin("no render camera");
        var projection = ToNumerics(rc->ProjectionMatrix);
        var rendered = CutsceneView.VerticalFovOf(projection);
        if (CutsceneView.FovRatio(rendered, game->FoV) is not { } ratio)
            return CannotBegin("the lens cannot be measured (projection or FoV field unusable)");
        var eye = new Vector3(sc->Position.X, sc->Position.Y, sc->Position.Z);
        var look = new Vector3(sc->LookAtVector.X, sc->LookAtVector.Y, sc->LookAtVector.Z);
        if (!CutsceneView.CanHandOver(eye, look))
            return CannotBegin("the game camera's eye and look-at point are less than 0.1 m apart (first person?) or not finite");
        var body = request.Subject;
        Array.Clear(boneKnown);
        indexedSkeleton = nint.Zero;
        if (!ReadBones(body) && !ReadBodies(ragdollFor(body)))
            return CannotBegin("the body's bones cannot be read (model being redrawn, or not a humanoid skeleton)");
        beginFailure = null;

        fovRatio = ratio;
        if (MathF.Abs(projection.M11) > 1e-6f)
            aspect = MathF.Abs(projection.M22 / projection.M11);

        subject = body;
        profile = request.Profile;
        // Body size from the animated bones' spine, whichever source the first frame uses: the rigid-body centres
        // sit elsewhere along the spine, and the recipes' lengths were set against the bones.
        bodyScale = 0f;
        if (boneKnown[0] && boneKnown[1] && boneKnown[2])
        {
            var spine = Vector3.Distance(boneNow[1], boneNow[0]) + Vector3.Distance(boneNow[2], boneNow[1]);
            var s = spine / DeathShotSolver.ReferenceSpine;
            if (float.IsFinite(s) && s > 0.2f) bodyScale = Math.Clamp(s, 0.4f, 4f);
        }

        // The direction the player left the last death's shot on, from this body's facing (its root yaw now, at
        // death: the death animation plays from it, so the same angle gives the same picture). A shot that comes
        // back within one death (after a cutscene shot) returns to where it was.
        if (!haveDeathFacing)
        {
            deathFacing = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)body)->Rotation;
            haveDeathFacing = float.IsFinite(deathFacing);
        }
        float? recall = null;
        if (haveDeathFacing && (haveShotAngle ? shotAngle : config.DuelDeathShotAngle) is { } angle && float.IsFinite(angle))
        {
            recall = DeathShotMath.WrapAngle(deathFacing + angle);
            usedRemembered |= !haveShotAngle;
            shotAngle = angle;
            haveShotAngle = true;
        }
        grabYaw = 0f;
        // The death transition: read once per death (a shot that starts again after a cutscene keeps it).
        if (!transitionChosen)
        {
            transition = DeathShotTransitions.Of(config.DuelDeathShotTransition);
            transitionChosen = true;
            // (Zoom's and Zoom follow's line waits for the first frame: it says what lens the body asks for.)
            zoomStartPending = DeathShotTransitions.Zooms(transition);
            if (!zoomStartPending)
            log.Info(transition == DeathShotTransition.Follow
                ? $"DuelCam: transition=Follow — the death shot takes over at once and eases in to {Label(profile)}, carried with the body as it moves " +
                  $"(the shot's subject, smoothed over {DeathShotSolver.FollowSmoothTime:0.00} s; not at rest; a grabbed body too, lifted, dragged or swinging): the look-at point and the eye keep up with the fall and the grab. " +
                  "Once a second while the body moves (held or not): how far the look-at trails the shot."
                : $"DuelCam: transition=Default — the death shot takes over at once and eases in to {Label(profile)}; its springs follow the body " +
                  $"(look-at {DeathShotSolver.EntryLookSmoothTime:0.0#} s for the first {DeathShotSolver.EntrySeconds:0.#} s, then {DeathShotSolver.LookSmoothTime:0.0#} s, at most {DeathShotSolver.MaxLookSpeed:0} m/s): a fast fall is answered a moment late.");
        }
        solver.Begin(eye, look, rendered, recall);
        zoom.Reset();
        state = State.Running;
        shotTime = 0f;
        hadFrame = false;
        lastPhysics = false;
        unreadable = 0;
        havePose = false;
        userYaw = 0f;
        userSize = 1f;
        pendingWheel = 0f;
        haveDirH = false;
        // The game's own zoom and pitch as they were when this death's shot first started: held while it runs (neither
        // shows in the picture), so the camera the player gets back is the one they left.
        if (!haveHeldDistance)
        {
            heldDistance = game->Distance;
            haveHeldDistance = float.IsFinite(heldDistance) && heldDistance > 0f;
        }
        if (!haveHeldDirV)
        {
            heldDirV = game->DirV;
            haveHeldDirV = float.IsFinite(heldDirV);
        }
        overrideCount = 0;
        checkCount = 0;
        checkEye = checkLook = checkFov = 0f;
        loggedOverrideError = false;
        lastSettled = lastPulled = false;
        lastPops = 0;
        lastGrabbed = false;
        lagFrames = secondFrames = 0;
        lagSum = lagMost = secondLagMost = secondLagSum = secondEyeLagMost = secondCarried = 0f;
        lagReported = false;
        nextLagLogAt = Environment.TickCount64 + LagLogMs;
        ResetZoomSecond();
        haveLastOut = false;
        last = default;
        lastExpect = false;
        skippedFrames = 0;
        ResetWindow();
        nextSummaryAt = Environment.TickCount64 + SummaryMs;

        var away = eye - look;
        log.Info($"DeathShot: {(afterWaiting && resumed ? "resumes" : "start")} — profile {Label(profile)}" +
                 $"{(config.DuelDeathShotBelowGround ? ", below ground allowed" : "")}, when grabbed: {DeathShotProfiles.GrabbedLabels[(int)config.DuelDeathShotGrabbed]}, " +
                 $"body scale {(bodyScale > 0f ? bodyScale.ToString("0.00") : "from the first frame")}; " +
                 $"from the camera at azimuth {Degrees(DeathShotMath.Azimuth(away)):0}° " +
                 (recall is { } to
                     ? $"(remembered angle {Degrees(shotAngle):+0;-0}° from the facing {Degrees(deathFacing):0}°; easing {Degrees(DeathShotMath.AngleDelta(DeathShotMath.Azimuth(away), to)):+0;-0}° to azimuth {Degrees(to):0}°), "
                     : "(kept, nothing remembered: left and right are the player's), ") +
                 $"{away.Length():0.00} m, lens {Degrees(rendered):0.0}° " +
                 $"(game yaw {Degrees(game->DirH):0}°, FoV field {game->FoV:0.000}, field→lens ratio {fovRatio:0.000}, aspect {aspect:0.00}).");
        resumed = false;
        return true;
    }

    private void Step(FFXIVClientStructs.FFXIV.Client.Game.Camera* game, float dt, in DeathShotRequest request)
    {
        // ---- the body: animated bones until the ragdoll's physics has started, its rigid bodies after ----
        // Once the bodies are the source the bones are not read any more (the frame of the change still has them:
        // it is not known to be that frame until the bodies have been read).
        var ragdoll = ragdollFor(subject);
        var physics = ragdoll is { IsActive: true, PhysicsStarted: true } && ReadBodies(ragdoll);
        var haveBones = !(physics && lastPhysics && hadFrame) && ReadBones(subject);
        var source = physics ? bodyNow : boneNow;
        var points = PointsOf(source);
        if (!physics && !haveBones || !points.IsFinite)
        {
            // Nothing to solve from this frame (the model is being redrawn, ...): the last pose stays.
            skippedFrames++;
            if (++unreadable > MaxUnreadableFrames) Stop("the body cannot be read");
            else Submit();
            return;
        }
        unreadable = 0;
        Array.Copy(source, CoreBones, extra, 0, extra.Length);
        var switching = hadFrame && physics != lastPhysics;
        BodyPoints? previousSource = null;
        Vector3[]? previousExtra = null;
        if (switching && physics && haveBones)
        {
            // The frame the ragdoll takes over: the bones of this same frame are still readable.
            previousSource = PointsOf(boneNow);
            Array.Copy(boneNow, CoreBones, extraBones, 0, extraBones.Length);
            previousExtra = extraBones;
        }

        // A ragdoll armed for this body (or still to be armed): the death animation coming to rest is not "settled".
        // One whose bodies cannot be read is not waited for (its pose reaches the bones anyway).
        var expect = config.EnableRagdoll &&
            (request.RagdollToCome || ragdoll is { IsActive: true } && (physics || !ragdoll.PhysicsStarted));

        // ---- the player's hand: left/right orbit from the game camera's own yaw, size from the wheel ----
        // (The yaw is not written by anyone while this owns the camera, so what changes it is the player's mouse or
        // stick, with the game's own sensitivity and inversion: the orbit feels like the game camera's.)
        var dirH = game->DirH;
        if (haveDirH && float.IsFinite(dirH))
        {
            var turned = DeathShotMath.AngleDelta(lastDirH, dirH);
            if (MathF.Abs(turned) <= MaxYawStep)
            {
                userYaw = DeathShotMath.WrapAngle(userYaw + turned);
                windowYaw += MathF.Abs(turned);
                // (What is turned while the body is held is about where the holder has put it, and is not remembered.)
                if (last.Grabbed) grabYaw += turned;
                else turnedTotal += MathF.Abs(turned);
            }
        }
        if (float.IsFinite(dirH))
        {
            lastDirH = dirH;
            haveDirH = true;
        }
        if (pendingWheel != 0f)
        {
            // Wheel up = closer (the game's own convention).
            userSize = Math.Clamp(userSize * MathF.Exp(-WheelStep * pendingWheel), 0.5f, 3f);
            pendingWheel = 0f;
        }

        var sc = &game->CameraBase.SceneCamera;
        if (sc->RenderCamera != null)
        {
            var projection = ToNumerics(sc->RenderCamera->ProjectionMatrix);
            if (MathF.Abs(projection.M11) > 1e-6f)
            {
                var a = MathF.Abs(projection.M22 / projection.M11);
                if (float.IsFinite(a) && a > 0.2f && a < 8f) aspect = a;
            }
        }

        profile = request.Profile;
        world.NewFrame(points.Hips.Y);
        var o = solver.Step(new DeathShotInput
        {
            Dt = dt,
            Points = points,
            Extra = extra,
            PhysicsStarted = physics,
            PreviousSource = previousSource,
            PreviousSourceExtra = previousExtra,
            ExpectRagdoll = expect,
            Profile = profile,
            Aspect = aspect,
            BodyScale = bodyScale,
            UserYaw = userYaw,
            UserSize = userSize,
            AllowBelowGround = config.DuelDeathShotBelowGround,
            Grabbed = bodyGrabbed(),
            GrabbedFraming = config.DuelDeathShotGrabbed,
            Follow = DeathShotTransitions.Follows(transition),
        });

        // This death's angle from the facing, for RememberAngle (while the turn to a remembered angle is under way
        // it is that angle, not where the turn has got to).
        if (haveDeathFacing && (!o.Recalling || !haveShotAngle))
        {
            shotAngle = DeathShotMath.WrapAngle(o.Azimuth - grabYaw - deathFacing);
            haveShotAngle = true;
        }

        var first = !hadFrame;
        hadFrame = true;
        lastPhysics = physics;
        shotTime += Math.Clamp(dt, 0f, 0.1f);

        // Zoom / Zoom follow: the eye is Default's / Follow's, the lens is fitted to the head top and the knees (from the bones read this frame;
        // a knee never read is none, and the lens is then Default's); a close also turns the view onto that span (the look-at).
        var lens = o.Fov;
        var lookAt = o.LookAt;
        if (DeathShotTransitions.Zooms(transition))
        {
            Vector3? kneeL = boneKnown[KneeBones[0]] ? source[KneeBones[0]] : null;
            Vector3? kneeR = boneKnown[KneeBones[1]] ? source[KneeBones[1]] : null;
            // (Zoom follow fits a held body to the middle of the thighs; Zoom, as ever, to the knees.)
            zoom.HeldToMidThigh = DeathShotTransitions.Follows(transition);
            lens = zoom.Step(in o, in points, kneeL, kneeR, solver.BodyScale, aspect, userSize, dt, world);
            lookAt = zoom.LookAt;
        }

        if (CutsceneView.CanHandOver(o.Eye, lookAt) && float.IsFinite(lens))
        {
            poseEye = o.Eye;
            poseLook = lookAt;
            poseFov = lens;
            havePose = true;
        }
        Submit();

        Report(in o, in points, previousSource, first, physics, expect, dt);
        last = o;

        // The Camera tab's line, rebuilt only when what it says changes.
        var key = (int)o.Shot | (int)o.Pose << 5 | (o.Holding ? 1 : expect && !physics ? 2 : 0) << 9;
        if (key != statusKey)
            SetStatus(key, $"death shot — {Label(o.Shot)}, {PoseWord(o.Pose)}, " +
                           (o.Holding ? "holding" : expect && !physics ? "following the fall" : "following"));
    }

    /// <summary>This frame's request to the coordinator: the lens (as the game's FoV field), and the game's own zoom
    /// and pitch held where they were (the wheel is the shot's size while it runs, and the pitch is the shot's: what
    /// the player drags meanwhile shows nowhere, and must not be what they find when the shot ends).</summary>
    private void Submit() => coordinator.Submit(CameraOwner.DynamicDeath, new CameraRequest
    {
        Fov = havePose ? CutsceneView.GameFovFor(poseFov, fovRatio) : null,
        Distance = haveHeldDistance ? heldDistance : null,
        DirV = haveHeldDirV ? heldDirV : null,
        ClearInputV = true,
    });

    // ------------------------------------------------------------------
    // Positions
    // ------------------------------------------------------------------

    /// <summary>The 22 animated bones into <see cref="boneNow"/>. False when one of the seven of the body frame is
    /// missing; a missing bone of the rest keeps its last value (the chest before it was ever read). The bones'
    /// indices are looked up by name once per skeleton (again when the model is redrawn with another one).</summary>
    private bool ReadBones(nint address)
    {
        if (address == nint.Zero) return false;
        if (bones.TryGetSkeleton(address) is not { } skeleton) return false;
        if ((nint)skeleton.HavokSkeleton != indexedSkeleton || skeleton.BoneCount != indexedBoneCount)
        {
            for (var i = 0; i < Bones.Length; i++)
                boneIndex[i] = bones.ResolveBoneIndex(skeleton, Bones[i]);
            indexedSkeleton = (nint)skeleton.HavokSkeleton;
            indexedBoneCount = skeleton.BoneCount;
        }
        for (var i = 0; i < Bones.Length; i++)
        {
            var p = bones.GetBoneWorldPos(skeleton, boneIndex[i]);
            if (p is { } v && Finite(v))
            {
                boneNow[i] = v;
                boneKnown[i] = true;
            }
            else if (i < CoreBones)
            {
                return false;
            }
            else if (!boneKnown[i])
            {
                boneNow[i] = boneNow[1];
            }
        }
        return true;
    }

    /// <summary>The 22 rigid bodies into <see cref="bodyNow"/>. False when one of the seven of the body frame has no
    /// body (the frame then stays on the bones, and is reported as bones); a bone of the rest without a body uses
    /// its bone.</summary>
    private bool ReadBodies(Ragdoll? ragdoll)
    {
        if (ragdoll is not { IsActive: true }) return false;
        for (var i = 0; i < Bones.Length; i++)
        {
            var p = ragdoll.GetBodyWorldPosition(Bones[i]);
            if (p is { } v && Finite(v)) bodyNow[i] = v;
            else if (i < CoreBones) return false;
            else bodyNow[i] = boneKnown[i] ? boneNow[i] : bodyNow[1];
        }
        return true;
    }

    private static BodyPoints PointsOf(Vector3[] p) => new(p[0], p[1], p[2], p[3], p[4], p[5], p[6]);

    // ------------------------------------------------------------------
    // Camera hand-over
    // ------------------------------------------------------------------

    /// <summary>
    /// Inside the game's camera update, right after it chose its eye and look-at point (ActiveCameraController's
    /// SetCameraLookAt detour, main camera only; before the cutscene shot's own override, which wins): the death
    /// shot's pose, as the solver gave it. After a revive, 0.3 s from the last pose to the game's own camera.
    /// </summary>
    public bool OverridePose(ref Vector3 lookAt, ref Vector3 eye)
    {
        if (!havePose || state is not (State.Running or State.BlendOut)) return false;
        try
        {
            if (state == State.BlendOut)
            {
                var w = CutPose.Ease(blendOutTime / BlendOutSeconds);
                var e = Vector3.Lerp(poseEye, eye, w);
                var l = Vector3.Lerp(poseLook, lookAt, w);
                if (!CutsceneView.CanHandOver(e, l)) return false;
                eye = e;
                lookAt = l;
                return true;
            }
            lookAt = poseLook;
            eye = poseEye;
            wroteThisUpdate = true;
            supersededThisUpdate = false;
            overrideCount++;
            return true;
        }
        catch (Exception ex)
        {
            if (!loggedOverrideError)
            {
                loggedOverrideError = true;
                log.Warning(ex, "DeathShot: pose override failed; leaving the game's camera alone this frame.");
            }
            return false;
        }
    }

    /// <summary>A cutscene shot wrote its own pose over this update's (it blends out toward the death shot).</summary>
    public void NotePoseSuperseded() => supersededThisUpdate = true;

    /// <summary>After the game's camera update: stop a shot nobody advances any more, and check once per shot that
    /// the game kept the pose it was handed.</summary>
    public void OnPostCameraUpdate(CameraBase* camera)
    {
        if (camera == null) return;
        var wrote = wroteThisUpdate && !supersededThisUpdate;
        wroteThisUpdate = false;
        supersededThisUpdate = false;
        if (state == State.Idle) return;

        updatesSinceAdvance++;
        if (updatesSinceAdvance > 1 && Environment.TickCount64 - lastAdvanceAt > TickStallMs)
        {
            log.Warning($"DeathShot: no tick for {Environment.TickCount64 - lastAdvanceAt} ms ({updatesSinceAdvance} camera updates); stopping the shot.");
            Stop("tick stalled");
            return;
        }

        if (wrote && state == State.Running)
            CheckTaken(camera);
    }

    /// <summary>Over the first <see cref="CheckFrames"/> overridden updates, the largest gap between the pose handed
    /// to the game and the scene camera it ended with, and between the rendered lens and the solver's; logged once.</summary>
    private void CheckTaken(CameraBase* camera)
    {
        if (checkCount >= CheckFrames) return;
        var sc = &camera->SceneCamera;
        var eyeErr = Vector3.Distance(new Vector3(sc->Position.X, sc->Position.Y, sc->Position.Z), poseEye);
        var lookErr = Vector3.Distance(new Vector3(sc->LookAtVector.X, sc->LookAtVector.Y, sc->LookAtVector.Z), poseLook);
        var rc = sc->RenderCamera;
        if (rc != null)
        {
            var rendered = CutsceneView.VerticalFovOf(ToNumerics(rc->ProjectionMatrix));
            if (float.IsFinite(rendered))
                checkFov = MathF.Max(checkFov, MathF.Abs(rendered - CutsceneView.ClampFov(poseFov)) * 180f / MathF.PI);
        }
        if (float.IsFinite(eyeErr)) checkEye = MathF.Max(checkEye, eyeErr);
        if (float.IsFinite(lookErr)) checkLook = MathF.Max(checkLook, lookErr);
        if (++checkCount < CheckFrames) return;

        var text = $"DeathShot: camera check over {CheckFrames} frames — scene eye off by up to {checkEye:0.000} m, " +
                   $"look-at by {checkLook:0.000} m, lens by {checkFov:0.0}°.";
        if (checkEye > 0.05f || checkLook > 0.05f)
            log.Warning(text + " The game did not keep the pose it was handed.");
        else if (checkFov > 1.5f)
            log.Warning(text + " The lens is not the one asked for (FoV field ratio?).");
        else
            log.Info(text);
    }

    /// <summary>End the shot. <paramref name="blend"/>: ease back to the game's camera over 0.3 s (a revive);
    /// otherwise the game's camera is back on the next update (reset, zone change, logout, unload, a game cutscene).</summary>
    public void Stop(string reason = "stopped", bool blend = false)
    {
        // First of all, before the camera is released or anything is put back: the angle the player left the shot on.
        RememberAngle(reason);
        failed = false;
        pendingWheel = 0f;
        beginFailure = null;
        haveRequest = false;
        if (state is State.Idle or State.BlendOut)
        {
            if (!blend && state == State.BlendOut)
                EndBlendOut();
            else if (state == State.Idle && statusKey != -1)
                SetStatus(-1, "off");
            return;
        }
        if (state == State.Running)
            log.Info($"DeathShot: end after {shotTime:0.0} s ({reason}) — {Label(last.Shot)}, {PoseWord(last.Pose)}; " +
                     $"pose handed to the game in {overrideCount} camera update(s); {last.ShotChanges} change(s) of shot, " +
                     $"all eased; the player turned it {Degrees(userYaw):+0;-0}° in all; eye found inside terrain {last.TerrainPops} time(s), " +
                     $"{skippedFrames} frame(s) without a readable body.");
        else
            log.Info($"DeathShot: end while waiting ({reason}).");
        resumed = false;
        if (blend && state == State.Running && havePose)
        {
            // The request stays for the blend (Advance keeps the lens moving with the pose) and goes at its end.
            state = State.BlendOut;
            blendOutTime = 0f;
            SetStatus(-6, "death shot — back to the game's camera");
        }
        else
        {
            state = State.BlendOut;
            EndBlendOut();
        }
    }

    // ------------------------------------------------------------------
    // Log
    // ------------------------------------------------------------------

    private void Report(in DeathShotOutput o, in BodyPoints points, BodyPoints? previousSource, bool first, bool physics, bool expect, float dt)
    {
        var t = shotTime;
        if (first)
        {
            log.Info($"DeathShot: first frame — {Label(o.Shot)}, pose {PoseWord(o.Pose)}, {Side(in o, in points)}; " +
                     $"positions from the {(physics ? "ragdoll bodies" : "bones")}, " +
                     $"{(expect ? physics ? "ragdoll running" : "waiting for the ragdoll" : "no ragdoll expected")}, body scale {solver.BodyScale:0.00}.");
        }
        else if (o.ShotChanged && o.Reason == "profile")
        {
            log.Info($"DeathShot: shot at {t:0.0} s — the dropdown now says {Label(o.Shot)}: eased over to it, {Side(in o, in points)}.");
        }

        if (o.SourceSwitched)
        {
            var largest = previousSource is { } old ? $", largest of the seven points {old.MaxDistance(points) * 100f:0.0} cm" : " (no bones this frame: carried on at the speed it had)";
            var moved = haveLastOut ? Vector3.Distance(o.Eye, lastOutEye) * 100f : 0f;
            log.Info($"DeathShot: ragdoll at {t:0.0} s — positions now from the {(physics ? "ragdoll bodies" : "bones")}; " +
                     $"source jump at the hips {o.SourceJump * 100f:0.0} cm{largest}, absorbed over {DeathShotSolver.SwitchSeconds:0.0} s; " +
                     $"the eye moved {moved:0.0} cm this frame.");
        }

        if (o.BodySettled != lastSettled)
        {
            lastSettled = o.BodySettled;
            if (o.BodySettled)
                log.Info($"DeathShot: settled at {t:0.0} s — pose {PoseWord(o.Pose)}, {Label(o.Shot)} holds, {Side(in o, in points)}.");
            else
                log.Info($"DeathShot: the body moves again at {t:0.0} s — following.");
        }

        if (o.Grabbed != lastGrabbed)
        {
            lastGrabbed = o.Grabbed;
            log.Info(o.Grabbed
                ? $"DeathShot: the body is held at {t:0.0} s — framed as a held body ({Label(o.Shot)}) until it is let go and lies still."
                : $"DeathShot: the body lies still again at {t:0.0} s — back to {Label(o.Shot)}.");
        }
        ReportTransition(in o, t);

        if (o.TerrainPops > lastPops)
            log.Info($"DeathShot: the eye was inside terrain at {t:0.0} s and was put on its surface ({o.TerrainPops} so far).");
        if (o.PulledIn != lastPulled)
        {
            lastPulled = o.PulledIn;
            log.Info(o.PulledIn
                ? $"DeathShot: view blocked at {t:0.0} s — eye pulled in front of it on the same line ({Vector3.Distance(o.GoalEye, o.GoalLookAt):0.00} m), lens widened to {Degrees(o.GoalFov):0.0}°."
                : $"DeathShot: view clear again at {t:0.0} s — easing back out.");
        }
        if (expect != lastExpect && !first && !expect && !physics)
            log.Info($"DeathShot: no ragdoll is coming at {t:0.0} s — the death animation coming to rest counts as settled.");
        lastExpect = expect;
        lastPops = o.TerrainPops;

        // Window numbers for the summary: how fast the eye and the view moved outside cuts, and what the world cost.
        var direction = o.LookAt - o.Eye;
        var length = direction.Length();
        if (length > 1e-4f) direction /= length;
        if (haveLastOut && !o.Cut && dt > 1e-4f)
        {
            windowEyeSpeed = MathF.Max(windowEyeSpeed, Vector3.Distance(o.Eye, lastOutEye) / dt);
            var cos = Math.Clamp(Vector3.Dot(direction, lastOutDir), -1f, 1f);
            windowViewRate = MathF.Max(windowViewRate, Degrees(MathF.Acos(cos)) / dt);
        }
        lastOutEye = o.Eye;
        lastOutDir = direction;
        haveLastOut = true;
        windowFrames++;
        windowRays += world.Rays;
        windowRaysMax = Math.Max(windowRaysMax, world.Rays);

        var now = Environment.TickCount64;
        if (now < nextSummaryAt) return;
        nextSummaryAt = now + SummaryMs;
        var ground = world.GroundBelow(o.Eye + new Vector3(0f, DeathShotSolver.GroundRayLift, 0f));
        log.Info($"DeathShot: {t:0.0} s — {Label(o.Shot)} [{PoseWord(o.Pose)}], " +
                 $"{(o.Holding ? "holding" : expect && !physics ? "waiting for the ragdoll" : "following")}, {(physics ? "ragdoll bodies" : "bones")}; " +
                 $"{Side(in o, in points)}, eye {(ground is { } g ? o.Eye.Y >= g ? $"{o.Eye.Y - g:0.00} m above ground" : $"{g - o.Eye.Y:0.00} m BELOW ground" : "over no ground")}, " +
                 $"lens {Degrees(poseFov):0.0}°{(DeathShotTransitions.Zooms(transition) ? $" (zoomed; the shot's own {Degrees(o.Fov):0.0}°)" : "")}; player's orbit {Degrees(userYaw):+0;-0}° since the start ({Degrees(windowYaw):0}° turned in the last 5 s), azimuth {Degrees(o.Azimuth):0}°{(haveShotAngle ? $" = {Degrees(shotAngle):+0;-0}° from the facing" : "")}{(o.Recalling ? " (turning to the remembered angle)" : "")}, size ×{userSize:0.00}; " +
                 $"last 5 s: eye up to {windowEyeSpeed:0.00} m/s, view up to {windowViewRate:0}°/s, " +
                 $"{(windowFrames > 0 ? (float)windowRays / windowFrames : 0f):0.0} rays/frame (max {windowRaysMax}); " +
                 $"{(o.Grabbed ? "held; " : "")}{(o.PulledIn ? "view blocked, pulled in; " : "")}handed {overrideCount}.");
        ResetWindow();
    }

    /// <summary>
    /// The death transition's lines (<c>DuelCam: transition=Default</c> / <c>Follow</c> / <c>Zoom</c> / <c>Zoom follow</c>):
    /// how far the look-at point trails where the shot wants it (its subject) while the body moves (not at rest; held
    /// only with Follow and Zoom follow, which carry a held body). With Follow once a second (the mean and the most of that second, the eye's most, how far the camera was
    /// carried with the body); for each, a summary when the body comes to rest, to compare them in the log. Zoom: its
    /// start line on the first frame, and once a second while the body is not at rest, the lens handed out, the lens it
    /// is heading for and the head top to the knees as a part of the frame's height (its rest line says the same).
    /// Zoom follow: Zoom's lines, its line a second carrying Follow's numbers as well.
    /// </summary>
    private void ReportTransition(in DeathShotOutput o, float t)
    {
        var tag = $"DuelCam: transition={DeathShotTransitions.Label(transition)}";
        var now = Environment.TickCount64;
        var zooming = DeathShotTransitions.Zooms(transition);
        if (zooming)
        {
            if (zoomStartPending)
            {
                zoomStartPending = false;
                log.Info($"{tag} — the death shot takes over at once and eases in to {Label(o.Shot)} " +
                         (DeathShotTransitions.Follows(transition)
                             ? $"exactly as Follow (eye and look-at carried with the body as it moves: the shot's subject, smoothed over {DeathShotSolver.FollowSmoothTime:0.00} s; not at rest; a grabbed body too), only the lens changes: "
                             : "exactly as Default (eye and look-at), only the lens changes: ") +
                         (DeathShotZoom.Aims(ShotRecipe.Of(o.Shot)) ? "(a close: the view also turns from the eye onto the head-to-knees span) " : "") +
                         $"it zooms to fit the body from the top of the head to the " +
                         (ShotRecipe.Of(o.Shot) switch
                         {
                             { ZoomSpan: ZoomSpan.HeadToFeet } toFeet => $"feet into {toFeet.SafeFrame:0.00} of the frame ",
                             { ZoomSpan: ZoomSpan.HeadToMidThigh } when zoom.HeldToMidThigh => $"middle of the thighs into {DeathShotZoom.SafeFrame:0.00} of the frame ",
                             _ => $"knees into {DeathShotZoom.SafeFrame:0.00} of the frame ",
                         }) +
                         (zoom.HeldToMidThigh ? $"(a held body: to the middle of the thighs, widening on a {DeathShotZoom.HeldWidenSmoothTime:0.0} s spring; " : "(") +
                         $"lens {Degrees(DeathShotZoom.MinFov):0}° at the narrowest, at most ×{DeathShotZoom.WidenLimit:0.00} of the shot's own; spring {DeathShotZoom.SmoothTime:0.0} s, at most {Degrees(DeathShotZoom.MaxRate):0}°/s). " +
                         $"Now: {ZoomState(o)}. Once a second while the body moves: the lens and the fit" +
                         (DeathShotTransitions.Follows(transition) ? ", and how far the look-at trails the shot." : "."));
            }
            secondLensLeast = MathF.Min(secondLensLeast, zoom.Fov);
            secondLensMost = MathF.Max(secondLensMost, zoom.Fov);
            if (float.IsFinite(zoom.Span))
            {
                secondSpanSum += zoom.Span;
                secondSpanFrames++;
            }
        }
        // (Default and Zoom leave a grabbed body to the held body's slow springs: those frames are not counted. Follow
        // and Zoom follow carry it as they carry a falling one, and count it.)
        if (!o.Holding && (!o.Grabbed || DeathShotTransitions.Follows(transition)))
        {
            lagReported = false;
            lagFrames++;
            lagSum += o.LookLag;
            lagMost = MathF.Max(lagMost, o.LookLag);
            secondFrames++;
            secondLagSum += o.LookLag;
            secondLagMost = MathF.Max(secondLagMost, o.LookLag);
            secondEyeLagMost = MathF.Max(secondEyeLagMost, Vector3.Distance(o.Eye, o.GoalEye));
            secondCarried += o.Carried;
        }
        else if (o.Holding && !lagReported && lagFrames > 0)
        {
            lagReported = true;
            log.Info($"{tag}: the body rests at {t:0.0} s — while it moved the look-at trailed the shot by {lagSum / lagFrames:0.00} m on average, " +
                     $"at most {lagMost:0.00} m ({lagFrames} frames){(zooming ? $"; {ZoomState(o)}" : "")}.");
        }
        if (transition == DeathShotTransition.Default || now < nextLagLogAt) return;
        nextLagLogAt = now + LagLogMs;
        // Follow's part of the line (Follow, Zoom follow): how far the look-at trailed in the last second.
        var following = DeathShotTransitions.Follows(transition) && secondFrames > 0
            ? $"look-at {secondLagSum / secondFrames:0.00} m off the shot's subject on average in the last second, at most {secondLagMost:0.00} m; " +
              $"eye at most {secondEyeLagMost:0.00} m off its goal; carried {secondCarried:0.00} m with the body"
            : null;
        secondFrames = 0;
        secondLagSum = secondLagMost = secondEyeLagMost = secondCarried = 0f;
        if (zooming)
        {
            if (!o.Holding && secondLensMost > 0f)
                log.Info($"{tag} {t:0.0} s — {ZoomState(o)}; lens {Degrees(secondLensLeast):0.0}–{Degrees(secondLensMost):0.0}° in the last second, " +
                         $"head top to {SpanEnd} {(secondSpanFrames > 0 ? $"{100f * secondSpanSum / secondSpanFrames:0}%" : "not measured")} of the frame's height on average" +
                         $"{(following != null ? $"; {following}" : "")}.");
            ResetZoomSecond();
            return;
        }
        if (following != null) log.Info($"{tag} {t:0.0} s — {following}.");
    }

    /// <summary>Zoom now: the lens handed out, its goal, the shot's own, and the head top to the knees in the picture.</summary>
    private string ZoomState(in DeathShotOutput o) =>
        $"lens {Degrees(zoom.Fov):0.0}° → target {Degrees(zoom.TargetFov):0.0}° (the shot's own {Degrees(o.Fov):0.0}°), " +
        (zoom.Fitted && float.IsFinite(zoom.Span)
            ? $"head top to {SpanEnd} {100f * zoom.Span:0}% of the frame's height, reaching {100f * zoom.Reach:0}% of the way to the edge"
            : $"head top or {SpanEnd} not readable: the shot's own lens") +
        (DeathShotZoom.Aims(ShotRecipe.Of(o.Shot)) || zoom.AimShift > 0f
            ? $"; view turned {Degrees(zoom.AimAngle):0.0}° onto the span (look-at moved {zoom.AimShift:0.00} m)" +
              (zoom.MidThigh ? ", to mid-thigh (the knees do not fit)" : "") + (zoom.AimBlocked ? ", turning back: a wall stands in that view" : "")
            : "");

    /// <summary>What the zoom fits the head top down to on this shot (<see cref="ZoomSpan"/>).</summary>
    private string SpanEnd => zoom.ToFeet ? "feet" : zoom.ToMidThigh ? "mid-thigh" : "knees";

    private void ResetZoomSecond()
    {
        secondLensLeast = float.MaxValue;
        secondLensMost = 0f;
        secondSpanSum = 0f;
        secondSpanFrames = 0;
    }

    private void ResetWindow()
    {
        windowEyeSpeed = windowViewRate = windowYaw = 0f;
        windowFrames = windowRays = windowRaysMax = 0;
    }

    /// <summary>Where the eye sits about the body: degrees off the body's (horizontal) front, the eye's elevation
    /// about the look-at point, the distance.</summary>
    private static string Side(in DeathShotOutput o, in BodyPoints points)
    {
        var frame = BodyFrame.From(points, points.FeetMid.Y);
        var away = o.GoalEye - o.GoalLookAt;
        var distance = away.Length();
        if (distance < 1e-3f) return "side unknown";
        var off = Degrees(DeathShotMath.AngleDelta(DeathShotMath.Azimuth(frame.FrontHorizontal), DeathShotMath.Azimuth(away)));
        var elevation = Degrees(MathF.Asin(Math.Clamp(away.Y / distance, -1f, 1f)));
        return $"camera {off:+0;-0}° off the body's front, eye {elevation:+0;-0}° about the subject, {distance:0.00} m";
    }

    private static string PoseWord(PoseClass pose) => pose switch
    {
        PoseClass.Standing => "standing",
        PoseClass.Kneeling => "kneeling/sitting",
        PoseClass.Supine => "on the back",
        PoseClass.Prone => "face down",
        _ => "on the side",
    };

    private static float Degrees(float radians) => radians * 180f / MathF.PI;

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static Matrix4x4 ToNumerics(in FFXIVClientStructs.FFXIV.Common.Math.Matrix4x4 m) => new(
        m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44);

    public void Dispose() => Stop("unloaded");
}
