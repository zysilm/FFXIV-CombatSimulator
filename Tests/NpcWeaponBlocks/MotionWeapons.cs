// NPC-only weapons whose model block has no player class: job from the game's weapon motion table.
using System.Reflection;
using CombatSimulator;
using CombatSimulator.Animation;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace CombatSimulator
{
    public class Configuration : IActionDataSettings { public int LightAttackPotency => 120; }
}

namespace CombatSimulator.Core
{
    public static class Services { public static Dalamud.Plugin.IDalamudPluginInterface? PluginInterface => null; }
}

/// <summary>The plugin's data manager over a plain Lumina instance.</summary>
public sealed class GameDataManager(Lumina.GameData game) : IDataManager
{
    public Dalamud.Game.ClientLanguage Language => Dalamud.Game.ClientLanguage.English;
    public Lumina.GameData GameData => game;
    public Lumina.Excel.ExcelModule Excel => game.Excel;
    public bool HasModifiedGameDataFiles => false;
    public bool FileExists(string path) => game.FileExists(path);
    public Lumina.Data.FileResource? GetFile(string path) => game.FileExists(path) ? game.GetFile(path) : null;
    public T? GetFile<T>(string path) where T : Lumina.Data.FileResource => game.GetFile<T>(path);
    public Task<T> GetFileAsync<T>(string path, CancellationToken token) where T : Lumina.Data.FileResource => Task.FromResult(game.GetFile<T>(path)!);
    public Lumina.Excel.ExcelSheet<T> GetExcelSheet<T>(Dalamud.Game.ClientLanguage? language = null, string? name = null) where T : struct, Lumina.Excel.IExcelRow<T> => game.GetExcelSheet<T>()!;
    public Lumina.Excel.SubrowExcelSheet<T> GetSubrowExcelSheet<T>(Dalamud.Game.ClientLanguage? language = null, string? name = null) where T : struct, Lumina.Excel.IExcelSubrow<T> => game.GetSubrowExcelSheet<T>()!;
}

public class SilentLog : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => null;
}

internal static class MotionWeapons
{
    // The level cap; EnemyMaxRealSkills and EnemyMaxMonsterSkills at their defaults.
    private const int Level = 100, MaxSkills = 4, MaxMonsterSkills = 3, AutoPotency = 110;

    /// <summary>A weapon set (a motion code covers the set, not single bodies), what it is (data and rendered model), its job.</summary>
    private sealed record Expected(ushort Set, string What, string Motion, uint Job, NpcAttackStyle Style);

    private static readonly Expected[] Assigned =
    [
        new(1101, "mace", "stf", 6, NpcAttackStyle.Magic),
        new(1201, "two-handed staff", "2st", 24, NpcAttackStyle.Magic),
        new(8002, "gunblade, one hand", "swd", 19, NpcAttackStyle.Auto),
        new(8003, "gunblade, one hand", "swd", 19, NpcAttackStyle.Auto),
        new(8004, "gauntlets of the armour (empty model)", "clw", 20, NpcAttackStyle.Auto),
        new(8007, "long gunblade", "2ax", 21, NpcAttackStyle.Auto),
        new(8009, "spear", "2sp", 22, NpcAttackStyle.Auto),
        new(8015, "two-handed staff", "2st", 24, NpcAttackStyle.Magic),
        new(8019, "magitek hammer", "2ax", 21, NpcAttackStyle.Auto),
        new(8028, "chainsaw sword", "2ax", 21, NpcAttackStyle.Auto),
        new(8030, "katana held as a sword", "swd", 19, NpcAttackStyle.Auto),
        new(8032, "katana", "2kt", 34, NpcAttackStyle.Auto),
        new(8035, "gauntlets of the armour (empty model)", "clw", 20, NpcAttackStyle.Auto),
        new(8037, "spear", "2sp", 22, NpcAttackStyle.Auto),
    ];

    public static void Run(Lumina.GameData game, List<string> failures)
    {
        var jobs = game.GetExcelSheet<ClassJob>()!;
        var models = game.GetExcelSheet<ModelChara>()!;
        var actions = game.GetExcelSheet<Lumina.Excel.Sheets.Action>()!;
        var timelines = game.GetExcelSheet<ActionTimeline>()!;
        var bases = game.GetExcelSheet<BNpcBase>()!;
        string Abbr(uint job) => job == 0 ? "-" : jobs.GetRow(job).Abbreviation.ExtractText();

        IDataManager data = new GameDataManager(game);
        var log = DispatchProxy.Create<IPluginLog, SilentLog>();
        var actionData = new ActionDataProvider(data, log, new Configuration());
        var kits = new JobActionKitProvider(actionData, data, log);
        var monsterKits = new MonsterActionKitProvider(
            new NpcModelActionTimelineProvider(data, log, new NpcTimelineVfxTrackProvider(data, log)), actionData, data, log);
        // As NpcActionProfileProvider.Create asks for it.
        IReadOnlyList<NpcSkill> KitOf(uint job, NpcAttackStyle style) => kits.BuildKit(job, Level, MaxSkills,
            style is not (NpcAttackStyle.Ranged or NpcAttackStyle.Magic), includeAoe: true);

        // Every weapon of the human rows, with the two classifiers side by side: "before" has no motion table.
        bool Human(uint model) => model == 0 || models.GetRowOrDefault(model)?.Type == 1;
        static ulong Weapon(ulong m) => m is uint.MaxValue or ulong.MaxValue ? 0 : m;
        var rows = new List<(string Kind, uint Row, uint Model, ulong Main)>();
        foreach (var b in bases)
            if (Human(b.ModelChara.RowId) && b.NpcEquip.ValueNullable is { } e)
                rows.Add(("BNpc", b.RowId, b.ModelChara.RowId, Weapon(e.ModelMainHand)));
        foreach (var e in game.GetExcelSheet<ENpcBase>()!)
        {
            if (!Human(e.ModelChara.RowId)) continue;
            var main = e.ModelMainHand;
            if (e.NpcEquip.RowId != 0 && e.ModelBody == 0 && e.ModelLegs == 0 && e.NpcEquip.ValueNullable is { } q)
                main = q.ModelMainHand;
            rows.Add(("ENpc", e.RowId, e.ModelChara.RowId, Weapon(main)));
        }
        rows.RemoveAll(r => (ushort)r.Main == 0);

        void Initialize(bool motion) => NpcWeaponClassifier.Initialize(() => game.GetExcelSheet<Item>(), () => jobs, () => models, null,
            motion ? () => game.GetFile(NpcWeaponClassifier.MotionTablePath)?.Data : null);
        Dictionary<ulong, (uint Job, NpcAttackStyle Style)> Classify() => rows.Select(r => r.Main)
            .Concat(game.GetExcelSheet<Item>()!.SelectMany(i => new[] { i.ModelMain, i.ModelSub })).Where(m => (ushort)m != 0).Distinct()
            .ToDictionary(m => m, m => (NpcWeaponClassifier.DetectJobFromPackedWeapon(m), NpcWeaponClassifier.DetectFromPackedWeapon(m)));
        Initialize(false);
        var before = Classify();
        Initialize(true);
        var after = Classify();
        // DemiHuman and Monster models with the same weapons keep the style they had.
        var others = bases.Where(b => !Human(b.ModelChara.RowId)).Select(b => Weapon(b.NpcEquip.ValueNullable?.ModelMainHand ?? 0))
            .Where(m => (ushort)m != 0).Distinct().ToList();
        var othersNow = others.ToDictionary(m => m, m => NpcWeaponClassifier.DetectFromPackedWeapon(m, humanModel: false));
        Initialize(false);
        foreach (var weapon in others)
            if (NpcWeaponClassifier.DetectFromPackedWeapon(weapon) is var was && was != othersNow[weapon])
                failures.Add($"weapon {(ushort)weapon} on a non-human model: style {was} before, {othersNow[weapon]} now");
        Initialize(true);

        foreach (var (weapon, was) in before)
            if (was != after[weapon] && (was.Job != 0 || was.Style != NpcAttackStyle.Auto || after[weapon].Job == 0))
                failures.Add($"weapon {(ushort)weapon}/{(ushort)(weapon >> 16)} resolved to {was}, now {after[weapon]}");
        var changed = before.Where(w => w.Value != after[w.Key]).Select(w => w.Key).ToHashSet();
        Console.WriteLine();
        Console.WriteLine($"Motion table: {before.Count} distinct weapons (human BNpc/ENpc rows and items), {changed.Count} gain a job, " +
                          $"{before.Count(w => w.Value.Job != 0)} had one and keep it.");
        foreach (var kind in new[] { "BNpc", "ENpc" })
        {
            var of = rows.Where(r => r.Kind == kind).ToList();
            Console.WriteLine($"{kind}: {of.Count} armed human rows, without a job {of.Count(r => before[r.Main].Job == 0)} -> {of.Count(r => after[r.Main].Job == 0)}.");
        }

        foreach (var set in changed.Select(w => (ushort)w).Distinct())
            if (Assigned.All(a => a.Set != set))
                failures.Add($"weapon set {set} gains job {after[changed.First(w => (ushort)w == set)]}, not in the reviewed list");

        Console.WriteLine();
        Console.WriteLine("| Set | What | Motion | Job | Style | BNpc | ENpc | Kit |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var a in Assigned)
        {
            var job = NpcWeaponClassifier.DetectJobFromPackedWeapon(a.Set);
            var style = NpcWeaponClassifier.DetectFromPackedWeapon(a.Set);
            var motion = NpcWeaponClassifier.DescribeNpcOnlyWeapon(a.Set)?.Motion;
            if (job != a.Job || style != a.Style || motion != a.Motion)
                failures.Add($"{a.Set}: job {job} style {style} motion {motion}, expected {a}");
            var kit = KitOf(job, style);
            if (kit.Count == 0)
                failures.Add($"{a.Set}: job {job} has no kit");
            // Weaponskill motions are named after the stance they belong to; one of another stance would not play.
            foreach (var skill in kit)
            {
                var key = timelines.GetRowOrDefault((uint)Math.Max(0, (int)actions.GetRow(skill.ActionId).AnimationEnd.RowId))?.Key.ExtractText() ?? "";
                if (key.StartsWith("ws/bt_") && (!key.StartsWith($"ws/bt_{a.Motion}_") ||
                        !game.FileExists($"chara/human/c0101/animation/a0001/{key.Split('/')[1]}/{key}.pap")))
                    failures.Add($"{a.Set}: {skill.Name} plays {key}, not a motion of the {a.Motion} stance");
            }
            Console.WriteLine($"| {a.Set} | {a.What} | {motion} | {job} {Abbr(job)} | {style} | " +
                              $"{rows.Count(r => r.Kind == "BNpc" && (ushort)r.Main == a.Set)} | {rows.Count(r => r.Kind == "ENpc" && (ushort)r.Main == a.Set)} | " +
                              $"{string.Join(", ", kit.Select(s => s.Name))} |");
        }

        Console.WriteLine("Still without a job, BNpc: " + string.Join(", ", rows.Where(r => r.Kind == "BNpc" && after[r.Main].Job == 0)
            .GroupBy(r => $"{(ushort)r.Main}/{(ushort)(r.Main >> 16)}").Select(g => $"{g.Key} ({g.Count()})")));

        // A human model with a job no longer asks for the kit of its model family: nobody may lose one that way.
        var lost = rows.Where(r => changed.Contains(r.Main) && r.Model != 0).Select(r => r.Model).Distinct()
            .Where(m => monsterKits.BuildKit(m, MaxMonsterSkills, AutoPotency).Count > 0).ToList();
        if (lost.Count > 0)
            failures.Add($"human models that had a family kit before: {string.Join(", ", lost)}");

        // The battle catalogue: human enemies, skills before and after.
        int Skills(uint baseId, Dictionary<ulong, (uint Job, NpcAttackStyle Style)> classes)
        {
            var row = bases.GetRow(baseId);
            var main = Weapon(row.NpcEquip.ValueNullable?.ModelMainHand ?? 0);
            if ((ushort)main == 0)
                return KitOf(NpcWeaponClassifier.MonkJobId, NpcAttackStyle.Auto).Count; // default fists
            var (job, style) = classes[main];
            return job != 0 ? KitOf(job, style).Count : monsterKits.BuildKit(row.ModelChara.RowId, MaxMonsterSkills, AutoPotency).Count;
        }
        var enemies = QuestRosterMap.Profiles.SelectMany(p => p.Enemies)
            .Where(e => bases.GetRowOrDefault(e.BaseId) is { } b && Human(b.ModelChara.RowId)).ToList();
        foreach (var (what, list) in new[] { ("bosses", enemies.Where(e => e.Boss)), ("enemies", enemies) })
        {
            var distinct = list.Select(e => (e.BaseId, e.Name)).Distinct().ToList();
            var none = distinct.Where(e => Skills(e.BaseId, after) == 0).ToList();
            Console.WriteLine($"Battle catalogue, human {what}: {distinct.Count}; without skills {distinct.Count(e => Skills(e.BaseId, before) == 0)} -> {none.Count}" +
                              (none.Count == 0 ? "." : ": " + string.Join(", ", none.Select(e => $"{e.Name} {e.BaseId}"))));
            Console.WriteLine("  gained: " + string.Join(", ", distinct.Where(e => Skills(e.BaseId, before) == 0 && Skills(e.BaseId, after) > 0)
                .Select(e => $"{e.Name} {e.BaseId} {Abbr(after[Weapon(bases.GetRow(e.BaseId).NpcEquip.Value.ModelMainHand)].Job)}")));
        }
        var allies = QuestRosterMap.Profiles.SelectMany(p => p.Allies).Select(a => (a.BaseId, a.Name)).Distinct()
            .Where(a => bases.GetRowOrDefault(a.BaseId) is { } b && Human(b.ModelChara.RowId)).ToList();
        Console.WriteLine($"Battle catalogue, human allies: {allies.Count}; without skills {allies.Count(a => Skills(a.BaseId, before) == 0)} -> " +
                          string.Join(", ", allies.Where(a => Skills(a.BaseId, after) == 0).Select(a => $"{a.Name} {a.BaseId}")));
        foreach (var (baseId, name) in new[] { (10582u, "Eulmoran soldier"), (13894u, "Vergilia van Corculum") })
            if (Skills(baseId, before) != 0 || Skills(baseId, after) == 0)
                failures.Add($"{name} {baseId}: {Skills(baseId, before)} skills before, {Skills(baseId, after)} now");
    }
}
