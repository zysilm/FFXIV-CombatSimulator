// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Simulation;

/// <summary>
/// The action id of a skill that is one of a monster's own motions and has no Action row: the timeline id under
/// a marker no sheet row carries. Simulator bookkeeping only (price, potency, area, log name); the game is always
/// handed <see cref="ForGame"/>.
/// </summary>
public static class MotionAction
{
    private const uint Marker = 0x4D000000;

    public static uint Of(ushort timelineId) => Marker | timelineId;

    public static bool Is(uint actionId) => (actionId & 0xFFFF0000) == Marker;

    public static ushort TimelineOf(uint actionId) => Is(actionId) ? (ushort)actionId : (ushort)0;

    /// <summary>The id to hand to the game: a motion skill has no row, so it goes out as the plain attack (7).</summary>
    public static uint ForGame(uint actionId) => Is(actionId) ? 7u : actionId;
}
