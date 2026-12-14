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

## Activate by HP (2026-12-14)

Ragdoll tab → **Armor Detachment: Activate by HP** (below "Armor Detachment"): three dropdowns, "75% HP", "50% HP",
"25% HP", each None / Head / Body / Hands / Legs / Feet / Earrings / Necklace / Bracelets / Right ring / Left ring
(settings `ArmorDetachSlotAt75/50/25`, `DrawDataContainer.EquipmentSlot` values, -1 = None; all None by default).
The player only. It replaced a development build's per-hit slot list ("Hit strip order", then "Hit strip by HP" in
the private Dev tab); those keys are retired.

- Decision (`Dev/HitStripLines.cs`, game-free): while a fight runs, the player's HP falling from above a line to at
  or below it queues that line's piece, once per line per fight. A line counts only if HP was seen above it since
  the last re-arm, so a fight started or a revive at 30 % leaves 75 % and 50 % dormant until HP has been above them.
  Healing back above a fired line does not arm it again. Several lines crossed at once come off one at a time,
  75 → 50 → 25, at least 0.4 s apart; a piece that is not worn or already off is skipped without holding up the next.
- Re-arm: a fight start (`SimulationStarted`), a combat reset (Reset and Stop), a zone change, and a revive (the
  player alive again after being down). At KO what is still queued is dropped: the knockout belongs to the normal
  Armor Detachment, which skips slots already removed and still as left (Detach Now does not skip them).
- Driver (`Dev/ArmorDetachmentByHp.cs`, ticked after `KoStripController.Tick`, paused with it during an area
  change) reads `CombatEngine.State.PlayerState` and calls `KoStripController.SlideOffSlot`: the slot goes through
  the same preparation, commit and record as any other, with `SpawnGearDrop(slideOff: true)` (a top or lower garment
  does not wait for the body to rest; its held segments slide off past the feet, slip mode 4, whatever Hold slip is
  set to). Accessories drop as usual. Reset / Stop put the pieces back like any other.
- Independent of "Detach armor" (it works while that is Off) and of the KO slot ticks: each line names its own piece,
  as Detach Now works with the trigger Off. The Ragdoll page's "Reset All to Defaults" sets the lines to None.
- Log: `HitStrip: slot Neck at 48% HP (line 50%)` (or `… skipped: not worn or already off`), then the usual
  `KoStrip: preparing slot …` / `committed slot …`.
- Test: `Tests/HitStripLines` (`dotnet run -c Release`, 12 cases).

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

## What a piece is: by what it covers, not by its slot (2026-12-14)

A dropped piece takes its physics from what its model covers, not from the equipment slot it is worn in
(`GearCoverage`, `DismembermentController.ClassifyGear`). The visible meshes of the rendered model (enabled
attributes, skin materials left out) are read with the cloth's decoder; each triangle's area goes to the bones its
corners are skinned to, summed per body region. Kinds (`GearKind`), checked in this order:

| Kind | Rule (shares of the covered surface) | Path |
| --- | --- | --- |
| Top | chest/collar/breasts ≥ 1.5 % and belly + breasts + arms + hips/legs/skirt + hands ≥ 30 % | body-garment cloth rig, hangs and slides (old slot 1) |
| Hands | hand + fingers ≥ 10 %, with the arm ≥ 60 %, and ≥ 2 fingers (or 1 finger and ≥ 10 % arm) | one cloth piece per side (old slot 2) |
| Feet | foot + toes ≥ 10 %, hips < 5 %, both sides | one cloth piece per side (old slot 4) |
| Lower | hips + legs ≥ 35 % | lower-garment cloth rig, hangs and slides (old slot 3) |
| Hat | head ≥ 50 %, ears < 25 % of it | rigid hat (old slot 0) |
| Earrings / Necklace / Bracelets / Ring | the rest, by the region carrying most of it | rigid trinket with that trinket's proxy shape (old slots 5–9) |

A piece that covers the torso and a skirt is a Top: a dress, a coat, or a mod that puts a whole outfit in the
necklace slot (the user's "Miqo'te Armour (Necklace)": chest 24 %, skirt/legs 76 % → Top). The slot remains only to
name the model kept on the clone, its file (`ModelFileSuffix` for Penumbra isolation) and the item put back. The
paired split (left/right clones, `HiddenOppositeRootBone`) and hiding skin materials follow the kind
(`KoStripController.PiecesFor`). A model that cannot be read drops as a small rigid piece at the waist (warning).
Log: `GearDrop: coverage slot=6 -> Top anchor=j_kosi torso=… bones=[…]`, `KoStrip: preparing slot 10 as Top (1 piece(s))`.

Gloves and boots are cloth now: the per-side rig (forearm+hand, shin+foot) carries the piece and its mesh, the
hidden side's triangles removed (`KeepVisibleSide`), runs `GarmentMeshConstraints` every frame against the ground
only (no body capsules, no body surface). Bones the rig does not carry (fingers, toes, a boot shaft, helpers) get
mobility `PairedClothLimpMobility` = 0.75 (0.95 settled more but stretched edges up to 71 %; 0.75 keeps ≤ 11 %).

Offline checks (`Tests/GearDropLifecycle`, needs `COMBATSIM_PLUGIN_DIR` set to a plugin build for the MDL parser):
- `coverage-scan c0201` / `c0101`: every vanilla model of the slot against the kind the slot had. 2026-12-14: tops
  2224/2224 Top, legs 1790/1790 Lower, feet 1124/1126, gloves 1162/1164, hats 2135/2137, earrings 167/169, necklaces,
  bracelets and rings 100 %. The few others are what they cover (a "glove" model on hips and thighs → Lower, a "hat"
  on the chest → Necklace, thigh boots with no foot → Lower, an earring skinned only to the head → Hat).
- `coverage <mdl…>`: classify given files (e.g. a mod's).
- `cloth-pieces <mdl…>`: 3 s of the production cloth at rest on the ground, rigid vs cloth (bounds height, mean
  drop, worst edge stretch).
