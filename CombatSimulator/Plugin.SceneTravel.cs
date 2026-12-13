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
    private sealed record SceneTrip(uint Inn, uint Zone, nint Player, WeakReference<object> Origin);
    // A weak reference to Hyperborea's actual return record survives a simulator reload
    // without retaining either plugin or accepting an unrelated manual trip.
    private const string TripKey = "CombatSimulator.SceneTrip.v1";
    private SceneTrip? sceneTrip;
    private bool triedRecovery;

    private void RememberTrip(SceneTrip trip)
    {
        sceneTrip = trip;
        triedRecovery = true;
        AppDomain.CurrentDomain.SetData(TripKey, (trip.Inn, trip.Zone, trip.Player, trip.Origin));
    }

    private void RecoverTrip()
    {
        if (triedRecovery || AreaChange.InProgress || Services.ObjectTable.LocalPlayer == null) return;
        triedRecovery = true;
        if (AppDomain.CurrentDomain.GetData(TripKey) is not ValueTuple<uint, uint, nint, WeakReference<object>> data ||
            data.Item3 != Services.ObjectTable.LocalPlayer.Address || clientState.TerritoryType != data.Item2 ||
            !data.Item4.TryGetTarget(out var saved) ||
            CheckMapPlugin(out var assembly, inTransit: true) != MapPlugin.Enabled || assembly == null ||
            !ReferenceEquals(saved, assembly.GetType("Hyperborea.Gui.UI")?.GetField("SavedZoneState")?.GetValue(null))) return;
        sceneTrip = new(data.Item1, data.Item2, data.Item3, data.Item4);
        log.Info($"QuestMap: recovered Bail for zone={data.Item2} after reload");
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

    private bool CanBailScene() => bailStarted == 0 && (mapRequest == null || loadingMap) && clientState.IsLoggedIn &&
        !AreaChange.InProgress && (localScene || sceneTrip is { } trip &&
            (clientState.TerritoryType == trip.Zone || clientState.TerritoryType == trip.Inn) &&
            (!combatEngine.IsActive || linkedCombat));

    private void BeginBail()
    {
        if (!CanBailScene()) return;
        if (mapRequest != null) { CancelMap(); return; }
        mainWindow.StopFastCombat(false);
        ReleaseSceneClimate();
        localScene = false;
        if (sceneTrip == null) return;
        QueueReturn();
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
            if (layout != trip.Inn || !InReplayInn()) { returnedAt = 0; return; }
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
            log.Warning($"QuestMap: Bail failed: {ex.GetBaseException().Message}");
            chatGui.PrintError("[CombatSim] Check Hyperborea and Revert manually.");
        }
    }
}
