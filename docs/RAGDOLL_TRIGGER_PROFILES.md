# Ragdoll Trigger Profiles

Ragdoll tab → **Ragdoll Trigger Profiles** (header right below Ragdoll Trigger; drawn only while Penumbra is loaded and
ragdolls are on; Penumbra is checked every 3 s).

A profile keeps two things:

1. **The player's death animation**: the Penumbra mod and the option(s) that supply it, or *Vanilla*.
2. **The ragdoll trigger**: `RagdollTriggerMode`, and `RagdollActivationDelay` (rounded to 0.1 s) for a fixed delay.

## Where the death animation comes from

The plugin plays `battle/dead` on the player (`CombatEngine` → `PlayPlayerDeath(forceCombatDeath: true)`); that
animation lives in the resident file `chara/human/c0101/animation/a0001/bt_common/resident/original.pap`
(`DeathAnimationPath.Resident`). Only c0101 has this file in the game data (checked with Lumina: c0201…c1801 and the 04
bodies have none), so every race loads c0101's, and every death animation mod replaces that one path; only one wins.
The first version resolved the race's own path (c0801 for a Miqo'te female), which the game never loads: it always
looked unmodded and Save stored Vanilla (in-game, 2026-12-14).

"Now" = `DeathAnimationReader.Read` → `Penumbra.ResolveGameObjectPath(path, 0)`; Save and Update store the very snapshot the
Now line shows:
- the path itself → **Vanilla**;
- a file under `Penumbra.GetModDirectory()` → that mod folder; the mod's `meta.json` (format 4: `DefaultData` + `Groups`)
  or `default_mod.json` + `group_*.json` (format 3) are read and the option(s) whose `Files` map the path to that file are
  recorded (`PenumbraModFiles`). A multi-choice group keeps the user's current combination if it contains a supplying
  option. Files from the mod's own defaults need no option. If no option is found (an unknown group type), the mod's
  whole current choice is kept;
- anything else (another plugin's temporary mod, a swap) → *Replaced outside your mods*; such a profile only sets the trigger.

## Loading (`DeathModProfileApplier`)

Penumbra temporary mod settings on the player's collection, lock key `0x43535250` (not the armour necklace sync's key),
source `CombatSimulator`. The settings are made at once when a profile is chosen (visible in Penumbra right away), one
step a tick with 0.25 s between a change and the next resolve. Only the redraw waits until it is safe (same test as the
armour necklace sync: no area change, player drawn, not down in a simulation, no ragdoll on the player, no armour
detachment work, no piece reading the player):

1. Remove every temporary setting of ours (newest first).
2. Mod profile: if the mod folder (or name) is gone or a recorded group/option is gone → warning, only the trigger applies.
   Otherwise resolve the file, take the mod that wins it now, and set ours: enabled, the user's own options with the
   recorded groups overridden, priority = own, raised to winner + 1 if the winner is another mod at or above it.
   Resolve again; if another mod still wins, raise above it (up to 3 times), else warn.
3. Vanilla profile: while a mod wins the file, turn it off temporarily (up to 16 mods).
4. Redraw the player (`Penumbra.RedrawObject.V5`) once, only if the resolved file differs from the start.

**None** removes our temporary settings and leaves the trigger as it is. Our settings are also removed on logout and
on plugin unload (no redraw then); the chosen profile is put back at the next login / load and when Penumbra comes back.
The user's own Penumbra settings are never written.

## UI

- `Now: <mod> / <option> · <trigger>` (disabled text): what Save would keep.
- **Profile** dropdown: `None (your Penumbra settings)` + every profile, one line each (its name, see below; the one
  in use highlighted); choosing applies at once.
  The preview says `(changed)` when the current state differs from the profile in use.
- One row: **Save**, **Update**, **Delete**. Names cannot be typed: Save always uses the generated name
  `<mod> / <option> · <trigger>` (`Vanilla · <trigger>`; the trigger is the delay, `13.8 s`, for a fixed delay, else its
  short label such as `Landed`), shown in its tooltip; names already taken get ` (2)`, ` (3)`…. Update renames the
  profile to match, and older names are renamed to this form on load. Save is disabled
  when an identical profile exists (the tooltip names it). **Update** is highlighted when the profile in use differs
  from Now. **Delete** is red (the event-map button's colors) and opens a modal confirmation with the profile's name,
  a red Delete and Cancel; the profile is fixed when the popup opens, and deleting the profile in use goes
  back to None.
- After Ragdoll Trigger → "Now" keeps a delay, a hint under the delay row points at Save / Update for 10 s.
- Warnings in orange: mod not installed, option gone, another mod still wins, Penumbra did not answer.

Log lines start with `TriggerProfiles:` (chosen profile, each temporary setting, a `done` line per change with the file,
the count of our settings and whether the player was redrawn).

Tests: `Tests/RagdollTriggerProfiles` (`dotnet run -c Release`).
