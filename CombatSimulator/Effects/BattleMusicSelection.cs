using System;
using System.Collections.Generic;
using Lumina.Excel.Sheets;

namespace CombatSimulator.Effects;

internal static class BattleMusicSelection
{
    internal static uint Choose(uint battle, TerritoryType territory, IEnumerable<TerritoryType> territories,
        Func<uint, BGM?> song, Func<uint, BGMSituation?> situation, Func<uint, InstanceContent?> instance)
    {
        bool Valid(uint id) => id is > 1 and <= ushort.MaxValue &&
            song(id) is { } b && b.File.ExtractText().Length > 0;
        uint Field(uint id) => situation(id)?.BattleID.RowId ?? 0;
        // An earlier fight plays its main entry's music unless it names a track of its own.
        var named = PreBattle.Find(battle)?.Music;
        var questBattle = PreBattle.QuestBattleOf(battle);
        battle = questBattle;
        if (FieldBattle.Find(battle) is { } fieldBattle && instance(fieldBattle.Instance) is { } solo &&
            solo.InstanceContentType.RowId == 7 && Valid(solo.BGM.RowId)) return solo.BGM.RowId;
        // Save the Queen is public content: its Instance is a number of ours, not an InstanceContent row, so it plays the
        // map's own battle music below. The Carnivale and Variant dungeons have no opening scene (Cut 0): their instance row decides.
        if (DutyBattle.Find(battle) is { Type: not DutyType.SaveTheQueen } duty && instance(duty.Instance) is { } content &&
            (content.Cutscene.RowId == duty.Cut || duty.Type is DutyType.Carnivale or DutyType.VariantDungeon))
        {
            // Dungeons usually specify exploration music. Use the expansion's boss theme.
            var music = duty.Zone switch
            {
                1048 => 150u,
                576 or 577 => 402u,
                637 or 638 => 419u,
                _ => content.BGM.RowId
            };
            if (duty.Dungeon && content.ContentFinderCondition.ValueNullable is { } finder &&
                finder.TerritoryType.ValueNullable is { } zone)
                music = zone.ExVersion.RowId switch
                {
                    0 => 39u, 1 => 309u, 2 => 470u, 3 => 695u, 4 => 882u, 5 => 20084u, _ => music
                };
            if (Valid(music)) return music;
        }
        else if (battle != 0)
        {
            // A Feast of Lies names a track per phase; its own entry is the last one, against Ran'jit.
            named ??= questBattle == 191 ? "BGM_RANJIT_BATTLE" : null;
            foreach (var t in territories)
            {
                if (t.QuestBattle.RowId != questBattle) continue;
                foreach (var p in t.QuestBattle.Value.QuestBattleParams)
                {
                    if (p.ScriptValue <= 1) continue;
                    var key = p.ScriptInstruction.ToString();
                    if (!key.StartsWith("BGM_", StringComparison.Ordinal) ||
                        (!key.Contains("BATTLE", StringComparison.Ordinal) && key is not ("BGM_LASTHALF" or "BGM_LATTER_HALF")) ||
                        (named != null && key != named)) continue;
                    if (Valid(p.ScriptValue)) return p.ScriptValue;
                }
                var track = t.BGM.RowId;
                if (Valid(track)) return track;
                if (Valid(Field(track))) return Field(track);
                break;
            }
        }
        var field = Field(territory.BGM.RowId);
        if (Valid(field)) return field;
        return Valid(113) ? 113u : 0u; // BattleCommon 02 in towns and inns
    }
}
