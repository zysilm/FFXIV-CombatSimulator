// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Companions;
using CombatSimulator.Integration;
using CombatSimulator.Npcs;
using CombatSimulator.Safety;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using GamePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace CombatSimulator.Simulation;

public class CombatLogEntry
{
    public float Timestamp { get; set; }
    public string Message { get; set; } = string.Empty;
    public CombatLogType Type { get; set; }
}

public partial class CombatEngine : IDisposable, Combat.ICombatLoopEngine, ICombatActivity
{
    private readonly ActionDataProvider actionDataProvider;
    private readonly DamageCalculator damageCalculator;
    private readonly ICombatPresentation animationController;
    private readonly MovementBlockHook movementBlockHook;
    private readonly ICombatEngineSettings config;
    private readonly Combat.IEnemySelection npcSelector;
    // Who is on the player's side, and who fights whom (built before the engine).
    private readonly Combat.CombatRoster roster;
    private readonly Combat.TargetingService targeting;
    private readonly IClientState clientState;
    private readonly IPluginLog log;
    private readonly IPlayerRagdoll ragdollController;
    private readonly HitSettlement settlement;
    /// <summary>Optional cinematic victory sequence (dev-only); set after construction. Null = none.</summary>
    public IVictorySequence? VictorySequence { private get; set; }
    private bool playerDeathTriggered;
    // One latch per outcome. The player-win latch re-arms when a living enemy joins (a new wave) and
    // the enemy-win latch when the player is revived, so one session can resolve more than once.
    private bool playerVictoryTriggered;
    private bool enemyVictoryTriggered;
    private bool instantRagdollOverride;

    public SimulationState State { get; } = new();
    public bool IsActive => State.IsActive;
    /// <summary>The war-rule switches as named queries, read live.</summary>
    public Battle.BattleRules Rules { get; }
    public List<CombatLogEntry> CombatLog { get; } = new();
    /// <summary>The engine's notifications, subscribed by the composition root.</summary>
    public CombatEvents Events { get; } = new();
    public Action? OnSimulationStarted { get => Events.SimulationStarted; set => Events.SimulationStarted = value; }
    /// <summary>
    /// An enemy's current target, as the allies' controller draws it (CombatCompanionManager.SelectEnemyTarget).
    /// The one query still handed over after construction: the draw reads the allies' controller (the player's
    /// focus, the allies' damage, the rule parts' holders and weights, the positions through its world), and
    /// that controller is built on this engine.
    /// </summary>
    public Func<SimulatedNpc, SimulatedEntityState?>? ResolveNpcTarget { get; set; }
    /// <summary>An ally's character address (the roster's).</summary>
    public Func<uint, nint?>? ResolveExternalEntityAddress { get; }
    /// <summary>The allies take part and one of them is alive (the roster's).</summary>
    public Func<bool>? HasLivingCompanions { get; }
    /// <summary>
    /// Action Mode: returns true while the target enemy is committed to a telegraphed
    /// attack (winding up), so the hit-reaction flinch is suppressed (super-armor) and
    /// rapid player hits don't visually stunlock it. Wired to TelegraphSystem.
    /// </summary>
    public Func<uint, bool>? IsTargetSuperArmored { get; set; }
    /// <summary>Dev seam: suppress every non-player route that would put an idle enemy into combat.</summary>
    public Func<bool>? ShouldSuppressEnemyInitiation { private get; set; }
    public bool IsEnemyInitiationSuppressed => ShouldSuppressEnemyInitiation?.Invoke() == true;
    /// <summary>Dev seam: consume a player attack before resources, damage, animation, or feedback.</summary>
    public Func<uint, ulong, bool>? PlayerAttackReplacement { private get; set; }
    /// <summary>Fired only after a player attack has successfully dealt damage to an enemy.</summary>
    public Action? OnPlayerAttackLanded { get; set; }
    // Fired when an NPC's attack lands on the (still-alive) player; argument is the
    // attacker's simulated entity id.
    public Action<uint>? OnPlayerHitByNpc { get => Events.PlayerHitBy; set => Events.PlayerHitBy = value; }
    /// <summary>Fired whenever an enemy hit deals damage to the player, including the killing blow.</summary>
    public Action? OnPlayerDamagedByNpc { get => Events.PlayerDamaged; set => Events.PlayerDamaged = value; }
    public string LastPlayerDefeatedBy { get; private set; } = string.Empty;
    /// <summary>Address of the NPC that landed the killing blow on the player (0 if none).</summary>
    public nint LastPlayerKillerAddress { get; private set; }
    /// <summary>Simulated entity id of the killer, so it stays resolvable through the
    /// NpcSelector even if the raw address goes stale (0 if none).</summary>
    public uint LastPlayerKillerEntityId { get; private set; }

    /// <summary>
    /// Fired at the end of StopSimulation and ResetState — i.e. whenever the
    /// combat session is ended or cleared. Used by the plugin to despawn
    /// virtual enemies and re-queue them fresh, because humanoid clone state
    /// gets broken by the cinema cleanup path and the only reliable fix is
    /// a fresh CopyFromCharacter on the next spawn.
    /// </summary>
    public Action? OnSimulationReset { get => Events.SimulationReset; set => Events.SimulationReset = value; }

    /// <summary>
    /// Fired when a simulated NPC dies, passing the NPC's character address.
    /// Subscribers handle ragdoll physics and weapon drop (both with the ragdoll-activation delay).
    /// </summary>
    public Action<nint>? OnNpcDeathRagdoll { get => Events.EnemyDied; set => Events.EnemyDied = value; }

    /// <summary>
    /// Fired when the local player dies in the simulation, passing the player's address.
    /// Subscribers handle ragdoll physics and weapon drop (both with the ragdoll-activation delay).
    /// </summary>
    public Action<nint>? OnPlayerDeath { get => Events.PlayerDied; set => Events.PlayerDied = value; }

    /// <summary>
    /// Fired immediately before the local player death animation starts.
    /// Experimental modules use this for source objects that must be sampled before
    /// the death pipeline changes the player's visual state.
    /// </summary>
    public Action? BeforePlayerDeath { get => Events.BeforePlayerDeath; set => Events.BeforePlayerDeath = value; }

    // Configuration (set from plugin config)
    private bool EnableCriticalHits => config.EnableCriticalHits;
    private bool EnableDirectHits => config.EnableDirectHits;
    private const int GuardMpRestore = 1000;
    private const int BasicAttackMpRestore = 300;

    // Pending death animations (delayed so the killing blow visuals play first)
    private readonly List<PendingDeath> pendingDeaths = new();
    private const float DeathAnimationDelay = 0.5f;
    // Action Mode: the player drops almost immediately after the killing blow (the 0.5s gap between
    // the hit-react and the fall felt laggy). Keeps a hair so the hit impact still registers.
    private const float ActionPlayerDeathDelay = 0.1f;

    private struct PendingDeath
    {
        public ulong EntityId;
        public bool IsPlayer;
        public float Timer;
    }

    public CombatEngine(
        ActionDataProvider actionDataProvider,
        DamageCalculator damageCalculator,
        ICombatPresentation animationController,
        MovementBlockHook movementBlockHook,
        IPlayerRagdoll ragdollController,
        ICombatEngineSettings config,
        Combat.IEnemySelection npcSelector,
        Combat.CombatRoster roster,
        Combat.TargetingService targeting,
        Battle.Rules.BattleRuleSet ruleParts,
        IClientState clientState,
        IPluginLog log)
    {
        this.actionDataProvider = actionDataProvider;
        this.damageCalculator = damageCalculator;
        this.animationController = animationController;
        this.movementBlockHook = movementBlockHook;
        this.ragdollController = ragdollController;
        this.config = config;
        Rules = new Battle.BattleRules(config, () => IsActive, () => State.PlayerState.IsAlive);
        this.npcSelector = npcSelector;
        this.roster = roster;
        this.targeting = targeting;
        RuleParts = ruleParts;
        ResolveExternalEntityAddress = roster.AddressOf;
        HasLivingCompanions = () => roster.HasLivingAllies;
        this.clientState = clientState;
        this.log = log;
        settlement = new HitSettlement(new SettlementHost(this), damageCalculator);
    }

    /// <summary>Whether a simulation must not start now; the refusal tells the player why. Null (offline) allows.</summary>
    public Func<bool>? StartRefused { get; set; }

    /// <summary>Starts a simulation; <see cref="IsActive"/> stays false when it is refused.</summary>
    public void StartSimulation()
    {
        if (State.IsActive || StartRefused?.Invoke() == true)
            return;

        animationController.CapturePlayerCombatVisualState();
        InitializePlayerState();
        State.IsActive = true;
        State.SimulationTime = 0;
        State.CombatStartTime = 0;
        playerDeathTriggered = false;
        LastPlayerDefeatedBy = string.Empty;
        LastPlayerKillerAddress = nint.Zero;
        LastPlayerKillerEntityId = 0;
        playerVictoryTriggered = false;
        enemyVictoryTriggered = false;
        settlement.ForgetExecutionWindups();
        pendingDeaths.Clear();
        ClearDeferredHits();
        settlement.ForgetPlayerHits();

        AddLogEntry("Combat simulation started.", CombatLogType.Info);
        log.Info("Combat simulation started.");

        OnSimulationStarted?.Invoke();
    }

    public void StopSimulation()
    {
        if (!State.IsActive)
            return;

        State.IsActive = false;

        // Everything below that WRITES into actors needs the world to still exist. On logout
        // the game frees the actors before our framework tick sees IsLoggedIn go false, and
        // the native AV from touching them is uncatchable — today's crash dumps came from
        // this method (ResetDeathAnimation on a freed NPC) during HandleLoggedOut. The leaf
        // methods gate themselves too; this check just keeps the loop honest.
        var worldAlive = Core.Services.ObjectTable.LocalPlayer != null;

        // Stop victory sequence if running (it animates actors — skip when they are gone)
        if (worldAlive)
            VictorySequence?.Stop();

        // Clear approach position blocks FIRST so position restores in DeselectAll aren't blocked
        movementBlockHook.ClearApproachNpcs();

        // Clean up all active targets (reset animations, restore ObjectKind, position, etc.)
        foreach (var npc in npcSelector.SelectedNpcs)
        {
            UnregisterNpcEntity(npc.SimulatedEntityId);
            unsafe
            {
                if (worldAlive && npc.BattleChara != null)
                {
                    animationController.ResetDeathAnimation((nint)npc.BattleChara);
                    animationController.ClearBattleStance(npc);
                    var character = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)npc.BattleChara;
                    character->Mode = FFXIVClientStructs.FFXIV.Client.Game.Character.CharacterModes.Normal;
                    character->ModeParam = 0;
                }
            }
        }
        npcSelector.DeselectAll();
        animationController.ResetPlayerDeathAnimation();
        animationController.RestorePlayerCombatVisualState();
        animationController.RemoveAllActiveVfx();
        movementBlockHook.IsBlocking = false;
        ragdollController.Deactivate();
        LastPlayerDefeatedBy = string.Empty;
        LastPlayerKillerAddress = nint.Zero;
        LastPlayerKillerEntityId = 0;

        AddLogEntry("Combat simulation stopped.", CombatLogType.Info);
        log.Info("Combat simulation stopped.");

        OnSimulationReset?.Invoke();
    }

    public void ResetState()
    {
        State.Reset();
        CombatLog.Clear();
        VictorySequence?.Stop();

        // Re-initialize player state
        InitializePlayerState();

        // Reset all NPC states
        foreach (var npc in npcSelector.SelectedNpcs)
        {
            npc.State.Reset();
            npc.AiState = CombatSimulator.Combat.CombatantAiState.Idle;
            npc.AutoAttackTimer = 0;
            npc.EngageDelayTimer = 0;
            npc.DeadTimer = 0;
            foreach (var skill in npc.Behavior.Skills)
                skill.CooldownRemaining = 0;

            // Revive dead NPCs: reset death animation + restore normal mode
            unsafe
            {
                if (npc.BattleChara != null)
                {
                    animationController.ResetDeathAnimation((nint)npc.BattleChara);
                    var character = (Character*)npc.BattleChara;
                    character->Mode = CharacterModes.Normal;
                    character->ModeParam = 0;
                }
            }
        }

        animationController.ResetPlayerDeathAnimation();
        animationController.RestorePlayerCombatVisualState();
        movementBlockHook.IsBlocking = false;
        ragdollController.Deactivate();

        playerDeathTriggered = false;
        LastPlayerDefeatedBy = string.Empty;
        LastPlayerKillerAddress = nint.Zero;
        LastPlayerKillerEntityId = 0;
        playerVictoryTriggered = false;
        enemyVictoryTriggered = false;
        settlement.ForgetExecutionWindups();
        pendingDeaths.Clear();
        ClearDeferredHits();
        settlement.ForgetPlayerHits();

        AddLogEntry("Combat state reset.", CombatLogType.Info);
        log.Info("Combat state reset.");

        OnSimulationReset?.Invoke();
    }

    /// <summary>
    /// The visual effect of a support spell (a raise) from one actor onto another: no animation, no
    /// damage, only the spell's own cast and landing effects.
    /// </summary>
    public void PlaySupportVfx(SimulatedEntityState source, SimulatedEntityState target, uint actionId)
    {
        try
        {
            var data = actionDataProvider.GetActionData(actionId);
            if (data == null)
                return;
            var hits = new List<AppliedActionDamage> { new(target, new DamageResult()) };
            animationController.PlayActionVfx(BuildActionEffectRequest(source, HitSettlement.CloneActionData(data), hits));
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to play the effect of action {actionId}.");
        }
    }

    /// <summary>The effects of an enemy's skill the player guarded: it struck nobody, so no hit asks for them.</summary>
    internal void PlayGuardedSkillVfx(SimulatedEntityState source, uint actionId, bool suppressCastVfx)
    {
        if (actionDataProvider.GetActionData(actionId) is { } data)
            animationController.PlayActionVfx(BuildActionEffectRequest(source, HitSettlement.CloneActionData(data),
                [new(State.PlayerState, new DamageResult())], suppressCastVfx));
    }

    private ushort playerCaptiveLoop;

    /// <summary>One of the player's side has been taken captive.</summary>
    public Action<SimulatedEntityState>? OnCaptured { get; set; }

    /// <summary>
    /// Hold one of the player's side at 1 HP, captive: the player kneels in the chosen emote and can
    /// neither move nor act; a companion does the same in its own tick.
    /// </summary>
    public void TakeCaptive(SimulatedEntityState friend)
    {
        if (friend.IsCaptive || !friend.IsAlive)
            return;

        friend.IsCaptive = true;
        friend.CurrentHp = Math.Min(friend.CurrentHp, 1);
        friend.IsCasting = false;
        friend.CastTimeElapsed = 0;
        friend.CastActionId = 0;
        AddLogEntry($"{friend.Name} is taken captive!", CombatLogType.Death);

        if (friend.IsPlayer)
        {
            movementBlockHook.IsBlocking = true;
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null && player.Address != nint.Zero)
                playerCaptiveLoop = animationController.PlayEmoteOn(player.Address, config.WarCaptiveEmoteId)
                    ? animationController.EmoteLoopTimeline(config.WarCaptiveEmoteId)
                    : (ushort)0;
        }

        OnCaptured?.Invoke(friend);
    }

    /// <summary>Free a captive with this share of their HP.</summary>
    public void ReleaseCaptive(SimulatedEntityState friend, float hpShare)
    {
        if (!friend.IsCaptive)
            return;
        friend.IsCaptive = false;
        friend.CurrentHp = Math.Clamp((int)MathF.Ceiling(friend.MaxHp * hpShare), 1, Math.Max(1, friend.MaxHp));
        settlement.ForgetExecutionWindupsOn(friend.EntityId);

        if (friend.IsPlayer && !playerDeathTriggered)
        {
            movementBlockHook.IsBlocking = false;
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null && player.Address != nint.Zero)
                animationController.ResetEmote(player.Address);
            animationController.RestorePlayerCombatVisualState();
        }
    }

    public void RevivePlayerInPlace() => RevivePlayerInPlace(1f, refillMp: true);

    /// <summary>
    /// Bring the player back where they lie, with this share of their HP; MP full, or (raised by an
    /// ally) empty.
    /// </summary>
    public void RevivePlayerInPlace(float hpShare, bool refillMp)
    {
        var ps = State.PlayerState;
        if (ps.MaxHp <= 0)
            InitializePlayerState();

        ps.IsCaptive = false;
        ps.Executed = false;
        ps.IncomingDamageScale = 1f;
        ps.CurrentHp = Math.Clamp((int)MathF.Ceiling(ps.MaxHp * hpShare), 1, Math.Max(1, ps.MaxHp));
        ps.CurrentMp = refillMp ? ps.MaxMp : 0;
        ps.AnimationLock = 0;
        ps.GcdRemaining = 0;
        ps.AutoAttackTimer = 0;
        ps.IsCasting = false;
        ps.CastTimeElapsed = 0;
        ps.CastTimeTotal = 0;
        ps.CastActionId = 0;
        ps.CastTargetId = 0;
        ps.Cooldowns.Clear();
        ps.StatusEffects.Clear();

        playerDeathTriggered = false;
        enemyVictoryTriggered = false;
        LastPlayerDefeatedBy = string.Empty;
        LastPlayerKillerAddress = nint.Zero;
        LastPlayerKillerEntityId = 0;
        animationController.ResetPlayerDeathAnimation();
        animationController.RestorePlayerCombatVisualState();
        movementBlockHook.IsBlocking = false;
        ragdollController.Deactivate();

        AddLogEntry("Player revived in place.", CombatLogType.Info);
    }

    public void Tick(float deltaTime)
    {
        // A captive player keeps kneeling: the loop is reasserted every frame (see HoldEmoteLoop).
        if (State.PlayerState.IsCaptive && State.PlayerState.IsAlive && playerCaptiveLoop != 0)
        {
            var captivePlayer = Core.Services.ObjectTable.LocalPlayer;
            if (captivePlayer != null && captivePlayer.Address != nint.Zero)
                animationController.HoldEmoteLoop(captivePlayer.Address, playerCaptiveLoop);
        }

        if (!State.IsActive)
            return;

        State.SimulationTime += deltaTime;

        // A weapon out during the fight stays out: the game's auto-sheathe is held off.
        if (CanDrawPlayerWeapon)
            animationController.KeepPlayerWeaponOutForFight(deltaTime);

        // Track player's current target for victory sequence
        VictorySequence?.TrackTarget(npcSelector.SelectedNpcs);

        // Process pending death animations
        TickPendingDeaths(deltaTime);

        // Tick cooldowns
        TickCooldowns(State.PlayerState, deltaTime);
        foreach (var entity in State.Entities.Values)
            TickCooldowns(entity, deltaTime);

        // Tick the player's animation lock. Enemy and companion locks are ticked by the controller
        // that drives them (NpcAiController / CombatCompanionManager); ticking
        // them here as well ran every lock out at double speed.
        TickAnimationLock(State.PlayerState, deltaTime);

        // Tick casting
        TickCasting(State.PlayerState, deltaTime);

        // Tick combo timer
        TickComboTimer(State.PlayerState, deltaTime);

        // Tick status effects
        TickStatusEffects(State.PlayerState, deltaTime);
        foreach (var entity in State.Entities.Values)
            TickStatusEffects(entity, deltaTime);

        // Shots already in the air land now.
        TickDeferredHits(deltaTime);

        // Tick MP regeneration
        TickMpRegen(State.PlayerState, deltaTime);

    }

    /// <summary>
    /// Nothing to clear: the engine keeps no queue of player actions (action combat buffers the player's input in
    /// ActionComboSink). Kept for the private module's story start, which still calls it.
    /// </summary>
    public void ClearQueuedActions()
    {
    }

    /// <summary>A fight is running and the player is up: alive, not held captive, not a ragdoll.</summary>
    private bool CanDrawPlayerWeapon
        => State.IsActive && State.PlayerState.IsAlive && !State.PlayerState.IsCaptive && !playerDeathTriggered && !ragdollController.IsActive;

    /// <summary>
    /// The player guards, attacks or is hit: their weapon comes out, through the game's own draw, and stays out for
    /// the rest of the fight (<see cref="ICombatPresentation.DrawPlayerWeaponForFight"/>). <paramref name="instant"/>
    /// for a guard or attack (its own animation plays now); a hit plays the draw animation.
    /// </summary>
    public void DrawPlayerWeaponForFight(string cause, bool instant)
        => animationController.DrawPlayerWeaponForFight(cause, instant, CanDrawPlayerWeapon);

    public bool TryReplacePlayerAttack(uint actionId, ulong targetEntityId)
    {
        try
        {
            return PlayerAttackReplacement?.Invoke(actionId, targetEntityId) == true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Experimental player attack replacement failed; normal attack processing will continue.");
            return false;
        }
    }

    /// <summary>
    /// Experimental hard aggro: bypass all initiation gates, immediately enter combat, and route
    /// every living enemy to the player. Called only after the dev module consumes an attack.
    /// </summary>
    public void ForceAllLivingEnemiesToAttackPlayer()
    {
        if (!State.IsActive || !State.PlayerState.IsAlive)
            return;

        var playerId = State.PlayerState.EntityId;
        foreach (var npc in npcSelector.SelectedNpcs)
        {
            if (!npc.IsSpawned || !npc.State.IsAlive)
                continue;

            targeting.ForceEnemyTarget(npc.SimulatedEntityId, playerId);
            npc.AiState = CombatSimulator.Combat.CombatantAiState.Combat;
            npc.EngageDelayTimer = 0f;
            npc.AutoAttackTimer = 0f;
            AddLogEntry($"{npc.Name} is provoked!", CombatLogType.Info);
        }
    }

    /// <summary>An enemy's attack lands (see <see cref="HitSettlement"/>).</summary>
    public SimulatedActionResult ProcessNpcAction(
        SimulatedNpc npc,
        uint actionId,
        ulong targetId,
        int potency = 0,
        NpcAttackStyle attackStyle = NpcAttackStyle.Auto,
        float radius = 0,
        bool suppressCasterActionEffect = false,
        bool suppressCastVfx = false,
        uint modelVfxActionId = 0,
        bool modelTimelineOwnsVfx = false,
        TelegraphShape? area = null,
        ulong excludeTargetId = 0,
        NpcStrikeBudget? burst = null)
        => settlement.ProcessNpcAction(npc, actionId, targetId, potency, attackStyle, radius,
            suppressCasterActionEffect, suppressCastVfx, modelVfxActionId, modelTimelineOwnsVfx, area, excludeTargetId, burst);

    /// <summary>An ally's attack lands (see <see cref="HitSettlement"/>).</summary>
    public SimulatedActionResult ProcessCompanionAction(
        CombatCompanion companion,
        SimulatedNpc targetNpc,
        uint actionId,
        int potency = 0,
        NpcAttackStyle attackStyle = NpcAttackStyle.Auto,
        float radius = 0)
        => settlement.ProcessCompanionAction(companion, targetNpc, actionId, potency, attackStyle, radius);

    /// <summary>A hit has landed and taken HP: (target, the hit, who struck it if known). Damage numbers are drawn from it.</summary>
    public Action<SimulatedEntityState, DamageResult, SimulatedEntityState?>? OnDamageLanded { get => Events.DamageLanded; set => Events.DamageLanded = value; }

    /// <summary>Take a landed hit off the target's HP; every hit goes through here.</summary>
    private void LandDamage(SimulatedEntityState target, DamageResult damage, SimulatedEntityState? source = null)
    {
        target.CurrentHp = Math.Max(0, target.CurrentHp - damage.Damage);
        if (damage.Damage > 0)
            OnDamageLanded?.Invoke(target, damage, source);
    }

    public SimulatedEntityState GetNpcTarget(SimulatedNpc npc)
        => ResolveNpcTarget?.Invoke(npc) ?? State.PlayerState;

    public Vector3 GetSimulatedEntityPosition(SimulatedEntityState entity)
        => GetEntityPosition(entity);

    private List<SimulatedEntityState> ResolveActionTargets(
        SimulatedEntityState source,
        SimulatedEntityState primaryTarget,
        ActionData actionData,
        bool primaryAlreadyHit = false)
    {
        // NPC and companion actions damage the primary before resolving the rest of the area, so a
        // killing blow must not cancel the splash: the primary was checked alive before it was hit.
        var targets = new List<SimulatedEntityState>();
        if ((!primaryAlreadyHit && !primaryTarget.IsAlive) || !IsHostile(source, primaryTarget))
            return targets;

        targets.Add(primaryTarget);
        if (actionData.Shape == AoeShape.Single || actionData.Radius <= 0)
            return targets;

        foreach (var candidate in GetHostileTargets(source))
        {
            if (targets.Count >= 32)
                break;
            if (candidate.EntityId == primaryTarget.EntityId || !candidate.IsAlive)
                continue;
            if (IsInsideActionArea(source, primaryTarget, candidate, actionData))
                targets.Add(candidate);
        }

        return targets;
    }

    private List<SimulatedEntityState> GetHostileTargets(SimulatedEntityState source)
    {
        var result = new List<SimulatedEntityState>();
        if (IsFriendly(source))
        {
            foreach (var entity in State.Entities.Values)
            {
                if (!entity.IsPlayer && !entity.IsCompanion && entity.IsAlive)
                    result.Add(entity);
            }
            return result;
        }

        if (State.PlayerState.IsAlive)
            result.Add(State.PlayerState);
        foreach (var entity in State.Entities.Values)
        {
            if (entity.IsCompanion && entity.IsAlive)
                result.Add(entity);
        }
        return result;
    }

    private bool IsInsideActionArea(
        SimulatedEntityState source,
        SimulatedEntityState primaryTarget,
        SimulatedEntityState candidate,
        ActionData actionData)
    {
        var sourcePos = GetEntityPosition(source);
        var primaryPos = GetEntityPosition(primaryTarget);
        var candidatePos = GetEntityPosition(candidate);
        var radius = MathF.Max(0f, actionData.Radius);

        return actionData.Shape switch
        {
            AoeShape.Circle or AoeShape.GroundCircle =>
                CombatGeometry.IsInsideCircle(primaryPos, candidatePos, radius),
            AoeShape.CircleSelf =>
                CombatGeometry.IsInsideCircle(sourcePos, candidatePos, radius),
            AoeShape.Donut =>
                CombatGeometry.IsInsideDonut(sourcePos, candidatePos, actionData.InnerRadius, radius),
            // The omen-derived angle (90° when the action has no omen, i.e. every player cone).
            AoeShape.Cone =>
                CombatGeometry.IsInsideConeAngle(sourcePos, primaryPos, candidatePos, radius, actionData.ConeAngleDeg),
            AoeShape.Line =>
                CombatGeometry.IsInsideLine(sourcePos, primaryPos, candidatePos, radius, actionData.Width),
            _ => false,
        };
    }

    private static bool IsFriendly(SimulatedEntityState entity)
        => entity.IsPlayer || entity.IsCompanion;

    private static bool IsHostile(SimulatedEntityState a, SimulatedEntityState b)
        => IsFriendly(a) != IsFriendly(b);

    // 2D hit-shape tests moved to CombatGeometry so the Action-Mode telegraph +
    // player hitbox share the exact same geometry as AoE resolution.

    private void TriggerActionEffect(
        SimulatedEntityState source,
        SimulatedEntityState target,
        ActionData actionData,
        DamageResult dmgResult)
        => TriggerActionEffect(source, actionData, new List<AppliedActionDamage> { new(target, dmgResult) });

    private void TriggerActionEffect(
        SimulatedEntityState source,
        ActionData actionData,
        IReadOnlyList<AppliedActionDamage> hits,
        bool suppressCastVfx = false,
        float contactDelay = -1f,
        bool deferHitReaction = false)
    {
        if (hits.Count == 0)
            return;

        try
        {
            var request = BuildActionEffectRequest(source, actionData, hits, suppressCastVfx);
            request.ContactDelay = contactDelay;
            animationController.PlayActionEffect(request);

            // ActionEffectHandler.Receive's internal target lookup typically fails for
            // client-spawned NPCs (0xF000xxxx EntityIds aren't in CharacterManager),
            // so the natural hit reaction never fires. Play the damage timeline
            // directly on the target so it visibly flinches when hit. A shot still in the
            // air flinches its target when it lands instead (see DeferHit).
            if (!deferHitReaction)
                foreach (var hit in hits)
                    PlayHitReactionOnTarget(hit.Target, hit.DamageResult.Damage > 0);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to trigger action effect animation.");
        }
    }

    /// <summary>
    /// Build the ActionEffect request (source, VFX paths, per-target effects) for an attack. Shared
    /// by the full-effect path (<see cref="TriggerActionEffect(SimulatedEntityState, ActionData, IReadOnlyList{AppliedActionDamage})"/>)
    /// and the VFX-only path used when a melee skill's swing already played as a windup pose.
    /// </summary>
    private ActionEffectRequest BuildActionEffectRequest(
        SimulatedEntityState source,
        ActionData actionData,
        IReadOnlyList<AppliedActionDamage> hits,
        bool suppressCastVfx = false,
        bool suppressActionVfx = false)
    {
        var sourcePos = GetEntityPosition(source);

        bool isRanged = actionData.DamageType == SimDamageType.Magical ||
                        actionData.Range > 5.0f;

        // Per-NPC ranged override: an NPC marked IsRanged in the spawned list
        // always plays the ranged attack motion regardless of action data.
        if (!source.IsPlayer)
        {
            foreach (var sourceNpc in npcSelector.SelectedNpcs)
            {
                if (sourceNpc.SimulatedEntityId != source.EntityId)
                    continue;

                NpcAttackStyle weaponStyle;
                unsafe
                {
                    weaponStyle = sourceNpc.BattleChara != null
                        ? NpcWeaponClassifier.DetectFromCharacter((Character*)sourceNpc.BattleChara, log, sourceNpc.Name)
                        : NpcAttackStyle.Auto;
                }

                if (weaponStyle == NpcAttackStyle.Ranged)
                {
                    isRanged = true;
                    actionData.Range = Math.Max(actionData.Range, 20f);
                    break;
                }

                if (sourceNpc.IsRanged)
                {
                    isRanged = true;
                    actionData.Range = Math.Max(actionData.Range, 20f);
                    break;
                }
            }
        }

        // Map simulated entity IDs to real game object IDs for native calls.
        // ActionEffectHandler.Receive needs IDs the game engine can resolve.
        var gameSourceId = GetGameEntityId(source);

        var request = new ActionEffectRequest
        {
            SourceEntityId = gameSourceId,
            SourcePosition = sourcePos,
            ActionId = actionData.ActionId,
            AnimationLock = actionData.AnimationLock,
            SourceRotation = GetEntityRotation(source),
            IsSourcePlayer = source.IsPlayer,
            // Hostile = neither the player nor one of ours. Gates the VFX distance cull only.
            IsHostileSource = !source.IsPlayer && !source.IsCompanion,
            IsRanged = isRanged,
            AttackStyle = actionData.DamageType == SimDamageType.Magical
                ? NpcAttackStyle.Magic
                : isRanged
                    ? NpcAttackStyle.Ranged
                    : NpcAttackStyle.Melee,
            AnimationStartTimelineId = actionData.AnimationStartTimelineId,
            AnimationEndTimelineId = actionData.AnimationEndTimelineId,
            CastVfxPath = actionData.CastVfxPath,
            StartVfxPath = actionData.StartVfxPath,
            CasterVfxPaths = actionData.CasterVfxPaths,
            TargetVfxPaths = actionData.TargetVfxPaths,
            SuppressCastVfx = suppressCastVfx,
            SuppressActionVfx = suppressActionVfx,
        };

        foreach (var hit in hits)
        {
            request.Targets.Add(new TargetEffect
            {
                TargetId = GetGameEntityId(hit.Target),
                Damage = hit.DamageResult.Damage,
                IsCritical = hit.DamageResult.IsCritical,
                IsDirectHit = hit.DamageResult.IsDirectHit,
                DamageType = hit.DamageResult.DamageType,
            });
        }

        return request;
    }

    private void TriggerManualNpcHitFeedback(IReadOnlyList<AppliedActionDamage> hits)
    {
        foreach (var hit in hits)
        {
            if (hit.DamageResult.Damage <= 0)
                continue;

            PlayHitReactionOnTarget(hit.Target, isDamage: true, includePlayer: true);
        }
    }

    // Action-Mode hit reaction: play the additive "battle/damage" flinch on whoever got hit.
    // (Not ActionTimeline 78 — that's the guard/parry pose, wrong in a parry mode.)
    private unsafe void PlayHitReactionOnTarget(SimulatedEntityState target, bool isDamage, bool includePlayer = false)
    {
        if (!isDamage || (target.IsPlayer && !includePlayer)) return;

        // Super-armor: a target mid-telegraph commits to its attack — no reaction.
        if (IsTargetSuperArmored?.Invoke(target.EntityId) == true) return;

        var addr = ResolveTargetAddress(target);
        if (addr != nint.Zero)
            animationController.PlayHitReactionAnimation(addr);
    }

    /// <summary>The game object of a simulated entity (player, ally or enemy), or zero.</summary>
    public nint ResolveEntityAddress(SimulatedEntityState target) => ResolveTargetAddress(target);

    private unsafe nint ResolveTargetAddress(SimulatedEntityState target)
    {
        if (target.IsPlayer)
            return Core.Services.ObjectTable.LocalPlayer?.Address ?? nint.Zero;

        if (target.IsCompanion)
            return ResolveExternalEntityAddress?.Invoke(target.EntityId) ?? nint.Zero;

        foreach (var npc in npcSelector.SelectedNpcs)
            if (npc.SimulatedEntityId == target.EntityId && npc.BattleChara != null)
                return (nint)npc.BattleChara;

        return nint.Zero;
    }

    /// <summary>
    /// Maps a SimulatedEntityState's EntityId to the real game object EntityId.
    /// For player, returns the player's real EntityId.
    /// For spawned NPCs, reads the EntityId from the BattleChara game object
    /// (which differs from our internally assigned SimulatedEntityId).
    /// Native code like ActionEffectHandler.Receive needs real game IDs, not our fake ones.
    /// </summary>
    private unsafe uint GetGameEntityId(SimulatedEntityState entity)
    {
        if (entity.IsPlayer)
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null)
                return player.EntityId;
        }
        else if (entity.IsCompanion)
        {
            var addr = ResolveExternalEntityAddress?.Invoke(entity.EntityId);
            if (addr.HasValue && addr.Value != nint.Zero)
            {
                var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)addr.Value;
                return obj->GetGameObjectId().ObjectId;
            }
        }
        else
        {
            foreach (var npc in npcSelector.SelectedNpcs)
            {
                if (npc.SimulatedEntityId == entity.EntityId && npc.BattleChara != null)
                {
                    var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.BattleChara;
                    return go->GetGameObjectId().ObjectId;
                }
            }
        }

        return entity.EntityId;
    }

    private unsafe Vector3 GetEntityPosition(SimulatedEntityState entity)
    {
        if (entity.IsPlayer)
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null)
                return player.Position;
        }
        else if (entity.IsCompanion)
        {
            var addr = ResolveExternalEntityAddress?.Invoke(entity.EntityId);
            if (addr.HasValue && addr.Value != nint.Zero)
            {
                var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)addr.Value;
                return obj->Position;
            }
        }
        else
        {
            foreach (var npc in npcSelector.SelectedNpcs)
            {
                if (npc.SimulatedEntityId == entity.EntityId && npc.BattleChara != null)
                {
                    var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.BattleChara;
                    return go->Position;
                }
            }
        }

        return Vector3.Zero;
    }

    private unsafe float GetEntityRotation(SimulatedEntityState entity)
    {
        if (entity.IsPlayer)
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null)
                return player.Rotation;
        }
        else if (entity.IsCompanion)
        {
            var addr = ResolveExternalEntityAddress?.Invoke(entity.EntityId);
            if (addr.HasValue && addr.Value != nint.Zero)
            {
                var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)addr.Value;
                return obj->Rotation;
            }
        }
        else
        {
            foreach (var npc in npcSelector.SelectedNpcs)
            {
                if (npc.SimulatedEntityId == entity.EntityId && npc.BattleChara != null)
                {
                    var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.BattleChara;
                    return go->Rotation;
                }
            }
        }

        return 0;
    }

    private void TickPendingDeaths(float deltaTime)
    {
        for (int i = pendingDeaths.Count - 1; i >= 0; i--)
        {
            var pd = pendingDeaths[i];
            pd.Timer -= deltaTime;
            pendingDeaths[i] = pd;

            if (pd.Timer <= 0)
            {
                pendingDeaths.RemoveAt(i);
                ExecuteDeathAnimation(pd.EntityId, pd.IsPlayer);
            }
        }
    }

    private void ExecuteDeathAnimation(ulong entityId, bool isPlayer)
    {
        if (isPlayer)
        {
            if (!playerDeathTriggered)
            {
                playerDeathTriggered = true;
                movementBlockHook.IsBlocking = true;
                // Let the killing blow finish naturally. Tracked action VFX already have bounded
                // TTLs, while StopSimulation/Dispose still perform immediate fail-safe cleanup.
                BeforePlayerDeath?.Invoke();
                animationController.PlayPlayerDeath(forceCombatDeath: true);
                TriggerEnemyVictoryIfPartyDefeated();

                // Activate ragdoll physics on player death + fire weapon-drop hook
                {
                    var player = Core.Services.ObjectTable.LocalPlayer;
                    if (player != null && player.Address != nint.Zero)
                    {
                        // Weapon drop is part of ragdoll, so only fire it (and the
                        // ragdoll) when ragdoll is enabled.
                        if (config.EnableRagdoll)
                        {
                            ragdollController.SetDismemberedBones(config.DismemberPocBones);
                            if (instantRagdollOverride)
                                ragdollController.Activate(player.Address, 0f);
                            else
                                ragdollController.Activate(player.Address);
                            OnPlayerDeath?.Invoke(player.Address);
                        }
                    }
                }

            }
        }
        else
        {
            foreach (var npc in npcSelector.SelectedNpcs)
            {
                if (npc.SimulatedEntityId == entityId)
                {
                    animationController.PlayDeathAnimation(npc);

                    // Trigger NPC death ragdoll
                    if (npc.Address != nint.Zero)
                        OnNpcDeathRagdoll?.Invoke(npc.Address);

                    break;
                }
            }

            // Check if all NPCs are dead for victory
            // (A sentry that never noticed the fight does not keep it going.)
            bool allDead = true;
            foreach (var npc in npcSelector.SelectedNpcs)
            {
                if (npc.State.IsAlive && !(npc.IsSentry && npc.AiState == CombatSimulator.Combat.CombatantAiState.Idle))
                {
                    allDead = false;
                    break;
                }
            }

            if (allDead && !playerVictoryTriggered)
            {
                playerVictoryTriggered = true;
                // The battle won, whoever was held captive is free.
                foreach (var entity in State.Entities.Values)
                    if (entity.IsCompanion && entity.IsCaptive)
                        ReleaseCaptive(entity, entity.CurrentHp / (float)Math.Max(1, entity.MaxHp));
                if (State.PlayerState.IsCaptive)
                    ReleaseCaptive(State.PlayerState, State.PlayerState.CurrentHp / (float)Math.Max(1, State.PlayerState.MaxHp));
                OnOutcomeDecided?.Invoke(true);
            }
        }
    }

    /// <summary>
    /// Instantly kills the player through the normal death pipeline, using zero ragdoll delay.
    /// Requires the simulation to already be active. Used by BoneHoldTestMode.
    /// </summary>
    public void ForcePlayerInstantDeath()
    {
        if (!State.IsActive || playerDeathTriggered) return;
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null) return;
        State.PlayerState.CurrentHp = 0;
        instantRagdollOverride = true;
        ExecuteDeathAnimation(player.EntityId, isPlayer: true);
        instantRagdollOverride = false;
    }

    private float devHpDrainCarry;

    /// <summary>
    /// Dev "HP drain": takes <paramref name="percentPerSecond"/> % of the player's max HP per second off the
    /// SIMULATED HP, smoothly per frame (the fraction of a point carries over). No damage number or hit reaction
    /// (it skips OnDamageLanded); reaching 0 goes through the normal death path. Nothing is sent to the server.
    /// </summary>
    public void DrainPlayerHp(float percentPerSecond, float deltaTime)
    {
        var ps = State.PlayerState;
        if (!State.IsActive || !ps.IsAlive || ps.IsCaptive || ps.MaxHp <= 0 || playerDeathTriggered)
        {
            devHpDrainCarry = 0;
            return;
        }

        devHpDrainCarry += ps.MaxHp * Math.Clamp(percentPerSecond, 0.1f, 10f) / 100f * deltaTime;
        var amount = (int)devHpDrainCarry;
        if (amount <= 0)
            return;
        devHpDrainCarry -= amount;
        amount = Math.Min(amount, ps.CurrentHp);
        ps.CurrentHp -= amount;
        State.TotalDamageTaken += amount;
        if (!ps.IsAlive)
            OnEntityDeath(ps);
    }

    public void TriggerEnemyVictoryIfPartyDefeated()
    {
        if (enemyVictoryTriggered)
            return;
        if (State.PlayerState.IsAlive)
            return;
        if (HasLivingCompanions?.Invoke() == true)
            return;

        ForceEnemyVictory();
    }

    /// <summary>The enemy has won, whoever of the player's side still stands (the lord's body taken).</summary>
    public void ForceEnemyVictory()
    {
        if (enemyVictoryTriggered)
            return;
        enemyVictoryTriggered = true;

        OnOutcomeDecided?.Invoke(false);
    }

    /// <summary>Raised once per outcome at the victory trigger points (true = the player's side
    /// won). Presentation-only listeners such as crowd reactions; voice can hook here too.</summary>
    public Action<bool>? OnOutcomeDecided { get => Events.OutcomeDecided; set => Events.OutcomeDecided = value; }

    private void OnEntityDeath(SimulatedEntityState entity)
    {
        AddLogEntry($"{entity.Name} is defeated!", CombatLogType.Death);

        if (entity.IsCompanion)
        {
            entity.IsCaptive = false;
            TriggerEnemyVictoryIfPartyDefeated();
            return;
        }

        // An executed captive drops at once, from the kneel: no delay, no death animation first.
        if (entity.IsPlayer && entity.Executed)
        {
            entity.IsCaptive = false;
            instantRagdollOverride = true;
            ExecuteDeathAnimation(0UL, isPlayer: true);
            instantRagdollOverride = false;
            return;
        }

        // Queue death animation with a short delay so the killing blow plays first. The player drops
        // fast so the fall isn't lagging hundreds of ms behind the hit-react.
        pendingDeaths.Add(new PendingDeath
        {
            EntityId = entity.IsPlayer ? 0UL : entity.EntityId,
            IsPlayer = entity.IsPlayer,
            Timer = entity.IsPlayer ? ActionPlayerDeathDelay : DeathAnimationDelay,
        });

    }

    /// <summary>
    /// Ensure the local player's combat stats have been read at least once.
    /// Companions mirror these values, and in Professional Mode they can be
    /// spawned before the simulation starts, so this lets callers populate
    /// PlayerState on demand without starting combat.
    /// </summary>
    public void EnsurePlayerInitialized()
    {
        if (State.PlayerState.MaxHp <= 0)
            InitializePlayerState();
    }

    private unsafe void InitializePlayerState()
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null)
            return;

        var ps = State.PlayerState;
        ps.EntityId = player.EntityId;
        ps.Name = player.Name.TextValue;
        ps.IsPlayer = true;
        ps.Level = player.Level;
        ps.MaxHp = (int)player.MaxHp;
        ps.CurrentHp = (int)player.MaxHp;
        ps.MaxMp = (int)player.MaxMp;
        ps.CurrentMp = (int)player.MaxMp;

        // Gear, level and attributes do not enter a fight (see CombatBudgetModel): only the job, for
        // role behaviour.
        ps.ClassJobId = player.ClassJob.RowId;
        ps.IsTank = IsTankJob(ps.ClassJobId);

        ps.Reset();
        ps.MaxHp = (int)player.MaxHp;
        ps.CurrentHp = ps.MaxHp;
        ps.MaxMp = (int)player.MaxMp;
        ps.CurrentMp = ps.MaxMp;
    }

    private static bool IsTankJob(uint classJobId)
        => classJobId is 19 or 21 or 32 or 37;

    private void TickCooldowns(SimulatedEntityState entity, float deltaTime)
    {
        var toRemove = new List<int>();
        foreach (var kvp in entity.Cooldowns)
        {
            kvp.Value.Elapsed += deltaTime;
            if (!kvp.Value.IsActive)
                toRemove.Add(kvp.Key);
        }
        foreach (var key in toRemove)
            entity.Cooldowns.Remove(key);

        if (entity.GcdRemaining > 0)
            entity.GcdRemaining = Math.Max(0, entity.GcdRemaining - deltaTime);
    }

    private void TickAnimationLock(SimulatedEntityState entity, float deltaTime)
    {
        if (entity.AnimationLock > 0)
            entity.AnimationLock = Math.Max(0, entity.AnimationLock - deltaTime);
    }

    private void TickCasting(SimulatedEntityState entity, float deltaTime)
    {
        if (!entity.IsCasting)
            return;

        entity.CastTimeElapsed += deltaTime;
        if (entity.CastTimeElapsed >= entity.CastTimeTotal)
        {
            entity.IsCasting = false;
            // Cast completed - action resolves (handled by caller for NPC casts)
        }
    }

    private void TickComboTimer(SimulatedEntityState entity, float deltaTime)
    {
        if (entity.ComboTimer > 0)
        {
            entity.ComboTimer -= deltaTime;
            if (entity.ComboTimer <= 0)
            {
                entity.ComboTimer = 0;
                entity.LastComboAction = 0;
            }
        }
    }

    private void TickStatusEffects(SimulatedEntityState entity, float deltaTime)
    {
        for (int i = entity.StatusEffects.Count - 1; i >= 0; i--)
        {
            var status = entity.StatusEffects[i];
            status.Remaining -= deltaTime;

            if (status.Remaining <= 0)
            {
                entity.StatusEffects.RemoveAt(i);
            }
        }
    }

    public ActionData? GetActionData(uint actionId) => actionDataProvider.GetActionData(actionId);


    public ActionData GetActionDataOrFallback(uint actionId, float animationDuration = 0f)
    {
        var source = actionDataProvider.GetActionData(actionId);
        if (source != null)
        {
            var data = HitSettlement.CloneActionData(source);
            ApplyActionModeAnimationDuration(data, animationDuration);
            return data;
        }

        var fallback = new ActionData
        {
            ActionId = actionId == 0 ? 7u : actionId,
            Name = actionId == 7 ? "Attack" : $"Action #{actionId}",
            RecastTime = 2.5f,
            RecastGroup = 58,
            Range = 3f,
            Shape = AoeShape.Single,
            DamageType = SimDamageType.Physical,
            AnimationLock = 0.6f,
        };
        ApplyActionModeAnimationDuration(fallback, animationDuration);
        VirtualActionModel.Apply(fallback, config.LightAttackPotency);
        return fallback;
    }

    private void ApplyActionModeAnimationDuration(ActionData actionData, float animationDuration)
    {
        if (animationDuration <= 0.05f)
            return;

        actionData.AnimationDuration = animationDuration;
        VirtualActionModel.Apply(actionData, config.LightAttackPotency);
    }

    public bool TrySpendPlayerActionMp(uint actionId, out ActionData actionData, out string? failReason)
        => TrySpendPlayerActionMp(actionId, 0f, out actionData, out failReason);

    public bool TrySpendPlayerActionMp(uint actionId, float animationDuration, out ActionData actionData, out string? failReason)
    {
        actionData = GetActionDataOrFallback(actionId, animationDuration);
        return TrySpendMp(State.PlayerState, actionData, out failReason);
    }

    public void RestorePlayerGuardMp(int guardCount)
    {
        if (guardCount <= 0)
            return;

        RestoreMp(State.PlayerState, GuardMpRestore * guardCount);
    }

    /// <summary>
    /// Action-Mode player attack: given a soft-target primary, fan out the action's REAL shape via
    /// <see cref="ResolveActionTargets"/> and apply with its real potency (or an override for the
    /// basic attack). Reuses the same shape module + feedback (swing/impact sound/hit-react/flytext)
    /// normal mode uses. The swing starts now; the hit itself (HP, number, flinch, threat, deaths) lands at
    /// the contact moment. Returns the number of enemies it takes in; 0 = whiff (caller plays animation-only).
    /// </summary>
    public int ApplyPlayerActionMode(uint actionId, ulong primaryEntityId, int potencyOverride = 0, float animationDuration = 0f)
    {
        var ps = State.PlayerState;
        if (!ps.IsAlive || ps.IsCaptive)
            return 0;

        var primary = State.GetEntity(primaryEntityId);
        if (primary == null || !primary.IsAlive || !IsHostile(ps, primary))
            return 0;

        var actionData = GetActionDataOrFallback(actionId, animationDuration);
        if (potencyOverride > 0)
        {
            actionData.Potency = potencyOverride;
            actionData.MpCost = 0;
        }

        // Action Mode has no placed ground/target reticle, so a circle AoE centres on the PLAYER
        // (full ring around you) instead of on the front-picked primary — fixes "circle only hits in
        // front". Cones/lines stay directional.
        if (actionData.Shape is AoeShape.Circle or AoeShape.GroundCircle)
            actionData.Shape = AoeShape.CircleSelf;

        // The press commits the swing; what the hit does waits for the contact (HitSettlement.ProcessPlayerAction).
        var hit = settlement.ProcessPlayerAction(
            actionData, primary, PlayerContactDelay(actionData, primary, out var isShot), isShot,
            EnableCriticalHits, EnableDirectHits,
            mpOnHit: actionId == 7 && potencyOverride > 0 ? BasicAttackMpRestore : 0);
        return hit?.TargetCount ?? 0;
    }

    /// <summary>
    /// Seconds from the player's key press to the hit connecting. A bow or gun shot connects when an enemy's
    /// does (<see cref="RangedContactDelay"/>: the release, then the flight); everything else when the weapon
    /// visually connects, the one delay the spark, hit-stop and camera shake have always used
    /// (<see cref="ICombatEngineSettings.HitFeedbackDelay"/>).
    /// </summary>
    private float PlayerContactDelay(ActionData actionData, SimulatedEntityState primary, out bool isShot)
    {
        var shot = actionData.DamageType == SimDamageType.Magical ? -1f : RangedContactDelay(State.PlayerState, primary);
        isShot = shot >= 0f;
        return isShot ? shot : MathF.Max(0f, config.HitFeedbackDelay);
    }

    /// <summary>
    /// A counter: one more hit of a skill of the player's, at once, on <paramref name="targetEntityId"/> wherever
    /// it stands, for what the skill deals it by the usual rules times <paramref name="multiplier"/>. No swing, no
    /// MP, no cooldown. An area skill is centred on the target (a cone or a line is aimed at it). It goes through
    /// the same settlement as every hit of the player's (<see cref="HitSettlement.ProcessPlayerAction"/>), landing
    /// with no delay and named (<see cref="ActionCombat.GuardRing.CounterLabel"/>). Null when the target is down
    /// or gone (the counter is dropped).
    /// </summary>
    public PlayerHit? CounterPlayerAttack(uint actionId, ulong targetEntityId, float multiplier, float animationDuration = 0f)
    {
        var ps = State.PlayerState;
        if (!ps.IsAlive || ps.IsCaptive)
            return null;

        var target = State.GetEntity(targetEntityId);
        if (target == null || !target.IsAlive || !IsHostile(ps, target))
            return null;

        var actionData = GetActionDataOrFallback(actionId, animationDuration);
        if (actionData.Shape is AoeShape.CircleSelf or AoeShape.GroundCircle or AoeShape.Donut)
            actionData.Shape = AoeShape.Circle;

        return settlement.ProcessPlayerAction(
            actionData, target, contactDelay: 0f, isShot: false,
            EnableCriticalHits, EnableDirectHits,
            damageScale: multiplier, label: ActionCombat.GuardRing.CounterLabel, playEffect: false);
    }

    /// <summary>The player's hits that have been made and have not landed yet (each can still be scaled, named or called off).</summary>
    public IReadOnlyList<PlayerHit> PlayerHitsInFlight => settlement.PlayerHitsInFlight;

    /// <summary>
    /// A hit of the player's has just landed on these targets (damage, number and flinch are done; deaths follow):
    /// the spark, hit-stop and camera shake hang on it, so they cannot drift from the damage.
    /// </summary>
    internal Action<PlayerHit, IReadOnlyList<AppliedActionDamage>>? OnPlayerHitSettled { get; set; }

    /// <summary>Engage a still-idle selected enemy (mirrors the sim-mode first-hit engage).</summary>
    private void EngageIdleTarget(uint entityId)
    {
        if (IsEnemyInitiationSuppressed)
            return;

        foreach (var npc in npcSelector.SelectedNpcs)
        {
            if (npc.SimulatedEntityId != entityId ||
                npc.AiState != CombatSimulator.Combat.CombatantAiState.Idle ||
                !npc.State.IsAlive)
                continue;
            npc.AiState = CombatSimulator.Combat.CombatantAiState.Engaging;
            npc.EngageDelayTimer = Ai.NpcAiController.PlayerTriggeredEngageDelay;
            Ai.NpcAiController.StaggerTimers(npc);
            AddLogEntry($"{npc.Name} engages!", CombatLogType.Info);
            break;
        }
    }

    /// <summary>Engage every currently registered living enemy. Dev pack aggro also calls this
    /// from its world tick so enemies that finish spawning after the first hit join the fight.</summary>
    public void EngageAllIdleEnemies()
    {
        if (IsEnemyInitiationSuppressed)
            return;

        foreach (var npc in npcSelector.SelectedNpcs)
        {
            if (npc.IsSpawned && npc.State.IsAlive)
                EngageIdleTarget(npc.SimulatedEntityId);
        }
    }

    private void TickMpRegen(SimulatedEntityState entity, float deltaTime)
    {
        // MP regenerates at ~200 MP per tick (3s), so ~67/s
        entity.RegenerateMp(67f, deltaTime);
    }

    private static bool TrySpendMp(SimulatedEntityState entity, ActionData actionData, out string? failReason)
    {
        failReason = null;
        var cost = Math.Max(0, actionData.MpCost);
        if (cost <= 0)
            return true;

        if (entity.CurrentMp < cost)
        {
            failReason = $"Not enough MP ({entity.CurrentMp}/{cost}).";
            return false;
        }

        entity.CurrentMp = Math.Max(0, entity.CurrentMp - cost);
        return true;
    }

    private static void RestoreMp(SimulatedEntityState entity, int amount)
    {
        if (amount <= 0 || entity.MaxMp <= 0)
            return;

        entity.CurrentMp = Math.Min(entity.MaxMp, entity.CurrentMp + amount);
    }

    public void RegisterNpcEntity(SimulatedNpc npc)
    {
        State.Entities[npc.SimulatedEntityId] = npc.State;
        if (npc.State.IsAlive)
            playerVictoryTriggered = false;
    }

    /// <summary>
    /// Free a slot in a full map-enemy pool by evicting the earliest-joined map
    /// enemy that is already dead. The evicted enemy is fully recovered: its
    /// ragdoll is cleared (if it was the ragdolled corpse), death animation reset,
    /// mode restored, and the real BattleNpc returned to its original map position
    /// and object kind. Returns true if an enemy was evicted, false when every map
    /// enemy is still alive (the pool is genuinely full and the newcomer is refused).
    /// </summary>
    public bool TryEvictDeadMapEnemy()
    {
        SimulatedNpc? victim = null;
        foreach (var npc in npcSelector.SelectedNpcs)
        {
            // Map enemies are real BattleNpcs (not client-controlled). Iteration is
            // in join order, so the first dead one found is the earliest joined.
            if (npc.IsClientControlled || npc.IsAlive)
                continue;
            victim = npc;
            break;
        }

        if (victim == null)
            return false;

        UnregisterNpcEntity(victim.SimulatedEntityId);

        unsafe
        {
            if (victim.BattleChara != null)
            {
                // Stop physics-driving the corpse before its position is restored.
                if (ragdollController.IsActive && ragdollController.TargetCharacterAddress == victim.Address)
                    ragdollController.Deactivate();

                animationController.ResetDeathAnimation((nint)victim.BattleChara);
                animationController.ClearBattleStance(victim);
                var character = (Character*)victim.BattleChara;
                character->Mode = CharacterModes.Normal;
                character->ModeParam = 0;
            }
        }

        // Restores original position, ObjectKind/SubKind and clears the NPC's target.
        npcSelector.DeselectNpc(victim);

        AddLogEntry($"{victim.Name} leaves the fight.", CombatLogType.Info);
        log.Info($"Evicted dead map enemy '{victim.Name}' to make room for a new one.");
        return true;
    }

    public void RegisterCompanionEntity(CombatCompanion companion)
    {
        State.Entities[companion.SimulatedEntityId] = companion.State;
    }

    public void UnregisterNpcEntity(uint entityId)
    {
        State.Entities.Remove(entityId);
    }

    public void AddLogEntry(string message, CombatLogType type)
    {
        CombatLog.Add(new CombatLogEntry
        {
            Timestamp = State.SimulationTime,
            Message = message,
            Type = type,
        });

        // Cap log size
        while (CombatLog.Count > 1000)
            CombatLog.RemoveAt(0);
    }

    public void Dispose()
    {
        StopSimulation();
    }
}
