// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;

namespace CombatSimulator.Dev;

/// <summary>
/// Game-free decision for the HP lines: when the player's HP crosses a line (75%, 50%, 25%) from above to at
/// or below it, that line's slot is queued, once per fight. A line counts as crossed only if HP was seen above
/// it since the last <see cref="Rearm"/> (a reset, a new fight, a revive): a line already at or above the HP
/// at that moment stays dormant until HP has been above it again. Several lines crossed at once come out one
/// at a time, highest line first, at least <see cref="SpacingSeconds"/> apart. Healing back above a fired line
/// does not arm it again. The caller tries the slot it gets from <see cref="Next"/> and reports back with
/// <see cref="Done"/>.
/// </summary>
internal sealed class HitStripLines
{
    /// <summary>The lines, in percent of max HP, in the order they fire.</summary>
    public static readonly int[] Percents = { 75, 50, 25 };
    /// <summary>"None" in a line's slot setting.</summary>
    public const int NoSlot = -1;
    /// <summary>At least this long between two slots coming off.</summary>
    public const float SpacingSeconds = 0.4f;

    public readonly record struct Drop(int Line, int Slot, int HpPercent);

    private readonly bool[] fired = new bool[Percents.Length];
    // HP was seen above the line since the last rearm: only then can falling to it fire the line.
    private readonly bool[] seenAbove = new bool[Percents.Length];
    private readonly Queue<Drop> pending = new();
    private float sinceLast = float.PositiveInfinity;

    public bool Fired(int line) => fired[line];
    public int Pending => pending.Count;

    /// <summary>
    /// The player's HP now (<paramref name="hp"/> of <paramref name="maxHp"/>, alive) and each line's slot.
    /// Lines HP has just fallen to from above, not fired yet, fire now; a line set to None fires without a slot.
    /// </summary>
    public void Observe(int hp, int maxHp, IReadOnlyList<int> slots)
    {
        if (maxHp <= 0 || hp <= 0) return;
        var percent = (int)MathF.Round(100f * hp / maxHp);
        for (var line = 0; line < Percents.Length; line++)
        {
            if ((long)hp * 100 > (long)maxHp * Percents[line])
            {
                seenAbove[line] = true;
                continue;
            }
            if (fired[line] || !seenAbove[line]) continue;
            fired[line] = true;
            var slot = line < slots.Count ? slots[line] : NoSlot;
            if (slot != NoSlot) pending.Enqueue(new Drop(line, slot, percent));
        }
    }

    /// <summary>The slot to try now, if one is waiting and the spacing since the last one has passed.</summary>
    public Drop? Next(float deltaTime)
    {
        sinceLast += deltaTime;
        if (pending.Count == 0 || sinceLast < SpacingSeconds) return null;
        return pending.Peek();
    }

    /// <summary>The slot from <see cref="Next"/> was tried: it started coming off, or it was skipped (not worn, already off).</summary>
    public void Done(bool started)
    {
        if (pending.Count > 0) pending.Dequeue();
        if (started) sinceLast = 0f;
    }

    /// <summary>The player is down: what is still waiting is left to the knockout. Lines stay fired.</summary>
    public void DropPending() => pending.Clear();

    /// <summary>A reset, a new fight or a revive: every line can fire again once HP has been above it.</summary>
    public void Rearm()
    {
        Array.Clear(fired);
        Array.Clear(seenAbove);
        pending.Clear();
        sinceLast = float.PositiveInfinity;
    }
}
