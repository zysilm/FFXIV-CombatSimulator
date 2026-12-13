using System;
using System.Collections.Generic;
using System.Linq;
using CombatSimulator.Core;
using CombatSimulator.Effects;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

public sealed unsafe partial class CombatSimulatorPlugin
{
    private uint climateZone;
    private Action<bool>? restoreClock, restoreWeather;

    private void ApplySceneClimate(uint battle)
    {
        ReleaseSceneClimate();
        try
        {
            var zones = Services.DataManager.GetExcelSheet<TerritoryType>();
            if (zones.GetRowOrDefault(clientState.TerritoryType) is not { } current) return;
            var climate = SceneClimate.Resolve(battle, current, zones);
            if (climate == default || !Services.PluginInterface.InstalledPlugins.Any(p =>
                    p.InternalName == "Brio" && p.IsLoaded)) return;

            // Brio has no climate IPC. Only use the service contract checked locally.
            // A reloaded Brio leaves its old assembly in the AppDomain. Newest first.
            var candidates = AppDomain.CurrentDomain.GetAssemblies().Where(a =>
                a.GetName().Name == "Brio" && a.GetName().Version == new Version(0, 8, 0, 12)).Reverse().ToArray();
            if (candidates.Length == 0)
            {
                log.Info("QuestMap: skipping climate, unsupported Brio version");
                return;
            }
            static object? Find(System.Reflection.Assembly source, string name)
            {
                object?[] args = { null };
                var type = source.GetType("Brio.Game.World." + name, true)!;
                return source.GetType("Brio.Brio", true)!.GetMethod("TryGetService")!
                    .MakeGenericMethod(type).Invoke(null, args) is true ? args[0] : null;
            }
            // The live copy is the first one that still hands out its services.
            System.Reflection.Assembly? assembly = null;
            foreach (var candidate in candidates)
            {
                try { if (Find(candidate, "TimeService") != null) { assembly = candidate; break; } }
                catch { }
            }
            if (assembly == null)
            {
                log.Info($"QuestMap: skipping climate, no live Brio services in {candidates.Length} loaded copies");
                return;
            }
            object? Service(string name) => Find(assembly, name);

            climateZone = current.RowId;
            // Each status says why a value is or is not held, for reading reports from the log.
            string clock = "none", weather = "none";
            if (climate.Minute is int minute)
                clock = Service("TimeService") is { } time &&
                    time.GetType().GetProperty("EorzeaTime")!.GetValue(time) is long now && now > 0
                    ? SetClimateValue(time, "IsTimeFrozen", "EorzeaTime", now - now % 86400 + minute * 60L, out restoreClock)
                    : "skip:no-service";

            if (climate.Weather is byte id)
            {
                if (Service("EnvironmentService") is not { } env) weather = "skip:no-service";
                else
                {
                    var tableProperty = env.GetType().GetProperty("TerritoryWeatherTable")!;
                    uint[] Rows() => tableProperty.GetValue(env) is IEnumerable<Weather> table
                        ? table.Select(w => w.RowId).ToArray() : [];
                    var rows = Rows();
                    var stale = "";
                    if (!rows.Contains(id))
                    {
                        // Brio caches the table per territory id but also refills it on every
                        // zone change, before the new scene exists. Back in a zone it has
                        // cached, the table is the previous map's or empty and is not reread.
                        stale = $" stale-table[{string.Join(",", rows)}]";
                        env.GetType().GetMethod("UpdateWeathersForCurrentTerritory",
                            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.Invoke(env, null);
                        rows = Rows();
                    }
                    if (!rows.Contains(id)) weather = $"skip:not-in-table[{string.Join(",", rows)}]";
                    else
                    {
                        var type = env.GetType().GetProperty("CurrentWeather")!.PropertyType;
                        weather = SetClimateValue(env, "WeatherOverrideEnabled", "CurrentWeather",
                            Activator.CreateInstance(type, new object[] { id })!, out restoreWeather) + stale;
                    }
                }
            }
            log.Info($"QuestMap: {climate} Brio clock={clock} weather={weather}");
        }
        catch (Exception ex)
        {
            ReleaseSceneClimate();
            log.Warning($"QuestMap: optional Brio climate skipped {ex.GetBaseException().Message}");
        }
    }

    // Brio's switch only stops the game from rewriting the value, and Brio turns it off on
    // every territory change. Our own hold is released before this runs, so a switch that
    // is already on belongs to the user. The value Brio reports is the game's live one and
    // can already equal ours right after a zone load, so equality is no reason to skip:
    // without the switch the game replaces it on its next update.
    private static string SetClimateValue(object service, string flag, string field, object value, out Action<bool>? restore)
    {
        restore = null;
        var enabled = service.GetType().GetProperty(flag)!;
        var property = service.GetType().GetProperty(field)!;
        var previous = property.GetValue(service);
        if (previous == null) return "skip:no-service";
        if (enabled.GetValue(service) is not false) return "skip:user-override";
        enabled.SetValue(service, true);
        try { property.SetValue(service, value); }
        catch { enabled.SetValue(service, false); throw; }

        var owner = new WeakReference<object>(service);
        restore = sameZone =>
        {
            if (!owner.TryGetTarget(out var target) || enabled.GetValue(target) is not true) return;
            // Brio drops our hold on a zone change. A switch that is on after one is only
            // ours if it still holds our value.
            bool ours = value.Equals(property.GetValue(target));
            if (!sameZone && !ours) return;
            try { if (sameZone && ours) property.SetValue(target, previous); }
            finally { enabled.SetValue(target, false); }
        };
        return previous.Equals(value) ? "applied:held" : "applied";
    }

    private void ReleaseSceneClimate()
    {
        if (climateZone == 0) return;
        var sameZone = clientState.IsLoggedIn && climateZone == clientState.TerritoryType;
        climateZone = 0;
        foreach (var restore in new[] { restoreWeather, restoreClock })
        {
            try { restore?.Invoke(sameZone); }
            catch (Exception ex) { log.Warning($"QuestMap: Brio release failed {ex.GetBaseException().Message}"); }
        }
        restoreClock = restoreWeather = null;
    }
}
