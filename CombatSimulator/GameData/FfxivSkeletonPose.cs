// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using HkaPose = FFXIVClientStructs.Havok.Animation.Rig.hkaPose;

namespace CombatSimulator.Animation.Hosting;

/// <summary>A character's skeleton read straight from the game's memory, valid for the current frame.</summary>
internal sealed unsafe class FfxivSkeletonPose : IHostSkeleton
{
    public SkeletonAccess Access;

    public nint Actor { get; set; }

    public FfxivSkeletonPose(nint actor, SkeletonAccess access)
    {
        Actor = actor;
        Access = access;
    }

    /// <summary>The raw game skeleton behind a pose, for the mesh source (FfxivMeshSource), which reads the models.</summary>
    public static SkeletonAccess Of(IHostSkeleton skeleton) => skeleton is FfxivSkeletonPose game
        ? game.Access
        : throw new NotSupportedException("Only a skeleton read from the game has the game's models behind it.");

    private FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton* GameRoot => Access.CharBase->Skeleton;

    private HkaPose* PartPose(int part) => part == 0 ? Access.Pose : GameRoot->PartialSkeletons[part].GetHavokPose(0);

    public nint DrawIdentity => (nint)Access.CharBase;

    public int BoneCount => Access.BoneCount;
    public int ParentCount => Access.ParentCount;
    public Span<BoneQs> ModelPose => new(Access.Pose->ModelPose.Data, Access.Pose->ModelPose.Length);
    public short Parent(int bone) => Access.HavokSkeleton->ParentIndices[bone];
    public int BoneNameCount => Access.HavokSkeleton->Bones.Length;
    public string? BoneName(int bone) => Access.HavokSkeleton->Bones[bone].Name.String;

    public ReadOnlySpan<BoneQs> ReferencePose => Access.HavokSkeleton->ReferencePose.Data == null
        ? ReadOnlySpan<BoneQs>.Empty
        : new(Access.HavokSkeleton->ReferencePose.Data, Access.HavokSkeleton->ReferencePose.Length);

    public bool HasRoot => Access.CharBase->Skeleton != null;

    public RootTransform Root
    {
        get
        {
            var skeleton = Access.CharBase->Skeleton;
            var root = new RootTransform(
                new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z),
                new Quaternion(skeleton->Transform.Rotation.X, skeleton->Transform.Rotation.Y,
                    skeleton->Transform.Rotation.Z, skeleton->Transform.Rotation.W),
                new Vector3(skeleton->Transform.Scale.X, skeleton->Transform.Scale.Y, skeleton->Transform.Scale.Z));
            // Read-only diagnostic (Camera/MountProbe.cs): the last root handed to the library for a watched draw object.
            var watch = RootWatch;
            if (watch != null) watch.Note((nint)Access.CharBase, root);
            return root;
        }
    }

    /// <summary>Set only while the mount probe runs (Camera/MountProbe.cs); null otherwise (one null check per read).</summary>
    internal static RootReadWatch? RootWatch;

    /// <summary>Remembers the last skeleton root the library read for up to two draw objects (rider, mount).</summary>
    internal sealed class RootReadWatch
    {
        public nint TargetA;
        public nint TargetB;
        public RootTransform LastA;
        public RootTransform LastB;
        public int ReadsA;
        public int ReadsB;
        public long LastTicksA;
        public long LastTicksB;

        public void Note(nint charBase, RootTransform root)
        {
            if (charBase == nint.Zero) return;
            if (charBase == TargetA) { LastA = root; ReadsA++; LastTicksA = Environment.TickCount64; }
            else if (charBase == TargetB) { LastB = root; ReadsB++; LastTicksB = Environment.TickCount64; }
        }
    }

    public bool TryGetDominantAnimation(out RagdollAnimationSample sample)
    {
        sample = default;
        var found = false;
        var skeleton = Access.CharBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount < 1 || skeleton->PartialSkeletons == null) return false;
        var animated = skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(0);
        if (animated == null) return false;

        // The animation with the most weight is the one the pose mostly comes from.
        var bestWeight = 0f;
        for (var i = 0; i < animated->AnimationControls.Length; i++)
        {
            var control = animated->AnimationControls[i].Value;
            if (control == null) continue;
            var binding = control->hkaAnimationControl.Binding.ptr;
            if (binding == null || binding->Animation.ptr == null) continue;
            var weight = control->hkaAnimationControl.Weight;
            var duration = binding->Animation.ptr->Duration;
            if (!(weight > bestWeight) || !(duration > 0f)) continue;
            bestWeight = weight;
            sample = new RagdollAnimationSample((nint)binding->Animation.ptr, control->hkaAnimationControl.LocalTime, duration);
            found = true;
        }
        return found;
    }

    public int PartCount => GameRoot->PartialSkeletons == null ? 0 : GameRoot->PartialSkeletonCount;

    public bool PartAvailable(int part)
    {
        var pose = PartPose(part);
        return pose != null && pose->Skeleton != null;
    }

    public bool PartHasPose(int part)
    {
        var pose = PartPose(part);
        return pose != null && pose->ModelPose.Data != null;
    }

    public bool PartInSync(int part) => PartPose(part)->ModelInSync != 0;
    public nint PartIdentity(int part) => (nint)PartPose(part)->Skeleton;
    public nint PartPoseIdentity(int part) => (nint)PartPose(part);

    public Span<BoneQs> PartModelPose(int part)
    {
        var pose = PartPose(part);
        return pose->ModelPose.Data == null ? Span<BoneQs>.Empty : new(pose->ModelPose.Data, pose->ModelPose.Length);
    }

    public int PartModelPoseLength(int part) => PartPose(part)->ModelPose.Length;

    public int PartBoneNameCount(int part) => PartPose(part)->Skeleton->Bones.Length;
    public string? PartBoneName(int part, int bone) => PartPose(part)->Skeleton->Bones[bone].Name.String;
    public int PartParentCount(int part) => PartPose(part)->Skeleton->ParentIndices.Length;
    public short PartParent(int part, int bone) => PartPose(part)->Skeleton->ParentIndices[bone];

    public ReadOnlySpan<BoneQs> PartReferencePose(int part)
    {
        var skeleton = PartPose(part)->Skeleton;
        return skeleton->ReferencePose.Data == null
            ? ReadOnlySpan<BoneQs>.Empty
            : new(skeleton->ReferencePose.Data, skeleton->ReferencePose.Length);
    }

    public int PartReferenceCount(int part) => PartPose(part)->Skeleton->ReferencePose.Length;

    public void ResyncPartModelPose(int part)
    {
        var pose = PartPose(part);
        pose->ModelInSync = 0;
        pose->SyncModelSpace();
    }

    public int PartConnectedBone(int part) => GameRoot->PartialSkeletons[part].ConnectedBoneIndex;
    public int PartConnectedParentBone(int part) => GameRoot->PartialSkeletons[part].ConnectedParentBoneIndex;
}
