// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using AdvancedRagdoll.Attachment;
using CombatSimulator.Dev;
using Dalamud.Bindings.ImGui;

namespace CombatSimulator.Gui;

public partial class MainWindow
{
    public KoStripController? ArmorDetachment { get; set; }

    private static readonly string[] ArmorDetachmentTriggerLabels = { "Off", "On KO", "On ragdoll activated" };
    private static readonly string[] ArmorDetachmentRemovedLabels = { "Fall physically", "Just vanish", "Break apart" };
    private static readonly string[] ArmorDetachmentLifetimeLabels =
        { "Stay until reset", "Fade after 2 s", "Fade after 10 s", "Fade after 30 s" };
    private static readonly float[] ArmorDetachmentLifetimeSeconds = { 0f, 2f, 10f, 30f };
    // Every part in the two "stays on at" tables, and nothing else.
    private const int AllTopHolds =
        GarmentTether.TopWaist | GarmentTether.TopBelly | GarmentTether.TopChest | GarmentTether.TopCollar |
        GarmentTether.TopLeftUpperArm | GarmentTether.TopLeftForearm |
        GarmentTether.TopRightUpperArm | GarmentTether.TopRightForearm;
    private const int AllLowerHolds =
        GarmentTether.LowerWaist | GarmentTether.LowerLeftThigh | GarmentTether.LowerLeftShin |
        GarmentTether.LowerRightThigh | GarmentTether.LowerRightShin;

    private void DrawArmorDetachmentEntrySection()
    {
        if (!ImGui.CollapsingHeader("Armor Detachment"))
            return;

        var trigger = Math.Clamp((int)config.KoStripTrigger, 0, ArmorDetachmentTriggerLabels.Length - 1);
        ImGui.SetNextItemWidth(ArmorDetachmentItemWidth());
        if (ImGui.Combo("Detach armor##armordetach", ref trigger, ArmorDetachmentTriggerLabels, ArmorDetachmentTriggerLabels.Length))
        {
            config.KoStripTrigger = (ArmorDetachmentTrigger)trigger;
            config.Save();
        }
        HelpMarker("Your character (allies and enemies: next section).\n" +
                   "On KO: every selected piece comes off the moment you are knocked out.\n" +
                   "On ragdoll activated: every selected piece comes off when the body goes limp\n" +
                   "(the ragdoll starts: Ragdoll Trigger > Ragdoll starts).");

        ArmorDetachmentCheckbox("Head", () => config.KoStripHead, v => config.KoStripHead = v);
        ImGui.SameLine();
        ArmorDetachmentCheckbox("Body", () => config.KoStripBody, v => config.KoStripBody = v);
        ImGui.SameLine();
        ArmorDetachmentCheckbox("Hands", () => config.KoStripHands, v => config.KoStripHands = v);
        ImGui.SameLine();
        ArmorDetachmentCheckbox("Legs", () => config.KoStripLegs, v => config.KoStripLegs = v);
        ImGui.SameLine();
        ArmorDetachmentCheckbox("Feet", () => config.KoStripFeet, v => config.KoStripFeet = v);
        ImGui.SameLine();
        ArmorDetachmentCheckbox("Accessories",
            () => config.KoStripEars || config.KoStripNeck || config.KoStripWrists || config.KoStripRFinger || config.KoStripLFinger,
            v => config.KoStripEars = config.KoStripNeck = config.KoStripWrists = config.KoStripRFinger = config.KoStripLFinger = v);

        var removed = !(config.KoStripPhysicsDrop || config.KoStripPhysicsDropClothing) ? 1
            : config.KoStripBreakApart ? 2 : 0;
        ImGui.SetNextItemWidth(ArmorDetachmentItemWidth());
        if (ImGui.Combo("Removed pieces##armordetach", ref removed, ArmorDetachmentRemovedLabels, ArmorDetachmentRemovedLabels.Length))
        {
            config.KoStripPhysicsDrop = config.KoStripPhysicsDropClothing = removed != 1;
            config.KoStripBreakApart = removed == 2;
            config.Save();
        }
        HelpMarker("Fall physically: each piece drops as its own object.\n" +
                   "Just vanish: pieces are hidden without spawning anything.\n" +
                   "Break apart: like Fall physically, but body and legs tear into several pieces\n" +
                   "(torso, sleeves, coat tails; waist, legs, skirt) that come off separately.\n" +
                   "Heavier on performance: every piece uses one more helper character; when too few\n" +
                   "are left, the garment falls in one piece instead.");

        ImGui.BeginDisabled(removed == 1);

        var lifetime = config.KoStripCloneAutoExpireEnabled
            ? Math.Max(1, Array.IndexOf(ArmorDetachmentLifetimeSeconds, config.KoStripCloneAutoExpireSeconds))
            : 0;
        ImGui.SetNextItemWidth(ArmorDetachmentItemWidth());
        if (ImGui.Combo("Dropped pieces##armordetach", ref lifetime, ArmorDetachmentLifetimeLabels, ArmorDetachmentLifetimeLabels.Length))
        {
            config.KoStripCloneAutoExpireEnabled = lifetime > 0;
            if (lifetime > 0) config.KoStripCloneAutoExpireSeconds = ArmorDetachmentLifetimeSeconds[lifetime];
            config.Save();
        }
        HelpMarker("Fading pieces out reduces the chance of one surviving into a zone change.");

        // Body / legs always come off half off, hanging on the body: the ticked parts stay on.
        if (config.KoStripBody || config.KoStripLegs)
        {
            if (ImGui.Button("Tick all##armordetachholds"))
            {
                config.KoStripTopHolds = AllTopHolds;
                config.KoStripLowerHolds = AllLowerHolds;
                config.Save();
            }
            ImGui.SameLine();
            if (ImGui.Button("Untick all##armordetachholds"))
            {
                config.KoStripTopHolds = 0;
                config.KoStripLowerHolds = 0;
                config.Save();
            }
            HelpMarker("Body and legs come off half off, hanging on the body: the parts ticked below stay on the\n" +
                       "body; the rest is pulled off, folds, lies flat and swings with the body.\n" +
                       "Nothing ticked: the garment slides straight off.\n" +
                       "With Break apart, only the torso / waist piece can stay hanging; sleeves, legs,\n" +
                       "coat tails and skirt panels always tear off and fall.");

            if (config.KoStripBody)
            {
                ImGui.TextUnformatted("Top stays on at");
                HelpMarker("Tick every part of the top that should stay on the body. Everything else comes off and\n" +
                           "hangs from the ticked parts. More holds keep it from drooping; left and right are the\n" +
                           "character's own. Applies to the next detachment.");
                if (ImGui.BeginTable("##armordetachtophold", 3, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchSame))
                {
                    ImGui.TableSetupColumn("Left arm");
                    ImGui.TableSetupColumn("Body");
                    ImGui.TableSetupColumn("Right arm");
                    ImGui.TableHeadersRow();
                    ArmorDetachmentHoldRow(true, ("Upper arm", GarmentTether.TopLeftUpperArm), ("Collar", GarmentTether.TopCollar), ("Upper arm", GarmentTether.TopRightUpperArm));
                    ArmorDetachmentHoldRow(true, ("Forearm", GarmentTether.TopLeftForearm), ("Chest", GarmentTether.TopChest), ("Forearm", GarmentTether.TopRightForearm));
                    ArmorDetachmentHoldRow(true, null, ("Belly", GarmentTether.TopBelly), null);
                    ArmorDetachmentHoldRow(true, null, ("Waist", GarmentTether.TopWaist), null);
                    ImGui.EndTable();
                }
                if (config.KoStripTopHolds == 0)
                    ImGui.TextDisabled("Nothing ticked: the top slides straight off.");
                ImGui.Spacing();
            }

            if (config.KoStripLegs)
            {
                ImGui.TextUnformatted("Trousers / skirt stay on at");
                HelpMarker("Tick every part of the lower garment that should stay on the body.\nApplies to the next detachment.");
                if (ImGui.BeginTable("##armordetachlowerhold", 3, ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchSame))
                {
                    ImGui.TableSetupColumn("Left leg");
                    ImGui.TableSetupColumn("Body");
                    ImGui.TableSetupColumn("Right leg");
                    ImGui.TableHeadersRow();
                    ArmorDetachmentHoldRow(false, ("Thigh", GarmentTether.LowerLeftThigh), ("Waist", GarmentTether.LowerWaist), ("Thigh", GarmentTether.LowerRightThigh));
                    ArmorDetachmentHoldRow(false, ("Shin", GarmentTether.LowerLeftShin), null, ("Shin", GarmentTether.LowerRightShin));
                    ImGui.EndTable();
                }
                if (config.KoStripLowerHolds == 0)
                    ImGui.TextDisabled("Nothing ticked: the lower garment slides straight off.");
                ImGui.Spacing();
            }

            ArmorDetachmentCombo("Pull##armordetach", GarmentTether.PullLabels,
                () => config.KoStripHangPull, v => config.KoStripHangPull = v);
            HelpMarker("How hard the loose part is pulled down and away from the body when it comes off.\n" +
                       "Applies to the next detachment.");

            ArmorDetachmentCombo("Hold slip##armordetach", new[] { "Fixed", "Loose", "Slide and catch" },
                () => config.KoStripHoldSlip, v => config.KoStripHoldSlip = v);
            HelpMarker("Tick at least one hold. Loose allows a short slip. Slide and catch lets the selected parts\n" +
                       "slide farther along the body or limb before catching. Gravity and Pull drive the slide.\n" +
                       "Applies to the next detachment.");

        }

        ImGui.EndDisabled();

        if (ImGui.Button("Detach Now##armordetach"))
        {
            var player = CombatSimulator.Core.Services.ObjectTable.LocalPlayer;
            if (player != null) ArmorDetachment?.StripNow(player.Address);
        }
        HelpMarker("Detach the selected pieces from your character right now.");
        ImGui.SameLine();
        if (ImGui.Button("Reset to Defaults##armordetach"))
            config.ResetArmorDetachmentDefaults();
    }

    private void DrawArmorDetachmentOthersSection()
    {
        if (!ImGui.CollapsingHeader("Armor Detachment: Allies and Enemies"))
            return;

        const string tooltip = "Uses the Armor Detachment settings above (trigger, pieces, how they come off).\n" +
                               "Does nothing while \"Detach armor\" is Off.\n" +
                               "Humanoids wearing equipment only.";
        ArmorDetachmentCheckbox("Allies", () => config.KoStripAllies, v => config.KoStripAllies = v);
        HelpMarker(tooltip);
        ArmorDetachmentCheckbox("Enemies", () => config.KoStripEnemies, v => config.KoStripEnemies = v);
        HelpMarker(tooltip);

        if (config.KoStripAllies || config.KoStripEnemies)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, new System.Numerics.Vector4(1f, 0.75f, 0.2f, 1f));
            ImGui.TextWrapped("Each dropped piece is its own physics body: many at once can cost frames in big battles.");
            ImGui.PopStyleColor();
        }
    }

    // Wide enough for the longest option at any window size, without swallowing the label.
    private static float ArmorDetachmentItemWidth()
        => Math.Clamp(ImGui.GetContentRegionAvail().X * 0.6f, 220f, 380f);

    private void ArmorDetachmentHoldRow(bool top, params (string Label, int Bit)?[] cells)
    {
        ImGui.TableNextRow();
        for (var column = 0; column < cells.Length; column++)
        {
            ImGui.TableNextColumn();
            if (cells[column] is not { } cell) continue;
            var holds = top ? config.KoStripTopHolds : config.KoStripLowerHolds;
            var held = (holds & cell.Bit) != 0;
            if (!ImGui.Checkbox($"{cell.Label}##armordetachhold{(top ? "t" : "l")}{cell.Bit}", ref held)) continue;
            holds = held ? holds | cell.Bit : holds & ~cell.Bit;
            if (top) config.KoStripTopHolds = holds; else config.KoStripLowerHolds = holds;
            config.Save();
        }
    }

    private void ArmorDetachmentCombo(string label, string[] items, Func<int> get, Action<int> set)
    {
        var v = Math.Clamp(get(), 0, items.Length - 1);
        ImGui.SetNextItemWidth(ArmorDetachmentItemWidth());
        if (ImGui.Combo(label, ref v, items, items.Length))
        {
            set(v);
            config.Save();
        }
    }

    private void ArmorDetachmentCheckbox(string label, Func<bool> get, Action<bool> set)
    {
        var v = get();
        if (ImGui.Checkbox($"{label}##armordetach", ref v))
        {
            set(v);
            config.Save();
        }
    }
}
