// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;
// Alias only the VfxObject type so we don't pull in Graphics.Scene.Object (clashes with System.Object).
using VfxObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.VfxObject;
using GameUIState = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState;

// ActorVfxCreate spawns a .avfx on an actor (same function VFXEditor / Brio use)
// Signature from VFXEditor: scans the function body directly

namespace CombatSimulator.Animation;

public class ActionEffectRequest
{
    public uint SourceEntityId { get; set; }
    public Vector3 SourcePosition { get; set; }
    public uint ActionId { get; set; }
    public float AnimationLock { get; set; } = 0.6f;
    public float SourceRotation { get; set; }
    public bool IsSourcePlayer { get; set; }
    /// <summary>Caster is a hostile NPC — not the player, not a companion. Only these are subject
    /// to the VFX distance cull (config.NpcSkillVfxMaxDistance); our own side always shows.</summary>
    public bool IsHostileSource { get; set; }
    public bool IsRanged { get; set; }
    public NpcAttackStyle AttackStyle { get; set; } = NpcAttackStyle.Auto;
    public ushort AnimationStartTimelineId { get; set; }
    public ushort AnimationEndTimelineId { get; set; }

    // VFX paths resolved from Lumina + TMB data
    public string CastVfxPath { get; set; } = string.Empty;
    public string StartVfxPath { get; set; } = string.Empty;
    public List<string> CasterVfxPaths { get; set; } = new();
    public List<string> TargetVfxPaths { get; set; } = new();

    /// <summary>Cast/channel VFX already spawned when the cast began — don't spawn them again
    /// at the strike (see AnimationController.PlayNpcCastVfx).</summary>
    public bool SuppressCastVfx { get; set; }

    /// <summary>The selected model-family timeline owns its complete native VFX track. Suppress
    /// the simulator Action's unrelated caster/target VFX so it cannot overwrite that pairing.</summary>
    public bool SuppressActionVfx { get; set; }

    /// <summary>Seconds from this effect being played to the weapon actually connecting (a bow's
    /// release plus the arrow's flight). Negative = unknown; the hit-feedback delay rule applies.</summary>
    public float ContactDelay { get; set; } = -1f;

    public List<TargetEffect> Targets { get; set; } = new();
}

public class TargetEffect
{
    public ulong TargetId { get; set; }
    public int Damage { get; set; }
    public int Healing { get; set; }
    public bool IsCritical { get; set; }
    public bool IsDirectHit { get; set; }
    public SimDamageType DamageType { get; set; }
}

public unsafe class AnimationController : IDisposable
{
    private readonly IPluginLog log;
    private readonly IClientState clientState;
    private readonly EmoteTimelinePlayer emotePlayer;
    private readonly NpcModelActionTimelineProvider npcModelActionTimelines;
    private readonly NpcTimelineVfxTrackProvider npcTimelineVfxTracks;
    public EmoteTimelinePlayer EmotePlayer => emotePlayer;
    /// <summary>Shared so monster skill kits read the same model families the animations come from.</summary>
    public NpcModelActionTimelineProvider NpcModelActions => npcModelActionTimelines;
    private readonly IAnimationSettings config;
    private readonly IDataManager dataManager;
    private readonly Dictionary<uint, float> actionAnimationDurationCache = new();
    private readonly Dictionary<string, ushort> actionTimelineKeyCache = new(StringComparer.OrdinalIgnoreCase);

    // Monotonically increasing sequence number for fabricated ActionEffects
    private uint globalSequence = 0x10000000;

    // Cached "Play Dead" emote timeline IDs (resolved at init)
    internal const uint PlayDeadEmote = 143;
    private ushort playDeadLoopTimeline;
    private ushort playDeadIntroTimeline;
    private bool playDeadResolved;

    // Battle dead ActionTimeline IDs keep weapons drawn (no sheathing).
    // Known IDs: battle/dead = 8935 (falling), battle/dead_pose = 8936 (settled).
    private ushort battleDeadIntroTimeline = 8935;
    private ushort battleDeadLoopTimeline = 8936;
    private bool battleDeadResolved;
    private ushort guardTimeline;
    // Guard-sound suppression. The guard timeline emits one of two sub-sounds (idx 39/40)
    // from a shared battle .scd — both are the crisp guard "ting" (confirmed via GuardSoundDiag).
    // We open a short window on each guard press and redirect those sub-sounds to a silent .scd
    // (SoundFilter's trick), so the animation plays without the sound; success feedback is the
    // guard VFX instead.
    private static readonly int[] GuardSoundIndices = { 39, 40 };
    private long guardSoundWindowUntilTicks;
    private nint noSoundScdPtr;
    private nint noSoundInfoPtr;
    // Set for one tick when a successful guard re-triggers the guard timeline: the next guard
    // ting (idx 39/40) is let through instead of muted, so the game itself emits the genuine ting
    // as success feedback. Direct replay via the play function doesn't work (it needs the caller's
    // finalize step), so we re-trigger the timeline instead.
    private bool allowGuardTingOnce;
    // A game draw of the player's weapon asked for during a fight (DrawPlayerWeaponForFight) that has not shown on
    // the model yet, and how long ago.
    private bool weaponDrawPending;
    private float weaponDrawWaited;
    private float weaponKeepOutTimer;
    private bool playerSessionVisualCaptured;
    private bool playerSessionWeaponDrawn;
    private byte playerSessionModelState;
    private bool playerSessionInCombat;
    private bool playerSessionIsHostile;
    private ushort monsterRangedAutoAttackTimeline;
    private ushort npcMeleeAutoAttackTimeline;
    private ushort damageTimeline = 68; // ActionTimeline "battle/damage" — additive hit reaction

    // ActorVfxCreate spawns a .avfx particle effect attached to an actor.
    private delegate nint ActorVfxCreateDelegate(
        string path, nint a2, nint a3, float a4, char a5, ushort a6, char a7);

    private ActorVfxCreateDelegate? actorVfxCreate;
    private nint actorVfxCreateAddr;

    // ActorVfxRemove removes a spawned VFX by pointer (same function VFXEditor uses).
    private delegate nint ActorVfxRemoveDelegate(nint vfx, char a2);

    private ActorVfxRemoveDelegate? actorVfxRemove;
    private nint actorVfxRemoveAddr;

    private delegate void ActorVfxDtorDelegate(nint vfx);
    private Hook<ActorVfxDtorDelegate>? actorVfxDtorHook;

    // Static (world-positioned) VFX: an instance not bound to any actor, so its world matrix is NOT
    // recomputed from an actor skeleton each frame and writes to Position/Rotation/Scale stick.
    // Create / run / transform go through the typed FFXIVClientStructs VfxObject API
    // (VfxObject.Create + VfxObject.Update + DrawObject.UpdateTransforms), which is auto-resolved and
    // needs no manual signature. Only the remove function is scanned manually (FCS exposes no destroy).
    private delegate void StaticVfxRemoveDelegate(nint vfx);
    private StaticVfxRemoveDelegate? staticVfxRemove;
    private nint staticVfxRemoveAddr;

    /// <summary>Whether manual (actor-attached) VFX spawning is available.</summary>
    public bool StaticVfxAvailable => actorVfxCreate != null;

    // Game's per-effect SFX dispatch — the same function SoundFilter hooks to mute sounds.
    // a1 points at the sound info; the loaded .scd data pointer lives at *(byte**)(a1+8);
    // idx selects the sub-sound. Returning Original keeps audio untouched (log-only for now).
    private delegate void* PlaySpecificSoundDelegate(long a1, int idx);
    private Hook<PlaySpecificSoundDelegate>? playSpecificSoundHook;
    private readonly List<TrackedActorVfx> trackedActorVfx = new();
    private readonly List<PendingNpcTimelineVfx> pendingNpcTimelineVfx = new();
    // Manually-spawned VFX are orphans — nothing in the game's action lifecycle reaps them, so they
    // are tracked and removed on a timer or they linger until a client restart. The budget starts
    // from a per-type FLOOR (a spell's effect lingers far longer than a weaponskill's) and is then
    // raised to cover the action's real animation length, so a long skill is never cut off
    // mid-play. Enemies cast instantly now, so animation length is the whole on-screen span.
    private const float PhysicalVfxTtl = 2.5f;
    private const float SpellVfxTtl = 6.0f;
    private const float VfxTtlGrace = 1.0f;   // headroom past the animation so the tail isn't clipped
    private const float MaxVfxTtl = 15.0f;    // hard ceiling: a bad duration read must never mean "never removed"
    private const float UntrackedVfxTtl = 0.0f;
    private const int MaxTrackedActorVfx = 256;
    // How long an impact effect keeps its skill's slot (Limited). It is not tracked, so its end is not seen: the
    // authored length of the job kits' target effects is 3.3 s in the median.
    private const float ImpactVfxSeconds = 3.5f;

    private sealed class TrackedActorVfx
    {
        public nint Ptr;
        public float Remaining;
        public string Path = string.Empty;
        public uint OwnerEntityId;
        public SkillUse? Use;
    }

    private sealed class PendingNpcTimelineVfx
    {
        public string Path = string.Empty;
        public uint SourceEntityId;
        public uint TargetEntityId;
        public float Remaining;
        public float Lifetime;
        public NpcTimelineVfxRole Role;
        public bool FollowSwing;
        public SkillUse? Use;
    }

    /// <summary>Resolved address of the native ActorVfxCreate function (0 if unresolved).</summary>
    public nint ActorVfxCreateAddress => actorVfxCreateAddr;
    /// <summary>Resolved address of the native ActorVfxRemove function (0 if unresolved).</summary>
    public nint ActorVfxRemoveAddress => actorVfxRemoveAddr;

    // Default hit VFX path candidates (tried in order until one sticks)
    public static readonly string[] HitVfxCandidates =
    {
        "vfx/ws/wax_heavyswing/eff/wax_heavy1t0h.avfx",
        "vfx/common/eff/dk02ht_totu0y.avfx",
        "vfx/common/eff/cmhit_fire1t.avfx",
    };

    public AnimationController(
        IPluginLog log,
        IClientState clientState,
        IDataManager dataManager,
        IGameInteropProvider gameInterop,
        ISigScanner sigScanner,
        IAnimationSettings config)
    {
        this.log = log;
        this.clientState = clientState;
        this.config = config;
        this.dataManager = dataManager;
        this.emotePlayer = new EmoteTimelinePlayer(log);
        this.npcTimelineVfxTracks = new NpcTimelineVfxTrackProvider(dataManager, log);
        this.npcModelActionTimelines = new NpcModelActionTimelineProvider(dataManager, log, npcTimelineVfxTracks);

        ResolvePlayDeadTimelines(dataManager);
        ResolveBattleDeadTimeline(dataManager);
        ResolveGuardTimeline(dataManager);
        ResolveDamageTimeline(dataManager);
        ResolveMonsterRangedAttackTimeline(dataManager);
        ResolveMeleeAutoAttackTimeline(dataManager);
        ResolveActorVfxCreate(sigScanner);
        ResolveActorVfxRemove(sigScanner);
        ResolveActorVfxDtor(gameInterop, sigScanner);
        ResolveStaticVfx(sigScanner);
        ResolvePlaySpecificSoundHook(gameInterop, sigScanner);

        log.Info("AnimationController: Initialized with ActionEffectHandler + emote timeline system.");
    }

    private void ResolveActorVfxCreate(ISigScanner sigScanner)
    {
        try
        {
            var addr = sigScanner.ScanText(
                "40 53 55 56 57 48 81 EC ?? ?? ?? ?? 0F 29 B4 24 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 0F B6 AC 24 ?? ?? ?? ?? 0F 28 F3 49 8B F8");
            actorVfxCreateAddr = addr;
            actorVfxCreate = Marshal.GetDelegateForFunctionPointer<ActorVfxCreateDelegate>(addr);
            log.Info($"AnimationController: ActorVfxCreate resolved at 0x{addr:X}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Could not resolve ActorVfxCreate; hit VFX will be unavailable.");
        }
    }

    private void ResolveActorVfxRemove(ISigScanner sigScanner)
    {
        try
        {
            // Same signature + pointer chase as VFXEditor (Constants.ActorVfxRemoveSig)
            var tempAddr = sigScanner.ScanText("0F 11 48 10 48 8D 05") + 7;
            var addr = Marshal.ReadIntPtr(tempAddr + Marshal.ReadInt32(tempAddr) + 4);
            actorVfxRemoveAddr = addr;
            actorVfxRemove = Marshal.GetDelegateForFunctionPointer<ActorVfxRemoveDelegate>(addr);
            log.Info($"AnimationController: ActorVfxRemove resolved at 0x{addr:X}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Could not resolve ActorVfxRemove; VFX cleanup unavailable.");
        }
    }

    private void ResolveStaticVfx(ISigScanner sigScanner)
    {
        // Only the static remove is scanned; create/run/transform use the typed VfxObject API. Current
        // VFXEditor signature (Interop/Constants.cs). If it fails to resolve, cleanup falls back to the
        // actor VFX remove (which resolves to the same VfxObject teardown).
        try
        {
            staticVfxRemoveAddr = sigScanner.ScanText(
                "40 53 48 83 EC 20 48 8B D9 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 28 33 D2 E8 ?? ?? ?? ?? 48 8B 8B ?? ?? ?? ?? 48 85 C9");
            staticVfxRemove = Marshal.GetDelegateForFunctionPointer<StaticVfxRemoveDelegate>(staticVfxRemoveAddr);
            log.Info($"AnimationController: StaticVfxRemove resolved at 0x{staticVfxRemoveAddr:X}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Could not resolve StaticVfxRemove; will fall back to actor remove.");
        }
    }

    private void ResolveActorVfxDtor(IGameInteropProvider gameInterop, ISigScanner sigScanner)
    {
        try
        {
            var addr = sigScanner.ScanText(
                "48 89 5C 24 ?? 57 48 83 EC ?? 48 8D 05 ?? ?? ?? ?? 48 8B D9 48 89 01 8B FA 48 8D 05 ?? ?? ?? ?? 48 89 81 ?? ?? ?? ?? 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 ?? 48 8B 01 48 8B D3");
            actorVfxDtorHook = gameInterop.HookFromAddress<ActorVfxDtorDelegate>(addr, ActorVfxDtorDetour);
            actorVfxDtorHook.Enable();
            log.Info($"AnimationController: ActorVfxDtor hook enabled at 0x{addr:X}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Could not hook ActorVfxDtor; tracked VFX cleanup will use TTL only.");
        }
    }

    private void ActorVfxDtorDetour(nint vfx)
    {
        try
        {
            for (var i = trackedActorVfx.Count - 1; i >= 0; i--)
            {
                if (trackedActorVfx[i].Ptr == vfx)
                {
                    trackedActorVfx.RemoveAt(i);
                    break;
                }
            }

            // Manually-driven instances are held by their creator rather than tracked here; dropping
            // the pointer now is what stops that holder from writing to freed memory.
            manualVfx.Remove(vfx);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Error pruning tracked actor VFX on dtor.");
        }

        actorVfxDtorHook!.Original(vfx);
    }

    /// <summary>
    /// Whether hit VFX spawning is available (ActorVfxCreate was resolved).
    /// </summary>
    public bool HitVfxAvailable => actorVfxCreate != null;

    public ushort ResolveActionTimelineKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return 0;
        if (actionTimelineKeyCache.TryGetValue(key, out var cached)) return cached;

        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>();
            if (sheet != null)
            {
                foreach (var row in sheet)
                {
                    if (!row.Key.ToString().Equals(key, StringComparison.OrdinalIgnoreCase))
                        continue;

                    cached = (ushort)row.RowId;
                    actionTimelineKeyCache[key] = cached;
                    return cached;
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"AnimationController: failed to resolve ActionTimeline key '{key}'.");
        }

        actionTimelineKeyCache[key] = 0;
        return 0;
    }

    private void ResolvePlayDeadTimelines(IDataManager dataManager)
    {
        try
        {
            var emoteSheet = dataManager.GetExcelSheet<Emote>();
            if (emoteSheet == null)
            {
                log.Warning("AnimationController: Emote sheet not found.");
                return;
            }

            // "Play Dead" is Emote row 143 (loop emote/loop_emot07_loop, intro emote/loop_emot07_start).
            // Looked up by row id: the name is in the client's language.
            if (emoteSheet.GetRowOrDefault(PlayDeadEmote) is { } emote)
            {
                playDeadLoopTimeline = (ushort)emote.ActionTimeline[0].RowId;
                playDeadIntroTimeline = (ushort)emote.ActionTimeline[1].RowId;
                playDeadResolved = playDeadLoopTimeline != 0 || playDeadIntroTimeline != 0;
                if (playDeadResolved)
                {
                    log.Info($"AnimationController: Resolved 'Play Dead' emote (id={emote.RowId}) -> loop={playDeadLoopTimeline}, intro={playDeadIntroTimeline}");
                    return;
                }
            }

            log.Warning("AnimationController: Could not find 'Play Dead' emote. Death will use fallback (CharacterModes.Dead for NPCs).");
        }
        catch (Exception ex)
        {
            log.Error(ex, "AnimationController: Failed to resolve Play Dead emote timelines.");
        }
    }

    private void ResolveBattleDeadTimeline(IDataManager dataManager)
    {
        // Search by key first (survives patch ID shifts)
        ushort foundIntro = 0, foundLoop = 0;
        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>();
            if (sheet != null)
            {
                foreach (var row in sheet)
                {
                    var key = row.Key.ToString();
                    if (key == "battle/dead")
                        foundIntro = (ushort)row.RowId;
                    else if (key == "battle/dead_pose")
                        foundLoop = (ushort)row.RowId;
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: ActionTimeline sheet search failed.");
        }

        // Use key search results, fall back to hardcoded IDs (8935/8936)
        if (foundIntro != 0) battleDeadIntroTimeline = foundIntro;
        if (foundLoop != 0) battleDeadLoopTimeline = foundLoop;

        battleDeadResolved = battleDeadIntroTimeline != 0 && battleDeadLoopTimeline != 0;
        log.Info($"AnimationController: Battle dead timelines: intro={battleDeadIntroTimeline}, loop={battleDeadLoopTimeline}, resolved={battleDeadResolved} (key search: intro={foundIntro}, loop={foundLoop})");
    }

    private void ResolveGuardTimeline(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>();
            if (sheet == null)
                return;

            foreach (var row in sheet)
            {
                var key = row.Key.ToString();
                if (key.Contains("guard", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("block", StringComparison.OrdinalIgnoreCase) ||
                    key.Contains("parry", StringComparison.OrdinalIgnoreCase))
                {
                    guardTimeline = (ushort)row.RowId;
                    log.Info($"AnimationController: Resolved guard timeline {key} -> {guardTimeline}.");
                    return;
                }
            }

            log.Warning("AnimationController: Could not find a guard/block/parry ActionTimeline; guard will use fallback flinch timeline.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Failed to resolve guard timeline.");
        }
    }

    private void ResolveDamageTimeline(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>();
            if (sheet == null)
                return;

            // "battle/damage" is the combat-stance hit reaction (additive flinch). Resolve by key
            // so it survives row-id shifts; fall back to the known id 68.
            foreach (var row in sheet)
            {
                if (row.Key.ToString().Equals("battle/damage", StringComparison.OrdinalIgnoreCase))
                {
                    damageTimeline = (ushort)row.RowId;
                    log.Info($"AnimationController: Resolved damage timeline battle/damage -> {damageTimeline}.");
                    return;
                }
            }

            log.Warning($"AnimationController: Could not find ActionTimeline battle/damage; using fallback {damageTimeline}.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Failed to resolve damage timeline.");
        }
    }

    /// <summary>
    /// Action-Mode hit reaction: play the additive "battle/damage" flinch on the struck actor
    /// (player, companion, or NPC) as a one-shot blend over its current animation.
    /// </summary>
    public void PlayHitReactionAnimation(nint actorAddress)
    {
        if (actorAddress == nint.Zero || damageTimeline == 0)
            return;

        emotePlayer.PlayOneShot((Character*)actorAddress, damageTimeline);
    }

    /// <summary>Set an actor's animation timeline speed (used for hitstop: 0 = frozen, 1 = normal).
    /// Caller is responsible for restoring it.</summary>
    public void SetActorAnimationSpeed(nint actorAddress, float speed)
    {
        if (actorAddress == nint.Zero)
            return;
        try { ((Character*)actorAddress)->Timeline.OverallSpeed = speed; }
        catch (Exception ex) { log.Warning(ex, "SetActorAnimationSpeed failed."); }
    }

    /// <summary>Spawn a one-shot hit spark on the struck target (reuses the configured HitVfxPath).</summary>
    public void SpawnHitSpark(nint targetAddress)
    {
        if (!config.EnableTargetVfx || targetAddress == nint.Zero || actorVfxCreate == null)
            return;
        var path = !string.IsNullOrWhiteSpace(config.HitVfxPath) ? config.HitVfxPath : HitVfxCandidates[0];
        var player = Core.Services.ObjectTable.LocalPlayer;
        var caster = player != null ? player.Address : targetAddress;
        // ActorVfxCreate spawns on the THIRD arg (orientTo) → pass the target there so the spark
        // lands on the enemy, not on the caster/player.
        try { SpawnAndTrack(path, caster, targetAddress, 0, UntrackedVfxTtl); }
        catch (Exception ex) { log.Error(ex, "SpawnHitSpark failed."); }
    }

    private void ResolvePlaySpecificSoundHook(IGameInteropProvider gameInterop, ISigScanner sigScanner)
    {
        try
        {
            SetUpNoSound();

            // SoundFilter's PlaySpecificSound. This sig is a function prologue, so ScanText
            // lands on the entry directly — no E8/call-site offset resolution needed (the
            // earlier InitSound attempt failed precisely because it used a call-site sig).
            const string playSpecificSoundSig =
                "48 89 5C 24 ?? 48 89 74 24 ?? 57 48 83 EC 20 33 F6 8B DA 48 8B F9 0F BA E2 0F";
            var addr = sigScanner.ScanText(playSpecificSoundSig);
            playSpecificSoundHook = gameInterop.HookFromAddress<PlaySpecificSoundDelegate>(addr, PlaySpecificSoundDetour);
            playSpecificSoundHook.Enable();
            log.Info($"AnimationController: PlaySpecificSound hook enabled at 0x{addr:X}.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Failed to enable PlaySpecificSound hook.");
        }
    }

    /// <summary>The per-action-type TTL floor (see the TTL constants).</summary>
    private static float VfxTtlFloorFor(SimDamageType damageType)
        => damageType == SimDamageType.Magical ? SpellVfxTtl : PhysicalVfxTtl;

    /// <summary>
    /// How long a manually-spawned VFX for this action lives: its type floor, raised to cover the
    /// action's real animation length (read from its TMB) plus grace, and capped so a bad duration
    /// read can never leave an effect on screen indefinitely.
    /// </summary>
    private float ResolveVfxTtl(uint actionId, float typeFloor)
    {
        var animation = ResolveActionAnimationDuration(actionId);
        return MathF.Min(MathF.Max(typeFloor, animation + VfxTtlGrace), MaxVfxTtl);
    }

    public float ResolveActionAnimationDuration(uint actionId)
    {
        actionId = actionId == 0 ? 7u : actionId;
        if (actionAnimationDurationCache.TryGetValue(actionId, out var cached))
            return cached;

        var duration = ResolveActionAnimationDurationUncached(actionId);
        actionAnimationDurationCache[actionId] = duration;
        return duration;
    }

    private float ResolveActionAnimationDurationUncached(uint actionId)
    {
        const float fallbackSeconds = 0.6f;

        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            var row = sheet?.GetRowOrDefault(actionId);
            if (row == null)
                return fallbackSeconds;

            var action = row.Value;
            var duration = ResolveTimelineDuration(action.AnimationEnd.ValueNullable);

            return duration is > 0.05f ? duration.Value : fallbackSeconds;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"AnimationController: Failed to resolve animation duration for action {actionId}.");
            return fallbackSeconds;
        }
    }

    private float? ResolveTimelineDuration(ActionTimeline? timeline)
    {
        if (timeline == null)
            return null;

        var key = timeline.Value.Key.ExtractText();
        if (string.IsNullOrWhiteSpace(key) || key.Contains("[SKL_ID]", StringComparison.Ordinal))
            return null;

        return ResolveTmbDuration($"chara/action/{key}.tmb");
    }

    private float? ResolveTmbDuration(string tmbPath)
    {
        try
        {
            var file = dataManager.GetFile(tmbPath);
            var data = file?.Data;
            if (data == null || data.Length < 12)
                return null;

            if (data[0] != (byte)'T' || data[1] != (byte)'M' ||
                data[2] != (byte)'L' || data[3] != (byte)'B')
                return null;

            var itemCount = BitConverter.ToInt32(data, 8);
            var offset = 12;
            var maxTime = 0;

            for (var i = 0; i < itemCount - 2 && offset + 12 <= data.Length; i++)
            {
                var size = BitConverter.ToInt32(data, offset + 4);
                if (size <= 0 || offset + size > data.Length)
                    break;

                if (data[offset] == (byte)'C')
                {
                    var time = BitConverter.ToInt16(data, offset + 10);
                    if (time > maxTime)
                        maxTime = time;
                }

                offset += size;
            }

            return maxTime > 0 ? maxTime / 30f : null;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"AnimationController: Failed to parse TMB duration: {tmbPath}");
            return null;
        }
    }

    // Build the silent-sound redirect target (SoundFilter's gaya_nosound.scd trick): an
    // unmanaged "sound info" whose data pointer (+8) points at a silent .scd, used to swap out
    // the guard sound without skipping the original call (skipping risks a null-deref crash).
    private void SetUpNoSound()
    {
        try
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream("CombatSimulator.Resources.gaya_nosound.scd");
            if (stream == null)
            {
                log.Warning("AnimationController: gaya_nosound.scd not embedded; guard sound mute disabled.");
                return;
            }

            using var ms = new System.IO.MemoryStream();
            stream.CopyTo(ms);
            var bytes = ms.ToArray();

            noSoundScdPtr = Marshal.AllocHGlobal(bytes.Length);
            Marshal.Copy(bytes, 0, noSoundScdPtr, bytes.Length);
            noSoundInfoPtr = BuildSoundInfo(noSoundScdPtr);

            log.Info("AnimationController: guard silent-sound redirect initialized.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: failed to set up guard sound mute; no mute applied.");
            noSoundInfoPtr = 0;
        }
    }

    // Builds the minimal unmanaged "sound info" PlaySpecificSound expects (SoundFilter's layout):
    // a 256B block whose +8 points at .scd data, +0x88 = 0x54, +0x94 = 0. Used both for the
    // silent redirect and for replaying the guard ting from the live guard .scd.
    private static nint BuildSoundInfo(nint scdData)
    {
        var info = Marshal.AllocHGlobal(256);
        for (var i = 0; i < 256; i += 8)
            Marshal.WriteInt64(info + i, 0);
        Marshal.WriteIntPtr(info + 8, scdData);
        Marshal.WriteInt32(info + 0x88, 0x54);
        Marshal.WriteInt16(info + 0x94, 0);
        return info;
    }

    // During the guard window, redirect the crisp guard sub-sounds (idx 39/40) to the silent
    // .scd; all other audio passes through untouched. Original is always called.
    private void* PlaySpecificSoundDetour(long a1, int idx)
    {
        try
        {
            if (a1 != 0 &&
                Environment.TickCount64 <= guardSoundWindowUntilTicks &&
                Array.IndexOf(GuardSoundIndices, idx) >= 0)
            {
                // A successful guard re-triggers the timeline with allowGuardTingOnce set, so that
                // one ting passes through; every other in-window press ting is muted.
                var willMute = noSoundInfoPtr != 0 && !allowGuardTingOnce;
                allowGuardTingOnce = false;

                log.Verbose($"[Guard] ting idx={idx} muted={willMute}");

                if (willMute)
                {
                    a1 = noSoundInfoPtr;
                    idx = 0;
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Guard sound mute error.");
        }

        return playSpecificSoundHook!.Original(a1, idx);
    }

    private void ResolveMonsterRangedAttackTimeline(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>();
            if (sheet == null)
                return;

            foreach (var row in sheet)
            {
                if (row.Key.ToString() == "battle/auto_attack_shot1_mon")
                {
                    monsterRangedAutoAttackTimeline = (ushort)row.RowId;
                    log.Info($"AnimationController: Resolved monster ranged auto-attack timeline battle/auto_attack_shot1_mon -> {monsterRangedAutoAttackTimeline}.");
                    return;
                }
            }

            log.Warning("AnimationController: Could not find ActionTimeline key battle/auto_attack_shot1_mon.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Failed to resolve monster ranged auto-attack timeline.");
        }
    }

    private void ResolveMeleeAutoAttackTimeline(IDataManager dataManager)
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>();
            if (sheet == null)
                return;

            foreach (var row in sheet)
            {
                if (row.Key.ToString() == "battle/auto_attack")
                {
                    npcMeleeAutoAttackTimeline = (ushort)row.RowId;
                    log.Info($"AnimationController: Resolved melee auto-attack timeline battle/auto_attack -> {npcMeleeAutoAttackTimeline}.");
                    return;
                }
            }

            log.Warning("AnimationController: Could not find ActionTimeline key battle/auto_attack.");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "AnimationController: Failed to resolve melee auto-attack timeline.");
        }
    }

    /// <summary>
    /// Advance manually tracked actor VFX timers and remove stale caster-side VFX.
    /// </summary>
    public void Tick(float deltaTime)
    {
        swingRates.Clear();
        skillEffects.Tick(deltaTime);
        LogSkillEffects(deltaTime);
        TickWeaponDraw(deltaTime);
        TickPendingTargetVfx(deltaTime);
        TickPendingNpcTimelineVfx(deltaTime);

        for (var i = trackedActorVfx.Count - 1; i >= 0; i--)
        {
            var tracked = trackedActorVfx[i];
            tracked.Use?.Hold();
            tracked.Remaining -= deltaTime;
            if (tracked.Remaining <= 0)
                RemoveTrackedActorVfxAt(i);
        }
    }

    public void RemoveAllActiveVfx()
    {
        skillEffects.Reset();
        pendingTargetVfx.Clear();
        pendingNpcTimelineVfx.Clear();
        windupProjectiles.Clear();
        for (var i = trackedActorVfx.Count - 1; i >= 0; i--)
            RemoveTrackedActorVfxAt(i);
        trackedActorVfx.Clear();
    }

    /// <summary>
    /// Play attack animation + VFX + hit reaction via ActionEffectHandler.Receive().
    /// This triggers the game's full combat visual pipeline: caster animation, target hit
    /// reaction, VFX particles, damage flytext, and sound effects in one call.
    /// </summary>
    /// <summary>
    /// Spawn an action's CAST-time VFX (the channelling circle / cast glow) on an NPC caster, at the
    /// moment the cast BEGINS. Ranged/magic attacks get no windup swing, so nothing marked the cast
    /// visually until the strike — where the cast VFX appeared and vanished in the same instant.
    /// Returns true if anything was spawned, so the strike can skip re-spawning it.
    /// </summary>
    public bool PlayNpcCastVfx(SimulatedNpc npc, ActionData data)
    {
        if (!config.EnableCharacterVfx || !ShowsSkillEffects(false, npc.SimulatedEntityId))
            return false;
        if (string.IsNullOrEmpty(data.CastVfxPath) && string.IsNullOrEmpty(data.StartVfxPath))
            return false;

        try
        {
            var (casterAddr, casterEntityId) = ResolveActorAddress(npc.SimulatedEntityId, false);
            if (casterAddr == 0)
                return false;

            // Lit when the telegraph begins, so it has to outlive the wind-up and the swing after it.
            var ttl = ResolveVfxTtl(data.ActionId, VfxTtlFloorFor(data.DamageType));

            var use = skillEffects.Current(npc.SimulatedEntityId);
            var spawned = false;
            if (!string.IsNullOrEmpty(data.CastVfxPath))
            {
                SpawnAndTrack(data.CastVfxPath, casterAddr, casterAddr, casterEntityId, ttl, use);
                spawned = true;
            }
            if (!string.IsNullOrEmpty(data.StartVfxPath))
            {
                SpawnAndTrack(data.StartVfxPath, casterAddr, casterAddr, casterEntityId, ttl, use);
                spawned = true;
            }
            return spawned;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to spawn cast VFX for '{npc.Name}'.");
            return false;
        }
    }

    /// <summary>
    /// Spawn only an action's VFX (caster + target), with no animation or flytext. Used at the
    /// strike of a melee skill whose swing already played as a windup pose — so the skill still
    /// shows its VFX without triggering a second caster animation. Honours the
    /// EnableCharacterVfx/EnableTargetVfx config internally.
    /// </summary>
    public void PlayActionVfx(ActionEffectRequest request)
    {
        if (request.Targets.Count == 0 || request.SuppressActionVfx)
            return;

        try
        {
            BeginImmediateSkill(request);
            DropWindupProjectiles(request);
            if (config.EnableCharacterVfx || config.EnableTargetVfx)
                SpawnActionVfx(request);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to play action VFX.");
        }
    }

    public void PlayActionEffect(ActionEffectRequest request)
    {
        if (request.Targets.Count == 0)
            return;

        try
        {
            BeginImmediateSkill(request);
            // A motion skill exists only as the model's own timeline, so an ally plays it the same way.
            var playsModelTimeline = !request.IsSourcePlayer &&
                (request.IsHostileSource || MotionAction.Is(request.ActionId));
            uint modelCharaId = 0;
            var modelAction = default(NpcModelActionSelection);
            var modelTimelineOwnsVfx = false;
            if (playsModelTimeline)
            {
                modelAction = ResolveNpcModelAction(request, out modelCharaId);
                modelTimelineOwnsVfx = ModelTimelineOwnsVfx(modelCharaId, modelAction);
            }

            // Spawn skill VFX via ActorVfxCreate (off by default; other plugins that
            // hook this function may crash when accessing our modified NPC actors)
            void SpawnEffects()
            {
                if (!request.SuppressActionVfx && !modelTimelineOwnsVfx &&
                    (config.EnableCharacterVfx || config.EnableTargetVfx))
                    SpawnActionVfx(request);
            }
            // In Limited after the motion, which says what files it plays itself.
            var motionFirst = !SkillVfxPolicy.GamePlaysSkill(request.IsSourcePlayer, config.OthersSkillEffects);
            if (!motionFirst) SpawnEffects();

            // Use ActionEffectHandler.Receive() for flytext + damage numbers
            CallActionEffectReceive(request);

            if (request.IsSourcePlayer)
                PlayPlayerActionTimeline(request);
            else if (!playsModelTimeline && SendsPlainAttack(request.IsSourcePlayer, request.SourceEntityId))
                PlaySkillMotion(request);

            if (playsModelTimeline)
            {
                // DemiHumans and Monsters generally cannot play the cloned player's generic
                // weapon swing. Prefer an authored animation from their own mon_sp model family;
                // retain a real action's exact family timeline when one is already known.
                var playedModelAction = PlayNpcModelActionTimeline(request, modelCharaId, modelAction);
                if (!playedModelAction && SendsPlainAttack(false, request.SourceEntityId) && IsHumanSkeletonCaster(request.SourceEntityId))
                    PlaySkillMotion(request);
                // The monster shot timeline only exists for monster skeletons. A Human-skeleton
                // archer or gunner already animates through Receive (its weapon stance carries the
                // shot and weaponskill motions); forcing the monster timeline on it played nothing
                // and cancelled the motion Receive had just started.
                if (!playedModelAction && request.AttackStyle == NpcAttackStyle.Ranged &&
                    !IsHumanSkeletonCaster(request.SourceEntityId))
                    PlayMonsterRangedAttackTimeline(request.SourceEntityId);
            }

            if (motionFirst) SpawnEffects();
            NotifyArrowImpacts(request);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to play action effect.");
        }
    }

    /// <summary>
    /// Spawn action-specific VFX using paths extracted from Lumina data + TMB files.
    /// All actor addresses are resolved via managed ObjectTable at the moment of use
    /// to prevent stale pointer crashes.
    /// </summary>
    /// <summary>
    /// True when a hostile caster is far enough from the CAMERA that its skill VFX is a few pixels
    /// of glare and nothing more. Distance is measured from the camera rather than the player
    /// because the camera is what frames the shot — during a death cam it can sit a long way from
    /// the body, and culling against the player would then hide the effects actually on screen.
    /// </summary>
    private bool IsBeyondVfxCull(ActionEffectRequest request)
    {
        // Limited has already judged the distance of a skill.
        if (!request.IsHostileSource || skillEffects.Current(request.SourceEntityId) is { Auto: false }) return false;
        var limit = config.NpcSkillVfxMaxDistance;
        if (limit <= 0f) return false;
        if (!Camera.GameCameraView.TryRead(out var view)) return false;
        return Vector3.DistanceSquared(view.Position, request.SourcePosition) > limit * limit;
    }

    private readonly SkillVfxPolicy skillEffects = new();

    private bool ShowsSkillEffects(bool player, SkillUse? use) => SkillVfxPolicy.Shows(
        config.EnableCharacterVfx || config.EnableTargetVfx, player, config.OthersSkillEffects, use);

    private bool ShowsSkillEffects(bool player, uint caster)
        => ShowsSkillEffects(player, player ? null : skillEffects.Current(caster));

    private bool UseBasicFeedback(ActionEffectRequest request) => !ShowsSkillEffects(request.IsSourcePlayer, request.SourceEntityId);

    /// <summary>
    /// The game is handed the plain attack (7) instead of the skill, and the skill's motion is played on its own. The
    /// plain attack has no effects, and the damage numbers and flinches are the plugin's, so nothing else is lost.
    /// </summary>
    private bool SendsPlainAttack(bool player, uint caster)
        => !SkillVfxPolicy.GamePlaysSkill(player, config.OthersSkillEffects) || !ShowsSkillEffects(player, caster);

    /// <summary>
    /// Plays a motion. Taken from the game (Limited), its own effects come from here instead, on the motion's clock;
    /// this is the one place that starts them, and the strike leaves those files out.
    /// </summary>
    private void PlayMotion(Character* caster, ushort timeline, ulong target = 0, bool player = false)
    {
        var fromGame = SkillVfxPolicy.GamePlaysSkill(player, config.OthersSkillEffects);
        emotePlayer.PlayOneShot(caster, timeline, target, motionOnly: !fromGame);
        if (fromGame || caster == null || skillEffects.Current(((GameObject*)caster)->EntityId) is not { } use ||
            (npcModelActionTimelines.ResolveTmbPath((uint)Math.Max(0, caster->ModelContainer.ModelCharaId), timeline) ?? LiteralTmbPath(timeline)) is not { } path)
            return;
        ScheduleMotionVfx(path, ((GameObject*)caster)->EntityId, target <= uint.MaxValue ? (uint)target : 0, followSwing: true, use: use);
    }

    /// <summary>
    /// Someone other than the player starts an attack. An enemy's begins with its telegraph, which holds the returned
    /// use (Limited only) while it runs and tells it how the strike ends (<see cref="SkillUse.Contact"/>).
    /// </summary>
    internal SkillUse? BeginSkill(uint caster, bool autoAttack, bool atPlayer)
    {
        var distance = float.PositiveInfinity;
        if (config.OthersSkillEffects == 1 && !autoAttack && (config.EnableCharacterVfx || config.EnableTargetVfx) &&
            FindCharacter(caster, isPlayer: false) is var source && source != null &&
            Camera.GameCameraView.TryRead(out var view))
            distance = Vector3.Distance(view.Position, ((GameObject*)source)->Position);
        var use = skillEffects.Begin(caster, config.OthersSkillEffects, autoAttack, atPlayer, distance);
        if (use is { Auto: false }) skillsLogged.Add(use);
        return use;
    }

    /// <summary>An ally's attack has no telegraph: it begins with its effect. It never hits the player; a heal is not a hit.</summary>
    private void BeginImmediateSkill(ActionEffectRequest request)
    {
        if (!request.IsSourcePlayer && !request.IsHostileSource)
            BeginSkill(request.SourceEntityId, request.ActionId is 0 or 7 or 8, atPlayer: false);
    }

    private readonly List<SkillUse> skillsLogged = new();
    private float skillLogTimer;

    private void LogSkillEffects(float deltaTime)
    {
        if ((skillLogTimer += deltaTime) < 10f) return;
        if (skillsLogged.Count > 0)
        {
            var hits = skillsLogged.FindAll(u => u.HitsPlayer);
            log.Info($"SkillVfx: {skillsLogged.Count} skills in {skillLogTimer:F0} s: {hits.Count} hit you ({hits.FindAll(u => u.Started).Count} shown), " +
                     $"{skillsLogged.FindAll(u => u.Started && !u.HitsPlayer).Count} others shown, {skillEffects.Playing} slots in use.");
        }
        skillLogTimer = 0f;
        skillsLogged.Clear();
    }

    private void SpawnActionVfx(ActionEffectRequest request)
    {
        if (actorVfxCreate == null) return;
        if (IsBeyondVfxCull(request)) return;
        if (!ShowsSkillEffects(request.IsSourcePlayer, request.SourceEntityId)) return;
        // Only Limited has a use: a skill shows once, with its impact on one of the targets.
        var use = request.IsSourcePlayer ? null : skillEffects.Current(request.SourceEntityId);
        var (casterNow, impactNow) = use?.Strike() ?? (true, true);
        if (!casterNow && !impactNow) return;

        try
        {
            // Resolve caster address via managed ObjectTable (fresh lookup, never cached)
            var (casterAddr, casterEntityId) = ResolveActorAddress(request.SourceEntityId, request.IsSourcePlayer);
            if (casterAddr == 0) return;

            // Resolve first target for orientation
            nint firstTargetAddr = 0;
            uint firstTargetEntityId = 0;
            if (request.Targets.Count > 0)
            {
                (firstTargetAddr, firstTargetEntityId) = ResolveActorAddress((uint)request.Targets[0].TargetId, false);
            }

            // Spawn caster VFX (cast circle, skill effects from AnimationEnd TMB)
            nint orientAddr = firstTargetAddr != 0 ? firstTargetAddr : casterAddr;

            if (config.EnableCharacterVfx && casterNow)
            {
                var ttl = ResolveVfxTtl(
                    request.ActionId,
                    request.AttackStyle == NpcAttackStyle.Magic ? SpellVfxTtl : PhysicalVfxTtl);

                if (!request.SuppressCastVfx && !string.IsNullOrEmpty(request.CastVfxPath))
                    SpawnAndTrack(request.CastVfxPath, casterAddr, orientAddr, casterEntityId, ttl, use);

                if (!request.SuppressCastVfx && !string.IsNullOrEmpty(request.StartVfxPath))
                    SpawnAndTrack(request.StartVfxPath, casterAddr, orientAddr, casterEntityId, ttl, use);

                foreach (var path in request.CasterVfxPaths)
                    if (use?.IsInMotion(path) != true)
                        SpawnAndTrack(path, casterAddr, orientAddr, casterEntityId, ttl, use);
            }

            // Spawn target VFX (hit/impact effects from ActionTimelineHit TMB)
            if (config.EnableTargetVfx && impactNow)
            {
                var struck = request.Targets.FindAll(t => t.Damage > 0 || t.Healing > 0).ConvertAll(t => t.TargetId);
                if (use is { Auto: false } &&
                    SkillVfxPolicy.ImpactTarget(struck, Core.Services.ObjectTable.LocalPlayer?.EntityId ?? 0, use.HitsPlayer) is not 0 and var shown)
                    struck = [shown];
                foreach (var target in struck)
                {
                    // Fresh resolve for each target
                    var (targetAddr, targetEntityId) = ResolveActorAddress((uint)target, false);
                    if (targetAddr == 0) continue;

                    // ActorVfxCreate spawns the effect on its THIRD arg (orientTo), so the struck
                    // TARGET must be passed there (not the caster) or the hit VFX lands on the player.
                    // EmitTargetVfx defers player hits to the contact frame (hit-feedback delay).
                    if (request.TargetVfxPaths.Count > 0)
                    {
                        foreach (var path in request.TargetVfxPaths)
                            if (use?.IsInMotion(path) != true)
                                EmitTargetVfx(path, request, (uint)target, casterAddr, targetAddr, targetEntityId, use);
                    }

                    if ((request.TargetVfxPaths.Count == 0 || request.IsSourcePlayer) && config.EnableHitVfx)
                    {
                        var vfxPath = config.HitVfxPath;
                        if (!string.IsNullOrWhiteSpace(vfxPath))
                            EmitTargetVfx(vfxPath, request, (uint)target, casterAddr, targetAddr, targetEntityId, use);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to spawn action VFX.");
        }
    }

    private void PlayPlayerActionTimeline(ActionEffectRequest request)
    {
        if (!UseBasicFeedback(request) && request.AttackStyle != NpcAttackStyle.Magic && !request.IsRanged)
            return;

        PlaySkillMotion(request);
    }

    private void PlaySkillMotion(ActionEffectRequest request)
    {
        if (request.ActionId is 7 or 8 && (!request.IsSourcePlayer || UseBasicFeedback(request))) return;
        var timelineId = request.AnimationEndTimelineId != 0
            ? request.AnimationEndTimelineId
            : request.AnimationStartTimelineId;
        if (timelineId == 0)
            return;

        var caster = FindCharacter(request.SourceEntityId, request.IsSourcePlayer);
        if (caster == null) return;
        var targetObjId = request.Targets.Count > 0 ? request.Targets[0].TargetId : 0;
        PlayMotion(caster, timelineId, targetObjId, request.IsSourcePlayer);
    }

    /// <summary>
    /// Resolve an entity ID to its current address via managed Dalamud APIs.
    /// Returns (0, 0) if the entity is no longer present.
    /// </summary>
    private (nint address, uint entityId) ResolveActorAddress(uint entityId, bool isPlayer)
    {
        if (isPlayer)
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null)
                return (player.Address, player.EntityId);
        }
        else
        {
            foreach (var obj in Core.Services.ObjectTable)
            {
                if (obj.EntityId == entityId)
                    return (obj.Address, obj.EntityId);
            }
        }
        return (0, 0);
    }

    // Player hit/target VFX, deferred so it lands on the weapon's contact frame in sync with the
    // hit-feedback delay (camera/hitstop/spark), instead of at swing start. Re-resolves both actors
    // at fire time so a target that died/despawned during the windup is simply skipped.
    private struct PendingTargetVfx
    {
        public string Path;
        public uint TargetSimId;
        public uint CasterEntityId;
        public bool CasterIsPlayer;
        public float Timer;
        public SkillUse? Use;
    }
    private readonly List<PendingTargetVfx> pendingTargetVfx = new();

    private void EmitTargetVfx(string path, ActionEffectRequest request, uint targetSimId, nint casterAddrNow, nint targetAddrNow, uint targetEntityId, SkillUse? use)
    {
        var delay = request.ContactDelay >= 0f
            ? request.ContactDelay
            : (request.IsSourcePlayer && config.EnableHitFeedback) ? MathF.Max(0f, config.HitFeedbackDelay) : 0f;
        use?.Play(delay + ImpactVfxSeconds);
        if (delay <= 0.001f)
        {
            SpawnAndTrack(path, casterAddrNow, targetAddrNow, targetEntityId, UntrackedVfxTtl, use);
            return;
        }
        pendingTargetVfx.Add(new PendingTargetVfx
        {
            Path = path,
            TargetSimId = targetSimId,
            CasterEntityId = request.SourceEntityId,
            CasterIsPlayer = request.IsSourcePlayer,
            Timer = delay,
            Use = use,
        });
    }

    /// <summary>
    /// A hit of the player's did not land on this target (it fell before the contact): the impact effects
    /// still waiting for that contact are dropped with it.
    /// </summary>
    public void DropPendingPlayerTargetVfx(uint targetGameId)
        => pendingTargetVfx.RemoveAll(p => p.CasterIsPlayer && p.TargetSimId == targetGameId);

    private void TickPendingTargetVfx(float dt)
    {
        for (var i = pendingTargetVfx.Count - 1; i >= 0; i--)
        {
            var p = pendingTargetVfx[i];
            p.Timer -= dt;
            if (p.Timer > 0f)
            {
                pendingTargetVfx[i] = p;
                continue;
            }
            pendingTargetVfx.RemoveAt(i);
            var (tAddr, tId) = ResolveActorAddress(p.TargetSimId, false);
            if (tAddr == 0)
                continue;
            var (cAddr, _) = ResolveActorAddress(p.CasterEntityId, p.CasterIsPlayer);
            if (cAddr == 0 || !config.EnableTargetVfx || !ShowsSkillEffects(p.CasterIsPlayer, p.Use)) continue;
            SpawnAndTrack(p.Path, cAddr, tAddr, tId, UntrackedVfxTtl, p.Use);
        }
    }

    /// <summary>
    /// Spawn a VFX via ActorVfxCreate. Positive ttl values track the returned pointer
    /// for cleanup; ttl <= 0 leaves the VFX to expire naturally. A tracked VFX holds its skill's slot while it lives.
    /// </summary>
    private void SpawnAndTrack(string path, nint attachTo, nint orientTo, uint ownerEntityId, float ttl, SkillUse? use = null)
    {
        try
        {
            var ptr = actorVfxCreate!(path, attachTo, orientTo, -1, (char)0, 0, (char)0);
            if (ptr != nint.Zero && use != null) use.Started = true;
            if (ptr == nint.Zero || actorVfxRemove == null || ttl <= 0)
                return;

            trackedActorVfx.Add(new TrackedActorVfx
            {
                Ptr = ptr,
                Remaining = ttl,
                Path = path,
                OwnerEntityId = ownerEntityId,
                Use = use,
            });
            use?.Hold();

            while (trackedActorVfx.Count > MaxTrackedActorVfx)
                RemoveTrackedActorVfxAt(0);
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[VFX] actorVfxCreate crashed for '{path}' — skipping");
        }
    }

    private void RemoveTrackedActorVfxAt(int index)
    {
        if (index < 0 || index >= trackedActorVfx.Count)
            return;

        var tracked = trackedActorVfx[index];
        trackedActorVfx.RemoveAt(index);

        if (tracked.Ptr == nint.Zero || actorVfxRemove == null)
            return;

        // World teardown frees the vfx objects with their owners; still untrack (above), but
        // calling the native remove on the stale pointer is an uncatchable AV.
        if (Core.Services.ObjectTable.LocalPlayer == null)
            return;

        try
        {
            actorVfxRemove(tracked.Ptr, (char)0);
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[VFX] actorVfxRemove failed for '{tracked.Path}' owner=0x{tracked.OwnerEntityId:X}");
        }
    }

    // Pointers handed out by CreateManualVfx. Their lifetime belongs to the caller, but the game can
    // still destroy one underneath it (zone change), and both writing to and freeing a destroyed
    // instance are uncatchable AVs. Membership here is therefore what makes a held pointer safe to touch
    // at all: the dtor hook drops it the instant the instance dies.
    private readonly HashSet<nint> manualVfx = new();

    /// <summary>
    /// Spawn a VFX attached to <paramref name="actor"/>, then drive its transform each frame via
    /// <see cref="UpdateManualVfx"/>. Actor-attached (not static) on purpose: a static VFX carries no
    /// collection context, so with Penumbra installed the resource load fails outright — even for
    /// vanilla paths. Binding to an actor gives Penumbra a collection to resolve against.
    /// Returns the instance pointer (0 on failure); the caller owns it and must call
    /// <see cref="RemoveManualVfx"/> when done — nothing reaps these on its behalf.
    /// </summary>
    public nint CreateManualVfx(string path, nint actor)
    {
        if (actorVfxCreate == null || string.IsNullOrWhiteSpace(path) || actor == nint.Zero)
            return nint.Zero;

        try
        {
            var ptr = actorVfxCreate(path, actor, actor, -1, (char)0, 0, (char)0);
            if (ptr == nint.Zero)
            {
                log.Warning($"[VFX] actorVfxCreate returned null for '{path}'");
                return nint.Zero;
            }

            manualVfx.Add(ptr);
            log.Info($"[VFX] actor VFX spawned for '{path}' at 0x{ptr:X} (actor 0x{actor:X})");
            return ptr;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"[VFX] CreateManualVfx crashed for '{path}' — skipping");
            return nint.Zero;
        }
    }

    /// <summary>Whether a pointer from <see cref="CreateManualVfx"/> still refers to a live instance.</summary>
    public bool IsManualVfxAlive(nint ptr) => ptr != nint.Zero && manualVfx.Contains(ptr);

    /// <summary>
    /// Write the transform of a VFX created by <see cref="CreateManualVfx"/>. Call once per frame while
    /// it is alive. Silently ignores an instance the game has already destroyed.
    /// </summary>
    public void UpdateManualVfx(nint ptr, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        if (!manualVfx.Contains(ptr))
            return;

        var vfx = (VfxObject*)ptr;
        vfx->Position = position;
        vfx->Rotation = rotation;
        vfx->Scale = scale;
        // Commit the transform — the same step VFXEditor performs after moving a static VFX.
        vfx->UpdateTransforms(true);
    }

    /// <summary>Destroy a VFX created by <see cref="CreateManualVfx"/>. Safe to call more than once.</summary>
    public void RemoveManualVfx(nint ptr)
    {
        // Not in the set means the game already destroyed it, and the native remove would be an AV.
        if (!manualVfx.Remove(ptr))
            return;

        // Same guard as the tracked path: world teardown frees these with their owner, and calling
        // the native remove on a stale pointer afterwards is likewise an uncatchable AV.
        if (Core.Services.ObjectTable.LocalPlayer == null)
            return;

        try
        {
            // VFXEditor's ActorVfx.Remove passes 1 as the second arg.
            actorVfxRemove?.Invoke(ptr, (char)1);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "[VFX] RemoveManualVfx failed");
        }
    }

    /// <summary>
    /// Fabricate ActionEffect data and feed it to ActionEffectHandler.Receive().
    /// This is the same code path the game uses when receiving combat results from the server.
    /// </summary>
    private void CallActionEffectReceive(ActionEffectRequest request)
    {
        var targetCount = Math.Min(request.Targets.Count, 32);

        // Resolve caster Character*
        Character* casterPtr = FindCharacter(request.SourceEntityId, request.IsSourcePlayer);
        if (casterPtr == null)
        {
            log.Warning($"ActionEffect: Could not find caster 0x{request.SourceEntityId:X}");
            return;
        }

        // Allocate native memory for the structs
        var headerSize = sizeof(ActionEffectHandler.Header);
        var effectsSize = sizeof(ActionEffectHandler.TargetEffects) * targetCount;
        var idsSize = sizeof(GameObjectId) * targetCount;

        var headerPtr = (ActionEffectHandler.Header*)Marshal.AllocHGlobal(headerSize);
        var effectsPtr = (ActionEffectHandler.TargetEffects*)Marshal.AllocHGlobal(effectsSize);
        var targetIdsPtr = (GameObjectId*)Marshal.AllocHGlobal(idsSize);

        try
        {
            // Zero initialize
            NativeMemory.Clear(headerPtr, (nuint)headerSize);
            NativeMemory.Clear(effectsPtr, (nuint)effectsSize);
            NativeMemory.Clear(targetIdsPtr, (nuint)idsSize);

            // Fill header
            var seq = globalSequence++;
            // Receive also plays the native skill. Keep its damage feedback, but play
            // the authored motion separately when its particles are restricted.
            var actionId = ResolveAutoAttackActionId(casterPtr,
                SendsPlainAttack(request.IsSourcePlayer, request.SourceEntityId) ? 7u : MotionAction.ForGame(request.ActionId));
            headerPtr->AnimationTargetId = request.Targets[0].TargetId;
            headerPtr->ActionId = actionId;
            headerPtr->GlobalSequence = seq;
            headerPtr->AnimationLock = request.AnimationLock;
            headerPtr->SourceSequence = 0; // Not client-initiated (prevents the game from expecting a server response)
            headerPtr->RotationInt = QuantizeRotation(request.SourceRotation);
            headerPtr->SpellId = (ushort)(actionId & 0xFFFF);
            headerPtr->ActionType = 1; // Action
            headerPtr->NumTargets = (byte)targetCount;
            headerPtr->ShowInLog = false; // Don't pollute the real action log
            headerPtr->ForceAnimationLock = false; // Don't lock the player

            // Fill per-target effects
            for (int i = 0; i < targetCount; i++)
            {
                var target = request.Targets[i];
                targetIdsPtr[i] = (GameObjectId)target.TargetId;

                // Build damage effect entry
                ref var effect = ref effectsPtr[i].Effects[0];
                if (target.Damage > 0)
                {
                    effect.Type = 3; // Damage
                    effect.Value = (ushort)(target.Damage & 0xFFFF);
                    effect.Param0 = 0;
                    if (target.IsCritical) effect.Param0 |= 0x01;
                    if (target.IsDirectHit) effect.Param0 |= 0x02;
                    // Encode damage type: bits 2-3
                    effect.Param0 |= target.DamageType switch
                    {
                        SimDamageType.Physical => 0,
                        SimDamageType.Magical => (byte)(1 << 2),
                        SimDamageType.Unique => (byte)(2 << 2),
                        _ => 0,
                    };
                    // High bits for large damage values
                    if (target.Damage > 0xFFFF)
                    {
                        effect.Param3 = (byte)((target.Damage >> 16) & 0xFF);
                        effect.Param4 = (byte)((target.Damage >> 24) & 0xFF);
                    }
                }
                else if (target.Healing > 0)
                {
                    effect.Type = 4; // Heal
                    effect.Value = (ushort)(target.Healing & 0xFFFF);
                    if (target.IsCritical) effect.Param0 |= 0x01;
                }
            }

            // Call the game's ActionEffect handler
            var casterPos = request.SourcePosition;
            ActionEffectHandler.Receive(
                request.SourceEntityId,
                casterPtr,
                &casterPos,
                headerPtr,
                effectsPtr,
                targetIdsPtr);

            log.Verbose($"ActionEffectHandler.Receive: caster=0x{request.SourceEntityId:X}, " +
                        $"action={request.ActionId}, targets={targetCount}, seq={seq}");
        }
        finally
        {
            Marshal.FreeHGlobal((nint)headerPtr);
            Marshal.FreeHGlobal((nint)effectsPtr);
            Marshal.FreeHGlobal((nint)targetIdsPtr);
        }
    }

    /// <summary>
    /// The generic auto-attack (action 7, "attack") resolves to the <c>battle/auto_attack</c> motion,
    /// which bows and firearms do not carry in their weapon stance — the game sends those jobs
    /// action 8 ("Shot", <c>battle/auto_attack_shot</c>) instead. Swap the id by the caster's actual
    /// main-hand weapon so a bow or gun wielder, player or clone, visibly fires.
    /// </summary>
    private static uint ResolveAutoAttackActionId(Character* caster, uint actionId)
    {
        const uint Attack = 7, Shot = 8;
        if (actionId != Attack || caster == null)
            return actionId;
        return NpcWeaponClassifier.DetectFromCharacter(caster) == NpcAttackStyle.Ranged ? Shot : actionId;
    }

    private bool IsHumanSkeletonCaster(uint sourceEntityId)
    {
        var caster = FindCharacter(sourceEntityId, isPlayer: false);
        return caster != null && NpcWeaponClassifier.IsHumanSkeleton(caster);
    }

    /// <summary>Arrows left in struck bodies; null until the effect is wired up. NotifyShot takes the shooter, the
    /// target, the target's entity id and the seconds until contact (negative: unknown).</summary>
    public (Func<bool> Enabled, Action<nint, nint, uint, float> NotifyShot)? ArrowImpacts { get; set; }

    private void NotifyArrowImpacts(ActionEffectRequest request)
    {
        if (ArrowImpacts is not { } arrows || !arrows.Enabled() || request.AttackStyle == NpcAttackStyle.Magic)
            return;

        var (casterAddr, _) = ResolveActorAddress(request.SourceEntityId, request.IsSourcePlayer);
        if (casterAddr == 0 || !NpcWeaponClassifier.IsBowWielder((Character*)casterAddr))
            return;

        // The engine knows when the shot connects; without that the controller falls back to the
        // shot's own release and flight time.
        foreach (var target in request.Targets)
        {
            if (target.Damage <= 0)
                continue;
            var (targetAddr, targetEntityId) = ResolveActorAddress((uint)target.TargetId, false);
            if (targetAddr == 0)
                continue;
            arrows.NotifyShot(casterAddr, targetAddr, targetEntityId, request.ContactDelay);
        }
    }

    private string? LiteralTmbPath(ushort timelineId)
    {
        if (timelineId == 0)
            return null;
        var key = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>()?.GetRowOrDefault(timelineId)?.Key.ExtractText();
        if (string.IsNullOrWhiteSpace(key) || key.Contains('['))
            return null;
        var path = $"chara/action/{key}.tmb";
        return dataManager.FileExists(path) ? path : null;
    }

    private void PlayMonsterRangedAttackTimeline(uint sourceEntityId)
    {
        if (monsterRangedAutoAttackTimeline == 0)
        {
            log.Warning("Monster ranged auto-attack timeline is unresolved; cannot play battle/auto_attack_shot1_mon.");
            return;
        }

        var casterPtr = FindCharacter(sourceEntityId, isPlayer: false);
        if (casterPtr == null)
        {
            log.Warning($"Monster ranged auto-attack timeline: caster 0x{sourceEntityId:X} not found.");
            return;
        }

        log.Info($"Playing monster ranged auto-attack timeline {monsterRangedAutoAttackTimeline} for caster 0x{sourceEntityId:X}.");
        PlayMotion(casterPtr, monsterRangedAutoAttackTimeline);
    }

    /// <summary>
    /// Play a DemiHuman/Monster attack from the actor's own model action family. Human models and
    /// models without a discoverable family return false so the existing animation path remains
    /// the fallback.
    /// </summary>
    private NpcModelActionSelection ResolveNpcModelAction(
        ActionEffectRequest request,
        out uint modelCharaId)
    {
        modelCharaId = 0;
        var casterPtr = FindCharacter(request.SourceEntityId, isPlayer: false);
        if (casterPtr == null)
            return default;

        var resolvedModelCharaId = casterPtr->ModelContainer.ModelCharaId;
        if (resolvedModelCharaId <= 0)
            return default;

        modelCharaId = (uint)resolvedModelCharaId;
        return npcModelActionTimelines.SelectAction(
            modelCharaId,
            request.AnimationEndTimelineId);
    }

    private bool PlayNpcModelActionTimeline(
        ActionEffectRequest request,
        uint modelCharaId,
        NpcModelActionSelection modelAction)
    {
        if (modelCharaId == 0 || modelAction.TimelineId == 0)
            return false;

        var casterPtr = FindCharacter(request.SourceEntityId, isPlayer: false);
        if (casterPtr == null)
            return false;

        var targetObjId = request.Targets.Count > 0 ? request.Targets[0].TargetId : 0;
        PlayMotion(casterPtr, modelAction.TimelineId, targetObjId);
        if (modelAction is { ActionId: 0, MotionOnly: false })
            ScheduleNpcTimelineVfx(
                modelCharaId,
                modelAction.TimelineId,
                request.SourceEntityId,
                targetObjId <= uint.MaxValue ? (uint)targetObjId : 0);
        log.Verbose(
            $"Playing model-family attack timeline {modelAction.TimelineId} for ModelChara {modelCharaId}, " +
            $"caster=0x{request.SourceEntityId:X}.");
        return true;
    }

    private bool ModelTimelineOwnsVfx(uint modelCharaId, NpcModelActionSelection modelAction)
    {
        if (modelCharaId == 0 || modelAction.TimelineId == 0 || modelAction.ActionId != 0)
            return false;

        var tmbPath = npcModelActionTimelines.ResolveTmbPath(modelCharaId, modelAction.TimelineId);
        if (tmbPath == null)
            return false;

        // Parse now so classification is cached before playback. A valid motion-only TMB still
        // owns an intentionally empty track and must not inherit an unrelated generic effect.
        _ = npcTimelineVfxTracks.GetTrack(tmbPath);
        return true;
    }

    /// <summary>
    /// Schedule every native C012/C173 event from the selected model timeline. ActorVfxCreate gets
    /// both actors exactly as the TMB intended; each AVFX's own binder then attaches it to the
    /// caster, target, weapon, or caster-to-target flight path.
    /// </summary>
    private bool ScheduleNpcTimelineVfx(
        uint modelCharaId,
        ushort timelineId,
        uint sourceEntityId,
        uint targetEntityId,
        bool followSwing = false,
        NpcTimelineVfxRole? only = null)
    {
        var tmbPath = npcModelActionTimelines.ResolveTmbPath(modelCharaId, timelineId);
        if (tmbPath == null)
            return false;

        return ScheduleNpcTimelineVfx(tmbPath, sourceEntityId, targetEntityId, followSwing, only);
    }

    private bool ScheduleNpcTimelineVfx(string tmbPath, uint sourceEntityId, uint targetEntityId,
        bool followSwing = false, NpcTimelineVfxRole? only = null)
    {
        // In Limited the motion itself started them (PlayMotion).
        if (config.OthersSkillEffects != 1)
            ScheduleMotionVfx(tmbPath, sourceEntityId, targetEntityId, followSwing, only);
        return true;
    }

    private void ScheduleMotionVfx(string tmbPath, uint sourceEntityId, uint targetEntityId,
        bool followSwing, NpcTimelineVfxRole? only = null, SkillUse? use = null)
    {
        var track = npcTimelineVfxTracks.GetTrack(tmbPath);
        if (track.Count == 0)
            return;
        // Like the strike's files: long enough for the motion, so a slow breath is not cut off.
        var motion = use == null ? 0f : npcTimelineVfxTracks.Length(tmbPath) / 30f + VfxTtlGrace;

        // This track remains authoritative even when VFX are disabled, unavailable, or culled:
        // those settings must not make the unrelated simulator Action VFX appear in its place.
        if ((!ShowsSkillEffects(false, use) && use is not { Waits: true }) || actorVfxCreate == null || IsNpcTimelineVfxCulled(sourceEntityId))
            return;

        foreach (var timelineEvent in track)
        {
            if (only is { } role && (timelineEvent.Role & role) == 0)
                continue;
            use?.InMotion(timelineEvent.Path);
            if (!ShouldPlayNpcTimelineVfx(timelineEvent.Role))
                continue;

            var pending = new PendingNpcTimelineVfx
            {
                Path = timelineEvent.Path,
                FollowSwing = followSwing,
                SourceEntityId = sourceEntityId,
                TargetEntityId = targetEntityId,
                Remaining = timelineEvent.DelaySeconds,
                Lifetime = Math.Clamp(motion - timelineEvent.DelaySeconds, timelineEvent.LifetimeSeconds, MaxVfxTtl),
                Role = timelineEvent.Role,
                Use = use,
            };

            if (pending.Remaining <= 0.001f && use is not { Waits: true })
                SpawnPendingNpcTimelineVfx(pending);
            else
                pendingNpcTimelineVfx.Add(pending);
        }

        // A malformed or extremely dense resource must not create an unbounded delayed queue.
        while (pendingNpcTimelineVfx.Count > 512)
            pendingNpcTimelineVfx.RemoveAt(0);
    }

    // Projectiles a windup launched on the timeline's clock: caster address → the Action row whose
    // swing it was and the projectile AVFX paths. That swing's VFX-only strike leaves them out.
    private readonly Dictionary<nint, (uint ActionId, string[] Paths)> windupProjectiles = new();

    /// <summary>
    /// A windup that plays a real Action row's family timeline leaves the row's VFX to the strike — but a
    /// projectile spawned at the strike would only leave the caster when it should land. Launch the
    /// timeline's own projectile events at their frames instead (following the swing's speed), so the
    /// flight ends at the fly-text frame the strike resolves on, and keep the strike from launching it again.
    /// </summary>
    private void LaunchWindupProjectiles(Character* caster, uint modelCharaId, NpcModelActionSelection modelAction,
        uint sourceEntityId, uint targetEntityId)
    {
        var tmbPath = npcModelActionTimelines.ResolveTmbPath(modelCharaId, modelAction.TimelineId);
        if (tmbPath == null || !npcTimelineVfxTracks.HasProjectile(tmbPath))
            return;

        var paths = new List<string>();
        foreach (var timelineEvent in npcTimelineVfxTracks.GetTrack(tmbPath))
            if ((timelineEvent.Role & NpcTimelineVfxRole.Projectile) != 0 &&
                !paths.Contains(timelineEvent.Path, StringComparer.OrdinalIgnoreCase))
                paths.Add(timelineEvent.Path);
        if (paths.Count == 0)
            return;

        windupProjectiles[(nint)caster] = (modelAction.ActionId, paths.ToArray());
        ScheduleNpcTimelineVfx(modelCharaId, modelAction.TimelineId, sourceEntityId, targetEntityId,
            followSwing: true, only: NpcTimelineVfxRole.Projectile);
    }

    /// <summary>The strike of a swing that launched its own projectile: the same AVFX does not fly again.</summary>
    private void DropWindupProjectiles(ActionEffectRequest request)
    {
        if (windupProjectiles.Count == 0 || request.IsSourcePlayer)
            return;
        var (casterAddr, _) = ResolveActorAddress(request.SourceEntityId, false);
        if (casterAddr == 0 || !windupProjectiles.Remove(casterAddr, out var launched) ||
            launched.ActionId != request.ActionId)
            return;

        bool Keep(string path) => !launched.Paths.Contains(path, StringComparer.OrdinalIgnoreCase);
        request.CasterVfxPaths = request.CasterVfxPaths.Where(Keep).ToList();
        request.TargetVfxPaths = request.TargetVfxPaths.Where(Keep).ToList();
    }

    private bool ShouldPlayNpcTimelineVfx(NpcTimelineVfxRole role)
    {
        if (role == NpcTimelineVfxRole.Unknown)
            return config.EnableCharacterVfx;

        var characterSide = (role & (NpcTimelineVfxRole.Attack | NpcTimelineVfxRole.Projectile)) != 0;
        var targetSide = (role & NpcTimelineVfxRole.Impact) != 0;
        return (characterSide && config.EnableCharacterVfx) ||
               (targetSide && config.EnableTargetVfx);
    }

    private bool IsNpcTimelineVfxCulled(uint sourceEntityId)
    {
        var limit = config.NpcSkillVfxMaxDistance;
        if (limit <= 0f || skillEffects.Current(sourceEntityId) is { Auto: false } || !Camera.GameCameraView.TryRead(out var view))
            return false;

        var source = FindCharacter(sourceEntityId, isPlayer: false);
        if (source == null)
            return true;
        var position = ((GameObject*)source)->Position;
        return Vector3.DistanceSquared(view.Position, position) > limit * limit;
    }

    private void TickPendingNpcTimelineVfx(float deltaTime)
    {
        for (var i = pendingNpcTimelineVfx.Count - 1; i >= 0; i--)
        {
            var pending = pendingNpcTimelineVfx[i];
            if (pending.Use is { Shown: true } use) use.Hold();
            pending.Remaining -= deltaTime * (pending.FollowSwing ? SwingRate(pending.SourceEntityId) : 1f);
            // One that is due but not shown waits for the strike: it starts then if the strike hits the player.
            if (pending.Remaining > 0f || pending.Use is { Waits: true })
                continue;

            pendingNpcTimelineVfx.RemoveAt(i);
            SpawnPendingNpcTimelineVfx(pending);
        }
    }

    private void SpawnPendingNpcTimelineVfx(PendingNpcTimelineVfx pending)
    {
        if (!ShouldPlayNpcTimelineVfx(pending.Role)) return;
        if (pending.Use is { } use)
        {
            var player = Core.Services.ObjectTable.LocalPlayer?.EntityId ?? 0;
            var due = use.Due(pending.Role == NpcTimelineVfxRole.Impact, pending.TargetEntityId == player);
            if (due is MotionEffect.Drop or MotionEffect.Wait || config.OthersSkillEffects != 1) return;
            if (due == MotionEffect.OnPlayer) pending.TargetEntityId = player;
        }
        else if (!ShowsSkillEffects(false, null)) return;

        var source = FindCharacter(pending.SourceEntityId, isPlayer: false);
        if (source == null)
            return;

        Character* target = null;
        if (pending.TargetEntityId != 0)
            target = FindCharacter(pending.TargetEntityId, isPlayer: false);
        if (target == null)
        {
            var needsTarget = (pending.Role &
                (NpcTimelineVfxRole.Impact | NpcTimelineVfxRole.Projectile)) != 0;
            if (needsTarget)
                return;
            target = source;
        }

        SpawnAndTrack(
            pending.Path,
            (nint)source,
            (nint)target,
            pending.SourceEntityId,
            pending.Lifetime,
            pending.Use);
    }

    /// <summary>
    /// Put an NPC into "battle ready" visual state: weapon drawn, combat stance.
    /// Sets InCombat, IsHostile, IsWeaponDrawn flags, and switches to combat animation set.
    /// </summary>
    public void SetBattleStance(SimulatedNpc npc)
    {
        try
        {
            if (npc.BattleChara == null) return;

            var character = (Character*)npc.BattleChara;

            // Set combat flags on CharacterData
            character->CharacterData.InCombat = true;
            character->CharacterData.IsHostile = true;

            // Set weapon drawn flag on Timeline
            character->Timeline.IsWeaponDrawn = true;

            // Switch to combat animation set
            character->Timeline.ModelState = 1;

            log.Verbose($"Battle stance set for NPC '{npc.Name}'.");
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to set battle stance for {npc.Name}.");
        }
    }

    /// <summary>
    /// Reset NPC visual state to normal (sheathed weapon, idle stance).
    /// </summary>
    public void ClearBattleStance(SimulatedNpc npc)
    {
        try
        {
            if (npc.BattleChara == null) return;

            var character = (Character*)npc.BattleChara;

            character->CharacterData.InCombat = false;
            character->Timeline.IsWeaponDrawn = false;
            character->Timeline.ModelState = 0;

            log.Verbose($"Battle stance cleared for NPC '{npc.Name}'.");
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to clear battle stance for {npc.Name}.");
        }
    }

    /// <summary>
    /// Clear the local player's combat visual flags after CombatSimulator-owned combat ends.
    /// This does not touch the active timeline; it only returns idle selection to the normal
    /// sheathed/non-hostile state so animation mods cannot keep resolving combat idle.
    /// </summary>
    public void ClearPlayerBattleStance()
    {
        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null || player.Address == nint.Zero)
                return;

            var character = (Character*)player.Address;
            character->CharacterData.InCombat = false;
            character->CharacterData.IsHostile = false;
            character->Timeline.IsWeaponDrawn = false;
            character->Timeline.ModelState = 0;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to clear player battle stance.");
        }
    }

    // The game's own states in which the local player's mode, stance and combat flags are the game's (and the
    // server's), not ours to overwrite: forcing Mode = Normal or another model state there desyncs or breaks
    // the character (a mount, a chair, an emote, an event, a real fight).
    private static readonly (ConditionFlag Flag, string Why)[] PlayerBusyConditions =
    {
        (ConditionFlag.Mounted, "mounted"), (ConditionFlag.RidingPillion, "riding pillion"),
        (ConditionFlag.Mounting, "mounting"), (ConditionFlag.Mounting71, "mounting"),
        (ConditionFlag.MountOrOrnamentTransition, "mounting"), (ConditionFlag.InFlight, "flying"),
        (ConditionFlag.Unconscious, "really knocked out"), (ConditionFlag.Emoting, "in an emote"),
        (ConditionFlag.InThatPosition, "sitting"), (ConditionFlag.InCombat, "in a real fight"),
        (ConditionFlag.Casting, "casting"), (ConditionFlag.Occupied, "occupied"), (ConditionFlag.Occupied30, "occupied"),
        (ConditionFlag.OccupiedInEvent, "in an event"), (ConditionFlag.OccupiedInQuestEvent, "in a quest event"),
        (ConditionFlag.Occupied33, "occupied"), (ConditionFlag.OccupiedInCutSceneEvent, "in a cutscene"),
        (ConditionFlag.Occupied38, "occupied"), (ConditionFlag.Occupied39, "occupied"),
        (ConditionFlag.OccupiedSummoningBell, "at a summoning bell"), (ConditionFlag.WatchingCutscene, "in a cutscene"),
        (ConditionFlag.WatchingCutscene78, "in a cutscene"), (ConditionFlag.BetweenAreas, "changing area"),
        (ConditionFlag.BetweenAreas51, "changing area"), (ConditionFlag.Crafting, "crafting"),
        (ConditionFlag.PreparingToCraft, "crafting"), (ConditionFlag.ExecutingCraftingAction, "crafting"),
        (ConditionFlag.Gathering, "gathering"), (ConditionFlag.ExecutingGatheringAction, "gathering"),
        (ConditionFlag.Fishing, "fishing"), (ConditionFlag.Performing, "performing"),
        (ConditionFlag.CarryingObject, "carrying something"), (ConditionFlag.CarryingItem, "carrying something"),
        (ConditionFlag.UsingChocoboTaxi, "on a chocobo porter"), (ConditionFlag.Transformed, "transformed"),
        (ConditionFlag.PilotingMech, "piloting"), (ConditionFlag.BeingMoved, "being moved"),
        (ConditionFlag.Diving, "diving"), (ConditionFlag.LoggingOut, "logging out"),
    };

    /// <summary>
    /// Why the local player's real state must not be overwritten right now (mounted, sitting, in an emote, in an
    /// event, in a real fight, ...), from the game's conditions; null when it may be.
    /// </summary>
    public static string? PlayerBusyReason()
    {
        var conditions = Core.Services.Condition;
        if (conditions == null)
            return null;
        foreach (var (flag, why) in PlayerBusyConditions)
        {
            if (conditions[flag])
                return why;
        }
        return null;
    }

    public void CapturePlayerCombatVisualState()
    {
        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null || player.Address == nint.Zero)
                return;

            // Captured only from a state the restore may write back into (see RestorePlayerCombatVisualState).
            if (PlayerBusyReason() is { } busy)
            {
                playerSessionVisualCaptured = false;
                log.Info($"Player combat visual state not captured: the player is {busy}.");
                return;
            }

            var character = (Character*)player.Address;
            playerSessionWeaponDrawn = character->Timeline.IsWeaponDrawn;
            playerSessionModelState = character->Timeline.ModelState;
            playerSessionInCombat = character->CharacterData.InCombat;
            playerSessionIsHostile = character->CharacterData.IsHostile;
            playerSessionVisualCaptured = true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to capture player combat visual state.");
        }
    }

    public void RestorePlayerCombatVisualState()
    {
        if (!playerSessionVisualCaptured)
            return;

        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (PlayerBusyReason() is { } busy)
            {
                // Mounted, sitting, in an event or a real fight since the capture: the game owns these now.
                log.Info($"Player combat visual state not restored: the player is {busy}.");
            }
            else if (player != null && player.Address != nint.Zero)
            {
                var character = (Character*)player.Address;
                // Drawn during the fight through the game (DrawPlayerWeaponForFight): sheathed through the game too,
                // so the game and the server do not go on holding it out while the model shows it sheathed.
                var ui = GameUIState.Instance();
                if (ui != null && ActionCombat.PlayerWeaponDraw.SheatheOnRestore(playerSessionWeaponDrawn, ui->WeaponState.IsUnsheathed))
                {
                    ui->WeaponState.SetUnsheathed(false, true, false);
                    log.Info("WeaponDraw: the weapon was sheathed before the fight; sheathed through the game.");
                }
                weaponDrawPending = false;
                character->Timeline.IsWeaponDrawn = playerSessionWeaponDrawn;
                character->Timeline.ModelState = playerSessionModelState;
                character->CharacterData.InCombat = playerSessionInCombat;
                character->CharacterData.IsHostile = playerSessionIsHostile;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to restore player combat visual state.");
        }
        finally
        {
            playerSessionVisualCaptured = false;
        }
    }

    /// <summary>
    /// Emergency cleanup for a local player stuck in a CombatSimulator-owned action/death pose.
    /// This is intentionally heavier than ClearPlayerBattleStance and should only be used from
    /// explicit recovery flows. Skipped (returns why) while the game's own state owns the player's mode
    /// (mounted, sitting, in an emote or event, in a real fight, ...); null when it ran or there is no player.
    /// </summary>
    public string? RecoverPlayerAnimationState()
    {
        if (PlayerBusyReason() is { } busy)
        {
            log.Info($"Recover player animation skipped: the player is {busy}.");
            return busy;
        }

        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null || player.Address == nint.Zero)
                return null;

            var character = (Character*)player.Address;
            character->Timeline.OverallSpeed = 1.0f;
            character->Timeline.BaseOverride = 0;
            character->Timeline.IsWeaponDrawn = false;
            character->Timeline.ModelState = 0;
            character->CharacterData.InCombat = false;
            character->CharacterData.IsHostile = false;
            character->Mode = CharacterModes.Normal;
            character->ModeParam = 0;
            emotePlayer.ResetEmote(character);

            // If the current draw/animation instance cached a bad pose, state resets above are
            // not enough. Use the same self-copy redraw trigger used by spawned humanoids to
            // make the client rebuild its draw-data/animation binding without a full restart.
            character->CharacterSetup.CopyFromCharacter(
                character, CharacterSetupContainer.CopyFlags.None);
            character->SetMode(CharacterModes.Normal, 0);
            emotePlayer.ResetEmote(character);
            weaponDrawPending = false;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to recover player animation state.");
        }
        return null;
    }

    /// <summary>
    /// Play death animation on an NPC using BypassEmote-style timeline (playdead).
    /// Falls back to CharacterModes.Dead if playdead timelines aren't available.
    /// </summary>
    public void PlayDeathAnimation(SimulatedNpc npc)
    {
        try
        {
            if (npc.BattleChara == null)
                return;

            var character = (Character*)npc.BattleChara;

            if (ShouldUseCombatDeath(character) && battleDeadResolved)
            {
                emotePlayer.PlayLoopedEmote(character, battleDeadLoopTimeline, battleDeadIntroTimeline);
                log.Verbose($"Drawn-weapon death triggered for NPC '{npc.Name}'.");
            }
            else if (playDeadResolved)
            {
                // Use BypassEmote-style timeline: plays playdead on any character (no unlock needed)
                emotePlayer.PlayLoopedEmote(character, playDeadLoopTimeline, playDeadIntroTimeline);
                log.Verbose($"Death emote (timeline) triggered for NPC '{npc.Name}'.");
            }
            else
            {
                // Fallback: set dead mode directly
                character->SetMode(CharacterModes.Dead, 0);
                log.Verbose($"Death mode (fallback) triggered for NPC '{npc.Name}'.");
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to play death animation for {npc.Name}.");
        }
    }

    /// <summary>
    /// Play death animation on the player character.
    /// Uses the combat death timeline if the player is in combat, including mounted cases
    /// where the mount timeline can hide the drawn-weapon state.
    /// </summary>
    public void PlayPlayerDeath(bool forceCombatDeath = false)
    {
        weaponDrawPending = false;
        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null) return;
            var character = (Character*)player.Address;

            PlayDeathAnimationOnActor(character, forceCombatDeath);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to play player death animation.");
        }
    }

    public void PlayDeathAnimationOnActor(Character* character, bool forceCombatDeath = false)
    {
        if (character == null) return;

        try
        {
            character->Timeline.OverallSpeed = 1.0f;
            if ((forceCombatDeath || ShouldUseCombatDeath(character)) && battleDeadResolved)
            {
                emotePlayer.PlayLoopedEmote(character, battleDeadLoopTimeline, battleDeadIntroTimeline);
                log.Info($"Death timeline triggered (intro={battleDeadIntroTimeline}, loop={battleDeadLoopTimeline}).");
            }
            else if (playDeadResolved)
            {
                emotePlayer.PlayLoopedEmote(character, playDeadLoopTimeline, playDeadIntroTimeline);
                log.Info("Death emote timeline triggered.");
            }
            else
            {
                character->SetMode(CharacterModes.Dead, 0);
                log.Info("Death mode fallback triggered.");
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to play death animation on actor.");
        }
    }

    private static bool ShouldUseCombatDeath(Character* character)
        => character->CharacterData.InCombat || character->Timeline.IsWeaponDrawn || character->Timeline.ModelState == 1;

    /// <summary>
    /// Reset death animation on an NPC character (clear timeline override).
    /// </summary>
    public void ResetDeathAnimation(FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara* battleChara)
    {
        if (battleChara == null) return;

        // World teardown (logout/shutdown) frees every actor before our cleanup gets to run;
        // a pointer null-check cannot see that, and the native AV that follows is uncatchable
        // by the try below — it produced a crash dump from exactly this path (ResetEmote on a
        // freed Character during HandleLoggedOut).
        if (Core.Services.ObjectTable.LocalPlayer == null) return;

        try
        {
            var character = (Character*)battleChara;
            if (playDeadResolved)
                emotePlayer.ResetEmote(character);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to reset death animation.");
        }
    }

    /// <summary>
    /// Reset death animation on the local player (clear timeline override).
    /// </summary>
    public void ResetPlayerDeathAnimation()
    {
        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null) return;

            var character = (Character*)player.Address;
            emotePlayer.ResetEmote(character);
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to reset player death animation.");
        }
    }

    /// <summary>A motion-only one-shot from the creature's own model family (see
    /// NpcModelActionTimelineProvider.SelectFlourish; independent of the attack pool), used as a
    /// celebratory flourish by creatures that cannot play player emotes.</summary>
    public ushort SelectModelFlourishTimeline(uint modelCharaId)
        => modelCharaId == 0 ? (ushort)0 : npcModelActionTimelines.SelectFlourish(modelCharaId);

    /// <summary>
    /// Play NPC auto-attack with full animation + VFX pipeline.
    /// </summary>
    public void PlayNpcAutoAttack(SimulatedNpc npc, ulong targetId, int damage)
    {
        PlayActionEffect(new ActionEffectRequest
        {
            SourceEntityId = npc.SimulatedEntityId,
            SourcePosition = GetNpcPosition(npc),
            ActionId = 7, // Auto-attack
            AnimationLock = 0.6f,
            SourceRotation = GetNpcRotation(npc),
            IsSourcePlayer = false,
            IsRanged = false,
            Targets =
            {
                new TargetEffect
                {
                    TargetId = targetId,
                    Damage = damage,
                    DamageType = SimDamageType.Physical,
                }
            }
        });
    }

    /// <summary>
    /// Hold an emote (by its Emote sheet id) on any character, the player included: its intro, then
    /// its loop. False when the emote has no animation.
    /// </summary>
    /// <summary>
    /// Keep an emote's loop playing (its loop timeline, from <see cref="PlayEmoteOn"/>). The game and
    /// the movement code reset the base timeline, so a held emote has to be reasserted every frame,
    /// as the victory celebration and Enemy Control's grab do.
    /// </summary>
    public static void HoldEmoteLoop(Character* character, ushort loopTimeline)
    {
        if (character == null || loopTimeline == 0)
            return;
        if (character->Timeline.BaseOverride != loopTimeline)
            character->Timeline.BaseOverride = loopTimeline;
    }

    /// <summary>The loop timeline of an emote (Emote sheet id), or 0 when it has none.</summary>
    public ushort EmoteLoopTimeline(uint emoteId)
    {
        if (emoteId == 0)
            return 0;
        var row = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>().GetRowOrDefault(emoteId);
        return row is { } emote ? (ushort)emote.ActionTimeline[0].RowId : (ushort)0;
    }

    public bool PlayEmoteOn(Character* character, uint emoteId)
    {
        if (character == null || emoteId == 0)
            return false;
        // Emotes are humanoid animations: a creature of another build has none to play.
        if (((byte*)&character->DrawData.CustomizeData)[0] == 0)
            return false;
        try
        {
            var row = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Emote>().GetRowOrDefault(emoteId);
            if (row is not { } emote)
                return false;
            var loop = (ushort)emote.ActionTimeline[0].RowId;
            var intro = (ushort)emote.ActionTimeline[1].RowId;
            if (loop == 0 && intro == 0)
                return false;
            BodyTypeAnimationFallback.EnsureEmoteFiles(character, loop, intro);
            EmotePlayer.PlayLoopedEmote(character, loop, intro);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to play emote {emoteId}.");
            return false;
        }
    }

    /// <summary>
    /// Play an emote on an NPC character (looped: intro then BaseOverride loop).
    /// </summary>
    public void PlayNpcEmote(SimulatedNpc npc, ushort loopTimeline, ushort introTimeline)
    {
        if (npc.BattleChara == null) return;
        var character = (Character*)npc.BattleChara;
        BodyTypeAnimationFallback.EnsureEmoteFiles(character, loopTimeline, introTimeline);
        EmotePlayer.PlayLoopedEmote(character, loopTimeline, introTimeline);
    }

    /// <summary>
    /// Play the NPC's melee attack animation via ActionEffectHandler with NumTargets=0.
    /// The NPC faces and animates toward the player but no effect hits any entity,
    /// so the player's death expression is not disturbed.
    /// </summary>
    public void PlayNpcMeleeAnimationOnly(SimulatedNpc npc)
    {
        var casterPtr = FindCharacter(npc.SimulatedEntityId, isPlayer: false);
        if (casterPtr == null) return;

        var modelCharaId = casterPtr->ModelContainer.ModelCharaId;
        if (modelCharaId > 0)
        {
            var modelTimeline = npcModelActionTimelines.Select((uint)modelCharaId);
            if (modelTimeline != 0)
            {
                var targetId = Core.Services.ObjectTable.LocalPlayer?.EntityId ?? 0;
                PlayMotion(casterPtr, modelTimeline, targetId);
                return;
            }
        }

        var headerSize   = sizeof(ActionEffectHandler.Header);
        var effectsSize  = sizeof(ActionEffectHandler.TargetEffects);
        var idsSize      = sizeof(GameObjectId);

        var headerPtr    = (ActionEffectHandler.Header*)Marshal.AllocHGlobal(headerSize);
        var effectsPtr   = (ActionEffectHandler.TargetEffects*)Marshal.AllocHGlobal(effectsSize);
        var targetIdsPtr = (GameObjectId*)Marshal.AllocHGlobal(idsSize);

        try
        {
            NativeMemory.Clear(headerPtr,    (nuint)headerSize);
            NativeMemory.Clear(effectsPtr,   (nuint)effectsSize);
            NativeMemory.Clear(targetIdsPtr, (nuint)idsSize);

            // Use FFXIV's null-entity sentinel so no entity is targeted.
            // NPC still plays the attack animation (driven by ActionId/AnimationLock/RotationInt)
            // but nothing receives a hit state, preserving the player's death expression.
            headerPtr->AnimationTargetId  = 0xE0000000UL;
            headerPtr->ActionId           = 7;
            headerPtr->GlobalSequence     = globalSequence++;
            headerPtr->AnimationLock      = 0.6f;
            headerPtr->SourceSequence     = 0;
            headerPtr->RotationInt        = QuantizeRotation(GetNpcRotation(npc));
            headerPtr->SpellId            = 7;
            headerPtr->ActionType         = 1;
            headerPtr->NumTargets         = 0;
            headerPtr->ShowInLog          = false;
            headerPtr->ForceAnimationLock = false;

            var casterPos = GetNpcPosition(npc);
            ActionEffectHandler.Receive(
                npc.SimulatedEntityId, casterPtr, &casterPos,
                headerPtr, effectsPtr, targetIdsPtr);
        }
        finally
        {
            Marshal.FreeHGlobal((nint)headerPtr);
            Marshal.FreeHGlobal((nint)effectsPtr);
            Marshal.FreeHGlobal((nint)targetIdsPtr);
        }
    }

    /// <summary>
    /// Action Mode: play a melee swing on the local player with no target — whiff
    /// feedback so a light attack that connects with nothing still animates and the
    /// button never feels dead. Hits play the full weaponskill animation through the
    /// ActionEffect pipeline instead.
    /// </summary>
    /// <summary>
    /// Action Mode wind-up body language: play a non-hit preparatory battle timeline directly
    /// on the NPC. This avoids using ActionEffect for the windup, so the real strike can still
    /// use the full hit-feedback pipeline at resolve time without creating a duplicate attack.
    /// </summary>
    public bool PlayNpcWindupPose(SimulatedNpc npc, uint actionId)
        => PlayNpcWindupPose(npc, actionId, out _);

    /// <summary>
    /// Plays the windup and returns the Action row behind a selected model-family timeline. The
    /// caller may use that id to resolve visual resources, but must not substitute it into the
    /// simulator's ActionEffect/audio path.
    /// </summary>
    public bool PlayNpcWindupPose(SimulatedNpc npc, uint actionId, out uint modelVfxActionId)
    {
        var targetEntityId = Core.Services.ObjectTable.LocalPlayer?.EntityId ?? 0;
        return PlayNpcWindupPose(
            npc,
            actionId,
            targetEntityId,
            out modelVfxActionId,
            out _);
    }

    internal (ushort Timeline, string Path, float Impact)? PrepareRangedRelease(SimulatedNpc npc, uint actionId, bool auto)
    {
        var caster = FindCharacter(npc.SimulatedEntityId, false);
        if (caster == null || !NpcWeaponClassifier.IsHumanSkeleton(caster)) return null;
        if (auto && NpcWeaponClassifier.DetectFromCharacter(caster) != NpcAttackStyle.Ranged) return null;
        ushort timeline = auto ? ResolveActionTimelineKey("battle/auto_attack_shot1") : PreferredWindup(actionId);
        if (timeline == 0) return null;
        var key = dataManager.GetExcelSheet<ActionTimeline>()?.GetRowOrDefault(timeline)?.Key.ExtractText();
        if (string.IsNullOrEmpty(key) || key.Contains("[SKL_ID]", StringComparison.Ordinal)) return null;
        var path = $"chara/action/{key}.tmb";
        var frames = npcTimelineVfxTracks.StrikeFrames(path);
        if (frames.Length != 1 && !auto) return null;
        return (timeline, path, frames.Length == 1 ? frames[0] / 30f : .6f);
    }

    internal bool HasReleaseVfx(string path) => npcTimelineVfxTracks.GetTrack(path).Count > 0;

    internal bool PlayRangedRelease(SimulatedNpc npc, uint target, ushort timeline, string path)
    {
        var caster = FindCharacter(npc.SimulatedEntityId, false);
        if (caster == null) return false;
        PlayMotion(caster, timeline, target);
        if (HasReleaseVfx(path))
            ScheduleNpcTimelineVfx(path, npc.SimulatedEntityId, target);
        return true;
    }

    private ushort PreferredWindup(uint actionId)
    {
        if (MotionAction.Is(actionId))
            return MotionAction.TimelineOf(actionId);
        var action = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
            ?.GetRowOrDefault(actionId == 0 ? 7u : actionId);
        return action != null && action.Value.AnimationEnd.RowId <= ushort.MaxValue
            ? (ushort)action.Value.AnimationEnd.RowId : (ushort)0;
    }

    private NpcModelActionSelection SelectWindup(uint model, uint actionId)
        => npcModelActionTimelines.SelectAction(model, PreferredWindup(actionId), MotionAction.Is(actionId) ? 0 : actionId);

    private readonly Dictionary<uint, float> swingRates = new();

    internal float SwingRate(uint entityId)
    {
        if (swingRates.TryGetValue(entityId, out float rate)) return rate;
        var actor = FindCharacter(entityId, isPlayer: false);
        return swingRates[entityId] = actor == null ? 1f : NpcStrikeTiming.Rate(actor->Timeline.OverallSpeed);
    }

    /// <param name="projectileFlyText">For a timeline that launches a projectile, its fly-text (C011) frame
    /// (-1 when it has none); null otherwise. Only for the log line that names where the strike came from.</param>
    internal NpcModelActionSelection PrepareWindup(SimulatedNpc npc, uint actionId, out int[] frames, out int? projectileFlyText)
    {
        frames = Array.Empty<int>();
        projectileFlyText = null;
        var actor = FindCharacter(npc.SimulatedEntityId, isPlayer: false);
        if (actor == null || actor->ModelContainer.ModelCharaId <= 0) return default;
        var model = (uint)actor->ModelContainer.ModelCharaId;
        var selection = SelectWindup(model, actionId);
        if (selection.TimelineId != 0 && npcModelActionTimelines.ResolveTmbPath(model, selection.TimelineId) is { } path)
        {
            frames = npcTimelineVfxTracks.StrikeFrames(path);
            if (npcTimelineVfxTracks.HasProjectile(path))
                projectileFlyText = npcTimelineVfxTracks.FlyTextFrame(path);
        }
        return selection;
    }

    /// <summary>
    /// Plays a selected model-family windup toward the supplied target and reports whether that
    /// timeline has taken ownership of VFX playback. The ownership flag lets the strike suppress
    /// the unrelated simulator Action VFX without suppressing damage, flytext, or hit feedback.
    /// </summary>
    public bool PlayNpcWindupPose(
        SimulatedNpc npc,
        uint actionId,
        uint targetEntityId,
        out uint modelVfxActionId,
        out bool modelTimelineOwnsVfx,
        NpcModelActionSelection? prepared = null)
    {
        modelVfxActionId = 0;
        modelTimelineOwnsVfx = false;
        var casterPtr = FindCharacter(npc.SimulatedEntityId, isPlayer: false);
        if (casterPtr == null) return false;
        windupProjectiles.Remove((nint)casterPtr);

        var modelCharaId = casterPtr->ModelContainer.ModelCharaId;
        if (modelCharaId > 0)
        {
            var modelAction = prepared ?? SelectWindup((uint)modelCharaId, actionId);
            if (modelAction.TimelineId != 0)
            {
                PlayMotion(casterPtr, modelAction.TimelineId, targetEntityId);
                modelVfxActionId = modelAction.ActionId;
                if (modelAction.MotionOnly)
                {
                    // The timeline keeps its VFX to itself, and no generic one takes their place.
                    modelTimelineOwnsVfx = true;
                }
                else if (modelAction.ActionId == 0)
                {
                    modelTimelineOwnsVfx = ScheduleNpcTimelineVfx(
                        (uint)modelCharaId,
                        modelAction.TimelineId,
                        npc.SimulatedEntityId,
                        targetEntityId, followSwing: true);
                }
                else
                {
                    LaunchWindupProjectiles(casterPtr, (uint)modelCharaId, modelAction,
                        npc.SimulatedEntityId, targetEntityId);
                }
                return true;
            }
        }

        var headerSize   = sizeof(ActionEffectHandler.Header);
        var effectsSize  = sizeof(ActionEffectHandler.TargetEffects);
        var idsSize      = sizeof(GameObjectId);

        var headerPtr    = (ActionEffectHandler.Header*)Marshal.AllocHGlobal(headerSize);
        var effectsPtr   = (ActionEffectHandler.TargetEffects*)Marshal.AllocHGlobal(effectsSize);
        var targetIdsPtr = (GameObjectId*)Marshal.AllocHGlobal(idsSize);

        try
        {
            NativeMemory.Clear(headerPtr,    (nuint)headerSize);
            NativeMemory.Clear(effectsPtr,   (nuint)effectsSize);
            NativeMemory.Clear(targetIdsPtr, (nuint)idsSize);

            var aid = ResolveAutoAttackActionId(casterPtr, actionId == 0 || SendsPlainAttack(false, npc.SimulatedEntityId) ? 7u : MotionAction.ForGame(actionId));
            headerPtr->AnimationTargetId  = 0xE0000000UL;
            headerPtr->ActionId           = aid;
            headerPtr->GlobalSequence     = globalSequence++;
            headerPtr->AnimationLock      = 0.6f;
            headerPtr->SourceSequence     = 0;
            headerPtr->RotationInt        = QuantizeRotation(GetNpcRotation(npc));
            headerPtr->SpellId            = (ushort)(aid & 0xFFFF);
            headerPtr->ActionType         = 1;
            headerPtr->NumTargets         = 0;
            headerPtr->ShowInLog          = false;
            headerPtr->ForceAnimationLock = false;

            var casterPos = GetNpcPosition(npc);
            ActionEffectHandler.Receive(
                npc.SimulatedEntityId, casterPtr, &casterPos,
                headerPtr, effectsPtr, targetIdsPtr);
            var preferredTimeline = (modelCharaId > 0 || (config.OthersSkillEffects == 1 && actionId > 8)) && aid != actionId ? PreferredWindup(actionId) : (ushort)0;
            if (preferredTimeline != 0 && NpcWeaponClassifier.IsHumanSkeleton(casterPtr))
                PlayMotion(casterPtr, preferredTimeline, targetEntityId);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to play NPC wind-up action effect for {npc.Name}.");
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal((nint)headerPtr);
            Marshal.FreeHGlobal((nint)effectsPtr);
            Marshal.FreeHGlobal((nint)targetIdsPtr);
        }
    }

    public void PlayPlayerMeleeSwing()
    {
        if (npcMeleeAutoAttackTimeline == 0) return;
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null) return;
        EmotePlayer.PlayOneShot((Character*)player.Address, npcMeleeAutoAttackTimeline, 0);
    }

    /// <summary>
    /// Action Mode: play the player's own action animation as a whiff (NumTargets=0)
    /// through the same ActionEffectHandler pipeline that hits use — so an out-of-range
    /// or no-target light attack still visibly swings and the key never feels dead. Uses
    /// the pressed actionId's real weaponskill animation (far more reliable than the
    /// emote-timeline path in <see cref="PlayPlayerMeleeSwing"/>).
    /// </summary>
    public void PlayPlayerActionAnimationOnly(uint actionId)
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero) return;
        var casterPtr = (Character*)player.Address;
        var basic = !ShowsSkillEffects(true, null);
        if (basic && actionId > 8 &&
            dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>().GetRowOrDefault(actionId) is { } skill &&
            skill.AnimationEnd.RowId is > 0 and <= ushort.MaxValue)
        {
            emotePlayer.PlayOneShot(casterPtr, (ushort)skill.AnimationEnd.RowId);
            return;
        }

        var headerSize   = sizeof(ActionEffectHandler.Header);
        var effectsSize  = sizeof(ActionEffectHandler.TargetEffects);
        var idsSize      = sizeof(GameObjectId);

        var headerPtr    = (ActionEffectHandler.Header*)Marshal.AllocHGlobal(headerSize);
        var effectsPtr   = (ActionEffectHandler.TargetEffects*)Marshal.AllocHGlobal(effectsSize);
        var targetIdsPtr = (GameObjectId*)Marshal.AllocHGlobal(idsSize);

        try
        {
            NativeMemory.Clear(headerPtr,    (nuint)headerSize);
            NativeMemory.Clear(effectsPtr,   (nuint)effectsSize);
            NativeMemory.Clear(targetIdsPtr, (nuint)idsSize);

            var aid = ResolveAutoAttackActionId(casterPtr, actionId == 0 || basic ? 7u : actionId);
            headerPtr->AnimationTargetId  = 0xE0000000UL;
            headerPtr->ActionId           = aid;
            headerPtr->GlobalSequence     = globalSequence++;
            headerPtr->AnimationLock      = 0.6f;
            headerPtr->SourceSequence     = 0;
            headerPtr->RotationInt        = QuantizeRotation(player.Rotation);
            headerPtr->SpellId            = (ushort)aid;
            headerPtr->ActionType         = 1;
            headerPtr->NumTargets         = 0;
            headerPtr->ShowInLog          = false;
            headerPtr->ForceAnimationLock = false;

            var casterPos = player.Position;
            ActionEffectHandler.Receive(
                player.EntityId, casterPtr, &casterPos,
                headerPtr, effectsPtr, targetIdsPtr);
        }
        finally
        {
            Marshal.FreeHGlobal((nint)headerPtr);
            Marshal.FreeHGlobal((nint)effectsPtr);
            Marshal.FreeHGlobal((nint)targetIdsPtr);
        }
    }

    /// <summary>
    /// Spawn a hit VFX on the player character (independent of the action pipeline).
    /// Called when the player takes damage from NPC attacks.
    /// </summary>
    public void SpawnHitVfxOnPlayer()
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player != null)
            SpawnHitVfxOnActor(player.Address);
    }

    /// <summary>
    /// Spawn the configured hit-impact VFX on any actor (player, companion, or NPC). Used as the
    /// Action-Mode hit reaction instead of a flinch timeline.
    /// </summary>
    public void SpawnHitVfxOnActor(nint actorAddress)
    {
        if (!config.EnableTargetVfx || !config.EnableHitVfx || actorVfxCreate == null || actorAddress == nint.Zero) return;

        try
        {
            var vfxPath = config.HitVfxPath;
            if (string.IsNullOrWhiteSpace(vfxPath)) return;

            actorVfxCreate(vfxPath, actorAddress, actorAddress, -1, (char)0, 0, (char)0);
            log.Verbose($"Hit VFX spawned on actor 0x{actorAddress:X}: {vfxPath}");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to spawn hit VFX on actor.");
        }
    }

    public void PlayPlayerGuardAnimation()
    {
        try
        {
            // Open the guard-sound window so the PlaySpecificSound hook mutes the crisp press ting.
            guardSoundWindowUntilTicks = Environment.TickCount64 + 1000;
            allowGuardTingOnce = false;

            PlayGuardTimeline();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to play player guard animation.");
        }
    }

    public void PlayPlayerGuardSuccess()
    {
        // Direct replay of the suppressed ting via the play function doesn't work (the game needs a
        // caller-side finalize step). Instead, let the next ting through and re-trigger the guard
        // timeline so the game itself emits the genuine ting as success feedback. The pose restarts
        // from frame 0 — negligible even for a preemptive guard (~200ms).
        allowGuardTingOnce = true;
        PlayGuardTimeline();

        SpawnConfiguredVfxOnPlayer(config.GuardSuccessVfxPath, ttl: 0.35f);
    }

    private void PlayGuardTimeline()
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return;

        // The guard has drawn the weapon for the rest of the fight just before (PlayerGuardController ->
        // DrawPlayerWeaponForFight); nothing is put back when the pose ends.
        var character = (Character*)player.Address;
        character->Timeline.PlayActionTimeline(GuardTimelineInUse);
    }

    /// <summary>The timeline a guard plays: the configured one, else the one found in the game data, else battle/weapon_guard (78).</summary>
    private ushort GuardTimelineInUse
    {
        get
        {
            var timeline = config.GuardTimelineId != 0 ? config.GuardTimelineId : guardTimeline;
            return timeline != 0 ? timeline : (ushort)78;
        }
    }

    /// <summary>battle/weapon_guard as authored: 25 frames. Used when the timeline in use cannot be read.</summary>
    private const float GuardAnimationFallbackSeconds = 25f / 30f;
    private ushort guardDurationTimeline;
    private float guardDurationSeconds;

    /// <summary>
    /// How long the guard animation lasts, in seconds: the authored length of the timeline a guard plays (its TMB
    /// header), the same for every weapon and job since they all play that one timeline. One guard cycle is this
    /// long (<see cref="ActionCombat.GuardTimers"/>): the guard cannot be raised again before the pose is over.
    /// </summary>
    public float GuardAnimationDuration
    {
        get
        {
            var timeline = GuardTimelineInUse;
            if (guardDurationTimeline == timeline && guardDurationSeconds > 0f)
                return guardDurationSeconds;

            var seconds = GuardAnimationFallbackSeconds;
            try
            {
                var key = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ActionTimeline>()?.GetRowOrDefault(timeline)?.Key.ExtractText();
                if (!string.IsNullOrWhiteSpace(key) && ActionCombat.GuardTimers.TimelineSeconds(dataManager.GetFile($"chara/action/{key}.tmb")?.Data) is { } authored)
                    seconds = authored;
                log.Info($"AnimationController: guard animation {timeline} '{key}' lasts {seconds:F2}s.");
            }
            catch (Exception ex)
            {
                log.Warning(ex, "AnimationController: Failed to read the guard animation's duration.");
            }
            guardDurationTimeline = timeline;
            return guardDurationSeconds = seconds;
        }
    }

    /// <summary>
    /// Bring the local player's weapon out for the rest of the fight (a guard, an attack or a hit; rules in
    /// <see cref="ActionCombat.PlayerWeaponDraw"/>): the game's own draw, the one the Draw/Sheathe command uses and
    /// tells the server about, so the stance changes and the game keeps it out. <paramref name="instant"/> for a
    /// guard or attack, whose own animation plays at once; a hit gets the draw animation. <paramref name="canDraw"/>:
    /// a fight is running and the player is up (alive, not captive, not a ragdoll), which the caller (CombatEngine)
    /// knows. Nothing when it is already out, or while the game owns the player's state (mounted, sitting, ...).
    /// </summary>
    public void DrawPlayerWeaponForFight(string cause, bool instant, bool canDraw)
    {
        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null || player.Address == nint.Zero)
                return;
            var character = (Character*)player.Address;
            var ui = GameUIState.Instance();
            if (ui == null)
                return;
            var step = ActionCombat.PlayerWeaponDraw.Decide(
                canDraw, canDraw ? PlayerBusyReason() : null, character->Timeline.IsWeaponDrawn,
                ui->WeaponState.IsUnsheathed, weaponDrawPending);
            switch (step)
            {
                case ActionCombat.WeaponDrawStep.ShowDrawn:
                    ShowPlayerWeaponDrawn(character);
                    log.Info($"WeaponDraw: {cause}; the game already holds the weapon out, shown drawn.");
                    break;
                case ActionCombat.WeaponDrawStep.GameDraw:
                    ui->WeaponState.SetUnsheathed(true, true, instant);
                    var shown = character->Timeline.IsWeaponDrawn;
                    if (ActionCombat.PlayerWeaponDraw.ShowAfterGameDraw(instant, shown, 0f))
                        ShowPlayerWeaponDrawn(character);
                    else if (!shown)
                    {
                        weaponDrawPending = true;
                        weaponDrawWaited = 0f;
                    }
                    log.Info($"WeaponDraw: {cause}; drawing the weapon for the rest of the fight " +
                             $"({(instant ? "instant" : "with the draw animation")}; on the model {(shown ? "at once" : instant ? "set by hand" : "pending")}).");
                    break;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "WeaponDraw: failed to draw the player's weapon.");
        }
    }

    /// <summary>
    /// Once a second during a fight while the player's weapon is out: hold off the game's auto-sheathe (when the
    /// player has it on), as the game does itself when the player acts, so the weapon stays out between blows.
    /// </summary>
    public void KeepPlayerWeaponOutForFight(float deltaTime)
    {
        weaponKeepOutTimer -= deltaTime;
        if (weaponKeepOutTimer > 0f)
            return;
        weaponKeepOutTimer = 1f;
        try
        {
            var ui = GameUIState.Instance();
            if (ui == null || !ui->WeaponState.IsUnsheathed || PlayerBusyReason() != null)
                return;
            if (ui->WeaponState.CanAutoSheathe())
                ui->WeaponState.ExtendAutoSheatheTimer();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "WeaponDraw: failed to hold off the auto-sheathe.");
        }
    }

    // The weapon drawn on the model, in the combat stance (as SetBattleStance does for an NPC).
    private static void ShowPlayerWeaponDrawn(Character* character)
    {
        character->Timeline.IsWeaponDrawn = true;
        character->Timeline.ModelState = 1;
    }

    // A game draw that has not shown on the model yet: shown by hand once it has had its time.
    private void TickWeaponDraw(float deltaTime)
    {
        if (!weaponDrawPending)
            return;
        weaponDrawWaited += deltaTime;
        try
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player == null || player.Address == nint.Zero)
            {
                weaponDrawPending = false;
                return;
            }
            var character = (Character*)player.Address;
            if (character->Timeline.IsWeaponDrawn)
            {
                weaponDrawPending = false;
                return;
            }
            if (!ActionCombat.PlayerWeaponDraw.ShowAfterGameDraw(false, false, weaponDrawWaited))
                return;
            weaponDrawPending = false;
            if (PlayerBusyReason() != null)
                return;
            ShowPlayerWeaponDrawn(character);
            log.Info($"WeaponDraw: the game's draw had not shown after {weaponDrawWaited:F1}s; shown drawn by hand.");
        }
        catch (Exception ex)
        {
            weaponDrawPending = false;
            log.Warning(ex, "WeaponDraw: failed to check the draw.");
        }
    }

    public void PlayEnemyTelegraphWarning(SimulatedNpc npc)
    {
        if (npc.Address == nint.Zero)
            return;

        SpawnConfiguredVfx(npc.Address, npc.Address, config.EnemyTelegraphVfxPath, ttl: 0.45f, npc.SimulatedEntityId);
    }

    private void SpawnConfiguredVfxOnPlayer(string path, float ttl)
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return;

        SpawnConfiguredVfx(player.Address, player.Address, path, ttl, player.EntityId);
    }

    private void SpawnConfiguredVfx(nint attachTo, nint orientTo, string path, float ttl, uint ownerEntityId)
    {
        if (actorVfxCreate == null || string.IsNullOrWhiteSpace(path))
            return;

        SpawnAndTrack(path, attachTo, orientTo, ownerEntityId, ttl);
    }

    private Character* FindCharacter(uint entityId, bool isPlayer)
    {
        if (isPlayer)
        {
            var player = Core.Services.ObjectTable.LocalPlayer;
            if (player != null)
                return (Character*)player.Address;
        }
        else
        {
            foreach (var obj in Core.Services.ObjectTable)
            {
                if (obj.EntityId == entityId)
                    return (Character*)obj.Address;
            }
        }
        return null;
    }

    private Vector3 GetNpcPosition(SimulatedNpc npc)
    {
        if (npc.BattleChara != null)
        {
            var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.BattleChara;
            return go->Position;
        }
        return Vector3.Zero;
    }

    private float GetNpcRotation(SimulatedNpc npc)
    {
        if (npc.BattleChara != null)
        {
            var go = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)npc.BattleChara;
            return go->Rotation;
        }
        return 0;
    }

    private static ushort QuantizeRotation(float radians)
    {
        // Game maps: 0 -> -pi, 65535 -> pi
        float normalized = (radians + MathF.PI) / (2f * MathF.PI);
        normalized = ((normalized % 1f) + 1f) % 1f; // Wrap to [0, 1)
        return (ushort)(normalized * 65535f);
    }

    public void Dispose()
    {
        RemoveAllActiveVfx();
        try
        {
            actorVfxDtorHook?.Disable();
            actorVfxDtorHook?.Dispose();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Error disposing ActorVfxDtor hook.");
        }
        actorVfxDtorHook = null;

        try
        {
            playSpecificSoundHook?.Disable();
            playSpecificSoundHook?.Dispose();
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Error disposing PlaySpecificSound hook.");
        }
        playSpecificSoundHook = null;

        // Free the silent-sound buffers only after the hook is gone so the detour can't use them.
        if (noSoundInfoPtr != 0)
        {
            Marshal.FreeHGlobal(noSoundInfoPtr);
            noSoundInfoPtr = 0;
        }
        if (noSoundScdPtr != 0)
        {
            Marshal.FreeHGlobal(noSoundScdPtr);
            noSoundScdPtr = 0;
        }
    }
}
