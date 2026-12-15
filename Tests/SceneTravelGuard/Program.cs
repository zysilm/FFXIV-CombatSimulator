// Fight Only map travel guard (CombatSimulator/SceneTravelGuard.cs): a wait that makes no progress stops,
// a Hyperborea session left by an earlier instance is adopted or offered to Bail, Bail works from every state,
// and an unload leaves something the next instance can recover. Exit code 0 = pass.
//
// The incident this guards (dalamud.log 2026-12-14 20:44): Bail sent Revert, the plugin hot-reloaded 0.1 s later,
// Hyperborea stayed on with its return point; the next Fight Only start waited for it forever and every click
// (Bail, other duties) did nothing until Hyperborea was unticked by hand.

using CombatSimulator;

var failures = 0;
var checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (ok) return;
    Console.WriteLine($"  FAIL {what}");
    failures++;
}

const uint Inn = 179, Zone = 194;
var off = new HyperState(true, false, false, 0);
var ready = new HyperState(true, true, true, 0);              // switched on in the inn, no trip yet
var away = new HyperState(true, true, true, Inn);             // on a trip: return point = the inn
var noPos = new HyperState(true, true, false, 0);             // on without a saved position
var stray = new HyperState(true, false, true, 0);             // off but a position left behind
var missing = HyperState.Missing;
var hypers = new[] { missing, off, ready, away, noPos, stray };

TravelState S(bool waiting = false, bool loading = false, bool trip = false, bool bailing = false, bool local = false,
    bool combat = false, bool linked = false, bool own = false) => new(waiting, loading, trip, bailing, local, combat, linked, own);

Console.WriteLine("Hyperborea states:");
Check(!missing.Active && !off.Active && ready.Active && away.Active && noPos.Active && stray.Active, "active");
Check(ready.Ready && !away.Ready && !noPos.Ready && !off.Ready, "ready only when on, positioned and without a return point");
Check(away.Leftover && noPos.Leftover && stray.Leftover && !ready.Leftover && !off.Leftover && !missing.Leftover, "left over");

Console.WriteLine("Wait timeout:");
var clock = new WaitClock();
clock.Start(1000);
Check(!clock.Expired(1000, "Hyperborea still holds a return point from an earlier trip"), "not at the start");
Check(!clock.Expired(1000 + SceneTravelGuard.WaitLimitMs - 1, "Hyperborea still holds a return point from an earlier trip"), "not just before the limit");
Check(clock.Expired(1000 + SceneTravelGuard.WaitLimitMs, "Hyperborea still holds a return point from an earlier trip"), "the incident's wait stops at the limit");
long limit = SceneTravelGuard.WaitLimitMs;
Check(limit is >= 10000 and <= 15000, "limit is 10-15 s");
clock.Start(0);
Check(!clock.Expired(0, "waiting for player control (emote)"), "a first reason");
Check(!clock.Expired(12000, "switching Hyperborea on"), "a new reason restarts the clock");
Check(!clock.Expired(12000 + SceneTravelGuard.WaitLimitMs - 1, "switching Hyperborea on"), "the new reason has its own limit");
Check(clock.Expired(12000 + SceneTravelGuard.WaitLimitMs, "switching Hyperborea on"), "the new reason runs out");
clock.Start(0);
long t = 0;
bool capped = false;
for (int i = 0; i < 100 && !capped; i++) { t += 5000; capped = clock.Expired(t, i % 2 == 0 ? "a" : "b"); }
Check(capped && t <= SceneTravelGuard.WaitCapMs, "a reason that keeps changing still stops by the cap");
Check(SceneTravelGuard.TimeoutMessage("x").Contains("Bail out"), "the message points at Bail out");

Console.WriteLine("Bail from every state:");
int states = 0;
foreach (var h in hypers)
    for (int bits = 0; bits < 256; bits++)
    {
        var s = S((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0,
            (bits & 32) != 0, (bits & 64) != 0, (bits & 128) != 0);
        if (s.Waiting && s.Loading) continue;
        states++;
        var steps = SceneTravelGuard.Bail(s, h);
        var name = $"{s} {h}";
        if (s.Bailing) { Check(steps == BailSteps.None, $"{name}: a running Bail is not doubled"); continue; }
        if (s.Waiting || s.Loading) Check(steps.HasFlag(BailSteps.CancelTravel), $"{name}: a pending transfer can always be cancelled");
        if (s.Loading) Check(steps == BailSteps.CancelTravel, $"{name}: a load returns through its own trip");
        bool combatAllows = !s.Combat || s.LinkedCombat;
        if (!s.Waiting && !s.Loading && h.Active && combatAllows)
            Check(steps.HasFlag(BailSteps.ReturnTrip) || steps.HasFlag(BailSteps.ResetHyperborea), $"{name}: Hyperborea on means Bail switches it off");
        if (s.Waiting && h.Active && !s.OwnEnable && combatAllows)
            Check(steps.HasFlag(BailSteps.ResetHyperborea), $"{name}: cancelling also resets a left-over Hyperborea");
        Check(!(steps.HasFlag(BailSteps.ReturnTrip) && steps.HasFlag(BailSteps.ResetHyperborea)), $"{name}: one way back");
        if (s.LocalScene && !s.Waiting && !s.Loading) Check(steps.HasFlag(BailSteps.StopScene), $"{name}: a local scene stops");
        if (!s.Waiting && !s.Loading && !s.Trip && !s.LocalScene && !h.Active) Check(steps == BailSteps.None, $"{name}: nothing to leave");
        if (s.Trip && combatAllows && !s.Waiting && !s.Loading) Check(steps.HasFlag(BailSteps.ReturnTrip), $"{name}: our trip returns");
        if (!combatAllows) Check(!steps.HasFlag(BailSteps.ReturnTrip) && !steps.HasFlag(BailSteps.ResetHyperborea), $"{name}: no map change under an unrelated fight");
    }
Console.WriteLine($"  {states} states");

Console.WriteLine("New starts:");
Check(SceneTravelGuard.StartBlocked(S(), off) == null && SceneTravelGuard.StartBlocked(S(), ready) == null &&
    SceneTravelGuard.StartBlocked(S(), missing) == null, "idle or ready: starts");
foreach (var s in new[] { S(waiting: true), S(loading: true), S(bailing: true), S(trip: true) })
    Check(SceneTravelGuard.StartBlocked(s, ready) is { Length: > 0 }, $"{s}: refused with a message, never queued");
foreach (var h in new[] { away, noPos, stray })
    Check(SceneTravelGuard.StartBlocked(S(), h)?.Contains("Bail out") == true, $"{h}: left-over Hyperborea refuses and points at Bail");

Console.WriteLine("Adopt on load:");
// The incident: Bail had sent Revert (player back in the inn), Hyperborea still on with its return point.
Check(SceneTravelGuard.OnLoad(away, true, true, Inn, Inn, Zone) == LoadAction.ResumeBail, "reload during Bail: finish it");
Check(SceneTravelGuard.OnLoad(away, true, false, Inn, Inn, Zone) == LoadAction.ResumeBail, "our trip, back in the inn: finish it");
Check(SceneTravelGuard.OnLoad(away, true, true, Zone, Inn, Zone) == LoadAction.ResumeBail, "reload during Bail before Revert: finish it");
Check(SceneTravelGuard.OnLoad(away, true, false, Zone, Inn, Zone) == LoadAction.AdoptTrip, "our trip, still in its map: adopt for Bail");
Check(SceneTravelGuard.OnLoad(away, false, false, Inn, Inn, Zone) == LoadAction.OfferReset, "someone else's return point: offer Bail");
Check(SceneTravelGuard.OnLoad(away, true, false, 132, Inn, Zone) == LoadAction.OfferReset, "our record but elsewhere: offer Bail");
Check(SceneTravelGuard.OnLoad(noPos, false, false, Inn, 0, 0) == LoadAction.OfferReset, "on without a position: offer Bail");
Check(SceneTravelGuard.OnLoad(ready, false, false, Inn, 0, 0) == LoadAction.None, "switched on by hand in the inn: leave it");
Check(SceneTravelGuard.OnLoad(off, true, true, Inn, Inn, Zone) == LoadAction.None, "already off: nothing to do");
Check(SceneTravelGuard.OnLoad(missing, true, true, Zone, Inn, Zone) == LoadAction.None, "not loaded: nothing to do");

Console.WriteLine("Unload:");
Check(SceneTravelGuard.OnDispose(S(waiting: true, own: true), ready) == DisposeAction.SwitchOffOwnEnable, "waiting, we switched it on: switch it off");
Check(SceneTravelGuard.OnDispose(S(waiting: true), ready) == DisposeAction.None, "waiting, switched on by hand: leave it");
Check(SceneTravelGuard.OnDispose(S(bailing: true, trip: true), away) == DisposeAction.ResumeBailOnNextLoad, "during Bail: the next load finishes it");
Check(SceneTravelGuard.OnDispose(S(loading: true), away) == DisposeAction.AdoptOnNextLoad, "during a load: the next load adopts it");
Check(SceneTravelGuard.OnDispose(S(trip: true), away) == DisposeAction.AdoptOnNextLoad, "on a trip: the next load adopts it");
Check(SceneTravelGuard.OnDispose(S(), off) == DisposeAction.None, "idle: nothing");

Console.WriteLine("The incident, replayed:");
// Old instance: Bail running, Revert sent, player back in the inn. Unload.
var before = SceneTravelGuard.OnDispose(S(bailing: true, trip: true), away);
// New instance: loads with Hyperborea still on; its record matches and the Bail flag is set.
var load = SceneTravelGuard.OnLoad(away, true, before == DisposeAction.ResumeBailOnNextLoad, Inn, Inn, Zone);
Check(before == DisposeAction.ResumeBailOnNextLoad && load == LoadAction.ResumeBail, "the reload finishes the Bail instead of leaving Hyperborea on");
// Had the record been lost: a new start is refused at once (no wait), and Bail resets Hyperborea.
Check(SceneTravelGuard.StartBlocked(S(), away) != null, "a new start is refused, not queued");
Check(SceneTravelGuard.Bail(S(), away) == BailSteps.ResetHyperborea, "Bail is enabled and resets Hyperborea");
// And if a wait was already queued on it: Bail cancels it and resets in one press.
Check(SceneTravelGuard.Bail(S(waiting: true), away) == (BailSteps.CancelTravel | BailSteps.ResetHyperborea), "Bail during that wait cancels and resets");

Console.WriteLine(failures == 0 ? $"Passed {checks} travel guard checks." : $"{failures} of {checks} checks failed.");
return failures == 0 ? 0 : 1;
