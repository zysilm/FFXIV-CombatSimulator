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
    private sealed record FightEntry(QuestRoster Roster, BattleLink Link, QuestMap? Normal, QuestMap? Event,
        string Chapter, string Kind, string Label, string Search);

    private FightEntry[]? fights;
    private FightEntry[] matches = [];
    private FightEntry? selectedFight;
    private static readonly string[] Chapters = ["All chapters", "A Realm Reborn", "Heavensward", "Stormblood", "Shadowbringers", "Endwalker", "Dawntrail"];
    // Quests are listed by journal group, so every choice can match something.
    private static readonly string[] FightKinds = [.. QuestCategory.Names, "Dungeon", "Trial"];
    private string fightSearch = "";
    private int chapterFilter, kindFilter;

    private static FightEntry MakeFightEntry(QuestRoster roster)
    {
        var link = new BattleLink(roster.Battle, roster.Cut, BattleSceneKind.None);
        var (normal, special) = QuestMap.ResolveBoth(roster.Battle,
            id => Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(id),
            id => Services.DataManager.GetExcelSheet<Level>().GetRowOrDefault(id));
        var map = normal ?? special;
        var duty = DutyBattle.Find(roster.Battle);
        var kind = duty?.Kind ?? QuestCategory.Names[2];
        var zone = FieldBattle.Find(roster.Battle)?.EventZone ?? map?.Zone ?? 0;
        var expansion = Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(zone)?.ExVersion.RowId;
        // A quest belongs to its own expansion and journal group, wherever it is fought.
        var questId = QuestCategory.QuestOf(roster.Battle,
            id => Services.DataManager.GetExcelSheet<QuestBattle>().GetRowOrDefault(id));
        if (questId != 0 && Services.DataManager.GetExcelSheet<Quest>().GetRowOrDefault(questId) is { } quest)
        {
            expansion = quest.Expansion.RowId;
            if (duty == null) kind = QuestCategory.Names[QuestCategory.Classify(quest)];
        }
        var chapter = expansion is uint id && id < Chapters.Length - 1 ? Chapters[id + 1] : "Other";
        var actors = string.Join(" ", roster.Enemies.Concat(roster.Allies).Select(a => a.Name));
        var label = duty is { Dungeon: true, RoomNumber: 0 }
            ? $"{roster.Title} - Final Boss: {string.Join(" & ", roster.Enemies.Select(a => a.Name))}"
            : roster.Title;
        return new(roster, link, normal, special, chapter, kind, label, $"{label} {map?.Name} {actors}");
    }

    private string? FightBlocked()
    {
        if (!InReplayInn()) return "Available in an inn room.";
        if (combatEngine.IsActive || bailStarted != 0 || mapRequest != null || Services.Condition[ConditionFlag.InCombat])
            return "Battle or transfer in progress.";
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
            fights = QuestRosterMap.Profiles.Select(MakeFightEntry).OrderBy(f => f.Label).ToArray();
        }
        var width = ImGui.GetContentRegionAvail().X - 8;
        ImGui.SetNextItemWidth(width);
        changed |= ImGui.InputTextWithHint("##fightSearch", "Battle, map or character", ref fightSearch, 128);
        var half = (width - ImGui.GetStyle().ItemSpacing.X) * .5f;
        ImGui.SetNextItemWidth(half);
        changed |= ImGui.Combo("##fightChapter", ref chapterFilter, Chapters, Chapters.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(half);
        changed |= ImGui.Combo("##fightKind", ref kindFilter, FightKinds, FightKinds.Length);
        if (changed)
        {
            var term = fightSearch.Trim();
            matches = fights.Where(f => (chapterFilter == 0 || f.Chapter == Chapters[chapterFilter]) &&
                (kindFilter == 0 || f.Kind == FightKinds[kindFilter]) &&
                f.Search.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            selectedFight = matches.FirstOrDefault();
        }
        // Reserve room for the selection, destination, event warning and launch row.
        var line = ImGui.GetTextLineHeightWithSpacing();
        var footer = line * 3 + ImGui.GetFrameHeightWithSpacing() + 16f;
        var listHeight = MathF.Max(line * 7, ImGui.GetContentRegionAvail().Y - footer);
        if (ImGui.BeginListBox("##fights", new Vector2(width, listHeight)))
        {
            if (changed) ImGui.SetScrollY(0);
            foreach (var f in matches)
                if (ImGui.Selectable($"{f.Label}##{f.Link.Battle}", selectedFight == f)) selectedFight = f;
            ImGui.EndListBox();
        }
        if (selectedFight is not { } entry) { ImGui.TextDisabled("No matches"); return; }
        ImGui.TextDisabled($"{matches.Length} matches  /  {entry.Chapter}  /  {entry.Kind}");
        var blocked = FightBlocked();
        var state = CheckMapPlugin(out _, statusOnly: true);
        bool travel = (entry.Normal ?? entry.Event) != null && state is MapPlugin.Enabled or MapPlugin.Disabled;
        void Launch(QuestMap? map, SceneMode mode)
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
            if (Button("Bail out", new Vector4(.75f, .12f, .12f, 1), CanBailScene() ? null : "No scene to leave.",
                "Stop the scene, return to the inn and disable Hyperborea.")) BeginBail();
        }
        if (!travel)
        {
            ImGui.TextUnformatted("Fight here (no map transfer)");
            if (Button("Fight Only", null, blocked, (entry.Normal ?? entry.Event) == null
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
