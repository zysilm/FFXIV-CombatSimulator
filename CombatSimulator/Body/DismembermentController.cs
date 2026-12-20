// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using BepuPhysics;
using BepuPhysics.Collidables;
using AdvancedRagdoll.Attachment;
using BepuPhysics.Constraints;
using BepuUtilities.Memory;
using CombatSimulator.Dev;
using CombatSimulator.Integration;
using CombatSimulator.Animation.SurfaceProfiles;
using AdvancedRagdoll.MeshVolume;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Lumina.Data.Parsing;
using BepuSimulation = BepuPhysics.Simulation;
using RenderModel = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model;
using RenderMaterial = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Material;

namespace CombatSimulator.Animation;

/// <summary>
/// Dismemberment "substitute" half: for each severed limb, spawn a CLONE of the dying character that
/// shows ONLY that limb (everything else collapsed to ~0 scale), copies the full appearance
/// (CharacterSetup base + live Glamourer state when installed), freezes its animation, and drives it as
/// a rigid body (reusing the weapon-drop pattern) so the visible limb tumbles to the ground. The body
/// side hides the same limb separately (RagdollController.HideLimbSubtree), so it looks severed.
/// </summary>
public unsafe partial class DismembermentController : IDisposable
{
    private readonly BoneTransformService boneService;
    private readonly GlamourerIpc glamourerIpc;
    // Plays the combat death animation on a severed head's clone (the combat simulator's AnimationController); null:
    // the clone keeps the pose it was spawned in.
    private readonly Action<nint>? playCloneDeathAnimation;
    private readonly IObjectTable objectTable;
    private readonly IDismembermentSettings config;
    // What the local simulation's contact callbacks read on the physics worker threads: a copy of the
    // settings taken before each step, never the Configuration itself.
    private readonly HostSettings contactSettings = new();
    private readonly IHostSettingsSource contactSettingsSource;
    private readonly IPluginLog log;

    // Limb physics proxy (one capsule shape shared by all limb bodies). Generic limb-sized chunk.
    private const float LimbRadius = 0.06f;
    private const float LimbHalfLength = 0.14f;
    private const float LimbMass = 4f;
    private const float GearPieceMass = 0.4f; // dropped hat/accessory mass (light; body shell overrides)
    private const float GearAutoExpireFadeFraction = 0.25f; // auto-recycle: fade over the final quarter of the lifetime
    private const int MaxPendingFrames = 120;
    private const int GlamourRetryFrames = 6;
    private const int GlamourFinalGraceFrames = 30;
    private const int GlamourDrawStableFrames = 3;
    private const int GlamourFallbackStableFrames = 12;
    // A clone is drawn (per the original timing) but its limb bone may not resolve immediately
    // on a cold model load. Keep it hidden until the bone appears; only after this many frames
    // (~10s) do we conclude the wrong/placeholder model was built and drop the clone.
    private const int MaxResolveFrames = 600;
    private const uint CloneSlotStart = 200;
    private const uint CloneSlotEndExclusive = 249;
    private const int ReservedPlayerCloneSlots = 16; // headroom for a full KO strip (up to 7 gear) + PC dismember
    private const int CloneSlotReuseCooldownFrames = 30;
    private const float GearGroundClearance = 0.012f;
    private const float GearHatGroundClearance = 0.024f;
    private const float GearGroundVisualSkin = 0.006f;
    private const int GearGarmentHandoffFrames = 30;
    private const float GearGarmentHandoffSpring = 3.0f;
    private const float GearGarmentHandoffMaxFollowSpeed = 1.4f;
    private const float GearGarmentHandoffMaxVelocityDelta = 0.16f;
    private const float GearGarmentHandoffReleaseDistance = 0.65f;
    private const float GearGarmentHandoffGroundReleaseHeight = 0.11f;
    private const float GearBodyHandoffSlip = 0.10f;
    private const float GearLegsHandoffSlip = 0.06f;
    // Body / legs garments always come off "half off, hanging on the body" (GarmentTether): a garment with
    // held parts waits on the body until it has come to rest, one with nothing ticked comes off once
    // Hold slip and Tearing have played (GarmentRelease).
    // All frame counts are 60fps-equivalent.
    private const bool StayOnBodyUsesTether = true;
    private static readonly float GarmentPull = GarmentTether.PullScale(GarmentTether.DefaultPull);
    private const int ClothHoldMinFrames = 18;             // always attach at least ~0.3s
    private const float ClothHoldRestSpeed = 0.15f;        // anchor speed (m/s) below which the body is "settled"
    private const int MdlStringTableHeaderSize = 8;
    private const int MdlModelHeaderSize = 56;
    private const int MdlElementIdSize = 32;
    private const int MdlMeshHeaderSize = 36;
    private const int MdlShapeHeaderSize = 16;
    private const int MdlBoundingBoxSize = 32;
    private const int MdlModelDataSafetyLimit = 4 * 1024 * 1024;
    private const int GearPhysicsCollapseFrame = 60;
    // Garment rig swing-limit relaxation: joints spawn at GarmentRigInitialSwingFactor of their ROM and
    // widen to full over this many 60fps-equivalent frames (~1s), so the garment holds its worn shape at
    // the instant of physics handoff, then softens to drape/slide.
    private const int GarmentSwingRelaxFrames = 60;
    private const float BodyGarmentInitialSwingFactor = 0.16f;
    private const int BodyGarmentSwingHoldFrames = 10;
    private const int BodyGarmentSwingRelaxFrames = 96;
    private const int BodyGarmentPoseGuideHoldFrames = 16;
    private const int BodyGarmentPoseGuideFadeFrames = 100;
    private const float BodyGarmentPoseGuideFrequency = 5.5f;
    private const float BodyGarmentPoseGuideTorsoForce = 0.95f;
    private const float BodyGarmentPoseGuideShoulderForce = 0.70f;
    private const float BodyGarmentPoseGuideArmForce = 0.42f;

    private BufferPool? bufferPool;
    private BepuSimulation? simulation;
    private readonly HashSet<(int, int)> connectedPairs = new();
    private readonly HashSet<int> restrictedStaticHandles = new();
    private readonly HashSet<int> pcCollisionBodyHandles = new();
    private readonly HashSet<int> gearDynamicBodyHandles = new();
    // Local-sim garment rig bodies + their jointed pairs, so the narrow phase lets a garment rig
    // collide with the corpse proxies/ground while its own directly-jointed segments do not explode.
    private readonly HashSet<int> gearRigDynamicBodyHandles = new();
    private readonly HashSet<(int, int)> gearRigConnectedPairs = new();
    // Local-sim bodies that must not touch the body-collision proxies: single dropped pieces (they fall
    // straight to the ground by design) and garment rig segments that are still around the body. A
    // segment leaves this set once it has come off the body and collapsed flat.
    private readonly HashSet<int> gearNoBodyContactHandles = new();
    private readonly List<NpcCollisionState> pcNpcCollisionStates = new();
    private readonly HashSet<nint> pcNpcCollisionAddresses = new();
    private TypedIndex limbShapeIndex;
    private BodyInertia limbInertia;
    private uint nextEntityId = 0xF2000001;
    private long nextCloneSeq;
    private readonly Queue<uint> freeCloneSlots = new();
    private readonly Queue<(uint Slot, int Frames)> coolingCloneSlots = new();
    private readonly HashSet<int> coolingCloneSlotSet = new();
    private bool cloneSlotQueueInitialized;

    // Frame-rate decoupling. Physics steps at a FIXED 1/60 via an accumulator so it advances at real
    // wall-clock speed at any render framerate (was one hard 1/60 step per rendered frame -> slow-motion
    // above 60fps, fast below). substepsThisFrame = fixed steps taken this frame; the gear timing
    // counters advance by it so their transitions stay locked to the physics. Every conversion here is
    // an exact identity at 60fps (dt ~= 1/60 -> exactly one substep per frame).
    private readonly System.Diagnostics.Stopwatch frameClock = System.Diagnostics.Stopwatch.StartNew();
    private double physicsAccumulator;
    private float frameDt = 1f / 60f;
    private float attachmentFrameDt = 1f / 60f;
    private int substepsThisFrame = 1;
    private const float FixedStep = 1f / 60f;
    private const float MinFrameDt = 1f / 240f;
    private const float MaxFrameDt = 1f / 30f;
    private const int MaxSubstepsPerFrame = 4;

    public float DismemberActivationImpulse { get; set; }
    public bool EnablePcDismemberNpcCollision { get; set; }
    public Func<IReadOnlyList<nint>>? PcDismemberNpcCollisionProvider { get; set; }
    public RagdollController? PlayerRagdollController { get; set; }

    /// <summary>The death ragdoll driving the character at an address (the player's or an enemy's), or null
    /// while it has none. A separated part scheduled "on ragdoll activated" waits until this ragdoll's
    /// physics has started; a part separated at death keeps its piece hidden on the body until then.</summary>
    public Func<nint, RagdollController?>? RagdollFor { get; set; }

    // A part scheduled for the ragdoll's start is dropped if no ragdoll starts for its body by then.
    private const float MaxRagdollWaitSeconds = 60f;

    /// <summary>Optional sink for the body-side recoil: (sourceAddress, body-side bone, angular
    /// velocity). When the piece is kicked away with the activation impulse, the stump above the cut
    /// is spun so it visibly flicks up instead of being pushed straight into the body.</summary>
    public Action<nint, string, Vector3>? ReactionRecoilSink { get; set; }

    /// <summary>How hard the stump above a cut flicks up — the cut-end recoil speed (m/s). Applied
    /// when a piece is kicked off (needs the activation impulse to fire). 0 disables the recoil.</summary>
    public float ReactionRecoilStrength { get; set; }

    /// <summary>Scales the dropped-head collision hull (1 = default). Tune against the debug overlay.</summary>
    public float HeadShapeScale { get; set; } = 1f;

    /// <summary>Extra downward offset of the visible head vs its collision hull (m); raises HeadShape
    /// drop to sink a floating head onto the ground.</summary>
    public float HeadShapeDrop { get; set; }

    /// <summary>Optional lookup for client-spawned BNpc identity. Native BNpc setup is the stable path
    /// for monster/creature dismember clones; selected world NPCs may not have these ids cached.</summary>
    public Func<nint, (uint BNpcBaseId, uint BNpcNameId)>? EnemyNpcIdentityResolver { get; set; }

    private sealed class Clone
    {
        public nint SourceAddress;
        // The actor the piece came off (its object-table slot and entity when the clone was made): its
        // skeleton is read only while that same actor is still there (FollowedSource).
        public uint SourceObjectIndex, SourceEntityId;
        public bool SourceReleased; // that actor has its outfit back: nothing follows it any more
        public string LimbRootBone = "";
        public int ObjectIndex = -1;
        public long CreatedSeq;
        public BattleChara* Chara;
        public IGameObject? GameObjectRef;
        public Vector3 SeveranceWorldPos;
        public Quaternion SeveranceWorldRot;
        public Vector3 OutwardWorldDir;
        public bool IsPlayerControlledSource;
        public bool DrawEnabled;
        public int FramesWaited;
        public int SettleFrames;   // let the clone idle into a real pose before freezing
        public bool Armed;         // frozen + body created + driving
        public int LimbIndex = -1;
        public Vector3 LimbRootModelPos;
        public List<(int Idx, Vector3 T, Quaternion R, Vector3 S)>? LimbSnapshot; // frozen limb pose
        public List<TypedIndex>? Shapes; // compound + child shapes to dispose
        public BodyHandle? Body;
        public RagdollController.ExternalBodyHandle? GearRagdollBody;
        public RagdollController.ExternalRigHandle? GearRagdollRig;
        public GarmentRig? GearGarmentRig;
        public LimbRig? Rig;
        public StaticHandle? GroundTile;
        public TypedIndex? GroundShape;
        public bool KeepTimelineRunning;
        public bool UseMonsterAppearance;
        public int ExpectedModelCharaId;
        public string? GlamourBase64;
        public int GlamourFramesUntil = -1;
        public int GlamourAttemptsLeft;
        public bool GlamourApplyAccepted;
        public bool GlamourSyncFailed;
        public nint GlamourObservedDrawObject;
        public int GlamourStableDrawFrames;
        public HandoffSnapshot? Handoff;
        public int ResolveFramesWaited; // frames spent (hidden) waiting for the limb bone to load
        public Vector3 SourceScale = Vector3.One; // source's draw scale, applied so big enemies' pieces match
        public int ExpectedSkeletonBoneCount;
        public int ExpectedSkeletonParentCount;
        public int ExpectedSkeletonSignature;

        // Gear-drop mode: when >= 0 this clone is NOT a severed limb but a single dropped equipment
        // piece. Every model on the clone is hidden EXCEPT this CharacterBase model slot; paired hand/
        // foot slots additionally isolate one skeleton side. The result is driven as its own body.
        // -1 = limb mode.
        public int GearKeepModelSlot = -1;
        // What the kept model physically is (GearCoverage, from the bones its mesh covers); every physics choice
        // reads this, the model slot only names the model to keep and restore.
        public GearKind GearKind;
        public GearDropOperation? GearOperation;
        public System.Threading.Tasks.Task<ModelGeometryData?>? GarmentInput;
        public System.Threading.Tasks.Task<GarmentModelCache.Entry?>? ModelTask;
        public float TearWidth = 1;                          // read with the other tear options when the model is prepared
        public GarmentOverride? Override;
        public string? GearExpectedAppearanceSignature;
        // Paired model slots (Hands/Feet) use one clone per side. Only this opposite arm/leg subtree is
        // hidden; preserving the visible side's full bind pose avoids stretching blended gear vertices.
        public string? GearHiddenOppositeRootBone;
        public int GearHiddenOppositeRootIndex = -1;
        public List<(int Slot, nint Ptr)>? GearHiddenModels; // nulled model pointers, restored on despawn
        public HashSet<int>? GearHiddenSlots;                // slots already cached (avoid dup caching)
        public Vector3 GearExtraOffset;                      // body-frame offset bone->piece centroid
        public bool GearHideSkin;                            // clothing: hide the baked-in skin material(s)
        public List<(int Idx, nint Ptr)>? GearHiddenMaterials; // nulled skin material pointers (restored)
        public HashSet<int>? GearHiddenMatSet;
        public List<(int Idx, Vector3 T, Quaternion R, Vector3 S)>? GearPoseSnapshot; // frozen pose (independent)
        public List<GearPartialPoseSnapshot>? GearPartialPoseSnapshots; // frozen non-body partial skeletons
        public Dictionary<int, (Vector3 T, Quaternion R)>? GearCapById; // captured rest pose by bone idx (skirt hang)
        public float GearGroundY = float.NegativeInfinity;   // ground height for the skirt-hang / sink clamp
        public Vector3 GearBoxHalf;                          // collision proxy half-extents (for the sink clamp)
        public GearShapePart[]? GearShapeParts;              // local proxy parts used for visual ground settling
        public float GearShapeScale = 1f;
        public float GearMass = GearPieceMass;
        public bool GearCollapsedPhysicsApplied;              // Bepu shape replaced to match final visual deflate
        public float GearGroundVisualOffset;                  // smoothed visual-only downward ground settle offset
        public int GearArmedFrames;                          // frames since the rigid body was armed
        public float GearAutoExpireElapsed;                  // wall-clock seconds since armed (auto-recycle)
        public int GearRestFrames;                           // consecutive near-rest frames
        public int GearDeflateFrames;                        // bounded fake cloth-collapse progress
        public Vector3 GearHandoffPrevAnchorWorld;           // source-body anchor used for short garment drag
        public bool GearHandoffHasPrevAnchor;
        public Quaternion GearHandoffPrevAnchorRot = Quaternion.Identity;
        public Vector3 GearHandoffReleaseVelocity;
        public Vector3 GearHandoffReleaseAngularVelocity;
        public bool GearHandoffHasReleaseVelocity;
        public bool GearVisualBindStarted;
        public Vector3 GearVisualBindLastRootPos;
        public Quaternion GearVisualBindLastRootRot = Quaternion.Identity;
        public bool GearVisualBindHasLastPose;
        public int GearBindElapsedFrames;                     // auto hold: 60fps-equiv frames since bind start
        public int GearBindRestFrames;                        // auto hold: consecutive near-rest frames (anchor settled)
        public bool GearRealAttachmentRequested;
        public RealAttachmentState? RealAttachment;
        public bool GearTethered;                             // half off: some rig segments stay on the body
        public bool GearSlideOff;                             // held segments slide off at once ("Slide off"), whatever the setting
        public bool GearNothingTicked;                        // no hold ticked: starts fully worn, off when the effects are done (GarmentRelease)
        public int GearHolds;                                 // GarmentTether bits that stay on, decided when queued
        public float GearGroundSampleX;                       // last horizontal position the ground was sampled at
        public float GearGroundSampleZ;
        public bool GearGroundHasSample;
        public int GearSquashAxis = -1;                       // locked gravity-aligned crush axis (-1 = unset)
        public bool GearLimp;                                 // came off the hanging way: joints open, no worn-shape hold
        public Vector3 GearStartVelocity;                     // average start velocity of the rig bodies (diagnostics)
        public int GearReleaseChecks;                         // release diagnostics logged so far (0.5 s, 2 s)
    }

    private sealed class GearPartialPoseSnapshot
    {
        public int PartialIndex;
        public string RootBoneName = "";
        public readonly List<(int Idx, Vector3 T, Quaternion R, Vector3 S)> Bones = new();
    }

    private sealed class HandoffSnapshot
    {
        public Vector3 SkeletonPos;
        public Quaternion SkeletonRot;
        public string RootBone = "";
        public Vector3 RootWorldPos;
        public Quaternion RootWorldRot;
        public readonly Dictionary<string, HandoffBone> Bones = new();
    }

    private struct HandoffBone
    {
        public Vector3 ModelPos;
        public Quaternion ModelRot;
        public Vector3 Scale;
        public Vector3 WorldPos;
        public Quaternion WorldRot;
        public Vector3 LinearVelocity;
        public Vector3 AngularVelocity;
    }

    private sealed class LimbRig
    {
        public readonly List<LimbBody> Bodies = new();
        public readonly HashSet<int> BoneIndices = new();
        public readonly List<(int, int)> ConnectedPairs = new();
        public readonly List<TypedIndex> Shapes = new();
    }

    private sealed class GarmentRig
    {
        public readonly List<GarmentRigBody> Bodies = new();
        public readonly HashSet<int> BoneIndices = new();
        public float MaxHalfExtent;
        // Local-sim rig only (GearRagdollRig == null): shapes + connected joint pairs to unwind on despawn.
        public readonly List<TypedIndex> Shapes = new();
        public readonly List<(int, int)> ConnectedPairs = new();
        // Local-sim swing constraints, relaxed from their tight spawn ROM to full over ~1s (the ragdoll-host
        // rig keeps its own copy inside ExternalRigHandle).
        public readonly List<GarmentSwingConstraint> SwingConstraints = new();
        public readonly List<GarmentPoseGuideConstraint> PoseGuideConstraints = new();
        public bool IsLocal;
        public bool DirectFollow;
        public float MotionTime, PeakBoneStep, PeakClothStep;
        public Vector3[]? PreviousCorrections;
        // Per body: collapse progress (0 worn volume .. 1 flat panel) and whether the collision box has
        // already been swapped for the flat one. See GarmentFlatten.
        public bool TetherLost;        // the body the pinned segments follow is gone; let them fall
        public int SourceUnreadableFrames;
        // Half off: the clone bones drawn exactly as worn, copied from the body each frame (every bone whose
        // nearest rig segment is pinned). Null until first needed; empty when nothing is pinned.
        public int[]? MirroredBones;
        public readonly Dictionary<int, int> MirrorOwners = new();
        public int SlipMode;
        public GarmentMeshConstraints? MeshConstraints;
        public ClothBinding[] ClothBones = Array.Empty<ClothBinding>();
        public float SlideProgress;
        public readonly GarmentRelease Release = new();
        public bool SlidOff;
        public float[] Flatten = Array.Empty<float>();
        public bool[] FlattenShapeApplied = Array.Empty<bool>();
    }

    private struct GarmentSwingConstraint
    {
        public ConstraintHandle Handle;
        public Vector3 AxisLocalA;
        public Vector3 AxisLocalB;
        public SpringSettings Spring;
        public float TargetSwing;
    }

    private struct GarmentPoseGuideConstraint
    {
        public ConstraintHandle Handle;
        public Quaternion TargetRelativeRotationLocalA;
        public float Frequency;
        public float MaxForce;
    }

    private struct GarmentRigBody
    {
        public int BoneIndex;
        public string BoneName;
        public int ExternalIndex;      // index into the ragdoll ExternalRig body list (ragdoll rig)
        public BodyHandle? LocalBody;   // local-sim body handle (local rig)
        public Quaternion BodyToBoneRotation;
        public Vector3 BodyToBoneOffsetLocal;
        public float SegmentHalfLength;
        public Vector3 HalfExtents;
        public float Mass;
        public bool Pinned;            // half off: this segment is carried by the body instead of falling
        public float SlipFraction, SlipSpeed;
        public Vector3 SlipOffset;
        public Vector3 PreviousBonePosition;
        public RigidPose FollowPose;
        public BodyVelocity FollowVelocity;
        public Vector3 DepthAxisLocal; // body-local front/back direction: the one a collapsing segment loses
    }

    private struct LimbBody
    {
        public int BoneIndex;
        public string Name;
        public BodyHandle Body;
        public Quaternion BodyToBoneRotation;
        public float SegmentHalfLength;
        public RagdollController.RagdollBoneDef Def;
    }

    // Body-collision proxy tracking one of the player's/NPC's bone segments. KINEMATIC (not static): a
    // static teleports each frame and traps resting pieces, whereas a kinematic body carries a velocity
    // so it pushes pieces smoothly — better for moving multi-bone actors.
    private struct NpcBoneStatic
    {
        public BodyHandle Handle;
        public TypedIndex Shape;
        public int BoneIndex;
        public int ParentBoneIndex;
        public string BoneName;
        public float CenterFactor;
        public Vector3 PreviousPosition;
        public Quaternion PreviousOrientation;
        public bool HasPreviousPose;
        public Vector3[]? MeshScratch;
    }

    private struct NpcCollisionState
    {
        public nint Address;
        public List<NpcBoneStatic> BoneStatics;
        public BodyHandle FallbackHandle;
        public TypedIndex FallbackShape;
        public bool IsFallback;
        public bool UsesRagdollDebug;
        public int RagdollGeometryGeneration;
        public Vector3 FallbackPrevPos;
        public bool FallbackHasPrev;
    }

    private sealed class Pending
    {
        public nint SourceAddress;
        public string LimbRootBone = "";
        // Spawn once the body's ragdoll physics has started (RagdollFor), not at once.
        public bool WaitForRagdoll;
        public float WaitedSeconds;
        public string? GlamourBase64;
        public HandoffSnapshot? LastSample;
        // Source identity captured at SCHEDULE time (the source is still alive then). Reading it
        // later in TrySpawn (~0.5s after death) races the source's teardown: a dead monster reports
        // ModelCharaId=0 and may no longer resolve, so the clone was built as a default human.
        public bool IdentityCaptured;
        public uint BNpcBaseId;
        public uint BNpcNameId;
        public int SourceModelCharaId;
        // Source's overall draw scale, also captured while alive. A scaled-up monster (the live
        // enemy) loses its size when rebuilt via SetupBNpc/ModelCharaId (which start at scale 1),
        // so the severed piece looked far too small versus the body.
        public Vector3 SourceScale = Vector3.One;
        public int SourceSkeletonBoneCount;
        public int SourceSkeletonParentCount;
        public int SourceSkeletonSignature;
        // What a human source RENDERS (race, body, face, equipment), captured with the identity above.
        // The game-side setup that CopyFromCharacter copies is the actor's own data, which Glamourer
        // and similar tools leave untouched. Null when the source does not draw a human model.
        public RenderedHumanAppearance? SourceRenderedHuman;
        public int GearKeepModelSlot = -1;
        public GearKind GearKind;
        public string? GearExpectedAppearanceSignature;
        public bool GearHideSkin;
        public string? GearHiddenOppositeRootBone;
        public bool GearRealAttachmentRequested;
        public bool GearTethered;
        public bool GearSlideOff;
        public bool GearNothingTicked;
        public int GearHolds;
    }

    private sealed class RenderedHumanAppearance
    {
        public CustomizeData Customize;
        public readonly EquipmentModelId[] Equipment = new EquipmentModelId[10];
    }

    private readonly List<Clone> clones = new();
    private readonly List<Pending> pending = new();
    private readonly HashSet<int> allocatedIndices = new();

    /// <summary>
    /// True when this actor address is one of our live helper clones (separated parts, armour and garment
    /// pieces). Checked against the clone list itself, which every delete path leaves through. Not by index:
    /// <c>allocatedIndices</c> holds ClientObjectManager slots (200–248), whereas <c>GameObject.ObjectIndex</c>
    /// of a client actor is that slot + 200 (clone slot 200 is object 400, while a spawned enemy in slot 0 is
    /// object 200), so an index comparison misses the clones and hits living enemies.
    /// </summary>
    public bool IsHelperClone(nint address)
    {
        if (address == 0) return false;
        foreach (var c in clones)
            if ((nint)c.Chara == address)
                return true;
        return false;
    }

    private static readonly string[] BodyGearHandoffBones =
    {
        "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c",
    };

    private static readonly string[] BodyGearVisualBindBones =
    {
        "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c",
    };

    private static readonly string[] LegsGearHandoffBones =
    {
        "j_kosi", "j_asi_a_l", "j_asi_a_r", "j_asi_b_l", "j_asi_b_r", "j_asi_c_l", "j_asi_c_r",
    };

    private static readonly string[] HumanoidSignatureBones =
    {
        "j_kosi", "j_sebo_a", "j_kubi",
        "j_ude_a_l", "j_ude_a_r",
        "j_asi_a_l", "j_asi_a_r",
    };

    private static readonly string[] HumanoidEnemyBones =
    {
        "j_kao",
        "j_ude_a_l", "j_ude_a_r",
        "j_ude_b_l", "j_ude_b_r",
        "j_asi_a_l", "j_asi_a_r",
        "j_asi_b_l", "j_asi_b_r",
    };

    // Internal, not public: IHostSettingsSource is internal to the library.
    internal DismembermentController(BoneTransformService boneService, GlamourerIpc glamourerIpc,
        Action<nint>? playCloneDeathAnimation, IObjectTable objectTable, IDismembermentSettings config,
        IHostSettingsSource contactSettingsSource, IPluginLog log)
    {
        this.boneService = boneService;
        this.glamourerIpc = glamourerIpc;
        this.playCloneDeathAnimation = playCloneDeathAnimation;
        this.objectTable = objectTable;
        this.config = config;
        this.contactSettingsSource = contactSettingsSource;
        this.log = log;
        boneService.OnRenderFrame += OnRenderFrame;
        boneService.OnFinalPoseModifiers += HideSeparatedPartsOnBodies;
        boneService.OnFinalPoseModifiers += MirrorHangingGarments;
    }

    public bool HasAny => clones.Count > 0 || pending.Count > 0;

    /// <summary>
    /// A share of the body's separable bones, whatever its skeleton: <paramref name="percent"/> of the humanoid
    /// limb list on a humanoid skeleton, of the generic candidates otherwise. <paramref name="reason"/> says why
    /// nothing was picked (empty when something was).
    /// </summary>
    public IReadOnlyList<string> SelectBonesByPercent(nint sourceAddress, float percent, out string reason)
    {
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null)
        {
            reason = "the skeleton could not be read";
            return Array.Empty<string>();
        }
        var skel = skelN.Value;
        var share = Math.Clamp(percent, 0f, 100f) / 100f;

        var humanoid = IsHumanoidSkeleton(skel);
        List<string> candidates;
        if (humanoid)
        {
            candidates = new List<string>();
            foreach (var bone in HumanoidEnemyBones)
                if (boneService.ResolveBoneIndex(skel, bone) >= 0)
                    candidates.Add(bone);
        }
        else
        {
            candidates = BuildGenericEnemyCandidates(skel);
        }

        var count = Math.Clamp((int)Math.Round(candidates.Count * share, MidpointRounding.AwayFromZero), 0, candidates.Count);
        var picked = humanoid ? PickRandom(candidates, count) : PickRandomNonOverlapping(skel, candidates, count);
        reason = picked.Count > 0 ? string.Empty
            : candidates.Count == 0 ? $"no separable bones ({(humanoid ? "humanoid" : "generic")} skeleton)"
            : count == 0 ? $"the share {percent:0}% rounds to no bone of {candidates.Count}"
            : $"none of {candidates.Count} candidates could be picked ({(humanoid ? "humanoid" : "generic")} skeleton)";
        return picked;
    }

    public IReadOnlyList<string> SelectRandomEnemyBones(nint sourceAddress, int humanoidCount, float genericPercent)
    {
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null) return Array.Empty<string>();
        var skel = skelN.Value;

        if (IsHumanoidSkeleton(skel))
        {
            var candidates = new List<string>();
            foreach (var bone in HumanoidEnemyBones)
                if (boneService.ResolveBoneIndex(skel, bone) >= 0)
                    candidates.Add(bone);

            return PickRandom(candidates, Math.Clamp(humanoidCount, 0, candidates.Count));
        }

        var genericCandidates = BuildGenericEnemyCandidates(skel);
        var percent = Math.Clamp(genericPercent, 0f, 100f);
        var count = (int)Math.Round(genericCandidates.Count * (percent / 100f), MidpointRounding.AwayFromZero);
        return PickRandomNonOverlapping(skel, genericCandidates, Math.Clamp(count, 0, genericCandidates.Count));
    }

    public void SyncSelectionFor(nint sourceAddress, IReadOnlyCollection<string> selectedBones, string? glamourBase64)
    {
        if (sourceAddress == nint.Zero) return;

        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bone in selectedBones)
            if (!string.IsNullOrWhiteSpace(bone))
                selected.Add(bone);

        if (selected.Count == 0)
        {
            RemoveFor(sourceAddress);
            return;
        }

        var current = GetTrackedBones(sourceAddress);
        var changed = new HashSet<string>(current, StringComparer.Ordinal);
        changed.SymmetricExceptWith(selected);

        var rebuild = new HashSet<string>(StringComparer.Ordinal);
        if (changed.Count > 0)
        {
            var skelN = boneService.TryGetSkeleton(sourceAddress);
            if (skelN != null)
            {
                var skel = skelN.Value;
                foreach (var selectedBone in selected)
                {
                    if (!current.Contains(selectedBone)) continue;
                    foreach (var changedBone in changed)
                    {
                        if (selectedBone == changedBone) continue;
                        if (IsDescendantBoneName(skel, changedBone, selectedBone))
                        {
                            rebuild.Add(selectedBone);
                            break;
                        }
                    }
                }
            }
        }

        foreach (var bone in current)
            if (!selected.Contains(bone) || rebuild.Contains(bone))
                RemoveOne(sourceAddress, bone);

        foreach (var bone in selected)
            if (!HasTrackedBone(sourceAddress, bone))
                SpawnFor(sourceAddress, bone, glamourBase64, waitForRagdoll: false);
    }

    /// <summary>Schedule a separated-part clone for <paramref name="limbRootBone"/> on the given character:
    /// on the next render frame, or, with <paramref name="waitForRagdoll"/>, the moment the body's ragdoll
    /// physics starts (<see cref="RagdollFor"/>).</summary>
    public void SpawnFor(nint sourceAddress, string limbRootBone, string? glamourBase64, bool waitForRagdoll)
    {
        if (sourceAddress == nint.Zero || string.IsNullOrEmpty(limbRootBone)) return;
        if (clones.Exists(c => c.SourceAddress == sourceAddress && c.LimbRootBone == limbRootBone && c.GearKeepModelSlot < 0)) return;
        if (pending.Exists(p => p.SourceAddress == sourceAddress && p.LimbRootBone == limbRootBone && p.GearKeepModelSlot < 0)) return;
        var p = new Pending
        {
            SourceAddress = sourceAddress,
            LimbRootBone = limbRootBone,
            WaitForRagdoll = waitForRagdoll,
            GlamourBase64 = glamourBase64,
        };
        CaptureSourceIdentity(p);
        TryRefreshHandoff(p, 1f / 60f);
        pending.Add(p);
    }

    public void SpawnForImmediate(nint sourceAddress, string limbRootBone, string? glamourBase64)
    {
        if (sourceAddress == nint.Zero || string.IsNullOrEmpty(limbRootBone)) return;
        if (clones.Exists(c => c.SourceAddress == sourceAddress && c.LimbRootBone == limbRootBone && c.GearKeepModelSlot < 0)) return;
        if (pending.Exists(p => p.SourceAddress == sourceAddress && p.LimbRootBone == limbRootBone && p.GearKeepModelSlot < 0)) return;

        var p = new Pending
        {
            SourceAddress = sourceAddress,
            LimbRootBone = limbRootBone,
            GlamourBase64 = glamourBase64,
        };
        CaptureSourceIdentity(p);
        TryRefreshHandoff(p, 1f / 60f);
        TrySpawn(p);
    }

    // Parts separated at death, hidden on their body until its ragdoll's physics starts (from then on the
    // ragdoll hides them itself: it was given the same bones through SetDismemberedBones).
    private sealed class BodyHide
    {
        public nint Address;
        public uint EntityId;
        public string Bone = "";
        public bool SawRagdoll;
        public float Age;
    }
    private readonly List<BodyHide> bodyHides = new();
    private readonly System.Diagnostics.Stopwatch bodyHideClock = System.Diagnostics.Stopwatch.StartNew();
    private const float MaxBodyHideSeconds = 60f;

    /// <summary>
    /// Separation at death: hide <paramref name="bones"/>' pieces on the body at <paramref name="address"/>
    /// from now on, while the death animation still drives it. Stops once its ragdoll's physics has started
    /// (the ragdoll then hides them), if its ragdoll goes away (revived), or after a minute without one.
    /// </summary>
    public void HideOnBodyUntilRagdoll(nint address, IEnumerable<string> bones)
    {
        if (address == nint.Zero) return;
        var entityId = ((GameObject*)address)->EntityId;
        foreach (var bone in bones)
        {
            if (string.IsNullOrWhiteSpace(bone) ||
                bodyHides.Exists(h => h.Address == address && h.Bone == bone)) continue;
            bodyHides.Add(new BodyHide { Address = address, EntityId = entityId, Bone = bone });
        }
    }

    // Runs after the animation and the ragdolls have written the pose (BoneTransformService.OnFinalPoseModifiers).
    private void HideSeparatedPartsOnBodies()
    {
        var dt = (float)bodyHideClock.Elapsed.TotalSeconds;
        bodyHideClock.Restart();
        if (bodyHides.Count == 0) return;
        // Writes bone scales into the bodies; the game frees actors during an area change (Core.AreaChange).
        if (Core.AreaChange.InProgress) return;

        for (var i = bodyHides.Count - 1; i >= 0; i--)
        {
            var hide = bodyHides[i];
            hide.Age += Math.Clamp(dt, 0f, 0.1f);
            var obj = (GameObject*)hide.Address;
            var ragdoll = RagdollFor?.Invoke(hide.Address);
            if (ragdoll != null) hide.SawRagdoll = true;
            var done = obj->EntityId != hide.EntityId || obj->DrawObject == null ||
                       ragdoll is { PhysicsStarted: true } ||
                       (hide.SawRagdoll && ragdoll == null) ||
                       hide.Age > MaxBodyHideSeconds;
            if (done)
            {
                bodyHides.RemoveAt(i);
                continue;
            }
            if (boneService.TryGetSkeleton(hide.Address) is { } skel)
                CollapseBodyPiece(skel, hide.Bone);
        }
    }

    // The ragdoll's own hide (collapse the part's bone subtree, and the partial skeletons on it, to ~0
    // scale at its joint), for a body the ragdoll does not drive yet.
    private void CollapseBodyPiece(SkeletonAccess skel, string rootBone)
    {
        var rootIdx = boneService.ResolveBoneIndex(skel, rootBone);
        if (rootIdx < 0) return;
        var pose = skel.Pose;
        ref var rootM = ref pose->ModelPose.Data[rootIdx];
        var cx = rootM.Translation.X;
        var cy = rootM.Translation.Y;
        var cz = rootM.Translation.Z;
        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        for (var i = 0; i < n; i++)
        {
            if (!IsDescendantOrSelf(skel, i, rootIdx)) continue;
            ref var m = ref pose->ModelPose.Data[i];
            m.Translation.X = cx; m.Translation.Y = cy; m.Translation.Z = cz;
            m.Scale.X = 0.0001f; m.Scale.Y = 0.0001f; m.Scale.Z = 0.0001f; // NOT 0 — singular matrix => NaN glitch
        }

        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return;
        for (var ps = 1; ps < skeleton->PartialSkeletonCount; ps++)
        {
            var ppose = skeleton->PartialSkeletons[ps].GetHavokPose(0);
            if (ppose == null || ppose->Skeleton == null || ppose->ModelInSync == 0) continue;
            var count = ppose->ModelPose.Length;
            if (count < 1 || ppose->Skeleton->Bones.Length < 1) continue;
            var mainIdx = boneService.ResolveBoneIndex(skel, ppose->Skeleton->Bones[0].Name.String ?? "");
            if (mainIdx < 0 || !IsDescendantOrSelf(skel, mainIdx, rootIdx)) continue;
            for (var b = 0; b < count; b++)
            {
                ref var m = ref ppose->ModelPose.Data[b];
                m.Translation.X = cx; m.Translation.Y = cy; m.Translation.Z = cz;
                m.Scale.X = 0.0001f; m.Scale.Y = 0.0001f; m.Scale.Z = 0.0001f;
            }
        }
    }

    /// <summary>Drop a single equipment piece as a falling rigid body. Spawns a clone
    /// of <paramref name="sourceAddress"/> that hides every model except CharacterBase model slot
    /// <paramref name="keepModelSlot"/>, freezes it, and tumbles it from <paramref name="attachBone"/>.
    /// For paired Hands/Feet models, <paramref name="hiddenOppositeRootBone"/> hides the other side so two calls
    /// can create independent left/right clones. The caller unequips the real slot afterward.
    /// <paramref name="slideOff"/>: a top / lower garment does not wait for the body to rest and its held
    /// segments slide off past the feet, as with the "Slide off" hold slip.
    /// With no hold ticked a garment never waits and plays the configured hold slip instead (GarmentRelease).
    /// <paramref name="kind"/> is what the model covers (<see cref="ClassifyGear"/>); it alone picks the physics.</summary>
    internal GearDropOperation? SpawnGearDrop(nint sourceAddress, string attachBone, int keepModelSlot, GearKind kind,
        string? glamourBase64, bool hideSkin = false, string? hiddenOppositeRootBone = null, bool slideOff = false)
    {
        if (sourceAddress == nint.Zero || string.IsNullOrEmpty(attachBone) || keepModelSlot < 0) return null;

        // Only drop if the source actually RENDERS a model in that slot. This is the rendered model, so
        // it covers Glamourer-only glamours too (a glam hat leaves the real equipment id 0 but still
        // draws a model). No model => nothing to drop.
        var srcDraw = ((GameObject*)sourceAddress)->DrawObject;
        if (srcDraw == null) return null;
        var srcCb = (CharacterBase*)srcDraw;
        if (srcCb->Models == null || keepModelSlot >= srcCb->SlotCount || srcCb->Models[keepModelSlot] == null)
        {
            log.Info($"GearDrop: source 0x{sourceAddress:X} renders no model in slot {keepModelSlot}; skipping");
            return null;
        }

        // A new explicit detachment replaces the previous piece. Persistent/visual-only clones
        // must not permanently suppress subsequent requests after the player gets dressed again.
        for (var i = clones.Count - 1; i >= 0; i--)
        {
            var old = clones[i];
            if (old.SourceAddress != sourceAddress || old.GearKeepModelSlot != keepModelSlot ||
                !string.Equals(old.GearHiddenOppositeRootBone, hiddenOppositeRootBone, StringComparison.Ordinal)) continue;
            DespawnClone(old);
            clones.RemoveAt(i);
        }

        var tethered = StayOnBodyUsesTether && IsGarmentKind(kind) && hiddenOppositeRootBone == null;
        var (holds, nothingTicked) = kind == GearKind.Top
            ? GarmentSlide.Holds(config.KoStripTopHolds, GarmentSlide.AllTopHolds)
            : GarmentSlide.Holds(config.KoStripLowerHolds, GarmentSlide.AllLowerHolds);
        nothingTicked &= tethered;

        var p = new Pending
        {
            SourceAddress = sourceAddress,
            LimbRootBone = attachBone,
            GlamourBase64 = glamourBase64,
            GearKeepModelSlot = keepModelSlot,
            GearKind = kind,
            // Top / lower garment: "half off, hanging on the body", the limp rig with the held segments left on
            // the body (GarmentTether). The earlier whole-garment slide (RealAttachment) is kept but not selected
            // while the tethered version is being evaluated in game.
            GearRealAttachmentRequested = !StayOnBodyUsesTether && IsGarmentKind(kind),
            GearTethered = tethered,
            GearHolds = holds,
            GearNothingTicked = nothingTicked,
            GearSlideOff = slideOff,
            // CharacterSetup.CopyFromCharacter copies the actor's game-side setup, not necessarily
            // the model currently rendered by Glamourer. Remember the live rendered garment so the
            // clone cannot arm against that bootstrap appearance while a race/customize redraw is
            // still pending.
            GearExpectedAppearanceSignature = GetModelAppearanceSignature(srcCb->Models[keepModelSlot]),
            GearHideSkin = hideSkin,
            GearHiddenOppositeRootBone = hiddenOppositeRootBone,
        };
        CaptureSourceIdentity(p);
        TryRefreshHandoff(p, 1f / 60f);
        var sequence = nextCloneSeq;
        TrySpawn(p);
        var created = clones.Find(c => c.CreatedSeq == sequence);
        if (created == null) return null;
        return created.GearOperation = new GearDropOperation();
    }

    // Snapshot the source's BNpc identity + ModelCharaId while it is still alive (at schedule
    // time). TrySpawn fires ~0.5s later, after the source may have been torn down, when these
    // reads return 0/null and the clone would fall back to a default human model.
    private void CaptureSourceIdentity(Pending p)
    {
        if (p.IdentityCaptured || p.SourceAddress == nint.Zero) return;
        var ids = EnemyNpcIdentityResolver?.Invoke(p.SourceAddress) ?? default;
        p.BNpcBaseId = ids.BNpcBaseId;
        p.BNpcNameId = ids.BNpcNameId;
        var src = (Character*)p.SourceAddress;
        p.SourceModelCharaId = src->ModelContainer.ModelCharaId;
        var srcDraw = ((GameObject*)p.SourceAddress)->DrawObject;
        if (srcDraw != null)
        {
            var s = srcDraw->Scale;
            if (s.X > 0f && s.Y > 0f && s.Z > 0f)
                p.SourceScale = s;
            p.SourceRenderedHuman = CaptureRenderedHuman((CharacterBase*)srcDraw);
        }
        if (boneService.TryGetSkeleton(p.SourceAddress) is { } skel)
            CaptureSourceSkeletonFingerprint(p, skel);
        p.IdentityCaptured = true;
    }

    private static RenderedHumanAppearance? CaptureRenderedHuman(CharacterBase* draw)
    {
        if (draw->GetModelType() != CharacterBase.ModelType.Human)
            return null;
        var human = (Human*)draw;
        var appearance = new RenderedHumanAppearance { Customize = human->Customize };
        var equipment = human->EquipmentModels;
        for (var i = 0; i < appearance.Equipment.Length && i < equipment.Length; i++)
            appearance.Equipment[i] = equipment[i];
        return appearance;
    }

    private static void CaptureSourceSkeletonFingerprint(Pending p, SkeletonAccess skel)
    {
        p.SourceSkeletonBoneCount = skel.BoneCount;
        p.SourceSkeletonParentCount = skel.ParentCount;
        p.SourceSkeletonSignature = ComputeSkeletonSignature(skel);
    }

    // Dismember-selection removal: removes ONLY dismember clones (skips gear-drop pieces, which share the
    // clone list + source address but are owned by KO-strip, not the dismember selection). Gear is still
    // cleared wholesale by RemoveAll on sim reset/zone change.
    public void RemoveFor(nint sourceAddress)
    {
        pending.RemoveAll(p => p.SourceAddress == sourceAddress && p.GearKeepModelSlot < 0);
        for (int i = clones.Count - 1; i >= 0; i--)
            if (clones[i].SourceAddress == sourceAddress && clones[i].GearKeepModelSlot < 0)
            {
                DespawnClone(clones[i]);
                clones.RemoveAt(i);
            }
    }

    // Tracked = dismember clones only; gear pieces are invisible to the dismember selection reconcile.
    private HashSet<string> GetTrackedBones(nint sourceAddress)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in pending)
            if (p.SourceAddress == sourceAddress && p.GearKeepModelSlot < 0)
                result.Add(p.LimbRootBone);
        foreach (var c in clones)
            if (c.SourceAddress == sourceAddress && c.GearKeepModelSlot < 0)
                result.Add(c.LimbRootBone);
        return result;
    }

    private bool HasTrackedBone(nint sourceAddress, string limbRootBone)
    {
        return pending.Exists(p => p.SourceAddress == sourceAddress && p.LimbRootBone == limbRootBone && p.GearKeepModelSlot < 0) ||
               clones.Exists(c => c.SourceAddress == sourceAddress && c.LimbRootBone == limbRootBone && c.GearKeepModelSlot < 0);
    }

    private void RemoveOne(nint sourceAddress, string limbRootBone)
    {
        pending.RemoveAll(p => p.SourceAddress == sourceAddress && p.LimbRootBone == limbRootBone && p.GearKeepModelSlot < 0);
        for (int i = clones.Count - 1; i >= 0; i--)
        {
            var c = clones[i];
            if (c.SourceAddress != sourceAddress || c.LimbRootBone != limbRootBone || c.GearKeepModelSlot >= 0) continue;
            DespawnClone(c);
            clones.RemoveAt(i);
        }
    }

    private bool IsDescendantBoneName(SkeletonAccess skel, string boneName, string rootBoneName)
    {
        var bone = boneService.ResolveBoneIndex(skel, boneName);
        var root = boneService.ResolveBoneIndex(skel, rootBoneName);
        return bone >= 0 && root >= 0 && IsDescendantOrSelf(skel, bone, root);
    }

    public void RemoveAll()
    {
        ProcessDeferredNativeDespawns();
        if (deferredNativeDespawns.Count > 0 && objectTable.LocalPlayer == null && !Core.AreaChange.InProgress)
        {
            // Logged out / closing with teardowns still waiting: the game frees those actors itself.
            foreach (var c in deferredNativeDespawns) allocatedIndices.Remove(c.ObjectIndex);
            deferredNativeDespawns.Clear();
        }
        pending.Clear();
        bodyHides.Clear();
        if (clones.Count == 0)
        {
            ClearPcNpcCollisionStatics();
            return;
        }
        foreach (var c in clones) DespawnClone(c);
        clones.Clear();
        ClearPcNpcCollisionStatics();
    }

    private void OnRenderFrame()
    {
        try
        {
            // Real wall-clock delta for this render frame (clamped so a hitch can't inject a huge step).
            var elapsed = (float)frameClock.Elapsed.TotalSeconds;
            frameClock.Restart();
            frameDt = Math.Clamp(elapsed, MinFrameDt, MaxFrameDt);
            attachmentFrameDt = Math.Clamp(elapsed, 0f, 0.1f);

            TickCloneSlotCooldowns();
            ProcessDeferredNativeDespawns();

            // Everything below reads and writes the clones' and their sources' native memory (skeletons, model poses,
            // draw objects) and spawns new actors. During an area change the game tears that memory down before
            // TerritoryChanged fires and our cleanup runs, so the whole pipeline waits (pending delays, the physics
            // accumulator and the clones stay as they are) until the world is safe again (RagdollSystem c9e0037).
            if (!Core.AreaChange.WorldSafeForNativeWrites)
            {
                if ((clones.Count > 0 || pending.Count > 0) && Core.AreaChange.InProgress)
                    Core.AreaChange.NoteSkipped("separated parts and armour pieces paused");
                return;
            }

            // Pending spawns: at once, or (timing "On ragdoll activated") the instant physics takes the
            // body over, whatever start moment the ragdoll uses.
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var p = pending[i];
                var dt = frameDt;
                TryRefreshHandoff(p, dt);
                if (p.WaitForRagdoll && RagdollFor?.Invoke(p.SourceAddress) is not { PhysicsStarted: true })
                {
                    p.WaitedSeconds += dt;
                    if (p.WaitedSeconds <= MaxRagdollWaitSeconds)
                        continue;
                    pending.RemoveAt(i);
                    log.Info($"Dismember: no ragdoll started for 0x{p.SourceAddress:X} within {MaxRagdollWaitSeconds:F0} s; part '{p.LimbRootBone}' dropped");
                    continue;
                }
                pending.RemoveAt(i);
                TrySpawn(p);
            }

            if (clones.Count == 0) return;

            // Draw-ready poll.
            foreach (var c in clones)
                if (!c.DrawEnabled) TryEnableDraw(c);

            UpdatePcNpcCollisionStatics();
            // Advance physics in fixed 1/60 substeps (preserves the per-substep integrator damping and
            // solver tuning exactly) as many times as the accumulated wall-clock time allows.
            physicsAccumulator += frameDt;
            substepsThisFrame = 0;
            while (physicsAccumulator >= FixedStep && substepsThisFrame < MaxSubstepsPerFrame)
            {
                if (simulation != null)
                {
                    contactSettingsSource.Refresh(contactSettings);
                    simulation.Timestep(FixedStep);
                }
                physicsAccumulator -= FixedStep;
                substepsThisFrame++;
            }
            if (substepsThisFrame >= MaxSubstepsPerFrame)
                physicsAccumulator = 0; // drop backlog to avoid a spiral of death after a long hitch

            for (int i = clones.Count - 1; i >= 0; i--)
            {
                var c = clones[i];
                if (c.GearOperation?.IsCancelled == true)
                {
                    DespawnClone(c);
                    clones.RemoveAt(i);
                    continue;
                }
                if (!c.DrawEnabled) continue;
                try
                {
                    ApplyDeferredGlamour(c);
                    if (!UpdateClone(c))
                    {
                        DespawnClone(c);
                        clones.RemoveAt(i);
                    }
                }
                catch (Exception ex)
                {
                    log.Warning(ex, $"Dismember: dropping clone idx={c.ObjectIndex} after update failure");
                    DespawnClone(c);
                    clones.RemoveAt(i);
                }
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "DismembermentController: error in render frame");
        }
    }

    private void TrySpawn(Pending p)
    {
        // Capture the severance world pose from the (dying) source skeleton.
        var skelN = boneService.TryGetSkeleton(p.SourceAddress);
        if (skelN == null) { log.Warning($"Dismember: source skeleton unavailable 0x{p.SourceAddress:X}"); return; }
        var skel = skelN.Value;
        var limbIdx = boneService.ResolveBoneIndex(skel, p.LimbRootBone);
        if (limbIdx < 0) { log.Warning($"Dismember: bone '{p.LimbRootBone}' not found"); return; }

        var srcSk = skel.CharBase->Skeleton;
        if (srcSk == null) return;
        var srcPos = new Vector3(srcSk->Transform.Position.X, srcSk->Transform.Position.Y, srcSk->Transform.Position.Z);
        var srcRot = Quaternion.Normalize(new Quaternion(srcSk->Transform.Rotation.X, srcSk->Transform.Rotation.Y, srcSk->Transform.Rotation.Z, srcSk->Transform.Rotation.W));
        ref var lm = ref skel.Pose->ModelPose.Data[limbIdx];
        var limbModelPos = new Vector3(lm.Translation.X, lm.Translation.Y, lm.Translation.Z);
        var limbModelRot = new Quaternion(lm.Rotation.X, lm.Rotation.Y, lm.Rotation.Z, lm.Rotation.W);
        var handoff = p.LastSample;
        var severancePos = handoff?.RootWorldPos ?? (srcPos + Vector3.Transform(limbModelPos, srcRot));
        var severanceRot = handoff?.RootWorldRot ?? Quaternion.Normalize(srcRot * limbModelRot);
        var cloneBasePos = handoff?.SkeletonPos ?? severancePos;
        var outwardDir = ComputeOutwardDirection(skel, limbIdx, severancePos, srcPos, srcRot);
        var player = Core.Services.ObjectTable.LocalPlayer;
        var isPlayerControlledSource = player != null && player.Address == p.SourceAddress;

        var src = (Character*)p.SourceAddress;
        var sourceIsHumanoid = IsHumanoidSkeleton(skel);
        // Use the identity captured at SCHEDULE time (source alive). A live read here races the
        // source's post-death teardown: a torn-down monster reports ModelCharaId=0 and may no longer
        // resolve, so the clone would be built as a default human (the "stretched human limb" bug).
        CaptureSourceIdentity(p); // no-op if already captured; fallback only
        if (p.SourceSkeletonSignature == 0)
            CaptureSourceSkeletonFingerprint(p, skel);
        var sourceModelCharaId = p.SourceModelCharaId;
        var ids = (BNpcBaseId: p.BNpcBaseId, BNpcNameId: p.BNpcNameId);
        // Appearance must be decided from actor/model identity, not just skeleton
        // topology. Some monster models use human-like skeletons; routing those
        // through the humanoid copy path bootstraps them as player-shaped clones.
        // A part of a human (the player's, an ally's or an enemy's; a separated part or a piece of
        // armour) is cloned from what that human rendered when it was scheduled: the BNpc row would
        // rebuild its Excel outfit and CopyFromCharacter its game-side look, neither necessarily the
        // one it shows (Glamourer changes only what is rendered, race included).
        var renderedHuman = p.SourceRenderedHuman;
        var useMonsterAppearance = !isPlayerControlledSource && renderedHuman == null &&
            (ids.BNpcBaseId > 0 || sourceModelCharaId > 0);

        var clientObjMgr = ClientObjectManager.Instance();
        if (clientObjMgr == null) return;
        var createResult = TryCreateCloneActor(clientObjMgr, isPlayerControlledSource, p.GearTethered, severancePos, out var index);
        if (createResult == 0xFFFFFFFF)
            return;

        allocatedIndices.Add(index);
        var obj = clientObjMgr->GetObjectByIndex((ushort)index);
        if (obj == null) { allocatedIndices.Remove(index); log.Warning("Dismember: object null after create"); return; }

        var chara = (BattleChara*)obj;
        var character = (Character*)chara;

        obj->DisableDraw();
        obj->ObjectKind = useMonsterAppearance ? ObjectKind.BattleNpc : ObjectKind.Pc;
        obj->SubKind = useMonsterAppearance ? (byte)BattleNpcSubKind.Combatant : (byte)0;
        obj->TargetableStatus = 0; // never targetable
        obj->RenderFlags = (VisibilityFlags)0;
        obj->Position = cloneBasePos;
        obj->Rotation = 0f;
        WriteCloneName((GameObject*)obj, index);

        SetupCloneAppearance(character, src, (GameObject*)obj, sourceIsHumanoid,
            useMonsterAppearance, ids, sourceModelCharaId, renderedHuman);
        character->SetMode(CharacterModes.Normal, 0);
        if (p.GearKeepModelSlot >= 0) character->Timeline.OverallSpeed = 1f;

        IGameObject? gameObjectRef = null;
        try { gameObjectRef = objectTable.CreateObjectReference((nint)obj); }
        catch (Exception ex) { log.Warning(ex, "Dismember: CreateObjectReference failed"); }

        obj->EntityId = nextEntityId++;

        clones.Add(new Clone
        {
            SourceAddress = p.SourceAddress,
            SourceObjectIndex = ((GameObject*)p.SourceAddress)->ObjectIndex,
            SourceEntityId = ((GameObject*)p.SourceAddress)->EntityId,
            LimbRootBone = p.LimbRootBone,
            ObjectIndex = index,
            CreatedSeq = nextCloneSeq++,
            Chara = chara,
            GameObjectRef = gameObjectRef,
            SeveranceWorldPos = severancePos,
            SeveranceWorldRot = severanceRot,
            OutwardWorldDir = outwardDir,
            IsPlayerControlledSource = isPlayerControlledSource,
            UseMonsterAppearance = useMonsterAppearance || !sourceIsHumanoid,
            ExpectedModelCharaId = sourceModelCharaId,
            GlamourBase64 = p.GlamourBase64,
            Handoff = handoff,
            SourceScale = p.SourceScale,
            ExpectedSkeletonBoneCount = p.SourceSkeletonBoneCount,
            ExpectedSkeletonParentCount = p.SourceSkeletonParentCount,
            ExpectedSkeletonSignature = p.SourceSkeletonSignature,
            GearKeepModelSlot = p.GearKeepModelSlot,
            GearKind = p.GearKind,
            GearRealAttachmentRequested = p.GearRealAttachmentRequested,
            GearTethered = p.GearTethered,
            GearSlideOff = p.GearSlideOff,
            GearNothingTicked = p.GearNothingTicked,
            GearHolds = p.GearHolds,
            GearExpectedAppearanceSignature = p.GearExpectedAppearanceSignature,
            GearHideSkin = p.GearHideSkin,
            GearHiddenOppositeRootBone = p.GearHiddenOppositeRootBone,
        });
        log.Info($"Dismember: clone idx={index} bone={p.LimbRootBone} at ({severancePos.X:F1},{severancePos.Y:F1},{severancePos.Z:F1})");
    }

    private uint TryCreateCloneActor(ClientObjectManager* mgr, bool isPlayerControlledSource, bool garment, Vector3 spawnPos, out int index)
    {
        index = -1;
        if (!isPlayerControlledSource)
            TrimNonPlayerClonesForReserve(spawnPos);

        for (var pass = 0; pass < 2; pass++)
        {
            var createResult = TryCreateCloneActorInFreeSlot(mgr, isPlayerControlledSource, garment, out index);
            if (createResult != 0xFFFFFFFF)
                return createResult;

            if (!TryReclaimNonPlayerClone(spawnPos))
                break;
        }

        log.Warning(isPlayerControlledSource
            ? "Dismember: no free clone slot for player piece"
            : "Dismember: no free clone slot for actor piece");
        return 0xFFFFFFFF;
    }

    private uint TryCreateCloneActorInFreeSlot(ClientObjectManager* mgr, bool isPlayerControlledSource, bool garment, out int index)
    {
        index = -1;
        EnsureCloneSlotQueue();

        var nonPlayerLimit = (int)(CloneSlotEndExclusive - CloneSlotStart) - ReservedPlayerCloneSlots;
        if (!isPlayerControlledSource && CountNonPlayerClones() >= nonPlayerLimit)
            return 0xFFFFFFFF;

        var attempts = freeCloneSlots.Count;
        for (var i = 0; i < attempts; i++)
        {
            var hint = freeCloneSlots.Dequeue();
            if (allocatedIndices.Contains((int)hint)) continue;
            if (coolingCloneSlotSet.Contains((int)hint)) continue;
            // Client slots map to object indices +200. Penumbra treats 440..447
            // as special actors, which cannot receive an isolated garment collection.
            if ((garment && hint is >= 240 and <= 247) || mgr->GetObjectByIndex((ushort)hint) != null)
            {
                freeCloneSlots.Enqueue(hint);
                continue;
            }

            var createResult = mgr->CreateBattleCharacter(hint);
            if (createResult == 0xFFFFFFFF)
            {
                log.Warning($"Dismember: CreateBattleCharacter failed (hint={hint})");
                CooldownCloneSlot((int)hint);
                continue;
            }

            index = (int)createResult;
            return createResult;
        }

        return 0xFFFFFFFF;
    }

    private void EnsureCloneSlotQueue()
    {
        if (cloneSlotQueueInitialized)
            return;

        for (uint hint = CloneSlotStart; hint < CloneSlotEndExclusive; hint++)
            freeCloneSlots.Enqueue(hint);
        cloneSlotQueueInitialized = true;
    }

    private void CooldownCloneSlot(int slot)
    {
        if (slot < CloneSlotStart || slot >= CloneSlotEndExclusive)
            return;
        if (!coolingCloneSlotSet.Add(slot))
            return;
        coolingCloneSlots.Enqueue(((uint)slot, CloneSlotReuseCooldownFrames));
    }

    private void TickCloneSlotCooldowns()
    {
        if (coolingCloneSlots.Count == 0)
            return;

        EnsureCloneSlotQueue();
        var count = coolingCloneSlots.Count;
        for (var i = 0; i < count; i++)
        {
            var item = coolingCloneSlots.Dequeue();
            item.Frames--;
            if (item.Frames > 0)
            {
                coolingCloneSlots.Enqueue(item);
                continue;
            }

            coolingCloneSlotSet.Remove((int)item.Slot);
            if (!allocatedIndices.Contains((int)item.Slot))
                freeCloneSlots.Enqueue(item.Slot);
        }
    }

    private int CountNonPlayerClones()
    {
        var count = 0;
        foreach (var c in clones)
            if (!c.IsPlayerControlledSource)
                count++;
        return count;
    }

    private void TrimNonPlayerClonesForReserve(Vector3 spawnPos)
    {
        var nonPlayerLimit = (int)(CloneSlotEndExclusive - CloneSlotStart) - ReservedPlayerCloneSlots;
        while (CountNonPlayerClones() >= nonPlayerLimit)
        {
            if (!TryReclaimNonPlayerClone(spawnPos))
                return;
        }
    }

    private bool TryReclaimNonPlayerClone(Vector3 spawnPos)
    {
        var victimIndex = -1;
        long oldestSeq = long.MaxValue;
        var farthestDistSq = -1f;

        for (int i = 0; i < clones.Count; i++)
        {
            var c = clones[i];
            if (c.IsPlayerControlledSource)
                continue;

            var distSq = Vector3.DistanceSquared(c.SeveranceWorldPos, spawnPos);
            if (c.CreatedSeq < oldestSeq ||
                (c.CreatedSeq == oldestSeq && distSq > farthestDistSq))
            {
                oldestSeq = c.CreatedSeq;
                farthestDistSq = distSq;
                victimIndex = i;
            }
        }

        if (victimIndex < 0)
            return false;

        var victim = clones[victimIndex];
        log.Info($"Dismember: reclaiming clone idx={victim.ObjectIndex}");
        DespawnClone(victim);
        clones.RemoveAt(victimIndex);
        return true;
    }

    private void SetupCloneAppearance(Character* target, Character* source, GameObject* obj,
        bool sourceIsHumanoid, bool useMonsterAppearance,
        (uint BNpcBaseId, uint BNpcNameId) ids, int sourceModelCharaId, RenderedHumanAppearance? renderedHuman)
    {
        if (useMonsterAppearance || !sourceIsHumanoid)
        {
            obj->ObjectKind = ObjectKind.BattleNpc;
            obj->SubKind = (byte)BattleNpcSubKind.Combatant;

            if (ids.BNpcBaseId > 0)
            {
                target->CharacterSetup.SetupBNpc(ids.BNpcBaseId, ids.BNpcNameId);
                log.Info($"Dismember: monster clone SetupBNpc({ids.BNpcBaseId}, {ids.BNpcNameId})");
            }
            else
            {
                target->ModelContainer.ModelCharaId = sourceModelCharaId;
                log.Info($"Dismember: monster clone ModelCharaId={target->ModelContainer.ModelCharaId}");
            }

            target->CharacterSetup.CopyFromCharacter(target, CharacterSetupContainer.CopyFlags.None);
            obj->ObjectKind = ObjectKind.BattleNpc;
            obj->SubKind = (byte)BattleNpcSubKind.Combatant;
        }
        else
        {
            var sourceObj = (GameObject*)source;
            var flags = sourceObj->ObjectKind == ObjectKind.BattleNpc
                ? CharacterSetupContainer.CopyFlags.None
                : CharacterSetupContainer.CopyFlags.ClassJob | CharacterSetupContainer.CopyFlags.WeaponHiding;
            target->CharacterSetup.CopyFromCharacter(source, flags);
            if (renderedHuman != null)
            {
                // Seed the second setup with the RENDERED human, not the game's unglamoured race
                // and equipment. Otherwise the clone is built with the actor's real look, and only
                // an asynchronous race redraw after Glamourer's ApplyState could change it; IPC
                // acceptance alone cannot guarantee that redraw lands before the part is armed.
                target->DrawData.CustomizeData = renderedHuman.Customize;
                renderedHuman.Equipment.CopyTo(target->DrawData.EquipmentModelIds);
                target->ModelContainer.ModelCharaId = 0;
            }
            target->CharacterSetup.CopyFromCharacter(target, CharacterSetupContainer.CopyFlags.None);
            obj->ObjectKind = ObjectKind.Pc;
            obj->SubKind = 0;
        }

        obj->TargetableStatus = 0;
        WriteCloneName((GameObject*)obj, (int)obj->ObjectIndex);
    }

    private static Vector3 ComputeOutwardDirection(
        SkeletonAccess skel,
        int limbIdx,
        Vector3 severanceWorldPos,
        Vector3 sourceWorldPos,
        Quaternion sourceWorldRot)
    {
        var parentIdx = -1;
        if (limbIdx >= 0 && limbIdx < skel.ParentCount)
            parentIdx = skel.HavokSkeleton->ParentIndices[limbIdx];

        if (parentIdx >= 0 && parentIdx < skel.BoneCount)
        {
            ref var pm = ref skel.Pose->ModelPose.Data[parentIdx];
            var parentModelPos = new Vector3(pm.Translation.X, pm.Translation.Y, pm.Translation.Z);
            var parentWorldPos = sourceWorldPos + Vector3.Transform(parentModelPos, sourceWorldRot);
            var dir = severanceWorldPos - parentWorldPos;
            if (dir.LengthSquared() > 1e-6f)
                return Vector3.Normalize(dir);
        }

        var fallback = severanceWorldPos - sourceWorldPos;
        return fallback.LengthSquared() > 1e-6f ? Vector3.Normalize(fallback) : Vector3.UnitX;
    }

    private void TryRefreshHandoff(Pending p, float dt)
    {
        var sample = CaptureHandoff(p.SourceAddress, p.LimbRootBone, p.LastSample, dt);
        if (sample != null)
            p.LastSample = sample;
    }

    private HandoffSnapshot? CaptureHandoff(nint sourceAddress, string rootBone, HandoffSnapshot? previous, float dt)
    {
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null) return null;
        var skel = skelN.Value;
        var rootIdx = boneService.ResolveBoneIndex(skel, rootBone);
        if (rootIdx < 0) return null;

        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return null;

        var skelPos = new Vector3(
            skeleton->Transform.Position.X,
            skeleton->Transform.Position.Y,
            skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X,
            skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z,
            skeleton->Transform.Rotation.W));

        ref var rootPose = ref skel.Pose->ModelPose.Data[rootIdx];
        var rootModelPos = new Vector3(rootPose.Translation.X, rootPose.Translation.Y, rootPose.Translation.Z);
        var rootModelRot = Quaternion.Normalize(new Quaternion(rootPose.Rotation.X, rootPose.Rotation.Y, rootPose.Rotation.Z, rootPose.Rotation.W));

        var result = new HandoffSnapshot
        {
            SkeletonPos = skelPos,
            SkeletonRot = skelRot,
            RootBone = rootBone,
            RootWorldPos = skelPos + Vector3.Transform(rootModelPos, skelRot),
            RootWorldRot = Quaternion.Normalize(skelRot * rootModelRot),
        };

        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        var maxSpan = 0f;
        var maxScale = 0f;
        for (int i = 0; i < n; i++)
        {
            if (!IsDescendantOrSelf(skel, i, rootIdx)) continue;
            var name = skel.HavokSkeleton->Bones[i].Name.String;
            if (string.IsNullOrEmpty(name)) continue;

            ref var m = ref skel.Pose->ModelPose.Data[i];
            var modelPos = new Vector3(m.Translation.X, m.Translation.Y, m.Translation.Z);
            var modelRot = Quaternion.Normalize(new Quaternion(m.Rotation.X, m.Rotation.Y, m.Rotation.Z, m.Rotation.W));
            var scale = new Vector3(m.Scale.X, m.Scale.Y, m.Scale.Z);
            var worldPos = skelPos + Vector3.Transform(modelPos, skelRot);
            var worldRot = Quaternion.Normalize(skelRot * modelRot);

            var bone = new HandoffBone
            {
                ModelPos = modelPos,
                ModelRot = modelRot,
                Scale = scale,
                WorldPos = worldPos,
                WorldRot = worldRot,
            };

            if (previous != null && previous.Bones.TryGetValue(name, out var prev) && dt > 1e-5f)
            {
                bone.LinearVelocity = ClampVectorLength((worldPos - prev.WorldPos) / dt, 8f);
                bone.AngularVelocity = ClampVectorLength(AngularVelocityFromQuats(prev.WorldRot, worldRot, dt), 30f);
            }

            result.Bones[name] = bone;
            maxSpan = MathF.Max(maxSpan, (modelPos - rootModelPos).Length());
            maxScale = MathF.Max(maxScale, MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)));
        }

        // Once the source-side limb has been hidden, all descendant bones collapse to the
        // same tiny point. Keep the last real sample instead of replacing it with that pose.
        if (!IsHeadLimb(rootBone) && (maxSpan < 0.035f || maxScale < 0.05f))
            return null;

        return result.Bones.Count > 0 ? result : null;
    }

    private void TryEnableDraw(Clone c)
    {
        c.FramesWaited++;
        if (c.Chara == null) return;
        if (c.UseMonsterAppearance && !IsMonsterCloneReady(c))
        {
            if (c.FramesWaited == MaxPendingFrames)
                log.Warning($"Dismember: monster clone idx={c.ObjectIndex} not ready; keeping hidden");
            return;
        }
        if (!c.Chara->IsReadyToDraw() && c.FramesWaited < MaxPendingFrames) return;

        if (!PrepareGarment(c)) return;
        c.Chara->EnableDraw();
        c.DrawEnabled = true;
        c.SettleFrames = 8;        // let it idle into a real pose before freezing
        c.GlamourFramesUntil = 1;  // apply WHILE the clone is still alive (frozen actors may not redraw)
        c.GlamourAttemptsLeft = 20;
        if (IsHeadLimb(c.LimbRootBone) && c.GearKeepModelSlot < 0)
        {
            c.KeepTimelineRunning = true;
            playCloneDeathAnimation?.Invoke((nint)c.Chara);
        }
        log.Info($"Dismember: clone idx={c.ObjectIndex} drawn (settling)");
    }

    private static bool IsMonsterCloneReady(Clone c)
    {
        var obj = (GameObject*)c.Chara;
        if (obj->ObjectKind != ObjectKind.BattleNpc)
            return false;

        var character = (Character*)c.Chara;
        var modelCharaId = character->ModelContainer.ModelCharaId;
        if (c.ExpectedModelCharaId > 0)
            return modelCharaId == c.ExpectedModelCharaId;
        return modelCharaId > 0;
    }

    private void ApplyHandoffPose(SkeletonAccess skel, Clone c)
    {
        var handoff = c.Handoff;
        if (handoff == null) return;

        SetCloneBaseTransform(c, handoff.SkeletonPos, handoff.SkeletonRot);
        foreach (var (name, bone) in handoff.Bones)
        {
            var idx = boneService.ResolveBoneIndex(skel, name);
            if (idx < 0 || idx >= skel.BoneCount) continue;
            ref var m = ref skel.Pose->ModelPose.Data[idx];
            m.Translation.X = bone.ModelPos.X;
            m.Translation.Y = bone.ModelPos.Y;
            m.Translation.Z = bone.ModelPos.Z;
            m.Rotation.X = bone.ModelRot.X;
            m.Rotation.Y = bone.ModelRot.Y;
            m.Rotation.Z = bone.ModelRot.Z;
            m.Rotation.W = bone.ModelRot.W;
            m.Scale.X = bone.Scale.X;
            m.Scale.Y = bone.Scale.Y;
            m.Scale.Z = bone.Scale.Z;
        }
    }

    private void SetCloneBaseTransform(Clone c, Vector3 pos, Quaternion rot)
    {
        var obj = (GameObject*)c.Chara;
        obj->Position = pos;
        var drawObj = obj->DrawObject;
        if (drawObj == null) return;

        drawObj->Position = pos;
        drawObj->Rotation = rot;
        ApplyCloneDrawScale(c, drawObj);
        var cb = (CharacterBase*)drawObj;
        var sk = cb->Skeleton;
        if (sk == null) return;
        sk->Transform.Position.X = pos.X;
        sk->Transform.Position.Y = pos.Y;
        sk->Transform.Position.Z = pos.Z;
        sk->Transform.Rotation.X = rot.X;
        sk->Transform.Rotation.Y = rot.Y;
        sk->Transform.Rotation.Z = rot.Z;
        sk->Transform.Rotation.W = rot.W;
    }

    private void SeedBodyVelocity(BodyHandle handle, Clone c, string boneName)
    {
        if (simulation == null) return;
        var seed = ResolveBodySeedVelocity(c, boneName);
        if (!seed.HasValue) return;
        var body = simulation.Bodies.GetBodyReference(handle);
        body.Velocity.Linear = seed.Value.Linear;
        body.Velocity.Angular = seed.Value.Angular;
    }

    private static (Vector3 Linear, Vector3 Angular)? ResolveBodySeedVelocity(Clone c, string boneName)
    {
        if (c.Handoff == null) return null;
        return c.Handoff.Bones.TryGetValue(boneName, out var bone)
            ? (bone.LinearVelocity, bone.AngularVelocity)
            : null;
    }

    private void ApplyActivationImpulse(Clone c)
    {
        if (simulation == null) return;

        var impulse = MathF.Max(0f, DismemberActivationImpulse);
        if (impulse <= 0f) return;

        var dir = c.OutwardWorldDir;
        if (dir.LengthSquared() < 1e-6f)
            dir = Vector3.UnitX;
        else
            dir = Vector3.Normalize(dir);

        var velocityDelta = dir * impulse;

        if (c.Rig != null)
        {
            foreach (var limbBody in c.Rig.Bodies)
                ApplyVelocityDelta(limbBody.Body, velocityDelta);
        }
        else if (c.Body.HasValue)
        {
            ApplyVelocityDelta(c.Body.Value, velocityDelta);
        }

        // Body-side recoil. The piece flies out roughly ALONG the bone, so a lever-arm torque
        // (seg × outwardImpulse) is ~zero (force parallel to the lever) and a straight reverse push
        // just gets soaked up by the rest of the ragdoll — both invisible. Instead drive an explicit
        // up-swing of the stump: rotate it so the cut end lifts (perpendicular to the bone), at a
        // speed proportional to the impulse.
        if (ReactionRecoilSink != null && ReactionRecoilStrength > 0f)
        {
            var parentBone = ResolveBodyParentBone(c.SourceAddress, c.LimbRootBone);
            if (!string.IsNullOrEmpty(parentBone))
            {
                var cutPos = boneService.GetBoneWorldPos(c.SourceAddress, c.LimbRootBone);
                var stumpPos = boneService.GetBoneWorldPos(c.SourceAddress, parentBone!);
                if (cutPos.HasValue && stumpPos.HasValue)
                {
                    var seg = cutPos.Value - stumpPos.Value;       // stump pivot -> cut
                    var segLen = seg.Length();
                    if (segLen > 1e-3f)
                    {
                        var segDir = seg / segLen;
                        // "Up" component perpendicular to the bone — the direction to lift the cut end.
                        var liftDir = Vector3.UnitY - Vector3.Dot(Vector3.UnitY, segDir) * segDir;
                        if (liftDir.LengthSquared() < 1e-4f) liftDir = Vector3.Cross(segDir, Vector3.UnitX);
                        if (liftDir.LengthSquared() < 1e-4f) liftDir = Vector3.Cross(segDir, Vector3.UnitZ);
                        liftDir = Vector3.Normalize(liftDir);

                        var tipSpeed = ReactionRecoilStrength;               // cut-end recoil speed (m/s)
                        // omega such that (omega × seg) == liftDir × tipSpeed (lifts the cut end up).
                        var angularVel = Vector3.Cross(segDir, liftDir) * (tipSpeed / segLen);
                        ReactionRecoilSink(c.SourceAddress, parentBone!, angularVel);
                    }
                }
            }
        }
    }

    // Gear-drop "impulse": unlike a severed limb, a dropped piece has no stump — so it must NOT fire the
    // body-side recoil (that would spin the player's own ragdoll on every drop). Clothing gets no launch
    // either (it should fall straight and pool at the feet); hats/accessories keep the modest outward pop
    // that already reads well.
    private void ApplyGearDropImpulse(Clone c)
    {
        if (simulation == null || c.Body == null) return;
        if (c.GearKind == GearKind.Top) return; // clothing: gravity only
        var impulse = MathF.Max(0f, DismemberActivationImpulse);
        if (impulse <= 0f) return;
        var dir = c.OutwardWorldDir;
        dir = dir.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(dir);
        ApplyVelocityDelta(c.Body.Value, dir * impulse);
    }

    private bool ShouldWaitForPlayerRagdoll(Clone c)
    {
        var ragdoll = PlayerRagdollController;
        return c.IsPlayerControlledSource &&
               ragdoll != null &&
               ragdoll.IsActive &&
               ragdoll.TargetCharacterAddress == c.SourceAddress &&
               !ragdoll.IsSimulationReady;
    }

    private bool TryCreateRagdollGearBody(Clone c, GearShapeSpec spec, Vector3 spawnPos, Quaternion gearRot)
    {
        var ragdoll = PlayerRagdollController;
        if (!c.IsPlayerControlledSource ||
            ragdoll == null ||
            !ragdoll.IsSimulationReady ||
            ragdoll.TargetCharacterAddress != c.SourceAddress)
            return false;

        var seed = ResolveGearBodySeedVelocity(c);
        var linear = seed?.Linear ?? Vector3.Zero;
        var angular = seed?.Angular ?? Vector3.Zero;

        if (c.GearKind != GearKind.Top)
        {
            var impulse = MathF.Max(0f, DismemberActivationImpulse);
            if (impulse > 0f)
            {
                var dir = c.OutwardWorldDir;
                dir = dir.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(dir);
                linear += dir * impulse;
            }
        }

        var parts = new RagdollController.ExternalShapePart[spec.Parts.Length];
        for (int i = 0; i < spec.Parts.Length; i++)
        {
            var p = spec.Parts[i];
            parts[i] = new RagdollController.ExternalShapePart(
                p.Half * spec.Scale,
                p.Center * spec.Scale,
                p.Rotation);
        }

        if (!ragdoll.TryCreateExternalDynamicBody(parts, spec.Mass, spawnPos, gearRot,
                linear, angular, out var handle))
            return false;

        c.GearRagdollBody = handle;
        return true;
    }

    /// <summary>Create a small articulated garment rig inside the player's ragdoll simulation.</summary>
    private bool TryCreateRagdollGarmentRig(SkeletonAccess skel, Clone c, GearShapeSpec spec)
    {
        var ragdoll = PlayerRagdollController;
        if (!c.IsPlayerControlledSource ||
            ragdoll == null ||
            !ragdoll.IsSimulationReady ||
            ragdoll.TargetCharacterAddress != c.SourceAddress ||
            !TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot))
        {
            return false;
        }

        if (!TryBuildGarmentRigSpecs(skel, c, spec, skelPos, skelRot, out var rig, out var bodySpecs, out var joints))
            return false;

        if (TryFollowGarmentDirectly(c, rig, bodySpecs)) return true;

        if (!ragdoll.TryCreateExternalRig(bodySpecs, joints, out var handle,
                collideWithRagdoll: c.GearKind != GearKind.Top && !c.GearTethered))
            return false;

        c.GearRagdollRig = handle;
        c.GearGarmentRig = rig;
        log.Info($"GearDrop: clone idx={c.ObjectIndex} created garment rig slot={c.GearKeepModelSlot} kind={c.GearKind} bodies={bodySpecs.Count}");
        return true;
    }

    /// <summary>Build the sim-agnostic body/joint specs for an equipment rig. Body, legs, and each isolated
    /// glove/boot all use articulated bone chains. Shared by the host and local simulations.</summary>
    // Fully pinned clothing reads the source pose and never creates solver bodies.
    // The cloth pass still projects against the player's capsules in world space.
    private bool TryFollowGarmentDirectly(Clone c, GarmentRig rig,
        List<RagdollController.ExternalRigBodySpec> specs)
    {
        if (!rig.DirectFollow) return false;
        for (int i = 0; i < rig.Bodies.Count; i++)
        {
            var rb = rig.Bodies[i];
            rb.FollowPose = new RigidPose(specs[i].Position, specs[i].Orientation);
            rig.Bodies[i] = rb;
        }
        c.GearGarmentRig = rig;
        log.Info($"GearDrop: direct follow slot={c.GearKeepModelSlot} pins={rig.Bodies.Count} physics bodies=0");
        return true;
    }

    private bool TryBuildGarmentRigSpecs(SkeletonAccess skel, Clone c, GearShapeSpec spec,
        Vector3 skelPos, Quaternion skelRot,
        out GarmentRig rig,
        out List<RagdollController.ExternalRigBodySpec> bodySpecs,
        out List<RagdollController.ExternalRigJointSpec> joints)
    {
        rig = new GarmentRig();
        bodySpecs = new List<RagdollController.ExternalRigBodySpec>();
        joints = new List<RagdollController.ExternalRigJointSpec>();
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        var seed = ResolveGearBodySeedVelocity(c);
        var baseLinear = seed?.Linear ?? Vector3.Zero;
        var baseAngular = seed?.Angular ?? Vector3.Zero;

        // No activation impulse: the garment inherits only the body's real release velocity (seed). The
        // old outward kick (DismemberActivationImpulse, borrowed from limb dismemberment) launched every
        // rig body sideways at ~3.5 m/s, so on physics handoff the pieces raked across the corpse capsules
        // and folded the rig into a knot. A settling garment should just slide/drape, not be flung.

        var mass = MathF.Max(0.05f, spec.Mass);
        if (IsPairedGearPiece(c))
        {
            ResolvePairedGearReleaseVelocity(c, baseLinear, baseAngular,
                out var releaseLinear, out var releaseAngular);
            if (!TryBuildPairedGearRigSpecs(skel, c, spec, rig, bodySpecs, joints, indexByName,
                    skelPos, skelRot, mass, releaseLinear, releaseAngular))
                return false;
            // A glove or a boot is cloth too: the rig carries the forearm/hand (shin/foot) and the mesh around
            // it crumples under its own weight and onto the ground (DriveCloth, every frame after the rig).
            rig.MeshConstraints = ReadGarmentConstraints(skel, c, rig);
            return true;
        }

        if (c.GearKind == GearKind.Lower)
        {
            var hipHalf = new Vector3(
                MathF.Max(0.045f, spec.Half.X * 0.75f),
                MathF.Max(0.018f, spec.Half.Y * 0.16f),
                MathF.Max(0.035f, spec.Half.Z * 0.65f));
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_kosi", null,
                skelPos, skelRot, hipHalf, mass * 0.24f, baseLinear, baseAngular);

            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_asi_a_l", "j_asi_b_l",
                skelPos, skelRot, new Vector3(0.042f, 0.11f, 0.034f) * spec.Scale, mass * 0.19f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_asi_b_l", "j_asi_d_l",
                skelPos, skelRot, new Vector3(0.035f, 0.11f, 0.030f) * spec.Scale, mass * 0.19f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_asi_a_r", "j_asi_b_r",
                skelPos, skelRot, new Vector3(0.042f, 0.11f, 0.034f) * spec.Scale, mass * 0.19f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_asi_b_r", "j_asi_d_r",
                skelPos, skelRot, new Vector3(0.035f, 0.11f, 0.030f) * spec.Scale, mass * 0.19f, baseLinear, baseAngular);

            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_kosi", "j_asi_a_l", "j_asi_a_l", 2.35f);
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_asi_a_l", "j_asi_b_l", "j_asi_b_l", 2.15f);
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_kosi", "j_asi_a_r", "j_asi_a_r", 2.35f);
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_asi_a_r", "j_asi_b_r", "j_asi_b_r", 2.15f);
        }
        else if (c.GearKind == GearKind.Top)
        {
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_kosi", "j_sebo_a",
                skelPos, skelRot, new Vector3(
                    MathF.Max(0.058f, spec.Half.X * 0.66f),
                    MathF.Max(0.040f, spec.Half.Y * 0.16f),
                    MathF.Max(0.032f, spec.Half.Z * 0.66f)), mass * 0.15f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_sebo_a", "j_sebo_b",
                skelPos, skelRot, new Vector3(
                    MathF.Max(0.064f, spec.Half.X * 0.72f),
                    MathF.Max(0.040f, spec.Half.Y * 0.16f),
                    MathF.Max(0.033f, spec.Half.Z * 0.70f)), mass * 0.16f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_sebo_b", "j_sebo_c",
                skelPos, skelRot, new Vector3(
                    MathF.Max(0.070f, spec.Half.X * 0.76f),
                    MathF.Max(0.040f, spec.Half.Y * 0.16f),
                    MathF.Max(0.034f, spec.Half.Z * 0.72f)), mass * 0.16f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_sebo_c", "j_kubi",
                skelPos, skelRot, new Vector3(
                    MathF.Max(0.064f, spec.Half.X * 0.68f),
                    MathF.Max(0.034f, spec.Half.Y * 0.12f),
                    MathF.Max(0.032f, spec.Half.Z * 0.66f)), mass * 0.10f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_sako_l", "j_ude_a_l",
                skelPos, skelRot, new Vector3(0.040f, 0.045f, 0.030f) * spec.Scale, mass * 0.06f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_ude_a_l", "j_ude_b_l",
                skelPos, skelRot, new Vector3(0.034f, 0.075f, 0.030f) * spec.Scale, mass * 0.10f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_ude_b_l", "j_te_l",
                skelPos, skelRot, new Vector3(0.030f, 0.065f, 0.026f) * spec.Scale, mass * 0.09f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_sako_r", "j_ude_a_r",
                skelPos, skelRot, new Vector3(0.040f, 0.045f, 0.030f) * spec.Scale, mass * 0.06f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_ude_a_r", "j_ude_b_r",
                skelPos, skelRot, new Vector3(0.034f, 0.075f, 0.030f) * spec.Scale, mass * 0.10f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, "j_ude_b_r", "j_te_r",
                skelPos, skelRot, new Vector3(0.030f, 0.065f, 0.026f) * spec.Scale, mass * 0.09f, baseLinear, baseAngular);

            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_kosi", "j_sebo_a", "j_sebo_a", 1.45f,
                BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideTorsoForce);
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sebo_a", "j_sebo_b", "j_sebo_b", 1.55f,
                BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideTorsoForce);
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sebo_b", "j_sebo_c", "j_sebo_c", 1.65f,
                BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideTorsoForce);
            if (indexByName.ContainsKey("j_sako_l"))
            {
                AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sebo_c", "j_sako_l", "j_sako_l", 1.80f,
                    BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideShoulderForce);
                AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sako_l", "j_ude_a_l", "j_ude_a_l", 1.95f,
                    BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideArmForce);
            }
            else
            {
                AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sebo_c", "j_ude_a_l", "j_ude_a_l", 2.20f,
                    BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideShoulderForce);
            }
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_ude_a_l", "j_ude_b_l", "j_ude_b_l", 2.10f,
                BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideArmForce);
            if (indexByName.ContainsKey("j_sako_r"))
            {
                AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sebo_c", "j_sako_r", "j_sako_r", 1.80f,
                    BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideShoulderForce);
                AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sako_r", "j_ude_a_r", "j_ude_a_r", 1.95f,
                    BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideArmForce);
            }
            else
            {
                AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_sebo_c", "j_ude_a_r", "j_ude_a_r", 2.20f,
                    BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideShoulderForce);
            }
            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints, "j_ude_a_r", "j_ude_b_r", "j_ude_b_r", 2.10f,
                BodyGarmentInitialSwingFactor, BodyGarmentPoseGuideArmForce);
        }

        ApplyGarmentTether(skel, c, rig, bodySpecs, joints, skelPos, skelRot);

        // Cloth has no joint stiffness to speak of. The stiff rig default resists several times the torque
        // a garment segment's own weight produces, which made the whole chain land as one rigid board.
        // Scale it to a fraction of that weight instead, so segments fold and flop under gravity.
        for (var i = 0; i < joints.Count; i++)
        {
            var joint = joints[i];
            if (joint.Kind != RagdollController.ExternalRigJointKind.BallSocketSwing ||
                joint.ChildIndex < 0 || joint.ChildIndex >= bodySpecs.Count)
                continue;
            var lever = MathF.Max(0.04f, rig.Bodies[joint.ChildIndex].SegmentHalfLength);
            joints[i] = joint with
            {
                JointFriction = MathF.Max(0.004f, GarmentJointFrictionFraction * bodySpecs[joint.ChildIndex].Mass * 9.81f * lever),
            };
        }

        var startVelocity = Vector3.Zero;
        foreach (var bodySpec in bodySpecs) startVelocity += bodySpec.LinearVelocity;
        c.GearStartVelocity = bodySpecs.Count > 0 ? startVelocity / bodySpecs.Count : Vector3.Zero;
        return bodySpecs.Count >= 3 && joints.Count > 0;
    }

    // Half off: keep the pinned segments on the body, give every other segment the pull that folds it
    // down over them, and open the joints fully with no worn-shape hold. With nothing pinned (a glove, a
    // boot, a garment that lost its body) every segment gets the same pull.
    private void ApplyGarmentTether(SkeletonAccess skel, Clone c, GarmentRig rig,
        List<RagdollController.ExternalRigBodySpec> bodySpecs,
        List<RagdollController.ExternalRigJointSpec> joints, Vector3 skelPos, Quaternion skelRot)
    {
        c.GearLimp = true;
        var pinCenter = Vector3.Zero;
        var pinned = 0;
        for (var i = 0; i < rig.Bodies.Count && c.GearTethered; i++)
        {
            var rb = rig.Bodies[i];
            if (!GarmentTether.IsPinned(FfxivHumanoidProfile.Profile, GearCoverage.GarmentCode(c.GearKind), rb.BoneName, c.GearHolds)) continue;
            rb.Pinned = true;
            rig.Bodies[i] = rb;
            pinCenter += bodySpecs[i].Position;
            pinned++;
        }

        if (pinned > 0)
            pinCenter /= pinned;
        else
            c.GearTethered = false;
        if (pinned > 0)
            rig.MeshConstraints = ReadGarmentConstraints(skel, c, rig);
        rig.SlipMode = c.GearNothingTicked ? GarmentRelease.Mode(config.KoStripHoldSlip, rig.MeshConstraints?.SeamProgress != null)
            : c.GearSlideOff ? 4 : config.KoStripHoldSlip;
        // With nothing ticked the whole garment is let go later, which takes solver bodies.
        rig.DirectFollow = !c.GearNothingTicked && GarmentSlide.CanFollowDirectly(rig.SlipMode, pinned, rig.Bodies.Count);
        var towardFeet = ResolveGarmentSlipDirection(skel, skelPos, skelRot, c.GearKind);
        var lift = GarmentTether.LiftDirection(towardFeet, ResolveGarmentLateral(skel, c, skelPos, skelRot),
            Vector3.Transform(Vector3.UnitZ, skelRot));
        for (var i = 0; i < rig.Bodies.Count; i++)
        {
            if (rig.Bodies[i].Pinned) continue;
            var spec = bodySpecs[i];
            bodySpecs[i] = new RagdollController.ExternalRigBodySpec(spec.Name, spec.Parts, spec.Mass,
                spec.Position, spec.Orientation,
                spec.LinearVelocity + GarmentTether.PullVelocity(towardFeet, lift,
                    pinned > 0 ? Vector3.Distance(spec.Position, pinCenter) : GarmentTether.ReferenceDistance, GarmentPull),
                spec.AngularVelocity);
        }

        for (var i = 0; i < joints.Count; i++)
        {
            var joint = joints[i];
            if (joint.Kind != RagdollController.ExternalRigJointKind.BallSocketSwing) continue;
            joints[i] = new RagdollController.ExternalRigJointSpec(joint.ParentIndex, joint.ChildIndex, joint.AnchorWorld,
                MathF.Max(joint.SwingLimit, GarmentTether.FoldSwingLimit), initialSwingFactor: 1f);
        }
    }

    private GarmentMeshConstraints? ReadGarmentConstraints(SkeletonAccess skel, Clone c, GarmentRig rig)
    {
        var model = GetKeptModel(c);
        if (model == null || model->ModelResourceHandle == null) return null;
        var resource = (FFXIVClientStructs.FFXIV.Client.System.Resource.Handle.ResourceHandle*)model->ModelResourceHandle;
        var path = Encoding.UTF8.GetString(resource->FileName.AsSpan());
        try
        {
            if (!Hosting.FfxivMeshSource.TryLoadRenderedModel(resource, path, out var data, out _) || data.Lods.Length == 0) return null;
            var names = new string[data.BoneNameOffsets.Length];
            for (int i=0;i<names.Length;i++)
                names[i] = RenderedGeometryDecoder.StringAt(data.Strings, data.BoneNameOffsets[i]);
            var shapes = new bool[data.Shapes.Length];
            for (int i = 0; i < shapes.Length; i++)
            {
                var name = RenderedGeometryDecoder.StringAt(data.Strings, data.Shapes[i].StringOffset);
                int key = name.Length == 0 ? -1 : model->GetShapeIndex(name);
                shapes[i] = key is >= 0 and < 32 && (model->EnabledShapeKeyIndexMask & (1u << key)) != 0;
            }
            var identity = new Matrix4x4[names.Length];
            Array.Fill(identity, Matrix4x4.Identity);
            var vertices = new List<AdvancedRagdoll.RenderedGeometryVertex>();
            var indices = new List<int>();
            var lod = data.Lods[0];
            for (int m = lod.MeshIndex; m < Math.Min(data.Meshes.Length, lod.MeshIndex + lod.MeshCount); m++)
            {
                var mesh = data.Meshes[m];
                if (c.GearHiddenMatSet?.Contains(mesh.MaterialIndex) == true || mesh.BoneTableIndex >= data.BoneTables.Length) continue;
                var palette = data.BoneTables[mesh.BoneTableIndex].BoneIndex;
                var map = new int[palette.Length];
                for (int i = 0; i < map.Length; i++) map[i] = palette[i] < names.Length ? palette[i] : -1;
                RenderedGeometryDecoder.Append(data, 0, m, c.GearKeepModelSlot, model->EnabledAttributeIndexMask,
                    shapes, map, identity, null, Matrix4x4.Identity, vertices, indices);
            }
            var paired = IsPairedGearPiece(c);
            if (paired) KeepVisibleSide(skel, c, names, vertices, indices);
            if (indices.Count == 0) return null;
            var mobility = BindCloth(skel, rig, names);
            if (paired)
            {
                // The rig's forearm/hand (shin/foot) keep the usual cloth mobility; everything they carry
                // (fingers, toes, a boot's shaft, helper bones) is limp and folds under its own weight.
                for (int i = 0; i < names.Length; i++)
                {
                    int bone = rig.ClothBones[i].Index;
                    if (bone >= 0 && rig.ClothBones[i].Part == 0 && !rig.Bodies.Exists(rb => rb.BoneIndex == bone))
                        mobility[i] = PairedClothLimpMobility;
                }
            }
            if(c.Override is { } binding)
            {
                if(names.Length!=binding.First+binding.Controls.Length) throw new InvalidOperationException("Unexpected binding palette");
                for(int i=binding.First;i<names.Length;i++)
                {
                    if(names[i]!=binding.Controls[i-binding.First].Name || rig.ClothBones[i].Index!=binding.Controls[i-binding.First].Index)
                        throw new InvalidOperationException("Override channel mismatch");
                    mobility[i]=1;
                }
            }
            var result = new GarmentMeshConstraints(vertices, indices, mobility, c.Override?.First ?? int.MaxValue, c.Override?.Pairs);
            log.Info($"GearDrop: cloth slot={c.GearKeepModelSlot} kind={c.GearKind} triangles={indices.Count/3} particles={result.Count} edges={result.EdgeCount} channels={Array.FindAll(rig.ClothBones, b => b.Index>=0).Length}/{names.Length}");
            return result;
        }
        catch (Exception ex) { log.Warning(ex, $"GearDrop: cloth constraints unavailable for {path}"); return null; }
    }

    /// <summary>Cloth mobility of what a glove's or boot's rig does not carry itself (fingers, toes, a shaft).</summary>
    internal const float PairedClothLimpMobility = 0.75f;

    // A glove/boot clone shows one side of a model that holds both: drop every triangle touching a bone of the
    // hidden side (collapsed by IsolatePairedGearPiece), so the cloth is only the visible piece.
    private void KeepVisibleSide(SkeletonAccess skel, Clone c, string[] names,
        List<AdvancedRagdoll.RenderedGeometryVertex> vertices, List<int> indices)
    {
        if (c.GearHiddenOppositeRootIndex < 0) return;
        var hidden = new bool[names.Length];
        for (int i = 0; i < names.Length; i++)
        {
            int bone = boneService.ResolveBoneIndex(skel, names[i]);
            hidden[i] = bone >= 0 && IsDescendantOrSelf(skel, bone, c.GearHiddenOppositeRootIndex);
        }
        var kept = new List<int>(indices.Count);
        for (int t = 0; t + 2 < indices.Count; t += 3)
        {
            bool touches = false;
            for (int k = 0; k < 3 && !touches; k++)
                foreach (var w in vertices[indices[t + k]].Influences)
                    if ((uint)w.BoneIndex < hidden.Length && hidden[w.BoneIndex] && w.Weight > 0) { touches = true; break; }
            if (!touches) kept.AddRange(new[] { indices[t], indices[t + 1], indices[t + 2] });
        }
        indices.Clear();
        indices.AddRange(kept);
    }

    private const int MaxSourceUnreadableFrames = 30;

    /// <summary>
    /// The address of the actor a piece came off, or zero once that actor is no longer the one in its
    /// object-table slot (despawned, replaced by another actor, logged out) or has its outfit back. Every
    /// read of the source's skeleton for a dropped piece goes through this, each frame.
    /// </summary>
    private nint FollowedSource(Clone c)
        => !c.SourceReleased && IsSameLiveActor(c.SourceAddress, c.SourceObjectIndex, c.SourceEntityId)
            ? c.SourceAddress
            : nint.Zero;

    /// <summary>
    /// The actor has its outfit back (a revived ally, a reset): pieces still hanging on it let go and
    /// fall; pieces already on the floor stay.
    /// </summary>
    internal void ReleaseGearDropsFrom(nint sourceAddress)
    {
        foreach (var c in clones)
            if (c.GearKeepModelSlot >= 0 && c.SourceAddress == sourceAddress)
                c.SourceReleased = true;
    }

    /// <summary>
    /// True while a piece is being made from this actor or still reads its body: a clone waiting to spawn, one
    /// not yet released (it copies the body's pose until then), one hanging on the body, or one in its first
    /// second of falling (its start pose and speed come from the body). A redraw of the actor then would pull
    /// the body out from under it.
    /// </summary>
    internal bool HasPiecesReadingFrom(nint sourceAddress)
    {
        if (sourceAddress == nint.Zero) return false;
        foreach (var p in pending)
            if (p.SourceAddress == sourceAddress) return true;
        foreach (var c in clones)
            if (c.SourceAddress == sourceAddress && c.GearKeepModelSlot >= 0 && !c.SourceReleased &&
                (!c.Armed || c.GearTethered || c.GearArmedFrames < 60))
                return true;
        return false;
    }

    // The body the held segments followed is gone. A rig with solver bodies lets them all go; a rig that
    // only copied the body's pose is rebuilt as a free one by UpdateGarmentRigClone.
    private void LoseGarmentTether(Clone c, GarmentRig rig)
    {
        rig.TetherLost = true;
        if (rig.DirectFollow) return;
        for (int i = 0; i < rig.Bodies.Count; i++)
        {
            var rb = rig.Bodies[i];
            rb.Pinned = false;
            rig.Bodies[i] = rb;
        }
        c.GearTethered = false;
        log.Info($"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot} lost the body it hung on; falling free");
    }

    // A fully held garment has no solver bodies. When its body is gone, build the free rig from the pose
    // it is drawn in and let it fall.
    private bool TryReleaseFollowedGarment(SkeletonAccess skel, Clone c)
    {
        c.GearTethered = false;
        c.GearGarmentRig = null;
        if (!TryGetSkeletonWorldTransform(skel, out var position, out _)) return false;
        if (!TryCreateLocalGarmentRig(skel, c, BuildGearShapeSpec(c), position) || c.GearGarmentRig is not { DirectFollow: false })
        {
            log.Info($"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot} lost the body it hung on and could not be rebuilt; removed");
            return false;
        }
        log.Info($"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot} lost the body it hung on; falling free");
        return true;
    }

    // Carry the pinned segments to the live body bones they sit on.
    private void DriveGarmentTetherPins(Clone c, GarmentRig rig)
    {
        if (!c.GearTethered || rig.TetherLost)
            return;

        // The player's, an ally's or an enemy's body, while it is still the actor the piece came off.
        var followed = FollowedSource(c);
        if (followed == nint.Zero)
        {
            LoseGarmentTether(c, rig);
            return;
        }
        var sourceN = boneService.TryGetSkeleton(followed);
        if (sourceN == null || !TryGetSkeletonWorldTransform(sourceN.Value, out var sourcePos, out var sourceRot))
        {
            // The actor is there but its pose is not readable this frame (a slot of it is reloading): hold
            // the last pose for a moment before giving up.
            if (++rig.SourceUnreadableFrames > MaxSourceUnreadableFrames) LoseGarmentTether(c, rig);
            return;
        }
        rig.SourceUnreadableFrames = 0;

        var source = sourceN.Value;
        if (rig.SlipMode == 4 && rig.SlideProgress >= 1)
        {
            // The final pin update supplied the exit velocity. Leave the dynamic bodies free.
            UnpinGarment(c, rig);
            return;
        }
        bool lower = c.GearKind == GearKind.Lower;
        var seam = rig.MeshConstraints?.SeamProgress;
        var slip = new GarmentRelease.Slip();
        if (rig.SlipMode == 4 &&
            TryGetBoneWorldPosition(source, sourcePos, sourceRot, lower ? "j_kosi" : "j_sebo_c", out var start) &&
            TryAverageBoneWorldPos(source, sourcePos, sourceRot, out var hip, "j_asi_a_l", "j_asi_a_r") &&
            TryAverageBoneWorldPos(source, sourcePos, sourceRot, out var knee, "j_asi_b_l", "j_asi_b_r") &&
            TryAverageBoneWorldPos(source, sourcePos, sourceRot, out var ankle, "j_asi_c_l", "j_asi_c_r"))
        {
            var offset = GarmentSlide.AlongBody(start, hip, knee, ankle,
                GarmentPull, frameDt, ref rig.SlideProgress, c.GearNothingTicked ? seam ?? 1 : 1);
            offset.Y = Math.Max(offset.Y, c.GearGroundY + .025f - start.Y);
            for (int i = 0; i < rig.Bodies.Count; i++)
            {
                var rb = rig.Bodies[i];
                if (!rb.Pinned) continue;
                rb.SlipOffset = offset;
                rig.Bodies[i] = rb;
            }
        }
        else if (rig.SlipMode != 0)
        {
            Span<Vector3> offsets = stackalloc Vector3[rig.Bodies.Count];
            offsets.Clear();
            for (int i = 0; i < rig.Bodies.Count; i++)
            {
                var segment = rig.Bodies[i];
                if (!segment.Pinned) continue;
                var axis = HoldSlideAxis(source, sourcePos, sourceRot, c.GearKind, segment.BoneName);
                float before = segment.SlipFraction;
                offsets[i] = GarmentSlide.Advance(axis, rig.SlipMode, GarmentPull, frameDt,
                    ref segment.SlipFraction, ref segment.SlipSpeed);
                slip.Add(axis, before, segment.SlipFraction, frameDt);
                rig.Bodies[i] = segment;
            }
            for (int i = 0; i < rig.Bodies.Count; i++)
            {
                var segment = rig.Bodies[i];
                segment.SlipOffset = offsets[i];
                rig.Bodies[i] = segment;
            }
        }
        // Nothing ticked: this frame's pin update is the last one once every configured effect has finished.
        var release = c.GearNothingTicked
            ? rig.Release.Advance(rig.SlipMode, rig.SlideProgress, slip, seam, frameDt) : GarmentRelease.State.Running;
        bool releasing = release != GarmentRelease.State.Running;
        for (int index = 0; index < rig.Bodies.Count; index++)
        {
            var rb = rig.Bodies[index];
            if (!rb.Pinned || rb.BoneIndex < 0 || rb.BoneIndex >= source.BoneCount) continue;
            if (!TryGetGarmentRigBodyPose(c, rb, out var currentPos, out var currentRot, out _, out _)) continue;

            ref var bone = ref source.Pose->ModelPose.Data[rb.BoneIndex];
            var boneWorldPos = ModelToWorld(new Vector3(bone.Translation.X, bone.Translation.Y, bone.Translation.Z), sourcePos, sourceRot);
            var boneWorldRot = Quaternion.Normalize(sourceRot * new Quaternion(bone.Rotation.X, bone.Rotation.Y, bone.Rotation.Z, bone.Rotation.W));
            var (position, rotation) = GarmentTether.PinnedBodyPose(boneWorldPos, boneWorldRot, rb.BodyToBoneRotation, rb.BodyToBoneOffsetLocal);
            position += rb.SlipOffset;
            if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(rotation.LengthSquared())) continue;

            var linear = GarmentTether.FollowVelocity(currentPos, position, frameDt);
            var angular = GarmentTether.FollowAngularVelocity(Quaternion.Normalize(currentRot), rotation, frameDt);
            if (rig.DirectFollow)
            {
                if (rig.MotionTime >= 3 && rig.MotionTime < 6)
                    rig.PeakBoneStep = Math.Max(rig.PeakBoneStep, Vector3.Distance(rb.PreviousBonePosition, boneWorldPos));
                rb.PreviousBonePosition = boneWorldPos;
                rb.FollowPose = new RigidPose(position, rotation);
                rb.FollowVelocity.Linear = linear;
                rb.FollowVelocity.Angular = angular;
                rig.Bodies[index] = rb;
            }
            else if (c.GearNothingTicked)
            {
                // The solver has already carried the body along since the last pin, so the speed it is let go
                // with is that of the pin itself, over the last whole step (the final one is cut short).
                if (releasing)
                {
                    linear = rb.FollowVelocity.Linear;
                    angular = rb.FollowVelocity.Angular;
                }
                else
                {
                    rb.FollowVelocity.Linear = GarmentTether.FollowVelocity(rb.FollowPose.Position, position, frameDt);
                    rb.FollowVelocity.Angular = GarmentTether.FollowAngularVelocity(rb.FollowPose.Orientation, rotation, frameDt);
                    rb.FollowPose = new RigidPose(position, rotation);
                    rig.Bodies[index] = rb;
                }
            }
            if (rig.DirectFollow) continue;
            if (c.GearRagdollRig != null)
            {
                PlayerRagdollController?.TrySetExternalRigBodyPose(c.GearRagdollRig, rb.ExternalIndex, position, rotation, linear, angular);
            }
            else if (rb.LocalBody.HasValue && simulation != null)
            {
                try
                {
                    var body = simulation.Bodies.GetBodyReference(rb.LocalBody.Value);
                    body.Pose.Position = position;
                    body.Pose.Orientation = rotation;
                    body.Velocity.Linear = linear;
                    body.Velocity.Angular = angular;
                    body.Awake = true;
                }
                catch { }
            }
        }
        if (!releasing) return;
        UnpinGarment(c, rig);
        log.Info($"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot} nothing ticked, released " +
                 $"{(release == GarmentRelease.State.Finished ? "with every effect finished" : "from a BROKEN state (no progress)")} " +
                 $"after {rig.Release.Elapsed:F2} s: slip mode={rig.SlipMode} (Hold slip={config.KoStripHoldSlip}) slide={rig.SlideProgress:F2}, " +
                 $"tear={(seam is { } opened ? $"{opened:P0} open" : "none")}");
    }

    // Let every held segment go where it is, with the velocity of its last pin update.
    private static void UnpinGarment(Clone c, GarmentRig rig)
    {
        for (int i = 0; i < rig.Bodies.Count; i++)
        {
            var rb = rig.Bodies[i];
            rb.Pinned = false;
            rig.Bodies[i] = rb;
        }
        rig.SlidOff = true;
        c.GearTethered = false;
    }

    // Joint friction of a garment segment, as a fraction of the torque its own weight exerts on the joint.
    private const float GarmentJointFrictionFraction = 0.3f;

    // How much of the garment has come off the body (0 all worn .. 1 all collapsed). Limp segments drop
    // their worn-shape hold right away instead of waiting out the handoff timers.
    private static float GarmentLimpness(GarmentRig rig)
    {
        if (rig.Flatten.Length == 0) return 0f;
        var sum = 0f;
        foreach (var value in rig.Flatten) sum += value;
        return Math.Clamp(sum / rig.Flatten.Length, 0f, 1f);
    }

    /// <summary>Copy the relevant side of the existing body/legs garment chains. A glove is the arm chain
    /// plus a hand body; a shoe/boot is the leg chain plus a foot body. This is deliberately not a one-body
    /// proxy: these models are skinned to several bones and must be driven at every weighted segment.</summary>
    private bool TryBuildPairedGearRigSpecs(
        SkeletonAccess skel,
        Clone c,
        GearShapeSpec spec,
        GarmentRig rig,
        List<RagdollController.ExternalRigBodySpec> bodySpecs,
        List<RagdollController.ExternalRigJointSpec> joints,
        Dictionary<string, int> indexByName,
        Vector3 skelPos,
        Quaternion skelRot,
        float mass,
        Vector3 baseLinear,
        Vector3 baseAngular)
    {
        var side = ResolvePairedGearSide(c);
        if (side == null)
            return false;

        if (c.GearKind == GearKind.Hands)
        {
            var forearm = $"j_ude_b_{side}";
            var hand = $"j_te_{side}";

            // The forearm body is copied from the sleeve end of the body garment rig. The hand body adds
            // collision for the glove itself; descendants/fingers inherit its driven transform.
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, forearm, hand,
                skelPos, skelRot, new Vector3(0.030f, 0.065f, 0.026f) * spec.Scale,
                mass * 0.45f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, hand, null,
                skelPos, skelRot, new Vector3(
                    MathF.Max(0.035f, spec.Half.X * 0.58f),
                    MathF.Max(0.025f, spec.Half.Y * 0.42f),
                    MathF.Max(0.045f, spec.Half.Z * 0.82f)),
                mass * 0.55f, baseLinear, baseAngular);

            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints,
                forearm, hand, hand, 1.55f);
        }
        else if (c.GearKind == GearKind.Feet)
        {
            var shin = $"j_asi_b_{side}";
            var foot = $"j_asi_d_{side}";
            var toe = $"j_asi_e_{side}";

            // The shin body is copied from the lower end of the pants rig. The foot segment supplies the
            // shoe/sole volume. We intentionally do not add an invisible thigh collider to a shoe clone.
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, shin, foot,
                skelPos, skelRot, new Vector3(0.035f, 0.11f, 0.030f) * spec.Scale,
                mass * 0.45f, baseLinear, baseAngular);
            AddGarmentRigBody(skel, c, rig, bodySpecs, indexByName, foot, toe,
                skelPos, skelRot, new Vector3(
                    MathF.Max(0.045f, spec.Half.X * 0.72f),
                    MathF.Max(0.070f, spec.Half.Z * 0.82f),
                    MathF.Max(0.025f, spec.Half.Y * 0.72f)),
                mass * 0.55f, baseLinear, baseAngular);

            AddGarmentRigJoint(skel, skelPos, skelRot, indexByName, joints,
                shin, foot, foot, 1.45f);
        }

        return bodySpecs.Count >= 2 && joints.Count > 0;
    }

    private void ResolvePairedGearReleaseVelocity(Clone c, Vector3 baseLinear, Vector3 baseAngular,
        out Vector3 releaseLinear, out Vector3 releaseAngular)
    {
        releaseLinear = baseLinear;
        releaseAngular = baseAngular;
        var direction = c.OutwardWorldDir.LengthSquared() > 1e-6f
            ? Vector3.Normalize(c.OutwardWorldDir)
            : Vector3.UnitX;
        var impulse = MathF.Max(0f, DismemberActivationImpulse);
        if (impulse > 0f)
            releaseLinear += direction * impulse;

        releaseLinear += Vector3.UnitY * 0.55f;
        var sideSign = c.LimbRootBone.EndsWith("_r", StringComparison.Ordinal) ? -1f : 1f;
        var tumbleAxis = Vector3.Cross(direction, Vector3.UnitY) + Vector3.UnitY * (0.25f * sideSign);
        tumbleAxis = tumbleAxis.LengthSquared() > 1e-6f ? Vector3.Normalize(tumbleAxis) : Vector3.UnitZ;
        releaseAngular += tumbleAxis * 4f;
    }

    private static string? ResolvePairedGearSide(Clone c)
        => c.LimbRootBone.EndsWith("_r", StringComparison.Ordinal) ? "r" :
           c.LimbRootBone.EndsWith("_l", StringComparison.Ordinal) ? "l" : null;

    private static string? ResolvePairedGearDriveRoot(Clone c)
    {
        var side = ResolvePairedGearSide(c);
        if (side == null)
            return null;

        return c.GearKind switch
        {
            GearKind.Hands => $"j_ude_b_{side}",
            GearKind.Feet => $"j_asi_b_{side}",
            _ => null,
        };
    }

    /// <summary>Create the garment rig inside the DismembermentController's own local simulation, used when
    /// no player ragdoll sim is available to host it (the slide runs on config flags alone, so without this
    /// the piece would fall back to the rigid single-body + deflate path). Mirrors RagdollController's
    /// external-rig body/joint construction against the local BEPU sim, with corpse + ground collision.</summary>
    private bool TryCreateLocalGarmentRig(SkeletonAccess skel, Clone c, GearShapeSpec spec, Vector3 spawnPos)
    {
        if (!TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot))
            return false;

        if (!TryBuildGarmentRigSpecs(skel, c, spec, skelPos, skelRot, out var rig, out var bodySpecs, out var joints))
            return false;

        if (TryFollowGarmentDirectly(c, rig, bodySpecs)) return true;
        EnsureSimulation();
        if (simulation == null)
            return false;

        rig.IsLocal = true;
        try
        {
            // bodySpecs and rig.Bodies are appended 1:1 in the same order, so index i lines them up.
            for (int i = 0; i < bodySpecs.Count; i++)
            {
                var bspec = bodySpecs[i];
                var shapeIndex = BuildLocalRigBodyShape(bspec.Parts, out var shapeList, out var inertia, bspec.Mass);
                var handle = simulation.Bodies.Add(BodyDescription.CreateDynamic(
                    new RigidPose(bspec.Position, Quaternion.Normalize(bspec.Orientation)),
                    default(BodyVelocity),
                    inertia,
                    new CollidableDescription(shapeIndex, 0.016f),
                    new BodyActivityDescription(0.01f)));

                var body = simulation.Bodies.GetBodyReference(handle);
                body.Velocity.Linear = bspec.LinearVelocity;
                body.Velocity.Angular = bspec.AngularVelocity;
                body.Awake = true;

                var rb = rig.Bodies[i];
                rb.LocalBody = handle;
                rig.Bodies[i] = rb;
                rig.Shapes.AddRange(shapeList);
                gearRigDynamicBodyHandles.Add(handle.Value);
                if (IsGarmentKind(c.GearKind) && !IsPairedGearPiece(c))
                    gearNoBodyContactHandles.Add(handle.Value);
            }

            foreach (var joint in joints)
                AddLocalGarmentRigJoint(rig, joint);

            (c.GroundTile, c.GroundShape) = CreateTerrainPatch(spawnPos.X, spawnPos.Z, spawnPos.Y);

            c.GearRagdollRig = null;
            c.GearGarmentRig = rig;
            log.Info($"GearDrop: clone idx={c.ObjectIndex} created LOCAL garment rig slot={c.GearKeepModelSlot} kind={c.GearKind} bodies={rig.Bodies.Count}");
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"GearDrop: clone idx={c.ObjectIndex} local garment rig build failed");
            CleanupLocalGarmentRig(rig);
            return false;
        }
    }

    private TypedIndex BuildLocalRigBodyShape(IReadOnlyList<RagdollController.ExternalShapePart> parts,
        out List<TypedIndex> shapes, out BodyInertia inertia, float mass)
    {
        // Garment rig bodies are always a single origin-centred box (see AddGarmentRigBody).
        shapes = new List<TypedIndex>(1);
        var h = parts[0].HalfExtents;
        var box = new Box(h.X * 2f, h.Y * 2f, h.Z * 2f);
        var idx = simulation!.Shapes.Add(box);
        shapes.Add(idx);
        inertia = box.ComputeInertia(MathF.Max(0.01f, mass));
        return idx;
    }

    // Local-sim equivalent of RagdollController.AddExternalRigJoint: BallSocket (position) + SwingLimit
    // (cone ROM) + AngularMotor targeting zero (floppy angular damping, not a rest-pose servo).
    private void AddLocalGarmentRigJoint(GarmentRig rig, RagdollController.ExternalRigJointSpec joint)
    {
        if (simulation == null)
            return;
        if (joint.ParentIndex < 0 || joint.ParentIndex >= rig.Bodies.Count ||
            joint.ChildIndex < 0 || joint.ChildIndex >= rig.Bodies.Count ||
            joint.ParentIndex == joint.ChildIndex)
            return;

        var parent = rig.Bodies[joint.ParentIndex];
        var child = rig.Bodies[joint.ChildIndex];
        if (!parent.LocalBody.HasValue || !child.LocalBody.HasValue)
            return;

        var parentBody = simulation.Bodies.GetBodyReference(parent.LocalBody.Value);
        var childBody = simulation.Bodies.GetBodyReference(child.LocalBody.Value);

        var anchorWorld = joint.AnchorWorld;
        var childLocalAnchor = Vector3.Transform(anchorWorld - childBody.Pose.Position, Quaternion.Inverse(childBody.Pose.Orientation));
        var parentLocalAnchor = Vector3.Transform(anchorWorld - parentBody.Pose.Position, Quaternion.Inverse(parentBody.Pose.Orientation));
        var jointSpring = new SpringSettings(9f, 1.4f);
        var limitSpring = new SpringSettings(5f, 1.6f);

        simulation.Solver.Add(child.LocalBody.Value, parent.LocalBody.Value, new BallSocket
        {
            LocalOffsetA = childLocalAnchor,
            LocalOffsetB = parentLocalAnchor,
            SpringSettings = jointSpring,
        });

        var childAxisWorld = NormalizeOrFallback(Vector3.Transform(Vector3.UnitY, childBody.Pose.Orientation), Vector3.UnitY);
        if (joint.SwingLimit > 0f)
        {
            var axisLocalA = Vector3.Normalize(Vector3.Transform(childAxisWorld, Quaternion.Inverse(childBody.Pose.Orientation)));
            var axisLocalB = Vector3.Normalize(Vector3.Transform(childAxisWorld, Quaternion.Inverse(parentBody.Pose.Orientation)));
            var target = Math.Clamp(joint.SwingLimit, 0.05f, MathF.PI - 0.05f);
            // Spawn tight (holds worn shape on handoff), relaxed to full each frame by RelaxLocalGarmentRigSwings.
            var handle = simulation.Solver.Add(child.LocalBody.Value, parent.LocalBody.Value, new SwingLimit
            {
                AxisLocalA = axisLocalA,
                AxisLocalB = axisLocalB,
                MaximumSwingAngle = Math.Clamp(target * joint.InitialSwingFactor, 0.05f, MathF.PI - 0.05f),
                SpringSettings = limitSpring,
            });
            rig.SwingConstraints.Add(new GarmentSwingConstraint
            {
                Handle = handle,
                AxisLocalA = axisLocalA,
                AxisLocalB = axisLocalB,
                Spring = limitSpring,
                TargetSwing = target,
            });
        }

        simulation.Solver.Add(child.LocalBody.Value, parent.LocalBody.Value, new AngularMotor
        {
            TargetVelocityLocalA = Vector3.Zero,
            Settings = new MotorSettings(joint.JointFriction > 0f ? joint.JointFriction : 0.65f, 0.45f),
        });

        if (joint.PoseGuideMaxForce > 0f)
        {
            var target = Quaternion.Normalize(Quaternion.Inverse(childBody.Pose.Orientation) * parentBody.Pose.Orientation);
            var handle = simulation.Solver.Add(child.LocalBody.Value, parent.LocalBody.Value, new AngularServo
            {
                TargetRelativeRotationLocalA = target,
                SpringSettings = new SpringSettings(joint.PoseGuideFrequency, 1.15f),
                ServoSettings = new ServoSettings(6f, 0f, joint.PoseGuideMaxForce),
            });
            rig.PoseGuideConstraints.Add(new GarmentPoseGuideConstraint
            {
                Handle = handle,
                TargetRelativeRotationLocalA = target,
                Frequency = joint.PoseGuideFrequency,
                MaxForce = joint.PoseGuideMaxForce,
            });
        }

        var lo = Math.Min(parent.LocalBody.Value.Value, child.LocalBody.Value.Value);
        var hi = Math.Max(parent.LocalBody.Value.Value, child.LocalBody.Value.Value);
        var pair = (lo, hi);
        rig.ConnectedPairs.Add(pair);
        gearRigConnectedPairs.Add(pair);
    }

    private static int GarmentSwingRelaxFrameCount(Clone c)
        => c.GearKind == GearKind.Top ? BodyGarmentSwingRelaxFrames : GarmentSwingRelaxFrames;

    private static int GarmentSwingHoldFrameCount(Clone c)
        => c.GearKind == GearKind.Top ? BodyGarmentSwingHoldFrames : 0;

    private static float GarmentInitialSwingFactor(Clone c)
        => c.GearKind == GearKind.Top ? BodyGarmentInitialSwingFactor : RagdollController.GarmentRigInitialSwingFactor;

    // Swing-limit relaxation multiplier (initial .. 1) for a garment rig this many frames after handoff.
    // Body garments keep a short tight hold and then relax slower than pants, reducing the first-frame
    // waist/chest fold while still allowing the top to soften after it has settled.
    private static float GarmentSwingFactor(Clone c)
    {
        var holdFrames = GarmentSwingHoldFrameCount(c);
        var relaxFrames = Math.Max(1, GarmentSwingRelaxFrameCount(c));
        var t = Math.Clamp((c.GearArmedFrames - holdFrames) / (float)relaxFrames, 0f, 1f);
        t = t * t * (3f - 2f * t);
        var initial = GarmentInitialSwingFactor(c);
        return initial + (1f - initial) * t;
    }

    private static int GarmentPoseGuideFrameCount(Clone c)
        => c.GearKind == GearKind.Top ? BodyGarmentPoseGuideHoldFrames + BodyGarmentPoseGuideFadeFrames : 0;

    private static float GarmentPoseGuideStrength(Clone c)
    {
        if (c.GearKind != GearKind.Top)
            return 0f;

        var elapsed = c.GearArmedFrames - BodyGarmentPoseGuideHoldFrames;
        if (elapsed <= 0)
            return 1f;

        var t = Math.Clamp(elapsed / (float)Math.Max(1, BodyGarmentPoseGuideFadeFrames), 0f, 1f);
        t = t * t * (3f - 2f * t);
        return 1f - t;
    }

    private void RelaxLocalGarmentRigSwings(GarmentRig rig, float factor)
    {
        if (simulation == null || rig.SwingConstraints.Count == 0)
            return;

        factor = Math.Clamp(factor, 0f, 1f);
        foreach (var s in rig.SwingConstraints)
        {
            try
            {
                simulation.Solver.ApplyDescription(s.Handle, new SwingLimit
                {
                    AxisLocalA = s.AxisLocalA,
                    AxisLocalB = s.AxisLocalB,
                    MaximumSwingAngle = Math.Clamp(s.TargetSwing * factor, 0.05f, MathF.PI - 0.05f),
                    SpringSettings = s.Spring,
                });
            }
            catch
            {
                // A constraint may have been removed (rig teardown mid-frame); ignore.
            }
        }
    }

    private void ApplyLocalGarmentRigPoseGuidance(GarmentRig rig, float strength)
    {
        if (simulation == null || rig.PoseGuideConstraints.Count == 0)
            return;

        strength = Math.Clamp(strength, 0f, 1f);
        foreach (var s in rig.PoseGuideConstraints)
        {
            try
            {
                simulation.Solver.ApplyDescription(s.Handle, new AngularServo
                {
                    TargetRelativeRotationLocalA = s.TargetRelativeRotationLocalA,
                    SpringSettings = new SpringSettings(s.Frequency, 1.15f),
                    ServoSettings = new ServoSettings(6f, 0f, s.MaxForce * strength),
                });
            }
            catch
            {
                // A constraint may have been removed (rig teardown mid-frame); ignore.
            }
        }
    }

    /// <summary>
    /// Remove every constraint still attached to <paramref name="body"/> before the body itself goes.
    /// Removing a jointed body leaves the constraint holding a dangling body index; BEPU's debug assert
    /// for this is compiled out in release, and the corruption only surfaces later as an access
    /// violation deep in the island sleeper. This rig's joints (BallSocket/SwingLimit/AngularMotor/
    /// AngularServo) were previously never removed at all. Idempotent.
    /// </summary>
    private void RemoveConstraintsOnBody(BodyHandle body)
    {
        if (simulation == null) return;
        try
        {
            var bodyRef = simulation.Bodies.GetBodyReference(body);
            ref var attached = ref bodyRef.Constraints;
            if (attached.Count == 0) return;

            // Snapshot first — Solver.Remove mutates the body's constraint list as we go.
            var handles = new ConstraintHandle[attached.Count];
            for (var i = 0; i < attached.Count; i++)
                handles[i] = attached[i].ConnectingConstraintHandle;

            foreach (var h in handles)
            {
                try { simulation.Solver.Remove(h); }
                catch (Exception ex)
                {
                    log.Warning(ex, $"Dismember: failed to remove constraint {h.Value} on body {body.Value}");
                }
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Dismember: failed to enumerate constraints on body {body.Value}");
        }
    }

    private void CleanupLocalGarmentRig(GarmentRig? rig)
    {
        if (rig == null || simulation == null)
            return;

        foreach (var pair in rig.ConnectedPairs)
            gearRigConnectedPairs.Remove(pair);
        rig.ConnectedPairs.Clear();

        foreach (var rb in rig.Bodies)
        {
            if (!rb.LocalBody.HasValue)
                continue;
            gearRigDynamicBodyHandles.Remove(rb.LocalBody.Value.Value);
            gearNoBodyContactHandles.Remove(rb.LocalBody.Value.Value);
            RemoveConstraintsOnBody(rb.LocalBody.Value);
            try { simulation.Bodies.Remove(rb.LocalBody.Value); } catch { }
        }

        if (bufferPool != null)
            foreach (var s in rig.Shapes)
                try { simulation.Shapes.RemoveAndDispose(s, bufferPool); } catch { }
        rig.Shapes.Clear();
    }

    /// <summary>Read a garment-rig body's pose/velocity from whichever sim hosts it (player ragdoll rig or
    /// this controller's local sim).</summary>
    private bool TryGetGarmentRigBodyPose(Clone c, GarmentRigBody rb,
        out Vector3 position, out Quaternion orientation, out Vector3 linearVelocity, out Vector3 angularVelocity)
    {
        position = Vector3.Zero;
        orientation = Quaternion.Identity;
        linearVelocity = Vector3.Zero;
        angularVelocity = Vector3.Zero;

        if (c.GearGarmentRig is { DirectFollow: true })
        {
            position = rb.FollowPose.Position;
            orientation = rb.FollowPose.Orientation;
            linearVelocity = rb.FollowVelocity.Linear;
            angularVelocity = rb.FollowVelocity.Angular;
            return true;
        }
        if (c.GearRagdollRig != null)
            return PlayerRagdollController?.TryGetExternalRigBodyPose(
                c.GearRagdollRig, rb.ExternalIndex, out position, out orientation, out linearVelocity, out angularVelocity) == true;

        if (rb.LocalBody.HasValue && simulation != null)
        {
            try
            {
                var body = simulation.Bodies.GetBodyReference(rb.LocalBody.Value);
                position = body.Pose.Position;
                orientation = body.Pose.Orientation;
                linearVelocity = body.Velocity.Linear;
                angularVelocity = body.Velocity.Angular;
                return true;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private bool AddGarmentRigBody(
        SkeletonAccess skel,
        Clone c,
        GarmentRig rig,
        List<RagdollController.ExternalRigBodySpec> specs,
        Dictionary<string, int> indexByName,
        string boneName,
        string? childName,
        Vector3 skelPos,
        Quaternion skelRot,
        Vector3 requestedHalf,
        float mass,
        Vector3 baseLinear,
        Vector3 baseAngular)
    {
        if (!TryGetBoneWorldPosition(skel, skelPos, skelRot, boneName, out var boneWorldPos) ||
            !TryGetBoneWorldRotation(skel, skelRot, boneName, out var boneWorldRot))
        {
            return false;
        }

        var bodyPos = boneWorldPos;
        var bodyRot = boneWorldRot;
        var segmentHalf = 0f;
        var half = requestedHalf;
        if (!string.IsNullOrEmpty(childName) &&
            TryGetBoneWorldPosition(skel, skelPos, skelRot, childName, out var childWorldPos))
        {
            var segment = childWorldPos - boneWorldPos;
            var len = segment.Length();
            if (len > 0.02f)
            {
                segmentHalf = MathF.Min(MathF.Max(0.035f, requestedHalf.Y), len * 0.45f);
                var axis = segment / len;
                bodyPos = boneWorldPos + axis * segmentHalf;
                bodyRot = CreateCapsuleRotation(segment, boneWorldRot);
                half = requestedHalf with { Y = segmentHalf };
            }
        }

        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0 || idx >= skel.BoneCount)
            return false;

        var bodyIndex = specs.Count;
        var parts = new[]
        {
            new RagdollController.ExternalShapePart(half, Vector3.Zero, Quaternion.Identity),
        };
        var boneSeed = ResolveBodySeedVelocity(c, boneName);
        specs.Add(new RagdollController.ExternalRigBodySpec(
            boneName,
            parts,
            MathF.Max(0.05f, mass),
            bodyPos,
            bodyRot,
            baseLinear + (boneSeed?.Linear ?? Vector3.Zero) * 0.25f,
            baseAngular + (boneSeed?.Angular ?? Vector3.Zero) * 0.25f));

        rig.Bodies.Add(new GarmentRigBody
        {
            BoneIndex = idx,
            BoneName = boneName,
            ExternalIndex = bodyIndex,
            BodyToBoneRotation = Quaternion.Normalize(Quaternion.Inverse(bodyRot) * boneWorldRot),
            BodyToBoneOffsetLocal = new Vector3(0f, -segmentHalf, 0f),
            SegmentHalfLength = segmentHalf,
            HalfExtents = half,
            Mass = MathF.Max(0.05f, mass),
            DepthAxisLocal = Vector3.Transform(
                GarmentFlatten.DepthAxis(
                    segmentHalf > 0f
                        ? Vector3.Transform(Vector3.UnitY, bodyRot)
                        : ResolveGarmentAlong(skel, c, skelPos, skelRot),
                    ResolveGarmentLateral(skel, c, skelPos, skelRot)),
                Quaternion.Inverse(bodyRot)),
        });
        rig.BoneIndices.Add(idx);
        rig.MaxHalfExtent = MathF.Max(rig.MaxHalfExtent, MathF.Max(half.X, MathF.Max(half.Y, half.Z)));
        indexByName[boneName] = bodyIndex;
        return true;
    }

    /// <summary>A top or a lower garment: the articulated cloth rig that hangs on the body and slides off.</summary>
    private static bool IsGarmentKind(GearKind kind) => kind is GearKind.Top or GearKind.Lower;

    /// <summary>Gloves and boots: one model for both sides, dropped as one piece per side.</summary>
    private static bool IsPairedKind(GearKind kind) => kind is GearKind.Hands or GearKind.Feet;

    private void AddGarmentRigJoint(
        SkeletonAccess skel,
        Vector3 skelPos,
        Quaternion skelRot,
        Dictionary<string, int> indexByName,
        List<RagdollController.ExternalRigJointSpec> joints,
        string parentName,
        string childName,
        string anchorBoneName,
        float swingLimit,
        float initialSwingFactor = RagdollController.GarmentRigInitialSwingFactor,
        float poseGuideMaxForce = 0f,
        float poseGuideFrequency = BodyGarmentPoseGuideFrequency)
    {
        if (!indexByName.TryGetValue(parentName, out var parent) ||
            !indexByName.TryGetValue(childName, out var child) ||
            !TryGetBoneWorldPosition(skel, skelPos, skelRot, anchorBoneName, out var anchor))
        {
            return;
        }

        joints.Add(new RagdollController.ExternalRigJointSpec(parent, child, anchor, swingLimit, initialSwingFactor,
            poseGuideMaxForce, poseGuideFrequency));
    }

    /// <summary>Bone immediately above <paramref name="boneName"/> in the source skeleton — the
    /// body-side "stump" bone that should recoil at the cut.</summary>
    private string? ResolveBodyParentBone(nint sourceAddress, string boneName)
    {
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null) return null;
        var skel = skelN.Value;
        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0) return null;
        var parentIdx = skel.HavokSkeleton->ParentIndices[idx];
        if (parentIdx < 0 || parentIdx >= skel.BoneCount) return null;
        return skel.HavokSkeleton->Bones[parentIdx].Name.String;
    }

    private void ApplyVelocityDelta(BodyHandle handle, Vector3 velocityDelta)
    {
        if (simulation == null) return;
        var body = simulation.Bodies.GetBodyReference(handle);
        body.Velocity.Linear += velocityDelta;
        body.Awake = true;
    }

    private void RegisterPcCollisionBodies(Clone c)
    {
        if (!c.IsPlayerControlledSource)
            return;

        if (c.Rig != null)
        {
            foreach (var limbBody in c.Rig.Bodies)
                pcCollisionBodyHandles.Add(limbBody.Body.Value);
            return;
        }

        if (c.Body.HasValue)
            pcCollisionBodyHandles.Add(c.Body.Value.Value);
    }

    private void UnregisterPcCollisionBodies(Clone c)
    {
        if (!c.IsPlayerControlledSource)
            return;

        if (c.Rig != null)
        {
            foreach (var limbBody in c.Rig.Bodies)
                pcCollisionBodyHandles.Remove(limbBody.Body.Value);
        }

        if (c.Body.HasValue)
            pcCollisionBodyHandles.Remove(c.Body.Value.Value);
    }

    private const float PcNpcCollisionMinRadius = 0.035f;
    private const float PcNpcCollisionMaxRadius = 0.12f;
    private const float PcNpcCollisionFallbackRadius = 0.32f;
    private const float PcNpcCollisionFallbackLength = 1.2f;
    private const float PcNpcCollisionMinSegmentLength = 0.05f;
    private const int PcNpcCollisionMaxSegments = 24;

    private void UpdatePcNpcCollisionStatics()
    {
        // Severed limbs collide with the player and nearby NPCs. A garment rig living in this simulation
        // (the player's ragdoll was not running when it was created) needs the player's body too, or the
        // loose part of the garment passes straight through it.
        var limbsNeedBodies = EnablePcDismemberNpcCollision && pcCollisionBodyHandles.Count > 0;
        if (simulation == null || (!limbsNeedBodies && !HasLocalGarmentRig()))
        {
            ClearPcNpcCollisionStatics();
            return;
        }

        var addresses = limbsNeedBodies
            ? PcDismemberNpcCollisionProvider?.Invoke() ?? Array.Empty<nint>()
            : Array.Empty<nint>();
        var nextAddresses = new HashSet<nint>();
        var playerAddress = Core.Services.ObjectTable.LocalPlayer?.Address ?? nint.Zero;
        if (playerAddress != nint.Zero)
            nextAddresses.Add(playerAddress);
        foreach (var address in addresses)
        {
            if (address == nint.Zero || address == playerAddress)
                continue;
            nextAddresses.Add(address);
        }

        if (nextAddresses.Count == 0)
        {
            ClearPcNpcCollisionStatics();
            return;
        }

        var rebuild = !pcNpcCollisionAddresses.SetEquals(nextAddresses);
        if (!rebuild)
        {
            foreach (var state in pcNpcCollisionStates)
            {
                if (state.UsesRagdollDebug &&
                    (PlayerRagdollController == null || !PlayerRagdollController.IsSimulationReady ||
                     state.RagdollGeometryGeneration != PlayerRagdollController.MeshGeometryGeneration))
                {
                    rebuild = true;
                    break;
                }
                if (!state.UsesRagdollDebug && TryGetRagdollDebugCapsules(state.Address, out _))
                {
                    rebuild = true;
                    break;
                }
            }
        }

        if (rebuild)
        {
            ClearPcNpcCollisionStatics();
            foreach (var address in nextAddresses)
                BuildPcNpcCollision(address);
            pcNpcCollisionAddresses.UnionWith(nextAddresses);
        }

        for (int i = pcNpcCollisionStates.Count - 1; i >= 0; i--)
            pcNpcCollisionStates[i] = UpdatePcNpcCollisionState(pcNpcCollisionStates[i]);

        WakePcCollisionBodies();
    }

    private bool HasLocalGarmentRig()
    {
        foreach (var c in clones)
            if (c.GearGarmentRig is { IsLocal: true } && IsGarmentKind(c.GearKind) && !IsPairedGearPiece(c))
                return true;
        return false;
    }

    private void BuildPcNpcCollision(nint address)
    {
        if (simulation == null)
            return;

        if (TryGetRagdollDebugCapsules(address, out var ragdollCapsules))
        {
            BuildPcNpcCollisionFromRagdoll(address, ragdollCapsules);
            return;
        }

        var skelN = boneService.TryGetSkeleton(address);
        if (skelN == null || skelN.Value.CharBase->Skeleton == null)
        {
            CreatePcNpcFallbackCollision(address);
            return;
        }

        var skel = skelN.Value;
        var skeleton = skel.CharBase->Skeleton;
        var skelPos = new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X,
            skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z,
            skeleton->Transform.Rotation.W));

        var candidates = new List<(float Len, int Bone, int Parent, float Radius, float CenterFactor, Vector3 Center, Quaternion Rot)>();
        var boneCount = Math.Min(skel.BoneCount, skel.ParentCount);
        for (int i = 1; i < boneCount; i++)
        {
            var parentIdx = skel.HavokSkeleton->ParentIndices[i];
            if (parentIdx < 0 || parentIdx >= skel.BoneCount)
                continue;

            ref var parentMt = ref skel.Pose->ModelPose.Data[parentIdx];
            var parentWorld = skelPos + Vector3.Transform(
                new Vector3(parentMt.Translation.X, parentMt.Translation.Y, parentMt.Translation.Z),
                skelRot);

            ref var childMt = ref skel.Pose->ModelPose.Data[i];
            var childWorld = skelPos + Vector3.Transform(
                new Vector3(childMt.Translation.X, childMt.Translation.Y, childMt.Translation.Z),
                skelRot);

            var segment = childWorld - parentWorld;
            var segLen = segment.Length();
            if (segLen < PcNpcCollisionMinSegmentLength)
                continue;

            var centerFactor = 0.5f;
            var center = parentWorld + segment * centerFactor;
            var radius = PcNpcCollisionRadius(BoneName(skel, i), BoneName(skel, parentIdx), segLen);
            candidates.Add((segLen, i, parentIdx, radius, centerFactor, center, AlignYTo(segment / segLen)));
        }

        if (candidates.Count > PcNpcCollisionMaxSegments)
        {
            candidates.Sort((a, b) => b.Len.CompareTo(a.Len));
            candidates.RemoveRange(PcNpcCollisionMaxSegments, candidates.Count - PcNpcCollisionMaxSegments);
        }

        if (candidates.Count == 0)
        {
            CreatePcNpcFallbackCollision(address);
            return;
        }

        var statics = new List<NpcBoneStatic>();
        foreach (var c in candidates)
        {
            var shape = simulation.Shapes.Add(new Capsule(c.Radius, MathF.Max(0.02f, c.Len - c.Radius * 2f)));
            var handle = simulation.Bodies.Add(BodyDescription.CreateKinematic(
                new RigidPose(c.Center, c.Rot),
                new CollidableDescription(shape, 0.04f),
                new BodyActivityDescription(0.01f)));
            statics.Add(new NpcBoneStatic
            {
                Handle = handle,
                Shape = shape,
                BoneIndex = c.Bone,
                ParentBoneIndex = c.Parent,
                BoneName = BoneName(skel, c.Bone),
                CenterFactor = c.CenterFactor,
                PreviousPosition = c.Center,
                PreviousOrientation = c.Rot,
                HasPreviousPose = true,
            });
        }

        pcNpcCollisionStates.Add(new NpcCollisionState
        {
            Address = address,
            BoneStatics = statics,
        });
    }

    private bool TryGetRagdollDebugCapsules(nint address, out List<RagdollController.DebugCapsule> capsules)
    {
        capsules = new List<RagdollController.DebugCapsule>();
        var ragdoll = PlayerRagdollController;
        if (ragdoll == null ||
            !ragdoll.IsSimulationReady ||
            ragdoll.TargetCharacterAddress != address)
            return false;

        capsules = ragdoll.GetDebugCapsules();
        return capsules.Count > 0;
    }

    private void BuildPcNpcCollisionFromRagdoll(nint address, IReadOnlyList<RagdollController.DebugCapsule> capsules)
    {
        if (simulation == null)
            return;

        var statics = new List<NpcBoneStatic>();
        foreach (var cap in capsules)
        {
            var shape = CreateRagdollMirrorShape(cap);
            if (!shape.Exists) continue;
            var handle = simulation.Bodies.Add(BodyDescription.CreateKinematic(
                new RigidPose(cap.Position, cap.Orientation),
                new CollidableDescription(shape, 0.04f),
                new BodyActivityDescription(0.01f)));
            statics.Add(new NpcBoneStatic
            {
                Handle = handle,
                Shape = shape,
                BoneIndex = -1,
                ParentBoneIndex = -1,
                BoneName = cap.Name,
                CenterFactor = 0.5f,
                PreviousPosition = cap.Position,
                PreviousOrientation = cap.Orientation,
                HasPreviousPose = true,
            });
        }

        pcNpcCollisionStates.Add(new NpcCollisionState
        {
            Address = address,
            BoneStatics = statics,
            UsesRagdollDebug = true,
            RagdollGeometryGeneration = PlayerRagdollController!.MeshGeometryGeneration,
        });
    }

    private TypedIndex CreateRagdollMirrorShape(RagdollController.DebugCapsule cap)
    {
        if (cap.ColliderShape == RagdollController.RagdollColliderShape.Mesh)
        {
            if (bufferPool == null || PlayerRagdollController == null) return default;
            foreach (var surface in PlayerRagdollController.GetCharacterSurfaceDebugBones(CharacterSurfaceUsage.Physics))
            {
                if (surface.Name != cap.Name || surface.Indices.Length < 3) continue;
                var vertices = surface.Vertices.Span;
                var indices = surface.Indices.Span;
                bufferPool.Take<Triangle>(indices.Length / 3 * 2, out var triangles);
                var inverse = Quaternion.Inverse(cap.Orientation);
                for (var i = 0; i < indices.Length / 3; i++)
                {
                    var index = i * 3;
                    var a = Vector3.Transform(vertices[indices[index]] - cap.Position, inverse);
                    var b = Vector3.Transform(vertices[indices[index + 1]] - cap.Position, inverse);
                    var c = Vector3.Transform(vertices[indices[index + 2]] - cap.Position, inverse);
                    triangles[i * 2] = new Triangle(a, b, c);
                    triangles[i * 2 + 1] = new Triangle(a, c, b);
                }
                var mesh = new BepuPhysics.Collidables.Mesh(triangles, Vector3.One, bufferPool);
                return simulation!.Shapes.Add(mesh);
            }
            // A mesh body must never silently turn back into a capsule in the
            // separate dropped-garment simulation.
            return default;
        }
        if (cap.ColliderShape == RagdollController.RagdollColliderShape.Box)
        {
            var h = cap.BoxHalfExtents;
            return simulation!.Shapes.Add(new Box(h.X * 2f, h.Y * 2f, h.Z * 2f));
        }

        return simulation!.Shapes.Add(new Capsule(cap.Radius, MathF.Max(0.02f, cap.HalfLength * 2f)));
    }

    private static float PcNpcCollisionRadius(string boneName, string parentName, float segmentLength)
    {
        var radius = Math.Clamp(segmentLength * 0.14f, PcNpcCollisionMinRadius, PcNpcCollisionMaxRadius);

        if (boneName.StartsWith("j_sebo_", StringComparison.Ordinal) ||
            parentName == "j_kosi" ||
            boneName == "j_kubi")
            radius = MathF.Max(radius, 0.095f);
        else if (boneName.StartsWith("j_asi_a", StringComparison.Ordinal) ||
                 boneName.StartsWith("j_asi_b", StringComparison.Ordinal) ||
                 boneName.StartsWith("j_siri", StringComparison.Ordinal))
            radius = MathF.Max(radius, 0.070f);
        else if (boneName.StartsWith("j_ude_a", StringComparison.Ordinal))
            radius = MathF.Max(radius, 0.055f);
        else if (boneName == "j_kao")
            radius = MathF.Max(radius, 0.075f);

        return Math.Clamp(radius, PcNpcCollisionMinRadius, PcNpcCollisionMaxRadius);
    }

    private void CreatePcNpcFallbackCollision(nint address)
    {
        if (simulation == null)
            return;

        var go = (GameObject*)address;
        var pos = new Vector3(go->Position.X, go->Position.Y + 0.8f, go->Position.Z);
        var shape = simulation.Shapes.Add(new Capsule(PcNpcCollisionFallbackRadius, PcNpcCollisionFallbackLength));
        var handle = simulation.Bodies.Add(BodyDescription.CreateKinematic(
            new RigidPose(pos, Quaternion.Identity),
            new CollidableDescription(shape, 0.04f),
            new BodyActivityDescription(0.01f)));
        pcNpcCollisionStates.Add(new NpcCollisionState
        {
            Address = address,
            BoneStatics = new List<NpcBoneStatic>(),
            FallbackHandle = handle,
            FallbackShape = shape,
            IsFallback = true,
            FallbackPrevPos = pos,
            FallbackHasPrev = true,
        });
    }

    private NpcCollisionState UpdatePcNpcCollisionState(NpcCollisionState state)
    {
        if (simulation == null)
            return state;

        try
        {
            if (state.IsFallback)
            {
                var go = (GameObject*)state.Address;
                var pos = new Vector3(go->Position.X, go->Position.Y + 0.8f, go->Position.Z);
                var prevRot = Quaternion.Identity;
                MoveKinematic(state.FallbackHandle, pos, Quaternion.Identity,
                    ref state.FallbackPrevPos, ref prevRot, ref state.FallbackHasPrev);
                return state;
            }

            if (state.UsesRagdollDebug)
                return UpdateRagdollDebugCollisionState(state);

            var skelN = boneService.TryGetSkeleton(state.Address);
            if (skelN == null || skelN.Value.CharBase->Skeleton == null)
                return state;

            var skel = skelN.Value;
            var skeleton = skel.CharBase->Skeleton;
            var skelPos = new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z);
            var skelRot = Quaternion.Normalize(new Quaternion(
                skeleton->Transform.Rotation.X,
                skeleton->Transform.Rotation.Y,
                skeleton->Transform.Rotation.Z,
                skeleton->Transform.Rotation.W));

            for (int j = 0; j < state.BoneStatics.Count; j++)
            {
                var bs = state.BoneStatics[j];
                if (bs.BoneIndex < 0 || bs.BoneIndex >= skel.BoneCount ||
                    bs.ParentBoneIndex < 0 || bs.ParentBoneIndex >= skel.BoneCount)
                    continue;

                ref var parentMt = ref skel.Pose->ModelPose.Data[bs.ParentBoneIndex];
                var parentWorld = skelPos + Vector3.Transform(
                    new Vector3(parentMt.Translation.X, parentMt.Translation.Y, parentMt.Translation.Z),
                    skelRot);

                ref var childMt = ref skel.Pose->ModelPose.Data[bs.BoneIndex];
                var childWorld = skelPos + Vector3.Transform(
                    new Vector3(childMt.Translation.X, childMt.Translation.Y, childMt.Translation.Z),
                    skelRot);

                var segment = childWorld - parentWorld;
                var segLen = segment.Length();
                Vector3 targetPos;
                Quaternion targetRot;
                if (segLen > 0.01f)
                {
                    targetPos = parentWorld + segment * bs.CenterFactor;
                    targetRot = AlignYTo(segment / segLen);
                }
                else
                {
                    targetPos = parentWorld;
                    targetRot = Quaternion.Identity;
                }
                MoveKinematic(bs.Handle, targetPos, targetRot,
                    ref bs.PreviousPosition, ref bs.PreviousOrientation, ref bs.HasPreviousPose);
                state.BoneStatics[j] = bs;
            }
        }
        catch { }
        return state;
    }

    private NpcCollisionState UpdateRagdollDebugCollisionState(NpcCollisionState state)
    {
        if (simulation == null)
            return state;

        if (!TryGetRagdollDebugCapsules(state.Address, out var capsules))
            return state;

        for (int i = 0; i < state.BoneStatics.Count; i++)
        {
            var bs = state.BoneStatics[i];
            if (!TryFindRagdollCapsule(capsules, bs.BoneName, out var cap))
                continue;

            // A source rebuild can replace a capsule with a mesh, and shape indices
            // index separate batches. Never dereference an old index as another type.
            if (cap.ColliderShape == RagdollController.RagdollColliderShape.Mesh &&
                bs.Shape.Type != BepuPhysics.Collidables.Mesh.Id)
            {
                state.RagdollGeometryGeneration = -1;
                return state;
            }

            MoveKinematic(bs.Handle, cap.Position, cap.Orientation,
                ref bs.PreviousPosition, ref bs.PreviousOrientation, ref bs.HasPreviousPose);
            if (cap.ColliderShape == RagdollController.RagdollColliderShape.Mesh && PlayerRagdollController != null)
            {
                foreach (var surface in PlayerRagdollController.GetCharacterSurfaceDebugBones(CharacterSurfaceUsage.Physics))
                {
                    if (surface.Name != cap.Name) continue;
                    if (bs.MeshScratch == null || bs.MeshScratch.Length != surface.Vertices.Length)
                        bs.MeshScratch = new Vector3[surface.Vertices.Length];
                    var inverse = Quaternion.Inverse(cap.Orientation);
                    var vertices = surface.Vertices.Span;
                    for (var vertex = 0; vertex < vertices.Length; vertex++)
                        bs.MeshScratch[vertex] = Vector3.Transform(vertices[vertex] - cap.Position, inverse);
                    ref var mesh = ref simulation.Shapes.GetShape<BepuPhysics.Collidables.Mesh>(bs.Shape.Index);
                    if (!MeshSurfaceRefitter.Refit(ref mesh, bs.MeshScratch, surface.Indices.Span))
                    {
                        state.RagdollGeometryGeneration = -1;
                        return state;
                    }
                    simulation.Bodies.GetBodyReference(bs.Handle).UpdateBounds();
                    break;
                }
            }
            state.BoneStatics[i] = bs;
        }

        return state;
    }

    private static bool TryFindRagdollCapsule(IReadOnlyList<RagdollController.DebugCapsule> capsules,
        string name, out RagdollController.DebugCapsule capsule)
    {
        for (int i = 0; i < capsules.Count; i++)
        {
            if (capsules[i].Name != name)
                continue;

            capsule = capsules[i];
            return true;
        }

        capsule = default;
        return false;
    }

    // Drive a kinematic collider to a target pose, carrying the per-frame velocity so it pushes dynamic
    // pieces smoothly instead of teleporting through/trapping them.
    private void MoveKinematic(BodyHandle handle, Vector3 targetPos, Quaternion targetRot,
        ref Vector3 prevPos, ref Quaternion prevRot, ref bool hasPrev)
    {
        if (simulation == null) return;
        const float dt = 1f / 60f;
        targetRot = Quaternion.Normalize(targetRot);
        var body = simulation.Bodies.GetBodyReference(handle);
        body.Pose.Position = targetPos;
        body.Pose.Orientation = targetRot;
        body.Velocity.Linear = hasPrev ? (targetPos - prevPos) / dt : Vector3.Zero;
        body.Velocity.Angular = hasPrev ? AngularVelocityFromQuats(prevRot, targetRot, dt) : Vector3.Zero;
        body.Awake = true;
        prevPos = targetPos;
        prevRot = targetRot;
        hasPrev = true;
    }

    private void ClearPcNpcCollisionStatics()
    {
        if (simulation != null)
        {
            foreach (var state in pcNpcCollisionStates)
            {
                if (state.IsFallback)
                {
                    try { simulation.Bodies.Remove(state.FallbackHandle); } catch { }
                    if (bufferPool != null)
                        try { simulation.Shapes.RemoveAndDispose(state.FallbackShape, bufferPool); } catch { }
                    continue;
                }

                foreach (var bs in state.BoneStatics)
                {
                    try { simulation.Bodies.Remove(bs.Handle); } catch { }
                    if (bufferPool != null)
                        try { simulation.Shapes.RemoveAndDispose(bs.Shape, bufferPool); } catch { }
                }
            }
        }

        pcNpcCollisionStates.Clear();
        pcNpcCollisionAddresses.Clear();
        restrictedStaticHandles.Clear();
    }

    private void WakePcCollisionBodies()
    {
        if (simulation == null)
            return;

        foreach (var handleValue in pcCollisionBodyHandles)
        {
            try
            {
                var body = simulation.Bodies.GetBodyReference(new BodyHandle(handleValue));
                body.Awake = true;
            }
            catch { }
        }
    }

    private bool UpdateClone(Clone c)
    {
        if (c.Chara == null) return false;
        if (c.GearOperation?.IsCancelled == true) return false;
        if (c.GlamourSyncFailed)
            return false;
        if (c.GlamourBase64 != null)
        {
            // A successful ApplyState call can merely enqueue a Penumbra redraw. Do not touch model
            // pointers or freeze a pose until the replacement DrawObject contains the captured live
            // appearance; doing so here used to lock a clone to the actor's real equipment.
            HideEntireBody(c);
            return true;
        }
        var drawObj = ((GameObject*)c.Chara)->DrawObject;
        if (drawObj == null) return !c.Armed;
        ApplyCloneDrawScale(c, drawObj);

        var skelN = boneService.TryGetSkeleton((nint)c.Chara, synchronizePose: c.GearRealAttachmentRequested);
        if (skelN == null) return !c.Armed;
        var skel = skelN.Value;

        if (c.GearKeepModelSlot >= 0)
        {
            var keep = UpdateGearClone(c, drawObj, skel);
            if (keep && c.Override is { Bound:true } binding && !PoseOverride(skel,binding))
            {
                log.Warning("GarmentOverride: pose invalid, retiring binding");
                return false;
            }
            return keep;
        }

        if (c.UseMonsterAppearance && !IsExpectedCloneSkeleton(c, skel))
        {
            // ModelContainer.ModelCharaId can update before the DrawObject/Skeleton has actually
            // swapped away from the default humanoid. If we resolve a shared bone name during that
            // window (e.g. j_ude_b_l), the clone arms as a scaled human limb. Keep it hidden until
            // the real source skeleton signature is present.
            HideEntireBody(c);
            if (++c.ResolveFramesWaited >= MaxResolveFrames)
            {
                log.Warning($"Dismember: clone idx={c.ObjectIndex} skeleton did not match source (got bones={skel.BoneCount}, parents={skel.ParentCount}); dropping");
                return false;
            }
            return true;
        }

        if (c.LimbIndex < 0)
            c.LimbIndex = boneService.ResolveBoneIndex(skel, c.LimbRootBone);
        if (c.LimbIndex < 0)
        {
            // The limb bone isn't on the skeleton yet — the model/skeleton is still loading, or a
            // placeholder/wrong model got built (the cause of the rare "phantom": an un-collapsed
            // full body near the corpse, common at battle start / for big uncached monster models).
            // Park the whole clone far away until the bone resolves so no full figure is ever shown;
            // this touches only the root transform (restored by ApplyHandoffPose), never per-bone
            // scale, so the limb later appears at full size. Drop the clone if it never resolves.
            HideEntireBody(c);
            if (++c.ResolveFramesWaited >= MaxResolveFrames)
            {
                log.Warning($"Dismember: clone idx={c.ObjectIndex} bone '{c.LimbRootBone}' never resolved on clone skeleton; dropping");
                return false;
            }
            return true;
        }
        if (!IsCloneSkeletonCompatible(c, skel))
            return false;

        var boundaryRoots = GetSelectedChildRoots(skel, c.SourceAddress, c.LimbIndex, c.LimbRootBone);

        if (!c.Armed)
            ApplyHandoffPose(skel, c);

        // Each frame: show ONLY the limb (others thrown far away) and hide the clone's weapons.
        HideAllButLimb(skel, c.LimbIndex, boundaryRoots);
        HideWeapons(c);

        if (!c.Armed)
        {
            // Let the pose settle (the limb gets a real shape), then freeze + spawn the body.
            if (--c.SettleFrames > 0) return true;
            ref var lm = ref skel.Pose->ModelPose.Data[c.LimbIndex];
            c.LimbRootModelPos = new Vector3(lm.Translation.X, lm.Translation.Y, lm.Translation.Z);
            ((Character*)c.Chara)->Timeline.OverallSpeed = c.KeepTimelineRunning ? 1f : 0f;
            if (!c.KeepTimelineRunning)
            {
                // Snapshot ordinary limb poses so animation cannot keep moving the prop after arming.
                // Head clones are deliberately excluded: their subtree contains ears/hair/face-related
                // bones that must remain under the active timeline to avoid fighting the client pose.
                c.LimbSnapshot = new List<(int, Vector3, Quaternion, Vector3)>();
                var nn = Math.Min(skel.BoneCount, skel.ParentCount);
                for (int i = 0; i < nn; i++)
                {
                    if (!IsSupportedPieceBone(skel, i, c.LimbIndex, boundaryRoots)) continue;
                    ref var bm = ref skel.Pose->ModelPose.Data[i];
                    c.LimbSnapshot.Add((i,
                        new Vector3(bm.Translation.X, bm.Translation.Y, bm.Translation.Z),
                        new Quaternion(bm.Rotation.X, bm.Rotation.Y, bm.Rotation.Z, bm.Rotation.W),
                        new Vector3(bm.Scale.X, bm.Scale.Y, bm.Scale.Z)));
                }
            }
            EnsureSimulation();
            if (simulation != null)
            {
                if (c.KeepTimelineRunning)
                {
                    c.Rig = BuildHeadRig(skel, c);
                    if (c.Rig == null)
                    {
                        c.Body = simulation.Bodies.Add(BodyDescription.CreateDynamic(
                            new RigidPose(c.SeveranceWorldPos, c.SeveranceWorldRot),
                            default(BodyVelocity),
                            limbInertia,
                            new CollidableDescription(limbShapeIndex, 0.04f),
                            new BodyActivityDescription(0.01f)));
                        SeedBodyVelocity(c.Body.Value, c, c.LimbRootBone);
                    }
                }
                else
                {
                    c.Rig = BuildLimbRig(skel, c, boundaryRoots);
                    if (c.Rig == null)
                    {
                        var shape = BuildLimbShape(skel, c, out var inertia);
                        c.Body = simulation.Bodies.Add(BodyDescription.CreateDynamic(
                            new RigidPose(c.SeveranceWorldPos, c.SeveranceWorldRot),
                            default(BodyVelocity),
                            inertia,
                            new CollidableDescription(shape, 0.04f),
                            new BodyActivityDescription(0.01f)));
                        SeedBodyVelocity(c.Body.Value, c, c.LimbRootBone);
                    }
                }
                (c.GroundTile, c.GroundShape) = CreateTerrainPatch(c.SeveranceWorldPos.X, c.SeveranceWorldPos.Z, c.SeveranceWorldPos.Y);
                RegisterPcCollisionBodies(c);
                ApplyActivationImpulse(c);
            }
            c.Armed = true;
            log.Info($"Dismember: clone idx={c.ObjectIndex} armed (limbIdx={c.LimbIndex})");
            return true;
        }

        // Armed: re-assert freeze, re-write the frozen limb pose (no breathing), and drive the clone
        // skeleton from the rigid body, pivoting at the limb root so the chunk tumbles about its cut.
        ((Character*)c.Chara)->Timeline.OverallSpeed = c.KeepTimelineRunning ? 1f : 0f;
        if (c.LimbSnapshot != null)
        {
            var pose = skel.Pose;
            foreach (var s in c.LimbSnapshot)
            {
                ref var m = ref pose->ModelPose.Data[s.Idx];
                m.Translation.X = s.T.X; m.Translation.Y = s.T.Y; m.Translation.Z = s.T.Z;
                m.Rotation.X = s.R.X; m.Rotation.Y = s.R.Y; m.Rotation.Z = s.R.Z; m.Rotation.W = s.R.W;
                m.Scale.X = s.S.X; m.Scale.Y = s.S.Y; m.Scale.Z = s.S.Z;
            }
        }
        if (simulation == null) return true;
        if (c.Rig != null)
        {
            DriveLimbRig(skel, c);
            HideAllButLimb(skel, c.LimbIndex, boundaryRoots);
            HideWeapons(c);
            return true;
        }
        if (c.Body == null) return true;
        var bodyRef = simulation.Bodies.GetBodyReference(c.Body.Value);
        var bodyPos = bodyRef.Pose.Position;
        var bodyRot = bodyRef.Pose.Orientation;
        if (c.KeepTimelineRunning)
        {
            ref var liveRoot = ref skel.Pose->ModelPose.Data[c.LimbIndex];
            c.LimbRootModelPos = new Vector3(liveRoot.Translation.X, liveRoot.Translation.Y, liveRoot.Translation.Z);
        }
        var skelPos = bodyPos - Vector3.Transform(c.LimbRootModelPos, bodyRot);

        var cb = (CharacterBase*)drawObj;
        var sk = cb->Skeleton;
        if (sk != null)
        {
            sk->Transform.Position.X = skelPos.X;
            sk->Transform.Position.Y = skelPos.Y;
            sk->Transform.Position.Z = skelPos.Z;
            sk->Transform.Rotation.X = bodyRot.X;
            sk->Transform.Rotation.Y = bodyRot.Y;
            sk->Transform.Rotation.Z = bodyRot.Z;
            sk->Transform.Rotation.W = bodyRot.W;
        }
        drawObj->Position = skelPos;
        drawObj->Rotation = bodyRot;
        ((GameObject*)c.Chara)->Position = skelPos;
        return true;
    }

    // Gear-drop update: a single equipment piece (hat / accessory) falling off. Unlike a limb, the piece
    // is NOT isolated by collapsing bones (a hat shares the head bone with the face & hair); instead we
    // hide every CharacterBase model except the dropped slot, freeze the clone, and drive its whole
    // skeleton from one rigid body so the attach bone — and the gear skinned to it — tumbles.
    private bool UpdateGearClone(Clone c, DrawObject* drawObj, SkeletonAccess skel)
    {
        if (c.LimbIndex < 0)
            c.LimbIndex = boneService.ResolveBoneIndex(skel, c.LimbRootBone);
        if (c.LimbIndex < 0)
        {
            HideEntireBody(c);
            if (++c.ResolveFramesWaited >= MaxResolveFrames)
            {
                log.Warning($"GearDrop: clone idx={c.ObjectIndex} attach bone '{c.LimbRootBone}' never resolved; dropping");
                return false;
            }
            return true;
        }

        if (!string.IsNullOrEmpty(c.GearHiddenOppositeRootBone) && c.GearHiddenOppositeRootIndex < 0)
        {
            c.GearHiddenOppositeRootIndex = boneService.ResolveBoneIndex(skel, c.GearHiddenOppositeRootBone);
            if (c.GearHiddenOppositeRootIndex < 0)
            {
                HideEntireBody(c);
                if (++c.ResolveFramesWaited >= MaxResolveFrames)
                {
                    log.Warning($"GearDrop: clone idx={c.ObjectIndex} opposite root '{c.GearHiddenOppositeRootBone}' never resolved; dropping");
                    return false;
                }
                return true;
            }
        }

        // Hide face / hair / body / other gear so ONLY the dropped piece renders. Re-asserted each frame
        // (models load a few frames after EnableDraw, and a glamour redraw can repopulate them).
        if(!c.Armed && c.Override is { Bound:false } loading && IsKeptModelPresent(c))
        {
            if(!OverrideMatches(loading,c.GearExpectedAppearanceSignature!,GetModelAppearanceSignature(GetKeptModel(c))) ||
               !BindOverride(skel,loading) || !PoseOverride(skel,loading))
            {
                log.Warning("GarmentOverride: incompatible clone, cancelling before commit");
                return false;
            }
        }
        HideNonKeptModels(c);
        HideWeapons(c);
        if (c.GearHideSkin) HideSkinMaterials(c); // clothing: drop the baked-in body skin, keep the cloth

        // Auto-recycle: a dropped piece left lying around indefinitely is exactly what can survive
        // into a zone change and hit the same unsafe-write crash class the rest of this cleanup path
        // already exists to avoid — despawning it proactively, well before that, is the whole point.
        // Ported from RagdollSystem (https://github.com/zysilm/RagdollSystem), off by default here.
        if (c.Armed && !c.GearTethered && config.KoStripCloneAutoExpireEnabled)
        {
            c.GearAutoExpireElapsed += frameDt;
            var duration = MathF.Max(1f, config.KoStripCloneAutoExpireSeconds);
            if (c.GearAutoExpireElapsed >= duration)
                return false;

            // Fade out over the final quarter of the lifetime instead of popping out of existence.
            // Character.Alpha is a plain field write, not a transform/scale touch, so it doesn't carry
            // the per-frame write risk that ruled out an animated scale-to-zero for this same purpose.
            var fadeStart = duration * (1f - GearAutoExpireFadeFraction);
            if (c.GearAutoExpireElapsed >= fadeStart)
            {
                var fadeT = (c.GearAutoExpireElapsed - fadeStart) / (duration - fadeStart);
                ((Character*)c.Chara)->Alpha = 1f - Math.Clamp(fadeT, 0f, 1f);
            }
        }

        if (!c.Armed)
        {
            // Keep the clone parked off-screen until the kept gear model is actually loaded, so a full
            // un-hidden body never flashes next to the player.
            if (!IsKeptModelPresent(c))
            {
                HideEntireBody(c);
                if (++c.ResolveFramesWaited >= MaxResolveFrames)
                {
                    log.Warning($"GearDrop: clone idx={c.ObjectIndex} gear model slot {c.GearKeepModelSlot} never loaded; dropping");
                    return false;
                }
                return true;
            }

            if (c.GearOperation is { IsCommitted: false } operation)
            {
                operation.Ready();
                HideEntireBody(c);
                return true; // Original stays visible until KoStrip commits the whole slot.
            }

            // Real attachment owns persistent state and never enters the free-drop/expiry path.
            // A missing or incompatible source retires the clone instead of releasing it to the floor.
            if (c.GearRealAttachmentRequested)
                return UpdateRealAttachment(skel, c);

            if (!TryApplyLiveGarmentBindPose(skel, c))
                ApplyHandoffPose(skel, c);
            if (TryUpdateGarmentVisualBind(skel, c))
                return true;
            if (IsGarmentHandoffGear(c) && c.GearVisualBindStarted)
            {
                ApplyLastGarmentVisualBindPose(c);
                c.SettleFrames = 0;
            }
            IsolatePairedGearPiece(skel, c);
            c.SettleFrames -= substepsThisFrame;
            if (c.SettleFrames > 0) return true;

            c.LimbRootModelPos = ResolveGearAnchorModelPos(skel, c);
            ((Character*)c.Chara)->Timeline.OverallSpeed = 0f;

            // Snapshot the whole settled pose. Re-written every frame (below) so the game's animation /
            // cloth sim can't keep moving the clone's bones — that "squirm" is what de-syncs the piece
            // from its collision box. This is the gear analogue of the limb's frozen LimbSnapshot: the
            // skeleton's INTERNAL pose is independent; only the root transform follows the rigid body.
            c.GearPoseSnapshot = new List<(int, Vector3, Quaternion, Vector3)>();
            var poseN = Math.Min(skel.BoneCount, skel.ParentCount);
            for (int i = 0; i < poseN; i++)
            {
                ref var bm = ref skel.Pose->ModelPose.Data[i];
                c.GearPoseSnapshot.Add((i,
                    new Vector3(bm.Translation.X, bm.Translation.Y, bm.Translation.Z),
                    new Quaternion(bm.Rotation.X, bm.Rotation.Y, bm.Rotation.Z, bm.Rotation.W),
                    new Vector3(bm.Scale.X, bm.Scale.Y, bm.Scale.Z)));
            }
            CaptureGearPartialPoseSnapshots(c, skel.CharBase);

            // Equipment with bone-driven rendering: cache the rest pose by index so the settle/rig
            // drives can read captured anchors without searching the snapshot list each frame.
            if (!GearCoverage.IsTrinket(c.GearKind))
            {
                c.GearCapById = new Dictionary<int, (Vector3, Quaternion)>(c.GearPoseSnapshot.Count);
                foreach (var s in c.GearPoseSnapshot)
                    c.GearCapById[s.Idx] = (s.T, s.R);
            }

            var shapeSpec = BuildGearShapeSpec(c);
            c.GearBoxHalf = shapeSpec.Half;
            c.GearShapeParts = shapeSpec.Parts;
            c.GearShapeScale = shapeSpec.Scale;
            c.GearMass = shapeSpec.Mass;
            c.GearCollapsedPhysicsApplied = false;
            c.GearHandoffHasPrevAnchor = false;

            var skeleton = skel.CharBase->Skeleton;
            var cloneSkelPos = skeleton != null
                ? new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z)
                : c.SeveranceWorldPos;
            var skelRot = skeleton != null
                ? Quaternion.Normalize(new Quaternion(
                    skeleton->Transform.Rotation.X, skeleton->Transform.Rotation.Y,
                    skeleton->Transform.Rotation.Z, skeleton->Transform.Rotation.W))
                : c.SeveranceWorldRot;
            var gearRot = ResolveGearInitialRotation(c, skelRot);
            var anchorWorld = cloneSkelPos + Vector3.Transform(c.LimbRootModelPos, skelRot);
            var spawnPos = anchorWorld + Vector3.Transform(shapeSpec.OffsetWorld, gearRot);
            // Local-frame bone->box-centre offset. The render each frame backs this out with the SAME
            // rotation the box is drawn at (skelPos = bodyPos - R*(anchor + this)), so the rendered piece
            // sits exactly on its collision box for any orientation. (Was inverse-rotated, which left a
            // constant (R-I)*offset world gap that only vanished for an upright, yaw-only death pose.)
            c.GearExtraOffset = shapeSpec.OffsetWorld;
            c.GearGroundY = GroundQuery.Raycast(
                new Vector3(spawnPos.X, spawnPos.Y + 5f, spawnPos.Z), new Vector3(0, -1, 0), out var groundHit, 80f)
                ? groundHit.Point.Y : spawnPos.Y - 1.5f;

            if (UseEquipmentRig(c) && TryCreateRagdollGarmentRig(skel, c, shapeSpec))
            {
                c.Body = null;
                c.GearRagdollBody = null;
            }
            else if (UseEquipmentRig(c) && TryCreateLocalGarmentRig(skel, c, shapeSpec, spawnPos))
            {
                c.Body = null;
                c.GearRagdollBody = null;
            }
            else if (!TryCreateRagdollGearBody(c, shapeSpec, spawnPos, gearRot))
            {
                EnsureSimulation();
                if (simulation != null)
                {
                    var shape = BuildGearShape(c, shapeSpec, out var inertia);
                    c.Body = simulation.Bodies.Add(BodyDescription.CreateDynamic(
                        new RigidPose(spawnPos, gearRot),
                        default(BodyVelocity),
                        inertia,
                        new CollidableDescription(shape, 0.04f),
                        new BodyActivityDescription(0.01f)));
                    gearDynamicBodyHandles.Add(c.Body.Value.Value);
                    gearNoBodyContactHandles.Add(c.Body.Value.Value);
                    SeedGearBodyVelocity(c.Body.Value, c);
                    (c.GroundTile, c.GroundShape) = CreateTerrainPatch(spawnPos.X, spawnPos.Z, spawnPos.Y);
                    RegisterPcCollisionBodies(c);
                    ApplyGearDropImpulse(c);
                }
            }
            // Without a rig there is no effect to play: a garment with nothing ticked is a free piece already.
            if (c.GearNothingTicked && c.GearGarmentRig == null) c.GearTethered = false;
            c.Armed = true;
            log.Info($"GearDrop: clone idx={c.ObjectIndex} armed (slot={c.GearKeepModelSlot}, kind={c.GearKind}, bone={c.LimbRootBone}, hanging={c.GearTethered})");
            return true;
        }

        // Armed: keep animation frozen and drive the whole clone skeleton from the rigid body so the
        // attach bone sits at the body and the gear tumbles about it (limb single-body idiom).
        ((Character*)c.Chara)->Timeline.OverallSpeed = 0f;

        // Re-assert the frozen pose so the clone's bones stay rigid (no squirm syncing with the body).
        if (c.GearPoseSnapshot != null)
        {
            var pose = skel.Pose;
            foreach (var s in c.GearPoseSnapshot)
            {
                if (s.Idx < 0 || s.Idx >= skel.BoneCount) continue;
                ref var m = ref pose->ModelPose.Data[s.Idx];
                m.Translation.X = s.T.X; m.Translation.Y = s.T.Y; m.Translation.Z = s.T.Z;
                m.Rotation.X = s.R.X; m.Rotation.Y = s.R.Y; m.Rotation.Z = s.R.Z; m.Rotation.W = s.R.W;
                m.Scale.X = s.S.X; m.Scale.Y = s.S.Y; m.Scale.Z = s.S.Z;
            }
        }
        RestoreGearPartialPoseSnapshots(c, skel.CharBase);
        IsolatePairedGearPiece(skel, c);

        if (c.GearGarmentRig != null)
            return UpdateGarmentRigClone(skel, c, drawObj);

        if (!TryGetGearBodyState(c, out var bodyPos, out var bodyRot, out var linearVelocity, out var angularVelocity))
            return true;

        UpdateGearSettleProgress(c, linearVelocity, angularVelocity);
        var renderRot = bodyRot;
        if (simulation != null && c.Body != null)
        {
            var bodyRef = simulation.Bodies.GetBodyReference(c.Body.Value);
            bodyRot = bodyRef.Pose.Orientation;
            bodyPos = bodyRef.Pose.Position;
            renderRot = bodyRot;
        }
        ApplyGarmentHandoffDrag(c, bodyPos, linearVelocity);
        MaybeResampleGearGround(c, bodyPos);
        var visualScale = ResolveGearVisualSquashFactor(c);
        var hasGroundStats = TryEstimateGearGroundStats(c, bodyPos, renderRot, visualScale,
            out var averageGroundHeight, out var lowestGroundHeight);
        if (hasGroundStats)
            ApplyGearGroundContactDamping(c, averageGroundHeight, lowestGroundHeight);
        UpdateGearDeflateProgress(c, hasGroundStats, averageGroundHeight, lowestGroundHeight);
        LockGearSquashAxisIfNeeded(c, renderRot);
        visualScale = ResolveGearVisualSquashFactor(c);
        TryApplyGearCollapsedPhysicsShape(c);
        var groundVisualOffset = ResolveGearGroundVisualOffset(c, hasGroundStats, averageGroundHeight, lowestGroundHeight);
        var visualCenterOffset = ScaleVector(c.LimbRootModelPos + c.GearExtraOffset, visualScale);
        // Box centre is at the visual piece centre. Back out the *visually scaled* centre offset so
        // nonuniform squash does not make the rendered shell float or sink relative to the physics body.
        var skelPos = bodyPos - Vector3.Transform(visualCenterOffset, renderRot);
        skelPos.Y -= groundVisualOffset;

        // Keep the visible piece from sinking through the ground. GearBoxHalf is the local AABB of the
        // enclose the whole piece, so its lowest world point ≈ the piece's lowest point — clamp THAT
        // collision proxy, so clamp that proxy's lowest rendered point above the terrain.
        if (!float.IsNegativeInfinity(c.GearGroundY))
        {
            var visualHalf = ScaleVector(c.GearBoxHalf, visualScale);
            var boxLowestY = bodyPos.Y - groundVisualOffset - WorldVerticalHalfExtent(renderRot, visualHalf);
            var target = c.GearGroundY + ResolveGearGroundClearance(c);
            if (boxLowestY < target) skelPos.Y += target - boxLowestY;
        }

        var cb = (CharacterBase*)drawObj;
        var sk = cb->Skeleton;
        if (sk != null)
        {
            sk->Transform.Position.X = skelPos.X;
            sk->Transform.Position.Y = skelPos.Y;
            sk->Transform.Position.Z = skelPos.Z;
            sk->Transform.Rotation.X = renderRot.X;
            sk->Transform.Rotation.Y = renderRot.Y;
            sk->Transform.Rotation.Z = renderRot.Z;
            sk->Transform.Rotation.W = renderRot.W;
        }
        drawObj->Position = skelPos;
        drawObj->Rotation = renderRot;
        ApplyGearVisualSquash(c, drawObj, visualScale);
        ((GameObject*)c.Chara)->Position = skelPos;

        ApplyGearDeflate(skel, c);

        // Clothing: actively drive the skirt cloth chain to hang straight down (agreeing with gravity, so
        // it doesn't fight the game cloth sim like a static pin does), clamped above the ground.
        if (c.GearKind == GearKind.Top) DriveSkirtHang(skel, c);
        return true;
    }

    private bool TryGetGearBodyState(Clone c, out Vector3 position, out Quaternion orientation,
        out Vector3 linearVelocity, out Vector3 angularVelocity)
    {
        position = Vector3.Zero;
        orientation = Quaternion.Identity;
        linearVelocity = Vector3.Zero;
        angularVelocity = Vector3.Zero;

        if (c.GearRagdollBody != null &&
            PlayerRagdollController?.TryGetExternalBodyPose(c.GearRagdollBody, out position, out orientation,
                out linearVelocity, out angularVelocity) == true)
            return true;

        if (simulation == null || c.Body == null)
            return false;

        var bodyRef = simulation.Bodies.GetBodyReference(c.Body.Value);
        position = bodyRef.Pose.Position;
        orientation = bodyRef.Pose.Orientation;
        linearVelocity = bodyRef.Velocity.Linear;
        angularVelocity = bodyRef.Velocity.Angular;
        return true;
    }

    private bool UpdateGarmentRigClone(SkeletonAccess skel, Clone c, DrawObject* drawObj)
    {
        var rig = c.GearGarmentRig;
        if (rig == null || rig.Bodies.Count == 0)
            return true;

        DriveGarmentTetherPins(c, rig);
        if (rig.DirectFollow && rig.TetherLost)
        {
            if (!TryReleaseFollowedGarment(skel, c)) return false;
            rig = c.GearGarmentRig!;
        }

        var posSum = Vector3.Zero;
        var linearSum = Vector3.Zero;
        var angularSum = Vector3.Zero;
        var maxLinear = Vector3.Zero;
        var maxAngular = Vector3.Zero;
        var maxLinearSq = 0f;
        var maxAngularSq = 0f;
        var count = 0;

        foreach (var rb in rig.Bodies)
        {
            if (!TryGetGarmentRigBodyPose(c, rb, out var pos, out _, out var linear, out var angular))
                return true;

            posSum += pos;
            linearSum += linear;
            angularSum += angular;
            count++;

            var linearSq = linear.LengthSquared();
            if (linearSq > maxLinearSq)
            {
                maxLinearSq = linearSq;
                maxLinear = linear;
            }

            var angularSq = angular.LengthSquared();
            if (angularSq > maxAngularSq)
            {
                maxAngularSq = angularSq;
                maxAngular = angular;
            }
        }

        if (count <= 0)
            return true;

        var invCount = 1f / count;
        var avgPos = posSum * invCount;
        var avgLinear = linearSum * invCount;
        var avgAngular = angularSum * invCount;
        var settleLinear = maxLinearSq > avgLinear.LengthSquared() ? maxLinear : avgLinear;
        var settleAngular = maxAngularSq > avgAngular.LengthSquared() ? maxAngular : avgAngular;

        UpdateGearSettleProgress(c, settleLinear, settleAngular);
        // Widen the rig's swing limits from their tight spawn ROM toward full over ~1s. Only while relaxing
        // (once at full ROM there's nothing to re-apply). Routed to whichever sim hosts the rig.
        var relaxUntilFrame = GarmentSwingHoldFrameCount(c) + GarmentSwingRelaxFrameCount(c);
        if (!rig.DirectFollow && c.GearArmedFrames <= relaxUntilFrame + substepsThisFrame)
        {
            var swingFactor = c.GearLimp ? 1f : MathF.Max(GarmentSwingFactor(c), GarmentLimpness(rig));
            if (rig.IsLocal)
                RelaxLocalGarmentRigSwings(rig, swingFactor);
            else
                PlayerRagdollController?.RelaxExternalRigSwingLimits(c.GearRagdollRig, swingFactor);
        }
        var poseGuideUntilFrame = GarmentPoseGuideFrameCount(c);
        if (!rig.DirectFollow && poseGuideUntilFrame > 0 && c.GearArmedFrames <= poseGuideUntilFrame + substepsThisFrame)
        {
            var poseGuideStrength = c.GearLimp ? 0f : GarmentPoseGuideStrength(c) * (1f - GarmentLimpness(rig));
            if (rig.IsLocal)
                ApplyLocalGarmentRigPoseGuidance(rig, poseGuideStrength);
            else
                PlayerRagdollController?.ApplyExternalRigPoseGuidance(c.GearRagdollRig, poseGuideStrength);
        }
        if (!c.GearLimp)
            ApplyGarmentHandoffDrag(c, avgPos, avgLinear);
        MaybeResampleGearGround(c, avgPos);

        if (!rig.DirectFollow && TryEstimateGarmentRigGroundStats(c, rig, out var averageGroundHeight, out var lowestGroundHeight))
            ApplyGearGroundContactDamping(c, averageGroundHeight, lowestGroundHeight);

        c.GearDeflateFrames = 0;
        c.GearGroundVisualOffset = 0f;
        var rootRot = ResolveGarmentRigRootRotation(skel, c, rig);
        var rootPos = ResolveGarmentRigRootPosition(skel, c, rig, avgPos, rootRot);
        SetCloneBaseTransform(c, rootPos, rootRot);
        if (drawObj != null)
            ApplyGearVisualSquash(c, drawObj, Vector3.One);

        if (!TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot))
            return true;

        DriveGarmentRigBones(skel, c, rig, skelPos, skelRot);
        if (c.GearKind == GearKind.Top)
            DriveSkirtHang(skel, c);
        if (IsGarmentKind(c.GearKind) && !IsPairedGearPiece(c))
        {
            if (!rig.DirectFollow) ApplyGarmentFlatten(skel, c, rig, skelPos, skelRot);
            LogGarmentRelease(c, rig, avgLinear);
        }
        return true;
    }

    /// <summary>
    /// The parts of a hanging garment that stay on are drawn exactly as the body wears them: after every
    /// other pose writer of the frame (the body's ragdoll included), so the copied pose is the one the body
    /// is drawn with.
    /// </summary>
    private void MirrorHangingGarments()
    {
        if (clones.Count == 0) { bodyStamp = default; bodyBuild = null; return; }
        if (!Core.AreaChange.WorldSafeForNativeWrites) return;
        GarmentBodySurface? surface = null;
        bool attempted = false;
        foreach (var c in clones)
        {
            // Gloves and boots are free cloth from the start: they never hang on the body.
            bool paired = IsPairedGearPiece(c);
            if (!c.Armed || c.Chara == null || c.GearGarmentRig is not { TetherLost: false } rig ||
                (!c.GearTethered && !rig.SlidOff && !paired)) continue;
            try
            {
                if (boneService.TryGetSkeleton((nint)c.Chara) is not { } skel) continue;
                if (c.GearTethered) MirrorPinnedSegments(skel, c, rig);
                if(c.Override is { } binding && !PoseOverride(skel,binding)) { HideEntireBody(c); continue; }
                if (rig.MeshConstraints is { } cloth)
                {
                    bool player = !paired && objectTable.LocalPlayer?.Address == c.SourceAddress;
                    if (player && !attempted)
                    {
                        attempted = true;
                        try { surface = UpdateBodySurface(c.SourceAddress); }
                        catch (Exception ex) { log.Warning(ex, "GearDrop: using capsule fallback"); }
                    }
                    DriveCloth(skel, c, rig, cloth, player ? surface : null);
                }
                if (c.GearTethered) AlignGarmentPartials(skel, rig);
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"GearDrop: clone idx={c.ObjectIndex} could not mirror its retained part");
            }
        }
    }

    /// <summary>
    /// Half off: every clone bone that belongs to a pinned segment (its nearest rig segment, itself or up the
    /// chain, is pinned: the segment's own bone and every descendant not under another segment, so breasts,
    /// soft-tissue bones, collar and spine helpers, skirt bones under a pinned waist) takes the body's live
    /// pose, converted from the body's skeleton frame into the clone's. Extra skeletons attached under such
    /// a bone too. The rig only drives one bone per segment; without this the bones it does not drive kept the
    /// frozen release pose and the retained part clipped into the moving body.
    /// </summary>
    private void MirrorPinnedSegments(SkeletonAccess skel, Clone c, GarmentRig rig)
    {
        if (boneService.TryGetSkeleton(FollowedSource(c)) is not { } source) return;
        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        if (source.BoneCount != skel.BoneCount || source.ParentCount != skel.ParentCount) return;
        var cloneSkeleton = skel.CharBase->Skeleton;
        var sourceSkeleton = source.CharBase->Skeleton;
        if (cloneSkeleton == null || sourceSkeleton == null) return;

        if (rig.MirroredBones == null)
        {
            // Owner = nearest rig segment up the chain (itself included); mirrored when that segment is pinned.
            var pinnedBones = new Dictionary<int, bool>();
            foreach (var rb in rig.Bodies)
                if (rb.BoneIndex >= 0) pinnedBones[rb.BoneIndex] = rb.Pinned;
            var list = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if (BoneName(skel, i).StartsWith("n_buki", StringComparison.Ordinal)) continue;
                var bone = i;
                for (var guard = 0; bone >= 0 && bone < n && guard < 256; guard++)
                {
                    if (pinnedBones.TryGetValue(bone, out var pinned))
                    {
                        if (pinned)
                        {
                            list.Add(i);
                            rig.MirrorOwners[i] = rig.Bodies.FindIndex(body => body.BoneIndex == bone && body.Pinned);
                        }
                        break;
                    }
                    bone = skel.HavokSkeleton->ParentIndices[bone];
                }
            }
            rig.MirroredBones = list.ToArray();
            var segments = new List<string>();
            foreach (var rb in rig.Bodies) if (rb.Pinned) segments.Add(rb.BoneName);
            log.Info($"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot}" +
                     $" hangs on the body: {list.Count} bone(s) mirrored from the body's live pose (pinned segments: {string.Join(", ", segments)})");
        }
        if (rig.MirroredBones.Length == 0) return;

        // Body model space -> world -> clone model space (skeleton position, rotation and scale of each).
        var sp = new Vector3(sourceSkeleton->Transform.Position.X, sourceSkeleton->Transform.Position.Y, sourceSkeleton->Transform.Position.Z);
        var sr = Quaternion.Normalize(new Quaternion(sourceSkeleton->Transform.Rotation.X, sourceSkeleton->Transform.Rotation.Y,
            sourceSkeleton->Transform.Rotation.Z, sourceSkeleton->Transform.Rotation.W));
        var ss = new Vector3(sourceSkeleton->Transform.Scale.X, sourceSkeleton->Transform.Scale.Y, sourceSkeleton->Transform.Scale.Z);
        var cp = new Vector3(cloneSkeleton->Transform.Position.X, cloneSkeleton->Transform.Position.Y, cloneSkeleton->Transform.Position.Z);
        var cr = Quaternion.Normalize(new Quaternion(cloneSkeleton->Transform.Rotation.X, cloneSkeleton->Transform.Rotation.Y,
            cloneSkeleton->Transform.Rotation.Z, cloneSkeleton->Transform.Rotation.W));
        var cs = new Vector3(cloneSkeleton->Transform.Scale.X, cloneSkeleton->Transform.Scale.Y, cloneSkeleton->Transform.Scale.Z);
        if (!(ss.X > 1e-4f && ss.Y > 1e-4f && ss.Z > 1e-4f)) ss = Vector3.One;
        if (!(cs.X > 1e-4f && cs.Y > 1e-4f && cs.Z > 1e-4f)) cs = Vector3.One;
        var crInv = Quaternion.Inverse(cr);
        var rotation = Quaternion.Normalize(crInv * sr);

        void Copy(ref FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf from,
            ref FFXIVClientStructs.Havok.Common.Base.Math.QsTransform.hkQsTransformf to, int ownerBone)
        {
            var world = sp + Vector3.Transform(new Vector3(from.Translation.X, from.Translation.Y, from.Translation.Z) * ss, sr);
            if (rig.SlipMode != 0 && rig.MirrorOwners.TryGetValue(ownerBone, out int owner) && owner >= 0)
                world += rig.Bodies[owner].SlipOffset;
            var model = Vector3.Transform(world - cp, crInv) / cs;
            var r = Quaternion.Normalize(rotation * new Quaternion(from.Rotation.X, from.Rotation.Y, from.Rotation.Z, from.Rotation.W));
            to.Translation.X = model.X; to.Translation.Y = model.Y; to.Translation.Z = model.Z;
            to.Rotation.X = r.X; to.Rotation.Y = r.Y; to.Rotation.Z = r.Z; to.Rotation.W = r.W;
            to.Scale.X = from.Scale.X; to.Scale.Y = from.Scale.Y; to.Scale.Z = from.Scale.Z;
        }

        foreach (var i in rig.MirroredBones)
            Copy(ref source.Pose->ModelPose.Data[i], ref skel.Pose->ModelPose.Data[i], i);

        // Extra skeletons (soft-tissue / garment bones of mods) attached under a mirrored bone.
        for (var ps = 1; ps < cloneSkeleton->PartialSkeletonCount; ps++)
        {
            var targetPart = &cloneSkeleton->PartialSkeletons[ps];
            var to = targetPart->GetHavokPose(0);
            if (to == null || to->Skeleton == null || to->ModelInSync == 0 || to->Skeleton->Bones.Length < 1) continue;
            int mainIdx = targetPart->ConnectedParentBoneIndex, link = targetPart->ConnectedBoneIndex;
            if (!rig.MirrorOwners.ContainsKey(mainIdx) || (uint)link >= to->Skeleton->Bones.Length ||
                to->ModelPose.Length != to->Skeleton->Bones.Length || to->Skeleton->Bones[link].Name.String != BoneName(skel, mainIdx)) continue;
            FFXIVClientStructs.Havok.Animation.Rig.hkaPose* from = null;
            for (var qs = 1; qs < sourceSkeleton->PartialSkeletonCount && from == null; qs++)
            {
                var candidate = sourceSkeleton->PartialSkeletons[qs].GetHavokPose(0);
                var part = &sourceSkeleton->PartialSkeletons[qs];
                if (candidate == null || candidate->Skeleton == null || candidate->ModelInSync == 0 ||
                    part->ConnectedParentBoneIndex != mainIdx || part->ConnectedBoneIndex != link ||
                    candidate->Skeleton->Bones.Length != to->Skeleton->Bones.Length ||
                    candidate->ModelPose.Length != to->ModelPose.Length) continue;
                bool matches = true;
                for (int b = 0; b < to->ModelPose.Length; b++)
                    if (candidate->Skeleton->Bones[b].Name.String != to->Skeleton->Bones[b].Name.String)
                    { matches = false; break; }
                if (matches) from = candidate;
            }
            if (from == null || from->ModelInSync == 0 || from->ModelPose.Length != to->ModelPose.Length) continue;
            for (var b = 0; b < to->ModelPose.Length; b++)
                to->ModelPose.Data[b] = from->ModelPose.Data[b]; // Partial model space follows its own connection.
        }
    }

    /// <summary>
    /// Diagnostics for a body or legs garment, 0.5 s and 2 s after it was released: does
    /// it hang, how fast did it start and is it moving, and how far has its first segment come from the body
    /// bone it sat on. One line each.
    /// </summary>
    private void LogGarmentRelease(Clone c, GarmentRig rig, Vector3 averageVelocity)
    {
        var due = c.GearReleaseChecks switch { 0 => 30, 1 => 120, _ => int.MaxValue };
        if (c.GearArmedFrames < due || rig.Bodies.Count == 0) return;
        c.GearReleaseChecks++;
        var bone = rig.Bodies[0].BoneName;
        var distance = "n/a";
        if (TryGetGarmentRigBoneWorldPosition(c, rig, bone, out var pieceWorld) &&
            TryAverageSourceBoneWorldPositions(FollowedSource(c), new[] { bone }, out var bodyWorld))
            distance = $"{Vector3.Distance(pieceWorld, bodyWorld):F2} m";
        var pinned = 0;
        foreach (var rb in rig.Bodies) if (rb.Pinned) pinned++;
        var v = c.GearStartVelocity;
        log.Info($"GearDrop: release check idx={c.ObjectIndex} slot={c.GearKeepModelSlot} " +
                 $"{(c.GearReleaseChecks == 1 ? "0.5" : "2.0")} s after release — hanging={c.GearTethered} " +
                 $"pinned {pinned}/{rig.Bodies.Count} limp={c.GearLimp} {(rig.DirectFollow ? "direct" : rig.IsLocal ? "local" : "ragdoll")} sim; " +
                 $"start velocity ({v.X:F2},{v.Y:F2},{v.Z:F2}) {v.Length():F2} m/s, now {averageVelocity.Length():F2} m/s; " +
                 $"{bone} is {distance} from the body's");
    }

    // The body's left-right direction at the moment the rig is built, from the shoulders (top) or hips
    // (lower garment). Bone-local axes are not a reliable front/side reference, joint positions are.
    private Vector3 ResolveGarmentLateral(SkeletonAccess skel, Clone c, Vector3 skelPos, Quaternion skelRot)
    {
        var (left, right) = c.GearKind is GearKind.Lower or GearKind.Feet ? ("j_asi_a_l", "j_asi_a_r") : ("j_ude_a_l", "j_ude_a_r");
        if (TryGetBoneWorldPosition(skel, skelPos, skelRot, left, out var l) &&
            TryGetBoneWorldPosition(skel, skelPos, skelRot, right, out var r) &&
            (r - l).LengthSquared() > 1e-4f)
            return Vector3.Normalize(r - l);
        return Vector3.Transform(Vector3.UnitX, skelRot);
    }

    // Head-to-foot direction of the garment for a body that has no segment of its own (the waist of a
    // lower garment sits on a bare bone, whose own axes say nothing reliable about the body).
    private Vector3 ResolveGarmentAlong(SkeletonAccess skel, Clone c, Vector3 skelPos, Quaternion skelRot)
    {
        if (TryGetBoneWorldPosition(skel, skelPos, skelRot, "j_kosi", out var waist))
        {
            var sum = Vector3.Zero;
            foreach (var name in c.GearKind is GearKind.Lower or GearKind.Feet ? new[] { "j_asi_b_l", "j_asi_b_r" } : new[] { "j_sebo_c" })
                if (TryGetBoneWorldPosition(skel, skelPos, skelRot, name, out var p)) sum += p - waist;
            if (sum.LengthSquared() > 1e-4f) return Vector3.Normalize(sum);
        }
        return Vector3.Transform(Vector3.UnitY, skelRot);
    }

    // Collapse every rig segment that no longer has the body inside it: the bone it drives (and the
    // bones hanging off that one) lose their front/back depth, and once fully flat the segment's
    // collision box is swapped for a thin one so it can lie flat and stack. Segments still wrapping the
    // body keep their worn volume.
    private void ApplyGarmentFlatten(SkeletonAccess skel, Clone c, GarmentRig rig, Vector3 skelPos, Quaternion skelRot)
    {
        var count = rig.Bodies.Count;
        if (rig.Flatten.Length != count)
        {
            rig.Flatten = new float[count];
            rig.FlattenShapeApplied = new bool[count];
        }

        Span<GarmentFlatten.Segment> bodySegments = stackalloc GarmentFlatten.Segment[count];
        var bodySegmentCount = CollectSourceBodySegments(c, rig, bodySegments);

        var skelRotInv = Quaternion.Inverse(skelRot);
        Span<int> ownerOfBone = skel.BoneCount <= 512 ? stackalloc int[skel.BoneCount] : new int[skel.BoneCount];
        ownerOfBone.Fill(-1);
        Span<Vector3> depthModel = stackalloc Vector3[count];
        Span<float> scale = stackalloc float[count];
        var anyFlat = false;

        for (var b = 0; b < count; b++)
        {
            var rb = rig.Bodies[b];
            scale[b] = 1f;
            if (!TryGetGarmentRigBodyPose(c, rb, out var bodyPos, out var bodyRot, out _, out _))
                continue;

            bodyRot = Quaternion.Normalize(bodyRot);
            if (!rig.FlattenShapeApplied[b] && !(rb.Pinned && !rig.TetherLost))
            {
                var off = GarmentFlatten.IsOffBody(bodyPos, bodySegments[..bodySegmentCount],
                    MathF.Max(rb.HalfExtents.X, rb.HalfExtents.Z));
                rig.Flatten[b] = GarmentFlatten.Advance(rig.Flatten[b], off, frameDt);
                if (rig.Flatten[b] >= 1f)
                {
                    // A box built along a limb/spine segment has its length on Y; one sitting on a bare
                    // bone (the waist of a lower garment) may have its depth on any axis.
                    var depth = rb.DepthAxisLocal;
                    var depthAxis = MathF.Abs(depth.X) > MathF.Abs(depth.Z) ? 0 : 2;
                    if (rb.SegmentHalfLength <= 0f && MathF.Abs(depth.Y) > MathF.Max(MathF.Abs(depth.X), MathF.Abs(depth.Z)))
                        depthAxis = 1;
                    rig.FlattenShapeApplied[b] = TrySetGarmentRigBodyShape(c, rig, rb,
                        GarmentFlatten.CollapsedHalfExtents(rb.HalfExtents, depthAxis));
                    // The top is created without corpse contacts because it is born around the torso. A
                    // segment that has left the body and gone flat can rest on the corpse like cloth.
                    if (rig.FlattenShapeApplied[b] && (c.GearKind == GearKind.Top || c.GearTethered || rig.SlidOff) && c.GearRagdollRig != null)
                        PlayerRagdollController?.SetExternalRigBodyRagdollContact(c.GearRagdollRig, rb.ExternalIndex, true);
                    else if (rig.FlattenShapeApplied[b] && rb.LocalBody.HasValue)
                        gearNoBodyContactHandles.Remove(rb.LocalBody.Value.Value);
                }
            }

            scale[b] = GarmentFlatten.ThicknessScale(rig.Flatten[b]);
            if (scale[b] >= 0.999f || rb.BoneIndex < 0 || rb.BoneIndex >= skel.BoneCount)
            {
                scale[b] = 1f;
                continue;
            }

            depthModel[b] = Vector3.Transform(Vector3.Transform(rb.DepthAxisLocal, bodyRot), skelRotInv);
            ownerOfBone[rb.BoneIndex] = b;
            anyFlat = true;
        }

        if (!anyFlat)
            return;

        // Bones the rig does not drive follow the nearest driven ancestor (parents precede children).
        var boneCount = Math.Min(skel.BoneCount, skel.ParentCount);
        for (var i = 0; i < boneCount; i++)
        {
            var owner = ownerOfBone[i];
            if (owner < 0 && !rig.BoneIndices.Contains(i))
            {
                var parent = skel.HavokSkeleton->ParentIndices[i];
                if (parent >= 0 && parent < i) owner = ownerOfBone[parent];
                ownerOfBone[i] = owner;
            }
            if (owner < 0 || scale[owner] >= 1f)
                continue;

            var rigBone = rig.Bodies[owner].BoneIndex;
            ref var m = ref skel.Pose->ModelPose.Data[i];
            if (i != rigBone)
            {
                ref var root = ref skel.Pose->ModelPose.Data[rigBone];
                var moved = GarmentFlatten.FlattenPoint(
                    new Vector3(m.Translation.X, m.Translation.Y, m.Translation.Z),
                    new Vector3(root.Translation.X, root.Translation.Y, root.Translation.Z),
                    depthModel[owner], scale[owner]);
                m.Translation.X = moved.X; m.Translation.Y = moved.Y; m.Translation.Z = moved.Z;
            }

            var rotation = Quaternion.Normalize(new Quaternion(m.Rotation.X, m.Rotation.Y, m.Rotation.Z, m.Rotation.W));
            switch (GarmentFlatten.NearestLocalAxis(rotation, depthModel[owner]))
            {
                case 0: m.Scale.X *= scale[owner]; break;
                case 1: m.Scale.Y *= scale[owner]; break;
                default: m.Scale.Z *= scale[owner]; break;
            }
        }
    }

    // Where the body's own segments are, for the off-body test: the ragdoll's bone capsules when the rig
    // lives in the ragdoll (its pose is the physical one), otherwise the live source skeleton.
    private int CollectSourceBodySegments(Clone c, GarmentRig rig, Span<GarmentFlatten.Segment> segments)
    {
        var n = 0;
        var ragdoll = PlayerRagdollController;
        if (c.GearRagdollRig != null && ragdoll != null)
        {
            foreach (var rb in rig.Bodies)
            {
                if (n >= segments.Length || !ragdoll.TryGetBoneCapsule(rb.BoneName, out var capsule)) continue;
                var axis = Vector3.Transform(Vector3.UnitY, capsule.Orientation) * capsule.HalfLength;
                segments[n++] = new GarmentFlatten.Segment(capsule.Center - axis, capsule.Center + axis);
            }
            if (n > 0) return n;
        }

        var sourceN = boneService.TryGetSkeleton(FollowedSource(c));
        if (sourceN == null || !TryGetSkeletonWorldTransform(sourceN.Value, out var sourcePos, out var sourceRot)) return 0;
        var source = sourceN.Value;
        var boneCount = Math.Min(source.BoneCount, source.ParentCount);
        foreach (var rb in rig.Bodies)
        {
            if (n >= segments.Length || rb.BoneIndex < 0 || rb.BoneIndex >= boneCount) continue;
            ref var bone = ref source.Pose->ModelPose.Data[rb.BoneIndex];
            var a = ModelToWorld(new Vector3(bone.Translation.X, bone.Translation.Y, bone.Translation.Z), sourcePos, sourceRot);
            var b = a;
            if (rb.SegmentHalfLength > 0f)
            {
                // The garment segment's own axis on the live bone: where this piece sat when worn.
                var rotation = Quaternion.Normalize(sourceRot * new Quaternion(bone.Rotation.X, bone.Rotation.Y, bone.Rotation.Z, bone.Rotation.W));
                var along = Vector3.Transform(Vector3.UnitY, Quaternion.Normalize(rotation * Quaternion.Inverse(rb.BodyToBoneRotation)));
                b = a + along * (rb.SegmentHalfLength * 2f);
            }
            segments[n++] = new GarmentFlatten.Segment(a, b);
        }
        return n;
    }

    private bool TrySetGarmentRigBodyShape(Clone c, GarmentRig rig, GarmentRigBody rb, Vector3 half)
    {
        if (c.GearRagdollRig != null)
            return PlayerRagdollController?.TrySetExternalRigBodyShape(c.GearRagdollRig, rb.ExternalIndex,
                new[] { new RagdollController.ExternalShapePart(half, Vector3.Zero, Quaternion.Identity) }, rb.Mass) == true;

        if (!rb.LocalBody.HasValue || simulation == null)
            return false;

        try
        {
            var box = new Box(half.X * 2f, half.Y * 2f, half.Z * 2f);
            var inertia = box.ComputeInertia(rb.Mass);
            var shape = simulation.Shapes.Add(box);
            simulation.Bodies.SetShape(rb.LocalBody.Value, shape);
            simulation.Bodies.SetLocalInertia(rb.LocalBody.Value, in inertia);
            var flattened = simulation.Bodies.GetBodyReference(rb.LocalBody.Value);
            flattened.Awake = true;
            rig.Shapes.Add(shape); // the replaced shape stays listed too; both are released with the rig
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "GearDrop: failed to flatten a garment rig body");
            return true; // do not retry every frame
        }
    }

    private Quaternion ResolveGarmentRigRootRotation(SkeletonAccess skel, Clone c, GarmentRig rig)
    {
        // A legs model contains vertices influenced by the skeleton/root frame as well as the five
        // explicitly driven waist/thigh/knee bones. If its root stays at the handoff rotation while
        // the waist rigid body tumbles, those two influence groups pull apart into long thin strips.
        // Reconstruct the clone root from the live waist body and the captured waist model rotation.
        // Upper garments retain their established handoff frame.
        if (c.GearKind == GearKind.Lower &&
            TryGetGarmentRigBoneWorldTransform(c, rig, "j_kosi", out _, out var waistWorldRot) &&
            TryCapturedModelRot(skel, c, "j_kosi", out var waistModelRot))
        {
            return Quaternion.Normalize(waistWorldRot * Quaternion.Inverse(waistModelRot));
        }

        var rot = c.GearVisualBindHasLastPose
            ? c.GearVisualBindLastRootRot
            : c.Handoff?.SkeletonRot ?? c.SeveranceWorldRot;
        return Quaternion.Normalize(rot);
    }

    private Vector3 ResolveGarmentRigRootPosition(SkeletonAccess skel, Clone c, GarmentRig rig,
        Vector3 fallback, Quaternion rootRot)
    {
        if (IsPairedGearPiece(c))
        {
            var driveRootName = ResolvePairedGearDriveRoot(c);
            if (driveRootName != null &&
                TryGetGarmentRigBoneWorldPosition(c, rig, driveRootName, out var driveRootWorld) &&
                TryCapturedModelPos(skel, c, driveRootName, out var driveRootModel))
            {
                // Keep the clone root in the same frame in which the bind pose was captured. Using the
                // collider centre directly (the previous implementation) changes that frame by an entire
                // arm/leg length; the driven bone may be correct while the skinned glove/boot renders far
                // away from it. This is the same anchor-backsolve used by the body garment at j_kosi.
                return driveRootWorld - Vector3.Transform(driveRootModel, rootRot);
            }
        }

        if (!IsGarmentKind(c.GearKind) ||
            !TryGetGarmentRigBoneWorldPosition(c, rig, "j_kosi", out var waistWorld))
        {
            return fallback;
        }

        var anchorModel = TryCapturedModelPos(skel, c, "j_kosi", out var waistModel)
            ? waistModel
            : c.LimbRootModelPos;
        return waistWorld - Vector3.Transform(anchorModel, rootRot);
    }

    private bool TryGetGarmentRigBoneWorldPosition(Clone c, GarmentRig rig, string boneName, out Vector3 boneWorldPos)
    {
        return TryGetGarmentRigBoneWorldTransform(c, rig, boneName, out boneWorldPos, out _);
    }

    private bool TryGetGarmentRigBoneWorldTransform(
        Clone c,
        GarmentRig rig,
        string boneName,
        out Vector3 boneWorldPos,
        out Quaternion boneWorldRot)
    {
        boneWorldPos = Vector3.Zero;
        boneWorldRot = Quaternion.Identity;
        foreach (var rb in rig.Bodies)
        {
            if (!string.Equals(rb.BoneName, boneName, StringComparison.Ordinal))
                continue;

            if (!TryGetGarmentRigBodyPose(c, rb, out var bodyPos, out var bodyRot, out _, out _))
                return false;

            bodyRot = Quaternion.Normalize(bodyRot);
            boneWorldPos = bodyPos + Vector3.Transform(rb.BodyToBoneOffsetLocal, bodyRot);
            boneWorldRot = Quaternion.Normalize(bodyRot * rb.BodyToBoneRotation);
            return true;
        }

        return false;
    }

    private bool TryEstimateGarmentRigGroundStats(Clone c, GarmentRig rig,
        out float averageHeight, out float lowestHeight)
    {
        averageHeight = 0f;
        lowestHeight = 0f;
        if (float.IsNegativeInfinity(c.GearGroundY))
            return false;

        var sum = 0f;
        var count = 0;
        var lowest = float.MaxValue;

        foreach (var rb in rig.Bodies)
        {
            if (!TryGetGarmentRigBodyPose(c, rb, out var pos, out var rot, out _, out _))
                continue;

            AccumulateGearBoxGroundStats(pos, Quaternion.Normalize(rot), Quaternion.Identity,
                Vector3.Zero, rb.HalfExtents, c.GearGroundY, ref sum, ref count, ref lowest);
        }

        if (count <= 0 || lowest == float.MaxValue)
            return false;

        averageHeight = sum / count;
        lowestHeight = lowest;
        return true;
    }

    private void DriveGarmentRigBones(SkeletonAccess skel, Clone c, GarmentRig rig,
        Vector3 skelPos, Quaternion skelRot)
    {
        var skelRotInv = Quaternion.Inverse(skelRot);
        var result = new BoneModificationResult(skel.BoneCount);
        for (int i = 0; i < skel.BoneCount; i++)
        {
            ref var m = ref skel.Pose->ModelPose.Data[i];
            result.OriginalPositions[i] = new Vector3(m.Translation.X, m.Translation.Y, m.Translation.Z);
            result.OriginalRotations[i] = Quaternion.Normalize(new Quaternion(m.Rotation.X, m.Rotation.Y, m.Rotation.Z, m.Rotation.W));
        }

        foreach (var rb in rig.Bodies)
        {
            if (rb.BoneIndex < 0 || rb.BoneIndex >= skel.BoneCount)
                continue;

            if (!TryGetGarmentRigBodyPose(c, rb, out var bodyPos, out var bodyRot, out _, out _))
                continue;

            bodyRot = Quaternion.Normalize(bodyRot);
            var boneWorldRot = Quaternion.Normalize(bodyRot * rb.BodyToBoneRotation);
            var boneWorldPos = bodyPos + Vector3.Transform(rb.BodyToBoneOffsetLocal, bodyRot);

            var modelPos = Vector3.Transform(boneWorldPos - skelPos, skelRotInv);
            var modelRot = Quaternion.Normalize(skelRotInv * boneWorldRot);
            boneService.WriteBoneTransform(skel, rb.BoneIndex, modelPos, modelRot, result);
        }

        for (int i = 0; i < skel.BoneCount && i < skel.ParentCount; i++)
        {
            if (rig.BoneIndices.Contains(i))
                continue;

            var parentIdx = skel.HavokSkeleton->ParentIndices[i];
            if (parentIdx < 0 || parentIdx >= skel.BoneCount || !result.HasAccumulated[parentIdx])
                continue;

            var parentDelta = result.AccumulatedDeltas[parentIdx];
            var parentOrigPos = result.OriginalPositions[parentIdx];
            ref var parentModel = ref skel.Pose->ModelPose.Data[parentIdx];
            var parentNewPos = new Vector3(parentModel.Translation.X, parentModel.Translation.Y, parentModel.Translation.Z);

            var relPos = result.OriginalPositions[i] - parentOrigPos;
            relPos = Vector3.Transform(relPos, parentDelta);
            var newPos = parentOrigPos + relPos + (parentNewPos - parentOrigPos);
            var newRot = Quaternion.Normalize(parentDelta * result.OriginalRotations[i]);

            boneService.WriteBoneTransform(skel, i, newPos, newRot, result);
        }
    }

    private Vector3 ResolveGearAnchorModelPos(SkeletonAccess skel, Clone c)
    {
        // A paired hand/foot clone already has a side-specific attach bone. Preserve that anchor instead
        // of averaging left and right, which would pull both independent pieces back to the body centre.
        if (IsPairedGearPiece(c))
        {
            ref var side = ref skel.Pose->ModelPose.Data[c.LimbIndex];
            return new Vector3(side.Translation.X, side.Translation.Y, side.Translation.Z);
        }

        // Some equipment slots are paired meshes. Anchoring them to the waist makes the rigid body feel
        // torso-bound; use a virtual center from the bones that actually carry the visible slot.
        if (c.GearKind == GearKind.Hands &&
            TryAverageModelBonePositions(skel, out var hands, "j_te_l", "j_te_r"))
            return hands;

        if (c.GearKind == GearKind.Lower &&
            TryAverageModelBonePositions(skel, out var legs,
                "j_asi_a_l", "j_asi_a_r",
                "j_asi_b_l", "j_asi_b_r",
                "j_asi_c_l", "j_asi_c_r"))
            return legs;

        if (c.GearKind == GearKind.Feet)
        {
            if (TryAverageModelBonePositions(skel, out var toes, "j_asi_e_l", "j_asi_e_r"))
                return toes;
            if (TryAverageModelBonePositions(skel, out var feet, "j_asi_d_l", "j_asi_d_r"))
                return feet;
        }

        ref var lm = ref skel.Pose->ModelPose.Data[c.LimbIndex];
        return new Vector3(lm.Translation.X, lm.Translation.Y, lm.Translation.Z);
    }

    private bool TryAverageModelBonePositions(SkeletonAccess skel, out Vector3 average, params string[] boneNames)
    {
        average = Vector3.Zero;
        var count = 0;
        foreach (var boneName in boneNames)
        {
            var idx = boneService.ResolveBoneIndex(skel, boneName);
            if (idx < 0 || idx >= skel.BoneCount) continue;
            ref var bm = ref skel.Pose->ModelPose.Data[idx];
            average += new Vector3(bm.Translation.X, bm.Translation.Y, bm.Translation.Z);
            count++;
        }

        if (count <= 0) return false;
        average /= count;
        return true;
    }

    private static Quaternion ResolveGearInitialRotation(Clone c, Quaternion skeletonRotation)
        => c.GearKind is GearKind.Hands or GearKind.Lower or GearKind.Feet || (c.GearKind == GearKind.Top && c.GearVisualBindStarted)
            ? skeletonRotation
            : c.SeveranceWorldRot;

    // Which dropped pieces flatten like cloth once they settle. Body/Legs/Hands/Feet normally ride an
    // equipment rig and skip deflate entirely (ShouldSkipGarmentDeflate); this only decides the hat and
    // the single-body fallback when a rig cannot be built. Small rigid pieces (trinkets) keep their shape.
    private static bool IsDeflatableGear(Clone c)
        => c.GearKind is GearKind.Hat or GearKind.Top or GearKind.Lower or GearKind.Feet;

    private static bool IsPairedGearPiece(Clone c)
        => !string.IsNullOrEmpty(c.GearHiddenOppositeRootBone) && IsPairedKind(c.GearKind);

    private void IsolatePairedGearPiece(SkeletonAccess skel, Clone c)
    {
        if (!IsPairedGearPiece(c) || c.GearHiddenOppositeRootIndex < 0)
            return;

        HideBoneSubtree(skel, c.GearHiddenOppositeRootIndex);
    }

    private static void HideBoneSubtree(SkeletonAccess skel, int rootIndex)
    {
        var count = Math.Min(skel.BoneCount, skel.ParentCount);
        if (rootIndex < 0 || rootIndex >= count)
            return;

        // Hands/feet share one RenderModel, but their two sides do not share limb bones. Collapse and shrink
        // only the unwanted side. Collapsing every other bone (the old limb-isolation path) corrupts
        // vertices blended to the visible side's parents and visibly stretches gloves and boots.
        ref var hiddenRoot = ref skel.Pose->ModelPose.Data[rootIndex];
        var collapseX = hiddenRoot.Translation.X;
        var collapseY = hiddenRoot.Translation.Y;
        var collapseZ = hiddenRoot.Translation.Z;
        for (var i = 0; i < count; i++)
        {
            if (!IsDescendantOrSelf(skel, i, rootIndex))
                continue;

            ref var m = ref skel.Pose->ModelPose.Data[i];
            // Collapse at the unwanted limb's own root. Sending it to -1000 stretches any blended
            // vertices across kilometres in model space and can poison the rendered bounds.
            m.Translation.X = collapseX;
            m.Translation.Y = collapseY;
            m.Translation.Z = collapseZ;
            m.Scale.X = 0.0001f;
            m.Scale.Y = 0.0001f;
            m.Scale.Z = 0.0001f;
        }
    }

    private static bool IsGarmentHandoffGear(Clone c)
        => IsGarmentKind(c.GearKind);

    // Gloves/boots use the same host-ragdoll/local-rig lifecycle and bone drive as top/lower garments: per side a
    // forearm+hand (shin+foot) rig carries the piece, and its mesh is cloth (ReadGarmentConstraints, DriveCloth).
    private bool UseEquipmentRig(Clone c)
        => IsGarmentHandoffGear(c) || IsPairedGearPiece(c);

    // Body/legs garments never do the visual "deflate" squash: an articulated rig settles them, and even
    // the single-body fallback (rig couldn't build) should just rest, not squash. Pieces on a rig skip it
    // too; the hat and rig-less fallbacks keep deflate.
    private bool ShouldSkipGarmentDeflate(Clone c)
        => c.GearGarmentRig != null || IsGarmentHandoffGear(c);

    // Before it is released the garment sits exactly where it was worn (the live body pose). A piece that
    // will hang on the body waits there until the body has come to rest, then its free part is pulled off
    // while the held parts ride the body. With nothing ticked it starts without that wait.
    private bool TryUpdateGarmentVisualBind(SkeletonAccess skel, Clone c)
    {
        if (!IsGarmentHandoffGear(c))
            return false;

        if (!c.GearVisualBindStarted)
        {
            c.GearVisualBindStarted = true;
            c.GearBindElapsedFrames = 0;
            c.GearBindRestFrames = 0;
            c.GearHandoffHasPrevAnchor = false;
            c.GearVisualBindHasLastPose = false;
        }

        if (!ApplyGarmentBindPose(skel, c))
            return false; // source skeleton gone -> arm now
        if (!c.GearTethered)
            return false;

        // Release on an event (the body settled), not a timer.
        c.GearBindElapsedFrames += substepsThisFrame;
        var resting = c.GearHandoffReleaseVelocity.Length() < ClothHoldRestSpeed;
        c.GearBindRestFrames = resting
            ? Math.Min(c.GearBindRestFrames + substepsThisFrame, 3600)
            : Math.Max(0, c.GearBindRestFrames - 2 * substepsThisFrame);

        return !ShouldReleaseGarmentBind(c);
    }

    private bool ApplyGarmentBindPose(SkeletonAccess skel, Clone c)
    {
        if (!TryResolveGarmentVisualBindPose(skel, c, out var rootPos, out var rootRot,
                out var releaseVelocity, out var releaseAngularVelocity, out var liveMirrorRoot))
            return false;

        if (liveMirrorRoot && !TryApplyLiveGarmentBindPose(skel, c))
            return false;

        SetCloneBaseTransform(c, rootPos, rootRot);
        c.GearVisualBindLastRootPos = rootPos;
        c.GearVisualBindLastRootRot = rootRot;
        c.GearVisualBindHasLastPose = true;
        c.GearHandoffReleaseVelocity = releaseVelocity;
        c.GearHandoffReleaseAngularVelocity = releaseAngularVelocity;
        c.GearHandoffHasReleaseVelocity = true;
        return true;
    }

    private bool ShouldReleaseGarmentBind(Clone c)
    {
        if (c.GearBindElapsedFrames < ClothHoldMinFrames)
            return false;

        // Sliding off, or with nothing ticked, it does not wait for the body to come to rest.
        return c.GearSlideOff || c.GearNothingTicked || c.GearBindElapsedFrames >= ClothHoldNaturalCapFrames ||
               c.GearBindRestFrames >= ClothHoldRestDwellFrames;
    }

    private const int ClothHoldRestDwellFrames = 24;   // Natural: ~0.4s of rest before release
    private const int ClothHoldNaturalCapFrames = 600; // Natural: release after 10s regardless

    private void ApplyLastGarmentVisualBindPose(Clone c)
    {
        if (c.GearVisualBindHasLastPose)
            SetCloneBaseTransform(c, c.GearVisualBindLastRootPos, c.GearVisualBindLastRootRot);
    }

    private bool TryApplyLiveGarmentBindPose(SkeletonAccess skel, Clone c)
    {
        if (!IsGarmentHandoffGear(c))
            return false;

        var sourceSkelN = boneService.TryGetSkeleton(FollowedSource(c));
        if (sourceSkelN == null)
            return false;

        var sourceSkel = sourceSkelN.Value;
        if (sourceSkel.BoneCount != skel.BoneCount ||
            sourceSkel.ParentCount != skel.ParentCount ||
            ComputeSkeletonSignature(sourceSkel) != ComputeSkeletonSignature(skel))
        {
            return false;
        }

        var count = Math.Min(sourceSkel.BoneCount, skel.BoneCount);
        for (var i = 0; i < count; i++)
        {
            ref var src = ref sourceSkel.Pose->ModelPose.Data[i];
            ref var dst = ref skel.Pose->ModelPose.Data[i];
            dst.Translation.X = src.Translation.X;
            dst.Translation.Y = src.Translation.Y;
            dst.Translation.Z = src.Translation.Z;
            dst.Rotation.X = src.Rotation.X;
            dst.Rotation.Y = src.Rotation.Y;
            dst.Rotation.Z = src.Rotation.Z;
            dst.Rotation.W = src.Rotation.W;
            dst.Scale.X = src.Scale.X;
            dst.Scale.Y = src.Scale.Y;
            dst.Scale.Z = src.Scale.Z;
        }

        return true;
    }

    private bool TryResolveGarmentVisualBindPose(SkeletonAccess skel, Clone c,
        out Vector3 rootPos, out Quaternion rootRot, out Vector3 releaseVelocity,
        out Vector3 releaseAngularVelocity, out bool liveMirrorRoot)
    {
        rootPos = Vector3.Zero;
        rootRot = Quaternion.Identity;
        releaseVelocity = Vector3.Zero;
        releaseAngularVelocity = Vector3.Zero;
        liveMirrorRoot = false;

        var bones = c.GearKind == GearKind.Top ? BodyGearVisualBindBones : LegsGearHandoffBones;
        var sourceRootPos = Vector3.Zero;
        var sourceRootRot = Quaternion.Identity;
        var anchorWorld = Vector3.Zero;

        var followed = FollowedSource(c);
        var sourceSkelN = boneService.TryGetSkeleton(followed);
        if (sourceSkelN != null)
        {
            var sourceSkel = sourceSkelN.Value;
            liveMirrorRoot = sourceSkel.BoneCount == skel.BoneCount &&
                             sourceSkel.ParentCount == skel.ParentCount &&
                             ComputeSkeletonSignature(sourceSkel) == ComputeSkeletonSignature(skel) &&
                             TryGetSkeletonWorldTransform(sourceSkel, out sourceRootPos, out sourceRootRot) &&
                             TryAverageBoneWorldPos(sourceSkel, sourceRootPos, sourceRootRot, out anchorWorld, bones);

            if (liveMirrorRoot)
            {
                rootRot = sourceRootRot;
            }
            else if (!TryAverageSourceBoneWorldPositions(followed, bones, out anchorWorld))
            {
                return false;
            }
        }
        else if (!TryAverageSourceBoneWorldPositions(followed, bones, out anchorWorld))
        {
            return false;
        }

        if (!liveMirrorRoot && !TryResolveGarmentVisualBindRotation(c, out rootRot))
            rootRot = c.Handoff?.SkeletonRot ?? Quaternion.Identity;

        // Velocity from the anchor: the true body motion, for the settle test and the release seed.
        var dt = frameDt;
        if (c.GearHandoffHasPrevAnchor)
        {
            releaseVelocity = ClampVectorLength((anchorWorld - c.GearHandoffPrevAnchorWorld) / dt, 5f);
            // A large frame-to-frame root swing here is the garment-frame front/back sign flip snapping,
            // not a real spin; differencing it would seed a bogus ~20 rad/s release. Carry the prior
            // (smooth) angular estimate across such a discontinuity.
            releaseAngularVelocity =
                QuatAngle(c.GearHandoffPrevAnchorRot, rootRot) > 1.2f && c.GearHandoffHasReleaseVelocity
                    ? c.GearHandoffReleaseAngularVelocity
                    : ClampVectorLength(AngularVelocityFromQuats(c.GearHandoffPrevAnchorRot, rootRot, dt), 20f);
        }
        else
        {
            var seed = ResolveBodySeedVelocity(c, c.LimbRootBone);
            if (seed.HasValue)
            {
                releaseVelocity = ClampVectorLength(seed.Value.Linear, 5f);
                releaseAngularVelocity = ClampVectorLength(seed.Value.Angular, 20f);
            }
        }

        c.GearHandoffPrevAnchorWorld = anchorWorld;
        c.GearHandoffPrevAnchorRot = rootRot;
        c.GearHandoffHasPrevAnchor = true;

        if (liveMirrorRoot)
        {
            // The clone's ModelPose was copied from the live source just before this call. Keep the same
            // skeleton root transform.
            rootPos = sourceRootPos;
        }
        else
        {
            var anchorModel = TryAverageModelBonePositions(skel, out var modelAnchor, bones)
                ? modelAnchor
                : ResolveGearAnchorModelPos(skel, c);
            rootPos = anchorWorld - Vector3.Transform(anchorModel, rootRot);
        }
        return true;
    }

    private static int FindBoneIndexByName(SkeletonAccess skel, string boneName)
    {
        var count = Math.Min(skel.BoneCount, skel.ParentCount);
        for (var i = 0; i < count; i++)
        {
            var name = skel.HavokSkeleton->Bones[i].Name.String;
            if (string.Equals(name, boneName, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    private Vector3 HoldSlideAxis(SkeletonAccess source, Vector3 pos, Quaternion rot, GearKind kind, string bone)
    {
        var slot = GearCoverage.GarmentCode(kind);
        var bit = GarmentTether.HoldBit(FfxivHumanoidProfile.Profile, slot, bone);
        var (from, to) = (slot, bit) switch
        {
            (1, GarmentTether.TopLeftUpperArm) => ("j_ude_a_l", "j_ude_b_l"),
            (1, GarmentTether.TopRightUpperArm) => ("j_ude_a_r", "j_ude_b_r"),
            (1, GarmentTether.TopLeftForearm) => ("j_ude_b_l", "j_te_l"),
            (1, GarmentTether.TopRightForearm) => ("j_ude_b_r", "j_te_r"),
            (3, GarmentTether.LowerLeftThigh) => ("j_asi_a_l", "j_asi_b_l"),
            (3, GarmentTether.LowerRightThigh) => ("j_asi_a_r", "j_asi_b_r"),
            (3, GarmentTether.LowerLeftShin) => ("j_asi_b_l", "j_asi_c_l"),
            (3, GarmentTether.LowerRightShin) => ("j_asi_b_r", "j_asi_c_r"),
            _ => ("j_sebo_c", "j_kosi")
        };
        return TryBoneDelta(source, pos, rot, from, to, out var delta) ? delta : Vector3.Zero;
    }

    private Vector3 ResolveGarmentSlipDirection(SkeletonAccess skel, Vector3 skelPos, Quaternion skelRot, GearKind kind)
    {
        Vector3 axis;
        if (kind == GearKind.Lower)
        {
            if (TryPelvisUpAxis(skel, skelPos, skelRot, out axis) ||
                TryBoneDelta(skel, skelPos, skelRot, "j_asi_b_l", "j_asi_a_l", out axis) ||
                TryBoneDelta(skel, skelPos, skelRot, "j_asi_b_r", "j_asi_a_r", out axis))
            {
                return NormalizeOrFallback(-axis, -Vector3.UnitY);
            }
        }
        else if (kind == GearKind.Top)
        {
            if (TryBoneDelta(skel, skelPos, skelRot, "j_kosi", "j_sebo_c", out axis) ||
                TryBoneDelta(skel, skelPos, skelRot, "j_kosi", "j_sebo_b", out axis) ||
                TryBoneDelta(skel, skelPos, skelRot, "j_kosi", "j_sebo_a", out axis))
            {
                return NormalizeOrFallback(-axis, -Vector3.UnitY);
            }
        }

        return -Vector3.UnitY;
    }

    private bool TryResolveGarmentVisualBindRotation(Clone c, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        var followed = FollowedSource(c);
        if (TryBuildSourceGarmentFrame(followed, c.GearKind == GearKind.Lower, out rotation))
            return true;

        var primary = c.GearKind == GearKind.Top ? "j_sebo_b" : "j_kosi";
        if (TryGetSourceBoneWorldRotation(followed, primary, out rotation))
            return true;

        return c.GearKind == GearKind.Top &&
               TryGetSourceBoneWorldRotation(followed, "j_kosi", out rotation);
    }

    private bool TryBuildSourceGarmentFrame(nint sourceAddress, bool legs, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null)
            return false;

        var skel = skelN.Value;
        if (!TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot))
            return false;

        var referenceBone = legs ? "j_kosi" : "j_sebo_b";
        if (!TryGetBoneWorldRotation(skel, skelRot, referenceBone, out var referenceRot) &&
            !TryGetBoneWorldRotation(skel, skelRot, "j_kosi", out referenceRot))
            referenceRot = skelRot;

        // Legs: orient by the PELVIS (knee-centre -> hip-centre), NOT the torso. The old waist->spine "up"
        // tracked the torso, which bends at the waist independently of the hips and during ragdoll
        // tilts/flips — swinging the whole pants ~0.5m off the hips (out of the body, up toward the chest).
        // The pelvis stays rigid with the legs the pants are skinned to. Body keeps the spine "up".
        Vector3 up;
        var upOk = legs
            ? TryPelvisUpAxis(skel, skelPos, skelRot, out up)
            : TryBoneDelta(skel, skelPos, skelRot, "j_kosi", "j_sebo_c", out up);
        if (!upOk && legs)
            upOk = TryBoneDelta(skel, skelPos, skelRot, "j_asi_b_l", "j_asi_a_l", out up); // one-leg knee->hip fallback
        if (!upOk)
            upOk = TryBoneDelta(skel, skelPos, skelRot, "j_kosi", "j_sebo_a", out up);
        if (!upOk)
            up = Vector3.Transform(Vector3.UnitY, referenceRot);

        var rightOk = legs
            ? TryBoneDelta(skel, skelPos, skelRot, "j_asi_a_l", "j_asi_a_r", out var right)
            : TryBoneDelta(skel, skelPos, skelRot, "j_sako_l", "j_sako_r", out right);
        if (!rightOk && !legs)
            rightOk = TryBoneDelta(skel, skelPos, skelRot, "j_ude_a_l", "j_ude_a_r", out right);
        if (!rightOk)
            rightOk = TryBoneDelta(skel, skelPos, skelRot, "j_asi_a_l", "j_asi_a_r", out right);
        if (!rightOk)
            right = Vector3.Transform(Vector3.UnitX, referenceRot);

        // Skeleton-root forward is the reliable front anchor: the root transform is
        // yaw-only (never tumbles in death), whereas individual bone local axes are
        // ~90 deg off the model convention. Used to resolve the 180 deg front/back
        // ambiguity in the cross-product frame below.
        var frontHint = Vector3.Transform(Vector3.UnitZ, skelRot);
        return TryCreateGarmentFrameRotation(up, right, referenceRot, frontHint, out rotation);
    }

    // Pelvis "up" for the legs garment frame: knee-centre -> hip-centre, averaged over both legs. Follows
    // how the HIPS are tilted (the pelvis stays rigid) instead of the torso, which bends at the waist.
    private bool TryPelvisUpAxis(SkeletonAccess skel, Vector3 skelPos, Quaternion skelRot, out Vector3 up)
    {
        up = Vector3.Zero;
        if (!TryAverageBoneWorldPos(skel, skelPos, skelRot, out var hip, "j_asi_a_l", "j_asi_a_r") ||
            !TryAverageBoneWorldPos(skel, skelPos, skelRot, out var knee, "j_asi_b_l", "j_asi_b_r"))
            return false;
        up = hip - knee;
        return up.LengthSquared() > 1e-6f;
    }

    private bool TryAverageBoneWorldPos(SkeletonAccess skel, Vector3 skelPos, Quaternion skelRot,
        out Vector3 average, params string[] boneNames)
    {
        average = Vector3.Zero;
        var count = 0;
        foreach (var name in boneNames)
        {
            if (!TryGetBoneWorldPosition(skel, skelPos, skelRot, name, out var p)) continue;
            average += p;
            count++;
        }

        if (count <= 0) return false;
        average /= count;
        return true;
    }

    private bool TryBoneDelta(SkeletonAccess skel, Vector3 skelPos, Quaternion skelRot,
        string fromBone, string toBone, out Vector3 delta)
    {
        delta = Vector3.Zero;
        if (!TryGetBoneWorldPosition(skel, skelPos, skelRot, fromBone, out var from) ||
            !TryGetBoneWorldPosition(skel, skelPos, skelRot, toBone, out var to))
            return false;

        delta = to - from;
        return delta.LengthSquared() > 1e-6f;
    }

    private bool TryGetBoneWorldPosition(SkeletonAccess skel, Vector3 skelPos, Quaternion skelRot,
        string boneName, out Vector3 position)
    {
        position = Vector3.Zero;
        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0 || idx >= skel.BoneCount)
            return false;

        ref var m = ref skel.Pose->ModelPose.Data[idx];
        var modelPos = new Vector3(m.Translation.X, m.Translation.Y, m.Translation.Z);
        position = ModelToWorld(modelPos, skelPos, skelRot);
        return true;
    }

    private bool TryGetBoneWorldRotation(SkeletonAccess skel, Quaternion skelRot,
        string boneName, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0 || idx >= skel.BoneCount)
            return false;

        ref var m = ref skel.Pose->ModelPose.Data[idx];
        var modelRot = Quaternion.Normalize(new Quaternion(m.Rotation.X, m.Rotation.Y, m.Rotation.Z, m.Rotation.W));
        rotation = Quaternion.Normalize(skelRot * modelRot);
        return true;
    }

    private static bool TryCreateGarmentFrameRotation(Vector3 upCandidate, Vector3 rightCandidate,
        Quaternion referenceRot, Vector3 frontHint, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        if (upCandidate.LengthSquared() < 1e-6f || rightCandidate.LengthSquared() < 1e-6f)
            return false;

        var refUp = Vector3.Transform(Vector3.UnitY, referenceRot);
        var refRight = Vector3.Transform(Vector3.UnitX, referenceRot);
        var refForward = Vector3.Transform(Vector3.UnitZ, referenceRot);

        var y = NormalizeOrFallback(upCandidate, refUp);

        var x = ProjectOntoPlane(rightCandidate, y);
        if (x.LengthSquared() < 1e-6f)
            x = ProjectOntoPlane(refRight, y);
        x = NormalizeOrFallback(x, refRight);

        var z = NormalizeOrFallback(Vector3.Cross(x, y), refForward);

        // The l/r bone-delta that seeds x can be antiparallel to the model's own +X
        // (FFXIV bone naming polarity), which rotates the whole frame 180 deg about
        // up -- garment front ends up on the back. Resolve against the skeleton root's
        // forward (a reliable, yaw-only anchor); flipping x and z keeps up untouched,
        // so the death-pose lean is preserved.
        if (frontHint.LengthSquared() > 1e-6f && Vector3.Dot(z, frontHint) < 0f)
        {
            x = -x;
            z = -z;
        }

        x = NormalizeOrFallback(Vector3.Cross(y, z), x);

        var m = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f, 0f, 0f, 1f);
        rotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        return true;
    }

    private void ApplyGarmentHandoffDrag(Clone c, Vector3 bodyPos, Vector3 linearVelocity)
    {
        if (!IsGarmentHandoffGear(c) || c.GearArmedFrames > GearGarmentHandoffFrames)
            return;

        if (!float.IsNegativeInfinity(c.GearGroundY) &&
            c.GearArmedFrames > 8 &&
            bodyPos.Y < c.GearGroundY + GearGarmentHandoffGroundReleaseHeight)
            return;

        if (!TryResolveGarmentHandoffTarget(c, out var targetPos, out var targetVelocity))
            return;

        var toTarget = targetPos - bodyPos;
        var distance = toTarget.Length();
        if (!float.IsFinite(distance) || distance > GearGarmentHandoffReleaseDistance)
            return;

        var t = Math.Clamp(c.GearArmedFrames / (float)GearGarmentHandoffFrames, 0f, 1f);
        var strength = (1f - t) * (1f - t);
        if (strength <= 0.01f)
            return;

        var followVelocity = ClampVectorLength(toTarget * GearGarmentHandoffSpring, GearGarmentHandoffMaxFollowSpeed);
        var desiredVelocity = targetVelocity + followVelocity;
        var velocityDelta = ClampVectorLength((desiredVelocity - linearVelocity) * (0.18f * strength),
            GearGarmentHandoffMaxVelocityDelta * strength);

        if (velocityDelta.LengthSquared() > 1e-8f)
            ApplyGearVelocityDelta(c, velocityDelta);

        var horizontalScale = 1f - 0.10f * strength;
        var angularScale = 1f - 0.30f * strength;
        DampenGearBodyVelocity(c, horizontalScale, 1f, angularScale);
    }

    private bool TryResolveGarmentHandoffTarget(Clone c, out Vector3 targetPos, out Vector3 targetVelocity)
    {
        targetPos = Vector3.Zero;
        targetVelocity = Vector3.Zero;

        var bones = c.GearKind == GearKind.Top ? BodyGearHandoffBones : LegsGearHandoffBones;
        if (!TryAverageSourceBoneWorldPositions(FollowedSource(c), bones, out targetPos))
            return false;

        var slip = (c.GearKind == GearKind.Top ? GearBodyHandoffSlip : GearLegsHandoffSlip) *
                   Math.Clamp(c.GearArmedFrames / (float)GearGarmentHandoffFrames, 0f, 1f);
        targetPos.Y -= slip;

        var dt = frameDt;
        if (c.GearHandoffHasPrevAnchor)
        {
            targetVelocity = ClampVectorLength((targetPos - c.GearHandoffPrevAnchorWorld) / dt, 4f);
        }
        else
        {
            var seed = ResolveGearBodySeedVelocity(c);
            if (seed.HasValue)
                targetVelocity = ClampVectorLength(seed.Value.Linear, 4f);
        }

        c.GearHandoffPrevAnchorWorld = targetPos;
        c.GearHandoffHasPrevAnchor = true;
        return true;
    }

    private bool TryAverageSourceBoneWorldPositions(nint sourceAddress, IReadOnlyList<string> boneNames,
        out Vector3 average)
    {
        average = Vector3.Zero;
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null)
            return false;

        var skel = skelN.Value;
        if (!TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot))
            return false;

        var count = 0;
        foreach (var boneName in boneNames)
        {
            var idx = boneService.ResolveBoneIndex(skel, boneName);
            if (idx < 0 || idx >= skel.BoneCount)
                continue;

            ref var m = ref skel.Pose->ModelPose.Data[idx];
            var modelPos = new Vector3(m.Translation.X, m.Translation.Y, m.Translation.Z);
            average += ModelToWorld(modelPos, skelPos, skelRot);
            count++;
        }

        if (count <= 0)
            return false;

        average /= count;
        return true;
    }

    private bool TryGetSourceBoneWorldRotation(nint sourceAddress, string boneName, out Quaternion rotation)
    {
        rotation = Quaternion.Identity;
        var skelN = boneService.TryGetSkeleton(sourceAddress);
        if (skelN == null)
            return false;

        var skel = skelN.Value;
        if (!TryGetSkeletonWorldTransform(skel, out _, out var skelRot))
            return false;

        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0 || idx >= skel.BoneCount)
            return false;

        ref var m = ref skel.Pose->ModelPose.Data[idx];
        var modelRot = Quaternion.Normalize(new Quaternion(m.Rotation.X, m.Rotation.Y, m.Rotation.Z, m.Rotation.W));
        rotation = Quaternion.Normalize(skelRot * modelRot);
        return true;
    }

    private void ApplyGearVelocityDelta(Clone c, Vector3 velocityDelta)
    {
        if (c.GearRagdollRig != null)
        {
            PlayerRagdollController?.TryApplyExternalRigVelocityDelta(c.GearRagdollRig, velocityDelta);
            return;
        }

        if (c.GearGarmentRig != null && c.GearGarmentRig.IsLocal)
        {
            if (simulation != null)
                foreach (var rb in c.GearGarmentRig.Bodies)
                    if (rb.LocalBody.HasValue)
                    {
                        var b = simulation.Bodies.GetBodyReference(rb.LocalBody.Value);
                        b.Velocity.Linear += velocityDelta;
                        b.Awake = true;
                    }
            return;
        }

        if (c.GearRagdollBody != null)
        {
            PlayerRagdollController?.TryApplyExternalVelocityDelta(c.GearRagdollBody, velocityDelta);
            return;
        }

        if (simulation == null || c.Body == null)
            return;

        var body = simulation.Bodies.GetBodyReference(c.Body.Value);
        body.Velocity.Linear += velocityDelta;
        body.Awake = true;
    }

    private (Vector3 Linear, Vector3 Angular)? ResolveGearBodySeedVelocity(Clone c)
    {
        if (c.GearHandoffHasReleaseVelocity)
            return (c.GearHandoffReleaseVelocity, c.GearHandoffReleaseAngularVelocity);

        return ResolveBodySeedVelocity(c, c.LimbRootBone);
    }

    private void SeedGearBodyVelocity(BodyHandle handle, Clone c)
    {
        if (simulation == null)
            return;

        var seed = ResolveGearBodySeedVelocity(c);
        if (!seed.HasValue)
            return;

        var body = simulation.Bodies.GetBodyReference(handle);
        body.Velocity.Linear = seed.Value.Linear;
        body.Velocity.Angular = seed.Value.Angular;
    }

    private void UpdateGearSettleProgress(Clone c, Vector3 linearVelocity, Vector3 angularVelocity)
    {
        c.GearArmedFrames += substepsThisFrame;
        var nearRest = linearVelocity.LengthSquared() < 0.28f && angularVelocity.LengthSquared() < 5.0f;
        c.GearRestFrames = nearRest
            ? Math.Min(c.GearRestFrames + substepsThisFrame, 30)
            : Math.Max(0, c.GearRestFrames - 2 * substepsThisFrame);
    }

    private void UpdateGearDeflateProgress(Clone c, bool hasGroundStats, float averageHeight, float lowestHeight)
    {
        if (ShouldSkipGarmentDeflate(c))
            return;

        if (!IsDeflatableGear(c))
            return;

        // Deflate only once the piece is resting NEAR the ground (was also firing on any low-velocity
        // frame, e.g. the apex of a launch arc, so a hat could visibly deflate mid-air). Keep a long hard
        // fallback so a piece that never settles still eventually collapses.
        var nearGroundSimple = IsGearNearGroundContact(c, hasGroundStats, averageHeight, lowestHeight);
        if ((c.GearRestFrames >= 8 && nearGroundSimple) || c.GearArmedFrames >= 120)
            c.GearDeflateFrames = Math.Min(c.GearDeflateFrames + substepsThisFrame, 60);
    }

    private static bool IsGearNearGroundContact(Clone c, bool hasGroundStats, float averageHeight, float lowestHeight)
    {
        if (!hasGroundStats)
            return false;

        var clearance = ResolveGearGroundClearance(c);
        return lowestHeight <= clearance + 0.055f || averageHeight <= clearance + 0.11f;
    }

    private Vector3 ResolveGearVisualSquashFactor(Clone c)
    {
        if (ShouldSkipGarmentDeflate(c))
            return Vector3.One;

        if (!IsDeflatableGear(c) || c.GearDeflateFrames <= 0)
            return Vector3.One;

        var t = Math.Clamp(c.GearDeflateFrames / 60f, 0f, 1f);
        var strength = t * t * (3f - 2f * t);
        if (strength <= 0f) return Vector3.One;

        var target = ApplyGravitySquashAxis(c, ResolveGearFinalSquashFactor(c));

        return Vector3.Lerp(Vector3.One, target, strength);
    }

    // Slots whose deflate "flatten" component follows gravity. Hats/accessories are symmetric enough
    // that this is a pure axis remap; body and pants opt in because an authored local crush axis can
    // leave the garment standing upright after it comes to rest on its side/end.
    private static readonly HashSet<GearKind> GravitySquashAxisSlots = new()
    {
        GearKind.Hat, GearKind.Top, GearKind.Lower,
        GearKind.Earrings, GearKind.Necklace, GearKind.Bracelets, GearKind.Ring,
    };

    // Lock (once, at deflate onset) which LOCAL axis the crush follows so a piece lying on its side
    // flattens toward the ground instead of always along local-Y. An upright piece resolves to Y and is
    // therefore unchanged.
    private void LockGearSquashAxisIfNeeded(Clone c, Quaternion renderRot)
    {
        if (c.GearSquashAxis >= 0 || c.GearDeflateFrames <= 0) return;
        if (!GravitySquashAxisSlots.Contains(c.GearKind)) return;
        var up = Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(renderRot)); // world-up in local frame
        var ax = MathF.Abs(up.X);
        var ay = MathF.Abs(up.Y);
        var az = MathF.Abs(up.Z);
        c.GearSquashAxis = ax >= ay && ax >= az ? 0 : (az >= ax && az >= ay ? 2 : 1);
    }

    // Re-point the crush component onto the locked gravity axis. No-op until the axis is locked, and for
    // slots where the authored axis is still preferred.
    private Vector3 ApplyGravitySquashAxis(Clone c, Vector3 factor)
    {
        if (c.GearSquashAxis < 0 || !GravitySquashAxisSlots.Contains(c.GearKind))
            return factor;
        var flat = MathF.Min(factor.X, MathF.Min(factor.Y, factor.Z));
        var spread = MathF.Max(factor.X, MathF.Max(factor.Y, factor.Z));
        return c.GearSquashAxis switch
        {
            0 => new Vector3(flat, spread, spread),
            2 => new Vector3(spread, spread, flat),
            _ => new Vector3(spread, flat, spread),
        };
    }

    private static float QuatAngle(Quaternion a, Quaternion b)
    {
        var d = Math.Clamp(MathF.Abs(Quaternion.Dot(a, b)), 0f, 1f);
        return 2f * MathF.Acos(d);
    }

    // The physics terrain patch (a mesh) tracks slopes, but the VISUAL ground height GearGroundY is a
    // single scalar sampled once at spawn. A piece that slides along a slope would otherwise clamp against
    // a stale height (float above / sink into the terrain). Re-sample under the body once it has slid far
    // enough, easing toward the new height so the clamp never pops. Only accept a hit at or below the body
    // so an overhang above it can't yank the ground up.
    private void MaybeResampleGearGround(Clone c, Vector3 bodyPos)
    {
        if (float.IsNegativeInfinity(c.GearGroundY)) return;
        if (!c.GearGroundHasSample)
        {
            c.GearGroundSampleX = bodyPos.X;
            c.GearGroundSampleZ = bodyPos.Z;
            c.GearGroundHasSample = true;
            return;
        }

        var dx = bodyPos.X - c.GearGroundSampleX;
        var dz = bodyPos.Z - c.GearGroundSampleZ;
        if (dx * dx + dz * dz < 0.25f * 0.25f) return;
        c.GearGroundSampleX = bodyPos.X;
        c.GearGroundSampleZ = bodyPos.Z;
        if (GroundQuery.Raycast(
                new Vector3(bodyPos.X, bodyPos.Y + 5f, bodyPos.Z), new Vector3(0, -1, 0), out var hit, 80f)
            && hit.Point.Y <= bodyPos.Y + 0.05f)
            c.GearGroundY += (hit.Point.Y - c.GearGroundY) * 0.5f;
    }

    private bool TryApplyGearCollapsedPhysicsShape(Clone c)
    {
        if (c.GearCollapsedPhysicsApplied ||
            ShouldSkipGarmentDeflate(c) ||
            c.GearKind == GearKind.Top ||
            !IsDeflatableGear(c) ||
            c.GearDeflateFrames < GearPhysicsCollapseFrame ||
            c.GearShapeParts == null ||
            c.GearShapeParts.Length == 0)
            return false;

        var factor = ApplyGravitySquashAxis(c, ResolveGearFinalSquashFactor(c));
        if (factor == Vector3.One)
        {
            c.GearCollapsedPhysicsApplied = true;
            return false;
        }

        var parts = ScaleGearShapeParts(c.GearShapeParts, factor);
        var success = false;

        if (c.GearRagdollBody != null)
        {
            var externalParts = BuildExternalShapeParts(parts, c.GearShapeScale);
            success = PlayerRagdollController?.TrySetExternalBodyShape(c.GearRagdollBody, externalParts, c.GearMass) == true;
        }
        else if (simulation != null && c.Body.HasValue)
        {
            success = TryReplaceLocalGearShape(c, parts);
        }

        if (!success)
            return false;

        c.GearCollapsedPhysicsApplied = true;
        log.Verbose($"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot} applied collapsed physics shape");
        return true;
    }

    private static Vector3 ResolveGearFinalSquashFactor(Clone c)
        => c.GearKind switch
        {
            GearKind.Hat => new Vector3(1.16f, 0.42f, 1.16f),
            GearKind.Top => new Vector3(1.16f, 1.04f, 0.30f),
            GearKind.Hands => new Vector3(1.04f, 0.72f, 0.78f),
            GearKind.Lower => new Vector3(1.10f, 0.96f, 0.34f),
            GearKind.Feet => new Vector3(1.06f, 0.68f, 0.88f),
            GearKind.Earrings => new Vector3(1.08f, 0.55f, 1.08f),
            GearKind.Necklace => new Vector3(1.06f, 0.52f, 1.06f),
            GearKind.Bracelets => new Vector3(1.05f, 0.58f, 1.05f),
            GearKind.Ring => new Vector3(1.04f, 0.54f, 1.04f),
            _ => new Vector3(1.04f, 0.70f, 0.92f),
        };

    private bool TryReplaceLocalGearShape(Clone c, GearShapePart[] parts)
    {
        if (simulation == null || !c.Body.HasValue || bufferPool == null)
            return false;

        List<TypedIndex>? newShapes = null;
        try
        {
            var shape = CreateGearShape(parts, c.GearShapeScale, c.GearMass, out var inertia, out newShapes);
            var oldShapes = c.Shapes;

            simulation.Bodies.SetShape(c.Body.Value, shape);
            simulation.Bodies.SetLocalInertia(c.Body.Value, in inertia);
            var body = simulation.Bodies.GetBodyReference(c.Body.Value);
            body.Awake = true;

            c.Shapes = newShapes;
            if (oldShapes != null)
                foreach (var s in oldShapes)
                    try { simulation.Shapes.RemoveAndDispose(s, bufferPool); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            if (newShapes != null)
                foreach (var s in newShapes)
                    try { simulation.Shapes.RemoveAndDispose(s, bufferPool); } catch { }
            log.Warning(ex, "GearDrop: failed to replace local gear physics shape");
            return false;
        }
    }

    private static GearShapePart[] ScaleGearShapeParts(GearShapePart[] parts, Vector3 factor)
    {
        var scaled = new GearShapePart[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            scaled[i] = new GearShapePart(
                ScaleVector(p.Half, factor),
                ScaleVector(p.Center, factor),
                p.Rotation);
        }

        return scaled;
    }

    private static RagdollController.ExternalShapePart[] BuildExternalShapeParts(GearShapePart[] parts, float scale)
    {
        var externalParts = new RagdollController.ExternalShapePart[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            externalParts[i] = new RagdollController.ExternalShapePart(
                p.Half * scale,
                p.Center * scale,
                p.Rotation);
        }

        return externalParts;
    }

    private static Vector3 ScaleVector(Vector3 v, Vector3 scale)
        => new(v.X * scale.X, v.Y * scale.Y, v.Z * scale.Z);

    private static float ResolveGearGroundClearance(Clone c)
        => c.GearKind == GearKind.Hat ? GearHatGroundClearance : GearGroundClearance;

    private static float ResolveGearGroundVisualDropLimit(Clone c)
        => c.GearKind switch
        {
            GearKind.Hat => 0.006f,
            GearKind.Top => 0.025f,
            _ => 0.018f,
        };

    private bool TryEstimateGearGroundStats(Clone c, Vector3 bodyPos, Quaternion bodyRot, Vector3 visualScale,
        out float averageHeight, out float lowestHeight)
    {
        averageHeight = 0f;
        lowestHeight = 0f;
        if (float.IsNegativeInfinity(c.GearGroundY))
            return false;

        var sum = 0f;
        var count = 0;
        var lowest = float.MaxValue;

        var parts = c.GearShapeParts;
        if (parts != null && parts.Length > 0)
        {
            foreach (var p in parts)
            {
                var half = ScaleVector(p.Half * c.GearShapeScale, visualScale);
                var center = ScaleVector(p.Center * c.GearShapeScale, visualScale);
                AccumulateGearBoxGroundStats(bodyPos, bodyRot, p.Rotation, center, half, c.GearGroundY,
                    ref sum, ref count, ref lowest);
            }
        }
        else if (c.GearBoxHalf.LengthSquared() > 1e-8f)
        {
            AccumulateGearBoxGroundStats(bodyPos, bodyRot, Quaternion.Identity, Vector3.Zero,
                ScaleVector(c.GearBoxHalf, visualScale), c.GearGroundY, ref sum, ref count, ref lowest);
        }

        if (count <= 0 || lowest == float.MaxValue)
            return false;

        averageHeight = sum / count;
        lowestHeight = lowest;
        return true;
    }

    private static void AccumulateGearBoxGroundStats(Vector3 bodyPos, Quaternion bodyRot, Quaternion localRot,
        Vector3 center, Vector3 half, float groundY, ref float sum, ref int count, ref float lowest)
    {
        for (var sx = -1; sx <= 1; sx += 2)
        for (var sy = -1; sy <= 1; sy += 2)
        for (var sz = -1; sz <= 1; sz += 2)
        {
            var corner = new Vector3(half.X * sx, half.Y * sy, half.Z * sz);
            var local = center + Vector3.Transform(corner, localRot);
            var height = bodyPos.Y + Vector3.Transform(local, bodyRot).Y - groundY;
            sum += height;
            count++;
            lowest = MathF.Min(lowest, height);
        }
    }

    private float ResolveGearGroundVisualOffset(Clone c, bool hasGroundStats, float averageHeight, float lowestHeight)
    {
        if (!hasGroundStats || c.GearArmedFrames < 12)
        {
            c.GearGroundVisualOffset *= 0.82f;
            if (c.GearGroundVisualOffset < 0.0005f) c.GearGroundVisualOffset = 0f;
            return c.GearGroundVisualOffset;
        }

        var settled = c.GearRestFrames >= 3 || c.GearArmedFrames >= 70;
        var clearance = ResolveGearGroundClearance(c);
        if (!settled || lowestHeight <= clearance)
        {
            c.GearGroundVisualOffset *= 0.90f;
            if (c.GearGroundVisualOffset < 0.0005f) c.GearGroundVisualOffset = 0f;
            return c.GearGroundVisualOffset;
        }

        var target = MathF.Max(0f, lowestHeight - GearGroundVisualSkin);
        target = MathF.Min(target, ResolveGearGroundVisualDropLimit(c));

        var restBlend = Math.Clamp((c.GearRestFrames - 2) / 10f, 0f, 1f);
        if (c.GearArmedFrames >= 70)
            restBlend = MathF.Max(restBlend, 0.35f);
        target *= restBlend;

        c.GearGroundVisualOffset += (target - c.GearGroundVisualOffset) * 0.18f;
        if (c.GearGroundVisualOffset < 0.0005f) c.GearGroundVisualOffset = 0f;
        return c.GearGroundVisualOffset;
    }

    private void ApplyGearGroundContactDamping(Clone c, float averageHeight, float lowestHeight)
    {
        if (c.GearArmedFrames < 8 || c.GearRestFrames < 2)
            return;

        if (lowestHeight > 0.055f && averageHeight > 0.11f)
            return;

        var restBlend = Math.Clamp(c.GearRestFrames / 12f, 0f, 1f);
        var targetHorizontal = c.GearKind == GearKind.Top ? 0.74f : 0.82f;
        var horizontalScale = 0.96f + (targetHorizontal - 0.96f) * restBlend;
        var angularScale = 0.94f + (0.78f - 0.94f) * restBlend;
        DampenGearBodyVelocity(c, horizontalScale, 1f, angularScale);
    }

    private void DampenGearBodyVelocity(Clone c, float horizontalScale, float verticalScale, float angularScale)
    {
        horizontalScale = Math.Clamp(horizontalScale, 0f, 1f);
        verticalScale = Math.Clamp(verticalScale, 0f, 1f);
        angularScale = Math.Clamp(angularScale, 0f, 1f);

        if (c.GearRagdollRig != null)
        {
            PlayerRagdollController?.TryDampenExternalRigVelocity(c.GearRagdollRig,
                horizontalScale, verticalScale, angularScale);
            return;
        }

        if (c.GearGarmentRig != null && c.GearGarmentRig.IsLocal)
        {
            if (simulation != null)
                foreach (var rb in c.GearGarmentRig.Bodies)
                    if (rb.LocalBody.HasValue)
                    {
                        var b = simulation.Bodies.GetBodyReference(rb.LocalBody.Value);
                        var l = b.Velocity.Linear;
                        b.Velocity.Linear = new Vector3(l.X * horizontalScale, l.Y * verticalScale, l.Z * horizontalScale);
                        b.Velocity.Angular *= angularScale;
                    }
            return;
        }

        if (c.GearRagdollBody != null)
        {
            PlayerRagdollController?.TryDampenExternalBodyVelocity(c.GearRagdollBody,
                horizontalScale, verticalScale, angularScale);
            return;
        }

        if (simulation == null || c.Body == null)
            return;

        var body = simulation.Bodies.GetBodyReference(c.Body.Value);
        var lin = body.Velocity.Linear;
        body.Velocity.Linear = new Vector3(lin.X * horizontalScale, lin.Y * verticalScale, lin.Z * horizontalScale);
        body.Velocity.Angular *= angularScale;
    }

    private void ApplyGearVisualSquash(Clone c, DrawObject* drawObj, Vector3 factor)
    {
        if (drawObj == null) return;
        var target = new Vector3(
            c.SourceScale.X * factor.X,
            c.SourceScale.Y * factor.Y,
            c.SourceScale.Z * factor.Z);

        // This runs inside the render hook, and NotifyTransformChanged mutates render
        // bookkeeping the game may be iterating right now (the recurring skeleton-list
        // crash). Only touch it on frames where the scale actually changes — squash
        // settles quickly, so this turns an every-frame hazard into a brief transition.
        var cur = drawObj->Scale;
        if (MathF.Abs(cur.X - target.X) < 0.0005f &&
            MathF.Abs(cur.Y - target.Y) < 0.0005f &&
            MathF.Abs(cur.Z - target.Z) < 0.0005f)
            return;

        drawObj->Scale = target;
        drawObj->NotifyTransformChanged();
    }

    private void ApplyGearDeflate(SkeletonAccess skel, Clone c)
    {
        if (ShouldSkipGarmentDeflate(c))
            return;

        if (!IsDeflatableGear(c) || c.GearDeflateFrames <= 0 || c.GearCapById == null)
            return;

        var t = Math.Clamp(c.GearDeflateFrames / 60f, 0f, 1f);
        var strength = t * t * (3f - 2f * t); // smoothstep
        if (strength <= 0f) return;

        if (c.GearKind == GearKind.Hat)
            ApplyHatGearDeflate(skel, c, strength);
        else if (c.GearKind == GearKind.Top)
            ApplyBodyGearDeflate(skel, c, strength);
        else if (c.GearKind == GearKind.Lower)
            ApplyPantsGearDeflate(skel, c, strength);
    }

    private void ApplyHatGearDeflate(SkeletonAccess skel, Clone c, float strength)
    {
        if (!TryCapturedModelPos(skel, c, "j_kao", out var cap)) return;
        var idx = boneService.ResolveBoneIndex(skel, "j_kao");
        if (idx < 0 || idx >= skel.BoneCount) return;

        ref var m = ref skel.Pose->ModelPose.Data[idx];
        m.Translation.X = cap.X;
        m.Translation.Y = cap.Y;
        m.Translation.Z = cap.Z;

        var vertical = 1f + (0.62f - 1f) * strength;
        var spread = 1f + 0.10f * strength;
        m.Scale.X *= spread;
        m.Scale.Y *= vertical;
        m.Scale.Z *= spread;
    }

    private void ApplyBodyGearDeflate(SkeletonAccess skel, Clone c, float strength)
    {
        if (c.GearCapById == null) return;
        var waist = TryCapturedModelPos(skel, c, "j_kosi", out var w) ? w : c.LimbRootModelPos;
        if (!TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot)) return;
        var waistWorld = ModelToWorld(waist, skelPos, skelRot);
        var n = Math.Min(skel.BoneCount, skel.ParentCount);

        for (int i = 0; i < n; i++)
        {
            var name = BoneName(skel, i);
            if (!IsBodyShellDeflateBone(name)) continue;
            if (!c.GearCapById.TryGetValue(i, out var cap)) continue;

            var capWorld = ModelToWorld(cap.T, skelPos, skelRot);
            var relWorld = capWorld - waistWorld;
            var horizontal = new Vector3(relWorld.X, 0f, relWorld.Z);
            var down = 0.070f + MathF.Min(0.22f, relWorld.Length() * 0.30f);
            var targetWorld = new Vector3(
                waistWorld.X + horizontal.X * 0.42f,
                capWorld.Y - down,
                waistWorld.Z + horizontal.Z * 0.42f);
            var target = WorldToModel(ClampWorldAboveGearGround(c, targetWorld), skelPos, skelRot);
            WriteDeflatedBone(skel, i, cap.T, target, strength, 0.46f);
        }
    }

    private void ApplyPantsGearDeflate(SkeletonAccess skel, Clone c, float strength)
    {
        if (c.GearCapById == null) return;
        var hipCenter = TryCapturedAverageModelPos(skel, c, out var hips, "j_asi_a_l", "j_asi_a_r")
            ? hips : c.LimbRootModelPos;
        if (!TryGetSkeletonWorldTransform(skel, out var skelPos, out var skelRot)) return;
        var hipWorld = ModelToWorld(hipCenter, skelPos, skelRot);
        var n = Math.Min(skel.BoneCount, skel.ParentCount);

        for (int i = 0; i < n; i++)
        {
            var name = BoneName(skel, i);
            if (!IsPantsShellDeflateBone(name)) continue;
            if (!c.GearCapById.TryGetValue(i, out var cap)) continue;

            var tierCenter = TryCapturedLegPairCenter(skel, c, name, out var pairCenter)
                ? pairCenter : hipCenter;
            var centerWorld = ModelToWorld(tierCenter, skelPos, skelRot);
            var capWorld = ModelToWorld(cap.T, skelPos, skelRot);
            var relWorld = capWorld - centerWorld;
            var horizontal = new Vector3(relWorld.X, 0f, relWorld.Z);
            var down = name == "j_kosi" ? 0.080f : 0.040f + MathF.Min(0.15f, relWorld.Length() * 0.22f);
            var targetWorld = new Vector3(
                centerWorld.X + horizontal.X * 0.24f,
                capWorld.Y - down,
                centerWorld.Z + horizontal.Z * 0.24f);
            var target = WorldToModel(ClampWorldAboveGearGround(c, targetWorld), skelPos, skelRot);
            WriteDeflatedBone(skel, i, cap.T, target, strength, 0.48f);
        }
    }

    private static bool IsBodyShellDeflateBone(string name)
        => name.StartsWith("j_sebo_", StringComparison.Ordinal)
           || name.StartsWith("j_kubi", StringComparison.Ordinal)
           || name.StartsWith("j_ude_", StringComparison.Ordinal)
           || name.StartsWith("j_te_", StringComparison.Ordinal)
           || name.StartsWith("j_mune", StringComparison.Ordinal)
           || name.StartsWith("j_sako", StringComparison.Ordinal);

    private static bool IsPantsShellDeflateBone(string name)
        => name == "j_kosi"
           || name.StartsWith("j_asi_", StringComparison.Ordinal)
           || name.StartsWith("j_siri", StringComparison.Ordinal);

    private void WriteDeflatedBone(SkeletonAccess skel, int idx, Vector3 from, Vector3 target, float strength, float minScale)
    {
        if (idx < 0 || idx >= skel.BoneCount) return;
        ref var m = ref skel.Pose->ModelPose.Data[idx];
        var t = Vector3.Lerp(from, target, strength);
        m.Translation.X = t.X;
        m.Translation.Y = t.Y;
        m.Translation.Z = t.Z;

        var scale = 1f + (minScale - 1f) * strength;
        m.Scale.X *= scale;
        m.Scale.Y *= scale;
        m.Scale.Z *= scale;
    }

    private bool TryCapturedModelPos(SkeletonAccess skel, Clone c, string boneName, out Vector3 pos)
    {
        pos = Vector3.Zero;
        if (c.GearCapById == null) return false;
        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0 || !c.GearCapById.TryGetValue(idx, out var cap)) return false;
        pos = cap.T;
        return true;
    }

    private bool TryCapturedModelRot(SkeletonAccess skel, Clone c, string boneName, out Quaternion rot)
    {
        rot = Quaternion.Identity;
        if (c.GearCapById == null) return false;
        var idx = boneService.ResolveBoneIndex(skel, boneName);
        if (idx < 0 || !c.GearCapById.TryGetValue(idx, out var cap)) return false;
        rot = Quaternion.Normalize(cap.R);
        return true;
    }

    private bool TryCapturedAverageModelPos(SkeletonAccess skel, Clone c, out Vector3 pos, params string[] boneNames)
    {
        pos = Vector3.Zero;
        if (c.GearCapById == null) return false;
        var count = 0;
        foreach (var boneName in boneNames)
        {
            if (!TryCapturedModelPos(skel, c, boneName, out var p)) continue;
            pos += p;
            count++;
        }
        if (count <= 0) return false;
        pos /= count;
        return true;
    }

    private bool TryCapturedLegPairCenter(SkeletonAccess skel, Clone c, string boneName, out Vector3 center)
    {
        center = Vector3.Zero;
        if (boneName.Length < 2) return false;
        string left;
        string right;
        if (boneName.EndsWith("_l", StringComparison.Ordinal))
        {
            left = boneName;
            right = boneName[..^2] + "_r";
        }
        else if (boneName.EndsWith("_r", StringComparison.Ordinal))
        {
            right = boneName;
            left = boneName[..^2] + "_l";
        }
        else return false;

        return TryCapturedAverageModelPos(skel, c, out center, left, right);
    }

    private static bool TryGetSkeletonWorldTransform(SkeletonAccess skel, out Vector3 pos, out Quaternion rot)
    {
        pos = Vector3.Zero;
        rot = Quaternion.Identity;
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return false;

        pos = new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z);
        rot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X, skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z, skeleton->Transform.Rotation.W));
        return true;
    }

    private static Vector3 ModelToWorld(Vector3 modelPos, Vector3 skelPos, Quaternion skelRot)
        => skelPos + Vector3.Transform(modelPos, skelRot);

    private static Vector3 WorldToModel(Vector3 worldPos, Vector3 skelPos, Quaternion skelRot)
        => Vector3.Transform(worldPos - skelPos, Quaternion.Inverse(skelRot));

    private Vector3 ClampWorldAboveGearGround(Clone c, Vector3 world)
    {
        if (float.IsNegativeInfinity(c.GearGroundY)) return world;
        var minY = c.GearGroundY + ResolveGearGroundClearance(c);
        if (world.Y < minY) world.Y = minY;
        return world;
    }

    private Vector3 ClampModelPositionAboveGearGround(SkeletonAccess skel, Clone c, Vector3 modelPos)
    {
        if (float.IsNegativeInfinity(c.GearGroundY)) return modelPos;
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return modelPos;

        var skelPos = new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X, skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z, skeleton->Transform.Rotation.W));
        var world = skelPos + Vector3.Transform(modelPos, skelRot);
        var minY = c.GearGroundY + ResolveGearGroundClearance(c);
        if (world.Y >= minY) return modelPos;

        world.Y = minY;
        return Vector3.Transform(world - skelPos, Quaternion.Inverse(skelRot));
    }

    // Drive the main-skeleton skirt cloth bones (j_sk_*) so each chain hangs straight down in world
    // space from its (frozen) attach bone, with the captured world orientation, clamped above ground.
    // Runs AFTER the rigid-body root drive (reads the now-current skeleton transform). Tiers a→b→c are
    // processed in order so each parent is updated before its child.
    private void DriveSkirtHang(SkeletonAccess skel, Clone c)
    {
        if (c.GearCapById == null) return;
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return;
        var skelPos = new Vector3(skeleton->Transform.Position.X, skeleton->Transform.Position.Y, skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X, skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z, skeleton->Transform.Rotation.W));
        var skelRotInv = Quaternion.Inverse(skelRot);
        var groundY = c.GearGroundY;
        var n = Math.Min(skel.BoneCount, skel.ParentCount);

        // World-down reference = the source's HEADING only (yaw), not its full rotation. On-hit strips
        // capture a live, leaning/turning player; using the full rotation would hang the skirt at that
        // lean angle (reads as severe distortion). Yaw-only keeps the skirt vertical but still facing the
        // right way (so front/back/side spread is correct).
        // Heading anchor = the source skeleton ROOT yaw (Handoff.SkeletonRot), never a bone rotation:
        // per this project's garment-frame lesson, bone local axes sit ~90 deg off the model convention,
        // whereas the root transform is a reliable yaw-only front anchor. Falls back to the captured
        // severance rot only when no handoff was taken.
        var headingRot = c.Handoff?.SkeletonRot ?? c.SeveranceWorldRot;
        var fwd = Vector3.Transform(Vector3.UnitZ, headingRot);
        fwd.Y = 0f;
        var hangRef = fwd.LengthSquared() < 1e-6f
            ? Quaternion.Identity
            : Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(fwd.X, fwd.Z));

        // tiers in order: "_a_", "_b_", "_c_" — parent of b is a, of c is b, of a is a body bone.
        ReadOnlySpan<string> tiers = new[] { "_a_", "_b_", "_c_" };
        foreach (var tier in tiers)
        {
            for (int i = 0; i < n; i++)
            {
                var name = BoneName(skel, i);
                if (!name.StartsWith("j_sk_", StringComparison.Ordinal) || !name.Contains(tier, StringComparison.Ordinal))
                    continue;
                if (!c.GearCapById.TryGetValue(i, out var cap)) continue;

                var parentIdx = skel.HavokSkeleton->ParentIndices[i];
                if (parentIdx < 0 || parentIdx >= skel.BoneCount) continue;

                // Parent world pos (parent is already up to date: a body bone, or an earlier tier).
                ref var pm = ref skel.Pose->ModelPose.Data[parentIdx];
                var parentWorld = skelPos + Vector3.Transform(
                    new Vector3(pm.Translation.X, pm.Translation.Y, pm.Translation.Z), skelRot);

                // Preserve the captured offset from the parent (the skirt's natural rest spread + drape),
                // held WORLD-fixed so the skirt keeps its shape and always hangs down regardless of how
                // the body tumbles. This agrees with the game cloth sim (both want "down"), unlike a
                // body-relative pin which rotates with the body and fights it (→ the stretch).
                var capOffset = c.GearCapById.TryGetValue(parentIdx, out var capParent)
                    ? cap.T - capParent.T
                    : new Vector3(0f, -0.05f, 0f);
                var targetWorld = parentWorld + Vector3.Transform(capOffset, hangRef);
                var minY = groundY + ResolveGearGroundClearance(c);
                if (targetWorld.Y < minY) targetWorld.Y = minY;

                var modelPos = Vector3.Transform(targetWorld - skelPos, skelRotInv);
                // Keep the bone's captured WORLD orientation (hanging-down) regardless of body tumble.
                var capturedWorldRot = Quaternion.Normalize(hangRef * cap.R);
                var modelRot = Quaternion.Normalize(skelRotInv * capturedWorldRot);

                ref var m = ref skel.Pose->ModelPose.Data[i];
                m.Translation.X = modelPos.X; m.Translation.Y = modelPos.Y; m.Translation.Z = modelPos.Z;
                m.Rotation.X = modelRot.X; m.Rotation.Y = modelRot.Y; m.Rotation.Z = modelRot.Z; m.Rotation.W = modelRot.W;
            }
        }
    }

    private void CaptureGearPartialPoseSnapshots(Clone c, CharacterBase* charBase)
    {
        c.GearPartialPoseSnapshots = null;
        var skeleton = charBase->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount <= 1) return;

        var snapshots = new List<GearPartialPoseSnapshot>();
        for (int ps = 1; ps < skeleton->PartialSkeletonCount; ps++)
        {
            var partial = &skeleton->PartialSkeletons[ps];
            var pose = partial->GetHavokPose(0);
            // ModelInSync == 0 means the model-space pose hasn't been computed yet — skip so we don't
            // snapshot (and later freeze to) garbage transforms.
            if (pose == null || pose->Skeleton == null || pose->ModelInSync == 0) continue;
            var count = pose->ModelPose.Length;
            if (count <= 0) continue;

            var snapshot = new GearPartialPoseSnapshot
            {
                PartialIndex = ps,
                RootBoneName = pose->Skeleton->Bones.Length > 0
                    ? (pose->Skeleton->Bones[0].Name.String ?? "")
                    : "",
            };

            for (int i = 0; i < count; i++)
            {
                ref var bm = ref pose->ModelPose.Data[i];
                snapshot.Bones.Add((i,
                    new Vector3(bm.Translation.X, bm.Translation.Y, bm.Translation.Z),
                    new Quaternion(bm.Rotation.X, bm.Rotation.Y, bm.Rotation.Z, bm.Rotation.W),
                    new Vector3(bm.Scale.X, bm.Scale.Y, bm.Scale.Z)));
            }

            snapshots.Add(snapshot);
        }

        if (snapshots.Count > 0)
        {
            c.GearPartialPoseSnapshots = snapshots;
            log.Verbose($"GearDrop: clone idx={c.ObjectIndex} froze {snapshots.Count} partial skeleton(s)");
        }
    }

    private void RestoreGearPartialPoseSnapshots(Clone c, CharacterBase* charBase)
    {
        if (c.GearPartialPoseSnapshots == null) return;
        var skeleton = charBase->Skeleton;
        if (skeleton == null) return;

        foreach (var snapshot in c.GearPartialPoseSnapshots)
        {
            var ps = ResolvePartialSkeletonIndex(charBase, snapshot);
            if (ps < 1 || ps >= skeleton->PartialSkeletonCount) continue;

            var partial = &skeleton->PartialSkeletons[ps];
            var pose = partial->GetHavokPose(0);
            if (pose == null || pose->Skeleton == null) continue;

            foreach (var s in snapshot.Bones)
            {
                if (s.Idx < 0 || s.Idx >= pose->ModelPose.Length) continue;
                ref var m = ref pose->ModelPose.Data[s.Idx];
                m.Translation.X = s.T.X; m.Translation.Y = s.T.Y; m.Translation.Z = s.T.Z;
                m.Rotation.X = s.R.X; m.Rotation.Y = s.R.Y; m.Rotation.Z = s.R.Z; m.Rotation.W = s.R.W;
                m.Scale.X = s.S.X; m.Scale.Y = s.S.Y; m.Scale.Z = s.S.Z;
            }
        }
    }

    private static int ResolvePartialSkeletonIndex(CharacterBase* charBase, GearPartialPoseSnapshot snapshot)
    {
        var skeleton = charBase->Skeleton;
        if (skeleton == null) return -1;

        if (snapshot.PartialIndex >= 1 && snapshot.PartialIndex < skeleton->PartialSkeletonCount)
        {
            var pose = skeleton->PartialSkeletons[snapshot.PartialIndex].GetHavokPose(0);
            var name = pose != null && pose->Skeleton != null && pose->Skeleton->Bones.Length > 0
                ? pose->Skeleton->Bones[0].Name.String
                : null;
            if (string.IsNullOrEmpty(snapshot.RootBoneName) || name == snapshot.RootBoneName)
                return snapshot.PartialIndex;
        }

        if (string.IsNullOrEmpty(snapshot.RootBoneName)) return -1;
        for (int ps = 1; ps < skeleton->PartialSkeletonCount; ps++)
        {
            var pose = skeleton->PartialSkeletons[ps].GetHavokPose(0);
            var name = pose != null && pose->Skeleton != null && pose->Skeleton->Bones.Length > 0
                ? pose->Skeleton->Bones[0].Name.String
                : null;
            if (name == snapshot.RootBoneName)
                return ps;
        }
        return -1;
    }

    // Null every CharacterBase model pointer except the dropped gear slot, so only the hat/accessory
    // renders. The render loop skips null slots. Original pointers are cached and restored on despawn so
    // the game's destructor still frees those models (a null slot would otherwise leak them).
    private void HideNonKeptModels(Clone c)
    {
        if (c.Chara == null) return;
        var drawObj = ((GameObject*)c.Chara)->DrawObject;
        if (drawObj == null) return;
        var cb = (CharacterBase*)drawObj;
        if (cb->Models == null) return;
        var slots = cb->SlotCount;
        c.GearHiddenModels ??= new List<(int, nint)>();
        c.GearHiddenSlots ??= new HashSet<int>();
        for (int i = 0; i < slots; i++)
        {
            if (i == c.GearKeepModelSlot) continue;
            var m = cb->Models[i];
            if (m == null) continue;
            if (c.GearHiddenSlots.Add(i))
                c.GearHiddenModels.Add((i, (nint)m));
            cb->Models[i] = null;
        }
    }

    private bool IsKeptModelPresent(Clone c)
    {
        if (c.Chara == null) return false;
        var drawObj = ((GameObject*)c.Chara)->DrawObject;
        if (drawObj == null) return false;
        var cb = (CharacterBase*)drawObj;
        if (cb->Models == null) return false;
        return c.GearKeepModelSlot >= 0 && c.GearKeepModelSlot < cb->SlotCount
            && cb->Models[c.GearKeepModelSlot] != null;
    }

    private void RestoreHiddenModels(Clone c)
    {
        if (c.GearHiddenModels == null || c.Chara == null) return;
        var drawObj = ((GameObject*)c.Chara)->DrawObject;
        if (drawObj == null) return;
        var cb = (CharacterBase*)drawObj;
        if (cb->Models == null) return;
        foreach (var (slot, ptr) in c.GearHiddenModels)
            if (slot >= 0 && slot < cb->SlotCount && cb->Models[slot] == null)
                cb->Models[slot] = (RenderModel*)ptr;
    }

    // Clothing only: an equipment "top" model bakes in the body skin as a SEPARATE material (e.g. a
    // /body/ skin .mtrl) alongside the cloth material. Null the skin material pointer(s) on the kept
    // model so only the cloth renders. Identified by the resource path ("/body/" = skin; cloth is
    // "/equipment/", accessories are "/accessory/"), so this is a no-op for hats/accessories. Pointers
    // are cached and restored on despawn. NOTE: nulling a material is riskier than a model (the renderer
    // indexes materials per-submesh); kept behind the clothing toggle.
    private RenderModel* GetKeptModel(Clone c)
    {
        if (c.Chara == null || c.GearKeepModelSlot < 0) return null;
        var drawObj = ((GameObject*)c.Chara)->DrawObject;
        if (drawObj == null) return null;
        var cb = (CharacterBase*)drawObj;
        if (cb->Models == null || c.GearKeepModelSlot >= cb->SlotCount) return null;
        return cb->Models[c.GearKeepModelSlot];
    }

    internal bool IsGearDropSourceUnchanged(GearDropOperation operation)
    {
        var clone = clones.Find(c => ReferenceEquals(c.GearOperation, operation));
        // Any source (the player, an ally, an enemy); nothing is read once the session is gone.
        if (clone == null || FollowedSource(clone) == nint.Zero) return false;
        var draw = ((GameObject*)clone.SourceAddress)->DrawObject;
        if (draw == null) return false;
        var cb = (CharacterBase*)draw;
        if (cb->Models == null || clone.GearKeepModelSlot >= cb->SlotCount) return false;
        var actual = GetModelAppearanceSignature(cb->Models[clone.GearKeepModelSlot]);
        return actual != null && string.Equals(actual, clone.GearExpectedAppearanceSignature, StringComparison.OrdinalIgnoreCase);
    }

    // Bones only a humanoid skeleton carries: thumbs, the weapon attach point and the upper chest. A
    // quadruped's front legs are also j_ude_*, so the generic signature alone does not tell them apart.
    private static readonly string[] ArmorHumanoidBones = { "j_oya_a_l", "j_oya_a_r", "n_buki_r", "j_sebo_c" };

    /// <summary>
    /// Can armour come off this actor the way it comes off the player? A human draw object (demihumans
    /// and monsters have no equipment slots to strip, and a demihuman has no body under its gear), a
    /// humanoid skeleton, and at least one real piece of equipment on head, body, hands, legs or feet.
    /// </summary>
    internal bool CanDetachArmorFrom(nint address)
    {
        if (address == nint.Zero || objectTable.LocalPlayer == null) return false;
        var draw = ((GameObject*)address)->DrawObject;
        if (draw == null) return false;
        var cb = (CharacterBase*)draw;
        if (cb->GetModelType() != CharacterBase.ModelType.Human) return false;

        var skelN = boneService.TryGetSkeleton(address);
        if (skelN == null || !IsHumanoidSkeleton(skelN.Value)) return false;
        foreach (var bone in ArmorHumanoidBones)
            if (boneService.ResolveBoneIndex(skelN.Value, bone) < 0)
                return false;

        for (var slot = 0; slot < 5; slot++)
            if (HasEquipmentInSlot(address, slot))
                return true;
        return false;
    }

    /// <summary>
    /// Is the actor that stood at <paramref name="address"/> (table slot <paramref name="objectIndex"/>,
    /// entity <paramref name="entityId"/>) still there? Asked through the object table, so a despawned
    /// actor's freed memory is never read.
    /// </summary>
    internal bool IsSameLiveActor(nint address, uint objectIndex, uint entityId)
    {
        if (address == nint.Zero || objectTable.LocalPlayer == null) return false;
        IGameObject? live;
        try { live = objectTable[(int)objectIndex]; }
        catch { return false; }
        // The object is read only once the table says it is the one at that address.
        var liveAddress = live?.Address ?? nint.Zero;
        if (liveAddress != address) return false;
        return GarmentSlide.CanFollowSource(true, address, entityId, liveAddress,
            ((GameObject*)liveAddress)->EntityId, ((GameObject*)liveAddress)->DrawObject != null);
    }

    /// <summary>
    /// Write one equipment slot of an actor's draw data (model and dyes; zero: nothing worn) and have the
    /// game load it. Visual only. The caller has checked that the actor is the live one it means.
    /// </summary>
    internal void LoadEquipmentModel(nint address, DrawDataContainer.EquipmentSlot slot, ulong value)
    {
        if (address == nint.Zero || !Core.AreaChange.WorldSafeForNativeWrites) return;
        var character = (Character*)address;
        var model = new EquipmentModelId { Value = value };
        character->DrawData.Equipment(slot).Value = value;
        character->DrawData.LoadEquipment(slot, &model, true);
    }

    /// <summary>Does this human draw a real equipment model (not the bare body) in model slot <paramref name="modelSlot"/>?</summary>
    internal bool HasEquipmentInSlot(nint address, int modelSlot)
    {
        if (address == nint.Zero) return false;
        var draw = ((GameObject*)address)->DrawObject;
        if (draw == null) return false;
        var cb = (CharacterBase*)draw;
        if (cb->GetModelType() != CharacterBase.ModelType.Human) return false;
        if (cb->Models == null || modelSlot < 0 || modelSlot >= cb->SlotCount || cb->Models[modelSlot] == null) return false;
        var human = (Human*)cb;
        return modelSlot < human->EquipmentModels.Length && human->EquipmentModels[modelSlot].Id != 0;
    }

    /// <summary>
    /// Keep at most <paramref name="keep"/> dropped pieces from actors other than the player, retiring
    /// the oldest first (already-dropped pieces before ones still being prepared). Each piece is its own
    /// physics body; this bounds what a big battle can pile up. Returns how many were retired.
    /// </summary>
    internal int RetireOldestOthersGearPieces(int keep)
    {
        var count = 0;
        foreach (var c in clones)
            if (!c.IsPlayerControlledSource && c.GearKeepModelSlot >= 0)
                count++;

        var retired = 0;
        while (count > Math.Max(0, keep))
        {
            var victim = -1;
            for (var i = 0; i < clones.Count; i++)
            {
                var c = clones[i];
                if (c.IsPlayerControlledSource || c.GearKeepModelSlot < 0) continue;
                if (victim < 0) { victim = i; continue; }
                var best = clones[victim];
                var committed = c.GearOperation is not { IsCommitted: false };
                var bestCommitted = best.GearOperation is not { IsCommitted: false };
                if ((committed && !bestCommitted) || (committed == bestCommitted && c.CreatedSeq < best.CreatedSeq))
                    victim = i;
            }
            if (victim < 0) break;
            DespawnClone(clones[victim]);
            clones.RemoveAt(victim);
            count--;
            retired++;
        }
        return retired;
    }

    /// <summary>
    /// Identify the actually rendered equipment model, including its material variant. The model
    /// path alone is insufficient because multiple equipment variants can share the same .mdl and
    /// differ only in their material paths.
    /// </summary>
    private static string? GetModelAppearanceSignature(RenderModel* model)
    {
        if (model == null || model->ModelResourceHandle == null)
            return null;

        // Resource paths are UTF-8. Locale-dependent decoding can break disk and Penumbra lookups.
        var modelPath = Encoding.UTF8.GetString(model->ModelResourceHandle->FileName.AsSpan());
        if (string.IsNullOrEmpty(modelPath))
            return null;

        var signature = new StringBuilder(modelPath.Length + model->MaterialCount * 48);
        signature.Append(modelPath).Append('|').Append(model->MaterialCount);
        for (var i = 0; i < model->MaterialCount; i++)
        {
            signature.Append('|').Append(i).Append(':');
            var material = model->Materials != null ? model->Materials[i] : null;
            var resource = material != null ? material->MaterialResourceHandle : null;
            if (resource != null)
                signature.Append(Encoding.UTF8.GetString(resource->FileName.AsSpan()));
        }

        return signature.ToString();
    }

    private void HideSkinMaterials(Clone c)
    {
        var model = GetKeptModel(c);
        if (model == null || model->Materials == null) return;
        c.GearHiddenMaterials ??= new List<(int, nint)>();
        c.GearHiddenMatSet ??= new HashSet<int>();

        // Re-null already-identified skin slots each frame (survives a glamour redraw); cheap.
        foreach (var i in c.GearHiddenMatSet)
            if (i < model->MaterialCount) model->Materials[i] = null;

        // Only read paths until armed — after that the clone is frozen and won't redraw.
        if (c.Armed) return;
        for (int i = 0; i < model->MaterialCount; i++)
        {
            if (c.GearHiddenMatSet.Contains(i)) continue;
            var mat = model->Materials[i];
            if (mat == null) continue;
            var rh = mat->MaterialResourceHandle;
            if (rh == null) continue;
            var path = Encoding.UTF8.GetString(rh->FileName.AsSpan());


            if (!string.IsNullOrEmpty(path) && path.Contains("/body/", StringComparison.OrdinalIgnoreCase))
            {
                c.GearHiddenMatSet.Add(i);
                c.GearHiddenMaterials.Add((i, (nint)mat));
                model->Materials[i] = null;
                log.Verbose($"GearDrop: clone idx={c.ObjectIndex} hid skin mat[{i}]");
            }
        }
    }

    private void RestoreHiddenMaterials(Clone c)
    {
        if (c.GearHiddenMaterials == null) return;
        var model = GetKeptModel(c);
        if (model == null || model->Materials == null) return;
        foreach (var (idx, ptr) in c.GearHiddenMaterials)
            if (idx >= 0 && idx < model->MaterialCount && model->Materials[idx] == null)
                model->Materials[idx] = (RenderMaterial*)ptr;
    }

    // Collision shape for a dropped gear piece. Uses a slot-specific compound of small boxes instead
    // of one inflated box, so collapsed hats/tops/pants rest closer to their rendered silhouette.
    // How far a box of these half-extents reaches vertically (world up) in a given orientation.
    private static float WorldVerticalHalfExtent(Quaternion rot, Vector3 half)
    {
        var x = Vector3.Transform(Vector3.UnitX, rot);
        var y = Vector3.Transform(Vector3.UnitY, rot);
        var z = Vector3.Transform(Vector3.UnitZ, rot);
        return MathF.Abs(x.Y) * half.X + MathF.Abs(y.Y) * half.Y + MathF.Abs(z.Y) * half.Z;
    }

    private readonly struct GearShapePart
    {
        public readonly Vector3 Half;
        public readonly Vector3 Center;
        public readonly Quaternion Rotation;

        public GearShapePart(Vector3 half, Vector3 center)
            : this(half, center, Quaternion.Identity)
        {
        }

        public GearShapePart(Vector3 half, Vector3 center, Quaternion rotation)
        {
            Half = half;
            Center = center;
            Rotation = rotation;
        }
    }

    private readonly struct MdlBounds
    {
        public readonly Vector3 Min;
        public readonly Vector3 Max;

        public MdlBounds(Vector3 min, Vector3 max)
        {
            Min = min;
            Max = max;
        }

        public Vector3 Center => (Min + Max) * 0.5f;
        public Vector3 Half => (Max - Min) * 0.5f;
        public float Volume => MathF.Max(0f, Max.X - Min.X) *
                               MathF.Max(0f, Max.Y - Min.Y) *
                               MathF.Max(0f, Max.Z - Min.Z);
    }

    private readonly struct GearShapeSpec
    {
        public readonly GearShapePart[] Parts;
        public readonly float Scale;
        public readonly Vector3 Half;
        public readonly Vector3 OffsetWorld;
        public readonly float Mass;

        public GearShapeSpec(GearShapePart[] parts, float scale, Vector3 half, Vector3 offsetWorld, float mass)
        {
            Parts = parts;
            Scale = scale;
            Half = half;
            OffsetWorld = offsetWorld;
            Mass = mass;
        }
    }

    private GearShapeSpec BuildGearShapeSpec(Clone c)
    {
        var scale = c.SourceScale.X > 0f ? c.SourceScale.X : 1f;
        var pairedPiece = IsPairedGearPiece(c);
        var (parts, off) = BuildGearShapeParts(c.GearKind, pairedPiece);
        // The model bounds cover both gloves/boots, so they cannot size a single-side proxy. Paired
        // pieces use their authored single-piece shape; all ordinary rigid slots retain bounds fitting.
        if (c.GearKind != GearKind.Top && !pairedPiece &&
            TryBuildGearShapeSpecFromModelBounds(c, parts, off, scale, out var modelSpec))
            return modelSpec;

        var half = ComputeGearShapeHalf(parts) * scale;
        var mass = c.GearHideSkin && !pairedPiece ? 0.8f : GearPieceMass;
        return new GearShapeSpec(parts, scale, half, off * scale, mass);
    }

    private bool TryBuildGearShapeSpecFromModelBounds(Clone c, GearShapePart[] templateParts,
        Vector3 templateOffset, float scale, out GearShapeSpec spec)
    {
        spec = default;
        if (!TryReadKeptModelBounds(c, out var bounds, out var modelPath))
            return false;

        var templateHalf = ComputeGearShapeHalf(templateParts);
        if (!TryResolveGearModelTargetHalf(c.GearKind, bounds.Half, templateHalf, out var targetHalf))
            return false;

        var fittedParts = BuildModelDrivenGearShapeParts(c.GearKind, targetHalf, templateParts, templateHalf);
        var half = ComputeGearShapeHalf(fittedParts) * scale;
        spec = new GearShapeSpec(fittedParts, scale, half, templateOffset * scale,
            c.GearHideSkin ? 0.8f : GearPieceMass);

        log.Verbose(
            $"GearDrop: clone idx={c.ObjectIndex} slot={c.GearKeepModelSlot} mdl proxy path={modelPath} " +
            $"boundsHalf=({bounds.Half.X:F3},{bounds.Half.Y:F3},{bounds.Half.Z:F3}) " +
            $"targetHalf=({targetHalf.X:F3},{targetHalf.Y:F3},{targetHalf.Z:F3})");
        return true;
    }

    private bool TryReadKeptModelBounds(Clone c, out MdlBounds bounds, out string modelPath)
    {
        bounds = default;
        modelPath = string.Empty;
        var model = GetKeptModel(c);
        var handle = model != null ? model->ModelResourceHandle : null;
        if (handle == null || handle->ModelData == null)
            return false;

        modelPath = Encoding.UTF8.GetString(handle->FileName.AsSpan());
        var maxBytes = MdlModelDataSafetyLimit;
        if (handle->FileSize2 > 0)
            maxBytes = (int)Math.Min((uint)MdlModelDataSafetyLimit, handle->FileSize2);
        else if (handle->FileSize > 0)
            maxBytes = (int)Math.Min((uint)MdlModelDataSafetyLimit, handle->FileSize);

        return TryReadMdlBoundsFromModelData(handle->ModelData, maxBytes, out bounds);
    }

    private static bool TryReadMdlBoundsFromModelData(byte* data, int maxBytes, out MdlBounds bounds)
    {
        bounds = default;
        if (data == null || maxBytes < MdlStringTableHeaderSize + MdlModelHeaderSize)
            return false;

        var stringSize = ReadUInt32(data, 4);
        if (stringSize > MdlModelDataSafetyLimit || stringSize > (uint)(maxBytes - MdlStringTableHeaderSize))
            return false;

        var offset = MdlStringTableHeaderSize + (int)stringSize;
        if (!CanRead(offset, MdlModelHeaderSize, maxBytes))
            return false;

        var header = offset;
        var meshCount = ReadUInt16(data, header + 4);
        var attributeCount = ReadUInt16(data, header + 6);
        var submeshCount = ReadUInt16(data, header + 8);
        var materialCount = ReadUInt16(data, header + 10);
        var boneCount = ReadUInt16(data, header + 12);
        var boneTableCount = ReadUInt16(data, header + 14);
        var shapeCount = ReadUInt16(data, header + 16);
        var shapeMeshCount = ReadUInt16(data, header + 18);
        var shapeValueCount = ReadUInt16(data, header + 20);
        var lodCount = data[header + 22];
        var elementIdCount = ReadUInt16(data, header + 24);
        var terrainShadowMeshCount = data[header + 26];
        var flags2 = (MdlStructs.ModelFlags2)data[header + 27];
        var terrainShadowSubmeshCount = ReadUInt16(data, header + 38);
        var boneTableArrayCountTotal = ReadUInt16(data, header + 44);
        if (lodCount == 0 || lodCount > 3 ||
            meshCount > 4096 || attributeCount > 4096 || submeshCount > 8192 ||
            materialCount > 4096 || boneCount > 2048 || boneTableCount > 4096 ||
            shapeCount > 4096 || shapeMeshCount > 16384 || shapeValueCount > 60000 ||
            elementIdCount > 4096 || terrainShadowSubmeshCount > 8192)
            return false;

        offset += MdlModelHeaderSize;
        if (!AdvanceBlock(ref offset, elementIdCount, MdlElementIdSize, maxBytes)) return false;
        if (!AdvanceBlock(ref offset, 3, sizeof(MdlStructs.LodStruct), maxBytes)) return false;
        if ((flags2 & MdlStructs.ModelFlags2.ExtraLodEnabled) != 0 &&
            !AdvanceBlock(ref offset, 3, sizeof(MdlStructs.ExtraLodStruct), maxBytes))
            return false;
        if (!AdvanceBlock(ref offset, meshCount, MdlMeshHeaderSize, maxBytes)) return false;
        if (!AdvanceBlock(ref offset, attributeCount, sizeof(uint), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, terrainShadowMeshCount, sizeof(MdlStructs.TerrainShadowMeshStruct), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, submeshCount, sizeof(MdlStructs.SubmeshStruct), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, terrainShadowSubmeshCount, sizeof(MdlStructs.TerrainShadowSubmeshStruct), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, materialCount, sizeof(uint), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, boneCount, sizeof(uint), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, boneTableCount, sizeof(uint), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, boneTableArrayCountTotal, sizeof(ushort), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, shapeCount, MdlShapeHeaderSize, maxBytes)) return false;
        if (!AdvanceBlock(ref offset, shapeMeshCount, sizeof(MdlStructs.ShapeMeshStruct), maxBytes)) return false;
        if (!AdvanceBlock(ref offset, shapeValueCount, sizeof(MdlStructs.ShapeValueStruct), maxBytes)) return false;
        if (!CanRead(offset, sizeof(uint), maxBytes)) return false;

        var submeshBoneMapSize = ReadUInt32(data, offset);
        if (submeshBoneMapSize > 1024 * 1024)
            return false;
        offset += sizeof(uint);
        if (!AdvanceBytes(ref offset, (int)submeshBoneMapSize, maxBytes)) return false;
        if (!CanRead(offset, 1, maxBytes)) return false;
        var padding = data[offset++];
        if (!AdvanceBytes(ref offset, padding, maxBytes)) return false;
        if (!CanRead(offset, MdlBoundingBoxSize * 2, maxBytes)) return false;

        var bounds0 = ReadMdlBounds(data, offset);
        var modelBounds = ReadMdlBounds(data, offset + MdlBoundingBoxSize);
        return TryChooseMdlBounds(bounds0, modelBounds, out bounds);
    }

    private static bool TryChooseMdlBounds(MdlBounds bounds0, MdlBounds modelBounds, out MdlBounds chosen)
    {
        var valid0 = IsValidMdlBounds(bounds0);
        var validModel = IsValidMdlBounds(modelBounds);
        if (!valid0 && !validModel)
        {
            chosen = default;
            return false;
        }

        if (valid0 && validModel)
            chosen = modelBounds.Volume <= bounds0.Volume ? modelBounds : bounds0;
        else
            chosen = validModel ? modelBounds : bounds0;
        return true;
    }

    private static MdlBounds ReadMdlBounds(byte* data, int offset)
    {
        var min = new Vector3(ReadSingle(data, offset), ReadSingle(data, offset + 4), ReadSingle(data, offset + 8));
        var max = new Vector3(ReadSingle(data, offset + 16), ReadSingle(data, offset + 20), ReadSingle(data, offset + 24));
        return new MdlBounds(min, max);
    }

    private static bool IsValidMdlBounds(MdlBounds bounds)
    {
        var half = bounds.Half;
        return IsFinite(bounds.Min) && IsFinite(bounds.Max) &&
               half.X > 0.001f && half.Y > 0.001f && half.Z > 0.001f &&
               half.X < 3f && half.Y < 3f && half.Z < 3f &&
               bounds.Volume > 1e-8f;
    }

    private static bool TryResolveGearModelTargetHalf(GearKind kind, Vector3 modelHalf, Vector3 templateHalf,
        out Vector3 targetHalf)
    {
        targetHalf = default;
        if (!IsFinite(modelHalf) || !IsFinite(templateHalf) ||
            templateHalf.X <= 1e-5f || templateHalf.Y <= 1e-5f || templateHalf.Z <= 1e-5f)
            return false;

        targetHalf = kind switch
        {
            // Hats visually deflate vertically; keep the contact hull closer to that eventual silhouette.
            GearKind.Hat => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.70f, 1.60f),
                ClampModelAxis(modelHalf.Y * 0.55f, templateHalf.Y, 0.55f, 1.10f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.70f, 1.60f)),
            GearKind.Hands => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.60f, 1.90f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.60f, 1.65f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.55f, 1.75f)),
            // Pants flatten mostly in local thickness. Let height/width follow the item, but keep thickness thin.
            GearKind.Lower => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.65f, 1.45f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.65f, 1.35f),
                ClampModelAxis(modelHalf.Z * 0.55f, templateHalf.Z, 0.55f, 1.10f)),
            GearKind.Feet => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.60f, 1.90f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.50f, 1.45f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.60f, 1.90f)),
            GearKind.Earrings => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.45f, 2.40f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.45f, 1.85f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.45f, 2.10f)),
            GearKind.Necklace => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.55f, 2.20f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.45f, 1.45f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.55f, 2.20f)),
            GearKind.Bracelets => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.50f, 2.35f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.45f, 1.65f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.50f, 2.10f)),
            GearKind.Ring => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.50f, 2.00f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.45f, 1.45f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.50f, 2.00f)),
            _ => new Vector3(
                ClampModelAxis(modelHalf.X, templateHalf.X, 0.65f, 1.65f),
                ClampModelAxis(modelHalf.Y, templateHalf.Y, 0.65f, 1.65f),
                ClampModelAxis(modelHalf.Z, templateHalf.Z, 0.65f, 1.65f)),
        };

        return targetHalf.X > 1e-5f && targetHalf.Y > 1e-5f && targetHalf.Z > 1e-5f;
    }

    private static GearShapePart[] BuildModelDrivenGearShapeParts(GearKind kind, Vector3 targetHalf,
        GearShapePart[] templateParts, Vector3 templateHalf)
    {
        var x = MathF.Max(targetHalf.X, 0.01f);
        var y = MathF.Max(targetHalf.Y, 0.008f);
        var z = MathF.Max(targetHalf.Z, 0.008f);

        return kind switch
        {
            GearKind.Hat => new[]
            {
                new GearShapePart(new Vector3(x, MathF.Max(0.006f, y * 0.18f), z),
                    new Vector3(0f, -y * 0.34f, 0f)),
                new GearShapePart(new Vector3(x * 0.56f, MathF.Max(0.008f, y * 0.44f), z * 0.56f),
                    new Vector3(0f, y * 0.18f, 0f)),
            },
            GearKind.Hands => new[]
            {
                new GearShapePart(new Vector3(x * 0.36f, y, z * 0.82f), new Vector3(-x * 0.54f, 0f, 0f)),
                new GearShapePart(new Vector3(x * 0.36f, y, z * 0.82f), new Vector3( x * 0.54f, 0f, 0f)),
            },
            GearKind.Lower => new[]
            {
                new GearShapePart(new Vector3(x * 0.36f, y * 0.82f, z), new Vector3(-x * 0.36f, -y * 0.06f, 0f)),
                new GearShapePart(new Vector3(x * 0.36f, y * 0.82f, z), new Vector3( x * 0.36f, -y * 0.06f, 0f)),
                new GearShapePart(new Vector3(x, MathF.Max(0.010f, y * 0.22f), z), new Vector3(0f, y * 0.58f, 0f)),
            },
            GearKind.Feet => new[]
            {
                new GearShapePart(new Vector3(x * 0.42f, y, z), new Vector3(-x * 0.40f, 0f, 0f)),
                new GearShapePart(new Vector3(x * 0.42f, y, z), new Vector3( x * 0.40f, 0f, 0f)),
            },
            GearKind.Earrings => new[]
            {
                new GearShapePart(new Vector3(x * 0.24f, y * 0.78f, z * 0.58f), new Vector3(-x * 0.62f, 0f, 0f)),
                new GearShapePart(new Vector3(x * 0.24f, y * 0.78f, z * 0.58f), new Vector3( x * 0.62f, 0f, 0f)),
            },
            GearKind.Necklace => new[]
            {
                new GearShapePart(new Vector3(x * 0.28f, y, z * 0.32f), new Vector3(-x * 0.58f, 0f, 0f)),
                new GearShapePart(new Vector3(x * 0.28f, y, z * 0.32f), new Vector3( x * 0.58f, 0f, 0f)),
                new GearShapePart(new Vector3(x * 0.55f, y, z * 0.18f), new Vector3(0f, 0f, -z * 0.58f)),
                new GearShapePart(new Vector3(x * 0.55f, y, z * 0.18f), new Vector3(0f, 0f,  z * 0.58f)),
            },
            GearKind.Bracelets => new[]
            {
                new GearShapePart(new Vector3(x * 0.30f, y, z * 0.72f), new Vector3(-x * 0.58f, 0f, 0f)),
                new GearShapePart(new Vector3(x * 0.30f, y, z * 0.72f), new Vector3( x * 0.58f, 0f, 0f)),
            },
            GearKind.Ring => new[]
            {
                new GearShapePart(new Vector3(x * 0.76f, y, z * 0.76f), Vector3.Zero),
            },
            _ => ScaleGearShapePartsToHalf(templateParts, templateHalf, targetHalf),
        };
    }

    private static GearShapePart[] ScaleGearShapePartsToHalf(GearShapePart[] parts, Vector3 currentHalf,
        Vector3 targetHalf)
    {
        var axisScale = new Vector3(
            currentHalf.X > 1e-5f ? targetHalf.X / currentHalf.X : 1f,
            currentHalf.Y > 1e-5f ? targetHalf.Y / currentHalf.Y : 1f,
            currentHalf.Z > 1e-5f ? targetHalf.Z / currentHalf.Z : 1f);

        var fitted = new GearShapePart[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            fitted[i] = new GearShapePart(
                ScaleVector(p.Half, axisScale),
                ScaleVector(p.Center, axisScale),
                p.Rotation);
        }

        return fitted;
    }

    private static float ClampModelAxis(float value, float fallback, float minScale, float maxScale)
    {
        if (!float.IsFinite(value) || value <= 1e-5f)
            value = fallback;
        return Math.Clamp(value, fallback * minScale, fallback * maxScale);
    }

    private static bool IsFinite(Vector3 v)
        => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool AdvanceBlock(ref int offset, int count, int stride, int maxBytes)
    {
        if (count < 0 || stride < 0 || count > maxBytes / Math.Max(1, stride))
            return false;
        return AdvanceBytes(ref offset, count * stride, maxBytes);
    }

    private static bool AdvanceBytes(ref int offset, int bytes, int maxBytes)
    {
        if (bytes < 0 || !CanRead(offset, bytes, maxBytes))
            return false;
        offset += bytes;
        return true;
    }

    private static bool CanRead(int offset, int bytes, int maxBytes)
        => offset >= 0 && bytes >= 0 && offset <= maxBytes - bytes;

    private static ushort ReadUInt16(byte* data, int offset)
        => *(ushort*)(data + offset);

    private static uint ReadUInt32(byte* data, int offset)
        => *(uint*)(data + offset);

    private static float ReadSingle(byte* data, int offset)
        => *(float*)(data + offset);

    private TypedIndex BuildGearShape(Clone c, GearShapeSpec spec, out BodyInertia inertia)
    {
        c.GearBoxHalf = spec.Half; // remembered for the ground-sink clamp in the drive
        var shape = CreateGearShape(spec.Parts, spec.Scale, spec.Mass, out inertia, out var shapes);
        c.Shapes = shapes;
        return shape;
    }

    private TypedIndex CreateGearShape(GearShapePart[] parts, float scale, float mass,
        out BodyInertia inertia, out List<TypedIndex> shapes)
    {
        var half = ComputeGearShapeHalf(parts) * scale;
        inertia = new Box(half.X * 2f, half.Y * 2f, half.Z * 2f).ComputeInertia(mass);

        shapes = new List<TypedIndex>();
        if (parts.Length == 1 && parts[0].Center.LengthSquared() < 1e-6f)
        {
            var p = parts[0];
            var idx = simulation!.Shapes.Add(new Box(p.Half.X * scale * 2f, p.Half.Y * scale * 2f, p.Half.Z * scale * 2f));
            shapes.Add(idx);
            return idx;
        }

        bufferPool!.Take<CompoundChild>(parts.Length, out var children);
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            var childHalf = p.Half * scale;
            var shape = simulation!.Shapes.Add(new Box(childHalf.X * 2f, childHalf.Y * 2f, childHalf.Z * 2f));
            shapes.Add(shape);
            children[i] = new CompoundChild
            {
                ShapeIndex = shape,
                LocalPosition = p.Center * scale,
                LocalOrientation = p.Rotation,
            };
        }

        var compound = simulation!.Shapes.Add(new Compound(children));
        shapes.Add(compound);
        return compound;
    }

    private static (GearShapePart[] Parts, Vector3 Offset) BuildGearShapeParts(GearKind kind, bool pairedPiece = false)
    {
        if (pairedPiece && kind == GearKind.Hands)
        {
            return (new[]
            {
                new GearShapePart(new Vector3(0.075f, 0.075f, 0.055f), Vector3.Zero),
            }, Vector3.Zero);
        }

        if (pairedPiece && kind == GearKind.Feet)
        {
            return (new[]
            {
                new GearShapePart(new Vector3(0.075f, 0.035f, 0.125f), Vector3.Zero),
            }, new Vector3(0f, 0.035f, 0f));
        }

        return kind switch
        {
            GearKind.Hat => (new[]
            {
                new GearShapePart(new Vector3(0.135f, 0.010f, 0.145f), new Vector3(0f, -0.012f, 0f)),
                new GearShapePart(new Vector3(0.078f, 0.020f, 0.080f), new Vector3(0f,  0.014f, 0f)),
            }, new Vector3(0f, 0.075f, 0f)),
            GearKind.Top => (new[]
            {
                new GearShapePart(new Vector3(0.135f, 0.155f, 0.030f), Vector3.Zero),
                new GearShapePart(new Vector3(0.175f, 0.035f, 0.032f), new Vector3(0f,  0.105f, 0f)),
                new GearShapePart(new Vector3(0.120f, 0.035f, 0.026f), new Vector3(0f, -0.120f, 0f)),
            }, new Vector3(0f, 0.14f, 0f)),
            GearKind.Hands => (new[]
            {
                new GearShapePart(new Vector3(0.075f, 0.075f, 0.055f), new Vector3(-0.18f, 0f, 0f)),
                new GearShapePart(new Vector3(0.075f, 0.075f, 0.055f), new Vector3( 0.18f, 0f, 0f)),
            }, Vector3.Zero),
            GearKind.Lower => (new[]
            {
                new GearShapePart(new Vector3(0.055f, 0.205f, 0.034f), new Vector3(-0.055f, -0.020f, 0f)),
                new GearShapePart(new Vector3(0.055f, 0.205f, 0.034f), new Vector3( 0.055f, -0.020f, 0f)),
                new GearShapePart(new Vector3(0.135f, 0.055f, 0.038f), new Vector3(0f,  0.145f, 0f)),
            }, Vector3.Zero),
            GearKind.Feet => (new[]
            {
                new GearShapePart(new Vector3(0.075f, 0.035f, 0.125f), new Vector3(-0.080f, 0f, 0f)),
                new GearShapePart(new Vector3(0.075f, 0.035f, 0.125f), new Vector3( 0.080f, 0f, 0f)),
            }, new Vector3(0f, 0.035f, 0f)),
            GearKind.Necklace => (new[]
            {
                new GearShapePart(new Vector3(0.070f, 0.025f, 0.050f), Vector3.Zero),
            }, new Vector3(0f, -0.045f, 0f)),
            GearKind.Earrings => (new[]
            {
                new GearShapePart(new Vector3(0.020f, 0.030f, 0.018f), new Vector3(-0.055f, 0f, 0f)),
                new GearShapePart(new Vector3(0.020f, 0.030f, 0.018f), new Vector3( 0.055f, 0f, 0f)),
            }, Vector3.Zero),
            GearKind.Bracelets => (new[]
            {
                new GearShapePart(new Vector3(0.028f, 0.020f, 0.030f), new Vector3(-0.050f, 0f, 0f)),
                new GearShapePart(new Vector3(0.028f, 0.020f, 0.030f), new Vector3( 0.050f, 0f, 0f)),
            }, Vector3.Zero),
            GearKind.Ring => (new[]
            {
                new GearShapePart(new Vector3(0.024f, 0.014f, 0.024f), Vector3.Zero),
            }, Vector3.Zero),
            _ => (new[]
            {
                new GearShapePart(new Vector3(0.035f, 0.035f, 0.035f), Vector3.Zero),
            }, Vector3.Zero),
        };
    }

    private static Vector3 ComputeGearShapeHalf(GearShapePart[] parts)
    {
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);

        foreach (var p in parts)
        {
            var half = RotatedLocalHalfExtent(p.Rotation, p.Half);
            min = Vector3.Min(min, p.Center - half);
            max = Vector3.Max(max, p.Center + half);
        }

        return new Vector3(
            MathF.Max(MathF.Abs(min.X), MathF.Abs(max.X)),
            MathF.Max(MathF.Abs(min.Y), MathF.Abs(max.Y)),
            MathF.Max(MathF.Abs(min.Z), MathF.Abs(max.Z)));
    }

    private static Vector3 RotatedLocalHalfExtent(Quaternion rot, Vector3 half)
    {
        var x = Vector3.Transform(Vector3.UnitX, rot);
        var y = Vector3.Transform(Vector3.UnitY, rot);
        var z = Vector3.Transform(Vector3.UnitZ, rot);
        return new Vector3(
            MathF.Abs(x.X) * half.X + MathF.Abs(y.X) * half.Y + MathF.Abs(z.X) * half.Z,
            MathF.Abs(x.Y) * half.X + MathF.Abs(y.Y) * half.Y + MathF.Abs(z.Y) * half.Z,
            MathF.Abs(x.Z) * half.X + MathF.Abs(y.Z) * half.Y + MathF.Abs(z.Z) * half.Z);
    }

    private static void ApplyCloneDrawScale(Clone c, DrawObject* drawObj)
    {
        if (drawObj == null) return;
        var s = c.SourceScale;
        if (s.X <= 0f || s.Y <= 0f || s.Z <= 0f) return;
        if (MathF.Abs(s.X - 1f) < 0.0001f &&
            MathF.Abs(s.Y - 1f) < 0.0001f &&
            MathF.Abs(s.Z - 1f) < 0.0001f)
            return;

        // Already at the target scale: skip the write AND the notify. This is called every
        // frame from the render hook, and NotifyTransformChanged from inside the render pass
        // is the prime suspect for the recurring skeleton-list crash — don't ring the bell
        // when nothing changed.
        var cur = drawObj->Scale;
        if (MathF.Abs(cur.X - s.X) < 0.0005f &&
            MathF.Abs(cur.Y - s.Y) < 0.0005f &&
            MathF.Abs(cur.Z - s.Z) < 0.0005f)
            return;

        drawObj->Scale = s;
        drawObj->NotifyTransformChanged();
    }

    private static bool IsExpectedCloneSkeleton(Clone c, SkeletonAccess skel)
    {
        if (c.ExpectedSkeletonSignature == 0)
            return true;
        if (skel.BoneCount != c.ExpectedSkeletonBoneCount ||
            skel.ParentCount != c.ExpectedSkeletonParentCount)
            return false;
        return ComputeSkeletonSignature(skel) == c.ExpectedSkeletonSignature;
    }

    private static int ComputeSkeletonSignature(SkeletonAccess skel)
    {
        unchecked
        {
            var hash = 17;
            var n = Math.Min(skel.BoneCount, skel.ParentCount);
            hash = hash * 31 + skel.BoneCount;
            hash = hash * 31 + skel.ParentCount;
            for (int i = 0; i < n; i++)
            {
                hash = hash * 31 + skel.HavokSkeleton->ParentIndices[i];
                var name = skel.HavokSkeleton->Bones[i].Name.String;
                hash = hash * 31 + (name?.GetHashCode(StringComparison.Ordinal) ?? 0);
            }
            return hash == 0 ? 1 : hash;
        }
    }

    private bool IsCloneSkeletonCompatible(Clone c, SkeletonAccess skel)
    {
        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        if (!IsValidBoneIndex(c.LimbIndex, n))
        {
            log.Warning($"Dismember: clone idx={c.ObjectIndex} limb index {c.LimbIndex} invalid after skeleton change; dropping");
            return false;
        }

        if (c.LimbSnapshot != null)
        {
            foreach (var s in c.LimbSnapshot)
            {
                if (!IsValidBoneIndex(s.Idx, n))
                {
                    log.Warning($"Dismember: clone idx={c.ObjectIndex} snapshot index {s.Idx} invalid after skeleton change; dropping");
                    return false;
                }
            }
        }

        if (c.Rig != null)
        {
            foreach (var rb in c.Rig.Bodies)
            {
                if (!IsValidBoneIndex(rb.BoneIndex, n))
                {
                    log.Warning($"Dismember: clone idx={c.ObjectIndex} rig index {rb.BoneIndex} invalid after skeleton change; dropping");
                    return false;
                }
            }

            foreach (var idx in c.Rig.BoneIndices)
            {
                if (!IsValidBoneIndex(idx, n))
                {
                    log.Warning($"Dismember: clone idx={c.ObjectIndex} rig set index {idx} invalid after skeleton change; dropping");
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsValidBoneIndex(int index, int count)
        => index >= 0 && index < count;

    private LimbRig? BuildLimbRig(SkeletonAccess skel, Clone c, IReadOnlyList<int> boundaryRoots)
    {
        if (simulation == null) return null;
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return null;

        var skelPos = new Vector3(
            skeleton->Transform.Position.X,
            skeleton->Transform.Position.Y,
            skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X,
            skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z,
            skeleton->Transform.Rotation.W));

        var defs = GetRagdollBoneDefs();
        var selected = new List<RagdollController.RagdollBoneDef>();
        foreach (var def in defs)
        {
            if (!IsLimbRigRole(def.AnatomicalRole) || def.SoftBody)
                continue;
            var idx = boneService.ResolveBoneIndex(skel, def.Name);
            if (idx < 0 || !IsPhysicsPieceBone(skel, idx, c.LimbIndex, boundaryRoots))
                continue;
            selected.Add(def);
        }

        if (selected.Count < 1)
        {
            selected = BuildGenericPieceDefs(skel, c.LimbIndex, boundaryRoots);
            defs = selected.ToArray();
        }

        if (selected.Count < 1)
            return null;

        var rig = new LimbRig();
        var bodyByName = new Dictionary<string, LimbBody>();
        var worldPositions = new Dictionary<string, Vector3>();
        var worldRotations = new Dictionary<string, Quaternion>();

        foreach (var def in selected)
        {
            var idx = boneService.ResolveBoneIndex(skel, def.Name);
            ref var mt = ref skel.Pose->ModelPose.Data[idx];
            var modelPos = new Vector3(mt.Translation.X, mt.Translation.Y, mt.Translation.Z);
            var modelRot = Quaternion.Normalize(new Quaternion(mt.Rotation.X, mt.Rotation.Y, mt.Rotation.Z, mt.Rotation.W));
            worldPositions[def.Name] = skelPos + Vector3.Transform(modelPos, skelRot);
            worldRotations[def.Name] = Quaternion.Normalize(skelRot * modelRot);
        }

        foreach (var def in selected)
        {
            var idx = boneService.ResolveBoneIndex(skel, def.Name);
            var boneWorldPos = worldPositions[def.Name];
            var boneWorldRot = worldRotations[def.Name];

            var segment = Vector3.Zero;
            var hasSegment = false;
            var childName = FindSelectedChild(def.Name, selected);
            if (childName != null && worldPositions.TryGetValue(childName, out var childWorldPos))
            {
                segment = childWorldPos - boneWorldPos;
                hasSegment = segment.LengthSquared() > 1e-6f;
            }
            else if (TryFindChildWorldPos(skel, skelPos, skelRot, def.Name, defs, c.LimbIndex, out childWorldPos))
            {
                segment = childWorldPos - boneWorldPos;
                hasSegment = segment.LengthSquared() > 1e-6f;
            }
            else if (def.ParentName != null && worldPositions.TryGetValue(def.ParentName, out var parentWorldPos))
            {
                segment = boneWorldPos - parentWorldPos;
                hasSegment = segment.LengthSquared() > 1e-6f;
            }

            var bodyHalfLength = ResolveBodyHalfLength(def);
            var bodyCenter = boneWorldPos;
            var bodyRot = boneWorldRot;
            var segmentHalfLength = 0f;
            if (hasSegment)
            {
                var segmentLength = segment.Length();
                var axis = segment / segmentLength;
                segmentHalfLength = MathF.Min(bodyHalfLength, MathF.Max(0f, segmentLength * 0.45f));
                bodyCenter = boneWorldPos + axis * segmentHalfLength;
                bodyRot = CreateCapsuleRotation(segment, boneWorldRot);
            }

            var mass = MathF.Max(0.05f, def.Mass);
            var shapeIndex = CreateRigShape(def, bodyHalfLength, mass, out var inertia);
            rig.Shapes.Add(shapeIndex);

            var handle = simulation.Bodies.Add(BodyDescription.CreateDynamic(
                new RigidPose(bodyCenter, bodyRot),
                default(BodyVelocity),
                inertia,
                new CollidableDescription(shapeIndex, 0.04f),
                new BodyActivityDescription(0.01f)));
            SeedBodyVelocity(handle, c, def.Name);

            var rb = new LimbBody
            {
                BoneIndex = idx,
                Name = def.Name,
                Body = handle,
                BodyToBoneRotation = Quaternion.Normalize(Quaternion.Inverse(bodyRot) * boneWorldRot),
                SegmentHalfLength = segmentHalfLength,
                Def = def,
            };
            rig.Bodies.Add(rb);
            rig.BoneIndices.Add(idx);
            bodyByName[def.Name] = rb;
        }

        foreach (var rb in rig.Bodies)
        {
            if (rb.Def.ParentName == null || !bodyByName.TryGetValue(rb.Def.ParentName, out var parent))
                continue;

            rig.ConnectedPairs.Add(AddConnectedPair(rb.Body, parent.Body));
            if (parent.Def.ParentName != null && bodyByName.TryGetValue(parent.Def.ParentName, out var grandParent))
                rig.ConnectedPairs.Add(AddConnectedPair(rb.Body, grandParent.Body));

            AddLimbRigConstraint(rb, parent, worldPositions);
        }

        log.Info($"Dismember: local rig idx={c.ObjectIndex} bone={c.LimbRootBone} bodies={rig.Bodies.Count}");
        return rig;
    }

    private LimbRig? BuildHeadRig(SkeletonAccess skel, Clone c)
    {
        if (simulation == null || c.LimbIndex < 0) return null;
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return null;

        var skelPos = new Vector3(
            skeleton->Transform.Position.X,
            skeleton->Transform.Position.Y,
            skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X,
            skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z,
            skeleton->Transform.Rotation.W));

        ref var mt = ref skel.Pose->ModelPose.Data[c.LimbIndex];
        var modelPos = new Vector3(mt.Translation.X, mt.Translation.Y, mt.Translation.Z);
        var modelRot = Quaternion.Normalize(new Quaternion(mt.Rotation.X, mt.Rotation.Y, mt.Rotation.Z, mt.Rotation.W));
        var boneWorldPos = skelPos + Vector3.Transform(modelPos, skelRot);
        var boneWorldRot = Quaternion.Normalize(skelRot * modelRot);

        var def = ResolveHeadDef();
        // Head shape: a faceted convex hull roughly following the head's contour — flatter face,
        // fuller back of skull, brow/cheek/jaw, a chin and a nose bump. Unlike a sphere it has flat
        // regions, so a rolling head settles on the cheek/back instead of rolling forever; unlike the
        // old box it still tumbles naturally and isn't oversized (no floating). ~2 dozen points, cheap.
        var s = MathF.Max(0.2f, HeadShapeScale);
        var hullPoints = BuildHeadHullPoints(0.072f * s, 0.090f * s, 0.082f * s);
        var hull = new ConvexHull((Span<Vector3>)hullPoints, bufferPool!, out var hullCenter);
        var shape = simulation.Shapes.Add(hull);
        var inertia = hull.ComputeInertia(MathF.Max(1f, def.Mass));

        // Hull is in the head-bone frame (origin = bone). Place the body at its centroid; the bone
        // reconstructs at centroid - up*centerOffset, so HeadShapeDrop sinks the visible head if the
        // collision rests higher than the mesh (kills floating).
        var centerOffset = hullCenter.Y + HeadShapeDrop;
        var center = boneWorldPos + Vector3.Transform(hullCenter, boneWorldRot);
        var handle = simulation.Bodies.Add(BodyDescription.CreateDynamic(
            new RigidPose(center, boneWorldRot),
            default(BodyVelocity),
            inertia,
            new CollidableDescription(shape, 0.04f),
            new BodyActivityDescription(0.01f)));
        SeedBodyVelocity(handle, c, c.LimbRootBone);

        var rig = new LimbRig();
        rig.Shapes.Add(shape);
        rig.Bodies.Add(new LimbBody
        {
            BoneIndex = c.LimbIndex,
            Name = c.LimbRootBone,
            Body = handle,
            BodyToBoneRotation = Quaternion.Identity,
            SegmentHalfLength = centerOffset,
            Def = def,
        });
        rig.BoneIndices.Add(c.LimbIndex);
        log.Info($"Dismember: head rig idx={c.ObjectIndex}");
        return rig;
    }

    // Head contour as a smooth egg in the head-bone frame (origin = head bone ~ skull center, +Y up
    // to crown, +Z forward/face, +X right). Rings on an ellipsoid: rounded crown, tapered chin (so it
    // rolls then settles like an egg), face side (+Z) slightly flattened, plus a nose bump. Enough
    // points to roll; the taper/face/nose give it places to settle.
    private static Vector3[] BuildHeadHullPoints(float rx, float ry, float rz)
    {
        const int rings = 5, seg = 12;
        var p = new List<Vector3>(rings * seg + 4);
        for (int r = 1; r < rings; r++)
        {
            float t = r / (float)rings;                  // 0..1 bottom->top
            float y = -ry + 2f * ry * t;                 // chin .. crown
            float prof = MathF.Sin(MathF.PI * t);        // 0 at poles, 1 at middle
            float taper = 0.6f + 0.4f * t;               // narrower toward the chin
            float ring = prof * taper;
            for (int s = 0; s < seg; s++)
            {
                float a = (s / (float)seg) * MathF.Tau;
                float x = MathF.Cos(a) * rx * ring;
                float z = MathF.Sin(a) * rz * ring;
                if (z > 0f) z *= 0.82f;                   // flatten the face
                p.Add(new Vector3(x, y, z));
            }
        }
        p.Add(new Vector3(0f, ry, -0.05f * rz));          // crown (slightly back)
        p.Add(new Vector3(0f, -ry, 0.10f * rz));          // chin tip (slightly forward)
        p.Add(new Vector3(0f, -0.15f * ry, rz * 1.02f));  // nose bump
        return p.ToArray();
    }

    private void DriveLimbRig(SkeletonAccess skel, Clone c)
    {
        if (simulation == null || c.Rig == null) return;
        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return;

        var skelPos = new Vector3(
            skeleton->Transform.Position.X,
            skeleton->Transform.Position.Y,
            skeleton->Transform.Position.Z);
        var skelRot = Quaternion.Normalize(new Quaternion(
            skeleton->Transform.Rotation.X,
            skeleton->Transform.Rotation.Y,
            skeleton->Transform.Rotation.Z,
            skeleton->Transform.Rotation.W));
        var skelRotInv = Quaternion.Inverse(skelRot);

        var result = new BoneModificationResult(skel.BoneCount);
        for (int i = 0; i < skel.BoneCount; i++)
        {
            ref var m = ref skel.Pose->ModelPose.Data[i];
            result.OriginalPositions[i] = new Vector3(m.Translation.X, m.Translation.Y, m.Translation.Z);
            result.OriginalRotations[i] = Quaternion.Normalize(new Quaternion(m.Rotation.X, m.Rotation.Y, m.Rotation.Z, m.Rotation.W));
        }

        foreach (var rb in c.Rig.Bodies)
        {
            var body = simulation.Bodies.GetBodyReference(rb.Body);
            var boneWorldRot = Quaternion.Normalize(body.Pose.Orientation * rb.BodyToBoneRotation);
            var boneWorldPos = body.Pose.Position;
            if (rb.SegmentHalfLength > 0)
            {
                var yAxis = Vector3.Transform(Vector3.UnitY, body.Pose.Orientation);
                boneWorldPos -= yAxis * rb.SegmentHalfLength;
            }

            var modelPos = Vector3.Transform(boneWorldPos - skelPos, skelRotInv);
            var modelRot = Quaternion.Normalize(skelRotInv * boneWorldRot);
            boneService.WriteBoneTransform(skel, rb.BoneIndex, modelPos, modelRot, result);
        }

        if (c.KeepTimelineRunning && IsHeadLimb(c.LimbRootBone))
            boneService.PropagateToPartialSkeletons(skel, c.LimbIndex, "j_kao", result);

        for (int i = 0; i < skel.BoneCount && i < skel.ParentCount; i++)
        {
            if (c.Rig.BoneIndices.Contains(i) || !IsDescendantOrSelf(skel, i, c.LimbIndex))
                continue;

            var parentIdx = skel.HavokSkeleton->ParentIndices[i];
            if (parentIdx < 0 || parentIdx >= skel.BoneCount || !result.HasAccumulated[parentIdx])
                continue;

            var parentDelta = result.AccumulatedDeltas[parentIdx];
            var parentOrigPos = result.OriginalPositions[parentIdx];
            ref var parentModel = ref skel.Pose->ModelPose.Data[parentIdx];
            var parentNewPos = new Vector3(parentModel.Translation.X, parentModel.Translation.Y, parentModel.Translation.Z);

            var relPos = result.OriginalPositions[i] - parentOrigPos;
            relPos = Vector3.Transform(relPos, parentDelta);
            var newPos = parentOrigPos + relPos + (parentNewPos - parentOrigPos);
            var newRot = Quaternion.Normalize(parentDelta * result.OriginalRotations[i]);

            boneService.WriteBoneTransform(skel, i, newPos, newRot, result);
        }
    }

    private static RagdollController.RagdollBoneDef[] GetRagdollBoneDefs() => RagdollController.DefaultBoneDefs;

    private bool IsHumanoidSkeleton(SkeletonAccess skel)
    {
        foreach (var bone in HumanoidSignatureBones)
            if (boneService.ResolveBoneIndex(skel, bone) < 0)
                return false;
        return true;
    }

    private List<string> BuildGenericEnemyCandidates(SkeletonAccess skel)
    {
        var result = new List<string>();
        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        if (n < 2) return result;

        var positions = ReadModelPositions(skel, n);
        var children = BuildChildren(skel, n);
        var (distToParent, longestChild, maxSegment) = MeasureSkeletonSegments(skel, positions, children, n);
        var minSegment = Math.Clamp(maxSegment * 0.06f, 0.02f, 0.08f);
        var subtreeCounts = ComputeSubtreeCounts(children);

        for (var i = 1; i < n; i++)
        {
            var parent = skel.HavokSkeleton->ParentIndices[i];
            if (parent < 0 || parent >= n) continue;
            if (subtreeCounts[i] <= 1) continue;
            if (subtreeCounts[i] > n * 0.55f) continue;
            if (distToParent[i] < minSegment && longestChild[i] < minSegment) continue;
            if (children[parent].Count == 1 && subtreeCounts[i] > n * 0.35f) continue;

            var name = BoneName(skel, i);
            if (!string.IsNullOrEmpty(name))
                result.Add(name);
        }

        result.Sort((a, b) =>
        {
            var ai = boneService.ResolveBoneIndex(skel, a);
            var bi = boneService.ResolveBoneIndex(skel, b);
            var ac = ai >= 0 ? subtreeCounts[ai] : 0;
            var bc = bi >= 0 ? subtreeCounts[bi] : 0;
            return bc.CompareTo(ac);
        });
        return result;
    }

    private List<RagdollController.RagdollBoneDef> BuildGenericPieceDefs(
        SkeletonAccess skel,
        int limbRoot,
        IReadOnlyList<int> boundaryRoots)
    {
        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        var result = new List<RagdollController.RagdollBoneDef>();
        if (limbRoot < 0 || limbRoot >= n) return result;

        var positions = ReadModelPositions(skel, n);
        var children = BuildChildren(skel, n);
        var (distToParent, longestChild, maxSegment) = MeasureSkeletonSegments(skel, positions, children, n);
        var minSegment = Math.Clamp(maxSegment * 0.06f, 0.02f, 0.08f);

        var selected = new bool[n];
        for (var i = 0; i < n; i++)
        {
            if (!IsPhysicsPieceBone(skel, i, limbRoot, boundaryRoots))
                continue;
            if (i == limbRoot || longestChild[i] >= minSegment || distToParent[i] >= minSegment)
                selected[i] = true;
        }

        string? SelectedAncestorName(int i)
        {
            var p = skel.HavokSkeleton->ParentIndices[i];
            while (p >= 0 && p < n)
            {
                if (selected[p]) return BoneName(skel, p);
                if (p == limbRoot) break;
                p = skel.HavokSkeleton->ParentIndices[p];
            }
            return null;
        }

        for (var i = 0; i < n; i++)
        {
            if (!selected[i]) continue;
            var name = BoneName(skel, i);
            if (string.IsNullOrEmpty(name)) continue;

            var segLen = MathF.Max(minSegment, MathF.Max(longestChild[i], distToParent[i]));
            var radius = Math.Clamp(segLen * 0.28f, 0.02f, 0.18f);
            result.Add(new RagdollController.RagdollBoneDef
            {
                Name = name,
                ParentName = i == limbRoot ? null : SelectedAncestorName(i),
                CapsuleRadius = radius,
                CapsuleHalfLength = segLen * 0.45f,
                Mass = Math.Clamp(segLen * 20f, 0.5f, 12f),
                SwingLimit = 0.6f,
                Joint = RagdollController.JointType.Ball,
                TwistMinAngle = -0.35f,
                TwistMaxAngle = 0.35f,
                AnatomicalRole = SkeletonBoneRole.Generic,
                ColliderShape = RagdollController.RagdollColliderShape.Capsule,
                BoxHalfExtents = new Vector3(radius, segLen * 0.45f, radius),
            });
        }

        return result;
    }

    private static List<string> PickRandom(List<string> candidates, int count)
    {
        for (var i = candidates.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (candidates[i], candidates[j]) = (candidates[j], candidates[i]);
        }
        if (count >= candidates.Count) return candidates;
        return candidates.GetRange(0, count);
    }

    private List<string> PickRandomNonOverlapping(SkeletonAccess skel, List<string> candidates, int count)
    {
        var shuffled = PickRandom(candidates, candidates.Count);
        var result = new List<string>();
        foreach (var bone in shuffled)
        {
            var idx = boneService.ResolveBoneIndex(skel, bone);
            if (idx < 0) continue;

            var overlaps = false;
            foreach (var existing in result)
            {
                var existingIdx = boneService.ResolveBoneIndex(skel, existing);
                if (existingIdx < 0) continue;
                if (IsDescendantOrSelf(skel, idx, existingIdx) || IsDescendantOrSelf(skel, existingIdx, idx))
                {
                    overlaps = true;
                    break;
                }
            }

            if (overlaps) continue;
            result.Add(bone);
            if (result.Count >= count) break;
        }
        return result;
    }

    private static Vector3[] ReadModelPositions(SkeletonAccess skel, int count)
    {
        var result = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            ref var mt = ref skel.Pose->ModelPose.Data[i];
            result[i] = new Vector3(mt.Translation.X, mt.Translation.Y, mt.Translation.Z);
        }
        return result;
    }

    private static List<int>[] BuildChildren(SkeletonAccess skel, int count)
    {
        var children = new List<int>[count];
        for (var i = 0; i < count; i++)
            children[i] = new List<int>();

        for (var i = 1; i < count; i++)
        {
            var parent = skel.HavokSkeleton->ParentIndices[i];
            if (parent >= 0 && parent < count)
                children[parent].Add(i);
        }
        return children;
    }

    private static (float[] DistToParent, float[] LongestChild, float MaxSegment) MeasureSkeletonSegments(
        SkeletonAccess skel,
        Vector3[] positions,
        List<int>[] children,
        int count)
    {
        var distToParent = new float[count];
        var longestChild = new float[count];
        var maxSegment = 0f;

        for (var i = 1; i < count; i++)
        {
            var parent = skel.HavokSkeleton->ParentIndices[i];
            if (parent < 0 || parent >= count) continue;
            var dist = Vector3.Distance(positions[i], positions[parent]);
            distToParent[i] = dist;
            if (dist > maxSegment) maxSegment = dist;
        }

        for (var i = 0; i < count; i++)
            foreach (var child in children[i])
                if (distToParent[child] > longestChild[i])
                    longestChild[i] = distToParent[child];

        return (distToParent, longestChild, maxSegment);
    }

    private static int[] ComputeSubtreeCounts(List<int>[] children)
    {
        var counts = new int[children.Length];
        int Count(int i)
        {
            var total = 1;
            foreach (var child in children[i])
                total += Count(child);
            counts[i] = total;
            return total;
        }
        Count(0);
        return counts;
    }

    private static string BoneName(SkeletonAccess skel, int index)
    {
        if (index < 0 || index >= skel.BoneCount)
            return string.Empty;
        return skel.HavokSkeleton->Bones[index].Name.String ?? string.Empty;
    }

    private RagdollController.RagdollBoneDef ResolveHeadDef()
    {
        foreach (var def in GetRagdollBoneDefs())
            if (string.Equals(def.Name, "j_kao", StringComparison.Ordinal))
                return def;

        foreach (var def in RagdollController.DefaultBoneDefs)
            if (string.Equals(def.Name, "j_kao", StringComparison.Ordinal))
                return def;

        return new RagdollController.RagdollBoneDef
        {
            Name = "j_kao",
            CapsuleRadius = 0.08f,
            CapsuleHalfLength = 0.04f,
            Mass = 3.5f,
            AnatomicalRole = SkeletonBoneRole.Head,
        };
    }

    private static bool IsLimbRigRole(SkeletonBoneRole role)
        => role is SkeletonBoneRole.Shoulder
            or SkeletonBoneRole.Elbow
            or SkeletonBoneRole.Hand
            or SkeletonBoneRole.Hip
            or SkeletonBoneRole.Knee
            or SkeletonBoneRole.Ankle
            or SkeletonBoneRole.Foot;

    private static string? FindSelectedChild(string parentName, List<RagdollController.RagdollBoneDef> defs)
    {
        foreach (var def in defs)
            if (string.Equals(def.ParentName, parentName, StringComparison.Ordinal))
                return def.Name;
        return null;
    }

    private bool TryFindChildWorldPos(
        SkeletonAccess skel,
        Vector3 skelPos,
        Quaternion skelRot,
        string parentName,
        RagdollController.RagdollBoneDef[] defs,
        int limbRoot,
        out Vector3 worldPos)
    {
        foreach (var def in defs)
        {
            if (!string.Equals(def.ParentName, parentName, StringComparison.Ordinal))
                continue;
            var idx = boneService.ResolveBoneIndex(skel, def.Name);
            if (idx < 0 || !IsDescendantOrSelf(skel, idx, limbRoot))
                continue;
            ref var mt = ref skel.Pose->ModelPose.Data[idx];
            var modelPos = new Vector3(mt.Translation.X, mt.Translation.Y, mt.Translation.Z);
            worldPos = skelPos + Vector3.Transform(modelPos, skelRot);
            return true;
        }

        worldPos = default;
        return false;
    }

    private TypedIndex CreateRigShape(RagdollController.RagdollBoneDef def, float bodyHalfLength, float mass, out BodyInertia inertia)
    {
        if (def.ColliderShape == RagdollController.RagdollColliderShape.Box)
        {
            var extents = ResolveBoxHalfExtents(def, bodyHalfLength) * RigVolumeScale(def.AnatomicalRole);
            var box = new Box(extents.X * 2f, extents.Y * 2f, extents.Z * 2f);
            inertia = box.ComputeInertia(mass);
            return simulation!.Shapes.Add(box);
        }

        var radius = MathF.Max(MinRigRadius(def.AnatomicalRole), def.CapsuleRadius * RigVolumeScale(def.AnatomicalRole));
        var capsule = new Capsule(radius, bodyHalfLength * 2f * 1.1f);
        inertia = capsule.ComputeInertia(mass);
        return simulation!.Shapes.Add(capsule);
    }

    private static float RigVolumeScale(SkeletonBoneRole role)
        => role is SkeletonBoneRole.Shoulder
            or SkeletonBoneRole.Elbow
            or SkeletonBoneRole.Hand
            ? 1.55f
            : 1.35f;

    private static float MinRigRadius(SkeletonBoneRole role)
        => role is SkeletonBoneRole.Shoulder
            or SkeletonBoneRole.Elbow
            or SkeletonBoneRole.Hand
            ? 0.038f
            : 0.045f;

    private void AddLimbRigConstraint(LimbBody child, LimbBody parent, Dictionary<string, Vector3> worldPositions)
    {
        if (simulation == null) return;
        var childBody = simulation.Bodies.GetBodyReference(child.Body);
        var parentBody = simulation.Bodies.GetBodyReference(parent.Body);
        var anchorWorld = worldPositions.TryGetValue(child.Name, out var anchor) ? anchor : childBody.Pose.Position;

        var childLocalAnchor = Vector3.Transform(anchorWorld - childBody.Pose.Position, Quaternion.Inverse(childBody.Pose.Orientation));
        var parentLocalAnchor = Vector3.Transform(anchorWorld - parentBody.Pose.Position, Quaternion.Inverse(parentBody.Pose.Orientation));

        var childSeg = NormalizeOrFallback(Vector3.Transform(Vector3.UnitY, childBody.Pose.Orientation), Vector3.UnitY);
        var parentSeg = NormalizeOrFallback(Vector3.Transform(Vector3.UnitY, parentBody.Pose.Orientation), Vector3.UnitY);
        var jointSpring = new SpringSettings(18f, 1f);
        var limitSpring = new SpringSettings(10f, 1f);

        simulation.Solver.Add(child.Body, parent.Body, new BallSocket
        {
            LocalOffsetA = childLocalAnchor,
            LocalOffsetB = parentLocalAnchor,
            SpringSettings = jointSpring,
        });

        if (child.Def.Joint == RagdollController.JointType.Hinge)
        {
            var hingeAxis = ComputeHingeAxis(childSeg);
            var forward = ComputeHingeForward(hingeAxis, parentSeg, childSeg);

            simulation.Solver.Add(child.Body, parent.Body, new SwingLimit
            {
                AxisLocalA = Vector3.Normalize(Vector3.Transform(childSeg, Quaternion.Inverse(childBody.Pose.Orientation))),
                AxisLocalB = Vector3.Normalize(Vector3.Transform(forward, Quaternion.Inverse(parentBody.Pose.Orientation))),
                MaximumSwingAngle = MathF.Max(0.05f, child.Def.SwingLimit),
                SpringSettings = limitSpring,
            });

            simulation.Solver.Add(child.Body, parent.Body, new AngularHinge
            {
                LocalHingeAxisA = Vector3.Normalize(Vector3.Transform(hingeAxis, Quaternion.Inverse(childBody.Pose.Orientation))),
                LocalHingeAxisB = Vector3.Normalize(Vector3.Transform(hingeAxis, Quaternion.Inverse(parentBody.Pose.Orientation))),
                SpringSettings = new SpringSettings(8f, 1f),
            });
        }
        else if (child.Def.SwingLimit > 0)
        {
            simulation.Solver.Add(child.Body, parent.Body, new SwingLimit
            {
                AxisLocalA = Vector3.Normalize(Vector3.Transform(childSeg, Quaternion.Inverse(childBody.Pose.Orientation))),
                AxisLocalB = Vector3.Normalize(Vector3.Transform(childSeg, Quaternion.Inverse(parentBody.Pose.Orientation))),
                MaximumSwingAngle = child.Def.SwingLimit,
                SpringSettings = limitSpring,
            });
        }

        if (child.Def.TwistMinAngle != 0 || child.Def.TwistMaxAngle != 0)
        {
            var refDir = ComputeTwistReference(childSeg);
            var twistBasis = CreateTwistBasis(childSeg, refDir);
            simulation.Solver.Add(child.Body, parent.Body, new TwistLimit
            {
                LocalBasisA = Quaternion.Normalize(Quaternion.Inverse(childBody.Pose.Orientation) * twistBasis),
                LocalBasisB = Quaternion.Normalize(Quaternion.Inverse(parentBody.Pose.Orientation) * twistBasis),
                MinimumAngle = child.Def.TwistMinAngle,
                MaximumAngle = child.Def.TwistMaxAngle,
                SpringSettings = limitSpring,
            });
        }

        simulation.Solver.Add(child.Body, parent.Body, new AngularMotor
        {
            TargetVelocityLocalA = Vector3.Zero,
            Settings = new MotorSettings(float.MaxValue, 0.25f),
        });
    }

    private (int, int) AddConnectedPair(BodyHandle a, BodyHandle b)
    {
        var lo = Math.Min(a.Value, b.Value);
        var hi = Math.Max(a.Value, b.Value);
        var pair = (lo, hi);
        connectedPairs.Add(pair);
        return pair;
    }

    // Hide the clone's main/off-hand weapons (separate draw objects not affected by collapsing body
    // bones) so they don't float next to the limb.
    private void HideWeapons(Clone c)
    {
        var character = (Character*)c.Chara;
        var main = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.MainHand).DrawObject;
        var off = character->DrawData.Weapon(DrawDataContainer.WeaponSlot.OffHand).DrawObject;
        if (main != null) main->Scale = Vector3.Zero;
        if (off != null) off->Scale = Vector3.Zero;
    }

    private void ApplyDeferredGlamour(Clone c)
    {
        if (c.GlamourBase64 == null || c.GlamourSyncFailed) return;

        var obj = (GameObject*)c.Chara;
        var drawObject = (nint)obj->DrawObject;
        if (c.GlamourApplyAccepted && drawObject != nint.Zero)
        {
            if (drawObject != c.GlamourObservedDrawObject)
            {
                // Race/body/face changes rebuild the DrawObject asynchronously after ApplyState has
                // already returned success. Start the stability window again on the replacement.
                c.GlamourObservedDrawObject = drawObject;
                c.GlamourStableDrawFrames = 0;
            }
            else
            {
                c.GlamourStableDrawFrames++;
            }

            if (IsDeferredGlamourReady(c))
            {
                c.GlamourBase64 = null;
                c.SettleFrames = Math.Max(c.SettleFrames, 8);
                log.Info($"Dismember: glamour synchronized idx={obj->ObjectIndex}");
                return;
            }
        }

        if (c.GlamourFramesUntil > 0) { c.GlamourFramesUntil--; return; }
        if (c.GlamourFramesUntil <= 0 && c.GlamourAttemptsLeft > 0)
        {
            var objectIndex = (int)obj->ObjectIndex;
            var ok = glamourerIpc.ApplyStateBase64(c.GlamourBase64, objectIndex);
            c.GlamourAttemptsLeft--;
            if (ok)
            {
                if (!c.GlamourApplyAccepted)
                {
                    c.GlamourApplyAccepted = true;
                    c.GlamourObservedDrawObject = (nint)obj->DrawObject;
                    c.GlamourStableDrawFrames = 0;
                }
                // Re-apply while waiting. Once the asynchronous redraw has installed its new
                // DrawObject, a subsequent application updates that final object in-place.
                c.GlamourFramesUntil = c.GlamourAttemptsLeft > 0
                    ? GlamourRetryFrames
                    : GlamourFinalGraceFrames;
            }
            else c.GlamourFramesUntil = GlamourRetryFrames;
        }

        if (c.GlamourAttemptsLeft <= 0 && c.GlamourFramesUntil <= 0 && !IsDeferredGlamourReady(c))
        {
            if(c.Override is { } failed && !c.Armed)
            {
                // Retry the same hidden actor through the normal glamour handshake.
                // The original hasn't been stripped at this point.
                ReleaseOverride(failed.Collection);
                c.Override=null;
                c.GlamourApplyAccepted=false;
                c.GlamourStableDrawFrames=0;
                c.GlamourAttemptsLeft=12;
                c.GlamourFramesUntil=1;
                log.Warning("GearDrop: retrying original garment after material mismatch");
                return;
            }
            c.GlamourSyncFailed = true;
            log.Warning($"Dismember: glamour did not reach the rendered clone idx={obj->ObjectIndex}; " +
                $"slot={c.GearKeepModelSlot}, accepted={c.GlamourApplyAccepted}, stableFrames={c.GlamourStableDrawFrames}; " +
                "retiring clone");
        }
    }

    private bool IsDeferredGlamourReady(Clone c)
    {
        if (!c.GlamourApplyAccepted || c.GlamourStableDrawFrames < GlamourDrawStableFrames)
            return false;

        if (c.GearKeepModelSlot >= 0 && !string.IsNullOrEmpty(c.GearExpectedAppearanceSignature))
        {
            var actual = GetModelAppearanceSignature(GetKeptModel(c));
            if(c.Override is { } binding) return OverrideMatches(binding,c.GearExpectedAppearanceSignature,actual);
            return string.Equals(actual, c.GearExpectedAppearanceSignature, StringComparison.OrdinalIgnoreCase);
        }

        // Limb clones do not have a single equipment slot to verify. Give an asynchronous redraw a
        // wider quiet window, then let the existing skeleton compatibility checks validate the result.
        return c.GlamourStableDrawFrames >= GlamourFallbackStableFrames;
    }

    private static bool IsHeadLimb(string limbRootBone)
        => string.Equals(limbRootBone, "j_kao", StringComparison.OrdinalIgnoreCase);

    private static void WriteCloneName(GameObject* obj, int objectIndex)
    {
        var suffix = Math.Abs(objectIndex) % (26 * 26);
        var first = (char)('A' + suffix / 26);
        var second = (char)('a' + suffix % 26);
        var nameBytes = Encoding.UTF8.GetBytes($"Mirror {first}{second}");
        for (int j = 0; j < 64; j++)
            obj->Name[j] = j < nameBytes.Length && j < 63 ? nameBytes[j] : (byte)0;
    }

    // Collapse every bone outside this clone's visible piece. If a child piece is also selected,
    // keep that child root as the parent's distal cut support and collapse only its descendants.
    private void HideAllButLimb(SkeletonAccess skel, int limbIdx, IReadOnlyList<int> boundaryRoots)
    {
        var pose = skel.Pose;
        ref var lm = ref pose->ModelPose.Data[limbIdx];
        var cx = lm.Translation.X;
        var cy = lm.Translation.Y;
        var cz = lm.Translation.Z;

        var n = Math.Min(skel.BoneCount, skel.ParentCount);
        for (int i = 0; i < n; i++)
        {
            if (IsSupportedPieceBone(skel, i, limbIdx, boundaryRoots)) continue;
            var collapseX = cx;
            var collapseY = cy;
            var collapseZ = cz;
            var boundaryRoot = FindContainingStrictRoot(skel, i, boundaryRoots);
            if (boundaryRoot >= 0)
            {
                ref var bm = ref pose->ModelPose.Data[boundaryRoot];
                collapseX = bm.Translation.X;
                collapseY = bm.Translation.Y;
                collapseZ = bm.Translation.Z;
            }
            ref var m = ref pose->ModelPose.Data[i];
            m.Translation.X = collapseX; m.Translation.Y = collapseY; m.Translation.Z = collapseZ;
            m.Scale.X = 0.0001f; m.Scale.Y = 0.0001f; m.Scale.Z = 0.0001f; // NOT 0 — singular matrix => NaN glitch
        }

        var skeleton = skel.CharBase->Skeleton;
        if (skeleton == null) return;
        for (int ps = 1; ps < skeleton->PartialSkeletonCount; ps++)
        {
            var partial = &skeleton->PartialSkeletons[ps];
            var ppose = partial->GetHavokPose(0);
            if (ppose == null || ppose->Skeleton == null || ppose->ModelInSync == 0) continue;
            var cnt = ppose->ModelPose.Length;
            if (cnt < 1) continue;
            var rootName = ppose->Skeleton->Bones[0].Name.String;
            var mainIdx = boneService.ResolveBoneIndex(skel, rootName ?? "");
            if (mainIdx >= 0 && IsSupportedPieceBone(skel, mainIdx, limbIdx, boundaryRoots)) continue;
            // Face/hair share NO verts with the limb, so throwing them far is safe (no seam stretch)
            // and removes the floating "collapsed head" blob that scale-only left behind.
            for (int b = 0; b < cnt; b++)
            {
                ref var m = ref ppose->ModelPose.Data[b];
                m.Translation.X = 0f; m.Translation.Y = -1000f; m.Translation.Z = 0f;
                m.Scale.X = 0.0001f; m.Scale.Y = 0.0001f; m.Scale.Z = 0.0001f;
            }
        }
    }

    // Park the whole clone far below until its limb bone resolves, so no full body ever shows
    // near the corpse. This moves ONLY the skeleton root transform — it does NOT touch any
    // per-bone pose or scale, so nothing is corrupted. The instant the limb resolves,
    // ApplyHandoffPose restores the transform and HideAllButLimb reveals just the severed limb
    // at its true size (zeroing per-bone scale here used to leak into the armed snapshot and
    // shrink the limb).
    private static readonly Vector3 ParkBelow = new(0f, -10000f, 0f);
    private void HideEntireBody(Clone c)
    {
        var obj = (GameObject*)c.Chara;
        obj->Position = ParkBelow;
        var drawObj = obj->DrawObject;
        if (drawObj == null) return;
        drawObj->Position = ParkBelow;
        var sk = ((CharacterBase*)drawObj)->Skeleton;
        if (sk == null) return;
        sk->Transform.Position.X = ParkBelow.X;
        sk->Transform.Position.Y = ParkBelow.Y;
        sk->Transform.Position.Z = ParkBelow.Z;
    }

    private static bool IsDescendantOrSelf(SkeletonAccess skel, int bone, int root)
    {
        var guard = 0;
        while (bone >= 0 && guard++ < 256)
        {
            if (bone == root) return true;
            bone = skel.HavokSkeleton->ParentIndices[bone];
        }
        return false;
    }

    private List<int> GetSelectedChildRoots(SkeletonAccess skel, nint sourceAddress, int limbIdx, string limbRootBone)
    {
        var result = new List<int>();
        foreach (var selectedBone in GetTrackedBones(sourceAddress))
        {
            if (string.Equals(selectedBone, limbRootBone, StringComparison.Ordinal))
                continue;
            var selectedIdx = boneService.ResolveBoneIndex(skel, selectedBone);
            if (selectedIdx < 0 || !IsDescendantOrSelf(skel, selectedIdx, limbIdx))
                continue;

            var coveredByExisting = false;
            for (int i = 0; i < result.Count; i++)
            {
                if (IsDescendantOrSelf(skel, selectedIdx, result[i]))
                {
                    coveredByExisting = true;
                    break;
                }

                if (IsDescendantOrSelf(skel, result[i], selectedIdx))
                {
                    result[i] = selectedIdx;
                    coveredByExisting = true;
                    break;
                }
            }

            if (!coveredByExisting)
                result.Add(selectedIdx);
        }
        return result;
    }

    private static bool IsSupportedPieceBone(SkeletonAccess skel, int bone, int limbRoot, IReadOnlyList<int> boundaryRoots)
    {
        if (!IsDescendantOrSelf(skel, bone, limbRoot))
            return false;
        return FindContainingStrictRoot(skel, bone, boundaryRoots) < 0;
    }

    private static bool IsPhysicsPieceBone(SkeletonAccess skel, int bone, int limbRoot, IReadOnlyList<int> boundaryRoots)
    {
        if (!IsSupportedPieceBone(skel, bone, limbRoot, boundaryRoots))
            return false;
        foreach (var root in boundaryRoots)
            if (bone == root)
                return false;
        return true;
    }

    private static int FindContainingStrictRoot(SkeletonAccess skel, int bone, IReadOnlyList<int> roots)
    {
        foreach (var root in roots)
            if (bone != root && IsDescendantOrSelf(skel, bone, root))
                return root;
        return -1;
    }

    // Clones whose native teardown (restore the hidden pointers, delete the actor) had to wait because an area change
    // was in progress when they were despawned. Retried from the render frame once the world is safe again. Their
    // allocatedIndices entry stays until then, so the slot is not handed to a new clone while the old actor may still
    // be in the object table (RagdollSystem c9e0037).
    private readonly List<Clone> deferredNativeDespawns = new();

    /// <summary>Restores the clone's nulled model / material pointers (so the game's destructor frees them) and deletes
    /// the actor. Only while <see cref="Core.AreaChange.WorldSafeForNativeWrites"/>.</summary>
    private void FinishNativeDespawn(Clone c)
    {
        if (c.GearHiddenMaterials != null) RestoreHiddenMaterials(c);
        if (c.GearHiddenModels != null) RestoreHiddenModels(c);

        var clientObjMgr = ClientObjectManager.Instance();
        if (clientObjMgr != null && c.ObjectIndex >= 0)
        {
            if (c.Chara != null) ((GameObject*)c.Chara)->DisableDraw();
            clientObjMgr->DeleteObjectByIndex((ushort)c.ObjectIndex, 0);
        }
    }

    /// <summary>The native teardown of clones despawned during an area change, once the world is safe. A clone whose slot
    /// no longer holds it (the game removed it with the area) is only forgotten: nothing of it is touched.</summary>
    private void ProcessDeferredNativeDespawns()
    {
        if (deferredNativeDespawns.Count == 0 || !Core.AreaChange.WorldSafeForNativeWrites) return;

        var clientObjMgr = ClientObjectManager.Instance();
        int finished = 0, gone = 0;
        foreach (var c in deferredNativeDespawns)
        {
            try
            {
                var stillOurs = clientObjMgr != null && c.ObjectIndex >= 0 && c.Chara != null &&
                                (nint)clientObjMgr->GetObjectByIndex((ushort)c.ObjectIndex) == (nint)c.Chara;
                if (stillOurs) { FinishNativeDespawn(c); finished++; }
                else gone++;
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Dismember: deferred despawn clone idx={c.ObjectIndex} failed");
            }
            allocatedIndices.Remove(c.ObjectIndex);
            CooldownCloneSlot(c.ObjectIndex);
        }
        log.Info($"Ragdoll: area change over — {finished} deferred clone(s) deleted, {gone} already gone with the area");
        deferredNativeDespawns.Clear();
    }

    private void DespawnClone(Clone c)
    {
        if(c.Override is { } binding) { ReleaseOverride(binding.Collection); c.Override=null; }
        c.GearOperation?.Cancel();
        var deferred = false;
        try
        {
            if (simulation != null)
            {
                UnregisterPcCollisionBodies(c);
                if (c.Body.HasValue)
                {
                    gearDynamicBodyHandles.Remove(c.Body.Value.Value);
                    gearNoBodyContactHandles.Remove(c.Body.Value.Value);
                    RemoveConstraintsOnBody(c.Body.Value);
                    simulation.Bodies.Remove(c.Body.Value);
                }
                if (c.Rig != null)
                {
                    foreach (var pair in c.Rig.ConnectedPairs)
                        connectedPairs.Remove(pair);
                    foreach (var rb in c.Rig.Bodies)
                    {
                        RemoveConstraintsOnBody(rb.Body);
                        try { simulation.Bodies.Remove(rb.Body); } catch { }
                    }
                    if (bufferPool != null)
                        foreach (var s in c.Rig.Shapes)
                            try { simulation.Shapes.RemoveAndDispose(s, bufferPool); } catch { }
                }
                if (c.GearGarmentRig != null && c.GearGarmentRig.IsLocal)
                    CleanupLocalGarmentRig(c.GearGarmentRig);
                if (c.GroundTile.HasValue) simulation.Statics.Remove(c.GroundTile.Value);
                if (c.GroundShape.HasValue && bufferPool != null)
                    simulation.Shapes.RemoveAndDispose(c.GroundShape.Value, bufferPool);
                if (c.Shapes != null && bufferPool != null)
                    foreach (var s in c.Shapes)
                        try { simulation.Shapes.RemoveAndDispose(s, bufferPool); } catch { }
            }
            PlayerRagdollController?.RemoveExternalBody(c.GearRagdollBody);
            c.GearRagdollBody = null;
            PlayerRagdollController?.RemoveExternalRig(c.GearRagdollRig);
            c.GearRagdollRig = null;
            c.GearGarmentRig = null;

            // Only touch the clone's draw-object memory (and delete the actor) while the session is alive and no
            // area change is tearing objects down. At logout and shutdown the game frees the draw objects before our
            // cleanup runs, and the restore walk (GetKeptModel → Materials) on the freed model is an uncatchable AV —
            // it produced a crash dump from exactly this line during HandleLoggedOut; during a teleport / Return
            // LocalPlayer stays non-null while the same happens (RagdollSystem 37424b7). During an area change the
            // teardown waits for a safe frame (ProcessDeferredNativeDespawns) rather than leaving a half-torn-down
            // actor in the object table; at logout / close the game frees everything itself.
            if (!Core.AreaChange.WorldSafeForNativeWrites)
            {
                if (Core.AreaChange.InProgress && c.ObjectIndex >= 0)
                {
                    deferred = true;
                    deferredNativeDespawns.Add(c);
                    Core.AreaChange.NoteSkipped("clone teardown deferred to a safe frame");
                }
                return;
            }

            FinishNativeDespawn(c);
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Dismember: despawn clone idx={c.ObjectIndex} failed");
        }
        finally
        {
            if (!deferred)
            {
                allocatedIndices.Remove(c.ObjectIndex);
                CooldownCloneSlot(c.ObjectIndex);
            }
        }
    }

    private (StaticHandle, TypedIndex) CreateTerrainPatch(float centerX, float centerZ, float aboveY)
    {
        // A flat box floats/clips on slopes, so build a small MESH from a grid of ground raycasts
        // (the limb spawns at body height ~1m up, so raycast from above it). Mirrors WeaponDropController.
        const float radius = 4f;
        const float step = 0.5f;
        var grid = (int)(radius * 2 / step) + 1;
        var ox = centerX - radius;
        var oz = centerZ - radius;

        var patchY = aboveY - 1.5f;
        var anyHit = false;
        if (GroundQuery.Raycast(new Vector3(centerX, aboveY + 5f, centerZ), new Vector3(0, -1, 0), out var ch, 80f))
        { patchY = ch.Point.Y; anyHit = true; }

        var heights = new float[grid, grid];
        for (int gz = 0; gz < grid; gz++)
        for (int gx = 0; gx < grid; gx++)
        {
            var wx = ox + gx * step; var wz = oz + gz * step;
            if (GroundQuery.Raycast(new Vector3(wx, patchY + 5f, wz), new Vector3(0, -1, 0), out var gh, 80f))
            { heights[gx, gz] = gh.Point.Y; anyHit = true; }
            else heights[gx, gz] = patchY;
        }

        if (!anyHit)
        {
            var box = simulation!.Shapes.Add(new Box(8f, 0.1f, 8f));
            var bst = simulation.Statics.Add(new StaticDescription(new Vector3(centerX, patchY - 0.05f, centerZ), Quaternion.Identity, box));
            return (bst, box);
        }

        var triCount = (grid - 1) * (grid - 1) * 2;
        bufferPool!.Take<Triangle>(triCount, out var tris);
        var ti = 0;
        for (int gz = 0; gz < grid - 1; gz++)
        for (int gx = 0; gx < grid - 1; gx++)
        {
            var x0 = ox + gx * step; var x1 = x0 + step;
            var z0 = oz + gz * step; var z1 = z0 + step;
            var v00 = new Vector3(x0, heights[gx, gz], z0);
            var v10 = new Vector3(x1, heights[gx + 1, gz], z0);
            var v01 = new Vector3(x0, heights[gx, gz + 1], z1);
            var v11 = new Vector3(x1, heights[gx + 1, gz + 1], z1);
            tris[ti++] = new Triangle(v00, v10, v01);
            tris[ti++] = new Triangle(v10, v11, v01);
        }
        var mesh = new BepuPhysics.Collidables.Mesh(tris, Vector3.One, bufferPool);
        var shape = simulation!.Shapes.Add(mesh);
        var st = simulation.Statics.Add(new StaticDescription(Vector3.Zero, Quaternion.Identity, shape));
        return (st, shape);
    }

    // Build a Bepu Compound matching the limb's real shape: one capsule per bone->child segment in
    // the snapshot (so a whole arm = upper-arm + forearm), or a single blob for the head. Children are
    // in the limb-root frame, so the body origin stays the limb root and the pivot drive is unchanged.
    private TypedIndex BuildLimbShape(SkeletonAccess skel, Clone c, out BodyInertia inertia)
    {
        var snap = c.LimbSnapshot!;
        var rootRot = Quaternion.Identity;
        foreach (var s in snap) if (s.Idx == c.LimbIndex) { rootRot = Quaternion.Normalize(s.R); break; }
        var rootInv = Quaternion.Conjugate(rootRot);
        var root = c.LimbRootModelPos;
        var rad = LimbSegmentRadius(c.LimbRootBone);

        var segs = new List<(Vector3 C, Quaternion O, float Len)>();
        var maxReach = 0f;
        foreach (var s in snap)
        foreach (var t in snap)
        {
            if (t.Idx == s.Idx) continue;
            if (skel.HavokSkeleton->ParentIndices[t.Idx] != s.Idx) continue;
            var lb = Vector3.Transform(s.T - root, rootInv);
            var lc = Vector3.Transform(t.T - root, rootInv);
            var dir = lc - lb; var len = dir.Length();
            if (len < 0.02f) continue;
            var center = (lb + lc) * 0.5f;
            segs.Add((center, AlignYTo(dir / len), len));
            maxReach = MathF.Max(maxReach, center.Length() + len * 0.5f);
        }
        if (segs.Count == 0) // head / single-bone: a small blob at the root
            segs.Add((Vector3.Zero, Quaternion.Identity, 0.05f));

        bufferPool!.Take<CompoundChild>(segs.Count, out var cbuf);
        c.Shapes = new List<TypedIndex>();
        for (int i = 0; i < segs.Count; i++)
        {
            var idx = simulation!.Shapes.Add(new Capsule(rad, segs[i].Len));
            c.Shapes.Add(idx);
            cbuf[i] = new CompoundChild { ShapeIndex = idx, LocalPosition = segs[i].C, LocalOrientation = segs[i].O };
        }
        var compoundIdx = simulation!.Shapes.Add(new Compound(cbuf));
        c.Shapes.Add(compoundIdx);
        inertia = new Capsule(rad, MathF.Max(0.12f, maxReach)).ComputeInertia(LimbMass);
        return compoundIdx;
    }

    private static float LimbSegmentRadius(string bone)
        => bone.StartsWith("j_asi", StringComparison.Ordinal) ? 0.065f : bone == "j_kao" ? 0.09f : 0.045f;

    private static Quaternion AlignYTo(Vector3 dir)
    {
        var d = Vector3.Dot(Vector3.UnitY, dir);
        if (d > 0.9999f) return Quaternion.Identity;
        if (d < -0.9999f) return new Quaternion(1f, 0f, 0f, 0f); // 180° about X
        var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, dir));
        return Quaternion.CreateFromAxisAngle(axis, MathF.Acos(Math.Clamp(d, -1f, 1f)));
    }

    private static float ResolveBodyHalfLength(RagdollController.RagdollBoneDef def)
    {
        if (def.ColliderShape == RagdollController.RagdollColliderShape.Box && def.BoxHalfExtents.Y > 0)
            return def.BoxHalfExtents.Y;
        return MathF.Max(0f, def.CapsuleHalfLength);
    }

    private static Vector3 ResolveBoxHalfExtents(RagdollController.RagdollBoneDef def, float bodyHalfLength)
    {
        var x = def.BoxHalfExtents.X > 0 ? def.BoxHalfExtents.X : MathF.Max(0.01f, def.CapsuleRadius);
        var y = def.BoxHalfExtents.Y > 0 ? def.BoxHalfExtents.Y : MathF.Max(0.01f, bodyHalfLength);
        var z = def.BoxHalfExtents.Z > 0 ? def.BoxHalfExtents.Z : MathF.Max(0.01f, def.CapsuleRadius);
        return new Vector3(x, y, z);
    }

    private static Quaternion CreateCapsuleRotation(Vector3 segmentDir, Quaternion boneWorldRot)
    {
        var y = NormalizeOrFallback(segmentDir, Vector3.UnitY);
        var z = ProjectOntoPlane(Vector3.Transform(Vector3.UnitZ, boneWorldRot), y);
        if (z.LengthSquared() < 1e-5f)
            z = ProjectOntoPlane(Vector3.Transform(Vector3.UnitX, boneWorldRot), y);
        if (z.LengthSquared() < 1e-5f)
            z = ProjectOntoPlane(MathF.Abs(Vector3.Dot(y, Vector3.UnitY)) > 0.9f ? Vector3.UnitZ : Vector3.UnitY, y);

        z = NormalizeOrFallback(z, Vector3.UnitZ);
        var x = NormalizeOrFallback(Vector3.Cross(y, z), Vector3.UnitX);
        z = NormalizeOrFallback(Vector3.Cross(x, y), z);

        var m = new Matrix4x4(
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    private static Quaternion CreateTwistBasis(Vector3 twistAxis, Vector3 referenceDir)
    {
        var z = NormalizeOrFallback(twistAxis, Vector3.UnitY);
        var y = NormalizeOrFallback(Vector3.Cross(z, referenceDir), Vector3.UnitX);
        var x = NormalizeOrFallback(Vector3.Cross(y, z), Vector3.UnitZ);
        var m = new Matrix4x4(
            x.X, x.Y, x.Z, 0,
            y.X, y.Y, y.Z, 0,
            z.X, z.Y, z.Z, 0,
            0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    private static Vector3 ComputeHingeAxis(Vector3 segmentDir)
    {
        var seg = NormalizeOrFallback(segmentDir, Vector3.UnitY);
        var axis = Vector3.Cross(seg, Vector3.UnitY);
        if (axis.LengthSquared() < 0.001f)
            axis = Vector3.Cross(seg, Vector3.UnitZ);
        return NormalizeOrFallback(axis, Vector3.UnitX);
    }

    private static Vector3 ComputeHingeForward(Vector3 hingeAxis, Vector3 parentSegmentDir, Vector3 childSegmentDir)
    {
        var parent = NormalizeOrFallback(parentSegmentDir, Vector3.UnitY);
        var child = NormalizeOrFallback(childSegmentDir, Vector3.UnitY);
        var forward = Vector3.Cross(hingeAxis, parent);
        if (forward.LengthSquared() < 0.001f)
            forward = ProjectOntoPlane(child, hingeAxis);
        forward = NormalizeOrFallback(forward, child);
        return Vector3.Dot(forward, child) < 0 ? -forward : forward;
    }

    private static Vector3 ComputeTwistReference(Vector3 segmentDir)
    {
        var seg = NormalizeOrFallback(segmentDir, Vector3.UnitY);
        var reference = Vector3.Cross(seg, Vector3.UnitY);
        if (reference.LengthSquared() < 0.001f)
            reference = Vector3.Cross(seg, Vector3.UnitX);
        return NormalizeOrFallback(reference, Vector3.UnitX);
    }

    private static Vector3 NormalizeOrFallback(Vector3 value, Vector3 fallback)
    {
        if (value.LengthSquared() > 1e-6f)
            return Vector3.Normalize(value);
        return fallback.LengthSquared() > 1e-6f ? Vector3.Normalize(fallback) : Vector3.UnitY;
    }

    private static Vector3 ProjectOntoPlane(Vector3 value, Vector3 planeNormal)
    {
        var normal = NormalizeOrFallback(planeNormal, Vector3.UnitY);
        return value - Vector3.Dot(value, normal) * normal;
    }

    private static Vector3 AngularVelocityFromQuats(Quaternion prev, Quaternion curr, float dt)
    {
        if (dt <= 1e-5f) return Vector3.Zero;
        var dq = Quaternion.Normalize(curr * Quaternion.Conjugate(prev));
        if (dq.W < 0f) dq = new Quaternion(-dq.X, -dq.Y, -dq.Z, -dq.W);
        var s = MathF.Sqrt(MathF.Max(0f, 1f - dq.W * dq.W));
        if (s < 1e-5f) return Vector3.Zero;
        var angle = 2f * MathF.Acos(Math.Clamp(dq.W, -1f, 1f));
        var axis = new Vector3(dq.X, dq.Y, dq.Z) / s;
        return axis * (angle / dt);
    }

    private static Vector3 ClampVectorLength(Vector3 v, float maxLen)
    {
        var lenSq = v.LengthSquared();
        if (lenSq > maxLen * maxLen && lenSq > 1e-8f)
            return v * (maxLen / MathF.Sqrt(lenSq));
        return v;
    }

    private void EnsureSimulation()
    {
        if (simulation != null) return;
        bufferPool = new BufferPool();
        simulation = BepuSimulation.Create(
            bufferPool,
            new RagdollNarrowPhaseCallbacks
            {
                ConnectedPairs = connectedPairs,
                ExternalDynamicBodies = gearDynamicBodyHandles,
                ExternalRigDynamicBodies = gearRigDynamicBodyHandles,
                ExternalRigNoRagdollContactBodies = gearNoBodyContactHandles,
                ExternalRigConnectedPairs = gearRigConnectedPairs,
                Friction = RagdollTuning.Friction,
                Config = contactSettings,
                RestrictedStatics = restrictedStaticHandles,
                AllowedDynamicBodiesForRestrictedStatics = pcCollisionBodyHandles,
            },
            // Stronger damping than weapons (0.97/0.92) so limbs tumble a bit then settle, not roll far.
            new WeaponDropPoseIntegratorCallbacks(new Vector3(0, -RagdollTuning.Gravity, 0), 0.93f, 0.84f),
            new SolveDescription(4, 1));
        // The mesh pair task asks for the quality inside the narrow phase: the same copy, not the Configuration.
        CollisionWorkBudget.Register(simulation.NarrowPhase.CollisionTaskRegistry, () => contactSettings.RagdollMeshContactQuality);

        var shape = new Capsule(LimbRadius, LimbHalfLength * 2f);
        limbShapeIndex = simulation.Shapes.Add(shape);
        limbInertia = shape.ComputeInertia(LimbMass);
        log.Info("DismembermentController: simulation created");
    }

    private void DestroySimulation()
    {
        simulation?.Dispose();
        simulation = null;
        connectedPairs.Clear();
        pcCollisionBodyHandles.Clear();
        gearDynamicBodyHandles.Clear();
        gearRigDynamicBodyHandles.Clear();
        gearNoBodyContactHandles.Clear();
        gearRigConnectedPairs.Clear();
        pcNpcCollisionStates.Clear();
        pcNpcCollisionAddresses.Clear();
        restrictedStaticHandles.Clear();
        bufferPool?.Clear();
        bufferPool = null;
    }

    public void Dispose()
    {
        boneService.OnRenderFrame -= OnRenderFrame;
        boneService.OnFinalPoseModifiers -= HideSeparatedPartsOnBodies;
        boneService.OnFinalPoseModifiers -= MirrorHangingGarments;
        RemoveAll();
        DestroySimulation();
    }
}
