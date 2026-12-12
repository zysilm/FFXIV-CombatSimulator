using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using CombatSimulator.Core;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Lumina.Excel.Sheets;
using NativeActor = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace CombatSimulator;

public sealed unsafe partial class CombatSimulatorPlugin
{
    private sealed record MapRequest(BattleLink Link, uint Inn, uint Zone, long Started, nint Player);
    private MapRequest? mapRequest;
    private bool requestedMap, fightHere, loadingMap;
    private long stableGround;

    private static QuestMap? ResolveMap(uint battle) => QuestMap.Resolve(battle,
        id => Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(id),
        id => Services.DataManager.GetExcelSheet<Level>().GetRowOrDefault(id));

    // No public load IPC. Limit reflection to the inspected version and do not retain plugin objects.
    private enum MapPlugin { Missing, Unsupported, Disabled, Unavailable, Enabled }
    private static MapPlugin CheckMapPlugin(out Assembly? assembly, bool inTransit = false, bool statusOnly = false)
    {
        assembly = null;
        try
        {
            if (!Services.PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "Hyperborea"))
                return MapPlugin.Missing;
            var a = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(x => x.GetName().Name == "Hyperborea");
            if (a == null || a.GetName().Version != new Version(1, 0, 1, 3)) return MapPlugin.Unsupported;
            var type = a.GetType("Hyperborea.Hyperborea")!;
            var instance = type.GetField("P")!.GetValue(null);
            if (instance == null) return MapPlugin.Unavailable;
            if (type.GetField("Enabled")!.GetValue(instance) is not true) return MapPlugin.Disabled;
            if (statusOnly) return MapPlugin.Enabled;
            var ui = a.GetType("Hyperborea.Gui.UI")!;
            if (ui.GetField("SavedPos")!.GetValue(null) == null) return MapPlugin.Unavailable;
            if (!inTransit && (ui.GetField("SavedZoneState")!.GetValue(null) != null ||
                a.GetType("Hyperborea.Utils")!.GetMethod("CanUse")!.Invoke(null, null) is not true))
                return MapPlugin.Unavailable;
            assembly = a;
            return MapPlugin.Enabled;
        }
        catch { return MapPlugin.Unavailable; }
    }

    private static readonly Guid VerifiedHyperborea = new("9142a09c-13ff-4b7b-a40d-db0d35c79e77");

    private static void DrawTaskWarning()
    {
        ImGui.TextColored(new Vector4(1f, 0.25f, 0.22f, 1f), "Warning: quest map. Loading may crash the game.");
    }

    private void DrawReplayActions(ReplayEntry e, BattleLink link)
    {
        var map = ResolveMap(link.Battle);
        var state = CheckMapPlugin(out _, statusOnly: true);
        var travel = map != null && state is MapPlugin.Disabled or MapPlugin.Enabled;
        if (travel && map!.TaskMap) DrawTaskWarning();
        if (ImGui.Button("Play then fight"))
        {
            requestedMap = travel;
            requestedProfile = link;
            RequestReplay(e);
        }
        ImGui.SameLine();
        if (ImGui.Button("Replay only")) { requestedProfile = null; RequestReplay(e); }
        ImGui.SameLine();
        if (ImGui.Button("Back")) selectedReplay = null;
        if (travel)
        {
            ImGui.TextDisabled($"Hyperborea: {state}");
            ImGui.TextWrapped("Play then fight closes the journal after playback. Hyperborea is only needed after that.");
            ImGui.TextDisabled($"{map!.Name} (#{map.Zone}) / {(map.Estimated ? "Estimated location" : "Spawn range")}");
        }
        else ImGui.TextDisabled("Fight here after replay.");
    }

    private void FinishReplay(BattleLink link)
    {
        var inn = replayInn;
        var travel = requestedMap;
        ArmReplayProbe(false);
        if (!travel || ResolveMap(link.Battle) is not { } map ||
            CheckMapPlugin(out _) is not (MapPlugin.Disabled or MapPlugin.Enabled) ||
            Services.ObjectTable.LocalPlayer is not { } player)
        {
            StartLinkedBattle(link);
            return;
        }
        fightHere = loadingMap = false;
        stableGround = 0;
        mapRequest = new(link, inn, map.Zone, Environment.TickCount64, player.Address);
        log.Info($"QuestMap: journal closed, waiting for Hyperborea battle={link.Battle} zone={map.Zone}");
    }

    private void StartLinkedBattle(BattleLink link)
    {
        mapRequest = null;
        if (!mainWindow.StartQuestBattle(link.Battle, link.Cut))
            chatGui.PrintError("[CombatSim] Battle unavailable. Check actors, profile and safety barriers.");
        else log.Info($"QuestBattle: started battle={link.Battle} cut={link.Cut}");
    }

    private void CancelMap()
    {
        mapRequest = null;
        var message = loadingMap ? "Map transfer stopped. Use Hyperborea Revert to return." : "Battle cancelled.";
        log.Info($"QuestMap: {message}");
        chatGui.Print($"[CombatSim] {message}");
    }

    private void TickQuestMap()
    {
        if (mapRequest is not { } request) return;
        try
        {
            var now = Environment.TickCount64;
            if (!clientState.IsLoggedIn || combatEngine.IsActive ||
                now - request.Started > (loadingMap ? 30000 : 180000))
            {
                CancelMap();
                return;
            }
            if (AreaChange.InProgress)
            {
                if (!loadingMap) CancelMap();
                stableGround = 0;
                return;
            }
            var player = Services.ObjectTable.LocalPlayer;
            if (player == null || player.Address != request.Player ||
                Services.Condition[ConditionFlag.InCombat]) { CancelMap(); return; }
            var world = LayoutWorld.Instance();
            if (world == null || world->ActiveLayout == null) return;
            var layout = world->ActiveLayout->TerritoryTypeId;
            if (!loadingMap)
            {
                if (clientState.TerritoryType != request.Inn || layout != request.Inn || !InReplayInn())
                { CancelMap(); return; }
                if (Animation.AnimationController.PlayerBusyReason() != null) return;
                var state = CheckMapPlugin(out var assembly);
                if (fightHere || state is MapPlugin.Missing or MapPlugin.Unsupported)
                { StartLinkedBattle(request.Link); return; }
                if (state != MapPlugin.Enabled || assembly == null) return;
                if (!mainWindow.StartQuestBattle(request.Link.Battle, request.Link.Cut, checkOnly: true))
                { CancelMap(); return; }

                // Recheck the allowlist and CFC content immediately before the only load call.
                if (ResolveMap(request.Link.Battle) is not { } target || target.Zone != request.Zone)
                { StartLinkedBattle(request.Link); return; }
                if (target.TaskMap && assembly.ManifestModule.ModuleVersionId != VerifiedHyperborea)
                {
                    chatGui.Print("[CombatSim] Unverified Hyperborea build. Starting in the inn.");
                    StartLinkedBattle(request.Link);
                    return;
                }
                var load = assembly.GetType("Hyperborea.Utils")!.GetMethod("LoadZone",
                    new[] { typeof(uint), typeof(bool), typeof(bool), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int) })
                    ?? throw new MissingMethodException("Hyperborea.LoadZone");
                var saved = assembly.GetType("Hyperborea.Gui.UI")!.GetField("SavedZoneState")!;
                saved.SetValue(null, Activator.CreateInstance(saved.FieldType, request.Inn, player.Position));
                loadingMap = true;
                mapRequest = request with { Started = now };
                log.Info($"QuestMap: loading zone={target.Zone} taskMap={target.TaskMap} battle={request.Link.Battle} target={target.Position}");
                load.Invoke(null, new object[] { target.Zone, false, false, 0, 0, 1, 1, target.TaskMap ? QuestMapAnchors.NoInstanceContent : 0 });
                if (Services.ObjectTable.LocalPlayer?.Address == request.Player)
                    ((NativeActor*)request.Player)->SetPosition(target.Position.X, target.Position.Y, target.Position.Z);
                return;
            }

            if (now - request.Started < 1500) return;
            if (clientState.TerritoryType != request.Zone || layout != request.Zone ||
                ResolveMap(request.Link.Battle) is not { } map || map.Zone != request.Zone ||
                Vector3.Distance(player.Position, map.Position) > 5 ||
                Animation.AnimationController.PlayerBusyReason() != null ||
                !BGCollisionModule.RaycastMaterialFilter(player.Position + Vector3.UnitY * 2, -Vector3.UnitY, out var hit, 5f) ||
                Math.Abs(hit.Point.Y - player.Position.Y) > 1.5f)
            {
                stableGround = 0;
                return;
            }
            if (stableGround == 0) stableGround = now;
            if (now - stableGround < 750) return;
            if (CheckMapPlugin(out _, true) != MapPlugin.Enabled) { CancelMap(); return; }
            log.Info($"QuestMap: ready zone={layout} player={player.Position} floor={hit.Point.Y}");
            StartLinkedBattle(request.Link);
        }
        catch (Exception ex)
        {
            log.Error(ex, "QuestMap: failed");
            CancelMap();
        }
    }

    private void DrawMapRequest(MapRequest request)
    {
        if (ImGui.Begin("Quest Battle", ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (QuestMapAnchors.IsTaskMap(request.Link.Battle)) DrawTaskWarning();
            if (loadingMap) ImGui.TextUnformatted($"Waiting for terrain in zone #{request.Zone}...");
            else
            {
                var state = CheckMapPlugin(out _);
                if (Services.Condition[ConditionFlag.OccupiedInQuestEvent])
                    ImGui.TextUnformatted("Waiting for the journal event to end...");
                else if (Animation.AnimationController.PlayerBusyReason() is { } busy)
                    ImGui.TextUnformatted($"Waiting for player control ({busy})...");
                else if (state == MapPlugin.Disabled && !fightHere)
                {
                    ImGui.TextUnformatted($"Enable Hyperborea now to load zone #{request.Zone}.");
                    if (ImGui.Button("Open Hyperborea")) commandManager.ProcessCommand("/hyper");
                    ImGui.SameLine();
                }
                else ImGui.TextUnformatted($"Hyperborea: {state}");
                if (ImGui.Button("Fight here")) fightHere = true;
                ImGui.SameLine();
            }
            if (ImGui.Button("Cancel battle")) CancelMap();
        }
        ImGui.End();
    }
}
