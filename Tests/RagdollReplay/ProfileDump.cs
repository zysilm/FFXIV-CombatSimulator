// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections;
using System.Reflection;
using System.Text;
using CombatSimulator.Animation;

namespace RagdollReplay;

/// <summary>
/// --profile-dump: the plugin's humanoid skeleton profile (FfxivHumanoidProfile.Profile) as text, every field of every
/// object it holds, so a library change that must not touch the profile's data can be checked byte for byte.
///
///   RagdollReplay --profile-dump &lt;out.txt&gt; [--compare &lt;baseline.txt&gt;]
///
/// Fields are read by reflection (public and private, the backing fields of properties under the property's name), in
/// declaration order; arrays and lists keep their order, dictionaries are sorted by key (their own order depends on
/// string hashing, which changes from run to run), and so are sets; floats are the hex of their bits, enums their number. Exit code 0
/// when written (and, with --compare, identical to the baseline).
/// </summary>
internal static class ProfileDump
{
    public static int Run(string[] args)
    {
        var at = Array.IndexOf(args, "--profile-dump");
        var outPath = at + 1 < args.Length && !args[at + 1].StartsWith("--", StringComparison.Ordinal) ? args[at + 1] : null;
        var compareAt = Array.IndexOf(args, "--compare");
        var baseline = compareAt >= 0 && compareAt + 1 < args.Length ? args[compareAt + 1] : null;

        var text = new StringBuilder();
        Write(text, "Profile", FfxivHumanoidProfile.Profile, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));
        var bytes = new UTF8Encoding(false).GetBytes(text.ToString());
        if (outPath != null) File.WriteAllBytes(outPath, bytes);
        else Console.Out.Write(text.ToString());
        var lines = text.ToString().Count(c => c == '\n');
        if (baseline == null)
        {
            Console.Error.WriteLine($"profile dump: {lines} lines, {bytes.Length} bytes{(outPath != null ? " -> " + outPath : "")}");
            return 0;
        }
        var expected = File.ReadAllBytes(baseline);
        if (expected.AsSpan().SequenceEqual(bytes))
        {
            Console.Error.WriteLine($"profile dump: IDENTICAL to {baseline} ({lines} lines, {bytes.Length} bytes)");
            return 0;
        }
        var a = Encoding.UTF8.GetString(expected).Split('\n');
        var b = text.ToString().Split('\n');
        var n = 0;
        while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
        Console.Error.WriteLine($"profile dump: DIFFERENT from {baseline} at line {n + 1}");
        Console.Error.WriteLine($"  baseline: {(n < a.Length ? a[n] : "<end>")}");
        Console.Error.WriteLine($"  now:      {(n < b.Length ? b[n] : "<end>")}");
        return 1;
    }

    private static void Write(StringBuilder text, string name, object? value, int depth, HashSet<object> path)
    {
        var indent = new string(' ', depth * 2);
        if (value == null) { text.Append(indent).Append(name).Append(" = null\n"); return; }
        var type = value.GetType();
        if (Scalar(value) is { } scalar) { text.Append(indent).Append(name).Append(" = ").Append(scalar).Append('\n'); return; }
        if (value is Delegate) { text.Append(indent).Append(name).Append(" = <delegate ").Append(type.Name).Append(">\n"); return; }
        if (depth > 24) { text.Append(indent).Append(name).Append(" = <too deep>\n"); return; }
        if (!type.IsValueType && !path.Add(value)) { text.Append(indent).Append(name).Append(" = <cycle>\n"); return; }
        try
        {
            if (value is IDictionary dictionary)
            {
                var entries = new List<(string Key, object? Value)>();
                foreach (DictionaryEntry e in dictionary) entries.Add((Scalar(e.Key) ?? e.Key.ToString() ?? "", e.Value));
                entries.Sort((x, y) => string.CompareOrdinal(x.Key, y.Key));
                text.Append(indent).Append(name).Append(" {").Append(entries.Count).Append("}\n");
                foreach (var (key, item) in entries) Write(text, "[" + key + "]", item, depth + 1, path);
                return;
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(System.Collections.Immutable.ImmutableArray<>) &&
                (bool)type.GetProperty("IsDefault")!.GetValue(value)!)
            {
                text.Append(indent).Append(name).Append(" = default\n");
                return;
            }
            if (value is IEnumerable sequence)
            {
                var items = sequence.Cast<object?>().ToList();
                // A set has no order of its own (string hashing changes from run to run): sorted.
                if (type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlySet<>)))
                    items.Sort((x, y) => string.CompareOrdinal(x == null ? "" : Scalar(x) ?? x.ToString(), y == null ? "" : Scalar(y) ?? y.ToString()));
                text.Append(indent).Append(name).Append(" [").Append(items.Count).Append("]\n");
                for (var i = 0; i < items.Count; i++) Write(text, "[" + i + "]", items[i], depth + 1, path);
                return;
            }
            text.Append(indent).Append(name).Append(" : ").Append(type.Name).Append('\n');
            for (var t = type; t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
                foreach (var field in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    Write(text, FieldName(field), field.GetValue(value), depth + 1, path);
        }
        finally
        {
            if (!type.IsValueType) path.Remove(value);
        }
    }

    private static string FieldName(FieldInfo field)
    {
        var name = field.Name;
        return name.StartsWith('<') && name.IndexOf('>') is var end and > 1 ? name[1..end] : name;
    }

    private static string? Scalar(object value) => value switch
    {
        float f => "f" + BitConverter.SingleToUInt32Bits(f).ToString("X8"),
        double d => "d" + BitConverter.DoubleToUInt64Bits(d).ToString("X16"),
        string s => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"",
        bool b => b ? "true" : "false",
        Enum e => Convert.ToInt64(e).ToString(System.Globalization.CultureInfo.InvariantCulture),
        char c => ((int)c).ToString(System.Globalization.CultureInfo.InvariantCulture),
        IFormattable n when value.GetType().IsPrimitive => n.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => null,
    };
}
