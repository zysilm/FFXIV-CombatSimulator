using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using CombatSimulator;
using CombatSimulator.StoryMode;

// Story mode, offline: every text file, the language choice, the start / cancel / defeat flow and the confirmation
// before it turns on. Run: dotnet run -c Release (add "stats" for the sizes). Names and fonts are checked where the game
// and Dalamud are installed. STORY_ROOT reads the texts from another folder (a writer's draft) instead of the plugin's.
Console.OutputEncoding = System.Text.Encoding.UTF8;
int checks = 0;
var failures = new List<string>();
void Check(bool ok, string what) { checks++; if (!ok) failures.Add(what); }

static string Here([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
var root = Path.GetFullPath(Environment.GetEnvironmentVariable("STORY_ROOT") is { Length: > 0 } custom ? custom
    : Path.Combine(Here(), "../../CombatSimulator/Resources/StoryMode"));
var files = Directory.GetFiles(root, "*.json", SearchOption.AllDirectories)
    .Select(f => (Path.GetRelativePath(root, f).Replace('\\', '.'), (Func<Stream>)(() => File.OpenRead(f))));
var book = StoryBook.Load(files, p => failures.Add(p));
var battles = QuestRosterMap.Profiles.ToDictionary(p => p.Battle);

// ── Texts ──
// The banner does not wrap: 1 em a CJK character, 0.55 em a Latin one, so that both lines fit a 1280 px wide screen.
const double TitleEm = 18, ReasonEm = 42;
static double Em(string s) => s.Sum(c => c >= 0x2E80 ? 1 : .55);
static bool Cjk(string s) => s.Any(c => c is >= '\u4E00' and <= '\u9FFF');
var placeholder = new Regex(@"\{[^}]*\}|[{}]");
// A tripwire, not a judge: the writing guide's hard limit (docs/STORY_MODE.md) is checked by the reader of every text.
var banned = new Regex(@"\b(naked|nude|nudity|breasts?|grop\w+|fondl\w+|erotic|lust\w*|moan\w*|rape\w*|seduc\w+|nackt\w*|busen|stöhn\w*|vergewaltig\w*|lüstern\w*|nue?s?|seins|viol(er|ée?s?)|gémi\w*|caress\w+)\b|裸|全裸|胸を揉|喘ぎ|犯され|乳房|呻吟|强奸|猥亵|抚摸|性感", RegexOptions.IgnoreCase);

void CheckText(string where, Dictionary<string, StoryText> text)
{
    Check(text.Keys.Order().SequenceEqual(StoryLanguage.Codes.Order()), $"{where}: languages are {string.Join(",", text.Keys)}");
    foreach (var (language, t) in text)
    {
        var at = $"{where}/{language}";
        Check(t.Background.Length is >= 1 and <= 3, $"{at}: background has {t.Background.Length} paragraphs (1-3)");
        Check(t.Defeat.Length is >= 2 and <= 4, $"{at}: defeat has {t.Defeat.Length} paragraphs (2-4)");
        foreach (var line in t.Background.Concat(t.Defeat).Append(t.Title).Append(t.Reason))
        {
            Check(line.Length > 0 && line == line.Trim() && !line.Contains('\n'), $"{at}: empty or untrimmed text");
            Check(placeholder.Matches(line).All(m => m.Value is "{enemy}" or "{place}"), $"{at}: unknown placeholder in \"{line[..Math.Min(40, line.Length)]}\"");
            Check(!banned.IsMatch(line), $"{at}: \"{banned.Match(line).Value}\" breaks the writing guide");
        }
        var all = string.Concat(t.Background.Concat(t.Defeat));
        Check(Cjk(all) == language is "ja" or "zh", $"{at}: not in its language");
        if (language == "ja") Check(all.Any(c => c is >= '\u3041' and <= '\u3096'), $"{at}: no kana");
        if (language == "zh") Check(!all.Any(c => c is >= '\u3041' and <= '\u30F6'), $"{at}: kana in Chinese");
        Check(Em(t.Title) <= TitleEm, $"{at}: title too long ({Em(t.Title):0.0} of {TitleEm} em)");
        Check(Em(t.Reason) <= ReasonEm, $"{at}: reason too long ({Em(t.Reason):0.0} of {ReasonEm} em)");
    }
}
foreach (var entry in book.Entries)
{
    Check(entry.Battles.Length > 0, $"{entry.Note}: no battle");
    foreach (var battle in entry.Battles) Check(battles.ContainsKey(battle), $"{entry.Note}: unknown battle {battle}");
    CheckText($"{entry.Note} [{string.Join(",", entry.Battles)}]", entry.Text);
}
foreach (var (kind, text) in book.Generic) CheckText($"generic {kind}", text);

// ── Every battle has a kind, and through it a story in every language ──
Check(book.Generic.ContainsKey(StoryBook.DefaultKind), "no generic story of the default kind");
foreach (var (battle, kind) in book.Kinds)
{
    Check(battles.ContainsKey(battle), $"kinds.json: unknown battle {battle}");
    Check(book.Generic.ContainsKey(kind), $"kinds.json: kind {kind} has no generic story");
}
foreach (var (battle, roster) in battles)
{
    // An earlier fight without a story of its own tells its main battle's story, so that one must have its own.
    var source = book.Source(battle);
    if (source != battle) Check(book.ByBattle.ContainsKey(source) && PreBattle.Find(battle)?.Battle == source, $"{roster.Title}: its main battle has no story");
    else if (PreBattle.Find(battle) is { } own && !book.ByBattle.ContainsKey(battle)) Check(false, $"{roster.Title}: the main battle (and itself) has no story");
    else Check(book.Kinds.ContainsKey(battle), $"kinds.json: {roster.Title} ({battle}) is missing");
    foreach (var language in StoryLanguage.Codes)
        Check(book.Find(battle, language) is { Title.Length: > 0, Background.Length: > 0, Defeat.Length: > 0 }, $"{roster.Title}/{language}: no story");
    // The enemy name put into the story is the one of the battle whose story is told.
    var told = battles[source];
    var enemy = told.Enemies.FirstOrDefault(e => e.Boss) ?? told.Enemies[0];
    Check(book.Chinese.Enemies.ContainsKey(enemy.NameId), $"names.zh.json: {enemy.Name} ({enemy.NameId}) is missing");
}
// Earlier fights of a duty's room: no keys of their own in the story files, the room's story is told.
foreach (var pre in PreBattle.All.Where(p => DutyBattle.Find(p.Battle) != null))
    foreach (var language in StoryLanguage.Codes)
        Check(!book.ByBattle.ContainsKey(pre.Key) && book.Source(pre.Key) == pre.Battle && book.Find(pre.Key, language) == book.Find(pre.Battle, language),
            $"{pre.Roster.Title}/{language}: not the story of its main battle");
// Without a story of its own, the main battle's story is the Pre's; with no story at all, the generic one (the test above fails then).
{
    var main = new StoryEntry { Battles = [1], Text = new() { ["en"] = new() { Title = "main" } } };
    var lone = new StoryBook();
    lone.ByBattle[1] = main;
    Check(lone.Source(1) == 1 && lone.Source(2) == 2 && lone.Find(1, "en")!.Title == "main" && lone.Find(2, "en") == null, "story lookup");
}
Check(book.Find(0, "xx") is { Title.Length: > 0 }, "unknown battle and language have no English fallback");
var filled = new StoryText { Background = ["{enemy} at {place}"], Defeat = ["x"], Title = "{enemy}", Reason = "{place}" }.With("A", "B");
Check(filled is { Title: "A", Reason: "B" } && filled.Background[0] == "A at B", "placeholders");

// ── Language ──
foreach (var (choice, ui, client, expected) in new (string?, string?, string?, string)[]
{
    ("auto", "zh", "en", "zh"), ("auto", "de", "ja", "de"), ("auto", "tw", "en", "zh"), ("auto", "zh-Hans", "en", "zh"), ("auto", "fr-FR", "en", "fr"),
    ("auto", "ko", "ja", "ja"), ("auto", "it", "fr", "fr"), ("auto", "", "de", "de"), ("auto", null, null, "en"), ("auto", "ru", null, "en"),
    ("ja", "zh", "en", "ja"), ("zh", "en", "en", "zh"), ("nonsense", "de", "en", "de"), (null, "en", "ja", "en"),
})
    Check(StoryLanguage.Resolve(choice, ui, client) == expected, $"language {choice}/{ui}/{client} is not {expected}");
Check(StoryLanguage.Choices.Length == StoryLanguage.Labels.Length, "language labels");
Check(StoryNames.Clean("klein[a] Goblin", 0) == "Kleiner Goblin" && StoryNames.Clean("Tesleen [t] Bekehrt[a]", 1) == "Tesleen die Bekehrte"
    && StoryNames.Clean("hunting falcon", 0) == "Hunting falcon" && StoryNames.Clean("", 0) == "", "names");

// ── Flow ──
{
    const uint A = 31, B = 155;
    int begun = 0;
    StoryFlow Asked() { var f = new StoryFlow(); f.Offer(A, 259, () => begun++); return f; }

    var flow = Asked();
    Check(flow.Now == StoryFlow.Step.Asking && begun == 0, "offering starts nothing");
    flow.Tick(1, false, false);
    Check(flow.Now == StoryFlow.Step.Asking, "the popup waits");
    flow.Cancel(); flow.Confirm();
    Check(flow.Now == StoryFlow.Step.Idle && begun == 0, "cancel starts nothing, also not later");

    flow = Asked(); flow.Confirm(); flow.Confirm();
    Check(flow.Now == StoryFlow.Step.Waiting && begun == 1, "confirm starts once");
    flow.Cancel();
    Check(flow.Now == StoryFlow.Step.Waiting, "cancel after confirm is the travel's own");
    flow.Tick(10, true, false);
    Check(flow.Now == StoryFlow.Step.Waiting, "travelling");
    flow.Started(A); flow.Reset(true);
    Check(flow.Now == StoryFlow.Step.Fighting, "fighting");
    flow.Outcome(false, 1000);
    Check(flow.Lost && !flow.DefeatOpen, "the banner comes first");
    flow.Tick(1000 + StoryFlow.DefeatDelayMs - 1, false, true);
    Check(!flow.DefeatOpen, "too early");
    flow.Tick(1000 + StoryFlow.DefeatDelayMs, false, true);
    Check(flow.DefeatOpen, "the story follows");
    flow.CloseDefeat(); flow.Tick(9000, false, true); flow.Outcome(false, 9100); flow.Tick(99000, false, true);
    Check(flow.Lost && !flow.DefeatOpen, "closed stays closed; the first outcome stands");
    flow.Reset(true);
    Check(!flow.Lost && flow.Now == StoryFlow.Step.Fighting, "a reset is the same fight again");
    flow.Outcome(true, 1); flow.Outcome(false, 2); flow.Tick(99000, false, true);
    Check(!flow.Lost && !flow.DefeatOpen, "victory changes nothing");
    flow.Reset(true); flow.Outcome(false, 5000); flow.Reset(false); flow.Tick(99000, false, false);
    Check(!flow.DefeatOpen && flow.Now == StoryFlow.Step.Idle, "stopped before the story opened");

    flow = Asked(); flow.Confirm(); flow.Started(A); flow.Outcome(false, 1); flow.Tick(99000, false, true); flow.Reset(false);
    Check(flow.DefeatOpen && flow.Battle == A, "an open story stays readable after leaving");
    flow.Outcome(false, 2); flow.Started(B);
    Check(!flow.DefeatOpen && !flow.Lost, "another battle closes it");

    flow = Asked(); flow.Confirm(); flow.Tick(10, true, false); flow.Tick(20, false, false); flow.Started(A); flow.Outcome(false, 30);
    Check(!flow.Lost, "a cancelled travel leaves no story for a later start");
    flow = Asked(); flow.Confirm(); flow.Started(B); flow.Outcome(false, 30);
    Check(!flow.Lost, "another battle is not this story");
    flow = new StoryFlow(); flow.Started(A); flow.Outcome(false, 30);
    Check(!flow.Lost, "outside story mode nothing happens");
    flow = new StoryFlow(); flow.Offer(A, 1, () => flow.Started(A)); flow.Confirm();
    Check(flow.Now == StoryFlow.Step.Fighting, "a battle that starts at once");
}

GameChecks.Run(book, battles.Values, Check, Em, ReasonEm);

// ── Sizes ──
if (args.Contains("stats"))
    foreach (var language in StoryLanguage.Codes)
    {
        static int Size(StoryText t) => t.Background.Concat(t.Defeat).Append(t.Title).Append(t.Reason).Sum(s => s.Length);
        Console.WriteLine($"{language}: hand-written {book.Entries.Average(e => Size(e.Text[language])):0} characters (background {book.Entries.Average(e => e.Text[language].Background.Sum(s => s.Length)):0}, " +
            $"defeat {book.Entries.Average(e => e.Text[language].Defeat.Sum(s => s.Length)):0}), generic {book.Generic.Values.Average(t => Size(t[language])):0}");
    }

Console.WriteLine($"{book.Entries.Count} entries for {book.ByBattle.Count} of {battles.Count} battles, {book.Generic.Count} generic kinds; {checks} checks, {failures.Count} failed");
foreach (var f in failures.Distinct()) Console.WriteLine("  FAILED " + f);

// ── The confirmation before story mode turns on (its own count, so the line above stays comparable) ──
var consentChecks = 0;
var consentFailures = new List<string>();
void Consent(bool ok, string what) { consentChecks++; if (!ok) consentFailures.Add(what); }
{
    var c = new StoryConsent();
    Consent(!c.Asking && c.Answer(true) == null, "nothing asked, nothing to answer");
    Consent(!c.Ticked(true) && c.Asking, "ticking on asks and stays off");
    Consent(c.Answer(true) == true && !c.Asking, "Turn on turns it on");
    Consent(c.Answer(true) == null, "one answer per question");
    Consent(!c.Ticked(true) && c.Answer(false) == false && !c.Asking, "Cancel (or closing) keeps it off");
    Consent(!c.Ticked(false) && !c.Asking, "unticking is at once and asks nothing");
    c.Ticked(true);
    Consent(!c.Ticked(false) && !c.Asking && c.Answer(true) == null, "unticking while asked drops the question");
    c.Ticked(true); c.Answer(true);
    Consent(!c.Ticked(true) && c.Asking, "asked again every time it is ticked on");
}
Console.WriteLine($"Consent: {consentChecks} checks, {consentFailures.Count} failed");
foreach (var f in consentFailures) Console.WriteLine("  FAILED " + f);
return failures.Count == 0 && consentFailures.Count == 0 ? 0 : 1;
