// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
namespace CombatSimulator;

public partial class Configuration
{
    /// <summary>Fight Only battles open with their story and end a defeat with it. Off by default; turning it on asks first.</summary>
    public bool StoryModeEnabled { get; set; }
    /// <summary>This installation has voted on story mode (<see cref="StoryMode.StoryVote"/>).</summary>
    public bool StoryModeVoted { get; set; }
    /// <summary>"auto", or a code of <see cref="StoryMode.StoryLanguage.Codes"/>.</summary>
    public string StoryModeLanguage { get; set; } = StoryMode.StoryLanguage.Auto;
    private int storyModeTextScale = 100;
    /// <summary>Size of the story text in the start popup and the defeat window, in percent (100 to 500, 100 = normal).</summary>
    public int StoryModeTextScale
    {
        get => System.Math.Clamp(storyModeTextScale, 100, 500);
        set => storyModeTextScale = System.Math.Clamp(value, 100, 500);
    }
    /// <summary>Where the user last left the defeat window, from the screen's top left corner, and its size; null until it was first shown.</summary>
    public System.Numerics.Vector2? StoryModeDefeatPosition { get; set; }
    public System.Numerics.Vector2? StoryModeDefeatSize { get; set; }
}
