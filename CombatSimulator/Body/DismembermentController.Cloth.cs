// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Numerics;
using AdvancedRagdoll.Attachment;
using static CombatSimulator.Animation.Hosting.FfxivMeshSource;

namespace CombatSimulator.Animation;

public unsafe partial class DismembermentController
{
    private readonly record struct SkinSlot(nint Model, nint Resource, uint Attributes, uint Shapes);
    private readonly record struct SkinStamp(nint Actor, nint Skeleton, int Bones, SkinSlot Top, SkinSlot Lower);
    private SkinStamp bodyStamp;
    private System.Threading.Tasks.Task<GarmentBodySurface?>? bodyBuild;
    private Matrix4x4[]? bodyReference, bodySkin;
    private bool surfaceLogged;
    private int surfaceRetry;

    private GarmentBodySurface? UpdateBodySurface(nint actor)
    {
        if (objectTable.LocalPlayer?.Address != actor || boneService.TryGetSkeleton(actor) is not { } skel ||
            skel.CharBase == null || skel.CharBase->Models == null || skel.CharBase->SlotCount <= 3 ||
            skel.Pose == null || skel.HavokSkeleton == null ||
            !TryGetSkeletonWorldTransform(skel,out var pos,out var rot)) return null;

        static SkinSlot Slot(SkeletonAccess source, int index)
        {
            var model = source.CharBase->Models[index];
            return model == null ? default : new((nint)model,(nint)model->ModelResourceHandle,
                model->EnabledAttributeIndexMask,model->EnabledShapeKeyIndexMask);
        }

        var stamp = new SkinStamp(actor,(nint)skel.HavokSkeleton,skel.BoneCount,Slot(skel,1),Slot(skel,3));
        if (stamp != bodyStamp || (bodyBuild == null && ++surfaceRetry >= 120))
        {
            surfaceRetry = 0;
            bodyStamp = stamp;
            bodyBuild = null;
            surfaceLogged = false;
            if (!RagdollController.TryBuildReferenceModelTransforms(new Hosting.FfxivSkeletonPose(actor,skel),out var rest)) return null;
            bodyReference = new Matrix4x4[rest.Length];
            bodySkin = new Matrix4x4[rest.Length];
            for (int i=0;i<rest.Length;i++)
                if (!Matrix4x4.Invert(rest[i],out bodyReference[i])) return null;
            var snapshot = BuildRenderedGeometrySnapshot(actor,skel,bodyRest:true);
            if (snapshot.TriangleIndices.Length == 0)
            {
                log.Verbose("GearDrop: no visible body surface, using capsules");
                return null;
            }
            // Only owned managed arrays cross the thread boundary.
            bodyBuild = System.Threading.Tasks.Task.Run<GarmentBodySurface?>(() =>
                new GarmentBodySurface(snapshot.Vertices,snapshot.TriangleIndices));
        }
        if (bodyBuild == null || !bodyBuild.IsCompleted || bodySkin == null || bodyReference == null ||
            skel.Pose->ModelPose.Length < bodySkin.Length) return null;
        if (bodyBuild.IsFaulted)
        {
            log.Warning(bodyBuild.Exception!, "GearDrop: body surface build failed, using capsules");
            bodyBuild = null;
            return null;
        }
        var surface = bodyBuild.Result;
        if (surface == null) return null;
        var world = Matrix4x4.CreateScale(GetCharacterScale(actor,skel)) *
            Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(pos);
        for (int i=0;i<bodySkin.Length;i++)
            bodySkin[i] = bodyReference[i] * QsToMatrix(skel.Pose->ModelPose.Data[i]) * world;
        if (!surface.Update(bodySkin)) return null;
        if (!surfaceLogged)
        {
            log.Info($"GearDrop: live body surface triangles={surface.FaceCount} topShapes={stamp.Top.Shapes:X} lowerShapes={stamp.Lower.Shapes:X}");
            surfaceLogged = true;
        }
        return surface;
    }

    private struct ClothBinding
    {
        public int Index, Part, Anchor, Link;
        public string Name;
        public Matrix4x4 InverseRest, FromWorld;
    }

    private float[] BindCloth(SkeletonAccess skel, GarmentRig rig, string[] names)
    {
        if (!RagdollController.TryBuildReferenceModelTransforms(new Hosting.FfxivSkeletonPose(0, skel), out var rest))
            throw new InvalidOperationException("No reference pose");
        var skeleton = skel.CharBase->Skeleton;
        var mobility = new float[names.Length];
        rig.ClothBones = new ClothBinding[names.Length];
        for (int i=0;i<names.Length;i++)
        {
            var name = names[i];
            int b = boneService.ResolveBoneIndex(skel,name);
            ref var bind = ref rig.ClothBones[i];
            bind.Name = name;
            bind.Index = -1;
            mobility[i] = 1;
            if ((uint)b >= rest.Length || !Matrix4x4.Invert(rest[b],out bind.InverseRest)) continue;
            bind.Index = b;
            if (name.StartsWith("j_ex_",StringComparison.Ordinal) || name.StartsWith("j_sk_",StringComparison.Ordinal)) continue;
            mobility[i] = rig.Bodies.Exists(rb=>rb.Pinned && rb.BoneIndex==b) ? .06f : .45f;
        }
        // A clothing-only partial may no longer exist on the undressed source.
        // Bind it to the clone's connection in both reference and current space.
        for (int ps=1;ps<skeleton->PartialSkeletonCount;ps++)
        {
            var part = &skeleton->PartialSkeletons[ps];
            var pose = part->GetHavokPose(0);
            int anchor = part->ConnectedParentBoneIndex, link = part->ConnectedBoneIndex;
            if (pose==null || pose->Skeleton==null || (uint)anchor>=rest.Length) continue;
            var h = pose->Skeleton;
            int n = h->Bones.Length;
            if (n>4096 || (uint)link>=n || h->ParentIndices.Length<n || h->ReferencePose.Length<n ||
                h->Bones[link].Name.String!=BoneName(skel,anchor)) continue;
            var local = new Matrix4x4[n];
            bool valid = true;
            for (int j=0;j<n;j++)
            {
                int parent = h->ParentIndices[j];
                if (parent>=j) { valid=false; break; }
                local[j] = QsToMatrix(h->ReferencePose.Data[j]);
                if (parent>=0) local[j] *= local[parent];
            }
            if (!valid || !Matrix4x4.Invert(local[link],out var inv)) continue;
            for (int j=0;j<n;j++)
            {
                int i = Array.IndexOf(names,h->Bones[j].Name.String);
                if (i<0 || j==link || rig.ClothBones[i].Index>=0) continue;
                ref var bind = ref rig.ClothBones[i];
                if (!Matrix4x4.Invert(local[j]*inv*rest[anchor],out bind.InverseRest)) continue;
                bind.Index=j; bind.Part=ps; bind.Anchor=anchor; bind.Link=link;
            }
        }
        return mobility;
    }

    // The source may have unloaded the clothing skeleton. Move the entire partial,
    // including its connection, so native consumers of absolute model poses and
    // consumers that reconstruct the attachment both see the same transform.
    private static void AlignGarmentPartials(SkeletonAccess skel, GarmentRig rig)
    {
        var skeleton = skel.CharBase->Skeleton;
        for (int ps=1; ps<skeleton->PartialSkeletonCount; ps++)
        {
            var part = &skeleton->PartialSkeletons[ps];
            int anchor = part->ConnectedParentBoneIndex, link = part->ConnectedBoneIndex;
            if ((uint)anchor>=skel.Pose->ModelPose.Length || !rig.MirrorOwners.ContainsKey(anchor)) continue;
            var pose = part->GetHavokPose(0);
            if (pose==null || pose->Skeleton==null || pose->ModelInSync==0 ||
                pose->ModelPose.Length!=pose->Skeleton->Bones.Length || (uint)link>=pose->ModelPose.Length ||
                pose->Skeleton->Bones[link].Name.String!=BoneName(skel,anchor)) continue;
            var connection = QsToMatrix(pose->ModelPose.Data[link]);
            var target = QsToMatrix(skel.Pose->ModelPose.Data[anchor]);
            if (!Matrix4x4.Invert(connection,out var inverse)) continue;
            var transform = inverse*target;
            if (!Matrix4x4.Decompose(transform,out _,out var rotation,out _) ||
                !float.IsFinite(rotation.LengthSquared()+transform.Translation.LengthSquared())) continue;
            for (int i=0;i<pose->ModelPose.Length;i++)
            {
                ref var m = ref pose->ModelPose.Data[i];
                var p = Vector3.Transform(new Vector3(m.Translation.X,m.Translation.Y,m.Translation.Z),transform);
                var q = rotation*new Quaternion(m.Rotation.X,m.Rotation.Y,m.Rotation.Z,m.Rotation.W);
                m.Translation.X=p.X; m.Translation.Y=p.Y; m.Translation.Z=p.Z;
                m.Rotation.X=q.X; m.Rotation.Y=q.Y; m.Rotation.Z=q.Z; m.Rotation.W=q.W;
            }
        }
    }

    private void DriveCloth(SkeletonAccess skel, Clone c, GarmentRig rig, GarmentMeshConstraints cloth, GarmentBodySurface? surface)
    {
        if (!TryGetSkeletonWorldTransform(skel,out var pos,out var rot)) return;
        var skeleton = skel.CharBase->Skeleton;
        var scale = skeleton->Transform.Scale;
        var world = Matrix4x4.CreateScale(scale.X,scale.Y,scale.Z)*Matrix4x4.CreateFromQuaternion(rot)*Matrix4x4.CreateTranslation(pos);
        if (!Matrix4x4.Invert(world,out var inverse)) return;
        for (int i=0;i<rig.ClothBones.Length;i++)
        {
            ref var b = ref rig.ClothBones[i];
            if (b.Index<0) { cloth.Skin[i]=world; continue; }
            if (b.Part>=skeleton->PartialSkeletonCount) return;
            var part = &skeleton->PartialSkeletons[b.Part];
            var pose = b.Part==0 ? skel.Pose : part->GetHavokPose(0);
            if (pose==null || pose->Skeleton==null || (uint)b.Index>=pose->ModelPose.Length ||
                (uint)b.Index>=pose->Skeleton->Bones.Length || pose->Skeleton->Bones[b.Index].Name.String!=b.Name) return;
            var frame = world;
            b.FromWorld = inverse;
            if (b.Part!=0)
            {
                if (part->ConnectedBoneIndex!=b.Link || part->ConnectedParentBoneIndex!=b.Anchor ||
                    (uint)b.Link>=pose->ModelPose.Length || (uint)b.Anchor>=skel.Pose->ModelPose.Length ||
                    !Matrix4x4.Invert(QsToMatrix(pose->ModelPose.Data[b.Link]),out var invLink)) return;
                frame = invLink*QsToMatrix(skel.Pose->ModelPose.Data[b.Anchor])*world;
                if (!Matrix4x4.Invert(frame,out b.FromWorld)) return;
            }
            cloth.Skin[i] = b.InverseRest*QsToMatrix(pose->ModelPose.Data[b.Index])*frame;
        }
        Span<GarmentMeshConstraints.Capsule> body = stackalloc GarmentMeshConstraints.Capsule[rig.Bodies.Count];
        int count=0;
        // The capsules of the ragdoll that hosts the rig, else of the ragdoll driving the body the garment
        // follows (the player's, an ally's or an enemy's own). A glove or a boot comes off the body at once:
        // it only meets the ground (its rig bodies collide with the body).
        bool paired = IsPairedGearPiece(c);
        var ragdoll = paired ? null
            : c.GearRagdollRig != null ? PlayerRagdollController
            : rig.DirectFollow && FollowedSource(c) != nint.Zero ? RagdollFor?.Invoke(c.SourceAddress)
            : null;
        if (ragdoll != null && (c.GearRagdollRig != null ||
            (ragdoll.IsSimulationReady && ragdoll.TargetCharacterAddress == c.SourceAddress)))
            foreach (var rb in rig.Bodies)
                if (ragdoll.TryGetBoneCapsule(rb.BoneName,out var cap))
                {
                    var axis = Vector3.Transform(Vector3.UnitY,cap.Orientation)*cap.HalfLength;
                    body[count++] = new(cap.Center-axis,cap.Center+axis,cap.Radius+.004f);
                }
        if (count==0 && !paired)
        {
            Span<GarmentFlatten.Segment> segments = stackalloc GarmentFlatten.Segment[body.Length];
            count = CollectSourceBodySegments(c,rig,segments);
            for (int i=0;i<count;i++)
            {
                var h = rig.Bodies[i].HalfExtents;
                body[i] = new(segments[i].A,segments[i].B,Math.Min(h.X,h.Z));
            }
        }
        if (c.Override is { } active)
        {
            active.TearTime += frameDt;
            cloth.OpenSeam(active.Pairs, active.TearTime, active.High, active.Low, active.Width);
        }
        cloth.Advance(frameDt,body[..count],c.GearGroundY,surface);
        // Compare frame-to-frame motion of the source bones with the solver's
        // relative patch corrections, before amplification for skinning weights.
        if (rig.DirectFollow && rig.MotionTime < 6)
        {
            if (rig.MotionTime >= 3)
            {
                if (rig.PreviousCorrections is { } previous)
                {
                    for (int i = 0; i < previous.Length; i++)
                    {
                        rig.PeakClothStep = Math.Max(rig.PeakClothStep, Vector3.Distance(previous[i], cloth.Correction[i]));
                        previous[i] = cloth.Correction[i];
                    }
                }
                else rig.PreviousCorrections = (Vector3[])cloth.Correction.Clone();
            }
            rig.MotionTime += frameDt;
            if (rig.MotionTime >= 6)
            {
                log.Verbose($"GearDrop: slot={c.GearKeepModelSlot} direct follow 3-6s peak step: source={rig.PeakBoneStep*1000:F3} mm clothCorrection={rig.PeakClothStep*1000:F3} mm surface={cloth.SurfaceHits}/{cloth.Count} seamPushes={cloth.SeamPushes}/{cloth.SeamSamples}");
                rig.PreviousCorrections = null;
            }
        }
        for (int i=0;i<rig.ClothBones.Length;i++)
        {
            ref var b = ref rig.ClothBones[i];
            if (b.Index<0) continue;
            var d = Vector3.TransformNormal(cloth.Correction[i],b.FromWorld);
            // Spare channels carry 64/255 of the vertex. Limit their contribution to 4 cm.
            if(c.Override!=null && i>=c.Override.First)
            {
                d*=3f;
                if(d.LengthSquared()>.16f*.16f) d=Vector3.Normalize(d)*.16f;
            }
            if (!(d.LengthSquared()<.25f)) continue;
            var pose = b.Part==0 ? skel.Pose : skeleton->PartialSkeletons[b.Part].GetHavokPose(0);
            ref var m = ref pose->ModelPose.Data[b.Index];
            ref var t = ref m.Translation;
            if(c.Override is { } binding && i>=binding.First)
            {
                d += Vector3.TransformNormal(cloth.OpeningOffset[i], inverse);
                var (center,angle)=cloth.Patch(i);
                float radians=angle.Length();
                if(radians>1e-5f && float.IsFinite(radians))
                {
                    var axis=Vector3.Transform(angle/radians,Quaternion.Inverse(rot));
                    var delta=Quaternion.CreateFromAxisAngle(axis,radians);
                    var arm=new Vector3(t.X,t.Y,t.Z)-Vector3.Transform(center,inverse);
                    var pivot=Vector3.Transform(arm,delta)-arm;
                    var q=Quaternion.Normalize(delta*new Quaternion(m.Rotation.X,m.Rotation.Y,m.Rotation.Z,m.Rotation.W));
                    if(pivot.LengthSquared()<.25f && float.IsFinite(q.LengthSquared()))
                    {
                        d+=pivot;
                        m.Rotation.X=q.X; m.Rotation.Y=q.Y; m.Rotation.Z=q.Z; m.Rotation.W=q.W;
                    }
                }
            }
            t.X+=d.X; t.Y+=d.Y; t.Z+=d.Z;
            if (surface != null && c.Override != null && b.Part == 0)
                cloth.Skin[i] = b.InverseRest * QsToMatrix(m) * world;
        }
        if (surface == null || c.Override is not { } torn) return;
        cloth.CheckSeams(surface);
        for (int i=torn.First;i<rig.ClothBones.Length;i++)
        {
            ref var bone = ref rig.ClothBones[i];
            if (bone.Index < 0 || bone.Part != 0) continue;
            var push = Vector3.TransformNormal(cloth.SeamCorrection[i],inverse);
            if (!(push.LengthSquared() < .04f)) continue;
            ref var translation = ref skel.Pose->ModelPose.Data[bone.Index].Translation;
            translation.X += push.X;
            translation.Y += push.Y;
            translation.Z += push.Z;
        }
    }
}
