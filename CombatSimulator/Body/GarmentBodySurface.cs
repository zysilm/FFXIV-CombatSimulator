// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Numerics;
using AdvancedRagdoll;

namespace CombatSimulator.Animation;

// Fixed topology, refitted once per player pose. All positions used by the
// contact queries are in world space. No references to game memory are kept.
internal sealed class GarmentBodySurface
{
    internal readonly record struct Plane(Vector3 Point, Vector3 Normal, int Face)
    {
        public float Depth(Vector3 p) => .003f - Vector3.Dot(p - Point, Normal);
    }

    private struct Box
    {
        public Vector3 Min, Max;
        public int Start, End, Left, Right;
    }

    private readonly RenderedGeometryVertex[] vertices;
    private readonly int[] indices;
    private readonly int[] faces;
    private readonly Vector3[] posed;
    private readonly Box[] tree;
    private readonly float winding;
    private int used;
    internal int FaceCount => faces.Length;

    internal GarmentBodySurface(RenderedGeometryVertex[] vertices, int[] indices)
    {
        if (indices.Length < 3 || indices.Length % 3 != 0) throw new ArgumentException("Invalid body topology");
        this.vertices = vertices;
        this.indices = indices;
        posed = new Vector3[vertices.Length];
        faces = new int[indices.Length / 3];
        tree = new Box[faces.Length * 2];
        var centers = new Vector3[faces.Length];
        // Infer winding from the signed volume in bind pose. Center the open
        // torso and leg sections to reduce the contribution of the cut ends.
        Vector3 origin = default;
        foreach (var v in vertices) origin += v.WorldPosition / vertices.Length;
        double volume = 0;
        for (int i = 0; i < faces.Length; i++)
        {
            faces[i] = i;
            var a = vertices[indices[3*i]].WorldPosition;
            var b = vertices[indices[3*i+1]].WorldPosition;
            var c = vertices[indices[3*i+2]].WorldPosition;
            centers[i] = (a+b+c)/3;
            volume += Vector3.Dot(a-origin,Vector3.Cross(b-a,c-a));
        }
        winding = volume < 0 ? -1 : 1;
        Build(0, faces.Length, centers);
    }

    private int Build(int start, int end, Vector3[] centers)
    {
        int id = used++;
        ref var box = ref tree[id];
        box.Start = start;
        box.End = end;
        if (end-start <= 8) return id;
        var min = centers[faces[start]];
        var max = min;
        for (int i=start+1;i<end;i++)
        {
            min = Vector3.Min(min, centers[faces[i]]);
            max = Vector3.Max(max, centers[faces[i]]);
        }
        var span = max-min;
        int axis = span.X > span.Y ? 0 : 1;
        if (span.Z > span[axis]) axis = 2;
        Array.Sort(faces,start,end-start,System.Collections.Generic.Comparer<int>.Create(
            (a,b) => centers[a][axis].CompareTo(centers[b][axis])));
        int mid = (start+end)/2;
        box.Left = Build(start,mid,centers);
        box.Right = Build(mid,end,centers);
        return id;
    }

    internal bool Update(Matrix4x4[] skin)
    {
        for (int i=0;i<vertices.Length;i++)
        {
            var v = vertices[i];
            Vector3 p = default;
            foreach (var w in v.Influences)
            {
                if ((uint)w.BoneIndex >= skin.Length) return false;
                p += Vector3.Transform(v.WorldPosition,skin[w.BoneIndex])*w.Weight;
            }
            if (!float.IsFinite(p.LengthSquared())) return false;
            posed[i] = p;
        }
        for (int i=used-1;i>=0;i--)
        {
            ref var box = ref tree[i];
            if (box.Left != 0)
            {
                box.Min = Vector3.Min(tree[box.Left].Min,tree[box.Right].Min);
                box.Max = Vector3.Max(tree[box.Left].Max,tree[box.Right].Max);
                continue;
            }
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            for (int j=box.Start;j<box.End;j++)
            for (int k=0;k<3;k++)
            {
                var p = posed[indices[faces[j]*3+k]];
                min = Vector3.Min(min,p);
                max = Vector3.Max(max,p);
            }
            box.Min = min;
            box.Max = max;
        }
        return true;
    }

    // Reproject against the live triangle, never a frozen world-space plane.
    // Periodic full queries catch another limb moving in front of this one.
    internal bool Contact(Vector3 p, ref Plane plane, bool refresh)
    {
        if (!refresh && plane.Normal != default && (uint)plane.Face < faces.Length)
        {
            int j = plane.Face*3;
            var a = posed[indices[j]];
            var b = posed[indices[j+1]];
            var c = posed[indices[j+2]];
            var n = Vector3.Cross(b-a,c-a);
            float area = n.LengthSquared();
            if (area > 1e-16f)
            {
                n *= winding / MathF.Sqrt(area);
                float distance = Vector3.Dot(p-a,n);
                var q = p-n*distance;
                if (Math.Abs(distance)<.045f && Vector3.DistanceSquared(q,plane.Point)<.000004f &&
                    Vector3.Dot(n,plane.Normal)>.995f && OnTriangle(a,b,c,q,n*winding))
                {
                    plane = new(q,n,plane.Face);
                    return true;
                }
            }
        }
        return Nearest(p,out plane);
    }

    private static bool OnTriangle(Vector3 a,Vector3 b,Vector3 c,Vector3 q,Vector3 n) =>
        Vector3.Dot(Vector3.Cross(b-a,q-a),n)>=0 &&
        Vector3.Dot(Vector3.Cross(c-b,q-b),n)>=0 &&
        Vector3.Dot(Vector3.Cross(a-c,q-c),n)>=0;

    internal bool Nearest(Vector3 p, out Plane plane)
    {
        plane = default;
        float best = .045f*.045f;
        Search(0,p,ref best,ref plane);
        return plane.Normal != default;
    }

    private float Distance(int id, Vector3 p) =>
        Vector3.DistanceSquared(p,Vector3.Clamp(p,tree[id].Min,tree[id].Max));

    private void Search(int id, Vector3 p, ref float best, ref Plane plane)
    {
        if (Distance(id,p) >= best) return;
        ref var box = ref tree[id];
        if (box.Left != 0)
        {
            int a = box.Left, b = box.Right;
            if (Distance(a,p)>Distance(b,p)) (a,b)=(b,a);
            Search(a,p,ref best,ref plane);
            Search(b,p,ref best,ref plane);
            return;
        }
        for (int i=box.Start;i<box.End;i++)
        {
            int j = faces[i]*3;
            var a = posed[indices[j]];
            var b = posed[indices[j+1]];
            var c = posed[indices[j+2]];
            var n = Vector3.Cross(b-a,c-a);
            float area = n.LengthSquared();
            if (!(area > 1e-16f)) continue;
            float dot = Vector3.Dot(p-a,n);
            if (dot*dot >= best*area) continue;
            var q = p - n*(dot/area);
            if (!OnTriangle(a,b,c,q,n))
            {
                q = OnEdge(a,b,p);
                var r = OnEdge(b,c,p);
                var s = OnEdge(c,a,p);
                if (Vector3.DistanceSquared(p,r)<Vector3.DistanceSquared(p,q)) q=r;
                if (Vector3.DistanceSquared(p,s)<Vector3.DistanceSquared(p,q)) q=s;
            }
            float d = Vector3.DistanceSquared(p,q);
            if (!(d < best)) continue;
            best = d;
            plane = new(q,n*(winding/MathF.Sqrt(area)),faces[i]);
        }
    }

    private static Vector3 OnEdge(Vector3 a, Vector3 b, Vector3 p)
    {
        var edge = b-a;
        return a + edge*Math.Clamp(Vector3.Dot(p-a,edge)/edge.LengthSquared(),0,1);
    }
}
