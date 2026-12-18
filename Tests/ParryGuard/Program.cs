using System.Numerics;
using CombatSimulator.ActionCombat;
using CombatSimulator.Gui;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Rules = CombatSimulator.ActionCombat.TelegraphGuardRules;
using Step = CombatSimulator.ActionCombat.TelegraphStrikeStep;
using L = CombatSimulator.Gui.ParryRewardLayout;

// Offline checks of the parry circle: who an enemy telegraph threatens and how it resolves against the player's
// guard (CombatSimulator/Action/TelegraphGuardRules.cs), and the ring's sizes on screen (Gui/ParryRingLayout.cs).
int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception("Check failed: " + message); }
bool Near(float a, float b, float eps = 1e-4f) => MathF.Abs(a - b) <= eps;

const float Dt = 1f / 60f;
const float LateTolerance = 0.12f; // Normal's GuardLateTolerance order of size; any positive grace works the same.
const ulong PlayerId = 1, CompanionId = 2, OtherId = 3;

// An enemy at the origin facing +Z, its target 2 m in front.
var enemy = Vector3.Zero;
var front = new Vector3(0f, 0f, 2f);
var beside = new Vector3(0.8f, 0f, 2f);       // next to the target, inside a 90° swing
var behind = new Vector3(0f, 0f, -3f);        // behind the enemy: outside any frontal area
var nearTarget = new Vector3(1.5f, 0f, 2f);   // within the 2.5 m single-target circle on the target

TelegraphShape Swing(Vector3 target) => EnemyAttackArea.Snapshot(null, 0f, enemy, 0.5f, target, meleeSwing: true, swingReach: 3f);
TelegraphShape Ranged(Vector3 target) => EnemyAttackArea.Snapshot(null, 0f, enemy, 0.5f, target, meleeSwing: false, swingReach: 3f);
TelegraphShape CasterCircle(Vector3 target) => EnemyAttackArea.Snapshot(
    new ActionArea(AoeShape.CircleSelf, 2, 6f, 0f, 0f, 0f), 0f, enemy, 0.5f, target, meleeSwing: false, swingReach: 3f);

Check(Swing(front).IsArea && EnemyAttackArea.HitArea(Swing(front)) != null, "a melee swing is an area (frontal cone)");
Check(EnemyAttackArea.HitArea(Ranged(front)) == null, "a ranged single-target attack has no area");
Check(Ranged(front).Contains(nearTarget), "the drawn single-target circle covers a body beside the target");

// One contact, frame by frame, as TelegraphSystem.Tick plays it from the strike moment: the primary's and the
// player's positions and the guard per frame; the grace; who stands in the area. Returns what the strike did.
(TelegraphOutcome Outcome, TelegraphOutcome Player, HashSet<ulong> Struck, bool Guarded, bool Threatened, int Frame) Contact(
    TelegraphShape shape, bool targetIsPlayer,
    Func<int, Vector3> primary, Func<int, Vector3> player, Func<int, bool> guardUp,
    float grace = LateTolerance, bool playerAlive = true, (ulong Id, Vector3 Pos)[]? others = null)
{
    var targetId = targetIsPlayer ? PlayerId : CompanionId;
    var inGrace = false;
    var remaining = 0f;
    // The ring shows exactly while the strike reaches the player (ActiveTelegraph.PlayerThreatened => PlayerInStrike).
    var threatenedAtStart = Rules.PlayerInStrike(targetIsPlayer, shape, playerAlive, player(0));
    for (var f = 0; f < 600; f++)
    {
        var pp = player(f);
        var inStrike = Rules.PlayerInStrike(targetIsPlayer, shape, playerAlive, pp);
        var primaryInside = shape.Contains(targetIsPlayer ? pp : primary(f));
        var guard = inStrike && guardUp(f);
        Step step;
        if (!inGrace)
        {
            step = Rules.AtStrike(primaryInside, inStrike, guard, grace);
            if (step == Step.OpenGrace) { inGrace = true; remaining = grace; continue; }
        }
        else
        {
            if (!guard) remaining -= Dt;
            step = Rules.InGrace(primaryInside, inStrike, guard, remaining <= 0f);
            if (step == Step.Wait) continue;
        }

        // The strike, as HitSettlement resolves it: a real area takes everyone standing in it (the primary only if
        // it stayed inside) but the one a guard spares; with no area only the primary, and only on a hit.
        var guarded = step == Step.PlayerGuards;
        var spared = guarded ? Rules.GuardSpares(targetIsPlayer, targetId, PlayerId) : 0UL;
        var struck = new HashSet<ulong>();
        var bodies = new List<(ulong Id, Vector3 Pos)>();
        if (playerAlive) bodies.Add((PlayerId, pp));
        if (!targetIsPlayer) bodies.Add((CompanionId, primary(f)));
        if (others != null) bodies.AddRange(others);
        if (EnemyAttackArea.HitArea(shape) is { } area)
        {
            foreach (var (id, pos) in bodies)
                if (id != spared && area.Contains(pos)) struck.Add(id);
        }
        else if (step == Step.Hit)
            struck.Add(targetId);

        var outcome = step switch
        {
            Step.PlayerGuards => Rules.GuardedOutcome(targetIsPlayer, primaryInside),
            Step.Hit => TelegraphOutcome.Hit,
            _ => TelegraphOutcome.Dodged,
        };
        return (outcome, Rules.PlayerOutcome(outcome, guarded, targetIsPlayer, inStrike), struck, guarded, threatenedAtStart, f);
    }
    throw new Exception("contact never resolved");
}
Func<int, Vector3> At(Vector3 p) => _ => p;
Func<int, bool> Never = _ => false, Always = _ => true;
Func<int, bool> From(int frame) => f => f >= frame;

// ---- 1. Aimed at the player: as before ----
var r = Contact(Swing(front), true, At(front), At(front), Always, others: new[] { (CompanionId, beside) });
Check(r.Guarded && r.Outcome == TelegraphOutcome.Guarded && r.Player == TelegraphOutcome.Guarded && r.Frame == 0,
    "player primary, guard up at the strike: guarded at once");
Check(!r.Struck.Contains(PlayerId) && r.Struck.Contains(CompanionId), "the guard spares the player; a companion beside still takes the swing");
r = Contact(Swing(front), true, At(front), At(front), Never);
Check(!r.Guarded && r.Outcome == TelegraphOutcome.Hit && r.Player == TelegraphOutcome.Hit && r.Struck.SetEquals(new[] { PlayerId }),
    "player primary, no guard: hit after the grace");
Check(r.Frame >= (int)(LateTolerance / Dt) - 1, $"the hit waits out the late-guard grace ({r.Frame} frames)");
r = Contact(Swing(front), true, At(front), At(front), From(4));
Check(r.Guarded && r.Outcome == TelegraphOutcome.Guarded && r.Frame == 4, "player primary, guard in the grace: guarded");
r = Contact(Swing(front), true, At(behind), At(behind), Always);
Check(!r.Threatened && !r.Guarded && r.Outcome == TelegraphOutcome.Dodged && r.Player == TelegraphOutcome.Dodged && r.Frame == 0 &&
      r.Struck.Count == 0, "player primary stepped out: no ring, dodged at once, a raised guard does not count, nobody struck");
r = Contact(Ranged(front), true, At(front), At(front), Always);
Check(r.Threatened && r.Guarded && r.Outcome == TelegraphOutcome.Guarded && r.Struck.Count == 0,
    "ranged single-target on the player: the player's to guard, nobody struck");
r = Contact(Ranged(front), true, At(front), At(front), Never);
Check(r.Outcome == TelegraphOutcome.Hit && r.Struck.SetEquals(new[] { PlayerId }), "ranged single-target on the player, no guard: the player alone is hit");

// The new decision equals the old one (TelegraphSystem before) for every attack aimed at the player, and for every
// attack aimed at someone else while the player is not in its area.
foreach (var inside in new[] { false, true })
foreach (var guard in new[] { false, true })
foreach (var grace in new[] { 0f, 0.1f })
{
    var old = inside && guard ? Step.PlayerGuards : !inside ? Step.Dodge : grace <= 0f ? Step.Hit : Step.OpenGrace;
    Check(Rules.AtStrike(inside, inside, inside && guard, grace) == old, $"player primary: unchanged at the strike (inside {inside}, guard {guard}, grace {grace})");
    var oldOther = !inside ? Step.Dodge : grace <= 0f ? Step.Hit : Step.OpenGrace;
    Check(Rules.AtStrike(inside, false, false, grace) == oldOther, $"companion primary, player not in the area: unchanged (inside {inside}, grace {grace})");
    foreach (var over in new[] { false, true })
    {
        var oldGrace = inside && guard ? Step.PlayerGuards : !over ? Step.Wait : inside ? Step.Hit : Step.Dodge;
        Check(Rules.InGrace(inside, inside, inside && guard, over) == oldGrace, $"player primary: unchanged in the grace (inside {inside}, guard {guard}, over {over})");
    }
}

// ---- 2. Aimed at a companion, the player in its area ----
r = Contact(Swing(front), false, At(front), At(beside), Always);
Check(r.Threatened, "companion primary, player in the swing: the player is shown the ring");
Check(r.Guarded && r.Frame == 0, "...and guards it at the strike");
Check(r.Outcome == TelegraphOutcome.Hit && r.Player == TelegraphOutcome.Guarded,
    "the attack's own outcome stays a hit on the companion; the player's is the guard");
Check(r.Struck.SetEquals(new[] { CompanionId }), "the guard protects the player alone: the companion is still struck");
r = Contact(Swing(front), false, At(front), At(beside), Always, others: new[] { (OtherId, new Vector3(-0.8f, 0f, 2f)) });
Check(r.Struck.SetEquals(new[] { CompanionId, OtherId }), "everyone else in the area is struck too");
r = Contact(Swing(front), false, At(front), At(beside), Never);
Check(!r.Guarded && r.Outcome == TelegraphOutcome.Hit && r.Player == TelegraphOutcome.Hit &&
      r.Struck.SetEquals(new[] { PlayerId, CompanionId }), "player in the area, no guard: hit with the companion, as before");
Check(r.Frame >= (int)(LateTolerance / Dt) - 1, "...after the same late-guard grace");
r = Contact(Swing(front), false, At(front), At(beside), From(5));
Check(r.Guarded && r.Frame == 5 && r.Outcome == TelegraphOutcome.Hit && r.Struck.SetEquals(new[] { CompanionId }),
    "guard in the grace: guarded, the companion still struck");
r = Contact(CasterCircle(front), false, At(front), At(behind), Always);
Check(r.Threatened && r.Guarded && r.Struck.SetEquals(new[] { CompanionId }), "a skill's caster circle reaches the player behind the enemy: guardable");

// The companion stepped out but the player stands in it: the grace still opens for the player.
r = Contact(Swing(front), false, At(new Vector3(0f, 0f, 9f)), At(beside), Never);
Check(r.Frame > 0 && r.Outcome == TelegraphOutcome.Dodged && r.Player == TelegraphOutcome.Hit && r.Struck.SetEquals(new[] { PlayerId }),
    "companion out, player in, no guard: the companion dodges, the player is hit after the grace");
r = Contact(Swing(front), false, At(new Vector3(0f, 0f, 9f)), At(beside), From(3));
Check(r.Guarded && r.Outcome == TelegraphOutcome.Dodged && r.Player == TelegraphOutcome.Guarded && r.Struck.Count == 0,
    "companion out, player guards in the grace: nobody struck, the companion's outcome a dodge");

// ---- 3. The player outside the area: no ring, no guard ----
r = Contact(Swing(front), false, At(front), At(behind), Always);
Check(!r.Threatened && !r.Guarded && r.Outcome == TelegraphOutcome.Hit && r.Player == TelegraphOutcome.Pending &&
      r.Struck.SetEquals(new[] { CompanionId }), "player behind the enemy: no ring, a raised guard does nothing, nothing shown at the end");
// Stepping out during the grace: the ring goes, the strike misses the player, a guard after does not count.
r = Contact(Swing(front), false, At(front), f => f < 3 ? beside : behind, From(5));
Check(!r.Guarded && r.Outcome == TelegraphOutcome.Hit && r.Player == TelegraphOutcome.Pending && r.Struck.SetEquals(new[] { CompanionId }),
    "player steps out in the grace: not struck, a late guard outside does not count");
// Stepping in during the grace: the ring comes, and a guard counts.
r = Contact(Swing(front), false, At(front), f => f < 3 ? behind : beside, From(4));
Check(!r.Threatened && r.Guarded && r.Struck.SetEquals(new[] { CompanionId }), "player steps in during the grace and guards: guarded");
Check(!Rules.PlayerInStrike(false, Swing(front), playerAlive: false, beside), "a dead player is not in any strike");

// ---- 4. Ranged / magic single-target on a companion: never reaches the player ----
r = Contact(Ranged(front), false, At(front), At(nearTarget), Always);
Check(!r.Threatened && !r.Guarded && r.Outcome == TelegraphOutcome.Hit && r.Player == TelegraphOutcome.Pending &&
      r.Struck.SetEquals(new[] { CompanionId }), "ranged on a companion, player inside its drawn circle: no ring, no guard, the companion alone hit");
Check(!Rules.PlayerInStrike(false, Ranged(front), true, front), "even standing on the companion");

// ---- 5. Multi-hit bursts: the grace is cut to the next contact; every contact is its own guard ----
r = Contact(Swing(front), false, At(front), At(beside), Never, grace: 0f);
Check(r.Frame == 0 && r.Outcome == TelegraphOutcome.Hit && r.Struck.SetEquals(new[] { PlayerId, CompanionId }),
    "burst contact with no grace left: lands at once on both");
r = Contact(Swing(front), false, At(front), At(beside), Always, grace: 0f);
Check(r.Guarded && r.Struck.SetEquals(new[] { CompanionId }), "burst contact with no grace: a raised guard still guards it");
r = Contact(Swing(front), false, At(new Vector3(0f, 0f, 9f)), At(beside), Never, grace: 0f);
Check(r.Frame == 0 && r.Outcome == TelegraphOutcome.Dodged && r.Struck.SetEquals(new[] { PlayerId }),
    "burst contact, no grace, companion out: the player in the area is hit");
// A three-hit swing on the companion, the player guarding the second contact only: one guard success (one counter
// chance raised, as PlayerGuardSucceeded is raised per guarded contact), the companion struck by all three.
var successes = 0;
var companionHits = 0;
var playerHits = 0;
for (var contact = 0; contact < 3; contact++)
{
    var c = Contact(Swing(front), false, At(front), At(beside), contact == 1 ? Always : Never, grace: contact < 2 ? 0.05f : LateTolerance);
    if (c.Guarded) successes++;
    if (c.Struck.Contains(CompanionId)) companionHits++;
    if (c.Struck.Contains(PlayerId)) playerHits++;
}
Check(successes == 1 && companionHits == 3 && playerHits == 2, $"burst: 1 guard, companion struck 3×, player 2× (got {successes}/{companionHits}/{playerHits})");

// ---- 6. Two attacks pending at once: each judged on its own ----
var onPlayer = Contact(Swing(front), true, At(front), At(front), Always);
var onCompanion = Contact(CasterCircle(beside), false, At(beside), At(front), Always);
var elsewhere = Contact(Swing(new Vector3(0f, 0f, -2f)), false, At(new Vector3(0f, 0f, -2f)), At(front), Always);
Check(onPlayer.Guarded && onCompanion.Guarded && !elsewhere.Guarded && onPlayer.Threatened && onCompanion.Threatened && !elsewhere.Threatened,
    "two telegraphs reach the player (both rings drawn, both guarded); one aimed elsewhere does not");

// ---- 7. The player's outcome on the ring ----
Check(Rules.PlayerOutcome(TelegraphOutcome.Dodged, false, true, false) == TelegraphOutcome.Dodged, "player primary: the attack's outcome");
Check(Rules.PlayerOutcome(TelegraphOutcome.Hit, true, false, true) == TelegraphOutcome.Guarded, "a guard shows as the guard");
Check(Rules.PlayerOutcome(TelegraphOutcome.Dodged, false, false, false) == TelegraphOutcome.Pending,
    "companion primary died before the strike (nothing struck): nothing shown");

// ---- 7b. One rule: ring shown ⇔ a guard in the window succeeds ⇔ unguarded, the strike damages the player ----
{
    var shapes = new (string Name, TelegraphShape Shape)[]
    {
        ("swing", Swing(front)), ("ranged", Ranged(front)), ("caster circle", CasterCircle(front)),
        ("swing behind", Swing(new Vector3(0f, 0f, -2f))),
    };
    var spots = new[] { front, beside, behind, nearTarget, new Vector3(0f, 0f, 9f), new Vector3(2.2f, 0f, 2.2f), new Vector3(-1f, 0f, 0.5f) };
    var cases = 0; var ringsShown = 0; var ringsHidden = 0;
    foreach (var (name, shape) in shapes)
    foreach (var targetIsPlayer in new[] { true, false })
    foreach (var spot in spots)
    foreach (var alive in new[] { true, false })
    {
        // Aimed at the player, the primary is the player; else the companion stands on the snapshotted target.
        var guarded = Contact(shape, targetIsPlayer, At(front), At(spot), Always, playerAlive: alive);
        var unguarded = Contact(shape, targetIsPlayer, At(front), At(spot), Never, playerAlive: alive);
        var ring = guarded.Threatened;
        if (alive) { if (ring) ringsShown++; else ringsHidden++; }
        Check(ring == unguarded.Threatened, "the ring does not depend on the guard");
        if (!alive)
        {
            // A dead player: no ring, nothing to guard. (An attack aimed at a dead player never strikes in
            // TelegraphSystem.Tick; this harness does not model that path, so damage is not checked here.)
            Check(!ring && !guarded.Guarded, $"{name}, dead player at {spot}: no ring, no guard");
            cases++;
            continue;
        }
        Check(ring == guarded.Guarded && (guarded.Player == TelegraphOutcome.Guarded) == ring,
            $"{name}, aimed at the player {targetIsPlayer}, player at {spot}, alive {alive}: ring {ring} ⇔ guard succeeds");
        Check(ring == unguarded.Struck.Contains(PlayerId) && (unguarded.Player == TelegraphOutcome.Hit) == ring,
            $"{name}, aimed at the player {targetIsPlayer}, player at {spot}, alive {alive}: ring {ring} ⇔ unguarded it damages the player");
        Check(!guarded.Struck.Contains(PlayerId), "a ring guarded never damages the player");
        cases++;
    }
    Check(cases == shapes.Length * 2 * spots.Length * 2 && ringsShown >= 8 && ringsHidden >= 8, $"every case ran ({ringsShown} with a ring, {ringsHidden} without)");
}

// ---- 7c. Aimed at the player, the player steps out mid-windup and back in ----
{
    // A 1 s windup at 60 fps, frame by frame as TelegraphSystem.Tick updates PlayerInStrike and the overlay steps the
    // ring's fade (ParryRingLayout.ThreatFade) on what it reads.
    const int Windup = 60;
    var shape = Swing(front);
    float? fade = null;
    var fades = new float[Windup];
    var rings = new bool[Windup];
    Vector3 Path(int f) => f < 20 ? front : f < 40 ? behind : front; // out at frame 20, back in at frame 40
    for (var f = 0; f < Windup; f++)
    {
        rings[f] = Rules.PlayerInStrike(true, shape, true, Path(f));
        fade = ParryRingLayout.ThreatFade(fade, rings[f], Dt);
        fades[f] = fade.Value;
    }
    Check(rings[19] && !rings[20] && !rings[39] && rings[40], "threatened while in, not threatened once stepped out, threatened again back in");
    Check(fades[0] == 1f && fades[19] == 1f, "the ring shows at once and stays while the player is in");
    var outFrames = Enumerable.Range(20, 20).First(f => fades[f] == 0f) - 20 + 1;
    Check(outFrames is >= 5 and <= 7, $"stepping out fades the ring out over ~0.1 s ({outFrames} frames)");
    var inFrames = Enumerable.Range(40, 20).First(f => fades[f] == 1f) - 40 + 1;
    Check(inFrames is >= 5 and <= 7, $"stepping back in fades it back in over ~0.1 s ({inFrames} frames)");
    var mono = true;
    for (var f = 21; f < 40; f++) mono &= fades[f] <= fades[f - 1];
    for (var f = 41; f < Windup; f++) mono &= fades[f] >= fades[f - 1];
    Check(mono && fades[20] < 1f && fades[20] > 0f && fades[40] > 0f && fades[40] < 1f, "fade out and in are monotonic and gradual");

    // Out at the strike: no ring, a guard does nothing, no damage.
    var outGuard = Contact(shape, true, At(behind), At(behind), Always);
    var outNoGuard = Contact(shape, true, At(behind), At(behind), Never);
    Check(!outGuard.Threatened && !outGuard.Guarded && outGuard.Player == TelegraphOutcome.Dodged && outGuard.Struck.Count == 0 &&
          !outNoGuard.Struck.Contains(PlayerId), "stepped out at the strike: not threatened, a guard press does nothing, no damage");
    // Back in at the strike: ring, the guard works; unguarded, hit.
    var inGuard = Contact(shape, true, At(Path(Windup - 1)), At(Path(Windup - 1)), Always);
    var inNoGuard = Contact(shape, true, At(Path(Windup - 1)), At(Path(Windup - 1)), Never);
    Check(inGuard.Threatened && inGuard.Guarded && inGuard.Player == TelegraphOutcome.Guarded && !inGuard.Struck.Contains(PlayerId) &&
          inNoGuard.Struck.Contains(PlayerId), "stepped back in: threatened, the guard works, unguarded it hits");
}

// ---- 7d. The ring fade helper ----
{
    Check(ParryRingLayout.ThreatFade(null, true, Dt) == 1f && ParryRingLayout.ThreatFade(null, false, Dt) == 0f,
        "first frame: shown at once when threatening, hidden when not");
    Check(Near(ParryRingLayout.ThreatFade(1f, false, 0.05f), 0.5f) && ParryRingLayout.ThreatFade(1f, false, 0.1f) == 0f &&
          ParryRingLayout.ThreatFade(0f, true, 0.1f) == 1f && Near(ParryRingLayout.ThreatFade(0f, true, 0.025f), 0.25f), "linear over 0.1 s");
    Check(ParryRingLayout.ThreatFade(0f, false, 1f) == 0f && ParryRingLayout.ThreatFade(1f, true, 1f) == 1f, "clamped to 0…1");
    Check(Near(ParryRingLayout.ThreatFade(0.4f, true, 0f), 0.4f) && Near(ParryRingLayout.ThreatFade(0.4f, true, -1f), 0.4f) &&
          Near(ParryRingLayout.ThreatFade(0.4f, true, float.NaN), 0.4f), "no time, negative or NaN dt: unchanged");
    // Reversing mid-fade resumes from where it stands.
    var a = ParryRingLayout.ThreatFade(1f, false, 0.03f);
    var b = ParryRingLayout.ThreatFade(a, true, 0.03f);
    Check(Near(a, 0.7f) && Near(b, 1f), "a fade reversed mid-way resumes from where it stood");
    // At 144 fps and 30 fps, monotonic and done within 0.1 s (+1 frame).
    foreach (var fps in new[] { 30f, 60f, 144f })
    {
        float? v = 1f; var t = 0f; var ok = true;
        while (v > 0f) { var n = ParryRingLayout.ThreatFade(v, false, 1f / fps); ok &= n <= v; v = n; t += 1f / fps; }
        Check(ok && t <= ParryRingLayout.ThreatFadeSeconds + 1f / fps + 1e-4f, $"fade out at {fps} fps monotonic, {t:F3} s");
        v = 0f; t = 0f; ok = true;
        while (v < 1f) { var n = ParryRingLayout.ThreatFade(v, true, 1f / fps); ok &= n >= v; v = n; t += 1f / fps; }
        Check(ok && t <= ParryRingLayout.ThreatFadeSeconds + 1f / fps + 1e-4f, $"fade in at {fps} fps monotonic, {t:F3} s");
    }
}

// ---- 8. Ring sizes on screen ----
// Old: inner = max(6, 0.18 y × px/y), 2.2–2.6 px strokes, glow at 28 % and no outline.
float OldInner(float ppy) => MathF.Max(6f, 0.18f * ppy);
const float OuterStart = 3.2f;
Console.WriteLine("| px per yalm | camera | old inner px | new inner px | new outer start px |");
foreach (var (ppy, label) in new[] { (20f, "very far"), (40f, "far"), (90f, "default"), (180f, "close"), (400f, "very close") })
{
    var inner = ParryRingLayout.InnerRadius(0.18f, ppy);
    Console.WriteLine($"| {ppy,5:0} | {label,-10} | {OldInner(ppy),6:0.0} | {inner,6:0.0} | {ParryRingLayout.OuterRadius(inner, OuterStart, 0f),6:0.0} |");
    Check(inner >= ParryRingLayout.MinInnerRadiusPx && inner >= OldInner(ppy), $"inner ring never smaller than 46 px nor than before ({ppy} px/y)");
}
Check(Near(ParryRingLayout.InnerRadius(0.18f, 400f), 72f), "up close it keeps growing with the character (0.18 y × 400 px/y = 72 px)");
Check(Near(ParryRingLayout.InnerRadius(0.18f, 20f), 46f), "far away it holds at 46 px");
var innerR = 46f;
Check(Near(ParryRingLayout.OuterRadius(innerR, OuterStart, 0f), innerR * OuterStart) && Near(ParryRingLayout.OuterRadius(innerR, OuterStart, 1f), innerR) &&
      ParryRingLayout.OuterRadius(innerR, OuterStart, 0.5f) < ParryRingLayout.OuterRadius(innerR, OuterStart, 0.4f),
    "the outer ring keeps its start scale and shrinks linearly onto the inner");
Check(Near(ParryRingLayout.OuterRadius(innerR, OuterStart, 2f), innerR), "progress past 1 stays on the inner ring");
Check(Near(ParryRingLayout.ChainGuardRadius(innerR, 0f) / innerR, 1.25f) && Near(ParryRingLayout.CountOffset(innerR) / innerR, 2.1f),
    "chain-guard ring and xN count keep their proportions to the inner ring");
Check(Near(ParryRingLayout.Stroke(2.4f), 4f) && ParryRingLayout.Stroke(2.2f) > 3.5f && ParryRingLayout.Stroke(2.6f) < 4.5f,
    "strokes ~4 px (2.2–2.6 authored → 3.7–4.3 px)");
Check(Near(ParryRingLayout.OutlineStroke(4f), 9f) && Near(ParryRingLayout.OutlineOpacity(1f), 0.8f) && Near(ParryRingLayout.OutlineOpacity(0.5f), 0.4f),
    "dark outline = stroke + 5 px at 0.8 opacity, fading with the ring");
var widest = ParryRingLayout.Stroke(3.0f) + ParryRingLayout.GlowExtraPx;
Check(ParryRingLayout.BackingRadius(100f) - 100f >= widest * 0.5f, "the backing disk reaches past the outermost ring's glow");
Check(ParryRingLayout.BackingColor.A is > 0.5f and < 0.7f, "backing ≈ 60 % dark");

// ---- 9. The guard / counter reward (Gui/ParryRewardLayout.cs) ----
{
    // Every phase sampled each 1/240 s up to the end; returns whether everything is zero at/after `end`.
    bool AllGoneFrom(float end, bool counter, float mult)
    {
        for (var t = end; t < end + 1f; t += 1f / 240f)
        {
            if (L.FlashAlpha(t, counter) > 0f || L.InnerRingAlpha(t, counter) > 0f || L.Shockwave(t, counter, mult) != null ||
                L.Shockwave(t, counter, mult, second: true) != null || L.Shard(t, counter, mult) != null || L.Text(t, counter).Alpha > 0f)
                return false;
            if (counter && (L.Streak(t) != null || L.Burst(t) != null || L.EdgeFlash(t, mult).Alpha > 0f))
                return false;
        }
        return true;
    }
    // A shape's opacity never rises after it starts fading (sampled from `from`).
    bool Monotonic(Func<float, float> alpha, float from, float to)
    {
        var prev = float.MaxValue;
        for (var t = from; t <= to; t += 1f / 240f)
        {
            var a = alpha(t);
            if (a > prev + 1e-5f) return false;
            prev = a;
        }
        return true;
    }

    // Guard at the mock times.
    Check(Near(L.FlashAlpha(0f, false), 0.55f) && L.FlashAlpha(0.1f, false) == 0f, "guard flash 0.55 → 0 by 0.1 s");
    Check(Near(L.InnerRingAlpha(0f, false), 1f) && L.InnerRingAlpha(0.35f, false) == 0f, "inner ring 1 → 0 by 0.35 s");
    var w0 = L.Shockwave(0f, false, 0f)!.Value;
    Check(Near(w0.Radius, 1f) && Near(w0.Stroke, 5f) && Near(w0.Alpha, 0.95f), "shockwave starts on the ring, 5 px, 0.95");
    var w1 = L.Shockwave(0.249f, false, 0f)!.Value;
    Check(w1.Radius > 2.05f && w1.Radius <= 2.1f && w1.Stroke < 2.1f && w1.Alpha < 0.01f, $"shockwave → R×2.1, 2 px, 0 by 0.25 s (got {w1.Radius:F3}, {w1.Stroke:F2}, {w1.Alpha:F3})");
    Check(L.Shockwave(0.25f, false, 0f) == null, "shockwave gone at 0.25 s");
    Check(L.Shockwave(0.1f, false, 0f, second: true) == null, "a guard has one shockwave");
    var s0 = L.Shard(0f, false, 0f)!.Value;
    var s1 = L.Shard(0.249f, false, 0f)!.Value;
    Check(L.ShardCount(false, 0f) == 10 && Near(s0.Outer, 1.15f) && s1.Outer > 2.35f && s1.Outer <= 2.4f && L.Shard(0.25f, false, 0f) == null,
        "10 shards fly from R×1.15 to R×2.4, gone by 0.25 s");
    var rising = true; var prevOuter = 0f;
    for (var t = 0f; t < 0.25f; t += 1f / 240f) { var o = L.Shard(t, false, 0f)!.Value; rising &= o.Outer >= prevOuter && o.Inner <= o.Outer; prevOuter = o.Outer; }
    Check(rising, "shards move outward, inner end never past the outer");
    var tx0 = L.Text(0.05f, false); var tx1 = L.Text(0.12f, false);
    Check(tx0.Scale > 1.1f && Near(tx1.Scale, 1f) && L.Text(0.2f, false).Alpha > 0.99f && L.Text(0.34f, false).Alpha < 0.1f && L.Text(0.35f, false).Alpha == 0f,
        "GUARD pops (peak at 0.05 s, settled by 0.12 s), held to 0.2 s, gone by 0.35 s");
    Check(L.Text(0.3f, false).Rise > L.Text(0.1f, false).Rise, "GUARD rises a little");
    Check(AllGoneFrom(L.GuardEnd, false, 0f) && Near(L.GuardEnd, 0.35f), "guard: everything gone by 0.35 s");
    Check(Monotonic(t => L.FlashAlpha(t, false), 0f, 0.4f) && Monotonic(t => L.InnerRingAlpha(t, false), 0f, 0.4f) &&
          Monotonic(t => L.Shockwave(t, false, 0f)?.Alpha ?? 0f, 0f, 0.4f) && Monotonic(t => L.Shard(t, false, 0f)?.Alpha ?? 0f, 0f, 0.4f) &&
          Monotonic(t => L.Text(t, false).Alpha, 0.03f, 0.4f), "guard fades are monotonic");

    // Counter.
    foreach (var m in new[] { 1.5f, 2.4f, 3.0f, 4.0f })
    {
        Check(AllGoneFrom(L.CounterEnd, true, m), $"counter ×{m}: everything gone by 0.5 s");
        for (var t = L.CounterShapesEnd; t < 0.5f; t += 1f / 240f)
            Check(L.InnerRingAlpha(t, true) == 0f && L.Shockwave(t, true, m) == null && L.Shard(t, true, m) == null && L.Streak(t) == null &&
                  L.Burst(t) == null && L.EdgeFlash(t, m).Alpha == 0f, $"counter ×{m}: only the text past 0.35 s");
        Check(Monotonic(t => L.Streak(t)?.Alpha ?? 0f, 0f, 0.5f) && Monotonic(t => L.EdgeFlash(t, m).Alpha, 0f, 0.5f) &&
              Monotonic(t => L.Shockwave(t, true, m)?.Alpha ?? 0f, 0f, 0.5f) && Monotonic(t => L.Burst(t)?.RayAlpha ?? 0f, L.StreakTravel, 0.5f) &&
              Monotonic(t => L.Text(t, true).Alpha, 0.03f, 0.5f), $"counter ×{m}: fades are monotonic");
    }
    Check(Near(L.FlashAlpha(0f, true), 0.70f) && L.Shockwave(0.02f, true, 2f, second: true) == null && L.Shockwave(0.05f, true, 2f, second: true) != null,
        "counter: gold flash; the white second wave starts 0.04 s behind");
    Check(L.Streak(0.035f)!.Value.Head is > 0.5f and < 1f && Near(L.Streak(0.07f)!.Value.Head, 1f) && Near(L.Streak(0f)!.Value.Stroke, 6f) &&
          L.Streak(0.299f)!.Value.Alpha < 0.01f && L.Burst(0.069f) == null && L.Burst(0.07f) != null,
        "streak reaches the enemy at 0.07 s (6 → 2 px), gone by 0.3 s; burst on arrival");
    Check(L.Text(0.3f, true).Alpha > 0.99f && L.Text(0.49f, true).Alpha < 0.1f, "COUNTER text held 0.3 s, gone by 0.5 s");
    Check(L.CounterText(2.38f) == "COUNTER \u00D72.4" && L.CounterText(4f) == "COUNTER \u00D74.0", "COUNTER ×N to one decimal");

    // Scaling with the multiplier: ×1.5 / ×3.0 / ×4.0.
    Check(Near(L.Intensity(1.5f), 0f) && Near(L.Intensity(3f), 0.6f) && Near(L.Intensity(4f), 1f) && L.Intensity(9f) == 1f && L.Intensity(1f) == 0f && L.Intensity(float.NaN) == 0f,
        "intensity 0 at ×1.5, 0.6 at ×3.0, 1 at ×4.0, clamped");
    Check(Near(L.WaveReach(true, 1.5f), 2.4f) && Near(L.WaveReach(true, 3f), 2.88f) && Near(L.WaveReach(true, 4f), 3.2f) && L.WaveReach(true, 1.5f) > L.WaveReach(false, 0f),
        "counter wave reach R×2.4 / 2.88 / 3.2, beyond the guard's 2.1");
    Check(L.ShardCount(true, 1.5f) == 14 && L.ShardCount(true, 3f) == 19 && L.ShardCount(true, 4f) == 22, "counter shards 14 / 19 / 22");
    Check(Near(L.ShardReach(true, 1.5f), 2.8f) && Near(L.ShardReach(true, 4f), 3.2f), "counter shards reach R×2.8 … 3.2");
    var e15 = L.EdgeFlash(0f, 1.5f); var e29 = L.EdgeFlash(0f, 2.99f); var e30 = L.EdgeFlash(0f, 3f); var e40 = L.EdgeFlash(0f, 4f);
    Check(Near(e15.Alpha, 0.30f) && Near(e15.Width, 8f) && Near(e30.Alpha, 0.68f) && Near(e40.Alpha, 0.80f) && Near(e40.Width, 24f),
        $"edge flash 0.30/8 px at ×1.5, 0.68 at ×3.0, 0.80/24 px at ×4.0 (got {e15}, {e30}, {e40})");
    Check(e30.Alpha - e29.Alpha > 0.15f && e30.Width > e29.Width * 1.4f, "at ×3.0 the edge flash steps clearly up");
    Check(L.EdgeFlash(0.249f, 4f).Alpha < 0.01f && L.EdgeFlash(0.25f, 4f).Alpha == 0f, "edge flash gone by 0.25 s");

    // The countered enemy's hitstop and camera punch: × (1 + 0.25·(N − 1.5)), capped.
    Check(Near(L.CounterFeedbackScale(1.5f), 1f) && Near(L.CounterFeedbackScale(3f), 1.375f) && Near(L.CounterFeedbackScale(4f), 1.625f) && Near(L.CounterFeedbackScale(6f), 1.625f),
        "feedback scale 1 / 1.375 / 1.625, held at ×4.0");
    Check(Near(L.CounterHitstopMs(81.53f, 1.5f), 81.53f, 0.01f) && Near(L.CounterHitstopMs(81.53f, 3f), 112.10f, 0.01f) && Near(L.CounterHitstopMs(81.53f, 4f), 132.49f, 0.01f),
        "Normal impact (81.53 ms): counter hitstop 82 / 112 / 132 ms");
    Check(Near(L.CounterHitstopMs(120f, 4f), 195f, 0.01f) && Near(L.CounterHitstopMs(150f, 4f), 200f) && Near(L.CounterHitstopMs(300f, 4f), 300f) && L.CounterHitstopMs(0f, 4f) == 0f,
        "Strong (120 ms) ×4.0 → 195 ms; capped at 200 ms; never below the configured; off stays off");
    Check(Near(L.CounterShake(0.1f, 4f), 0.1625f) && Near(L.CounterShake(0.18f, 4f), 0.2925f) && Near(L.CounterShake(0.3f, 4f), 0.4f) && L.CounterShake(0f, 4f) == 0f,
        "camera punch 0.1 → 0.16, 0.18 → 0.29 at ×4.0; capped at 0.4; off stays off");

    // Shards are spread round the ring whatever the seed.
    var spread = true;
    foreach (var seed in new uint[] { 0, 1, 0xDEADBEEF, 12345 })
    {
        var n = 14;
        var angles = Enumerable.Range(0, n).Select(i => L.ShardAngle(i, n, seed)).OrderBy(a => a).ToArray();
        for (var i = 1; i < n; i++) spread &= angles[i] - angles[i - 1] > 0.4f * MathF.Tau / n;
    }
    Check(spread, "shards never bunch (neighbours at least 40 % of the even spacing apart)");

    Console.WriteLine("| reward | wave reach R | shards | shard reach R | edge alpha/width | hitstop ms (81.5 cfg) | shake (0.1 cfg) |");
    Console.WriteLine($"| guard  | {L.WaveReach(false, 0f):0.00} | {L.ShardCount(false, 0f)} | {L.ShardReach(false, 0f):0.00} | - | 81.5 | 0.100 |");
    foreach (var m in new[] { 1.5f, 2.4f, 3.0f, 4.0f })
    {
        var e = L.EdgeFlash(0f, m);
        Console.WriteLine($"| x{m:0.0}   | {L.WaveReach(true, m):0.00} | {L.ShardCount(true, m)} | {L.ShardReach(true, m):0.00} | {e.Alpha:0.00}/{e.Width:0} px | {L.CounterHitstopMs(81.53f, m):0.0} | {L.CounterShake(0.1f, m):0.000} |");
    }
}

Console.WriteLine($"ParryGuard: {checks} checks passed.");
return 0;
