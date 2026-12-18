# Parry circle: who it threatens, and its size

Run `dotnet run --project Tests/ParryGuard/ParryGuard.csproj -c Release`.

Checks the game-free rules in `CombatSimulator/Action/TelegraphGuardRules.cs` (linked): an enemy attack aimed at
the player is the player's to guard, unchanged; one aimed at a companion is guardable by the player only while the
player stands in its area (skill area, borrowed row, melee swing cone; never a ranged/magic single-target attack),
on the same window and grace; a guard spares the player alone (the companion and everyone else in the area are
still struck, and the attack's own outcome for the companion stays a hit); stepping in or out during the grace;
multi-hit bursts; two attacks at once. Also the ring's sizes on screen (`CombatSimulator/Gui/ParryRingLayout.cs`):
the 46 px floor, the outer ring's start and shrink, strokes, outline and backing, with a table of old vs new inner
radius by camera distance. And the guard / counter reward (`CombatSimulator/Gui/ParryRewardLayout.cs`): each phase at
the mock-up times, everything gone by 0.35 s (guard) / 0.5 s (counter; only its text past 0.35 s), monotonic fades,
the multiplier scaling at ×1.5 / ×3.0 / ×4.0 (wave reach, shards, screen-edge flash and its step at ×3.0), and the
countered enemy's hitstop / camera punch scale and caps, with a table by multiplier.

These offline checks do not certify the look in game.
