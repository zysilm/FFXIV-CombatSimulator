# Archived garment splitting experiment (2026-12-07)

> Retired on 2026-12-12. The following notes describe historical behavior. Armor Detachment now drops each top and lower garment whole.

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
| Body (model slot 1) | Torso: spine, collar, both clavicles/shoulder caps, everything not below; when the chest is a piece, only the belly (`j_kosi`, `j_sebo_a`) | Chest (`j_sebo_b` subtree: chest, collar, neck, shoulder caps; 2026-12-07 later), left sleeve (`j_ude_a_l` subtree, hand included), right sleeve (`j_ude_a_r`), Tail (all `j_sk_*` chains: coat tails, hem) |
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
- then a top's torso splits along the spine into chest and belly only if **both** halves, as they would be
  drawn (sleeves that are not pieces go with the chest, a tail that is not one with the belly), pass the same
  3 % / 70 % test; otherwise the torso stays one piece;
- fewer than two pieces: the garment drops whole.

Offline on 240 vanilla garments (c0101/c0201, every 7th equipment id, `seams` run below):
120 lower garments all break (118 waist + both legs, 2 also a skirt); of 120 tops 40 break into belly + chest +
both sleeves, 9 into belly + chest, 22 into torso + both sleeves, 42 into torso + both sleeves + tail, 6 into
torso + tail, 1 drops whole. The chest split happens on 49 of 120 tops (never together with a tail: on those the
belly half fails the test). Without the chest split: 62 torso + sleeves, 42 also a tail, 6 torso + tail, 10 whole.

### Where the torso splits

Measured with `seams --chest-candidates` (tops only, production seam rule). "Paired" compares, on exactly the
tops that get a chest piece, the torso pieces' own vertices with the torso split against the same tops with the
torso whole.

| Split at | tops split | paired p95 whole → split | paired p99 whole → split | paired triangles > 25 % edge change |
| --- | --- | --- | --- | --- |
| `j_sebo_a` | 36 | 7.7 → 35.3 mm | 31.3 → 71.0 mm | 2.75 → 8.61 % |
| **`j_sebo_b`** (chosen) | **49** | 3.5 → 32.2 mm | 28.0 → 59.5 mm | 2.19 → 8.75 % |
| `j_sebo_c` | 27 | 0.0 → 49.8 mm | 20.5 → 80.2 mm | 1.51 → 9.65 % |

`j_sebo_b` splits the most tops with the lowest p95 / p99 after the split, and puts the Collar and Chest holds
(segments `j_sebo_c`, `j_sebo_b`) on the chest and Belly and Waist (`j_sebo_a`, `j_kosi`) on the belly. The split
is not free: on those tops the torso pieces' own vertices go from p95 3.5 mm to 32 mm and triangles with an edge
changed by more than 25 % from 2.2 % to 8.8 % (a horizontal seam through the middle of the torso, mostly blend).
All torso pieces of all broken tops: p95 26.8 mm / p99 50.8 mm / 6.95 % without the split, 33.5 mm / 59.7 mm /
9.40 % with it.

## Seams

Each clone collapses every bone outside its region (and every extra skeleton attached to one) to scale 0.0001 at
a seam joint, every frame, as the last pose write (`DismembermentController.IsolateGarmentRegion`). Triangles that
straddle the boundary are drawn squashed in both pieces. The collapse point decides how much of a region's own
vertices move (`GarmentBreak.SeamBone`):

- a bone of another side region: at the first bone of its own region (that shoulder / hip joint, the chest's
  mid-spine);
- a bone of the anchor, or of the region the shown one hangs from (the chest, for a sleeve, when the chest is a
  piece: `GarmentBreak.HostRegion`), seen from a sleeve, a leg or the chest: at that region's first bone (the
  shoulder / hip / mid-spine on the seam). Without the host rule a sleeve's shoulder blend collapsed to the
  mid-spine: sleeve p95 47–51 mm instead of 32 mm;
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
"clean" rule (50 %) tails were in 90 of 120 tops and 7.2 % of triangles straddled a seam. (The table is from
before the chest split. With it, all 240 garments: p95 36.6 mm, p99 64.5 mm, > 10 mm 16.2 %, > 30 mm 7.0 %,
triangles 9.4 %; 5.6 % of all triangles straddle a seam; chest p95 33.7 mm, belly / torso 33.4 mm.)

### Seams on pieces that stay on the body (2026-12-08)

A piece that hangs (torso / chest / waist with a hold) has its boundary vertices pulled toward the collapse
point, which is a joint inside the body, so its edge sinks into the body. Measured with `seams` on the anchor /
chest pieces of all broken garments (as if held): inward pull of their boundary vertices (some weight on a hidden
bone) toward the nearest body bone axis, and how much of the hidden regions' own area the clone still draws.

| Hidden bones collapse | boundary vertices | inward p50 | p95 | p99 | > 10 mm | hidden area still drawn |
| --- | --- | --- | --- | --- | --- | --- |
| at the seam joint (production) | 57,564 | 3.1 mm | 37.9 mm | 55.4 mm | 31.5 % | 1.3 % |
| same, chest + belly merged | 43,560 | 2.9 mm | 32.4 mm | 45.7 mm | 27.6 % | 1.7 % |
| each at its own joint | 57,564 | 3.1 | 36.1 | 54.0 | 31.3 % | 17.6 % |
| flat along its own length onto the seam joint | 57,564 | 0.3 | 30.3 | 47.3 | 18.9 % | 16.0 % |
| same, only the bones next to the piece | 57,564 | 0.8 | 35.7 | 53.7 | 25.6 % | 6.3 % |
| shrunk to 0.25 around its joint | 57,564 | 2.5 | 27.6 | 41.4 | 27.0 % | 32.0 % |
| shrunk to 0.5 around its joint | 57,564 | 1.8 | 18.6 | 27.8 | 18.9 % | 50.4 % |

A bone can only be moved, turned and scaled as a whole, so no collapse keeps a ring of blended vertices (an
armhole, a waistband) in place without also drawing part of the hidden region on the hanging piece: every rule
that pulls less leaves more of the torn sleeve / leg / tail visible on the body. Chosen:

- **Pieces that both stay on are not split** (`GarmentBreak.MergeHangingNeighbours`, applied when the break is
  planned, with the holds of that moment): chest and belly both held → one torso piece. That removes the
  chest / belly seam (a quarter of the hanging boundary vertices) and saves a clone. Log:
  `GearDrop: break apart — chest and belly both stay on the body; drawn as one torso piece`.
- The seam between a hanging piece and a torn-off one keeps the seam-joint collapse. The flat-along-the-bone
  collapse halves the share of boundary vertices pulled more than 10 mm but leaves 16 % of the torn regions drawn
  as flattened rings at the seam; not adopted.

## Behaviour

- Until the pieces are released they sit exactly where the garment was (live mirror of the body), so the
  garment looks whole; KoStrip commits the slot only when every region's clone is ready (one failed region
  cancels all and keeps the outfit, as for paired gloves).
- Garments always come off half off, hanging on the body ([REAL_ATTACHMENT.md](REAL_ATTACHMENT.md); the
  "Body / Legs" choice was removed 2026-12-07). Only the anchor region (torso / waist) and the chest can stay
  hanging, each pinned by the ticked holds of its own segments: with the chest a piece, Collar, Chest and Upper
  arm (shoulder caps) hold the chest, Belly and Waist the belly; without it all of them hold the torso. A
  forearm, thigh or shin hold counts only while that sleeve / leg is not a piece of its own (a sleeve that is not
  a piece goes with the chest). A held piece waits on the body until the body has come to rest, then hangs.
- Sleeves, legs, tails and skirt panels always tear off, and so do the anchor or the chest with nothing held: they are
  released at once (no wait for the body to rest). Torn-off regions get a push away from the body (0.9 m/s
  sideways out of their own side, tails/skirt backwards along the source root's heading, +0.45 m/s up) and skip
  the handoff drag that pulls a garment back to the body, so the pieces scatter; an anchor or chest with nothing held
  slides straight off with the Pull.
- Rigs: the torso keeps the top's spine/shoulder segments (split: the chest `j_sebo_b`, `j_sebo_c` and the shoulder
  caps, the belly `j_kosi`, `j_sebo_a`), a sleeve its upper arm + forearm, a leg its thigh +
  shin, the waist its hip segment; tails/skirt ride one hip-sized body with their `j_sk_*` chains hanging from it
  (`DriveSkirtHang`). A rig of one body is allowed for regions.
- "Dropped pieces" fade, Reset, area change and clone teardown cover every region clone: each is an ordinary
  helper clone in the clone list (same lifecycle and `Core/AreaChange.cs` rules as any dropped piece).

## Budget

Helper clones live in 49 ClientObjectManager slots (200–248), 16 reserved for the player.

- The player: a garment breaks only if all its regions fit within 16 of the player's helper clones (pieces
  and separated parts together, the slot's previous pieces not counted) and the free slots. A full strip
  (head 1 + body 5 + gloves 2 + legs 4 + boots 2) is 14; a top takes at most 5 (belly, chest, two sleeves, tail).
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
never break), region classification, planning from vertex weights, seam joints (the chest split, its holds and seams included), budget arithmetic.

`COMBATSIM_PLUGIN_DIR=<plugin build output> dotnet run --project Tests/GearDropLifecycle -c Release -- seams [sqpack]`
— the tables above, from the game data (Lumina; the plugin's raw .mdl parser by reflection; never a game process);
add `--chest-candidates` for the split-bone comparison.
Build the plugin to a temporary directory, not to the hot-reloaded `bin/Release`.

## Not verified in game

Everything visual: how the seams look in motion, whether the region rigs (especially the one-body tail/skirt and
the two-body sleeves) fall convincingly, the scatter speed, the hanging torso with its sleeves gone, the frame
cost of up to 9 extra clones per actor (5 for a top, 4 for a lower garment), the horizontal chest / belly seam, and whether `TryLoadRenderedModel` finds the full model for modded gear.
