// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.Numerics;
using AdvancedRagdoll;

namespace CombatSimulator.Animation;

// Weld render seams and cluster the visible triangles. Solve in world space, then
// project the displacement field onto the clone's available skinning channels.
internal sealed class GarmentMeshConstraints
{
    internal readonly record struct Capsule(Vector3 A, Vector3 B, float Radius);
    private sealed class Particle
    {
        public Vector3 Rest, Position, Velocity, Target;
        public int Samples;
        public float Mobility, Release;
        public bool Contact;
        public readonly Dictionary<int,float> Weights = new();
    }
    private readonly List<Particle> nodes = new();
    private readonly List<(int A,int B,float Length)> edges = new();
    private readonly float[] total;
    private readonly Vector3[] old;
    private bool ready;
    private float elapsed;
    private readonly float[] opening;
    public readonly Vector3[] OpeningOffset;

    // Apply the same control translation to simulation and rendering. Skin is
    // rebuilt from the live pose before each call, so the offset never accumulates.
    public void OpenSeam(GarmentRemesh.Control[] controls, float time, float high, float low)
    {
        for (int k = 0; k < controls.Length; k++)
        {
            var control = controls[k];
            if (control.Side == 0) continue;
            int i = firstControl + k;
            opening[i] = GarmentRemesh.OpeningFraction(control, time, high, low);
            OpeningOffset[i] = Vector3.TransformNormal(GarmentRemesh.Opening(control, opening[i]), Skin[i]);
            Skin[i].Translation += OpeningOffset[i];
        }
    }
    public int Count => nodes.Count;
    public int EdgeCount => edges.Count;
    public readonly Matrix4x4[] Skin;
    public readonly Vector3[] Correction;
    private readonly Vector3[] center, torque;
    private readonly float[] inertia;
    private readonly int firstControl;

    // First-order rigid fit about the weighted patch centroid. A shared
    // translation has zero moment. Clamp angular corrections for narrow patches.
    public (Vector3 Center,Vector3 Angle) Patch(int i) =>
        (center[i],Limit(torque[i]/Math.Max(1e-6f,inertia[i]),.15f));


    public GarmentMeshConstraints(List<RenderedGeometryVertex> vertices, List<int> indices, float[] mobility, int firstControl = int.MaxValue, GarmentRemesh.Control[]? controls=null)
    {
        this.firstControl=firstControl;
        opening = new float[mobility.Length];
        OpeningOffset = new Vector3[mobility.Length];
        center=new Vector3[mobility.Length];
        torque=new Vector3[mobility.Length];
        inertia=new float[mobility.Length];
        Skin = new Matrix4x4[mobility.Length];
        Correction = new Vector3[mobility.Length];
        total = new float[mobility.Length];
        var cells = new Dictionary<(int,int,int,int),int>();
        var map = new int[vertices.Count];
        Array.Fill(map,-1);
        foreach (int i in indices)
        {
            if (map[i] >= 0) continue;
            var v = vertices[i];
            var p = v.WorldPosition;
            if (!(p.LengthSquared() < 100)) throw new ArgumentException("Invalid garment position");
            // Do not weld opposite lips of a cut back together in the particle grid.
            int side=0;
            if(controls!=null)
                foreach(var weight in v.Influences)
                    if(weight.BoneIndex>=firstControl) side=controls[weight.BoneIndex-firstControl].Side;
            var key = (side,(int)MathF.Round(p.X*32), (int)MathF.Round(p.Y*32), (int)MathF.Round(p.Z*32));
            if (!cells.TryGetValue(key,out int k))
            {
                if (nodes.Count >= 4096) throw new ArgumentException("Garment exceeds particle budget");
                cells.Add(key,k = nodes.Count);
                nodes.Add(new Particle());
            }
            map[i] = k;
            var node = nodes[k];
            node.Rest += p;
            node.Samples++;
            foreach (var w in v.Influences)
                if ((uint)w.BoneIndex < mobility.Length && w.Weight > 0)
                    node.Weights[w.BoneIndex] = node.Weights.GetValueOrDefault(w.BoneIndex) + w.Weight;
        }
        old = new Vector3[Count];
        foreach (var node in nodes)
        {
            node.Rest /= node.Samples;
            float sum = 0;
            foreach (float w in node.Weights.Values) sum += w;
            foreach (var (b,w) in node.Weights)
            {
                node.Weights[b] = w/sum;
                node.Mobility += mobility[b]*w/sum;
                total[b] += w/sum;
            }
        }
        var seen = new HashSet<(int,int)>();
        for (int i=0; i<indices.Count; i++)
        {
            int a = map[indices[i]], b = map[indices[i%3==2 ? i-2 : i+1]];
            if (a>b) (a,b)=(b,a);
            if (a==b || nodes[a].Weights.Count==0 || nodes[b].Weights.Count==0 || !seen.Add((a,b))) continue;
            edges.Add((a,b,Vector3.Distance(nodes[a].Rest,nodes[b].Rest)));
        }
    }

    public void Advance(float dt, ReadOnlySpan<Capsule> body, float ground)
    {
        // A variable projection rate changes the balance between contact and
        // edge tension. Keep the last solved corrections between fixed ticks.
        const float h = 1f / 120;
        if (!(dt > 0)) return;
        elapsed += Math.Min(dt, .05f);
        int steps = (int)(elapsed / h);
        if (steps == 0) return;
        elapsed -= steps * h;
        Array.Clear(Correction);
        Array.Clear(center);
        Array.Clear(torque);
        Array.Clear(inertia);
        foreach (var p in nodes)
        {
            p.Target = default;
            p.Release = 0;
            foreach (var (b,w) in p.Weights)
            {
                p.Target += Vector3.Transform(p.Rest,Skin[b])*w;
                if (b >= firstControl) p.Release += opening[b] * w;
            }
            // Remeshed vertices carry 64/255 control weight. Only the torn
            // fraction loses tension. The remaining spring follows the body.
            p.Release = Math.Clamp(p.Release * (255f / 64), 0, 1);
            if (!ready || !(Vector3.DistanceSquared(p.Position,p.Target)<.36f))
            {
                p.Position = p.Target;
                p.Velocity = default;
            }
        }
        ready = true;
        float damping = MathF.Exp(-7*h);
        for (int step=0; step<steps; step++)
        {
            for (int i=0;i<Count;i++)
            {
                var p = nodes[i];
                old[i] = p.Position;
                p.Contact = false;
                p.Position += p.Velocity*(h*damping) - Vector3.UnitY*(9.81f*h*h);
                float spring = 60 + 3500*(1-p.Mobility)*(1-.96f*p.Release);
                p.Position = Vector3.Lerp(p.Position,p.Target,spring*h*h/(1+spring*h*h));
            }
            for (int pass=0;pass<4;pass++)
            {
                foreach (var (i,j,length) in edges)
                {
                    var a = nodes[i]; var b = nodes[j];
                    var delta = b.Position-a.Position;
                    float d = delta.Length();
                    if (d<1e-6f) continue;
                    var move = delta*((d-length)*.75f/(d*(a.Mobility+b.Mobility)));
                    a.Position += move*a.Mobility;
                    b.Position -= move*b.Mobility;
                }
                foreach (var p in nodes)
                {
                    foreach (var cap in body)
                    {
                        var axis = cap.B-cap.A;
                        var center = cap.A + axis*Math.Clamp(Vector3.Dot(p.Position-cap.A,axis)/Math.Max(1e-9f,axis.LengthSquared()),0,1);
                        var r = p.Position-center;
                        float d = r.LengthSquared();
                        if (d<cap.Radius*cap.Radius)
                        {
                            p.Contact = true;
                            p.Position = center + (d>1e-10f ? r/MathF.Sqrt(d) : Vector3.UnitZ)*cap.Radius;
                        }
                    }
                    p.Position = p.Target + Limit(p.Position-p.Target,.025f+.2f*p.Mobility);
                    if (p.Position.Y <= ground) { p.Position.Y = ground; p.Contact = true; }
                }
            }
            for (int i=0;i<Count;i++)
            {
                var p = nodes[i];
                var velocity = Limit((p.Position-old[i])/h,4);
                // Contact projection is not a bounce impulse. Dissipate tiny
                // corrections without freezing a patch when the body moves.
                if (p.Contact) velocity *= .65f;
                p.Velocity = velocity;
            }
        }
        foreach (var p in nodes)
            foreach (var (b,w) in p.Weights)
            {
                Correction[b] += (p.Position-p.Target)*(w/total[b]);
                if(b>=firstControl) center[b]+=p.Target*(w/total[b]);
            }
        if(firstControl>=Skin.Length) return;
        foreach(var p in nodes)
            foreach(var (b,w) in p.Weights)
            {
                if(b<firstControl) continue;
                var r=p.Target-center[b];
                torque[b]+=Vector3.Cross(r,p.Position-p.Target-Correction[b])*w;
                inertia[b]+=w*r.LengthSquared();
            }
    }

    private static Vector3 Limit(Vector3 v,float max) =>
        v.LengthSquared()>max*max ? Vector3.Normalize(v)*max : v;
}
