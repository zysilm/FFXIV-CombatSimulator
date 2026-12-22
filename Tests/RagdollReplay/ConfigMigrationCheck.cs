// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using AdvancedRagdoll.Hosting;
using CombatSimulator;
using CombatSimulator.Animation.Hosting;
using Newtonsoft.Json;
using NpcCollisionMode = CombatSimulator.RagdollNpcCollisionMode;

namespace RagdollReplay;

/// <summary>
/// RagdollReplay --config-migration [saved config.json]
/// The "Death guidance" setting from a saved configuration: the plugin's real
/// Configuration, read the way Dalamud reads it, run through Initialize (no plugin interface: nothing is saved),
/// and handed to the library by the plugin's settings source. Lives here because this is the test project that
/// loads the built plugin. With a file (a saved configuration; only read), the same on that file.
/// </summary>
internal static class ConfigMigrationCheck
{
    // Dalamud's PluginConfigurations reads and writes a plugin's configuration with these.
    private static readonly JsonSerializerSettings DalamudSettings = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    // An existing install: its one-time ragdoll page reset (MigrateRagdollLegModelRebuild) has already run.
    private const string Head = "{ \"$type\": \"CombatSimulator.Configuration, CombatSimulator\", \"Version\": 1, \"RagdollLegModelRebuildMigrated20260816\": true";
    // The same install after 3.1.3.0's one-time move of a saved Fast (Auto) to Biomechanics.
    private const string After313 = Head + ", \"DeathGuidanceBiomechanicsMigrated20261222\": true";
    private const string OldObject = "\"GuidedCollapse\": { \"$type\": \"CombatSimulator.GuidedCollapseSettings, CombatSimulator\", \"Enabled\": ";

    public static int Run(string[] args)
    {
        var failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failures++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? " (" + detail + ")" : "")}");
        }

        var on = Load(Head + ", " + OldObject + "true } }");
        Check("saved Knee buckle on death = on -> Knee buckle", on.RagdollDeathGuidance == RagdollDeathGuidance.KneeBuckle, on.RagdollDeathGuidance.ToString());
        Check("the old key is gone after the migration", on.PrivateConfigFields?.ContainsKey("GuidedCollapse") != true);
        var resaved = JsonConvert.SerializeObject(on, Formatting.Indented, DalamudSettings);
        Check("saved again: no GuidedCollapse, the choice as a plain number",
            !resaved.Contains("GuidedCollapse", StringComparison.Ordinal) && resaved.Contains("\"RagdollDeathGuidance\": 1", StringComparison.Ordinal));
        Check("read again: still Knee buckle", Load(resaved).RagdollDeathGuidance == RagdollDeathGuidance.KneeBuckle);

        var off = Load(Head + ", " + OldObject + "false } }");
        // Off is Limp, which 3.1.3.0's one-time move (these old configurations have not had it) turns into Biomechanics.
        Check("saved Knee buckle on death = off -> Limp -> Biomechanics", off.RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics, off.RagdollDeathGuidance.ToString());
        Check("an old object without the switch -> Limp -> Biomechanics",
            Load(Head + ", \"GuidedCollapse\": { } }").RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics);
        var offAfter = Load(After313 + ", " + OldObject + "false } }");
        Check("saved Knee buckle on death = off, after 3.1.3.0 -> Limp", offAfter.RagdollDeathGuidance == RagdollDeathGuidance.Limp, offAfter.RagdollDeathGuidance.ToString());
        var newInstall = Load("{ \"$type\": \"CombatSimulator.Configuration, CombatSimulator\" }");
        Check("a new install -> Biomechanics", newInstall.RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics, newInstall.RagdollDeathGuidance.ToString());
        Check("a new install records the 3.1.3.0 move as done", newInstall.DeathGuidanceBiomechanicsMigrated20261222);
        Check("Fast is still saved as 5", (int)RagdollDeathGuidance.Fast == 5);
        // 3.1.3.0's one-time move: a saved Limp or Fast (Auto) becomes Biomechanics; picked again afterwards, it stays.
        foreach (var moved in new[] { RagdollDeathGuidance.Fast, RagdollDeathGuidance.Limp })
        {
            var old = Load(Head + $", \"RagdollDeathGuidance\": {(int)moved} }}");
            Check($"saved {moved} before 3.1.3.0 -> Biomechanics, once", old.RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics
                && old.DeathGuidanceBiomechanicsMigrated20261222, old.RagdollDeathGuidance.ToString());
            old.RagdollDeathGuidance = moved;
            var picked = Load(JsonConvert.SerializeObject(old, Formatting.Indented, DalamudSettings));
            Check($"{moved} picked after the move, saved and read again -> stays {moved}", picked.RagdollDeathGuidance == moved, picked.RagdollDeathGuidance.ToString());
            var after = Load(After313 + $", \"RagdollDeathGuidance\": {(int)moved} }}").RagdollDeathGuidance;
            Check($"saved {moved} after 3.1.3.0 -> stays {moved}", after == moved, after.ToString());
        }
        foreach (var keep in new[] { RagdollDeathGuidance.KneeBuckle, RagdollDeathGuidance.HoldLegs,
                     RagdollDeathGuidance.HoldPose, RagdollDeathGuidance.SlowSlump, RagdollDeathGuidance.Biomechanics })
        {
            var before = Load(Head + $", \"RagdollDeathGuidance\": {(int)keep} }}").RagdollDeathGuidance;
            var after = Load(After313 + $", \"RagdollDeathGuidance\": {(int)keep} }}").RagdollDeathGuidance;
            Check($"a saved choice is kept ({keep}), before and after the 3.1.3.0 move", before == keep && after == keep, $"{before}, {after}");
        }
        Check("a number that is no choice -> Limp", Load(After313 + ", \"RagdollDeathGuidance\": 99 }").RagdollDeathGuidance == RagdollDeathGuidance.Limp);
        Check("a number that is no choice, before 3.1.3.0 -> Limp -> Biomechanics", Load(Head + ", \"RagdollDeathGuidance\": 99 }").RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics);

        var reset = Load(After313 + ", \"RagdollDeathGuidance\": 5 }");
        reset.ResetRagdollPageDefaults();
        Check("Reset All to Defaults (Ragdoll tab) -> Biomechanics", reset.RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics);
        Check("Reset All to Defaults keeps the 3.1.3.0 move done", reset.DeathGuidanceBiomechanicsMigrated20261222);

        // What the library is handed: the profile, its own knee-buckle switch always off, and
        // the biomechanics switch and the anatomical ranges with the choice Biomechanics only.
        var expected = new (RagdollDeathGuidance Choice, RagdollTensionProfile Profile)[]
        {
            (RagdollDeathGuidance.Limp, RagdollTensionProfile.None), (RagdollDeathGuidance.KneeBuckle, RagdollTensionProfile.KneeBuckle),
            (RagdollDeathGuidance.HoldLegs, RagdollTensionProfile.HoldLegs), (RagdollDeathGuidance.HoldPose, RagdollTensionProfile.HoldPose),
            (RagdollDeathGuidance.SlowSlump, RagdollTensionProfile.SlowSlump), (RagdollDeathGuidance.Fast, RagdollTensionProfile.Auto),
            (RagdollDeathGuidance.Biomechanics, RagdollTensionProfile.None),
        };
        var config = Load(Head + " }");
        config.RagdollDeathGuidance = RagdollDeathGuidance.Limp; // the loop below starts from Limp
        var source = new ConfigRagdollSettings(config);
        var host = new HostSettings();
        source.Refresh(host);
        foreach (var (choice, profile) in expected)
        {
            config.RagdollDeathGuidance = choice;
            var changed = source.Refresh(host);
            var again = source.Refresh(host);
            Check($"{choice} reaches the library as {profile}",
                host.GuidedCollapse.TensionProfile == profile && !host.GuidedCollapse.Enabled
                && host.Biomechanics == (choice == RagdollDeathGuidance.Biomechanics)
                && host.RagdollAnatomicalRom == (choice == RagdollDeathGuidance.Biomechanics)
                && changed == (choice != RagdollDeathGuidance.Limp) && !again,
                $"profile {host.GuidedCollapse.TensionProfile}, Enabled {host.GuidedCollapse.Enabled}, changed {changed}, again {again}");
        }
        // A creature (the ragdoll says so): Biomechanics holds the pose, every other choice is the same as for a human.
        source.TargetIsCreature = () => true;
        foreach (var (choice, profile) in expected)
        {
            config.RagdollDeathGuidance = choice;
            source.Refresh(host);
            var want = choice == RagdollDeathGuidance.Biomechanics ? RagdollTensionProfile.HoldPose : profile;
            Check($"creature: {choice} reaches the library as {want}", host.GuidedCollapse.TensionProfile == want, host.GuidedCollapse.TensionProfile.ToString());
        }
        source.TargetIsCreature = null;
        config.RagdollDeathGuidance = RagdollDeathGuidance.Limp;
        config.RagdollAnatomicalRom = true;
        source.Refresh(host);
        Check("the hidden RagdollAnatomicalRom still works under another choice", host.RagdollAnatomicalRom && !host.GuidedCollapse.Enabled);
        Check("a saved choice is kept (Biomechanics)", Load(Head + ", \"RagdollDeathGuidance\": 7 }").RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics);
        var draft = Load(After313 + ", \"RagdollDeathGuidance\": 6 }");
        Check("the discarded draft choice (saved 6) -> Fast", draft.RagdollDeathGuidance == RagdollDeathGuidance.Fast, draft.RagdollDeathGuidance.ToString());
        var oldDraft = Load(Head + ", \"RagdollDeathGuidance\": 6 }");
        Check("the discarded draft choice (saved 6) before 3.1.3.0 -> Biomechanics", oldDraft.RagdollDeathGuidance == RagdollDeathGuidance.Biomechanics, oldDraft.RagdollDeathGuidance.ToString());
        Check("6 is no choice any more", !Enum.IsDefined((RagdollDeathGuidance)6) && (int)RagdollDeathGuidance.Biomechanics == 7);
        Check("the dropdown lists every choice once",
            RagdollDeathGuidances.DropdownOrder.Length == expected.Length && RagdollDeathGuidances.DropdownLabels.Length == expected.Length
            && RagdollDeathGuidances.DropdownHelp.Length == expected.Length
            && expected.All(e => RagdollDeathGuidances.DropdownOrder.Count(c => c == e.Choice) == 1));

        // Exact ground and weapon body-mesh collision: off for a new install and after a reset, a saved choice kept.
        var fresh = Load("{ \"$type\": \"CombatSimulator.Configuration, CombatSimulator\" }");
        Check("a new install -> exact ground off, weapon collision Simple",
            !fresh.RagdollExactGroundCollision && !fresh.WeaponBodyMeshContacts && !fresh.WeaponDropMeshCollision);
        var keptOn = Load(Head + ", \"RagdollExactGroundCollision\": true, \"WeaponBodyMeshContacts\": true }");
        Check("saved exact ground / body mesh on are kept", keptOn.RagdollExactGroundCollision && keptOn.WeaponBodyMeshContacts);
        keptOn.ResetRagdollPageDefaults();
        Check("Reset All to Defaults (Ragdoll tab) -> exact ground off, weapon collision Simple",
            !keptOn.RagdollExactGroundCollision && !keptOn.WeaponBodyMeshContacts);

        // NPC collision shape: the mesh-default migration only records its flag; the result for every flag state.
        NpcCollisionMode NpcMode(string flags, int mode)
            => Load(Head + flags + $", \"RagdollNpcCollisionMode\": {mode} }}").RagdollNpcCollisionMode;
        const string neither = "";
        const string meshOnly = ", \"NpcCollisionMeshDefaultMigrated\": true";
        const string both = ", \"NpcCollisionMeshDefaultMigrated\": true, \"NpcCollisionConvexHullDefaultMigrated20260716\": true";
        Check("a new install -> bone capsule", fresh.RagdollNpcCollisionMode == NpcCollisionMode.BoneCapsule);
        foreach (var mode in new[] { 0, 1, 2, 3 })
        {
            Check($"no NPC flags, saved {mode} -> bone capsule", NpcMode(neither, mode) == NpcCollisionMode.BoneCapsule);
            Check($"mesh flag only, saved {mode} -> bone capsule", NpcMode(meshOnly, mode) == NpcCollisionMode.BoneCapsule);
            var expectedMode = mode is 2 or 3 ? NpcCollisionMode.Mesh : NpcCollisionMode.BoneCapsule;
            Check($"both NPC flags, saved {mode} -> {expectedMode}", NpcMode(both, mode) == expectedMode);
        }

        // Enemy Control: the On death switch (EnemyControlControlKiller) and the Drag control switch (EnemyControlDragControl).
        // A development build of 2026-12-13 stored both as one number, EnemyControlOnDeath (0/1/2), and retired the switch.
        void EnemyControlCase(string name, string fields, bool killer, bool drag)
        {
            var c = Load(Head + fields + " }");
            Check(name, c.EnemyControlControlKiller == killer && c.EnemyControlDragControl == drag,
                $"killer {c.EnemyControlControlKiller}, drag {c.EnemyControlDragControl}");
        }
        EnemyControlCase("old switch true -> Control killer, no drag", ", \"EnemyControlControlKiller\": true", true, false);
        EnemyControlCase("old switch false -> Nothing, no drag", ", \"EnemyControlControlKiller\": false", false, false);
        EnemyControlCase("number 0 -> Nothing, no drag", ", \"EnemyControlOnDeath\": 0", false, false);
        EnemyControlCase("number 1 -> Control killer, no drag", ", \"EnemyControlOnDeath\": 1", true, false);
        EnemyControlCase("number 2 -> Nothing + Drag control", ", \"EnemyControlOnDeath\": 2", false, true);
        EnemyControlCase("number that is no choice -> Nothing, no drag", ", \"EnemyControlOnDeath\": 7", false, false);
        EnemyControlCase("both switches on are kept", ", \"EnemyControlControlKiller\": true, \"EnemyControlDragControl\": true", true, true);
        EnemyControlCase("Drag control alone is kept", ", \"EnemyControlDragControl\": true", false, true);
        Check("a new install -> Nothing, no drag", !fresh.EnemyControlControlKiller && !fresh.EnemyControlDragControl);
        var number = Load(Head + ", \"EnemyControlOnDeath\": 1 }");
        Check("the number's key is gone after the migration", number.PrivateConfigFields?.ContainsKey("EnemyControlOnDeath") != true);
        var numberResaved = JsonConvert.SerializeObject(number, Formatting.Indented, DalamudSettings);
        Check("saved again: the two switches, no number",
            !numberResaved.Contains("EnemyControlOnDeath", StringComparison.Ordinal) &&
            numberResaved.Contains("\"EnemyControlControlKiller\": true", StringComparison.Ordinal) &&
            numberResaved.Contains("\"EnemyControlDragControl\": false", StringComparison.Ordinal));
        var numberAgain = Load(numberResaved);
        Check("read again: Control killer, no drag", numberAgain.EnemyControlControlKiller && !numberAgain.EnemyControlDragControl);

        // Enemy skills' Area markers: "Game omens" (EnemyNativeOmenVfx, with "Outline over omen") removed 2026-12-13,
        // the whole "Area markers" choice (EnemyTelegraphRealShapes) 2026-12-18: drawn outlines are the only behaviour.
        // Every saved combination loads, its keys are purged and saved again without them.
        foreach (var (what, keys) in new[]
        {
            ("saved Game omens", ", \"EnemyTelegraphRealShapes\": true, \"EnemyNativeOmenVfx\": true, \"EnemyAreaOverlayWithOmen\": true"),
            ("saved Classic circles", ", \"EnemyTelegraphRealShapes\": false, \"EnemyNativeOmenVfx\": true"),
            ("saved Drawn outlines", ", \"EnemyTelegraphRealShapes\": true"),
        })
        {
            var markers = Load(Head + keys + " }");
            Check($"{what}: the area-marker keys are gone after loading",
                markers.PrivateConfigFields?.ContainsKey("EnemyTelegraphRealShapes") != true &&
                markers.PrivateConfigFields?.ContainsKey("EnemyNativeOmenVfx") != true &&
                markers.PrivateConfigFields?.ContainsKey("EnemyAreaOverlayWithOmen") != true);
            var markersResaved = JsonConvert.SerializeObject(markers, Formatting.Indented, DalamudSettings);
            Check($"{what}: saved again without them",
                !markersResaved.Contains("Omen", StringComparison.Ordinal) &&
                !markersResaved.Contains("EnemyTelegraphRealShapes", StringComparison.Ordinal));
        }

        var at = Array.IndexOf(args, "--config-migration");
        var file = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        if (file != null)
        {
            var text = File.ReadAllText(file);
            var had = Newtonsoft.Json.Linq.JObject.Parse(text)["GuidedCollapse"]?.ToString(Formatting.None) ?? "(absent)";
            var saved = Load(text);
            host = new HostSettings();
            new ConfigRagdollSettings(saved).Refresh(host);
            Console.WriteLine($"{Path.GetFileName(file)}: GuidedCollapse {had} -> RagdollDeathGuidance {saved.RagdollDeathGuidance}, " +
                              $"library profile {host.GuidedCollapse.TensionProfile}, Enabled {host.GuidedCollapse.Enabled}; " +
                              $"old key left: {saved.PrivateConfigFields?.ContainsKey("GuidedCollapse") == true}; " +
                              $"EnemyControlControlKiller {Newtonsoft.Json.Linq.JObject.Parse(text)["EnemyControlControlKiller"]?.ToString(Formatting.None) ?? "(absent)"} " +
                              $"-> Control killer {saved.EnemyControlControlKiller}, Drag control {saved.EnemyControlDragControl}");
        }

        Console.WriteLine(failures == 0 ? "== config migration: all passed" : $"== config migration: {failures} FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static Configuration Load(string json)
    {
        var config = (Configuration)JsonConvert.DeserializeObject<Dalamud.Configuration.IPluginConfiguration>(json, DalamudSettings)!;
        config.Initialize(null!);
        return config;
    }
}
