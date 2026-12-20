// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

#if !PUBLIC_BUILD
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Lumina.Excel.Sheets;
using SceneObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;

namespace CombatSimulator.Npcs;

/// <summary>
/// Dev-only check that a spawned NPC is drawn at the same size as the real monster it copies. Shortly
/// after draw is enabled, one <c>SpawnScale:</c> line per spawn lists every scale the game multiplies
/// together, for the spawn and for the nearest real BattleNpc of the same model (else any model).
/// </summary>
public unsafe partial class NpcSpawner
{
    private const long ScaleDiagnosticDelayMs = 1500;
    private const long ScaleDiagnosticGiveUpMs = 6000;
    // CharacterBase fields ClientStructs keeps private: GlobalScale 0x2A0, ModelScale 0x2A4.
    private const int CharacterBaseGlobalScaleOffset = 0x2A0;
    private const int CharacterBaseModelScaleOffset = 0x2A4;

    private readonly List<(SimulatedNpc Npc, nint Address, uint EntityId, long Due)> scaleDiagnostics = new();

    private void QueueScaleDiagnostic(SimulatedNpc npc)
    {
        if (npc.BattleChara == null) return;
        scaleDiagnostics.Add((npc, (nint)npc.BattleChara, npc.SimulatedEntityId,
            Environment.TickCount64 + ScaleDiagnosticDelayMs));
    }

    private void TickScaleDiagnostics()
    {
        if (scaleDiagnostics.Count == 0) return;
        var now = Environment.TickCount64;
        for (var i = scaleDiagnostics.Count - 1; i >= 0; i--)
        {
            var (npc, address, entityId, due) = scaleDiagnostics[i];
            if (now < due) continue;
            try
            {
                if (!IsLive(address, entityId))
                {
                    scaleDiagnostics.RemoveAt(i);
                    continue;
                }
                var obj = (GameObject*)address;
                var cb = obj->DrawObject != null &&
                         obj->DrawObject->Object.GetObjectType() == SceneObjectType.CharacterBase
                    ? (CharacterBase*)obj->DrawObject
                    : null;
                if ((cb == null || cb->Skeleton == null) && now < due - ScaleDiagnosticDelayMs + ScaleDiagnosticGiveUpMs)
                    continue; // not drawn yet: try again next frame
                scaleDiagnostics.RemoveAt(i);
                LogScaleDiagnostic(npc, obj, address);
            }
            catch (Exception ex)
            {
                scaleDiagnostics.RemoveAt(i);
                log.Warning(ex, $"SpawnScale: diagnostic failed for '{npc.Name}'.");
            }
        }
    }

    private bool IsLive(nint address, uint entityId)
    {
        foreach (var actor in objectTable)
            if (actor != null && actor.Address == address)
                return ((GameObject*)address)->EntityId == entityId;
        return false;
    }

    private void LogScaleDiagnostic(SimulatedNpc npc, GameObject* spawned, nint spawnedAddress)
    {
        var modelId = ((Character*)spawned)->ModelContainer.ModelCharaId;
        var spawnedText = ScaleText(spawned, npc.BNpcBaseId, out var spawnedRender);

        // Nearest real BattleNpc: same model first, else any model. Real ones carry server entity
        // ids; ours start at 0xF0000001 and an unset id is 0xE0000000.
        GameObject* sameModel = null, anyModel = null;
        var bestSame = float.MaxValue;
        var bestAny = float.MaxValue;
        var at = spawned->Position;
        foreach (var actor in objectTable)
        {
            if (actor == null || actor.Address == spawnedAddress ||
                actor.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc ||
                actor.EntityId >= 0xE0000000)
                continue;
            var o = (GameObject*)actor.Address;
            if (o->DrawObject == null) continue;
            var d = Vector3.DistanceSquared(at, o->Position);
            if (d < bestAny) { bestAny = d; anyModel = o; }
            if (((Character*)o)->ModelContainer.ModelCharaId == modelId && d < bestSame) { bestSame = d; sameModel = o; }
        }

        string realText;
        var real = sameModel != null ? sameModel : anyModel;
        if (real == null)
        {
            realText = "real=none";
        }
        else
        {
            var text = ScaleText(real, real->BaseId, out var realRender);
            var kind = sameModel != null ? "sameModel" : "otherModel";
            var verdict = sameModel != null && realRender > 0f
                ? $" spawn/real={F(spawnedRender / realRender)}{(MathF.Abs(spawnedRender / realRender - 1f) <= 0.02f ? " MATCH" : " MISMATCH")}"
                : string.Empty;
            realText = $"real({kind}) '{real->NameString}' model={((Character*)real)->ModelContainer.ModelCharaId} {text}{verdict}";
        }

        log.Info($"SpawnScale: '{npc.Name}' base={npc.BNpcBaseId} model={modelId} {spawnedText} | {realText} | npcScaleEffect={(config.EnableNpcScale ? "on" : "off")}");
    }

    /// <summary>Every scale the game multiplies into the drawn size, plus the hitbox. <paramref name="render"/>
    /// is the render skeleton's scale (DrawObject.Scale x +0x2A0 x +0x2A4), 0 without a skeleton.</summary>
    private string ScaleText(GameObject* obj, uint bNpcBaseId, out float render)
    {
        render = 0f;
        var draw = obj->DrawObject;
        var drawScale = draw != null ? F(draw->Scale.X) : "-";
        string g = "-", m = "-", skel = "-";
        if (draw != null && draw->Object.GetObjectType() == SceneObjectType.CharacterBase)
        {
            var cb = (CharacterBase*)draw;
            g = F(*(float*)((byte*)cb + CharacterBaseGlobalScaleOffset));
            m = F(*(float*)((byte*)cb + CharacterBaseModelScaleOffset));
            if (cb->Skeleton != null)
            {
                render = cb->Skeleton->Transform.Scale.X;
                skel = F(render);
            }
        }
        var baseScale = bNpcBaseId != 0 && dataManager.GetExcelSheet<BNpcBase>().GetRowOrDefault(bNpcBaseId) is { } row
            ? F(row.Scale)
            : "-";
        return $"go.Scale={F(obj->Scale)} draw.Scale={drawScale} cb+2A0={g} cb+2A4={m} skel={skel} " +
               $"hitbox={F(obj->HitboxRadius)} charData.ModelScale={F(((Character*)obj)->CharacterData.ModelScale)} bnpcBase.Scale={baseScale}";
    }

    private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}
#endif
