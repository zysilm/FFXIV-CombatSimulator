// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;

namespace CombatSimulator.ActionCombat;

/// <summary>
/// A live enemy attack telegraph: the attack's area snapshotted when committed (<see cref="Shape"/>). The
/// osu-style approach circle reads off <see cref="Progress"/> and the grace state. The enemy's real attack
/// (swing + impact sound + hit-reaction) only fires at the strike moment via
/// <see cref="CombatEngine.ProcessNpcAction"/>, so it stays in sync with the circle closing. Guard is
/// double-sided: a press lands if the guard window is active at the strike (early tolerance) or within the
/// post-strike grace (late tolerance).
/// </summary>
public sealed class ActiveTelegraph
{
    public SimulatedNpc Source = null!;
    public NpcAttackRequest Request;
    /// <summary>Where the target stood at the snapshot: the enemy faces it, and stands still, until the strike.</summary>
    public Vector3 AimPoint;
    public float LeadInTotal;
    public float LeadInElapsed;
    public float WindupTotal;
    public float WindupElapsed;
    public bool Resolved;
    public float RecoveryRemaining;
    public bool TargetIsPlayer;
    /// <summary>The attack's own outcome, for its primary target.</summary>
    public TelegraphOutcome Outcome;
    /// <summary>The strike reaches the player as the player stands now (<see cref="TelegraphGuardRules.PlayerInStrike"/>).</summary>
    public bool PlayerInStrike;
    /// <summary>
    /// The player is threatened by this attack and shown its guard ring: exactly when the strike reaches them
    /// (<see cref="PlayerInStrike"/>), aimed at the player or not. Live while pending (stepping out hides the ring);
    /// as it stood at the strike once resolved; never for an attack that never struck.
    /// </summary>
    public bool PlayerThreatened => PlayerInStrike;
    /// <summary>
    /// How the attack ended for the player, for the ring's resolve flash and the duel camera
    /// (<see cref="TelegraphGuardRules.PlayerOutcome"/>): <see cref="TelegraphOutcome.Pending"/> while pending and
    /// when the player was not involved.
    /// </summary>
    public TelegraphOutcome PlayerOutcome;
    internal int[] Frames = Array.Empty<int>();
    internal NpcStrikeBudget? Burst;
    internal NpcModelActionSelection? PreparedSwing;
    public bool WindupAnimationPlayed;
    internal ushort ReleaseTimeline;
    internal string? ReleasePath;
    internal float ReleaseAt, ReleaseElapsed;
    /// <summary>Action row that authored the selected model-family windup; used only for VFX.</summary>
    public uint ModelVfxActionId;
    /// <summary>The selected model-family timeline scheduled its own native VFX track.</summary>
    public bool ModelTimelineOwnsVfx;
    /// <summary>Cast/channel VFX already spawned when this telegraph began — the strike skips it.</summary>
    public bool CastVfxPlayed;
    /// <summary>Whether its skill effects are shown (Limited); null in the other modes.</summary>
    internal ISkillShow? VfxUse;
    // After the circle closes (perfect moment), a short window where a late guard still counts.
    public bool InGrace;
    public float GraceRemaining;
    public float GraceTotal;
    /// <summary>The area drawn and judged, snapshotted at commit; see <see cref="TelegraphShape"/>.</summary>
    public TelegraphShape Shape;
    /// <summary>
    /// Action row the area came from: the request's own, or — for an auto-attack that
    /// borrowed an area row's animation — that row (<see cref="EnemyAttackArea.Source"/>).
    /// </summary>
    public uint AreaActionId;
    public int MarkerId;

    public bool IsApproachActive => LeadInElapsed >= LeadInTotal;
    public float Progress => !IsApproachActive || WindupTotal <= 0f
        ? 0f
        : Math.Clamp(WindupElapsed / WindupTotal, 0f, 1f);
}

/// <summary>
/// Owns active enemy telegraphs: windup → strike (with a late-guard grace) → recovery.
/// The area is the snapshot taken at commit, drawn as it is; the enemy faces where the target stood then and
/// does not walk until the strike (<see cref="TryGetWindupAim"/>), so the drawn area, the swing and the hit
/// agree and stepping out of the drawn area dodges. Who is hit is tested against the live positions in that
/// fixed area; hits reuse CombatEngine.ProcessNpcAction so the full attack (swing, impact sound,
/// hit-reaction, flytext) plays at the strike.
/// </summary>
public sealed class TelegraphSystem
{
    private const float RecoveryDuration = 0.3f;

    private readonly CombatEngine combatEngine;
    private readonly IWindupPresentation animationController;
    private readonly IEnemyAttackSettings config;
    private readonly Func<bool> playerGuardActive;
    private readonly Action playerPerfectGuard;
    private readonly IPluginLog log;
    private readonly EnemyAreaMarkers markers;
    private readonly List<ActiveTelegraph> active = new();
    // Borrowed area rows already announced in the log (one line per row per session).
    private readonly HashSet<uint> loggedBorrowedAreas = new();
    // Projectile strikes already announced in the log (one line per action and timeline per session).
    private readonly HashSet<(uint Action, ushort Timeline)> loggedProjectileStrikes = new();

    public IReadOnlyList<ActiveTelegraph> Active => active;

    /// <summary>
    /// The player has just guarded this enemy's strike: (the enemy, how fast the guard ring was closing, in
    /// closes per second, <see cref="GuardRing.ShrinkSpeed"/>). Raised once the strike is finished, so it changes
    /// nothing of the strike's own timing. The counter hangs on it (<see cref="ActionModeController"/>).
    /// </summary>
    public Action<SimulatedNpc, float>? PlayerGuardSucceeded { get; set; }

    public TelegraphSystem(
        CombatEngine combatEngine,
        IWindupPresentation animationController,
        IEnemyAttackSettings config,
        Func<bool> playerGuardActive,
        Action playerPerfectGuard,
        IPluginLog log,
        EnemyAreaMarkers markers)
    {
        this.combatEngine = combatEngine;
        this.animationController = animationController;
        this.config = config;
        this.playerGuardActive = playerGuardActive;
        this.playerPerfectGuard = playerPerfectGuard;
        this.log = log;
        this.markers = markers;
    }

    public void Spawn(SimulatedNpc source, in NpcAttackRequest req, float defaultWindup)
    {
        var target = combatEngine.State.GetEntity(req.TargetId);
        if (target == null || !target.IsAlive)
            return;

        // Select once before scheduling, including when playback waits for a cast.
        NpcModelActionSelection? prepared = null;
        int[] frames = Array.Empty<int>();
        int? projectileFlyText = null;
        if (config.ActionEnemyWindupSwing && (req.Style == NpcAttackStyle.Melee ||
            (req.IsAutoAttack && req.Style == NpcAttackStyle.Auto)))
            prepared = animationController.PrepareWindup(source, req.ActionId, out frames, out projectileFlyText);
        float initialSpeed = frames.Length > 0 ? animationController.SwingRate(source.SimulatedEntityId) : 1f;
        var (windup, normalizedLeadIn) = NpcStrikeTiming.Plan(
            frames.Length > 0 ? frames[0] : 0, defaultWindup, req.CastTime,
            initialSpeed, motionCue: frames.Length > 0);
        if (projectileFlyText is { } fly && prepared is { } swing && loggedProjectileStrikes.Add((req.IsAutoAttack ? swing.ActionId : req.ActionId, swing.TimelineId)))
            log.Info($"Telegraph: {source.Name}'s " +
                     (req.IsAutoAttack
                         ? swing.ActionId != 0 ? $"auto-attack (borrowed action {swing.ActionId})" : $"auto-attack (timeline {swing.TimelineId})"
                         : $"skill {req.ActionId}") +
                     (frames.Length > 0
                         ? $": strike at C011 f{frames[0]} (projectile), windup {windup:F2}s."
                         : $": {(fly >= 0 ? $"C011 f{fly} outside frames {NpcStrikeTiming.FirstStrikeFrame}..{NpcStrikeTiming.LastStrikeFrame}" : "no C011")} (projectile), fixed windup {windup:F2}s."));

        // Snapshot the attack's area now (origin, facing, size), draw it, and hit against exactly it at
        // the strike. An auto-attack that plays a borrowed area row's animation takes that row's area; a
        // melee swing with no area sweeps a frontal cone; ranged/magic single-target hits the target alone.
        var shape = SnapshotShape(combatEngine, source, req, target, prepared?.ActionId ?? 0, out var areaActionId);
        // Before anything asks for an effect: a skill at the player is shown from its start.
        var vfxUse = animationController.BeginSkill(source.SimulatedEntityId, req.IsAutoAttack,
            target.IsPlayer || ReachesPlayer(false, shape));

        var release = (req.Style is NpcAttackStyle.Ranged or NpcAttackStyle.Magic ||
            (req.IsAutoAttack && req.Style == NpcAttackStyle.Auto && frames.Length == 0))
            ? animationController.PrepareRangedRelease(source, req.ActionId, req.IsAutoAttack)
            : null;
        float releaseAt = 0f;
        if (release is { } shot)
            (normalizedLeadIn, releaseAt) = NpcStrikeTiming.Release(shot.Impact, windup, normalizedLeadIn);

        source.State.AnimationLock = MathF.Max(source.State.AnimationLock, normalizedLeadIn + windup / (initialSpeed > 0f ? initialSpeed : 1f));
        var windupAnimationPlayed = false;
        var modelVfxActionId = 0u;
        var modelTimelineOwnsVfx = false;
        if (release == null && normalizedLeadIn <= 0f)
            windupAnimationPlayed = TryPlayWindupAnimation(
                source,
                req, prepared,
                out modelVfxActionId,
                out modelTimelineOwnsVfx);

        // Ranged/magic skills get no windup swing, so nothing marks the cast visually until the
        // strike — where the cast VFX spawned and vanished in the same instant. Light the channel
        // up front so the caster visibly casts for the whole windup; the strike then skips it.
        var castVfxPlayed = false;
        if (!req.IsAutoAttack && req.Style is NpcAttackStyle.Ranged or NpcAttackStyle.Magic)
        {
            var castData = combatEngine.GetActionData(req.ActionId);
            if (castData != null)
                castVfxPlayed = animationController.PlayNpcCastVfx(source, castData);
        }

        if (req.IsAutoAttack && shape.IsArea && !shape.IsSwing && loggedBorrowedAreas.Add(areaActionId))
            log.Info($"Telegraph: {source.Name}'s auto-attack takes the area of borrowed action {areaActionId} " +
                     $"({shape.Kind} r{shape.Radius:F1} w{shape.Width:F1} {float.RadiansToDegrees(shape.HalfAngleRad * 2f):F0}°, " +
                     $"windup {windup:F2}s).");

        // The enemy's real swing fires at the strike (when the circle closes), so it stays
        // synced with the telegraph and keeps its impact sound/reaction.
        var telegraph = new ActiveTelegraph
        {
            Shape = shape,
            AreaActionId = areaActionId,
            Frames = frames,
            Burst = frames.Length > 1 ? new NpcStrikeBudget(frames.Length) : null,
            Source = source,
            Request = req,
            AimPoint = combatEngine.GetSimulatedEntityPosition(target),
            LeadInTotal = normalizedLeadIn,
            LeadInElapsed = 0f,
            WindupTotal = MathF.Max(0.01f, windup),
            WindupElapsed = 0f,
            TargetIsPlayer = target.IsPlayer,
            Outcome = TelegraphOutcome.Pending,
            PreparedSwing = prepared,
            ReleaseTimeline = release?.Timeline ?? 0,
            ReleasePath = release?.Path,
            ReleaseAt = releaseAt,
            WindupAnimationPlayed = windupAnimationPlayed,
            ModelVfxActionId = modelVfxActionId,
            ModelTimelineOwnsVfx = modelTimelineOwnsVfx,
            CastVfxPlayed = castVfxPlayed,
            VfxUse = vfxUse,
        };
        UpdatePlayerThreat(telegraph);
        AddMarker(telegraph);
        active.Add(telegraph);
    }

    private void AddMarker(ActiveTelegraph t)
        => t.MarkerId = markers.Add(t.Source.SimulatedEntityId, t.AreaActionId,
            t.Shape, t.LeadInTotal + t.WindupTotal, telegraph: t);

    public void Tick(float dt)
    {
        var lateTol = MathF.Max(0f, config.GuardLateTolerance);

        for (int i = active.Count - 1; i >= 0; i--)
        {
            var t = active[i];

            if (t.Resolved)
            {
                t.RecoveryRemaining -= dt;
                if (t.RecoveryRemaining <= 0f)
                    active.RemoveAt(i);
                continue;
            }

            var target = combatEngine.State.GetEntity(t.Request.TargetId);
            if (target == null || !target.IsAlive || !t.Source.State.IsAlive)
            {
                // The attack never strikes: nothing reached the player.
                t.PlayerInStrike = false;
                t.VfxUse?.Contact(false, last: true);
                Finish(t, TelegraphOutcome.Dodged);
                continue;
            }
            UpdatePlayerThreat(t);
            t.VfxUse?.Hold(t.PlayerInStrike);

            if (t.ReleasePath is { } releasePath)
            {
                t.ReleaseElapsed += dt;
                if (t.ReleaseElapsed >= t.ReleaseAt)
                {
                    t.ReleasePath = null;
                    t.WindupAnimationPlayed = animationController.PlayRangedRelease(t.Source,
                        t.Request.TargetId <= uint.MaxValue ? (uint)t.Request.TargetId : 0,
                        t.ReleaseTimeline, releasePath);
                    t.ModelTimelineOwnsVfx = t.WindupAnimationPlayed &&
                        animationController.HasReleaseVfx(releasePath);
                }
            }

            var windupDt = dt;
            if (!t.IsApproachActive)
            {
                t.LeadInElapsed += dt;
                if (!t.IsApproachActive)
                    continue;

                windupDt = MathF.Max(0f, t.LeadInElapsed - t.LeadInTotal);
                t.LeadInElapsed = t.LeadInTotal;
                if (t.ReleaseTimeline == 0 && !t.WindupAnimationPlayed)
                    t.WindupAnimationPlayed = TryPlayWindupAnimation(
                        t.Source,
                        t.Request, t.PreparedSwing,
                        out t.ModelVfxActionId,
                        out t.ModelTimelineOwnsVfx);
                if (windupDt <= 0f)
                    continue;
            }

            if (!t.WindupAnimationPlayed) t.Burst = null;
            var speed = t.Frames.Length > 0 && t.WindupAnimationPlayed
                ? animationController.SwingRate(t.Source.SimulatedEntityId) : 1f;
            t.WindupElapsed += windupDt * speed;
            if (t.Frames.Length > 0 && !t.InGrace && t.WindupElapsed < t.WindupTotal)
                t.Source.State.AnimationLock = MathF.Max(t.Source.State.AnimationLock, dt);

            if (!t.InGrace)
            {
                if (t.WindupElapsed < t.WindupTotal)
                    continue;

                // Perfect moment — the outer ring has closed onto the inner ring. Whoever the strike reaches
                // decides: the primary, and the player when it is the primary or stands in the area.
                var primaryInside = IsInside(t, target);
                var guardActive = t.PlayerInStrike && playerGuardActive();
                var grace = lateTol;
                if (t.Burst is { } burst && burst.Index + 1 < t.Frames.Length && speed > 0f)
                {
                    var next = (t.Frames[burst.Index + 1] - t.Frames[burst.Index]) / 30f;
                    grace = MathF.Min(grace, (next - (t.WindupElapsed - t.WindupTotal)) / speed);
                }
                switch (TelegraphGuardRules.AtStrike(primaryInside, t.PlayerInStrike, guardActive, grace))
                {
                    case TelegraphStrikeStep.PlayerGuards:
                        DoGuard(t, primaryInside, target);
                        break;
                    case TelegraphStrikeStep.Hit:
                        DoHit(t);
                        break;
                    case TelegraphStrikeStep.Dodge:
                        DoDodge(t);
                        break;
                    default:
                        // In the strike but not guarding — open the late-guard grace before the strike lands.
                        t.InGrace = true;
                        t.GraceTotal = grace;
                        t.GraceRemaining = grace;
                        break;
                }
            }
            else
            {
                var primaryInside = IsInside(t, target);
                var guardActive = t.PlayerInStrike && playerGuardActive();
                if (!guardActive)
                {
                    t.GraceRemaining -= dt;
                    if (t.Burst is { } sequence && sequence.Index + 1 < t.Frames.Length &&
                        t.WindupElapsed >= t.WindupTotal + (t.Frames[sequence.Index + 1] - t.Frames[sequence.Index]) / 30f)
                        t.GraceRemaining = 0f;
                }
                switch (TelegraphGuardRules.InGrace(primaryInside, t.PlayerInStrike, guardActive, t.GraceRemaining <= 0f))
                {
                    case TelegraphStrikeStep.PlayerGuards:
                        DoGuard(t, primaryInside, target);
                        break;
                    case TelegraphStrikeStep.Hit:
                        DoHit(t);
                        break;
                    case TelegraphStrikeStep.Dodge:
                        DoDodge(t);
                        break;
                }
            }
        }
    }

    /// <summary>Whether the target stands in the snapshotted area (its centre point, as before).</summary>
    private bool IsInside(ActiveTelegraph t, SimulatedEntityState target)
        => t.Shape.Contains(combatEngine.GetSimulatedEntityPosition(target));

    /// <summary>
    /// Whether the strike reaches the player as the player stands now, and so whether the player is shown its
    /// guard ring (<see cref="TelegraphGuardRules"/>): live, every tick while the telegraph is pending.
    /// </summary>
    private void UpdatePlayerThreat(ActiveTelegraph t)
        => t.PlayerInStrike = ReachesPlayer(t.TargetIsPlayer, t.Shape);

    private bool ReachesPlayer(bool targetIsPlayer, in TelegraphShape shape)
    {
        var player = combatEngine.State.PlayerState;
        return TelegraphGuardRules.PlayerInStrike(
            targetIsPlayer, shape, player.IsAlive, combatEngine.GetSimulatedEntityPosition(player));
    }

    /// <summary>
    /// This contact lands now; <see cref="ActiveTelegraph.PlayerInStrike"/> says whether on the player, guarded or not.
    /// Told before the contact's effects are requested, so they follow it.
    /// </summary>
    private static void JudgeEffects(ActiveTelegraph t)
        => t.VfxUse?.Contact(t.PlayerInStrike, last: t.Burst == null || t.Burst.Index + 1 >= t.Frames.Length);

    /// <summary>Areas (skills, borrowed rows, melee swings) resolve everyone standing in them, not just the primary.</summary>
    private static bool HasArea(ActiveTelegraph t) => EnemyAttackArea.HitArea(t.Shape) != null;

    /// <summary>
    /// Snapshot the area of an enemy attack against <paramref name="target"/> (<see cref="EnemyAttackArea"/>):
    /// a skill's own row, or for an auto-attack the area row whose animation it borrowed
    /// (<paramref name="borrowedActionId"/>, the attack pool's ActionId); otherwise a melee swing's frontal cone
    /// or, ranged/magic, the circle on the target. <paramref name="areaActionId"/> is the row the area came from
    /// (logged once per borrowed row).
    /// </summary>
    public static TelegraphShape SnapshotShape(
        CombatEngine engine, SimulatedNpc source, in NpcAttackRequest req, SimulatedEntityState target,
        uint borrowedActionId, out uint areaActionId)
    {
        var skill = req.IsAutoAttack ? null : AreaOf(engine.GetActionData(req.ActionId));
        var borrowed = req.IsAutoAttack && borrowedActionId != 0 ? AreaOf(engine.GetActionData(borrowedActionId)) : null;
        var area = EnemyAttackArea.Source(req.IsAutoAttack, skill, borrowed);
        areaActionId = req.IsAutoAttack && area != null ? borrowedActionId : req.ActionId;

        return EnemyAttackArea.Snapshot(
            area,
            req.Radius,
            engine.GetSimulatedEntityPosition(source.State),
            source.HitboxRadius,
            engine.GetSimulatedEntityPosition(target),
            EnemyAttackArea.IsMeleeSwing(req.Style, source.Behavior.AutoAttackStyle),
            source.Behavior.AutoAttackRange);
    }

    /// <summary>
    /// The point an enemy winding up an attack faces: where its target stood at the snapshot, so the swing
    /// goes where the area was drawn. While this is true the enemy also stands still (the AI gives it no
    /// walking goal); it is false once the strike has resolved.
    /// </summary>
    public bool TryGetWindupAim(uint npcSimId, out Vector3 aim)
    {
        foreach (var t in active)
        {
            if (t.Resolved || t.Source.SimulatedEntityId != npcSimId)
                continue;
            aim = t.AimPoint;
            return true;
        }
        aim = default;
        return false;
    }

    private static ActionArea? AreaOf(ActionData? data)
        => data == null ? null : new ActionArea(data.Shape, data.CastType, data.Radius, data.Width, data.ConeAngleDeg, data.InnerRadius);

    private SimulatedActionResult ResolveStrike(ActiveTelegraph t, ulong excludeTargetId = 0)
        => combatEngine.ProcessNpcAction(
            t.Source, t.Request.ActionId, t.Request.TargetId,
            t.Request.Potency, t.Request.Style, t.Request.Radius,
            suppressCasterActionEffect: t.WindupAnimationPlayed,
            suppressCastVfx: t.CastVfxPlayed,
            modelVfxActionId: t.ModelVfxActionId,
            modelTimelineOwnsVfx: t.ModelTimelineOwnsVfx,
            area: EnemyAttackArea.HitArea(t.Shape),
            excludeTargetId: excludeTargetId, burst: t.Burst);

    /// <summary>
    /// The player guards the strike (aimed at the player, or at someone else with the player in its area). The
    /// guard protects the player alone: the primary, when it is someone else, and everyone else still standing in
    /// the area (a melee swing's included) take the hit (the full swing then plays through the strike).
    /// </summary>
    private void DoGuard(ActiveTelegraph t, bool primaryInside, SimulatedEntityState target)
    {
        playerPerfectGuard();
        JudgeEffects(t);
        var playerId = TelegraphGuardRules.GuardSpares(t.TargetIsPlayer, t.Request.TargetId, combatEngine.State.PlayerState.EntityId);
        var struckOthers = HasArea(t) && ResolveStrike(t, playerId).Success;
        if (!t.WindupAnimationPlayed && !struckOthers)
            PlayWhiffSwing(t);
        // Nobody was struck, so nothing asked for the effects; in Limited a guarded skill shows them on the player.
        if (!struckOthers && t.VfxUse is { Auto: false } && !t.ModelTimelineOwnsVfx)
            combatEngine.PlayGuardedSkillVfx(t.Source.State,
                t.ModelVfxActionId != 0 ? t.ModelVfxActionId : t.Request.ActionId, t.CastVfxPlayed);
        if (!t.TargetIsPlayer)
            log.Info($"Guard: guarded {t.Source.Name}'s strike aimed at {target.Name}; " +
                     (primaryInside ? "companion still struck." : "companion was out of the area."));
        // The ring the player has just read: this strike's windup at the enemy's animation speed (read
        // before Finish, which moves a multi-hit swing on to its next contact).
        var ringSpeed = GuardRing.ShrinkSpeed(t.WindupTotal,
            t.Frames.Length > 0 && t.WindupAnimationPlayed ? animationController.SwingRate(t.Source.SimulatedEntityId) : 1f);
        Finish(t, TelegraphGuardRules.GuardedOutcome(t.TargetIsPlayer, primaryInside), playerGuarded: true);
        PlayerGuardSucceeded?.Invoke(t.Source, ringSpeed);
    }

    private void DoHit(ActiveTelegraph t)
    {
        // Full attack: swing + impact sound + target hit-reaction + flytext all fire here, in
        // sync with the circle closing. (Same path normal mode uses, so feedback matches.) The
        // engine ties the sound/hit-react to a swing, so on a HIT this is the one case that can
        // briefly double-swing when a windup swing already played.
        JudgeEffects(t);
        ResolveStrike(t);
        Finish(t, TelegraphOutcome.Hit);
    }

    private void DoDodge(ActiveTelegraph t)
    {
        // The primary stepped out, but a real area still lands on whoever else is inside it.
        JudgeEffects(t);
        var struckOthers = HasArea(t) && ResolveStrike(t).Success;
        if (!t.WindupAnimationPlayed && !struckOthers)
            PlayWhiffSwing(t);
        Finish(t, TelegraphOutcome.Dodged);
    }

    private void PlayWhiffSwing(ActiveTelegraph t)
    {
        // Show the enemy attack even when it's blocked/dodged. Ranged/magic play their cast pose
        // (no projectile/damage) so a parried staff enemy isn't animation-less.
        // A real skill whiffs with its own timeline; the generic melee whiff picks a random one
        // from the model family, which on a monster is some other skill's animation.
        if (config.EnemyMonsterRealSkills && !t.Request.IsAutoAttack &&
            t.Request.Style is NpcAttackStyle.Melee or NpcAttackStyle.Auto)
            PlayWhiffPose(t);
        else if (t.Request.Style is NpcAttackStyle.Melee or NpcAttackStyle.Auto)
            animationController.PlayNpcMeleeAnimationOnly(t.Source);
        else
            PlayWhiffPose(t);
    }

    private void PlayWhiffPose(ActiveTelegraph t)
        => animationController.PlayNpcWindupPose(t.Source, t.Request.ActionId,
            combatEngine.State.PlayerState.EntityId, out t.ModelVfxActionId, out t.ModelTimelineOwnsVfx);

    // Physical melee swings (auto-attacks AND melee weaponskills) play their real animation at the
    // START of the windup and get single-swing suppression at the strike — so the swing reads as a
    // wind-up instead of firing after the circle closes. Ranged/magic keep the full ActionEffect at
    // the strike so their projectile/cast VFX and damage fire together (a windup pose would launch
    // the projectile early with no damage). A humanoid enemy plays the real weaponskill because it
    // shares the player skeleton and wields a real weapon; monsters never reach here (auto-only).
    private bool TryPlayWindupAnimation(
        SimulatedNpc source,
        in NpcAttackRequest req,
        NpcModelActionSelection? prepared,
        out uint modelVfxActionId,
        out bool modelTimelineOwnsVfx)
    {
        modelVfxActionId = 0;
        modelTimelineOwnsVfx = false;
        if (!config.ActionEnemyWindupSwing)
            return false;

        var isPhysicalSwing = req.Style == NpcAttackStyle.Melee ||
                              (req.IsAutoAttack && req.Style != NpcAttackStyle.Ranged);
        return isPhysicalSwing &&
               animationController.PlayNpcWindupPose(
                   source,
                   req.ActionId,
                   req.TargetId <= uint.MaxValue ? (uint)req.TargetId : 0,
                   out modelVfxActionId,
                   out modelTimelineOwnsVfx, prepared);
    }

    /// <summary>
    /// End the contact: a multi-hit swing moves on to its next contact; otherwise the attack resolves with
    /// <paramref name="outcome"/> for its primary and, for the player, the guard or whether the strike reached them
    /// (<see cref="TelegraphGuardRules.PlayerOutcome"/>).
    /// </summary>
    private void Finish(ActiveTelegraph t, TelegraphOutcome outcome, bool playerGuarded = false)
    {
        markers.Remove(t.MarkerId);
        t.MarkerId = 0;
        if (t.Burst is { } burst && t.WindupAnimationPlayed && burst.Index + 1 < t.Frames.Length &&
            t.Source.State.IsAlive && combatEngine.State.GetEntity(t.Request.TargetId) is { IsAlive: true })
        {
            // Carry elapsed animation time through late input and frame overshoot.
            int previous = t.Frames[burst.Index++];
            t.WindupElapsed = MathF.Max(0f, t.WindupElapsed - t.WindupTotal);
            t.WindupTotal = (t.Frames[burst.Index] - previous) / 30f;
            t.LeadInElapsed = t.LeadInTotal = 0f;
            t.InGrace = false;
            t.GraceRemaining = t.GraceTotal = 0f;
            AddMarker(t);
            return;
        }
        t.Outcome = outcome;
        t.PlayerOutcome = TelegraphGuardRules.PlayerOutcome(outcome, playerGuarded, t.TargetIsPlayer, t.PlayerInStrike);
        t.InGrace = false;
        t.Resolved = true;
        t.RecoveryRemaining = RecoveryDuration;
    }

    /// <summary>
    /// True while the given enemy is mid-windup on a telegraph. Used to suppress
    /// hit-reaction flinch so committed enemy attacks cannot be stunlocked.
    /// </summary>
    public bool IsWindingUp(uint npcSimId)
    {
        foreach (var t in active)
            if (!t.Resolved && t.Source.SimulatedEntityId == npcSimId)
                return true;
        return false;
    }

    /// <summary>
    /// True while the enemy has ANY live telegraph (windup, late-guard grace, or post-strike
    /// recovery). The AI must not commit a new attack while busy — doing so on the old, too-short
    /// animation lock is what let a second swing overlap the first (the "double attack").
    /// </summary>
    public bool IsBusy(uint npcSimId)
    {
        foreach (var t in active)
            if (t.Source.SimulatedEntityId == npcSimId)
                return true;
        return false;
    }

    /// <summary>
    /// A telegraph still in its cast lead-in, for drawing a cast bar: Action Mode turns a cast
    /// into lead-in instead of an engine cast, so the HP bar has nothing else to read.
    /// </summary>
    public bool TryGetCast(uint npcSimId, out uint actionId, out float progress)
    {
        foreach (var t in active)
        {
            if (t.Resolved || t.Source.SimulatedEntityId != npcSimId || t.LeadInTotal <= 0f)
                continue;
            actionId = t.Request.ActionId;
            var total = t.LeadInTotal + t.WindupTotal;
            progress = Math.Clamp((t.LeadInElapsed + t.WindupElapsed) / total, 0f, 1f);
            return true;
        }
        actionId = 0;
        progress = 0f;
        return false;
    }

    public void Clear()
    {
        foreach (var t in active)
            markers.Remove(t.MarkerId);
        active.Clear();
    }
}
