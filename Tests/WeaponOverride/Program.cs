// The War Generator's weapon override list (Npcs/WeaponOverrideCatalog.cs) from the installed game data:
// one row per weapon type with the weakest weapon chosen for it, and the checks the spawner relies on.
using CombatSimulator.Npcs;
using Lumina;
using Lumina.Excel.Sheets;

var sqpack = args.Length > 0 ? args[0] : "C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
using var game = new GameData(sqpack);
var items = game.GetExcelSheet<Item>()!;
var jobs = game.GetExcelSheet<ClassJob>()!;
NpcWeaponClassifier.Initialize(() => items, () => jobs, () => game.GetExcelSheet<ModelChara>(), null);

var choices = WeaponOverrideCatalog.Build(items, jobs, NpcWeaponClassifier.DetectJobFromPackedWeapon);
static string Model(ulong m) => m == 0 ? "-" : $"{(ushort)m}/{(ushort)(m >> 16)}/{(ushort)(m >> 32)}";
Console.WriteLine("| Type (ItemUICategory) | Item | Name | ilvl | Main model | Job | Off-hand |");
Console.WriteLine("|---|---|---|---|---|---|---|");
foreach (var c in choices)
{
    var job = jobs.GetRow(c.JobId).Abbreviation.ExtractText();
    var off = c.OffHand == 0 ? "-" : c.OffHandItemId != 0 ? $"{Model(c.OffHand)} ({c.OffHandItemId} {c.OffHandItemName})" : $"{Model(c.OffHand)} (own)";
    Console.WriteLine($"| {c.CategoryId} {c.CategoryName} | {c.ItemId} | {c.ItemName} | {c.ItemLevel} | {Model(c.MainHand)} | {c.JobId} {job} | {off} |");
}

var failures = new List<string>();
if (choices.Count < 20) failures.Add($"only {choices.Count} weapon types");
foreach (var c in choices)
{
    if (c.JobId == 0) failures.Add($"{c.CategoryName}: no job");
    var root = c.JobId;
    while (jobs.GetRow(root).ClassJobParent.RowId is var p && p != 0 && p != root) root = p;
    if (root == 1 && c.OffHand == 0) failures.Add($"{c.CategoryName}: sword without a shield");
    if (root != 1 && c.OffHandItemId != 0) failures.Add($"{c.CategoryName}: shield on a non-sword");
    var item = items.GetRow(c.ItemId);
    var weaker = items.Where(i => i.ItemUICategory.RowId == c.CategoryId && i.EquipSlotCategory.ValueNullable?.MainHand == 1 &&
                                  (ushort)i.ModelMain != 0 && NpcWeaponClassifier.DetectJobFromPackedWeapon(i.ModelMain) != 0 &&
                                  (i.LevelItem.RowId < item.LevelItem.RowId || (i.LevelItem.RowId == item.LevelItem.RowId && i.RowId < item.RowId)));
    if (weaker.Any()) failures.Add($"{c.CategoryName}: {weaker.First().RowId} is weaker than {c.ItemId}");
}
Console.WriteLine();
Console.WriteLine(failures.Count == 0 ? $"PASS: {choices.Count} weapon types" : "FAIL:\n  " + string.Join("\n  ", failures));
return failures.Count == 0 ? 0 : 1;
