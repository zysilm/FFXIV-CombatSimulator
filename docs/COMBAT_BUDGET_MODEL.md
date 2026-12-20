# Combat numbers: the budget model

Code: `CombatSimulator/Combat/Simulation/CombatBudgetModel.cs` (all numbers), `DamageCalculator.cs` beside it (applies
them). Test: `Tests/CombatBalance`.

A fight is decided in **potency per second**. Gear, job and attributes do not enter it, and level only as the gap
between enemy and player. The player's maximum HP is read only to size the numbers on screen and cancels out of every
outcome.

## One set of numbers for everyone

Damage and MP are the same for the player, allies and enemies (since 2026-11-13; what came before is at the end):

- **Damage**: a point of potency does the same damage whoever spends it,
  `CombatBudgetModel.DamagePerPotency` = the player's own rate (reference output deals the player's HP in
  11 s), times the attacker's level worth against the player's. No per-kit normalisation, no companion share, no
  per-hit cap, no Action Mode threat factor. A kit with bigger skills hits harder, from either side.
  Reference output is 330 potency/s in Action Mode and 110 in classic play, so the time to kill is the same in both.
- **MP**: a skill costs everyone the same share of their own pool as it costs the player of theirs
  (`EnemySkillMpCost` = price / 10 000 of the pool), allies included.
- **Critical and direct hits** are normalised: they change the spread, not the average.
- **Tier = HP, and a Boss hits twice as hard**: an enemy's tier is how long the player needs to kill it
  (Weak 4 s, Normal 10 s, about the player's HP, Strong 20, Elite 35, Boss 90): HP = player max HP × seconds / 11,
  halved for ranged and caster enemies. Below Boss the tier does not change how hard an enemy hits. An **enemy** in the
  Boss tier deals `CombatBudgetModel.BossDamageFactor` = 2 times the damage, on every hit: it is applied once, in
  `DamageCalculator.Deal`, from the attacker's `SimulatedEntityState.Tier`, so auto-attacks, skills,
  extra targets and ranged/deferred hits are all covered. Its skills, cadence, HP and the guard/counter
  rules are unchanged. An ally (`IsCompanion`) in the Boss tier and the player are never doubled. The tier reaches the
  state on every spawn path: `NpcSpawner` (War Generator, profiles, quest and duty rosters, whose bosses
  `QuestProfiles` forces to Boss) and `NpcSelector` (map enemies), both through `EnemyStrength.ResolveTier`.
- **Human enemies have less HP**: a Boss has 3x / 2x / 1x the player's HP with 1 / 2 / 3+ opponents in the fight. A
  human enemy uses a whole job kit and attacks too often to guard through a long fight. `HumanEnemyMaxHp`: a Boss
  follows `HumanBossHpShare` (ranged too), Strong and Elite are capped at the player's HP, Weak and Normal are
  unchanged. Damage, cadence, monsters and allies are unchanged.

Measured with `Tests/CombatBalance` (classic play, 180 000 HP player): a Normal enemy fighting with the
player's own weaponskill is an even duel (the player wins with 24% HP left; two of them win every time);
a Boss with that kit kills the player in 3 s (7 s before the Boss factor). A Boss hit is 2n or 2n + 1 of
the identical Normal hit n (the doubling is exact before the floor). An enemy with a full job kit (big skills on
cooldowns) deals 152% of the player's HP per 10 s if unanswered (305% as a Boss), an auto-attack-only one 26%. In
Action Mode the player's potency is worth a third (they swing every 0.4 s), and so is everyone's: 58% and 12%.

## Strength and level

- **Strength** (dropdown, default Auto): Auto reads the rank in the enemy's own data row
  (`BNpcBase.Rank`: 0 Normal, 1 Strong, 2 Boss, others Elite); townspeople, players and bare models are
  Normal. The other choices force one tier for every enemy.
- **Level** (slider, default "My level"): only the gap to the player's level matters, and it counts as
  levels do in the game. Each level has a worth (`CombatBudgetModel.LevelWorth`, the HP a typically
  equipped character of that level has: 150 at level 1, 4 500 at 50, 160 000 at 100; above 100, levels only the
  simulator has, it doubles every 50 up to level 200); the enemy's HP and
  its damage are both multiplied by its level's worth over the player's. Five levels above is roughly
  1.4x, ten levels 2-3x, and a level 100 enemy against a level 15 character has about 280 times the HP
  and kills in one hit, with no cap. Equal levels give 1 at any level, so a naked level 15 character
  and a geared level 100 one still have the same fight against an enemy of their own level. The level
  also limits which skills the enemy's kit has.
- There is no HP multiplier; strength and level cover it.
- Both options (`EnemyStrength`, `EnemyLevel`; default 0: Auto, my level) apply to every enemy, a recipe's included.

## Verification

`dotnet run --project Tests/CombatBalance -c Release` plays whole fights through the production
`DamageCalculator`, `CombatBudgetModel` and `VirtualActionModel`, and checks: the same fight whatever the player's max
HP; the same damage for the same potency from the player, an ally and an enemy; every tier's time to kill in both
modes; the Boss factor on every kind of hit and on no one else; mirror duels against one, two and a Boss; level gaps;
and that allies help.

## How it came to this

**The first model** derived damage from the character's attributes, level and gear, with a level table that was
never actually read (a 7-point linear fallback) and one attack coefficient for all levels. A naked level 15
Blue Mage did 2 damage per basic attack to a level 1 enemy and died in a few hits. Tuning it meant tuning
three coupled things (level, attributes, HP formula) per character. `CombatStatProvider`, `NpcHpCalculator` and every
attribute on `SimulatedEntityState` went with it.

**The second model** introduced potency per second, and a damage budget per tier. A tier was a contract on both sides:

| Tier   | Seconds to kill | HP an unavoided fight costs (classic) |
|--------|-----------------|----------------------------------------|
| Weak   | 4               | 5%                                     |
| Normal | 10              | 20%                                    |
| Strong | 20              | 50%                                    |
| Elite  | 35              | 85%                                    |
| Boss   | 90              | 250%                                   |

- **Player damage** and **enemy HP** were as they are now.
- **Enemy damage** = potency × tier cost / (seconds to kill × the kit's own output) × target max HP. The
  kit's output was found by playing the kit out with the AI's rules (animation lock, cooldowns, casts, MP),
  so a monster with one auto-attack and a job enemy with ten skills cost the same HP for the same tier,
  and a big skill still hit harder than an auto-attack. Skills gated behind an HP threshold were left out
  of the measurement, so phase skills were real escalation. One hit never exceeded 35% of HP (50% for a boss).
- **Action Mode** doubled enemy damage, because hits can be guarded there.
- **Companions** dealt half the player's reference output whatever their kit.

It kept every fight on budget (six kinds of kit within 96–124%), but the same skill did different damage depending on
who used it. The current model gives that budget up for one rule that holds for everyone.
