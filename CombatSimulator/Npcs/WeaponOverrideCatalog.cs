// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace CombatSimulator.Npcs;

/// <summary>One entry of the War Generator's "Weapon override" list: a weapon type and the weapon it stands for.</summary>
/// <param name="CategoryId">ItemUICategory row: what the setting stores.</param>
/// <param name="MainHand">Packed weapon model (as Item.ModelMain) for the main hand.</param>
/// <param name="OffHand">Packed weapon model for the off hand: the item's own second model (fists, daggers,
/// a bow's quiver, a focus), else the weakest shield for a sword-and-shield class, else 0.</param>
/// <param name="JobId">The job the main-hand model resolves to (<see cref="NpcWeaponClassifier"/>): the class the
/// enemy fights and animates as.</param>
public sealed record WeaponOverrideChoice(
    uint CategoryId,
    string CategoryName,
    uint ItemId,
    string ItemName,
    uint ItemLevel,
    ulong MainHand,
    ulong OffHand,
    uint JobId,
    uint OffHandItemId,
    string OffHandItemName);

/// <summary>
/// The weapon types a spawned human-model enemy can be given (War Generator → "Weapon override"), one per
/// main-hand ItemUICategory of a combat job, each standing for the weakest weapon of that type: the lowest
/// item level, ties broken by the lowest Item row. Only items with a weapon model whose job resolves
/// (the same set-id → job map the spawner classifies with) count; crafting/gathering tools and the limited
/// jobs (Blue Mage, Beastmaster) are left out. Built once from game data.
/// </summary>
public static class WeaponOverrideCatalog
{
    private const uint GladiatorJobId = 1;
    private static IReadOnlyList<WeaponOverrideChoice>? cached;

    /// <summary>The choices for this game data, built on first use and kept.</summary>
    public static IReadOnlyList<WeaponOverrideChoice> Choices(IDataManager dataManager)
    {
        if (cached != null)
            return cached;
        try
        {
            cached = Build(dataManager.GetExcelSheet<Item>(), dataManager.GetExcelSheet<ClassJob>(),
                NpcWeaponClassifier.DetectJobFromPackedWeapon);
        }
        catch (Exception)
        {
            cached = Array.Empty<WeaponOverrideChoice>();
        }
        return cached;
    }

    /// <summary>The choice for a stored ItemUICategory id, or null (0 = Off, or a type not in this game data).</summary>
    public static WeaponOverrideChoice? Find(IDataManager dataManager, uint categoryId)
    {
        if (categoryId == 0)
            return null;
        foreach (var choice in Choices(dataManager))
            if (choice.CategoryId == categoryId)
                return choice;
        return null;
    }

    /// <summary>Pure: the choices from the sheets. <paramref name="jobOfModel"/> maps a packed main-hand model
    /// to the job the spawner would give the enemy (0: none).</summary>
    public static IReadOnlyList<WeaponOverrideChoice> Build(
        ExcelSheet<Item> items, ExcelSheet<ClassJob> jobs, Func<ulong, uint> jobOfModel)
    {
        bool CombatJob(uint jobId)
        {
            if (jobId == 0 || jobs.GetRowOrDefault(jobId) is not { } job)
                return false;
            return job.DohDolJobIndex < 0 && !job.IsLimitedJob;
        }

        uint RootOf(uint jobId)
        {
            for (var guard = 0; guard < 8 && jobs.GetRowOrDefault(jobId) is { } job; guard++)
            {
                var parent = job.ClassJobParent.RowId;
                if (parent == 0 || parent == jobId)
                    break;
                jobId = parent;
            }
            return jobId;
        }

        static bool ValidModel(ulong packed) => packed != 0 && (ushort)packed != 0;

        // The weakest of each main-hand weapon type.
        var weakest = new Dictionary<uint, Item>();
        Item? shield = null;
        foreach (var item in items)
        {
            if (item.EquipSlotCategory.ValueNullable is not { } slots || !ValidModel(item.ModelMain))
                continue;
            if (!CombatJob(item.ClassJobUse.RowId))
                continue;

            if (slots.MainHand == 1)
            {
                if (item.ItemUICategory.RowId == 0 || jobOfModel(item.ModelMain) == 0)
                    continue;
                if (!weakest.TryGetValue(item.ItemUICategory.RowId, out var best) || Weaker(item, best))
                    weakest[item.ItemUICategory.RowId] = item;
            }
            else if (slots.OffHand == 1 && RootOf(item.ClassJobUse.RowId) == GladiatorJobId)
            {
                // The off-hand of a sword-and-shield class.
                if (shield is not { } bestShield || Weaker(item, bestShield))
                    shield = item;
            }
        }

        var result = new List<WeaponOverrideChoice>(weakest.Count);
        foreach (var (categoryId, item) in weakest.OrderBy(entry => entry.Key))
        {
            var jobId = jobOfModel(item.ModelMain);
            ulong offHand = item.ModelSub;
            uint offHandItem = 0;
            var offHandName = string.Empty;
            if (!ValidModel(offHand))
            {
                offHand = 0;
                if (RootOf(item.ClassJobUse.RowId) == GladiatorJobId && shield is { } s)
                {
                    offHand = s.ModelMain;
                    offHandItem = s.RowId;
                    offHandName = s.Name.ExtractText();
                }
            }

            var categoryName = item.ItemUICategory.ValueNullable?.Name.ExtractText();
            result.Add(new WeaponOverrideChoice(
                categoryId,
                string.IsNullOrWhiteSpace(categoryName) ? $"Type {categoryId}" : categoryName,
                item.RowId,
                item.Name.ExtractText(),
                item.LevelItem.RowId,
                item.ModelMain,
                offHand,
                jobId,
                offHandItem,
                offHandName));
        }
        return result;
    }

    private static bool Weaker(Item candidate, Item best)
        => candidate.LevelItem.RowId < best.LevelItem.RowId ||
           (candidate.LevelItem.RowId == best.LevelItem.RowId && candidate.RowId < best.RowId);
}
