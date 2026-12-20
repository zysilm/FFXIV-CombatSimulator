// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.Text;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using ResourceHandle = FFXIVClientStructs.FFXIV.Client.System.Resource.Handle.ResourceHandle;

namespace CombatSimulator.Animation;

// What a dropped piece physically is: read from the bones its rendered mesh covers (GearCoverage), never from
// the equipment slot. The slot only names the model to keep on the clone and the item to restore.
public unsafe partial class DismembermentController
{
    private readonly Dictionary<(string Path, uint Attributes, string Skipped), GearCoverage.Result> coverageCache = new();

    /// <summary>
    /// Classify the model <paramref name="address"/> renders in <paramref name="modelSlot"/> by the surface it
    /// covers per body region: the visible submeshes (enabled attributes), skin materials left out. A model that
    /// cannot be read is a small rigid piece at the waist (logged).
    /// </summary>
    internal GearCoverage.Result ClassifyGear(nint address, int modelSlot)
    {
        var fallback = GearCoverage.Classify(new Dictionary<string, float>());
        if (address == nint.Zero) return fallback;
        var draw = ((GameObject*)address)->DrawObject;
        if (draw == null) return fallback;
        var cb = (CharacterBase*)draw;
        if (cb->Models == null || modelSlot < 0 || modelSlot >= cb->SlotCount) return fallback;
        var model = cb->Models[modelSlot];
        if (model == null || model->ModelResourceHandle == null) return fallback;
        var resource = (ResourceHandle*)model->ModelResourceHandle;
        var path = Encoding.UTF8.GetString(resource->FileName.AsSpan());
        var skipped = new HashSet<int>();
        if (model->Materials != null)
            for (int i = 0; i < model->MaterialCount; i++)
            {
                var material = model->Materials[i];
                if (material != null && material->MaterialResourceHandle != null &&
                    Encoding.UTF8.GetString(material->MaterialResourceHandle->FileName.AsSpan())
                        .Contains("/body/", StringComparison.OrdinalIgnoreCase))
                    skipped.Add(i);
            }
        var key = (path, model->EnabledAttributeIndexMask, string.Join(",", skipped));
        if (coverageCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            if (!Hosting.FfxivMeshSource.TryLoadRenderedModel(resource, path, out var data, out var route))
            {
                log.Warning($"GearDrop: coverage of slot {modelSlot} unreadable ({path}); dropping it as a small rigid piece");
                return fallback;
            }
            var weights = GearCoverage.BoneWeights(data, model->EnabledAttributeIndexMask, skipped);
            var result = GearCoverage.Classify(weights);
            log.Info($"GearDrop: coverage slot={modelSlot} -> {result} bones=[{GearCoverage.TopBones(weights)}] ({route})");
            if (coverageCache.Count > 256) coverageCache.Clear();
            coverageCache[key] = result;
            return result;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"GearDrop: coverage of slot {modelSlot} failed ({path}); dropping it as a small rigid piece");
            return fallback;
        }
    }

    /// <summary>The file-name suffix of the model worn in a CharacterBase model slot.</summary>
    private static string? ModelFileSuffix(int modelSlot) => modelSlot switch
    {
        0 => "_met.mdl", 1 => "_top.mdl", 2 => "_glv.mdl", 3 => "_dwn.mdl", 4 => "_sho.mdl",
        5 => "_ear.mdl", 6 => "_nek.mdl", 7 => "_wrs.mdl", 8 => "_rir.mdl", 9 => "_ril.mdl",
        _ => null,
    };
}
