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
    private long stableGround, nextLandingLog;
    private string? mapBlocker;
    private LandingRecovery recovery;
    private long nextRecoveryProbe, nextRecoveryLog;

    private static float ProbeLandingHeight(Vector3 pos, float markerY)
    {
        // Start just above the missed short ray, expanding upward in steps so
        // a higher storey doesn't mask a closer platform. Never change X or Z.
        for (int height = 3; height <= 13; height += 2)
        {
            var from = new Vector3(pos.X, markerY + height, pos.Z);
            if (BGCollisionModule.RaycastMaterialFilter(from, -Vector3.UnitY, out var surface, 2.1f) &&
                float.IsFinite(surface.Point.Y)) return surface.Point.Y;
        }
        var top = new Vector3(pos.X, markerY + 1, pos.Z);
        return BGCollisionModule.RaycastMaterialFilter(top, -Vector3.UnitY, out var below, 13f)
            ? below.Point.Y : float.NaN;
    }
    private bool triedRecoveryPlacement, placementPending;

    private static QuestMap? ResolveMap(BattleLink link) => QuestMap.Resolve(link.Battle,
        id => Services.DataManager.GetExcelSheet<TerritoryType>().GetRowOrDefault(id),
        id => Services.DataManager.GetExcelSheet<Level>().GetRowOrDefault(id), link.Mode == SceneMode.EventMap);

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
            if (type.GetField("Enabled")!.GetValue(instance) is not true)
            {
                assembly = a;
                return MapPlugin.Disabled;
            }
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

    // Hyperborea's switch, saved position and saved return point, for the travel guard (SceneTravelGuard).
    private static HyperState ReadHyper(out Assembly? assembly)
    {
        assembly = null;
        try
        {
            if (!Services.PluginInterface.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == "Hyperborea"))
                return HyperState.Missing;
            var a = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(x => x.GetName().Name == "Hyperborea");
            if (a == null || a.GetName().Version != new Version(1, 0, 1, 3)) return HyperState.Missing;
            var type = a.GetType("Hyperborea.Hyperborea")!;
            var instance = type.GetField("P")!.GetValue(null);
            if (instance == null) return HyperState.Missing;
            var ui = a.GetType("Hyperborea.Gui.UI")!;
            var saved = ui.GetField("SavedZoneState")!.GetValue(null);
            var zone = saved?.GetType().GetField("ZoneId")?.GetValue(saved) is uint z ? z : saved != null ? uint.MaxValue : 0;
            assembly = a;
            return new(true, type.GetField("Enabled")!.GetValue(instance) is true, ui.GetField("SavedPos")!.GetValue(null) != null, zone);
        }
        catch { return HyperState.Missing; }
    }

    private static readonly Guid VerifiedHyperborea = new("9142a09c-13ff-4b7b-a40d-db0d35c79e77");

    private static void DrawTaskWarning()
    {
        ImGui.TextColored(new Vector4(1f, 0.25f, 0.22f, 1f), "Event map may crash the game.");
    }

    private void DrawReplayActions(ReplayEntry e, BattleLink link)
    {
        var map = ResolveMap(link);
        var state = CheckMapPlugin(out _, statusOnly: true);
        var travel = map != null && state is MapPlugin.Disabled or MapPlugin.Enabled;
        void Start(SceneMode mode)
        {
            requestedMap = travel;
            requestedProfile = link with { Mode = mode };
            RequestReplay(e);
        }

        if (ImGui.Button("Play then fight")) Start(SceneMode.Normal);
        ImGui.SameLine();
        if (ImGui.Button("Play then fight solo")) Start(SceneMode.Solo);

        var eventMap = travel ? ResolveMap(link with { Mode = SceneMode.EventMap }) : null;
        ImGui.BeginDisabled(eventMap == null);
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.65f, .09f, .09f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(.83f, .14f, .14f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.52f, .06f, .06f, 1));
        if (ImGui.Button("Play then fight on event map")) ImGui.OpenPopup("Event map");
        ImGui.PopStyleColor(3);
        ImGui.EndDisabled();
        bool open = true;
        if (ImGui.BeginPopupModal("Event map", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            DrawTaskWarning();
            ImGui.BeginDisabled(eventMap == null);
            if (ImGui.Button("Continue"))
            {
                ImGui.CloseCurrentPopup();
                Start(SceneMode.EventMap);
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        if (ImGui.Button("Replay only")) { requestedProfile = null; RequestReplay(e); }
        ImGui.SameLine();
        if (ImGui.Button("Back")) selectedReplay = null;
        ImGui.TextDisabled($"Hyperborea: {state}  /  {(travel ? map!.Name : "Inn")}");
        if (travel && map!.TaskMap) DrawTaskWarning();
    }

    private void FinishReplay(BattleLink link)
    {
        var inn = replayInn;
        var travel = requestedMap;
        ArmReplayProbe(false);
        if (!travel || ResolveMap(link) is not { } map ||
            CheckMapPlugin(out _) is not (MapPlugin.Disabled or MapPlugin.Enabled) ||
            Services.ObjectTable.LocalPlayer is not { } player)
        {
            StartLinkedBattle(link);
            return;
        }
        QueueMap(link, inn, map, player.Address);
    }

    private void QueueMap(BattleLink link, uint inn, QuestMap map, nint player)
    {
        // Never queue behind a pending, stuck or left-over trip: say why and leave Bail to clear it.
        if (SceneTravelGuard.StartBlocked(TravelNow(), ReadHyper(out _)) is { } blocked)
        {
            travelNotice = blocked;
            log.Warning($"QuestMap: not starting battle={link.Battle} zone={map.Zone}: {blocked} hyperborea={ReadHyper(out _)}");
            chatGui.PrintError($"[CombatSim] {blocked}");
            return;
        }
        travelNotice = null;
        waitClock.Start(Environment.TickCount64);
        enabledForRequest = false;
        mapBlocker = null;
        nextLandingLog = 0;
        autoAttempted = false;
        nextAutoCheck = 0;
        fightHere = loadingMap = false;
        stableGround = 0;
        mapRequest = new(link, inn, map.Zone, Environment.TickCount64, player);
        log.Info($"QuestMap: waiting for Hyperborea battle={link.Battle} zone={map.Zone}");
    }

    private void StartLinkedBattle(BattleLink link, bool applyClimate = false)
    {
        mapRequest = null;
        if (!mainWindow.StartQuestBattle(link.Battle, link.Cut, solo: link.Mode == SceneMode.Solo))
            chatGui.PrintError("[CombatSim] Battle unavailable. Check actors, profile and safety barriers.");
        else
        {
            linkedCombat = true;
            localScene = !applyClimate;
            if (applyClimate) ApplySceneClimate(link.Battle);
            log.Info($"QuestBattle: started battle={link.Battle} cut={link.Cut}");
        }
    }

    private void CancelMap()
    {
        if (enabledForRequest && !loadingMap && mapRequest is { } pending &&
            InReplayInn() && clientState.TerritoryType == pending.Inn &&
            CheckMapPlugin(out var assembly) == MapPlugin.Enabled && assembly != null)
        {
            try { new HyperControl(assembly).Disable(); }
            catch (Exception ex) { log.Warning($"QuestMap: disable manually: {ex.GetBaseException().Message}"); }
        }
        mapRequest = null;
        bool returning = loadingMap && sceneTrip != null && !combatEngine.IsActive && clientState.IsLoggedIn;
        if (returning) QueueReturn();
        var message = returning ? "Transfer cancelled. Returning to the inn." : "Battle cancelled.";
        log.Info($"QuestMap: {message}");
        chatGui.Print($"[CombatSim] {message}");
    }

    // Shown on the Fight Only card: why the last transfer stopped or can't start. Cleared by a new start or Bail.
    private string? travelNotice;
    private WaitClock waitClock;

    // A wait before the load call that makes no progress stops instead of blocking every later click.
    private void WaitFor(long now, string reason)
    {
        if (!waitClock.Expired(now, reason) || mapRequest is not { } request) return;
        var message = SceneTravelGuard.TimeoutMessage(reason);
        log.Warning($"QuestMap: wait timed out battle={request.Link.Battle} zone={request.Zone} after {(now - request.Started) / 1000.0:0.0}s: {reason} hyperborea={ReadHyper(out _)}");
        CancelMap();
        travelNotice = message;
        chatGui.PrintError($"[CombatSim] {message}");
    }

    private void TickQuestMap()
    {
        if (mapRequest is not { } request) return;
        try
        {
            var now = Environment.TickCount64;
            if (!clientState.IsLoggedIn || combatEngine.IsActive ||
                loadingMap && now - request.Started > SceneTravelGuard.LoadLimitMs)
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
                if (Animation.AnimationController.PlayerBusyReason() is { } busy)
                { WaitFor(now, $"waiting for player control ({busy})"); return; }
                var state = CheckMapPlugin(out var assembly);
                if (fightHere || state is MapPlugin.Missing or MapPlugin.Unsupported)
                { StartLinkedBattle(request.Link); return; }
                if (state == MapPlugin.Disabled && assembly != null && !autoAttempted &&
                    !Services.Condition[ConditionFlag.OccupiedInQuestEvent] && now >= nextAutoCheck)
                {
                    if (!mainWindow.StartQuestBattle(request.Link.Battle, request.Link.Cut, checkOnly: true, solo: request.Link.Mode == SceneMode.Solo))
                    { CancelMap(); return; }
                    TryEnableSceneMap(assembly, request);
                    if (!enabledForRequest)
                    {
                        WaitFor(now, mapBlocker != null ? $"Hyperborea could not be switched on ({mapBlocker})" : "switching Hyperborea on");
                        return;
                    }
                    state = CheckMapPlugin(out assembly);
                }
                if (state != MapPlugin.Enabled || assembly == null)
                {
                    WaitFor(now, Services.Condition[ConditionFlag.OccupiedInQuestEvent] ? "waiting for the journal event to end"
                        : state == MapPlugin.Disabled && mapBlocker != null ? $"Hyperborea could not be switched on ({mapBlocker})"
                        : SceneTravelGuard.Describe(ReadHyper(out _)));
                    return;
                }
                if (!mainWindow.StartQuestBattle(request.Link.Battle, request.Link.Cut, checkOnly: true, solo: request.Link.Mode == SceneMode.Solo))
                { CancelMap(); return; }

                // Recheck the allowlist and CFC content immediately before the only load call.
                if (ResolveMap(request.Link) is not { } target || target.Zone != request.Zone)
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
                var origin = Activator.CreateInstance(saved.FieldType, request.Inn, player.Position)!;
                saved.SetValue(null, origin);
                RememberTrip(new(request.Inn, request.Zone, request.Player, new(origin)));
                triedRecoveryPlacement = false;
                nextRecoveryProbe = nextRecoveryLog = 0;
                recovery = default;
                loadingMap = true;
                mapRequest = request with { Started = now };
                log.Info($"QuestMap: loading zone={target.Zone} taskMap={target.TaskMap} battle={request.Link.Battle} target={target.Position}");
                load.Invoke(null, new object[] { target.Zone, false, false, 0, 0, 1, 1, target.TaskMap ? QuestMapAnchors.NoInstanceContent : 0 });
                placementPending = AreaChange.InProgress || Services.ObjectTable.LocalPlayer?.Address != request.Player;
                if (!placementPending)
                    ((NativeActor*)request.Player)->SetPosition(target.Position.X, target.Position.Y, target.Position.Z);
                return;
            }

            var elapsed = now - request.Started;
            if (elapsed < 1500 || clientState.TerritoryType != request.Zone || layout != request.Zone ||
                ResolveMap(request.Link) is not { } map || map.Zone != request.Zone) return;
            if (placementPending)
            {
                if (CheckMapPlugin(out _, true) != MapPlugin.Enabled) { CancelMap(); return; }
                placementPending = false;
                ((NativeActor*)request.Player)->SetPosition(map.Position.X, map.Position.Y, map.Position.Z);
                return;
            }
            var pos = player.Position;
            // Accept the floor under the player, even if they walked away from the marker.
            bool found = BGCollisionModule.RaycastMaterialFilter(pos + Vector3.UnitY * 2, -Vector3.UnitY, out var hit, 5f);
            bool airborne = SceneAirborne();
            if (now >= nextLandingLog)
            {
                nextLandingLog = now + 2000;
                log.Info($"QuestMap: landing zone={layout} player={pos} floor={(found ? hit.Point.Y : float.NaN)} airborne={airborne} busy={Animation.AnimationController.PlayerBusyReason() ?? "none"}");
            }
            if (!found ||
                !float.IsFinite(hit.Point.Y) || Math.Abs(hit.Point.Y - pos.Y) > 1.5f ||
                Math.Abs(pos.Y - map.Position.Y) > 12f)
            {
                stableGround = 0;
                if (!triedRecoveryPlacement && now >= nextRecoveryProbe)
                {
                    nextRecoveryProbe = now + 150;
                    float floorY = ProbeLandingHeight(pos, map.Position.Y);
                    if (recovery.Confirm(now, map.Position.Y, pos.Y, floorY) &&
                        CheckMapPlugin(out _, true) == MapPlugin.Enabled)
                    {
                        triedRecoveryPlacement = true;
                        log.Info($"QuestMap: vertical recovery zone={layout} player={pos} floor={floorY}");
                        ((NativeActor*)request.Player)->SetPosition(pos.X, floorY + .05f, pos.Z);
                        return;
                    }
                    if (now >= nextRecoveryLog)
                    {
                        nextRecoveryLog = now + 2000;
                        log.Info($"QuestMap: vertical probe zone={layout} floor={floorY}");
                    }
                }
                if (pos.Y < map.Position.Y - 20f)
                {
                    log.Warning($"QuestMap: falling zone={layout} marker={map.Position} player={pos}");
                    CancelMap();
                }
                return;
            }
            recovery = default;
            if (airborne || Animation.AnimationController.PlayerBusyReason() != null) { stableGround = 0; return; }
            if (stableGround == 0) stableGround = now;
            if (now - stableGround < 750) return;
            if (CheckMapPlugin(out _, true) != MapPlugin.Enabled) { CancelMap(); return; }
            log.Info($"QuestMap: ready zone={layout} player={player.Position} floor={hit.Point.Y}");
            StartLinkedBattle(request.Link, applyClimate: true);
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
            if (request.Link.Mode == SceneMode.EventMap || QuestMapAnchors.IsTaskMap(request.Link.Battle) || DutyBattle.Find(request.Link.Battle) != null ||
                FieldBattle.Find(request.Link.Battle)?.Point != null) DrawTaskWarning();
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
                    ImGui.TextUnformatted($"Enable Hyperborea for zone #{request.Zone}.");
                    if (mapBlocker != null) ImGui.TextWrapped(mapBlocker);
                    if (ImGui.Button("Open Hyperborea")) commandManager.ProcessCommand("/hyper");
                    ImGui.SameLine();
                }
                else ImGui.TextUnformatted($"Hyperborea: {state}");
                if (ImGui.Button("Fight here")) fightHere = true;
                ImGui.SameLine();
            }
            if (ImGui.Button(loadingMap ? "Bail" : "Cancel battle"))
            {
                if (loadingMap) CancelMap();
                else BeginBail();
            }
        }
        ImGui.End();
    }
}
