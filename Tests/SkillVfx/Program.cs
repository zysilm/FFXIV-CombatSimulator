using CombatSimulator.Animation;

void Check(bool ok, string what)
{
    if (!ok) throw new Exception("Skill effects: " + what);
}
const ulong Player = 77;

// ---- All, None and the player's own effects: the rules from before, frozen here. ----
static bool OldBasic(bool enabled, bool player, int mode) => !enabled || (!player && mode > 0);
foreach (var enabled in new[] { true, false })
foreach (var player in new[] { true, false })
foreach (var mode in new[] { 0, 1, 2 })
{
    Check(SkillVfxPolicy.Shows(enabled, player, mode, null) == !OldBasic(enabled, player, mode), $"unchanged rule {enabled}/{player}/{mode}");
    Check(SkillVfxPolicy.GamePlaysSkill(player, mode) == (player || mode != 1), "only others in Limited are taken from the game");
}

SkillUse Skill(SkillVfxPolicy policy, uint caster, float distance, bool atPlayer = false) => policy.Begin(caster, 1, false, atPlayer, distance)!;
const int max = SkillVfxPolicy.MaxSkills;

// ---- Slots: for skills that do not hit the player, the near ones preferred. ----
{
    var policy = new SkillVfxPolicy();
    foreach (var mode in new[] { 0, 2 })
        Check(policy.Begin(1, mode, false, true, 1f) == null && policy.Current(1) == null, "All and None have no rule of their own here");
    foreach (var distance in new[] { 20.1f, float.PositiveInfinity, float.NaN })
        Check(!Skill(policy, 1, distance).Shown, "beyond 20 m, or no camera");
    var full = Enumerable.Range(0, max).Select(i => Skill(policy, (uint)(10 + i), 10f)).ToArray();
    Check(full.All(u => u.Shown && u.HasSlot) && policy.Playing == max, "every slot is for them");
    Check(!Skill(policy, 22, 1f).Shown && full.All(u => u.Shown), "full: nobody is thrown out, however near the next is");
    var mixed = new SkillVfxPolicy();
    Skill(mixed, 1, 8f);
    Check(Skill(mixed, 2, 15f).HasSlot && !Skill(mixed, 3, 15f).Shown && mixed.Playing == 1 + SkillVfxPolicy.FarSlots, "those farther than most share one slot");
    Check(Skill(mixed, 4, 8f).HasSlot && Skill(mixed, 5, 8f).HasSlot && mixed.Playing == max, "the near ones have the rest");
    foreach (var atPlayer in new[] { false, true })
    {
        var auto = policy.Begin(30, 1, true, atPlayer, 300f)!;
        auto.Contact(false, last: true);
        Check(auto.Shown && !auto.HasSlot && policy.Playing == max, "an auto-attack is always shown, from any distance, and takes no slot");
        Check(auto.Strike() == (true, true) && auto.Strike() == (true, true), "each of its contacts shows its files, as in All");
        Check(auto.Due(impact: true, targetIsPlayer: true) == MotionEffect.Play, "and its motion plays them all");
    }
}

// ---- At the player. ----
{
    var policy = new SkillVfxPolicy();
    for (uint i = 0; i < max; i++) Skill(policy, 100 + i, 5f);
    var all = Enumerable.Range(0, 10).Select(i => Skill(policy, (uint)i, 45f, atPlayer: true)).ToArray();
    Check(all.All(u => u.Shown && !u.HasSlot), "any number, from any distance, without a slot");
    foreach (var u in all) u.Contact(true, last: true);
    Check(all.All(u => u is { Shown: true, HitsPlayer: true, HasSlot: false }) && policy.Playing == max, "a hit or a guard: shown to the end");

    // Misses with every slot taken: the motion plays on, nothing more is added.
    var missed = Skill(policy, 50, 8f, atPlayer: true);
    missed.Contact(false, last: true);
    Check(!missed.Shown && missed.Due(false, true) == MotionEffect.Play && missed.Due(true, true) == MotionEffect.Drop && missed.Due(true, false) == MotionEffect.Play,
        "a miss without a slot: its motion goes on, the impact on the player is left out");
    var free = new SkillVfxPolicy();
    var second = Skill(free, 50, 8f, atPlayer: true);
    second.Contact(false, last: true);
    Check(second is { Shown: true, HasSlot: true }, "a miss with a free slot takes it");
    var far = Skill(free, 51, 25f, atPlayer: true);
    far.Contact(false, last: true);
    Check(!far.Shown, "but not from beyond 20 m");

    // Aimed at someone else; the player walks into the area, with every slot taken.
    var caught = Skill(policy, 60, 18f);
    Check(!caught.Shown && caught.Waits && caught.Due(false, false) == MotionEffect.Wait, "nothing yet, its motion's effects wait");
    caught.Contact(true, last: true);
    Check(caught is { Shown: true, HasSlot: false } && caught.Due(false, false) == MotionEffect.Play && caught.Due(true, false) == MotionEffect.OnPlayer && caught.Strike() == (true, true),
        "shown from the strike on, with the impact on the player");
    var holder = Skill(free, 61, 5f);
    Check(holder.HasSlot, "one with a slot");
    holder.Contact(true, last: true);
    Check(holder is { Shown: true, HasSlot: false }, "that hits the player gives it back");
    var refused = Skill(policy, 62, 18f);
    refused.Contact(false, last: true);
    Check(!refused.Waits && refused.Due(false, false) == MotionEffect.Drop, "one that hits others only drops what waited");
    var gone = Skill(policy, 63, 18f);
    policy.Tick(0.02f);
    policy.Tick(0.02f);
    Check(!gone.Waits, "nothing waits for a telegraph that is gone");
}

// ---- Swings of several contacts. ----
{
    var policy = new SkillVfxPolicy();
    for (uint i = 0; i < max; i++) Skill(policy, 100 + i, 5f);
    var late = Skill(policy, 1, 5f, atPlayer: true);
    late.Contact(false, last: false);
    Check(late.Shown, "an early contact that misses decides nothing");
    late.Contact(true, last: true);
    Check(late is { Shown: true, HitsPlayer: true } && late.Strike() == (true, true), "the one that hits shows everything");
    Check(late.Strike() == (false, false), "once");
    var early = Skill(policy, 2, 5f, atPlayer: true);
    early.Contact(true, last: false);
    early.Strike();
    early.Contact(false, last: true);
    Check(early.Shown && early.Strike() == (false, false), "a later miss takes nothing back");
    var others = Skill(policy, 3, 5f, atPlayer: true);
    others.Contact(false, last: false);
    Check(others.Strike() == (true, true), "an area that strikes others first");
    others.Contact(true, last: true);
    Check(others.Strike() == (false, true), "still shows its impact on the player");
}

// ---- One impact. ----
Check(SkillVfxPolicy.ImpactTarget([5, 6, Player, 8], Player, false) == Player, "the player's impact is the one shown");
Check(SkillVfxPolicy.ImpactTarget([5, 6], Player, hitsPlayer: true) == Player && SkillVfxPolicy.ImpactTarget([], Player, true) == Player, "also when guarded");
Check(SkillVfxPolicy.ImpactTarget([5, 6, 8], Player, false) == 5, "else the main target's");
Check(SkillVfxPolicy.ImpactTarget([], Player, false) == 0, "nobody struck");

// ---- One use from start to end; two uses of one caster. ----
{
    const float dt = 1f / 60f;
    var policy = new SkillVfxPolicy();
    void Run(float seconds, SkillUse? held = null) { for (var t = 0f; t < seconds; t += dt) { policy.Tick(dt); held?.Hold(); } }

    var first = Skill(policy, 1, 5f);
    Run(5f, first);
    Check(first.Shown && policy.Current(1) == first, "held while it winds up");
    first.Play(3f);
    Run(2.9f);
    Check(first.Shown, "its effects still play");
    var second = Skill(policy, 1, 5f);
    Check(second != first && policy.Current(1) == second && policy.Playing == 2, "its next skill is another use and the first plays on");
    Run(0.2f, second);
    Check(!first.Shown && second.Shown && policy.Playing == 1, "the first is freed when its effects end");
    Run(3 * dt);
    Check(!second.Shown && policy.Playing == 0, "interrupted or dead while winding up: freed at once");

    var stuck = Skill(policy, 1, 5f);
    Run(SkillVfxPolicy.MaxHoldSeconds + 0.1f, stuck);
    Check(!stuck.Shown && policy.Playing == 0, "nothing holds a slot for ever");
    var hitch = Skill(policy, 1, 5f);
    for (var i = 0; i < 10; i++) { policy.Tick(1f); hitch.Hold(); }
    Check(hitch.Shown, "long frames do not lose the slot");
    policy.Reset();
    hitch.Hold();
    hitch.Play(5f);
    policy.Tick(dt);
    Check(!hitch.Shown && policy.Playing == 0 && policy.Current(1) == null, "reset frees everything, and a late call revives nothing");
}
Console.WriteLine("Rules passed.");
SameAsAll.Run(Check);

// ---- Simulated battles. ----
foreach (var opening in new[] { false, true })
{
    // The long fight has everyone's cooldowns spread out; in the opening everyone is ready at once and most are down after 8 s.
    var (seeds, seconds) = opening ? (40, 8f) : (5, 120f);
    Console.WriteLine();
    Console.WriteLine($"{(opening ? "First 8 s" : "120 s")}, per 10 s            | skills that miss the player, shown    | skills that hit the player | files started (most alive)");
    Console.WriteLine($"{"",-32}| {"<= 12 m",-12}{"12-20 m",-12}{"> 20 m",-13}| {"shown",-27}| {"All",-14}{"Limited",-14}{"skills",-14}{"human autos",-14}{"monster autos",-14}");
    foreach (var side in new[] { 10, 20 })
    foreach (var monsters in new[] { false, true })
    foreach (var onPlayer in new[] { 3, 10 })
    {
        var sum = new Tally();
        foreach (var fps in new[] { 30, 60, 144 })
            for (var seed = 1; seed <= seeds; seed++) new Battle(seed, side, monsters, onPlayer, opening, fps, Check).Run(seconds, sum);
        var tens = opening ? seeds * 3f : seeds * 3 * seconds / 10f;
        string F(Files f) => $"{f.Started / tens:F0} ({f.Peak})";
        Console.WriteLine($"{side}v{side} {(monsters ? "monsters" : "humans"),-8} {onPlayer,2} on the player | " +
            $"{$"{sum.NearShown / tens:F1} of {sum.Near / tens:F1}",-12}{$"{sum.MiddleShown / tens:F1} of {sum.Middle / tens:F1}",-12}{$"0 of {sum.Beyond / tens:F1}",-13}| " +
            $"{$"{sum.HitsShown / tens:F1} of {sum.HitsPlayer / tens:F1} = {100.0 * sum.HitsShown / sum.HitsPlayer:F0} %",-27}| " +
            $"{F(sum.All),-14}{F(sum.Limited),-14}{F(sum.Skills),-14}{F(sum.HumanAutos),-14}{F(sum.MonsterAutos),-14}");
        Check(sum.HitsShown == sum.HitsPlayer, "every skill that hits the player is shown in full");
        Check(sum.Limited.Started < sum.All.Started && sum.Limited.Peak < sum.All.Peak, "fewer effects than All");
        Check(sum.NearShown * (long)sum.Middle > sum.MiddleShown * (long)sum.Near, "near skills are preferred");
    }
}
Console.WriteLine("Skill effect policy passed.");
