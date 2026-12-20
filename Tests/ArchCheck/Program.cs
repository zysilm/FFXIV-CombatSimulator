// Architecture check. Usage:
//   ArchCheck <pluginDir> <rules.json> [--refs dir]... [--max N] [--report file] [--signatures file] [--private]
//   ArchCheck --resources <dll>          (prints the embedded resource names of a built assembly, sorted)
//   ArchCheck --il <dll> [text]          (the metadata and a hash of every method body, one line per item; see IlDump.cs;
//                                         with text: the bodies of the methods whose name contains it)
//   ArchCheck --il-compare <old> <new>   (ok / look / bad lines; exit 1 on bad)
// A violation is one (file, type) pair where the file's module may not use the type's module: a module may use only
// modules in layers below its own, and never another module of its own layer.
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

if (args.Length >= 2 && args[0] == "--resources")
{
    using var pe = new PEReader(File.OpenRead(args[1]));
    var md = pe.GetMetadataReader();
    foreach (var n in md.ManifestResources.Select(h => md.GetString(md.GetManifestResource(h).Name)).OrderBy(x => x, StringComparer.Ordinal))
        Console.WriteLine(n);
    return 0;
}

if (args.Length >= 2 && args[0] == "--il")
{
    foreach (var line in args.Length > 2 ? IlDump.Bodies(args[1], args[2]) : IlDump.Lines(args[1])) Console.WriteLine(line);
    return 0;
}

if (args.Length >= 3 && args[0] == "--il-compare") return IlDump.Compare(args[1], args[2]) ? 0 : 1;

var root = Path.GetFullPath(args[0]).Replace('\\', '/').TrimEnd('/');
var rulesDoc = JsonDocument.Parse(File.ReadAllText(args[1])).RootElement;
var refDirs = new List<string>();
int max = int.MaxValue; string report = null, signatures = null; bool withPrivate = false;
for (int i = 2; i < args.Length; i++)
{
    if (args[i] == "--refs") refDirs.Add(args[++i]);
    else if (args[i] == "--max") max = int.Parse(args[++i]);
    else if (args[i] == "--report") report = args[++i];
    else if (args[i] == "--signatures") signatures = args[++i];
    else if (args[i] == "--private") withPrivate = true;
}

var rules = rulesDoc.GetProperty("rules").EnumerateArray().Select(r => (new Regex(r[0].GetString()), r[1].GetString())).ToList();
// Uses let through, each with its reason in the rules file: from which files, of which type.
var allowed = rulesDoc.GetProperty("allowed").EnumerateArray().Select(a => (From: new Regex(a.GetProperty("from").GetString()), Type: a.GetProperty("type").GetString())).ToList();
var rank = new Dictionary<string, int>();
var layers = rulesDoc.GetProperty("layers").EnumerateArray().ToList();
for (int i = 0; i < layers.Count; i++)
    foreach (var m in layers[i].GetProperty("modules").EnumerateArray()) rank[m.GetString()] = layers.Count - i;

var full = new SymbolDisplayFormat(SymbolDisplayGlobalNamespaceStyle.Included, SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
    (SymbolDisplayGenericsOptions)7, (SymbolDisplayMemberOptions)0xFF & ~SymbolDisplayMemberOptions.IncludeAccessibility, SymbolDisplayDelegateStyle.NameAndSignature,
    SymbolDisplayExtensionMethodStyle.StaticMethod, (SymbolDisplayParameterOptions)0xFF & ~SymbolDisplayParameterOptions.IncludeOptionalBrackets,
    SymbolDisplayPropertyStyle.ShowReadWriteDescriptor, SymbolDisplayLocalOptions.None, SymbolDisplayKindOptions.IncludeTypeKeyword,
    SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

var files = Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories).Select(f => f.Replace('\\', '/'))
    .Where(f => !f.Contains("/bin/") && !f.Contains("/obj/") && !f.Contains("/Tests/") && (withPrivate || !f.Contains("/Dev/Experimental/")))
    .OrderBy(f => f, StringComparer.Ordinal).ToList();
var symbols = withPrivate ? new[] { "DEV_EXPERIMENTAL", "RELEASE" } : new[] { "PUBLIC_BUILD", "RELEASE" };
var po = new CSharpParseOptions(LanguageVersion.Preview, preprocessorSymbols: symbols);
var trees = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), po, f)).ToList();
var refs = new List<MetadataReference>();
foreach (var d in refDirs)
    foreach (var dll in Directory.GetFiles(d, "*.dll"))
    {
        if (Path.GetFileName(dll) == "CombatSimulator.dll") continue;
        try { System.Reflection.AssemblyName.GetAssemblyName(dll); refs.Add(MetadataReference.CreateFromFile(dll)); } catch { }
    }
var implicitUsings = CSharpSyntaxTree.ParseText(
    "global using System;global using System.Collections.Generic;global using System.IO;global using System.Linq;global using System.Threading;global using System.Threading.Tasks;", po, "__implicit.cs");
var comp = CSharpCompilation.Create("CombatSimulator", trees.Append(implicitUsings), refs,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable));
// Source-generated members (GeneratedRegex) are the only errors expected here.
var errors = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "CS8795").ToList();

string Rel(string p) => p.Substring(root.Length + 1);
string ModuleOf(string rel)
{
    foreach (var (re, m) in rules) if (re.IsMatch(rel)) return m == "$FOLDER" ? rel.Substring(0, rel.IndexOf('/')) : m;
    return "?";
}
INamedTypeSymbol Outer(INamedTypeSymbol t) { while (t.ContainingType != null) t = t.ContainingType; return t.OriginalDefinition; }

// Everything another file can depend on: containing type, types, names, defaults, modifiers, constraints, bases.
string Signature(ISymbol m)
{
    var text = m.ToDisplayString(full);
    if (m is IFieldSymbol { HasConstantValue: true } f && !text.Contains(" = ")) text += " = " + f.ConstantValue;
    if (m is INamedTypeSymbol t)
    {
        text = string.Concat(new[] { (t.IsStatic, "static "), (t.IsAbstract && t.TypeKind == TypeKind.Class, "abstract "), (t.IsSealed && t.TypeKind == TypeKind.Class, "sealed ") }
            .Where(x => x.Item1).Select(x => x.Item2)) + text;
        var bases = (t.TypeKind == TypeKind.Enum ? new[] { t.EnumUnderlyingType } : t.TypeKind == TypeKind.Class && t.BaseType != null ? new[] { t.BaseType } : new INamedTypeSymbol[0])
            .Concat(t.Interfaces.OrderBy(i => i.ToDisplayString(full), StringComparer.Ordinal));
        text += " : " + string.Join(", ", bases.Select(b => b.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
    }
    return m.DeclaredAccessibility + " " + m.Kind + " " + text.Replace("\n", "\\n").Replace("\r", "\\r");
}

if (signatures != null)
{
    var lines = new List<string>();
    void Walk(INamespaceOrTypeSymbol s)
    {
        foreach (var m in s.GetMembers())
        {
            if (m is INamespaceSymbol ns) { Walk(ns); continue; }
            if (!m.Locations.Any(l => l.IsInSource) || m.IsImplicitlyDeclared) continue;
            lines.Add(Signature(m));
            if (m is INamedTypeSymbol t) Walk(t);
        }
    }
    Walk(comp.Assembly.GlobalNamespace);
    lines.Sort(StringComparer.Ordinal);
    File.WriteAllLines(signatures, lines);
    Console.WriteLine($"signatures: {lines.Count} lines -> {signatures}");
}

// The private module is included only to export signatures; the layer rules do not cover it.
if (withPrivate) return signatures != null ? 0 : 2;

// (from file, type) -> where the type is declared
var uses = new Dictionary<(string from, string type), (string to, string kind)>();
foreach (var tree in trees)
{
    var model = comp.GetSemanticModel(tree); var from = Rel(tree.FilePath);
    foreach (var n in tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
    {
        var si = model.GetSymbolInfo(n); ISymbol s = si.Symbol ?? si.CandidateSymbols.FirstOrDefault();
        if (s == null) continue;
        if (s is IAliasSymbol a) s = a.Target;
        INamedTypeSymbol t = null; string declFile = null;
        if (s is INamedTypeSymbol nt) t = nt;
        else if (s is IMethodSymbol || s is IPropertySymbol || s is IFieldSymbol || s is IEventSymbol)
        {
            t = s.ContainingType;
            if (s is IMethodSymbol ms && ms.ReducedFrom != null) s = ms.ReducedFrom;
            var dr = s.OriginalDefinition.DeclaringSyntaxReferences.FirstOrDefault();
            if (dr != null) declFile = Rel(dr.SyntaxTree.FilePath);
        }
        if (t == null || t.IsTupleType || !t.Locations.Any(l => l.IsInSource)) continue;
        var o = Outer(t);
        var typeFiles = o.DeclaringSyntaxReferences.Select(r => Rel(r.SyntaxTree.FilePath)).Distinct().ToList();
        if (declFile == null)
        {
            var own = t.OriginalDefinition.DeclaringSyntaxReferences.Select(r => Rel(r.SyntaxTree.FilePath)).Distinct().ToList();
            declFile = own.Count == 1 ? own[0]
                : typeFiles.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f) == o.Name) ?? typeFiles.OrderBy(f => f.Length).FirstOrDefault();
        }
        if (declFile == null || declFile == from) continue;
        var kind = o.Name == "Configuration" ? "settings"
            : o.TypeKind is TypeKind.Enum or TypeKind.Interface or TypeKind.Struct ? "misplaced" : "code";
        uses[(from, o.Name + "|" + declFile)] = (declFile, kind);
    }
}

var violations = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
var count = new Dictionary<string, HashSet<string>> { ["settings"] = new(), ["misplaced"] = new(), ["code"] = new() };
var unknown = new SortedSet<string>();
var exempt = new HashSet<string>();
foreach (var ((from, key), (to, kind)) in uses)
{
    string a = ModuleOf(from), b = ModuleOf(to), type = key.Split('|')[0];
    if (a == "?") unknown.Add(from);
    if (b == "?") unknown.Add(to);
    if (a == b || !rank.ContainsKey(a) || !rank.ContainsKey(b)) continue;
    if (rank[a] > rank[b]) continue;
    if (allowed.Any(x => x.Type == type && x.From.IsMatch(from))) { exempt.Add(from + ">" + type); continue; }
    var why = rank[a] < rank[b] ? "up" : "side";
    count[kind].Add(from + ">" + type);
    var k = $"{a} -> {b} [{why}]";
    if (!violations.TryGetValue(k, out var set)) violations[k] = set = new SortedSet<string>(StringComparer.Ordinal);
    set.Add($"{kind,-9} {type}  <-  {from}   (declared in {to})");
}
int total = count.Values.Sum(v => v.Count);
var sw = new StringWriter();
sw.WriteLine($"files {files.Count}  references {refs.Count}  compile errors {errors.Count}");
foreach (var e in errors.Take(5)) sw.WriteLine("  " + e.Id + " " + e.GetMessage());
foreach (var u in unknown) sw.WriteLine("  NO MODULE: " + u);
sw.WriteLine($"VIOLATIONS {total}  (settings {count["settings"].Count}, misplaced {count["misplaced"].Count}, code {count["code"].Count})  groups {violations.Count}  allowed {exempt.Count}");
foreach (var (k, set) in violations.OrderByDescending(v => v.Value.Count))
{
    sw.WriteLine($"{k}: {set.Count}");
    foreach (var l in set) sw.WriteLine("    " + l);
}
if (report != null) File.WriteAllText(report, sw.ToString());
Console.WriteLine(report != null ? sw.ToString().Split('\n').First(l => l.StartsWith("VIOLATIONS")) : sw.ToString());
if (unknown.Count > 0) { Console.WriteLine($"FAIL: {unknown.Count} files have no module"); return 2; }
if (errors.Count > 0) { Console.WriteLine($"FAIL: {errors.Count} compile errors, the result is not reliable"); return 3; }
if (total > max) { Console.WriteLine($"FAIL: {total} violations, allowed {max}"); return 1; }
return 0;
