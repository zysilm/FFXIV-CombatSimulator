// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// Ragdoll tab > Ragdoll Trigger Profiles (CombatSimulator/Animation/RagdollTriggerProfiles.cs). Fixtures follow the
// user's real mods (format 4 meta.json of MocapDeathPack_fixed / Akali Death, format 3 group files). Exit code 0 = pass.

using CombatSimulator.Animation;

var failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
    if (!ok) failures++;
}

const string Root = @"C:\FFxivMods";
const string Death = "chara/human/c0101/animation/a0001/bt_common/resident/original.pap";
static IReadOnlyDictionary<string, IReadOnlyList<string>> Opt(params (string Group, string[] Options)[] items) =>
    items.ToDictionary(i => i.Group, i => (IReadOnlyList<string>)i.Options);

// ---- Texts --------------------------------------------------------------------------------------------------------
Console.WriteLine("Texts:");
{
    var p = new RagdollTriggerProfile
    {
        Name = "x", Animation = DeathAnimationKind.Mod, ModDirectory = "MocapDeathPack_fixed", ModName = "MocapDeathPack_fixed",
        ModOptions = new() { ["Death Animation"] = new() { "Quick drop onto back" } }, TriggerMode = 0, ActivationDelay = 1.3f,
    };
    Check(RagdollProfileText.Summary(p) == "MocapDeathPack_fixed / Quick drop onto back · 1.3 s", "mod summary: " + RagdollProfileText.Summary(p));
    p.Animation = DeathAnimationKind.Vanilla; p.TriggerMode = 4;
    Check(RagdollProfileText.Summary(p) == "Vanilla · Landed", "vanilla summary: " + RagdollProfileText.Summary(p));
    Check(RagdollProfileText.Trigger(0, 1.25f).StartsWith("After a fixed delay 1."), "fixed delay trigger text");
    Check(RagdollProfileText.Trigger(5, 0f) == RagdollProfileText.TriggerLabels[5], "other modes use the Ragdoll Trigger label");
    Check(RagdollProfileText.ShortTrigger(99, 0f) == RagdollProfileText.ShortTrigger(5, 0f), "out-of-range mode clamps");

    var now = new DeathAnimationNow(DeathAnimationKind.Mod, "MocapDeathPack_fixed", "MocapDeathPack_fixed",
        Opt(("Death Animation", new[] { "Crawling, collapses onto side" })), Death, "");
    var line = RagdollProfileText.NowLine(now, 0, 1.3f);
    Check(line == "Now: MocapDeathPack_fixed / Crawling, collapses onto side · After a fixed delay 1.3 s", "now line: " + line);
    var name = RagdollProfileText.DefaultName(now, 0, 1.3f, Array.Empty<string>());
    Check(name == "MocapDeathPack_fixed / Crawling, collapses onto side · 1.3 s", "default name is the line: " + name);
    Check(name == RagdollProfileText.Line(now.Kind, now.ModName, now.Options, 0, 1.3f), "name and dropdown line agree");
    Check(RagdollProfileText.DefaultName(now, 0, 1.3f, new[] { name }) == name + " (2)", "taken name gets a number");
    Check(RagdollProfileText.DefaultName(now, 0, 1.3f, new[] { name, name + " (2)" }) == name + " (3)", "next free number");
    Check(RagdollProfileText.DefaultName(null, 3, 0f, Array.Empty<string>()) == "Vanilla · Falls fastest", "unknown now -> Vanilla");
    var noOption = now with { Options = RagdollProfileText.NoOptions, ModName = "AlternativeDeath_DOWN11" };
    Check(RagdollProfileText.DefaultName(noOption, 4, 0f, Array.Empty<string>()) == "AlternativeDeath_DOWN11 · Landed", "single-file mod -> mod name");
    Check(RagdollProfileText.ShortTrigger(0, 13.8f) == "13.8 s", "fixed delay is its seconds");
    var longOne = now with { Options = Opt(("G", new[] { new string('a', 80) })) };
    var longName = RagdollProfileText.DefaultName(longOne, 0, 1f, Array.Empty<string>());
    Check(longName.Length <= RagdollProfileText.MaxNameCore + " · 1.0 s".Length && longName.Contains('…'), "long option shortened");
    var old1 = new RagdollTriggerProfile { Name = "Quick drop · 1.3 s delay", Animation = DeathAnimationKind.Vanilla, TriggerMode = 4 };
    var old2 = new RagdollTriggerProfile { Name = "y", Animation = DeathAnimationKind.Vanilla, TriggerMode = 4 };
    Check(RagdollProfileText.Rename(new[] { old1, old2 }) && old1.Name == "Vanilla · Landed" && old2.Name == "Vanilla · Landed (2)",
        $"older names become the line, numbered: {old1.Name} / {old2.Name}");
    Check(!RagdollProfileText.Rename(new[] { old1, old2 }), "renaming again changes nothing");

    var saved = new RagdollTriggerProfile
    {
        Animation = DeathAnimationKind.Mod, ModDirectory = "mocapdeathpack_fixed", ModName = "MocapDeathPack_fixed",
        ModOptions = new() { ["Death Animation"] = new() { "Crawling, collapses onto side" } }, TriggerMode = 0, ActivationDelay = 1.3f,
    };
    Check(RagdollProfileText.SameAs(saved, now, 0, 1.3f), "same profile matches now (directory case ignored)");
    Check(!RagdollProfileText.SameAs(saved, now, 0, 1.4f), "other delay differs");
    Check(RagdollProfileText.SameAs(new RagdollTriggerProfile { Animation = DeathAnimationKind.Mod, ModDirectory = "MocapDeathPack_fixed",
        ModOptions = saved.ModOptions, TriggerMode = 4, ActivationDelay = 9f }, now, 4, 1.3f), "delay ignored outside fixed delay");
    Check(!RagdollProfileText.SameAs(saved, now with { Options = Opt(("Death Animation", new[] { "Quick drop onto back" })) }, 0, 1.3f), "other option differs");
}

// ---- Mod files ----------------------------------------------------------------------------------------------------
Console.WriteLine("Mod files:");
const string MocapMeta = """
{
  "FileVersion": 4, "Name": "MocapDeathPack_fixed",
  "Groups": [
    { "Type": "Single", "Name": "Death Animation", "DefaultSettings": 1,
      "Options": [
        { "Name": "Vanilla (off)" },
        { "Name": "Crawling, collapses onto side",
          "Files": { "chara/human/c0101/animation/a0001/bt_common/resident/original.pap": "opt_mocapdeath_mg9crawl\\original.pap" } },
        { "Name": "Quick drop onto back",
          "Files": { "chara/human/c0101/animation/a0001/bt_common/resident/original.pap": "opt_mocapdeath_p8c2a\\original.pap" } }
      ] }
  ]
}
""";
const string AkaliMeta = """
{
  "FileVersion": 4, "Name": "Akali Death",
  "DefaultData": { "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/loop_emot07_loop.pap": "common\\2\\loop_emot07_loop.pap" } },
  "Groups": [
    { "Type": "Multi", "Name": "Combat Death",
      "Options": [ { "Name": "On", "Files": {
        "chara/human/c0101/animation/a0001/bt_common/resident/original.pap": "default group\\chara\\human\\c0101\\animation\\a0001\\bt_common\\resident\\original.pap" } } ] },
    { "Type": "Multi", "Name": "Extras", "Options": [ { "Name": "Sparks", "Files": { "vfx/a.avfx": "a.avfx" } } ] }
  ]
}
""";
{
    var mocap = PenumbraModFiles.Parse(new[] { ("meta.json", MocapMeta) });
    Check(mocap.Count == 2, "format 4: options with files only (Vanilla (off) has none)");
    var split = PenumbraModFiles.SplitResolved(@"C:\FFxivMods\MocapDeathPack_fixed\opt_mocapdeath_p8c2a\original.pap", Root);
    Check(split is { Directory: "MocapDeathPack_fixed", Relative: "opt_mocapdeath_p8c2a/original.pap" }, "resolved file -> mod folder + file");
    Check(PenumbraModFiles.SplitResolved(Death, Root) == null, "unmodded game path is not under the mod folder");
    Check(PenumbraModFiles.SplitResolved(@"c:/ffxivmods/X/y.pap", @"C:\FFxivMods\") is { Directory: "X" }, "case and slashes ignored");
    Check(PenumbraModFiles.SplitResolved(@"C:\Other\X\y.pap", Root) == null, "outside the mod folder -> none");

    var supplying = PenumbraModFiles.Supplying(mocap, Death.ToUpperInvariant(), split!.Value.Relative);
    Check(supplying.Count == 1 && supplying[0].Option == "Quick drop onto back", "file -> the option that maps it");
    var chosen = PenumbraModFiles.ChooseOptions(supplying, Opt(("Death Animation", new[] { "Crawling, collapses onto side" })));
    Check(chosen != null && chosen["Death Animation"].SequenceEqual(new[] { "Quick drop onto back" }), "single group: the supplying option");

    var akali = PenumbraModFiles.Parse(new[] { ("meta.json", AkaliMeta) });
    var akaliSupplying = PenumbraModFiles.Supplying(akali, Death,
        "default group/chara/human/c0101/animation/a0001/bt_common/resident/original.pap");
    var akaliChosen = PenumbraModFiles.ChooseOptions(akaliSupplying, Opt(("Combat Death", new[] { "On" }), ("Extras", new[] { "Sparks" })));
    Check(akaliChosen != null && akaliChosen.Count == 1 && akaliChosen["Combat Death"][0] == "On",
        "multi group: only the group that picks the file is recorded");
    var defaults = PenumbraModFiles.Supplying(akali, "chara/human/c0101/animation/a0001/bt_common/emote/loop_emot07_loop.pap", "common/2/loop_emot07_loop.pap");
    var defaultsChosen = PenumbraModFiles.ChooseOptions(defaults, null);
    Check(defaults.Count == 1 && defaultsChosen is { Count: 0 }, "file from the mod's own defaults needs no option");
    Check(PenumbraModFiles.ChooseOptions(new List<ModOptionFiles>(), null) == null, "no supplying option -> null (keep the mod's whole choice)");

    // Format 3: default_mod.json + group_*.json; a broken file is skipped.
    var v3 = PenumbraModFiles.Parse(new[]
    {
        ("default_mod.json", """{ "Files": {} }"""),
        ("group_001_death.json", """{ "Name": "Death", "Type": "Single", "Options": [ { "Name": "A", "Files": { "chara/human/c0101/animation/a0001/bt_common/resident/original.pap": "a\\original.pap" } } ] }"""),
        ("group_002_broken.json", "{ not json"),
    });
    Check(v3.Count == 1 && v3[0].Group == "Death" && v3[0].Option == "A", "format 3 group files read, broken file skipped");
    Check(PenumbraModFiles.IsOptionFile("group_003_x.json") && PenumbraModFiles.IsOptionFile("META.JSON") && !PenumbraModFiles.IsOptionFile("meta.json.bak"),
        "option files recognised (.bak ignored)");

    var missing = PenumbraModFiles.MissingOptions(Opt(("Death Animation", new[] { "Gone" }), ("Nope", new[] { "x" })),
        new Dictionary<string, string[]> { ["Death Animation"] = new[] { "Vanilla (off)", "Quick drop onto back" } });
    Check(missing.SequenceEqual(new[] { "Death Animation / Gone", "Nope" }), "missing group / option listed: " + string.Join(", ", missing));
}

// ---- Priority ------------------------------------------------------------------------------------------------------
Console.WriteLine("Priority:");
Check(DeathModProfileApplier.PriorityAbove(0, null) == 0, "no competitor -> own priority");
Check(DeathModProfileApplier.PriorityAbove(0, 0) == 1, "equal competitor -> one above");
Check(DeathModProfileApplier.PriorityAbove(5, 12) == 13, "higher competitor -> one above it");
Check(DeathModProfileApplier.PriorityAbove(20, 3) == 20, "lower competitor -> own priority kept");
Check(DeathModProfileApplier.PriorityAbove(-4, -10) == -4, "negative priorities");

// ---- Applying against a fake Penumbra ------------------------------------------------------------------------------
Console.WriteLine("Applying:");
{
    // The user's state: MocapDeathPack_fixed (prio 0) and the two CombatSimulator packs (prio 0) are enabled;
    // one of them wins the file on the name tie; ZZZDeathPack (prio 3) is installed, off.
    var fake = NewUserPenumbra();
    var log = new List<string>();
    var applier = new DeathModProfileApplier(fake, log.Add);
    void Run(bool safe = true, int ticks = 40) { for (var i = 0; i < ticks; i++) { fake.Advance(); applier.Tick(0.1f, safe); } }
    Check(fake.Resolve(Death).Contains("MocapDeathPack_fixed"), "fixture: of the three enabled packs at priority 0, one wins (the later name)");

    var zzz = new DeathModTarget(DeathAnimationKind.Mod, "ZZZDeathPack", "ZZZDeathPack", Opt(("Death Animation II", new[] { "Ani 3" })));
    applier.Request(zzz, Death);
    Run(safe: false);
    Check(fake.Temp.TryGetValue("ZZZDeathPack", out var early) && early.Enabled && fake.Resolve(Death).Contains("ZZZDeathPack"),
        "while unsafe (down / ragdolled) the temporary setting is set at once");
    Check(fake.Redraws == 0 && applier.Pending && applier.RedrawPending, "while unsafe only the redraw waits");
    Run();
    Check(!applier.Pending && applier.Warning == null, "applied without warning");
    Check(fake.Resolve(Death).EndsWith(@"ZZZDeathPack\opt_ani3\original.pap"), "the profile's file wins: " + fake.Resolve(Death));
    var set = fake.Temp["ZZZDeathPack"];
    Check(set.Enabled && set.Priority == 3, $"enabled, own priority 3 kept (already above the winner at 0): {set.Priority}");
    Check(set.Options["Other"].SequenceEqual(new[] { "Keep" }) && set.Options["Death Animation II"][0] == "Ani 3",
        "options: the user's own choice for other groups, the recorded one for the death group");
    Check(fake.Permanent["ZZZDeathPack"].Enabled == false, "the user's own settings untouched");
    Check(fake.Redraws == 1, "one redraw");

    // Raise above a stronger competitor: give MocapDeathPack priority 10 and select it.
    fake = NewUserPenumbra();
    fake.Permanent["MocapDeathPack_fixed"] = fake.Permanent["MocapDeathPack_fixed"] with { Priority = 10 };
    applier = new DeathModProfileApplier(fake, log.Add);
    applier.Request(zzz, Death);
    Run();
    Check(fake.Temp["ZZZDeathPack"].Priority == 11, $"priority above the strongest competitor: {fake.Temp["ZZZDeathPack"].Priority}");
    Check(fake.Resolve(Death).Contains("ZZZDeathPack"), "and it wins");

    // Order: loading another profile removes ours first, then sets the new one.
    fake.Calls.Clear();
    var mocap = new DeathModTarget(DeathAnimationKind.Mod, "MocapDeathPack_fixed", "MocapDeathPack_fixed",
        Opt(("Death Animation", new[] { "Quick drop onto back" })));
    applier.Request(mocap, Death);
    Run();
    var order = fake.Calls.Where(c => c.StartsWith("set") || c.StartsWith("remove")).ToList();
    Check(order.Count >= 2 && order[0] == "remove ZZZDeathPack" && order[1].StartsWith("set MocapDeathPack_fixed on"),
        "remove ours, then set the new one: " + string.Join(" | ", order));
    Check(!fake.Temp.ContainsKey("ZZZDeathPack") && fake.Resolve(Death).EndsWith(@"opt_mocapdeath_p8c2a\original.pap"), "new profile in place");

    // None: every temporary setting of ours goes; redraw because the file changed.
    var redraws = fake.Redraws;
    applier.Request(null, Death);
    Run();
    Check(fake.Temp.Count == 0 && applier.AppliedCount == 0, "None removes all of ours");
    Check(fake.Redraws == redraws + 1, "redraw after None (file changed)");
    applier.Request(null, Death);
    Run();
    Check(fake.Redraws == redraws + 1, "no redraw when nothing changed");

    // Vanilla: the winners are turned off one by one (temporarily) until the game's file is left.
    fake = NewUserPenumbra();
    applier = new DeathModProfileApplier(fake, log.Add);
    applier.Request(new DeathModTarget(DeathAnimationKind.Vanilla, "", "", RagdollProfileText.NoOptions), Death);
    Run(ticks: 80);
    Check(fake.Resolve(Death) == Death, "vanilla: the game's own file");
    Check(fake.Temp.Count == 3 && fake.Temp.Values.All(t => !t.Enabled), $"the three enabled packs turned off temporarily ({fake.Temp.Count})");
    Check(fake.Permanent.Values.Count(p => p.Enabled) == 3, "permanent settings still enabled");
    applier.RemoveAll();
    Check(fake.Temp.Count == 0, "RemoveAll (logout / unload) clears them");

    // Missing mod / missing option: warning, nothing set.
    fake = NewUserPenumbra();
    applier = new DeathModProfileApplier(fake, log.Add);
    applier.Request(new DeathModTarget(DeathAnimationKind.Mod, "GoneMod", "Gone Mod", RagdollProfileText.NoOptions), Death);
    Run();
    Check(applier.Warning != null && applier.Warning.Contains("not installed") && fake.Temp.Count == 0, "missing mod: " + applier.Warning);
    applier.Request(new DeathModTarget(DeathAnimationKind.Mod, "MocapDeathPack_fixed", "MocapDeathPack_fixed",
        Opt(("Death Animation", new[] { "Deleted option" }))), Death);
    Run();
    Check(applier.Warning != null && applier.Warning.Contains("Deleted option") && fake.Temp.Count == 0, "missing option: " + applier.Warning);
    Check(fake.Redraws == 0, "no redraw when nothing changed");

    // Something outside the mods (another plugin's temporary mod) keeps winning: warned.
    fake = NewUserPenumbra();
    fake.External = @"D:\elsewhere\original.pap";
    applier = new DeathModProfileApplier(fake, log.Add);
    applier.Request(zzz, Death);
    Run();
    Check(applier.Warning != null && applier.Warning.Contains("outside"), "outside replacement warned: " + applier.Warning);

    // Penumbra unloaded: forget without calls.
    fake.Calls.Clear();
    applier.Forget();
    Check(applier.AppliedCount == 0 && fake.Calls.Count == 0, "Forget makes no Penumbra calls");
}

// ---- Reading "Now" (the one source for the Now line and Save) -------------------------------------------------------
Console.WriteLine("Reading the death animation:");
{
    // In-game bug 2026-12-14: a Miqo'te female (c0801) saved 'Vanilla' while MocapDeathPack_fixed was in use. The race's
    // own path is never loaded (only c0101 has the resident original.pap) and resolves unmodded.
    var fake = NewUserPenumbra();
    var mocapFiles = PenumbraModFiles.Parse(new[] { ("meta.json", MocapMeta) });
    IReadOnlyList<ModOptionFiles> Files(string dir) => dir == "MocapDeathPack_fixed" ? mocapFiles : Array.Empty<ModOptionFiles>();
    var raceOwn = DeathAnimationReader.Read(fake, "chara/human/c0801/animation/a0001/bt_common/resident/original.pap", Files, _ => null);
    Check(raceOwn.Kind == DeathAnimationKind.Vanilla, "the old race path (c0801) reads Vanilla: the bug reproduced");
    Check(DeathAnimationPath.Resident == Death, "the death animation path is c0101's for every race");
    var now = DeathAnimationReader.Read(fake, DeathAnimationPath.Resident, Files, _ => null);
    Check(now.Kind == DeathAnimationKind.Mod && now.ModDirectory == "MocapDeathPack_fixed" &&
          now.Options["Death Animation"].SequenceEqual(new[] { "Crawling, collapses onto side" }),
        $"the resident path reads the mod and its option: {RagdollProfileText.Animation(now)}");
    var name = RagdollProfileText.DefaultName(now, 0, 13.8f, Array.Empty<string>());
    Check(name == "MocapDeathPack_fixed / Crawling, collapses onto side · 13.8 s", "saved name from it: " + name);
    var withOurs = DeathAnimationReader.Read(fake, DeathAnimationPath.Resident, Files,
        d => d == "MocapDeathPack_fixed" ? Opt(("Death Animation", new[] { "Crawling, collapses onto side", "x" })) : null);
    Check(withOurs.Options["Death Animation"].Count == 2, "our temporary options are the selection when we set one");
    fake.External = @"D:elsewhereoriginal.pap"; fake.Advance();
    Check(DeathAnimationReader.Read(fake, Death, Files, _ => null).Kind == DeathAnimationKind.Other, "outside the mod folder -> Other");
}

Console.WriteLine(failures == 0 ? "All passed." : $"{failures} failure(s).");
return failures == 0 ? 0 : 1;

static FakePenumbra NewUserPenumbra()
{
    var fake = new FakePenumbra(Root);
    fake.AddMod("MocapDeathPack_fixed", true, 0, Opt(("Death Animation", new[] { "Crawling, collapses onto side" })),
        o => o.TryGetValue("Death Animation", out var c) && c.Count > 0 && c[0] != "Vanilla (off)"
            ? (c[0] == "Quick drop onto back" ? @"opt_mocapdeath_p8c2a\original.pap" : @"opt_mocapdeath_mg9crawl\original.pap") : null,
        new() { ["Death Animation"] = new[] { "Vanilla (off)", "Crawling, collapses onto side", "Quick drop onto back" } });
    fake.AddMod("CombatSimulator Death Animation", true, 0, RagdollProfileText.NoOptions, _ => "original.pap", new());
    fake.AddMod("CombatSimulator Death Animation (2)", true, 0, RagdollProfileText.NoOptions, _ => "original.pap", new());
    fake.AddMod("ZZZDeathPack", false, 3, Opt(("Death Animation II", new[] { "Ani 1" }), ("Other", new[] { "Keep" })),
        o => o.TryGetValue("Death Animation II", out var c) && c.Count > 0 ? $@"opt_{c[0].Replace(" ", "").ToLowerInvariant()}\original.pap" : null,
        new() { ["Death Animation II"] = new[] { "Ani 1", "Ani 3" }, ["Other"] = new[] { "Keep", "Drop" } });
    return fake;
}

/// <summary>
/// Penumbra as the profiles see it: per mod a permanent setting and an optional temporary one (ours); the winner of the
/// death file is the enabled supplier with the highest priority (ties: the later name).
/// Resolution reads a snapshot rebuilt by <see cref="Advance"/> (one frame later), as Penumbra may rebuild late.
/// </summary>
sealed class FakePenumbra : IDeathModPenumbra
{
    public sealed record Mod(string Name, Func<IReadOnlyDictionary<string, IReadOnlyList<string>>, string?> File,
        Dictionary<string, string[]> Groups);

    private readonly string root;
    private readonly Dictionary<string, Mod> mods = new();
    public readonly Dictionary<string, ModSettingsView> Permanent = new();
    public readonly Dictionary<string, ModSettingsView> Temp = new();
    public readonly List<string> Calls = new();
    public int Redraws;
    public string? External;
    private string snapshot = "";
    private static readonly Guid Collection = Guid.Parse("f6e9f133-0000-0000-0000-000000000001");

    public FakePenumbra(string root) { this.root = root; }

    public void AddMod(string dir, bool enabled, int priority, IReadOnlyDictionary<string, IReadOnlyList<string>> options,
        Func<IReadOnlyDictionary<string, IReadOnlyList<string>>, string?> file, Dictionary<string, string[]> groups)
    {
        mods[dir] = new Mod(dir, file, groups);
        Permanent[dir] = new ModSettingsView(enabled, priority, options);
        snapshot = Compute();
    }

    public void Advance() => snapshot = Compute();

    private string Compute()
    {
        if (External != null) return External;
        var best = Permanent.Keys
            .Select(dir => (dir, s: Temp.TryGetValue(dir, out var t) ? t : Permanent[dir]))
            .Where(x => x.s.Enabled && mods[x.dir].File(x.s.Options) != null)
            .OrderByDescending(x => x.s.Priority).ThenByDescending(x => x.dir, StringComparer.Ordinal)
            .FirstOrDefault();
        return best.dir == null ? "chara/human/c0101/animation/a0001/bt_common/resident/original.pap"
            : $@"{root}\{best.dir}\{mods[best.dir].File(best.s.Options)}";
    }

    public string ModRoot() => root;
    public Guid PlayerCollection() => Collection;
    // Only the c0101 resident file is ever replaced (the packs list only that path); any other path is unmodded.
    public string Resolve(string gamePath) =>
        DeathModProfileApplier.SameFile(gamePath, "chara/human/c0101/animation/a0001/bt_common/resident/original.pap") ? snapshot : gamePath;
    public IReadOnlyDictionary<string, string> Mods() => mods.ToDictionary(kv => kv.Key, kv => kv.Value.Name);
    public ModSettingsView? Settings(Guid collection, string directory, string name) =>
        Permanent.TryGetValue(directory, out var s) ? s : null;
    public IReadOnlyDictionary<string, string[]>? AvailableOptions(string directory, string name) =>
        mods.TryGetValue(directory, out var m) ? m.Groups : null;

    public int SetTemporary(Guid collection, string directory, string name, bool enabled, int priority,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options)
    {
        Calls.Add($"set {directory} {(enabled ? "on" : "off")} {priority}");
        if (!mods.ContainsKey(directory)) return 3;
        Temp[directory] = new ModSettingsView(enabled, priority, options);
        return 0;
    }

    public int RemoveTemporary(Guid collection, string directory, string name)
    {
        Calls.Add($"remove {directory}");
        return Temp.Remove(directory) ? 0 : 1;
    }

    public void RedrawPlayer() { Calls.Add("redraw"); Redraws++; }
}
