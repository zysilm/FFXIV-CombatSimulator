// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;

namespace CombatSimulator.Core;

/// <summary>
/// Whether the game is in the middle of an area change (teleport, Return, entering or leaving a duty). During one the
/// game tears down actors and their draw objects while <c>LocalPlayer</c> is still non-null, before
/// <c>TerritoryChanged</c> fires, so "LocalPlayer != null" alone does not mean native objects are safe to touch:
/// a write into a freed draw object is an access violation that .NET cannot catch and that surfaces frames later in
/// the game's own code (RagdollSystem 37424b7 / 5c3d9dc / c9e0037). Every such guard asks here.
/// </summary>
public static class AreaChange
{
    private const long LogIntervalMs = 5000;
    private static readonly Dictionary<string, long> LastLogged = new();

    /// <summary>True while the game reports BetweenAreas or BetweenAreas51.</summary>
    public static bool InProgress
    {
        get
        {
            var condition = Services.Condition;
            return condition != null &&
                   (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]);
        }
    }

    /// <summary>
    /// A session is alive and no area change is tearing objects down: native actors and draw objects may be read and
    /// written. False at logout / game close (no local player) and during an area change.
    /// </summary>
    public static bool WorldSafeForNativeWrites => Services.ObjectTable?.LocalPlayer != null && !InProgress;

    /// <summary>
    /// One log line <c>Ragdoll: area change — {what}</c>, at most every 5 s per <paramref name="what"/>, when a guard
    /// skips or defers work because of an area change.
    /// </summary>
    public static void NoteSkipped(string what)
    {
        var now = Environment.TickCount64;
        lock (LastLogged)
        {
            if (LastLogged.TryGetValue(what, out var last) && now - last < LogIntervalMs) return;
            LastLogged[what] = now;
        }
        Services.Log?.Info($"Ragdoll: area change — {what}");
    }
}
