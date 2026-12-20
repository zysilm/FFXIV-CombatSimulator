// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Animation;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;

namespace CombatSimulator.ActionCombat;

/// <summary>
/// Centralizes the impact feedback of a confirmed player hit: a brief target hitstop, a
/// decaying camera punch, and an optional hit spark. Pure feedback — it never changes combat
/// outcomes. The camera offset is exposed for the camera hook to layer on top of the final view.
/// </summary>
public sealed class HitFeedbackController
{
    private readonly IHitFeedbackSettings config;
    private readonly Func<uint, SimulatedNpc?> resolveNpc;
    private readonly AnimationController anim;
    private readonly IPluginLog log;

    // Camera shake state.
    private float shakeTime;
    private float shakeDuration;
    private float shakeMagnitude;
    private uint rng = 0x9E3779B9;

    // Hitstop bookkeeping: target entity id -> remaining freeze time (s). Re-resolved on restore so
    // a target that died (and is now ragdolled) is left alone instead of being un-frozen.
    private readonly Dictionary<uint, float> hitstop = new();

    /// <summary>Current camera-shake world offset; read by the camera hook each frame.</summary>
    public Vector3 CurrentShakeOffset { get; private set; }

    public HitFeedbackController(
        IHitFeedbackSettings config,
        Func<uint, SimulatedNpc?> resolveNpc,
        AnimationController anim,
        IPluginLog log)
    {
        this.config = config;
        this.resolveNpc = resolveNpc;
        this.anim = anim;
        this.log = log;
    }

    /// <summary>
    /// A hit of the player's has just landed (<c>CombatEngine.OnPlayerHitSettled</c>): the feedback on the enemy
    /// it was aimed at, in the same moment as the damage and its number. A hit that was dropped (its target had
    /// already fallen) never gets here; a killing blow does, and sparks without freezing the falling body.
    /// </summary>
    internal void OnPlayerHitSettled(PlayerHit hit, IReadOnlyList<AppliedActionDamage> landed)
    {
        // A counter (CombatEngine.CounterPlayerAttack: named, scaled by its multiplier) lands at once through this
        // same settlement; its hitstop and camera punch are heavier with the multiplier (Gui/ParryRewardLayout.cs).
        var counter = hit.Label == GuardRing.CounterLabel;
        var hitstopMs = counter ? Gui.ParryRewardLayout.CounterHitstopMs(config.HitstopMs, hit.DamageScale) : config.HitstopMs;
        var shake = counter ? Gui.ParryRewardLayout.CounterShake(config.HitCameraShake, hit.DamageScale) : config.HitCameraShake;
        if (counter)
            LogCounterReward(hit.DamageScale, hitstopMs, shake);

        if (!config.EnableHitFeedback)
            return;

        foreach (var struck in landed)
        {
            if (struck.Target != hit.Primary)
                continue;
            var npc = resolveNpc(struck.Target.EntityId);
            if (npc != null)
                FireHit(npc, hitstopMs, shake);
            return;
        }
    }

    private void LogCounterReward(float multiplier, float hitstopMs, float shake)
    {
        if (!config.EnableHitFeedback)
        {
            hitstopMs = 0f;
            shake = 0f;
        }
        var edge = Gui.ParryRewardLayout.EdgeFlash(0f, multiplier);
        log.Info($"Counter: reward x{multiplier:F2} (hitstop {hitstopMs:F0}ms, shake {shake:F3}" +
                 (config.EnableHitFeedback ? "" : ", hit feedback off") +
                 $"; ring wave {Gui.ParryRewardLayout.WaveReach(true, multiplier):F2}R, " +
                 $"{Gui.ParryRewardLayout.ShardCount(true, multiplier)} shards, edge flash {edge.Alpha:F2}/{edge.Width:F0}px).");
    }

    /// <summary>Actually apply the feedback (camera + spark + hitstop) on the target now.</summary>
    private void FireHit(SimulatedNpc target, float hitstopMs, float shake)
    {
        var addr = target.Address;
        if (addr == 0)
            return;

        if (config.EnableHitSparkVfx)
            anim.SpawnHitSpark(addr);

        if (shake > 0f)
        {
            shakeMagnitude = shake;
            shakeDuration = MathF.Max(0.02f, config.HitCameraShakeDuration);
            shakeTime = shakeDuration;
        }

        if (hitstopMs > 0f && target.IsAlive)
        {
            anim.SetActorAnimationSpeed(addr, 0f);          // freeze the struck target
            hitstop[target.State.EntityId] = hitstopMs / 1000f;
        }
    }

    // A corpse hitting the ground shakes the view like anything else that hits hard. Half of what makes
    // an impact read heavy happens outside the body — take the camera away and the very same landing
    // goes back to looking weightless.
    private const float ImpactShakePerSpeed = 0.055f; // shake units per m/s of descent
    private const float ImpactShakeMax = 0.55f;       // a long fall must not throw the view off the body
    private const float ImpactShakeDuration = 0.22f;

    /// <summary>Shake for a corpse landing, scaled by how hard it came down. Rides the same decay as a
    /// landed blow, so it belongs to the same game.</summary>
    public void ShakeForHardLanding(float descentSpeed)
    {
        var magnitude = MathF.Min(descentSpeed * ImpactShakePerSpeed, ImpactShakeMax);
        if (magnitude <= 0.001f) return;

        shakeMagnitude = magnitude;
        shakeDuration = ImpactShakeDuration;
        shakeTime = shakeDuration;
    }

    public void Tick(float dt)
    {
        // Camera shake: high-frequency jitter that decays to zero.
        if (shakeTime > 0f)
        {
            shakeTime -= dt;
            var t = Math.Clamp(shakeTime / shakeDuration, 0f, 1f);
            var amp = shakeMagnitude * t * t;               // quadratic falloff
            CurrentShakeOffset = new Vector3(NextSigned() * amp, NextSigned() * amp * 0.6f, NextSigned() * amp);
        }
        else if (CurrentShakeOffset != Vector3.Zero)
        {
            CurrentShakeOffset = Vector3.Zero;
        }

        // Hitstop: count down and restore, re-resolving so a dead/despawned target is left to the
        // ragdoll/game instead of being force-unfrozen.
        if (hitstop.Count > 0)
        {
            List<uint>? expired = null;
            foreach (var id in hitstop.Keys)
            {
                var rem = hitstop[id] - dt;
                if (rem > 0f)
                    continue;
                (expired ??= new List<uint>()).Add(id);
            }
            // Decrement survivors (separate pass to avoid mutating during enumeration).
            if (expired == null)
            {
                foreach (var id in new List<uint>(hitstop.Keys))
                    hitstop[id] -= dt;
            }
            else
            {
                foreach (var id in new List<uint>(hitstop.Keys))
                    if (!expired.Contains(id))
                        hitstop[id] -= dt;

                foreach (var id in expired)
                {
                    hitstop.Remove(id);
                    var npc = resolveNpc(id);
                    if (npc != null && npc.IsAlive && npc.Address != 0)
                        anim.SetActorAnimationSpeed(npc.Address, 1f);
                }
            }
        }
    }

    /// <summary>Release every outstanding hitstop (e.g. on combat reset / dispose) so no enemy is
    /// left frozen.</summary>
    public void Clear()
    {
        foreach (var id in new List<uint>(hitstop.Keys))
        {
            var npc = resolveNpc(id);
            if (npc != null && npc.IsAlive && npc.Address != 0)
                anim.SetActorAnimationSpeed(npc.Address, 1f);
        }
        hitstop.Clear();
        shakeTime = 0f;
        CurrentShakeOffset = Vector3.Zero;
    }

    // Cheap xorshift in [-1, 1].
    private float NextSigned()
    {
        rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5;
        return (rng / (float)uint.MaxValue) * 2f - 1f;
    }
}
