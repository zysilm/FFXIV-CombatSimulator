// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using AdvancedRagdoll;
using AdvancedRagdoll.Hair;
using AdvancedRagdoll.Hosting;
using AdvancedRagdoll.MeshVolume;
using AdvancedRagdoll.Recording;
using CombatSimulator.Animation;
using CombatSimulator.Animation.Hosting;

namespace RagdollReplay;

// --what-if ... --colliders [--board <recording>] [--sqpack <dir>] [--mesh on|off] (docs/MESH_COLLIDERS.md §4.3)
//
// The other characters of the recording, restored: the characters the controller was given as colliders (ActorList
// records), each posed every frame as the recording read it (its ColliderBuild / ColliderFrame skeleton poses); with
// --board, a recording of a character driven by its own ragdoll in the same session (the player's mount on a mounted
// death), whose written poses (PoseOut) answer the pose board frame by frame; with --sqpack, that character's model
// read offline from the game's data (its ModelChara, from its recording's Identity record), skinned to the recorded
// skeleton, as the mesh source hands it over for Exact character & mount collision. --mesh switches Exact character & mount collision
// on or off for the run (default: as recorded).

/// <summary>The recording frame a what-if frame plays (before the start: the same frame; after it: the frames after
/// the recorded start, one per what-if frame, then the last one).</summary>
internal sealed class WhatIfFrames
{
    public readonly List<int> Numbers = new();   // RenderFrame number of each recorded frame, in order
    public int StartFrame, PreFrames, Current;

    public int NumberAt(int whatIfFrame)
    {
        var index = whatIfFrame <= StartFrame ? whatIfFrame : PreFrames + (whatIfFrame - StartFrame) - 1;
        index = Math.Clamp(index, 0, Numbers.Count - 1);
        return Numbers[index];
    }
}

/// <summary>The other characters' skeletons as the recording read them, advanced frame by frame.</summary>
internal sealed class RecordedColliders
{
    private readonly ReplaySource source;
    private readonly ReplaySkeletons skeletons;
    private readonly Dictionary<nint, List<(int Frame, int Index)>> poses = new();
    private readonly Dictionary<nint, int> next = new();
    public readonly List<nint> Extra = new();
    public readonly List<nint> Selected = new();

    public RecordedColliders(ReplaySource source, nint target)
    {
        this.source = source;
        skeletons = new ReplaySkeletons(source);
        var frame = 0;
        for (var i = 0; i < source.Records.Count; i++)
        {
            var r = source.Records[i];
            if (r.Type == RecordType.RenderFrame) frame = r[0].AsInt;
            else if (r.Type == RecordType.ActorList && r[0].AsString is "extraCollisionProvider" or "selectedNpcs")
            {
                var list = r[0].AsString == "extraCollisionProvider" ? Extra : Selected;
                if (list.Count > 0) continue; // the first activation's lists
                for (var k = 0; k < r[1].Count; k++)
                    if ((nint)r[2 + k].AsULong is var a && a != target) list.Add(a);
            }
            else if (r.Type == RecordType.SkeletonPose && (nint)r[0].AsULong != target &&
                     r[1].AsInt is (int)PosePurpose.ColliderBuild or (int)PosePurpose.ColliderFrame)
            {
                var actor = (nint)r[0].AsULong;
                if (!poses.TryGetValue(actor, out var list)) poses[actor] = list = new();
                list.Add((frame, i));
            }
        }
    }

    public IEnumerable<nint> Actors => poses.Keys;

    /// <summary>Loads every recorded pose up to recording frame <paramref name="number"/> (in recorded order, so a
    /// pose that says "same as before" finds the one before it).</summary>
    public void Advance(int number)
    {
        foreach (var (actor, list) in poses)
        {
            next.TryGetValue(actor, out var at);
            while (at < list.Count && list[at].Frame <= number)
            {
                skeletons.Load(source.Records[list[at].Index], list[at].Index);
                at++;
            }
            next[actor] = at;
        }
    }

    public ReplaySkeleton? Skeleton(nint actor) => skeletons.Known(actor) is { Available: true } s ? s : null;
}

/// <summary>The pose board: another recording's written poses (PoseOut) of the character it drove.</summary>
internal sealed class RecordedPoseBoard : IHostPoseBoard
{
    private readonly WhatIfFrames frames;
    private readonly Dictionary<int, BoardPose> byFrame = new();
    public readonly nint Actor;
    public readonly int ModelCharaId, ModelType;
    public int Reads, Hits;

    public RecordedPoseBoard(string path, WhatIfFrames frames)
    {
        this.frames = frames;
        var source = new ReplaySource(path);
        Actor = (nint)source.Activate[0].AsULong;
        var identity = source.Peek(RecordType.Identity).Record;
        ModelCharaId = identity?[2].AsInt ?? 0;
        ModelType = identity?[3].AsInt ?? -1;
        var frame = 0;
        byte[]? last = null;
        foreach (var r in source.Records)
        {
            if (r.Type == RecordType.RenderFrame) frame = r[0].AsInt;
            if (r.Type != RecordType.PoseOut || !r[2].AsBool) continue;
            // partials, then per partial: index, state (0 = data, 1 = same as before), data.
            var state = r[10].AsInt & 3;
            var bytes = state == 0 ? r[11].Data : state == 1 ? last : null;
            if (bytes == null) continue;
            last = bytes;
            var pose = MemoryMarshal.Cast<byte, BoneQs>(bytes).ToArray();
            byFrame[frame] = new BoardPose { Root = new RootTransform(r[3].AsVector3, r[4].AsQuaternion, r[5].AsVector3), Pose = pose, Count = pose.Length };
        }
    }

    /// <summary>The pose written in the frame before (the ragdoll that drives the character may run after the reader).</summary>
    public BoardPose? At(int number) => byFrame.TryGetValue(number - 1, out var p) ? p : byFrame.TryGetValue(number, out p) ? p : null;

    public void Publish(nint actor, RootTransform root, ReadOnlySpan<BoneQs> pose) { }
    public void Withdraw(nint actor) { }

    public bool TryRead(nint actor, out BoardPose pose)
    {
        pose = null!;
        if (actor != Actor) return false;
        Reads++;
        if (At(frames.NumberAt(frames.Current)) is not { } p) return false;
        Hits++;
        pose = p;
        return true;
    }
}

/// <summary>A character's model read offline from the game's data and skinned to a skeleton pose.</summary>
internal sealed class OfflineModel
{
    public readonly ModelGeometryData Data;
    public readonly string Path;

    private OfflineModel(ModelGeometryData data, string path) { Data = data; Path = path; }

    /// <summary>The body model of a monster ModelChara (type 3), or null.</summary>
    public static OfflineModel? Load(string sqpack, int modelCharaId, out string note)
    {
        note = "";
        using var game = new Lumina.GameData(sqpack);
        var sheet = game.GetExcelSheet<Lumina.Excel.Sheets.ModelChara>();
        if (sheet == null || !sheet.HasRow((uint)modelCharaId)) { note = $"ModelChara {modelCharaId} not found"; return null; }
        var row = sheet.GetRow((uint)modelCharaId);
        if (row.Type != 3) { note = $"ModelChara {modelCharaId} is type {row.Type}, not a monster"; return null; }
        var path = $"chara/monster/m{row.Model:D4}/obj/body/b{row.Base:D4}/model/m{row.Model:D4}b{row.Base:D4}.mdl";
        var bytes = game.GetFile(path)?.Data;
        if (bytes == null) { note = $"{path} not found"; return null; }
        if (!RagdollController.TryReadModelGeometryData(bytes, out var data)) { note = $"{path} did not parse"; return null; }
        note = path;
        return new OfflineModel(data, path);
    }

    /// <summary>
    /// The model as drawn in <paramref name="skeleton"/>'s pose: LOD0, every submesh, no shape keys, each vertex
    /// skinned with the skeleton's reference pose as bind pose (what the plugin's mesh source does with the game's
    /// skeleton). World space, with the bone influences the library's capture partitions by.
    /// </summary>
    public RenderedGeometrySnapshot Render(ReplaySkeleton skeleton, Vector3 scale)
        => Render(skeleton, skeleton.RootValue, skeleton.At(0).Pose!, scale);

    public RenderedGeometrySnapshot Render(ReplaySkeleton skeleton, RootTransform root, BoneQs[] pose, Vector3 scale)
    {
        var part = skeleton.At(0);
        var count = Math.Min(pose.Length, Math.Min(part.Reference.Length, part.Parents.Length));
        var reference = new Matrix4x4[count];
        var skin = new Matrix4x4[count];
        for (var i = 0; i < count; i++)
        {
            var local = RagdollController.QsToMatrix(part.Reference[i]);
            var parent = part.Parents[i];
            reference[i] = parent >= 0 && parent < i ? local * reference[parent] : local;
        }
        for (var i = 0; i < count; i++)
        {
            if (!Matrix4x4.Invert(reference[i], out var inverse)) inverse = Matrix4x4.Identity;
            skin[i] = inverse * RagdollController.QsToMatrix(pose[i]);
        }
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < part.Names.Length; i++) if (part.Names[i] is { Length: > 0 } n) byName.TryAdd(n, i);
        var world = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(root.Rotation)) *
                    Matrix4x4.CreateTranslation(root.Position);
        var vertices = new List<RenderedGeometryVertex>();
        var triangles = new List<int>();
        var lod = Data.Lods[0];
        var meshes = new SortedSet<int>();
        for (var mi = lod.MeshIndex; mi < Math.Min(Data.Meshes.Length, lod.MeshIndex + lod.MeshCount); mi++) meshes.Add(mi);
        foreach (var mi in meshes)
        {
            var mesh = Data.Meshes[mi];
            if (mesh.BoneTableIndex >= Data.BoneTables.Length) continue;
            var palette = Data.BoneTables[mesh.BoneTableIndex].BoneIndex;
            var map = new int[palette.Length];
            Array.Fill(map, -1);
            for (var bi = 0; bi < palette.Length; bi++)
                if (palette[bi] < Data.BoneNameOffsets.Length)
                    map[bi] = byName.GetValueOrDefault(RenderedGeometryDecoder.StringAt(Data.Strings, Data.BoneNameOffsets[palette[bi]]), -1);
            RenderedGeometryDecoder.Append(Data, 0, mi, 0, uint.MaxValue, Array.Empty<bool>(), map, skin, null, world, vertices, triangles);
        }
        return new RenderedGeometrySnapshot { Vertices = vertices.ToArray(), TriangleIndices = triangles.ToArray() };
    }
}

/// <summary>The recording's products, and the offline model of the board's character as its rendered geometry.</summary>
internal sealed class WhatIfMeshSource : IMeshSource
{
    private readonly ReplayMeshSource inner;
    private readonly RecordedColliders colliders;
    private readonly Dictionary<nint, (OfflineModel Model, Vector3 Scale)> models = new();

    public WhatIfMeshSource(ReplayMeshSource inner, RecordedColliders colliders)
    {
        this.inner = inner;
        this.colliders = colliders;
    }

    public void AddModel(nint actor, OfflineModel model, Vector3 scale) => models[actor] = (model, scale);

    public nint ModelIdentity(nint actor) => inner.ModelIdentity(actor);

    public FrozenMeshGeometryCache? ProvideBodySurface(nint actor, BodySurfaceUse use, Func<FrozenMeshGeometryCache?> capture)
        => use == BodySurfaceUse.CharacterCollider ? capture() : inner.ProvideBodySurface(actor, use, capture);

    public RenderedGeometrySnapshot CaptureRenderedGeometry(nint actor, IHostSkeleton skeleton)
        => models.TryGetValue(actor, out var m) && colliders.Skeleton(actor) is { } s ? m.Model.Render(s, m.Scale) : new RenderedGeometrySnapshot();

    public void ConfigureLod(FrozenMeshGeometryCache cache, bool enabled, float tolerance) { }
    public bool PollLod(FrozenMeshGeometryCache cache, out Exception? error) { error = null; return false; }
    public bool TryCreateLod(FrozenMeshGeometryCache cache, CachedLodUse use, string bone, BodyMeshGeometry local,
        out MeshCollisionLodResult lod) => inner.TryCreateLod(cache, use, bone, local, out lod);
    public bool TryGetCollisionGeometry(FrozenMeshGeometryCache cache, string bone, out BodyMeshGeometry local)
        => cache.TryGetCollisionGeometry(bone, out local);
    public Task<RagdollController.StructuralFitResult>? StartStructuralFit(nint actor, IHostSkeleton skeleton) => inner.StartStructuralFit(actor, skeleton);
    public Dictionary<int, RagdollController.SoftTissueMeshFit> SoftTissueFits(nint actor, IHostSkeleton skeleton,
        HashSet<int> candidates, bool verboseLog) => inner.SoftTissueFits(actor, skeleton, candidates, verboseLog);
    public void PollHairMesh() { }
    public HairMeshBinding? HairMesh => null;
    public bool TakeHairMeshRebuild() => false;
    public WeaponMeshGeometry? BuildWeaponMesh(nint weaponModel, bool verboseLog) => null;
}

/// <summary>The recorded collider characters given to the controller (as the game's provider and selector gave them).</summary>
internal sealed class RestoredColliders(RecordedColliders recorded) : IHostColliders
{
    public bool HasSelector => true;
    public bool HasExtraColliders => recorded.Extra.Count > 0;
    public bool HasMovementBlock => false;
    public void GetSelectedNpcs(List<ColliderCandidate> destination)
    {
        destination.Clear();
        foreach (var a in recorded.Selected) destination.Add(new ColliderCandidate(a, true, $"0x{a:X}"));
    }
    public IReadOnlyList<nint> GetExtraColliders() => recorded.Extra;
    public bool TryGetWeaponTransform(nint actor, out Vector3 position, out Quaternion rotation)
    {
        position = default;
        rotation = Quaternion.Identity;
        return false;
    }
}

/// <summary>
/// What a run with restored colliders did to the target against the board's character (docs/MESH_COLLIDERS.md §4.3),
/// from the recording the run wrote: the pelvis over time, the largest body speed, and how deep body centres went into
/// the character's model as drawn (the offline model skinned to its written pose, every sixth frame).
/// </summary>
internal static class ColliderMetrics
{
    public static string Measure(string produced, RecordedPoseBoard board, OfflineModel? model, RecordedColliders colliders,
        WhatIfFrames frames, Vector3 scale, float groundY)
    {
        var inv = CultureInfo.InvariantCulture;
        var reader = RagdollRecordingReader.Open(produced);
        var names = new Dictionary<int, string>();
        var rigHandles = new HashSet<int>();
        int frame = 0, pelvisHandle = -1;
        float maxSpeed = 0f, maxSpeedFirst = 0f, maxDepth = 0f, firstPelvis = float.NaN, minPelvis = float.MaxValue;
        float lastPelvis = float.NaN, physicsStartTime = -1f, time = 0f;
        string deepest = "";
        var pelvisAt = new SortedDictionary<float, float>();
        var depthSamples = 0;
        RagdollRecord? r;
        while ((r = reader.Read()) != null)
        {
            switch (r.Type)
            {
                case RecordType.RenderFrame:
                    frame = r[0].AsInt;
                    time = r[2].AsFloat;
                    if (r[3].AsBool && physicsStartTime < 0) physicsStartTime = time;
                    break;
                case RecordType.RigBodies:
                {
                    var n = r[0].AsInt;
                    var at = 1;
                    for (var i = 0; i < n; i++)
                    {
                        var name = r[at].AsString!;
                        var handle = r[at + 2].AsInt;
                        names[handle] = name;
                        // The bodies that collide with other characters: not soft tissue (no body contacts by design),
                        // not cloth, not hair or weapons.
                        if (!(name.StartsWith("iv_", StringComparison.Ordinal) || name.StartsWith("ya_", StringComparison.Ordinal) ||
                              name.StartsWith("j_sk_", StringComparison.Ordinal) || name.StartsWith("j_ex_", StringComparison.Ordinal) ||
                              name.StartsWith("n_", StringComparison.Ordinal) || name.Contains("mune", StringComparison.Ordinal) ||
                              name.Contains("kami", StringComparison.Ordinal)))
                            rigHandles.Add(handle);
                        if (name == "j_kosi") pelvisHandle = handle;
                        at += 3;
                        at = Skip(r, at);
                    }
                    break;
                }
                case RecordType.BodyStates:
                {
                    var handles = r[4];
                    var flags = r[5].Data;
                    var state = r[6];
                    var t = physicsStartTime < 0 ? 0f : time - physicsStartTime;
                    var positions = new List<(int Handle, Vector3 P)>();
                    for (var i = 0; i < handles.Count; i++)
                    {
                        var h = handles.IntAt(i);
                        if (!rigHandles.Contains(h) || (flags[i] & 2) != 0) continue;
                        var p = new Vector3(state.FloatAt(i * 13), state.FloatAt(i * 13 + 1), state.FloatAt(i * 13 + 2));
                        var v = new Vector3(state.FloatAt(i * 13 + 7), state.FloatAt(i * 13 + 8), state.FloatAt(i * 13 + 9)).Length();
                        maxSpeed = MathF.Max(maxSpeed, v);
                        if (t <= 1f) maxSpeedFirst = MathF.Max(maxSpeedFirst, v);
                        positions.Add((h, p));
                        if (h == pelvisHandle)
                        {
                            if (float.IsNaN(firstPelvis)) firstPelvis = p.Y;
                            minPelvis = MathF.Min(minPelvis, p.Y);
                            lastPelvis = p.Y;
                            pelvisAt[MathF.Round(t, 1)] = p.Y;
                        }
                    }
                    // Depth inside the board character's model as drawn this frame (every sixth frame).
                    if (model != null && frame % 6 == 0 && board.At(frames.NumberAt(frame - 1)) is { } pose &&
                        colliders.Skeleton(board.Actor) is { } skeleton)
                    {
                        var drawn = model.Render(skeleton, pose.Root, pose.Pose, scale);
                        var tris = Triangles(drawn);
                        depthSamples++;
                        foreach (var (h, p) in positions)
                        {
                            var d = InsideDepth(p, tris);
                            if (d > maxDepth) { maxDepth = d; deepest = $"{names[h]} at t={t.ToString("F2", inv)} s"; }
                        }
                    }
                    break;
                }
            }
        }
        reader.Dispose();
        var text = new StringBuilder();
        text.Append(inv, $"pelvis above ground: start {firstPelvis - groundY:F3} m, min {minPelvis - groundY:F3} m, end {lastPelvis - groundY:F3} m; ");
        text.Append(inv, $"largest body speed {maxSpeedFirst:F2} m/s in the first second, {maxSpeed:F2} m/s overall; ");
        text.Append(inv, $"deepest body centre inside the mount model {maxDepth * 100:F1} cm ({(deepest.Length > 0 ? deepest : "none")}; {depthSamples} sampled frames); ");
        text.Append("pelvis height above ground by time: ");
        foreach (var (t, y) in pelvisAt.Where(kv => kv.Key is 0f or 0.5f or 1f or 2f or 3f or 5f or 8f or 12f))
            text.Append(inv, $"{t:F1}s {y - groundY:F2} ");
        return text.ToString();
    }

    private static int Skip(RagdollRecord r, int at)
    {
        var v = r[at];
        if (v.Tag == ValueTag.List) { var n = v.Count; at++; for (var i = 0; i < n; i++) at = Skip(r, at); return at; }
        return at + 1;
    }

    private static (Vector3 A, Vector3 B, Vector3 C)[] Triangles(RenderedGeometrySnapshot s)
    {
        var t = new (Vector3, Vector3, Vector3)[s.TriangleIndices.Length / 3];
        for (var i = 0; i < t.Length; i++)
            t[i] = (s.Vertices[s.TriangleIndices[i * 3]].WorldPosition, s.Vertices[s.TriangleIndices[i * 3 + 1]].WorldPosition,
                s.Vertices[s.TriangleIndices[i * 3 + 2]].WorldPosition);
        return t;
    }

    /// <summary>How far a point is inside a (closed or nearly closed) surface: the distance to the nearest face when the
    /// generalized winding number says inside (at least 0.5), else 0.</summary>
    private static float InsideDepth(Vector3 p, (Vector3 A, Vector3 B, Vector3 C)[] tris)
    {
        double winding = 0;
        var nearest = float.MaxValue;
        foreach (var (a0, b0, c0) in tris)
        {
            var a = a0 - p; var b = b0 - p; var c = c0 - p;
            var la = a.Length(); var lb = b.Length(); var lc = c.Length();
            var num = Vector3.Dot(a, Vector3.Cross(b, c));
            var den = la * lb * lc + Vector3.Dot(a, b) * lc + Vector3.Dot(b, c) * la + Vector3.Dot(c, a) * lb;
            winding += 2 * Math.Atan2(num, den);
            nearest = MathF.Min(nearest, MathF.Min(la, MathF.Min(lb, lc)));
        }
        winding /= 4 * Math.PI;
        if (Math.Abs(winding) < 0.5) return 0f;
        // Distance to the nearest face (not only vertex): refine over all faces.
        var best = float.MaxValue;
        foreach (var (a, b, c) in tris) best = MathF.Min(best, PointTriangle(p, a, b, c));
        return best;
    }

    private static float PointTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        // Ericson, Real-Time Collision Detection 5.1.5.
        var ab = b - a; var ac = c - a; var ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return ap.Length();
        var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return bp.Length();
        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (a + ab * (d1 / (d1 - d3)))).Length();
        var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return cp.Length();
        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (a + ac * (d2 / (d2 - d6)))).Length();
        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).Length();
        var denom = 1f / (va + vb + vc);
        return (p - (a + ab * (vb * denom) + ac * (vc * denom))).Length();
    }
}
