using System;
using System.Collections.Generic;
using System.Linq;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;

namespace CombatSimulator.Recipes;

internal static class QuestProfiles
{
    private static CombatRecipeEnemyGroup GroupFor(QuestActor actor) => new()
    {
        Id = actor.BaseId, NameId = actor.NameId, Name = actor.Name, Count = 1,
        Source = actor.NameId == 0 ? NpcCatalogSource.ENpcBase : NpcCatalogSource.BNpcBase,
        Strength = actor.Boss ? EnemyTier.Boss : null,
        Placement = SpawnPlacement.Front
    };

    internal static void AppendTo(List<CombatRecipe> profiles)
    {
        var used = profiles.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var roster in QuestRosterMap.Profiles)
        {
            var duty = DutyBattle.Find(PreBattle.QuestBattleOf(roster.Battle));
            var label = "[CutScene] " + (duty == null ? "" : duty.Kind + " - ") + roster.Title;
            var name = label;
            for (int suffix = 2; !used.Add(name); suffix++) name = $"{label} ({suffix})";
            profiles.Add(new CombatRecipe
            {
                Quest = roster,
                Name = name,
                Description = (roster.Cut == 0 ? "Fight only" : duty == null ? $"Quest Battle {PreBattle.QuestBattleOf(roster.Battle)}" : duty.Type == DutyType.Carnivale ? $"{duty.Kind} stage {duty.Instance - 35000}" : $"{duty.Kind} boss battle {duty.Instance}") +
                    (roster.Cut == 0 ? ". " : $" / Scene {roster.Cut}. ") +
                    "Opponents: " + string.Join(", ", roster.Enemies.Select(a => a.Name)) +
                    (roster.Allies.Length == 0 ? ". Solo." : ". Allies: " + string.Join(", ", roster.Allies.Select(a => a.Name)) + "."),
                Enemies = roster.Enemies.Select(GroupFor).ToList(),
                Allies = roster.Allies.Select(GroupFor).ToList()
            });
        }
    }
}
