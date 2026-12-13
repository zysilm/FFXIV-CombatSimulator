// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using AdvancedRagdoll;
using CombatSimulator.Animation;
using CombatSimulator.Integration;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace CombatSimulator.Dev;

/// <summary>Armor Detachment's "Detach armor".</summary>
public enum ArmorDetachmentTrigger
{
    Off = 0,
    /// <summary>At the knockout itself, without waiting for the ragdoll.</summary>
    OnKo = 1,
    /// <summary>The moment the body's ragdoll physics starts.</summary>
    OnRagdollActivated = 2,
}

public static class ArmorDetachmentTriggers
{
    /// <summary>
    /// The setting from the two retired switches (KoStripEnabled, KoStripOnHitEnabled; the dropdown kept them
    /// exclusive). "On each enemy hit" no longer exists: a saved choice of it becomes On ragdoll activated.
    /// </summary>
    public static ArmorDetachmentTrigger FromRetiredSwitches(bool koStripEnabled, bool koStripOnHitEnabled)
        => koStripOnHitEnabled ? ArmorDetachmentTrigger.OnRagdollActivated
            : koStripEnabled ? ArmorDetachmentTrigger.OnKo
            : ArmorDetachmentTrigger.Off;
}

/// <summary>
/// Prepare physical copies of selected equipment before removing it from the actor.
///
/// The player: per slot Glamourer's <c>SetItem(slot, itemId:0)</c> (Glamourer resolves its
/// per-slot "Nothing" item) applied WITHOUT the <c>Once</c> flag, so Glamourer retains it
/// and re-applies on redraw — a raw draw-object write alone is reverted by Glamourer's
/// equipment-update hook. If Glamourer isn't present (SetItem fails), a direct write on the
/// draw data. Allies and enemies: always the direct write, never Glamourer (Glamourer keeps a
/// state per actor identity that outlives the actor, so a later actor of the same kind would
/// come up without the piece). Either way it only touches visual/draw state, so it generates
/// no packets.
///
/// What each committed slot wore (item and dyes) is remembered per actor and put back on a
/// combat reset and when an ally is revived, for actors that are still the same live actor and
/// only where the slot is still as this controller left it.
/// </summary>
public unsafe class KoStripController : IDisposable
{
    private readonly Configuration config;
    private readonly GlamourerIpc glamourer;
    private readonly DismembermentController dismemberment;
    private readonly IPluginLog log;

    // Addresses already stripped this session — so auto-KO doesn't re-fire every frame.
    private readonly HashSet<nint> stripped = new();
    // Knocked out with "On ragdoll activated": waiting for the body's ragdoll physics to start.
    private sealed class AwaitingRagdoll
    {
        public nint Address;
        public uint ObjectIndex;
        public uint EntityId;
        public bool Other;
        public float Age;
    }
    private readonly List<AwaitingRagdoll> awaitingRagdoll = new();
    // A knocked-out body whose ragdoll has not started by then keeps its armour.
    internal const float MaxRagdollWaitSeconds = 60f;

    /// <summary>True once the death ragdoll driving the character at an address has started its physics.</summary>
    public Func<nint, bool>? RagdollPhysicsStarted { get; set; }
    private sealed class PreparedStrip
    {
        public nint Address;
        public uint ObjectIndex;
        public uint EntityId;
        public bool Other;
        public StripSlot Slot;
        public readonly List<GearDropOperation> Pieces = new();
        public float Age;
        // The player's Glamourer state from before anything was removed (null: no Glamourer).
        public string? GlamourState;
    }
    private readonly List<PreparedStrip> preparedStrips = new();

    // What a committed slot wore, so a reset or a revive can put it back.
    private sealed class RemovedSlot
    {
        public StripSlot Slot;
        // Removed through Glamourer (the player): the item and dyes its state held before, and the item
        // it shows in the slot since. Null until read back after the removal.
        public bool ViaGlamourer;
        public ulong Item;
        public byte Stain1, Stain2;
        public ulong? ItemSince;
        // Removed by a direct write (allies, enemies, the player without Glamourer): the draw data's
        // value for the slot, model and dyes.
        public ulong Model;
    }
    private sealed class RemovedOutfit
    {
        public nint Address;
        public uint ObjectIndex;
        public uint EntityId;
        public bool Other;
        public readonly List<RemovedSlot> Slots = new();
    }
    private readonly List<RemovedOutfit> removedOutfits = new();

    // Allies and enemies ("others"): which actor an address belonged to when it was judged, and whether
    // its armour can come off (a humanoid wearing real equipment). A new actor at a recycled address is
    // judged afresh and starts with a clean once-per-actor guard.
    private readonly Dictionary<nint, (uint EntityId, bool Eligible)> others = new();

    // Each dropped piece is its own physics body and its own clone actor. The player's pieces have
    // reserved clone slots; others' pieces are capped together, the oldest retired first.
    internal const int MaxOthersDroppedPieces = 16;

    public KoStripController(Configuration config, GlamourerIpc glamourer,
        DismembermentController dismemberment, IPluginLog log)
    {
        this.config = config;
        this.glamourer = glamourer;
        this.dismemberment = dismemberment;
        this.log = log;
    }

    // Unified slot table. ApiEquipSlot bytes per Glamourer.Api:
    // Head=3, Body=4, Hands=5, Legs=7, Feet=8, Ears=9, Neck=10, Wrists=11, RFinger=12, LFinger=14.
    private readonly struct StripSlot
    {
        public readonly byte ApiSlot;
        public readonly DrawDataContainer.EquipmentSlot GameSlot;
        public readonly Func<Configuration, bool> Enabled;
        public readonly int ModelSlot;
        public StripSlot(byte apiSlot, DrawDataContainer.EquipmentSlot gameSlot,
            Func<Configuration, bool> enabled, int modelSlot)
        {
            ApiSlot = apiSlot; GameSlot = gameSlot; Enabled = enabled; ModelSlot = modelSlot;
        }
    }

    private readonly struct GearDropSpec
    {
        public readonly string Bone;
        public readonly int KeepSlot;
        public readonly bool Clothing;
        public readonly string? HiddenOppositeRootBone;
        public GearDropSpec(string bone, int keepSlot, bool clothing, string? hiddenOppositeRootBone = null)
        {
            Bone = bone;
            KeepSlot = keepSlot;
            Clothing = clothing;
            HiddenOppositeRootBone = hiddenOppositeRootBone;
        }
    }

    private static readonly StripSlot[] Slots =
    {
        new(3,  DrawDataContainer.EquipmentSlot.Head,    c => c.KoStripHead,    0),
        new(4,  DrawDataContainer.EquipmentSlot.Body,    c => c.KoStripBody,    1),
        new(5,  DrawDataContainer.EquipmentSlot.Hands,   c => c.KoStripHands,   2),
        new(7,  DrawDataContainer.EquipmentSlot.Legs,    c => c.KoStripLegs,    3),
        new(8,  DrawDataContainer.EquipmentSlot.Feet,    c => c.KoStripFeet,    4),
        new(9,  DrawDataContainer.EquipmentSlot.Ears,    c => c.KoStripEars,    5),
        new(10, DrawDataContainer.EquipmentSlot.Neck,    c => c.KoStripNeck,    6),
        new(11, DrawDataContainer.EquipmentSlot.Wrists,  c => c.KoStripWrists,  7),
        new(12, DrawDataContainer.EquipmentSlot.RFinger, c => c.KoStripRFinger, 8),
        new(14, DrawDataContainer.EquipmentSlot.LFinger, c => c.KoStripLFinger, 9),
    };

    // Slots with physical drops.
    // Hands and Feet are paired equipment models, so each produces TWO clones. HiddenOppositeRootBone
    // identifies only the other arm/leg subtree to hide; the visible side keeps its complete bind pose.
    // Clothing hides baked-in skin materials.
    private static readonly Dictionary<byte, GearDropSpec[]> Droppable = new()
    {
        [3]  = new[] { new GearDropSpec("j_kao", 0, false) }, // Head / hat
        [9]  = new[] { new GearDropSpec("j_kao", 5, false) }, // Ears
        [10] = new[] { new GearDropSpec("j_kubi", 6, false) }, // Neck
        [11] = new[] { new GearDropSpec("j_te_l", 7, false) }, // Wrists
        [12] = new[] { new GearDropSpec("j_te_r", 8, false) }, // R.Finger
        [14] = new[] { new GearDropSpec("j_te_l", 9, false) }, // L.Finger
        [4]  = new[] { new GearDropSpec("j_kosi", 1, true) }, // Body / top
        [5]  = new[]
        {
            new GearDropSpec("j_te_l", 2, true, "j_ude_a_r"), // Left glove / gauntlet; hide right arm
            new GearDropSpec("j_te_r", 2, true, "j_ude_a_l"), // Right glove / gauntlet; hide left arm
        },
        [7]  = new[] { new GearDropSpec("j_asi_b_l", 3, true) }, // Legs / pants
        [8]  = new[]
        {
            new GearDropSpec("j_asi_d_l", 4, true, "j_asi_a_r"), // Left shoe / boot; hide right leg
            new GearDropSpec("j_asi_d_r", 4, true, "j_asi_a_l"), // Right shoe / boot; hide left leg
        },
    };

    /// <summary>
    /// The player was knocked out. "On KO": the selected pieces come off now, at the knockout. "On ragdoll
    /// activated": they come off the moment the body's ragdoll physics starts (<see cref="Tick"/>). Once per actor.
    /// </summary>
    public void StripOnKo(nint characterAddress)
    {
        if (config.KoStripTrigger == ArmorDetachmentTrigger.Off || characterAddress == nint.Zero) return;
        if (stripped.Contains(characterAddress)) return;
        Knocked(characterAddress, other: false);
    }

    /// <summary>
    /// An ally (<paramref name="ally"/>) or an enemy fell: with "Allies" / "Enemies" ticked, the same as
    /// the player (the player's trigger and settings). Humanoids wearing real equipment only; once per actor.
    /// </summary>
    public void StripOtherOnKo(nint characterAddress, bool ally)
    {
        if (!OthersEnabled(ally) || config.KoStripTrigger == ArmorDetachmentTrigger.Off) return;
        if (!AdmitOther(characterAddress)) return;
        if (stripped.Contains(characterAddress)) return;
        Knocked(characterAddress, other: true);
    }

    private void Knocked(nint characterAddress, bool other)
    {
        if (config.KoStripTrigger == ArmorDetachmentTrigger.OnKo)
        {
            DoStrip(characterAddress, other);
            return;
        }

        if (awaitingRagdoll.Exists(a => a.Address == characterAddress)) return;
        var gameObj = (GameObject*)characterAddress;
        awaitingRagdoll.Add(new AwaitingRagdoll
        {
            Address = characterAddress, ObjectIndex = gameObj->ObjectIndex, EntityId = gameObj->EntityId, Other = other,
        });
        log.Info($"KoStrip: 0x{characterAddress:X} (idx={gameObj->ObjectIndex}) knocked out; detaching when its ragdoll starts");
    }

    /// <summary>Strip now, ignoring the once-per-actor guard (manual test button).</summary>
    public void StripNow(nint characterAddress) => DoStrip(characterAddress, other: false, knockout: false);

    /// <summary>A knockout waits for its ragdoll, or a detachment waits for its pieces to load.</summary>
    public bool HasWork => awaitingRagdoll.Count > 0 || preparedStrips.Count > 0;

    public void Tick(float deltaTime)
    {
        TickAwaitingRagdoll(deltaTime);
        TickPreparedStrips(deltaTime);
    }

    private void TickAwaitingRagdoll(float deltaTime)
    {
        for (var i = awaitingRagdoll.Count - 1; i >= 0; i--)
        {
            var waiting = awaitingRagdoll[i];
            waiting.Age += MathF.Max(0, deltaTime);
            var player = Core.Services.ObjectTable.LocalPlayer;
            // The player's own; or the same ally/enemy still in that slot. The trigger may have been changed.
            var valid = config.KoStripTrigger == ArmorDetachmentTrigger.OnRagdollActivated && player != null &&
                        (waiting.Other
                            ? player.Address != waiting.Address &&
                              dismemberment.IsSameLiveActor(waiting.Address, waiting.ObjectIndex, waiting.EntityId)
                            : player.Address == waiting.Address);
            if (!valid || waiting.Age > MaxRagdollWaitSeconds)
            {
                awaitingRagdoll.RemoveAt(i);
                if (valid)
                    log.Info($"KoStrip: no ragdoll started for 0x{waiting.Address:X} within {MaxRagdollWaitSeconds:F0} s; armour left on");
                continue;
            }
            if (RagdollPhysicsStarted?.Invoke(waiting.Address) != true) continue;
            awaitingRagdoll.RemoveAt(i);
            DoStrip(waiting.Address, waiting.Other);
        }
    }

    /// <summary>
    /// An actor is back on its feet (a revived ally), or another actor now lives at its address: what
    /// this controller removed is put back if it is still the same live actor, and its pieces can come
    /// off again. Pieces still hanging on it let go; pieces already on the floor stay.
    /// </summary>
    public void Forget(nint characterAddress)
    {
        for (var i = preparedStrips.Count - 1; i >= 0; i--)
        {
            if (preparedStrips[i].Address != characterAddress) continue;
            foreach (var piece in preparedStrips[i].Pieces) piece.Cancel();
            preparedStrips.RemoveAt(i);
        }
        awaitingRagdoll.RemoveAll(a => a.Address == characterAddress);
        stripped.Remove(characterAddress);
        others.Remove(characterAddress);
        for (var i = removedOutfits.Count - 1; i >= 0; i--)
        {
            if (removedOutfits[i].Address != characterAddress) continue;
            RestoreOutfit(removedOutfits[i]);
            removedOutfits.RemoveAt(i);
        }
    }

    private bool OthersEnabled(bool ally) => ally ? config.KoStripAllies : config.KoStripEnemies;

    private bool AdmitOther(nint characterAddress)
    {
        if (characterAddress == nint.Zero) return false;
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == characterAddress) return false;
        var gameObj = (GameObject*)characterAddress;
        if (gameObj->DrawObject == null) return false;

        var entityId = gameObj->EntityId;
        if (others.TryGetValue(characterAddress, out var known))
        {
            if (known.EntityId == entityId) return known.Eligible;
            Forget(characterAddress); // a different actor now lives at this address
        }

        var eligible = dismemberment.CanDetachArmorFrom(characterAddress);
        others[characterAddress] = (entityId, eligible);
        if (!eligible)
            log.Info($"KoStrip: 0x{characterAddress:X} (idx={gameObj->ObjectIndex}) is not a humanoid wearing equipment; left as is");
        return eligible;
    }

    private void DoStrip(nint characterAddress, bool other, bool knockout = true)
    {
        if (characterAddress == nint.Zero) return;
        var gameObj = (GameObject*)characterAddress;
        if (gameObj->DrawObject == null) return;
        var objectIndex = gameObj->ObjectIndex;

        // Capture the full Glamourer state BEFORE we strip anything, so a dropped piece can reproduce a
        // glam hat/accessory (which leaves the real equipment id empty). null if Glamourer absent.
        // Others' pieces are cloned from what they render (DismembermentController), never from a
        // Glamourer state.
        var glamState = other ? null : glamourer.GetStateBase64((int)objectIndex);
        var accepted = false;
        foreach (var slot in Slots)
        {
            if (!slot.Enabled(config)) continue;
            // A knockout leaves alone a slot already off (one at a time on hits, StripNextOnHit) and still
            // as it was left. Detach Now still takes every selected slot.
            if (knockout && StillRemoved(characterAddress, slot, glamState))
            {
                accepted = true;
                continue;
            }
            if (other && !dismemberment.HasEquipmentInSlot(characterAddress, slot.ModelSlot)) continue;
            accepted |= PrepareSlot(characterAddress, objectIndex, slot, glamState, other);
        }

        if (accepted) stripped.Add(characterAddress);
    }

    // A slot this controller removed from this same actor that still shows what the removal left (the
    // player's: Glamourer's item for it, from the state captured just now; others: the draw-data slot empty).
    private bool StillRemoved(nint characterAddress, StripSlot slot, string? state)
    {
        var outfit = removedOutfits.Find(o => o.Address == characterAddress);
        if (outfit == null || outfit.EntityId != ((GameObject*)characterAddress)->EntityId) return false;
        var removed = outfit.Slots.Find(s => s.Slot.ApiSlot == slot.ApiSlot);
        if (removed == null) return false;
        if (!removed.ViaGlamourer) return ReadEquipmentModel(characterAddress, slot.GameSlot) == 0;
        return removed.ItemSince is not { } since ||
               !GlamourStateItems.TryRead(state, SlotName(slot), out var now, out _, out _) || now == since;
    }

    // ── One slot per hit, in a given order (the player only) ──────────────────────────────────────

    /// <summary>Hits of one attacker that follow each other this closely are one attack (the shares of a multi-hit attack).</summary>
    internal const float HitAttackGapSeconds = 1.0f;
    /// <summary>At least this long between two slots coming off on hits, whoever strikes.</summary>
    internal const float HitMinIntervalSeconds = 0.4f;
    private readonly Dictionary<uint, float> lastHitByAttacker = new();
    private float lastHitStrip = float.NegativeInfinity;

    /// <summary>
    /// A hit landed on the living player (HP taken, not guarded). With <paramref name="enabled"/>, the first
    /// slot of <paramref name="order"/> (equipment slots, <see cref="DrawDataContainer.EquipmentSlot"/> values)
    /// that is still worn, not already coming off and not already removed comes off with the usual physical
    /// drop, garments sliding off the body. At most one slot per attack: only an attacker's first hit after
    /// a pause longer than <see cref="HitAttackGapSeconds"/> counts, and only once
    /// <see cref="HitMinIntervalSeconds"/> has passed since the last slot taken this way. Slots taken here are
    /// remembered like any other (put back on reset; the knockout does not take them again).
    /// Returns the slot started, or -1.
    /// </summary>
    public int StripNextOnHit(nint playerAddress, bool enabled, IReadOnlyList<int> order,
        uint attackerId, string attackerName, float now)
    {
        if (!enabled || playerAddress == nint.Zero || order.Count == 0) return -1;
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address != playerAddress) return -1;

        // A clock that went back (a new fight) starts every count over.
        if (now < lastHitStrip) lastHitStrip = float.NegativeInfinity;
        var newAttack = !lastHitByAttacker.TryGetValue(attackerId, out var last) ||
                        now < last || now - last > HitAttackGapSeconds;
        lastHitByAttacker[attackerId] = now;
        if (!newAttack || now - lastHitStrip < HitMinIntervalSeconds) return -1;

        var gameObj = (GameObject*)playerAddress;
        if (gameObj->DrawObject == null) return -1;
        string? glamState = null;
        var stateRead = false;
        for (var position = 0; position < order.Count; position++)
        {
            var index = Array.FindIndex(Slots, s => (int)s.GameSlot == order[position]);
            if (index < 0) continue;
            var slot = Slots[index];
            if (preparedStrips.Exists(p => p.Address == playerAddress && p.Slot.ApiSlot == slot.ApiSlot)) continue;
            if (!dismemberment.HasEquipmentInSlot(playerAddress, slot.ModelSlot)) continue;
            if (!stateRead)
            {
                stateRead = true;
                glamState = glamourer.GetStateBase64((int)gameObj->ObjectIndex);
            }
            if (StillRemoved(playerAddress, slot, glamState)) continue;
            if (!PrepareSlot(playerAddress, gameObj->ObjectIndex, slot, glamState, other: false, slideOff: true))
                continue;
            lastHitStrip = now;
            log.Info($"HitStrip: slot {SlotName(slot)} ({position + 1}/{order.Count}) after hit by {attackerName}");
            return order[position];
        }
        return -1;
    }

    /// <summary>
    /// Forget tracked actors so a fresh fight re-strips. A combat reset (<paramref name="restoreOutfits"/>)
    /// first puts back what was removed, on every actor that is still the same live actor (the player,
    /// allies kept across the reset, enemies that stay). A zone change, a logout and unloading do not
    /// touch any actor.
    /// </summary>
    public void Reset(bool restoreOutfits)
    {
        foreach (var preparation in preparedStrips)
            foreach (var piece in preparation.Pieces) piece.Cancel();
        preparedStrips.Clear();
        stripped.Clear();
        awaitingRagdoll.Clear();
        others.Clear();
        lastHitByAttacker.Clear();
        lastHitStrip = float.NegativeInfinity;
        if (restoreOutfits)
            foreach (var outfit in removedOutfits) RestoreOutfit(outfit);
        removedOutfits.Clear();
    }

    private static string SlotName(StripSlot slot) => slot.GameSlot.ToString();

    private static ulong ReadEquipmentModel(nint address, DrawDataContainer.EquipmentSlot slot)
        => ((Character*)address)->DrawData.Equipment(slot).Value;

    private RemovedSlot RemovedSlotFor(PreparedStrip preparation, out bool known)
    {
        var outfit = removedOutfits.Find(o => o.Address == preparation.Address);
        if (outfit != null && (outfit.EntityId != preparation.EntityId || outfit.ObjectIndex != preparation.ObjectIndex))
        {
            removedOutfits.Remove(outfit); // another actor's record at a recycled address
            outfit = null;
        }
        if (outfit == null)
        {
            outfit = new RemovedOutfit
            {
                Address = preparation.Address, ObjectIndex = preparation.ObjectIndex,
                EntityId = preparation.EntityId, Other = preparation.Other,
            };
            removedOutfits.Add(outfit);
        }
        var slot = outfit.Slots.Find(s => s.Slot.ApiSlot == preparation.Slot.ApiSlot);
        known = slot != null;
        if (slot == null)
        {
            slot = new RemovedSlot { Slot = preparation.Slot };
            outfit.Slots.Add(slot);
        }
        return slot;
    }

    // Remove the slot from the actor and remember what it wore. A slot removed before and still as this
    // controller left it keeps its first record (the outfit, not the bare slot).
    private void RemoveSlot(PreparedStrip preparation, List<RemovedSlot> readBack)
    {
        var removed = RemovedSlotFor(preparation, out var known);
        var name = SlotName(preparation.Slot);
        // Allies and enemies never go through Glamourer: it would keep the change for that actor identity.
        if (!preparation.Other && glamourer.SetItem((int)preparation.ObjectIndex, preparation.Slot.ApiSlot, 0, persist: true))
        {
            var read = GlamourStateItems.TryRead(preparation.GlamourState, name, out var item, out var stain1, out var stain2);
            if (!(known && removed.ViaGlamourer && read && removed.ItemSince == item))
            {
                removed.ViaGlamourer = read;
                removed.Item = item; removed.Stain1 = stain1; removed.Stain2 = stain2;
                if (!read)
                    log.Warning($"KoStrip: slot {preparation.Slot.ApiSlot} item not readable from the captured state; it will not be put back on reset");
            }
            removed.ItemSince = null;
            removed.Model = 0;
            if (removed.ViaGlamourer) readBack.Add(removed);
            return;
        }

        var model = ReadEquipmentModel(preparation.Address, preparation.Slot.GameSlot);
        if (!(known && !removed.ViaGlamourer && model == 0))
        {
            removed.ViaGlamourer = false;
            removed.Model = model;
        }
        dismemberment.LoadEquipmentModel(preparation.Address, preparation.Slot.GameSlot, 0);
    }

    private void RestoreOutfit(RemovedOutfit outfit)
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        var live = player != null && (outfit.Other
            ? player.Address != outfit.Address &&
              dismemberment.IsSameLiveActor(outfit.Address, outfit.ObjectIndex, outfit.EntityId)
            : player.Address == outfit.Address && ((GameObject*)outfit.Address)->DrawObject != null);
        if (!live) return; // gone, or another actor in its place: nothing is written

        string? state = null;
        var stateRead = false;
        int restored = 0, left = 0;
        foreach (var slot in outfit.Slots)
        {
            if (slot.ViaGlamourer)
            {
                if (!stateRead)
                {
                    stateRead = true;
                    state = glamourer.GetStateBase64((int)outfit.ObjectIndex);
                }
                // Only a slot that still shows what the removal left: a piece put on since stays.
                if (slot.ItemSince is not { } since ||
                    !GlamourStateItems.TryRead(state, SlotName(slot.Slot), out var now, out _, out _) || now != since ||
                    !glamourer.SetItem((int)outfit.ObjectIndex, slot.Slot.ApiSlot, slot.Item, persist: false,
                        slot.Stain1, slot.Stain2))
                {
                    left++;
                    continue;
                }
            }
            else
            {
                if (ReadEquipmentModel(outfit.Address, slot.Slot.GameSlot) != 0)
                {
                    left++;
                    continue;
                }
                dismemberment.LoadEquipmentModel(outfit.Address, slot.Slot.GameSlot, slot.Model);
            }
            restored++;
        }
        dismemberment.ReleaseGearDropsFrom(outfit.Address);
        log.Info($"KoStrip: outfit of 0x{outfit.Address:X} (idx={outfit.ObjectIndex}) put back: {restored} slot(s), {left} left as changed since");
    }

    private bool PrepareSlot(nint characterAddress, uint objectIndex,
        StripSlot slot, string? glamourBase64, bool other, bool slideOff = false)
    {
        if (preparedStrips.Exists(p => p.Address == characterAddress && p.Slot.ApiSlot == slot.ApiSlot))
            return true;
        var preparation = new PreparedStrip
        {
            Address = characterAddress, ObjectIndex = objectIndex, Slot = slot, Other = other,
            EntityId = ((GameObject*)characterAddress)->EntityId, GlamourState = glamourBase64,
        };
        var drops = Droppable[slot.ApiSlot];
        if (other)
        {
            var retired = dismemberment.RetireOldestOthersGearPieces(MaxOthersDroppedPieces - drops.Length);
            if (retired > 0)
                log.Info($"KoStrip: others' dropped pieces at the cap ({MaxOthersDroppedPieces}); retired the oldest {retired}");
        }
        foreach (var drop in drops)
        {
            var operation = dismemberment.SpawnGearDrop(characterAddress, drop.Bone, drop.KeepSlot,
                glamourBase64, hideSkin: drop.Clothing, hiddenOppositeRootBone: drop.HiddenOppositeRootBone,
                slideOff: slideOff);
            if (operation == null)
            {
                foreach (var piece in preparation.Pieces) piece.Cancel();
                log.Warning($"KoStrip: could not prepare slot {slot.ApiSlot}; original appearance retained");
                return false;
            }
            preparation.Pieces.Add(operation);
        }
        preparedStrips.Add(preparation);
        log.Info($"KoStrip: preparing slot {slot.ApiSlot} ({drops.Length} piece(s)); waiting for rendered appearance");
        return true;
    }

    private void TickPreparedStrips(float deltaTime)
    {
        List<RemovedSlot>? readBack = null;
        var readBackIndex = 0;
        for (var i = preparedStrips.Count - 1; i >= 0; i--)
        {
            var preparation = preparedStrips[i];
            preparation.Age += MathF.Max(0, deltaTime);
            var player = Core.Services.ObjectTable.LocalPlayer;
            // The player's own; or, while the session is alive, the same ally/enemy still in that slot.
            var valid = player != null && (preparation.Other
                ? player.Address != preparation.Address &&
                  dismemberment.IsSameLiveActor(preparation.Address, preparation.ObjectIndex, preparation.EntityId)
                : player.Address == preparation.Address);
            var failed = !valid || preparation.Age > 8f || preparation.Pieces.Exists(p => p.IsCancelled);
            if (!failed && !preparation.Pieces.TrueForAll(p => p.IsReady)) continue;
            // Do not remove a different outfit if the player changed/reverted appearance while
            // the asynchronous clone was loading. The next request can capture the new outfit.
            if (!failed) failed = !preparation.Pieces.TrueForAll(dismemberment.IsGearDropSourceUnchanged);
            preparedStrips.RemoveAt(i);
            if (failed)
            {
                foreach (var piece in preparation.Pieces) piece.Cancel();
                stripped.Remove(preparation.Address);
                log.Warning($"KoStrip: slot {preparation.Slot.ApiSlot} preparation failed/cancelled; original appearance retained; retry available");
                continue;
            }
            var character = (Character*)preparation.Address;
            if (((GameObject*)character)->ObjectIndex != preparation.ObjectIndex || ((GameObject*)character)->DrawObject == null)
            {
                foreach (var piece in preparation.Pieces) piece.Cancel();
                continue;
            }
            try
            {
                RemoveSlot(preparation, readBack ??= new List<RemovedSlot>());
                readBackIndex = (int)preparation.ObjectIndex;
                foreach (var piece in preparation.Pieces) piece.Commit();
                log.Info($"KoStrip: committed slot {preparation.Slot.ApiSlot}; {preparation.Pieces.Count} physics-dropped");
            }
            catch (Exception ex)
            {
                foreach (var piece in preparation.Pieces) piece.Cancel();
                log.Warning(ex, $"KoStrip: slot {preparation.Slot.ApiSlot} commit failed");
            }
        }

        // What Glamourer shows in the slots just removed (the player's only), read once: a reset puts a
        // slot back only while it still shows this.
        if (readBack is not { Count: > 0 }) return;
        var state = glamourer.GetStateBase64(readBackIndex);
        foreach (var removed in readBack)
            if (GlamourStateItems.TryRead(state, SlotName(removed.Slot), out var since, out _, out _))
                removed.ItemSince = since;
    }

    public void Dispose() => Reset(restoreOutfits: false);
}
