// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CombatSimulator.Animation;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;

namespace CombatSimulator.ActionCombat;

/// <summary>How an enemy's telegraphed attack looks from its windup to the strike, and the motion's own timing.</summary>
public interface IWindupPresentation
{
    /// <summary>An enemy starts an attack. Null when nothing has to be told how it goes.</summary>
    ISkillShow? BeginSkill(uint caster, bool autoAttack, bool atPlayer);

    /// <summary>Picks the swing of a melee attack, without playing it. <paramref name="frames"/>: its contacts, at 30
    /// per second; <paramref name="projectileFlyText"/>: a projectile motion's fly-text frame (-1: none), else null.</summary>
    NpcModelActionSelection PrepareWindup(SimulatedNpc npc, uint actionId, out int[] frames, out int? projectileFlyText);

    /// <summary>The same for a ranged attack; Impact is in seconds. Null when it has no motion of its own.</summary>
    (ushort Timeline, string Path, float Impact)? PrepareRangedRelease(SimulatedNpc npc, uint actionId, bool auto);

    bool PlayRangedRelease(SimulatedNpc npc, uint target, ushort timeline, string path);

    /// <summary>The release motion brings its own VFX.</summary>
    bool HasReleaseVfx(string path);

    /// <summary>False when no windup was played.</summary>
    bool PlayNpcWindupPose(SimulatedNpc npc, uint actionId, uint targetEntityId,
        out uint modelVfxActionId, out bool modelTimelineOwnsVfx, NpcModelActionSelection? prepared = null);

    /// <summary>The cast glow; false when nothing was spawned.</summary>
    bool PlayNpcCastVfx(SimulatedNpc npc, ActionData data);

    /// <summary>A melee swing that hits nobody.</summary>
    void PlayNpcMeleeAnimationOnly(SimulatedNpc npc);

    /// <summary>How fast this enemy's motions run (1 = normal).</summary>
    float SwingRate(uint entityId);
}
