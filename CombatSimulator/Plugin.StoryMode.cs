// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;

namespace CombatSimulator;

/// <summary>Story mode's place in the plugin (docs/STORY_MODE.md): the battle's events and the banner. Its option is
/// in the War Selector's Experimental section, the held start is called from Plugin.FightOnly.cs, its windows from <see cref="OnDraw"/>.</summary>
public sealed unsafe partial class CombatSimulatorPlugin
{
    private StoryMode.StoryModeController? storyMode;

    private void InitStoryMode()
    {
        storyMode = new(config, log, () => mapRequest != null, () => combatEngine.IsActive);
        mainWindow.DrawStoryOption = storyMode.DrawOption;
        combatEvents.SimulationStarted += () => storyMode.Flow.Started(mainWindow.StartingQuestBattle);
        combatEvents.SimulationReset += () => storyMode.Flow.Reset(combatEngine.IsActive);
        combatEvents.OutcomeDecided += won => storyMode.Flow.Outcome(won, Environment.TickCount64);
        battleModule.Banner.Substitute = storyMode.Banner;
    }
}
