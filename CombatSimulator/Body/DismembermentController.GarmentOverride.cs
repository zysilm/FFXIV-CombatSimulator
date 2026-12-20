// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using CombatSimulator.Dev;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using static CombatSimulator.Animation.Hosting.FfxivMeshSource;

namespace CombatSimulator.Animation;

public unsafe partial class DismembermentController
{
    private sealed class GarmentOverride(GarmentModelCache.Entry model, Guid id, float width)
    {
        public readonly Guid Collection = id;
        public readonly string File = model.File;
        public readonly int First = model.First;
        public readonly GarmentRemesh.Control[] Pairs = model.Controls;
        public readonly (int Index, int Host, Matrix4x4 Relative, string Name, string Driver)[] Controls =
            new (int, int, Matrix4x4, string, string)[model.Controls.Length];
        public readonly float Width = width;
        public float TearTime;
        public readonly float High=model.Controls.Where(c=>c.Side!=0).Select(c=>c.Center.Y).DefaultIfEmpty().Max();
        public readonly float Low=model.Controls.Where(c=>c.Side!=0).Select(c=>c.Center.Y).DefaultIfEmpty().Min();
        public bool Bound;
    }

    private static ModelGeometryData? ParseGarment(byte[] bytes)
        => TryReadModelGeometryData(bytes, out var model) ? model : null;

    // Return false only while an off-thread, managed-only conversion is pending.
    private bool PrepareGarment(Clone c)
    {
        if (!IsGarmentKind(c.GearKind) || !c.GearTethered ||
            objectTable.LocalPlayer is not { } player || c.SourceAddress != player.Address ||
            c.GearExpectedAppearanceSignature is not { } signature) return true;
        try
        {
            var pi = Core.Services.PluginInterface;
            int split = signature.IndexOf('|');
            if (split <= 0) return true;
            var sourcePath = signature[..split].Replace('\\', '/');
            if (c.ModelTask == null)
            {
                if (boneService.TryGetSkeleton(player.Address) is not { } skel)
                {
                    if (c.FramesWaited < MaxPendingFrames) return false;
                    log.Verbose($"GearDrop: skeleton unavailable slot={c.GearKeepModelSlot}");
                    return true;
                }
                if (c.GarmentInput == null)
                {
                    var gameBytes = Path.IsPathRooted(sourcePath) ? null : Core.Services.DataManager.GameData.GetFile(sourcePath)?.Data;
                    if (gameBytes == null && !Path.IsPathRooted(sourcePath)) return true;
                    c.GarmentInput = Task.Run(() =>
                    {
                        if (gameBytes == null && new FileInfo(sourcePath).Length > 67108864) return null;
                        return ParseGarment(gameBytes ?? File.ReadAllBytes(sourcePath));
                    });
                }
                if (!c.GarmentInput.IsCompleted) return c.FramesWaited >= MaxPendingFrames;
                var input = c.GarmentInput.GetAwaiter().GetResult();
                c.GarmentInput = null;
                if (input == null) return true;
                var skeleton = new string[skel.BoneCount];
                for (int i = 0; i < skeleton.Length; i++) skeleton[i] = BoneName(skel, i);
                var hidden = new HashSet<int>();
                var cb = skel.CharBase;
                if (cb->Models == null || cb->SlotCount <= c.GearKeepModelSlot) return true;
                var source = cb->Models[c.GearKeepModelSlot];
                if (source == null || source->Materials == null || GetModelAppearanceSignature(source) != signature)
                {
                    log.Verbose($"GearDrop: source changed before conversion slot={c.GearKeepModelSlot}");
                    return true;
                }
                for (int i = 0; i < source->MaterialCount; i++)
                {
                    var mat = source->Materials[i];
                    // Disabled variants may have empty material slots. Exclude them from the
                    // mesh without dropping the other slots or relaxing signature checks.
                    if (mat == null || mat->MaterialResourceHandle == null) { hidden.Add(i); continue; }
                    if (Encoding.UTF8.GetString(mat->MaterialResourceHandle->FileName.AsSpan()).Contains("/body/", StringComparison.OrdinalIgnoreCase)) hidden.Add(i);
                }
                uint attributes = source->EnabledAttributeIndexMask;
                var writer = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => !a.IsDynamic && a.GetName().Name == "Penumbra.GameData")
                    .Select(a => a.GetType("Penumbra.GameData.Files.MdlFile")).FirstOrDefault(t => t != null);
                if (writer == null) { log.Verbose("GearDrop: no loaded model writer"); return true; }
                string cache = Path.Combine(pi.GetPluginConfigDirectory(), "garment-cache");
                bool lower = c.GearKind == GearKind.Lower;
                bool tear = lower ? config.KoStripLowerTearing : config.KoStripTearing;
                // Resolve names on the game thread. MDL order need not match runtime bit indices.
                bool straight = config.KoStripStraightTear;
                c.TearWidth = GarmentRemesh.TearWidth(config.KoStripTearWidth); // applied as it opens, never baked into the model
                var protectedShapes = new bool[input.Shapes.Length];
                uint enabled = source->EnabledShapeKeyIndexMask;
                for (int i = 0; tear && i < input.Shapes.Length; i++)
                {
                    var name = RenderedGeometryDecoder.StringAt(input.Strings, input.Shapes[i].StringOffset);
                    int key = name.Length == 0 ? -1 : source->GetShapeIndex(name);
                    protectedShapes[i] = key is < 0 or >= 32 || (enabled & (1u << key)) != 0;
                }
                var preferred = (TearLocation)Math.Clamp(config.KoStripTearLocations, 1, 15);
                log.Verbose($"GearDrop: preparing slot={c.GearKeepModelSlot} mask={attributes:X} hidden={hidden.Count} tear={tear} preferred={preferred} straight={straight} width={c.TearWidth} shapes={enabled:X} protected={protectedShapes.Count(x=>x)}/{protectedShapes.Length}");
                c.ModelTask = Task.Run(() =>
                {
                    try
                    {
                        return GarmentModelCache.Get(cache, writer, input.Data, skeleton, hidden,
                            bytes => ReferenceEquals(bytes, input.Data) ? input : ParseGarment(bytes),
                            tear, lower, attributes, preferred, straight, protectedShapes);
                    }
                    catch (Exception ex) { log.Warning($"GearDrop: model conversion failed ({ex.GetType().Name})"); return null; }
                });
            }
            if (!c.ModelTask.IsCompleted)
            {
                if (c.FramesWaited < MaxPendingFrames) return false;
                log.Warning($"GearDrop: conversion timed out slot={c.GearKeepModelSlot}");
                return true;
            }
            if (c.ModelTask.Result is { } model)
            {
                RouteGarment(c, model, sourcePath);
                if (c.Override == null) log.Verbose($"GearDrop: route skipped slot={c.GearKeepModelSlot}");
            }
            else log.Verbose($"GearDrop: using original skinning slot={c.GearKeepModelSlot}");
        }
        catch (Exception ex) { log.Warning(ex, "GearDrop: garment generation unavailable, keeping original"); }
        return true;
    }

    private void RouteGarment(Clone c, GarmentModelCache.Entry model, string sourcePath)
    {
        var pi = Core.Services.PluginInterface;
        int target = ((GameObject*)c.Chara)->ObjectIndex, source = ((GameObject*)c.SourceAddress)->ObjectIndex;
        Guid id = Guid.Empty;
        try
        {
            if (source == target || objectTable[target]?.Address != (nint)c.Chara) return;
            var get = pi.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5");
            var resolve = pi.GetIpcSubscriber<string, int, string>("Penumbra.ResolveGameObjectPath");
            var before = get.InvokeFunc(target);
            var original = get.InvokeFunc(source);
            if (!before.Item1 || before.Item2) return;
            var resources = pi.GetIpcSubscriber<Dictionary<ushort, Dictionary<string, HashSet<string>>>>("Penumbra.GetPlayerResourcePaths.V5").InvokeFunc();
            if (!resources.TryGetValue((ushort)source, out var paths)) return;
            var redirects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // The kept model's file, by the slot it is worn in (a top-like necklace is still a _nek model).
            var suffix = ModelFileSuffix(c.GearKeepModelSlot);
            if (suffix == null) return;
            string? path = null;
            foreach (var (actual, keys) in paths)
                foreach (var key in keys)
                {
                    if (!key.StartsWith("chara/", StringComparison.OrdinalIgnoreCase) || actual.StartsWith('|')) continue;
                    if (!key.Equals(actual, StringComparison.OrdinalIgnoreCase)) redirects[key] = actual;
                    if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) &&
                        actual.Replace('\\', '/').Equals(sourcePath, StringComparison.OrdinalIgnoreCase))
                    {
                        if (path != null && path != key) return;
                        path = key;
                    }
                }
            if (path == null) { log.Verbose($"GearDrop: no matching resource slot={c.GearKeepModelSlot}"); return; }
            var playerPath = resolve.InvokeFunc(path, source);
            if (!sourcePath.Equals(playerPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) return;
            var file = model.File;
            redirects[path] = file;
            var meta = pi.GetIpcSubscriber<string>("Penumbra.GetPlayerMetaManipulations").InvokeFunc();
            var create = pi.GetIpcSubscriber<string, string, (int, Guid)>("Penumbra.CreateTemporaryCollection.V6")
                .InvokeFunc("CombatSimulator", "GarmentOverride");
            if (create.Item1 != 0 || create.Item2 == Guid.Empty) { log.Warning($"GarmentOverride: create={create.Item1}"); return; }
            id = create.Item2;
            int add = pi.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryMod.V5")
                .InvokeFunc("GarmentOverride", id, redirects, meta, 1);
            if (add != 0) { log.Warning($"GarmentOverride: add={add}"); return; }
            int assign = pi.GetIpcSubscriber<Guid, int, bool, int>("Penumbra.AssignTemporaryCollection.V5").InvokeFunc(id, target, false);
            if (assign != 0 || get.InvokeFunc(target).Item3.Item1 != id ||
                !string.Equals(resolve.InvokeFunc(path, target), file, StringComparison.OrdinalIgnoreCase) ||
                get.InvokeFunc(source) != original || resolve.InvokeFunc(path, source) != playerPath)
            { log.Warning($"GarmentOverride: isolation failed idx={target} slot={c.GearKeepModelSlot} assign={assign}"); return; }
            c.Override = new GarmentOverride(model, id, c.TearWidth);
            id = Guid.Empty;
            log.Info($"GarmentOverride: isolated idx={target} paths={redirects.Count}");
        }
        catch (Exception ex) { log.Warning(ex, "GarmentOverride: routing failed"); }
        finally { if (id != Guid.Empty) ReleaseOverride(id); }
    }

    private void ReleaseOverride(Guid id)
    {
        try
        {
            int ec = Core.Services.PluginInterface.GetIpcSubscriber<Guid, int>("Penumbra.DeleteTemporaryCollection.V5").InvokeFunc(id);
            log.Info($"GarmentOverride: collection removed ec={ec}");
        }
        catch (Exception ex) { log.Error(ex, "GarmentOverride: collection removal failed"); }
    }

    private static bool OverrideMatches(GarmentOverride binding, string expected, string? actual)
    {
        return GarmentSignature.Matches(binding.File, expected, actual);
    }
    private bool BindOverride(SkeletonAccess skel, GarmentOverride binding)
    {
        if (binding.Bound) return true;
        if (!RagdollController.TryBuildReferenceModelTransforms(new Hosting.FfxivSkeletonPose(0, skel), out var rest)) return false;
        for (int i = 0; i < binding.Controls.Length; i++)
        {
            var pair = binding.Pairs[i];
            int b = boneService.ResolveBoneIndex(skel, pair.Bone), host = boneService.ResolveBoneIndex(skel, pair.Host);
            if ((uint)b >= rest.Length || (uint)host >= rest.Length || !Matrix4x4.Invert(rest[host], out var inv)) return false;
            binding.Controls[i] = (b, host, rest[b] * inv, pair.Bone, pair.Host);
        }
        binding.Bound = true;
        log.Info($"GearDrop: garment controls={binding.Controls.Length}, tearControls={binding.Pairs.Count(c=>c.Side!=0)}, materials matched");
        return true;
    }

    // Rebuild every frame from the host, never from last frame's solved finger/skirt pose.
    private static bool PoseOverride(SkeletonAccess skel, GarmentOverride binding)
    {
        if (!binding.Bound) return false;
        foreach (var (index, host, relative, name, driver) in binding.Controls)
        {
            if ((uint)index >= skel.Pose->ModelPose.Length || (uint)host >= skel.Pose->ModelPose.Length ||
                (uint)index >= skel.BoneCount || (uint)host >= skel.BoneCount ||
                BoneName(skel, index) != name || BoneName(skel, host) != driver) return false;
            var pose = relative * QsToMatrix(skel.Pose->ModelPose.Data[host]);
            if (!Matrix4x4.Decompose(pose, out var scale, out var q, out var p))
            {
                if (!Matrix4x4.Decompose(relative, out _, out var local, out _) ||
                   !Matrix4x4.Decompose(QsToMatrix(skel.Pose->ModelPose.Data[host]), out scale, out var parent, out _)) return false;
                q = Quaternion.Normalize(parent * local); p = pose.Translation;
            }
            if (
                !(p.LengthSquared() < 100 && q.LengthSquared() < 2 && scale.LengthSquared() < 100)) return false;
            ref var m = ref skel.Pose->ModelPose.Data[index];
            m.Translation.X = p.X; m.Translation.Y = p.Y; m.Translation.Z = p.Z;
            m.Rotation.X = q.X; m.Rotation.Y = q.Y; m.Rotation.Z = q.Z; m.Rotation.W = q.W;
            m.Scale.X = scale.X; m.Scale.Y = scale.Y; m.Scale.Z = scale.Z;
        }
        return true;
    }
}
