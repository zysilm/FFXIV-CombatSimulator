using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace CombatSimulator.Effects;

internal readonly record struct SceneClimate(int? Minute, byte? Weather)
{
    internal static SceneClimate Resolve(uint battle, TerritoryType current, IEnumerable<TerritoryType> territories)
    {
        TerritoryType? source = null;
        // An earlier fight has the climate of its main entry.
        var questBattle = PreBattle.QuestBattleOf(battle);
        battle = questBattle;
        if (FieldBattle.Find(battle) is { } field)
        {
            foreach (var t in territories)
                if (t.RowId == field.EventZone && (current.RowId == field.EventZone || field.Point == null && current.RowId == field.Field)) { source = t; break; }
        }
        else if (DutyBattle.Find(battle) is { } duty)
        {
            if (current.RowId == duty.Zone) source = current;
        }
        else
        {
            foreach (var t in territories)
                if (battle != 0 && t.QuestBattle.RowId == questBattle &&
                    t.Bg.ExtractText() == current.Bg.ExtractText()) { source = t; break; }
        }
        if (source is not { } zone) return default;
        var hhmm = zone.FixedTime;
        int? minute = hhmm is >= 0 and < 2400 && hhmm % 100 < 60 ? hhmm / 100 * 60 + hhmm % 100 : null;
        if (zone.QuestBattle.RowId != 0 && zone.QuestBattle.ValueNullable is { } quest)
        {
            foreach (var p in quest.QuestBattleParams)
                if (p.ScriptValue is > 0 and <= 255 && p.ScriptInstruction.ToString() is
                    "DEF_WEATHER_BOSS" or "DEF_WEATHER_SUNY" or "WEATHER_SQUL" or "WEATHER_POISON_GAS")
                    return new(minute, (byte)p.ScriptValue);
        }
        // Zero is the default row, not an explicit clear-weather instruction.
        if (zone.WeatherRate.RowId != 0 && zone.WeatherRate.ValueNullable is { } rate)
            for (int i = 0; i < rate.Rate.Count; i++)
                if (rate.Rate[i] == 100 && rate.Weather[i].RowId is > 0 and <= 255)
                    return new(minute, (byte)rate.Weather[i].RowId);
        return new(minute, null);
    }
}
