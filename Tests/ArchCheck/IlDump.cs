using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// The metadata and code of a built assembly as sorted lines, one per item: T type (base, interfaces, layout, explicit
/// overrides), F field (layout, constant, marshalling), P property and E event (accessors), G generic parameter,
/// M method (parameters, import, hash of the body with every token written out as a name), A custom attribute (its
/// constructor and raw value). Two builds of the same code give the same lines wherever the source files lie.
/// Normalised, because it differs between builds of the same code: the order of lines, the commit hash behind "+" in
/// AssemblyInformationalVersion, and the numbers the compiler counts in file order inside its own names (see
/// <see cref="Names.Text"/>); a reference to a lambda or local function carries a hash of its body instead. The debug
/// directory (PDB path and id), the module id and token values are not written at all.
/// </summary>
static class IlDump
{
    private static readonly Dictionary<int, OpCode> Codes = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)).ToDictionary(o => (int)(ushort)o.Value);

    private static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..20];

    public static List<string> Lines(string dll)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var names = new Names(pe);
        var md = names.Md;
        var lines = new List<string>();

        void Attributes(string owner, CustomAttributeHandleCollection list)
        {
            foreach (var h in list)
            {
                var a = md.GetCustomAttribute(h);
                var ctor = names.Of(a.Constructor);
                lines.Add($"A {owner} [{ctor}] {Value(ctor, md.GetBlobReader(a.Value))}");
            }
        }
        string Constant(ConstantHandle h)
        {
            if (h.IsNil) return "";
            var c = md.GetConstant(h);
            return $" = {c.TypeCode} {Convert.ToHexString(md.GetBlobBytes(c.Value))}";
        }
        string Marshal(BlobHandle h) => h.IsNil ? "" : " marshal " + Convert.ToHexString(md.GetBlobBytes(h));
        void Generics(string owner, GenericParameterHandleCollection list)
        {
            foreach (var h in list)
            {
                var g = md.GetGenericParameter(h);
                lines.Add($"G {owner} #{g.Index} {md.GetString(g.Name)} {g.Attributes} : "
                    + string.Join(",", g.GetConstraints().Select(c => names.Of(md.GetGenericParameterConstraint(c).Type)).Order(StringComparer.Ordinal)));
                Attributes($"{owner} generic #{g.Index}", g.GetCustomAttributes());
            }
        }

        Attributes("assembly", md.GetAssemblyDefinition().GetCustomAttributes());
        Attributes("module", md.GetModuleDefinition().GetCustomAttributes());
        foreach (var th in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(th);
            var typeName = names.Of(th);
            var layout = type.GetLayout();
            // The order of the fields matters only where it lays out memory: structs and [StructLayout] classes.
            var order = (type.Attributes & TypeAttributes.LayoutMask) != TypeAttributes.SequentialLayout ? ""
                : $" fields {string.Join(",", type.GetFields().Select(f => md.GetFieldDefinition(f)).Where(f => (f.Attributes & FieldAttributes.Static) == 0).Select(f => names.Text(f.Name)))}";
            lines.Add($"T {typeName} {type.Attributes} : {(type.BaseType.IsNil ? "" : names.Of(type.BaseType))} "
                + string.Join(",", type.GetInterfaceImplementations().Select(i => names.Of(md.GetInterfaceImplementation(i).Interface)).Order(StringComparer.Ordinal))
                + (layout.IsDefault ? "" : $" pack {layout.PackingSize} size {layout.Size}") + order);
            Attributes(typeName, type.GetCustomAttributes());
            Generics(typeName, type.GetGenericParameters());
            foreach (var i in type.GetMethodImplementations().Select(md.GetMethodImplementation))
                lines.Add($"T {typeName} overrides {names.Of(i.MethodDeclaration)} with {names.Of(i.MethodBody)}");
            foreach (var fh in type.GetFields())
            {
                var f = md.GetFieldDefinition(fh);
                lines.Add($"F {names.Of(fh)} : {f.DecodeSignature(names, null)} {f.Attributes}{(f.GetOffset() < 0 ? "" : " offset " + f.GetOffset())}"
                    + Constant(f.GetDefaultValue()) + Marshal(f.GetMarshallingDescriptor()));
                Attributes(names.Of(fh), f.GetCustomAttributes());
            }
            string Accessor(string what, MethodDefinitionHandle h) => h.IsNil ? "" : $" {what} {names.Of(h)}";
            foreach (var p in type.GetProperties().Select(md.GetPropertyDefinition))
            {
                var a = p.GetAccessors();
                var name = $"{typeName}::{names.Text(p.Name)} {Names.Sig(p.DecodeSignature(names, null))}";
                lines.Add($"P {name} {p.Attributes}{Constant(p.GetDefaultValue())}{Accessor("get", a.Getter)}{Accessor("set", a.Setter)}{string.Concat(a.Others.Select(o => Accessor("other", o)))}");
                Attributes("property " + name, p.GetCustomAttributes());
            }
            foreach (var e in type.GetEvents().Select(md.GetEventDefinition))
            {
                var a = e.GetAccessors();
                var name = $"{typeName}::{names.Text(e.Name)}";
                lines.Add($"E {name} : {names.Of(e.Type)} {e.Attributes}{Accessor("add", a.Adder)}{Accessor("remove", a.Remover)}{Accessor("raise", a.Raiser)}{string.Concat(a.Others.Select(o => Accessor("other", o)))}");
                Attributes("event " + name, e.GetCustomAttributes());
            }
            foreach (var mh in type.GetMethods())
            {
                var m = md.GetMethodDefinition(mh);
                var name = names.Of(mh);
                var parameters = new List<string>();
                foreach (var p in m.GetParameters().Select(md.GetParameter)) // number 0 is the return value
                {
                    parameters.Add($"{p.SequenceNumber} {names.Text(p.Name)} {p.Attributes}{Constant(p.GetDefaultValue())}{Marshal(p.GetMarshallingDescriptor())}");
                    Attributes($"{name} parameter {p.SequenceNumber}", p.GetCustomAttributes());
                }
                var import = m.GetImport();
                lines.Add($"M {name} {m.Attributes} {m.ImplAttributes} [{string.Join("; ", parameters)}]"
                    + (import.Module.IsNil ? "" : $" import {md.GetString(md.GetModuleReference(import.Module).Name)}!{md.GetString(import.Name)} {import.Attributes}")
                    + " " + Hash(names.Body(mh, true)));
                Attributes(name, m.GetCustomAttributes());
                Generics(name, m.GetGenericParameters());
            }
        }
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    /// <summary>An attribute's raw value: printable characters as they are, other bytes as \XX.</summary>
    private static string Value(string ctor, BlobReader blob)
    {
        var all = blob.ReadBytes(blob.Length);
        blob.Reset();
        // These two hold one string that differs between builds: the state machine's numbered name, the commit hash.
        if (ctor.Contains("StateMachineAttribute::.ctor") || ctor.Contains("AssemblyInformationalVersionAttribute::.ctor"))
        {
            blob.ReadUInt16();
            return Names.Text(Regex.Replace(blob.ReadSerializedString() ?? "null", @"\+[0-9a-f]{40}$", "+#"));
        }
        return string.Concat(all.Select(b => b is >= 0x20 and < 0x7F and not (byte)'\\' ? ((char)b).ToString() : $"\\{b:X2}"));
    }

    /// <summary>The written-out bodies of the methods whose name contains <paramref name="text"/>, without offsets.</summary>
    public static IEnumerable<string> Bodies(string dll, string text)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var names = new Names(pe);
        foreach (var mh in names.Md.MethodDefinitions)
        {
            var name = names.Of(mh);
            if (!name.Contains(text) || names.Body(mh, true) is not { Length: > 0 } body) continue;
            yield return "== " + name;
            foreach (var line in body.Split('\n')) yield return NoOffset(line);
        }
    }

    private static string NoOffset(string line) => Regex.Replace(line, @"^\d+ ", "");

    /// <summary>
    /// Compares two builds and prints ok, look (a person has to judge) or bad lines; returns false when one is bad.
    /// The field initialisers of a partial class run in the path order of its files, so moving files may reorder them:
    /// a constructor may differ in the order of its initialisers and in nothing else.
    /// </summary>
    public static bool Compare(string oldDll, string newDll)
    {
        List<string> a = Lines(oldDll), b = Lines(newDll), gone = Without(a, b), added = Without(b, a);
        if (gone.Count + added.Count == 0) { Console.WriteLine("ok identical"); return true; }
        string NoHash(string l) => l[..l.LastIndexOf(' ')];
        bool Ctor(string l) => Regex.IsMatch(l, @"^M \S+::\.c?ctor ");
        // Equal apart from the body hash of constructors? The lists are sorted.
        if (!gone.Concat(added).All(Ctor) || !gone.Select(NoHash).Order(StringComparer.Ordinal).SequenceEqual(added.Select(NoHash).Order(StringComparer.Ordinal)))
        {
            Console.WriteLine($"bad {gone.Count + added.Count} lines differ");
            foreach (var l in gone.Select(l => "< " + l).Concat(added.Select(l => "> " + l)).Take(6)) Console.WriteLine("bad   " + l);
            return false;
        }
        Dictionary<string, (string, string)> olds = Constructors(oldDll), news = Constructors(newDll);
        bool good = true;
        foreach (var name in gone.Select(l => NoHash(l)[2..]).Distinct())
        {
            var (verdict, why) = !olds.TryGetValue(name, out var o) || !news.TryGetValue(name, out var n)
                ? ("bad", "several constructors have this name") : Reordered(o.Item1, n.Item1, o.Item2, name.Contains("::.cctor "));
            Console.WriteLine($"{verdict} {name[..name.IndexOf(' ')]}: {why}");
            good &= verdict != "bad";
        }
        return good;
    }

    private static List<string> Without(List<string> a, List<string> b)
    {
        var left = b.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        return a.Where(x => !left.TryGetValue(x, out var n) || (left[x] = n - 1) < 0).ToList();
    }

    /// <summary>Constructors by the M line without its hash: (body, base type). Names that occur twice are left out.</summary>
    private static Dictionary<string, (string, string)> Constructors(string dll)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var names = new Names(pe);
        var found = new List<(string Key, string Body, string Base)>();
        foreach (var mh in names.Md.MethodDefinitions)
        {
            var m = names.Md.GetMethodDefinition(mh);
            if (names.Md.GetString(m.Name) is not (".ctor" or ".cctor")) continue;
            var parent = names.Md.GetTypeDefinition(m.GetDeclaringType()).BaseType;
            found.Add((names.Of(mh), names.Body(mh, true), parent.IsNil ? "" : names.Of(parent)));
        }
        var lines = Lines(dll).Where(l => l.StartsWith("M ")).Select(l => l[2..l.LastIndexOf(' ')]).ToList();
        return found.GroupBy(f => f.Key).Where(g => g.Count() == 1)
            .ToDictionary(g => lines.First(l => l.StartsWith(g.Key + " ")), g => (g.First().Body, g.First().Base));
    }

    private static (string, string) Reordered(string oldBody, string newBody, string parent, bool isStatic)
    {
        // Each initialiser ends by storing its field, so cutting after every store leaves whole initialisers (or parts of
        // one, when it stores into a new object). From the call of the base constructor on, nothing may move.
        (List<string> Head, List<string> Init, List<string> Tail) Cut(string body)
        {
            List<string> head = new(), parts = new(); var cur = new StringBuilder(); int tail = -1;
            foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!char.IsDigit(line[0])) { head.Add(line); continue; }
                var l = NoOffset(line);
                if (tail < 0 && !isStatic && l.StartsWith($"call {parent}::.ctor ")) tail = parts.Count;
                cur.Append(l).Append('\n');
                if (l.StartsWith("stfld ") || l.StartsWith("stsfld ")) { parts.Add(cur.ToString()); cur.Clear(); }
            }
            parts.Add(cur.ToString());
            if (tail < 0) tail = isStatic ? parts.Count - 1 : 0;
            return (head, parts[..tail], parts[tail..]);
        }
        var (oh, oi, ot) = Cut(oldBody);
        var (nh, ni, nt) = Cut(newBody);
        if (!oh.SequenceEqual(nh) || !ot.SequenceEqual(nt) || Without(oi, ni).Count + Without(ni, oi).Count > 0)
            return ("bad", "differs in more than the order of its field initialisers");
        if (isStatic) return ("look", "static initialisers run in another order");
        var reads = oi.SelectMany(p => p.Split('\n')).Where(l => Regex.IsMatch(l, @"^(ldfld|ldflda|ldsfld|ldsflda|call|callvirt|calli|ldftn) ")
            && !l.Contains("::.ctor ") && !l.Contains("<>9") && !(l.StartsWith("ldftn ") && l.Contains("b__#"))).Distinct().ToList();
        return reads.Count == 0 ? ("ok", "only the order of its field initialisers differs")
            : ("look", $"initialisers run in another order and read or call: {string.Join(" | ", reads.Take(3))}{(reads.Count > 3 ? $" | +{reads.Count - 3}" : "")}");
    }

    private sealed class Names(PEReader pe) : ISignatureTypeProvider<string, object>
    {
        private readonly MetadataReader md = pe.GetMetadataReader();
        private readonly Dictionary<MethodDefinitionHandle, string> bodyHash = new();
        private bool hashes;
        public MetadataReader Md => md;

        /// <summary>The body with names for tokens; <paramref name="withHashes"/>: references to lambdas and local
        /// functions, whose numbers are blanked, carry the hash of the body they name.</summary>
        public string Body(MethodDefinitionHandle h, bool withHashes)
        {
            var m = md.GetMethodDefinition(h);
            if (m.RelativeVirtualAddress == 0 || (m.ImplAttributes & MethodImplAttributes.CodeTypeMask) != 0) return "";
            var block = pe.GetMethodBody(m.RelativeVirtualAddress);
            var before = hashes; hashes = withHashes;
            var sb = new StringBuilder();
            if (!block.LocalSignature.IsNil)
                sb.Append(block.LocalVariablesInitialized ? "locals init " : "locals ").Append(string.Join(",", md.GetStandaloneSignature(block.LocalSignature).DecodeLocalSignature(this, null))).Append('\n');
            foreach (var r in block.ExceptionRegions)
                sb.Append($"{r.Kind} {r.TryOffset} {r.TryLength} {r.HandlerOffset} {r.HandlerLength} {r.FilterOffset} {(r.CatchType.IsNil ? "" : Of(r.CatchType))}\n");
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
                    case OperandType.InlineString: // escaped: one instruction stays one line
                        sb.Append(md.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF)).Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r")); break;
                    case OperandType.InlineField: case OperandType.InlineMethod: case OperandType.InlineTok: case OperandType.InlineType: case OperandType.InlineSig:
                        sb.Append(Of(MetadataTokens.EntityHandle(il.ReadInt32()))); if (hashes) sb.Append(Lambda); Lambda = ""; break;
                    default: sb.Append(il.ReadInt32()); break; // InlineI, InlineBrTarget, ShortInlineR
                }
                sb.Append('\n');
            }
            hashes = before;
            return sb.ToString();
        }

        // Set by Of for a numbered method: " @<hash of its body>". The hashed body names other lambdas without a hash.
        private string Lambda = "";

        /// <summary>A name with the compiler's running numbers blanked: they count the members of a partial class in file
        /// order. Numbers written by the programmer stay.</summary>
        public static string Text(string s)
        {
            if (!s.Contains('<')) return s;
            s = Regex.Replace(s, @">([a-fh-z0-9])__(\D*?)\d+(_\d+)*", ">$1__$2#");         // <M>b__12_0, <M>d__12, <>9__12_0, <x>5__2
            s = Regex.Replace(s, @"\|\d+(_\d+)*", "|#");                                // <M>g__Local|12_0
            s = Regex.Replace(s, @"<\d+>__", "<#>__");                                  // <0>__Method, cached method groups
            return Regex.Replace(s, @">F[0-9A-F]{64}__", ">F#__");                      // file-local types: a hash of the path
        }
        public string Text(StringHandle h) => Text(md.GetString(h));

        public static string Sig(MethodSignature<string> s)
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
                    var name = Text(m.Name);
                    if (hashes && name.Contains('#'))
                    {
                        if (!bodyHash.TryGetValue((MethodDefinitionHandle)h, out var hash))
                            bodyHash[(MethodDefinitionHandle)h] = hash = Hash(Body((MethodDefinitionHandle)h, false));
                        Lambda = " @" + hash;
                    }
                    return $"{Of(m.GetDeclaringType())}::{name} {Sig(m.DecodeSignature(this, null))}";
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
