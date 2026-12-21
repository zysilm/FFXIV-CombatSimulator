// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;
using System.Text;

namespace RagdollReplay;

/// <summary>
/// The acceptance summary of a set of "what if" runs (README.md, "Biomechanics acceptance"):
///   RagdollReplay --summarize &lt;out&gt; [--a auto] [--b biomechanics] [--extra profile] [--held-out] [--report file.md]
/// It reads every &lt;out&gt;/&lt;profile&gt;/&lt;condition&gt;/*.wi of the two profiles (a: the reference, b: the candidate), keeps the
/// recordings of one set (the tuning set; the held-out set only with --held-out), pairs the runs by recording and
/// condition, and writes markdown: per condition (start point, grip case) the median and the worst of every measure for
/// both profiles side by side, then one PASS / FAIL line per acceptance criterion over the whole set. Exit code 0 when
/// every line passed.
/// </summary>
internal static class Summary
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>The recordings (by the start of their file name) of the two sets.</summary>
    public static readonly string[] TuningSet =
    {
        "20261114-124754-001", "20261114-124754-009", "20261114-124754-015", "20261114-124754-042", "20261114-154951-002",
        "20261128-095930-003", "20261129-085533-002", "20261206-105501-001", "20261209-202649-001", "20261220-095132-001",
        "20261221-104904-001",
    };

    public static readonly string[] HeldOutSet =
    {
        "20261114-124754-012", "20261114-124754-034", "20261114-125323-010", "20261114-154951-010", "20261209-210448-001",
        "20261220-095132-002",
    };

    // Tolerances of the criteria.
    private const float RestRangeTolerance = 2f;     // degrees past an anatomical range at rest still counted as within it
    private const float KneeLastingSeconds = 0.25f;  // a knee reversed over 10 degrees for longer than this "lasts"
    private const float SpeedTolerance = 1.10f;      // the candidate's speeds may be this much above the reference's
    private const float RestTimeTolerance = 0.25f;   // seconds the candidate's median rest time may be later
    private const string RegressionRecording = "20261221-104904-001";

    private sealed record Outcome(string Recording, string Condition, Dictionary<string, string> Values)
    {
        public bool Grip => Values.GetValueOrDefault("grip", "none") != "none";

        public float Get(string key, int index = -1)
        {
            if (!Values.TryGetValue(key, out var text) || text.Length == 0) return float.NaN;
            var parts = text.Split(',');
            if (index >= 0) return index < parts.Length && float.TryParse(parts[index], NumberStyles.Float, Inv, out var one) ? one : float.NaN;
            var worst = float.NaN;
            foreach (var part in parts)
                if (float.TryParse(part, NumberStyles.Float, Inv, out var v) && !float.IsNaN(v)) worst = float.IsNaN(worst) ? v : MathF.Max(worst, v);
            return worst;
        }
    }

    /// <summary>A measure: its key in the tables, what it is, how it is read from a run, and whether only grip runs have it.</summary>
    private sealed record Measure(string Key, string Label, Func<Outcome, float> Value, bool GripOnly = false);

    private static readonly Measure[] Measures =
    {
        new("restPast", "joint past anatomical range at rest (deg, worst joint)", r => r.Get("restPastMax")),
        new("kneeLongest", "knee reversed >10 deg, longest stretch (s)", r => r.Get("kneeWrongLongest")),
        new("kneeSeconds", "knee reversed >10 deg, total (s)", r => r.Get("kneeWrongSeconds")),
        new("kneeEnd", "knee reversal at the end (deg, + = wrong way)", r => r.Get("kneeWrongEnd")),
        new("kneeSide", "shank sideways, worst (deg)", r => r.Get("kneeSideMax")),
        new("kneeSideEnd", "shank sideways at the end (deg)", r => r.Get("kneeSideEnd")),
        new("peakLinHands", "peak speed hands (m/s)", r => r.Get("peakLinHands")),
        new("peakLinFeet", "peak speed feet (m/s)", r => r.Get("peakLinFeet")),
        new("peakLinHead", "peak speed head (m/s)", r => r.Get("peakLinHead")),
        new("peakLinAll", "peak speed any bone (m/s)", r => r.Get("peakLinAll")),
        new("peakAngHands", "peak turn rate hands (rad/s)", r => r.Get("peakAngHands")),
        new("peakAngFeet", "peak turn rate feet (rad/s)", r => r.Get("peakAngFeet")),
        new("peakAngHead", "peak turn rate head (rad/s)", r => r.Get("peakAngHead")),
        new("peakAngAll", "peak turn rate any bone (rad/s)", r => r.Get("peakAngAll")),
        new("flipMax", "largest joint turn in one step (deg)", r => r.Get("flipMax")),
        new("settle", "time to rest (s; unsettled runs count their length)", r => r.Get("settleSeconds")),
        new("spikes", "energy spikes after 1 s (count; grip runs: not the grab's own)", r => r.Get("energySpikesAfter1sNoGrab")),
        new("jumps", "energy jumps of 1 J or more after 1 s (count)", r => r.Get("energyJumpsAfter1sNoGrab")),
        new("heldPast", "held: joint past range, worst (deg)", r => r.Get("heldPastMax"), true),
        new("heldTwist", "held: joint twist, largest (deg)", r => r.Get("heldTwistMax"), true),
        new("heldFlip", "held: largest joint turn in one step (deg)", r => r.Get("heldFlipMax"), true),
        new("heldSpeed", "held: peak speed any bone (m/s)", r => r.Get("heldPeakLin"), true),
        new("releaseHeld", "release: held bones' speed, step after (m/s)", r => r.Get("releaseSpeedHeld"), true),
        new("releaseHeldAfter", "release: held bones' peak speed, 0.5 s after (m/s)", r => r.Get("releaseSpeedHeldAfter"), true),
        new("releaseAllAfter", "release: any bone's peak speed, 0.5 s after (m/s)", r => r.Get("releaseSpeedAllAfter"), true),
    };

    public static int Run(string[] args)
    {
        var at = Array.IndexOf(args, "--summarize");
        var root = at + 1 < args.Length ? args[at + 1] : throw new ArgumentException("--summarize needs the output folder");
        string Value(string name, string fallback) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : fallback;
        var a = Value("--a", "auto");
        var b = Value("--b", "biomechanics");
        var heldOut = args.Contains("--held-out");
        var set = heldOut ? HeldOutSet : TuningSet;
        var setName = heldOut ? "held-out" : "tuning";

        var runsA = Load(Path.Combine(root, a), set);
        var runsB = Load(Path.Combine(root, b), set);
        // --extra: a third profile shown beside the two in the per-condition tables only (no criterion uses it).
        var extra = Value("--extra", "");
        var runsX = extra.Length > 0 ? Load(Path.Combine(root, extra), set) : new List<Outcome>();
        float X(string condition, string recording, Measure m) => runsX.FirstOrDefault(r => r.Condition == condition && r.Recording == recording) is { } x ? m.Value(x) : float.NaN;
        var text = new StringBuilder();
        text.Append($"# What-if summary: {b} against {a}, {setName} set ({set.Length} recordings)\n\n");
        text.Append($"Folder `{root}`; {runsA.Count} {a} and {runsB.Count} {b} runs.\n\n");
        if (runsA.Count == 0 || runsB.Count == 0)
        {
            text.Append("No runs to compare.\n");
            Emit(text, args);
            return 1;
        }

        var conditions = runsA.Select(r => r.Condition).Concat(runsB.Select(r => r.Condition)).Distinct().OrderBy(ConditionOrder).ToList();
        var missing = new List<string>();
        var pairs = new List<(Outcome A, Outcome B)>();
        foreach (var condition in conditions)
        foreach (var recording in set)
        {
            var ra = runsA.FirstOrDefault(r => r.Condition == condition && r.Recording == recording);
            var rb = runsB.FirstOrDefault(r => r.Condition == condition && r.Recording == recording);
            if (ra != null && rb != null) pairs.Add((ra, rb));
            else if (ra != null || rb != null) missing.Add($"{condition}/{recording} ({(ra == null ? a : b)} missing)");
        }

        // Per condition: median and worst of each measure.
        text.Append("## Per condition (median / worst; worse = paired runs where " + b + " is more than 10 % and more than 1 unit above " + a + ")\n\n");
        foreach (var condition in conditions)
        {
            var these = pairs.Where(p => p.A.Condition == condition).ToList();
            if (these.Count == 0) continue;
            var grip = these[0].A.Grip;
            text.Append($"### {condition} ({these.Count} recordings)\n\n");
            var extraHead = extra.Length > 0 ? $" {extra} median | {extra} worst |" : "";
            var extraRule = extra.Length > 0 ? "---:|---:|" : "";
            text.Append($"| measure | {a} (reference) median | {a} worst | {b} median | {b} worst | worse |{extraHead}\n|---|---:|---:|---:|---:|---:|{extraRule}\n");
            foreach (var m in Measures)
            {
                if (m.GripOnly && !grip) continue;
                var va = these.Select(p => m.Value(p.A)).ToList();
                var vb = these.Select(p => m.Value(p.B)).ToList();
                var worse = these.Count(p => Worse(m.Value(p.B), m.Value(p.A)));
                var vx = these.Select(p => X(condition, p.A.Recording, m)).ToList();
                var extraCells = extra.Length > 0 ? $" {F(Median(vx))} | {F(Worst(vx))} |" : "";
                text.Append($"| {m.Label} | {F(Median(va))} | {F(Worst(va))} | {F(Median(vb))} | {F(Worst(vb))} | {worse}/{these.Count} |{extraCells}\n");
            }
            var unsettledA = these.Count(p => p.A.Get("settled") == 0f);
            var unsettledB = these.Count(p => p.B.Get("settled") == 0f);
            text.Append($"| runs not at rest at the end | {unsettledA} | | {unsettledB} | | |{(extra.Length > 0 ? " | |" : "")}\n");
            var restJointsB = these.Where(p => p.B.Get("restPastMax") > RestRangeTolerance)
                .GroupBy(p => p.B.Values.GetValueOrDefault("restPastJoint", "?")).Select(g => $"{g.Key} x{g.Count()}");
            text.Append($"| {b}: joints past range at rest | | | | {string.Join(", ", restJointsB)} | |{(extra.Length > 0 ? " | |" : "")}\n\n");
        }

        // The acceptance criteria over the whole set.
        var lines = new List<(string Line, bool? Pass, string Detail)>();
        var all = pairs;
        var free = pairs.Where(p => !p.A.Grip).ToList();
        var gripped = pairs.Where(p => p.A.Grip).ToList();

        {
            var worstB = Worst(all.Select(p => p.B.Get("restPastMax")));
            var worstA = Worst(all.Select(p => p.A.Get("restPastMax")));
            var failing = all.Where(p => p.B.Get("restPastMax") > RestRangeTolerance)
                .Select(p => $"{Short(p.B)} {p.B.Values.GetValueOrDefault("restPastJoint")} {F(p.B.Get("restPastMax"))}").ToList();
            lines.Add(($"No joint beyond its anatomical range at rest (tolerance {RestRangeTolerance} deg)", worstB <= RestRangeTolerance,
                $"{b} worst {F(worstB)} deg, {failing.Count}/{all.Count} runs past; {a} worst {F(worstA)}{Some(failing)}"));
        }
        {
            var worstB = Worst(all.Select(p => p.B.Get("kneeWrongLongest")));
            var failing = all.Where(p => p.B.Get("kneeWrongLongest") > KneeLastingSeconds).Select(p => $"{Short(p.B)} {F(p.B.Get("kneeWrongLongest"))} s").ToList();
            lines.Add(($"Knee reversal over 10 deg: none lasting (longest stretch <= {KneeLastingSeconds} s)", worstB <= KneeLastingSeconds,
                $"{b} worst {F(worstB)} s ({failing.Count} runs over), {a} worst {F(Worst(all.Select(p => p.A.Get("kneeWrongLongest"))))} s{Some(failing)}"));
        }
        foreach (var key in new[] { "Hands", "Feet", "Head", "All" })
        foreach (var kind in new[] { "Lin", "Ang" })
        {
            var k = "peak" + kind + key;
            var va = all.Select(p => p.A.Get(k)).ToList();
            var vb = all.Select(p => p.B.Get(k)).ToList();
            var pass = Median(vb) <= Median(va) * SpeedTolerance && Worst(vb) <= Worst(va) * SpeedTolerance;
            var worse = all.Count(p => Worse(p.B.Get(k), p.A.Get(k)));
            lines.Add(($"No limb speed spike worse than {a}: {(kind == "Lin" ? "speed" : "turn rate")} {key.ToLowerInvariant()} (median and worst within {(SpeedTolerance - 1f) * 100f:F0} %)",
                pass, $"median {F(Median(vb))} vs {F(Median(va))}, worst {F(Worst(vb))} vs {F(Worst(va))}, worse in {worse}/{all.Count} pairs"));
        }
        {
            var ma = Median(free.Select(p => p.A.Get("settleSeconds")));
            var mb = Median(free.Select(p => p.B.Get("settleSeconds")));
            int ua = free.Count(p => p.A.Get("settled") == 0f), ub = free.Count(p => p.B.Get("settled") == 0f);
            lines.Add(($"Time to rest not worse (runs without grips; median within {RestTimeTolerance} s, no more runs still moving at the end)",
                free.Count == 0 ? null : mb <= ma + RestTimeTolerance && ub <= ua,
                $"median {F(mb)} s vs {F(ma)} s; still moving at the end {ub} vs {ua} of {free.Count}"));
        }
        foreach (var (key, label) in new[]
                 {
                     ("energySpikesAfter1sNoGrab", "No energy spike after 1 s (a rise of 25 % and 0.05 J in one step; grip runs: not the half second after the grab)"),
                     ("energyJumpsAfter1sNoGrab", "No energy jump of 1 J or more after 1 s (the same, only rises of a joule or more)"),
                 })
        {
            var sb = all.Sum(p => Zero(p.B.Get(key)));
            var sa = all.Sum(p => Zero(p.A.Get(key)));
            var runs = all.Where(p => p.B.Get(key) > 0).Select(p => $"{Short(p.B)} x{p.B.Get(key):F0}").ToList();
            lines.Add((label, sb == 0f, $"{b} {sb:F0} in {runs.Count} runs, {a} {sa:F0} in {all.Count(p => p.A.Get(key) > 0)} runs{Some(runs)}"));
        }
        foreach (var (key, label) in new[] { ("heldPastMax", "joint past range while held"), ("heldTwistMax", "joint twist while held"),
                     ("heldFlipMax", "flips while held"), ("releaseSpeedHeldAfter", "held bones' speed after the release"),
                     ("releaseSpeedAllAfter", "any bone's speed after the release") })
        {
            if (gripped.Count == 0) { lines.Add(($"Grips: {label} not worse than {a}", null, "no grip runs")); continue; }
            var va = gripped.Select(p => p.A.Get(key)).ToList();
            var vb = gripped.Select(p => p.B.Get(key)).ToList();
            var worse = gripped.Count(p => Worse(p.B.Get(key), p.A.Get(key)));
            lines.Add(($"Grips: {label} not worse than {a} (median and worst within 10 % or 1 unit)",
                Median(vb) <= Median(va) * SpeedTolerance + 1f && Worst(vb) <= Worst(va) * SpeedTolerance + 1f,
                $"median {F(Median(vb))} vs {F(Median(va))}, worst {F(Worst(vb))} vs {F(Worst(va))}, worse in {worse}/{gripped.Count} pairs"));
        }
        {
            var regression = runsB.FirstOrDefault(r => r.Recording == RegressionRecording && r.Condition == "s100");
            lines.Add(($"Regression: {RegressionRecording} at 100 %, right knee reversed over 10 deg for 0 s",
                regression == null ? null : regression.Get("kneeWrongSeconds", 1) == 0f,
                regression == null ? "not in this set or not run" : $"{F(regression.Get("kneeWrongSeconds", 1))} s (worst {F(regression.Get("kneeWrongMax", 1))} deg)"));
        }
        {
            var identity = Path.Combine(root, "identity.txt");
            var result = File.Exists(identity) ? File.ReadAllLines(identity).LastOrDefault(l => l.StartsWith("RESULT", StringComparison.Ordinal)) : null;
            lines.Add(("Other choices byte-identical (byte-identity.sh)", result == null ? null : result.Contains("IDENTICAL") && !result.Contains("DIFFERENT"),
                result ?? "not run (identity.txt missing)"));
        }
        lines.Add(("Library tests, both plugin builds, arch check", null, "not checked by this tool"));
        if (missing.Count > 0) lines.Add(("All runs present for both profiles", false, $"{missing.Count} unpaired{Some(missing)}"));

        text.Append($"## Acceptance over the {setName} set ({all.Count} paired runs: {free.Count} without grips, {gripped.Count} with)\n\n");
        text.Append("| criterion | result | detail |\n|---|---|---|\n");
        foreach (var (line, pass, detail) in lines)
            text.Append($"| {line} | {(pass is null ? "n/a" : pass.Value ? "PASS" : "FAIL")} | {detail.Replace("|", "/")} |\n");
        Emit(text, args);
        return lines.Any(l => l.Pass == false) ? 1 : 0;
    }

    private static void Emit(StringBuilder text, string[] args)
    {
        Console.Write(text.ToString());
        if (Array.IndexOf(args, "--report") is >= 0 and var at && at + 1 < args.Length) File.WriteAllText(args[at + 1], text.ToString());
    }

    private static List<Outcome> Load(string folder, string[] set)
    {
        var runs = new List<Outcome>();
        if (!Directory.Exists(folder)) return runs;
        foreach (var conditionFolder in Directory.GetDirectories(folder))
        foreach (var file in Directory.GetFiles(conditionFolder, "*.wi"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var recording = set.FirstOrDefault(name.StartsWith);
            if (recording == null) continue;
            var values = new Dictionary<string, string>();
            foreach (var line in File.ReadLines(file))
                if (line.IndexOf('=') is > 0 and var eq) values[line[..eq]] = line[(eq + 1)..];
            runs.Add(new Outcome(recording, Path.GetFileName(conditionFolder), values));
        }
        return runs;
    }

    /// <summary>Start points in the order of the plan (percent, then seconds), each with no grip first, then the grips.</summary>
    private static string ConditionOrder(string condition)
    {
        var parts = condition.Split('_', 2);
        var start = parts[0];
        var grip = parts.Length > 1 ? parts[1] : "";
        var number = float.TryParse(start[1..], NumberStyles.Float, Inv, out var v) ? v : 999f;
        return $"{(grip.Length == 0 ? 0 : 1)}|{grip}|{(start[0] == 's' ? 0 : 1)}|{number,8:000.000}";
    }

    private static bool Worse(float b, float a) => !float.IsNaN(a) && !float.IsNaN(b) && b > a * SpeedTolerance && b > a + 1f;

    private static float Median(IEnumerable<float> values)
    {
        var sorted = values.Where(v => !float.IsNaN(v)).OrderBy(v => v).ToArray();
        if (sorted.Length == 0) return float.NaN;
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : 0.5f * (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]);
    }

    private static float Worst(IEnumerable<float> values) => values.Where(v => !float.IsNaN(v)).DefaultIfEmpty(float.NaN).Max();
    private static float Zero(float v) => float.IsNaN(v) ? 0f : v;
    private static string F(float v) => float.IsNaN(v) ? "-" : v.ToString(MathF.Abs(v) >= 100f ? "F0" : "F2", Inv);
    private static string Short(Outcome r) => $"{r.Condition}/{r.Recording[4..]}";
    private static string Some(List<string> items) => items.Count == 0 ? "" : ": " + string.Join("; ", items.Take(6)) + (items.Count > 6 ? $"; +{items.Count - 6} more" : "");
}
