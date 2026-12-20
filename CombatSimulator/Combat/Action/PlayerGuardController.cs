// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using CombatSimulator.Animation;
using Dalamud.Plugin.Services;

namespace CombatSimulator.ActionCombat;

/// <summary>
/// Action Mode guard: a stationary, timing-based defensive input. Pressing guard
/// opens a short active window; enemy telegraphs that resolve into the player
/// during that window are blocked, play guard feedback, and deal no damage.
/// A mistimed guard has recovery but no invulnerability: one guard cycle lasts as long as the guard animation
/// (<see cref="GuardTimers"/>), and a press during it is remembered and opens the guard when the cycle ends.
/// Nothing else holds a press back: guarding is allowed during the player's own attacks.
/// </summary>
public sealed class PlayerGuardController
{
    private readonly AnimationController animationController;
    private readonly IPluginLog log;
    private readonly IPlayerGuardSettings config;
    private readonly Func<bool> playerCanGuard;
    // Brings the weapon out for the rest of the fight (CombatEngine.DrawPlayerWeaponForFight) before the guard pose.
    private readonly Action drawWeapon;

    private readonly GuardTimers timers = new();

    public bool IsGuardActive => timers.IsActive;
    /// <summary>Attacks absorbed by the in-progress guard chain (live).</summary>
    public int ChainCount => timers.ChainCount;
    /// <summary>Attacks absorbed by the last completed chain — the instantaneous count output.</summary>
    public int LastChainGuardCount => timers.LastChainCount;
    /// <summary>Fired when a guard chain ends, with how many attacks it absorbed (always &gt; 0).</summary>
    public event Action<int>? OnChainGuardResolved;

    /// <summary>Counts every attack a guard has absorbed (the parry circle's reward restarts on each new one).</summary>
    public int GuardSuccessSerial { get; private set; }
    /// <summary>Counts every counter that landed; <see cref="LastCounter"/> is the latest.</summary>
    public int CounterSerial { get; private set; }
    /// <summary>The latest counter that landed: its multiplier and the countered enemy's chest in the world (null: no streak).</summary>
    public (float Multiplier, System.Numerics.Vector3? Target)? LastCounter { get; private set; }

    public PlayerGuardController(
        AnimationController animationController,
        IPlayerGuardSettings config,
        Func<bool> playerCanGuard,
        Action drawWeapon,
        IPluginLog log)
    {
        this.animationController = animationController;
        this.config = config;
        this.playerCanGuard = playerCanGuard;
        this.drawWeapon = drawWeapon;
        this.log = log;
    }

    public bool TryGuard()
    {
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return false;

        // A guard cannot open while one is open (the chain absorbs follow-ups) or while its animation is still
        // playing; the press is kept and opens the guard when that cycle ends (Tick).
        switch (timers.Press(playerCanGuard(), config.GuardActiveWindow, animationController.GuardAnimationDuration))
        {
            case GuardPress.Opened:
                drawWeapon();
                animationController.PlayPlayerGuardAnimation();
                return true;
            case GuardPress.Buffered:
                // Once a cycle, however often the key is pressed.
                log.Info($"Guard: press buffered ({(timers.IsActive ? "guard open" : "recovering")}), opens in {timers.CycleRemaining:F2}s.");
                return false;
            case GuardPress.Dead:
                Reset();
                return false;
            default:
                return false;
        }
    }

    public void Tick(float dt)
    {
        if (!playerCanGuard())
        {
            Reset();
            return;
        }

        // The chain ends when the open window finally lapses with no new attack. The guard is free again
        // when its animation (replayed by each block) is over.
        ChainEnded(timers.Tick(dt, out var openBuffered));
        if (!openBuffered)
            return;

        // The cycle has just ended with a press waiting: that press is a guard like any other, now.
        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return;
        timers.Open(config.GuardActiveWindow, animationController.GuardAnimationDuration);
        drawWeapon();
        animationController.PlayPlayerGuardAnimation();
        log.Info("Guard: buffered press opens the guard.");
    }

    public void NotifyPerfectGuard()
    {
        if (!playerCanGuard())
        {
            Reset();
            return;
        }

        // Absorb this attack. Cap the chain: a single press absorbs a short burst, but it must not tank
        // an unbroken swarm forever (each block refreshes the window, so a continuous crowd would
        // otherwise keep one press alive indefinitely). Once the cap is hit the chain ends NOW, so the
        // window closes and further attacks land until the player re-guards (once the pose has played out).
        // Otherwise the guard stays open: any further attack arriving within the chain window is
        // absorbed by the same press, so a burst of attacks costs one parry, not many.
        var absorbed = timers.ChainCount + 1;
        var ended = timers.Absorb(config.GuardMaxChain, config.ChainGuardWindow, animationController.GuardAnimationDuration);
        animationController.PlayPlayerGuardSuccess();
        GuardSuccessSerial++;
        log.Debug($"Chain guard absorbed attack #{absorbed}.");
        ChainEnded(ended);
    }

    /// <summary>
    /// The guard just absorbed has landed a counter (<c>ActionModeController.OnGuardSucceeded</c>): the parry
    /// circle draws that guard's reward as the counter's.
    /// </summary>
    public void NotifyCounter(float multiplier, System.Numerics.Vector3? target)
    {
        LastCounter = (multiplier, target);
        CounterSerial++;
    }

    // Output the count of a chain that has just ended (-1: none ended).
    private void ChainEnded(int count)
    {
        if (count <= 0)
            return;
        OnChainGuardResolved?.Invoke(count);
        log.Debug($"Guard chain ended: absorbed {count} attack(s).");
    }

    public void Reset() => timers.Reset();
}
