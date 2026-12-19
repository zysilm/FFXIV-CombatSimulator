using System.Buffers.Binary;
using System.Text;
using CombatSimulator;
using CombatSimulator.StoryMode;
using Lumina.Data;
using Lumina.Excel.Sheets;

// What needs the installed game and Dalamud: the names put into the generic banners, the Chinese place names and the fonts.
internal static class GameChecks
{
    internal static void Run(StoryBook book, IEnumerable<QuestRoster> battles, Action<bool, string> check, Func<string, double> em, double reasonEm)
    {
        var sqpack = Environment.GetEnvironmentVariable("FFXIV_SQPACK") ??
            @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
        if (!Directory.Exists(sqpack)) { Console.WriteLine("Game data not found. Name and font checks skipped."); return; }
        using var game = new Lumina.GameData(sqpack);
        var territories = game.GetExcelSheet<TerritoryType>()!;
        var levels = game.GetExcelSheet<Level>()!;
        foreach (var roster in battles)
        {
            var (normal, special) = QuestMap.ResolveBoth(roster.Battle, id => territories.GetRowOrDefault(id), id => levels.GetRowOrDefault(id));
            var place = territories.GetRowOrDefault((special ?? normal)?.Zone ?? 0)?.PlaceName.RowId ?? 0;
            check(place != 0 && book.Chinese.Places.ContainsKey(place), $"names.zh.json: place {place} of {roster.Title} is missing");
            if (book.ByBattle.ContainsKey(book.Source(roster.Battle))) continue;
            var enemy = roster.Enemies.FirstOrDefault(e => e.Boss) ?? roster.Enemies[0];
            foreach (var (code, language) in new[] { ("en", Language.English), ("ja", Language.Japanese), ("de", Language.German), ("fr", Language.French), ("zh", Language.None) })
            {
                string name;
                if (code == "zh") name = book.Chinese.Enemies.GetValueOrDefault(enemy.NameId, "");
                else
                {
                    var row = game.GetExcelSheet<BNpcName>(language)!.GetRowOrDefault(enemy.NameId);
                    name = StoryNames.Clean(row?.Singular.ExtractText() is { Length: > 0 } s ? s : enemy.Name, row?.Pronoun ?? 0);
                }
                check(name.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(name, @"\[[a-z]\]"), $"{roster.Title}/{code}: enemy name \"{name}\"");
                var reason = book.Find(roster.Battle, code)!.With(name, "").Reason;
                // With the longest names the line needs a 1920 px screen instead of a 1280 px one.
                check(em(reason) <= reasonEm * 1.5, $"{roster.Title}/{code}: banner line {em(reason):0.0} em with \"{name}\"");
            }
        }

        // The default font (AXIS from the game) for the other languages; Dalamud's Noto Sans CJK, Simplified face, for Chinese.
        var axis = Axis(game.GetFile("common/font/AXIS_14.fdt")!.Data);
        foreach (var language in StoryLanguage.Codes.Where(c => c != StoryLanguage.Chinese))
        {
            var missing = book.Entries.Select(e => e.Text).Concat(book.Generic.Values).Select(t => t[language])
                .SelectMany(t => t.Background.Concat(t.Defeat).Append(t.Title).Append(t.Reason)).SelectMany(s => s).Distinct().Where(c => !axis.Contains(c)).ToArray();
            check(missing.Length == 0, $"{language}: the game font lacks \"{new string(missing)}\"");
        }
        var chinese = book.ChineseCharacters().ToArray();
        var lacking = chinese.Count(c => !axis.Contains(c));
        var noto = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher/dalamudAssets/dev/UIRes/NotoSansCJK-Regular.ttc");
        if (!File.Exists(noto)) { Console.WriteLine($"Chinese: the game font lacks {lacking} of {chinese.Length} characters; Dalamud's font not found, not checked."); return; }
        var han = Noto(File.ReadAllBytes(noto), 2);
        var absent = chinese.Where(c => !han.Contains(c)).ToArray();
        check(absent.Length == 0, $"Dalamud's Chinese font lacks \"{new string(absent)}\"");
        Console.WriteLine($"Chinese: the game font lacks {lacking} of {chinese.Length} characters, Dalamud's Noto Sans CJK (Simplified) lacks {absent.Length}.");
    }

    // .fdt: the glyph table after its "fthd" header; each 16-byte glyph starts with its UTF-8 bytes as one number.
    private static HashSet<char> Axis(byte[] data)
    {
        var table = BitConverter.ToInt32(data, 8);
        var count = BitConverter.ToInt32(data, table + 4);
        var set = new HashSet<char>();
        for (int i = 0; i < count; i++)
        {
            var utf8 = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(utf8, BitConverter.ToInt32(data, table + 0x20 + i * 16));
            foreach (var c in Encoding.UTF8.GetString(utf8).Trim('\0')) set.Add(c);
        }
        return set;
    }

    // The format 12 character map of one face of a .ttc.
    private static HashSet<char> Noto(byte[] d, int face)
    {
        int I(int at) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at));
        int S(int at) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at));
        var font = I(12 + face * 4);
        var set = new HashSet<char>();
        for (int t = 0; t < S(font + 4); t++)
        {
            var record = font + 12 + t * 16;
            if (Encoding.ASCII.GetString(d, record, 4) != "cmap") continue;
            var cmap = I(record + 8);
            for (int s = 0; s < S(cmap + 2); s++)
            {
                var sub = cmap + I(cmap + 4 + s * 8 + 4);
                if (S(sub) != 12) continue;
                for (int g = 0; g < I(sub + 12); g++)
                    for (int c = I(sub + 16 + g * 12); c <= I(sub + 20 + g * 12) && c <= 0xFFFF; c++) set.Add((char)c);
            }
        }
        return set;
    }
}
