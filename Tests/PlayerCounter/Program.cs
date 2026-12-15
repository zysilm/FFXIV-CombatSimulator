using CombatSimulator.ActionCombat;

// Offline checks of the player's guard and counter rules (CombatSimulator/Action/PlayerCounterRules.cs).
int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
bool Near(float a, float b, float eps = 1e-4f) => MathF.Abs(a - b) <= eps;

// Normal difficulty (Configuration.cs): active 0.22 s, chain window 0.4 s, 3 blocks a press. The guard animation
// (battle/weapon_guard, every weapon and job) is authored at 25 frames = 0.833 s: one guard cycle.
const float Active = 0.22f, Chain = 0.4f, Anim = 25f / 30f;
const int MaxChain = 3;
const float Dt = 1f / 60f;

// The animation's length is read from the timeline file's header.
var tmb = new byte[40];
"TMLB"u8.CopyTo(tmb); "TMDH"u8.CopyTo(tmb.AsSpan(12)); tmb[16] = 16; tmb[20] = 1; tmb[24] = 25;
Check(GuardTimers.TimelineSeconds(tmb) is { } read && Near(read, Anim), "the guard animation's 25 frames are read from its header");
Check(GuardTimers.TimelineSeconds(null) == null && GuardTimers.TimelineSeconds(new byte[40]) == null, "an unreadable timeline gives no length (the caller falls back)");

// Runs the clock one frame; a waiting press opens the guard as PlayerGuardController.Tick does.
(int Ended, bool Opened) Frame(GuardTimers g, float active = Active)
{
    var ended = g.Tick(Dt, out var open);
    if (open) g.Open(active, Anim);
    return (ended, open);
}

// ---- A whiff: locked until the guard animation is over ----
var guard = new GuardTimers();
Check(guard.Press(canGuard: false, Active, Anim) == GuardPress.Dead && guard.CycleRemaining == 0f && !guard.Buffered, "a dead player cannot guard, and nothing is remembered");
Check(guard.Press(true, Active, Anim) == GuardPress.Opened, "a free guard opens at the press");
Check(guard.IsActive && Near(guard.Active, Active) && Near(guard.CycleRemaining, Anim), "the active window at the start of one guard animation");
var ended = -1;
var frames = 0;
while (guard.IsActive) { ended = Frame(guard).Ended; frames++; }
Check(frames == 14 && ended == 0, $"an empty guard's window shuts after the active window ({frames} frames, chain {ended})");
Check(guard.IsRecovering && Near(guard.CycleRemaining, Anim - 14 * Dt, 1e-3f), "then it recovers for the rest of the animation");
// No press: nothing happens, the cycle just ends.
var opened = false;
while (guard.CycleRemaining > 0f) { opened |= Frame(guard).Opened; frames++; }
Check(frames is 50 or 51 && !opened && !guard.IsActive, $"the whiff locks the guard for the animation's 0.833 s ({frames} frames) and no guard starts by itself");
for (var i = 0; i < 120; i++) opened |= Frame(guard).Opened;
Check(!opened && guard.CycleRemaining == 0f, "no press, nothing, however long");
Check(guard.Press(true, Active, Anim) == GuardPress.Opened, "free again once the animation is over");

// ---- A press during the recovery: the guard starts exactly when the cycle ends ----
guard.Reset();
guard.Press(true, Active, Anim);
for (var i = 0; i < 30; i++) Frame(guard); // 0.5 s in: window shut, animation still playing
Check(guard.IsRecovering && guard.Press(true, Active, Anim) == GuardPress.Buffered && guard.Buffered, "a press while recovering is remembered");
Check(!guard.IsActive, "it does not open the guard yet (the recovery is real)");
Check(guard.Press(true, Active, Anim) == GuardPress.AlreadyBuffered, "mashing keeps the one slot");
frames = 30; var openedAt = -1;
for (var i = 0; i < 60 && openedAt < 0; i++)
{
    var before = guard.CycleRemaining;
    var f = Frame(guard);
    frames++;
    if (f.Opened) { openedAt = frames; Check(before > 0f && before <= Dt + 1e-5f, "it opens on the very frame the cycle ends"); }
    else Check(!guard.IsActive, "not before the cycle ends");
}
Check(openedAt is 50 or 51, $"the buffered guard opens at the end of the animation (frame {openedAt})");
Check(guard.IsActive && Near(guard.Active, Active) && Near(guard.CycleRemaining, Anim) && !guard.Buffered && guard.ChainCount == 0, "a buffered guard is a normal guard: same window, same cycle, the slot is empty again");
// It absorbs like any guard.
Check(guard.Absorb(MaxChain, Chain, Anim) == -1 && guard.ChainCount == 1, "a buffered guard blocks");

// ---- A press during the active window is remembered too ----
guard.Reset();
guard.Press(true, Active, Anim);
Frame(guard); Frame(guard);
Check(guard.IsActive && guard.Press(true, Active, Anim) == GuardPress.Buffered, "a press while the guard is open is remembered");
opened = false; frames = 2;
while (!opened) { opened = Frame(guard).Opened; frames++; Check(frames < 60, "the buffered guard never opened"); }
Check(frames is 50 or 51, $"and opens when that guard's animation is over (frame {frames})");
// One press, one guard: nothing waits after it.
opened = false;
while (guard.CycleRemaining > 0f) opened |= Frame(guard).Opened;
for (var i = 0; i < 30; i++) opened |= Frame(guard).Opened;
Check(!opened, "one buffered press gives one guard");
// Death clears the slot.
guard.Press(true, Active, Anim); guard.Press(true, Active, Anim);
guard.Reset();
for (var i = 0; i < 60; i++) Check(!Frame(guard).Opened, "a reset (death, battle end) forgets the waiting press");

// ---- A chain: each block replays the animation; free again when the last pose is over ----
guard.Reset();
guard.Press(true, Active, Anim);
for (var i = 0; i < 6; i++) Frame(guard); // 0.1 s in
Check(guard.Absorb(MaxChain, Chain, Anim) == -1 && guard.ChainCount == 1 && Near(guard.Active, Chain) && Near(guard.Animation, Anim), "the first block keeps the guard open and replays the pose");
for (var i = 0; i < 6; i++) Frame(guard);
Check(guard.Absorb(MaxChain, Chain, Anim) == -1 && guard.ChainCount == 2, "the second block");
for (var i = 0; i < 6; i++) Frame(guard);
Check(guard.Absorb(MaxChain, Chain, Anim) == 3, "the third block ends the chain with its count");
Check(!guard.IsActive && guard.ChainCount == 0 && guard.LastChainCount == 3, "the capped chain's window is shut");
Check(guard.IsRecovering && Near(guard.CycleRemaining, Anim), "after a capped chain: locked for one guard animation from the last block");
Check(guard.Press(true, Active, Anim) == GuardPress.Buffered, "a press after the chain waits for that pose");
frames = 0; opened = false;
while (!opened) { opened = Frame(guard).Opened; frames++; Check(frames < 60, "never opened after the chain"); }
Check(frames is 50 or 51, $"and opens when it is over ({frames} frames after the last block)");
// A chain that lapses reports its count once; the guard is free when the last block's pose is over.
guard.Reset();
guard.Press(true, Active, Anim);
guard.Absorb(MaxChain, Chain, Anim);
ended = -1; var reports = 0; frames = 0; var lapsedAt = 0;
while (guard.CycleRemaining > 0f) { var e = Frame(guard).Ended; frames++; if (e >= 0) { ended = e; reports++; lapsedAt = frames; } }
Check(ended == 1 && reports == 1 && lapsedAt == 24, $"a lapsed chain reports its count once, when the chain window (0.4 s) shuts (frame {lapsedAt})");
Check(frames is 50 or 51, $"and the guard is free one animation after the last block ({frames} frames)");

// ---- Mashing cannot hold the guard up ----
// A press every frame for 20 s: the guard is open only for the active window of each cycle.
foreach (var (name, active) in new[] { ("Easy", 0.3f), ("Normal", 0.22f), ("Hard", 0.15f) })
{
    guard.Reset();
    int open = 0, total = 1200, starts = 0;
    for (var i = 0; i < total; i++)
    {
        if (guard.Press(true, active, Anim) == GuardPress.Opened) starts++;
        if (Frame(guard, active).Opened) starts++;
        if (guard.IsActive) open++;
    }
    var share = open / (float)total;
    Check(share < 0.45f && Near(share, active / Anim, 0.03f), $"{name}: mashing covers {share:P0}, the active window's share of the cycle");
    Check(starts is >= 23 and <= 24, $"{name}: one guard a cycle ({starts} in 20 s)");
    if (args.Contains("--table")) Console.WriteLine($"mash {name}: active {active:F2} s of {Anim:F3} s = {share:P1} covered, {starts} guards in 20 s");
}

// ---- Guarding during the player's own attacks ----
// A skill of 1.2 s is pressed; 0.3 s in (the old lockout ran to 70% = 0.84 s) the guard is pressed: it opens,
// because only the guard's own cycle decides.
var skill = new PlayerSkillWindow();
guard = new GuardTimers();
skill.Begin(actionId: 31, duration: 1.2f);
for (var i = 0; i < 18; i++) { skill.Tick(Dt); Frame(guard); }
Check(skill.InProgress && guard.Press(true, Active, Anim) == GuardPress.Opened, "guard accepted mid-skill");
Check(skill.InProgress && Near(skill.Remaining, 1.2f - 18 * Dt, 1e-3f), "guarding does not end the skill");

// ---- The skill in progress and its one counter ----
Check(skill.CounterAvailable, "a guard that succeeds mid-skill earns a counter");
skill.TakeCounter();
Check(!skill.CounterAvailable && skill.InProgress, "one counter per skill use: later chain guards earn nothing");
for (var i = 0; i < 80; i++) skill.Tick(Dt);
Check(!skill.InProgress && !skill.CounterAvailable, "the window closes at the end of the skill's animation");
// The next use of a skill earns its own.
skill.Begin(31, 1.2f);
Check(skill.CounterAvailable && skill.ActionId == 31 && Near(skill.Duration, 1.2f), "a new skill use has its own counter");
// The window is the skill's animation, from the press: open on the first frame, shut right after the last.
skill.Begin(45, 0.5f);
Check(skill.CounterAvailable, "open at the press");
for (var i = 0; i < 29; i++) skill.Tick(Dt);
Check(skill.CounterAvailable, "open until the animation ends");
skill.Tick(Dt); skill.Tick(Dt);
Check(!skill.CounterAvailable, "shut after the animation");
// A basic attack is not a skill: it opens no window (ActionModeController.BasicAttack never calls Begin), so a
// guard that succeeds during it finds nothing in progress.
var basic = new PlayerSkillWindow();
Check(!basic.InProgress && !basic.CounterAvailable, "a basic attack gives no counter");
// Death or the end of the battle clears it.
skill.Begin(45, 2f);
skill.Clear();
Check(!skill.CounterAvailable && skill.ActionId == 0, "cleared");

// ---- The multiplier from the guard ring ----
// The ring closes over the strike's windup at the enemy's animation speed: closes per second = speed / windup.
Check(Near(GuardRing.ShrinkSpeed(2f, 1f), 0.5f) && Near(GuardRing.ShrinkSpeed(0.3f, 1f), 3.3333f, 1e-3f), "shrink speed is 1 / shrink time");
Check(Near(GuardRing.ShrinkSpeed(1f, 2f), 2f), "a faster animation closes the ring faster");
Check(Near(GuardRing.ShrinkSpeed(1f, 0f), 1f) && Near(GuardRing.ShrinkSpeed(1f, float.NaN), 1f), "an unusable animation speed counts as 1");
Check(Near(GuardRing.ShrinkSpeed(0f, 1f), 1f / GuardRing.FastestShrinkSeconds), "no windup is the fastest ring");
// Endpoints: the slowest ring (a strike cued at frame 60, 2.0 s) gives 1.5, the fastest (frame 9, 0.3 s) 4.0.
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(60 / 30f, 1f)), 1.5f), "slowest ring: x1.5");
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(9 / 30f, 1f)), 4.0f), "fastest ring: x4.0");
// Clamped outside the range.
Check(GuardRing.CounterMultiplier(0.01f) == 1.5f && GuardRing.CounterMultiplier(0f) == 1.5f && GuardRing.CounterMultiplier(-3f) == 1.5f, "never below 1.5");
Check(GuardRing.CounterMultiplier(50f) == 4.0f && GuardRing.CounterMultiplier(float.PositiveInfinity) == 1.5f, "never above 4.0; a broken speed gives the least");
Check(GuardRing.CounterMultiplier(float.NaN) == 1.5f, "NaN gives the least");
// Monotonic: a faster ring never pays less, over every strike frame a windup can have (9..60) and beyond.
var previous = 0f;
for (var frame = 90; frame >= 1; frame--)
{
    var n = GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(frame / 30f, 1f));
    Check(n >= previous && n is >= 1.5f and <= 4.0f, $"monotonic at frame {frame}");
    previous = n;
}
// Linear in the ring's speed: halfway between the slowest and the fastest speed pays halfway.
var slow = 1f / GuardRing.SlowestShrinkSeconds;
var fast = 1f / GuardRing.FastestShrinkSeconds;
Check(Near(GuardRing.CounterMultiplier((slow + fast) / 2f), 2.75f), "linear in the speed");
// The values the report quotes (windup seconds -> multiplier).
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(20 / 30f, 1f)), 2.382f, 2e-3f), "the commonest monster cue (frame 20): x2.38");
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(30 / 30f, 1f)), 1.941f, 2e-3f), "frame 30: x1.94");
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(0.39f, 1f)), 3.321f, 2e-3f), "uncued strike, Normal (0.39 s): x3.32");
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(0.6f, 1f)), 2.529f, 2e-3f), "uncued strike, Easy (0.6 s): x2.53");
Check(Near(GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(0.3f, 1f)), 4.0f), "uncued strike, Hard (0.3 s): x4.0");

// ---- The weapon comes out during a fight and stays out (CombatSimulator/Action/PlayerWeaponDraw.cs) ----
Check(PlayerWeaponDraw.Decide(true, null, drawnOnModel: false, gameHoldsDrawn: false, drawPending: false) == WeaponDrawStep.GameDraw,
    "sheathed in a fight: the game's own draw");
Check(PlayerWeaponDraw.Decide(true, null, true, true, false) == WeaponDrawStep.None, "already out: nothing (every later guard, attack or hit)");
Check(PlayerWeaponDraw.Decide(true, null, false, false, drawPending: true) == WeaponDrawStep.None, "a draw on its way is not asked for twice");
Check(PlayerWeaponDraw.Decide(true, null, false, gameHoldsDrawn: true, false) == WeaponDrawStep.ShowDrawn,
    "the game holds it out but the model shows it sheathed: only the model is brought in line, no second draw");
Check(PlayerWeaponDraw.Decide(canDraw: false, null, false, false, false) == WeaponDrawStep.None, "no fight, dead, captive or a ragdoll: never");
Check(PlayerWeaponDraw.Decide(true, "mounted", false, false, false) == WeaponDrawStep.None, "mounted (or sitting, in an event...): never");
// The user sheathes by hand mid-fight: the model and the game both say sheathed again, so the next blow draws again.
Check(PlayerWeaponDraw.Decide(true, null, false, false, false) == WeaponDrawStep.GameDraw, "sheathed by hand: the next guard, attack or hit draws again");
Check(PlayerWeaponDraw.ShowAfterGameDraw(instant: true, drawnOnModel: false, waited: 0f), "a guard or attack shows the weapon at once if the game's draw has not");
Check(!PlayerWeaponDraw.ShowAfterGameDraw(true, drawnOnModel: true, 0f), "nothing to show when the game's draw already shows");
Check(!PlayerWeaponDraw.ShowAfterGameDraw(false, false, PlayerWeaponDraw.DrawShowsWithin - 0.01f), "a hit's draw animation is given its time");
Check(PlayerWeaponDraw.ShowAfterGameDraw(false, false, PlayerWeaponDraw.DrawShowsWithin), "then shown by hand if it never showed");
Check(PlayerWeaponDraw.SheatheOnRestore(drawnBeforeFight: false, gameHoldsDrawn: true), "sheathed before the fight, drawn by it: sheathed through the game at the end");
Check(!PlayerWeaponDraw.SheatheOnRestore(drawnBeforeFight: true, gameHoldsDrawn: true), "drawn before the fight: left out");
Check(!PlayerWeaponDraw.SheatheOnRestore(false, gameHoldsDrawn: false), "already sheathed: nothing sent");

if (args.Contains("--table"))
    foreach (var frame in new[] { 9, 10, 12, 15, 20, 25, 30, 35, 40, 45, 50, 60 })
        Console.WriteLine($"frame {frame,2}  {frame / 30f:F2} s  {GuardRing.ShrinkSpeed(frame / 30f, 1f):F2} closes/s  x{GuardRing.CounterMultiplier(GuardRing.ShrinkSpeed(frame / 30f, 1f)):F2}");

Console.WriteLine($"PlayerCounter: {checks} checks passed.");
