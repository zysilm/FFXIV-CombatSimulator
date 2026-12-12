using System.Numerics;
using System.Reflection;
using Lumina;
using CombatSimulator.Animation;


internal static partial class Seams
{
    internal static void Remesh(string[] args)
    {
        if (args.Length < 3) throw new ArgumentException("cloth-remesh <Penumbra plugin directory> <models...>");
        using var game = new GameData(Environment.GetEnvironmentVariable("FFXIV_SQPACK") ?? @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        var skeleton = Skeleton.Read(game.GetFile("chara/human/c0201/skeleton/base/b0001/skl_c0201b0001.sklb")!.Data);
        var hosts = skeleton.Names.Concat((Environment.GetEnvironmentVariable("CLOTH_HOSTS") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries)).Distinct().ToArray();
        var writer = Assembly.LoadFrom(Path.Combine(args[1], "Penumbra.GameData.dll")).GetType("Penumbra.GameData.Files.MdlFile", true)!;
        foreach (var path in args.Skip(2))
        {
            var data = ReadProbe(File.ReadAllBytes(path));
            uint attributes = uint.Parse(Environment.GetEnvironmentVariable("CLOTH_ATTRIBUTES") ?? uint.MaxValue.ToString());
            if (GarmentRemesh.Generate(writer, data, [], new()) != null) throw new Exception("Missing skeleton accepted");
            var root = Path.Combine(Path.GetTempPath(), "CombatSimulator", "remesh-tests");
            var result = GarmentModelCache.Get(root, writer, data.Data, hosts, new(), ReadProbe, attributes: attributes) ?? throw new Exception("Unsupported model");
            var cached = GarmentModelCache.Get(root, writer, data.Data, hosts, new(), _ => throw new Exception("Cache miss"), attributes: attributes);
            if (cached == null || !cached.Controls.SequenceEqual(result.Controls)) throw new Exception("Invalid cache");
            var output = ReadProbe(File.ReadAllBytes(result.File));
            var (original, faces) = Decode(data);
            bool lower=path.EndsWith("_dwn.mdl",StringComparison.OrdinalIgnoreCase);
            {
                var (visible,visibleFaces) = Decode(data,null,attributes);
                var preferred = Enum.Parse<TearLocation>(Environment.GetEnvironmentVariable("CLOTH_LOCATION") ?? "Front");
                bool straight = Environment.GetEnvironmentVariable("CLOTH_STRAIGHT") == "1";
                bool[]? protectedShapes = null;
                if (Environment.GetEnvironmentVariable("CLOTH_ACTIVE_SHAPES") is { } keys)
                    protectedShapes = data.Shapes.Select(shape => keys.Split(',').Contains(
                        RenderedGeometryDecoder.StringAt(data.Strings, shape.StringOffset))).ToArray();
                var cut=GarmentRemesh.Generate(writer,data,hosts,new(),true,lower,attributes,preferred,straight,protectedShapes)!;
                var entry=GarmentModelCache.Get(root,writer,data.Data,hosts,new(),ReadProbe,true,lower,attributes,preferred,straight,protectedShapes)!;
                if(entry.File==result.File || !File.ReadAllBytes(entry.File).SequenceEqual(cut.Bytes)) throw new Exception("Tear cache mismatch");
                var torn=ReadProbe(cut.Bytes);
                var (closed,ids)=Decode(torn,null,attributes);
                if(ids.Count!=visibleFaces.Count || ids.Where((id,k)=>Vector3.DistanceSquared(closed[id].WorldPosition,visible[visibleFaces[k]].WorldPosition)>1e-9f).Any())
                    throw new Exception("Tear changed rest shape");
                for (int shape=0;shape<data.Shapes.Length;shape++)
                {
                    if (protectedShapes == null || protectedShapes[shape])
                    {
                        var key = data.Shapes[shape];
                        foreach (var range in data.ShapeMeshes.Skip(key.ShapeMeshStartIndex[0]).Take(key.ShapeMeshCount[0]))
                        for (uint j = 0; j < range.ShapeValueCount; j++)
                        {
                            var value = data.ShapeValues[range.ShapeValueOffset + j];
                            int index = checked((int)(range.MeshIndexOffset + value.BaseIndicesIndex) * 2);
                            if (BitConverter.ToUInt16(data.Data, checked((int)data.FileHeader.IndexOffset[0] + index)) !=
                                BitConverter.ToUInt16(torn.Data, checked((int)torn.FileHeader.IndexOffset[0] + index)))
                                throw new Exception($"Modified protected index for shape {shape}");
                        }
                    }
                    var (before,oldIds)=Decode(data,null,attributes,shape);
                    var (after,newIds)=Decode(torn,null,attributes,shape);
                    if (oldIds.Count!=newIds.Count || oldIds.Where((id,k)=>
                        Vector3.DistanceSquared(before[id].WorldPosition,after[newIds[k]].WorldPosition)>1e-9f).Any())
                        throw new Exception($"Tear changed shape {shape}");
                }
                var skin=Enumerable.Repeat(Matrix4x4.Identity,cut.First+cut.Controls.Length).ToArray();
                for(int k=0;k<cut.Controls.Length;k++)
                    skin[cut.First+k]=Matrix4x4.CreateTranslation(GarmentRemesh.Opening(cut.Controls[k],1));
                var panel = new GarmentMeshConstraints(closed,ids,
                    Enumerable.Range(0,skin.Length).Select(i=>i<cut.First ? .06f : 1f).ToArray(),cut.First,cut.Controls);
                for (int frame=0;frame<150;frame++)
                {
                    Array.Fill(panel.Skin,Matrix4x4.Identity);
                    panel.OpenSeam(cut.Controls,frame/60f,2,0);
                    panel.Advance(frame%2==0 ? .010f : .023333f,[],float.NegativeInfinity);
                }
                for(int k=0;k<cut.Controls.Length;k++)
                {
                    var delta = panel.Correction[cut.First+k]*3;
                    if(delta.Length()>.16f) delta=Vector3.Normalize(delta)*.16f;
                    skin[cut.First+k].Translation+=delta;
                }
                var (opened,_)=Decode(torn,skin,attributes);
                var gaps=Enumerable.Range(0,ids.Count).GroupBy(k=>visibleFaces[k]).Select(g=>g.Max(k=>Vector3.Distance(opened[ids[k]].WorldPosition,opened[ids[g.First()]].WorldPosition))).ToArray();
                if (Environment.GetEnvironmentVariable("CLOTH_REQUIRE_ALL") == "1" || Environment.GetEnvironmentVariable("CLOTH_REQUIRE_FB") == "1")
                {
                    foreach (int kind in (lower ? new[] {2,6,3,4} : new[] {1,5,3,4}).Take(Environment.GetEnvironmentVariable("CLOTH_REQUIRE_ALL") == "1" ? 4 : 2))
                    {
                        var widths = Enumerable.Range(0,ids.Count).GroupBy(k=>visibleFaces[k])
                            .Where(g=>closed[ids[g.First()]].Influences.Any(w=>w.BoneIndex>=cut.First &&
                                Math.Abs(cut.Controls[w.BoneIndex-cut.First].Side)==kind))
                            .Select(g=>g.Max(k=>Vector3.Distance(opened[ids[k]].WorldPosition,opened[ids[g.First()]].WorldPosition)));
                        float width = widths.DefaultIfEmpty().Max();
                        Console.WriteLine($"Seam {kind}: {width*1000:F1} mm");
                        if (!(width > .01f)) throw new Exception($"Missing seam {kind}");
                    }
                }
                if (Environment.GetEnvironmentVariable("CLOTH_REQUIRE_SIDE") == "1" &&
                    (!cut.Controls.Any(c=>c.Side==3) || !cut.Controls.Any(c=>c.Side==-3) ||
                     cut.Controls.Any(c=>Math.Abs(c.Side)==2) || !gaps.Any(x=>x>.04f)))
                    throw new Exception("Expected a lateral opening only");
                Console.WriteLine($"tear kind={string.Join(",",cut.Controls.Select(c=>Math.Abs(c.Side)).Distinct())} controls={cut.Controls.Count(c=>c.Side!=0)} duplicates={closed.Count-visible.Count} separated={gaps.Count(x=>x>.04f)} max={gaps.Max():F3}");
                if((attributes!=uint.MaxValue || closed.Count>visible.Count) && !gaps.Any(x=>x>.04f)) throw new Exception("Split did not open");
            }
            var (rest, indices) = Decode(output);
            if (!faces.SequenceEqual(indices) || rest.Count != original.Count ||
                rest.Where((v, i) => Vector3.DistanceSquared(v.WorldPosition, original[i].WorldPosition) > 1e-10f).Any())
                throw new InvalidDataException("Changed rest geometry");
            Console.Write($"{rest.Count} vertices, {output.BoneTables.Length} tables, ");
            var cloth = new GarmentMeshConstraints(rest, indices, Enumerable.Repeat(.6f, output.BoneNameOffsets.Length).ToArray(), result.First);
            Array.Fill(cloth.Skin, Matrix4x4.Identity);
            float peak = 0;
            for (int frame = 0; frame < 30; frame++)
            {
                cloth.Advance(1f / 60, [new(Vector3.UnitY, Vector3.UnitY * 1.4f, .18f)], 0);
                for (int b = result.First; b < cloth.Skin.Length; b++)
                {
                    var (center, angle) = cloth.Patch(b);
                    if (!(angle.Length() <= .15001f && float.IsFinite(center.LengthSquared()))) throw new Exception("Invalid rotation");
                    peak = Math.Max(peak, angle.Length());
                }
            }
            Console.Write($"rotation={peak:F3} ");
            CheckMotion(output, result.First, result.Controls.Select(x => x.Bone).ToArray(), skeleton);
        }
    }

    private static ModelGeometryData ReadProbe(byte[] bytes)
    {
        object?[] parameters = { bytes, null };
        if (!(bool)RawParser().Invoke(null, parameters)!) throw new InvalidDataException("Parser rejected model");
        var data = new ModelGeometryData();
        foreach (var f in typeof(ModelGeometryData).GetFields())
            f.SetValue(data, parameters[1]!.GetType().GetField(f.Name)!.GetValue(parameters[1]));
        return data;
    }
    private static void CheckMotion(ModelGeometryData data, int start, string[] spare, Skeleton skeleton)
    {
        var (rest, _) = Decode(data);
        var skin = Enumerable.Repeat(Matrix4x4.Identity, start + spare.Length).ToArray();
        int min = int.MaxValue, max = 0;
        for (int i = 0; i < spare.Length; i++)
        {
            var reference = skeleton.Model[skeleton.Index(spare[i])];
            if (!Matrix4x4.Invert(reference, out var inverse)) throw new InvalidDataException("Singular reference");
            skin[start + i] = inverse * reference * Matrix4x4.CreateTranslation(0, .16f, 0);
            var (posed, _) = Decode(data, skin);
            int moved = 0;
            float peak = 0;
            if (posed.Count != rest.Count) throw new InvalidDataException("Vertex count changed");
            for (int j = 0; j < rest.Count; j++)
            {
                var delta = posed[j].WorldPosition - rest[j].WorldPosition;
                float expected = .16f * rest[j].Influences.Where(x => x.BoneIndex == start + i).Sum(x => x.Weight);
                if (!(Vector3.Distance(delta, Vector3.UnitY * expected) < 1e-5f)) throw new InvalidDataException("Unexpected movement");
                if (delta.Y > .001f) moved++;
                peak = Math.Max(peak, delta.Y);
            }
            if (peak < .0399f) throw new InvalidDataException("No independent control point");
            min = Math.Min(min, moved);
            max = Math.Max(max, moved);
            skin[start + i] = Matrix4x4.Identity;
        }
        Console.WriteLine($"passed={spare.Length} peak=40mm moved>1mm per bone={min}..{max}");
    }
}
