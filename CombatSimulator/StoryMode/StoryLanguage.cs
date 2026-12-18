// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Linq;

namespace CombatSimulator.StoryMode;

/// <summary>The languages the stories are written in, and which one "Auto" means.</summary>
internal static class StoryLanguage
{
    internal const string Auto = "auto", English = "en", Chinese = "zh";
    internal static readonly string[] Codes = [English, "ja", "de", "fr", Chinese];
    internal static readonly string[] Choices = [Auto, .. Codes];
    internal static readonly string[] Labels = ["Auto", "English", "日本語", "Deutsch", "Français", "简体中文"];

    /// <summary>The chosen language; on Auto the Dalamud UI language, else the game client's, else English.</summary>
    internal static string Resolve(string? choice, string? uiLanguage, string? clientLanguage)
        => Known(choice) ?? Known(uiLanguage) ?? Known(clientLanguage) ?? English;

    // "zh-Hans", "tw" (Dalamud's Traditional Chinese) and "de-DE" all name one of the five.
    private static string? Known(string? code)
    {
        code = code?.Trim().ToLowerInvariant().Split('-', '_')[0];
        if (code == "tw") code = Chinese;
        return Codes.FirstOrDefault(c => c == code);
    }
}
