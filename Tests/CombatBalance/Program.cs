using CombatSimulator.Npcs;
using CombatSimulator.Simulation;

// Offline fight simulator for the combat numbers. It drives the production DamageCalculator,
// CombatBudgetModel, VirtualActionModel and NpcBehavior kits through whole fights, with the
// player and enemy action economies the engine uses (constants below mirror CombatEngine and
// NpcAiController), and checks the outcomes against the model's contract.

static void Check(bool condition, string reason) { if (!condition) throw new Exception(reason); }

const float Dt = 1f / 60f;
const int PlayerMaxMp = 10000;
const float PlayerMpRegen = 67f;          // CombatEngine: natural regen per second
const int BasicAttackMpRestore = 300;     // CombatEngine: per landed basic attack in Action Mode
const int BasicAttackPotency = 120;       // Configuration.LightAttackPotency
const float BasicAttackInterval = 0.4f;   // Configuration.LightSwingInterval
const float ClassicAutoDelay = 2.56f;     // CombatEngine: player auto-attack
const float ClassicGcd = 2.5f;
const float AnimationLock = 0.6f;
const int EnemyMaxMp = 5000;

// --- skills, priced by the production VirtualActionModel ---
static ActionData Skill(uint id, float cast, float recast, float range, float animation = 0f)
{
    var data = new ActionData { ActionId = id, CastTime = cast, RecastTime = recast, Range = range, AnimationDuration = animation, Shape = AoeShape.Single };
    VirtualActionModel.Apply(data, BasicAttackPotency);
    return data;
}
var meleeSkill = Skill(1001, 0f, 2.5f, 3f);          // an ordinary weaponskill
var heavySkill = Skill(1002, 0f, 30f, 3f, 2.0f);     // a long, heavy strike
var spell = Skill(1003, 2.0f, 2.5f, 25f);            // a cast-time spell
var prices = new Dictionary<uint, int>
{
    [31] = 4000, [141] = 5000, [144] = 3000, [41] = 4500, [42] = 8000,   // NpcBehavior.Create kits
    [2001] = 2000, [2002] = 4000, [2003] = 6000, [2004] = 8000,          // a humanoid job kit
    [3001] = 2500, [3002] = 3500,                                        // a monster kit
};
int Price(uint action) => prices.TryGetValue(action, out var p) ? p : 0;

NpcBehavior AutoOnly() => new() { Skills = new() };
NpcBehavior JobKit() => new()
{
    Skills = new()
    {
        new NpcSkill { ActionId = 2001, Potency = 342, Cooldown = 2.5f },
        new NpcSkill { ActionId = 2002, Potency = 574, Cooldown = 15f },
        new NpcSkill { ActionId = 2003, Potency = 860, Cooldown = 30f },
        new NpcSkill { ActionId = 2004, Potency = 1200, Cooldown = 60f },
    },
};
NpcBehavior MonsterKit() => new()
{
    Skills = new()
    {
        new NpcSkill { ActionId = 3001, Potency = 180, Cooldown = 8f },
        new NpcSkill { ActionId = 3002, Potency = 300, Cooldown = 20f },
    },
};
var kits = new (string Name, Func<NpcBehavior> Make)[]
{
    ("auto-attack only", AutoOnly),
    ("basic melee", () => NpcBehavior.Create(NpcBehaviorType.BasicMelee)),
    ("basic ranged", () => NpcBehavior.Create(NpcBehaviorType.BasicRanged)),
    ("boss", () => NpcBehavior.Create(NpcBehaviorType.Boss)),
    ("humanoid job kit", JobKit),
    ("monster kit", MonsterKit),
};

// --- one fight ---
Outcome Fight(Setup setup)
{
    var random = new Random(setup.Seed);
    var calculator = new DamageCalculator(random) { IsActionMode = () => setup.ActionMode, PlayerMaxHp = () => setup.PlayerMaxHp };
    var pace = setup.ActionMode ? CombatBudgetModel.ActionModePace : 1f;

    var player = new SimulatedEntityState { IsPlayer = true, MaxHp = setup.PlayerMaxHp, CurrentHp = setup.PlayerMaxHp, MaxMp = PlayerMaxMp, CurrentMp = PlayerMaxMp };
    var enemies = new List<Enemy>();
    foreach (var (make, tier) in setup.Enemies)
    {
        var behavior = make();
        var state = new SimulatedEntityState
        {
            Tier = tier, MaxMp = EnemyMaxMp, CurrentMp = EnemyMaxMp,
            MaxHp = CombatBudgetModel.EnemyMaxHp(setup.PlayerMaxHp, tier, behavior.FightsAtRange, setup.HpMultiplier * setup.LevelFactor),
            LevelFactor = setup.LevelFactor,
        };
        state.CurrentHp = state.MaxHp;
        enemies.Add(new Enemy(behavior, state) { AutoTimer = (float)random.NextDouble() * behavior.AutoAttackDelay / pace });
    }
    var companions = new List<Enemy>();
    for (var i = 0; i < setup.Companions; i++)
    {
        var behavior = JobKit();
        var state = new SimulatedEntityState { IsCompanion = true, MaxHp = setup.PlayerMaxHp, CurrentHp = setup.PlayerMaxHp, MaxMp = PlayerMaxMp, CurrentMp = PlayerMaxMp };
        companions.Add(new Enemy(behavior, state));
    }

    var outcome = new Outcome();
    float playerMp = PlayerMaxMp, mpCarry = 0f, swing = 0f, gcd = 0f, auto = ClassicAutoDelay, busy = 0f, time = 0f;
    var pendingSkill = (ActionData?)null;

    void PlayerHit(ActionData? action, int potency)
    {
        var target = enemies.FirstOrDefault(e => e.State.IsAlive);
        if (target == null) return;
        var damage = action != null
            ? calculator.Calculate(player, target.State, action, false, setup.Crits, setup.Crits, setup.DamageMultiplier).Damage
            : calculator.CalculateNpcAutoAttack(player, target.State, potency).Damage;
        outcome.PlayerPotency += action?.Potency ?? potency;
        outcome.LargestPlayerHit = Math.Max(outcome.LargestPlayerHit, damage);
        target.State.CurrentHp = Math.Max(0, target.State.CurrentHp - damage);
        if (!target.State.IsAlive) outcome.KillTimes.Add(time);
    }

    while (time < setup.MaxSeconds)
    {
        time += Dt;

        // --- player ---
        if (setup.PlayerAttacks && player.IsAlive)
        {
            mpCarry += PlayerMpRegen * Dt;
            if (mpCarry >= 1f) { playerMp = Math.Min(PlayerMaxMp, playerMp + (int)mpCarry); mpCarry -= (int)mpCarry; }
            busy -= Dt;
            if (busy <= 0f && pendingSkill != null) { PlayerHit(pendingSkill, 0); pendingSkill = null; }
            if (setup.ActionMode)
            {
                swing -= Dt;
                if (busy <= 0f)
                {
                    var skill = setup.PlayerSkill;
                    if (skill != null && playerMp >= skill.MpCost)
                    {
                        playerMp -= skill.MpCost;
                        if (skill.CastTime > 0f) { pendingSkill = skill; busy = skill.CastTime; }
                        else { PlayerHit(skill, 0); busy = AnimationLock; }
                    }
                    else if (swing <= 0f)
                    {
                        swing = BasicAttackInterval;
                        PlayerHit(null, BasicAttackPotency);
                        playerMp = Math.Min(PlayerMaxMp, playerMp + BasicAttackMpRestore);
                    }
                }
            }
            else
            {
                auto -= Dt;
                if (auto <= 0f) { auto = ClassicAutoDelay; PlayerHit(null, 110); }
                gcd -= Dt;
                var skill = setup.PlayerSkill;
                if (gcd <= 0f && busy <= 0f && skill != null && playerMp >= skill.MpCost)
                {
                    playerMp -= skill.MpCost;
                    gcd = ClassicGcd;
                    if (skill.CastTime > 0f) { pendingSkill = skill; busy = skill.CastTime; }
                    else PlayerHit(skill, 0);
                }
            }
        }

        // --- companions: an affordable skill by cooldown, otherwise auto-attack; MP as enemies (CombatCompanionManager) ---
        foreach (var companion in companions)
        {
            var target = enemies.FirstOrDefault(e => e.State.IsAlive);
            if (target == null) break;
            companion.MpCarry += CombatBudgetModel.EnemyMpRegenPerSecond * Dt;
            if (companion.MpCarry >= 1f) { companion.State.CurrentMp = Math.Min(companion.State.MaxMp, companion.State.CurrentMp + (int)companion.MpCarry); companion.MpCarry -= (int)companion.MpCarry; }
            companion.Lock -= Dt;
            foreach (var skill in companion.Behavior.Skills) skill.CooldownRemaining -= Dt;
            companion.AutoTimer -= Dt;
            if (companion.Lock > 0f) continue;
            var ready = companion.Behavior.Skills.OrderByDescending(s => s.Priority).FirstOrDefault(s => s.CooldownRemaining <= 0f &&
                companion.State.CurrentMp >= CombatBudgetModel.EnemySkillMpCost(Price(s.ActionId), companion.State.MaxMp));
            int potency;
            if (ready != null)
            {
                potency = ready.Potency; ready.CooldownRemaining = ready.Cooldown / pace;
                companion.State.CurrentMp -= CombatBudgetModel.EnemySkillMpCost(Price(ready.ActionId), companion.State.MaxMp);
            }
            else if (companion.AutoTimer <= 0f)
            {
                potency = companion.Behavior.AutoAttackPotency; companion.AutoTimer = companion.Behavior.AutoAttackDelay / pace;
                companion.State.CurrentMp = Math.Min(companion.State.MaxMp, companion.State.CurrentMp + CombatBudgetModel.EnemyAutoAttackMpRestore);
            }
            else continue;
            companion.Lock = AnimationLock;
            var damage = calculator.CalculateNpcAutoAttack(companion.State, target.State, potency).Damage;
            target.State.CurrentHp = Math.Max(0, target.State.CurrentHp - damage);
            if (!target.State.IsAlive) outcome.KillTimes.Add(time);
        }

        // --- enemies (NpcAiController): a ready, affordable skill at random, otherwise auto-attack ---
        foreach (var enemy in enemies)
        {
            if (!enemy.State.IsAlive || !player.IsAlive) continue;
            enemy.MpCarry += CombatBudgetModel.EnemyMpRegenPerSecond * Dt;
            if (enemy.MpCarry >= 1f) { enemy.State.CurrentMp = Math.Min(EnemyMaxMp, enemy.State.CurrentMp + (int)enemy.MpCarry); enemy.MpCarry -= (int)enemy.MpCarry; }
            enemy.Lock -= Dt;
            foreach (var skill in enemy.Behavior.Skills) skill.CooldownRemaining -= Dt;

            void Land(int potency)
            {
                var damage = calculator.CalculateNpcAutoAttack(enemy.State, player, potency).Damage;
                outcome.LargestEnemyHitShare = MathF.Max(outcome.LargestEnemyHitShare, damage / (float)player.MaxHp);
                if (random.NextDouble() < setup.GuardRate) return; // guarded: no damage
                outcome.DamageTaken += damage;
                if (setup.PlayerCanDie) player.CurrentHp = Math.Max(0, player.CurrentHp - damage);
                if (!player.IsAlive) outcome.PlayerDeathTime = time;
            }

            if (enemy.Casting != null)
            {
                enemy.CastRemaining -= Dt;
                if (enemy.CastRemaining > 0f) continue;
                Land(enemy.Casting.Potency);
                enemy.Casting.CooldownRemaining = enemy.Casting.Cooldown / pace;
                enemy.Casting = null;
                enemy.Lock = AnimationLock;
                continue;
            }
            if (enemy.Lock > 0f) continue;

            var hpShare = enemy.State.CurrentHp / (float)enemy.State.MaxHp;
            var ready = enemy.Behavior.Skills.Where(s => s.CooldownRemaining <= 0f && hpShare <= s.HpThreshold &&
                enemy.State.CurrentMp >= CombatBudgetModel.EnemySkillMpCost(Price(s.ActionId), EnemyMaxMp)).ToList();
            if (ready.Count > 0)
            {
                var skill = ready[random.Next(ready.Count)];
                enemy.State.CurrentMp -= CombatBudgetModel.EnemySkillMpCost(Price(skill.ActionId), EnemyMaxMp);
                // Action Mode has no cast bar: the windup is the telegraph and the hit lands at its end.
                if (!setup.ActionMode && skill.CastTime > 0f) { enemy.Casting = skill; enemy.CastRemaining = skill.CastTime; }
                else { Land(skill.Potency); skill.CooldownRemaining = skill.Cooldown / pace; enemy.Lock = AnimationLock; }
                continue;
            }

            enemy.AutoTimer -= Dt;
            if (enemy.AutoTimer <= 0f)
            {
                enemy.AutoTimer = enemy.Behavior.AutoAttackDelay / pace;
                Land(enemy.Behavior.AutoAttackPotency);
                enemy.State.CurrentMp = Math.Min(EnemyMaxMp, enemy.State.CurrentMp + CombatBudgetModel.EnemyAutoAttackMpRestore);
                enemy.Lock = AnimationLock;
            }
        }

        if (enemies.All(e => !e.State.IsAlive) || (setup.PlayerCanDie && !player.IsAlive)) break;
    }

    outcome.Seconds = time;
    outcome.Won = enemies.All(e => !e.State.IsAlive);
    outcome.CostShare = outcome.DamageTaken / setup.PlayerMaxHp;
    return outcome;
}

Outcome Average(Setup setup, int seeds = 40)
{
    var total = new Outcome();
    var wins = 0;
    for (var seed = 1; seed <= seeds; seed++)
    {
        var o = Fight(setup with { Seed = seed });
        total.Seconds += o.Seconds / seeds;
        total.CostShare += o.CostShare / seeds;
        total.PlayerPotency += o.PlayerPotency / seeds;
        total.LargestEnemyHitShare = MathF.Max(total.LargestEnemyHitShare, o.LargestEnemyHitShare);
        total.LargestPlayerHit = Math.Max(total.LargestPlayerHit, o.LargestPlayerHit);
        total.PlayerDeathTime += (o.PlayerDeathTime > 0 ? o.PlayerDeathTime : o.Seconds) / seeds;
        if (o.Won) wins++;
    }
    total.WinRate = wins / (float)seeds;
    return total;
}

bool Within(float value, float target, float tolerance) => MathF.Abs(value - target) <= target * tolerance;
var tiers = Enum.GetValues<EnemyTier>();

var cases = new (string, Action)[]
{
    ("the player's sustained output is what the model assumes, in both play modes", () => {
        // A training dummy with endless HP: output is potency landed per second.
        foreach (var (mode, skill, label) in new (bool, ActionData?, string)[] { (true, null, "action, basic only"), (true, meleeSkill, "action, weaponskill"), (true, spell, "action, spell"), (true, heavySkill, "action, heavy strike") })
        {
            var o = Average(new Setup(180_000, mode, new[] { ((Func<NpcBehavior>)AutoOnly, EnemyTier.Boss) }) { PlayerSkill = skill, HpMultiplier = 1000f, MaxSeconds = 60f, PlayerCanDie = false });
            var output = o.PlayerPotency / o.Seconds;
            Console.WriteLine($"      {label,-22} {output,5:F0} potency/s (model {CombatBudgetModel.ActionModeOutput:F0})   skill: {skill?.Potency} potency for {skill?.MpCost} MP");
            Check(output >= CombatBudgetModel.ActionModeOutput * 0.9f && output <= CombatBudgetModel.ActionModeOutput * 1.35f, $"{label}: {output:F0} potency/s is outside what the reference allows for");
        }
        // Classic output depends on how long the fight is, because the opening MP pool is spent once.
        foreach (var seconds in new[] { 10f, 20f, 60f })
        {
            var o = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)AutoOnly, EnemyTier.Boss) }) { PlayerSkill = meleeSkill, HpMultiplier = 1000f, MaxSeconds = seconds, PlayerCanDie = false });
            Console.WriteLine($"      classic, first {seconds,2:F0} s        {o.PlayerPotency / o.Seconds,5:F0} potency/s (model {CombatBudgetModel.ClassicOutput:F0})");
        }
        var classic = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)AutoOnly, EnemyTier.Boss) }) { PlayerSkill = meleeSkill, HpMultiplier = 1000f, MaxSeconds = 20f, PlayerCanDie = false });
        Check(Within(classic.PlayerPotency / classic.Seconds, CombatBudgetModel.ClassicOutput, 0.30f), $"classic 20 s output {classic.PlayerPotency / classic.Seconds:F0}");
        Console.WriteLine("      (a bot that never misses beats the reference; classic output falls as the opening MP pool runs dry)");
    }),
    ("the fight is the same for any character: naked level 15 or best-in-slot level 100", () => {
        var reference = (Outcome?)null;
        foreach (var hp in new[] { 100, 450, 5_000, 60_000, 180_000, 300_000 })
            foreach (var mode in new[] { true, false })
            {
                if (!mode) continue;
                var o = Average(new Setup(hp, mode, new[] { ((Func<NpcBehavior>)JobKit, EnemyTier.Normal) }) { PlayerSkill = meleeSkill });
                reference ??= o;
                Console.WriteLine($"      max HP {hp,7}: killed in {o.Seconds,5:F1} s, costing {o.CostShare,5:P0} of HP, basic attack shows {120 * CombatBudgetModel.PlayerDamagePerPotency(hp, true),7:F0}");
                // Very small HP pools round every hit to whole points, so allow them more slack.
                Check(Within(o.Seconds, reference.Seconds, 0.08f) && MathF.Abs(o.CostShare - reference.CostShare) < 0.05f, $"max HP {hp} changed the fight");
            }
    }),
    ("one set of numbers: the same potency does the same damage from the player, an ally or an enemy (an enemy Boss: twice)", () => {
        foreach (var mode in new[] { false, true })
        {
            var calculator = new DamageCalculator(new Random(5)) { IsActionMode = () => mode, PlayerMaxHp = () => 180_000f };
            var dummy = new SimulatedEntityState { MaxHp = 1_000_000_000 };
            double Mean(SimulatedEntityState source)
            {
                long sum = 0;
                for (var i = 0; i < 20_000; i++) sum += calculator.CalculateNpcAutoAttack(source, dummy, 500).Damage;
                return sum / 20_000.0;
            }
            var player = Mean(new SimulatedEntityState { IsPlayer = true, MaxHp = 180_000 });
            var ally = Mean(new SimulatedEntityState { IsCompanion = true, MaxHp = 400_000 });   // a tougher ally: HP does not change its hits
            var enemy = Mean(new SimulatedEntityState { MaxHp = 1_500_000, Tier = EnemyTier.Elite });
            var boss = Mean(new SimulatedEntityState { MaxHp = 1_500_000, Tier = EnemyTier.Boss });
            var bossAlly = Mean(new SimulatedEntityState { IsCompanion = true, MaxHp = 1_500_000, Tier = EnemyTier.Boss });
            var higher = Mean(new SimulatedEntityState { MaxHp = 180_000, LevelFactor = 2f });
            Console.WriteLine($"      {(mode ? "action " : "classic")}: 500 potency hits for {player:F0} from the player, {ally:F0} from an ally, {bossAlly:F0} from a Boss-tier ally, {enemy:F0} from an elite, {boss:F0} from a boss, {higher:F0} from an enemy worth twice the player's level");
            Check(Within((float)ally, (float)player, 0.01f) && Within((float)bossAlly, (float)player, 0.01f) && Within((float)enemy, (float)player, 0.01f), "the same potency did different damage");
            Check(Within((float)boss, CombatBudgetModel.BossDamageFactor * (float)player, 0.01f), "an enemy boss did not deal the boss factor");
            Check(Within((float)higher, 2f * (float)player, 0.01f), "a level gap did not scale the damage");
        }
    }),
    ("a tier is HP: every tier takes its intended time to kill; only a Boss also hits harder", () => {
        foreach (var mode in new[] { true, false })
            foreach (var tier in tiers)
            {
                var ttk = Average(new Setup(180_000, mode, new[] { ((Func<NpcBehavior>)JobKit, tier) }) { PlayerSkill = meleeSkill, PlayerCanDie = false, MaxSeconds = 400f });
                var pressure = Average(new Setup(180_000, mode, new[] { ((Func<NpcBehavior>)JobKit, tier) }) { PlayerAttacks = false, PlayerCanDie = false, MaxSeconds = 20f });
                Console.WriteLine($"      {(mode ? "action " : "classic")} {tier,-6}: killed in {ttk.Seconds,5:F1} s (target {CombatBudgetModel.SecondsToKill(tier),2:F0}); a job kit deals {pressure.CostShare / pressure.Seconds * 10f,5:P0} of the player's HP per 10 s{(tier == EnemyTier.Boss ? $" (x{CombatBudgetModel.BossDamageFactor:F0}: Boss)" : ", the same below Boss")}");
                // The bot never misses and opens with a full MP pool, so it may be up to twice as fast; it must not be slower.
                // Classic play runs out of MP in a long fight, so its long tiers take longer than the reference says.
                var slowest = CombatBudgetModel.SecondsToKill(tier) * (mode ? 1.1f : 1.8f);
                Check(ttk.Seconds <= slowest && ttk.Seconds >= CombatBudgetModel.SecondsToKill(tier) * 0.45f, $"{tier} time to kill {ttk.Seconds:F1}");
            }
        var weak = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)JobKit, EnemyTier.Weak) }) { PlayerAttacks = false, PlayerCanDie = false, MaxSeconds = 20f });
        var boss = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)JobKit, EnemyTier.Boss) }) { PlayerAttacks = false, PlayerCanDie = false, MaxSeconds = 20f });
        var elite = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)JobKit, EnemyTier.Elite) }) { PlayerAttacks = false, PlayerCanDie = false, MaxSeconds = 20f });
        Console.WriteLine($"      classic, unanswered for 20 s: weak costs {weak.CostShare:P0}, elite {elite.CostShare:P0}, boss {boss.CostShare:P0} of the player's HP");
        Check(Within(elite.CostShare, weak.CostShare, 0.1f), "a tier below Boss changed how hard an enemy hits");
        Check(Within(boss.CostShare, CombatBudgetModel.BossDamageFactor * weak.CostShare, 0.1f), "a boss does not hit twice as hard");
    }),
    ("an enemy Boss's hit is exactly twice an otherwise identical Normal hit; allies and the player are untouched", () => {
        // The same seed for both calculators: the same rolls, so the only difference is the tier.
        // Doubling is exact in floating point, so the damage before the floor is exactly twice; the
        // floor makes the shown number 2n or 2n+1 where n is the Normal one.
        foreach (var mode in new[] { false, true })
            foreach (var kind in new[] { "enemy", "ally", "player" })
            {
                var normalCalc = new DamageCalculator(new Random(11)) { IsActionMode = () => mode, PlayerMaxHp = () => 180_000f };
                var bossCalc = new DamageCalculator(new Random(11)) { IsActionMode = () => mode, PlayerMaxHp = () => 180_000f };
                SimulatedEntityState Make(EnemyTier tier) => new()
                {
                    IsPlayer = kind == "player", IsCompanion = kind == "ally", MaxHp = 180_000, LevelFactor = 1.37f, Tier = tier,
                };
                var normal = Make(EnemyTier.Normal);
                var bossTier = Make(EnemyTier.Boss);
                var target = new SimulatedEntityState { MaxHp = 1_000_000_000, IncomingDamageScale = 1.3f };
                var skill = new ActionData { Potency = 380, DamageType = SimDamageType.Magical };
                int exact = 0, total = 0;
                for (var i = 0; i < 5_000; i++)
                {
                    int a, b;
                    switch (i % 3)
                    {
                        case 0: a = normalCalc.CalculateNpcAutoAttack(normal, target).Damage; b = bossCalc.CalculateNpcAutoAttack(bossTier, target).Damage; break;
                        case 1: a = normalCalc.CalculateNpcAutoAttack(normal, target, 260, SimDamageType.Magical).Damage; b = bossCalc.CalculateNpcAutoAttack(bossTier, target, 260, SimDamageType.Magical).Damage; break;
                        default: a = normalCalc.Calculate(normal, target, skill).Damage; b = bossCalc.Calculate(bossTier, target, skill).Damage; break;
                    }
                    total++;
                    if (kind == "enemy")
                    {
                        Check(b == 2 * a || b == 2 * a + 1, $"{kind}: boss {b} is not twice normal {a}");
                        if (b == 2 * a) exact++;
                    }
                    else
                        Check(a == b, $"{kind}: a Boss tier changed its damage ({a} -> {b})");
                }
                Console.WriteLine(kind == "enemy"
                    ? $"      {(mode ? "action " : "classic")} enemy: {total} paired hits, boss = 2 x normal ({exact}) or 2 x normal + 1 from the floor ({total - exact})"
                    : $"      {(mode ? "action " : "classic")} {kind}: {total} paired hits, identical with Boss tier");
            }
        Check(CombatBudgetModel.TierDamageFactor(EnemyTier.Boss, true) == 2f, "boss factor");
        foreach (var tier in tiers)
        {
            Check(CombatBudgetModel.TierDamageFactor(tier, false) == 1f, $"a {tier} ally is scaled");
            if (tier != EnemyTier.Boss) Check(CombatBudgetModel.TierDamageFactor(tier, true) == 1f, $"a {tier} enemy is scaled");
        }
    }),
    ("a bigger kit hits harder, from either side", () => {
        foreach (var mode in new[] { false, true })
        {
            var rates = new List<(string Name, float Rate)>();
            foreach (var (name, make) in kits)
            {
                var o = Average(new Setup(180_000, mode, new[] { (make, EnemyTier.Normal) }) { PlayerAttacks = false, PlayerCanDie = false, MaxSeconds = 20f });
                rates.Add((name, o.CostShare / o.Seconds * 10f));
            }
            Console.WriteLine($"      {(mode ? "action " : "classic")}: per 10 s, of the player's HP: " + string.Join(", ", rates.Select(r => $"{r.Name} {r.Rate:P0}")));
            Check(rates.Single(r => r.Name == "humanoid job kit").Rate > 1.5f * rates.Single(r => r.Name == "auto-attack only").Rate, "a kit of big skills does not hit harder than auto-attacks");
        }
    }),
    ("an even duel: a Normal enemy with the player's kit is the player's match", () => {
        // The enemy fights with the player's own kit: one weaponskill on the GCD, auto-attacks between.
        NpcBehavior Mirror() => new() { Skills = new() { new NpcSkill { ActionId = 1001, Potency = meleeSkill.Potency, Cooldown = ClassicGcd } } };
        prices[1001] = meleeSkill.MpCost;
        var duel = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)Mirror, EnemyTier.Normal) }) { PlayerSkill = meleeSkill, MaxSeconds = 300f });
        var two = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)Mirror, EnemyTier.Normal), ((Func<NpcBehavior>)Mirror, EnemyTier.Normal) }) { PlayerSkill = meleeSkill, MaxSeconds = 300f });
        var boss = Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)Mirror, EnemyTier.Boss) }) { PlayerSkill = meleeSkill, MaxSeconds = 400f });
        Console.WriteLine($"      classic: one mirror enemy: won {duel.WinRate:P0}, costing {duel.CostShare:P0} of HP in {duel.Seconds:F1} s; two: won {two.WinRate:P0}; a mirror boss: won {boss.WinRate:P0}, dead after {boss.PlayerDeathTime:F0} s");
        // The bot never misses and has a tenth more HP than a Normal enemy, so it wins, but only just.
        Check(duel.WinRate >= 0.5f && duel.CostShare > 0.5f, "one mirror enemy is not an even duel");
        Check(two.WinRate < duel.WinRate, "two enemies are not harder than one");
        Check(boss.WinRate < 0.1f, "a boss with the player's kit was beaten alone");
    }),
    ("a level gap scales the enemy as levels do in the game; equal levels change nothing, whatever the level", () => {
        Check(CombatBudgetModel.LevelFactor(15, 15) == 1f && CombatBudgetModel.LevelFactor(100, 100) == 1f && CombatBudgetModel.LevelFactor(1, 1) == 1f, "equal levels must be neutral");
        for (var level = 2; level <= CombatBudgetModel.MaxEnemyLevel; level++)
            Check(CombatBudgetModel.LevelWorth(level) > CombatBudgetModel.LevelWorth(level - 1), $"level {level} is not worth more than the one below");
        Check(Within(CombatBudgetModel.LevelFactor(80, 100) * CombatBudgetModel.LevelFactor(100, 80), 1f, 0.001f), "the gap is not the same both ways");
        Check(CombatBudgetModel.LevelFactor(100, 15) > 200f && CombatBudgetModel.LevelFactor(15, 100) < 0.005f, "a level 100 enemy must dwarf a level 15 character");
        Check(CombatBudgetModel.LevelWorth(-5) == CombatBudgetModel.LevelWorth(1) && CombatBudgetModel.LevelWorth(400) == CombatBudgetModel.LevelWorth(200), "levels outside 1-200 clamp");
        Check(CombatBudgetModel.LevelWorth(100) == 160_000f, "level 100 baseline changed");
        Check(CombatBudgetModel.LevelFactor(150, 100) == 2 && CombatBudgetModel.LevelFactor(200, 100) == 4, "extended level scaling");
        Check(CombatBudgetModel.EnemyMaxHp(160_000, EnemyTier.Normal, false, 4) > 580_000, "extended HP");
        Check(CombatBudgetModel.EnemyMaxHp(160_000, EnemyTier.Boss, false, CombatBudgetModel.LevelFactor(200, 1)) == int.MaxValue, "HP overflow");
        // What is shown: a level 100 enemy against a level 15 character with 300 HP has a level 100 enemy's HP.
        var shown = CombatBudgetModel.EnemyMaxHp(300, EnemyTier.Normal, false, CombatBudgetModel.LevelFactor(100, 15));
        Console.WriteLine($"      a level 15 character with 300 HP sees a normal level 100 enemy with {shown} HP, a level 20 one with {CombatBudgetModel.EnemyMaxHp(300, EnemyTier.Normal, false, CombatBudgetModel.LevelFactor(20, 15))}, a level 10 one with {CombatBudgetModel.EnemyMaxHp(300, EnemyTier.Normal, false, CombatBudgetModel.LevelFactor(10, 15))}");
        Check(shown > 50_000, $"a level 100 enemy shows {shown} HP to a level 15 character");

        Outcome At(int enemyLevel, int playerLevel, EnemyTier tier = EnemyTier.Normal, bool canDie = false)
            => Average(new Setup(180_000, false, new[] { ((Func<NpcBehavior>)JobKit, tier) }) { PlayerSkill = meleeSkill, LevelFactor = CombatBudgetModel.LevelFactor(enemyLevel, playerLevel), PlayerCanDie = canDie, MaxSeconds = 400f });
        var even = At(15, 15); var above = At(20, 15); var below = At(10, 15); var far = At(100, 15, canDie: true); var trivial = At(15, 100);
        Console.WriteLine($"      classic normal enemy: 5 levels below {below.Seconds:F1} s / {below.CostShare:P0}; equal {even.Seconds:F1} s / {even.CostShare:P0}; 5 above {above.Seconds:F1} s / {above.CostShare:P0}; 85 above: won {far.WinRate:P0}, dead after {far.PlayerDeathTime:F1} s, largest hit {far.LargestEnemyHitShare:P0} of HP; 85 below: killed in {trivial.Seconds:F1} s");
        Check(above.Seconds > 1.2f * even.Seconds && above.CostShare > 1.5f * even.CostShare, "a higher-level enemy must be clearly harder");
        Check(below.Seconds < 0.9f * even.Seconds && below.CostShare < 0.7f * even.CostShare, "a lower-level enemy must be clearly easier");
        Check(far.WinRate == 0f && far.LargestEnemyHitShare >= 1f, "an enemy 85 levels above must kill in one hit");
        Check(trivial.Seconds < 1.5f && trivial.CostShare < 0.01f, "an enemy 85 levels below must fall at once and do no harm");
    }),
    ("allies help; the multipliers do what they say", () => {
        Outcome Solo(int companions, float hp = 1f, float damage = 1f)
            => Average(new Setup(180_000, true, new[] { ((Func<NpcBehavior>)JobKit, EnemyTier.Strong) }) { PlayerSkill = meleeSkill, Companions = companions, HpMultiplier = hp, DamageMultiplier = damage, PlayerCanDie = false, MaxSeconds = 400f });
        var alone = Solo(0); var withOne = Solo(1); var withTwo = Solo(2);
        Console.WriteLine($"      strong enemy killed in {alone.Seconds:F1} s alone, {withOne.Seconds:F1} s with one ally, {withTwo.Seconds:F1} s with two");
        Check(withTwo.Seconds < withOne.Seconds && withOne.Seconds < 0.8f * alone.Seconds, "allies do not help");
        // The opening MP pool is spent once, so doubling a fight does not exactly double its length.
        var doubledHp = Solo(0, hp: 2f).Seconds; var doubledDamage = Solo(0, damage: 2f).Seconds;
        Console.WriteLine($"      HP x2: {doubledHp:F1} s; damage x2: {doubledDamage:F1} s");
        Check(Within(doubledHp, 2f * alone.Seconds, 0.3f), "HP x2 did not double the time to kill");
        Check(Within(doubledDamage, alone.Seconds / 2f, 0.3f), "damage x2 did not halve the time to kill");
        var ranged = Average(new Setup(180_000, true, new[] { ((Func<NpcBehavior>)(() => NpcBehavior.Create(NpcBehaviorType.BasicRanged)), EnemyTier.Normal) }) { PlayerSkill = meleeSkill, PlayerCanDie = false });
        var melee = Average(new Setup(180_000, true, new[] { ((Func<NpcBehavior>)(() => NpcBehavior.Create(NpcBehaviorType.BasicMelee)), EnemyTier.Normal) }) { PlayerSkill = meleeSkill, PlayerCanDie = false });
        Console.WriteLine($"      normal melee enemy killed in {melee.Seconds:F1} s, normal ranged enemy in {ranged.Seconds:F1} s");
        Check(ranged.Seconds < melee.Seconds * 0.8f && ranged.Seconds > melee.Seconds * 0.35f, "a ranged enemy is not fragile");
    }),
    ("critical and direct hits change the spread, not the average", () => {
        var calculator = new DamageCalculator(new Random(3));
        var player = new SimulatedEntityState { IsPlayer = true, MaxHp = 180_000 };
        var enemy = new SimulatedEntityState { MaxHp = 1_000_000 };
        double Mean(bool crit, out int largest)
        {
            long sum = 0; largest = 0;
            for (var i = 0; i < 40_000; i++) { var d = calculator.Calculate(player, enemy, meleeSkill, false, crit, crit).Damage; sum += d; largest = Math.Max(largest, d); }
            return sum / 40_000.0;
        }
        var plain = Mean(false, out var plainMax); var rolled = Mean(true, out var rolledMax);
        Console.WriteLine($"      average hit {plain:F0} without, {rolled:F0} with; largest {plainMax} without, {rolledMax} with");
        Check(Math.Abs(rolled - plain) < plain * 0.02, "crits changed the average");
        Check(rolledMax > plainMax * 1.5, "crits are not visible");
        Check(calculator.Calculate(player, enemy, new ActionData { Potency = 0 }).Damage == 0, "a zero-potency action did damage");
        Check(calculator.CalculateNpcAutoAttack(new SimulatedEntityState { IsPlayer = true, MaxHp = 1 }, enemy, 1).Damage >= 1, "a landed hit did no damage");
    }),
    ("tiers, legacy levels and MP prices map as documented", () => {
        Check(CombatBudgetModel.TierLabels.Length == tiers.Length, "tier labels");
        for (var i = 1; i < tiers.Length; i++)
            Check(CombatBudgetModel.SecondsToKill(tiers[i]) > CombatBudgetModel.SecondsToKill(tiers[i - 1]), "tiers must get tougher");
        Check(CombatBudgetModel.ClampTier(-3) == EnemyTier.Weak && CombatBudgetModel.ClampTier(99) == EnemyTier.Boss, "tier clamp");
        Check(CombatBudgetModel.TierForChoice(0) == null && CombatBudgetModel.TierForChoice(1) == EnemyTier.Weak && CombatBudgetModel.TierForChoice(5) == EnemyTier.Boss && CombatBudgetModel.TierForChoice(42) == EnemyTier.Boss, "strength choices");
        Check(CombatBudgetModel.StrengthChoices.Length == CombatBudgetModel.TierLabels.Length + 1, "one choice per tier plus Auto");
        Check(CombatBudgetModel.TierForRank(0) == EnemyTier.Normal && CombatBudgetModel.TierForRank(1) == EnemyTier.Strong && CombatBudgetModel.TierForRank(2) == EnemyTier.Boss && CombatBudgetModel.TierForRank(4) == EnemyTier.Elite, "rank detection");
        Check(CombatBudgetModel.EnemySkillMpCost(1500, 5000) == 750 && CombatBudgetModel.EnemySkillMpCost(8500, 5000) == 4250 && CombatBudgetModel.EnemySkillMpCost(0, 5000) == 0, "enemy MP prices");
        Check(CombatBudgetModel.EnemyMaxHp(180_000, EnemyTier.Normal, false, 1f) == (int)MathF.Round(180_000 * 10f / 11f), "normal enemy HP");
        Check(CombatBudgetModel.EnemyMaxHp(1, EnemyTier.Weak, true, 0.0001f) >= 1, "enemy HP floor");
        foreach (var ranged in new[] { false, true })
        {
            Check(CombatBudgetModel.HumanEnemyMaxHp(180_000, EnemyTier.Boss, ranged, 4) == 180_000 && CombatBudgetModel.HumanEnemyMaxHp(180_000, EnemyTier.Boss, ranged, 2) == 360_000 && CombatBudgetModel.HumanEnemyMaxHp(180_000, EnemyTier.Boss, ranged, 1) == 540_000, "a human boss alone has three times the player's HP, one of a group its own");
            Check(CombatBudgetModel.HumanEnemyMaxHp(180_000, EnemyTier.Elite, ranged, 1) <= 180_000, "a human elite has no more than a human boss");
            Check(CombatBudgetModel.HumanEnemyMaxHp(180_000, EnemyTier.Normal, ranged, 1) == CombatBudgetModel.EnemyMaxHp(180_000, EnemyTier.Normal, ranged), "a normal human is unchanged");
        }
        Check(CombatBudgetModel.HumanEnemyMaxHp(160_000, EnemyTier.Boss, false, 1, 1e9f) == int.MaxValue, "human boss HP overflow");
    }),
};

var failures = 0;
foreach (var (name, test) in cases)
{
    try { test(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
return failures == 0 ? 0 : 1;

sealed record Setup(int PlayerMaxHp, bool ActionMode, (Func<NpcBehavior> Make, EnemyTier Tier)[] Enemies)
{
    public ActionData? PlayerSkill { get; init; }
    public bool PlayerAttacks { get; init; } = true;
    public bool PlayerCanDie { get; init; } = true;
    public float GuardRate { get; init; }
    public int Companions { get; init; }
    public float HpMultiplier { get; init; } = 1f; // test-only: a dummy that outlives the measurement
    public float LevelFactor { get; init; } = 1f;
    public float DamageMultiplier { get; init; } = 1f;
    public bool Crits { get; init; } = true;
    public float MaxSeconds { get; init; } = 200f;
    public int Seed { get; init; } = 1;
}

sealed class Enemy(NpcBehavior behavior, SimulatedEntityState state)
{
    public NpcBehavior Behavior { get; } = behavior;
    public SimulatedEntityState State { get; } = state;
    public float AutoTimer, Lock, MpCarry, CastRemaining;
    public NpcSkill? Casting;
}

sealed class Outcome
{
    public float Seconds, CostShare, DamageTaken, PlayerPotency, LargestEnemyHitShare, PlayerDeathTime, WinRate;
    public int LargestPlayerHit;
    public bool Won;
    public List<float> KillTimes { get; } = new();
}
