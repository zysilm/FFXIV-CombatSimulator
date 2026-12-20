// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CombatSimulator.StoryMode;

/// <summary>One battle's story in one language. Paragraphs are separate strings.</summary>
internal sealed class StoryText
{
    public string[] Background { get; set; } = [];
    public string[] Defeat { get; set; } = [];
    /// <summary>The banner's large line and the line under it.</summary>
    public string Title { get; set; } = "";
    public string Reason { get; set; } = "";

    internal StoryText With(string enemy, string place)
    {
        string Fill(string s) => s.Replace("{enemy}", enemy, StringComparison.Ordinal).Replace("{place}", place, StringComparison.Ordinal);
        return new() { Background = Background.Select(Fill).ToArray(), Defeat = Defeat.Select(Fill).ToArray(), Title = Fill(Title), Reason = Fill(Reason) };
    }
}

/// <summary>A hand-written story. Several battles may share one (a trial and its Extreme).</summary>
internal sealed class StoryEntry
{
    public uint[] Battles { get; set; } = [];
    /// <summary>For the people editing the file; the battle key decides.</summary>
    public string Note { get; set; } = "";
    public Dictionary<string, StoryText> Text { get; set; } = [];
}

/// <summary>
/// The stories: Battles/*.json by battle key, generic.json by kind of enemy for every other battle,
/// kinds.json (kind of each battle) and names.zh.json (Chinese names; the game's sheets have the rest).
/// </summary>
internal sealed class StoryBook
{
    internal const string DefaultKind = "other";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal sealed class ChineseNames
    {
        public Dictionary<uint, string> Enemies { get; set; } = [];
        public Dictionary<uint, string> Places { get; set; } = [];
    }

    internal readonly List<StoryEntry> Entries = [];
    internal readonly Dictionary<uint, StoryEntry> ByBattle = [];
    internal Dictionary<string, Dictionary<string, StoryText>> Generic = [];
    internal readonly Dictionary<uint, string> Kinds = [];
    internal ChineseNames Chinese = new();

    /// <summary>Reads the files ("Battles/x.json", "generic.json", ...). A broken file is reported and left out.</summary>
    internal static StoryBook Load(IEnumerable<(string Name, Func<Stream> Open)> files, Action<string> problem)
    {
        var book = new StoryBook();
        foreach (var (name, open) in files.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            try
            {
                using var stream = open();
                T Read<T>() => JsonSerializer.Deserialize<T>(stream, Json) ?? throw new JsonException("empty");
                if (name == "generic.json") book.Generic = Read<Dictionary<string, Dictionary<string, StoryText>>>();
                else if (name == "names.zh.json") book.Chinese = Read<ChineseNames>();
                else if (name == "kinds.json")
                {
                    foreach (var (kind, battles) in Read<Dictionary<string, uint[]>>())
                        foreach (var battle in battles)
                            if (!book.Kinds.TryAdd(battle, kind)) problem($"{name}: battle {battle} has two kinds");
                }
                else
                    foreach (var entry in Read<StoryEntry[]>())
                    {
                        book.Entries.Add(entry);
                        foreach (var battle in entry.Battles)
                            if (!book.ByBattle.TryAdd(battle, entry)) problem($"{name}: battle {battle} is written twice");
                    }
            }
            catch (Exception ex) { problem($"{name}: {ex.Message}"); }
        }
        return book;
    }

    /// <summary>The battle whose story is told: itself when it has one, else its main battle (an earlier fight of it), else itself.</summary>
    internal uint Source(uint battle)
    {
        if (ByBattle.ContainsKey(battle)) return battle;
        var main = PreBattle.QuestBattleOf(battle);
        return ByBattle.ContainsKey(main) ? main : battle;
    }

    /// <summary>The battle's own story, the story of its main battle, or the generic one of its kind of enemy; null only when the files are missing.</summary>
    internal StoryText? Find(uint battle, string language)
    {
        battle = Source(battle);
        var text = ByBattle.TryGetValue(battle, out var entry) ? entry.Text
            : Generic.GetValueOrDefault(Kinds.GetValueOrDefault(battle, Kinds.GetValueOrDefault(PreBattle.QuestBattleOf(battle), DefaultKind))) ?? Generic.GetValueOrDefault(DefaultKind);
        return text?.GetValueOrDefault(language) ?? text?.GetValueOrDefault(StoryLanguage.English);
    }

    /// <summary>Every character the Chinese texts and names use, for the font.</summary>
    internal IEnumerable<char> ChineseCharacters()
        => Entries.Select(e => e.Text).Concat(Generic.Values)
            .Select(t => t.GetValueOrDefault(StoryLanguage.Chinese)).OfType<StoryText>()
            .SelectMany(t => t.Background.Concat(t.Defeat).Append(t.Title).Append(t.Reason))
            .Concat(Chinese.Enemies.Values).Concat(Chinese.Places.Values).Concat(StoryLanguage.Labels)
            .SelectMany(s => s).Distinct();
}
