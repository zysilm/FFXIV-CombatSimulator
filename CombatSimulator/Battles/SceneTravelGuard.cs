using System;

namespace CombatSimulator;

// Hyperborea as the travel code reads it (by reflection, Plugin.QuestMaps.ReadHyper).
// ReturnZone is the zone of its saved return point (SavedZoneState), 0 when it has none.
internal readonly record struct HyperState(bool Loaded, bool Enabled, bool SavedPosition, uint ReturnZone)
{
    internal static readonly HyperState Missing = default;
    internal bool HasReturn => ReturnZone != 0;
    // Anything switched on or remembered: Bail can switch it off.
    internal bool Active => Loaded && (Enabled || SavedPosition || HasReturn);
    // Switched on in the inn the way a new trip needs it (no return point yet).
    internal bool Ready => Loaded && Enabled && SavedPosition && !HasReturn;
    // Left over by an earlier trip or instance: a new trip can't start from it.
    internal bool Leftover => Active && !Ready;

    public override string ToString() =>
        !Loaded ? "not loaded" : $"enabled={Enabled} savedPos={SavedPosition} return={ReturnZone}";
}

// What the plugin's travel code is doing right now.
//   Waiting: a map request before the load call (Hyperborea, player control, journal event).
//   Loading: the load call was made; waiting for the map and firm ground.
//   Trip: a trip we started (or adopted after a reload) and the player is in its map or back in its inn.
internal readonly record struct TravelState(bool Waiting, bool Loading, bool Trip, bool Bailing, bool LocalScene,
    bool Combat, bool LinkedCombat, bool OwnEnable);

[Flags]
internal enum BailSteps
{
    None = 0,
    CancelTravel = 1,   // drop the pending request (a load in progress returns through the trip)
    StopScene = 2,      // stop the fight-only scene and its climate
    ReturnTrip = 4,     // Revert to the inn, then switch Hyperborea off
    ResetHyperborea = 8, // Hyperborea is on without a trip of ours: return to its saved point / switch it off
}

internal enum LoadAction { None, AdoptTrip, ResumeBail, OfferReset }
internal enum DisposeAction { None, SwitchOffOwnEnable, AdoptOnNextLoad, ResumeBailOnNextLoad }

// The rules that keep a map transfer from waiting forever and keep Bail usable (Tests/SceneTravelGuard).
internal static class SceneTravelGuard
{
    // A wait before the load call stops when one reason has held this long, or after WaitCapMs in all.
    internal const long WaitLimitMs = 15000;
    internal const long WaitCapMs = 60000;
    // After the load call: the map must be standing within this time (unchanged from before).
    internal const long LoadLimitMs = 30000;

    // What Bail does from any state. None means the button is disabled.
    internal static BailSteps Bail(TravelState s, HyperState h)
    {
        if (s.Bailing) return BailSteps.None;
        bool combatAllows = !s.Combat || s.LinkedCombat;
        if (s.Loading) return BailSteps.CancelTravel;
        var steps = BailSteps.None;
        if (s.Waiting)
        {
            steps |= BailSteps.CancelTravel;
            // Cancelling switches off what the request switched on; anything else left on is reset too.
            if (h.Active && !s.OwnEnable && combatAllows) steps |= BailSteps.ResetHyperborea;
            return steps;
        }
        if (s.LocalScene) steps |= BailSteps.StopScene;
        if (s.Trip && combatAllows) steps |= BailSteps.ReturnTrip | BailSteps.StopScene;
        else if (h.Active && combatAllows) steps |= BailSteps.ResetHyperborea;
        return steps;
    }

    // Why a new trip can't start, or null. Never queue behind a pending or stuck one.
    internal static string? StartBlocked(TravelState s, HyperState h)
    {
        if (s.Bailing) return "Returning to the inn. Wait for it to finish.";
        if (s.Waiting || s.Loading) return "A map transfer is still pending. Bail out cancels it.";
        if (s.Trip) return "A map trip is still open. Bail out returns to the inn.";
        if (h.Leftover) return "Hyperborea is still on from an earlier trip. Bail out resets it.";
        return null;
    }

    // On plugin load: a trip record from the previous instance whose return point is still Hyperborea's own.
    internal static LoadAction OnLoad(HyperState h, bool recordMatches, bool bailWasRunning, uint territory, uint inn, uint zone)
    {
        if (!h.Active) return LoadAction.None;
        if (recordMatches && h.HasReturn && territory != 0 && (territory == zone || territory == inn))
            // Back in the inn the trip is over: only switching Hyperborea off is left.
            return bailWasRunning || territory == inn ? LoadAction.ResumeBail : LoadAction.AdoptTrip;
        return h.Leftover ? LoadAction.OfferReset : LoadAction.None;
    }

    // On plugin unload: leave Hyperborea as the next instance (or the user) can recover it.
    internal static DisposeAction OnDispose(TravelState s, HyperState h)
    {
        if (s.Waiting && s.OwnEnable && h.Enabled && !h.HasReturn) return DisposeAction.SwitchOffOwnEnable;
        if (s.Bailing) return DisposeAction.ResumeBailOnNextLoad;
        if (s.Loading || s.Trip) return DisposeAction.AdoptOnNextLoad;
        return DisposeAction.None;
    }

    // Why Hyperborea is not usable for a trip, in the user's words.
    internal static string Describe(HyperState h) =>
        !h.Loaded ? "Hyperborea is not loaded"
        : h.HasReturn ? "Hyperborea still holds a return point from an earlier trip"
        : h.Enabled && !h.SavedPosition ? "Hyperborea is on without a saved position"
        : !h.Enabled ? "Hyperborea is off"
        : "Hyperborea is not ready";

    internal static string TimeoutMessage(string reason) =>
        $"Map transfer stopped: {reason}. Bail out resets Hyperborea if it stays on.";
}

// Times a wait. The clock restarts when the reason changes; WaitCapMs bounds a reason that keeps changing.
internal struct WaitClock
{
    private long started, since;
    internal string? Reason { get; private set; }

    internal void Start(long now)
    {
        started = since = now;
        Reason = null;
    }

    internal bool Expired(long now, string reason)
    {
        if (reason != Reason)
        {
            Reason = reason;
            since = now;
        }
        return now - since >= SceneTravelGuard.WaitLimitMs || now - started >= SceneTravelGuard.WaitCapMs;
    }
}
