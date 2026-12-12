using System.Linq;
using CombatSimulator.Recipes;

namespace CombatSimulator.Gui;

public partial class MainWindow
{
    internal bool StartingQuestProfile { get; private set; }

    internal bool StartQuestBattle(uint battle, uint cut, bool checkOnly = false)
    {
        var profile = recipeBook.Recipes.FirstOrDefault(p => p.Quest is { } q && q.Battle == battle && q.Cut == cut);
        if (profile == null) return false;
        if (combatEngine.IsActive || npcSpawner.TotalCount > 0 || npcSelector.SelectedNpcs.Count > 0 ||
            companionManager.PendingCount > 0 || companionManager.Companions.Count > 0 ||
            profile.MapEnemies.Any(g => g.Enabled) || !profile.Enemies.Any(g => g.Count > 0)) return false;

        return checkOnly ? PassSafetyBarrier(null, true) && ValidateQuestRoster(profile) : StartRecipe(profile);
    }

    private bool ValidateQuestRoster(CombatRecipe profile)
    {
        if (profile.Allies.Count + profile.Enemies.Count > npcSpawner.MaxNpcs) return false;
        foreach (var group in profile.Enemies.Concat(profile.Allies))
        {
            var entry = ResolveRecipeEnemy(group);
            if (entry != null && entry.IsSpawnable && entry.Source == group.Source &&
                entry.Id == group.Id && entry.BNpcNameId == group.NameId) continue;
            log.Warning($"QuestBattle: missing exact actor {group.Name} ({group.Id}/{group.NameId})");
            chatGui.PrintError($"[CombatSim] Missing quest actor: {group.Name}.");
            return false;
        }
        return true;
    }
}
