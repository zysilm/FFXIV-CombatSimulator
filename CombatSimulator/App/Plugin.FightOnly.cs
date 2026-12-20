using System;
using System.Linq;
using System.Numerics;
using CombatSimulator.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

public sealed unsafe partial class CombatSimulatorPlugin
{
    // Chapter and Kind index Chapters and FightKinds; chapter -1 is "Other". Story and Duty are
    // BattleOrder ranks: story order for everything, Duty Finder order for dungeons, trials and raids.
    private sealed record FightEntry(QuestRoster Roster, BattleLink Link, QuestMap? Normal, QuestMap? Event,
        int Chapter, int Kind, string Label, string Search, int Story, int Duty);

    private FightEntry[]? fights;
    private FightEntry[] matches = [];
    private FightEntry? selectedFight;
    private static readonly string[] ChapterNames = ["All chapters", "A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail"];
    // Quests are listed by journal group, so every choice can match something.
    // New kinds are only ever appended: the filter is an index.
    private static readonly string[] FightKindNames = [.. QuestCategory.Names, "Dungeon", "Trial", "Raid", "Variant Dungeon", "Save the Queen", "Masked Carnivale"];
    private static int DutyKind(DutyBattle duty) => QuestCategory.Names.Length + duty.Type switch
    {
        DutyType.Dungeon => 0, DutyType.Trial => 1, DutyType.VariantDungeon => 3, DutyType.SaveTheQueen => 4, DutyType.Carnivale => 5, _ => 2,
    };
    private static string[]? chapters, fightKinds;
    private static BattleNames? battleNames;
    private static BattleOrder? battleOrder;
    private string fightSearch = "";
    private int chapterFilter, kindFilter;

    // Battle titles and character names in the client's language, read once.
    private static BattleNames Names => battleNames ??= BattleNames.Build(QuestRosterMap.Profiles,
        Services.DataManager.GetExcelSheet<Quest>(), Services.DataManager.GetExcelSheet<QuestBattle>(),
        Services.DataManager.GetExcelSheet<ContentFinderCondition>(), Services.DataManager.GetExcelSheet<BNpcName>(),
        Services.DataManager.GetExcelSheet<ENpcResident>(), Services.DataManager.GetExcelSheet<Addon>());

    private static BattleOrder Order => battleOrder ??= BattleOrder.Build(QuestRosterMap.Profiles,
        Services.DataManager.GetExcelSheet<Quest>(), Services.DataManager.GetExcelSheet<QuestBattle>(),
        Services.DataManager.GetExcelSheet<ScenarioTree>(), Services.DataManager.GetExcelSheet<ContentFinderCondition>(),
        Services.DataManager.GetExcelSheet<CompleteJournal>());

    // Filter labels: the game's own words by row id on other clients, our English on English ones.
    private static void LoadFilterNames()
    {
        if (chapters != null) return;
        var data = Services.DataManager;
        string Shown(string english, Lumina.Text.ReadOnly.ReadOnlySeString? text)
        {
            var s = text?.ExtractText().Trim();
            return data.Language == Dalamud.Game.ClientLanguage.English || string.IsNullOrEmpty(s) ? english : s;
        }
        var versions = data.GetExcelSheet<ExVersion>();
        chapters = ChapterNames.Select((n, i) => i == 0 ? n : Shown(n, versions.GetRowOrDefault((uint)i - 1)?.Name)).ToArray();
        // Main Scenario: Addon 13357. Side quests: journal section 3, class and job quests: section 6,
        // role quests: journal category 95 (QuestCategory.Classify).
        var sections = data.GetExcelSheet<JournalSection>();
        fightKinds = [.. FightKindNames];
        fightKinds[1] = Shown(FightKindNames[1], data.GetExcelSheet<Addon>().GetRowOrDefault(13357)?.Text);
        fightKinds[2] = Shown(FightKindNames[2], sections.GetRowOrDefault(3)?.Name);
        fightKinds[3] = Shown(FightKindNames[3], sections.GetRowOrDefault(6)?.Name);
        fightKinds[4] = Shown(FightKindNames[4], data.GetExcelSheet<JournalCategory>().GetRowOrDefault(95)?.Name);
    }

    private static FightEntry MakeFightEntry(QuestRoster roster)
    {
        var link = new BattleLink(roster.Battle, roster.Cut, BattleSceneKind.None);
        var (normal, special) = QuestMap.ResolveBoth(roster.Battle,
            id => Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(id),
            id => Services.DataManager.GetExcelSheet<Level>().GetRowOrDefault(id));
        var map = normal ?? special;
        // An earlier fight (Pre) is of its main entry's kind.
        var main = PreBattle.QuestBattleOf(roster.Battle);
        var duty = DutyBattle.Find(main);
        var kind = duty == null ? 2 : DutyKind(duty);
        var zone = FieldBattle.Find(main)?.EventZone ?? map?.Zone ?? 0;
        var expansion = Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone)?.ExVersion.RowId;
        // A Carnivale stage has the expansion of the quest that opens it (its arena is in the first expansion's territory).
        if (duty is { UnlockQuest: not 0 } && Services.DataManager.GetExcelSheet<Quest>().GetRowOrDefault(duty.UnlockQuest) is { } opener)
            expansion = opener.Expansion.RowId;
        // A quest belongs to its own expansion and journal group, wherever it is fought.
        var questId = QuestCategory.QuestOf(roster.Battle,
            id => Services.DataManager.GetExcelSheet<QuestBattle>().GetRowOrDefault(id));
        if (questId != 0 && Services.DataManager.GetExcelSheet<Quest>().GetRowOrDefault(questId) is { } quest)
        {
            expansion = quest.Expansion.RowId;
            if (duty == null) kind = QuestCategory.Classify(quest);
        }
        var chapter = expansion is uint id && id < ChapterNames.Length - 1 ? (int)id + 1 : -1;
        var names = Names;
        var title = names.Title(roster);
        var actors = names.Actors(roster.Enemies.Concat(roster.Allies), " ");
        // A Variant dungeon title already names its boss: its rooms and its last boss are listed as they are.
        var label = main == roster.Battle && duty is { RoomNumber: 0, Type: not DutyType.VariantDungeon } && (duty.Dungeon || DutyBattle.HasRooms(duty.Instance))
            ? $"{title} - Final Boss: {names.Actors(roster.Enemies, " & ")}"
            : title;
        // The English title stays searchable on every client.
        var english = title == roster.Title ? "" : " " + roster.Title;
        var order = Order;
        return new(roster, link, normal, special, chapter, kind, label, $"{label} {map?.Name} {actors}{english}",
            order.Story(roster), order.Duty(roster));
    }

    private string? FightBlocked()
    {
        if (!InReplayInn()) return "Available in an inn room.";
        if (SceneTravelGuard.StartBlocked(TravelNow(), ReadHyper(out _)) is { } travel) return travel;
        if (combatEngine.IsActive || Services.Condition[ConditionFlag.InCombat])
            return "Battle in progress.";
        var journal = Services.GameGui.GetAddonByName("CutSceneReplay", 1);
        if (replayStarted != 0 || !journal.IsNull && journal.IsVisible || Services.Condition[ConditionFlag.OccupiedInQuestEvent])
            return "Close the journal or finish the event.";
        if (Services.ObjectTable.LocalPlayer == null || Animation.AnimationController.PlayerBusyReason() != null)
            return "Waiting for player control.";
        return null;
    }

    private void DrawFightOnly()
    {
        bool changed = fights == null;
        if (fights == null)
        {
            LoadFilterNames();
            // Expansion first ("Other" last), then story order. Stable for equal ranks.
            fights = QuestRosterMap.Profiles.Select(MakeFightEntry)
                .OrderBy(f => f.Chapter < 0 ? int.MaxValue : f.Chapter).ThenBy(f => f.Story).ToArray();
        }
        var chapterNames = chapters!;
        var kindNames = fightKinds!;
        storyMode?.DrawOption(); // Plugin.StoryMode.cs
        var width = ImGui.GetContentRegionAvail().X - 8;
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.InputTextWithHint("##fightSearch", "Battle, map or character", ref fightSearch, 128);
        var half = (width - ImGui.GetStyle().ItemSpacing.X) * .5f;
        ImGui.SetNextItemWidth(half);
        changed |= ImGui.Combo("##fightChapter", ref chapterFilter, chapterNames, chapterNames.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(half);
        changed |= ImGui.Combo("##fightKind", ref kindFilter, kindNames, kindNames.Length);
        if (changed)
        {
            var term = fightSearch.Trim();
            var found = fights.Where(f => (chapterFilter == 0 || f.Chapter == chapterFilter) &&
                (kindFilter == 0 || f.Kind == kindFilter) &&
                f.Search.Contains(term, StringComparison.OrdinalIgnoreCase));
            // A duty kind lists in Duty Finder order; everything else keeps story order.
            matches = (kindFilter >= QuestCategory.Names.Length
                ? found.OrderBy(f => f.Chapter < 0 ? int.MaxValue : f.Chapter).ThenBy(f => f.Duty)
                : found).ToArray();
            selectedFight = matches.FirstOrDefault();
        }
        // Why the last transfer stopped, or what is still on and how to clear it.
        var leftover = ReadHyper(out _) is { Leftover: true } && mapRequest == null && bailStarted == 0 && sceneTrip == null
            ? "Hyperborea is still on from an earlier trip. Bail out resets it." : null;
        var notice = travelNotice ?? leftover;
        // Reserve room for the selection, notice, destination, event warning and launch row.
        var line = ImGui.GetTextLineHeightWithSpacing();
        var footer = line * (notice != null ? 5 : 3) + ImGui.GetFrameHeightWithSpacing() + 16f;
        var listHeight = MathF.Max(line * 7, ImGui.GetContentRegionAvail().Y - footer);
        if (ImGui.BeginListBox("##fights", new Vector2(width, listHeight)))
        {
            if (changed) ImGui.SetScrollY(0);
            foreach (var f in matches)
                if (ImGui.Selectable($"{f.Label}##{f.Link.Battle}", selectedFight == f)) selectedFight = f;
            ImGui.EndListBox();
        }
        if (selectedFight is not { } entry) { ImGui.TextDisabled("No matches"); return; }
        ImGui.TextDisabled($"{matches.Length} matches  /  {(entry.Chapter < 0 ? "Other" : chapterNames[entry.Chapter])}  /  {kindNames[entry.Kind]}");
        var blocked = FightBlocked();
        if (notice != null)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, .72f, .25f, 1f));
            ImGui.TextWrapped(notice);
            ImGui.PopStyleColor();
        }
        var state = CheckMapPlugin(out _, statusOnly: true);
        bool travel = (entry.Normal ?? entry.Event) != null && state is MapPlugin.Enabled or MapPlugin.Disabled;
        void Launch(QuestMap? map, SceneMode mode)
        {
            if (FightBlocked() != null) return;
            // Story mode may keep the start for its popup and run it later; Go checks again whether the battle can still start.
            if (storyMode?.Hold(entry.Roster.Battle, (entry.Event ?? entry.Normal)?.Zone ?? 0, () => Go(map, mode)) != true) Go(map, mode);
        }
        void Go(QuestMap? map, SceneMode mode)
        {
            if (FightBlocked() != null || Services.ObjectTable.LocalPlayer is not { } player) return;
            var link = entry.Link with { Mode = mode };
            log.Info($"Scene: Fight Only battle={link.Battle} title={entry.Roster.Title} map={(map == null ? "here" : map.TaskMap ? "event" : "normal")}");
            if (map != null) QueueMap(link, clientState.TerritoryType, map, player.Address);
            else StartLinkedBattle(link);
        }
        // A disabled button still explains itself: the tooltip ends with the reason.
        bool Button(string label, Vector4? color, string? disabled, string tip)
        {
            ImGui.BeginDisabled(disabled != null);
            if (color is { } c)
            {
                ImGui.PushStyleColor(ImGuiCol.Button, c);
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Lerp(c, Vector4.One, .16f));
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Lerp(c, new Vector4(0, 0, 0, 1), .16f));
            }
            bool clicked = ImGui.Button(label);
            if (color != null) ImGui.PopStyleColor(3);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(disabled == null ? tip : $"{tip}\nUnavailable: {disabled}");
            return clicked && disabled == null;
        }
        void BailButton()
        {
            ImGui.SameLine();
            // Same action and colour as the toolbar's Bail.
            if (Button("Bail out", new Vector4(.75f, .12f, .12f, 1), CanBailScene() ? null : "No scene, transfer or Hyperborea session to leave.",
                "Stop the scene or a pending transfer, return to the inn and disable Hyperborea.")) BeginBail();
        }
        if (!travel)
        {
            ImGui.TextUnformatted("Fight here (no map transfer)");
            if (Button("Fight here", null, blocked, (entry.Normal ?? entry.Event) == null
                ? "Start this battle where you stand. It has no map to travel to."
                : $"Start this battle where you stand. Map travel needs Hyperborea (now: {state})."))
                Launch(null, SceneMode.Normal);
            BailButton();
            return;
        }
        ImGui.TextUnformatted(entry.Normal != null && entry.Event != null && entry.Normal.Name != entry.Event.Name
            ? $"{entry.Normal.Name}  /  Event map: {entry.Event.Name}" : (entry.Normal ?? entry.Event)!.Name);
        if (entry.Event != null) DrawTaskWarning();
        if (Button("Fight on event map", new Vector4(.80f, .42f, .05f, 1),
            entry.Event == null ? "This battle has no event map." : blocked,
            "Travel to the battle's own instanced map, the closest to the story.\nEvent maps may crash the game."))
            Launch(entry.Event, SceneMode.EventMap);
        ImGui.SameLine();
        if (Button("Fight on normal map", null, entry.Normal == null ? "This battle has no open-world map." : blocked,
            "Travel to the open-world map near where the battle takes place. Safer than the event map."))
            Launch(entry.Normal, SceneMode.Normal);
        BailButton();
    }
}
