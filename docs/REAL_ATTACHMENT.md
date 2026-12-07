# Half off, hanging on the body

Body and legs garments always come off this way (2026-12-07: the **Body / Legs** choice and its
**Drop when the body settles** were removed). Ragdoll tab → **Armor Detachment**: with Body or Legs ticked,
**Tick all / Untick all**, the **Top stays on at** / **Trousers / skirt stay on at** tables and **Pull** are
always shown. Nothing ticked = the garment slides straight off.

## Runtime

Source: `Animation/Attachment/GarmentTether.cs` and `ApplyGarmentTether` / `DriveGarmentTetherPins`
in `Animation/DismembermentController.cs`.

The garment is a limp box chain (see `GarmentFlatten`), with three particulars:

- **Pinned segments stay on the body.** The user ticks any number of holds: for a top Collar, Chest,
  Belly, Waist and each upper arm and forearm; for a lower garment Waist and each thigh and shin.
  Stored as bit sums in `KoStripTopHolds` / `KoStripLowerHolds`. Each frame those boxes are re-placed on the
  live body bone with the velocity that carries them there (bounded, so a teleport cannot launch them). A
  garment with a held segment waits on the body (live pose) until the body has come to rest, then hangs.
- **Optional: the retained part is drawn exactly as worn** (2026-12-08; checkbox **Held parts follow the body
  exactly** under the hold tables, `KoStripMirrorHeldParts`, default off; off is the behaviour before it: only the
  pinned rig segments follow the body). The rig drives one bone per segment; with the option every other
  bone of the clone whose nearest rig segment up the chain is pinned (breasts, mod soft-tissue bones, collar and
  spine helpers, skirt bones under a pinned waist) and every extra skeleton attached under one takes the body's
  live model-space pose each frame, converted through the two skeleton roots (position, rotation, scale)
  (`MirrorPinnedSegments`). It runs in the final-pose pass (`OnFinalPoseModifiers`, after the body's ragdoll and
  every other writer); Break apart's region collapse is re-applied after it. Before this those bones kept the
  frozen release pose. Weapon / holster attach bones (`n_buki_*`) are never copied, and a Break apart piece copies
  only bones of its own region. In game it did not stop the clipping the user saw (with Break apart a likely
  cause is the seam collapse toward the spine / shoulder joints), hence optional. Free segments are unchanged; the
  pinned rig bodies they hang from are placed on the same live bones, so the seam stays closed (a one-frame
  difference is possible while the body moves fast: the pins are placed in the earlier render pass). Log, once
  per clone: `GearDrop: clone idx=… slot=1 [region] hangs on the body: N bone(s) mirrored from the body's live
  pose (pinned segments: …)`.
- **The rest is pulled down.** When the rig is created every free segment gets a velocity toward the
  feet plus a lift off the body, on whichever side of the body faces up, scaled by its distance from the
  pinned part and by **Pull** (None, Gentle, Normal, Strong). The joints open fully (2.9 rad) with no worn-shape hold, so the free part folds back over
  the pinned part: chest, shoulders and sleeves over the hips; waist and thighs past the knees.
- **Nothing held: it slides straight off.** No wait for the body to rest: the garment is released the moment
  it comes off, every segment with the same pull (the nominal distance) and the joints open.
- **No pre-slide, no handoff drag, no auto-recycle while hanging.** The pinned part must not jump at handoff,
  the free part is being pulled away from the body, and a garment hanging on the body is not a dropped piece.

Free segments start without corpse contacts and gain them once they have left the body and collapsed
flat, exactly as a dropped top does.

Migration (`MigrateArmorDetachmentGarmentHolds`, one-shot flag `ArmorDetachmentGarmentHoldsMigrated20261207`):
a saved Body / Legs other than Half off (the old preset 1, or 0/2/3) had dropped the whole garment, so both
hold sets become empty (slides straight off); a saved Half off (5, or the old 4) keeps its holds. New installs
keep the default holds (top: Waist, Collar, both arms; lower: none).

## Limits

Segments still around a body segment keep their worn volume and do not collide with the corpse, so a
free part that comes to rest around the pelvis or the shins stays tubular and can overlap the body.
The pull speeds (`PullSpeed`, `LiftSpeed`) are untuned in game.

## Previous implementation

The whole-garment slide (`DismembermentController.RealAttachment.cs`, `WholeGarmentSlide`,
`WaistRetentionMotion`, config `KoStripTopSlideDistance` / `KoStripLowerSlideDistance`) is still in
the source but not selected (`StayOnBodyUsesTether`). Remove it once the tethered version is accepted.

## Verification

`dotnet run --project Tests/RetainedGarments -c Release` covers the pin set, the pinned pose round
trip, the lift direction for lying and upright bodies, pull bounds, and follow velocities, together
with the collapse (`GarmentFlatten`) and legacy slide cases. `Tests/GearDropLifecycle` covers the
preparation/commit detachment lifecycle. None of this certifies the in-game result.
