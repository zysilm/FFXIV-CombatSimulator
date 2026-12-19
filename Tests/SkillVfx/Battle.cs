using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Combat;
using CombatSimulator.Npcs;

/// <summary>The effect files of one kind: how many started and the most alive at once.</summary>
internal sealed class Files
{
    public int Started, Peak;
    private readonly List<(double Start, double End)> files = new();

    public void Start(double at, float seconds) { Started++; files.Add((at, at + seconds)); }
    public void Tick(double now) { files.RemoveAll(f => f.End <= now); Peak = Math.Max(Peak, files.Count(f => f.Start <= now)); }
    /// <summary>The next battle: the screen is empty, the sums stay.</summary>
    public void Clear() => files.Clear();
}

internal sealed class Tally
{
    /// <summary>Skills that do not hit the player, by the caster's distance: within 12 m of the camera, within 20 m.</summary>
    public int Near, NearShown, Middle, MiddleShown, Beyond, HitsPlayer, HitsShown, MissedPlayer, Autos;
    public readonly Files All = new(), Limited = new(), Skills = new(), HumanAutos = new(), MonsterAutos = new();
    internal IEnumerable<Files> Every => [All, Limited, Skills, HumanAutos, MonsterAutos];
}

internal sealed class Settings : ICombatAiSettings
{
    public float NpcSkillRateLimit => 5f;
    public float ActionEnemyAttackSpeed => 1.6f; // Normal difficulty
    public float NpcAttackRangeScale => 1f;
    public float NpcScale => 1f;
    public bool EnableNpcScale => false;
    public bool EnableCombatCompanions => true;
    public int CombatCompanionMaxCount => 9;
    public bool SensePartyMembers => false;
    public bool EnableMapPlayerEnemySensing => false;
    public bool PartyCompanionDeathRagdoll => false;
    public float PartyCommandRange => 0;
    public float PartyCommandRangeRandomness => 0;
    public bool DevCompanionAppearanceVariant => false;
    public bool EnableNpcAutoEngage => true;
    public float NpcAutoEngageDelay => 0;
    public bool EnableNpcTargetPlayer => true;
    public bool EnhancedEnemyTactics => false;
    public bool TacticsRespectEngage => false;
    public bool TacticsCharge => false;
    public int EnemyTacticsMeleeAttackers => 0;
    public bool EnemyHoldGround => false;
    public bool NpcCollisionActive => false;
    public float DefaultNpcHeightOffset => 0;
    public uint WarCaptiveEmoteId => 0;
}

internal sealed class Fighter(CombatSide side) : Combatant
{
    public override CombatSide Side => side;
    public override CombatPolicy Policy => side == CombatSide.Enemy ? CombatPolicy.Enemy : CombatPolicy.Ally;
    public Skill[] Kit = [], Autos = [];
    public bool Monster, AtPlayer;
    public float CameraDistance, Down;
    public Attack? Attack;
}

/// <summary>One attack: an enemy's as TelegraphSystem runs it (lead-in and windup, the strike, 0.3 s of recovery), an ally's at once.</summary>
internal sealed class Attack(Fighter by, Skill skill, bool auto, SkillUse use)
{
    public Fighter By => by;
    public Skill Skill => skill;
    public bool Auto => auto;
    public SkillUse Use => use;
    /// <summary>The player stands in it at the start, and at the strike (a guard is the same here).</summary>
    public bool StartsAtPlayer, EndsOnPlayer, Struck, CastPlayed, MotionPlayed, HeldSlot;
    public float MotionIn, StrikeIn, Recovery = 0.3f;
    public int Played;
    public double SeenUntil;
}

/// <summary>
/// The player, the allies and the enemies fight with the plugin's own step (CombatStep: cooldowns, MP, the enemies'
/// skill rate limit, locks). Each attack drives the policy with the calls AnimationController and TelegraphSystem make.
/// </summary>
internal sealed class Battle : ICombatStepSink<Fighter, Fighter>
{
    // AnimationController's constants.
    private const float PhysicalTtl = 2.5f, SpellTtl = 6f, TtlGrace = 1f, ImpactSeconds = 3.5f;
    private const int AreaTargets = 3;                          // assumed: how many an area attack strikes
    private const double Dodges = 0.25, CaughtAtStart = 0.1, CaughtLater = 0.1; // assumed: of the skills at the player; of the area skills at others

    private readonly Random rng;
    private readonly float dt;
    private readonly int allies;
    private readonly Action<bool, string> check;
    private readonly Settings settings = new();
    private readonly SkillTokenBucket tokens;
    private readonly SkillVfxPolicy policy = new();
    private readonly List<Fighter> fighters = new();
    private readonly List<Attack> attacks = new();
    private readonly List<(double End, Attack Attack)> tracked = new();
    private readonly List<(double At, float Ttl, float Length, Attack Attack)> pending = new();
    private readonly Dictionary<uint, int> mp = new();
    private readonly bool opening;
    private Tally tally = new();
    private double now;

    internal Battle(int seed, int side, bool monsters, int onPlayer, bool opening, int fps, Action<bool, string> check)
    {
        rng = new Random(seed);
        dt = 1f / fps;
        this.opening = opening;
        this.check = check;
        allies = side - 1;
        tokens = new SkillTokenBucket(settings);
        // The player at the origin, the camera 8 m behind and 3 m up; the fight spreads ahead of it.
        var camera = new Vector3(0, 3, -8);
        for (uint i = 1; i <= allies + side; i++)
        {
            var enemy = i > allies;
            var f = new Fighter(enemy ? CombatSide.Enemy : CombatSide.Ally) { SimulatedEntityId = i, Monster = enemy && monsters };
            (f.Kit, f.Autos) = f.Monster ? Kits.Monsters[rng.Next(Kits.Monsters.Length)] : (Kits.Jobs[rng.Next(Kits.Jobs.Length)], []);
            f.AtPlayer = enemy && i <= allies + onPlayer;
            var spot = f.AtPlayer ? new Vector3(rng.NextSingle() * 4 - 2, 0, 2) : new Vector3(rng.NextSingle() * 24 - 12, 0, rng.NextSingle() * (side > 10 ? 24 : 18) - 2);
            f.CameraDistance = Vector3.Distance(camera, spot);
            f.Behavior.Skills = f.Kit.Select((s, rank) => new NpcSkill
            {
                ActionId = s.Id, Cooldown = s.Cooldown, AttackStyle = s.Style, Range = 25f, Priority = rank,
                CooldownRemaining = opening ? 0 : rng.NextSingle() * s.Cooldown,
            }).ToList();
            foreach (var s in f.Kit) mp[s.Id] = s.Mp;
            f.AutoAttackTimer = rng.NextSingle() * (opening ? 1f : f.Behavior.AutoAttackDelay);
            f.State.EntityId = i;
            f.State.CurrentHp = f.State.MaxHp = 1;
            f.State.MaxMp = enemy ? 5000 : 10000;
            f.State.CurrentMp = f.State.MaxMp;
            fighters.Add(f);
        }
    }

    internal void Run(float seconds, Tally result)
    {
        tally = result;
        foreach (var files in tally.Every) files.Clear();
        while (now < seconds) Step(fighting: true);
        // Everyone stops: what is on screen ends and every slot comes back.
        for (var i = 0; i < 20 / dt; i++) Step(fighting: false);
        check(policy.Playing == 0, "a slot was never freed");
        check(attacks.Count == 0, "an attack never ended");
    }

    private void Step(bool fighting)
    {
        now += dt;
        // AnimationController.Tick
        policy.Tick(dt);
        for (var i = pending.Count - 1; i >= 0; i--)
        {
            var (at, ttl, length, a) = pending[i];
            if (a.Use.Shown) a.Use.Hold();
            if (at > now || a.Use.Waits) continue;
            pending.RemoveAt(i);
            if (a.Use.Due(impact: false, a.StartsAtPlayer) == MotionEffect.Play) Spawn(a, ttl, length);
        }
        for (var i = tracked.Count - 1; i >= 0; i--)
        {
            tracked[i].Attack.Use.Hold();
            if (tracked[i].End <= now) tracked.RemoveAt(i);
        }
        // TelegraphSystem.Tick
        foreach (var f in fighters) TickTelegraph(f);
        CountOnScreen();
        if (!fighting) return;
        // The AI, last in the frame.
        tokens.Refill(dt);
        foreach (var f in fighters)
        {
            if (f.Down > 0)
            {
                if ((f.Down -= dt) <= 0) f.State.CurrentHp = 1;
                continue;
            }
            // Falls about every 40 s, whatever it is doing, and another takes its place; in an opening, after 6 s, for good.
            if (rng.NextDouble() < dt / (opening ? 6 : 40))
            {
                f.State.CurrentHp = 0;
                f.Down = opening ? 1000f : 3f;
                continue;
            }
            f.State.RegenerateMp(CombatSimulator.Simulation.CombatBudgetModel.EnemyMpRegenPerSecond, dt);
            f.State.AnimationLock = MathF.Max(0, f.State.AnimationLock - dt);
            foreach (var s in f.Behavior.Skills) s.CooldownRemaining = MathF.Max(0, s.CooldownRemaining - dt);
            CombatStep.Run(f, f, 1f, dt, this, new CombatStepContext
            {
                Settings = settings, Rng = rng, Tokens = tokens, MpPriceOf = id => mp[id],
                IsTelegraphBusy = _ => f.Attack != null, Pace = settings.ActionEnemyAttackSpeed,
            });
        }
        CountOnScreen();
    }

    public void ShowLocked(Fighter self) { }
    public void ShowReady(Fighter self) { }

    private static readonly Skill Swing = new(7, "auto", NpcAttackStyle.Auto, 0, 0, 0, 0, 0.6f, false, [], [], [], [Kits.Spark]);

    public AttackCommit CommitSkill(Fighter f, Fighter target, NpcSkill chosen, int mpCost)
    {
        Begin(f, f.Kit.First(s => s.Id == chosen.ActionId), auto: false);
        return AttackCommit.Landed;
    }

    public bool CommitAutoAttack(Fighter f, Fighter target)
    {
        Begin(f, f.Autos.Length > 0 ? f.Autos[rng.Next(f.Autos.Length)] : Swing, auto: true);
        return true;
    }

    private void Begin(Fighter f, Skill skill, bool auto)
    {
        bool starts = f.AtPlayer, ends = f.AtPlayer && rng.NextDouble() >= Dodges;
        if (!f.AtPlayer && f.Side == CombatSide.Enemy && skill.Area)
            switch (rng.NextDouble())
            {
                case < CaughtAtStart: starts = true; ends = rng.Next(2) == 0; break;
                case < CaughtAtStart + CaughtLater: ends = true; break;
            }
        var before = policy.Playing;
        var use = policy.Begin(f.SimulatedEntityId, 1, auto, starts, f.CameraDistance)!;
        var a = new Attack(f, skill, auto, use) { StartsAtPlayer = starts, EndsOnPlayer = ends };
        attacks.Add(a);
        if (auto || starts) check(use.Shown && policy.Playing == before, "an auto-attack or a skill at the player is shown from its start, without a slot");
        if (f.Side == CombatSide.Ally)
        {
            Motion(a);
            Strike(a);
            return;
        }
        // TelegraphSystem.Spawn: a spell lights its cast now; a swing's motion starts with the windup.
        var melee = skill.Style is NpcAttackStyle.Melee or NpcAttackStyle.Auto;
        var (windup, leadIn) = NpcStrikeTiming.Plan(melee && f.Monster ? skill.StrikeFrame : 0, 0.39f, skill.Cast);
        a.MotionIn = leadIn;
        if (!melee) (leadIn, a.MotionIn) = NpcStrikeTiming.Release(skill.StrikeFrame / 30f, windup, leadIn);
        a.StrikeIn = leadIn + windup;
        if (!melee) Cast(a);
        if (a.MotionIn <= 0) Motion(a);
        f.Attack = a;
    }

    private void TickTelegraph(Fighter f)
    {
        if (f.Attack is not { } a) return;
        if (a.Struck)
        {
            if ((a.Recovery -= dt) <= 0) f.Attack = null;
            return;
        }
        if (!f.IsAlive)
        {
            a.EndsOnPlayer = false;
            a.Use.Contact(false, last: true);
            a.Struck = true;
            return;
        }
        a.Use.Hold(a.StartsAtPlayer);
        if ((a.MotionIn -= dt) <= 0 && !a.MotionPlayed) Motion(a);
        if ((a.StrikeIn -= dt) > 0) return;
        a.Use.Contact(a.EndsOnPlayer, last: true);
        Strike(a);
    }

    // ---- What AnimationController does with each stage ----
    private static float FileTtl(Skill s) => Math.Clamp(s.Motion + TtlGrace, s.Style == NpcAttackStyle.Magic ? SpellTtl : PhysicalTtl, 15f);

    /// <summary>At the start of a spell, else with the strike; also there when it was not shown yet at the start.</summary>
    private void Cast(Attack a, bool inAll = true)
    {
        a.CastPlayed |= a.Use.Shown;
        foreach (var length in a.Skill.CastFiles)
        {
            if (inAll) tally.All.Start(now, MathF.Min(FileTtl(a.Skill), length));
            if (a.Use.Shown) Spawn(a, FileTtl(a.Skill), length);
        }
    }

    private void Motion(Attack a)
    {
        a.MotionPlayed = true;
        foreach (var (delay, ttl, length) in a.Skill.InMotion)
        {
            // All: the game plays it, and the plugin plays it again.
            for (var i = 0; i < 2; i++) tally.All.Start(now + delay, MathF.Min(ttl, length));
            if (a.Use.Shown || a.Use.Waits) pending.Add((now + delay, ttl, length, a));
        }
    }

    private void Strike(Attack a)
    {
        a.Struck = true;
        var s = a.Skill;
        // A single-target attack that misses strikes nobody; an area still lands on the others.
        var strikes = !a.StartsAtPlayer || a.EndsOnPlayer || s.Area;
        if (strikes)
        {
            if (!a.CastPlayed) Cast(a, inAll: s.Style is NpcAttackStyle.Melee or NpcAttackStyle.Auto || a.By.Side == CombatSide.Ally);
            var targets = s.Area ? AreaTargets : 1;
            foreach (var length in s.CasterFiles) tally.All.Start(now, MathF.Min(FileTtl(s), length));
            foreach (var length in s.TargetFiles)
                for (var i = 0; i < targets; i++) tally.All.Start(now, length);
            if (a.Use.Shown)
            {
                check(a.Use.Strike() == (true, true), "the first contact shows everything");
                foreach (var length in s.CasterFiles) Spawn(a, FileTtl(s), length);
                foreach (var length in s.TargetFiles)
                    for (var i = a.Auto ? targets : 1; i > 0; i--)
                    {
                        a.Use.Play(ImpactSeconds);
                        Show(a, length, ImpactSeconds);
                    }
            }
        }
        if (a.Auto) { tally.Autos++; return; }
        var files = s.CastFiles.Length + s.InMotion.Length + s.CasterFiles.Length + s.TargetFiles.Length;
        if (a.EndsOnPlayer)
        {
            // All of them: played, or in the motion and due now or later.
            tally.HitsPlayer++;
            if (a.Use.Shown && a.Played + pending.Count(p => p.Attack == a) == files) tally.HitsShown++;
            check(!a.Use.HasSlot, "a skill that hits the player holds a slot");
            return;
        }
        if (a.StartsAtPlayer) tally.MissedPlayer++;
        else if (a.By.CameraDistance > SkillVfxPolicy.MaxDistance) { tally.Beyond++; check(!a.Use.Shown, "farther than 20 m"); }
        else if (a.By.CameraDistance <= 12f) { tally.Near++; if (a.Use.Shown) tally.NearShown++; }
        else { tally.Middle++; if (a.Use.Shown) tally.MiddleShown++; }
    }

    private void Spawn(Attack a, float ttl, float length)
    {
        tracked.Add((now + ttl, a));
        a.Use.Hold();
        Show(a, MathF.Min(ttl, length), ttl);
    }

    private void Show(Attack a, float seconds, float held)
    {
        a.Use.Started = true;
        a.Played++;
        a.SeenUntil = Math.Max(a.SeenUntil, now + held);
        tally.Limited.Start(now, seconds);
        (!a.Auto ? tally.Skills : a.By.Monster ? tally.MonsterAutos : tally.HumanAutos).Start(now, seconds);
    }

    private void CountOnScreen()
    {
        check(policy.Playing <= SkillVfxPolicy.MaxSkills, "too many slots");
        // By this test's own clock: skills in a slot that wind up or have an effect alive.
        var onScreen = 0;
        foreach (var a in attacks)
        {
            if (a.Use.HasSlot) a.HeldSlot = true;
            else if (a.HeldSlot && !a.Use.HitsPlayer && a.Use.Started && a.Use.Waits) check(false, "a skill with an effect on screen lost its slot");
            if (a.HeldSlot && !a.Use.HitsPlayer && a.SeenUntil > now + 1e-3) onScreen++;
        }
        check(onScreen <= SkillVfxPolicy.MaxSkills, "more skills on screen than slots");
        foreach (var files in tally.Every) files.Tick(now);
        attacks.RemoveAll(a => a.By.Attack != a && a.SeenUntil <= now && !a.Use.HasSlot && !pending.Exists(p => p.Attack == a));
    }
}
