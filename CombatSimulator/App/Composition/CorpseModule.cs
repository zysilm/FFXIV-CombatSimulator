// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Combat;
using CombatSimulator.Companions;
using CombatSimulator.Core;
using CombatSimulator.Integration;
using CombatSimulator.Npcs;
using CombatSimulator.Safety;
using CombatSimulator.Simulation;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace CombatSimulator.Composition;

/// <summary>
/// Bodies: the player's ragdoll and every NPC's (queued, staggered, removed), dropped weapons, severed
/// parts, armour coming off, arrows that stuck, the player's weapon visibility; and the questions the
/// fight asks about bodies (<see cref="ICorpseQuery"/>) (docs/PLUGIN_ARCHITECTURE.md §6.1, §6.5).
/// </summary>
internal sealed unsafe class CorpseModule : ICorpseQuery
{
    private const int NpcRagdollActivationsPerFrame = 1;
    // Extra activation delay handed to each NPC ragdoll in a burst, and the ceiling on it, so the
    // last body of a big wave still hits the floor while the fight reads as over. See
    // ActivateNpcDeathRagdoll.
    private const float NpcRagdollActivationStagger = 0.2f;
    private const float NpcRagdollMaxStagger = 1.2f;
    private float npcRagdollStaggerBudget;

    private readonly PluginModules m;

    private RagdollController ragdollController = null!;
    private WeaponDropController weaponDropController = null!;
    private Effects.PlayerWeaponVisibilityController playerWeaponVisibilityController = null!;
    private Effects.ArrowImpactController arrowImpactController = null!;
    private DismembermentController dismembermentController = null!;
    private Dev.KoStripController armorDetachmentController = null!;
    private Dev.ArmorDetachmentByHp armorDetachmentByHp = null!;
    private MountRagdolls mountRagdolls = null!;

    // NPC ragdoll controllers (multiple concurrent, persist until sim stop/reset/zone change)
    private readonly Dictionary<nint, RagdollController> npcRagdolls = new();
    private readonly Queue<nint> pendingNpcRagdolls = new();
    private readonly HashSet<nint> pendingNpcRagdollAddresses = new();

    public CorpseModule(PluginModules modules) => m = modules;

    public RagdollController PlayerRagdoll => ragdollController;
    public WeaponDropController WeaponDrop => weaponDropController;
    public Effects.PlayerWeaponVisibilityController PlayerWeaponVisibility => playerWeaponVisibilityController;
    public Effects.ArrowImpactController ArrowImpacts => arrowImpactController;
    public DismembermentController Dismemberment => dismembermentController;
    public Dev.KoStripController ArmorDetachment => armorDetachmentController;
    /// <summary>Armor Detachment: Activate by HP (the player's HP lines).</summary>
    public Dev.ArmorDetachmentByHp ArmorDetachmentByHp => armorDetachmentByHp;
    /// <summary>Mounted death: the player's mount ragdolls (Ragdoll tab > Mounts & NPCs).</summary>
    public MountRagdolls MountRagdolls => mountRagdolls;
    /// <summary>The NPC ragdolls kept, by character address (the FrameCost line counts them).</summary>
    public IReadOnlyDictionary<nint, RagdollController> NpcRagdolls => npcRagdolls;

    private ICorpseModuleSettings config => m.Config;
    private IPluginLog log => m.Log;
    private BoneTransformService boneTransformService => m.World.BoneTransforms;
    private MovementBlockHook movementBlockHook => m.World.MovementBlock;
    private AnimationController animationController => m.World.Animation;
    private GlamourerIpc glamourerIpc => m.World.Glamourer;
    private Rendering.WorldGeometry.WorldGeometryRenderer worldGeometryRenderer => m.World.GeometryRenderer;
    private NpcSelector npcSelector => m.Actors.Selector;
    private CombatCompanionManager companionManager => m.Actors.Companions;
    private CombatEngine combatEngine => m.Combat.Engine;
    private Dev.IDevExperimental devExperimental => m.SafetyDev.DevExperimental;
    private SimulatedNpc? FindNpcByAddress(nint address) => m.Actors.FindNpcByAddress(address);

    /// <summary>The player's ragdoll, the weapon drop and the player's weapon visibility.</summary>
    public void CreatePlayerBody(IObjectTable objectTable)
    {
        mountRagdolls = new MountRagdolls(m.Config, boneTransformService, log, () => devExperimental);
        ragdollController = new RagdollController(boneTransformService, AddCombatTargets, movementBlockHook, new Animation.Hosting.ConfigRagdollSettings(m.Config), log, GetPlayerCollisionAddresses);
        ragdollController.RunAnimatedHair = true;
        ragdollController.CharacterLoadTarget = IsCharacterLoadTarget;
        weaponDropController = new WeaponDropController(boneTransformService, new Animation.Hosting.ConfigRagdollSettings(m.Config), log, ragdollController);
        playerWeaponVisibilityController = new Effects.PlayerWeaponVisibilityController(m.Config, objectTable, boneTransformService);
    }

    public void CreateArrowImpacts()
    {
        arrowImpactController = new Effects.ArrowImpactController(m.Config, boneTransformService, worldGeometryRenderer, log);
        animationController.ArrowImpacts = (() => arrowImpactController.Enabled, arrowImpactController.NotifyShot);
    }

    /// <summary>Ragdoll recording, severed parts and armour coming off.</summary>
    public void CreateLimbsAndArmor(IDalamudPluginInterface pluginInterface, IObjectTable objectTable)
    {
        RagdollRecordingSession.Configure(System.IO.Path.Combine(pluginInterface.GetPluginConfigDirectory(), "ragdoll-rec"), new Animation.Hosting.DalamudRagdollLog(log));
        dismembermentController = new DismembermentController(boneTransformService, glamourerIpc,
            clone => animationController.PlayDeathAnimationOnActor((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)clone, forceCombatDeath: true),
            objectTable, m.Config, new Animation.Hosting.ConfigRagdollSettings(m.Config), log);
        dismembermentController.PlayerRagdollController = ragdollController;
        dismembermentController.EnemyNpcIdentityResolver = address =>
        {
            var npc = FindNpcByAddress(address);
            if (npc != null) return (npc.BNpcBaseId, npc.BNpcNameId);
            // Untracked live enemy: read its real BNpc ids straight off the actor so the severed
            // piece is rebuilt via SetupBNpc (full appearance, incl. equipment) instead of a bare
            // ModelCharaId — the latter omits the configured equipment.
            if (objectTable.CreateObjectReference(address) is Dalamud.Game.ClientState.Objects.Types.IBattleNpc bnpc)
                return (bnpc.BaseId, bnpc.NameId);
            return (0u, 0u);
        };
        // Spin the body-side stump at the cut so a kicked-off piece makes the stump visibly flick.
        // The body is whichever ragdoll drives that address (an NPC's own, else the player/default).
        dismembermentController.ReactionRecoilSink = (addr, bone, angularVel) =>
        {
            var body = npcRagdolls.TryGetValue(addr, out var found) ? found : ragdollController;
            body?.ApplyAngularVelocity(bone, angularVel);
        };
        // The death ragdoll driving a body: an enemy's or an ally's own, else the player's.
        dismembermentController.RagdollFor = address =>
            npcRagdolls.TryGetValue(address, out var npcRagdoll) ? npcRagdoll
            : ragdollController.IsActive && ragdollController.TargetCharacterAddress == address ? ragdollController
            : null;
        armorDetachmentController = new Dev.KoStripController(m.Config, glamourerIpc, dismembermentController, log);
        armorDetachmentController.RagdollPhysicsStarted = address =>
            dismembermentController.RagdollFor?.Invoke(address)?.PhysicsStarted == true;
    }

    // Ragdoll Trigger > "Now": the bodies waiting for their fixed delay, found again on every ask.
    private readonly List<(bool Player, float Waited)> waitingRagdolls = new();
    private readonly List<RagdollController> waitingRagdollControllers = new();

    private int FindWaitingRagdoll()
    {
        waitingRagdolls.Clear();
        waitingRagdollControllers.Clear();
        if (RagdollStartNow.IsWaiting(ragdollController, out var waited))
        {
            waitingRagdolls.Add((true, waited));
            waitingRagdollControllers.Add(ragdollController);
        }
        foreach (var controller in npcRagdolls.Values)
        {
            if (!RagdollStartNow.IsWaiting(controller, out waited)) continue;
            waitingRagdolls.Add((false, waited));
            waitingRagdollControllers.Add(controller);
        }
        return RagdollStartNow.Choose(waitingRagdolls);
    }

    /// <summary>Seconds the body "Now" would start has waited since its death (the player's first, else the most
    /// recent death), or null when no ragdoll waits for a fixed delay.</summary>
    public float? WaitingRagdollSeconds()
    {
        var index = FindWaitingRagdoll();
        return index < 0 ? null : waitingRagdolls[index].Waited;
    }

    /// <summary>Starts that body's ragdoll now, by its normal start on its next frame; the seconds it waited, or null.</summary>
    public float? StartWaitingRagdollNow()
    {
        var index = FindWaitingRagdoll();
        if (index < 0) return null;
        var controller = waitingRagdollControllers[index];
        var waited = waitingRagdolls[index].Waited;
        if (!RagdollStartNow.Start(controller)) return null;
        log.Info($"Ragdoll: started now on 0x{controller.TargetCharacterAddress:X} " +
                 $"({(waitingRagdolls[index].Player ? "player's ragdoll" : "ally/enemy")}) after waiting {waited:F2}s");
        return waited;
    }

    /// <summary>Armor Detachment: Activate by HP. After the combat engine: it reads the player's HP.</summary>
    public void CreateArmorDetachmentByHp()
        => armorDetachmentByHp = new Dev.ArmorDetachmentByHp(m.Config, armorDetachmentController, combatEngine, log);

    /// <summary>Ragdoll tab > Ragdoll Trigger Profiles. After the combat engine and the armour detachment.</summary>
    public RagdollTriggerProfileController TriggerProfiles { get; private set; } = null!;

    public void CreateTriggerProfiles()
        => TriggerProfiles = new RagdollTriggerProfileController(m.Config, armorDetachmentController.IsBodyInUse,
            combatEngine, log);

    public void OnNpcDeathRagdoll(nint address)
    {
        if (address == nint.Zero)
            return;

        // Ahead of the ragdoll gates below: dev death reactions are independent of them.
        devExperimental.OnNpcDeath(address);

        if (!config.EnableRagdoll || !config.EnableNpcDeathRagdoll)
            return;

        // The enemy is knocked out: its armour comes off with the player's settings ("Enemies" ticked,
        // humanoids wearing equipment only), now or when its ragdoll starts.
        armorDetachmentController.StripOtherOnKo(address, ally: false);

        if (HasLiveNpcRagdoll(address) || pendingNpcRagdollAddresses.Contains(address))
            return;

        pendingNpcRagdolls.Enqueue(address);
        pendingNpcRagdollAddresses.Add(address);
    }

    public void ProcessPendingNpcRagdolls(float deltaTime)
    {
        // The stagger budget bleeds off in real time whether or not anything is queued, so a burst
        // fans out and a quiet stretch returns it to zero.
        npcRagdollStaggerBudget = Math.Max(0f, npcRagdollStaggerBudget - deltaTime);

        if (pendingNpcRagdolls.Count == 0)
            return;

        if (!config.EnableRagdoll || !config.EnableNpcDeathRagdoll || !combatEngine.IsActive)
        {
            ClearPendingNpcRagdolls();
            return;
        }

        for (var i = 0; i < NpcRagdollActivationsPerFrame && pendingNpcRagdolls.Count > 0; i++)
        {
            var address = pendingNpcRagdolls.Dequeue();
            pendingNpcRagdollAddresses.Remove(address);
            ActivateNpcDeathRagdoll(address);
        }
    }

    private void ActivateNpcDeathRagdoll(nint address)
    {
        if (address == nint.Zero || !config.EnableRagdoll || !config.EnableNpcDeathRagdoll)
            return;

        // The weapon is released at once; only the body waits for the ragdoll activation delay.
        weaponDropController.SpawnFor(address);

        if (HasLiveNpcRagdoll(address)) return;

        log.Info($"NPC death ragdoll: activating for 0x{address:X}");

        var partyMode = config.EnableCombatCompanions;
        var controller = partyMode
            ? new RagdollController(boneTransformService, AddCombatTargets, movementBlockHook, new Animation.Hosting.ConfigRagdollSettings(m.Config), log, GetPartyCollisionAddresses)
            : new RagdollController(boneTransformService, new Animation.Hosting.ConfigRagdollSettings(m.Config), log);

        IReadOnlyList<string> bones = Array.Empty<string>();
        if (config.EnableEnemyDismemberment)
        {
            bones = dismembermentController.SelectRandomEnemyBones(
                address,
                config.EnemyHumanoidDismembermentCount,
                config.EnemyMonsterDismembermentBonePercent);
        }

        controller.SetDismemberedBones(bones);
        if (bones.Count > 0)
        {
            // "Timing": at the death (now: this runs as the enemy falls, from the activation queue), or the
            // moment its ragdoll physics starts.
            var atDeath = config.DismemberTiming == SeparationTiming.OnDeath;
            if (atDeath)
                dismembermentController.HideOnBodyUntilRagdoll(address, bones);
            foreach (var bone in bones)
                dismembermentController.SpawnFor(address, bone, null, waitForRagdoll: !atDeath);
            log.Info($"NPC death ragdoll: selected {bones.Count} visual parts for 0x{address:X}");
        }

        // Fan the settle windows apart. Construction is already spread one-per-frame
        // (NpcRagdollActivationsPerFrame), but that is the cheap half — what costs is the second or
        // two each rig spends awake before it reaches the resting fast path, and a wave that wipes
        // together lands all of those on top of each other. Each activation pushes the next one
        // further out; the budget decays in ProcessPendingNpcRagdolls, so it only bites during a
        // burst and is back to zero by the next fight.
        // The player's choice of when physics takes over (fixed delay, or a moment found from the animation
        // or the fall), as for allies; the stagger budget offsets it.
        controller.Activate(address, config.RagdollActivationDelay,
            AdvancedRagdoll.RagdollTrigger.ClampMode(config.RagdollTriggerMode), npcRagdollStaggerBudget);
        npcRagdollStaggerBudget = MathF.Min(
            npcRagdollStaggerBudget + NpcRagdollActivationStagger, NpcRagdollMaxStagger);
        npcRagdolls[address] = controller;
    }

    private void ClearPendingNpcRagdolls()
    {
        pendingNpcRagdolls.Clear();
        pendingNpcRagdollAddresses.Clear();
    }

    /// <summary>
    /// Whether the player's corpse may pose this character under its weight (the load correction,
    /// RagdollController.CharacterLoad.cs): the player's ragdoll is the local player's, and the character is still the
    /// object at its table slot, alive (in the game and in the simulation) and has no ragdoll of its own, kept or
    /// queued. Asked from the render hook every frame, before the offsets are written and before they are asked for.
    /// </summary>
    private bool IsCharacterLoadTarget(nint address)
    {
        if (address == nint.Zero || npcRagdolls.ContainsKey(address) || pendingNpcRagdollAddresses.Contains(address))
            return false;
        var objectTable = Core.Services.ObjectTable;
        var player = objectTable.LocalPlayer;
        if (player == null || !ragdollController.IsActive || ragdollController.TargetCharacterAddress != player.Address)
            return false;
        var index = ((GameObject*)address)->ObjectIndex;
        if (index >= objectTable.Length) return false;
        var obj = objectTable[index];
        if (obj == null || obj.Address != address || obj.IsDead) return false;
        if (FindNpcByAddress(address) is { IsAlive: false }) return false;
        foreach (var companion in companionManager.Companions)
            if (companion.Address == address && !companion.IsAlive) return false;
        return true;
    }

    private bool HasLiveNpcRagdoll(nint address)
    {
        if (!npcRagdolls.TryGetValue(address, out var controller))
            return false;

        var stale = !controller.IsActive || controller.TargetCharacterAddress != address;
        if (!stale)
        {
            var obj = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address;
            stale = obj == null ||
                    (controller.TargetEntityId != 0 && obj->EntityId != 0 && obj->EntityId != controller.TargetEntityId);
        }

        if (!stale)
            return true;

        controller.Dispose();
        npcRagdolls.Remove(address);
        log.Info($"NPC death ragdoll: removed stale entry for 0x{address:X}");
        return false;
    }

    public void OnCompanionDeathRagdoll(nint address)
    {
        if (!config.EnableRagdoll || !config.PartyCompanionDeathRagdoll) return;

        // The ally is knocked out: its armour comes off with the player's settings ("Allies" ticked), now or
        // when its ragdoll starts.
        armorDetachmentController.StripOtherOnKo(address, ally: true);

        // The weapon is released at once; only the body waits for the ragdoll activation delay.
        weaponDropController.SpawnFor(address);

        if (npcRagdolls.ContainsKey(address)) return;

        log.Info($"Companion death ragdoll: activating for 0x{address:X}");

        var controller = new RagdollController(boneTransformService, AddCombatTargets, movementBlockHook, new Animation.Hosting.ConfigRagdollSettings(m.Config), log, GetPartyCollisionAddresses);
        controller.SetDismemberedBones(Array.Empty<string>());
        // Shares the enemy stagger budget — a wipe drops companions alongside enemies, and they are
        // the same kind of load. See ActivateNpcDeathRagdoll.
        // An executed captive drops at once, from the kneel.
        var executed = false;
        foreach (var companion in companionManager.Companions)
            if (companion.Address == address)
                executed = companion.State.Executed;
        if (executed)
            controller.Activate(address, 0f, AdvancedRagdoll.RagdollTriggerMode.FixedDelay);
        else
        {
            controller.Activate(address, config.RagdollActivationDelay,
                AdvancedRagdoll.RagdollTrigger.ClampMode(config.RagdollTriggerMode), npcRagdollStaggerBudget);
            npcRagdollStaggerBudget = MathF.Min(
                npcRagdollStaggerBudget + NpcRagdollActivationStagger, NpcRagdollMaxStagger);
        }
        npcRagdolls[address] = controller;
    }

    /// <summary>A ragdoll's per-bone collision candidates: the combat targets (enemies) of the selector.</summary>
    private void AddCombatTargets(List<ColliderCandidate> destination)
    {
        foreach (var npc in npcSelector.SelectedNpcs)
            destination.Add(new ColliderCandidate(npc.Address, npc.BattleChara != null, npc.Name));
    }

    /// <summary>The player's ragdoll's collision actors: the party list, noted by the read-only mounted-death
    /// diagnostic (<see cref="MountRagdolls.NotePlayerCollisionActors"/>).</summary>
    private IReadOnlyList<nint> GetPlayerCollisionAddresses()
    {
        var list = GetPartyCollisionAddresses();
        mountRagdolls.NotePlayerCollisionActors(list);
        return list;
    }

    /// <summary>
    /// Collision actors for a party-mode ragdoll: the local player plus every spawned
    /// companion. Enemies are supplied separately via the NpcSelector, and each ragdoll
    /// skips its own body, so this makes every ragdoll collide with every living
    /// character (party↔party, party↔enemy, enemy↔party, and the player).
    /// </summary>
    private IReadOnlyList<nint> GetPartyCollisionAddresses()
    {
        var list = new List<nint>();

        var player = Services.ObjectTable.LocalPlayer;
        if (player != null && player.Address != nint.Zero)
        {
            list.Add(player.Address);
            if (config.NpcCollisionActive)
            {
                AddMountCollisionAddresses(list);
            }
        }

        foreach (var companion in companionManager.Companions)
        {
            if (companion.IsSpawned && companion.Address != nint.Zero)
                list.Add(companion.Address);
        }

        return list;
    }

    /// <summary>
    /// Return the highest low corpse surface under an NPC's next foot position. High/flying body
    /// parts are deliberately rejected: this is a small step-over aid, not arbitrary climbing.
    /// </summary>
    public float? ResolveCorpseTraversalHeight(nint actorAddress, Vector3 position)
    {
        if (!config.NpcCollisionActive)
            return null;

        var footProbeRadius = 0.24f;
        if (actorAddress != nint.Zero)
        {
            var gameObject = (GameObject*)actorAddress;
            if (gameObject->DrawObject != null)
            {
                var scale = gameObject->DrawObject->Scale;
                var maxScale = MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
                if (float.IsFinite(maxScale) && maxScale > 0f)
                    footProbeRadius *= MathF.Max(1f, maxScale);
            }
        }
        float? best = null;

        void Consider(RagdollController controller)
        {
            if (!controller.TryGetWalkableSurfaceHeight(position, footProbeRadius, out var surfaceY))
                return;
            if (!best.HasValue || surfaceY > best.Value)
                best = surfaceY;
        }

        Consider(ragdollController);
        foreach (var controller in npcRagdolls.Values)
            Consider(controller);

        return best;
    }

    public IReadOnlyList<RagdollController> GetActiveCorpseRagdolls()
    {
        var result = new List<RagdollController>(npcRagdolls.Count + 1);
        if (ragdollController.IsActive)
            result.Add(ragdollController);
        foreach (var controller in npcRagdolls.Values)
            if (controller.IsActive)
                result.Add(controller);
        return result;
    }

    private void AddMountCollisionAddresses(List<nint> list)
    {
        foreach (var obj in Services.ObjectTable)
        {
            if (obj == null || obj.Address == nint.Zero)
                continue;
            if (obj.ObjectKind != ObjectKind.Mount)
                continue;

            list.Add(obj.Address);
        }
    }

    public void RemoveNpcRagdoll(nint address)
    {
        if (npcRagdolls.TryGetValue(address, out var controller))
        {
            controller.Dispose();
            npcRagdolls.Remove(address);
        }
    }

    public void DeactivateAllNpcRagdolls()
    {
        ClearPendingNpcRagdolls();
        foreach (var controller in npcRagdolls.Values)
            controller.Dispose();
        npcRagdolls.Clear();
    }

    /// <summary>Where a fallen actor's body lies: its ragdoll's pelvis, or null without one.</summary>
    public Vector3? BodyPositionOf(nint address)
    {
        if (!config.EnableRagdoll || address == nint.Zero)
            return null;
        if (npcRagdolls.TryGetValue(address, out var npc))
            return npc.IsActive ? npc.GetBodyWorldPosition("j_kosi") : null;
        return Core.Services.ObjectTable.LocalPlayer?.Address == address ? LordBodyPosition() : null;
    }

    /// <summary>Where the lord's body lies: its ragdoll pelvis once it falls, else where the lord died.</summary>
    public Vector3? LordBodyPosition()
        => config.EnableRagdoll && ragdollController.IsActive ? ragdollController.GetBodyWorldPosition("j_kosi") : null;
}
