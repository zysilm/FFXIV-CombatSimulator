# Armor detachment disappearance investigation (2026-09-26)

## Evidence from the running game

The current Dalamud log records successful clone allocation and accepted Glamourer ApplyState
requests, followed by appearance synchronization timeouts at 12:06:26 and 12:06:33. The clones were
retired before their physics profiles ran. Earlier requests synchronized successfully. The old
caller had already hidden the source clothing and reported requested spawns as completed drops.

A read-only external memory probe at 12:14:24 captured the source's modded `c0201` top/legs and
clones 444/445. Those clones changed equipment from e0014/e6104 to the requested e0103/e0101, but
still rendered c1101/c1201 resources rather than the source's appearance. Thus this captured failure
is an actual customization/model mismatch, not just a false comparison of Penumbra cache prefixes.
The exact reason the third-party asynchronous redraw stopped completing was not established.

Separate code inspection found an unconditional lifetime deduplication by source/slot/paired side.
An old retained or unexpired piece blocked subsequent drops even after the player dressed again,
while KoStrip still hid the source. This is independently sufficient to cause disappearing clothing.

## Repair

- Human gear clones seed their own DrawData customization and equipment from the source's live
  Human before the second CharacterSetup pass. This avoids bootstrapping the unglamoured race and
  relying on an asynchronous race-change redraw. Their timelines run while preparing. Glamourer
  synchronization and exact rendered appearance verification remain enabled.
- Each requested piece has a Preparing / Ready / Committed / Cancelled operation. KoStrip retains
  the original outfit until the clone has synchronized, resolved required bones and loaded the kept
  model. Paired gloves/boots commit only when both pieces are ready. Simulation starts after commit.
- Allocation failure, synchronization failure, cancellation, an eight-second preparation timeout,
  reset or logout cancel uncommitted pieces without removing the source outfit. Changed source
  appearance also cancels a stale request. Failed requests release retry guards.
- Repeated clicks share a pending slot preparation. A new request after completion replaces the old
  clone for that source/slot/side, instead of being silently suppressed by its continued existence.
- Only committed slots count as physics drops. The original remains equipped until every copy for that slot is ready.

## Triggers and physical drops

Armor Detachment supports Off, On KO and On ragdoll activated. Detach Now still works with automatic triggers off.
Each selected slot drops physically. A top or lower garment remains one piece. Gloves and boots retain separate left and right copies.
Old mode settings are ignored. Holds, pull, slip and fade settings still apply.

## Allies and enemies (2026-12-13)

A piece reads the body it came off only while the object in that body's object-table slot is still the same
actor (same address and entity, with a draw object), checked every frame (`DismembermentController.FollowedSource`,
rule in `GarmentSlide.CanFollowSource`). One rule for the player, allies and enemies: held parts follow the body,
the body pose copy and the collision capsules (the ragdoll driving that body, `RagdollFor`) use it. Tearing,
generated skinning controls, Penumbra isolation and the mesh body surface stay with the player.

When the body is gone (despawned, another actor in the slot, logout) or has its outfit back, hanging pieces let
go and fall free: a rig with solver bodies unpins them, a fully held one (no solver bodies) is rebuilt as a free
rig in the controller's own simulation. Log: `GearDrop: clone idx=... lost the body it hung on; falling free`.

## Putting the outfit back (2026-12-13)

`KoStripController` remembers, per actor and committed slot, what the slot wore (item and dyes).

- Allies and enemies: always a direct draw-data write, never Glamourer (Glamourer keeps a state per actor identity
  that outlives the actor). The remembered value is the slot's draw-data value.
- The player: Glamourer `SetItem(slot, 0)` as before; the item and dyes come from the state captured before the
  strip (`GlamourStateItems`), and the item Glamourer shows afterwards is read back once. Without Glamourer: the
  direct write, as for the others.
- A combat reset (Reset and Stop; `Reset(restoreOutfits: true)`, after enemies are regenerated) and an ally's
  revive (`Forget`) write the slots back, only on an actor that is still the same live actor, and only slots that
  are still as the strip left them (the player's: Glamourer still shows the read-back item; others: the draw-data
  slot is still empty). The player's slots go back one by one with `SetItem` (Once flag); no `ApplyState`, no
  `RevertState`. Log: `KoStrip: outfit of 0x... (idx=N) put back: A slot(s), B left as changed since`.
- A zone change, a logout and unloading the plugin write nothing.

## One slot per hit (2026-12-13)

`KoStripController.StripNextOnHit` takes one slot off the player per landed attack, in an order the caller gives
(a Dev option). The first listed slot that is still worn (`HasEquipmentInSlot`), not being prepared and not already
removed (`StillRemoved`) goes through the same preparation, commit and record as any other slot, with
`SpawnGearDrop(slideOff: true)`: a top or lower garment does not wait for the body to rest, and its held segments
slide off past the feet (slip mode 4, "Slide off"), whatever Hold slip is set to. Accessories drop as usual.
An attacker's hits closer than 1.0 s apart are one attack (only its first hit counts); two slots are at least
0.4 s apart. A knockout skips slots already removed and still as left; Detach Now does not skip them.
Log: `HitStrip: slot Neck (1/3) after hit by …`.

## Validation and limits

Run `dotnet run --project Tests/GearDropLifecycle/GearDropLifecycle.csproj -c Release` to check the full slot list,
paired drops, preparation failures, actor changes, cancellation, timeout, reset and trigger timing.
The tests use mocked allocation and IPC and do not call native game functions.

`Tests/GearDropProbe` is a separate Windows read-only diagnostic using ReadProcessMemory. It does
not inject code, write game memory or call game functions. `--watch` observes the player and local
actor slots for five minutes; hexadecimal actor-address arguments inspect specific actors once.
It requires the local Dalamud development FFXIVClientStructs assembly and a running game.

The Release build succeeds with the five existing CS0618 warnings. The changed native appearance
bootstrap and end-to-end rendered result still require a reload of the newly built plugin and an
in-game repeat test; the lifecycle tests do not emulate Glamourer/Penumbra or certify that path.
