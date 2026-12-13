using System.Numerics;
using System.Text;
using CombatSimulator.ActionCombat;
using CombatSimulator.Battle;
using CombatSimulator.Companions;
using CombatSimulator.Simulation;

// The player's hits through the production HitSettlement (ProcessPlayerAction), over the recording engine of
// SettlementReplay.cs: the press commits the swing, the hit lands at the contact moment. Checked (Check) and
// recorded (golden/player-hits.txt).

/// <summary>A small field for the player's hits: the player at the origin, three enemies in front, one far off.</summary>
sealed class PlayerHitField
{
    public const float Dt = 1f / 60f;
    /// <summary>Configuration.HitFeedbackDelay: the one delay from the key press to the weapon connecting.</summary>
    public const float MeleeContact = 0.38f;

    public readonly StringBuilder Log = new();
    public readonly RecordingHost Host;
    public readonly HitSettlement Settlement;
    public readonly SimulatedEntityState Player;
    public readonly List<SimulatedEntityState> Enemies = new();
    private readonly Dictionary<uint, string> names = new();

    public static readonly ActionData Slash = new() { ActionId = 500, Name = "Slash", Potency = 200, Range = 3f };
    public static readonly ActionData Whirl = new() { ActionId = 501, Name = "Whirl", Potency = 160, Shape = AoeShape.CircleSelf, Radius = 5f };
    public static readonly ActionData Shot = new() { ActionId = 7, Name = "Attack", Potency = 90, Range = 25f };

    public PlayerHitField(int seed, int enemyHp = 40000)
    {
        var settings = new MutableRules { FallenRule = WarFallenRule.StayDown };
        Host = new RecordingHost(Log, id => names.GetValueOrDefault(id, $"#{id:X}"), settings, new List<CombatCompanion>());
        Settlement = new HitSettlement(Host, new DamageCalculator(new Random(seed)) { IsActionMode = () => true, PlayerMaxHp = () => 60000f });
        Host.State.IsActive = true;
        Player = new SimulatedEntityState { EntityId = 0x10000001, Name = "P", IsPlayer = true, MaxHp = 60000, CurrentHp = 60000, MaxMp = 10000, CurrentMp = 5000 };
        Host.State.PlayerState = Player;
        names[Player.EntityId] = "P";
        Host.Positions[Player.EntityId] = Vector3.Zero;
        var spots = new[] { new Vector3(0f, 0f, 2f), new Vector3(1.5f, 0f, 2f), new Vector3(-1.5f, 0f, 2.5f), new Vector3(0f, 0f, 10f) };
        for (var i = 0; i < spots.Length; i++)
        {
            var id = 0xF0000001u + (uint)i;
            var enemy = new SimulatedEntityState { EntityId = id, Name = $"E{i + 1}", MaxHp = enemyHp, CurrentHp = enemyHp, LevelFactor = 1f };
            Enemies.Add(enemy);
            Host.State.Entities[id] = enemy;
            names[id] = enemy.Name;
            Host.Positions[id] = spots[i];
        }
    }

    public float Time => Host.State.SimulationTime;

    public PlayerHit? Press(ActionData action, SimulatedEntityState primary, float delay, bool shot = false, int mpOnHit = 0,
        float scale = 1f, string? label = null, bool effect = true)
    {
        Log.Append($"e press {action.Name} -> {primary.Name} delay {Fmt.H(delay)} shot {shot}\n");
        var hit = Settlement.ProcessPlayerAction(action, primary, delay, shot, enableCrit: true, enableDirectHit: true, mpOnHit, scale, label, effect);
        Log.Append($"r {(hit == null ? "whiff" : $"takes in {hit.TargetCount} settles at {Fmt.H(hit.SettleTime)}")}\n");
        return hit;
    }

    /// <summary>One frame as CombatEngine.Tick runs it: the clock, then the hits in the air. Returns what the frame logged.</summary>
    public string Step(float dt = Dt)
    {
        var from = Log.Length;
        Host.State.SimulationTime += dt;
        Host.TickDeferred(dt);
        return Log.ToString(from, Log.Length - from);
    }

    /// <summary>Frames until something lands or <paramref name="seconds"/> pass: (the frame's log, the clock then), or ("", clock).</summary>
    public (string Text, float At, int Frames) RunUntilLanding(float seconds)
    {
        var frames = (int)MathF.Ceiling(seconds / Dt);
        for (var i = 1; i <= frames; i++)
        {
            var text = Step();
            if (text.Contains("deferred lands"))
                return (text, Time, i);
        }
        return ("", Time, frames);
    }

    public void State(string label)
        => Log.Append($"s {label} t {Fmt.H(Time)} ").Append(string.Join(" ", Enemies.Select(e => $"{e.Name}:{e.CurrentHp}")))
              .Append($" mp {Player.CurrentMp} dealt {Host.State.TotalDamageDealt}\n");
}

static class PlayerHitReplay
{
    private const float Dt = PlayerHitField.Dt;
    private const float Melee = PlayerHitField.MeleeContact;

    private static int Count(string text, string what) => text.Split('\n').Count(l => l.StartsWith("h " + what, StringComparison.Ordinal));

    /// <summary>The frame count at which a timer of <paramref name="delay"/> runs out at <see cref="Dt"/> a frame (CombatEngine.TickDeferredHits).</summary>
    private static int FramesFor(float delay)
    {
        var frames = 0;
        for (var timer = delay; timer > 0f; timer -= Dt)
            frames++;
        return frames;
    }

    private static readonly (string Name, Func<StringBuilder, List<string>> Run)[] Cases =
    {
        ("melee lands at the contact", MeleeAtContact),
        ("shot lands at the ranged contact", ShotAtRangedContact),
        ("target dead at the contact", DeadTargetDropped),
        ("area: per target", AreaPerTarget),
        ("striker falls before the contact", StrikerFalls),
        ("the seam: cancel, scale, label, instant", Seam),
        ("totals of a recorded fight", Totals),
        ("counter", Counter),
    };

    public static string Run()
    {
        var o = new StringBuilder();
        o.Append("# player hits: the press commits, the hit lands at the contact (HitSettlement.ProcessPlayerAction)\n");
        foreach (var (name, run) in Cases)
        {
            o.Append($"## {name}\n");
            run(o);
        }
        return o.ToString();
    }

    public static bool Check()
    {
        var ok = true;
        foreach (var (name, run) in Cases)
        {
            var text = new StringBuilder();
            var failures = run(text);
            if (failures.Count == 0)
            {
                Console.WriteLine($"player hits {name}: PASS");
                continue;
            }
            ok = false;
            Console.WriteLine($"player hits {name}: FAIL — {string.Join("; ", failures)}");
        }
        return ok;
    }

    private static List<string> MeleeAtContact(StringBuilder o)
    {
        var fail = new List<string>();
        var f = new PlayerHitField(1);
        var target = f.Enemies[0];
        f.Step(); f.Step();
        var mark = f.Log.Length;
        var pressedAt = f.Time;
        var hit = f.Press(PlayerHitField.Slash, target, Melee, mpOnHit: 300);
        var atPress = f.Log.ToString(mark, f.Log.Length - mark);
        if (hit == null) fail.Add("whiffed");
        if (Count(atPress, "effect P") != 1 || !atPress.Contains($"contact {Fmt.H(Melee)} defer-react True")) fail.Add("the swing did not start at the press with the contact delay");
        if (Count(atPress, "land") + Count(atPress, "damage landed") + Count(atPress, "flinch") + Count(atPress, "spark") + Count(atPress, "player threat") != 0)
            fail.Add("something landed at the press");
        if (target.CurrentHp != target.MaxHp || f.Player.CurrentMp != 5000 || f.Host.State.TotalDamageDealt != 0) fail.Add("HP, MP or the tally moved at the press");
        if (f.Settlement.PlayerHitsInFlight.Count != 1) fail.Add("the hit is not in flight");

        var (text, at, frames) = f.RunUntilLanding(1f);
        if (frames != FramesFor(Melee)) fail.Add($"landed on frame {frames}, the contact is frame {FramesFor(Melee)}");
        if (MathF.Abs(at - pressedAt - Melee) > Dt) fail.Add($"landed {at - pressedAt:F3} s after the press");
        // The damage, its number, the flinch and the spark: one frame, each once.
        foreach (var what in new[] { "land E1", "damage landed E1", "flinch E1", "spark E1", "player threat E1", "player attack landed" })
            if (Count(text, what) != 1) fail.Add($"'{what}' x{Count(text, what)} in the contact frame");
        if (target.CurrentHp >= target.MaxHp) fail.Add("no HP lost at the contact");
        if (f.Player.CurrentMp != 5300) fail.Add($"MP on hit: {f.Player.CurrentMp}");
        if (f.Host.State.CombatStartTime != at) fail.Add("the combat clock did not start at the contact");
        if (f.Settlement.PlayerHitsInFlight.Count != 0 || hit is not { Settled: true, LandedCount: 1 }) fail.Add("the hit is not settled");
        f.State("after");
        o.Append(f.Log);
        return fail;
    }

    private static List<string> ShotAtRangedContact(StringBuilder o)
    {
        var fail = new List<string>();
        var f = new PlayerHitField(2);
        var target = f.Enemies[3]; // 10 m away
        f.Host.Bowmen.Add(f.Player.EntityId);
        // The delay an enemy archer's arrow takes over the same distance (CombatEngine.RangedContactDelay).
        var delay = f.Host.RangedContactDelay(f.Player, target);
        if (MathF.Abs(delay - (0.6f + 10f / 45f)) > 1e-5f) fail.Add($"ranged contact {delay}");
        var hit = f.Press(PlayerHitField.Shot, target, delay, shot: true);
        var (text, _, frames) = f.RunUntilLanding(2f);
        if (frames != FramesFor(delay)) fail.Add($"landed on frame {frames}, the arrow arrives on frame {FramesFor(delay)}");
        if (frames <= FramesFor(Melee)) fail.Add("the shot landed no later than a blow");
        foreach (var what in new[] { "land E4", "damage landed E4", "flinch E4", "spark E4" })
            if (Count(text, what) != 1) fail.Add($"'{what}' x{Count(text, what)} in the contact frame");
        if (hit is not { Settled: true, LandedCount: 1 }) fail.Add("the shot is not settled");
        f.State("after");
        o.Append(f.Log);
        return fail;
    }

    private static List<string> DeadTargetDropped(StringBuilder o)
    {
        var fail = new List<string>();
        var f = new PlayerHitField(3);
        var target = f.Enemies[0];
        var hit = f.Press(PlayerHitField.Slash, target, Melee, mpOnHit: 300);
        for (var i = 0; i < 10; i++) f.Step();
        // Someone else fells it while the swing is on its way.
        target.CurrentHp = 0;
        f.Log.Append("e E1 falls to someone else\n");
        var (text, _, _) = f.RunUntilLanding(1f);
        if (!text.Contains("deferred lands")) fail.Add("the contact never came");
        foreach (var what in new[] { "land", "damage landed", "flinch", "spark", "player threat", "player attack landed", "death", "engage" })
            if (Count(text, what) != 0) fail.Add($"'{what}' on a corpse");
        if (Count(text, "drop effect E1") != 1) fail.Add("the waiting impact effect was not dropped");
        if (f.Host.State.TotalDamageDealt != 0 || f.Player.CurrentMp != 5000) fail.Add("the tally or MP moved");
        if (hit is not { Settled: true, LandedCount: 0 }) fail.Add("the hit is not settled as dropped");
        f.State("after");
        o.Append(f.Log);
        return fail;
    }

    private static List<string> AreaPerTarget(StringBuilder o)
    {
        var fail = new List<string>();
        var f = new PlayerHitField(4);
        var hit = f.Press(PlayerHitField.Whirl, f.Enemies[0], Melee);
        if (hit?.TargetCount != 3) fail.Add($"takes in {hit?.TargetCount}");
        for (var i = 0; i < 5; i++) f.Step();
        f.Enemies[1].CurrentHp = 0;
        f.Log.Append("e E2 falls to someone else\n");
        var (text, _, _) = f.RunUntilLanding(1f);
        if (Count(text, "land E1") != 1 || Count(text, "land E3") != 1 || Count(text, "land E2") != 0) fail.Add("not exactly the living targets were hit");
        if (Count(text, "damage landed") != 2 || Count(text, "flinch") != 2) fail.Add("numbers or flinches do not match the two living targets");
        if (Count(text, "drop effect E2") != 1) fail.Add("the fallen target's effect was not dropped");
        if (Count(text, "spark E1") != 1) fail.Add("no spark on the primary");
        if (f.Enemies[3].CurrentHp != f.Enemies[3].MaxHp) fail.Add("someone outside the area was hit");
        if (hit is not { LandedCount: 2 }) fail.Add("landed count");

        // The primary falls, the others still take it: no spark (it hangs on the primary), damage as rolled.
        var second = f.Press(PlayerHitField.Whirl, f.Enemies[0], Melee);
        f.Step();
        f.Enemies[0].CurrentHp = 0;
        f.Log.Append("e E1 falls to someone else\n");
        (text, _, _) = f.RunUntilLanding(1f);
        if (Count(text, "land E3") != 1 || Count(text, "land E1") != 0 || Count(text, "spark") != 0) fail.Add("the area did not land on the one left, or sparked on the fallen primary");
        if (second is not { LandedCount: 1 }) fail.Add("second landed count");
        f.State("after");
        o.Append(f.Log);
        return fail;
    }

    private static List<string> StrikerFalls(StringBuilder o)
    {
        var fail = new List<string>();
        // A blow: the player falls before it connects, it does not land (an enemy's blow is not struck by a dead enemy).
        var f = new PlayerHitField(5);
        f.Press(PlayerHitField.Slash, f.Enemies[0], Melee);
        f.Step();
        f.Player.CurrentHp = 0;
        f.Log.Append("e P falls\n");
        var (text, _, _) = f.RunUntilLanding(1f);
        if (Count(text, "land") != 0 || Count(text, "spark") != 0 || Count(text, "drop effect E1") != 1) fail.Add("a dead striker's blow landed");
        f.State("blow, striker dead");
        o.Append(f.Log);

        // Taken captive: the same.
        f = new PlayerHitField(5);
        f.Press(PlayerHitField.Slash, f.Enemies[0], Melee);
        f.Step();
        f.Player.IsCaptive = true;
        f.Log.Append("e P is taken captive\n");
        (text, _, _) = f.RunUntilLanding(1f);
        if (Count(text, "land") != 0 || Count(text, "spark") != 0) fail.Add("a captive's blow landed");
        f.State("blow, striker captive");
        o.Append(f.Log);

        // A shot already loosed lands all the same (an enemy's arrow does).
        f = new PlayerHitField(5);
        f.Host.Bowmen.Add(f.Player.EntityId);
        var delay = f.Host.RangedContactDelay(f.Player, f.Enemies[3]);
        f.Press(PlayerHitField.Shot, f.Enemies[3], delay, shot: true);
        f.Step();
        f.Player.CurrentHp = 0;
        f.Log.Append("e P falls\n");
        (text, _, _) = f.RunUntilLanding(2f);
        if (Count(text, "land E4") != 1 || Count(text, "spark E4") != 1) fail.Add("the arrow of a fallen shooter did not land");
        f.State("shot, shooter dead");
        o.Append(f.Log);

        // A dead or captive player cannot start one.
        if (f.Press(PlayerHitField.Slash, f.Enemies[0], Melee) != null) fail.Add("a dead player attacked");
        return fail;
    }

    private static List<string> Seam(StringBuilder o)
    {
        var fail = new List<string>();
        var f = new PlayerHitField(6);
        var target = f.Enemies[0];

        // Called off in flight.
        var hit = f.Press(PlayerHitField.Slash, target, Melee)!;
        f.Step();
        f.Settlement.PlayerHitsInFlight[0].Cancelled = true;
        var (text, _, _) = f.RunUntilLanding(1f);
        if (Count(text, "land") != 0 || target.CurrentHp != target.MaxHp || Count(text, "drop effect E1") != 1) fail.Add("a cancelled hit landed");

        // Scaled and named in flight: the damage as rolled times the scale, the name on the number.
        hit = f.Press(PlayerHitField.Slash, target, Melee)!;
        var rolled = hit.Hits[0].DamageResult.Damage;
        f.Step();
        hit.DamageScale = 2.5f;
        hit.Label = "Counter";
        var before = target.CurrentHp;
        (text, _, _) = f.RunUntilLanding(1f);
        var expected = (int)MathF.Round(rolled * 2.5f);
        if (before - target.CurrentHp != expected) fail.Add($"scaled damage {before - target.CurrentHp}, expected {expected}");
        if (!text.Contains("label Counter")) fail.Add("the label did not reach the settlement");
        if (f.Host.State.TotalDamageDealt != expected) fail.Add("the tally is not the scaled damage");

        // No delay: lands in the press itself, with no swing when none is asked for.
        var mark = f.Log.Length;
        before = target.CurrentHp;
        hit = f.Press(PlayerHitField.Slash, target, 0f, effect: false)!;
        text = f.Log.ToString(mark, f.Log.Length - mark);
        if (Count(text, "effect") != 0 || Count(text, "defer") != 0) fail.Add("an instant hit played a swing or was deferred");
        if (Count(text, "land E1") != 1 || Count(text, "flinch E1") != 1 || Count(text, "spark E1") != 1 || before == target.CurrentHp) fail.Add("an instant hit did not land at once");
        if (hit is not { Settled: true, LandedCount: 1 }) fail.Add("instant hit not settled");

        // The kill is credited at the contact, the death after the spark.
        target.CurrentHp = 1;
        f.Press(PlayerHitField.Slash, target, Melee);
        (text, _, _) = f.RunUntilLanding(1f);
        var lines = text.Split('\n').ToList();
        var spark = lines.FindIndex(l => l.StartsWith("h spark E1"));
        var death = lines.FindIndex(l => l.StartsWith("h death E1"));
        if (spark < 0 || death < 0 || death < spark) fail.Add("the killing blow: spark and death out of order or missing");
        f.State("after");
        o.Append(f.Log);
        return fail;
    }

    /// <summary>
    /// A guard has just succeeded against <paramref name="enemy"/>: what ActionModeController.OnGuardSucceeded and
    /// CombatEngine.CounterPlayerAttack do with it (the two are bound to the game; the rules they apply,
    /// PlayerSkillWindow and GuardRing, and the settlement are the production code).
    /// </summary>
    private static PlayerHit? GuardSucceeds(PlayerHitField f, PlayerSkillWindow skill, IReadOnlyDictionary<uint, ActionData> skills,
        SimulatedEntityState enemy, float ringSpeed)
    {
        f.Log.Append($"e guard succeeds against {enemy.Name} ring {Fmt.H(ringSpeed)}\n");
        if (!skill.CounterAvailable)
            return null;
        if (!f.Player.IsAlive || f.Player.IsCaptive || !enemy.IsAlive)
            return null;
        var action = HitSettlement.CloneActionData(skills[skill.ActionId]);
        if (action.Shape is AoeShape.CircleSelf or AoeShape.GroundCircle or AoeShape.Donut)
            action.Shape = AoeShape.Circle;
        var hit = f.Settlement.ProcessPlayerAction(action, enemy, contactDelay: 0f, isShot: false, enableCrit: true, enableDirectHit: true,
            damageScale: GuardRing.CounterMultiplier(ringSpeed), label: GuardRing.CounterLabel, playEffect: false);
        if (hit == null || hit.LandedCount == 0)
            return null;
        skill.TakeCounter();
        return hit;
    }

    private static List<string> Counter(StringBuilder o)
    {
        var fail = new List<string>();
        var skills = new Dictionary<uint, ActionData> { [500] = PlayerHitField.Slash, [501] = PlayerHitField.Whirl };
        var f = new PlayerHitField(8);
        var skill = new PlayerSkillWindow();
        var far = f.Enemies[3]; // 10 m away, out of the skill's reach: the one whose strike is guarded
        // The commonest monster ring: a strike cued at frame 20 (0.667 s) -> x2.38.
        var ring = GuardRing.ShrinkSpeed(20 / 30f, 1f);
        var n = GuardRing.CounterMultiplier(ring);

        // A guard with no skill in progress (idle, or during a basic attack, which opens no window): nothing.
        f.Press(PlayerHitField.Shot, f.Enemies[0], Melee, mpOnHit: 300);
        if (GuardSucceeds(f, skill, skills, far, ring) != null) fail.Add("a counter without a skill in progress");
        f.RunUntilLanding(1f);

        // The skill is pressed on E1 (1.2 s of animation); 0.1 s in the guard succeeds against E4.
        skill.Begin(500, 1.2f);
        var slash = f.Press(PlayerHitField.Slash, f.Enemies[0], Melee);
        for (var i = 0; i < 6; i++) { f.Step(); skill.Tick(Dt); }
        var mark = f.Log.Length;
        var (mp, e1, e4, dealt) = (f.Player.CurrentMp, f.Enemies[0].CurrentHp, far.CurrentHp, f.Host.State.TotalDamageDealt);
        var counter = GuardSucceeds(f, skill, skills, far, ring);
        var text = f.Log.ToString(mark, f.Log.Length - mark);
        if (counter == null) { fail.Add("no counter for a guard during a skill"); o.Append(f.Log); return fail; }
        var rolled = counter.Hits[0].DamageResult.Damage;
        var expected = (int)MathF.Round(rolled * n);
        if (e4 - far.CurrentHp != expected) fail.Add($"counter damage {e4 - far.CurrentHp}, the skill's {rolled} x {n:F3} = {expected}");
        if (f.Host.State.TotalDamageDealt - dealt != expected) fail.Add("the counter is not in the damage tally as dealt");
        if (counter.ActionId != 500 || counter.Primary != far || counter.TargetCount != 1) fail.Add("not one hit of the same skill on the guarded enemy");
        // At that moment, all of it: damage, number (with its word), flinch, spark; no swing, nothing deferred, no MP.
        foreach (var what in new[] { "land E4", "flinch E4", "spark E4" })
            if (Count(text, what) != 1) fail.Add($"'{what}' x{Count(text, what)} at the guard");
        if (!text.Contains($"damage landed E4 {expected}") || !text.Contains("by P label Counter")) fail.Add("the counter's number does not carry its word");
        if (Count(text, "effect") != 0 || Count(text, "defer") != 0) fail.Add("the counter played a swing or was deferred");
        if (f.Player.CurrentMp != mp) fail.Add("the counter moved MP");
        if (f.Enemies[0].CurrentHp != e1) fail.Add("the skill's own hit landed early");

        // Chain guards during the same skill: no further counter.
        if (GuardSucceeds(f, skill, skills, far, ring) != null || GuardSucceeds(f, skill, skills, f.Enemies[1], ring) != null) fail.Add("a second counter in one skill");
        // The skill's own hit still lands at its contact, unlabelled and unscaled.
        var (landing, _, _) = f.RunUntilLanding(1f);
        if (Count(landing, "land E1") != 1 || landing.Contains("label Counter") || slash is not { LandedCount: 1 }) fail.Add("the skill's own hit did not land as normal after the guard");
        // After the skill's animation: no counter.
        for (var i = 0; i < 90; i++) { f.Step(); skill.Tick(Dt); }
        if (GuardSucceeds(f, skill, skills, far, ring) != null) fail.Add("a counter after the skill ended");

        // The next skill use has its own counter. Its enemy is down at that moment: dropped, and not used up.
        skill.Begin(500, 1.2f);
        f.Press(PlayerHitField.Slash, f.Enemies[0], Melee);
        var hp = far.CurrentHp;
        far.CurrentHp = 0;
        f.Log.Append("e E4 falls to someone else\n");
        mark = f.Log.Length;
        if (GuardSucceeds(f, skill, skills, far, ring) != null) fail.Add("a counter on a dead enemy");
        text = f.Log.ToString(mark, f.Log.Length - mark);
        if (Count(text, "land") != 0 || Count(text, "damage landed") != 0 || Count(text, "spark") != 0 || Count(text, "flinch") != 0) fail.Add("a dropped counter did something");
        if (!skill.CounterAvailable) fail.Add("a dropped counter used the skill's counter up");
        far.CurrentHp = hp;
        f.RunUntilLanding(1f);

        // An area skill is centred on the guarded enemy: on E4 (alone out there) it takes in E4 only; on E2 it
        // takes in the three standing together, each for its own roll x N.
        skill.Begin(501, 1.5f);
        var whirlFar = GuardSucceeds(f, skill, skills, far, ring);
        if (whirlFar is not { TargetCount: 1, LandedCount: 1 } || whirlFar.Primary != far) fail.Add("an area counter is not centred on the guarded enemy");
        skill.Begin(501, 1.5f);
        var before = f.Enemies.Select(e => e.CurrentHp).ToArray();
        var whirlNear = GuardSucceeds(f, skill, skills, f.Enemies[1], GuardRing.ShrinkSpeed(9 / 30f, 1f));
        if (whirlNear is not { TargetCount: 3, LandedCount: 3 }) fail.Add($"an area counter on E2 takes in {whirlNear?.TargetCount}");
        else
            foreach (var h in whirlNear.Hits)
            {
                var index = f.Enemies.IndexOf(h.Target);
                var want = Math.Min(before[index], (int)MathF.Round(h.DamageResult.Damage * 4f));
                if (before[index] - h.Target.CurrentHp != want) fail.Add($"area counter on {h.Target.Name}: {before[index] - h.Target.CurrentHp}, expected {want} (x4.0)");
            }
        if (before[3] != far.CurrentHp) fail.Add("the area counter on E2 reached E4");
        f.State("after");
        o.Append(f.Log);
        return fail;
    }

    /// <summary>
    /// The same recorded fight (seeded presses, a pause between them longer than the contact delay) settled at
    /// once, as before the change, and at the contact: every enemy's HP after every press's hit, the tally, the
    /// MP gained and the order of the deaths are the same; only the moment differs.
    /// </summary>
    private static List<string> Totals(StringBuilder o)
    {
        var fail = new List<string>();
        (List<string> Trace, PlayerHitField Field) Fight(float delay)
        {
            var f = new PlayerHitField(7, enemyHp: 60000);
            var rng = new Random(77);
            var trace = new List<string>();
            for (var press = 0; press < 120; press++)
            {
                var living = f.Enemies.Take(3).Where(e => e.IsAlive).ToList();
                if (living.Count == 0)
                    break;
                var primary = living[rng.Next(living.Count)];
                var basic = rng.Next(3) == 0;
                var action = basic ? PlayerHitField.Shot : rng.Next(2) == 0 ? PlayerHitField.Slash : PlayerHitField.Whirl;
                f.Press(action, primary, delay, mpOnHit: basic ? 300 : 0);
                // 0.5 s to the next press: the hit has landed by then (0.38 s).
                for (var i = 0; i < 30; i++) f.Step();
                trace.Add($"{press} {action.Name}->{primary.Name} " + string.Join(" ", f.Enemies.Select(e => $"{e.Name}:{e.CurrentHp}"))
                    + $" dealt {f.Host.State.TotalDamageDealt} mp {f.Player.CurrentMp}");
            }
            var deaths = f.Log.ToString().Split('\n').Where(l => l.StartsWith("h death")).ToList();
            trace.Add("deaths " + string.Join(",", deaths));
            return (trace, f);
        }

        var (instant, _) = Fight(0f);
        var (deferred, field) = Fight(Melee);
        if (!instant.SequenceEqual(deferred))
        {
            var at = Enumerable.Range(0, Math.Min(instant.Count, deferred.Count)).FirstOrDefault(i => instant[i] != deferred[i], -1);
            fail.Add($"the fight differs at press {at}: instant '{(at >= 0 ? instant[at] : "<length>")}' deferred '{(at >= 0 ? deferred[at] : "<length>")}'");
        }
        if (field.Host.State.TotalDamageDealt <= 0) fail.Add("the fight dealt nothing");
        foreach (var line in deferred)
            o.Append("t ").Append(line).Append('\n');
        o.Append($"t presses {deferred.Count - 1} identical to instant settlement {instant.SequenceEqual(deferred)}\n");
        return fail;
    }
}
