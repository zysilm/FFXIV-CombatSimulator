// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.Npcs;

namespace CombatSimulator.Animation;

public class ActionEffectRequest
{
    public uint SourceEntityId { get; set; }
    public Vector3 SourcePosition { get; set; }
    public uint ActionId { get; set; }
    public float AnimationLock { get; set; } = 0.6f;
    public float SourceRotation { get; set; }
    public bool IsSourcePlayer { get; set; }
    /// <summary>Caster is a hostile NPC — not the player, not a companion. Only these are subject
    /// to the VFX distance cull (config.NpcSkillVfxMaxDistance); our own side always shows.</summary>
    public bool IsHostileSource { get; set; }
    public bool IsRanged { get; set; }
    public NpcAttackStyle AttackStyle { get; set; } = NpcAttackStyle.Auto;
    public ushort AnimationStartTimelineId { get; set; }
    public ushort AnimationEndTimelineId { get; set; }

    // VFX paths resolved from Lumina + TMB data
    public string CastVfxPath { get; set; } = string.Empty;
    public string StartVfxPath { get; set; } = string.Empty;
    public List<string> CasterVfxPaths { get; set; } = new();
    public List<string> TargetVfxPaths { get; set; } = new();

    /// <summary>Cast/channel VFX already spawned when the cast began — don't spawn them again
    /// at the strike (see AnimationController.PlayNpcCastVfx).</summary>
    public bool SuppressCastVfx { get; set; }

    /// <summary>The selected model-family timeline owns its complete native VFX track. Suppress
    /// the simulator Action's unrelated caster/target VFX so it cannot overwrite that pairing.</summary>
    public bool SuppressActionVfx { get; set; }

    /// <summary>Seconds from this effect being played to the weapon actually connecting (a bow's
    /// release plus the arrow's flight). Negative = unknown; the hit-feedback delay rule applies.</summary>
    public float ContactDelay { get; set; } = -1f;

    public List<TargetEffect> Targets { get; set; } = new();
}
