// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.


using CombatSimulator.Core;
using Dalamud.Game.ClientState.Conditions;

namespace CombatSimulator.Safety;

/// <summary>
/// The client-side safety barriers, in one place: the hooks that keep simulated combat from ever reaching the
/// server. Every path that starts a simulation or spawns simulated actors asks <see cref="AllHealthy"/> here
/// (the main window's buttons, the slash command, the spawners), and the Diagnose tab's "Client-Side Safety"
/// panel shows each barrier.
/// </summary>
public sealed class SafetyBarriers
{
    private readonly UseActionHook useAction;
    private readonly HardTargetGuard hardTarget;

    public SafetyBarriers(UseActionHook useAction, HardTargetGuard hardTarget)
    {
        this.useAction = useAction;
        this.hardTarget = hardTarget;
    }

    /// <summary>Hotbar / keybind actions (<c>ActionManager.UseAction</c>).</summary>
    public bool UseActionHealthy => useAction.IsUseActionHealthy;

    /// <summary>Queued and direct actions (<c>ActionManager.UseActionLocation</c>).</summary>
    public bool UseActionLocationHealthy => useAction.IsUseActionLocationHealthy;

    /// <summary>Clicking a simulated actor (<c>TargetSystem.SetHardTarget</c>).</summary>
    public bool HardTargetGuardHealthy => hardTarget.IsHealthy;

    /// <summary>True when every barrier is installed.</summary>
    public bool AllHealthy => UseActionHealthy && UseActionLocationHealthy && HardTargetGuardHealthy;

    /// <summary>The first barrier that is down, for a chat or log line; null when all are up.</summary>
    public string? FirstDown =>
        !UseActionHealthy ? "UseAction interceptor"
        : !UseActionLocationHealthy ? "UseActionLocation interceptor"
        : !HardTargetGuardHealthy ? "Hard-target guard"
        : null;

    /// <summary>
    /// The player is in a real fight (the game's own condition). A simulation swallows the player's actions, so
    /// none is started then, and a running one is stopped.
    /// </summary>
    public static bool InRealFight => Services.Condition[ConditionFlag.InCombat];

    /// <summary>
    /// True, with one chat line saying so, when a simulation may not start because of a real fight. Asked by the
    /// engine on every start, and by the main window before the work that surrounds one.
    /// </summary>
    public static bool RefuseStartInRealFight()
    {
        if (!InRealFight)
            return false;
        Services.ChatGui.PrintError("[CombatSim] You are in a real fight. Combat simulation not started.");
        return true;
    }
}
