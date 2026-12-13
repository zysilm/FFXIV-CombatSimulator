# Combat decision replay (golden files)

Run `dotnet run -c Release` from this folder: compares the output with the golden files in `golden/` and exits 1
at the first different line. `dotnet run -c Release -- --write` rewrites them (only on purpose, after a behaviour
change the user approved); `-- --write-missing` writes only the files that do not exist yet (a new scenario, recorded
from the code before the change it is to check). "Identical" means byte for byte on the same machine and runtime
(docs/PLUGIN_ARCHITECTURE.md §8.1); `golden/` is marked `-text` so git does not change its line endings.

Two levels. The function level and the three `<scenario>.txt` files were built at refactor stage B1 and cover
what the extracted pure code (`CombatSimulator/Combat/CombatantMath.cs`, `AggroModel.cs`, linked) decides, in a
loop of this harness's own. The round level (`golden/loop-*.txt`, stage B4a) runs the two REAL combat loops,
`NpcAiController` and `CombatCompanionManager` (production sources linked), over their seams
(`CombatSimulator/Combat/CombatLoopSeams.cs`) in a flat fake world (`LoopReplay.cs`); see the end of this file.

- `golden/functions.txt` — the function level of §8.1: every `CombatantMath` / `AggroModel` function on a fixed
  input table (gaps, stand points, standing gap, reach hysteresis, the settings' reach scale, auto/skill/current
  reach for both policies, MP prices, pace, speed, turn rate and turning, threat share, weights, the due check,
  "hit by someone new", draw and hold with seeded generators). Floats as raw bits; any NaN is written `NaN`
  (its payload is not fixed, see Tests/CombatMathIdentity).
- `golden/player-hits.txt` and the `player hits …` checks (`PlayerHitReplay.cs`, 2026-12-13) — the player's hits through
  the production `HitSettlement.ProcessPlayerAction` over the recording engine of `SettlementReplay.cs`: the press
  commits the swing, the hit (HP, number, flinch, spark, threat, MP on hit, deaths) lands at the contact — a blow at
  the hit-feedback delay, a shot at the ranged contact an enemy's arrow has; a target that fell meanwhile takes
  nothing (per target for an area); a striker who fell drops a blow but not a shot; the in-flight hit can be
  cancelled, scaled, labelled; a recorded fight has the same totals as with instant settlement; the counter (an
  instant hit of the skill in progress on the guarded enemy, times the guard ring's multiplier, labelled).
- `golden/<scenario>.txt` — three scenarios, each with seeds 1, 2, 3 and three time steps (1/60 s, 1/30 s, a fixed
  jittered sequence), 30 s at most:
  - `field-8v8-melee` — 8 allies (2 tanks) and the player against 8 melee enemies (two big ones), Stay down.
  - `mixed-ranged-magic` — melee, ranged and casters on both sides, enemies short of MP, range scale 1.25, skill
    rate limit 1/s.
  - `guard-body` — Warring States with retreat: the lord's body, one ally praying over it (x4 damage, an
    opening), six guards (10 m leash, x30 on the seizers, near-body bonus, x0.05 out of reach), four of eight
    enemies going for the body (x100 on its holder).

  Lines: `D` a target draw (who, old -> new target, hold-until, every candidate's weight), `R` an in-reach change
  (gap, reach, standing gap), `A` an attack (auto or skill id, damage, HP left, MP), `X` a death, `S` a snapshot of
  every fighter every 2 s (HP, MP, position, facing, current reach, standing gap, in reach, target, auto timer,
  lock, cooldowns), `end`.

Seeds as §8.1: enemy skill draws `Random(s)`, ally timers `Random(s+1)`, the aggro seed source `Random(s+2)`, the
production `DamageCalculator` with `Random(s+3)`.

What comes from production code: every distance, reach, standing, hysteresis, speed, turning, pace and MP-price
decision (`CombatantMath` with `ReachPolicy` / `MovePolicy` per side and the settings' `ReachScale`), every target
choice (`AggroModel`: weights, draw, hold, due check, hit by someone new; the situation multipliers as
`CombatCompanionManager.Aggro.cs` applies them), damage (`DamageCalculator`), MP regeneration
(`SimulatedEntityState`), threat (`EnemyMovementMath`).

What is the harness's own (a stand-in, not the plugin's loop): the frame order (threat decay, allies look then
enemies, allies act, a straight-line "crowd" step, time advances, enemies act), the action step (it follows the two
controllers' rules: random ready skill with a shared token bucket for enemies, highest priority for allies, lock
0.6 s), skills dealt as a bare potency, no casts or telegraphs, no tactics (flee, strafe, charge, melee slots), no
navigation or body blocking, no rescue, prayer or seizure progress (rules come with B5), the player stands still.

## The round level (`golden/loop-*.txt`, stage B4a)

The same three scenarios (`loop-field-8v8-melee`, `loop-mixed-ranged-magic`, `loop-guard-body`), seeds 1–3, time steps
1/60 s, 1/30 s and the jittered sequence, 30 s at most, now played by the plugin's own loops. Frame order as
`Plugin.OnFrameworkUpdate`: `CombatCompanionManager.Tick`, telegraphs land, the crowd steps, the engine's clock,
the war (seizers), `NpcAiController.Tick`. Seeds: `NpcAiController.RandomSource` Random(s),
`CombatCompanionManager.RandomSource` Random(s+1), `AggroSeedSource` Random(s+2), the `DamageCalculator` Random(s+3).
Allies join through the real `CombatCompanionManager.AdoptNpc` (HP = the player's 60000 × level factor 0.5).
Since stage B4b both loops attack through the shared step `Combat/CombatStep.cs` (each side's `ActPolicy` and its
own sink); the loop golden files were recorded by B4a from the old loops and were not re-recorded. Since stage B9
both controllers are `Combat/CombatantController.cs` (the shared turn head, reach, speed, turning and the step's
context from each fighter's policies), one per side, ticked at their old points; and the two AI state enums are one,
`Combat/CombatantAiState.cs`. The `F` line hashes a fighter's state as a number: `LoopReplay.AllyStateCode` /
`EnemyStateCode` give each state the number its side's old enum (`CompanionAiState` / `NpcAiState`) gave it, so the
files kept their bytes (the merged enum numbers them differently); a side found in a state it never had throws.

Lines: `C` a fighter's target, AI state, in-reach or life changed (with the distance to its target); `A` an attack
committed (enemy: auto or skill and target, MP before; ally: damage, HP left, MP before); `H` an enemy telegraph
landing (damage, HP left) or lapsing; `L` a combat-log entry or an engine call (victory check, captive, revive);
`V` a death animation or an emote; `S` every living fighter every 2 s (AI state, HP, MP, position, facing, in reach,
target, auto timer, lock, cooldowns, look); `F` one line a frame: a hash of every fighter's position, facing, target
id, HP, MP, lock, cast, auto timer, engage delay, in reach, look, cooldowns, AI state, targets, crowd agent (position,
velocity, speed, radius, goal) and of how many effectful seam calls of each kind (visual states, approach writes,
facing, target id, emotes, animations, crowd) the frame made; `end`.

What is faked (everything else is the production code):

- The game objects: `FlatWorld` holds a body per address (position, facing, hitbox radius, entity id, target id). The
  combatants' `BattleChara` pointers are distinct dummy values that are never dereferenced (every read and write goes
  through `ICombatWorld`). The player stands still, attacks nobody and has nothing selected.
- The crowd (`ICrowdAgents`): every agent is always on the mesh and walks straight at its goal at its speed (step
  ≤ 0.1 s), no avoidance, no floor; position and velocity are read the frame after the goal is set, as with the real
  crowd. No corpses to stand on (foot solver: 0).
- Visual states, battle stance, animations, emotes: counted; the visual state keeps only its `Kind`; an emote always
  plays, its loop is 1000 + the emote id.
- The engine (`ICombatLoopEngine`, `FakeEngine`): the real `SimulationState` and `BattleRules`; the enemies' target is
  `CombatCompanionManager.SelectEnemyTarget` (as `Plugin.cs` wires `ResolveNpcTarget`); positions as
  `CombatEngine.GetEntityPosition` reads them; action data only for the kits' MP prices; the clock advances by dt.
  No death queue, no `EngageIdleTarget` when an ally hits, no victory or executions. Taking and releasing a captive
  and reviving the player change the state as `CombatEngine` does (HP, captive flag; no emotes or movement block);
  every such call, and the raise's effect, is logged.
- Attacks (`IAttackSink`, `FakeAttacks`): an enemy's attack is a telegraph that lands 0.8 s (+ its cast time) later,
  single target, `DamageCalculator.CalculateNpcAutoAttack` with its potency, threat through the real
  `RegisterHit`; the enemy counts as busy (`isTelegraphBusy`) until then; it lapses if either side died. An ally's
  action lands at once (`CalculateNpcAutoAttack`, no splash, no arrow delay). No snapshotted cast areas (only the
  Fighting Mode cast path asks for one, and these runs are in action combat).
- The war: while the lord's body is guarded, the scripted seizers go for it, held while a retainer is within 3.5 m;
  no seizure progress, capture or result banner (`Battle/CorpseSeizure` is not run).
- `IPluginLog` drops everything (the loops' summary lines are timed by the wall clock and decide nothing), except, in
  the scenarios added at stage B5, the battle rules' `Rescue:` line (timed by the simulation clock), recorded as
  `G <frame> <text>`.
- Compile only, never run: the managers' spawning and appearance code, and with it `Core/Services.cs`,
  `Core/ClientActorSlotAllocator.cs`, `Npcs/NpcWeaponClassifier.cs`, `Resources/Sheets/HairMakeTypeSheet.cs` and the
  game's assemblies (Dalamud, FFXIVClientStructs, Lumina, from the dev hooks folder). `LoopStubs.cs` only declares two
  namespaces the controllers import; the plain types they use from the engine (`SimulatedActionResult`,
  `CombatLogType`) are linked from their own files in `Simulation/`.

Added at stage B5 (rule parts, `CombatSimulator/Battle/Rules`), recorded with `--write-missing` from the code before
the rules became parts:

- `loop-rescue` — Spring and Autumn, the player fallen: triage, raising the lord and allies, rescuers falling, the
  `Rescue:` summary.
- `loop-lord-captured` — Warring States without retreat, the lord fallen: every retainer taken captive at once (the
  captive's held emote), the enemies on the captives.
- `loop-rule-switch` — the rule switched between frames, as the window does (`ScheduledRules`, an `L ... rules` line
  at each change): Spring and Autumn, at 6 s Warring States with retreat, at 13 s retreat off, at 17 s Spring and
  Autumn, at 23 s Warring States with retreat; the parts leaving and joining the composition mid-battle.

The weights (added after stage B5, before B6): every loop scenario also writes `golden/loop-<name>.weights.txt`, the
same run with a `W <frame> <who> n <count> <candidate>:<weight bits> ...` line for every target draw, both sides, the
weights exactly as the draw is made from them (raw float bits). `loop-<name>.txt` is that run without the `W` lines,
byte for byte the file recorded before the `W` lines existed. The weights are only observed: `DrawSpy` (LoopReplay.cs)
wraps each fighter's own draw generator (`AggroState.Rng`, used only by `AggroModel.Draw` and `Hold`) in one that hands
out the same numbers and, on the first number of a draw, writes the candidate list the manager drew from
(`TargetingService.aggroDraw`, read by reflection). A small change of a weight (x30 to x30.3 on the guards' seizers)
or a part answering for one frame more or less (`BattleRuleSet.Live`) shows in the weights files although the
decisions in the loop files stay the same.

## The engine side (`golden/settlement.txt`, `outcomes.txt`, `seizure.txt`, stage B6)

Recorded with `--write-missing` before the engine's two settlement paths were merged and the battle rules' engine
hooks wired (from the old paths moved unchanged into `CombatSimulator/Simulation/HitSettlement.cs`, the banner's
words and the killer's possession as `Plugin.War.cs` and `Plugin.cs` decided them, the corpse seizure ticked as the
plugin ticked it); since B6 the same output comes from the merged settlement and the rule parts (SettlementReplay.cs).

- `settlement.txt` — seeds 1–3, 700 random events each: enemy attacks (auto-attacks and skills with and without
  action data and potency, styles, splash, snapshotted areas with and without the guarded player, the windup's
  VFX-only strike, arrows in flight, unknown or dead targets), ally attacks (with and without potency, splash,
  arrows; the critical, direct-hit and multiplier switches are still drawn and written, see below), time passing (arrows landing), the war
  switches changed, fighters revived, enemies despawned. Captives come from hostages' lethal blows and are executed
  after the wind-up. The engine is `RecordingHost`: every call the settlement makes is an `h` line with what it was
  given; it changes HP and the captive state as `CombatEngine` does and finds the targets in an area as it does, but
  runs no death queue, victory checks or effects. `e` the event, `r` the result, `s` everyone's HP, captive and
  executed marks and the damage tallies, `O` the banner's words for a loss and a win every 50 events.
- `outcomes.txt` — the banner's title and reason for every combination of the switches, battle under way, the lord
  alive or dead and executed, an ally executed, the body carried off, won or lost; then whether the killer is
  possessed, for every combination of the switches, battle under way and the lord's life.
- `seizure.txt` — `Battle/CorpseSeizure` (production) through to its end: Warring States with Retreat, the lord dead,
  the retainers at the body thinning out, six enemies (one a far sentry) walking at their goals, the body taken
  (`DISGRACED`), the grab retried until it holds; a variant switching Retreat off at 2 s and on at 3 s; a variant
  whose ragdoll is never ready (the seizing held at 95 %) and whose outcome is decided elsewhere at 6 s. `w` every
  call into the fake world, `f` the frame's progress, `O` the banner's words.

Not reached by the loop scenarios: the engine cast and snapshotted-area path (Fighting Mode), sentries and patrols,
the charge, freeing a captive (Spring and Autumn with hostages); executions, the corpse seizure and the banner are
reached by the engine side's files above (and Tests/CorpseSeizure).

2026-11-15: `seizure.txt` re-recorded for the gameplay change to the corpse seizure (rate by numbers, `Progress` 0..1):
the `f` progress values are shares now, the `War:` lines' percentages follow, and "taken" is carried off at frame 132
instead of 114 (3 seizers against 2, then 1, then 0 retainers fill at margin / 4 s instead of 1 s/s); "retreat off" is
still taken at frame 150 and "never ready" still ends ANNIHILATED. The other 18 files were unchanged.

2026-11-15: `loop-guard-body`, `loop-rescue`, `loop-rule-switch` (and their `.weights.txt`) re-recorded for the gameplay
change to where the ones raising and praying kneel (`Battle/Rules/KneelSpot.cs`, docs/WAR_GENERATOR.md "跪点"): in reach
(unchanged), they walk the last bit to a spot 0.25 m from the body and are held there as a crowd obstacle, so the kneel
emote comes 6–13 frames (about 0.1–0.4 s) later than before and everything after diverges; the other 13 files were unchanged.
`dotnet run -c Release -- --kneel-metrics` (no golden files) prints, for those three scenarios, how far from the nearest
fallen body the kneelers are while kneeling (set `KNEEL_DEBUG=1` for one line per kneel, with the distance to the player
and to every corpse). Before the change: prayer 1.3–1.8 m from the lord's body, raise 1.3–1.5 m; after: 0.25 m, except
in `loop-rule-switch` where two raises of an ally lying within 0.25 m of the lord's body, while another ally knelt at
the lord, found no spot 0.8 m clear of that kneeler and knelt where they stood (1.26 and 1.49 m), as before.

2026-11-15 (Refactoring II, stage R2-P2): `settlement.txt` re-recorded for two intended changes in `HitSettlement`; the
other 18 files were unchanged. (1) An enemy's log line names the one it hit: "→ You" only on the player, else the
target's name (before, every enemy line said "→ You"). (2) An ally's attack given without a potency went through the
full formula (critical and direct hits, the damage multiplier, the action's damage type); it now takes the action's
bare potency as an enemy's does (one set of numbers). No ally reaches that path in the plugin (every ally attack is
handed a potency of at least 1: the kits' skills, the auto-attacks), so only this harness, which hands 443 of its 680
ally events no potency, sees it. Checked in two steps: the run with only (2) (the log line kept as before) first
differs from the old file, in each seed, at an ally event with no potency and action data found (seed 1 line 6, seed 2
line 26, seed 3 line 6 of the seed), everything after following from the HP; the run with both differs from that one
only in 244 `h log DamageTaken` lines (now 134 on the player, 214 on allies, 30 on enemies that the harness's enemies
hit; none of them "You").

2026-12-06: `functions.txt`, `loop-rescue`, `loop-lord-captured` (and their `.weights.txt`) re-recorded for the gameplay
change "an enemy already in reach when it engages (or switches to) a target fights from where it stands"
(`CombatantMath.InReachOnEngage`, `NpcAiController.TryCrowdMove` with `SimulatedNpc.ReachTarget`): before, the reach
hysteresis made it walk in to its standing gap first. `functions.txt` only gains the `InReachOnEngage` lines. Each loop file
first differs at an enemy's `C` line on a new target with `in 0` before and `in 1` now (rescue: E4, a ranged enemy, at
frame 0 of seed 1, 15.6 m off; lord-captured: E2 at frame 75 on switching to A4, 3.7 m off), everything after following
from it. Outcomes: rescue seed 2 now ends at frame 830 with the allies wiped (before: the 30 s limit, 1 ally standing);
the other five runs end at the same frame with the same numbers. The other 15 files were unchanged.
