// Skill kits and auto-attack pools of every monster family, from the production providers over the installed game.
// --kits: report + checks (exit 1 on a failure). --kits-dump <file>: one line per family, to diff two checkouts:
//   dotnet run -c Release -p:ProductionRoot=<other checkout>/CombatSimulator -- --kits-dump old.txt
using System.Numerics;
using System.Reflection;
using CombatSimulator;
using CombatSimulator.ActionCombat;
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

/// <summary>The plugin's data manager over a plain Lumina instance (a class: DispatchProxy cannot carry the sheet constraints).</summary>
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

public class LogProxy : DispatchProxy
{
    public readonly List<string> Lines = new(), Warnings = new();
    protected override object? Invoke(MethodInfo? m, object?[]? a)
    {
        var text = string.Join(" ", (a ?? []).Select(x => x is object[] ? "" : x?.ToString()));
        if (m!.Name is "Warning" or "Error") Warnings.Add(text);
        else if (m.Name == "Info") Lines.Add(text);
        return null;
    }
}

internal static class MonsterKits
{
    private const int MaxSkills = 3, AutoPotency = 110;   // Configuration.EnemyMaxMonsterSkills, NpcBehavior.AutoAttackPotency
    private const float NormalWindup = .39f, Hitbox = 0.5f;

    public static int Run(Lumina.GameData game, string[] args)
    {
        IDataManager data = new GameDataManager(game);
        var log = DispatchProxy.Create<IPluginLog, LogProxy>();
        var logged = (LogProxy)(object)log;
        var tracks = new NpcTimelineVfxTrackProvider(data, log);
        // The checkout being dumped may predate the third argument.
        var ctor = typeof(NpcModelActionTimelineProvider).GetConstructors().Single();
        var families = (NpcModelActionTimelineProvider)ctor.Invoke(new object[] { data, log, tracks }.Take(ctor.GetParameters().Length).ToArray());
        var actionData = new ActionDataProvider(data, log, new Configuration());
        var kits = new MonsterActionKitProvider(families, actionData, data, log);
        var models = game.GetExcelSheet<ModelChara>()!;
        var timelines = game.GetExcelSheet<ActionTimeline>()!;
        var getFamily = typeof(NpcModelActionTimelineProvider).GetMethod("GetFamily", BindingFlags.NonPublic | BindingFlags.Instance)!;

        NpcModelActionSelection[] Pool(uint model) { var f = getFamily.Invoke(families, [model])!; return (NpcModelActionSelection[])f.GetType().GetProperty("AttackPool")!.GetValue(f)!; }
        ushort[] Flourish(uint model) { var f = getFamily.Invoke(families, [model])!; return (ushort[])f.GetType().GetProperty("FlourishTimelines")!.GetValue(f)!; }
        string Family(uint model) => models.GetRowOrDefault(model) is { Type: 2 or 3 } r ? $"{(r.Type == 2 ? 'd' : 'm')}{r.Model:D4}" : "";
        string Skill(NpcSkill s)
        {
            var d = actionData.GetActionData(s.ActionId)!;
            return $"{s.Name}#{s.ActionId} {d.Shape} r{s.Radius} w{d.Width} {d.ConeAngleDeg}deg in{d.InnerRadius} cast{s.NativeCastTime} p{s.Potency} cd{s.Cooldown} rng{s.Range} mp{d.MpCost}";
        }

        var byFamily = models.Where(m => m.Type is 2 or 3).GroupBy(m => Family(m.RowId)).ToDictionary(g => g.Key, g => g.First().RowId);
        if (args[0] == "--kits-dump")
        {
            File.WriteAllLines(args[1], byFamily.Select(f =>
                $"{f.Key} | {string.Join("; ", kits.BuildKit(f.Value, MaxSkills, AutoPotency).Select(Skill))} | {string.Join(" ", Pool(f.Value).Select(p => $"{p.ActionId}:{p.TimelineId}"))} | {string.Join(" ", Flourish(f.Value))}"));
            Console.WriteLine($"{byFamily.Count} families dumped, {logged.Warnings.Count} warnings.");
            return 0;
        }
#if KITS
        int checks = 0, failed = 0;
        void Check(bool ok, string what) { checks++; if (!ok) { failed++; Console.WriteLine("FAIL " + what); } }
        var actions = game.GetExcelSheet<Lumina.Excel.Sheets.Action>()!;
        string Key(ushort t) => timelines.GetRow(t).Key.ExtractText();
        (string Text, float Windup, bool Framed) Windup(uint model, ushort timeline, float fallback = NormalWindup)
        {
            var frames = families.ResolveTmbPath(model, timeline) is { } path ? tracks.StrikeFrames(path) : [];
            var w = NpcStrikeTiming.Plan(frames.Length > 0 ? frames[0] : 0, fallback, 0f, 1f, frames.Length > 0).Windup;
            return (frames.Length > 0 ? $"f{string.Join("/", frames)} {w:F2}s" : $"no frame {w:F2}s", w, frames.Length > 0);
        }
        ushort TimelineOf(NpcSkill s) => MotionAction.Is(s.ActionId) ? MotionAction.TimelineOf(s.ActionId) : (ushort)actions.GetRow(s.ActionId).AnimationEnd.RowId;
        string Full(uint model, NpcSkill s) => $"{Skill(s)} [{Key(TimelineOf(s))}, {Windup(model, TimelineOf(s)).Text}]";

        // ---- every family ----
        var pass = new Dictionary<string, List<string>>();
        List<float> skillWindups = new(), autoWindups = new();
        int framelessSkills = 0, inferred = 0;
        var buildMs = new List<double>();
        foreach (var (fam, model) in byFamily)
        {
            var rows = families.GetLinkedActionIds(model).Select(id => MonsterActionRows.ToCandidate(actions.GetRow(id))).ToList();
            var normal = MonsterKitBuilder.Select(rows, MaxSkills);
            var oldPool = rows.Where(c => MonsterKitBuilder.IsAnimationUsable(c)).GroupBy(c => c.TimelineId).Select(g => (g.First().ActionId, g.Key)).ToList();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var kit = kits.BuildKit(model, MaxSkills, AutoPotency);
            buildMs.Add(clock.Elapsed.TotalMilliseconds);
            var pool = Pool(model);

            var kind = normal.Count > 0 ? "rows" : kit.Count == 0 ? "none" : MotionAction.Is(kit[0].ActionId) ? "own motions" : "clamped rows";
            (pass.TryGetValue(kind, out var list) ? list : pass[kind] = new()).Add(fam);
            if (normal.Count > 0)
                Check(kit.Select(s => s.ActionId).SequenceEqual(normal.Select(c => c.ActionId)) &&
                      kit.Zip(normal).All(x => x.First.Radius == (MonsterKitBuilder.IsArea(x.Second) ? x.Second.EffectRange : 0f)), $"{fam}: normal kit changed");
            if (oldPool.Count > 0)
                Check(pool.Select(p => (p.ActionId, p.TimelineId)).SequenceEqual(oldPool) && pool.All(p => !p.MotionOnly), $"{fam}: pool changed");
            else if (rows.Count > 0)
            {
                Check(pool.All(p => p is { ActionId: 0, MotionOnly: true }), $"{fam}: motion pool lends a row");
                foreach (var p in pool)
                {
                    Check(rows.Any(c => c.TimelineId == p.TimelineId && MonsterKitBuilder.IsMotionUsable(c)), $"{fam}: {Key(p.TimelineId)} is not an attack");
                    autoWindups.Add(Windup(model, p.TimelineId).Windup);
                }
                // With no row borrowed, an auto-attack is the plain melee swing.
                Check(EnemyAttackArea.Source(true, null, null) == null, "motion auto has no row area");
            }
            if (kind is "rows" or "none")
                continue;

            Check(kit.Select(s => TimelineOf(s)).Distinct().Count() == kit.Count, $"{fam}: one motion twice");
            Check(kind == "own motions" || kit.Select(s => s.Name).Distinct().Count() == kit.Count, $"{fam}: one move twice");
            foreach (var s in kit)
            {
                var d = actionData.GetActionData(s.ActionId)!;
                var w = Windup(model, TimelineOf(s));
                skillWindups.Add(w.Windup);
                if (!w.Framed) framelessSkills++;
                Check(families.FamilyContainsTimeline(model, TimelineOf(s)) && !MonsterActionRows.TogglesVisibility(Key(TimelineOf(s))), $"{fam}: {s.Name} timeline");
                Check(s.NativeCastTime <= MonsterKitBuilder.MaxCastSeconds && s.Potency is >= 132 and <= 330, $"{fam}: {s.Name} cast/potency");
                // Drawn (TelegraphSystem.SnapshotShape) = hit (HitArea) = the area an ally's use resolves (ActionData).
                var source = new ActionArea(d.Shape, d.CastType, d.Radius, d.Width, d.ConeAngleDeg, d.InnerRadius);
                var drawn = EnemyAttackArea.Snapshot(EnemyAttackArea.Source(false, source, null), s.Radius, Vector3.Zero, Hitbox, new Vector3(0, 0, 3), true, 3f);
                Check(EnemyAttackArea.HitArea(drawn) == drawn, $"{fam}: {s.Name} drawn area is not the hit area");
                Check(s.Radius == d.Radius, $"{fam}: {s.Name} skill radius {s.Radius} != data {d.Radius}");
                if (s.Radius > 0f)
                {
                    var pad = CastTypeMapping.AddsCasterHitbox(d.CastType) ? Hitbox : 0f;
                    Check(!drawn.IsSwing && MathF.Abs(drawn.Radius - s.Radius - pad) < 1e-3f, $"{fam}: {s.Name} drawn r{drawn.Radius}");
                    Check(s.Radius <= (d.Shape == AoeShape.Line ? MonsterKitBuilder.MaxLineLength : MonsterKitBuilder.MaxAreaRadius) &&
                          d.Width <= MonsterKitBuilder.MaxLineWidth && d.InnerRadius < d.Radius, $"{fam}: {s.Name} over the limit");
                    if (d.Shape == AoeShape.Cone)
                    {
                        Check(MathF.Abs(float.RadiansToDegrees(drawn.HalfAngleRad * 2f) - d.ConeAngleDeg) < .01f, $"{fam}: {s.Name} drawn angle");
                        if (CastTypeMapping.ParseConeAngleDeg(actions.GetRow(s.ActionId).Omen.ValueNullable?.Path.ExtractText()) == null && d.ConeAngleDeg != 90f) inferred++;
                    }
                }
                else
                    Check(drawn.IsSwing, $"{fam}: {s.Name} is not a swing");
            }
        }
        if (logged.Warnings.Count > 0) Console.WriteLine("warning: " + logged.Warnings[0][..Math.Min(1500, logged.Warnings[0].Length)]);
        Console.WriteLine($"families (ModelChara type 2/3): {byFamily.Count}");
        foreach (var (k, v) in pass.OrderBy(p => p.Key))
            Console.WriteLine($"  kit from {k}: {v.Count}" + (k is "clamped rows" ? ": " + string.Join(" ", v) : ""));
        var noMotion = pass["none"].Where(f => families.GetLinkedActionIds(byFamily[f]).Count > 0).ToList();
        Console.WriteLine($"  families with Action rows and still no kit: {noMotion.Count}: {string.Join(" ", noMotion)}");
        var motionPools = byFamily.Where(f => Pool(f.Value).Any(p => p.MotionOnly)).Select(f => f.Key).ToList();
        Console.WriteLine($"  auto-attack pool of bare motions: {motionPools.Count}: {string.Join(" ", motionPools)}");
        static string Dist(List<float> x) { x.Sort(); return x.Count == 0 ? "n=0" : $"n={x.Count} min={x[0]:F2} p10={x[x.Count / 10]:F2} med={x[x.Count / 2]:F2} p90={x[x.Count * 9 / 10]:F2} max={x[^1]:F2} (<0.4 s: {x.Count(v => v < .4f)})"; }
        Console.WriteLine($"  new skill windups: {Dist(skillWindups)}, without a strike frame {framelessSkills}; cone angle taken from a sibling motion: {inferred}");
        Console.WriteLine($"  new auto windups:  {Dist(autoWindups)}");
        buildMs.Sort();
        Console.WriteLine($"  time to build one family (first use): median {buildMs[buildMs.Count / 2]:F0} ms, p95 {buildMs[(int)(buildMs.Count * .95)]:F0} ms, max {buildMs[^1]:F0} ms");
        Console.WriteLine("\nclamped kits:");
        foreach (var fam in pass["clamped rows"])
            Console.WriteLine($"  {fam}: {string.Join("; ", kits.BuildKit(byFamily[fam], MaxSkills, AutoPotency).Select(s => Full(byFamily[fam], s)))}");

        // ---- named models ----
        var bases = game.GetExcelSheet<BNpcBase>()!;
        Console.WriteLine();
        foreach (var (label, model) in new (string, uint)[] { ("Zenos", 1778), ("Zenos BNpcBase 6710", 2050), ("Zenos BNpcBase 7332", 1873), ("Ran'jit BNpcBase 10578", 2455),
                     ("Ran'jit BNpcBase 10586", 2456), ("Bakool Ja Ja", 4217), ("Ferae Domitae 7333-7335", 1812), ("Eulmoran soldiers 10582/10598/10599", 548) })
        {
            Console.WriteLine($"{label}: ModelChara {model} {Family(model)}");
            foreach (var s in kits.BuildKit(model, MaxSkills, AutoPotency)) Console.WriteLine("    skill " + Full(model, s));
            Console.WriteLine($"    auto  {string.Join(", ", Pool(model).Select(p => $"{Key(p.TimelineId).Split('/')[^1]} {Windup(model, p.TimelineId).Text}{(p.MotionOnly ? " motion" : "")}"))}");
            if (Family(model).Length > 0)
                Check(kits.BuildKit(model, MaxSkills, AutoPotency).Count > 0 && Pool(model).Length > 0, $"{label} has skills and autos");
        }
        var zenos = kits.BuildKit(1778, MaxSkills, AutoPotency);
        Check(zenos.Where(s => s.Name.EndsWith("Kasumi-giri")).All(s => actionData.GetActionData(s.ActionId)!.ConeAngleDeg == 270f), "Kasumi-giri is a 270 degree cone");
        Check(new uint[] { 2050, 1873 }.All(m => kits.BuildKit(m, MaxSkills, AutoPotency).Select(Skill).SequenceEqual(zenos.Select(Skill))), "every Zenos of the family has one kit");
        foreach (var line in logged.Lines.Where(l => l.StartsWith("MonsterActionKitProvider") && (l.Contains("=1778 ") || l.Contains("=2456 ")))) Console.WriteLine("log: " + line);

        // ---- the battle catalogue ----
        int bosses = 0, human = 0, had = 0, gained = 0;
        var still = new List<string>();
        var gainedBy = new Dictionary<string, int>();
        foreach (var roster in QuestRosterMap.Profiles)
        {
            if (roster.Enemies.Where(e => e.Boss).ToArray() is not { Length: > 0 } lead) continue;
            bosses++;
            var states = lead.Select(e =>
            {
                var model = bases.GetRowOrDefault(e.BaseId)?.ModelChara.RowId ?? 0;
                if (Family(model).Length == 0) return ("human", e);
                if (pass.GetValueOrDefault("rows")?.Contains(Family(model)) == true) return ("had", e);
                return (kits.BuildKit(model, MaxSkills, AutoPotency).Count > 0 ? MotionAction.Is(kits.BuildKit(model, MaxSkills, AutoPotency)[0].ActionId) ? "own motions" : "clamped rows" : "none", e);
            }).ToList();
            if (states.Any(s => s.Item1 is "own motions" or "clamped rows")) { gained++; var k = states.First(s => s.Item1 is "own motions" or "clamped rows").Item1; gainedBy[k] = gainedBy.GetValueOrDefault(k) + 1; }
            else if (states.Any(s => s.Item1 == "none")) still.Add($"{roster.Title}: {string.Join(", ", states.Where(s => s.Item1 == "none").Select(s => $"{s.e.Name} ({s.e.BaseId}, {Family(bases.GetRow(s.e.BaseId).ModelChara.RowId)})"))}");
            else if (states.Any(s => s.Item1 == "had")) had++;
            else human++;
        }
        Console.WriteLine($"\ncatalogue: {QuestRosterMap.Profiles.Length} battles, {bosses} with a boss: boss already had a kit {had}, gains one {gained} ({string.Join(", ", gainedBy.Select(g => $"{g.Key} {g.Value}"))}), monster boss still without {still.Count}, human boss (weapon's job kit, not this change) {human}");
        foreach (var s in still) Console.WriteLine("  still none: " + s);
        Check(logged.Warnings.Count == 0, "warnings: " + string.Join(" | ", logged.Warnings.Take(3)));
        Console.WriteLine($"Monster kits: {checks} checks, {failed} failed.");
        return failed > 0 ? 1 : 0;
#else
        return 0;
#endif
    }
}
