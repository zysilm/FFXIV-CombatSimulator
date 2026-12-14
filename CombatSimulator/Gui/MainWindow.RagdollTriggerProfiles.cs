// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Linq;
using System.Numerics;
using CombatSimulator.Animation;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;

namespace CombatSimulator.Gui;

public partial class MainWindow
{
    /// <summary>Ragdoll tab > Ragdoll Trigger Profiles (docs/RAGDOLL_TRIGGER_PROFILES.md).</summary>
    internal RagdollTriggerProfileController? TriggerProfiles { get; set; }

    private static readonly Vector4 TriggerProfileWarningColor = new(1f, 0.75f, 0.3f, 1f);
    private const double RagdollNowHintSeconds = 10;
    private const string TriggerProfileDeletePopup = "Delete profile##ragdollTriggerProfileDelete";

    // The profile the open Delete confirmation is about (captured when it opens).
    private RagdollTriggerProfile? triggerProfilePendingDelete;
    // Ragdoll Trigger > "Now" kept a delay: a hint points at Save / Update for a while.
    private DateTime ragdollNowKeptAt;

    /// <summary>Under the delay row of Ragdoll Trigger, after "Now" kept a delay.</summary>
    private void DrawRagdollNowKeptHint()
    {
        if (TriggerProfiles is not { Available: true } || (DateTime.UtcNow - ragdollNowKeptAt).TotalSeconds > RagdollNowHintSeconds)
            return;
        ImGui.TextDisabled($"Kept {config.RagdollActivationDelay:0.0} s. To keep it with this death animation: " +
                           "Save or Update in Ragdoll Trigger Profiles below.");
    }

    private void DrawRagdollTriggerProfilesSection()
    {
        var profiles = TriggerProfiles;
        if (profiles is not { Available: true } || !config.EnableRagdoll)
            return;
        if (!ImGui.CollapsingHeader("Ragdoll Trigger Profiles"))
            return;

        ImGui.Indent();
        profiles.RefreshNow();
        var active = profiles.Active;
        var now = profiles.Now;
        var changed = active != null && !profiles.MatchesNow(active);

        // What Save would keep, at a glance.
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 480f);
        ImGui.TextDisabled(RagdollProfileText.NowLine(now, config.RagdollTriggerMode, config.RagdollActivationDelay));
        ImGui.PopTextWrapPos();

        ImGui.SetNextItemWidth(360);
        const string noneLabel = "None (your Penumbra settings)";
        var preview = active == null ? noneLabel : changed ? $"{active.Name}  (changed)" : active.Name;
        if (ImGui.BeginCombo("Profile##ragdollTriggerProfile", preview, ImGuiComboFlags.HeightLarge))
        {
            // One line per item: the name is the profile's line ("Mod / Option · 13.8 s").
            if (ImGui.Selectable($"{noneLabel}##ragdollTriggerProfileNone", active == null) && active != null)
                profiles.Select(null);
            if (active == null) ImGui.SetItemDefaultFocus();
            foreach (var profile in profiles.Profiles.ToList())
            {
                if (ImGui.Selectable($"{profile.Name}##ragdollTriggerProfile{profile.Id}", profile == active))
                    profiles.Select(profile);
                if (profile == active) ImGui.SetItemDefaultFocus();
            }
            ImGui.EndCombo();
        }
        HelpMarker("A profile keeps your death animation (the Penumbra mod and option that supply it, or Vanilla)\n" +
                   "together with how the ragdoll starts (Ragdoll Trigger). Picking one switches to it at once.\n" +
                   "The mod is switched with Penumbra's temporary settings only: your own Penumbra settings are\n" +
                   "never changed. None, logging out or unloading the plugin gives them back.\n" +
                   "Your character is redrawn when the animation changes, never while it is down.");

        // A new profile, named after the animation and trigger; an identical one is not saved twice.
        var duplicate = profiles.Profiles.FirstOrDefault(profiles.MatchesNow);
        using (ImRaii.Disabled(now == null || duplicate != null))
        {
            if (ImGui.Button("Save##ragdollTriggerProfile", new Vector2(90, 0)))
                profiles.SaveNew();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(now == null ? "Your death animation cannot be read right now."
                : duplicate != null ? $"Already saved as '{duplicate.Name}'."
                : $"Save the death animation and the trigger above as a new profile ('{profiles.DefaultName()}').");

        ImGui.SameLine();
        using (ImRaii.Disabled(active == null || !changed || now == null))
        {
            using var highlight = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.2f, 0.45f, 0.75f, 1f), changed && now != null);
            if (ImGui.Button("Update##ragdollTriggerProfile", new Vector2(90, 0)) && active != null)
                profiles.Update(active);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(active == null ? "Choose a profile first."
                : !changed ? "The profile already matches the line above."
                : $"Overwrite '{active.Name}' with the line above.");

        ImGui.SameLine();
        using (ImRaii.Disabled(active == null))
        {
            using var red = PushDeleteButtonColors();
            if (ImGui.Button("Delete##ragdollTriggerProfileDelete", new Vector2(90, 0)) && active != null)
            {
                // The profile is fixed now, so changing the selection meanwhile cannot delete another one.
                triggerProfilePendingDelete = active;
                ImGui.OpenPopup(TriggerProfileDeletePopup);
            }
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(active == null ? "Choose a profile first."
                : "Delete this profile. If it is in use, your own Penumbra settings come back.");
        DrawTriggerProfileDeletePopup(profiles);

        if (profiles.RedrawPending)
            ImGui.TextDisabled("Set in Penumbra. Your character is redrawn as soon as it is up.");
        else if (profiles.Pending)
            ImGui.TextDisabled("Switching the death animation...");
        if (profiles.Warning is { } warning)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 480f);
            ImGui.TextColored(TriggerProfileWarningColor, warning);
            ImGui.PopTextWrapPos();
        }
        ImGui.Unindent();
    }

    /// <summary>The red of the event-map button (Plugin.QuestMaps).</summary>
    private static IDisposable PushDeleteButtonColors() =>
        ImRaii.PushColor(ImGuiCol.Button, new Vector4(.65f, .09f, .09f, 1))
            .Push(ImGuiCol.ButtonHovered, new Vector4(.83f, .14f, .14f, 1))
            .Push(ImGuiCol.ButtonActive, new Vector4(.52f, .06f, .06f, 1));

    private void DrawTriggerProfileDeletePopup(RagdollTriggerProfileController profiles)
    {
        var open = true;
        if (!ImGui.BeginPopupModal(TriggerProfileDeletePopup, ref open, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        var target = triggerProfilePendingDelete;
        if (target == null || !profiles.Profiles.Contains(target))
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        ImGui.TextUnformatted($"Delete profile '{target.Name}'?");
        using (PushDeleteButtonColors())
        {
            if (ImGui.Button("Delete##ragdollTriggerProfileDeleteConfirm"))
            {
                profiles.Delete(target);
                triggerProfilePendingDelete = null;
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel##ragdollTriggerProfileDeleteCancel"))
        {
            triggerProfilePendingDelete = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }
}
