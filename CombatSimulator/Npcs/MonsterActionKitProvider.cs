// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Linq;
using CombatSimulator.Animation;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;
using Action = Lumina.Excel.Sheets.Action;

namespace CombatSimulator.Npcs;

/// <summary>
/// Builds a monster's kit from the real Action rows of its own model family — the same rows the
/// animation layer already plays timelines from — so a monster's special attack keeps its real
/// cast time, area and omen instead of becoming a 2.5y auto-attack with a random animation.
/// Selection rules live in <see cref="MonsterKitBuilder"/>.
/// </summary>
public sealed class MonsterActionKitProvider
{
    private readonly NpcModelActionTimelineProvider families;
    private readonly ActionDataProvider actionData;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly Dictionary<(uint Model, int Max, int Auto), List<NpcSkill>> cache = new();

    public MonsterActionKitProvider(
        NpcModelActionTimelineProvider families,
        ActionDataProvider actionData,
        IDataManager dataManager,
        IPluginLog log)
    {
        this.families = families;
        this.actionData = actionData;
        this.dataManager = dataManager;
        this.log = log;
    }

    /// <summary>Kit definitions (shared, cached) — callers clone each skill per enemy.</summary>
    public IReadOnlyList<NpcSkill> BuildKit(uint modelCharaId, int maxSkills, int autoAttackPotency)
    {
        if (modelCharaId == 0 || maxSkills <= 0)
            return Array.Empty<NpcSkill>();

        var key = (modelCharaId, maxSkills, autoAttackPotency);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        var kit = BuildUncached(modelCharaId, maxSkills, autoAttackPotency);
        cache[key] = kit;
        return kit;
    }

    private List<NpcSkill> BuildUncached(uint modelCharaId, int maxSkills, int autoAttackPotency)
    {
        var result = new List<NpcSkill>();
        try
        {
            var sheet = dataManager.GetExcelSheet<Action>();
            if (sheet == null)
                return result;

            var candidates = new List<MonsterActionCandidate>();
            foreach (var id in families.GetLinkedActionIds(modelCharaId))
            {
                if (sheet.GetRowOrDefault(id) is not { } a)
                    continue;
                candidates.Add(MonsterActionRows.ToCandidate(a));
            }

            // Three sources, the next one only when the one before gives nothing: the family's rows as they are,
            // the rows that are only too large or too long cut down to the limits, and for a family without any
            // rows its own attack motions as single-target skills.
            var pass = "rows";
            foreach (var c in MonsterKitBuilder.Select(candidates, maxSkills))
                AddRow(result, c, autoAttackPotency, clamped: false);

            if (result.Count == 0)
            {
                pass = "clamped rows";
                foreach (var c in MonsterKitBuilder.SelectClamped(candidates, maxSkills))
                {
                    actionData.FitArea(c.ActionId, new ActionDataProvider.AreaFit(
                        c.EffectRange, c.XAxisModifier, MissingConeAngle(modelCharaId, c, sheet)));
                    AddRow(result, c, autoAttackPotency, clamped: true);
                }
            }

            if (result.Count == 0)
            {
                pass = "own motions";
                foreach (var timeline in families.OwnAttackMotions(modelCharaId).Take(maxSkills))
                    AddRow(result, new MonsterActionCandidate(MotionAction.Of(timeline), "Special attack", 1, 3f, 0f, 0f, 0f, 0f,
                        0, 0, true, false, false, false, timeline), autoAttackPotency, clamped: false);
            }

            log.Info(
                $"MonsterActionKitProvider: ModelChara={modelCharaId} candidates={candidates.Count} " +
                $"pass={(result.Count > 0 ? pass : "none")} → {result.Count} skills: " +
                string.Join(", ", result.Select(s => $"{s.Name}#{(MotionAction.Is(s.ActionId) ? $"timeline {MotionAction.TimelineOf(s.ActionId)}" : s.ActionId)}" +
                    $"(p{s.Potency},r{s.Radius},cast{s.NativeCastTime:0.0})")));
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"MonsterActionKitProvider: failed for ModelChara {modelCharaId}; auto-attack only.");
            result.Clear();
        }
        return result;
    }

    private void AddRow(List<NpcSkill> kit, in MonsterActionCandidate c, int autoAttackPotency, bool clamped)
    {
        var data = actionData.GetActionData(c.ActionId);
        if (data == null)
            return;

        var isArea = MonsterKitBuilder.IsArea(c);
        kit.Add(new NpcSkill
        {
            ActionId = c.ActionId,
            Name = c.Name,
            Potency = MonsterKitBuilder.Potency(data.Potency, autoAttackPotency, isArea, c.CastSeconds),
            // Instant by default, like the humanoid kits; the real cast is kept aside and only
            // used when telegraphed casts are enabled (see NpcSkill.NativeCastTime).
            CastTime = 0f,
            NativeCastTime = c.CastSeconds,
            Cooldown = MonsterKitBuilder.Cooldown(c),
            Range = MonsterKitBuilder.EngageRange(c),
            Radius = !isArea ? 0f : clamped ? data.Radius : c.EffectRange,
            // Melee style for every monster skill: the windup then plays the skill's own
            // model-family timeline, and no skill flips a melee monster to ranged intent.
            AttackStyle = NpcAttackStyle.Melee,
            IsMonsterSkill = true,
            Priority = kit.Count,
            HpThreshold = 1.0f,
        });
    }

    /// <summary>
    /// The angle for a clamped cone whose own omen names none, from the family's cones played with the same motion
    /// (<see cref="MonsterKitBuilder.SiblingConeAngle"/>); null keeps the default.
    /// </summary>
    private float? MissingConeAngle(uint modelCharaId, in MonsterActionCandidate c, Lumina.Excel.ExcelSheet<Action> sheet)
    {
        if (CastTypeMapping.Map(c.CastType, c.Range, c.CanTargetHostile) != AoeShape.Cone || AngleOf(c.ActionId) != null)
            return null;

        var known = new List<(byte, (int, int), float)>();
        foreach (var id in families.GetLinkedActionIds(modelCharaId))
            if (AngleOf(id) is { } angle && sheet.GetRowOrDefault(id) is { } row)
                known.Add((row.CastType, families.MotionOf(modelCharaId, (ushort)row.AnimationEnd.RowId), angle));
        return MonsterKitBuilder.SiblingConeAngle(c.CastType, families.MotionOf(modelCharaId, c.TimelineId), known);

        float? AngleOf(uint id) => CastTypeMapping.ParseConeAngleDeg(sheet.GetRowOrDefault(id)?.Omen.ValueNullable?.Path.ExtractText());
    }
}
