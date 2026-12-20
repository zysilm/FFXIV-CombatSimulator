using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using CombatSimulator.Core;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;

namespace CombatSimulator;

public sealed unsafe partial class CombatSimulatorPlugin
{
    // Reset: a trip made up from Hyperborea's own return point (Bail on a left-over session), not one we started.
    private sealed record SceneTrip(uint Inn, uint Zone, nint Player, WeakReference<object> Origin, bool Reset = false);
    // A weak reference to Hyperborea's actual return record survives a simulator reload
    // without retaining either plugin or accepting an unrelated manual trip.
    private const string TripKey = "CombatSimulator.SceneTrip.v1";
    // Set when the plugin unloads while Bail is returning: the next instance finishes it.
    private const string BailKey = "CombatSimulator.SceneTrip.Bail.v1";
    private SceneTrip? sceneTrip;
    private bool triedRecovery;

    private void RememberTrip(SceneTrip trip)
    {
        sceneTrip = trip;
        triedRecovery = true;
        AppDomain.CurrentDomain.SetData(TripKey, (trip.Inn, trip.Zone, trip.Player, trip.Origin));
    }

    // Once after load: adopt a trip the previous instance left (so Bail can revert it), finish its Bail,
    // or point at Bail when Hyperborea was left on some other way.
    private void RecoverTrip()
    {
        if (triedRecovery || AreaChange.InProgress || Services.ObjectTable.LocalPlayer is not { } player) return;
        triedRecovery = true;
        bool bailing = AppDomain.CurrentDomain.GetData(BailKey) is true;
        AppDomain.CurrentDomain.SetData(BailKey, null);
        var hyper = ReadHyper(out var assembly);
        var stored = AppDomain.CurrentDomain.GetData(TripKey) as ValueTuple<uint, uint, nint, WeakReference<object>>?;
        bool matches = stored is { } r && r.Item3 == player.Address && r.Item4.TryGetTarget(out var saved) && assembly != null &&
            ReferenceEquals(saved, assembly.GetType("Hyperborea.Gui.UI")?.GetField("SavedZoneState")?.GetValue(null));
        var territory = clientState.TerritoryType;
        var action = SceneTravelGuard.OnLoad(hyper, matches, bailing, territory, stored?.Item1 ?? 0, stored?.Item2 ?? 0);
        switch (action)
        {
            case LoadAction.AdoptTrip:
            case LoadAction.ResumeBail:
                var data = stored!.Value;
                sceneTrip = new(data.Item1, data.Item2, data.Item3, data.Item4);
                if (action == LoadAction.AdoptTrip)
                {
                    travelNotice = "A map trip from before the plugin reloaded is still open. Bail out returns to the inn.";
                    log.Info($"QuestMap: recovered Bail for zone={data.Item2} after reload (in zone={territory})");
                }
                else
                {
                    log.Info($"QuestMap: resuming Bail after reload zone={data.Item2} inn={data.Item1} now in={territory} hyperborea={hyper}");
                    QueueReturn();
                }
                break;
            case LoadAction.OfferReset:
                travelNotice = "Hyperborea was left on before the plugin loaded. Bail out resets it.";
                log.Warning($"QuestMap: Hyperborea left on at load ({hyper}, zone={territory}, our record={(stored != null ? "stale" : "none")}); Bail out resets it");
                break;
        }
    }

    // Plugin unload: switch off what a wait switched on, or leave the trip for the next instance to adopt.
    private void DisposeSceneTravel()
    {
        if (Services.ObjectTable.LocalPlayer == null) return;
        try
        {
            var hyper = ReadHyper(out var assembly);
            switch (SceneTravelGuard.OnDispose(TravelNow(), hyper))
            {
                case DisposeAction.SwitchOffOwnEnable when assembly != null:
                    new HyperControl(assembly).Disable();
                    log.Info("QuestMap: unloading while waiting; switched Hyperborea back off");
                    break;
                case DisposeAction.ResumeBailOnNextLoad:
                    AppDomain.CurrentDomain.SetData(BailKey, true);
                    log.Info($"QuestMap: unloading during Bail (revert sent={revertSent}); the next load finishes it");
                    break;
                case DisposeAction.AdoptOnNextLoad:
                    log.Info($"QuestMap: unloading during a trip ({hyper}); the next load adopts it for Bail");
                    break;
            }
        }
        catch (Exception ex) { log.Warning($"QuestMap: unload cleanup failed: {ex.GetBaseException().Message}"); }
    }
    private bool localScene, autoAttempted, linkedCombat;
    private long bailStarted, returnedAt;
    private static bool SceneAirborne() =>
        Services.Condition[ConditionFlag.Jumping] || Services.Condition[ConditionFlag.Jumping61];

    // Mirror the verified Hyperborea checkbox. Resolve all members before changing any state.
    private sealed class HyperControl
    {
        private readonly object plugin, memory, interaction;
        private readonly FieldInfo enabled, position, zone;
        private readonly MethodInfo start, stop, enableInteraction, pauseInteraction;
        internal readonly Type Utils;
        internal object? Origin => zone.GetValue(null);

        internal HyperControl(Assembly assembly)
        {
            if (assembly.ManifestModule.ModuleVersionId != VerifiedHyperborea)
                throw new NotSupportedException("Unknown Hyperborea build");
            var type = assembly.GetType("Hyperborea.Hyperborea", true)!;
            var ui = assembly.GetType("Hyperborea.Gui.UI", true)!;
            Utils = assembly.GetType("Hyperborea.Utils", true)!;
            plugin = type.GetField("P")!.GetValue(null)!;
            enabled = type.GetField("Enabled") ?? throw new MissingFieldException("Enabled");
            position = ui.GetField("SavedPos") ?? throw new MissingFieldException("SavedPos");
            zone = ui.GetField("SavedZoneState") ?? throw new MissingFieldException("SavedZoneState");
            memory = type.GetField("Memory")!.GetValue(plugin)!;
            interaction = memory.GetType().GetField("TargetSystem_InteractWithObjectHook",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(memory)!;
            static MethodInfo ActionOf(object target, string name) =>
                target.GetType().GetMethod(name, Type.EmptyTypes) ?? throw new MissingMethodException(name);
            start = ActionOf(memory, "EnableFirewall");
            stop = ActionOf(memory, "DisableFirewall");
            enableInteraction = ActionOf(interaction, "Enable");
            pauseInteraction = ActionOf(interaction, "Pause");
        }

        internal string? EnableBlocker()
        {
            if (Origin != null || position.GetValue(null) != null) return "Saved return point still active";
            if (plugin.GetType().GetField("AllowedOperation")!.GetValue(plugin) is not true) return "Hyperborea not ready";
            if (plugin.GetType().GetField("Bypass")!.GetValue(plugin) is not false) return "Disable Hyperborea bypass";
            if (Utils.GetMethod("IsInInnInternal")!.Invoke(null, null) is not true) return "Inn check failed";
            object?[] args = { null };
            if (Utils.GetMethod("CanEnablePlugin")!.Invoke(null, args) is true) return null;
            return args[0] is System.Collections.Generic.List<string> reasons && reasons.Count > 0
                ? string.Join(", ", reasons) : "Hyperborea blocked activation";
        }

        internal void Enable()
        {
            var player = Services.ObjectTable.LocalPlayer!;
            var saved = Activator.CreateInstance(Nullable.GetUnderlyingType(position.FieldType)!, player.Position, player.Rotation);
            position.SetValue(null, saved);
            try
            {
                enabled.SetValue(plugin, true);
                start.Invoke(memory, null);
                enableInteraction.Invoke(interaction, null);
                if (Utils.GetMethod("CanUse")!.Invoke(null, null) is not true)
                    throw new InvalidOperationException("Hyperborea not ready");
            }
            catch { Disable(); throw; }
        }

        internal void Disable()
        {
            pauseInteraction.Invoke(interaction, null);
            stop.Invoke(memory, null);
            enabled.SetValue(plugin, false);
            position.SetValue(null, null);
            zone.SetValue(null, null);
        }

        internal void CloseWindow()
        {
            var context = AssemblyLoadContext.GetLoadContext(Utils.Assembly);
            var gui = context?.Assemblies.FirstOrDefault(a => a.GetName().Name == "ECommons")
                ?.GetType("ECommons.SimpleGui.EzConfigGui");
            var window = gui?.GetProperty("Window")?.GetValue(null);
            window?.GetType().GetProperty("IsOpen")?.SetValue(window, false);
        }
    }

    private bool enabledForRequest;
    private long nextAutoCheck;

    private long nextTripCheck;

    private void CheckTrip()
    {
        if (sceneTrip is not { } trip || Environment.TickCount64 < nextTripCheck ||
            mapRequest != null || AreaChange.InProgress) return;
        nextTripCheck = Environment.TickCount64 + 750;
        if (clientState.TerritoryType != trip.Zone && clientState.TerritoryType != trip.Inn ||
            !trip.Origin.TryGetTarget(out var saved) ||
            CheckMapPlugin(out var assembly, inTransit: true) != MapPlugin.Enabled ||
            assembly == null || !ReferenceEquals(saved, assembly.GetType("Hyperborea.Gui.UI")?
                .GetField("SavedZoneState")?.GetValue(null)))
            sceneTrip = null;
    }
    private void TryEnableSceneMap(Assembly assembly, MapRequest request)
    {
        if (Environment.TickCount64 < nextAutoCheck || !InReplayInn() ||
            clientState.TerritoryType != request.Inn || Services.Condition[ConditionFlag.Mounted]) return;
        nextAutoCheck = Environment.TickCount64 + 500;
        try
        {
            var control = new HyperControl(assembly);
            var blocker = control.EnableBlocker();
            if (blocker != mapBlocker && blocker != null) log.Warning($"QuestMap: Hyperborea blocked: {blocker}");
            mapBlocker = blocker;
            if (blocker != null) return;
            autoAttempted = true;
            control.Enable();
            enabledForRequest = true;
            log.Info("QuestMap: Hyperborea enabled in inn");
        }
        catch (Exception ex)
        {
            autoAttempted = true;
            mapBlocker = ex.GetBaseException().Message;
            log.Warning($"QuestMap: manual enable needed: {ex.GetBaseException().Message}");
        }
    }

    private TravelState TravelNow() => new(
        Waiting: mapRequest != null && !loadingMap,
        Loading: mapRequest != null && loadingMap,
        Trip: sceneTrip is { } trip && (clientState.TerritoryType == trip.Zone || clientState.TerritoryType == trip.Inn),
        Bailing: bailStarted != 0,
        LocalScene: localScene,
        Combat: combatEngine.IsActive,
        LinkedCombat: linkedCombat,
        OwnEnable: enabledForRequest);

    // Bail works from every state: a pending wait, a load, a trip, a local scene, or Hyperborea left on.
    private bool CanBailScene() => clientState.IsLoggedIn && !AreaChange.InProgress &&
        SceneTravelGuard.Bail(TravelNow(), ReadHyper(out _)) != BailSteps.None;

    private void BeginBail()
    {
        if (!clientState.IsLoggedIn || AreaChange.InProgress) return;
        var hyper = ReadHyper(out _);
        var steps = SceneTravelGuard.Bail(TravelNow(), hyper);
        if (steps == BailSteps.None) return;
        travelNotice = null;
        log.Info($"QuestMap: Bail steps={steps} hyperborea={hyper}");
        if (steps.HasFlag(BailSteps.CancelTravel)) CancelMap();
        if (steps.HasFlag(BailSteps.StopScene))
        {
            mainWindow.StopFastCombat(false);
            ReleaseSceneClimate();
            localScene = false;
        }
        if (steps.HasFlag(BailSteps.ReturnTrip) && sceneTrip != null) QueueReturn();
        if (steps.HasFlag(BailSteps.ResetHyperborea)) ResetHyperborea();
    }

    // Hyperborea is on without a trip of ours. In a map it loaded: Revert to its return point, then switch it
    // off (the trip path below). At its return point or without one: switch it off now.
    private void ResetHyperborea()
    {
        var hyper = ReadHyper(out var assembly);
        if (!hyper.Active || assembly == null) return;
        try
        {
            var control = new HyperControl(assembly);
            var territory = clientState.TerritoryType;
            if (control.Origin is { } origin && hyper.HasReturn && hyper.ReturnZone != territory &&
                Services.ObjectTable.LocalPlayer is { } player)
            {
                sceneTrip = new(hyper.ReturnZone, territory, player.Address, new(origin), Reset: true);
                log.Info($"QuestMap: Bail resets Hyperborea from zone={territory} to its return point {hyper.ReturnZone}");
                QueueReturn();
                return;
            }
            control.Disable();
            control.CloseWindow();
            AppDomain.CurrentDomain.SetData(TripKey, null);
            log.Info($"QuestMap: Bail switched Hyperborea off in zone={territory} (was {hyper})");
        }
        catch (Exception ex)
        {
            log.Warning($"QuestMap: Bail could not reset Hyperborea: {ex.GetBaseException().Message}");
            chatGui.PrintError("[CombatSim] Check Hyperborea and Revert manually.");
        }
    }

    private void QueueReturn()
    {
        bailStarted = Environment.TickCount64;
        returnedAt = 0;
        revertSent = false;
        log.Info("QuestMap: Bail queued return");
    }

    private bool revertSent;
    private void TickSceneExit()
    {
        if (!clientState.IsLoggedIn) { sceneTrip = null; bailStarted = 0; localScene = false; return; }
        RecoverTrip();
        if (bailStarted == 0) { CheckTrip(); return; }
        if (sceneTrip is not { } trip) { bailStarted = 0; return; }
        try
        {
            var now = Environment.TickCount64;
            if (now - bailStarted > 30000 || combatEngine.IsActive)
                throw new InvalidOperationException("Return interrupted");
            if (AreaChange.InProgress || now - bailStarted < 250) return;
            if (Services.ObjectTable.LocalPlayer?.Address != trip.Player ||
                Services.Condition[ConditionFlag.InCombat] || Services.Condition[ConditionFlag.Mounted]) return;
            var world = LayoutWorld.Instance();
            if (world == null || world->ActiveLayout == null) return;
            var layout = world->ActiveLayout->TerritoryTypeId;
            if (layout != clientState.TerritoryType || layout != trip.Zone && layout != trip.Inn) return;
            if (revertSent && layout != trip.Inn) return;
            var state = CheckMapPlugin(out var assembly, inTransit: true);
            if (state == MapPlugin.Disabled && layout == trip.Inn)
            {
                sceneTrip = null;
                bailStarted = 0;
                return;
            }
            if (state != MapPlugin.Enabled || assembly == null) throw new InvalidOperationException("Hyperborea unavailable");
            var control = new HyperControl(assembly);
            if (!trip.Origin.TryGetTarget(out var saved) || !ReferenceEquals(saved, control.Origin) ||
                saved.GetType().GetField("ZoneId")!.GetValue(saved) is not uint zone || zone != trip.Inn)
                throw new InvalidOperationException("Return point changed");
            if (!revertSent)
            {
                revertSent = true;
                control.Utils.GetMethod("Revert")!.Invoke(null, null);
                log.Info("QuestMap: Bail requested Revert");
                return;
            }
            if (layout != trip.Inn || !trip.Reset && !InReplayInn()) { returnedAt = 0; return; }
            if (returnedAt == 0) returnedAt = now;
            if (now - returnedAt < 750) return;
            // Never block Revert on jumping. Bound the wait for physics after returning.
            if (SceneAirborne())
            {
                if (now - returnedAt < 4000) return;
                log.Warning($"QuestMap: still airborne after Revert inn={layout} player={Services.ObjectTable.LocalPlayer?.Position}");
            }
            control.Disable();
            AppDomain.CurrentDomain.SetData(TripKey, null);
            sceneTrip = null;
            bailStarted = 0;
            control.CloseWindow();
            log.Info("QuestMap: Bail returned to inn and disabled Hyperborea");
        }
        catch (Exception ex)
        {
            bailStarted = 0;
            log.Warning($"QuestMap: Bail failed: {ex.GetBaseException().Message} hyperborea={ReadHyper(out _)}");
            travelNotice = $"Bail stopped: {ex.GetBaseException().Message}. Press Bail out again, or untick Hyperborea in its window.";
            chatGui.PrintError("[CombatSim] Check Hyperborea and Revert manually.");
        }
    }
}
