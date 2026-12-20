// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace CombatSimulator.Npcs;

public static unsafe class NpcWeaponClassifier
{
    private readonly record struct WeaponModelKey(ushort Id, ushort Type, ushort Variant);

    private static readonly HashSet<uint> PhysicalRangedItemCategories = new()
    {
        4,   // Archer's Arm
        88,  // Machinist's Arm
        107, // Dancer's Arm
    };

    private static readonly HashSet<uint> MagicalRangedItemCategories = new()
    {
        6,   // One-handed thaumaturge's arm
        7,   // Two-handed thaumaturge's arm
        8,   // One-handed conjurer's arm
        9,   // Two-handed conjurer's arm
        10,  // Arcanist's grimoire
        89,  // Astrologian's arm
        97,  // Red mage's arm
        98,  // Scholar's arm
        105, // Blue mage's arm
        109, // Sage's arm
        111, // Pictomancer's arm
    };

    private static readonly HashSet<WeaponModelKey> PhysicalRangedWeaponModels = new()
    {
        // Coeurlclaw Hunter bow.
        new(601, 1, 4),

        // Amalj'aa Scavenger ranged weapon.
        new(601, 3, 8),
    };

    // Keyed by weapon MODEL SET id (the model's primary/set number, e.g. 2201 = katana), NOT the
    // full (Id,Type,Variant) triple. A set belongs to exactly one weapon category/job, so any NPC
    // weapon that reuses a player weapon set resolves — even if its exact variant has no Item row.
    // (Bespoke NPC-only sets fall back to their model block, see WeaponModelBlockSize.)
    private static readonly Dictionary<ushort, NpcAttackStyle> itemCategoryCache = new();
    // weapon set id -> the ClassJob that equips it (Item.ClassJobUse). 0 = no/ambiguous job.
    private static readonly Dictionary<ushort, uint> itemJobCache = new();
    // ClassJob row id -> its base-class row id (ClassJob.ClassJobParent), for resolving weapon sets
    // shared between a base class and its job (GLA swords vs PLD swords use the same model sets).
    private static readonly Dictionary<uint, uint> jobParents = new();

    // Weapon model ids are allocated in blocks of 100 per weapon class (02xx swords, 06xx bows,
    // 20xx guns, 29xx brushes, …). A bespoke NPC-only model (no Item uses it) still sits in its
    // class's block, so its job is read from the block: every NAMED player item with a job, grouped
    // by primary id / 100 and resolved with the same class-line rule as a single set. Blocks whose
    // items span unrelated lines, or that hold no player item at all, stay unresolved (auto-attack).
    public const int WeaponModelBlockSize = 100;

    /// <summary>A weapon model block as derived from the player catalogue.</summary>
    public readonly record struct WeaponBlock(int Block, uint JobId, NpcAttackStyle Style, int CatalogueModels);

    /// <summary>What the classifier makes of a main-hand model no player item uses. <paramref name="Motion"/> is
    /// the game's motion code when the job came from it, empty when it came from the block (or there is none).</summary>
    public readonly record struct NpcOnlyWeapon(ushort ModelId, int Block, uint JobId, int CatalogueModels, string Motion);

    // Blocks 80xx (and 11xx, 12xx) hold NPC-only weapons of every class, so the block says nothing there. The game's
    // own table does: it maps ranges of weapon sets to the motion code that names the stance folder
    // (bt_<code>_…) the character fights in, and the weaponskill motions live in that folder only. The job is the
    // one whose player weapons carry the same code: 8003 (Gaius' gunblade) is "swd" like a paladin's sword and has
    // no gunbreaker motions, 8004 (gauntlets that are part of the armour) is "clw", 8009 (Vergilia's spear) "2sp".
    // Codes no player weapon has (gdt and emp: props; 2cb: crossbow) give no job. The stances are the Human skeleton's:
    // DemiHuman and Monster models holding such a weapon (beastmen with 80xx staves and guns) are left alone.
    public const string MotionTablePath = "chara/xls/weapontype/motion.wtd";

    /// <summary>A range of weapon sets, from <paramref name="FirstSet"/> up to the next range, and its motion code.</summary>
    private readonly record struct MotionRange(uint FirstSet, string Code);

    private static MotionRange[] motionRanges = Array.Empty<MotionRange>();
    // Motion code -> job and style of the player main-hand weapons that carry it.
    private static readonly Dictionary<string, (uint JobId, NpcAttackStyle Style)> motionTable = new();

    private static readonly Dictionary<int, WeaponBlock> blockTable = new();
    // Build-time only: per block, the jobs, distinct model ids and weapon styles of its named items.
    private static readonly Dictionary<int, BlockClaims> blockClaims = new();

    private sealed class BlockClaims
    {
        public readonly HashSet<uint> Jobs = new();
        public readonly HashSet<ushort> Models = new();
        public readonly HashSet<NpcAttackStyle> Styles = new();
    }

    /// <summary>Pugilist-line job used for bare-handed humanoids — no weapon means fists.</summary>
    public const uint MonkJobId = 20;
    private const uint MachinistJobId = 31;
    private const int NpcGunBlock = 13;
    private static Func<ExcelSheet<Item>?>? itemSheet;
    private static Func<ExcelSheet<ClassJob>?>? classJobSheet;
    private static Func<ExcelSheet<ModelChara>?>? modelCharaSheet;
    private static Func<byte[]?>? motionTableFile;
    private static IPluginLog? pluginLog;
    private static bool cacheBuilt;

    public static void Initialize(IDataManager dataManager, IPluginLog log)
        => Initialize(() => dataManager.GetExcelSheet<Item>(), () => dataManager.GetExcelSheet<ClassJob>(),
            () => dataManager.GetExcelSheet<ModelChara>(), log, () => dataManager.GetFile(MotionTablePath)?.Data);

    /// <summary>The same from bare sheets: the offline tests open the game data with Lumina directly.</summary>
    public static void Initialize(
        Func<ExcelSheet<Item>?> items,
        Func<ExcelSheet<ClassJob>?> classJobs,
        Func<ExcelSheet<ModelChara>?> modelCharas,
        IPluginLog? log,
        Func<byte[]?>? motionTableData = null)
    {
        itemSheet = items;
        classJobSheet = classJobs;
        modelCharaSheet = modelCharas;
        motionTableFile = motionTableData;
        pluginLog = log;
        itemCategoryCache.Clear();
        itemJobCache.Clear();
        jobParents.Clear();
        jobClaims.Clear();
        blockTable.Clear();
        blockClaims.Clear();
        motionRanges = Array.Empty<MotionRange>();
        motionTable.Clear();
        cacheBuilt = false;
    }

    public static NpcAttackStyle DetectFromCharacter(Character* character, IPluginLog? log = null, string? name = null)
    {
        if (character == null)
            return NpcAttackStyle.Auto;

        var weapon = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId;
        var style = DetectFromWeapon(weapon.Id, weapon.Type, weapon.Variant, IsHumanSkeleton(character));

        log?.Info(
            $"NPC weapon classify '{name ?? "unknown"}': " +
            $"mainHand id={weapon.Id}, type={weapon.Type}, variant={weapon.Variant} -> {style}");

        return style;
    }

    /// <param name="humanModel">Whether a Human model holds it: only those use the game's weapon stances.</param>
    public static NpcAttackStyle DetectFromPackedWeapon(ulong packedWeapon, bool humanModel = true)
    {
        if (packedWeapon == 0)
            return NpcAttackStyle.Auto;

        var weapon = *(WeaponModelId*)&packedWeapon;
        return DetectFromWeapon(weapon.Id, weapon.Type, weapon.Variant, humanModel);
    }

    /// <summary>
    /// Resolve the ClassJob that equips this character's main-hand weapon, via the weapon model →
    /// Item.ClassJobUse map (an NPC-only model: its model block, else its motion code). Returns 0 when none
    /// gives one job (monster weapon, prop, ambiguous) — the caller then treats the enemy as monster/auto.
    /// </summary>
    public static uint DetectJobFromCharacter(Character* character)
    {
        if (character == null)
            return 0;

        if (!IsHumanModel((uint)character->ModelContainer.ModelCharaId))
            return 0;

        var weapon = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId;

        // A bare-handed Human fights with its fists — give it the pugilist/monk kit.
        // DemiHuman and Monster models keep no-job/auto-only.
        if (weapon.Id == 0)
            return MonkJobId;

        return DetectJobFromWeapon(weapon.Id, weapon.Type, weapon.Variant);
    }

    /// <summary>True when the character stands on a player-type (Human) skeleton, which carries the
    /// player weapon stances and their battle animations; DemiHuman and Monster models do not.</summary>
    public static bool IsHumanSkeleton(Character* character)
        => character != null && IsHumanModel((uint)character->ModelContainer.ModelCharaId);

    /// <summary>True when the main-hand weapon is a bow (archer / bard arm), i.e. the attacks loose arrows.</summary>
    public static bool IsBowWielder(Character* character)
    {
        if (character == null)
            return false;
        var weapon = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).ModelId;
        if (weapon.Id == 0)
            return false;
        return RootOf(DetectJobFromWeapon(weapon.Id, weapon.Type, weapon.Variant, IsHumanSkeleton(character))) == ArcherJobId;
    }

    private const uint ArcherJobId = 5;

    private static bool IsHumanModel(uint modelCharaId)
    {
        // Player-shaped characters traditionally use row 0; preserve that invariant even if
        // a game-data version does not expose the sentinel row through Lumina.
        if (modelCharaId == 0)
            return true;
        var row = modelCharaSheet?.Invoke()?.GetRowOrDefault(modelCharaId);
        return row is { } model && model.Type == 1;
    }

    public static uint DetectJobFromPackedWeapon(ulong packedWeapon)
    {
        if (packedWeapon == 0)
            return 0;

        var weapon = *(WeaponModelId*)&packedWeapon;
        return DetectJobFromWeapon(weapon.Id, weapon.Type, weapon.Variant);
    }

    private static uint DetectJobFromWeapon(ushort id, ushort type, ushort variant, bool humanModel = true)
    {
        EnsureItemCategoryCache();
        if (itemJobCache.TryGetValue(id, out var job))
            return job;
        return ResolveNpcOnly(id, humanModel).JobId;
    }

    /// <summary>An NPC-only model: the job and style of its block, else (in a Human model's hand) of its motion code;
    /// job 0 when neither has one.</summary>
    private static (uint JobId, NpcAttackStyle Style, string Motion) ResolveNpcOnly(ushort id, bool humanModel)
    {
        if (blockTable.TryGetValue(id / WeaponModelBlockSize, out var block) && block.JobId != 0)
            return (block.JobId, block.Style, string.Empty);

        var code = humanModel ? MotionCodeOf(id) : string.Empty;
        return motionTable.TryGetValue(code, out var motion) && motion.JobId != 0
            ? (motion.JobId, motion.Style, code)
            : (0u, NpcAttackStyle.Auto, string.Empty);
    }

    /// <summary>The motion code of a weapon set; empty when its block has no range of its own. The table leaves out
    /// blocks it has nothing to say about (19xx, the props of abilities, would read as the 18xx daggers before it).</summary>
    private static string MotionCodeOf(ushort id)
    {
        for (var i = motionRanges.Length - 1; i >= 0; i--)
            if (motionRanges[i].FirstSet <= id)
                return motionRanges[i].FirstSet / WeaponModelBlockSize == (uint)(id / WeaponModelBlockSize)
                    ? motionRanges[i].Code
                    : string.Empty;
        return string.Empty;
    }

    /// <summary>The table: a 16-bit version (1) and entry count, then per entry the first set (32-bit) and the code
    /// as four characters in reverse order. Ascending by set.</summary>
    private static MotionRange[] ReadMotionTable(byte[]? data)
    {
        if (data == null || data.Length < 4 || BitConverter.ToUInt16(data, 0) != 1)
            return Array.Empty<MotionRange>();
        var ranges = new MotionRange[BitConverter.ToUInt16(data, 2)];
        if (data.Length < 4 + ranges.Length * 8)
            return Array.Empty<MotionRange>();
        Span<char> code = stackalloc char[4];
        for (var i = 0; i < ranges.Length; i++)
        {
            var at = 4 + i * 8;
            var length = 0;
            for (var c = 7; c >= 4; c--)
                if (data[at + c] != 0)
                    code[length++] = (char)data[at + c];
            ranges[i] = new MotionRange(BitConverter.ToUInt32(data, at), new string(code[..length]));
        }
        return ranges;
    }

    private static NpcAttackStyle DetectFromWeapon(ushort id, ushort type, ushort variant, bool humanModel)
    {
        if (TryDetectFromItemCategory(id, out var itemStyle))
            return itemStyle;

        if (PhysicalRangedWeaponModels.Contains(new WeaponModelKey(id, type, variant)))
            return NpcAttackStyle.Ranged;

        // NPC-only model: the style of the block or motion code its job came from, so style and job agree.
        return id != 0 && !itemJobCache.ContainsKey(id) ? ResolveNpcOnly(id, humanModel).Style : NpcAttackStyle.Auto;
    }

    /// <summary>
    /// The block or motion-code inference for a main-hand model no player item uses; null when the weapon is
    /// empty or is a catalogue model (the exact lookup decides those). JobId 0 = neither names one job.
    /// </summary>
    public static NpcOnlyWeapon? DescribeNpcOnlyWeapon(ulong packedWeapon)
    {
        var id = (ushort)packedWeapon;
        if (id == 0)
            return null;
        EnsureItemCategoryCache();
        if (itemJobCache.ContainsKey(id))
            return null;
        var b = id / WeaponModelBlockSize;
        var (job, _, motion) = ResolveNpcOnly(id, humanModel: true);
        return new NpcOnlyWeapon(id, b, job, blockTable.TryGetValue(b, out var block) ? block.CatalogueModels : 0, motion);
    }

    /// <summary>The derived block table (block → job, style, catalogue model count), for the offline checks.</summary>
    public static IReadOnlyDictionary<int, WeaponBlock> WeaponBlocks
    {
        get
        {
            EnsureItemCategoryCache();
            return blockTable;
        }
    }

    private static bool TryDetectFromItemCategory(ushort setId, out NpcAttackStyle style)
    {
        EnsureItemCategoryCache();
        if (!itemCategoryCache.TryGetValue(setId, out style))
            return false;

        return style != NpcAttackStyle.Auto;
    }

    private static void EnsureItemCategoryCache()
    {
        if (cacheBuilt)
            return;

        cacheBuilt = true;

        if (itemSheet == null)
            return;

        try
        {
            var sheet = itemSheet();
            if (sheet == null)
                return;

            // Base-class links first, so weapon-set conflicts between a class and its job
            // (GLA/PLD, THM/BLM, CNJ/WHM, ARC/BRD, …) resolve to the job instead of poisoning
            // the set as ambiguous — shared sets between class and job are the NORM, and the
            // old "any conflict → 0" rule wiped out entire weapon families (swords most of all).
            var jobSheet = classJobSheet?.Invoke();
            if (jobSheet != null)
            {
                foreach (var job in jobSheet)
                {
                    var parent = job.ClassJobParent.RowId;
                    if (parent != 0 && parent != job.RowId)
                        jobParents[job.RowId] = parent;
                }
            }

            motionRanges = ReadMotionTable(motionTableFile?.Invoke());
            if (motionRanges.Length == 0 && motionTableFile != null)
                pluginLog?.Warning($"NPC weapons: {MotionTablePath} could not be read; weapons outside a class block auto-attack only.");
            var motionClaims = new Dictionary<string, BlockClaims>();

            foreach (var item in sheet)
            {
                // Job map: any item that declares an equipping job and carries a weapon model.
                var job = item.ClassJobUse.RowId;
                var style = ClassifyItemCategory(item.ItemUICategory.RowId);
                if (job != 0)
                {
                    AddModelJob(item.ModelMain, job);
                    AddModelJob(item.ModelSub, job);
                    // Unnamed rows are placeholders no player holds; they do not speak for a block.
                    if (!item.Name.IsEmpty)
                    {
                        AddBlockClaim(item.ModelMain, job, style);
                        AddBlockClaim(item.ModelSub, job, style);
                        // Main hands only: the code says how the character stands.
                        if (item.EquipSlotCategory.ValueNullable?.MainHand == 1)
                            AddMotionClaim(motionClaims, item.ModelMain, job, style);
                    }
                }

                if (style == NpcAttackStyle.Auto)
                    continue;

                AddModel(item.ModelMain, style);
                AddModel(item.ModelSub, style);
            }

            // Resolve every set's claimants in one order-independent pass.
            var poisoned = 0;
            foreach (var (setId, claims) in jobClaims)
            {
                var resolved = ResolveClaims(claims);
                itemJobCache[setId] = resolved;
                if (resolved == 0) poisoned++;
            }
            jobClaims.Clear();

            var blocksResolved = 0;
            foreach (var (b, claims) in blockClaims)
            {
                var (blockJob, blockStyle) = ResolveJobAndStyle(claims);
                blockTable[b] = new WeaponBlock(b, blockJob, blockStyle, claims.Models.Count);
                if (blockJob != 0) blocksResolved++;
            }
            blockClaims.Clear();

            foreach (var (code, claims) in motionClaims)
                motionTable[code] = ResolveJobAndStyle(claims);

            // 13xx holds only NPC-only pistols (Merlwyb, Rhoswen, pirates: 67 NPCs, all gun wielders), so no
            // player item speaks for it; set by hand (user decision 2026-12-18): machinist, ranged.
            if (!blockTable.ContainsKey(NpcGunBlock))
            {
                blockTable[NpcGunBlock] = new WeaponBlock(NpcGunBlock, MachinistJobId, NpcAttackStyle.Ranged, 0);
                blocksResolved++;
            }

            pluginLog?.Info(
                $"NPC weapon caches built: {itemCategoryCache.Count} style mappings, " +
                $"{itemJobCache.Count} job mappings ({poisoned} ambiguous), " +
                $"{blocksResolved}/{blockTable.Count} model blocks with one job, " +
                $"{motionTable.Count} motion codes from {motionRanges.Length} ranges.");
        }
        catch (Exception ex)
        {
            pluginLog?.Warning(ex, "Failed to build NPC weapon item-category cache.");
        }
    }

    private static void AddModel(ulong packedModel, NpcAttackStyle style)
    {
        var setId = UnpackModel(packedModel).Id;
        if (setId == 0)
            return;

        if (itemCategoryCache.TryGetValue(setId, out var existing))
        {
            if (existing == style)
                return;

            itemCategoryCache[setId] = NpcAttackStyle.Auto;
            return;
        }

        itemCategoryCache[setId] = style;
    }

    // Build-time only: every job that claims each weapon set. Resolved in one pass afterwards so
    // the outcome never depends on Item-sheet order.
    private static readonly Dictionary<ushort, HashSet<uint>> jobClaims = new();

    private static void AddModelJob(ulong packedModel, uint job)
    {
        var setId = UnpackModel(packedModel).Id;
        if (setId == 0)
            return;

        if (!jobClaims.TryGetValue(setId, out var claims))
            jobClaims[setId] = claims = new HashSet<uint>();
        claims.Add(job);
    }

    // Weapon sets shared across a class line are the NORM, not an anomaly:
    //  - class + its job (GLA/PLD swords, THM/BLM staves, …) → resolve to the JOB (fullest kit);
    //  - sibling jobs of one base (ACN/SMN/SCH grimoires)   → resolve to the common BASE class
    //    (its kit is the shared subset — stable and sensible for a book-wielding NPC);
    //  - genuinely unrelated lines on one set → ambiguous (0), auto-attack only.
    private static void AddBlockClaim(ulong packedModel, uint job, NpcAttackStyle style)
    {
        var setId = UnpackModel(packedModel).Id;
        if (setId == 0)
            return;

        var b = setId / WeaponModelBlockSize;
        if (!blockClaims.TryGetValue(b, out var claims))
            blockClaims[b] = claims = new BlockClaims();
        claims.Jobs.Add(job);
        claims.Models.Add(setId);
        claims.Styles.Add(style);
    }

    private static void AddMotionClaim(Dictionary<string, BlockClaims> all, ulong packedModel, uint job, NpcAttackStyle style)
    {
        var code = MotionCodeOf(UnpackModel(packedModel).Id);
        if (code.Length == 0)
            return;
        if (!all.TryGetValue(code, out var claims))
            all[code] = claims = new BlockClaims();
        claims.Jobs.Add(job);
        claims.Styles.Add(style);
    }

    /// <summary>The one job behind the claims, and their style when they all share it (all ranged, all magic, or all melee).</summary>
    private static (uint JobId, NpcAttackStyle Style) ResolveJobAndStyle(BlockClaims claims)
    {
        var job = ResolveClaims(claims.Jobs);
        var style = NpcAttackStyle.Auto;
        if (job != 0 && claims.Styles.Count == 1)
            foreach (var only in claims.Styles) style = only;
        return (job, style);
    }

    private static uint ResolveClaims(HashSet<uint> jobs)
    {
        if (jobs.Count == 1)
        {
            foreach (var only in jobs) return only;
        }

        // Exactly one member all of whose co-claimants are its ancestors → that specialized job.
        uint specialized = 0;
        var specializedCount = 0;
        foreach (var j in jobs)
        {
            var allAncestors = true;
            foreach (var other in jobs)
            {
                if (other == j) continue;
                if (!IsAncestor(other, j)) { allAncestors = false; break; }
            }
            if (allAncestors) { specialized = j; specializedCount++; }
        }
        if (specializedCount == 1)
            return specialized;

        // Siblings (and possibly their base) — accept the common root class if there is one.
        uint commonRoot = 0;
        foreach (var j in jobs)
        {
            var root = RootOf(j);
            if (commonRoot == 0) commonRoot = root;
            else if (commonRoot != root) return 0u;
        }
        return commonRoot;
    }

    private static bool IsAncestor(uint ancestor, uint job)
    {
        while (jobParents.TryGetValue(job, out var parent))
        {
            if (parent == ancestor) return true;
            job = parent;
        }
        return false;
    }

    private static uint RootOf(uint job)
    {
        while (jobParents.TryGetValue(job, out var parent))
            job = parent;
        return job;
    }

    private static WeaponModelKey UnpackModel(ulong packedModel)
    {
        return new WeaponModelKey(
            (ushort)packedModel,
            (ushort)(packedModel >> 16),
            (ushort)(packedModel >> 32));
    }

    private static NpcAttackStyle ClassifyItemCategory(uint itemUiCategoryId)
    {
        if (PhysicalRangedItemCategories.Contains(itemUiCategoryId))
            return NpcAttackStyle.Ranged;

        if (MagicalRangedItemCategories.Contains(itemUiCategoryId))
            return NpcAttackStyle.Magic;

        return NpcAttackStyle.Auto;
    }
}
