// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using CombatSimulator.Simulation;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using Lumina.Excel.Sheets;

namespace CombatSimulator.Npcs;

/// <summary>
/// Spawns client-side BattleChara objects using the same approach as RaidsRewritten:
/// Frame 1: CreateBattleCharacter → configure properties → set ModelCharaId → RenderFlags=0
/// Frame 2+: Poll IsReadyToDraw() → EnableDraw()
/// </summary>
public unsafe partial class NpcSpawner : IDisposable
{
    private readonly IObjectTable objectTable;
    private readonly IDataManager dataManager;
    private readonly IClientState clientState;
    private readonly INpcSpawnerSettings config;
    private readonly NpcActionProfileProvider actionProfileProvider;
    private readonly Safety.MovementBlockHook movementBlockHook;
    private readonly IPluginLog log;

    // Pin freshly spawned clones to their intended placement for this many frames (~0.5s at 60fps).
    private const int SpawnPlacementEnforceFrames = 30;

    private readonly List<SimulatedNpc> spawnedNpcs = new();
    private readonly List<PendingSpawn> pendingSpawns = new();
    private readonly ConcurrentQueue<NpcSpawnRequest> spawnQueue = new();
    private readonly HashSet<int> allocatedIndices = new();
    // Original spawn request per live NPC — keyed by the NPC's object index.
    // Used by RegenerateAll to reconstruct fresh spawns after a sim reset,
    // since cloned humanoid Character state gets left in a broken blend-lock
    // state by the cinema → cinema-stop path.
    private readonly Dictionary<int, NpcSpawnRequest> requestByObjectIndex = new();
    private uint nextEntityId = 0xF0000001;

    private const int MaxPendingFrames = 120;
    private int opponentsInFight;

    public IReadOnlyList<SimulatedNpc> SpawnedNpcs => spawnedNpcs;
    public int PendingCount => pendingSpawns.Count + spawnQueue.Count;
    public int TotalCount => spawnedNpcs.Count + pendingSpawns.Count + spawnQueue.Count;
    public int MaxNpcs => 150;
    /// <summary>Of the pending and queued, those that are to be allies.</summary>
    public int PendingAllyCount
    {
        get
        {
            var n = 0;
            foreach (var request in spawnQueue)
                if (request.Ally) n++;
            foreach (var pending in pendingSpawns)
                if (requestByObjectIndex.TryGetValue(pending.Npc.ObjectIndex, out var request) && request.Ally) n++;
            return n;
        }
    }

    public Action<SimulatedNpc>? OnNpcSpawnComplete { get; set; }
    /// <summary>
    /// An ally (<see cref="NpcSpawnRequest.Ally"/>) has been drawn. The spawner lets go of it here:
    /// whoever takes it owns the actor and its slot from now on.
    /// </summary>
    public Action<SimulatedNpc, NpcSpawnRequest>? OnAllySpawnComplete { get; set; }
    /// <summary>The navigation mesh, for putting opponents on the map (<see cref="SpawnPlacement.Map"/>).</summary>
    public Integration.VNavmeshIpc? Navmesh { private get; set; }

    /// <summary>
    /// The nearest spot to a point that the party can walk to (the plugin's own navigation mesh, searched
    /// outward from the point), or null when that cannot be told yet (no mesh there). Every spawn goes
    /// through it, so nobody is put behind a wall, on a cliff top or under ground; one it cannot judge yet is
    /// put on reachable ground when it first joins the crowd (CrowdMover.Drive). Null: not wired (offline).
    /// </summary>
    public Func<Vector3, Vector3?>? ReachableSpot { private get; set; }

    /// <summary>Whether opponents can be placed on the map here: it takes a navigation mesh to find ground.</summary>
    public bool CanPlaceOnMap
    {
        get
        {
            if (Navmesh == null) return false;
            Navmesh.RefreshStatus();
            return Navmesh.CanPathfind;
        }
    }
    public Action<string>? OnSpawnError { get; set; }

    /// <summary>False while a client-side safety barrier is down (Safety/SafetyBarriers.cs): nothing is created
    /// then. Null (before the barriers exist) allows.</summary>
    public Func<bool>? SpawnAllowed { get; set; }
    private bool spawnRefusalReported;

    /// <summary>Dev-experimental seam: when true, every spawned humanoid virtual enemy has body + legs
    /// stripped (model id 0 — the same bare "smallclothes" result unequipping those slots in-game
    /// produces) regardless of its real equipment. Null (the production default, before the
    /// experimental module wires this) behaves the same as false.</summary>
    public Func<bool>? StripBodyLegs { private get; set; }

    /// <summary>Dev-experimental seam: when true, every spawned humanoid virtual enemy has everything
    /// except body + legs stripped (head, hands, feet, ears, neck, wrists, rings). Null (the production
    /// default) behaves the same as false. Independent of StripBodyLegs — both can be on at once.</summary>
    public Func<bool>? StripAccessories { private get; set; }

    /// <summary>
    /// When true, spawn mode is active (a battle of spawned enemies): they register as combat targets past the
    /// usual target limit, and the map enemy controller reads it.
    /// </summary>
    public bool SpawnModeActive { get; set; }

    public NpcSpawner(
        IObjectTable objectTable,
        IDataManager dataManager,
        IClientState clientState,
        INpcSpawnerSettings config,
        NpcActionProfileProvider actionProfileProvider,
        Safety.MovementBlockHook movementBlockHook,
        IPluginLog log)
    {
        this.objectTable = objectTable;
        this.dataManager = dataManager;
        this.clientState = clientState;
        this.config = config;
        this.actionProfileProvider = actionProfileProvider;
        this.movementBlockHook = movementBlockHook;
        this.log = log;
    }

    /// <summary>
    /// Queue a spawn request. Safe to call from any thread (ImGui Draw, command handler, etc.).
    /// </summary>
    public void QueueSpawn(NpcSpawnRequest request)
    {
        if (TotalCount >= MaxNpcs)
        {
            OnSpawnError?.Invoke("Maximum NPC limit reached.");
            return;
        }

        spawnQueue.Enqueue(request);
    }

    /// <summary>
    /// Called each Framework.Update. Processes queued spawns and pending draw enables.
    /// </summary>
    public void Tick()
    {
        // Counted before the first is made: all of a battle are queued together, and each is sized for the whole fight.
        if (!spawnQueue.IsEmpty)
        {
            opponentsInFight = PendingCount - PendingAllyCount;
            foreach (var npc in spawnedNpcs)
                if (npc.State.IsAlive) opponentsInFight++;
        }

        while (spawnQueue.TryDequeue(out var request))
        {
            ProcessSpawnRequest(request);
        }

        TickPendingSpawns();
        EnforceSpawnPlacements();
#if !PUBLIC_BUILD
        TickScaleDiagnostics();
#endif
    }

    /// <summary>
    /// For the first ~half second after a clone's draw completes, force it back to its intended
    /// spawn placement every frame via the real SetPosition (syncs the draw object). Something in
    /// the game keeps relocating freshly cloned humanoids onto the player regardless of where the
    /// spawn wrote them; instead of chasing that writer, guarantee the OUTCOME — the enemy stands
    /// where "spawn in front" put it — then hand control to the AI. The AI's approach skips
    /// enforced NPCs so the two never fight over the position.
    /// </summary>
    private void EnforceSpawnPlacements()
    {
        foreach (var npc in spawnedNpcs)
        {
            if (npc.SpawnPlacementFrames <= 0 || npc.BattleChara == null || !npc.IsSpawned)
                continue;

            npc.SpawnPlacementFrames--;
            var obj = (GameObject*)npc.BattleChara;
            movementBlockHook.SetApproachPosition(
                obj, npc.SpawnPosition.X, npc.SpawnPosition.Y, npc.SpawnPosition.Z);
        }
    }

    private void ProcessSpawnRequest(NpcSpawnRequest request)
    {
        if (SpawnAllowed?.Invoke() == false)
        {
            // Reported once until spawning is allowed again (a queue of requests would repeat it).
            if (!spawnRefusalReported)
            {
                spawnRefusalReported = true;
                log.Warning("NPC spawn refused: a client-side safety barrier is down (Diagnose tab).");
                OnSpawnError?.Invoke("Not spawned: a client-side safety barrier is down (see the Diagnose tab).");
            }
            return;
        }
        spawnRefusalReported = false;

        try
        {
            var npcName = GetNpcName(request);
            // Slot = how many are already placed, so a queue drained in one Tick fans out rather
            // than stacking (this method adds to pendingSpawns before the next request is handled).
            Vector3 spawnPos;
            float? facing = request.Rotation;
            if (request.Position is { } given)
                spawnPos = given;
            else if (request.Ally)
                spawnPos = CalculateAllyPosition();
            else if (request.Placement == SpawnPlacement.Map)
            {
                if (ResolveMapPosition(request) is not { } post)
                    return;
                spawnPos = post;
                // A post faces wherever, not the player far away.
                facing ??= Random.Shared.NextSingle() * MathF.Tau - MathF.PI;
            }
            else
                spawnPos = CalculateSpawnPosition(spawnedNpcs.Count + pendingSpawns.Count, request.Placement);
            // Only where the party can walk to: a spot behind a wall or off the walkable ground moves to the
            // nearest one that is not.
            if (ReachableSpot?.Invoke(spawnPos) is { } reachable)
            {
                var moved = Vector3.Distance(reachable, spawnPos);
                if (moved > 1f)
                    log.Info($"NPC '{npcName}': spawn spot moved {moved:F1} m onto ground the party can reach.");
                spawnPos = reachable;
            }
            var spawnRot = facing ?? CalculateSpawnRotation(spawnPos);

            var clientObjMgr = ClientObjectManager.Instance();
            if (clientObjMgr == null)
            {
                log.Error("ClientObjectManager is null.");
                OnSpawnError?.Invoke("ClientObjectManager is null. Are you logged in?");
                return;
            }

            // Step 1: inspect the real shared client-actor pool. Dev actors and companions use
            // the same native table, so a module-local HashSet is not sufficient here.
            var hint = Core.ClientActorSlotAllocator.FindFreeAscending(clientObjMgr);
            if (hint == uint.MaxValue)
            {
                OnSpawnError?.Invoke("CreateBattleCharacter failed - no available slot.");
                return;
            }
            log.Info($"Calling CreateBattleCharacter(hint={hint})...");
            var createResult = clientObjMgr->CreateBattleCharacter(hint);
            log.Info($"CreateBattleCharacter returned: {createResult} (0x{createResult:X})");

            if (createResult == 0xFFFFFFFF)
            {
                log.Error("CreateBattleCharacter failed.");
                OnSpawnError?.Invoke("CreateBattleCharacter failed - no available slot.");
                return;
            }

            var index = (int)createResult;
            if (index < 0 || index >= Core.ClientActorSlotAllocator.SharedSlotLimit)
            {
                if (index >= 0 && index < Core.ClientActorSlotAllocator.TotalSlotCount)
                    clientObjMgr->DeleteObjectByIndex((ushort)index, 0);
                log.Error($"CreateBattleCharacter returned unsafe index {index}.");
                OnSpawnError?.Invoke("CreateBattleCharacter returned an actor slot reserved by another system.");
                return;
            }

            var obj = clientObjMgr->GetObjectByIndex((ushort)index);
            if (obj == null)
            {
                clientObjMgr->DeleteObjectByIndex((ushort)index, 0);
                log.Error($"GetObjectByIndex returned null for index {index}.");
                OnSpawnError?.Invoke($"Object null at index {index} after creation.");
                return;
            }
            allocatedIndices.Add(index);

            var chara = (BattleChara*)obj;
            var character = (Character*)chara;
            log.Info($"Got BattleChara at index {index}, address=0x{(nint)chara:X}");

            // Step 2: Configure properties
            obj->ObjectKind = ObjectKind.BattleNpc;
            obj->SubKind = (byte)BattleNpcSubKind.Combatant;
            obj->TargetableStatus = 0; // Untargetable during setup

            // Position, rotation
            obj->Position = spawnPos;
            obj->Rotation = spawnRot;

            // Step 3: Set name
            var nameBytes = Encoding.UTF8.GetBytes(npcName);
            for (int j = 0; j < 64; j++)
                obj->Name[j] = j < nameBytes.Length && j < 63 ? nameBytes[j] : (byte)0;

            // Step 4: RenderFlags = 0 (needed for actor VFX)
            obj->RenderFlags = VisibilityFlags.None;

            // Step 5: Initialize model — either BNpc (monster) or ENpc (humanoid)
            // SetupBNpc provides runtime identity, but the self-copy below can normalize DrawData.
            // Keep the complete Excel appearance so it can be reasserted at the draw boundary.
            BNpcAppearanceData? bNpcAppearance = request.BNpcBaseId > 0
                ? ResolveBNpcAppearance(request.BNpcBaseId)
                : null;

            if (request.ENpcBaseId > 0)
            {
                // Humanoid path (Brio-style clone-from-player bootstrap).
                // There is NO native SetupENpc API — the only way to initialize
                // a working humanoid Character is to CopyFromCharacter() from an
                // already-working humanoid, then overwrite appearance on top.
                // Without this, Mode/ClassJob/TimelineContainer are uninitialized
                // and the game refuses to run humanoid draw/animation logic, so
                // the NPC has no facing update, no battle stance, and no walk anim.
                if (!BootstrapFromENpc(character, request.ENpcBaseId))
                {
                    log.Error($"[SpawnDbg] ENpc bootstrap failed for ENpcBase {request.ENpcBaseId}. Aborting spawn.");
                    // Roll back the allocation so the slot is reusable
                    clientObjMgr->DeleteObjectByIndex((ushort)index, 0);
                    allocatedIndices.Remove(index);
                    OnSpawnError?.Invoke("ENpc appearance could not be initialized.");
                    return;
                }
            }
            else if (request.BNpcBaseId > 0)
            {
                // Monster/creature: use native SetupBNpc API. It also applies BNpcBase.Scale the
                // way the game does for a real monster: its SetScale virtual writes GameObject.Scale
                // and copies it into DrawObject.Scale (the hitbox follows GameObject.Scale). Do not
                // write the scale anywhere else: the drawn size is DrawObject.Scale x CharacterBase
                // +0x2A0 x +0x2A4, so a second copy in +0x2A4 drew monsters at Scale² (Ultros 1.7 ->
                // 2.89). Disassembly, game 2026.11.25: SetupBNpc 0x8D3630, SetScale 0x89AC30 ->
                // 0x89B380, skeleton scale 0x43DA30.
                character->CharacterSetup.SetupBNpc(request.BNpcBaseId, request.BNpcNameId);
                log.Info($"[SpawnDbg] SetupBNpc({request.BNpcBaseId}, {request.BNpcNameId}) done. ModelCharaId={character->ModelContainer.ModelCharaId}");
            }
            else if (request.ModelCharaId > 0)
            {
                var model = dataManager.GetExcelSheet<ModelChara>().GetRowOrDefault(request.ModelCharaId);
                if (model == null || model.Value.Type != 3)
                {
                    log.Error($"[SpawnDbg] Direct ModelChara {request.ModelCharaId} is not a valid Monster row.");
                    clientObjMgr->DeleteObjectByIndex((ushort)index, 0);
                    allocatedIndices.Remove(index);
                    OnSpawnError?.Invoke("Only ModelChara-only Monster entries can be spawned directly.");
                    return;
                }

                character->ModelContainer.ModelCharaId = checked((int)request.ModelCharaId);
                log.Info($"[SpawnDbg] Direct Monster ModelCharaId={request.ModelCharaId} set.");
            }

            // Step 6: Self-copy to trigger the DrawData refresh pipeline.
            // Brio's "double copy" pattern — the first CopyFromCharacter populates
            // the target (for BNpc it's SetupBNpc that already did the work; for
            // ENpcs it is BootstrapFromENpc above). This self-copy is
            // the trigger that tools like Glamourer/Penumbra expect to see.
            character->CharacterSetup.CopyFromCharacter(
                character, CharacterSetupContainer.CopyFlags.None);
            log.Info("[SpawnDbg] Self-copy CopyFromCharacter(self, None) done.");

            // ActorMorpher defines a BNpc appearance as ModelChara + BNpcCustomize + NpcEquip +
            // Scale. Reapply customize/equipment after self-copy so DemiHuman variations sharing
            // one skeleton reach EnableDraw with the selected row's complete appearance.
            if (bNpcAppearance is { } resolvedAppearance)
            {
                ApplyBNpcAppearance(character, resolvedAppearance);

                // These battle rows use generic soldiers. Keep combat identity and equipment
                // overrides independent of the named knights' event costumes.
                uint costume = (request.BNpcBaseId, request.BNpcNameId) switch
                {
                    (4112, 3850) => 1011898, // Grinnaux
                    (4113, 4131) => 1012116, // Paulecrain
                    _ => 0,
                };
                if (costume != 0 && dataManager.GetExcelSheet<Lumina.Excel.Sheets.ENpcBase>()
                        .GetRowOrDefault(costume) is { ModelBody: > 0 } appearance)
                {
                    OverwriteCustomizeFromENpc(character, appearance, allowEquipmentStrip: false);
                    log.Info($"[SpawnDbg] BNpc {request.BNpcBaseId}/{request.BNpcNameId} costume ENpc={costume}");
                }
            }

            // Step 6a: Re-assert ObjectKind. The humanoid bootstrap clones from the
            // local player (a Pc), and CopyFromCharacter copies base GameObject
            // fields including ObjectKind — silently turning this enemy into a Pc.
            // If left as Pc, the party "sense visible players" scan treats the
            // spawned enemy as a nearby player and clones it into the party. Force
            // it back to a combatant BattleNpc after every copy.
            obj->ObjectKind = ObjectKind.BattleNpc;
            obj->SubKind = (byte)BattleNpcSubKind.Combatant;

            // Position/Rotation are base GameObject fields too — CopyFromCharacter(player)
            // copies them exactly like ObjectKind, so a humanoid clone is born ON the player,
            // silently discarding the Step-2 placement. (This was masked for years by the
            // approach system walking the enemy away; whenever approach idled — e.g. a pending
            // vnavmesh path — the enemy visibly stayed inside the player, which is why "spawn
            // in front" seemed to fail intermittently on reset.) Re-assert the spawn placement
            // after every copy, same as ObjectKind.
            obj->Position = spawnPos;
            obj->Rotation = spawnRot;

            // Step 6b: Force Mode to Normal so the walk/run animation state machine
            // is active. CreateBattleCharacter leaves Mode at 0 (None) which makes
            // the game skip all animation dispatch for that character.
            var preModeDbg = character->Mode;
            character->SetMode(CharacterModes.Normal, 0);
            log.Info($"[SpawnDbg] SetMode Normal done (was {preModeDbg}, now {character->Mode}).");

            // Step 7: Create managed object reference
            IGameObject? gameObjectRef = null;
            try
            {
                gameObjectRef = objectTable.CreateObjectReference((nint)obj);
                log.Info($"CreateObjectReference: {(gameObjectRef != null ? "success" : "null")}");
            }
            catch (Exception ex)
            {
                log.Warning(ex, "CreateObjectReference failed (non-fatal).");
            }

            // Set entity ID — write to game object so native systems
            // (ActionEffectHandler.Receive, FindCharacter, etc.) can resolve it.
            // Without this, EntityId defaults to 0xE0000000 and native combat
            // animations (hit reactions, damage numbers) won't find the target.
            var entityId = nextEntityId++;
            obj->EntityId = entityId;


            // Read weapon data for deferred loading after EnableDraw and for
            // classifying humanoid NPCs as melee/ranged/caster.
            ulong mainHandWeapon = bNpcAppearance?.MainHandWeapon ?? 0;
            ulong offHandWeapon = bNpcAppearance?.OffHandWeapon ?? 0;
            var enpcIsHuman = false;
            if (request.ENpcBaseId > 0)
            {
                var eSheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ENpcBase>();
                var eRow = eSheet?.GetRowOrDefault(request.ENpcBaseId);
                if (eRow != null)
                {
                    ResolveENpcWeapons(eRow.Value, out mainHandWeapon, out offHandWeapon);
                    var model = dataManager.GetExcelSheet<ModelChara>()
                        .GetRowOrDefault(eRow.Value.ModelChara.RowId);
                    enpcIsHuman = model is { } modelRow && modelRow.Type == 1;
                }
            }

            var weaponUsesHumanJob = enpcIsHuman || bNpcAppearance?.ModelType == 1;
            // A bare-handed humanoid is given the invisible fist weapon, so it classifies, fights
            // and animates as a pugilist/monk instead of standing weaponless.
            bool defaultFists = false;
            if (mainHandWeapon == 0 && weaponUsesHumanJob && TryGetDefaultFists(out var fistMain, out var fistOff))
            {
                mainHandWeapon = fistMain; offHandWeapon = fistOff; defaultFists = true;
                log.Info($"NPC '{npcName}' has no main-hand weapon: default fists 0x{fistMain:X}/0x{fistOff:X} assigned");
            }
            // War Generator → Weapon override: every spawned human-model character takes the weakest weapon
            // of the chosen type, whatever it held. Its job, kit, range, stance, arrows and dropped weapon
            // all follow from the weapon below. DemiHuman and monster models have no player weapon stances,
            // and characters picked from the field never come through here.
            var weaponOverridden = false;
            if (weaponUsesHumanJob &&
                WeaponOverrideCatalog.Find(dataManager, config.SpawnWeaponOverride) is { } weaponOverride)
            {
                mainHandWeapon = weaponOverride.MainHand;
                offHandWeapon = weaponOverride.OffHand;
                weaponOverridden = true;
                log.Info(
                    $"NPC '{npcName}': weapon override '{weaponOverride.CategoryName}' -> item {weaponOverride.ItemId} " +
                    $"'{weaponOverride.ItemName}' (ilvl {weaponOverride.ItemLevel}, job {weaponOverride.JobId}) " +
                    $"MH=0x{mainHandWeapon:X} OH=0x{offHandWeapon:X}" +
                    (weaponOverride.OffHandItemId != 0 ? $" with {weaponOverride.OffHandItemId} '{weaponOverride.OffHandItemName}'" : ""));
            }
            var weaponStyle = NpcWeaponClassifier.DetectFromPackedWeapon(mainHandWeapon, weaponUsesHumanJob);
            var jobId = weaponUsesHumanJob
                ? NpcWeaponClassifier.DetectJobFromPackedWeapon(mainHandWeapon)
                : 0u;
            // A bespoke NPC-only weapon takes the job of its model block or motion code (or none): say which.
            if (weaponUsesHumanJob && NpcWeaponClassifier.DescribeNpcOnlyWeapon(mainHandWeapon) is { } npcOnly)
                log.Info(npcOnly.JobId != 0
                    ? npcOnly.Motion.Length > 0
                        ? $"NPC weapon classify '{npcName}': model {npcOnly.ModelId} is NPC-only; motion {npcOnly.Motion} → job {npcOnly.JobId}, style={weaponStyle}"
                        : $"NPC weapon classify '{npcName}': model {npcOnly.ModelId} is NPC-only; block {npcOnly.Block} → job {npcOnly.JobId} ({npcOnly.CatalogueModels} catalogue models in block), style={weaponStyle}"
                    : $"NPC weapon classify '{npcName}': model {npcOnly.ModelId} is NPC-only; no single job for block {npcOnly.Block} or its motion; auto-attack only");
            // A bare-handed humanoid ENpc fights with its fists — pugilist/monk kit.
            if (jobId == 0 && mainHandWeapon == 0 && weaponUsesHumanJob)
                jobId = NpcWeaponClassifier.MonkJobId;
            // A humanoid clone keeps the local player's class, so its stance and attack motions
            // followed the player's weapon, not its own. Give it the class its weapon belongs to.
            if (weaponUsesHumanJob && jobId != 0 && jobId <= byte.MaxValue && character->CharacterData.ClassJob != jobId)
            {
                log.Info($"NPC '{npcName}': ClassJob {character->CharacterData.ClassJob} -> {jobId} to match its weapon");
                character->CharacterData.ClassJob = (byte)jobId;
            }
            var npcLevel = EnemyStrength.ResolveLevel(request.Level);
            var npcTier = EnemyStrength.ResolveTier(request.Tier, request.BNpcBaseId);
            var behavior = actionProfileProvider.Create(npcName, jobId, weaponStyle, npcLevel, request.BNpcBaseId,
                (uint)Math.Max(0, character->ModelContainer.ModelCharaId));
            int maxHp = EnemyStrength.MaxHp(npcTier, behavior.FightsAtRange, npcLevel, weaponUsesHumanJob && !request.Ally,
                opponentsInFight);
            if (weaponStyle is NpcAttackStyle.Ranged or NpcAttackStyle.Magic || jobId != 0)
                log.Info($"NPC weapon classify '{npcName}' from ENpcBase: packedMainHand=0x{mainHandWeapon:X} -> style={weaponStyle}, job={jobId}");

            var npc = new SimulatedNpc
            {
                SimulatedEntityId = entityId,
                ObjectIndex = index,
                Name = npcName,
                BNpcBaseId = request.BNpcBaseId,
                BNpcNameId = request.BNpcNameId,
                ENpcBaseId = request.ENpcBaseId,
                BattleChara = chara,
                GameObjectRef = gameObjectRef,
                SpawnPosition = spawnPos,
                Behavior = behavior,
                IsSpawned = false, // Will become true when draw is enabled
                IsRanged = request.IsRanged || behavior.AutoAttackStyle == NpcAttackStyle.Ranged,
                IsSentry = !request.Ally && (request.Placement == SpawnPlacement.Map || request.Patrol),
                Patrols = !request.Ally && request.Patrol,
                State = new SimulatedEntityState
                {
                    EntityId = entityId,
                    Name = npcName,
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

            var loadWeapons = request.ENpcBaseId > 0 || bNpcAppearance?.HasWeapons == true || defaultFists ||
                              weaponOverridden;
            // A human-model character is drawn holding its own weapons from the first frame: the clone
            // still carries the local player's weapons here, and the battle stance came out as the
            // player's when they were only swapped after EnableDraw.
            var weaponsBeforeDraw = loadWeapons && weaponUsesHumanJob && mainHandWeapon != 0;
            if (weaponsBeforeDraw)
                WriteWeaponsBeforeDraw(character, mainHandWeapon, offHandWeapon);

            // Step 8: Add to pending - delay EnableDraw to next frame
            // (RaidsRewritten does this to allow file replacements to run)
            pendingSpawns.Add(new PendingSpawn
            {
                Npc = npc,
                FramesWaited = 0,
                MainHandWeapon = mainHandWeapon,
                OffHandWeapon = offHandWeapon,
                LoadWeapons = loadWeapons,
                WeaponsBeforeDraw = weaponsBeforeDraw,
            });
            requestByObjectIndex[index] = CloneRequest(request);
            log.Info($"NPC '{npcName}' created at index {index}, entityId={entityId:X}. Pending draw...");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Exception in ProcessSpawnRequest.");
            OnSpawnError?.Invoke($"Exception: {ex.Message}");
        }
    }

    private void TickPendingSpawns()
    {
        for (int i = pendingSpawns.Count - 1; i >= 0; i--)
        {
            var pending = pendingSpawns[i];
            var npc = pending.Npc;

            if (npc.BattleChara == null)
            {
                log.Warning($"Pending NPC '{npc.Name}' lost BattleChara pointer.");
                pendingSpawns.RemoveAt(i);
                OnSpawnError?.Invoke($"NPC '{npc.Name}' lost reference.");
                continue;
            }

            pending.FramesWaited++;

            try
            {
                var chara = npc.BattleChara;

                if (chara->IsReadyToDraw())
                {
                    var character = (Character*)chara;
                    log.Info($"[SpawnDbg] '{npc.Name}' IsReadyToDraw=true @ frame {pending.FramesWaited}. Mode={character->Mode}, ClassJob={character->CharacterData.ClassJob}, ModelCharaId={character->ModelContainer.ModelCharaId}");

                    EnableDrawWithWeapons(chara, pending);
                    log.Info($"[SpawnDbg] '{npc.Name}' EnableDraw called. DrawObject={(nint)((GameObject*)chara)->DrawObject:X}");
#if !PUBLIC_BUILD
                    QueueScaleDiagnostic(npc);
#endif

                    // Now make targetable (was 0 during setup)
                    var obj = (GameObject*)chara;
                    obj->TargetableStatus = ObjectTargetableFlags.IsTargetable;

                    pendingSpawns.RemoveAt(i);
                    log.Info($"[SpawnDbg] '{npc.Name}' draw enabled after {pending.FramesWaited} frames.");
                    CompleteSpawn(npc);
                }
                else if (pending.FramesWaited >= MaxPendingFrames)
                {
                    // Timeout - force enable draw
                    log.Warning($"NPC '{npc.Name}' timed out after {pending.FramesWaited} frames. Force enabling.");
                    EnableDrawWithWeapons(chara, pending);
#if !PUBLIC_BUILD
                    QueueScaleDiagnostic(npc);
#endif

                    var obj = (GameObject*)chara;
                    obj->TargetableStatus = ObjectTargetableFlags.IsTargetable;

                    pendingSpawns.RemoveAt(i);
                    CompleteSpawn(npc);
                }
            }
            catch (Exception ex)
            {
                log.Error(ex, $"Error during pending spawn for '{npc.Name}'.");
                pendingSpawns.RemoveAt(i);
                OnSpawnError?.Invoke($"'{npc.Name}' draw failed: {ex.Message}");
            }
        }
    }

    private void CompleteSpawn(SimulatedNpc npc)
    {
        npc.IsSpawned = true;
        if (requestByObjectIndex.TryGetValue(npc.ObjectIndex, out var request) && request.Ally &&
            OnAllySpawnComplete != null)
        {
            // Handed over: the actor and its slot are no longer this spawner's.
            requestByObjectIndex.Remove(npc.ObjectIndex);
            allocatedIndices.Remove(npc.ObjectIndex);
            OnAllySpawnComplete.Invoke(npc, request);
            return;
        }

        npc.SpawnPlacementFrames = SpawnPlacementEnforceFrames;
        spawnedNpcs.Add(npc);
        OnNpcSpawnComplete?.Invoke(npc);
    }

    /// <summary>The request a live opponent was spawned from (a copy), or null.</summary>
    public NpcSpawnRequest? RequestOf(SimulatedNpc npc)
        => requestByObjectIndex.TryGetValue(npc.ObjectIndex, out var request) ? CloneRequest(request) : null;

    public void DespawnNpc(SimulatedNpc npc)
    {
        if (!npc.IsSpawned)
        {
            pendingSpawns.RemoveAll(p => p.Npc == npc);
            return;
        }

        try
        {
            // Only touch game memory while the session is alive. On game close Dispose runs after
            // the game has freed these objects, so DisableDraw/DeleteObjectByIndex would dereference
            // freed memory and crash (the game frees them itself).
            var clientObjMgr = ClientObjectManager.Instance();
            if (clientObjMgr != null && npc.ObjectIndex >= 0 && Core.Services.ObjectTable.LocalPlayer != null)
            {
                if (npc.BattleChara != null)
                {
                    var obj = (GameObject*)npc.BattleChara;
                    obj->DisableDraw();
                }

                clientObjMgr->DeleteObjectByIndex((ushort)npc.ObjectIndex, 0);
            }

            npc.BattleChara = null;
            npc.IsSpawned = false;
            spawnedNpcs.Remove(npc);
            allocatedIndices.Remove(npc.ObjectIndex);
            requestByObjectIndex.Remove(npc.ObjectIndex);

            log.Info($"Despawned NPC '{npc.Name}' from index {npc.ObjectIndex}.");
        }
        catch (Exception ex)
        {
            log.Error(ex, $"Failed to despawn NPC '{npc.Name}'.");
            npc.IsSpawned = false;
            spawnedNpcs.Remove(npc);
        }
    }

    public void DespawnAll()
    {
        while (spawnQueue.TryDequeue(out _)) { }

        foreach (var pending in pendingSpawns)
        {
            try
            {
                var clientObjMgr = ClientObjectManager.Instance();
                if (clientObjMgr != null && pending.Npc.ObjectIndex >= 0)
                    clientObjMgr->DeleteObjectByIndex((ushort)pending.Npc.ObjectIndex, 0);
            }
            catch (Exception ex)
            {
                log.Error(ex, $"Failed to clean up pending NPC '{pending.Npc.Name}'.");
            }
        }
        pendingSpawns.Clear();
        allocatedIndices.Clear();
        requestByObjectIndex.Clear();
        mapSquads.Clear();
        alliesPlaced = 0;

        var npcsToRemove = new List<SimulatedNpc>(spawnedNpcs);
        foreach (var npc in npcsToRemove)
            DespawnNpc(npc);
    }

    /// <summary>
    /// Despawn every currently-spawned virtual enemy and queue fresh spawns with
    /// the same original request parameters, but at NEW randomized positions
    /// around the player (each from a random direction at the configured spawn
    /// distance). On sim reset this regenerates the virtual enemies rather than
    /// reviving them where they stood. A fresh clone from the player is also the
    /// only known way to restore a clean animation pipeline after the
    /// cinema → cinema-stop path.
    /// </summary>
    public void RegenerateAll()
    {
        if (spawnedNpcs.Count == 0) return;

        // Capture each live enemy's original request. Positions are re-randomized
        // (not captured) so they respawn scattered around the player; rotation is
        // left null so the spawner makes each face the player, like a fresh spawn.
        var toRespawn = new List<NpcSpawnRequest>();
        var slot = 0;
        foreach (var npc in spawnedNpcs)
        {
            if (!requestByObjectIndex.TryGetValue(npc.ObjectIndex, out var orig))
                continue;

            var cloned = CloneRequest(orig);
            // Positions are resolved BEFORE DespawnAll, so the live/pending counts are still the old
            // group's and useless as a slot. The index within this batch is the slot.
            // An opponent posted on the map goes back to its post.
            cloned.Position = orig.Placement == SpawnPlacement.Map
                ? npc.SpawnPosition
                : CalculateSpawnPosition(slot++, orig.Placement);
            cloned.Rotation = null;
            // Capture the live ranged-toggle state so a user-set "Ranged"
            // flag survives the reset's despawn → respawn cycle.
            cloned.IsRanged = npc.IsRanged;
            toRespawn.Add(cloned);
        }

        log.Info($"[SpawnDbg] RegenerateAll: regenerating {toRespawn.Count} virtual enemies.");

        DespawnAll();

        foreach (var req in toRespawn)
            QueueSpawn(req);
    }

    private static NpcSpawnRequest CloneRequest(NpcSpawnRequest src)
    {
        return new NpcSpawnRequest
        {
            DisplayName = src.DisplayName,
            BNpcNameId = src.BNpcNameId,
            BNpcBaseId = src.BNpcBaseId,
            ENpcBaseId = src.ENpcBaseId,
            ModelCharaId = src.ModelCharaId,
            Tier = src.Tier,
            Level = src.Level,
            Position = src.Position,
            Rotation = src.Rotation,
            IsRanged = src.IsRanged,
            Ally = src.Ally,
            Placement = src.Placement,
            Patrol = src.Patrol,
            Squad = src.Squad,
        };
    }

    /// <summary>
    /// Draws a pending character. A human-model one (<see cref="PendingSpawn.WeaponsBeforeDraw"/>) must hold its
    /// own weapons when the draw starts: they are put in again here if anything took them out since the
    /// spawn wrote them. Weapons are (re)loaded after EnableDraw as before, which leaves equal ones in place.
    /// </summary>
    private void EnableDrawWithWeapons(BattleChara* chara, PendingSpawn pending)
    {
        var character = (Character*)chara;
        if (pending.WeaponsBeforeDraw &&
            character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId.Id !=
            (ushort)pending.MainHandWeapon)
        {
            log.Warning($"NPC '{pending.Npc.Name}': its weapon was gone from the draw data at the draw; written again.");
            WriteWeaponsBeforeDraw(character, pending.MainHandWeapon, pending.OffHandWeapon);
        }

#if !PUBLIC_BUILD
        var firstMain = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
        var firstOff = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand);
        var firstDraw = $"MH={firstMain.ModelId.Id}/{firstMain.ModelId.Type}/{firstMain.ModelId.Variant} " +
                        $"(timeline {WeaponTimelineOf(firstMain)}) OH={firstOff.ModelId.Id}/{firstOff.ModelId.Type}/{firstOff.ModelId.Variant}";
#endif

        chara->EnableDraw();
        // Load weapons AFTER EnableDraw as well (the self-copy reset DrawData weapons; a weapon written before
        // the draw is already in place and stays).
        LoadPendingWeapons(chara, pending);

#if !PUBLIC_BUILD
        if (pending.LoadWeapons)
        {
            var finalMain = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
            var finalOff = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand);
            var match = firstMain.ModelId.Id == finalMain.ModelId.Id ? "same weapon at first draw" : "DIFFERENT weapon at first draw";
            log.Info(
                $"SpawnWeapon: '{pending.Npc.Name}' first draw {firstDraw} | final " +
                $"MH={finalMain.ModelId.Id}/{finalMain.ModelId.Type}/{finalMain.ModelId.Variant} (timeline {WeaponTimelineOf(finalMain)}) " +
                $"OH={finalOff.ModelId.Id}/{finalOff.ModelId.Type}/{finalOff.ModelId.Variant} | ClassJob={character->CharacterData.ClassJob} | " +
                $"{(pending.WeaponsBeforeDraw ? match : "not written before the draw")}");
        }
#endif
    }

#if !PUBLIC_BUILD
    // DrawObjectData +0x66 (FFXIVClientStructs' UnkWeaponTimelineId, not public): the weapon's timeline set,
    // logged to see whether the stance set follows the weapon.
    private static ushort WeaponTimelineOf(DrawObjectData data) => *(ushort*)((byte*)&data + 0x66);
#endif

    /// <summary>
    /// Puts a weapon pair into the character's draw data before its first draw, so the draw starts with them.
    /// LoadWeapon runs on the undrawn character (it did so before the April 2026 move to after EnableDraw, without
    /// trouble; the only problem then was the self-copy that ran later and reset them); if it kept nothing,
    /// the model ids are written into the slots directly.
    /// </summary>
    private void WriteWeaponsBeforeDraw(Character* character, ulong mainHand, ulong offHand)
    {
        var mainId = *(WeaponModelId*)&mainHand;
        var offId = *(WeaponModelId*)&offHand;
        try
        {
            character->DrawData.LoadWeapon(DrawDataContainer.WeaponSlot.MainHand, mainId, 0, 0, 0, 0, false);
            character->DrawData.LoadWeapon(DrawDataContainer.WeaponSlot.OffHand, offId, 0, 0, 0, 0, false);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Writing weapons before the draw: LoadWeapon failed.");
        }

        ref var main = ref character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand);
        if (main.ModelId.Id != mainId.Id)
            main.ModelId = mainId;
        ref var off = ref character->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand);
        if (off.ModelId.Id != offId.Id)
            off.ModelId = offId;
    }

    private void LoadPendingWeapons(BattleChara* chara, PendingSpawn pending)
    {
        if (!pending.LoadWeapons) return;

        try
        {
            var character = (Character*)chara;

            // Both hands must be loaded together for the weapon system to initialize
            var mh = pending.MainHandWeapon;
            var oh = pending.OffHandWeapon;
            var mhId = *(WeaponModelId*)&mh;
            var ohId = *(WeaponModelId*)&oh;

            character->DrawData.LoadWeapon(DrawDataContainer.WeaponSlot.MainHand, mhId, 0, 0, 0, 0, false);
            character->DrawData.LoadWeapon(DrawDataContainer.WeaponSlot.OffHand, ohId, 0, 0, 0, 0, false);

            log.Info(
                $"[SpawnDbg] Loaded appearance weapons for '{pending.Npc.Name}': " +
                $"MH={mhId.Id}/{mhId.Type}/{mhId.Variant}, " +
                $"OH={ohId.Id}/{ohId.Type}/{ohId.Variant}");
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to load weapons for '{pending.Npc.Name}'.");
        }
    }

    private BNpcAppearanceData? ResolveBNpcAppearance(uint bNpcBaseId)
    {
        var row = dataManager.GetExcelSheet<BNpcBase>().GetRowOrDefault(bNpcBaseId);
        if (row is not { } bNpc)
        {
            log.Warning($"[SpawnDbg] BNpcBase {bNpcBaseId} was unavailable for appearance resolution.");
            return null;
        }

        var model = dataManager.GetExcelSheet<ModelChara>().GetRowOrDefault(bNpc.ModelChara.RowId);
        var modelType = model?.Type ?? (byte)0;
        var customizeRow = bNpc.BNpcCustomize.ValueNullable;
        var equipRow = bNpc.NpcEquip.ValueNullable;
        byte[]? customize = null;
        ulong[]? equipment = null;
        ulong mainHand = 0;
        ulong offHand = 0;

        // Human and DemiHuman BNpcs use both linked sheets as part of their appearance identity.
        // Monsters encode their variation in ModelChara and normally do not have these payloads.
        if (modelType is 1 or 2 && customizeRow is { } sourceCustomize)
        {
            customize =
            [
                (byte)sourceCustomize.Race.RowId, (byte)sourceCustomize.Gender,
                sourceCustomize.BodyType, sourceCustomize.Height,
                (byte)sourceCustomize.Tribe.RowId, sourceCustomize.Face,
                sourceCustomize.HairStyle, sourceCustomize.HairHighlight,
                sourceCustomize.SkinColor, sourceCustomize.EyeHeterochromia,
                sourceCustomize.HairColor, sourceCustomize.HairHighlightColor,
                sourceCustomize.FacialFeature, sourceCustomize.FacialFeatureColor,
                sourceCustomize.Eyebrows, sourceCustomize.EyeColor,
                sourceCustomize.EyeShape, sourceCustomize.Nose, sourceCustomize.Jaw,
                sourceCustomize.Mouth, sourceCustomize.LipColor, sourceCustomize.BustOrTone1,
                sourceCustomize.ExtraFeature1, sourceCustomize.ExtraFeature2OrBust,
                sourceCustomize.FacePaint, sourceCustomize.FacePaintColor,
            ];
        }

        if (modelType is 1 or 2 && equipRow is { } sourceEquip)
        {
            equipment =
            [
                PackArmor(sourceEquip.ModelHead, sourceEquip.DyeHead.RowId, sourceEquip.Dye2Head.RowId),
                PackArmor(sourceEquip.ModelBody, sourceEquip.DyeBody.RowId, sourceEquip.Dye2Body.RowId),
                PackArmor(sourceEquip.ModelHands, sourceEquip.DyeHands.RowId, sourceEquip.Dye2Hands.RowId),
                PackArmor(sourceEquip.ModelLegs, sourceEquip.DyeLegs.RowId, sourceEquip.Dye2Legs.RowId),
                PackArmor(sourceEquip.ModelFeet, sourceEquip.DyeFeet.RowId, sourceEquip.Dye2Feet.RowId),
                PackArmor(sourceEquip.ModelEars, sourceEquip.DyeEars.RowId, sourceEquip.Dye2Ears.RowId),
                PackArmor(sourceEquip.ModelNeck, sourceEquip.DyeNeck.RowId, sourceEquip.Dye2Neck.RowId),
                PackArmor(sourceEquip.ModelWrists, sourceEquip.DyeWrists.RowId, sourceEquip.Dye2Wrists.RowId),
                PackArmor(sourceEquip.ModelRightRing, sourceEquip.DyeRightRing.RowId, sourceEquip.Dye2RightRing.RowId),
                PackArmor(sourceEquip.ModelLeftRing, sourceEquip.DyeLeftRing.RowId, sourceEquip.Dye2LeftRing.RowId),
            ];
            mainHand = PackWeapon(
                sourceEquip.ModelMainHand,
                sourceEquip.DyeMainHand.RowId,
                sourceEquip.Dye2MainHand.RowId);
            offHand = PackWeapon(
                sourceEquip.ModelOffHand,
                sourceEquip.DyeOffHand.RowId,
                sourceEquip.Dye2OffHand.RowId);
        }

        float? scale = float.IsFinite(bNpc.Scale) && bNpc.Scale > 0 ? bNpc.Scale : null;
        log.Info(
            $"[SpawnDbg] Resolved BNpcBase {bNpcBaseId}: ModelCharaId={bNpc.ModelChara.RowId}, " +
            $"Type={modelType}, BNpcCustomize={bNpc.BNpcCustomize.RowId}, NpcEquip={bNpc.NpcEquip.RowId}, " +
            $"Scale={scale?.ToString("R") ?? "none"}, Body=0x{equipment?[1] ?? 0:X}, " +
            $"MH=0x{mainHand:X}, OH=0x{offHand:X}");

        return new BNpcAppearanceData(modelType, customize, equipment, mainHand, offHand);
    }

    private static void ApplyBNpcAppearance(Character* character, BNpcAppearanceData appearance)
    {
        if (appearance.Customize is { Length: 26 } customize)
            customize.AsSpan().CopyTo(character->DrawData.CustomizeData.Data);

        if (appearance.Equipment is { Length: 10 } equipment)
        {
            var target = character->DrawData.EquipmentModelIds;
            for (var index = 0; index < target.Length && index < equipment.Length; index++)
                target[index].Value = equipment[index];
        }
    }

    /// <summary>
    /// Clone the local player's Character onto the freshly-created BattleChara so
    /// the game's humanoid pipeline is fully initialized (Mode / ClassJob / draw
    /// object / Timeline state), then overwrite customize bytes and equipment
    /// from the ENpcBase row. This is Brio's spawn pattern — the only known way
    /// to get a spawned humanoid to actually animate.
    ///
    /// Returns false if the local player isn't a valid clone source (e.g. we're
    /// between zones, in a cutscene, dead, or not logged in).
    /// </summary>
    private bool BootstrapFromENpc(Character* target, uint eNpcBaseId)
    {
        // Resolve the ENpc's authoritative ModelChara type before choosing the initialized
        // Human/DemiHuman clone path or the direct Monster model path.
        var sheet = dataManager.GetExcelSheet<Lumina.Excel.Sheets.ENpcBase>();
        if (sheet == null)
        {
            log.Error("[SpawnDbg] ENpcBase sheet not available.");
            return false;
        }
        var row = sheet.GetRowOrDefault(eNpcBaseId);
        if (row == null)
        {
            log.Error($"[SpawnDbg] ENpcBase {eNpcBaseId} not found.");
            return false;
        }
        var enpc = row.Value;
        var modelCharaId = enpc.ModelChara.RowId;
        var model = dataManager.GetExcelSheet<ModelChara>().GetRowOrDefault(modelCharaId);
        if (model == null || model.Value.Type is < 1 or > 3)
        {
            log.Error($"[SpawnDbg] ENpc {eNpcBaseId} has unsupported ModelChara {modelCharaId}.");
            return false;
        }

        if (model.Value.Type == 3)
        {
            target->ModelContainer.ModelCharaId = checked((int)modelCharaId);
            log.Info($"[SpawnDbg] ENpc {eNpcBaseId}: Monster ModelCharaId={modelCharaId}");
            return true;
        }

        // Human and DemiHuman draw objects both require a fully initialized Character/Timeline
        // container. A freshly allocated BattleChara does not have one, so use the same safe
        // player bootstrap for both before replacing its appearance.
        var localPlayer = CombatSimulator.Core.Services.ObjectTable.LocalPlayer;
        if (localPlayer == null || localPlayer.Address == nint.Zero)
        {
            log.Error("[SpawnDbg] Local player not available as clone source.");
            return false;
        }

        var source = (Character*)localPlayer.Address;

        // Sanity: make sure the source is itself a humanoid (has Race > 0 and
        // ModelChara.Type == Human). If the player is currently in a monster form —
        // say, fantasia'd or on a special mount — this would blow up.
        var sourceRace = ((byte*)&source->DrawData.CustomizeData)[0];
        if (sourceRace == 0)
        {
            log.Error($"[SpawnDbg] Local player has Race=0 (not humanoid right now). Cannot use as clone source.");
            return false;
        }

        log.Info(
            $"[SpawnDbg] Cloning initialized Character state from local player " +
            $"addr=0x{(nint)source:X}, sourceRace={sourceRace}, targetType={model.Value.Type}");

        // Step A: Full clone from player. Include ClassJob (animation timelines
        // are gated on having a valid ClassJob) and WeaponHiding (matches Brio).
        // We deliberately do NOT copy Mode — that's an Emote loop flag and we'll
        // force Mode=Normal explicitly later. We do NOT copy Position/Target/Name
        // either; those are set manually in ProcessSpawnRequest.
        const CharacterSetupContainer.CopyFlags flags =
            CharacterSetupContainer.CopyFlags.ClassJob |
            CharacterSetupContainer.CopyFlags.WeaponHiding;
        target->CharacterSetup.CopyFromCharacter(source, flags);
        log.Info($"[SpawnDbg] CopyFromCharacter(player, ClassJob|WeaponHiding) done.");

        // Apply the target model after CopyFromCharacter copied the local player's model.
        // This includes nonzero Human IDs (notably Young NPC bodies) and DemiHuman models.
        target->ModelContainer.ModelCharaId = checked((int)modelCharaId);

        // ClassJob belongs to the cloned player, not the requested DemiHuman. Keeping it makes a
        // staff-using model inherit the player's fist/sword/etc. action set. The clone has already
        // initialized the runtime containers, so clear that identity before the target appearance
        // and its real ENpc/NpcEquip weapons are applied.
        if (model.Value.Type == 2)
            target->CharacterData.ClassJob = 0;

        // Step B: Overwrite customize bytes + equipment from ENpcBase so the
        // cloned player actually looks like the requested NPC. Weapons are
        // loaded later via LoadPendingWeapons after EnableDraw.
        OverwriteCustomizeFromENpc(target, enpc, allowEquipmentStrip: model.Value.Type == 1);

        log.Info(
            $"[SpawnDbg] ENpc {eNpcBaseId}: " +
            $"{(model.Value.Type == 2 ? "DemiHuman" : "Human")} ModelCharaId={modelCharaId}");

        return true;
    }

    /// <summary>
    /// Overwrite the 26 customize bytes + 10 equipment slots from an ENpcBase row.
    /// Called after BootstrapFromENpc so the base Character already has
    /// a working humanoid pipeline from the clone.
    /// </summary>
    private void OverwriteCustomizeFromENpc(
        Character* character,
        Lumina.Excel.Sheets.ENpcBase enpc,
        bool allowEquipmentStrip)
    {
        var customizePtr = (byte*)&character->DrawData.CustomizeData;
        customizePtr[0x00] = (byte)enpc.Race.RowId;
        customizePtr[0x01] = enpc.Gender;
        // Keep BodyType from ENpcBase so child / elder / special body NPCs
        // render with their real proportions and face data. Non-adult bodies
        // lack full walk / battle-stance / emote animations, so those NPCs
        // will mostly idle — accepted in exchange for correct appearance.
        customizePtr[0x02] = enpc.BodyType;

        customizePtr[0x03] = enpc.Height;
        customizePtr[0x04] = (byte)enpc.Tribe.RowId;
        customizePtr[0x05] = enpc.Face;
        customizePtr[0x06] = enpc.HairStyle;
        customizePtr[0x07] = enpc.HairHighlight;
        customizePtr[0x08] = enpc.SkinColor;
        customizePtr[0x09] = enpc.EyeHeterochromia;
        customizePtr[0x0A] = enpc.HairColor;
        customizePtr[0x0B] = enpc.HairHighlightColor;
        customizePtr[0x0C] = enpc.FacialFeature;
        customizePtr[0x0D] = enpc.FacialFeatureColor;
        customizePtr[0x0E] = enpc.Eyebrows;
        customizePtr[0x0F] = enpc.EyeColor;
        customizePtr[0x10] = enpc.EyeShape;
        customizePtr[0x11] = enpc.Nose;
        customizePtr[0x12] = enpc.Jaw;
        customizePtr[0x13] = enpc.Mouth;
        customizePtr[0x14] = enpc.LipColor;
        customizePtr[0x15] = enpc.BustOrTone1;
        customizePtr[0x16] = enpc.ExtraFeature1;
        customizePtr[0x17] = enpc.ExtraFeature2OrBust;
        customizePtr[0x18] = enpc.FacePaint;
        customizePtr[0x19] = enpc.FacePaintColor;

        var npcEquip = enpc.NpcEquip.ValueNullable;
        var useNpcEquip = enpc.NpcEquip.RowId != 0 &&
                          npcEquip.HasValue &&
                          enpc.ModelBody == 0 &&
                          enpc.ModelLegs == 0;
        if (useNpcEquip)
        {
            var equip = npcEquip!.Value;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Head).Value =
                PackArmor(equip.ModelHead, equip.DyeHead.RowId, equip.Dye2Head.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Body).Value =
                PackArmor(equip.ModelBody, equip.DyeBody.RowId, equip.Dye2Body.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Hands).Value =
                PackArmor(equip.ModelHands, equip.DyeHands.RowId, equip.Dye2Hands.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Legs).Value =
                PackArmor(equip.ModelLegs, equip.DyeLegs.RowId, equip.Dye2Legs.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Feet).Value =
                PackArmor(equip.ModelFeet, equip.DyeFeet.RowId, equip.Dye2Feet.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Ears).Value =
                PackArmor(equip.ModelEars, equip.DyeEars.RowId, equip.Dye2Ears.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Neck).Value =
                PackArmor(equip.ModelNeck, equip.DyeNeck.RowId, equip.Dye2Neck.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Wrists).Value =
                PackArmor(equip.ModelWrists, equip.DyeWrists.RowId, equip.Dye2Wrists.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.RFinger).Value =
                PackArmor(equip.ModelRightRing, equip.DyeRightRing.RowId, equip.Dye2RightRing.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.LFinger).Value =
                PackArmor(equip.ModelLeftRing, equip.DyeLeftRing.RowId, equip.Dye2LeftRing.RowId);
        }
        else
        {
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Head).Value =
                PackArmor(enpc.ModelHead, enpc.DyeHead.RowId, enpc.Dye2Head.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Body).Value =
                PackArmor(enpc.ModelBody, enpc.DyeBody.RowId, enpc.Dye2Body.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Hands).Value =
                PackArmor(enpc.ModelHands, enpc.DyeHands.RowId, enpc.Dye2Hands.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Legs).Value =
                PackArmor(enpc.ModelLegs, enpc.DyeLegs.RowId, enpc.Dye2Legs.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Feet).Value =
                PackArmor(enpc.ModelFeet, enpc.DyeFeet.RowId, enpc.Dye2Feet.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Ears).Value =
                PackArmor(enpc.ModelEars, enpc.DyeEars.RowId, enpc.Dye2Ears.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Neck).Value =
                PackArmor(enpc.ModelNeck, enpc.DyeNeck.RowId, enpc.Dye2Neck.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Wrists).Value =
                PackArmor(enpc.ModelWrists, enpc.DyeWrists.RowId, enpc.Dye2Wrists.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.RFinger).Value =
                PackArmor(enpc.ModelRightRing, enpc.DyeRightRing.RowId, enpc.Dye2RightRing.RowId);
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.LFinger).Value =
                PackArmor(enpc.ModelLeftRing, enpc.DyeLeftRing.RowId, enpc.Dye2LeftRing.RowId);
        }

        if (allowEquipmentStrip && StripBodyLegs?.Invoke() == true)
        {
            // Model id 0 on Body/Legs is exactly what unequipping those slots in-game produces — the
            // built-in smallclothes top and bottom.
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Body).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Legs).Value = 0;
        }

        if (allowEquipmentStrip && StripAccessories?.Invoke() == true)
        {
            // Everything except body + legs. Independent of StripBodyLegs — whichever of the two
            // touches body/legs (real equipment or bare) is left alone here.
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Head).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Hands).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Feet).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Ears).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Neck).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Wrists).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.RFinger).Value = 0;
            character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.LFinger).Value = 0;
        }

        log.Info(
            $"[SpawnDbg] Overwrote customize/equipment from ENpcBase: Race={customizePtr[0]}, " +
            $"Tribe={customizePtr[4]}, Gender={customizePtr[1]}, Face={customizePtr[5]}, " +
            $"equipmentSource={(useNpcEquip ? $"NpcEquip#{enpc.NpcEquip.RowId}" : "ENpcBase")}, " +
            $"Body=0x{character->DrawData.Equipment(DrawDataContainer.EquipmentSlot.Body).Value:X}");
    }

    private static ulong PackArmor(ulong model, uint stain1, uint stain2)
        => model | ((ulong)stain1 << 24) | ((ulong)stain2 << 32);

    // The Emperor's New Fists: an invisible pugilist weapon, so a bare-handed humanoid gets a
    // weapon set the job classifier knows without anything showing in its hands.
    private const uint DefaultFistsItemId = 13775;
    private const uint PugilistJobId = 2;
    private ulong defaultFistsMain, defaultFistsOff;
    private bool defaultFistsResolved;

    private bool TryGetDefaultFists(out ulong mainHand, out ulong offHand)
    {
        if (!defaultFistsResolved)
        {
            defaultFistsResolved = true;
            try
            {
                var item = dataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>()?.GetRowOrDefault(DefaultFistsItemId);
                if (item.HasValue && item.Value.ClassJobUse.RowId == PugilistJobId && item.Value.ModelMain != 0)
                { defaultFistsMain = item.Value.ModelMain; defaultFistsOff = item.Value.ModelSub; }
                else log.Warning($"Default fist weapon: item {DefaultFistsItemId} is not a pugilist weapon in this game data; bare-handed humanoids stay bare-handed");
            }
            catch (Exception ex) { log.Warning(ex, "Default fist weapon: item lookup failed"); }
        }
        mainHand = defaultFistsMain; offHand = defaultFistsOff;
        return mainHand != 0;
    }

    private static ulong PackWeapon(ulong model, uint stain1, uint stain2)
    {
        // ENpcBase uses 0xFFFFFFFF as "defer to NpcEquip / no direct weapon". Passing it to
        // LoadWeapon produces the invalid w65535/b65535 resource paths seen in Penumbra logs.
        if (model is uint.MaxValue or ulong.MaxValue)
            return 0;
        return model | ((ulong)stain1 << 48) | ((ulong)stain2 << 56);
    }

    private static void ResolveENpcWeapons(
        Lumina.Excel.Sheets.ENpcBase enpc,
        out ulong mainHand,
        out ulong offHand)
    {
        var npcEquip = enpc.NpcEquip.ValueNullable;
        var useNpcEquip = enpc.NpcEquip.RowId != 0 &&
                          npcEquip.HasValue &&
                          enpc.ModelBody == 0 &&
                          enpc.ModelLegs == 0;
        if (useNpcEquip)
        {
            var equip = npcEquip!.Value;
            mainHand = PackWeapon(
                equip.ModelMainHand,
                equip.DyeMainHand.RowId,
                equip.Dye2MainHand.RowId);
            offHand = PackWeapon(
                equip.ModelOffHand,
                equip.DyeOffHand.RowId,
                equip.Dye2OffHand.RowId);
            return;
        }

        mainHand = PackWeapon(
            enpc.ModelMainHand,
            enpc.DyeMainHand.RowId,
            enpc.Dye2MainHand.RowId);
        offHand = PackWeapon(
            enpc.ModelOffHand,
            enpc.DyeOffHand.RowId,
            enpc.Dye2OffHand.RowId);
    }

    private string GetNpcName(NpcSpawnRequest request)
    {
        // The catalog identity describes the selected appearance. BNpcNameId is only the native
        // setup identity and may intentionally be zero for curated or ambiguous appearances.
        if (!string.IsNullOrWhiteSpace(request.DisplayName))
            return request.DisplayName;

        // Try BNpcName first (for BNpc entries)
        if (request.BNpcNameId > 0)
        {
            var nameSheet = dataManager.GetExcelSheet<BNpcName>();
            if (nameSheet != null)
            {
                var nameRow = nameSheet.GetRowOrDefault(request.BNpcNameId);
                if (nameRow != null)
                {
                    var name = nameRow.Value.Singular.ExtractText();
                    if (!string.IsNullOrEmpty(name))
                        return name;
                }
            }
        }

        // Try ENpcResident for humanoid NPCs (same RowId as ENpcBase)
        if (request.ENpcBaseId > 0)
        {
            var residentSheet = dataManager.GetExcelSheet<ENpcResident>();
            if (residentSheet != null)
            {
                var row = residentSheet.GetRowOrDefault(request.ENpcBaseId);
                if (row != null)
                {
                    var name = row.Value.Singular.ExtractText();
                    if (!string.IsNullOrEmpty(name))
                        return name;
                }
            }
        }

        if (request.BNpcBaseId > 0)
            return $"Enemy #{request.BNpcBaseId}";
        if (request.ENpcBaseId > 0)
            return $"NPC #{request.ENpcBaseId}";
        if (request.ModelCharaId > 0)
            return $"ModelChara {request.ModelCharaId}";

        return "Simulated Enemy";
    }

    // "In front" fan geometry — see CalculateSpawnPosition.
    private const float SpawnFanSeparation = 2.0f;    // metres of arc between neighbours
    private const float SpawnFanMaxHalfArc = 1.05f;   // rad (~60 deg) — past this it stops reading as "in front"
    private const float SpawnFanRankSpacing = 2.5f;   // metres between ranks once an arc is full
    private const int SpawnFanMaxRanks = 8;

    // Seed of the current surround group — see SurroundSpawnLayout.
    private int surroundSeed;

    private int alliesPlaced;

    /// <summary>An ally arrives at the player's back, in rows of seven.</summary>
    private Vector3 CalculateAllyPosition()
    {
        var player = objectTable.LocalPlayer;
        if (player == null)
            return Vector3.Zero;

        var k = alliesPlaced++;
        var angle = player.Rotation + MathF.PI + ((k % 7) - 3) * 0.45f;
        var radius = 3f + 1.5f * (k / 7 % 4);
        return player.Position + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * radius;
    }

    // Posts on the map: one per squad, the members spread about it.
    private const float SquadSpacing = 2.2f;
    private const int MapPostTries = 24;
    private readonly Dictionary<int, MapSquad> mapSquads = new();
    private int loneSquad;

    private sealed class MapSquad
    {
        public Vector3? Post;
        public int Members;
        public int Seed;
    }

    /// <summary>
    /// Where an opponent placed on the map stands: its squad's post (found once, on walkable ground
    /// away from the player), stepped aside for each further member. Null when no ground was found;
    /// that is reported once per squad.
    /// </summary>
    private Vector3? ResolveMapPosition(NpcSpawnRequest request)
    {
        var key = request.Squad != 0 ? request.Squad : --loneSquad;
        if (!mapSquads.TryGetValue(key, out var squad))
        {
            // (Squads are few; the table is cleared when everything is despawned.)
            squad = new MapSquad { Post = FindMapPost(), Seed = Random.Shared.Next() };
            mapSquads[key] = squad;
            if (squad.Post == null)
                OnSpawnError?.Invoke("No walkable ground found on the map nearby (is vnavmesh ready?).");
        }

        if (squad.Post is not { } post)
            return null;

        var member = squad.Members++;
        if (member == 0)
            return post;

        var aside = post + SurroundSpawnLayout.Offset(member - 1, SquadSpacing, squad.Seed);
        try
        {
            if (Navmesh?.NearestPointReachable(aside, 3f, 5f) is { } ground)
                return ground;
        }
        catch (Exception ex)
        {
            log.Verbose($"vnavmesh snap failed for a squad member: {ex.Message}");
        }
        return aside with { Y = post.Y };
    }

    private Vector3? FindMapPost()
    {
        var player = objectTable.LocalPlayer;
        if (player == null || Navmesh == null || !CanPlaceOnMap)
            return null;

        var radius = Math.Clamp(config.MapSpawnRadius, 20f, 200f);
        var nearest = MathF.Min(15f, 0.3f * radius);
        for (var attempt = 0; attempt < MapPostTries; attempt++)
        {
            var angle = Random.Shared.NextSingle() * MathF.Tau;
            var distance = radius * (0.35f + 0.65f * Random.Shared.NextSingle());
            var wanted = player.Position + new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle)) * distance;
            try
            {
                var ground = Navmesh.NearestPointReachable(wanted, 8f, 30f)
                             ?? Navmesh.PointOnFloor(wanted + new Vector3(0, 30f, 0), false, 8f);
                if (ground is not { } found)
                    continue;
                var off = new Vector2(found.X - wanted.X, found.Z - wanted.Z).Length();
                var fromPlayer = new Vector2(found.X - player.Position.X, found.Z - player.Position.Z).Length();
                if (off <= 10f && fromPlayer >= nearest)
                    return found;
            }
            catch (Exception ex)
            {
                log.Verbose($"vnavmesh query failed while looking for a post: {ex.Message}");
                return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Where the next virtual enemy goes. <paramref name="slot"/> is its index within the group
    /// being placed, so a batch fans out instead of stacking.
    ///
    /// "In front" used to return one single point, so every enemy of a group landed inside the last
    /// one. It now fans them across an arc centred on the player's facing: same distance, stepped
    /// sideways far enough not to interpenetrate, alternating left/right of centre so the formation
    /// stays centred on the forward axis no matter how many arrive. Once an arc is full a new rank
    /// opens further out rather than widening past the point where "in front" stops being true.
    /// Slot 0 is exactly the old position, so a single enemy is placed exactly as before.
    /// </summary>
    private Vector3 CalculateSpawnPosition(int slot, SpawnPlacement placement)
    {
        // LocalPlayer, not objectTable[0]: the latter can be null during a reset teardown and drop
        // the spawn at world origin (the likely cause of "front failing on reset"). Otherwise this
        // is the original behaviour.
        var player = objectTable.LocalPlayer;
        if (player != null)
        {
            var playerPos = player.Position;
            var distance = MathF.Max(0f, config.SpawnDistance);

            // Spawn in front of the player using the character's real in-game facing (yaw), with no
            // randomness — enemies spawn AND regenerate to the same formation.
            if (placement == SpawnPlacement.Front)
            {
                var remaining = Math.Max(0, slot);
                var radius = MathF.Max(0.5f, distance);
                // Angular step that puts SpawnFanSeparation of arc between neighbours at this
                // radius, capped so a close spawn distance can't fan enemies around behind.
                var step = MathF.Min(SpawnFanSeparation / radius, SpawnFanMaxHalfArc);

                for (var rank = 0; rank < SpawnFanMaxRanks; rank++)
                {
                    radius = MathF.Max(0.5f, distance + rank * SpawnFanRankSpacing);
                    step = MathF.Min(SpawnFanSeparation / radius, SpawnFanMaxHalfArc);
                    var capacity = 2 * (int)MathF.Floor(SpawnFanMaxHalfArc / step) + 1;
                    if (remaining < capacity) break;
                    remaining -= capacity;
                }

                // 0, +1, -1, +2, -2 ... in units of step, so the group grows outward from centre.
                var magnitude = (remaining + 1) / 2;
                var side = (remaining % 2 == 1) ? 1f : -1f;

                var yaw = player.Rotation + magnitude * side * step;
                var fwd = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                return playerPos + fwd * radius;
            }

            // Surround layout: slot 0 opens a new group, so a regenerated group scatters afresh while
            // every later slot of the same group is laid out against the same seed.
            if (slot <= 0)
                surroundSeed = Random.Shared.Next();
            return playerPos + SurroundSpawnLayout.Offset(slot, distance, surroundSeed);
        }

        return Vector3.Zero;
    }

    private float CalculateSpawnRotation(Vector3 spawnPos)
    {
        var player = objectTable[0];
        if (player != null)
        {
            var dir = player.Position - spawnPos;
            return MathF.Atan2(dir.X, dir.Z);
        }
        return 0;
    }


    public void Dispose()
    {
        DespawnAll();
    }

    private class PendingSpawn
    {
        public SimulatedNpc Npc { get; set; } = null!;
        public int FramesWaited { get; set; }
        public ulong MainHandWeapon { get; set; }
        public ulong OffHandWeapon { get; set; }
        public bool LoadWeapons { get; set; }
        /// <summary>The weapons were written into the draw data before the first draw (human-model characters).</summary>
        public bool WeaponsBeforeDraw { get; set; }
    }

    private sealed record BNpcAppearanceData(
        byte ModelType,
        byte[]? Customize,
        ulong[]? Equipment,
        ulong MainHandWeapon,
        ulong OffHandWeapon)
    {
        public bool HasWeapons => MainHandWeapon != 0 || OffHandWeapon != 0;
    }
}
