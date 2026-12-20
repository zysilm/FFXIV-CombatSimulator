// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CombatSimulator.Animation;
using CombatSimulator.Npcs;

namespace CombatSimulator.Simulation;

/// <summary>How the fight looks, as far as the engine drives it. Characters are passed by address.</summary>
public interface ICombatPresentation
{
    // Stance and weapon.
    void CapturePlayerCombatVisualState();
    void RestorePlayerCombatVisualState();
    void ClearBattleStance(SimulatedNpc npc);

    /// <summary>Brings the player's weapon out for the rest of the fight. <paramref name="instant"/> for a guard or
    /// attack; <paramref name="canDraw"/>: a fight is running and the player is up.</summary>
    void DrawPlayerWeaponForFight(string cause, bool instant, bool canDraw);

    /// <summary>Every frame: holds off the game's auto-sheathe.</summary>
    void KeepPlayerWeaponOutForFight(float deltaTime);

    // Attacks and hits.
    void PlayActionEffect(ActionEffectRequest request);

    /// <summary>The action's VFX alone: no animation, no fly text.</summary>
    void PlayActionVfx(ActionEffectRequest request);

    /// <summary>Drops the player's impact effects still waiting for their contact with this target.</summary>
    void DropPendingPlayerTargetVfx(uint targetGameId);

    void PlayHitReactionAnimation(nint actorAddress);
    void RemoveAllActiveVfx();

    // Deaths.
    void PlayPlayerDeath(bool forceCombatDeath);
    void ResetPlayerDeathAnimation();
    void PlayDeathAnimation(SimulatedNpc npc);
    void ResetDeathAnimation(nint characterAddress);

    // Emotes, by Emote sheet id.

    /// <summary>False when the emote has no animation for this character.</summary>
    bool PlayEmoteOn(nint characterAddress, uint emoteId);

    /// <summary>The emote's loop timeline, or 0 when it has none.</summary>
    ushort EmoteLoopTimeline(uint emoteId);

    /// <summary>Every frame: reasserts the loop, which the game resets.</summary>
    void HoldEmoteLoop(nint characterAddress, ushort loopTimeline);

    void ResetEmote(nint characterAddress);
}
