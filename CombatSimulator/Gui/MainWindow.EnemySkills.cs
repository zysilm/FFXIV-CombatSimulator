// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using Dalamud.Bindings.ImGui;

namespace CombatSimulator.Gui;

// Enemy skills (what enemies use). Drawn inside the map enemies section right after the humanoid kit size.
// Their areas are always drawn in their real shape by the plugin (no option).
public partial class MainWindow
{
    private void DrawEnemySkillsSection()
    {
        // Collapsed by default: the map enemies header is already long, and these are set-and-forget.
        if (!ImGui.TreeNode("Enemy skills##enemySkillsSection"))
            return;
        try
        {
            DrawEnemySkillsContent();
        }
        finally
        {
            ImGui.TreePop();
        }
    }

    private void DrawEnemySkillsContent()
    {
        ImGui.TextDisabled("Apply to enemies added after a change");

        var maxMonster = config.EnemyMonsterRealSkills ? Math.Clamp(config.EnemyMaxMonsterSkills, 1, 6) : 0;
        ImGui.SetNextItemWidth(180f);
        if (ImGui.SliderInt("Monster skills", ref maxMonster, 0, 6))
        {
            config.EnemyMonsterRealSkills = maxMonster > 0;
            if (maxMonster > 0) config.EnemyMaxMonsterSkills = maxMonster;
            config.Save();
        }
        HelpMarker("Most real skills kept per monster (their own species' skills: area, cast, animation).\n" +
                   "Area skills are preferred, plus one single-target attack. 0 = monsters auto-attack only.");
    }
}
