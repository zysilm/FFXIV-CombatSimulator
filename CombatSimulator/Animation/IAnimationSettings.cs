// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Animation;

/// <summary>
/// The settings the animation controller reads (docs/PLUGIN_ARCHITECTURE.md §7): which skill effects are shown,
/// the hit, guard and telegraph effects, and when a hit's effect lands. Read-only.
/// </summary>
public interface IAnimationSettings
{
    bool EnableCharacterVfx { get; }
    bool EnableTargetVfx { get; }
    /// <summary>0 all, 1 a few whole skills at a time (<see cref="SkillVfxPolicy"/>), 2 none.</summary>
    int OthersSkillEffects { get; }
    /// <summary>Yalms from the camera; 0 = no limit.</summary>
    float NpcSkillVfxMaxDistance { get; }
    bool EnableHitVfx { get; }
    string HitVfxPath { get; }
    bool EnableHitFeedback { get; }
    /// <summary>Seconds from the player's key press to the hit's effect.</summary>
    float HitFeedbackDelay { get; }
    /// <summary>0 = the one found in the game data.</summary>
    ushort GuardTimelineId { get; }
    string GuardSuccessVfxPath { get; }
    string EnemyTelegraphVfxPath { get; }
}
