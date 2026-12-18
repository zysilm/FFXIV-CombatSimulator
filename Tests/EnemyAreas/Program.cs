using System.Numerics;
using System.Text.RegularExpressions;
using CombatSimulator.ActionCombat;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Lumina.Excel.Sheets;
using LAction = Lumina.Excel.Sheets.Action;
using OldArea = Old.ActionCombat.ActionArea;
using OldAttack = Old.ActionCombat.EnemyAttackArea;
using OldMap = Old.Simulation.CastTypeMapping;
using OldShape = Old.Simulation.TelegraphShape;

// Enemy attack areas against the installed game's sheets:
//  1. the omen rules (CastTypeMapping.Details) on real Action rows, pinned and sheet-wide;
//  2. the A/B metric: every monster family's kit skills, borrowed auto-attack rows and plain auto-attacks,
//     snapshotted by the old rules (Original/, git 16e500a) and the new ones, at the same standard geometry.
var sqpack = Environment.GetEnvironmentVariable("FFXIV_SQPACK") ??
    @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
if (!Directory.Exists(sqpack))
{
    Console.WriteLine("Game data not found (set FFXIV_SQPACK). Enemy area checks skipped.");
    return 0;
}
using var game = new Lumina.GameData(sqpack);
var actions = game.GetExcelSheet<LAction>()!;
int checks = 0;
void Check(bool ok, string what)
{
    checks++;
    if (!ok) throw new Exception("Check failed: " + what);
}
string OmenOf(in LAction a) => a.Omen.ValueNullable?.Path.ExtractText() ?? "";

// The new reading of a row (ActionDataProvider: shape from the CastType, details from the omen).
ActionArea NewArea(in LAction a)
{
    var shape = CastTypeMapping.Map(a.CastType, a.Range, a.CanTargetHostile);
    var d = CastTypeMapping.Details(shape, a.EffectRange, a.XAxisModifier, OmenOf(a));
    return new ActionArea(shape, a.CastType, a.EffectRange, d.Width, d.ConeAngleDeg, d.InnerRadius);
}
string? FallbackOf(in LAction a)
{
    var shape = CastTypeMapping.Map(a.CastType, a.Range, a.CanTargetHostile);
    return CastTypeMapping.Details(shape, a.EffectRange, a.XAxisModifier, OmenOf(a)).Fallback;
}
// The old reading (ActionDataProvider before: cone angle only when an omen is set, donut hole 0.4 R).
OldArea OldAreaOf(in LAction a)
{
    var shape = OldMap.Map(a.CastType, a.Range, a.CanTargetHostile);
    var omen = OmenOf(a);
    var angle = string.IsNullOrWhiteSpace(omen) ? OldMap.DefaultConeAngleDeg : OldMap.ParseConeAngleDeg(omen);
    var inner = shape == Old.Simulation.AoeShape.Donut ? a.EffectRange * OldMap.DonutInnerFraction : 0f;
    return new OldArea(shape, a.CastType, a.EffectRange, a.XAxisModifier, angle, inner);
}

// ---- 1. Omen rules on pinned rows ----
void Row(uint id, string name, Func<ActionArea, bool> ok, bool fallback, string what)
{
    var a = actions.GetRow(id);
    Check(a.Name.ExtractText() == name, $"row {id} is '{name}' (is '{a.Name.ExtractText()}')");
    var area = NewArea(a);
    Check(ok(area), $"{name} #{id}: {what} (got {area})");
    Check((FallbackOf(a) != null) == fallback, $"{name} #{id}: fallback {(fallback ? "expected" : "not expected")}");
}
Row(317, "Foul Breath", a => a.Shape == AoeShape.Cone && a.ConeAngleDeg == 90 && a.Radius == 6, false, "gl_fan090 → 90° cone r6");
Row(356, "Iron Justice", a => a.Shape == AoeShape.Cone && a.ConeAngleDeg == 120, false, "gl_fan120 → 120°");
Row(10594, "Trounce", a => a.Shape == AoeShape.Cone && a.ConeAngleDeg == 60 && a.Radius == 40, false, "er_gl_fan060 → 60°");
Row(6155, "Haircut", a => a.Shape == AoeShape.Cone && a.ConeAngleDeg == 180, false, "gl_fan180 → 180°");
Row(1343, "Ballast", a => a.Shape == AoeShape.Cone && a.ConeAngleDeg == 270, false, "gl_fan270_0100af → 270°");
Row(15811, "Thrown Flames", a => a.Shape == AoeShape.Donut && a.Radius == 12 && MathF.Abs(a.InnerRadius - 3) < 1e-4f, false, "gl_sircle_1203 on r12 → hole 3");
Row(15693, "Phantom Rune", a => a.Shape == AoeShape.Donut && a.Radius == 60 && MathF.Abs(a.InnerRadius - 5) < 1e-4f, false, "gl_sircle_6005 on r60 → hole 5");
Row(16043, "Dream of the Rood", a => a.Shape == AoeShape.Donut && MathF.Abs(a.InnerRadius - 8) < 1e-4f, true, "bespoke donut omen → 0.4 R, reported");
Row(325, "Thunderstrike", a => a.Shape == AoeShape.Line && a.Radius == 10 && a.Width == 3, false, "general02f, XAxisModifier 3");
Row(701, "Silkscreen", a => a.Shape == AoeShape.Line && a.Radius == 15 && a.Width == 4, false, "general02f 15 x 4");
Row(697, "Realm Shaker", a => a.Shape == AoeShape.CircleSelf && a.Radius == 6, false, "type 5 caster circle, nothing needed");
Row(205, "Meteor", a => a.Shape == AoeShape.CircleSelf && a.Radius == 15, false, "general_1bf circle (self-targeted row: on the caster)");

// ---- 1b. Sheet-wide: every enemy cone with a fan omen and every donut with a radii omen take them ----
int angleDiffers = 0, holeDiffers = 0, widthDiffers = 0;
int fanCones = 0, coneRows = 0, radiiDonuts = 0, donutRows = 0, outerMatches = 0, kindConflicts = 0, rectRows = 0, rectNoWidth = 0;
var outerName = new Regex(@"(?:sircle|sicle|circle|don)_?(\d{2})\d{2}(?!\d)", RegexOptions.IgnoreCase);
foreach (var a in actions)
{
    if (a.IsPlayerAction)
        continue;
    var omen = OmenOf(a);
    var area = NewArea(a);
    var before = OldAreaOf(a);
    if (area.Shape == AoeShape.Cone && before.ConeAngleDeg != area.ConeAngleDeg) angleDiffers++;
    if (area.Shape == AoeShape.Donut && MathF.Abs(before.InnerRadius - area.InnerRadius) > 1e-3f) holeDiffers++;
    if (area.Shape == AoeShape.Line && before.Width != area.Width) widthDiffers++;
    if (CastTypeMapping.OmenKind(omen) is { } drawn && drawn != area.Shape &&
        !(drawn == AoeShape.Circle && area.Shape is AoeShape.CircleSelf or AoeShape.GroundCircle))
        kindConflicts++;
    switch (area.Shape)
    {
        case AoeShape.Cone:
            coneRows++;
            if (CastTypeMapping.ParseConeAngleDeg(omen) is { } angle)
            {
                fanCones++;
                Check(area.ConeAngleDeg == angle, $"cone #{a.RowId} '{omen}' takes {angle}°");
            }
            break;
        case AoeShape.Donut:
            donutRows++;
            if (CastTypeMapping.ParseDonutInnerFraction(omen) is { } fraction)
            {
                radiiDonuts++;
                Check(MathF.Abs(area.InnerRadius - a.EffectRange * fraction) < 1e-3f && area.InnerRadius < area.Radius, $"donut #{a.RowId} '{omen}'");
                if (outerName.Match(omen) is { Success: true } m && int.Parse(m.Groups[1].Value) == a.EffectRange)
                    outerMatches++;
            }
            break;
        case AoeShape.Line:
            rectRows++;
            if (a.XAxisModifier == 0) rectNoWidth++;
            Check(area.Width > 0f, $"rect #{a.RowId} has a width");
            break;
    }
}
Console.WriteLine($"Sheet (enemy rows): cones {coneRows}, angle from a fan omen {fanCones} ({100.0 * fanCones / coneRows:0}%); " +
                  $"donuts {donutRows}, hole from the omen {radiiDonuts} ({100.0 * radiiDonuts / donutRows:0}%; " +
                  $"outer radius in the name = EffectRange on {outerMatches}/{radiiDonuts}); rects {rectRows}, width 0 on {rectNoWidth}; " +
                  $"omen kind ≠ CastType kind on {kindConflicts} rows (CastType decides).");
Console.WriteLine($"Sheet, old vs new reading: cone angle differs on {angleDiffers} rows, donut hole on {holeDiffers}, rect width on {widthDiffers} (old 0 → drawn 4 m either way).");
Check(fanCones > 2500 && radiiDonuts > 400, "the omen rules cover the sheet's generic markers");

// ---- 2. A/B over real monster kits ----
// Families: mon_sp/{m|d}NNNN/ timelines; linked rows author one of them (NpcModelActionTimelineProvider).
var familyTimelines = new Dictionary<string, HashSet<uint>>();
var familyKey = new Regex(@"^mon_sp/([md]\d{4})/", RegexOptions.IgnoreCase);
foreach (var t in game.GetExcelSheet<ActionTimeline>()!)
{
    if (t.RowId > ushort.MaxValue) continue;
    var m = familyKey.Match(t.Key.ExtractText());
    if (!m.Success) continue;
    var key = m.Groups[1].Value.ToLowerInvariant();
    if (!familyTimelines.TryGetValue(key, out var set)) familyTimelines[key] = set = new();
    set.Add(t.RowId);
}
var byTimeline = actions.Where(a => a.AnimationEnd.RowId <= ushort.MaxValue)
    .GroupBy(a => a.AnimationEnd.RowId).ToDictionary(g => g.Key, g => g.ToArray());
var families = new SortedSet<string>();
foreach (var mc in game.GetExcelSheet<ModelChara>()!)
    if (mc.Type is 2 or 3)
        families.Add($"{(mc.Type == 2 ? 'd' : 'm')}{mc.Model:D4}");

const float hb = 1.0f, autoRange = 3f;
var caster = Vector3.Zero;
var target = new Vector3(0, 0, hb + 1.0f + 0.5f);            // at the melee standing gap (1 m between bodies)
var beside = target + new Vector3(1.5f, 0, 0);                // a companion shoulder to shoulder with the target
var behind = new Vector3(0, 0, -hb - 1.5f);                   // a companion behind the enemy

var probes = new List<Vector3>();                             // a 0.5 m grid over 30 m around the enemy
for (var x = -30f; x <= 30f; x += 0.5f)
    for (var z = -30f; z <= 30f; z += 0.5f)
        probes.Add(new Vector3(x, 0, z));

var tally = new SortedDictionary<string, int>();
void Count(string k) => tally[k] = tally.GetValueOrDefault(k) + 1;
int attacks = 0, changed = 0, besideOld = 0, besideNew = 0, behindOld = 0, behindNew = 0, probeChanged = 0, fallbackRows = 0, areaRows = 0;
int familiesSeen = 0, familiesWithAttacks = 0;
var fallbackKinds = new SortedDictionary<string, int>();
var examples = new List<string>();

bool StruckOld(OldShape s, Vector3 p) => OldAttack.HitArea(true, s) is { } area ? area.Contains(p) : p == target && s.Contains(p);
bool StruckNew(TelegraphShape s, Vector3 p) => EnemyAttackArea.HitArea(s) is { } area ? area.Contains(p) : p == target && s.Contains(p);

void Compare(string family, string what, LAction? row, bool isAuto, float requestRadius)
{
    attacks++;
    OldArea? oldSrc = row is { } r0 ? OldAreaOf(r0) : null;
    ActionArea? newSrc = row is { } r1 ? NewArea(r1) : null;
    var o = OldAttack.Snapshot(OldAttack.Source(isAuto, isAuto ? null : oldSrc, isAuto ? oldSrc : null), requestRadius, caster, hb, target, 2.5f);
    var n = EnemyAttackArea.Snapshot(EnemyAttackArea.Source(isAuto, isAuto ? null : newSrc, isAuto ? newSrc : null),
        requestRadius, caster, hb, target, meleeSwing: true, autoRange);

    var reasons = new List<string>();
    if (n.IsSwing) reasons.Add("melee swing (was the circle on the target)");
    else
    {
        if (o.Kind.ToString() != n.Kind.ToString() || o.IsArea != n.IsArea) reasons.Add("kind");
        if (MathF.Abs(o.Radius - n.Radius) > 1e-3f) reasons.Add("radius");
        if (n.Kind == TelegraphKind.Cone && MathF.Abs(o.HalfAngleRad - n.HalfAngleRad) > 1e-4f) reasons.Add("cone angle");
        if (n.Kind == TelegraphKind.Donut && MathF.Abs(o.InnerRadius - n.InnerRadius) > 1e-3f) reasons.Add("donut hole");
        if (n.Kind == TelegraphKind.Rect && MathF.Abs(o.HalfWidth - n.HalfWidth) > 1e-3f) reasons.Add("rect width");
    }
    Check(n.Contains(target) || !n.IsArea || n.Kind == TelegraphKind.Donut || !o.Contains(target),
        $"{family} {what}: a new area that reached the target before still does");
    if (n.IsSwing)
        Check(n.Contains(target) && !n.Contains(behind), $"{family} {what}: swing hits the target, not behind the enemy");
    var cat = isAuto ? "auto-attack row: " : "kit skill: ";
    if (reasons.Count == 0) Count(cat + "unchanged");
    foreach (var reason in reasons) Count(cat + reason);
    if (reasons.Count > 0)
    {
        changed++;
        if (examples.Count < 12 && !n.IsSwing)
            examples.Add($"{family} {what}: {o.Kind} r{o.Radius:0.#} {float.RadiansToDegrees(o.HalfAngleRad * 2):0}° in{o.InnerRadius:0.#} w{o.HalfWidth * 2:0.#}" +
                         $" → {n.Kind} r{n.Radius:0.#} {float.RadiansToDegrees(n.HalfAngleRad * 2):0}° in{n.InnerRadius:0.#} w{n.HalfWidth * 2:0.#}");
    }
    if (StruckOld(o, beside)) besideOld++;
    if (StruckNew(n, beside)) besideNew++;
    if (StruckNew(n, behind)) behindNew++;
    if (StruckOld(o, behind)) behindOld++;
    var differs = 0;
    foreach (var p in probes)
        if (o.IsArea && n.IsArea && o.Contains(p) != n.Contains(p)) differs++;
    if (differs > 0) probeChanged++;
}

foreach (var family in families)
{
    familiesSeen++;
    if (!familyTimelines.TryGetValue(family, out var timelines))
        continue;   // skeleton-template or no family: plain auto-attack only, counted below
    var linked = timelines.SelectMany(t => byTimeline.TryGetValue(t, out var rows) ? rows : Array.Empty<LAction>()).ToArray();
    var candidates = linked.Select(a => MonsterActionRows.ToCandidate(a)).ToList();
    var kit = MonsterKitBuilder.Select(candidates, 3);
    var pool = candidates.Where(c => MonsterKitBuilder.IsAnimationUsable(c)).GroupBy(c => c.TimelineId).Select(g => g.First().ActionId).ToArray();
    if (kit.Count + pool.Length == 0)
        continue;
    familiesWithAttacks++;
    foreach (var c in kit)
    {
        var row = actions.GetRow(c.ActionId);
        if (MonsterKitBuilder.IsArea(c)) { areaRows++; if (FallbackOf(row) is { } f) { fallbackRows++; fallbackKinds[f.Split(' ')[0] + " " + f.Split(' ')[1]] = fallbackKinds.GetValueOrDefault(f.Split(' ')[0] + " " + f.Split(' ')[1]) + 1; } }
        Compare(family, $"skill {c.Name}#{c.ActionId}", row, isAuto: false, MonsterKitBuilder.IsArea(c) ? c.EffectRange : 0f);
    }
    foreach (var id in pool)
    {
        var row = actions.GetRow(id);
        var area = NewArea(row);
        if (EnemyAttackArea.IsBorrowable(area)) { areaRows++; if (FallbackOf(row) is { } f) { fallbackRows++; fallbackKinds[f.Split(' ')[0] + " " + f.Split(' ')[1]] = fallbackKinds.GetValueOrDefault(f.Split(' ')[0] + " " + f.Split(' ')[1]) + 1; } }
        Compare(family, $"auto borrowing {row.Name}#{id}", row, isAuto: true, 0f);
    }
}
// A plain auto-attack (no borrowed row): one per family whatever its pool.
var plainOld = OldAttack.Snapshot(null, 0f, caster, hb, target, 2.5f);
var plainNew = EnemyAttackArea.Snapshot(null, 0f, caster, hb, target, true, autoRange);
Check(!plainOld.IsArea && plainNew.IsSwing && StruckNew(plainNew, beside) && !StruckOld(plainOld, beside), "plain auto-attack: circle → swing, sweeps the companion beside");

Console.WriteLine();
Console.WriteLine($"A/B over {familiesWithAttacks} monster families with attacks (of {familiesSeen} family models), enemy hitbox {hb} m, target at the 1 m melee gap:");
Console.WriteLine($"  attacks (kit skills + borrowed auto-attack rows): {attacks}; changed shape or size: {changed} ({100.0 * changed / attacks:0.#}%)");
foreach (var (k, v) in tally) Console.WriteLine($"    {k}: {v}");
Console.WriteLine($"  probe grid (0.5 m over 60 x 60 m): areas whose covered ground changed: {probeChanged} (swings excluded: their old circle was not an area)");
Console.WriteLine($"  companion 1.5 m beside the target struck: old {besideOld}, new {besideNew}; companion behind the enemy struck: old {behindOld}, new {behindNew} (caster circles)");
Console.WriteLine($"  area rows (kit areas + borrowable pool areas): {areaRows}; size/angle made up for lack of data: {fallbackRows}" +
                  (fallbackKinds.Count > 0 ? " (" + string.Join(", ", fallbackKinds.Select(kv => $"{kv.Key}: {kv.Value}")) + ")" : ""));
Console.WriteLine($"  plain auto-attack (no borrowed row): old 2.5 m circle on the target, target only → new {float.RadiansToDegrees(plainNew.HalfAngleRad * 2):0}° cone r{plainNew.Radius:0.#} from the enemy");
foreach (var e in examples) Console.WriteLine("    e.g. " + e);
Console.WriteLine($"EnemyAreas: {checks} checks passed.");
return 0;
