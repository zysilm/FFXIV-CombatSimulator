// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Component.GUI;
using CombatSimulator.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.System.Scheduler;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

// Observes normal playback. Only an explicit replay request can activate the visible Play button.
public sealed unsafe partial class CombatSimulatorPlugin
{
    private long replayStarted;
    private uint replayLastCut;
    private string? replayPrevious;

    private bool InReplayInn() => clientState.IsLoggedIn && !AreaChange.InProgress &&
        Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(clientState.TerritoryType)
            ?.TerritoryIntendedUse.RowId == 2;

    private uint replayInn;

    private void ArmReplayProbe(bool enable)
    {
        if (enable && mapRequest != null) return;
        requestedMap = false;
        enable = enable && InReplayInn();
        handoff = null;
        requestedProfile = null;
        selectedReplay = null;
        replayInn = enable ? clientState.TerritoryType : 0;
        ClearReplaySelection();
        replayStarted = enable ? Environment.TickCount64 : 0;
        replayStatus = "";
        replayLastCut = 0;
        replayPrevious = null;
        log.Info(enable ? "ReplayProbe: journal opened" : "ReplayProbe: stopped");
    }

    private void ObserveReplay()
    {
        if (bailStarted != 0) return;
        TickQuestMap();
        if (!config.ShowJournalBattleWindow || mapRequest != null || combatEngine.IsActive)
        {
            if (replayStarted != 0) ArmReplayProbe(false);
            return;
        }
        if (replayStarted == 0)
        {
            if (!clientState.IsLoggedIn || AreaChange.InProgress) return;
            var journal = Services.GameGui.GetAddonByName("CutSceneReplay", 1);
            if (journal.IsNull || !journal.IsVisible || !InReplayInn()) return;
            ArmReplayProbe(true);
        }
        long ms = Environment.TickCount64 - replayStarted;
        if (!clientState.IsLoggedIn || (!AreaChange.InProgress && clientState.TerritoryType != replayInn))
        {
            ArmReplayProbe(false);
            return;
        }
        try
        {
            if (AreaChange.InProgress)
            {
                ClearReplaySelection();
                if (handoff != null) AbortHandoff("Zone changed.");
                NoteReplay(ms, "area change");
                return;
            }
            var events = EventFramework.Instance();
            if (events == null) { ArmReplayProbe(false); return; }
            var schedule = ScheduleManagement.Addresses.Instance.Value == 0 ? null : ScheduleManagement.Instance();
            uint cut = schedule == null || schedule->CutSceneController == null ? 0 : schedule->CutSceneController->CutsceneId;
            var menu = Services.GameGui.GetAddonByName("CutSceneReplay", 1);
            bool visible = !menu.IsNull && menu.IsVisible;
            bool watching = Services.Condition[ConditionFlag.WatchingCutscene] ||
                Services.Condition[ConditionFlag.WatchingCutscene78] || Services.Condition[ConditionFlag.OccupiedInCutSceneEvent];
            ref var tasks = ref events->EventSceneModule.TaskManager.Tasks;
            int count = tasks.Count;
            if (count < 0 || count > 128) { ArmReplayProbe(false); return; }
            var phases = "";
            for (int i = 0; i < count; i++)
            {
                var task = tasks[i].Value;
                if (task == null) continue;
                if (task->Type is EventSceneTaskType.WaitForCutSceneReplayDataLoaded or
                    EventSceneTaskType.PrepareCutScene or EventSceneTaskType.PostCutScene or EventSceneTaskType.PlayCutScene)
                    phases += " " + task->Type;
            }
            NoteReplay(ms, $"zone={clientState.TerritoryType} menu={visible} watching={watching} cut={cut} " +
                $"event={(uint)events->EventState1.EventId:X}/{(uint)events->EventState2.EventId:X} scene={events->Scene} tasks={phases}");
            if (cut != replayLastCut && cut != 0)
            {
                replayStatus = $"Last played ID {cut}";
                var row = Services.DataManager.GetExcelSheet<Cutscene>().GetRowOrDefault(cut);
                var journal = Services.DataManager.GetExcelSheet<CompleteJournal>()
                    .Where(r => r.Cutscene.Any(c => c.RowId == cut)).Select(r => r.RowId).ToArray();
                log.Info($"ReplayProbe: id={cut} path={row?.Path.ExtractText()} journal={string.Join(",", journal)}");
            }
            replayLastCut = cut;
            AdvanceHandoff(cut, phases.Contains("PostCutScene"), watching, visible, count == 0);
            if (handoff != null || replayStarted == 0) return;
            if (!visible && !watching && cut == 0) { ArmReplayProbe(false); return; }
            if (visible && !watching && cut == 0 && !combatEngine.IsActive)
                InspectReplay();
            else if (replayEntries.Count > 0 || replayTarget != null) ClearReplaySelection();
        }
        catch (Exception ex)
        {
            ArmReplayProbe(false);
            log.Warning(ex, "ReplayProbe: observation failed");
        }
    }

    private enum SceneMode { Normal, EventMap, Solo }
    private sealed record BattleLink(uint Battle, uint Cut, BattleSceneKind Kind, SceneMode Mode = SceneMode.Normal);
    // The battles a journal title can start, one per scene that has a roster. A scene nothing owns stays
    // a plain replay: its single link has no roster.
    private System.Collections.Generic.Dictionary<string, BattleLink[]>? battleIndex;
    private BattleLink LinkOf(ReplayEntry e) =>
        Array.Find(battleIndex![e.Title], l => l.Cut == e.Cut) ?? battleIndex![e.Title][0];
    private QuestBattleFlow? handoff;
    private BattleLink? requestedProfile;
    private bool questEngagePending;
    private bool questSession;

    private void BuildBattleIndex()
    {
        var quests = Services.DataManager.GetExcelSheet<Quest>();
        var byQuest = Services.DataManager.GetExcelSheet<QuestBattle>().ToLookup(b => QuestCategory.QuestOfRow(b.RowId, b.Quest.RowId));
        var index = new System.Collections.Generic.Dictionary<string, BattleLink>(StringComparer.OrdinalIgnoreCase);
        var sceneIds = new System.Collections.Generic.Dictionary<string, uint[]>(StringComparer.OrdinalIgnoreCase);
        // A repeated title is usable when only one of its rows has scenes to replay.
        var journal = Services.DataManager.GetExcelSheet<CompleteJournal>()
            .GroupBy(r => r.Name.ExtractText()).Where(g => g.Key.Length > 0)
            .Select(g => (g.Key, Rows: g.Count() == 1 ? g.ToList() : g.Where(r => r.Cutscene.Any(c => c.RowId != 0)).ToList()))
            .Where(g => g.Rows.Count == 1);
        foreach (var group in journal)
        {
            var row = group.Rows[0];
            sceneIds[group.Key] = [.. row.Cutscene.Select(c => c.RowId)];
            // The journal stores a quest-local number. Also check the localized title and exact cut ID.
            var questId = row.Unknown0 + 65536u;
            if (!byQuest.Contains(questId) || quests.GetRowOrDefault(questId) is not { } quest ||
                quest.Name.ExtractText() != group.Key) continue;
            foreach (var battle in byQuest[questId])
            {
                foreach (var script in battle.QuestBattleParams)
                {
                    if (script.ScriptValue == 0 || !row.Cutscene.Any(c => c.RowId == script.ScriptValue)) continue;
                    var kind = BattleSceneFilter.Classify(script.ScriptInstruction.ToString());
                    if (kind == BattleSceneKind.None) continue;
                    var link = new BattleLink(battle.RowId, script.ScriptValue, kind);
                    if (!index.TryGetValue(group.Key, out var previous) || kind > previous.Kind)
                        index[group.Key] = link;
                    break;
                }
            }
        }
        // Every scene that starts a battle of this quest leads to its own roster: an earlier fight (Pre) can
        // own the first scene and the quest battle the next. Scenes without a roster keep the single link.
        var links = new System.Collections.Generic.Dictionary<string, BattleLink[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (title, best) in index)
        {
            var owned = QuestRosterMap.Profiles
                .Where(r => r.Cut != 0 && PreBattle.QuestBattleOf(r.Battle) == best.Battle && sceneIds[title].Contains(r.Cut))
                .Select(r => new BattleLink(r.Battle, r.Cut, best.Kind)).ToArray();
            links[title] = owned.Length > 0 ? owned : [best];
        }
        // Use the journal's localized title, exact entry and opening. Some
        // duty titles also occur in empty quest rows (e.g. Akadaemia Anyder).
        var sheet = Services.DataManager.GetExcelSheet<CompleteJournal>();
        var instances = Services.DataManager.GetExcelSheet<InstanceContent>();
        var dutyCount = 0;
        foreach (var duty in DutyBattle.All)
        {
            // No journal row (Journal 0): the Carnivale, Save the Queen and Variant entries have no opening to replay.
            if (duty.Journal == 0 || sheet.GetRowOrDefault(duty.Journal) is not { } entry ||
                entry.Cutscene[0].RowId != duty.Cut ||
                instances.GetRowOrDefault(duty.Instance) is not { } instance ||
                instance.Cutscene.RowId != duty.Cut) continue;
            var title = entry.Name.ExtractText();
            if (title.Length == 0 || !links.TryAdd(title, [new(duty.Key, duty.Cut, BattleSceneKind.Opening)])) continue;
            dutyCount++;
        }
        log.Info($"Scene: {dutyCount} dungeon, trial and raid openings linked");
        battleIndex = links;
        log.Info($"QuestBattle: {links.Count} linked titles, {links.Values.Count(x => x[0].Kind == BattleSceneKind.Opening)} explicit openings");
    }

    private void AbortHandoff(string reason)
    {
        handoff = null;
        requestedProfile = null;
        replayStatus = reason;
        log.Info($"QuestBattle: {reason}");
        chatGui.Print($"[CombatSim] {reason}");
    }

    private void AdvanceHandoff(uint cut, bool post, bool watching, bool menu, bool tasksIdle)
    {
        if (handoff == null) return;
        if (combatEngine.IsActive || !InReplayInn() || requestedProfile == null)
        {
            AbortHandoff("Battle cancelled. Context changed.");
            return;
        }
        var detail = Services.GameGui.GetAddonByName("AddonCutSceneReplayDetail", 1);
        bool ready = tasksIdle && (detail.IsNull || !detail.IsVisible) && Services.ObjectTable.LocalPlayer != null &&
            Animation.AnimationController.PlayerBusyReason() == null && !Services.Condition[ConditionFlag.InCombat];
        switch (handoff.Advance(Environment.TickCount64, cut, post, watching, menu, ready))
        {
            case ReplayStep.Cancel:
                AbortHandoff("Battle cancelled. Replay changed or timed out.");
                break;
            case ReplayStep.CloseJournal:
                var journal = Services.GameGui.GetAddonByName<AtkUnitBase>("CutSceneReplay", 1);
                if (journal != null && journal->IsVisible) journal->Close(true);
                log.Info("QuestBattle: replay ended, waiting for journal and event cleanup");
                break;
            case ReplayStep.Launch:
                var profile = requestedProfile;
                handoff = null;
                requestedProfile = null;
                FinishReplay(profile);
                break;
        }
    }

    private void DrawBattleChoice(ReplayEntry e)
    {
        var link = LinkOf(e);
        var duty = DutyBattle.Find(link.Battle);
        ImGui.TextWrapped(duty == null ? e.Title : $"{duty.Kind} ? {e.Title}");
        if (QuestRosterMap.Resolve(link.Battle, e.Cut) is { } roster)
        {
            DrawReplayActions(e, link);
            ImGui.Separator();
            ImGui.TextWrapped("Enemies: " + Names.Actors(roster.Enemies, ", "));
            if (roster.Allies.Length > 0) ImGui.TextWrapped("Allies: " + Names.Actors(roster.Allies, ", "));
        }
        else
        {
            if (ImGui.Button("Replay only")) { requestedProfile = null; RequestReplay(e); }
            ImGui.SameLine();
            if (ImGui.Button("Back")) selectedReplay = null;
        }
    }

    private ReplayEntry? selectedReplay;
    private int playableCount = -1;

    private bool HasRoster(ReplayEntry e) => QuestRosterMap.Resolve(LinkOf(e).Battle, e.Cut) != null;

    private static AtkComponentTreeList* ReplayTree()
    {
        var menu = Services.GameGui.GetAddonByName<AtkUnitBase>("CutSceneReplay", 1);
        if (menu == null || !menu->IsVisible) return null;
        var c = menu->GetComponentByNodeId(14);
        return c != null && c->GetComponentType() == ComponentType.TreeList ? (AtkComponentTreeList*)c : null;
    }

    private sealed record ReplayEntry(int Row, string Title, int Number, uint Cut);
    private readonly System.Collections.Generic.List<ReplayEntry> replayEntries = new();
    private System.Collections.Generic.Dictionary<string, uint[]>? journalIndex;
    private ReplayEntry? replayTarget;
    private long nextReplayScan, replayDeadline;
    private string replayFilter = "", replayStatus = "";
    private bool rowSent;
    private int expectedNumber;

    private void ClearReplaySelection()
    {
        replayTarget = null;
        selectedReplay = null;
        replayEntries.Clear();
        nextReplayScan = 0;
    }

    private void RequestReplay(ReplayEntry entry)
    {
        log.Info($"QuestBattle: selected cut={entry.Cut} battle={requestedProfile?.Battle} mode={requestedProfile?.Mode} occupied={Services.Condition[ConditionFlag.OccupiedInQuestEvent]}");
        replayTarget = entry;
        replayDeadline = Environment.TickCount64 + 10000;
        rowSent = false;
        expectedNumber = 0;
        nextReplayScan = 0;
        replayStatus = $"Selecting {entry.Title} #{entry.Number}";
    }

    private static bool PressReplayButton(AtkUnitBase* unit, uint id)
    {
        var button = unit->GetComponentButtonById(id);
        if (button == null || !button->IsEnabled) return false;
        var node = &button->AtkComponentBase.OwnerNode->AtkResNode;
        // Identified by node id only: the button's text is in the client's language.
        if (!node->IsVisible() || !node->IsEventRegistered(AtkEventType.ButtonClick)) return false;
        AtkEventDispatcher.Event click = default;
        click.State.EventType = AtkEventType.ButtonClick;
        return node->DispatchEvent(&click);
    }

    private void InspectReplay()
    {
        long now = Environment.TickCount64;
        if (now < nextReplayScan) return;
        nextReplayScan = now + (replayTarget == null ? 600 : 200);
        var tree = ReplayTree();
        if (tree != null && tree->LayoutRefreshPending && replayTarget != null && now < replayDeadline) return;
        if (tree == null || tree->Items.Count is <= 0 or > 1024 || tree->LayoutRefreshPending)
        {
            ClearReplaySelection();
            return;
        }
        if (battleIndex == null) BuildBattleIndex();
        journalIndex ??= Services.DataManager.GetExcelSheet<CompleteJournal>()
            .GroupBy(r => r.Name.ExtractText())
            .Where(g => g.Key.Length > 0 && g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Cutscene.Select(c => c.RowId).ToArray());
        replayEntries.Clear();
        for (int i = 0; i < tree->Items.Count; i++)
        {
            var item = tree->Items[i].Value;
            if (item == null || item->IsHidden || item->StringValues.Count < 1 ||
                (item->State & TreeListItemState.Disabled) != 0 ||
                (item->Type & (TreeListItemType.Group | TreeListItemType.SectionHeader)) != 0) continue;
            var title = item->StringValues[0].ToString();
            if (!battleIndex!.TryGetValue(title, out var titleLinks)) continue;
            if (DutyBattle.Find(titleLinks[0].Battle) != null)
            {
                replayEntries.Add(new(i, title, 1, titleLinks[0].Cut));
                continue;
            }
            if (!journalIndex.TryGetValue(title, out var ids)) continue;
            for (int j = 0; j < ids.Length && ids[j] != 0; j++)
                if (Array.Exists(titleLinks, l => l.Cut == ids[j])) replayEntries.Add(new(i, title, j + 1, ids[j]));
        }
        replayEntries.Sort((x, y) => HasRoster(x) == HasRoster(y) ? x.Row.CompareTo(y.Row) : HasRoster(x) ? -1 : 1);
        int playable = replayEntries.Count(HasRoster);
        if (playable != playableCount)
        {
            playableCount = playable;
            log.Info($"QuestBattle: chapter has {playable} playable and {replayEntries.Count - playable} preview scenes");
        }
        if (replayTarget is not { } target) return;
        if (now >= replayDeadline || !replayEntries.Contains(target) || !InReplayInn())
        {
            replayStatus = "Selection changed or timed out. No playback requested.";
            log.Info($"ReplayProbe: {replayStatus}");
            replayTarget = null;
            return;
        }
        if (tree->AtkComponentList.SelectedItemIndex != target.Row)
        {
            if (rowSent) return;
            rowSent = true;
            log.Info($"ReplayProbe: select row={target.Row} {target.Title} cut={target.Cut}");
            tree->AtkComponentList.SelectItem(target.Row, true);
            return;
        }
        rowSent = true;
        var detail = Services.GameGui.GetAddonByName<AtkUnitBase>("AddonCutSceneReplayDetail", 1);
        if (detail == null || !detail->IsVisible) return;
        var name = detail->GetTextNodeById(10);
        var number = detail->GetTextNodeById(42);
        if (name == null || number == null || !string.Equals(name->NodeText.ToString(), target.Title, StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(number->NodeText.ToString(), out int current) || current < 1 ||
            (expectedNumber != 0 && current != expectedNumber)) return;
        if (current != target.Number)
        {
            int step = Math.Sign(target.Number - current);
            expectedNumber = current + step;
            if (!PressReplayButton(detail, step > 0 ? 46u : 44u))
            {
                replayStatus = "Scene navigation unavailable.";
                replayTarget = null;
            }
            return;
        }
        replayTarget = null;
        nextReplayScan = now + 2500;
        bool handled = PressReplayButton(detail, 49);
        if (handled && requestedProfile is { } profile && profile.Cut == target.Cut &&
            LinkOf(target) == (profile with { Mode = SceneMode.Normal }) && QuestRosterMap.Resolve(profile.Battle, target.Cut) != null)
            handoff = new QuestBattleFlow(target.Cut, now);
        replayStatus = handled ? $"Requested {target.Cut}" : "Play unavailable.";
        log.Info($"ReplayProbe: Play requested={target.Cut} title={target.Title} number={current} handled={handled}");
    }

    private void DrawReplayTest()
    {
        if (mapRequest is { } request) { DrawMapRequest(request); return; }
        if (replayStarted == 0 || AreaChange.InProgress) return;
        if (handoff != null)
        {
            if (ImGui.Begin("Quest Battle", ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextUnformatted(handoff.Closing ? "Waiting for control..." : "Battle queued after replay");
                if (ImGui.Button("Cancel battle")) AbortHandoff("Cancelled.");
            }
            ImGui.End();
            return;
        }
        if (replayPrevious?.Contains("menu=True") != true || combatEngine.IsActive) return;
        ImGui.SetNextWindowSize(new(440, 300), ImGuiCond.FirstUseEver);
        if (ImGui.Begin("Quest Battle###ScenePicker"))
        {
            if (selectedReplay == null)
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##sceneFilter", "Title or ID", ref replayFilter, 96);
            }
            if (replayStatus.Length > 0) ImGui.TextWrapped(replayStatus);
            if (replayTarget != null)
            {
                if (ImGui.Button("Cancel selection")) { replayTarget = null; replayStatus = ""; }
            }
            else
            {
                if (selectedReplay is { } choice && replayEntries.Contains(choice))
                {
                    DrawBattleChoice(choice);
                    ImGui.End();
                    return;
                }
                selectedReplay = null;
                if (replayEntries.Count == 0) ImGui.TextWrapped("No matching battle scenes in this chapter.");
                ImGui.BeginChild("Scenes");
                foreach (var e in replayEntries)
                {
                    if (!e.Title.Contains(replayFilter, StringComparison.OrdinalIgnoreCase) &&
                        !e.Cut.ToString().Contains(replayFilter)) continue;
                    var mode = DutyBattle.Find(LinkOf(e).Battle)?.Kind ?? (HasRoster(e) ? "Quest" : "Replay only");
                    if (ImGui.Selectable($"{mode}   {e.Title}##{e.Row}-{e.Number}"))
                    {
                        selectedReplay = e;
                        break;
                    }
                }
                ImGui.EndChild();
            }
        }
        ImGui.End();
    }

    private void NoteReplay(long ms, string state)
    {
        if (state == replayPrevious) return;
        replayPrevious = state;
        log.Info($"ReplayProbe: +{ms}ms {state}");
    }
}
