// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Linq;
using AdvancedRagdoll.Attachment;
using CombatSimulator.Animation;
using CombatSimulator.Dev;
using Dalamud.Bindings.ImGui;

namespace CombatSimulator.Gui;

public partial class MainWindow
{
    public KoStripController? ArmorDetachment { get; set; }

    private static readonly string[] ArmorDetachmentTriggerLabels = { "Off", "On KO", "On ragdoll activated" };
    private static readonly string[] ArmorDetachmentLifetimeLabels =
        { "Stay until reset", "Fade after 2 s", "Fade after 10 s", "Fade after 30 s" };
    private static readonly float[] ArmorDetachmentLifetimeSeconds = { 0f, 2f, 10f, 30f };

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
                config.KoStripTopHolds = Configuration.AllTopHolds;
                config.KoStripLowerHolds = Configuration.AllLowerHolds;
                config.Save();
            }
            ImGui.SameLine();
            if (ImGui.Button("Untick all##armordetachholds"))
            {
                config.KoStripTopHolds = 0;
                config.KoStripLowerHolds = 0;
                config.Save();
            }
            HelpMarker("Checked parts stay on the body while the rest of the garment hangs loose.\n" +
                       "Nothing ticked: the whole garment comes off once Hold slip and Tearing have finished.");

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
                    ImGui.TextDisabled("Nothing ticked: the top comes off once Hold slip and Tearing have finished.");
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
                    ImGui.TextDisabled("Nothing ticked: the lower garment comes off once Hold slip and Tearing have finished.");
                ImGui.Spacing();
            }

            ArmorDetachmentCombo("Tearing##armordetach", new[] { "Off", "Top", "Lower", "Both" },
                () => (config.KoStripTearing ? 1 : 0) | (config.KoStripLowerTearing ? 2 : 0),
                v => { config.KoStripTearing = (v & 1) != 0; config.KoStripLowerTearing = (v & 2) != 0; });
            HelpMarker("Tears the garment open as it comes off. Applies to your next detachment.");
            var locations = new[] { "Front", "Back", "Left", "Right" };
            int mask = Math.Clamp(config.KoStripTearLocations, 1, 15);
            var preview = string.Join(" + ", locations.Where((_, i) => (mask & (1 << i)) != 0));
            ImGui.SetNextItemWidth(ArmorDetachmentItemWidth());
            if (ImGui.BeginCombo("Tear locations##armordetach", mask == 15 ? "All" : preview))
            {
                for (int i = 0; i < locations.Length; i++)
                {
                    int bit = 1 << i;
                    bool selected = (mask & bit) != 0;
                    ImGui.BeginDisabled(mask == bit);
                    if (ImGui.Checkbox(locations[i], ref selected))
                    {
                        mask ^= bit;
                        config.KoStripTearLocations = mask;
                        config.Save();
                    }
                    ImGui.EndDisabled();
                }
                ImGui.EndCombo();
            }
            HelpMarker("Select one preferred seam or several simultaneous seams. Left and right follow the character.\n" +
                       "One selection allows fallback. Multiple selections skip unavailable seams.");
            ArmorDetachmentCombo("Tear style##armordetach", new[] { "Jagged", "Straight" },
                () => config.KoStripStraightTear ? 1 : 0, v => config.KoStripStraightTear = v == 1);
            HelpMarker("Straight follows the nearest mesh edges without the added zigzag. Applies to the next detachment.");
            ArmorDetachmentCombo("Tear width##armordetach", GarmentRemesh.TearWidthLabels,
                () => config.KoStripTearWidth, v => config.KoStripTearWidth = v);
            HelpMarker("How far the two edges of a tear are pulled apart. Applies to the next detachment.");

            ArmorDetachmentCombo("Hold slip##armordetach", new[] { "Fixed", "Loose", "Slide and catch", "Slide off" },
                () => config.KoStripHoldSlip == 4 ? 3 : config.KoStripHoldSlip,
                v => config.KoStripHoldSlip = v == 3 ? 4 : v);
            HelpMarker("Loose and Slide and catch follow gravity.\n" +
                       "Slide off releases past the feet. With nothing ticked, Fixed does the same if nothing tears.\n" +
                       "Applies to the next detachment.");

        }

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

    // Choices for an HP line, as DrawDataContainer.EquipmentSlot values; None leaves the line unused.
    private static readonly int[] ArmorDetachmentHpSlots = { HitStripLines.NoSlot, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
    private static readonly string[] ArmorDetachmentHpSlotLabels =
    {
        "None", "Head", "Body", "Hands", "Legs", "Feet", "Earrings", "Necklace", "Bracelets", "Right ring", "Left ring",
    };

    private void DrawArmorDetachmentByHpSection()
    {
        if (!ImGui.CollapsingHeader("Armor Detachment: Activate by HP"))
            return;

        ArmorDetachmentHpLine(0, () => config.ArmorDetachSlotAt75, v => config.ArmorDetachSlotAt75 = v);
        ArmorDetachmentHpLine(1, () => config.ArmorDetachSlotAt50, v => config.ArmorDetachSlotAt50 = v);
        ArmorDetachmentHpLine(2, () => config.ArmorDetachSlotAt25, v => config.ArmorDetachSlotAt25 = v);
        HelpMarker("Your character only.\n" +
                   "When your HP drops through a line in a fight, that piece slides off with the armor physics.\n" +
                   "Several lines at once come off one by one. Each line works once per fight;\n" +
                   "starting a fight, Reset and a revive arm the lines again.\n" +
                   "Works on its own, even while \"Detach armor\" is Off. At KO the Armor Detachment\n" +
                   "settings above take over for the pieces still on.");
    }

    private void ArmorDetachmentHpLine(int line, Func<int> get, Action<int> set)
    {
        var index = Math.Max(0, Array.IndexOf(ArmorDetachmentHpSlots, get()));
        ImGui.SetNextItemWidth(ArmorDetachmentItemWidth());
        if (ImGui.Combo($"{HitStripLines.Percents[line]}% HP##armordetachhp{line}", ref index,
                ArmorDetachmentHpSlotLabels, ArmorDetachmentHpSlotLabels.Length))
        {
            set(ArmorDetachmentHpSlots[index]);
            config.Save();
        }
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
