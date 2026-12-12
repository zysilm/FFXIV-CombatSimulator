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
            var assembly = AppDomain.CurrentDomain.GetAssemblies().SingleOrDefault(a =>
                a.GetName().Name == "Brio" && a.GetName().Version == new Version(0, 8, 0, 12));
            if (assembly == null)
            {
                log.Info("QuestMap: skipping climate, unsupported or ambiguous Brio version");
                return;
            }
            object? Service(string name)
            {
                object?[] args = { null };
                var type = assembly.GetType("Brio.Game.World." + name, true)!;
                return assembly.GetType("Brio.Brio", true)!.GetMethod("TryGetService")!
                    .MakeGenericMethod(type).Invoke(null, args) is true ? args[0] : null;
            }

            climateZone = current.RowId;
            if (climate.Minute is int minute && Service("TimeService") is { } time &&
                time.GetType().GetProperty("EorzeaTime")!.GetValue(time) is long now && now > 0)
                restoreClock = SetClimateValue(time, "IsTimeFrozen", "EorzeaTime", now - now % 86400 + minute * 60L);

            if (climate.Weather is byte id && Service("EnvironmentService") is { } env &&
                env.GetType().GetProperty("TerritoryWeatherTable")!.GetValue(env) is IEnumerable<Weather> table &&
                table.Any(w => w.RowId == id))
            {
                var type = env.GetType().GetProperty("CurrentWeather")!.PropertyType;
                restoreWeather = SetClimateValue(env, "WeatherOverrideEnabled", "CurrentWeather",
                    Activator.CreateInstance(type, new object[] { id })!);
            }
            log.Info($"QuestMap: {climate} Brio clock={restoreClock != null} weather={restoreWeather != null}");
        }
        catch (Exception ex)
        {
            ReleaseSceneClimate();
            log.Warning($"QuestMap: optional Brio climate skipped {ex.GetBaseException().Message}");
        }
    }

    private static Action<bool>? SetClimateValue(object service, string flag, string field, object value)
    {
        var enabled = service.GetType().GetProperty(flag)!;
        var property = service.GetType().GetProperty(field)!;
        var previous = property.GetValue(service);
        if (enabled.GetValue(service) is not false || previous == null || previous.Equals(value)) return null;
        enabled.SetValue(service, true);
        try { property.SetValue(service, value); }
        catch { enabled.SetValue(service, false); throw; }

        var owner = new WeakReference<object>(service);
        return sameZone =>
        {
            if (!owner.TryGetTarget(out var target) || enabled.GetValue(target) is not true) return;
            if (!value.Equals(property.GetValue(target))) return;
            try { if (sameZone) property.SetValue(target, previous); }
            finally { enabled.SetValue(target, false); }
        };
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
