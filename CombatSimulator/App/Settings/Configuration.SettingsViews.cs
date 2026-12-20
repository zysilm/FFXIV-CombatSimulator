// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;
using CombatSimulator.ActionCombat;
using CombatSimulator.Animation;
using CombatSimulator.Battle;
using CombatSimulator.Combat;
using CombatSimulator.Composition;
using CombatSimulator.Effects;
using CombatSimulator.Gui;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using CombatSimulator.Voice;

namespace CombatSimulator;

/// <summary>
/// The settings views a module or system is given instead of the whole Configuration
/// (docs/PLUGIN_ARCHITECTURE.md §7), read-only unless the view says otherwise. Declarations only: every
/// member is an existing one, and the few with another name or type are explicit (non-public)
/// implementations, which the JSON serializer and the reflection-based "reset to defaults" do not see.
/// </summary>
public partial class Configuration :
    // The fight's systems.
    ICombatAiSettings, IBattleRuleSettings, ICombatRosterSettings, ICombatEngineSettings,
    IActionComboSettings, IActionInputSettings, IPlayerHitboxSettings, IPlayerGuardSettings,
    IEnemyAttackSettings, IHitFeedbackSettings, IEnemyAreaDisplaySettings,
    IVirtualEnemyLookAtSettings, IActionDataSettings,
    // Enemies, taking one over, and the crowd.
    INpcSelectorSettings, INpcSpawnerSettings, INpcActionProfileSettings, INpcScaleSettings,
    IMapEnemySensingSettings, IEnemyControlSettings, Spectators.ISpectatorSettings,
    // Animation, voices and effects.
    IAnimationSettings, IVoiceSettings, IArrowImpactSettings, IPlayerWeaponVisibilitySettings,
    // Ragdoll trigger profiles (the ragdolls themselves read the settings through ConfigRagdollSettings).
    IRagdollTriggerProfileSettings,
    // Severed parts and armour.
    IDismembermentSettings, Dev.IKoStripSettings, Dev.IArmorDetachmentByHpSettings,
    // The cameras.
    Camera.ICameraModeSettings, Camera.IActiveCameraSettings, Camera.IDynamicCameraSettings,
    Camera.IDuelCameraSettings, Camera.IDeathShotSettings, Camera.ICutsceneShotSettings,
    // Story mode.
    StoryMode.IStoryModeSettings,
    // The overlays.
    IHpBarSettings, IDamageNumberSettings, ICombatLinkSettings, IActionOverlaySettings,
    IDynamicCameraDebugSettings, IRagdollDebugSettings,
    // The update log window.
    UpdateLog.IUpdateLogSettings,
    // The feature modules (Composition/ModuleSettings.cs).
    IActorsModuleSettings, ICorpseModuleSettings, ICombatModuleSettings, IBattleModuleSettings,
    IPresentationModuleSettings
{
    Simulation.WarFallenRule IBattleRuleSettings.FallenRule => (Simulation.WarFallenRule)WarFallenRule;
    bool IBattleRuleSettings.Hostages => WarCaptives;
    bool IBattleRuleSettings.Retreat => WarRetreat;
    uint IBattleRuleSettings.CaptiveEmoteId => WarCaptiveEmoteId;
    IReadOnlyCollection<string> IEnemyControlSettings.DismemberPocBones => DismemberPocBones;
    IReadOnlyDictionary<string, Dictionary<string, List<int>>> IVoiceSettings.EnemyVoiceEntryLabels => EnemyVoiceEntryLabels;
}
