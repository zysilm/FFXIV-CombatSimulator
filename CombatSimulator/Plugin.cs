// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Ai;
using CombatSimulator.Animation;
using CombatSimulator.Camera;
using CombatSimulator.Companions;
using CombatSimulator.Composition;
using CombatSimulator.Core;
using CombatSimulator.Gui;
using CombatSimulator.Integration;
using CombatSimulator.Npcs;
using CombatSimulator.Safety;
using CombatSimulator.Simulation;
using CombatSimulator.Spectators;
using CombatSimulator.Voice;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace CombatSimulator;

/// <summary>
/// The composition root (docs/ARCHITECTURE.md). The plugin's objects live in feature modules
/// (<see cref="Composition.PluginModules"/>: World, Actors, Corpse, Camera, Combat, Battle,
/// Presentation, Safety/Dev); this class keeps what only it can do:
/// <list type="bullet">
/// <item>the build list (the constructor): every module build step in the one order the game objects and
/// hooks have always been created, and between them the subscriptions to the engine's notifications
/// (<see cref="CombatEvents"/>) at the points they were always made;</item>
/// <item>the host's events (draw, the two UI openers, framework update, territory change) and the slash command;</item>
/// <item>the per-frame list (<see cref="OnFrameworkUpdate"/>), written out in one place;</item>
/// <item>Dispose, in the order it always ran;</item>
/// <item>the private module's partial-method extension points, and the members it reads by name
/// (forwarding properties to the module that now owns each object).</item>
/// </list>
/// </summary>
public sealed unsafe partial class CombatSimulatorPlugin : IDalamudPlugin
{
    private const string CommandName = "/combatsim";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly IChatGui chatGui;
    private readonly IPluginLog log;
#if !PUBLIC_BUILD
    private readonly TeeLog teeLog;
#endif

    private readonly Configuration config;
    private readonly PluginModules modules;
    private readonly Dev.IDevExperimental devExperimental;
    partial void InitPrivateDirectors();
    partial void TickPrivateDirectors(float deltaTime);
    partial void ResetPrivateDirectors();
    partial void GetPrivateDirectorActive(ref bool active);
    private bool PrivateDirectorActive
    {
        get { var active = false; GetPrivateDirectorActive(ref active); return active; }
    }
    partial void InitPrivateEffects();
    partial void AttachPrivateEffects();
    partial void TickPrivateEffects(float deltaTime);
    partial void TickPrivateCommandBridge();
    partial void OnPrivateEffectsKo();
    partial void ClearPrivateEffects();
    partial void DisposePrivateEffects();
    partial void TryPrivateCommand(string[] parts, ref bool handled);

    private bool hookSafetyScanned;
    // The read-only scene diagnostic (/combatsim sceneprobe); made on first use.
    private SceneProbe? sceneProbe;
    // The read-only mounted-player diagnostic (/combatsim mountprobe); made on first use.
    private MountProbe? mountProbe;
    // Stops the cold-zone breath on bodies dead in the simulation; null when the game function was not found.
    private Effects.ColdBreathSuppressor? coldBreathSuppressor;
    // "Stop music while you are down" (Effects tab -> Sound): mutes the game BGM while the player is down.
    private Effects.DeathMusicMute deathMusicMute = null!;
    private bool wasLoggedIn;

    // ---- The feature modules ----
    private WorldModule worldModule => modules.World;
    private ActorsModule actorsModule => modules.Actors;
    private CorpseModule corpseModule => modules.Corpse;
    // Kept by name for the optional module's partial code (it lists the active corpse ragdolls).
    private IReadOnlyList<RagdollController> GetActiveCorpseRagdolls() => corpseModule.GetActiveCorpseRagdolls();
    private CameraModule cameraModule => modules.Camera;
    private CombatModule combatModule => modules.Combat;
    private BattleModule battleModule => modules.Battle;
    private PresentationModule presentationModule => modules.Presentation;
    private SafetyDevModule safetyDevModule => modules.SafetyDev;
    /// <summary>The engine's notifications; subscribed only in the constructor below.</summary>
    private CombatEvents combatEvents => combatModule.Events;

    // ---- The plugin's objects, under the names the plugin class (and the private module's partial code)
    // has always used for them. Each forwards to the module that owns the object now, and reads
    // null before that module has built it, as the field did before it was assigned. ----
    // World
    private GlamourerIpc glamourerIpc => worldModule.Glamourer;
    private VNavmeshIpc vnavmeshIpc => worldModule.VNavmesh;
    private MovementBlockHook movementBlockHook => worldModule.MovementBlock;
    private AnimationController animationController => worldModule.Animation;
    private BoneTransformService boneTransformService => worldModule.BoneTransforms;
    private Rendering.WorldGeometry.WorldGeometryRenderer worldGeometryRenderer => worldModule.GeometryRenderer;
    private Rendering.WorldGeometry.WorldGeometryPreview worldGeometryPreview => worldModule.GeometryPreview;
    private Navigation.NavMeshService navMesh => worldModule.NavMesh;
    private Navigation.CrowdMover crowdMover => worldModule.Crowd;
    public Rendering.WorldGeometry.WorldGeometryRenderer WorldGeometry => worldGeometryRenderer;
    // Actors
    private ActionDataProvider actionDataProvider => actorsModule.ActionData;
    private NpcSelector npcSelector => actorsModule.Selector;
    private NpcSpawner npcSpawner => actorsModule.Spawner;
    private Effects.NpcScaleController npcScaleController => actorsModule.Scale;
    private CombatCompanionManager companionManager => actorsModule.Companions;
    private SpectatorController spectatorController => actorsModule.Spectators;
    private MapEnemyController mapEnemyController => actorsModule.MapEnemies;
    // Corpse
    private RagdollController ragdollController => corpseModule.PlayerRagdoll;
    private WeaponDropController weaponDropController => corpseModule.WeaponDrop;
    private DismembermentController dismembermentController => corpseModule.Dismemberment;
    private Dev.KoStripController armorDetachmentController => corpseModule.ArmorDetachment;
    private Dev.ArmorDetachmentByHp armorDetachmentByHp => corpseModule.ArmorDetachmentByHp;
    private Effects.ArrowImpactController arrowImpactController => corpseModule.ArrowImpacts;
    private Effects.PlayerWeaponVisibilityController playerWeaponVisibilityController => corpseModule.PlayerWeaponVisibility;
    private IReadOnlyDictionary<nint, RagdollController> npcRagdolls => corpseModule.NpcRagdolls;
    // Camera
    private CameraModeCoordinator cameraModeCoordinator => cameraModule.Coordinator;
    private GameCameraUpdateHook gameCameraUpdateHook => cameraModule.UpdateHook;
    private ActiveCameraController activeCameraController => cameraModule.Active;
    private DynamicCameraController dynamicCameraController => cameraModule.Dynamic;
    private CutsceneShotDirector cutsceneShots => cameraModule.CutsceneShots;
    private DuelCameraDirector duelCamera => cameraModule.Duel;
    // Combat
    private CombatEngine combatEngine => combatModule.Engine;
    private CombatSimulator.ActionCombat.ActionComboSink actionComboSink => combatModule.ComboSink;
    private CombatSimulator.ActionCombat.CombatModeRouter combatModeRouter => combatModule.Router;
    private CombatSimulator.ActionCombat.TelegraphSystem telegraphSystem => combatModule.Telegraphs;
    private CombatSimulator.ActionCombat.EnemyAreaMarkers enemyAreaMarkers => combatModule.AreaMarkers;
    private CombatSimulator.ActionCombat.PlayerGuardController playerGuardController => combatModule.Guard;
    private CombatSimulator.ActionCombat.ActionModeController actionModeController => combatModule.ActionMode;
    private CombatSimulator.ActionCombat.HitFeedbackController hitFeedbackController => combatModule.HitFeedback;
    private NpcAiController npcAiController => combatModule.EnemyAi;
    private NpcCorpseFootIkSolver npcCorpseFootIkSolver => combatModule.CorpseFootIk;
    private VirtualEnemyLookAtController virtualEnemyLookAt => combatModule.EnemyLookAt;
    private HardTargetGuard hardTargetGuard => combatModule.HardTarget;
    private UseActionHook useActionHook => combatModule.UseAction;
    private SafetyBarriers safetyBarriers => combatModule.Barriers;
    // Enemy Control
    private EnemyControlController enemyControlController => actorsModule.EnemyControl;
    // Battle
    // Presentation
    private MainWindow mainWindow => presentationModule.MainWindow;
    private HpBarOverlay hpBarOverlay => presentationModule.HpBars;
    private Gui.DamageNumberOverlay damageNumbers => presentationModule.DamageNumbers;
    private CombatLogWindow combatLogWindow => presentationModule.CombatLog;
    private VoiceDirector voiceDirector => presentationModule.Voices;
    // Safety / Dev
    private HookSafetyChecker hookSafetyChecker => safetyDevModule.HookSafety;

    public CombatSimulatorPlugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IClientState clientState,
        IObjectTable objectTable,
        IFramework framework,
        IGameInteropProvider gameInterop,
        IDataManager dataManager,
        IGameGui gameGui,
        IChatGui chatGui,
        ICondition condition,
        IGamepadState gamepadState,
        IKeyState keyState,
        IGameConfig gameConfig,
        ITargetManager targetManager,
        ISigScanner sigScanner,
        IPluginLog log)
    {
#if !PUBLIC_BUILD
        // Dev builds also write our own log file (dalamud.log stops at its per-session size cap). Wrapped
        // before anything else so every consumer below, and Services.Log, gets the tee.
        log = teeLog = new TeeLog(log, pluginInterface.GetPluginConfigDirectory());
#endif
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;
        this.clientState = clientState;
        this.framework = framework;
        this.chatGui = chatGui;
        this.log = log;

        // Store in static services for easy access
        Services.Init(pluginInterface, clientState, objectTable, framework,
            gameInterop, dataManager, gameGui, chatGui, condition, log);

        // Configuration
        var hadExistingConfig = pluginInterface.ConfigFile.Exists;
        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);

#if DEV_EXPERIMENTAL
        // One-time default fix: mounted-death dismemberment shipped defaulting to on, firing on every
        // player death while mounted with no unlock gate — never the intent. Existing configs already
        // have it persisted as true, so the corrected default alone won't reach them; force it off once
        // per config, then leave the user's own choice (via the Dev Experimental panel) alone from then on.
        if (!config.MigratedMountedDeathDismembermentDefault)
        {
            config.EnableMountedDeathDismemberment = false;
            config.MigratedMountedDeathDismembermentDefault = true;
            config.Save();
            log.Info("Mounted-death dismemberment default corrected to off (one-time migration).");
        }

#endif
        config.SeedEnemyControlGrabProfiles();

        // ---- The build list. The order below is the order the game objects, hooks and subscriptions
        // have always been made in, and that order must be
        // preserved; Tests/PluginOrder checks it against the code before the modules. Creating the
        // modules builds nothing. ----
        modules = new PluginModules(config, log);

        actorsModule.CreateActionData(pluginInterface, dataManager);
        combatModule.CreateDamageCalculator();
        worldModule.CreateGameAccess(pluginInterface, gameInterop, clientState, dataManager, sigScanner, config, log);
        actorsModule.AttachMonsterKits(dataManager);
        worldModule.CreateBoneTransforms(gameInterop, sigScanner, log);
        actorsModule.CreateRoster(objectTable, dataManager, clientState);
        corpseModule.CreatePlayerBody(objectTable);
        worldModule.CreateGeometryRenderer(gameInterop, sigScanner, log);
        corpseModule.CreateArrowImpacts();
        InitPrivateEffects();
        worldModule.CreateNavigation(pluginInterface, log);
        corpseModule.CreateLimbsAndArmor(pluginInterface, objectTable);
        cameraModule.CreateCoordinator(gameInterop, clientState, sigScanner);
        combatModule.CreateEngineAndActionCombat(clientState, gamepadState);
        // Clear any live telegraphs when a combat session ends.                 (SimulationReset #1)
        combatEvents.SimulationReset += telegraphSystem.Clear;
        combatEvents.SimulationReset += enemyAreaMarkers.Clear;                 // (#2)
        // Release any outstanding hitstop freezes when combat ends so no enemy is left frozen. (#3)
        combatEvents.SimulationReset += hitFeedbackController.Clear;
        // Super-armor enemies during their telegraph windup (no flinch from player hits).
        combatEngine.IsTargetSuperArmored = telegraphSystem.IsWindingUp;
        // Armor Detachment: Activate by HP reads the player's HP from the engine.
        corpseModule.CreateArmorDetachmentByHp();
        corpseModule.CreateTriggerProfiles();

        actorsModule.CreateEnemyControl(keyState, gamepadState, framework);

        // The remaining experimental ("easter-egg") dev features live in one module (Victory/Hold +
        // dev-only per-frame tweaks). The engine drives the cinematic victory through the
        // IVictorySequence seam.
#if DEV_EXPERIMENTAL
        devExperimental = new Dev.Experimental.DevExperimentalModule(
            ragdollController, animationController, boneTransformService,
            movementBlockHook, vnavmeshIpc, dismembermentController, glamourerIpc,
            armorDetachmentController, combatEngine, clientState, targetManager, npcSelector,
            config, log, weaponDropController);
#else
        devExperimental = new Dev.DevExperimentalStub();
#endif
        safetyDevModule.WireDevExperimental(devExperimental);
        actorsModule.CreateCompanions(objectTable, clientState, targetManager);
        combatModule.WireCompanions();
        // Crowd reactions to the result; React() is a no-op unless SpectatorReactionEmotes.
        // spectatorController is constructed after this runs, hence the late lookup.
        // ('=' as always: the first handler of the outcome replaces anything set before it.) (OutcomeDecided #1)
        combatEvents.OutcomeDecided = won => spectatorController?.React(won ? SpectatorReaction.PlayerVictory : SpectatorReaction.PlayerDefeat);
        actorsModule.CreateSpectators(clientState);
        // NpcAiController's constructor subscribes its own SimulationStarted #1 and SimulationReset #4.
        combatModule.CreateEnemyAi();
        combatModule.CreateHardTargetGuard(gameInterop);
        cameraModule.CreateDynamic(sigScanner);
        actorsModule.CreateMapEnemies(objectTable);
        combatEvents.BeforePlayerDeath = () =>
        {
            devExperimental.BeforePlayerDeath();
            // Mounted death: the player's own mount ragdolls and the player is visually dismounted, before the
            // player's death animation and ragdoll (CombatEngine.ExecuteDeathAnimation, right after this event).
            corpseModule.MountRagdolls.OnBeforePlayerDeath();
        };
        // Cutscene follow shots for death and victory.
        cameraModule.CreateCutsceneShots(targetManager, dataManager, condition, clientState, pluginInterface.GetPluginConfigDirectory(), () => PrivateDirectorActive);
        combatEvents.BeforePlayerDeath += cutsceneShots.OnPlayerDeath;
        combatEvents.DamageLanded += cutsceneShots.NoteDamage;
        combatEvents.SimulationStarted += cutsceneShots.OnSimulationStarted;
        combatEvents.SimulationReset += cutsceneShots.OnSimulationReset;
        // The duel camera, camera mode "Duel": under the death shot and the cutscene shots in the
        // pose hand-over. Heavy hits and the finishing blow are its key moments.
        cameraModule.CreateDuel(targetManager, condition, clientState, gamepadState, gameConfig, () => PrivateDirectorActive);
        combatEvents.DamageLanded += duelCamera.NoteDamage;
        // The automatic death shot (Directed and Duel): told when the death animation starts (the ragdoll is armed with
        // it), and ended at once by a reset.
        combatEvents.BeforePlayerDeath += cameraModule.DeathShots.OnDeathAnimation;
        combatEvents.SimulationReset += cameraModule.DeathShots.OnSimulationReset;
        actorsModule.WireActorCallbacks(chatGui);

        // Re-register alive spawned NPCs on sim start (they're removed from
        // npcSelector by DeselectAll during StopSimulation). For real
        // first-time starts this just re-populates the selector so
        // NpcAiController can tick the existing spawns.
        combatEvents.SimulationStarted += cameraModule.SwitchToDirectedCameraForBattle;   // (SimulationStarted #2)
        // (Reset also fires on Stop, when the simulation is no longer active: only a reset mid-battle counts.) (SimulationReset #5)
        combatEvents.SimulationReset += () =>
        {
            if (combatEngine.State.IsActive)
                cameraModule.SwitchToDirectedCameraForBattle();
        };
        combatEvents.SimulationStarted += () =>                                            // (SimulationStarted #3)
        {
            foreach (var npc in npcSpawner.SpawnedNpcs)
            {
                if (npc.IsSpawned && npc.BattleChara != null)
                    npcSelector.RegisterSpawnedNpc(npc, ignoreMaxTargets: npcSpawner.SpawnModeActive);
            }
        };

        // On sim stop or reset: despawn every virtual enemy and queue a
        // fresh spawn with the same params at a NEW randomized position
        // around the player (regenerate, not revive-in-place).
        // Reason — humanoid clone state gets left in a broken blend-lock
        // state by the cinema cleanup (see RegenerateAll doc), and a
        // fresh CopyFromCharacter clone is the only known fix.
        //
        // ResetState doesn't call DeselectAll so the selector still holds
        // references to NPCs we're about to despawn. Explicitly unregister
        // them first to avoid dangling pointers.                                 (SimulationReset #6)
        combatEvents.SimulationReset += () =>
        {
            ResetPrivateDirectors();
            corpseModule.DeactivateAllNpcRagdolls();
            weaponDropController.RemoveAll();
            dismembermentController.RemoveAll();
            npcScaleController.Reset();
            devExperimental.ResetTransientState();
            corpseModule.MountRagdolls.Clear();
            enemyControlController.Despawn();
            dynamicCameraController.Reset();

            // Keep companions across a combat *reset* (IsActive stays true) — revive/heal
            // them instead of despawning. Stopping the simulation (IsActive false) always despawns.
            if (combatEngine.State.IsActive)
                companionManager.ResetForCombatReset();
            else
                companionManager.DespawnAll();

            if (npcSpawner.SpawnedNpcs.Count > 0)
            {
                log.Info($"Sim reset — despawning and re-queuing {npcSpawner.SpawnedNpcs.Count} virtual enemies.");

                foreach (var npc in new List<SimulatedNpc>(npcSpawner.SpawnedNpcs))
                    npcSelector.UnregisterSpawnedNpc(npc);

                npcSpawner.RegenerateAll();
            }

            // Armor Detachment: what came off is put back on everyone still here (the player, allies kept
            // across the reset, enemies that are not regenerated). After the despawns above, so nothing is
            // written to an actor that is being removed.
            armorDetachmentController.Reset(restoreOutfits: true);
            armorDetachmentByHp.Rearm();
        };

        combatEvents.EnemyDied = corpseModule.OnNpcDeathRagdoll;
        combatEvents.PlayerDied = addr =>
        {
            OnPrivateEffectsKo();
            weaponDropController.SpawnFor(addr); // at the moment of death, not after the ragdoll delay
            armorDetachmentController.StripOnKo(addr); // now ("On KO") or when the ragdoll starts
            if (config.DismemberPocBones is { Count: > 0 })
            {
                // PC Dismemberment "Timing": at the death (the parts are hidden on the body from now on, while
                // the death animation plays), or the moment the ragdoll's physics starts (it hides them itself).
                var atDeath = config.DismemberTiming == SeparationTiming.OnDeath;
                if (atDeath)
                    dismembermentController.HideOnBodyUntilRagdoll(addr, config.DismemberPocBones);
                if (config.EnableDismemberRollaway)
                {
                    // Capture the player's LIVE Glamourer state once (null if Glamourer absent) and spawn one
                    // separated-part clone per selected part.
                    var playerIdx = objectTable.LocalPlayer?.ObjectIndex ?? 0;
                    var glam = glamourerIpc.GetStateBase64((int)playerIdx);
                    log.Info($"Dismember: glamour capture playerIdx={playerIdx} len={(glam?.Length ?? -1)}");
                    foreach (var bone in config.DismemberPocBones)
                        dismembermentController.SpawnFor(addr, bone, glam, waitForRagdoll: !atDeath);
                }
            }
            devExperimental.OnPlayerDeath(addr);

            // Remember the killer: Enemy Control takes over one enemy only once the battle is lost
            // (Battle/KillerPossession.cs, the war tick), never while the fight is undecided.
            battleModule.OnLordFell(combatEngine.LastPlayerKillerEntityId);
        };

        safetyDevModule.CreateHookSafetyChecker(pluginInterface);

        // Safety — enable hooks immediately; they gate on internal state
        combatModule.CreateUseActionHook(gameInterop);
        useActionHook.Enable();
        movementBlockHook.Enable();
        // The cold-zone breath stops on simulated bodies (the game only stops it for Mode == Dead).
        coldBreathSuppressor = new Effects.ColdBreathSuppressor(gameInterop, sigScanner, combatEngine, npcSelector, actorsModule.Roster,
            dismembermentController.IsHelperClone, log);
        deathMusicMute = new Effects.DeathMusicMute(new Effects.GameMusicMuteSwitch(gameConfig), line => log.Info(line));

        activeCameraController.SetActive(config.EnableActiveCamera);

        // GUI
        presentationModule.CreateMainWindow(clientState, dataManager, chatGui);
        // Enemy voices. Subscriptions are additive (+=) and registered after the constructor's own
        // assignments, so they never replace another listener.
        presentationModule.CreateVoice(dataManager);
        combatModeRouter.AttackCommitted += (npc, request) => voiceDirector.NotifyAttackCommitted(npc, request);
        combatEvents.SimulationReset += voiceDirector.Reset;                     // (SimulationReset #7)
        // Stories speak through the same bubbles; enemy lines wait until the scene is over.
        voiceDirector.LinesSuppressed = () => PrivateDirectorActive;
        // Only a story's performer is held back, and only while the story runs, so it never talks
        // over its own lines. Enemy Control possesses the killer on every defeat; that actor is
        // often the last enemy standing and must still gloat.
        voiceDirector.IsActorReserved = addr => PrivateDirectorActive && enemyControlController.ControlsNpc(addr);
        mainWindow.DrawFightOnly = DrawFightOnly;
        mainWindow.CanBailScene = CanBailScene;
        mainWindow.BailScene = BeginBail;
        mainWindow.VoiceDirector = voiceDirector;
        InitPrivateDirectors();
        InitStoryMode();
        AttachPrivateEffects();
        presentationModule.CreateHpBarsAndDamageNumbers(gameGui, clientState);
        combatEvents.DamageLanded += damageNumbers.Add;
        combatEvents.DamageLanded += hpBarOverlay.NoteDamage;
        hpBarOverlay.PlayerTarget = () => targetManager.Target?.Address ?? nint.Zero;
        combatEvents.SimulationReset += damageNumbers.Clear;                     // (SimulationReset #8)
        // The battle's end: the fight over the lord's body, then the banner after the crowd's reaction.
        battleModule.CreateCorpseSeizure();
        // A seizer struck at the body knocks the seizing back; its bar above the body.
        combatEvents.DamageLanded += battleModule.NoteDamage;
        hpBarOverlay.SeizureBar = battleModule.SeizureBar;
        // (OutcomeDecided #2: after whatever is there now, as it always was — written as a wrapper of the
        // previous handler rather than +=, exactly as before the split.)
        var previous = combatEvents.OutcomeDecided;
        combatEvents.OutcomeDecided = playerWon =>
        {
            previous?.Invoke(playerWon);
            battleModule.ShowOutcome(playerWon);
        };
        combatEvents.OutcomeDecided += cutsceneShots.OnOutcome;                  // (OutcomeDecided #3)
        combatEvents.SimulationReset += battleModule.ResetWar;                   // (SimulationReset #9)
        combatEvents.SimulationStarted += () =>
        {
            ResetBattleMusic();
            linkedCombat = false;
            musicBattle = mainWindow.StartingQuestBattle;
            questEngagePending = questSession = musicBattle != 0;
        };
        combatEvents.SimulationReset += () => { if (!combatEngine.IsActive) localScene = false; };
        combatEvents.SimulationReset += ResetBattleMusic;
        combatEvents.OutcomeDecided += _ => { musicFinished = true; ReleaseBattleMusic(); };
        combatEvents.SimulationReset += () => questEngagePending = questSession = combatEngine.IsActive && questSession;
        presentationModule.CreateOverlays(gameGui, clientState, hadExistingConfig);

        // Register
        commandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Combat Simulator.\n" +
                          "/combatsim professional - Open Professional Mode settings\n" +
                          "/combatsim start - Start combat simulation\n" +
                          "/combatsim stop - Stop combat simulation\n" +
                          "/combatsim reset - Reset combat state\n" +
                          "/combatsim recover - Force reset the local player's animation state\n" +
                          "/combatsim export-actions - Export player action data to Actions.json",
        });

        pluginInterface.UiBuilder.Draw += OnDrawTimed;
        pluginInterface.UiBuilder.OpenMainUi += OnOpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi += OnOpenConfig;
        framework.Update += OnFrameworkUpdateTimed;
        clientState.TerritoryChanged += OnTerritoryChanged;

        log.Info("Combat Simulator loaded. [virtual-enemies: humanoid clone-from-player bootstrap]");
    }

    public void Dispose()
    {
        // First, while the travel state is intact: leave Hyperborea recoverable (Plugin.SceneTravel).
        DisposeSceneTravel();
        ReleaseSceneClimate();
        ReleaseBattleMusic();
        storyMode?.Dispose();
        sceneProbe?.Dispose();
        mountProbe?.Dispose();
        Animation.BodyTypeAnimationFallback.Shutdown();
        framework.Update -= OnFrameworkUpdateTimed;
        clientState.TerritoryChanged -= OnTerritoryChanged;
        pluginInterface.UiBuilder.Draw -= OnDrawTimed;
        pluginInterface.UiBuilder.OpenMainUi -= OnOpenMainUi;
        pluginInterface.UiBuilder.OpenConfigUi -= OnOpenConfig;
        commandManager.RemoveHandler(CommandName);

        // Game-state cleanup touches live game objects (despawn, restore animations/visibility).
        // On game CLOSE, Dispose runs after the game has freed those objects, so doing it would
        // dereference freed memory and crash. Only do it while a session is alive (plugin unload
        // while playing); on close the game frees everything itself.
        if (Core.Services.ObjectTable.LocalPlayer != null)
        {
            devExperimental.RestoreOcclusion();
            corpseModule.DeactivateAllNpcRagdolls();
            npcSpawner.SpawnModeActive = false;
            companionManager.DespawnAll();
            spectatorController.DespawnAll();
            npcSpawner.DespawnAll();
            combatEngine.StopSimulation();
            npcSelector.DeselectAll();
        }

        // Resource disposal (BEPU sims, hooks, event handlers) — always safe; any game-memory
        // access inside is itself guarded.
        // The breath hook first: its detour reads the engine, the selector and the allies.
        coldBreathSuppressor?.Dispose();
        // Give the music back if a mute of ours is still on (unload, hot reload, game close).
        deathMusicMute?.Release("plugin unloaded");
        companionManager.Dispose();
        spectatorController.Dispose();
        npcScaleController.Dispose();
        playerWeaponVisibilityController.Dispose();
        DisposePrivateEffects();
        arrowImpactController.Dispose();
        worldGeometryPreview.Dispose();
        navMesh.Dispose();
        worldGeometryRenderer.Dispose();
        npcSpawner.Dispose();
        useActionHook.Dispose();
        hardTargetGuard.Dispose();
        movementBlockHook.Dispose();
        combatLogWindow.Dispose();
        hpBarOverlay.Dispose();
        mainWindow.Dispose();
        virtualEnemyLookAt.Dispose();
        npcAiController.Dispose();
        npcCorpseFootIkSolver.Dispose();
        combatEngine.Dispose();
        devExperimental.Dispose();
        corpseModule.MountRagdolls.Dispose();
        enemyControlController.Dispose();
        armorDetachmentByHp.Dispose();
        corpseModule.TriggerProfiles.Dispose();
        armorDetachmentController.Dispose();
        ragdollController.Dispose();
        weaponDropController.Dispose();
        dismembermentController.Dispose();
        // Any ragdoll recording still open is closed with the plugin.
        RagdollRecordingSession.Stop();
        boneTransformService.Dispose();
        cutsceneShots.Dispose();
        duelCamera.Dispose();
        cameraModule.DeathShots.Dispose();
        dynamicCameraController.Dispose();
        gameCameraUpdateHook.Dispose();
        cameraModeCoordinator.Reset();
        activeCameraController.Dispose();
        animationController.Dispose();
        npcSelector.Dispose();

        log.Info("Combat Simulator unloaded.");
#if !PUBLIC_BUILD
        teeLog.Dispose();
#endif
    }

    private void OnCommand(string command, string args)
    {
        var parts = args.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            config.ShowMainWindow = !config.ShowMainWindow;
            config.Save();
            return;
        }

        bool privateCommandHandled = false;
        TryPrivateCommand(parts, ref privateCommandHandled);
        if (privateCommandHandled) return;

        switch (parts[0].ToLowerInvariant())
        {
            case "navmesh":
                {
                    // Build and look at the navigation mesh.
                    var navCommand = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "status";
                    var navPlayer = Services.ObjectTable.LocalPlayer;
                    if (navCommand == "build" && navPlayer != null)
                    {
                        navMesh.Build(navPlayer.Position, clientState.TerritoryType);
                        navMesh.ShowDebug = true;
                    }
                    else if (navCommand == "show") navMesh.ShowDebug = true;
                    else if (navCommand == "hide") navMesh.ShowDebug = false;
                    else if (navCommand == "clear") navMesh.Clear();
                    else if (navCommand == "floor" && navPlayer != null)
                    {
                        var floorText = navMesh.TryFloor(navPlayer.Position, 2f, out var floor, out _)
                            ? $"floor under you at y {floor.Y:F2} (you are at {navPlayer.Position.Y:F2})"
                            : "no floor under you within 2 m";
                        chatGui.Print($"[CombatSim] Navigation mesh: {floorText}");
                        log.Info($"NavMesh: {floorText} at {navPlayer.Position}");
                    }
                    chatGui.Print($"[CombatSim] Navigation mesh: {navMesh.Status}" + (navMesh.ShowDebug ? " (shown)" : ""));
                    break;
                }

            case "ragdollrec":
                {
                    // Record ragdoll runs for offline replay (Tests/RagdollReplay).
                    var recCommand = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "status";
                    var recText = recCommand switch
                    {
                        "start" => RagdollRecordingSession.Start(),
                        "stop" => RagdollRecordingSession.Stop(),
                        _ => RagdollRecordingSession.Status(),
                    };
                    chatGui.Print($"[CombatSim] Ragdoll recording: {recText}");
                    break;
                }

            case "cutprobe":
                {
                    // Passive calibration of the cutscene lens: record the real camera
                    // while one of the game's own cutscenes plays. Read-only.
                    var probeCommand = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "status";
                    var probeText = probeCommand switch
                    {
                        "start" => cutsceneShots.Probe.Start(),
                        "stop" => cutsceneShots.Probe.Stop(),
                        _ => cutsceneShots.Probe.Status(),
                    };
                    chatGui.Print($"[CombatSim] Cutscene probe: {probeText}");
                    break;
                }

            case "sceneprobe":
                {
                    // Read-only: what the game's scene looks like now (conditions, player, object table, cameras,
                    // input, cutscene, this plugin's state), as "SceneProbe:" lines in dalamud.log.
                    sceneProbe ??= new SceneProbe(pluginInterface, framework, clientState, Services.ObjectTable,
                        Services.Condition, Services.GameGui, Services.DataManager, log, SceneProbePluginState);
                    var sceneCommand = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "";
                    var sceneText = sceneCommand switch
                    {
                        "start" => sceneProbe.Start(),
                        "stop" => sceneProbe.Stop(),
                        _ => sceneProbe.Snapshot(),
                    };
                    chatGui.Print($"[CombatSim] Scene probe: {sceneText}");
                    break;
                }

            case "mountprobe":
                {
                    // Read-only: the mounted player's visibility gates, attach state and (after a mounted death) the
                    // rider / mount ragdoll roots, as "MountProbe:" lines in dalamud.log.
                    mountProbe ??= new MountProbe(framework, Services.Condition, log, boneTransformService,
                        activeCameraController, () => ragdollController, () => corpseModule.MountRagdolls.Ragdolls.Values, combatEvents);
                    var mountCommand = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "";
                    var mountText = mountCommand switch
                    {
                        "start" => mountProbe.Start(),
                        "stop" => mountProbe.Stop(),
                        _ => mountProbe.Status(),
                    };
                    chatGui.Print($"[CombatSim] Mount probe: {mountText}");
                    break;
                }

            case "geometry":
                var geometryCommand = parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : "status";
                if (geometryCommand == "marker" && clientState.IsLoggedIn && Services.ObjectTable.LocalPlayer is { } geometryPlayer)
                {
                    var markerOrigin = boneTransformService.GetBoneWorldPos(geometryPlayer.Address, "j_kao") ??
                        (geometryPlayer.Position + Vector3.UnitY * 1.3f);
                    worldGeometryPreview.Show(markerOrigin);
                }
                else if (geometryCommand == "clear") worldGeometryPreview.Clear();
                chatGui.Print($"[CombatSim] World geometry: {worldGeometryPreview.Status}");
                log.Info($"World geometry API preview: {worldGeometryPreview.Status}");
                break;

            case "start":
                // The one barrier check every start and spawn path makes (Safety/SafetyBarriers.cs); a command
                // cannot ask, so it refuses.
                if (safetyBarriers.FirstDown is { } down)
                {
                    chatGui.PrintError($"[CombatSim] Cannot start: a client-side safety barrier is down ({down}). " +
                                       "Simulated combat could reach the server. See the Diagnose tab.");
                    break;
                }
                combatEngine.StartSimulation();
                if (combatEngine.IsActive)
                    chatGui.Print("[CombatSim] Combat simulation started.");
                break;

            case "stop":
                combatEngine.StopSimulation();
                chatGui.Print("[CombatSim] Combat simulation stopped.");
                break;

            case "reset":
                combatEngine.ResetState();
                chatGui.Print("[CombatSim] Combat state reset.");
                break;

            case "recover":
                if (AnimationController.PlayerBusyReason() is { } busy)
                {
                    chatGui.PrintError($"[CombatSim] Not recovered: you are {busy}. Try again when you are not.");
                    break;
                }
                ragdollController.Deactivate();
                animationController.RecoverPlayerAnimationState();
                chatGui.Print("[CombatSim] Player animation state recovered.");
                break;

            case "professional":
            case "pro":
            case "settings":
                config.ShowProfessionalWindow = true;
                config.Save();
                break;

            case "export-actions":
            case "exportactions":
                ExportActionDatabase();
                break;

            default:
                config.ShowMainWindow = !config.ShowMainWindow;
                config.Save();
                break;
        }
    }

    /// <summary>This plugin's own state for the scene probe's snapshot: one line, read-only.</summary>
    private string SceneProbePluginState()
    {
        var spawned = 0;
        foreach (var npc in npcSpawner.SpawnedNpcs)
            if (npc.IsSpawned) spawned++;
        return $"simulation={(combatEngine.IsActive ? "running" : "stopped")}" +
               $" enemies={spawned}/{npcSpawner.SpawnedNpcs.Count} (pending {npcSpawner.PendingCount}, spawnMode={npcSpawner.SpawnModeActive})" +
               $" selected={npcSelector.SelectedNpcs.Count}" +
               $" allies={companionManager.Companions.Count} (pending {companionManager.PendingCount})" +
               $" spectators={spectatorController.LiveCount} (pending {spectatorController.PendingCount})" +
               $" barriers={(safetyBarriers.FirstDown is { } down ? "DOWN: " + down : "all up")}" +
               $" cameraOwner={cameraModeCoordinator.CurrentOwner}" +
               $" cutprobe={(cutsceneShots.Probe.Active ? "recording" : "off")}" +
               $" privateDirector={PrivateDirectorActive}";
    }

    private void ExportActionDatabase()
    {
        var exporter = new Simulation.ActionDatabaseExporter(Core.Services.DataManager, log);
        var result = exporter.Export();
        if (result.Success)
        {
            actionDataProvider.ReloadDatabase();
            chatGui.Print($"[CombatSim] Exported {result.Count} player damage actions to {result.Path}");
            if (!string.IsNullOrEmpty(result.AttackTypeSummary))
                chatGui.Print($"[CombatSim] AttackTypes: {result.AttackTypeSummary}");
        }
        else
        {
            chatGui.PrintError($"[CombatSim] Action export failed: {result.Error}");
        }
    }

    /// <summary>The windows and overlays (<see cref="PresentationModule.OnDraw"/>).</summary>
    private void OnDraw()
    {
        presentationModule.OnDraw(clientState);
        if (clientState.IsLoggedIn) storyMode?.Draw();
        DrawReplayTest();
    }

    private void OnOpenMainUi()
    {
        config.ShowMainWindow = true;
        config.Save();
    }

    private void OnOpenConfig()
    {
        config.ShowProfessionalWindow = true;
        config.Save();
    }

    /// <summary>
    /// The per-frame list:
    /// every module's tick, in the one order they run. Allies (in the companion manager's tick)
    /// act before the crowd steps and run outside a battle too; enemies act after it, only in a battle;
    /// the war rules write the seizers before the enemy AI reads them in the same frame.
    /// </summary>
    private void OnFrameworkUpdate(IFramework fw)
    {
        try
        {
            // The plugin only operates in-world. On the title / character-select
            // screens the visible character is just a preview model — cloning or
            // spawning against it (companion sensing, etc.) crashes the game — so
            // run nothing until logged in, and tear down on logout.
            var loggedIn = clientState.IsLoggedIn;
            if (wasLoggedIn && !loggedIn)
                HandleLoggedOut();
            wasLoggedIn = loggedIn;
            TickSceneExit();
            ObserveReplay();
            if (climateZone != 0 && (!loggedIn || !combatEngine.IsActive || climateZone != clientState.TerritoryType))
                ReleaseSceneClimate();
            TickBattleMusic(loggedIn);
            TickDeathMusic(loggedIn);
            if (!loggedIn)
                return;
            StopForRealFight();
            TickPrivateCommandBridge();

            // Real wall-clock delta for all per-frame simulation. The framework fires
            // once per rendered frame at whatever framerate the game runs; using a fixed
            // 1/60 made every AI behavior (movement, attack cadence, casts, cooldowns,
            // DPS) run fast above 60fps and slow below it. Clamp out loading/hitch gaps.
            var deltaTime = Math.Clamp((float)fw.UpdateDelta.TotalSeconds, 0f, 0.1f);
            NoteFrameCost((float)fw.UpdateDelta.TotalSeconds);

            // Scan for hook conflicts once after all plugins have loaded
            if (!hookSafetyScanned)
            {
                hookSafetyScanned = true;
                hookSafetyChecker.Scan();
            }

            // Validate selected NPCs still exist
            npcSelector.Tick();

            // Process queued spawns and pending draw enables (works outside combat)
            npcSpawner.Tick();
            if (questEngagePending && combatEngine.IsActive && npcSpawner.PendingCount == 0 &&
                !combatEngine.IsEnemyInitiationSuppressed)
            {
                questEngagePending = false;
                if (npcSpawner.SpawnedNpcs.Count == 0)
                {
                    chatGui.PrintError("[CombatSim] No quest opponents spawned. Battle stopped.");
                    combatEngine.StopSimulation();
                    return;
                }
                combatEngine.EngageAllIdleEnemies();
                log.Info($"QuestBattle: engaged {npcSpawner.SpawnedNpcs.Count} opponents");
            }
            companionManager.Tick(deltaTime, npcSelector.SelectedNpcs);
            actorsModule.ProcessPendingGlamourerApplies();
            // After the spawners: none of the simulation's own actors is left as a game target, and they are
            // targetable only while a simulation runs with every safety barrier up.
            combatModule.FakeActors.Tick();

            animationController.Tick(deltaTime);
            // Committing a detachment writes the source's equipment and spawns clones; the game frees actors during an
            // area change while the local player is still there, so it waits (Core.AreaChange).
            if (!Core.AreaChange.InProgress)
            {
                armorDetachmentController.Tick(deltaTime);
                armorDetachmentByHp.Tick(deltaTime); // the player's HP lines; same pause as the detachment
            }
            else if (armorDetachmentController.HasWork) Core.AreaChange.NoteSkipped("armour detachment paused");
            // Ragdoll Trigger Profiles: Penumbra temporary settings + the player's redraw, only at a safe moment.
            corpseModule.TriggerProfiles.Tick(deltaTime);

            // Camera controllers run independently of combat. Submitters tick first,
            // then the coordinator resolves priority and writes the camera once, and
            // the orbit hook host reflects whether any mode supplies an orbit center.
            dynamicCameraController.Tick(deltaTime);
            duelCamera.Tick(deltaTime);
            cameraModule.DeathShots.Tick(deltaTime);
            TickPrivateDirectors(deltaTime);
            cutsceneShots.Tick(deltaTime);
            gameCameraUpdateHook.Tick();
            cameraModeCoordinator.Apply(deltaTime);
            activeCameraController.SetModeActive(cameraModeCoordinator.WantsOrbitHook);
            activeCameraController.Tick(deltaTime);

            // Guard + telegraphs: ticked centrally so no single controller owns their
            // lifecycle (inert when nothing is active).
            if (!PrivateDirectorActive)
            {
                playerGuardController.Tick(deltaTime);
                telegraphSystem.Tick(deltaTime);
                enemyAreaMarkers.Tick(deltaTime);
            }

            // Action combat loop (player combo/guard + enemy telegraphs). Runs every
            // frame so guard windows are cleared even when the sim is not active.
            if (!PrivateDirectorActive) actionModeController.Tick(deltaTime);

            // Hit feedback (camera punch decay + hitstop restore). Runs every frame.
            hitFeedbackController.Tick(deltaTime);

            // Standalone spectator crowds and world-level dev features continue to process
            // outside combat simulations.
            spectatorController.Tick(deltaTime);
            devExperimental.TickWorld(deltaTime);
            npcScaleController.Tick();
            arrowImpactController.Tick();
            // A battle moves its actors on the plugin's own navigation mesh, kept around the player.
            if (combatEngine.IsActive && Services.ObjectTable.LocalPlayer is { } meshPlayer)
                navMesh.EnsureAround(meshPlayer.Position, clientState.TerritoryType);
            navMesh.Tick(deltaTime, Services.ObjectTable.LocalPlayer?.Position);
            worldGeometryRenderer.Tick();
            worldGeometryPreview.Tick(deltaTime);
            TickPrivateEffects(deltaTime);
            // Before the active gate: the director clears its state when the fight ends. Inert when voices are off.
            presentationModule.TickVoice(deltaTime);

            // One step of the crowd for everyone it moves: allies (who set their goals above, and move
            // outside a battle too) and enemies (who set theirs after the previous step).
            crowdMover.Update(deltaTime);

            // Riding with Exact character & mount collision on: the mount's surface is captured before any death needs it.
            corpseModule.MountRagdolls.PrewarmMountCollision(corpseModule.PlayerRagdoll);

            if (!combatEngine.IsActive)
                return;

            // Safety: verify UseAction hook is still healthy.
            // If the hook is gone, actions would pass through to the server unintercepted.
            if (!useActionHook.IsHealthy)
            {
                log.Error("An action hook (UseAction / UseActionLocation) is no longer healthy — emergency stopping simulation to prevent server packets.");
                chatGui.PrintError("[CombatSim] SAFETY: an action interceptor failed. Simulation stopped to prevent server communication.");
                combatEngine.StopSimulation();
                return;
            }

            if (PrivateDirectorActive)
            {
                // A director drives the battle now: no killer is taken over after it ends.
                battleModule.CancelKillerPossession();
                return;
            }
            mapEnemyController.Tick(deltaTime);
            combatEngine.Tick(deltaTime);
            // Dev-only (hidden unless the dev features are unlocked; never in a public build).
            if (config.DevHpDrainEnabled && mainWindow.DevExperimentalUnlocked)
                combatEngine.DrainPlayerHp(config.DevHpDrainPercentPerSecond, deltaTime);
            corpseModule.ProcessPendingNpcRagdolls(deltaTime);
            battleModule.TickWar(deltaTime);
            npcAiController.Tick(deltaTime, npcSelector.SelectedNpcs);
            // Remaining experimental dev ticking (Victory/Hold + occlusion hide).
            devExperimental.Tick(deltaTime);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Error in framework update, stopping simulation.");
            combatEngine.StopSimulation();
        }
    }

    /// <summary>
    /// A running simulation ends as soon as the player is in a real fight: it swallows the player's actions.
    /// Judged from the game's state every frame, whatever drives the battle. The same full stop as Fast Combat's
    /// Stop: the simulation's reset ends the directors, camera shots and ragdolls and puts armour back, and the
    /// opponents and allies leave. Spectators and world effects are not part of a battle and stay. During an area
    /// change it waits, since the game is freeing actors then.
    /// </summary>
    private void StopForRealFight()
    {
        if (!combatEngine.IsActive || !SafetyBarriers.InRealFight || Core.AreaChange.InProgress)
            return;
        log.Info("The player is in a real fight: auto-stopping combat simulation.");
        chatGui.Print("[CombatSim] You are in a real fight. Combat simulation stopped.");
        mainWindow.StopFastCombat(print: false);
    }

    private void OnTerritoryChanged(uint territoryId)
    {
        ResetPrivateDirectors();
        ClearPrivateEffects();
        worldGeometryPreview.Clear();
        navMesh.Clear();
        worldGeometryRenderer.ClearAll();
        // Despawn client-spawned NPCs first (they don't survive zone changes)
        npcSpawner.SpawnModeActive = false;
        if (npcSpawner.SpawnedNpcs.Count > 0)
        {
            npcSpawner.DespawnAll();
            log.Info("Despawned all client NPCs on zone change.");
        }

        corpseModule.DeactivateAllNpcRagdolls();
        weaponDropController.RemoveAll();
        dismembermentController.RemoveAll();
        armorDetachmentController.Reset(restoreOutfits: false);
        armorDetachmentByHp.Rearm();
        npcScaleController.Reset();
        spectatorController.DespawnAll();
        devExperimental.ResetWorldState();
        corpseModule.MountRagdolls.Clear();
        enemyControlController.Despawn();
        cutsceneShots.Stop("zone change");
        duelCamera.Stop("zone change");
        cameraModule.DeathShots.Stop("zone change");
        dynamicCameraController.Reset();

        if (combatEngine.IsActive)
        {
            log.Info($"Territory changed to {territoryId} — auto-stopping combat simulation.");
            chatGui.Print("[CombatSim] Zone changed. Combat simulation stopped.");
            combatEngine.StopSimulation();
        }
        deathMusicMute.Release("zone change");
    }

    /// <summary>
    /// "Stop music while you are down": silent while the option is on, a simulated battle runs and the player is
    /// down in it. Anything else (revive, reset, new battle, stop, option off, logout) gives the music back.
    /// </summary>
    private void TickDeathMusic(bool loggedIn)
    {
        string reason;
        if (!loggedIn) reason = "logged out";
        else if (!config.StopMusicWhileDown) reason = "option turned off";
        else if (!combatEngine.IsActive) reason = "simulation stopped";
        else if (combatEngine.State.PlayerState.IsAlive) reason = "player back up (revive / reset / new battle)";
        else reason = string.Empty;
        deathMusicMute.Update(reason.Length == 0, reason);
    }

    /// <summary>
    /// Tear down all world-bound state when the player logs out (returns to the
    /// title / character-select screen). Wrapped defensively because the game is
    /// already destroying the world at this point.
    /// </summary>
    private void HandleLoggedOut()
    {
        ResetPrivateDirectors();
        ClearPrivateEffects();
        worldGeometryPreview.Clear();
        worldGeometryRenderer.ClearAll();
        try
        {
            npcSpawner.SpawnModeActive = false;
            corpseModule.DeactivateAllNpcRagdolls();
            weaponDropController.RemoveAll();
            dismembermentController.RemoveAll();
            armorDetachmentController.Reset(restoreOutfits: false);
            armorDetachmentByHp.Rearm();
            corpseModule.TriggerProfiles.OnLoggedOut();
            npcScaleController.Reset();
            spectatorController.DespawnAll();
            devExperimental.ResetWorldState();
            corpseModule.MountRagdolls.Clear();
            enemyControlController.Despawn();
            cutsceneShots.Stop("logged out");
            duelCamera.Stop("logged out");
            cameraModule.DeathShots.Stop("logged out");
            dynamicCameraController.Reset();
            npcSpawner.DespawnAll();
            companionManager.DespawnAll();
            if (combatEngine.IsActive)
                combatEngine.StopSimulation();
            log.Info("Logged out — combat simulation state cleared.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Error cleaning up combat state on logout.");
        }
    }
}
