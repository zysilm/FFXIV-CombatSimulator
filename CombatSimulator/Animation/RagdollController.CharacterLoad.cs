// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using AdvancedRagdoll;

namespace CombatSimulator.Animation;

/// <summary>
/// The load correction (AdvancedRagdoll, <c>Ragdoll.CharacterLoad.cs</c>): while the corpse lies on a living character,
/// the bones it rests on are held toward a slowly following pose, so the character's idle motion does not shake the
/// corpse off. The library measures the load and computes per-bone model-space offsets once per frame; this applies
/// them to the character's skeleton before the next physics frame reads it. Only the local player's ragdoll drives
/// it (<see cref="CharacterLoadTarget"/>, set by the corpse module).
/// </summary>
public unsafe partial class RagdollController
{
    /// <summary>
    /// Whether this ragdoll may pose the given character under its corpse this frame (the character is on the object
    /// table, alive and has no ragdoll of its own, and this ragdoll is the local player's). Null: no load correction
    /// (every ragdoll but the local player's).
    /// </summary>
    internal Func<nint, bool>? CharacterLoadTarget { get; set; }

    private const int MaxLoadCharacters = 32;
    private const int MaxLoadOffsets = 1024;

    private sealed class CharacterLoadEntry
    {
        public CharacterBoneOffset[] Offsets = Array.Empty<CharacterBoneOffset>();
        public int Count;
        public bool AppliedThisFrame;
        public bool Seen;
    }

    private readonly Dictionary<nint, CharacterLoadEntry> characterLoadEntries = new();
    private readonly nint[] characterLoadCandidates = new nint[MaxLoadCharacters];
    private readonly CharacterBoneOffset[] characterLoadBuffer = new CharacterBoneOffset[MaxLoadOffsets];
    private CharacterBoneOffset?[] characterLoadListed = Array.Empty<CharacterBoneOffset?>();
    private CharacterBoneOffset?[] characterLoadCarried = Array.Empty<CharacterBoneOffset?>();
    // A partial skeleton's pose (the face, the hair, ...) to the body bone it hangs from, resolved once by name.
    private readonly Dictionary<nint, int> partialConnectors = new();
    private readonly List<nint> characterLoadStale = new();
    private long characterLoadNextLog;
    private int characterLoadLogCharacters;
    private float characterLoadLogMaxCm;

    /// <summary>The render hook: last frame's load correction onto the characters, the ragdoll's frame, then this
    /// frame's correction.</summary>
    private void OnRenderFrameWithCharacterLoad()
    {
        var target = CharacterLoadTarget;
        if (target == null)
        {
            if (characterLoadEntries.Count > 0) characterLoadEntries.Clear();
            OnRenderFrame();
            return;
        }

        try { ApplyCharacterLoads(target); }
        catch (Exception ex)
        {
            characterLoadEntries.Clear();
            pluginLog?.Error(ex, "CorpseLoad: applying the load correction failed; cleared");
        }

        OnRenderFrame();

        try { QueryCharacterLoads(target); }
        catch (Exception ex)
        {
            characterLoadEntries.Clear();
            pluginLog?.Error(ex, "CorpseLoad: reading the load correction failed; cleared");
        }
    }

    /// <summary>Adds last frame's offsets to each character's model pose. A character that is no longer a valid
    /// target, or whose skeleton cannot be read, is dropped (and not asked again this frame, so the library starts its
    /// correction over).</summary>
    private void ApplyCharacterLoads(Func<nint, bool> target)
    {
        foreach (var (address, entry) in characterLoadEntries)
        {
            entry.AppliedThisFrame = false;
            entry.Seen = false;
            if (entry.Count == 0 || boneService == null || !target(address)) continue;
            var access = boneService.TryGetSkeleton(address);
            if (access == null) continue;
            ApplyOffsets(access.Value, entry.Offsets.AsSpan(0, entry.Count));
            entry.AppliedThisFrame = true;
        }
    }

    /// <summary>Asks the library for this frame's offsets of every character the corpse can rest on.</summary>
    private void QueryCharacterLoads(Func<nint, bool> target)
    {
        var candidates = GetCharacterLoadCandidates(characterLoadCandidates);
        var posed = 0;
        for (var i = 0; i < candidates; i++)
        {
            var address = characterLoadCandidates[i];
            characterLoadEntries.TryGetValue(address, out var entry);
            // Offsets from last frame that were not applied: do not ask this frame (the library would take them as
            // applied); asking again next frame starts its correction over.
            if (entry is { Count: > 0, AppliedThisFrame: false }) continue;
            if (!target(address)) continue;
            var count = GetCharacterLoadCorrection(address, characterLoadBuffer);
            if (count <= 0)
            {
                if (entry != null) { entry.Count = 0; entry.Seen = true; }
                continue;
            }
            if (entry == null) characterLoadEntries[address] = entry = new CharacterLoadEntry();
            if (entry.Offsets.Length < count) entry.Offsets = new CharacterBoneOffset[Math.Max(count, 64)];
            characterLoadBuffer.AsSpan(0, count).CopyTo(entry.Offsets);
            entry.Count = count;
            entry.Seen = true;
            posed++;
        }

        // Every character not asked this frame stops being posed.
        characterLoadStale.Clear();
        foreach (var (address, entry) in characterLoadEntries)
            if (!entry.Seen || entry.Count == 0) characterLoadStale.Add(address);
        foreach (var address in characterLoadStale) characterLoadEntries.Remove(address);

        LogCharacterLoad(posed);
    }

    /// <summary>
    /// The library's rule (<see cref="CharacterBoneOffset"/>): a listed bone takes its own rigid correction (model
    /// position p becomes Rotate(p) + offset, model rotation r becomes rotation * r), any other bone its nearest listed
    /// ancestor's, bones with none stay; parents come before children in the skeleton. A partial skeleton (face,
    /// hair, ...) is carried by the correction of the body bone it hangs from.
    /// </summary>
    private void ApplyOffsets(SkeletonAccess skel, ReadOnlySpan<CharacterBoneOffset> offsets)
    {
        var count = Math.Min(skel.BoneCount, skel.ParentCount);
        if (count <= 0 || skel.Pose->ModelPose.Data == null) return;
        if (characterLoadListed.Length < count)
        {
            characterLoadListed = new CharacterBoneOffset?[count];
            characterLoadCarried = new CharacterBoneOffset?[count];
        }
        Array.Clear(characterLoadListed, 0, count);
        foreach (var o in offsets)
            if (o.Bone >= 0 && o.Bone < count && IsFinite(o)) characterLoadListed[o.Bone] = o;

        var pose = skel.Pose->ModelPose.Data;
        var parents = skel.HavokSkeleton->ParentIndices;
        var any = false;
        for (var b = 0; b < count; b++)
        {
            var parent = (int)parents[b];
            var correction = characterLoadListed[b] ?? (parent >= 0 && parent < b ? characterLoadCarried[parent] : null);
            characterLoadCarried[b] = correction;
            if (correction is not { } c) continue;
            characterLoadLogMaxCm = MathF.Max(characterLoadLogMaxCm, Correct(ref pose[b], c) * 100f);
            any = true;
        }
        if (any) PropagateToPartials(skel, count);
    }

    private static bool IsFinite(in CharacterBoneOffset o)
        => float.IsFinite(o.ModelOffset.X + o.ModelOffset.Y + o.ModelOffset.Z) &&
           float.IsFinite(o.ModelRotation.X + o.ModelRotation.Y + o.ModelRotation.Z + o.ModelRotation.W);

    /// <summary>Applies a correction to one bone; returns how far it moved the bone (m).</summary>
    private static float Correct(ref FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf bone, in CharacterBoneOffset c)
    {
        var old = new Vector3(bone.Translation.X, bone.Translation.Y, bone.Translation.Z);
        var p = c.Apply(old);
        var r = Quaternion.Normalize(c.ModelRotation * new Quaternion(bone.Rotation.X, bone.Rotation.Y, bone.Rotation.Z, bone.Rotation.W));
        bone.Translation.X = p.X;
        bone.Translation.Y = p.Y;
        bone.Translation.Z = p.Z;
        bone.Rotation.X = r.X;
        bone.Rotation.Y = r.Y;
        bone.Rotation.Z = r.Z;
        bone.Rotation.W = r.W;
        return Vector3.Distance(old, p);
    }

    private void PropagateToPartials(SkeletonAccess skel, int count)
    {
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletons == null) return;
        for (var ps = 1; ps < skeleton->PartialSkeletonCount; ps++)
        {
            var pose = skeleton->PartialSkeletons[ps].GetHavokPose(0);
            if (pose == null || pose->Skeleton == null || pose->ModelInSync == 0 || pose->ModelPose.Data == null) continue;
            if (pose->Skeleton->Bones.Length < 1) continue;
            if (!partialConnectors.TryGetValue((nint)pose, out var connector))
            {
                if (partialConnectors.Count > 512) partialConnectors.Clear();
                connector = boneService!.ResolveBoneIndex(skel, pose->Skeleton->Bones[0].Name.String ?? string.Empty);
                partialConnectors[(nint)pose] = connector;
            }
            if (connector < 0 || connector >= count || characterLoadCarried[connector] is not { } c) continue;
            var data = pose->ModelPose.Data;
            for (var b = 0; b < pose->ModelPose.Length; b++) _ = Correct(ref data[b], c);
        }
    }

    /// <summary>One <c>CorpseLoad:</c> line every 5 s while the corpse poses a character (dalamud.log).</summary>
    private void LogCharacterLoad(int posed)
    {
        characterLoadLogCharacters = Math.Max(characterLoadLogCharacters, posed);
        var now = Environment.TickCount64;
        if (now < characterLoadNextLog) return;
        if (characterLoadLogCharacters > 0)
            pluginLog?.Info($"CorpseLoad: the corpse held {characterLoadLogCharacters} character(s) still under it in the last 5 s; largest bone offset {characterLoadLogMaxCm:F1} cm");
        characterLoadLogCharacters = 0;
        characterLoadLogMaxCm = 0f;
        characterLoadNextLog = now + 5000;
    }
}
