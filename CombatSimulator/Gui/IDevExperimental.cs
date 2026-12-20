// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using CombatSimulator.Gui;
using CombatSimulator.Simulation;

namespace CombatSimulator.Dev;

/// <summary>
/// Public seam for the experimental dev features. The plugin depends only on this interface, so the
/// concrete implementation can live in a separate (private) module that need not be present to
/// compile or run the plugin — a no-op <see cref="DevExperimentalStub"/> stands in when it is absent.
/// </summary>
public interface IDevExperimental : IDisposable
{
    /// <summary>Cinematic victory sequence seam for the engine (null when unavailable).</summary>
    IVictorySequence? VictorySequence { get; }

    /// <summary>True while a dev controller is driving this NPC (suppresses its AI).</summary>
    bool ControlsNpc(nint address);

    /// <summary>Dev-only, off by default: strip every enemy's skill list entirely so it is limited
    /// to auto-attack, regardless of what its weapon would otherwise resolve to.</summary>
    bool NpcAutoAttackOnly { get; }

    /// <summary>Dev-only, off by default: every spawned humanoid virtual enemy has body + legs
    /// stripped (bare smallclothes) regardless of its real equipment.</summary>
    bool VirtualEnemyStripBodyLegs { get; }

    /// <summary>Dev-only, off by default: every spawned humanoid virtual enemy has everything except
    /// body + legs stripped (head, hands, feet, ears, neck, wrists, rings).</summary>
    bool VirtualEnemyStripAccessories { get; }

    /// <summary>Dev-only, off by default: the automatic death shot also runs over the user's Active Camera.</summary>
    bool DeathShotOverActiveCamera { get; }

    /// <summary>True while the dev enemy-pack gate is waiting for a real player hit.</summary>
    bool SuppressEnemyInitiation { get; }

    /// <summary>Release the dev enemy-pack gate after confirmed player damage lands.</summary>
    void OnPlayerAttackLanded();

    /// <summary>Dev-only attack replacement seam. True means the experimental module consumed the
    /// input and normal damage, animation, VFX, and hit feedback must not run.</summary>
    bool TryReplacePlayerAttack(uint actionId, ulong targetEntityId);

    /// <summary>World-level dev update that also runs while combat simulation is inactive.</summary>
    void TickWorld(float deltaTime);
    void Tick(float deltaTime);
    void BeforePlayerDeath();

    /// <summary>Mounted death: the player's mount is about to get its ragdoll. Returns the bones the optional
    /// module takes over, which the mount's ragdoll then leaves out; empty when it takes none.</summary>
    System.Collections.Generic.IReadOnlyList<string> BeforeMountRagdoll(nint mountAddress);

    void OnPlayerDeath(nint playerAddress);

    /// <summary>An NPC has just died. Raised before the ragdoll gates, so it still fires when
    /// death ragdolls are switched off.</summary>
    void OnNpcDeath(nint npcAddress);

    /// <summary>Clear world-bound actors on territory change or logout.</summary>
    void ResetWorldState();
    void ResetTransientState();
    void DrawToolbars(MainWindow mainWindow);
    void RestoreOcclusion();
}
