// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.IO;
using System.Linq;
using System.Numerics;
using CombatSimulator.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace CombatSimulator.StoryMode;

/// <summary>Story mode in the game: its option and the confirmation before it turns on, the two popups, the banner's
/// words and the Chinese font. What happens when is <see cref="StoryFlow"/>'s; inert while the option is off.</summary>
internal sealed class StoryModeController(IStoryModeSettings config, IPluginLog log, Func<bool> travelling, Func<bool> battleActive) : IDisposable
{
    private const string ResourcePrefix = "CombatSimulator.Resources.StoryMode.";
    private const string AskPopup = "Story###storyModeAsk";
    private const string ConsentPopup = "Story mode###storyModeConsent";
    private const string VotePopup = "Vote###storyModeVote";

    internal readonly StoryFlow Flow = new();
    // Read once, by whichever needs it first: a popup or the font build (which runs on another thread).
    private readonly Lazy<StoryBook> book = new(() => LoadBook(log));
    private readonly StoryConsent consent = new();
    private readonly StoryVote vote = new(config, log);
    private IFontHandle? chineseFont;
    private (uint Battle, uint Zone, string Language, StoryText Text)? shown;
    private bool askOpened, consentOpened;

    private bool Active => config.StoryModeEnabled;
    private StoryBook Book => book.Value;
    private string Language => StoryLanguage.Resolve(config.StoryModeLanguage, Services.PluginInterface.UiLanguage,
        Services.DataManager.Language switch
        {
            ClientLanguage.Japanese => "ja", ClientLanguage.German => "de", ClientLanguage.French => "fr",
            ClientLanguage.English => "en", _ => null,
        });

    private static StoryBook LoadBook(IPluginLog log)
    {
        // Folders become dots in a resource name: "…StoryMode.Battles.sample.json".
        var assembly = typeof(StoryModeController).Assembly;
        var book = StoryBook.Load(assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(n => (n[ResourcePrefix.Length..], (Func<Stream>)(() => assembly.GetManifestResourceStream(n)!))),
            problem => log.Warning($"StoryMode: {problem}"));
        log.Info($"StoryMode: {book.Entries.Count} stories for {book.ByBattle.Count} battles, {book.Generic.Count} generic kinds");
        return book;
    }

    // ── Start ──

    /// <summary>The checkbox and the vote beside it. Off at once; on only after the confirmation (<see cref="DrawConsent"/>).</summary>
    internal void DrawOption()
    {
        var on = config.StoryModeEnabled;
        var clicked = ImGui.Checkbox("Story mode", ref on);
        ImGui.SameLine();
        if (ImGui.Button("Vote for this feature")) ImGui.OpenPopup(VotePopup);
        if (ImGui.BeginPopup(VotePopup))
        {
            DrawVote();
            ImGui.EndPopup();
        }
        if (!clicked) return;
        config.StoryModeEnabled = consent.Ticked(on); // off either way: on waits for the answer
        consentOpened = false;
        if (on) return;
        config.Save();
        Flow.Clear();
        log.Info("StoryMode: turned off");
    }

    // In the vote popup and in the confirmation popup.
    private void DrawVote()
    {
        ImGui.TextUnformatted("Should story mode stay?");
        var now = vote.Now();
        if (now == StoryVote.State.Done) { ImGui.TextDisabled("Thanks for voting."); return; }
        ImGui.BeginDisabled(now == StoryVote.State.Sending);
        if (ImGui.Button("Yes, keep it")) vote.Send(remove: false);
        ImGui.SameLine();
        if (ImGui.Button("No, remove it")) vote.Send(remove: true);
        ImGui.EndDisabled();
        ImGui.TextDisabled(now switch
        {
            StoryVote.State.Sending => "Sending...",
            StoryVote.State.Failed => "Could not reach GitHub. Please try again.",
            _ => "You can vote only once. Votes are counted through this plugin's GitHub.",
        });
    }

    /// <summary>True when the start waits for the popup; otherwise it goes on as if story mode did not exist.</summary>
    internal bool Hold(uint battle, uint zone, System.Action start)
    {
        if (!Active) { Flow.Clear(); return false; }
        Flow.Offer(battle, zone, start);
        askOpened = false;
        return true;
    }

    // ── Windows ──

    internal void Draw()
    {
        if (consent.Asking) DrawConsent();
        if (!Active)
        {
            if (Flow.Now != StoryFlow.Step.Idle || Flow.DefeatOpen) Flow.Clear();
            return;
        }
        _ = ChineseFont; // built ahead of the first popup
        Flow.Tick(Environment.TickCount64, travelling(), battleActive());
        if (Flow.Now == StoryFlow.Step.Asking) DrawAsk();
        if (Flow.DefeatOpen) DrawDefeat();
    }

    // Before the option turns on, every time it is ticked. Cancel or closing the popup leaves it off.
    private void DrawConsent()
    {
        if (!consentOpened) { ImGui.OpenPopup(ConsentPopup); consentOpened = true; }
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(.5f, .5f));
        var open = true;
        bool? answer = false;
        if (ImGui.BeginPopupModal(ConsentPopup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            answer = null;
            ImGui.PushTextWrapPos(380f * ImGuiHelpers.GlobalScale);
            ImGui.TextUnformatted("The stories may contain spoilers for the game's story.");
            ImGui.TextUnformatted("The story texts were written by AI based on the game's story.");
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, .35f, .3f, 1f));
            ImGui.TextUnformatted("This feature is experimental and may be removed at any time.");
            ImGui.PopStyleColor();
            ImGui.PopTextWrapPos();
            ImGui.Spacing();
            if (ImGui.Button("Turn on")) answer = true;
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) answer = false;
            if (answer != null) ImGui.CloseCurrentPopup();
            ImGui.Separator();
            DrawVote();
            ImGui.EndPopup();
        }
        if (answer is not { } turnOn || consent.Answer(turnOn) is not { } enabled) return;
        if (enabled)
        {
            config.StoryModeEnabled = true;
            config.Save();
        }
        log.Info(enabled ? "StoryMode: turned on (confirmed)" : "StoryMode: left off (cancelled)");
    }

    private void DrawAsk()
    {
        if (!askOpened) { ImGui.OpenPopup(AskPopup); askOpened = true; }
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(.5f, .5f));
        var open = true;
        if (!ImGui.BeginPopupModal(AskPopup, ref open, ImGuiWindowFlags.AlwaysAutoResize)) { Flow.Cancel(); return; }
        LanguageCombo();
        var scale = config.StoryModeTextScale / 100f;
        var display = ImGui.GetIO().DisplaySize;
        // Wider with bigger text, never past the screen; the height is the measured text, capped, and the child scrolls.
        var width = MathF.Min(560f * ImGuiHelpers.GlobalScale * MathF.Sqrt(scale), display.X * .9f);
        using (PushFont())
        {
            var lines = Current().Background;
            var wrap = width - ImGui.GetStyle().ScrollbarSize - ImGui.GetStyle().WindowPadding.X * 2;
            // Measured at normal size, then scaled: the popup window itself keeps its font scale.
            var height = lines.Sum(l => ImGui.CalcTextSize(l, false, wrap / scale).Y * scale + ImGui.GetStyle().ItemSpacing.Y * 3) + ImGui.GetStyle().WindowPadding.Y * 2;
            var cap = display.Y * (.55f + .2f * (scale - 1f) / 4f);
            Paragraphs(lines, new Vector2(width, MathF.Min(height, cap)), scale);
        }
        if (ImGui.Button("Confirm"))
        {
            ImGui.CloseCurrentPopup();
            Flow.Confirm();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel")) { ImGui.CloseCurrentPopup(); Flow.Cancel(); }
        ImGui.EndPopup();
    }

    // Opens where and as large as the user last left it. The first time: to the right of the screen, clear of the
    // fallen character in the middle and of the banner above, larger with larger text. Takes no focus.
    private void DrawDefeat()
    {
        var screen = ImGui.GetMainViewport();
        var scale = config.StoryModeTextScale / 100f;
        var size = Vector2.Min(config.StoryModeDefeatSize ?? new Vector2(
            MathF.Min(400f * ImGuiHelpers.GlobalScale * MathF.Sqrt(scale), screen.Size.X * .6f), screen.Size.Y * (.5f + .35f * (scale - 1f) / 4f)), screen.Size);
        // Kept on the screen, should the resolution have changed since.
        var position = Vector2.Clamp(config.StoryModeDefeatPosition ?? screen.Size * new Vector2(.985f, .58f) - size * new Vector2(1f, .5f),
            Vector2.Zero, screen.Size - size);
        ImGui.SetNextWindowPos(screen.Pos + position, ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(size, ImGuiCond.Appearing);
        var open = true;
        if (ImGui.Begin("Defeat###storyModeDefeat", ref open, ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav))
        {
            (position, size) = (ImGui.GetWindowPos() - screen.Pos, ImGui.GetWindowSize());
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) && (position != config.StoryModeDefeatPosition || size != config.StoryModeDefeatSize))
            {
                (config.StoryModeDefeatPosition, config.StoryModeDefeatSize) = (position, size);
                config.Save();
            }
            LanguageCombo();
            using (PushFont()) Paragraphs(Current().Defeat, new Vector2(0, -ImGui.GetFrameHeightWithSpacing()), scale);
            if (ImGui.Button("Close")) open = false;
        }
        ImGui.End();
        if (!open) Flow.CloseDefeat();
    }

    // The scale is set inside the child, so only the story text grows; the window's combo, slider and buttons stay as they are.
    private static void Paragraphs(string[] paragraphs, Vector2 size, float scale)
    {
        if (ImGui.BeginChild("##story", size, true))
        {
            ImGui.SetWindowFontScale(scale);
            foreach (var paragraph in paragraphs)
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextUnformatted(paragraph);
                ImGui.PopTextWrapPos();
                ImGui.Spacing();
            }
        }
        ImGui.EndChild();
    }

    // The language combo and, on the same row, the text size slider (one saved setting for both windows).
    private void LanguageCombo()
    {
        // Always in the Chinese font: the default one may lack its own name's characters.
        using var font = ChineseFont is { Available: true } han ? han.Push() : null;
        var index = Math.Max(0, Array.IndexOf(StoryLanguage.Choices, config.StoryModeLanguage));
        ImGui.SetNextItemWidth(160f * ImGuiHelpers.GlobalScale);
        if (ImGui.Combo("##storyLanguage", ref index, StoryLanguage.Labels, StoryLanguage.Labels.Length))
        {
            config.StoryModeLanguage = StoryLanguage.Choices[index];
            config.Save();
        }
        ImGui.SameLine();
        var percent = config.StoryModeTextScale;
        ImGui.SetNextItemWidth(130f * ImGuiHelpers.GlobalScale);
        if (ImGui.SliderInt("##storyTextScale", ref percent, 100, 500, "%d%%"))
            config.StoryModeTextScale = percent;
        if (ImGui.IsItemDeactivatedAfterEdit()) config.Save();
    }

    // ── Words ──

    /// <summary>The banner's words while a story-mode battle is lost; null leaves the normal ones.</summary>
    internal (string, string, IFontHandle?)? Banner()
    {
        if (!Active || !Flow.Lost) return null;
        var text = Current();
        return text.Title.Length == 0 ? null
            : (text.Title, text.Reason, Language == StoryLanguage.Chinese && ChineseFont is { Available: true } han ? han : null);
    }

    private StoryText Current()
    {
        var key = (Flow.Battle, Flow.Zone, Language);
        if (shown is { } s && (s.Battle, s.Zone, s.Language) == key) return s.Text;
        StoryText text;
        try { text = (Book.Find(Flow.Battle, key.Language) ?? new StoryText()).With(EnemyName(key.Language), PlaceName(key.Language)); }
        catch (Exception ex) { log.Error(ex, "StoryMode: no text"); text = new StoryText(); }
        shown = (Flow.Battle, Flow.Zone, key.Language, text);
        return text;
    }

    private string EnemyName(string language)
    {
        var enemies = Array.Find(QuestRosterMap.Profiles, r => r.Battle == Book.Source(Flow.Battle))?.Enemies ?? [];
        if ((enemies.FirstOrDefault(e => e.Boss) ?? enemies.FirstOrDefault()) is not { } enemy) return "???";
        if (language == StoryLanguage.Chinese && Book.Chinese.Enemies.TryGetValue(enemy.NameId, out var chinese)) return chinese;
        var row = Sheet<BNpcName>(language).GetRowOrDefault(enemy.NameId);
        var name = row?.Singular.ExtractText() ?? "";
        return StoryNames.Clean(name.Length > 0 ? name : enemy.Name, row?.Pronoun ?? 0);
    }

    private string PlaceName(string language)
    {
        var place = Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(Flow.Zone)?.PlaceName.RowId ?? 0;
        if (language == StoryLanguage.Chinese && Book.Chinese.Places.TryGetValue(place, out var chinese)) return chinese;
        var name = Sheet<PlaceName>(language).GetRowOrDefault(place)?.Name.ExtractText().Trim();
        return string.IsNullOrEmpty(name) ? "???" : name;
    }

    // The global client has these four; another client falls back to its own sheets.
    private static Lumina.Excel.ExcelSheet<T> Sheet<T>(string language) where T : struct, Lumina.Excel.IExcelRow<T>
    {
        try
        {
            return Services.DataManager.GetExcelSheet<T>(language switch
            {
                "ja" => ClientLanguage.Japanese, "de" => ClientLanguage.German, "fr" => ClientLanguage.French, _ => ClientLanguage.English,
            });
        }
        catch { return Services.DataManager.GetExcelSheet<T>(); }
    }

    // ── Font ──

    private IDisposable? PushFont()
        => Language == StoryLanguage.Chinese && ChineseFont is { Available: true } han ? han.Push() : null;

    /// <summary>Simplified Chinese. The default font has none unless Dalamud itself runs in Chinese, so the Simplified face of
    /// the Noto Sans CJK that Dalamud ships is built with the characters the texts use; then Windows' YaHei; then the default font.</summary>
    private IFontHandle? ChineseFont => chineseFont ??= Services.PluginInterface.UiBuilder.FontAtlas.NewDelegateFontHandle(atlas => atlas.OnPreBuild(tk =>
    {
        var ranges = default(FluentGlyphRangeBuilder).With(' ', 'ɏ').With('‐', '⁄').With('　', 'ヿ').With('！', '～')
            .With(Book.ChineseCharacters()).Build();
        var size = Services.PluginInterface.UiBuilder.DefaultFontSpec.SizePx;
        try { tk.Font = tk.AddDalamudAssetFont(Dalamud.DalamudAsset.NotoSansCjkRegular, new SafeFontConfig { SizePx = size, FontNo = 2, GlyphRanges = ranges }); }
        catch (Exception ex)
        {
            log.Warning($"StoryMode: Dalamud's Chinese font is unavailable: {ex.Message}");
            var yahei = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc");
            tk.Font = File.Exists(yahei) ? tk.AddFontFromFile(yahei, new SafeFontConfig { SizePx = size, GlyphRanges = ranges })
                : tk.AddDalamudDefaultFont(size);
        }
    }));

    public void Dispose()
    {
        vote.Dispose();
        chineseFont?.Dispose();
    }
}
