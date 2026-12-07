# Garment break apart (2026-12-07)

Ragdoll tab → **Armor Detachment** → **Removed pieces** = **Break apart** (third choice after "Fall physically"
and "Just vanish"; stored as `KoStripBreakApart`, default off, so new installs still get "Fall physically"; saved
settings are not touched). Everything else on the page (trigger, slots, "Dropped pieces" fade, the "stays on at" holds)
applies as before. Allies and enemies ("Armor Detachment: Allies and Enemies") use the same setting.

A body top or lower garment that comes off breaks into regions; each region is its own helper clone that shows
only its part of the garment and is driven by its own small garment rig. Hats, gloves, boots and accessories are
unchanged (gloves and boots already come off per side).

## Regions

| Slot | Anchor region | Side regions |
| --- | --- | --- |
| Body (model slot 1) | Torso: spine, collar, both clavicles/shoulder caps, everything not below | Left sleeve (`j_ude_a_l` subtree, hand included), right sleeve (`j_ude_a_r`), Tail (all `j_sk_*` chains: coat tails, hem) |
| Legs (model slot 3) | Waist: `j_kosi` and the rest | Left leg (`j_asi_a_l` subtree), right leg (`j_asi_a_r`), Skirt (all `j_sk_*` chains) |

A bone belongs to the region of its nearest ancestor-or-self that starts a side region, else to the anchor
(`GarmentBreak.Classify`). Which regions a given garment actually has is decided from how its model's vertices
are skinned (`GarmentBreak.PlanRegions`, the model read by `FfxivMeshSource.TryLoadRenderedModel`, i.e. the
rendered file, Penumbra's included; `GarmentRegionWeights`):

- a vertex belongs to the region of its strongest bone;
- a side region is a piece of its own when it has at least 3 % of the garment's vertices **and** at least 70 % of
  its vertices are skinned ≥ 90 % inside it; otherwise it stays with the anchor (a sleeveless top's sliver on
  the upper arm, a shirt hem that is mostly blend);
- left and right sleeves (legs) are decided together: both or neither;
- fewer than two pieces: the garment drops whole.

Offline on 240 vanilla garments (c0101/c0201, every 7th equipment id, `seams` run below):
120 lower garments all break (118 waist + both legs, 2 also a skirt); of 120 tops 62 break into torso + both
sleeves, 42 also a tail, 6 into torso + tail, 10 drop whole.

## Seams

Each clone collapses every bone outside its region (and every extra skeleton attached to one) to scale 0.0001 at
a seam joint, every frame, as the last pose write (`DismembermentController.IsolateGarmentRegion`). Triangles that
straddle the boundary are drawn squashed in both pieces. The collapse point decides how much of a region's own
vertices move (`GarmentBreak.SeamBone`):

- a bone of another side region: at the first bone of its own region (that shoulder / hip joint);
- a bone of the anchor, seen from a sleeve or a leg: at that sleeve's / leg's first bone (the shoulder / hip on
  the seam);
- a bone of the anchor, seen from tails or a skirt (a ring of chain heads around the hip): at its own joint (the
  nearest chain head can be across the body; measured worse: tail p95 86.8 mm vs 68.9 mm).

Displacement of each region's own vertices in the reference pose, all 240 garments (368,609 vertices):

| Collapse point | p95 | p99 | max | > 10 mm | > 30 mm | own triangles with an edge changed > 25 % |
| --- | --- | --- | --- | --- | --- | --- |
| seam (production) | 34.2 mm | 62.3 mm | 152 mm | 14.2 % | 6.1 % | 8.3 % |
| each hidden bone at its own joint | 42.3 mm | 78.2 mm | 161 mm | 15.0 % | 7.7 % | 10.1 % |
| hidden part at its subtree root (older "hide a part" rule) | 143.5 mm | 480.8 mm | 1064 mm | 15.7 % | 10.7 % | 12.9 % |

Sleeves p95 32 mm (joint rule 65 mm, subtree rule 535 mm), legs 25 mm (49 / 190 mm); tails and skirts 64–67 mm
(they are blended into the torso / thighs by design). 5.2 % of all triangles straddle a seam. Before the 70 %
"clean" rule (50 %) tails were in 90 of 120 tops and 7.2 % of triangles straddled a seam.

## Behaviour

- Until the pieces are released they sit exactly where the garment was (live mirror of the body), so the
  garment looks whole; KoStrip commits the slot only when every region's clone is ready (one failed region
  cancels all and keeps the outfit, as for paired gloves).
- Garments always come off half off, hanging on the body ([REAL_ATTACHMENT.md](REAL_ATTACHMENT.md); the
  "Body / Legs" choice was removed 2026-12-07). Only the anchor region (torso / waist) can stay hanging, pinned
  by the ticked holds of its own segments (Waist, Belly, Chest, Collar; the shoulder caps count as Upper arm;
  a forearm, thigh or shin hold counts only while that sleeve / leg is not a piece of its own). It waits on the body until
  the body has come to rest, then hangs.
- Sleeves, legs, tails and skirt panels always tear off, and so does an anchor with nothing held: they are
  released at once (no wait for the body to rest). Torn-off regions get a push away from the body (0.9 m/s
  sideways out of their own side, tails/skirt backwards along the source root's heading, +0.45 m/s up) and skip
  the handoff drag that pulls a garment back to the body, so the pieces scatter; an anchor with nothing held
  slides straight off with the Pull.
- Rigs: the torso keeps the top's spine/shoulder segments, a sleeve its upper arm + forearm, a leg its thigh +
  shin, the waist its hip segment; tails/skirt ride one hip-sized body with their `j_sk_*` chains hanging from it
  (`DriveSkirtHang`). A rig of one body is allowed for regions.
- "Dropped pieces" fade, Reset, area change and clone teardown cover every region clone: each is an ordinary
  helper clone in the clone list (same lifecycle and `Core/AreaChange.cs` rules as any dropped piece).

## Budget

Helper clones live in 49 ClientObjectManager slots (200–248), 16 reserved for the player.

- The player: a garment breaks only if all its regions fit within 16 of the player's helper clones (pieces
  and separated parts together, the slot's previous pieces not counted) and the free slots. A full strip
  (head 1 + body 4 + gloves 2 + legs 4 + boots 2) is 13.
- Allies / enemies: only if all regions fit under the existing cap of 16 others' pieces **without** retiring
  older pieces for it; otherwise the garment drops whole (and the cap retires the oldest one piece as before).
- Short of either: the garment drops whole (a budget rule, not a second code path).

## Logs

- `KoStrip: slot 4 breaks apart on 0x… — 4 region(s) (torso, left sleeve, right sleeve, tail), 4 helper clone(s), setup N ms`
  (slot 4 = body, 7 = legs; setup covers reading the model and creating the clones).
- `KoStrip: slot 4 on 0x… drops whole — breaking it needs 4 helper clones, room for 2 (14 in use of 16, 30 free)`.
- `GearDrop: break apart — model of slot 1 could not be read (…); it drops whole`.
- Per clone: `GearDrop: clone idx=… armed (slot=1, bone=j_ude_a_l, region=left sleeve, hanging=False)`.

## Tests

`dotnet run --project Tests/GearDropLifecycle -c Release` — lifecycle with regions (one clone per region,
commit together, one failure cancels all, reset, budgets for the player and for others, paired pieces and hats
never break), region classification, planning from vertex weights, seam joints, budget arithmetic.

`COMBATSIM_PLUGIN_DIR=<plugin build output> dotnet run --project Tests/GearDropLifecycle -c Release -- seams [sqpack]`
— the table above, from the game data (Lumina; the plugin's raw .mdl parser by reflection; never a game process).
Build the plugin to a temporary directory, not to the hot-reloaded `bin/Release`.

## Not verified in game

Everything visual: how the seams look in motion, whether the region rigs (especially the one-body tail/skirt and
the two-body sleeves) fall convincingly, the scatter speed, the hanging torso with its sleeves gone, the frame
cost of up to 7 extra clones per actor, and whether `TryLoadRenderedModel` finds the full model for modded gear.
