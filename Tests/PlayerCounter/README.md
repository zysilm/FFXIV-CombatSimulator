# Player guard and counter rules

Run `dotnet run --project Tests/PlayerCounter/PlayerCounter.csproj -c Release`.

Checks the game-free rules in `CombatSimulator/Combat/Action/PlayerCounterRules.cs` (linked): the guard's own timers
(`GuardTimers`: one cycle as long as the guard animation — active window, then recovery; the chain; the one
buffered press that opens the guard when the cycle ends; mashing cannot hold the guard up), the
skill in progress and its one counter (`PlayerSkillWindow`), and the counter's damage multiplier from the guard
ring's speed (`GuardRing`). Also the player's weapon draw during a fight (`CombatSimulator/Combat/Action/PlayerWeaponDraw.cs`, linked): when a guard, attack or hit draws
through the game, when only the model is brought in line, never while busy or down, and the sheathe at the end. How a counter lands (damage × N on the guarded enemy, dropped on a dead one, the
label) is checked with the hit settlement in `Tests/CombatReplay` (`PlayerHitReplay.cs`, "counter").

These offline checks do not certify the in-game feel, the animation or the damage number's look.
