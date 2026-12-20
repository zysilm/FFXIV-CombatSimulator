// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System.Numerics;

namespace CombatSimulator.StoryMode;

/// <summary>Story mode's settings (docs/PLUGIN_ARCHITECTURE.md §7). Its own windows change them, then call
/// <see cref="Save"/>.</summary>
internal interface IStoryModeSettings
{
    bool StoryModeEnabled { get; set; }
    bool StoryModeVoted { get; set; }
    string StoryModeLanguage { get; set; }
    /// <summary>Percent; kept within 100 to 500 by the implementation.</summary>
    int StoryModeTextScale { get; set; }
    /// <summary>Null until the defeat window was first shown.</summary>
    Vector2? StoryModeDefeatPosition { get; set; }
    Vector2? StoryModeDefeatSize { get; set; }
    void Save();
}
