// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using CombatSimulator.Combat;
using CombatSimulator.Simulation;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace CombatSimulator.Npcs;

public unsafe class NpcSelector : IEnemySelection, IDisposable
{
    private const uint SimulatedEntityIdFloor = 0xF0000000;

    private readonly IObjectTable objectTable;
    private readonly INpcSelectorSettings config;
    private readonly NpcActionProfileProvider actionProfileProvider;
    private readonly IPluginLog log;

    private readonly List<SimulatedNpc> selectedNpcs = new();

    public IReadOnlyList<SimulatedNpc> SelectedNpcs => selectedNpcs;
    public int MaxTargets => config.MaxTargets;
    public int MapEnemyCount => selectedNpcs.Count(n => !n.IsClientControlled);

    public NpcSelector(
        IObjectTable objectTable,
        INpcSelectorSettings config,
        NpcActionProfileProvider actionProfileProvider,
        IPluginLog log)
    {
        this.objectTable = objectTable;
        this.config = config;
        this.actionProfileProvider = actionProfileProvider;
        this.log = log;
    }

    /// <summary>
    /// Register a client-spawned NPC into the active targets list.
    /// Called from NpcSpawner.OnNpcSpawnComplete.
    /// </summary>
    public bool RegisterSpawnedNpc(SimulatedNpc npc, bool ignoreMaxTargets = false)
    {
        if (!ignoreMaxTargets && selectedNpcs.Count >= MaxTargets)
            return false;

        foreach (var existing in selectedNpcs)
        {
            if (existing.SimulatedEntityId == npc.SimulatedEntityId)
                return false;
        }

        npc.IsClientControlled = true;
        selectedNpcs.Add(npc);
        log.Info($"Registered spawned NPC '{npc.Name}' (EntityId=0x{npc.SimulatedEntityId:X}).");
        return true;
    }

    public SimulatedNpc? GetSelectedNpc(uint entityId)
    {
        foreach (var npc in selectedNpcs)
        {
            if (npc.SimulatedEntityId == entityId)
                return npc;
        }

        return null;
    }

    public (SimulatedNpc? Npc, string? Error) RegisterMapEnemy(
        IGameObject obj,
        EnemyTier? tier,
        int level,
        int mapEnemyLimit,
        bool ignoreGlobalMaxTargets = false)
    {
        if (obj is not IPlayerCharacter && (byte)obj.ObjectKind != (byte)ObjectKind.BattleNpc)
            return (null, "Target is not a BattleNpc.");
        if (obj.EntityId >= SimulatedEntityIdFloor)
            return (null, "Synthetic plugin actor is not a map enemy.");

        foreach (var existing in selectedNpcs)
        {
            if (existing.SimulatedEntityId == obj.EntityId)
                return (existing, null);
        }

        if (mapEnemyLimit >= 0 && MapEnemyCount >= mapEnemyLimit)
            return (null, "Map enemy limit reached.");

        if (!ignoreGlobalMaxTargets && selectedNpcs.Count >= MaxTargets)
            return (null, "Maximum target limit reached.");

        var npc = CreateMapEnemy(obj, tier, level);
        selectedNpcs.Add(npc);
        log.Info($"Registered map enemy '{npc.Name}' (EntityId=0x{obj.EntityId:X}) as combat target. HP={npc.State.MaxHp}");
        return (npc, null);
    }

    /// <summary>
    /// Remove a client-spawned NPC from the active targets list without restoring game state.
    /// </summary>
    public void UnregisterSpawnedNpc(SimulatedNpc npc)
    {
        selectedNpcs.Remove(npc);
        log.Info($"Unregistered spawned NPC '{npc.Name}'.");
    }

    public void DeselectNpc(SimulatedNpc npc)
    {
        if (npc.IsClientControlled)
        {
            // Client-spawned NPC: just remove from list, don't restore game state
            selectedNpcs.Remove(npc);
            return;
        }

        // The restore writes into the live actor, so it needs the world to still exist —
        // at logout the game frees map NPCs before our cleanup runs, and the try below
        // cannot catch the native AV that dereferencing them raises.
        if (npc.BattleChara != null && Core.Services.ObjectTable.LocalPlayer != null)
        {
            try
            {
                // Restore model if changed
                if (npc.ModelChanged)
                {
                    var character = (Character*)npc.BattleChara;
                    character->ModelContainer.ModelCharaId = npc.OriginalModelCharaId;
                }

                var gameObj = (GameObject*)npc.BattleChara;

                // Restore position to where the NPC was before we moved it
                gameObj->Position = npc.SpawnPosition;

                // Clear NPC's target (may have been set to player during combat)
                var character2 = (Character*)npc.BattleChara;
                character2->TargetId = default;

                // Restore original ObjectKind/SubKind
                gameObj->ObjectKind = (ObjectKind)npc.OriginalObjectKind;
                gameObj->SubKind = npc.OriginalSubKind;
                log.Info($"Restored ObjectKind/SubKind and position for '{npc.Name}'.");
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Failed to restore state for '{npc.Name}'.");
            }
        }

        selectedNpcs.Remove(npc);
        npc.IsSpawned = false;
        log.Info($"Deselected '{npc.Name}'.");
    }

    public void DeselectAll()
    {
        var toRemove = new List<SimulatedNpc>(selectedNpcs);
        foreach (var npc in toRemove)
            DeselectNpc(npc);
    }

    /// <summary>
    /// Validate selected NPCs still exist. Called each framework update.
    /// AccessViolationException from reading native memory on a freed object is
    /// uncatchable — we must validate the pointer before touching any property.
    /// </summary>
    public void Tick()
    {
        for (int i = selectedNpcs.Count - 1; i >= 0; i--)
        {
            var npc = selectedNpcs[i];

            // Client-spawned NPCs: validate via spawner state, not object table
            if (npc.IsClientControlled)
            {
                if (npc.BattleChara == null || !npc.IsSpawned)
                {
                    log.Warning($"Spawned NPC '{npc.Name}' lost reference.");
                    selectedNpcs.RemoveAt(i);
                }
                continue;
            }

            if (npc.GameObjectRef == null || npc.GameObjectRef.Address == nint.Zero)
            {
                log.Warning($"Combat target '{npc.Name}' lost reference.");
                selectedNpcs.RemoveAt(i);
                continue;
            }

            // Verify the game object is still in the object table before reading native fields.
            bool found = false;
            foreach (var obj in objectTable)
            {
                if (obj.Address == npc.GameObjectRef.Address)
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                log.Warning($"Combat target '{npc.Name}' no longer in object table.");
                selectedNpcs.RemoveAt(i);
            }
        }
    }


    private SimulatedNpc CreateMapEnemy(
        IGameObject obj,
        EnemyTier? tier,
        int level)
    {
        var battleChara = (BattleChara*)obj.Address;
        var character = (Character*)battleChara;
        var gameObj = (GameObject*)battleChara;

        int originalModelCharaId = character->ModelContainer.ModelCharaId;
        byte originalObjectKind = (byte)gameObj->ObjectKind;
        byte originalSubKind = gameObj->SubKind;

        var weaponStyle = NpcWeaponClassifier.DetectFromCharacter(character, log, obj.Name.TextValue);
        var npcLevel = EnemyStrength.ResolveLevel(level);
        // Players sensed as enemies have no data row to read a rank from.
        var npcTier = EnemyStrength.ResolveTier(tier, obj is IPlayerCharacter ? 0u : obj.BaseId);
        var behavior = actionProfileProvider.Create(
            obj.Name.TextValue, NpcWeaponClassifier.DetectJobFromCharacter(character), weaponStyle, npcLevel,
            modelCharaId: (uint)Math.Max(0, originalModelCharaId));
        int maxHp = EnemyStrength.MaxHp(npcTier, behavior.FightsAtRange, npcLevel, NpcWeaponClassifier.IsHumanSkeleton(character),
            selectedNpcs.Count + 1);

        var npc = new SimulatedNpc
        {
            SimulatedEntityId = obj.EntityId,
            ObjectIndex = -1,
            Name = obj.Name.TextValue,
            BattleChara = battleChara,
            GameObjectRef = obj,
            SpawnPosition = obj.Position,
            Behavior = behavior,
            IsSpawned = true,
            IsClientControlled = false,
            IsRanged = weaponStyle == NpcAttackStyle.Ranged,
            OriginalModelCharaId = originalModelCharaId,
            OriginalObjectKind = originalObjectKind,
            OriginalSubKind = originalSubKind,
            State = new SimulatedEntityState
            {
                EntityId = obj.EntityId,
                Name = obj.Name.TextValue,
                IsPlayer = false,
                Level = npcLevel,
                LevelFactor = EnemyStrength.LevelFactor(npcLevel),
                Tier = npcTier,
                MaxHp = maxHp,
                CurrentHp = maxHp,
                MaxMp = 5000, // half the player's 10000 — enemy MP economy (NpcAiController)
                CurrentMp = 5000,
            },
        };

        gameObj->ObjectKind = ObjectKind.BattleNpc;
        gameObj->SubKind = (byte)BattleNpcSubKind.Combatant;
        return npc;
    }

    public void Dispose()
    {
        DeselectAll();
    }
}
