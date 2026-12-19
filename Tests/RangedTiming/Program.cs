// Ranged / caster enemy attack timing, read from the installed game's TMB + AVFX files.
// Research tool; section 5 (strike frame A/B) exits 1 on a regression. Run: dotnet run --project Tests/RangedTiming -c Release [-- --dump <tmbPath>]
// Monster kits and attack pools of every family, and the checks on them (MonsterKits.cs): [-- --kits] / [-- --kits-dump <file>]
// Frames are TMB frames (30 fps). AVFX binder Life / COF keys are printed raw: neither turned out to encode the flight time (see report).
using System.Buffers.Binary;
using System.Text;
using CombatSimulator.Npcs;
using Lumina.Excel.Sheets;
using LAction = Lumina.Excel.Sheets.Action;

var sqpack = Environment.GetEnvironmentVariable("FFXIV_SQPACK") ??
    @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
if (!Directory.Exists(sqpack)) { Console.WriteLine("Game data not found (set FFXIV_SQPACK)."); return 0; }
using var game = new Lumina.GameData(sqpack);
if (args.Length >= 1 && args[0].StartsWith("--kits"))
    return MonsterKits.Run(game, args);
var actions = game.GetExcelSheet<LAction>()!;
var timelines = game.GetExcelSheet<ActionTimeline>()!;
var jobs = game.GetExcelSheet<ClassJob>()!;
var models = game.GetExcelSheet<ModelChara>()!;

var tmbCache = new Dictionary<string, Tmb?>(StringComparer.OrdinalIgnoreCase);
var avfxCache = new Dictionary<string, Avfx>(StringComparer.OrdinalIgnoreCase);

if (args.Length >= 2 && args[0] == "--dump")
{
    PrintTmb(args[1]);
    return 0;
}

// ---- 0. Columns that could carry projectile timing ----
Console.WriteLine("== Action / ActionTimeline columns (names only) ==");
Console.WriteLine("Action: " + string.Join(", ", typeof(LAction).GetProperties().Select(p => p.Name)));
Console.WriteLine("ActionTimeline: " + string.Join(", ", typeof(ActionTimeline).GetProperties().Select(p => p.Name)));

string? TmbPathOf(uint timelineId, string? family = null)
{
    if (timelineId == 0 || timelines.GetRowOrDefault(timelineId) is not { } tl) return null;
    var key = tl.Key.ExtractText();
    if (string.IsNullOrWhiteSpace(key)) return null;
    if (key.Contains("[SKL_ID]"))
    {
        if (family == null) return null;
        key = key.Replace("[SKL_ID]", family);
    }
    var path = $"chara/action/{key}.tmb";
    return game.FileExists(path) ? path : null;
}

// ---- 1. Auto-attacks 7 / 8 ----
Console.WriteLine("\n== Auto-attack rows ==");
foreach (var id in new uint[] { 7, 8 })
{
    var a = actions.GetRow(id);
    var p = TmbPathOf(a.AnimationEnd.RowId);
    Console.WriteLine($"Action {id} '{a.Name}' AnimationEnd={a.AnimationEnd.RowId} key={timelines.GetRowOrDefault(a.AnimationEnd.RowId)?.Key.ExtractText()} -> {p}");
    if (p != null) PrintTmb(p);
}
foreach (var key in new[] { "battle/auto_attack_shot1", "battle/auto_attack_shot2", "battle/auto_attack_shot3" })
    if (game.FileExists($"chara/action/{key}.tmb")) { Console.WriteLine(key); PrintTmb($"chara/action/{key}.tmb"); }

// ---- 2. Humanoid ranged / caster GCD pool per job (JobActionKitProvider filter, minus potency ranking) ----
Console.WriteLine("\n== Humanoid ranged/caster GCD damage pool by job ==");
var jobRows = new List<Row>();
var rangedJobs = new[] { "BRD", "MCH", "DNC", "BLM", "SMN", "RDM", "PCT", "WHM", "SCH", "AST", "SGE" };
foreach (var abbr in rangedJobs)
{
    var job = jobs.First(j => j.Abbreviation.ExtractText() == abbr);
    var parent = job.ClassJobParent.ValueNullable?.Abbreviation.ExtractText() ?? abbr;
    var rows = new List<Row>();
    foreach (var a in actions)
    {
        if (!a.IsPlayerAction || a.IsRoleAction || a.ClassJobLevel < 1 || a.ClassJobLevel > 100) continue;
        if (a.AttackType.RowId == 0 || !a.CanTargetHostile) continue;
        if (a.ActionCategory.RowId is not (2 or 3)) continue;
        if (a.ClassJobCategory.ValueNullable is not { } cjc || !(HasJob(cjc, abbr) || HasJob(cjc, parent))) continue;
        var magic = a.AttackType.RowId == 5;
        if (!magic && a.Range <= 5) continue;
        var path = TmbPathOf(a.AnimationEnd.RowId);
        rows.Add(Analyse(abbr, a, path));
    }
    jobRows.AddRange(rows);
    Summ($"{abbr} ({rows.Count} rows)", rows);
}
Summ("ALL humanoid", jobRows);
Console.WriteLine("  humanoid rows with Cast100ms>0: " + jobRows.Count(r => r.Cast > 0) +
                  $", AnimationStart(cast loop)!=0: {jobRows.Count(r => r.HasCastLoop)}");
Console.WriteLine("  sample rows:");
foreach (var r in jobRows.Where(r => r.Tmb != null).Take(400).Where((_, i) => i % 6 == 0))
    Console.WriteLine("    " + r);

// ---- 3. Monster families: model-family attack pool (borrowed auto rows) + kit candidates ----
Console.WriteLine("\n== Monster family rows (attack pool + kit-usable), Range > 5 ==");
var famRows = new List<Row>();
var seenFamilies = new HashSet<string>();
var timelineByPrefix = timelines.Where(t => t.RowId <= ushort.MaxValue)
    .Select(t => (t.RowId, Key: t.Key.ExtractText()))
    .Where(t => t.Key.StartsWith("mon_sp/")).ToList();
var linkedByTimeline = actions.Where(a => a.AnimationEnd.RowId is > 0 and <= ushort.MaxValue)
    .GroupBy(a => a.AnimationEnd.RowId).ToDictionary(g => g.Key, g => g.ToList());
int families = 0, poolRows = 0;
foreach (var m in models)
{
    if (m.Type is not (2 or 3)) continue;
    var fam = $"{(m.Type == 2 ? 'd' : 'm')}{m.Model:D4}";
    if (!seenFamilies.Add(fam)) continue;
    var prefix = $"mon_sp/{fam}/";
    var tls = timelineByPrefix.Where(t => t.Key.StartsWith(prefix)).Select(t => t.RowId).ToHashSet();
    if (tls.Count == 0) continue;
    families++;
    var linked = tls.SelectMany(t => linkedByTimeline.GetValueOrDefault(t) ?? new()).ToList();
    foreach (var a in linked)
    {
        var c = MonsterActionRows.ToCandidate(a);
        var pool = MonsterKitBuilder.IsAnimationUsable(c);
        var kit = MonsterKitBuilder.IsUsable(c);
        if (!pool && !kit) continue;
        poolRows++;
        if (a.Range <= 5) continue; // melee reach: contact = swing frame, not a projectile
        var r = Analyse(fam + (pool ? "/pool" : "") + (kit ? "/kit" : ""), a, TmbPathOf(a.AnimationEnd.RowId));
        famRows.Add(r);
    }
}
Console.WriteLine($"families with literal timelines={families}, usable rows={poolRows}, of which Range>5: {famRows.Count}");
Summ("monster Range>5 rows", famRows);
Summ("monster Range>5 rows WITH projectile VFX", famRows.Where(r => r.ProjFrame >= 0).ToList());
Summ("monster Range>5 single-target (CastType 1)", famRows.Where(r => r.CastType == 1).ToList());
Summ("monster Range>5 in borrowed auto-attack pool", famRows.Where(r => r.Group.Contains("/pool")).ToList());
Summ("monster Range>5 kit-usable", famRows.Where(r => r.Group.Contains("/kit")).ToList());
Console.WriteLine($"  families with >=1 Range>5 row: {famRows.Select(r => r.Group.Split('/')[0]).Distinct().Count()}, with a projectile row: {famRows.Where(r => r.ProjFrame >= 0).Select(r => r.Group.Split('/')[0]).Distinct().Count()}");
Console.WriteLine("  sample monster rows with projectile:");
foreach (var r in famRows.Where(r => r.ProjFrame >= 0).Take(240).Where((_, i) => i % 8 == 0))
    Console.WriteLine("    " + r);

// ---- 4. Flight: projectile binder life vs (fly text - projectile spawn) ----
Console.WriteLine("\n== Flight check: C011 - projectile C012 frame vs projectile AVFX binder Life ==");
var all = jobRows.Concat(famRows).Where(r => r.ProjFrame >= 0 && r.FlyFrame >= 0 && r.ProjLife > 0).ToList();
Console.WriteLine($"rows={all.Count}");
var ratio = all.Select(r => (r.FlyFrame - r.ProjFrame) / (double)r.ProjLife).Where(x => x > 0).ToList();
Console.WriteLine($"  (fly-proj)/life: n={ratio.Count} median={Pct(ratio, .5):F2} p10={Pct(ratio, .1):F2} p90={Pct(ratio, .9):F2}");
var gap = all.Select(r => (double)(r.FlyFrame - r.ProjFrame)).ToList();
Console.WriteLine($"  fly-proj frames: median={Pct(gap, .5)} p10={Pct(gap, .1)} p90={Pct(gap, .9)} min={gap.Min()} max={gap.Max()}");
var lives = all.Select(r => (double)r.ProjLife).ToList();
Console.WriteLine($"  binder life: median={Pct(lives, .5)} p10={Pct(lives, .1)} p90={Pct(lives, .9)}");
var arr = jobRows.Concat(famRows).Where(r => r.ProjFrame >= 0 && r.FlyFrame >= 0 && r.ProjArrive >= 0).ToList();
Console.WriteLine($"  [inconclusive: COF key layout unverified] rows with COF key >=0.99: {arr.Count}/{jobRows.Concat(famRows).Count(r => r.ProjFrame >= 0)}");
if (arr.Count > 0)
{
    var dlt = arr.Select(r => (double)(r.ProjFrame + r.ProjArrive - r.FlyFrame)).ToList();
    Console.WriteLine($"  (proj + cofArrive) - fly, frames: median={Pct(dlt, .5)} p10={Pct(dlt, .1)} p90={Pct(dlt, .9)}; |d|<=3: {dlt.Count(x => Math.Abs(x) <= 3)}; |d|<=3 if avfx were 60fps: {arr.Count(r => Math.Abs(r.ProjFrame + r.ProjArrive / 2.0 - r.FlyFrame) <= 3)}");
    var ar = arr.Select(r => (double)r.ProjArrive).ToList();
    Console.WriteLine($"  cofArrive: median={Pct(ar, .5)} p10={Pct(ar, .1)} p90={Pct(ar, .9)}");
}
var imp = jobRows.Concat(famRows).Where(r => r.ProjFrame >= 0 && r.ImpactFrame >= 0 && r.FlyFrame >= 0).ToList();
Console.WriteLine($"  rows with projectile+impact+flytext={imp.Count}; |impact-fly|<=4: {imp.Count(r => Math.Abs(r.ImpactFrame - r.FlyFrame) <= 4)}; impact>proj: {imp.Count(r => r.ImpactFrame > r.ProjFrame)}");
var noProj = jobRows.Concat(famRows).Where(r => r.Tmb != null && r.ProjFrame < 0).ToList();
Console.WriteLine($"  rows without projectile VFX: {noProj.Count}; with impact: {noProj.Count(r => r.ImpactFrame >= 0)}; |impact-fly|<=4: {noProj.Count(r => r.ImpactFrame >= 0 && r.FlyFrame >= 0 && Math.Abs(r.ImpactFrame - r.FlyFrame) <= 4)}");
var allRows = jobRows.Concat(famRows).Where(r => r.Tmb != null).ToList();
Console.WriteLine($"  TMAC ability delay values (all analysed rows): " + string.Join(", ", allRows.SelectMany(r => r.Tmb!.AbilityDelays).GroupBy(x => x).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key}x{g.Count()}")));

// ---- 5. Strike frame A/B: every monster timeline a windup can play (attack pools + kits, all ranges) ----
// Old = the rule before the projectile strike frame (a projectile rejected the timeline: fixed windup);
// new = production NpcStrikeTiming. Windup = NpcStrikeTiming.Plan with the Normal fixed windup (0.39 s).
Console.WriteLine("\n== Strike frame A/B (old rule vs production) ==");
var abRows = new List<AbRow>();
var famSeen = new HashSet<string>();
var allMonTimelines = timelines.Where(t => t.RowId <= ushort.MaxValue)
    .Select(t => (Id: (ushort)t.RowId, Key: t.Key.ExtractText())).ToList();
const string templatePrefix = "mon_sp/[SKL_ID]/mon_sp";
foreach (var m in models)
{
    if (m.Type is not (2 or 3)) continue;
    var fam = $"{(m.Type == 2 ? 'd' : 'm')}{m.Model:D4}";
    if (!famSeen.Add(fam)) continue;
    var prefix = $"mon_sp/{fam}/";
    var tls = allMonTimelines.Where(t => t.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    if (tls.Count == 0)
    {
        // Skeleton-template tier: generic mon_sp/[SKL_ID]/mon_spNNN rows whose family TMB exists (ActionId 0).
        foreach (var t in allMonTimelines.Where(t => t.Key.StartsWith(templatePrefix, StringComparison.OrdinalIgnoreCase)))
        {
            var suffix = t.Key[templatePrefix.Length..];
            if (suffix.Length != 3 || !int.TryParse(suffix, out var idx)) continue;
            var path = $"chara/action/{prefix}mon_sp{idx:D3}.tmb";
            if (game.FileExists(path)) abRows.Add(Ab(fam, "template", 0, "", path, null));
        }
        continue;
    }
    var tlSet = tls.Select(t => t.Id).ToHashSet();
    var linkedRows = actions.Where(a => a.AnimationEnd.RowId <= ushort.MaxValue && tlSet.Contains((ushort)a.AnimationEnd.RowId)).ToList();
    if (linkedRows.Count == 0)
    {
        // Family-fallback tier: every family timeline, no Action row (ActionId 0).
        foreach (var t in tls)
        {
            var path = $"chara/action/{t.Key}.tmb";
            if (game.FileExists(path)) abRows.Add(Ab(fam, "fallback", 0, "", path, null));
        }
        continue;
    }
    foreach (var a in linkedRows)
    {
        var c = MonsterActionRows.ToCandidate(a);
        var pool = MonsterKitBuilder.IsAnimationUsable(c);
        var kit = MonsterKitBuilder.IsUsable(c);
        if (!pool && !kit) continue;
        var path = TmbPathOf(a.AnimationEnd.RowId);
        if (path == null) continue;
        abRows.Add(Ab(fam, (pool ? "pool" : "") + (pool && kit ? "+" : "") + (kit ? "kit" : ""), a.RowId, a.Name.ExtractText(), path, a));
    }
}
var abTmbs = abRows.Select(r => r.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
Console.WriteLine($"entries={abRows.Count} (rows: pool/kit {abRows.Count(r => r.ActionId != 0)}, family-fallback {abRows.Count(r => r.Tier == "fallback")}, skeleton-template {abRows.Count(r => r.Tier == "template")}); distinct TMBs={abTmbs}");
var proj = abRows.Where(r => r.Projectile).ToList();
var nonProj = abRows.Where(r => !r.Projectile).ToList();
var changed = abRows.Where(r => !r.Old.SequenceEqual(r.New)).ToList();
Console.WriteLine($"changed: {changed.Count}/{abRows.Count} — projectile {changed.Count(r => r.Projectile)}/{proj.Count}, non-projectile {changed.Count(r => !r.Projectile)}/{nonProj.Count}");
Console.WriteLine($"projectile entries: old frame present {proj.Count(r => r.Old.Length > 0)}; new frame == C011 {proj.Count(r => r.New.Length == 1 && r.New[0] == r.Fly)}; " +
                  $"new frame != C011 {proj.Count(r => r.New.Length > 0 && !(r.New.Length == 1 && r.New[0] == r.Fly))}; " +
                  $"no frame (fixed windup) {proj.Count(r => r.New.Length == 0)} (C011 > 45: {proj.Count(r => r.New.Length == 0 && r.Fly > 45)}, C011 < 9: {proj.Count(r => r.New.Length == 0 && r.Fly is >= 0 and < 9)}, no C011: {proj.Count(r => r.Fly < 0)}, multi C011: {proj.Count(r => r.FlyCount > 1)})");
foreach (var r in proj.Where(r => r.New.Length == 0).Take(40))
    Console.WriteLine("    projectile kept on fixed windup: " + r);
foreach (var r in changed.Where(r => !r.Projectile))
    Console.WriteLine("    NON-PROJECTILE CHANGED: " + r);
Console.WriteLine($"projectile rows (Action rows only, as counted in section 3 for Range>5): {proj.Count(r => r.ActionId != 0)}, Range>5: {proj.Count(r => r.Row is { } a && a.Range > 5)}");

string Dist(IEnumerable<float> xs, bool seconds = true)
{
    var l = xs.Select(x => (double)x).ToList();
    if (l.Count == 0) return "n=0";
    return $"n={l.Count} min={l.Min():F2} p10={Pct(l, .1):F2} med={Pct(l, .5):F2} p90={Pct(l, .9):F2} max={l.Max():F2}" + (seconds ? $" (<0.4 s: {l.Count(x => x < .4)})" : "");
}
Console.WriteLine("windup seconds (speed 1, Normal fixed windup 0.39 s):");
Console.WriteLine($"  all entries      old: {Dist(abRows.Select(r => r.OldWindup))}");
Console.WriteLine($"  all entries      new: {Dist(abRows.Select(r => r.NewWindup))}");
Console.WriteLine($"  projectile       old: {Dist(proj.Select(r => r.OldWindup))}");
Console.WriteLine($"  projectile       new: {Dist(proj.Select(r => r.NewWindup))}");
Console.WriteLine($"  attack pools (pool rows, fallback, template) old: {Dist(abRows.Where(r => r.Tier != "kit").Select(r => r.OldWindup))}");
Console.WriteLine($"  attack pools (pool rows, fallback, template) new: {Dist(abRows.Where(r => r.Tier != "kit").Select(r => r.NewWindup))}");
Console.WriteLine($"  kit rows         old: {Dist(abRows.Where(r => r.Tier.Contains("kit")).Select(r => r.OldWindup))}");
Console.WriteLine($"  kit rows         new: {Dist(abRows.Where(r => r.Tier.Contains("kit")).Select(r => r.NewWindup))}");
// Counter multiplier N (PlayerCounterRules: closes/s = 1 / windup mapped linearly, 2.0 s → 1.5, 0.3 s → 4.0).
static float CounterN(float windup) { float s = 1f / windup, lo = 1f / 2f, hi = 1f / .3f; return 1.5f + 2.5f * Math.Clamp((s - lo) / (hi - lo), 0f, 1f); }
Console.WriteLine($"  projectile counter ×N old: {Dist(proj.Select(r => CounterN(r.OldWindup)), false)}");
Console.WriteLine($"  projectile counter ×N new: {Dist(proj.Select(r => CounterN(r.NewWindup)), false)}");

// Alternative considered: "C011 when present (9..45), else the existing cue logic" for every timeline.
var altDiff = nonProj.Where(r => r.Fly is >= 9 and <= 45 && r.FlyCount == 1 && !(r.New.Length == 1 && r.New[0] == r.Fly)).ToList();
Console.WriteLine($"alternative 'C011 first' would change {altDiff.Count}/{nonProj.Count} non-projectile entries: " +
                  $"from a target-effect frame within 4 f {altDiff.Count(r => r.New.Length == 1 && Math.Abs(r.New[0] - r.Fly) <= 4)}, " +
                  $"from a multi-contact burst {altDiff.Count(r => r.New.Length > 1)}, from a motion cue {altDiff.Count(r => r.New.Length == 1 && Math.Abs(r.New[0] - r.Fly) > 4)}, " +
                  $"from the fixed windup {altDiff.Count(r => r.New.Length == 0)}");
var near = nonProj.Where(r => r.New.Length == 1 && r.Fly >= 0).ToList();
Console.WriteLine($"non-projectile entries with one strike frame: {near.Count}; == C011 {near.Count(r => r.New[0] == r.Fly)}, within 4 f {near.Count(r => Math.Abs(r.New[0] - r.Fly) <= 4)}, further {near.Count(r => Math.Abs(r.New[0] - r.Fly) > 4)}");
foreach (var r in near.Where(r => Math.Abs(r.New[0] - r.Fly) > 4).Take(10))
    Console.WriteLine("    strike frame away from C011 (motion cue): " + r);

// Projectile VFX at the strike (offline model of AnimationController): an Action row's family timeline launches
// its projectile events during the windup (LaunchWindupProjectiles); the VFX-only strike spawns the row's
// AnimationEnd/ActionTimelineHit AVFX (ActionDataProvider: every .avfx string of those TMBs) minus what was launched.
int launchRows = 0, strikeHadProjectile = 0, strikeStillProjectile = 0, ownedRows = 0;
foreach (var r in proj)
{
    var launched = ReadTmb(r.Path)!.Entries.Where(e => e.Vfx != null && ReadAvfx(e.Vfx).Projectile).Select(e => e.Vfx!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    if (r.ActionId == 0) { ownedRows++; continue; }   // ActionId 0: the timeline owns all VFX, the strike spawns none
    launchRows++;
    var a = r.Row!.Value;
    var strike = new List<string>();
    var endKey = timelines.GetRowOrDefault(a.AnimationEnd.RowId)?.Key.ExtractText();
    if (!string.IsNullOrEmpty(endKey) && !endKey.Contains("[SKL_ID]")) strike.AddRange(TmbAvfx($"chara/action/{endKey}.tmb"));
    var hitKey = a.ActionTimelineHit.ValueNullable?.Key.ExtractText();
    if (!string.IsNullOrEmpty(hitKey) && !hitKey.Contains("[SKL_ID]") && !hitKey.Contains("normal_hit")) strike.AddRange(TmbAvfx($"chara/action/{hitKey}.tmb"));
    if (strike.Any(p => ReadAvfx(p).Projectile)) strikeHadProjectile++;
    if (strike.Where(p => !launched.Contains(p)).Any(p => ReadAvfx(p).Projectile)) strikeStillProjectile++;
}
Console.WriteLine($"projectile VFX: Action rows {launchRows} (windup launches the projectile at its C012 frame); strike spawned a projectile before the change: {strikeHadProjectile}; " +
                  $"strike still spawns one after dropping the launched paths: {strikeStillProjectile}; ActionId-0 timelines {ownedRows} (timeline owns all VFX, unchanged)");
var land = proj.Select(r => (r, p: ReadTmb(r.Path)!.Entries.Where(e => e.Vfx != null && ReadAvfx(e.Vfx).Projectile).Select(e => e.Frame).DefaultIfEmpty(-1).Min()))
    .Where(x => x.p >= 0 && x.r.New.Length == 1).Select(x => (double)(x.r.New[0] - x.p)).ToList();
Console.WriteLine($"projectile launch → strike (new), frames: n={land.Count} min={land.DefaultIfEmpty(0).Min()} med={Pct(land, .5)} p90={Pct(land, .9)} max={land.DefaultIfEmpty(0).Max()}; launch after strike: {land.Count(x => x < 0)}");
foreach (var r in proj.Where(r => r.New.Length == 1 && ReadTmb(r.Path)!.Entries.Any(e => e.Vfx != null && ReadAvfx(e.Vfx).Projectile && e.Frame > r.New[0])))
    Console.WriteLine("    a projectile event after the strike frame: " + r + " events: " +
                      string.Join(" ", ReadTmb(r.Path)!.Entries.Where(e => e.Vfx != null && ReadAvfx(e.Vfx).Projectile).Select(e => $"f{e.Frame}")));
foreach (var id in new uint[] { 595, 1687 })
    foreach (var r in abRows.Where(r => r.ActionId == id))
        Console.WriteLine($"  Gyges check: {r}");
// Guards of this change: non-projectile timelines keep their frames, a projectile's strike is its C011 or the
// fixed windup, and the strike never launches a projectile the windup already launched.
var abFail = changed.Any(r => !r.Projectile) || strikeStillProjectile > 0 ||
             proj.Any(r => r.New.Length > 0 && !(r.New.Length == 1 && r.New[0] == r.Fly));
Console.WriteLine(abFail ? "Strike frame A/B: FAIL" : "Strike frame A/B: PASS");
if (abFail) return 1;
return 0;

// ================= helpers =================
Row Analyse(string group, in LAction a, string? path)
{
    var t = path == null ? null : ReadTmb(path);
    var r = new Row
    {
        Group = group, Id = a.RowId, Name = a.Name.ExtractText(), Path = path, Tmb = t,
        Cast = a.Cast100ms / 10f, CastType = a.CastType, Range = a.Range,
        HasCastLoop = a.AnimationStart.RowId != 0,
    };
    if (t == null) return r;
    r.Length = t.Length;
    r.ProdFrames = ProductionFrames(path!, out r.ProdRejected);
    var fly = t.Entries.Where(e => e.Magic == "C011" && e.Enabled).Select(e => e.Frame).ToList();
    r.FlyFrame = fly.Count > 0 ? fly.Min() : -1;
    r.FlyCount = fly.Count;
    foreach (var e in t.Entries.Where(e => e.Magic is "C012" or "C173" && e.Vfx != null))
    {
        var v = ReadAvfx(e.Vfx!);
        if (v.Projectile && (r.ProjFrame < 0 || e.Frame < r.ProjFrame)) { r.ProjFrame = e.Frame; r.ProjLife = v.ProjectileLife; r.ProjArrive = v.Arrive; r.ProjPath = e.Vfx; }
        if (v.Impact && (r.ImpactFrame < 0 || e.Frame < r.ImpactFrame)) r.ImpactFrame = e.Frame;
    }
    return r;
}

void Summ(string label, List<Row> rows)
{
    var withTmb = rows.Where(r => r.Tmb != null).ToList();
    string D(IEnumerable<int> xs)
    {
        var l = xs.Where(x => x >= 0).Select(x => (double)x).ToList();
        return l.Count == 0 ? "n=0" : $"n={l.Count} med={Pct(l, .5)}f({Pct(l, .5) / 30:F2}s) p90={Pct(l, .9)}f({Pct(l, .9) / 30:F2}s) max={l.Max()}f";
    }
    Console.WriteLine($"{label}: tmb={withTmb.Count}/{rows.Count}, projectile={withTmb.Count(r => r.ProjFrame >= 0)}, castLoop={rows.Count(r => r.HasCastLoop)}, cast>0={rows.Count(r => r.Cast > 0)}");
    Console.WriteLine($"    flytext C011: {D(withTmb.Select(r => r.FlyFrame))}; multiFly={withTmb.Count(r => r.FlyCount > 1)}");
    Console.WriteLine($"    projectile C012: {D(withTmb.Select(r => r.ProjFrame))}");
    Console.WriteLine($"    target impact C012: {D(withTmb.Select(r => r.ImpactFrame))}");
    Console.WriteLine($"    timeline length: {D(withTmb.Select(r => r.Length))}");
    // Visible hit = the later of fly text and the first target-bound impact VFX that is not before the fly text - 4.
    var hit = withTmb.Where(r => r.FlyFrame >= 0)
        .Select(r => r.ImpactFrame > r.FlyFrame ? r.ImpactFrame : r.FlyFrame).ToList();
    Console.WriteLine($"    visible hit max(C011, impact): {D(hit)}");
    var fly = withTmb.Where(r => r.FlyFrame >= 0).Select(r => r.FlyFrame).ToList();
    if (fly.Count > 0)
        Console.WriteLine($"    C011 beyond windup: >0.6s {fly.Count(f => f > 18)}/{fly.Count}, >0.39s {fly.Count(f => f > 11.7)}, >0.3s {fly.Count(f => f > 9)}; " +
                          $"in NpcStrikeTiming range 9..45: {fly.Count(f => f is >= 9 and <= 45)}, 9..60: {fly.Count(f => f is >= 9 and <= 60)}");
    var prod = withTmb.Where(r => r.ProdFrames.Length > 0).ToList();
    Console.WriteLine($"    production strike frame today: has frame {prod.Count}/{withTmb.Count} (rejected as projectile {withTmb.Count(r => r.ProdRejected)}); " +
                      $"frame==C011 {prod.Count(r => r.ProdFrames[0] == r.FlyFrame)}, |frame-C011|<=4 {prod.Count(r => Math.Abs(r.ProdFrames[0] - r.FlyFrame) <= 4)}");
    var miss = withTmb.Where(r => r.ProdFrames.Length == 0 && r.FlyFrame >= 0).Select(r => (double)r.FlyFrame).ToList();
    if (miss.Count > 0)
        Console.WriteLine($"    rows WITHOUT a production frame (fixed windup today): n={miss.Count}, their C011 med={Pct(miss, .5)}f p90={Pct(miss, .9)}f max={miss.Max()}f; " +
                          $"error vs Normal 0.39s windup: med={(Pct(miss, .5) / 30 - 0.39):F2}s p90={(Pct(miss, .9) / 30 - 0.39):F2}s");
}

static double Pct(List<double> xs, double p)
{
    if (xs.Count == 0) return double.NaN;
    var s = xs.OrderBy(x => x).ToList();
    return s[(int)Math.Min(s.Count - 1, Math.Floor(p * s.Count))];
}

static bool HasJob(in ClassJobCategory c, string abbr) => abbr switch
{
    "ARC" => c.ARC, "CNJ" => c.CNJ, "THM" => c.THM, "ACN" => c.ACN,
    "BRD" => c.BRD, "WHM" => c.WHM, "BLM" => c.BLM, "SMN" => c.SMN, "SCH" => c.SCH,
    "MCH" => c.MCH, "AST" => c.AST, "RDM" => c.RDM, "DNC" => c.DNC, "SGE" => c.SGE, "PCT" => c.PCT,
    _ => false,
};

void PrintTmb(string path)
{
    var t = ReadTmb(path);
    if (t == null) { Console.WriteLine("  (unreadable)"); return; }
    Console.WriteLine($"  len={t.Length}f abilityDelay=[{string.Join(",", t.AbilityDelays)}]");
    foreach (var e in t.Entries)
    {
        var role = e.Vfx != null ? ReadAvfx(e.Vfx) : default;
        Console.WriteLine($"    {e.Magic} f{e.Frame} {e.Info}{(e.Vfx != null ? $" role[{(role.Projectile ? $"proj life={role.ProjectileLife} cof={role.Cof}" : "")}{(role.Impact ? " impact" : "")}{(role.Attack ? " caster" : "")}]" : "")}");
    }
}

AbRow Ab(string fam, string tier, uint actionId, string name, string path, LAction? row)
{
    var ab = StrikeAB(path);
    var t = ReadTmb(path);
    var fly = t?.Entries.Where(e => e.Magic == "C011" && e.Enabled).Select(e => e.Frame).ToList() ?? new();
    float W(int[] frames) => CombatSimulator.Animation.NpcStrikeTiming.Plan(frames.Length > 0 ? frames[0] : 0, .39f, 0, 1f, motionCue: frames.Length > 0).Windup;
    return new AbRow
    {
        Family = fam, Tier = tier, ActionId = actionId, Name = name, Path = path, Row = row,
        Old = ab.Old, New = ab.New, Projectile = ab.Projectile,
        Fly = fly.Count > 0 ? fly.Min() : -1, FlyCount = fly.Count,
        OldWindup = W(ab.Old), NewWindup = W(ab.New),
    };
}

// ActionDataProvider.ExtractVfxFromTmb: every NUL-prefixed .avfx string of the file.
List<string> TmbAvfx(string path)
{
    var d = game.FileExists(path) ? game.GetFile(path)?.Data : null;
    if (d == null) return new();
    return System.Text.RegularExpressions.Regex.Matches(Encoding.UTF8.GetString(d), @"\u0000([a-zA-Z0-9\/_]*?)\.avfx")
        .Select(m => m.Value.Trim('\0')).ToList();
}

// Same walk as NpcTimelineVfxTrackProvider.ParseTrack: the strike frames the windup uses (new rule).
int[] ProductionFrames(string path, out bool rejected)
{
    var ab = StrikeAB(path);
    rejected = ab.Rejected;
    return ab.New;
}

// The walk fed to both rules: the production NpcStrikeTiming (new) and the frozen copy from before the
// projectile strike frame (old: a projectile rejected the whole timeline).
(int[] New, int[] Old, bool Projectile, bool Rejected) StrikeAB(string path)
{
    var timing = new CombatSimulator.Animation.NpcStrikeTiming();
    var old = new RangedTimingBaseline.OldNpcStrikeTiming();
    var data = game.GetFile(path)!.Data;
    int count = I32(data, 8), off = 12;
    for (int i = 0; i < count; i++)
    {
        if (off > data.Length - 8) { timing.Reject(); old.Reject(); break; }
        int size = I32(data, off + 4);
        if (size < 8 || size > data.Length - off) { timing.Reject(); old.Reject(); break; }
        var magic = Encoding.ASCII.GetString(data, off, 4);
        if (magic == "C011" && size == 20 && I32(data, off + 12) == 1) { timing.FlyText(I16(data, off + 10)); old.FlyText(I16(data, off + 10)); }
        if (magic is "C012" or "C173" && size >= 24)
        {
            int frame = Math.Max(0, (int)I16(data, off + 10));
            var vfx = Str(data, off + 8L + I32(data, off + 20));
            if (vfx != null)
            {
                var v = ReadAvfx(vfx);
                if (v.Projectile) { timing.Projectile(); old.Reject(); }
                if (v.Attack) { timing.Attack(frame); old.Attack(frame); }
                if (v.Impact) { timing.Impact(frame); old.Impact(frame); }
            }
        }
        off += size;
    }
    int[] frames = timing.Frame > 0 ? [timing.Frame] : timing.Contacts();
    if (frames.Length == 0 && !timing.Rejected) frames = CombatSimulator.Animation.NpcMotionCues.Resolve(path, data);
    int[] oldFrames = old.Frame > 0 ? [old.Frame] : old.Contacts();
    if (oldFrames.Length == 0 && !old.Rejected) oldFrames = CombatSimulator.Animation.NpcMotionCues.Resolve(path, data);
    return (frames, oldFrames, timing.IsProjectile, timing.Rejected);
}

Tmb? ReadTmb(string path)
{
    if (tmbCache.TryGetValue(path, out var c)) return c;
    Tmb? t = null;
    try
    {
        var d = game.GetFile(path)?.Data;
        if (d != null && d.Length >= 12 && Encoding.ASCII.GetString(d, 0, 4) == "TMLB")
        {
            t = new Tmb();
            int count = I32(d, 8), off = 12;
            for (int i = 0; i < count && off + 12 <= d.Length; i++)
            {
                var magic = Encoding.ASCII.GetString(d, off, 4);
                int size = I32(d, off + 4);
                if (size < 8 || off + size > d.Length) break;
                short frame = I16(d, off + 10);
                if (magic == "TMDH") t.Length = I16(d, off + 12);
                else if (magic == "TMAC") t.AbilityDelays.Add(I32(d, off + 12));
                else if (magic.StartsWith('C'))
                {
                    var e = new Entry { Magic = magic, Frame = frame };
                    if (magic == "C011") { e.Enabled = I32(d, off + 12) == 1; e.Info = $"enabled={e.Enabled} unk2={I32(d, off + 16)}"; }
                    else if (magic == "C010" && size >= 0x1C) e.Info = $"dur={I32(d, off + 12)} anim@?";
                    else if ((magic == "C012" || magic == "C173") && size >= 24)
                    {
                        long p = off + 8L + I32(d, off + 20);
                        e.Vfx = Str(d, p);
                        if (magic == "C012" && size >= 32)
                            e.Info = $"dur={I32(d, off + 12)} bind1={(sbyte)d[off + 24]}/{(sbyte)d[off + 25]}/{I16(d, off + 26)} bind2={(sbyte)d[off + 28]}/{(sbyte)d[off + 29]}/{I16(d, off + 30)} {e.Vfx}";
                        else e.Info = e.Vfx ?? "";
                    }
                    t.Entries.Add(e);
                }
                off += size;
            }
            t.Entries.Sort((a, b) => a.Frame.CompareTo(b.Frame));
        }
    }
    catch { t = null; }
    return tmbCache[path] = t;
}

Avfx ReadAvfx(string path)
{
    if (avfxCache.TryGetValue(path, out var c)) return c;
    var v = new Avfx();
    try
    {
        var d = game.GetFile(path)?.Data;
        if (d != null && d.Length > 8)
        {
            int rootSize = I32(d, 4);
            foreach (var (name, co, cs) in Children(d, 8, Math.Min(rootSize, d.Length - 8)))
            {
                if (name != "Bind") continue;
                int type = -1, life = 0, arrive = -1; int? s = null, g = null; var cofKeys = new StringBuilder();
                foreach (var (bn, bo, bs) in Children(d, co, cs))
                {
                    if (bn == "BnVr" && bs >= 4) type = I32(d, bo);
                    else if (bn == "Life" && bs >= 4) life = I32(d, bo);
                    else if (bn == "Data")
                    {
                        foreach (var (dn, dofs, dsz) in Children(d, bo, bs))
                        {
                            if (dn != "COF") continue;
                            foreach (var (kn, ko, ks) in Children(d, dofs, dsz))
                            {
                                if (kn != "Keys") continue;
                                for (int k = ko; k + 16 <= ko + ks; k += 16)
                                {
                                    short kt = I16(d, k + 2); float kx = BitConverter.ToSingle(d, k + 4);
                                    if (arrive < 0 && kx >= 0.99f) arrive = kt;
                                    cofKeys.Append($"{kt}:{kx:0.##} ");
                                }
                            }
                        }
                    }
                    else if (bn is "PrpS" or "PrpG")
                        foreach (var (pn, po, ps) in Children(d, bo, bs))
                            if (pn == "BPT" && ps >= 4) { if (bn == "PrpS") s = I32(d, po); else g = I32(d, po); }
                }
                if (type is 1 or 2 or 4 && s == 0 && g == 1) { v.Projectile = true; v.ProjectileLife = Math.Max(v.ProjectileLife, life); if (arrive >= 0) v.Arrive = Math.Max(v.Arrive, arrive); v.Cof = cofKeys.ToString(); }
                else if (s == 0) v.Attack = true;
                else if (s == 1) v.Impact = true;
            }
        }
    }
    catch { }
    return avfxCache[path] = v;
}

static IEnumerable<(string, int, int)> Children(byte[] d, int off, int size)
{
    int end = off + size;
    while (off + 8 <= end && off + 8 <= d.Length)
    {
        var nb = d.AsSpan(off, 4).ToArray(); Array.Reverse(nb);
        var name = Encoding.ASCII.GetString(nb).Trim('\0');
        int cs = I32(d, off + 4), co = off + 8;
        if (cs < 0 || co + cs > end) yield break;
        yield return (name, co, cs);
        off = co + cs + (4 - cs % 4) % 4;
    }
}

static string? Str(byte[] d, long p)
{
    if (p < 0 || p >= d.Length) return null;
    int s = (int)p, e = s;
    while (e < d.Length && d[e] != 0) e++;
    var str = Encoding.UTF8.GetString(d, s, e - s);
    return str.EndsWith(".avfx") ? str : null;
}
static int I32(byte[] d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o));
static short I16(byte[] d, int o) => BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(o));

sealed class Tmb { public int Length; public List<int> AbilityDelays = new(); public List<Entry> Entries = new(); }
sealed class Entry { public string Magic = ""; public int Frame; public bool Enabled; public string? Vfx; public string Info = ""; }
struct Avfx { public bool Projectile, Impact, Attack; public int ProjectileLife; public int Arrive = -1; public string? Cof = null; public Avfx() { } }
sealed class Row
{
    public string Group = "", Name = ""; public uint Id; public string? Path, ProjPath; public Tmb? Tmb;
    public float Cast, Range; public byte CastType; public bool HasCastLoop, ProdRejected; public int[] ProdFrames = [];
    public int Length, FlyFrame = -1, FlyCount, ProjFrame = -1, ProjLife, ProjArrive = -1, ImpactFrame = -1;
    public override string ToString() =>
        $"{Group} #{Id} {Name} ct{CastType} r{Range} cast{Cast:0.0} loop={HasCastLoop} len={Length} fly={FlyFrame}{(FlyCount > 1 ? "x" + FlyCount : "")} proj={ProjFrame}(life {ProjLife} cofArrive {ProjArrive}) impact={ImpactFrame} {Path}";
}
sealed class AbRow
{
    public string Family = "", Tier = "", Name = "", Path = ""; public uint ActionId; public LAction? Row;
    public int[] Old = [], New = []; public bool Projectile; public int Fly = -1, FlyCount; public float OldWindup, NewWindup;
    public override string ToString() =>
        $"{Family}/{Tier} #{ActionId} {Name} {Path} C011={Fly}{(FlyCount > 1 ? "x" + FlyCount : "")} proj={Projectile} old=[{string.Join(",", Old)}] {OldWindup:F2}s new=[{string.Join(",", New)}] {NewWindup:F2}s";
}
