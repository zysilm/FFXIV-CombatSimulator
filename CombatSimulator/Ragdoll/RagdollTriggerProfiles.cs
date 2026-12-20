// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace CombatSimulator.Animation;

// Ragdoll tab > Ragdoll Trigger Profiles (docs/RAGDOLL_TRIGGER_PROFILES.md). Game-free: the saved profile, its
// texts, reading a Penumbra mod's option files, and the order in which Penumbra's temporary mod settings are set
// and removed (through IDeathModPenumbra, faked in Tests/RagdollTriggerProfiles).

/// <summary>Where the player's death animation comes from.</summary>
public enum DeathAnimationKind
{
    /// <summary>The game's own file: no mod replaces it.</summary>
    Vanilla = 0,
    /// <summary>A Penumbra mod (and the options of it that pick the file).</summary>
    Mod = 1,
    /// <summary>Replaced by something that is not an installed mod (another plugin's temporary mod, a swap).</summary>
    Other = 2,
}

/// <summary>A saved death animation + ragdoll trigger (configuration: <c>RagdollTriggerProfiles</c>).</summary>
public sealed class RagdollTriggerProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public DeathAnimationKind Animation { get; set; }
    /// <summary>The mod's folder name under Penumbra's mod directory (Penumbra's mod identifier).</summary>
    public string ModDirectory { get; set; } = "";
    public string ModName { get; set; } = "";
    /// <summary>The option groups of the mod that pick the file, and the options chosen in each.</summary>
    public Dictionary<string, List<string>> ModOptions { get; set; } = new();
    /// <summary>The death animation's game path when saved (the race's own).</summary>
    public string GamePath { get; set; } = "";
    public int TriggerMode { get; set; }
    public float ActivationDelay { get; set; } = 1f;
}

/// <summary>The death animation the player gets right now (what Save would keep).</summary>
public sealed record DeathAnimationNow(
    DeathAnimationKind Kind,
    string ModDirectory,
    string ModName,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Options,
    string GamePath,
    string ResolvedFile)
{
    public static DeathAnimationNow Vanilla(string gamePath) =>
        new(DeathAnimationKind.Vanilla, "", "", RagdollProfileText.NoOptions, gamePath, gamePath);
}

/// <summary>The texts of the profiles UI and the default name of a new profile.</summary>
public static class RagdollProfileText
{
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoOptions =
        new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The Ragdoll Trigger labels in the library's RagdollTriggerMode order (0 = fixed delay). The plugin sets
    /// the library's own list (RagdollTriggerProfileController); this copy is for the tests, which cannot see it.</summary>
    public static string[] TriggerLabels { get; set; } =
    {
        "After a fixed delay", "One frame before the death animation ends", "At 90% of the death animation",
        "When the body falls fastest", "When the body has landed", "When the body has stopped moving",
    };

    private const int FixedDelayMode = 0;

    /// <summary>A saved mode as a valid index of <see cref="TriggerLabels"/>.</summary>
    public static int ClampMode(int mode) => Math.Clamp(mode, 0, TriggerLabels.Length - 1);

    // Short forms of the labels, in the same order (a fixed delay is said as its seconds).
    private static readonly string[] ShortTriggers =
    {
        "", "Animation end", "90% of animation", "Falls fastest", "Landed", "Stopped moving",
    };

    public const int MaxNameCore = 60;

    /// <summary>"Vanilla", "Mod / Option", "Mod" (the mod's own files), or "Replaced outside your mods".</summary>
    public static string Animation(DeathAnimationKind kind, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>> options)
    {
        switch (kind)
        {
            case DeathAnimationKind.Vanilla: return "Vanilla";
            case DeathAnimationKind.Other: return "Replaced outside your mods";
        }
        var chosen = OptionNames(options);
        return chosen.Count == 0 ? modName : $"{modName} / {string.Join(", ", chosen)}";
    }

    public static string Animation(RagdollTriggerProfile profile) =>
        Animation(profile.Animation, profile.ModName, AsReadOnly(profile.ModOptions));

    public static string Animation(DeathAnimationNow now) => Animation(now.Kind, now.ModName, now.Options);

    /// <summary>The trigger as the Ragdoll Trigger header says it ("After a fixed delay 1.3 s").</summary>
    public static string Trigger(int mode, float delay)
    {
        var clamped = ClampMode(mode);
        return clamped == FixedDelayMode
            ? $"After a fixed delay {Seconds(delay)}"
            : TriggerLabels[clamped];
    }

    /// <summary>The trigger in a few words ("13.8 s" for a fixed delay, "Landed").</summary>
    public static string ShortTrigger(int mode, float delay)
    {
        var clamped = ClampMode(mode);
        if (clamped == FixedDelayMode) return Seconds(delay);
        return clamped < ShortTriggers.Length ? ShortTriggers[clamped] : TriggerLabels[clamped];
    }

    /// <summary>The one line of a profile: "Mod / Option · 13.8 s", "Vanilla · Landed" (the animation part shortened
    /// past <see cref="MaxNameCore"/>). A profile's name is this line (numbered when taken).</summary>
    public static string Line(DeathAnimationKind kind, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>> options,
        int mode, float delay)
    {
        var animation = Animation(kind, modName, options).Trim();
        if (animation.Length == 0) animation = "Death animation";
        if (animation.Length > MaxNameCore) animation = animation[..(MaxNameCore - 1)].TrimEnd() + "…";
        return $"{animation} · {ShortTrigger(mode, delay)}";
    }

    /// <summary>A profile's line as its settings say it.</summary>
    public static string Summary(RagdollTriggerProfile profile) =>
        Line(profile.Animation, profile.ModName, AsReadOnly(profile.ModOptions), profile.TriggerMode, profile.ActivationDelay);

    /// <summary>"Now: …" line: what Save would keep.</summary>
    public static string NowLine(DeathAnimationNow? now, int mode, float delay) =>
        $"Now: {(now == null ? "death animation unknown" : Animation(now))} · {Trigger(mode, delay)}";

    /// <summary>A new profile's name: its line (unknown animation: Vanilla), unique among <paramref name="taken"/>
    /// (a number is added).</summary>
    public static string DefaultName(DeathAnimationNow? now, int mode, float delay, IEnumerable<string> taken) =>
        UniqueName(now == null
            ? Line(DeathAnimationKind.Vanilla, "", NoOptions, mode, delay)
            : Line(now.Kind, now.ModName, now.Options, mode, delay), taken);

    /// <summary>Gives every profile the name its settings make (older names, or a name Update left behind), in list
    /// order, numbered when taken. True when a name changed.</summary>
    public static bool Rename(IEnumerable<RagdollTriggerProfile> profiles)
    {
        var taken = new List<string>();
        var changed = false;
        foreach (var profile in profiles)
        {
            var name = UniqueName(Summary(profile), taken);
            if (profile.Name != name)
            {
                profile.Name = name;
                changed = true;
            }
            taken.Add(name);
        }
        return changed;
    }

    /// <summary><paramref name="name"/> (trimmed), or with " (2)", " (3)"… when another profile has it already.</summary>
    private static string UniqueName(string name, IEnumerable<string> taken)
    {
        name = name.Trim();
        var used = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        for (var i = 2; ; i++)
        {
            var numbered = $"{name} ({i})";
            if (!used.Contains(numbered)) return numbered;
        }
    }

    /// <summary>True when <paramref name="profile"/> holds the same animation and trigger as now.</summary>
    public static bool SameAs(RagdollTriggerProfile profile, DeathAnimationNow? now, int mode, float delay)
    {
        if (ClampMode(profile.TriggerMode) != ClampMode(mode)) return false;
        if (ClampMode(mode) == FixedDelayMode &&
            MathF.Abs(profile.ActivationDelay - delay) > 0.049f) return false;
        if (now == null) return false;
        if (profile.Animation != now.Kind) return false;
        if (now.Kind != DeathAnimationKind.Mod) return true;
        return string.Equals(profile.ModDirectory, now.ModDirectory, StringComparison.OrdinalIgnoreCase) &&
               SameOptions(AsReadOnly(profile.ModOptions), now.Options);
    }

    public static bool SameOptions(IReadOnlyDictionary<string, IReadOnlyList<string>> a, IReadOnlyDictionary<string, IReadOnlyList<string>> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (group, chosen) in a)
        {
            if (!b.TryGetValue(group, out var other)) return false;
            if (!new HashSet<string>(chosen, StringComparer.Ordinal).SetEquals(other)) return false;
        }
        return true;
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> AsReadOnly(Dictionary<string, List<string>>? options)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (options == null) return result;
        foreach (var (group, chosen) in options) result[group] = chosen;
        return result;
    }

    public static Dictionary<string, List<string>> ToStored(IReadOnlyDictionary<string, IReadOnlyList<string>> options)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (group, chosen) in options) result[group] = chosen.ToList();
        return result;
    }

    private static List<string> OptionNames(IReadOnlyDictionary<string, IReadOnlyList<string>> options) =>
        options.OrderBy(kv => kv.Key, StringComparer.Ordinal).SelectMany(kv => kv.Value).ToList();

    private static string Seconds(float delay) => $"{delay.ToString("0.0", CultureInfo.InvariantCulture)} s";
}

/// <summary>The player's death animation file.</summary>
public static class DeathAnimationPath
{
    /// <summary>
    /// <c>battle/dead</c> (the drawn-weapon death the plugin plays on the player) lives in the resident
    /// <c>original.pap</c>, and only the Midlander male body (c0101) has that file in the game data: every race loads
    /// c0101's (checked with Lumina 2026-12-14: c0201…c1801 and the 04 bodies have none). Death animation mods replace
    /// this one path. The race's own path (c0801 …) is never requested, so resolving it always looks unmodded.
    /// </summary>
    public const string Resident = "chara/human/c0101/animation/a0001/bt_common/resident/original.pap";
}

/// <summary>Reads what the death animation is now: the one source for the "Now" line, Save and Update.</summary>
public static class DeathAnimationReader
{
    /// <param name="modFiles">The option files of a mod folder (read from disk by the plugin).</param>
    /// <param name="appliedOptions">The options our temporary setting gives a mod, when we set one.</param>
    public static DeathAnimationNow Read(IDeathModPenumbra penumbra, string gamePath,
        Func<string, IReadOnlyList<ModOptionFiles>> modFiles,
        Func<string, IReadOnlyDictionary<string, IReadOnlyList<string>>?> appliedOptions)
    {
        var file = penumbra.Resolve(gamePath);
        if (string.IsNullOrEmpty(file) || DeathModProfileApplier.SameFile(file, gamePath))
            return DeathAnimationNow.Vanilla(gamePath);
        var split = PenumbraModFiles.SplitResolved(file, penumbra.ModRoot());
        var mods = penumbra.Mods();
        var directory = split == null ? null
            : mods.Keys.FirstOrDefault(d => string.Equals(d, split.Value.Directory, StringComparison.OrdinalIgnoreCase));
        if (directory == null)
            return new DeathAnimationNow(DeathAnimationKind.Other, "", "", RagdollProfileText.NoOptions, gamePath, file);
        var name = mods[directory];
        var selection = appliedOptions(directory) ?? penumbra.Settings(penumbra.PlayerCollection(), directory, name)?.Options;
        var supplying = PenumbraModFiles.Supplying(modFiles(directory), gamePath, split!.Value.Relative);
        var options = (IReadOnlyDictionary<string, IReadOnlyList<string>>?)PenumbraModFiles.ChooseOptions(supplying, selection)
                      ?? selection
                      ?? RagdollProfileText.NoOptions;
        return new DeathAnimationNow(DeathAnimationKind.Mod, directory, name, options, gamePath, file);
    }
}

/// <summary>The files one option of a Penumbra mod brings (Group null: the mod's own default files).</summary>
public sealed record ModOptionFiles(string? Group, string Option, IReadOnlyDictionary<string, string> Files);

/// <summary>Reading a Penumbra mod's option files and finding which option supplies a resolved file.</summary>
public static class PenumbraModFiles
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>The json files of a mod folder worth reading: meta.json (format 4 keeps everything there),
    /// default_mod.json and group_*.json (format 3).</summary>
    public static bool IsOptionFile(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return name == "meta.json" || name == "default_mod.json" || (name.StartsWith("group_") && name.EndsWith(".json"));
    }

    /// <summary>Every option with files, from the mod's json files (file name, text). Unreadable files are skipped.</summary>
    public static List<ModOptionFiles> Parse(IEnumerable<(string FileName, string Json)> files)
    {
        var result = new List<ModOptionFiles>();
        foreach (var (fileName, json) in files)
        {
            try
            {
                using var doc = JsonDocument.Parse(json, JsonOptions);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;
                var name = fileName.ToLowerInvariant();
                if (name == "meta.json")
                {
                    if (root.TryGetProperty("DefaultData", out var defaults) && defaults.ValueKind == JsonValueKind.Object)
                        AddOption(result, null, "", defaults);
                    if (root.TryGetProperty("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                        foreach (var group in groups.EnumerateArray())
                            AddGroup(result, group);
                }
                else if (name == "default_mod.json")
                    AddOption(result, null, "", root);
                else
                    AddGroup(result, root);
            }
            catch (JsonException)
            {
                // A broken file brings nothing; the rest of the mod still counts.
            }
        }
        return result;
    }

    private static void AddGroup(List<ModOptionFiles> result, JsonElement group)
    {
        if (group.ValueKind != JsonValueKind.Object) return;
        var groupName = group.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        if (groupName.Length == 0 || !group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
            return;
        foreach (var option in options.EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.Object) continue;
            var optionName = option.TryGetProperty("Name", out var o) && o.ValueKind == JsonValueKind.String ? o.GetString() ?? "" : "";
            AddOption(result, groupName, optionName, option);
        }
    }

    private static void AddOption(List<ModOptionFiles> result, string? group, string option, JsonElement element)
    {
        if (!element.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Object) return;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.EnumerateObject())
            if (file.Value.ValueKind == JsonValueKind.String)
                map[NormalizeGamePath(file.Name)] = NormalizeFile(file.Value.GetString() ?? "");
        if (map.Count > 0) result.Add(new ModOptionFiles(group, option, map));
    }

    public static string NormalizeGamePath(string path) => path.Replace('\\', '/').Trim().ToLowerInvariant();

    private static string NormalizeFile(string path) => path.Replace('\\', '/').Trim().TrimStart('/').ToLowerInvariant();

    /// <summary>The mod folder and the file inside it, when <paramref name="resolved"/> lies under Penumbra's mod
    /// directory; otherwise null.</summary>
    public static (string Directory, string Relative)? SplitResolved(string resolved, string modRoot)
    {
        if (string.IsNullOrWhiteSpace(resolved) || string.IsNullOrWhiteSpace(modRoot)) return null;
        var file = resolved.Replace('\\', '/');
        var root = modRoot.Replace('\\', '/').TrimEnd('/') + "/";
        if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        var rest = file[root.Length..];
        var slash = rest.IndexOf('/');
        if (slash <= 0 || slash == rest.Length - 1) return null;
        return (rest[..slash], rest[(slash + 1)..]);
    }

    /// <summary>The options that map <paramref name="gamePath"/> to <paramref name="relativeFile"/>.</summary>
    public static List<ModOptionFiles> Supplying(IEnumerable<ModOptionFiles> options, string gamePath, string relativeFile)
    {
        var key = NormalizeGamePath(gamePath);
        var file = NormalizeFile(relativeFile);
        return options.Where(o => o.Files.TryGetValue(key, out var value) && value == file).ToList();
    }

    /// <summary>
    /// The settings that pick the file: for each group with an option supplying it, the group's current choice when
    /// that already includes a supplying option (a multi-choice group keeps its combination), else the first supplying
    /// option. Files from the mod's own defaults need no option. Null when no option of the mod supplies the file
    /// (a group type this reader does not know): the caller keeps the mod's whole current choice instead.
    /// </summary>
    public static Dictionary<string, IReadOnlyList<string>>? ChooseOptions(IReadOnlyList<ModOptionFiles> supplying,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? current)
    {
        if (supplying.Count == 0) return null;
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var group in supplying.Where(o => o.Group != null).GroupBy(o => o.Group!, StringComparer.Ordinal))
        {
            var names = group.Select(o => o.Option).ToList();
            if (current != null && current.TryGetValue(group.Key, out var chosen) && chosen.Any(names.Contains))
                result[group.Key] = chosen.ToList();
            else
                result[group.Key] = new[] { names[0] };
        }
        return result;
    }

    /// <summary>The recorded options that the mod no longer has ("Group / Option"), from Penumbra's list of groups.</summary>
    public static List<string> MissingOptions(IReadOnlyDictionary<string, IReadOnlyList<string>> recorded,
        IReadOnlyDictionary<string, string[]>? available)
    {
        var missing = new List<string>();
        foreach (var (group, chosen) in recorded)
        {
            if (available == null || !available.TryGetValue(group, out var options))
            {
                missing.Add(group);
                continue;
            }
            foreach (var option in chosen)
                if (Array.IndexOf(options, option) < 0)
                    missing.Add($"{group} / {option}");
        }
        return missing;
    }
}

/// <summary>A mod's settings in a collection, as Penumbra reports them.</summary>
public readonly record struct ModSettingsView(bool Enabled, int Priority, IReadOnlyDictionary<string, IReadOnlyList<string>> Options);

/// <summary>The Penumbra calls the profiles need (the plugin's IPC; a fake in the tests).</summary>
public interface IDeathModPenumbra
{
    string ModRoot();
    Guid PlayerCollection();
    /// <summary>The file the player's collection loads for <paramref name="gamePath"/> (the path itself when unmodded).</summary>
    string Resolve(string gamePath);
    /// <summary>Installed mods: folder name -> mod name.</summary>
    IReadOnlyDictionary<string, string> Mods();
    ModSettingsView? Settings(Guid collection, string directory, string name);
    /// <summary>The mod's option groups: group -> option names; null when the mod is unknown.</summary>
    IReadOnlyDictionary<string, string[]>? AvailableOptions(string directory, string name);
    int SetTemporary(Guid collection, string directory, string name, bool enabled, int priority,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options);
    int RemoveTemporary(Guid collection, string directory, string name);
    void RedrawPlayer();
}

/// <summary>What a profile wants of the death animation (null target: the user's own Penumbra settings).</summary>
public sealed record DeathModTarget(DeathAnimationKind Kind, string Directory, string Name,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Options)
{
    public static DeathModTarget? From(RagdollTriggerProfile? profile) => profile == null
        ? null
        : new DeathModTarget(profile.Animation, profile.ModDirectory, profile.ModName, RagdollProfileText.AsReadOnly(profile.ModOptions));
}

/// <summary>
/// Puts the player's death animation where a profile wants it with Penumbra temporary mod settings only, one step a
/// tick, at once (the settings themselves are harmless): first every temporary setting of ours goes, then (after Penumbra has rebuilt the
/// collection) the mod that wins the file is found by resolving it. A mod profile enables its mod with the recorded
/// options at a priority above that winner; a Vanilla profile disables winners one by one until the game's own file
/// is left. Each change is checked by resolving again. The player is redrawn once at the end, only when the file
/// changed, and only while <c>safe</c> (nothing reads the player's body): that alone waits. The user's own settings are never written.
/// </summary>
public sealed class DeathModProfileApplier
{
    /// <summary>Wait after a change before resolving again (Penumbra may rebuild the collection on a later frame).</summary>
    public const float SettleSeconds = 0.25f;
    public const int MaxDisables = 16;
    public const int MaxRaises = 3;

    private enum Stage { Remove, Probe, Verify, Finish, Redraw }

    private sealed class Job
    {
        public DeathModTarget? Target;
        public string GamePath = "";
        public Stage Stage;
        public string? StartFile;
        public Guid Collection;
        public string Root = "";
        public string Directory = "";
        public string Name = "";
        public int Priority;
        public IReadOnlyDictionary<string, IReadOnlyList<string>> Options = RagdollProfileText.NoOptions;
        public int Disables;
        public int Raises;
        public bool Safe;
    }

    private sealed record Applied(Guid Collection, string Directory, string Name, bool Enabled,
        IReadOnlyDictionary<string, IReadOnlyList<string>> Options);

    private readonly record struct Winner(bool External, string Directory, string Name, int Priority);

    private readonly IDeathModPenumbra penumbra;
    private readonly Action<string> log;
    private readonly List<Applied> applied = new();
    private Job? job;
    private float wait;

    public DeathModProfileApplier(IDeathModPenumbra penumbra, Action<string> log)
    {
        this.penumbra = penumbra;
        this.log = log;
    }

    /// <summary>A change still waits to be made (for a safe moment, or between its steps).</summary>
    public bool Pending => job != null;

    /// <summary>The settings are in place; only the player's redraw waits for a safe moment.</summary>
    public bool RedrawPending => job?.Stage == Stage.Redraw;

    /// <summary>Why the last change did not give the profile's animation; null when it did.</summary>
    public string? Warning { get; private set; }

    /// <summary>Temporary settings of ours in place now.</summary>
    public int AppliedCount => applied.Count;

    public int Redraws { get; private set; }

    /// <summary>The options our temporary setting gives the mod, when we enabled it.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? AppliedOptions(string directory) =>
        applied.FirstOrDefault(a => a.Enabled && string.Equals(a.Directory, directory, StringComparison.OrdinalIgnoreCase))?.Options;

    /// <summary>Asks for <paramref name="target"/> (null: none of ours) on <paramref name="gamePath"/>. Replaces any
    /// change still pending; the file the player was last drawn with is kept to decide the redraw.</summary>
    public void Request(DeathModTarget? target, string gamePath)
    {
        job = new Job { Target = target, GamePath = gamePath, Stage = Stage.Remove, StartFile = job?.StartFile };
        wait = 0f;
        Warning = null;
    }

    public void Tick(float deltaTime, bool safe)
    {
        if (job == null) return;
        job.Safe = safe;
        if (job.Stage == Stage.Redraw) wait = 0f;
        if (wait > 0f)
        {
            wait -= deltaTime;
            if (wait > 0f) return;
        }
        try
        {
            // Steps that change nothing run on in the same tick; a change waits for Penumbra.
            for (var i = 0; i < 6 && job != null; i++)
            {
                if (Step(job))
                {
                    wait = SettleSeconds;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Warning = "Penumbra did not answer; try again.";
            log($"TriggerProfiles: Penumbra call failed ({ex.GetType().Name}: {ex.Message})");
            job = null;
        }
    }

    /// <summary>One step; true when it changed a setting.</summary>
    private bool Step(Job j)
    {
        switch (j.Stage)
        {
            case Stage.Remove:
            {
                j.StartFile ??= penumbra.Resolve(j.GamePath);
                var removed = RemoveOurs();
                j.Collection = penumbra.PlayerCollection();
                j.Root = penumbra.ModRoot();
                j.Stage = j.Target == null || j.Target.Kind == DeathAnimationKind.Other ? Stage.Finish : Stage.Probe;
                return removed;
            }
            case Stage.Probe:
                return j.Target!.Kind == DeathAnimationKind.Vanilla ? ProbeVanilla(j) : ProbeMod(j);
            case Stage.Verify:
                return Verify(j);
            case Stage.Finish:
                Finish(j);
                return false;
            default:
                if (!j.Safe) return false;
                penumbra.RedrawPlayer();
                Redraws++;
                log("TriggerProfiles: player redrawn");
                job = null;
                return false;
        }
    }

    private bool ProbeVanilla(Job j)
    {
        var winner = FindWinner(j, penumbra.Resolve(j.GamePath));
        if (winner == null)
        {
            j.Stage = Stage.Finish;
            return false;
        }
        if (winner.Value.External || j.Disables >= MaxDisables)
        {
            Warning = winner.Value.External
                ? "Something outside your Penumbra mods replaces the death animation; it stays."
                : "Too many mods replace the death animation; some still do.";
            j.Stage = Stage.Finish;
            return false;
        }
        var w = winner.Value;
        var own = penumbra.Settings(j.Collection, w.Directory, w.Name);
        var options = own?.Options ?? RagdollProfileText.NoOptions;
        var ec = penumbra.SetTemporary(j.Collection, w.Directory, w.Name, false, own?.Priority ?? w.Priority, options);
        j.Disables++;
        if (!Accepted(ec))
        {
            Warning = $"Penumbra refused to turn off '{w.Name}' (error {ec}).";
            j.Stage = Stage.Finish;
            return false;
        }
        applied.Add(new Applied(j.Collection, w.Directory, w.Name, false, options));
        log($"TriggerProfiles: '{w.Name}' off (temporary) for the vanilla death animation");
        return true;
    }

    private bool ProbeMod(Job j)
    {
        var target = j.Target!;
        var mods = penumbra.Mods();
        var directory = mods.Keys.FirstOrDefault(d => string.Equals(d, target.Directory, StringComparison.OrdinalIgnoreCase))
                        ?? mods.FirstOrDefault(kv => string.Equals(kv.Value, target.Name, StringComparison.Ordinal)).Key;
        if (directory == null)
        {
            Warning = $"'{Label(target)}' is not installed: only the trigger was applied.";
            j.Stage = Stage.Finish;
            return false;
        }
        j.Directory = directory;
        j.Name = mods[directory];
        var missing = PenumbraModFiles.MissingOptions(target.Options, penumbra.AvailableOptions(j.Directory, j.Name));
        if (missing.Count > 0)
        {
            Warning = $"'{j.Name}' no longer has {string.Join(", ", missing)}: only the trigger was applied.";
            j.Stage = Stage.Finish;
            return false;
        }

        var winner = FindWinner(j, penumbra.Resolve(j.GamePath));
        var own = penumbra.Settings(j.Collection, j.Directory, j.Name);
        int? competitor = winner is { External: false } w && !IsTarget(j, w) ? w.Priority : null;
        j.Priority = PriorityAbove(own?.Priority ?? 0, competitor);
        var options = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (own != null)
            foreach (var (group, chosen) in own.Value.Options) options[group] = chosen;
        foreach (var (group, chosen) in target.Options) options[group] = chosen;
        j.Options = options;
        return SetTarget(j);
    }

    private bool Verify(Job j)
    {
        var winner = FindWinner(j, penumbra.Resolve(j.GamePath));
        if (winner is { External: false } w && IsTarget(j, w))
        {
            j.Stage = Stage.Finish;
            return false;
        }
        if (winner is { External: false } other && j.Raises < MaxRaises)
        {
            j.Raises++;
            j.Priority = PriorityAbove(j.Priority, other.Priority);
            return SetTarget(j);
        }
        Warning = winner == null
            ? $"'{j.Name}' with these options does not replace your character's death animation (made for another race?)."
            : winner.Value.External
                ? "Something outside your Penumbra mods still replaces the death animation."
                : $"'{winner.Value.Name}' still replaces the death animation.";
        j.Stage = Stage.Finish;
        return false;
    }

    private bool SetTarget(Job j)
    {
        var ec = penumbra.SetTemporary(j.Collection, j.Directory, j.Name, true, j.Priority, j.Options);
        if (!Accepted(ec))
        {
            Warning = $"Penumbra refused the setting for '{j.Name}' (error {ec}): only the trigger was applied.";
            j.Stage = Stage.Finish;
            return false;
        }
        applied.RemoveAll(a => string.Equals(a.Directory, j.Directory, StringComparison.OrdinalIgnoreCase));
        applied.Add(new Applied(j.Collection, j.Directory, j.Name, true, j.Options));
        log($"TriggerProfiles: '{j.Name}' on (temporary) at priority {j.Priority} with " +
            $"{(j.Options.Count == 0 ? "its own files" : string.Join("; ", j.Options.Select(kv => $"{kv.Key} = {string.Join(", ", kv.Value)}")))}");
        j.Stage = Stage.Verify;
        return true;
    }

    private void Finish(Job j)
    {
        var end = penumbra.Resolve(j.GamePath);
        var redraw = !SameFile(end, j.StartFile);
        log($"TriggerProfiles: done ({(j.Target == null ? "none of ours" : j.Target.Kind == DeathAnimationKind.Mod ? $"mod '{j.Target.Name}'" : j.Target.Kind.ToString())}); " +
            $"file {end}; {applied.Count} temporary setting(s); {(redraw ? (j.Safe ? "redrawing the player" : "redraw waits for a safe moment") : "no redraw needed")}" +
            (Warning != null ? $"; warning: {Warning}" : ""));
        if (redraw) j.Stage = Stage.Redraw;
        else job = null;
    }

    /// <summary>Removes every temporary setting of ours now, without a redraw (logout, plugin unload).</summary>
    public void RemoveAll()
    {
        job = null;
        try { RemoveOurs(); }
        catch (Exception ex) { log($"TriggerProfiles: removing temporary settings failed ({ex.Message})"); applied.Clear(); }
    }

    /// <summary>Penumbra went away: its temporary settings went with it.</summary>
    public void Forget()
    {
        job = null;
        applied.Clear();
    }

    private bool RemoveOurs()
    {
        if (applied.Count == 0) return false;
        // Newest first: the reverse of the order they were set.
        for (var i = applied.Count - 1; i >= 0; i--)
        {
            var a = applied[i];
            var ec = penumbra.RemoveTemporary(a.Collection, a.Directory, a.Name);
            if (!Accepted(ec)) log($"TriggerProfiles: removing the temporary setting of '{a.Name}' returned {ec}");
        }
        applied.Clear();
        return true;
    }

    private Winner? FindWinner(Job j, string file)
    {
        if (string.IsNullOrEmpty(file) || SameFile(file, j.GamePath)) return null;
        var split = PenumbraModFiles.SplitResolved(file, j.Root);
        if (split == null) return new Winner(true, "", "", 0);
        var mods = penumbra.Mods();
        var directory = mods.Keys.FirstOrDefault(d => string.Equals(d, split.Value.Directory, StringComparison.OrdinalIgnoreCase));
        if (directory == null) return new Winner(true, "", "", 0);
        var name = mods[directory];
        var settings = penumbra.Settings(j.Collection, directory, name);
        return new Winner(false, directory, name, settings?.Priority ?? 0);
    }

    private static bool IsTarget(Job j, Winner w) => string.Equals(w.Directory, j.Directory, StringComparison.OrdinalIgnoreCase);

    /// <summary>The priority for the profile's mod: its own, raised above the mod that wins the file now (none: own).</summary>
    public static int PriorityAbove(int own, int? competitor) =>
        competitor is { } c && c >= own ? (c == int.MaxValue ? c : c + 1) : own;

    // Penumbra: 0 success, 1 nothing changed.
    private static bool Accepted(int ec) => ec is 0 or 1;

    public static bool SameFile(string? a, string? b) =>
        string.Equals(a?.Replace('\\', '/'), b?.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static string Label(DeathModTarget t) => t.Name.Length > 0 ? t.Name : t.Directory;
}
