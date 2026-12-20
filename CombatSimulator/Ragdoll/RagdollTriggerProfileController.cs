// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CombatSimulator.Core;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace CombatSimulator.Animation;

/// <summary>
/// Ragdoll tab > Ragdoll Trigger Profiles (docs/RAGDOLL_TRIGGER_PROFILES.md): saved pairs of "the death animation
/// mod and option the player uses" + "when the ragdoll starts". Choosing one sets the trigger in the configuration
/// and switches the death animation through Penumbra temporary mod settings on the player's collection
/// (<see cref="DeathModProfileApplier"/>); the user's own Penumbra settings are never written. The temporary
/// settings go on None, on logout and when the plugin unloads; the chosen profile is put back on the next login
/// or load. Changes and the redraw wait until nothing reads the player's body.
/// </summary>
internal sealed unsafe class RagdollTriggerProfileController : IDisposable
{
    private const float AvailabilityCheckSeconds = 3f;
    private const float NowRefreshSeconds = 2f;

    private readonly IRagdollTriggerProfileSettings config;
    private readonly DismembermentController dismemberment;
    private readonly Dev.KoStripController koStrip;
    private readonly CombatEngine combatEngine;
    private readonly IPluginLog log;
    private readonly PenumbraDeathMods penumbra;
    private readonly DeathModProfileApplier applier;

    private float availabilityWait;
    private float nowWait;
    private bool reapplyActive = true;
    private DeathAnimationNow? now;
    private string? nowError;
    private (string Key, DateTime Written, IReadOnlyList<ModOptionFiles> Options)? modFilesCache;

    public RagdollTriggerProfileController(IRagdollTriggerProfileSettings config, DismembermentController dismemberment,
        Dev.KoStripController koStrip, CombatEngine combatEngine, IPluginLog log)
    {
        this.config = config;
        this.dismemberment = dismemberment;
        this.koStrip = koStrip;
        this.combatEngine = combatEngine;
        this.log = log;
        RagdollProfileText.TriggerLabels = AdvancedRagdoll.RagdollTrigger.Labels;
        penumbra = new PenumbraDeathMods();
        applier = new DeathModProfileApplier(penumbra, message => log.Info(message));
        // Names are generated from the settings: older ones (another format) become the current line.
        if (RagdollProfileText.Rename(Profiles)) config.Save();
    }

    /// <summary>Penumbra is loaded (checked every few seconds): the header shows only then.</summary>
    public bool Available { get; private set; }

    public List<RagdollTriggerProfile> Profiles => config.RagdollTriggerProfiles;

    public RagdollTriggerProfile? Active =>
        config.ActiveRagdollTriggerProfile.Length == 0 ? null
            : Profiles.FirstOrDefault(p => p.Id == config.ActiveRagdollTriggerProfile);

    /// <summary>The death animation the player gets now (refreshed every few seconds while the header is open).</summary>
    public DeathAnimationNow? Now => now;

    /// <summary>A change waits for a safe moment or for Penumbra.</summary>
    public bool Pending => applier.Pending;

    /// <summary>The profile's settings are in place; the player's redraw waits until nothing reads the body.</summary>
    public bool RedrawPending => applier.RedrawPending;

    /// <summary>Why the chosen profile's animation is not in place (missing mod, another mod wins), or null.</summary>
    public string? Warning => applier.Warning ?? nowError;

    /// <summary>The header is drawn: keep <see cref="Now"/> fresh.</summary>
    public void RefreshNow(bool force = false)
    {
        if (!force && nowWait > 0f) return;
        nowWait = NowRefreshSeconds;
        now = ReadNow();
    }

    public void Tick(float deltaTime)
    {
        nowWait -= deltaTime;
        availabilityWait -= deltaTime;
        if (availabilityWait <= 0f)
        {
            availabilityWait = AvailabilityCheckSeconds;
            var available = PenumbraDeathMods.Loaded();
            if (available != Available)
            {
                Available = available;
                log.Info($"TriggerProfiles: Penumbra {(available ? "available" : "not available")}");
                if (!available)
                {
                    // Its temporary settings went with it; the chosen profile comes back with it.
                    applier.Forget();
                    reapplyActive = true;
                    now = null;
                }
            }
        }
        if (!Available || Services.ObjectTable.LocalPlayer == null) return;

        if (reapplyActive && Active is { } active && DeathPath() is { } path)
        {
            reapplyActive = false;
            if (active.Animation != DeathAnimationKind.Other)
            {
                log.Info($"TriggerProfiles: putting back '{active.Name}'");
                applier.Request(DeathModTarget.From(active), path);
            }
        }
        else if (reapplyActive && Active == null)
            reapplyActive = false;

        var wasPending = applier.Pending;
        applier.Tick(deltaTime, IsSafe());
        if (wasPending && !applier.Pending)
            RefreshNow(force: true);
    }

    /// <summary>Choose a profile (null: None). A profile sets the trigger at once; the animation follows when safe.</summary>
    public void Select(RagdollTriggerProfile? profile)
    {
        config.ActiveRagdollTriggerProfile = profile?.Id ?? "";
        if (profile != null)
        {
            config.RagdollTriggerMode = profile.TriggerMode;
            config.RagdollActivationDelay = Math.Clamp(profile.ActivationDelay, 0f, AdvancedRagdoll.RagdollTrigger.MaximumWait);
        }
        config.Save();
        reapplyActive = false;
        var path = DeathPath();
        log.Info($"TriggerProfiles: chose {(profile == null ? "None" : $"'{profile.Name}'")}");
        if (path == null) { reapplyActive = profile != null; return; }
        applier.Request(profile is { Animation: not DeathAnimationKind.Other } ? DeathModTarget.From(profile) : null, path);
        // The temporary setting goes in now (visible in Penumbra at once); only the redraw waits for a safe moment.
        applier.Tick(0f, IsSafe());
    }

    /// <summary>The name Save gives: the generated one, numbered when already taken.</summary>
    public string DefaultName() =>
        RagdollProfileText.DefaultName(now, config.RagdollTriggerMode, config.RagdollActivationDelay, Profiles.Select(p => p.Name));

    /// <summary>A new profile from the current state, chosen (nothing to switch: it is what the player has).</summary>
    public RagdollTriggerProfile SaveNew()
    {
        // The snapshot the "Now" line shows (read only if there is none yet): what the user sees is what is saved.
        if (now == null) RefreshNow(force: true);
        var profile = new RagdollTriggerProfile { Name = DefaultName() };
        Capture(profile);
        Profiles.Add(profile);
        config.ActiveRagdollTriggerProfile = profile.Id;
        config.Save();
        log.Info($"TriggerProfiles: saved '{profile.Name}'");
        return profile;
    }

    /// <summary>Overwrites <paramref name="profile"/> with the current state; its name follows (names are the line).</summary>
    public void Update(RagdollTriggerProfile profile)
    {
        if (now == null) RefreshNow(force: true);
        Capture(profile);
        RagdollProfileText.Rename(Profiles);
        config.Save();
        log.Info($"TriggerProfiles: updated '{profile.Name}'");
    }

    /// <summary>Deletes a profile; deleting the one in use gives the user's own Penumbra settings back.</summary>
    public void Delete(RagdollTriggerProfile profile)
    {
        var wasActive = Active == profile;
        Profiles.Remove(profile);
        log.Info($"TriggerProfiles: deleted '{profile.Name}'");
        if (wasActive) Select(null);
        else config.Save();
    }

    /// <summary>The profile matches the current animation and trigger (Update would change nothing).</summary>
    public bool MatchesNow(RagdollTriggerProfile profile) =>
        RagdollProfileText.SameAs(profile, now, config.RagdollTriggerMode, config.RagdollActivationDelay);

    private void Capture(RagdollTriggerProfile profile)
    {
        var current = now ?? DeathAnimationNow.Vanilla(DeathPath() ?? "");
        profile.Animation = current.Kind;
        profile.ModDirectory = current.ModDirectory;
        profile.ModName = current.ModName;
        profile.ModOptions = RagdollProfileText.ToStored(current.Options);
        profile.GamePath = current.GamePath;
        profile.TriggerMode = config.RagdollTriggerMode;
        profile.ActivationDelay = MathF.Round(config.RagdollActivationDelay, 1);
    }

    /// <summary>Logout: our settings go (the next character may use another collection); the profile comes back at login.</summary>
    public void OnLoggedOut()
    {
        if (applier.AppliedCount > 0) log.Info("TriggerProfiles: temporary settings removed for logout");
        applier.RemoveAll();
        reapplyActive = true;
        now = null;
    }

    public void Dispose()
    {
        if (Available) applier.RemoveAll();
    }

    private bool IsSafe()
    {
        if (!AreaChange.WorldSafeForNativeWrites) return false;
        var player = Services.ObjectTable.LocalPlayer;
        if (player == null) return false;
        var address = player.Address;
        if (((GameObject*)address)->DrawObject == null) return false;
        if (combatEngine.State.IsActive && !combatEngine.State.PlayerState.IsAlive) return false;
        if (dismemberment.RagdollFor?.Invoke(address) != null) return false;
        if (koStrip.HasWork) return false;
        return !dismemberment.HasPiecesReadingFrom(address);
    }

    /// <summary>The game path of the player's death animation (<see cref="DeathAnimationPath.Resident"/>: every race
    /// loads c0101's), or null without a player.</summary>
    private static string? DeathPath() => Services.ObjectTable.LocalPlayer == null ? null : DeathAnimationPath.Resident;

    private DeathAnimationNow? ReadNow()
    {
        nowError = null;
        if (!Available) return null;
        var path = DeathPath();
        if (path == null) return null;
        try
        {
            return DeathAnimationReader.Read(penumbra, path, ModFiles, applier.AppliedOptions);
        }
        catch (Exception ex)
        {
            nowError = "Penumbra did not answer.";
            log.Warning($"TriggerProfiles: reading the death animation failed ({ex.GetType().Name}: {ex.Message})");
            return null;
        }
    }

    /// <summary>The mod's options with files, read from its folder (cached until meta.json changes).</summary>
    private IReadOnlyList<ModOptionFiles> ModFiles(string directory)
    {
        var folder = Path.Combine(penumbra.ModRoot(), directory);
        var meta = Path.Combine(folder, "meta.json");
        var written = File.Exists(meta) ? File.GetLastWriteTimeUtc(meta) : DateTime.MinValue;
        if (modFilesCache is { } cached && cached.Key == folder && cached.Written == written) return cached.Options;
        var files = new List<(string, string)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                if (PenumbraModFiles.IsOptionFile(name)) files.Add((name, File.ReadAllText(file)));
            }
        }
        catch (Exception ex)
        {
            log.Warning($"TriggerProfiles: cannot read the files of mod '{directory}' ({ex.Message})");
        }
        var options = PenumbraModFiles.Parse(files);
        modFilesCache = (folder, written, options);
        return options;
    }
}

/// <summary>Penumbra's IPC for the profiles (object index 0: the local player).</summary>
internal sealed class PenumbraDeathMods : IDeathModPenumbra
{
    private const string Source = "CombatSimulator";
    // The lock on our temporary settings; different from the armour necklace sync's key, so neither removes the other's.
    private const int LockKey = 0x4353_5250;

    public static bool Loaded() => Services.PluginInterface.InstalledPlugins.Any(p =>
        p.IsLoaded && string.Equals(p.InternalName, "Penumbra", StringComparison.OrdinalIgnoreCase));

    public string ModRoot() =>
        Services.PluginInterface.GetIpcSubscriber<string>("Penumbra.GetModDirectory").InvokeFunc();

    public Guid PlayerCollection() =>
        Services.PluginInterface.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5")
            .InvokeFunc(0).Item3.Item1;

    public string Resolve(string gamePath) =>
        Services.PluginInterface.GetIpcSubscriber<string, int, string>("Penumbra.ResolveGameObjectPath").InvokeFunc(gamePath, 0);

    public IReadOnlyDictionary<string, string> Mods() =>
        Services.PluginInterface.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList").InvokeFunc();

    public ModSettingsView? Settings(Guid collection, string directory, string name)
    {
        var result = Services.PluginInterface.GetIpcSubscriber<Guid, string, string, bool,
                (int, (bool, int, Dictionary<string, List<string>>, bool)?)>("Penumbra.GetCurrentModSettings.V5")
            .InvokeFunc(collection, directory, name, false);
        if (result.Item1 != 0 || result.Item2 is not { } settings) return null;
        return new ModSettingsView(settings.Item1, settings.Item2, RagdollProfileText.AsReadOnly(settings.Item3));
    }

    public IReadOnlyDictionary<string, string[]>? AvailableOptions(string directory, string name)
    {
        var groups = Services.PluginInterface.GetIpcSubscriber<string, string,
            IReadOnlyDictionary<string, (string[], int)>?>("Penumbra.GetAvailableModSettings.V5").InvokeFunc(directory, name);
        return groups?.ToDictionary(kv => kv.Key, kv => kv.Value.Item1, StringComparer.Ordinal);
    }

    public int SetTemporary(Guid collection, string directory, string name, bool enabled, int priority,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options) =>
        Services.PluginInterface.GetIpcSubscriber<Guid, string, string, (bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>),
                string, int, int>("Penumbra.SetTemporaryModSettings.V5")
            .InvokeFunc(collection, directory, name, (false, enabled, priority, options), Source, LockKey);

    public int RemoveTemporary(Guid collection, string directory, string name) =>
        Services.PluginInterface.GetIpcSubscriber<Guid, string, string, int, int>("Penumbra.RemoveTemporaryModSettings.V5")
            .InvokeFunc(collection, directory, name, LockKey);

    public void RedrawPlayer() =>
        Services.PluginInterface.GetIpcSubscriber<int, int, object>("Penumbra.RedrawObject.V5").InvokeAction(0, 0);
}
