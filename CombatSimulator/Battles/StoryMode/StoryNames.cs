// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
namespace CombatSimulator.StoryMode;

internal static class StoryNames
{
    /// <summary>A sheet name as it stands alone: German inflection marks resolved by gender (0 m, 1 f, 2 n), first letter capital.</summary>
    internal static string Clean(string name, int gender)
    {
        var (ending, article) = gender switch { 1 => ("e", "die"), 2 => ("es", "das"), _ => ("er", "der") };
        name = name.Replace("[a]", ending).Replace("[t]", article).Replace("[p]", "").Trim();
        return name.Length == 0 ? name : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
