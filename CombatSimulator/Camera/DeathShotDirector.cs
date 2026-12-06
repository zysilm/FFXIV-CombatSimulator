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
/// The automatic death shot in the game (docs/DEATH_SHOTS.md): runs <see cref="DeathShotSolver"/> on the fallen body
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
/// It runs in camera mode Duel only (<see cref="Tick"/>): there it takes over when the player goes down. In
/// Directed mode the Directed camera has its own death framing and this does nothing. While Enemy Control's grab holds
/// the body (a carried corpse included) the solver is told, and frames it as a held body ("When grabbed").
///
/// How the shot takes over from the fight is the death transition ("Death transition", docs/DEATH_SHOTS.md §5.2), one
/// <see cref="IDeathShotTransition"/> per death, asked at the one hand-over point (<see cref="TransitionLetsBegin"/>):
/// Default, Focused and Focused (self) take over at the moment of death (the two Focused ones also have the solver
/// frame the whole fall first, as their <see cref="FallFraming"/> says);
/// Delayed leaves the picture to the duel camera until the death pose holds.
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

    private static string Label(DeathShotProfile profile) => DeathShotProfiles.Label(profile);

    private enum State { Idle, Waiting, Running, BlendOut }

    private readonly Configuration config;
    private readonly CameraModeCoordinator coordinator;
    private readonly BoneTransformService bones;
    private readonly Func<nint, RagdollController?> ragdollFor;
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

    /// <summary>True while a cutscene shot holds the camera (not while it blends out): the death shot waits.</summary>
    public Func<bool>? CutsceneOwnsCamera { get; set; }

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

    // The transition from the fight to the shot ("Death transition", config.DuelDeathShotTransition): chosen at the
    // death and kept for it. Whether it has let the shot begin in this death, and whether the Focused framing of the
    // fall has run its course in it (a shot that starts again in the same death does not frame the fall again).
    private IDeathShotTransition? transition;
    private bool transitionPassed, fallFramed;
    private static readonly BodyPoints NoBody = new(new Vector3(float.NaN), new Vector3(float.NaN), new Vector3(float.NaN),
        new Vector3(float.NaN), new Vector3(float.NaN), new Vector3(float.NaN), new Vector3(float.NaN));
    // the Focused framing's log
    private bool lastFocusing;
    private int focusFrames, focusInside;
    private float focusWorst, focusFarthest, focusFrom;
    private long nextFocusLogAt;
    private const long FocusLogMs = 1000;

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
        Configuration config,
        CameraModeCoordinator coordinator,
        Simulation.CombatEngine combatEngine,
        BoneTransformService bones,
        Func<nint, RagdollController?> ragdollFor,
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

    /// <summary>
    /// The player is down and the death transition holds the death shot off ("Delayed": until the death pose holds):
    /// the duel camera keeps the picture meanwhile. Read by the duel camera, which ticks before this, so on the frame
    /// of the death (before this has chosen the death's transition) it is the setting that answers.
    /// </summary>
    public bool HoldsOffForTheDeathPose =>
        !transitionPassed && state == State.Idle && !failed && DuelMode && combatEngine.IsActive && !combatEngine.State.PlayerState.IsAlive &&
        (transition?.CanWait ?? DeathShotTransitions.Create(config.DuelDeathShotTransition).CanWait);

    /// <summary>Raw mouse wheel from the plugin's draw pass (the game's zoom is held during the shot).</summary>
    public void NotifyMouseWheel(float wheel)
    {
        if (state == State.Running && wheel != 0f && float.IsFinite(wheel))
            pendingWheel += wheel;
    }

    // ------------------------------------------------------------------
    // Per frame
    // ------------------------------------------------------------------

    /// <summary>Camera mode Duel: the only mode the automatic death shot runs in.</summary>
    private bool DuelMode => config.EnableDuelCamera && !config.EnableActiveCamera && !config.EnableDynamicCamera;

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
        var store = reason is "simulation reset" or "no simulation" or "revived" or "not in Duel mode" or "a scene has the camera"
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

    /// <summary>The Duel Camera header's "Forget angle": the next death shot stays where the camera is again.</summary>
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
    /// Every framework tick (before the coordinator applies): in Duel mode, with a simulation running and the player
    /// down, the death shot runs; a player back on their feet gets the camera back over 0.3 s; anything else ends it
    /// at once.
    /// </summary>
    public void Tick(float dt)
    {
        var alive = !combatEngine.IsActive || combatEngine.State.PlayerState.IsAlive;
        if (alive)
        {
            deathAnimationStarted = false;
            // The next death chooses its transition again.
            transition = null;
            transitionPassed = fallFramed = false;
        }
        Advance(dt);
        if (!DuelMode || !combatEngine.IsActive || sceneActive())
        {
            if (state is State.Running or State.Waiting) Stop(!DuelMode ? "not in Duel mode" : !combatEngine.IsActive ? "no simulation" : "a scene has the camera");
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
        var request = new DeathShotRequest(player.Address, config.DuelDeathShot, RagdollToCome: !deathAnimationStarted);
        if (!TransitionLetsBegin(dt, in request))
            return;
        Run(dt, request);
    }

    /// <summary>
    /// The one hand-over point of the death transition (docs/DEATH_SHOTS.md §5.2): chosen from the setting at the
    /// death and kept for it; asked every frame until it lets the shot begin. Default and Focused let it begin at
    /// once (nothing is read for them). Delayed is fed the body until the death pose holds; meanwhile the duel camera
    /// keeps the picture (<see cref="HoldsOffForTheDeathPose"/>). It stops waiting at once when a cutscene shot or the
    /// game takes the camera (the shot then waits for them as it always does).
    /// </summary>
    private bool TransitionLetsBegin(float dt, in DeathShotRequest request)
    {
        if (transitionPassed) return true;
        if (transition == null)
        {
            transition = DeathShotTransitions.Create(config.DuelDeathShotTransition);
            if (transition.CanWait)
                log.Info($"DuelCam: transition={DeathShotTransitions.Label(transition.Kind)} — the player is down; the fight camera keeps the picture until the death pose holds " +
                         $"(the death animation in its loop, or the ragdoll at rest; at most {DeathRestGate.MaxWait:0} s), then the death shot takes over.");
        }
        string? why = null;
        if (transition.CanWait && state == State.Idle && !transition.MayBegin(ReadWait(dt, in request)))
        {
            var above = CutsceneOwnsCamera?.Invoke() == true ? CameraOwner.CutsceneShot : coordinator.CurrentOwner;
            why = above > CameraOwner.DynamicDeath ? $"{above} has the camera" : GameOwnsCamera();
            if (why == null)
            {
                var key = -20 - (int)(transition.Waited * 2f);
                if (statusKey != key) SetStatus(key, $"death shot waits for the death pose ({DeathShotTransitions.Label(transition.Kind)}) — {transition.Waited:0.0} s");
                return false;
            }
        }
        transitionPassed = true;
        if (!transition.CanWait) return true;
        log.Info($"DuelCam: transition={DeathShotTransitions.Label(transition.Kind)} waited {transition.Waited:0.0} s ({transition.Why ?? why ?? "a shot is already under way"}) — " +
                 "the death shot takes over on the next frame, from the picture the fight camera leaves.");
        // The duel camera ticks before this and lets go on its next tick: the shot starts then, so the hand-over is the
        // same one as at the moment of death.
        return state != State.Idle;
    }

    /// <summary>The body for a transition that waits: the ragdoll's rigid bodies once its physics runs, the animated
    /// bones before (as <see cref="Step"/> reads them); points that cannot be read are NaN (it keeps waiting, up to its
    /// limit).</summary>
    private DeathWait ReadWait(float dt, in DeathShotRequest request)
    {
        var ragdoll = ragdollFor(request.Subject);
        var physics = ragdoll is { IsActive: true, PhysicsStarted: true } && ReadBodies(ragdoll);
        var points = physics ? PointsOf(bodyNow) : ReadBones(request.Subject) ? PointsOf(boneNow) : NoBody;
        var expect = config.EnableRagdoll &&
            (request.RagdollToCome || ragdoll is { IsActive: true } && (physics || !ragdoll.PhysicsStarted));
        return new DeathWait(points, dt, !request.RagdollToCome, expect, physics);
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
        if (above > CameraOwner.DynamicDeath)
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
        solver.Begin(eye, look, rendered, recall);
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
        lastFocusing = false;
        focusFrames = focusInside = 0;
        focusWorst = focusFarthest = 0f;
        focusFrom = float.NaN;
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
            FrameFall = fallFramed ? null : transition?.FramesFall,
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

        if (CutsceneView.CanHandOver(o.Eye, o.LookAt) && float.IsFinite(o.Fov))
        {
            poseEye = o.Eye;
            poseLook = o.LookAt;
            poseFov = o.Fov;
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
    private bool ReadBodies(RagdollController? ragdoll)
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
        ReportFocus(in o, t);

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
                 $"lens {Degrees(o.Fov):0.0}°; player's orbit {Degrees(userYaw):+0;-0}° since the start ({Degrees(windowYaw):0}° turned in the last 5 s), azimuth {Degrees(o.Azimuth):0}°{(haveShotAngle ? $" = {Degrees(shotAngle):+0;-0}° from the facing" : "")}{(o.Recalling ? " (turning to the remembered angle)" : "")}, size ×{userSize:0.00}; " +
                 $"last 5 s: eye up to {windowEyeSpeed:0.00} m/s, view up to {windowViewRate:0}°/s, " +
                 $"{(windowFrames > 0 ? (float)windowRays / windowFrames : 0f):0.0} rays/frame (max {windowRaysMax}); " +
                 $"{(o.Grabbed ? "held; " : "")}{(o.PulledIn ? "view blocked, pulled in; " : "")}handed {overrideCount}.");
        ResetWindow();
    }

    /// <summary>The Focused transitions' lines (<c>transition=Focused</c> / <c>transition=FocusedSelf</c>): when it
    /// starts framing the fall, once a second while it does (the space the fall takes up, the frame, whether the whole
    /// body is in it), and when it hands over to the shot.</summary>
    private void ReportFocus(in DeathShotOutput o, float t)
    {
        var distance = Vector3.Distance(o.Eye, o.LookAt);
        var framing = transition?.FramesFall ?? FallFraming.Whole;
        var tag = $"DuelCam: transition={framing.Kind}";
        if (o.Focusing)
        {
            focusFrames++;
            if (o.BodyReach <= 1f) focusInside++;
            focusWorst = MathF.Max(focusWorst, MathF.Min(o.BodyReach, 99f));
            focusFarthest = MathF.Max(focusFarthest, distance);
            var now = Environment.TickCount64;
            if (!lastFocusing)
            {
                focusFrom = o.FallFrom;
                log.Info($"{tag} — framing the fall from {t:0.0} s: envelope top={o.EnvelopeTop:0.00} bottom={o.EnvelopeBottom:0.00} " +
                         $"(span {o.EnvelopeTop - o.EnvelopeBottom:0.00} m: the standing body down to the ground, and the ground in front and behind widening with the fall " +
                         $"to {framing.FootprintReach:0.0#} × its height" +
                         (framing.Forgets ? $"; what the body has left is let go after {framing.Memory:0.0} s" : "; it only ever grows") +
                         $"), until the body rests; then {Label(o.Shot)}. " +
                         (float.IsFinite(o.FallFrom)
                             ? $"The distance widens from the camera's {o.FallFrom:0.00} m at the death as the fall goes, all the way to the fit once the head is " +
                               $"{framing.WidensOver:0.0#} × the height down or the hips have moved that far: a close camera is not first pulled back."
                             : "No camera to start from: the fit at once.") +
                         (framing.Forgets ? $" The player's own body alone, tight (inside {framing.SafeFrame:0.00} of the frame, the shot's lens {Degrees(o.GoalFov):0.0}°): the opponent is ignored." : ""));
                nextFocusLogAt = now + FocusLogMs;
            }
            else if (now >= nextFocusLogAt)
            {
                nextFocusLogAt = now + FocusLogMs;
                log.Info($"{tag} {t:0.0} s — envelope top={o.EnvelopeTop:0.00} bottom={o.EnvelopeBottom:0.00} (span {o.EnvelopeTop - o.EnvelopeBottom:0.00} m, the fall {o.FallProgress * 100f:0}% of the way); " +
                         $"frame: eye {distance:0.00} m from the look-at, lens {Degrees(o.Fov):0.0}°, body reach {o.BodyReach:0.00} of the way to the edge " +
                         $"({(o.BodyReach <= 1f ? "all of it in the picture" : "PART OF IT OUT")}); in the picture on {focusInside} of {focusFrames} frames so far.");
            }
        }
        else if (lastFocusing)
        {
            fallFramed = true;
            var why = o.Reason == "settled" ? "the body rests" : o.Grabbed ? "the body is grabbed" : "no longer asked for";
            log.Info($"{tag} ends at {t:0.0} s ({why}) — the whole body was in the picture on {focusInside} of {focusFrames} frames " +
                     $"({(focusFrames > 0 ? 100f * focusInside / focusFrames : 100f):0.0}%), farthest reach {focusWorst:0.00}, the eye at most {focusFarthest:0.00} m from the look-at ({(float.IsFinite(focusFrom) ? $"{focusFrom:0.00} m" : "no camera")} at the death); easing to {Label(o.Shot)}.");
        }
        lastFocusing = o.Focusing;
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
