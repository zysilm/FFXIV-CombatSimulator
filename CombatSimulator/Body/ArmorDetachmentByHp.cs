// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace CombatSimulator.Dev;

/// <summary>
/// Armor Detachment: Activate by HP (Ragdoll tab), the player only. While a fight runs, the player's HP crossing
/// 75% / 50% / 25% from above slides that line's piece off with the usual armour physics
/// (<see cref="KoStripController.SlideOffSlot"/>), once per line per fight, one piece at a time
/// (<see cref="HitStripLines"/>). The knockout (0%) stays with Armor Detachment; a fight start, a reset and a revive
/// arm the lines again. Independent of "Detach armor" and the KO slot ticks: each line names its own piece.
/// Log: <c>HitStrip: slot Neck at 48% HP (line 50%)</c>.
/// </summary>
public sealed class ArmorDetachmentByHp : IDisposable
{
    private readonly IArmorDetachmentByHpSettings config;
    private readonly KoStripController koStrip;
    private readonly CombatEngine combatEngine;
    private readonly IPluginLog log;
    private readonly HitStripLines lines = new();
    private readonly int[] slots = new int[3];
    private bool playerWasAlive = true;

    public ArmorDetachmentByHp(IArmorDetachmentByHpSettings config, KoStripController koStrip, CombatEngine combatEngine, IPluginLog log)
    {
        this.config = config;
        this.koStrip = koStrip;
        this.combatEngine = combatEngine;
        this.log = log;
        combatEngine.Events.SimulationStarted += Rearm;
    }

    /// <summary>Once a frame, after the armour detachment's own tick.</summary>
    public void Tick(float deltaTime)
    {
        var state = combatEngine.State;
        if (!state.IsActive)
        {
            lines.DropPending();
            return;
        }
        var ps = state.PlayerState;
        if (!ps.IsAlive)
        {
            // What is still waiting is the knockout's (Armor Detachment's) now.
            lines.DropPending();
            playerWasAlive = false;
            return;
        }
        if (!playerWasAlive)
        {
            // A revive: the lines count again from the HP the player is revived at.
            playerWasAlive = true;
            lines.Rearm();
        }

        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null) return;
        slots[0] = config.ArmorDetachSlotAt75;
        slots[1] = config.ArmorDetachSlotAt50;
        slots[2] = config.ArmorDetachSlotAt25;
        lines.Observe(ps.CurrentHp, ps.MaxHp, slots);
        if (lines.Next(deltaTime) is not { } drop) return;

        var started = koStrip.SlideOffSlot(player.Address, drop.Slot);
        lines.Done(started);
        var slotName = ((DrawDataContainer.EquipmentSlot)drop.Slot).ToString();
        var line = HitStripLines.Percents[drop.Line];
        log.Info(started
            ? $"HitStrip: slot {slotName} at {drop.HpPercent}% HP (line {line}%)"
            : $"HitStrip: slot {slotName} at {drop.HpPercent}% HP (line {line}%) skipped: not worn or already off");
    }

    /// <summary>A fight start, a combat reset or a zone change: every line can fire again once HP has been above it.</summary>
    public void Rearm()
    {
        lines.Rearm();
        playerWasAlive = true;
    }

    public void Dispose() => combatEngine.Events.SimulationStarted -= Rearm;
}
