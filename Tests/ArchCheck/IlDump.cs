using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// One line per method, field and type of a built assembly, sorted: the method's name and signature and a hash of its
/// body with every token written out as a name. Two builds of the same code give the same lines wherever the source files
/// lie. Numbers inside compiler-generated names (closures, lambdas, iterators) are blanked: they count the members of a
/// partial class in file order.
/// </summary>
static class IlDump
{
    private static readonly Dictionary<int, OpCode> Codes = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)).ToDictionary(o => (int)(ushort)o.Value);

    public static IEnumerable<string> Lines(string dll)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var names = new Names(pe.GetMetadataReader());
        var md = names.Md;
        var lines = new List<string>();
        foreach (var th in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(th);
            var typeName = names.Of(th);
            lines.Add($"T {typeName} {type.Attributes} : {(type.BaseType.IsNil ? "" : names.Of(type.BaseType))} "
                + string.Join(",", type.GetInterfaceImplementations().Select(i => names.Of(md.GetInterfaceImplementation(i).Interface)).Order(StringComparer.Ordinal)));
            foreach (var fh in type.GetFields())
            {
                var f = md.GetFieldDefinition(fh);
                var constant = f.GetDefaultValue().IsNil ? "" : " = " + Convert.ToHexString(md.GetBlobBytes(md.GetConstant(f.GetDefaultValue()).Value));
                lines.Add($"F {names.Of(fh)} : {f.DecodeSignature(names, null)} {f.Attributes}{constant}");
            }
            foreach (var mh in type.GetMethods())
            {
                var m = md.GetMethodDefinition(mh);
                var body = m.RelativeVirtualAddress == 0 || (m.ImplAttributes & System.Reflection.MethodImplAttributes.CodeTypeMask) != 0
                    ? "" : Body(pe.GetMethodBody(m.RelativeVirtualAddress), names);
                lines.Add($"M {names.Of(mh)} {m.Attributes} {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..20]}");
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>The written-out bodies of the methods whose name contains <paramref name="text"/>, without offsets.</summary>
    public static IEnumerable<string> Bodies(string dll, string text)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var names = new Names(pe.GetMetadataReader());
        foreach (var mh in names.Md.MethodDefinitions)
        {
            var name = names.Of(mh);
            var rva = names.Md.GetMethodDefinition(mh).RelativeVirtualAddress;
            if (rva == 0 || !name.Contains(text)) continue;
            yield return "== " + name;
            foreach (var line in Body(pe.GetMethodBody(rva), names).Split('\n')) yield return Regex.Replace(line, @"^\d+ ", "");
        }
    }

    private static string Body(MethodBodyBlock block, Names names)
    {
        var sb = new StringBuilder();
        if (!block.LocalSignature.IsNil)
            sb.Append(string.Join(",", names.Md.GetStandaloneSignature(block.LocalSignature).DecodeLocalSignature(names, null))).Append('\n');
        foreach (var r in block.ExceptionRegions)
            sb.Append($"{r.Kind} {r.TryOffset} {r.TryLength} {r.HandlerOffset} {r.HandlerLength} {r.FilterOffset} {(r.CatchType.IsNil ? "" : names.Of(r.CatchType))}\n");
        var il = block.GetILReader();
        while (il.RemainingBytes > 0)
        {
            int at = il.Offset, b = il.ReadByte();
            if (b == 0xFE) b = 0xFE00 | il.ReadByte();
            var op = Codes[b];
            sb.Append(at).Append(' ').Append(op.Name).Append(' ');
            switch (op.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineI: case OperandType.ShortInlineVar: sb.Append(il.ReadByte()); break;
                case OperandType.InlineVar: sb.Append(il.ReadUInt16()); break;
                case OperandType.InlineI8: case OperandType.InlineR: sb.Append(il.ReadInt64()); break;
                case OperandType.InlineSwitch: for (int n = il.ReadInt32(); n > 0; n--) sb.Append(il.ReadInt32()).Append(','); break;
                case OperandType.InlineString: sb.Append(names.Md.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF))); break;
                case OperandType.InlineField: case OperandType.InlineMethod: case OperandType.InlineTok: case OperandType.InlineType: case OperandType.InlineSig:
                    sb.Append(names.Of(MetadataTokens.EntityHandle(il.ReadInt32()))); break;
                default: sb.Append(il.ReadInt32()); break; // InlineI, InlineBrTarget, ShortInlineR
            }
            sb.Append('\n');
        }
        return sb.ToString();
    }

    private sealed class Names(MetadataReader md) : ISignatureTypeProvider<string, object>
    {
        public MetadataReader Md => md;

        private string Text(StringHandle h)
        {
            var s = md.GetString(h);
            return s.Contains('<') ? Regex.Replace(s, @"\d+", "#") : s;
        }

        private static string Sig(MethodSignature<string> s)
            => $"{s.Header} `{s.GenericParameterCount} {s.ReturnType}({string.Join(",", s.ParameterTypes)})";

        public string Of(EntityHandle h)
        {
            switch (h.Kind)
            {
                case HandleKind.TypeDefinition: return GetTypeFromDefinition(md, (TypeDefinitionHandle)h, 0);
                case HandleKind.TypeReference: return GetTypeFromReference(md, (TypeReferenceHandle)h, 0);
                case HandleKind.TypeSpecification: return md.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(this, null);
                case HandleKind.MethodDefinition:
                    var m = md.GetMethodDefinition((MethodDefinitionHandle)h);
                    return $"{Of(m.GetDeclaringType())}::{Text(m.Name)} {Sig(m.DecodeSignature(this, null))}";
                case HandleKind.FieldDefinition:
                    var f = md.GetFieldDefinition((FieldDefinitionHandle)h);
                    return $"{Of(f.GetDeclaringType())}::{Text(f.Name)}";
                case HandleKind.MemberReference:
                    var r = md.GetMemberReference((MemberReferenceHandle)h);
                    return $"{Of(r.Parent)}::{Text(r.Name)} " + (r.GetKind() == MemberReferenceKind.Method
                        ? Sig(r.DecodeMethodSignature(this, null)) : r.DecodeFieldSignature(this, null));
                case HandleKind.MethodSpecification:
                    var s = md.GetMethodSpecification((MethodSpecificationHandle)h);
                    return $"{Of(s.Method)}<{string.Join(",", s.DecodeSignature(this, null))}>";
                case HandleKind.StandaloneSignature: return Sig(md.GetStandaloneSignature((StandaloneSignatureHandle)h).DecodeMethodSignature(this, null));
                default: return h.Kind.ToString();
            }
        }

        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle h, byte raw)
        {
            var t = md.GetTypeDefinition(h);
            var outer = t.GetDeclaringType();
            return outer.IsNil ? $"{md.GetString(t.Namespace)}.{Text(t.Name)}" : $"{Of(outer)}/{Text(t.Name)}";
        }

        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle h, byte raw)
        {
            var t = md.GetTypeReference(h);
            return t.ResolutionScope.Kind == HandleKind.TypeReference ? $"{Of(t.ResolutionScope)}/{Text(t.Name)}" : $"{md.GetString(t.Namespace)}.{Text(t.Name)}";
        }

        public string GetTypeFromSpecification(MetadataReader reader, object c, TypeSpecificationHandle h, byte raw) => Of(h);
        public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
        public string GetSZArrayType(string e) => e + "[]";
        public string GetArrayType(string e, ArrayShape s) => $"{e}[{s.Rank}]";
        public string GetByReferenceType(string e) => e + "&";
        public string GetPointerType(string e) => e + "*";
        public string GetPinnedType(string e) => e + " pinned";
        public string GetGenericInstantiation(string g, ImmutableArray<string> a) => $"{g}<{string.Join(",", a)}>";
        public string GetGenericMethodParameter(object c, int i) => "!!" + i;
        public string GetGenericTypeParameter(object c, int i) => "!" + i;
        public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr " + Sig(s);
        public string GetModifiedType(string m, string t, bool required) => $"{t} mod({m})";
    }
}
