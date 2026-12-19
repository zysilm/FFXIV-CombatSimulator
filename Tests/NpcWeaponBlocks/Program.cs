// NPC-only weapon models → job by model block (Npcs/NpcWeaponClassifier.cs), from the installed game data:
// the derived block table, that no player catalogue model changes job, the named cases, and how many
// humanoid BNpc/ENpc rows with an NPC-only main hand gain a job. Weapons whose block says nothing take the job of
// the game's motion table (chara/xls/weapontype/motion.wtd): which ones, that nothing else moved, and that their
// kits are real and their motions exist in the stance (MotionWeapons.cs).
using System.Diagnostics;
using CombatSimulator.Npcs;
using Lumina;
using Lumina.Excel.Sheets;

var sqpack = args.Length > 0 ? args[0] : "C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
using var game = new GameData(sqpack);
var items = game.GetExcelSheet<Item>()!;
var jobs = game.GetExcelSheet<ClassJob>()!;
var modelCharas = game.GetExcelSheet<ModelChara>()!;
NpcWeaponClassifier.Initialize(() => items, () => jobs, () => modelCharas, null,
    () => game.GetFile(NpcWeaponClassifier.MotionTablePath)?.Data);

var sw = Stopwatch.StartNew();
var blocks = NpcWeaponClassifier.WeaponBlocks;
sw.Stop();
Console.WriteLine($"Cache build (whole Item sheet, set + block tables): {sw.Elapsed.TotalMilliseconds:F0} ms");

string Abbr(uint job) => job == 0 ? "-" : jobs.GetRow(job).Abbreviation.ExtractText();
bool Crafter(uint job) => job != 0 && jobs.GetRow(job).DohDolJobIndex >= 0;
uint Root(uint job)
{
    while (jobs.GetRow(job).ClassJobParent.RowId is var p && p != 0 && p != job) job = p;
    return job;
}

// Raw claims per block (named items with a job), for the report: which jobs, how many models.
var raw = new SortedDictionary<int, (HashSet<uint> Jobs, HashSet<ushort> Models)>();
var catalogue = new Dictionary<ushort, HashSet<uint>>();
foreach (var item in items)
{
    var job = item.ClassJobUse.RowId;
    if (job == 0) continue;
    foreach (var m in new[] { item.ModelMain, item.ModelSub })
    {
        var id = (ushort)m;
        if (id == 0) continue;
        if (!catalogue.TryGetValue(id, out var cj)) catalogue[id] = cj = new();
        cj.Add(job);
        if (item.Name.IsEmpty) continue;
        var b = id / NpcWeaponClassifier.WeaponModelBlockSize;
        if (!raw.TryGetValue(b, out var r)) raw[b] = r = (new(), new());
        r.Jobs.Add(job);
        r.Models.Add(id);
    }
}

Console.WriteLine();
Console.WriteLine("| Block | Catalogue models | Jobs claiming it | → Job | Style |");
Console.WriteLine("|---|---|---|---|---|");
foreach (var (b, r) in raw)
{
    var t = blocks[b];
    Console.WriteLine($"| {b:D2}xx | {t.CatalogueModels} | {string.Join(" ", r.Jobs.OrderBy(j => j).Select(Abbr))} | " +
                      $"{(t.JobId == 0 ? "none (conflict)" : $"{t.JobId} {Abbr(t.JobId)}")} | {t.Style} |");
}
var resolved = blocks.Values.Count(b => b.JobId != 0);
Console.WriteLine($"Blocks: {blocks.Count} with player models, {resolved} resolve to one job, {blocks.Count - resolved} conflict.");

var failures = new List<string>();

// 1. No player catalogue model takes the block path: its job stays the exact lookup's.
var agree = 0; var rootAgree = 0; var exactResolved = 0; var inResolvedBlock = 0;
foreach (var (id, _) in catalogue)
{
    if (NpcWeaponClassifier.DescribeNpcOnlyWeapon(id) != null)
        failures.Add($"catalogue model {id} treated as NPC-only");
    var exact = NpcWeaponClassifier.DetectJobFromPackedWeapon(id);
    if (exact == 0) continue;
    exactResolved++;
    // How well the block alone would have predicted it (a measure of the block rule, not a pass/fail).
    if (blocks.TryGetValue(id / NpcWeaponClassifier.WeaponModelBlockSize, out var bl) && bl.JobId != 0)
    {
        inResolvedBlock++;
        if (bl.JobId == exact) agree++;
        if (Root(bl.JobId) == Root(exact)) rootAgree++;
        else Console.WriteLine($"  block {bl.Block:D2}xx says {Abbr(bl.JobId)} but catalogue model {id} is {Abbr(exact)}");
    }
}
Console.WriteLine($"Catalogue models: {catalogue.Count} ({exactResolved} with an exact job); none take the block path. " +
                  $"Of the {inResolvedBlock} in a resolved block, the block alone gives the same job for {agree}, " +
                  $"the same class line for {rootAgree}.");
if (rootAgree != inResolvedBlock)
    failures.Add($"{inResolvedBlock - rootAgree} catalogue models disagree with their block's class line");

// 2. Every resolved block: an NPC-only model in it gets the block's job AND the block's style.
foreach (var (b, t) in blocks)
{
    if (t.JobId == 0) continue;
    for (var id = (ushort)(b * 100); id < b * 100 + 100; id++)
    {
        if (id == 0 || catalogue.ContainsKey(id)) continue;
        var job = NpcWeaponClassifier.DetectJobFromPackedWeapon(id);
        var style = NpcWeaponClassifier.DetectFromPackedWeapon(id);
        if (job != t.JobId || style != t.Style)
            failures.Add($"model {id}: job {job} style {style}, block says {t.JobId} {t.Style}");
        break;
    }
}

// 3. Humanoid NPC rows whose main hand no player item uses.
ulong Weapon(ulong m) => m is uint.MaxValue or ulong.MaxValue ? 0 : m;
var rows = new List<(string Kind, uint Row, ulong Main)>();
foreach (var b in game.GetExcelSheet<BNpcBase>()!)
{
    if (modelCharas.GetRowOrDefault(b.ModelChara.RowId)?.Type != 1) continue;
    if (b.NpcEquip.ValueNullable is { } e) rows.Add(("BNpc", b.RowId, Weapon(e.ModelMainHand)));
}
foreach (var e in game.GetExcelSheet<ENpcBase>()!)
{
    if (modelCharas.GetRowOrDefault(e.ModelChara.RowId)?.Type != 1) continue;
    var main = e.ModelMainHand;
    if (e.NpcEquip.RowId != 0 && e.ModelBody == 0 && e.ModelLegs == 0 && e.NpcEquip.ValueNullable is { } q)
        main = q.ModelMainHand;
    rows.Add(("ENpc", e.RowId, Weapon(main)));
}
var perBlock = new SortedDictionary<int, (int Rows, HashSet<ushort> Models, uint Job)>();
foreach (var kind in new[] { "BNpc", "ENpc" })
{
    int withWeapon = 0, npcOnly = 0, gainCombat = 0, gainCrafter = 0, stay = 0;
    foreach (var r in rows.Where(r => r.Kind == kind))
    {
        if ((ushort)r.Main == 0) continue;
        withWeapon++;
        if (NpcWeaponClassifier.DescribeNpcOnlyWeapon(r.Main) is not { } w) continue;
        npcOnly++;
        if (w.JobId == 0) stay++;
        else if (Crafter(w.JobId)) gainCrafter++;
        else gainCombat++;
        if (!perBlock.TryGetValue(w.Block, out var pb)) pb = (0, new(), blocks.TryGetValue(w.Block, out var own) ? own.JobId : 0);
        pb.Rows++; pb.Models.Add(w.ModelId);
        perBlock[w.Block] = pb;
    }
    Console.WriteLine($"{kind} humanoid rows: {withWeapon} hold a weapon, {npcOnly} NPC-only; " +
                      $"{gainCombat} gain a combat job, {gainCrafter} a crafter/gatherer job (no combat kit), {stay} stay auto-attack only.");
}
Console.WriteLine();
Console.WriteLine("| NPC-only block | Rows | Models | → Job |");
Console.WriteLine("|---|---|---|---|");
foreach (var (b, pb) in perBlock)
    Console.WriteLine($"| {b:D2}xx | {pb.Rows} | {string.Join(",", pb.Models.OrderBy(x => x).Take(10))}{(pb.Models.Count > 10 ? ",…" : "")} | " +
                      $"{(pb.Job == 0 ? "none (motion table below)" : $"{pb.Job} {Abbr(pb.Job)}")} |");

// 4. Named cases.
void Expect(string what, ulong packed, uint job, NpcAttackStyle style)
{
    var gotJob = NpcWeaponClassifier.DetectJobFromPackedWeapon(packed);
    var gotStyle = NpcWeaponClassifier.DetectFromPackedWeapon(packed);
    Console.WriteLine($"{what}: model {(ushort)packed} → job {gotJob} {Abbr(gotJob)}, style {gotStyle}");
    if (gotJob != job || gotStyle != style) failures.Add($"{what}: expected job {job} style {style}");
}
var merlwyb = game.GetExcelSheet<BNpcBase>()!.GetRow(14489).NpcEquip.Value.ModelMainHand;
Console.WriteLine();
// 13xx (Merlwyb, Rhoswen, pirates: guns) holds no player item; set by hand to machinist (user decision 2026-12-18).
Expect("Merlwyb (BNpcBase 14489)", merlwyb, 31, NpcAttackStyle.Ranged);
Expect("Krile's brush 2903", 2903, 42, NpcAttackStyle.Magic);
Expect("Lyse's fists 1604", 1604, 20, NpcAttackStyle.Auto);
Expect("Alphinaud's grimoire 1703", 1703, 26, NpcAttackStyle.Magic);
Expect("NPC-only bow 694", 694, 23, NpcAttackStyle.Ranged);
// 90xx holds props (books, brooms, tools); its one job claim is an unnamed placeholder row.
Expect("Prop 9001", 9001, 0, NpcAttackStyle.Auto);

MotionWeapons.Run(game, failures);

Console.WriteLine();
Console.WriteLine(failures.Count == 0 ? "PASS" : "FAIL:\n  " + string.Join("\n  ", failures));
return failures.Count == 0 ? 0 : 1;
