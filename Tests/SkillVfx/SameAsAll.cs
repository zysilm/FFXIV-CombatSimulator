using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using CombatSimulator;
using CombatSimulator.Animation;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

/// <summary>
/// One enemy against the player, over the installed game: the files Limited starts and when, against what All shows for
/// the same attack without its duplicates: the effects authored in the motion's timeline, read here from the raw file,
/// and at the strike the files of its Action row that the motion does not have.
/// </summary>
internal static class SameAsAll
{
    private const float Dt = 1f / 60f, LeadIn = 0.5f, Windup = 0.8f;
    private const string Spark = "spark";

    private enum End { Hit, Guard, Dodge }

    internal static void Run(Action<bool, string> check)
    {
        using var game = new Lumina.GameData(@"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack");
        IDataManager data = new GameDataManager(game);
        var log = DispatchProxy.Create<IPluginLog, LogProxy>();
        var tracks = new NpcTimelineVfxTrackProvider(data, log);
        var families = new NpcModelActionTimelineProvider(data, log, tracks);
        var actionData = new ActionDataProvider(data, log, new Configuration());
        var monsters = new MonsterActionKitProvider(families, actionData, data, log);
        var jobs = new JobActionKitProvider(actionData, data, log);
        var getFamily = typeof(NpcModelActionTimelineProvider).GetMethod("GetFamily", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var actions = game.GetExcelSheet<Lumina.Excel.Sheets.Action>()!;
        int attacks = 0, files = 0, silent = 0;

        void Attack(string name, string? path, ActionData? row, bool auto)
        {
            attacks++;
            if (path == null) { silent++; path = ""; }
            foreach (var end in Enum.GetValues<End>())
            {
                var expected = Expected(game, path, tracks, row, auto, end);
                var actual = Limited(path, tracks, row, auto, end);
                files += actual.Count;
                var same = expected.Count == actual.Count && expected.Zip(actual).All(x =>
                    x.First.Path.Equals(x.Second.Path, StringComparison.OrdinalIgnoreCase) && Math.Abs(x.First.At - x.Second.At) < 2.5f * Dt);
                check(same, $"{name} ({end}): expected {Text(expected)}; Limited {Text(actual)}");
            }
        }
        static string Text(List<(string Path, float At)> x) => string.Join(", ", x.Select(f => $"{f.Path.Split('/')[^1]}@{f.At:F2}"));

        foreach (var model in game.GetExcelSheet<ModelChara>()!.Where(m => m.Type is 2 or 3).GroupBy(m => (m.Type, m.Model)).Select(g => g.First()))
        {
            var name = $"{(model.Type == 2 ? 'd' : 'm')}{model.Model:D4}";
            var named = model is { Type: 3, Model: 40 or 403 or 546 };
            if (!named && model.Model % 10 != 0) continue;
            var family = getFamily.Invoke(families, [model.RowId])!;
            var pool = (NpcModelActionSelection[])family.GetType().GetProperty("AttackPool")!.GetValue(family)!;
            var before = files;
            foreach (var move in pool)
                Attack($"{name} auto {move.ActionId}:{move.TimelineId}", families.ResolveTmbPath(model.RowId, move.TimelineId),
                    move.ActionId == 0 ? null : actionData.GetActionData(move.ActionId), auto: true);
            foreach (var skill in monsters.BuildKit(model.RowId, 3, 110))
            {
                var own = MotionAction.Is(skill.ActionId);
                var timeline = own ? MotionAction.TimelineOf(skill.ActionId) : (ushort)actions.GetRow(skill.ActionId).AnimationEnd.RowId;
                Attack($"{name} {skill.Name}", families.ResolveTmbPath(model.RowId, timeline), own ? null : actionData.GetActionData(skill.ActionId), auto: false);
            }
            if (named) check(files > before, $"{name} shows effects");
        }
        foreach (uint job in new uint[] { 19, 20, 21, 22, 30, 32, 34, 37, 39, 41, 23, 31, 38 })
            foreach (var skill in jobs.BuildKit(job, 100, 4, job is not (23 or 31 or 38), true))
            {
                var key = actions.GetRow(skill.ActionId).AnimationEnd.Value.Key.ExtractText();
                var path = $"chara/action/{key}.tmb";
                Attack($"job {job} {skill.Name}", !key.Contains('[') && data.FileExists(path) ? path : null, actionData.GetActionData(skill.ActionId), auto: false);
            }
        Console.WriteLine($"Same files as All: {attacks} attacks, each hit, guarded and dodged, {files} files; {silent} attacks without a readable motion.");
    }

    private static List<string> AtStrike(ActionData row, Func<string, bool> inMotion)
    {
        var files = new[] { row.CastVfxPath, row.StartVfxPath }.Where(p => p.Length > 0).ToList();
        files.AddRange(row.CasterVfxPaths.Concat(row.TargetVfxPaths).Where(p => !inMotion(p)));
        if (row.TargetVfxPaths.Count == 0) files.Add(Spark);
        return files;
    }

    private static List<(string Path, float At)> Sorted(List<(string Path, float At)> files)
        => files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.At).ToList();

    private static List<(string Path, float At)> Expected(Lumina.GameData game, string path, NpcTimelineVfxTrackProvider tracks, ActionData? row, bool auto, End end)
    {
        var files = new List<(string Path, float At)>();
        foreach (var (file, frame) in path.Length == 0 ? [] : Authored(game.GetFile(path)!.Data))
        {
            var at = LeadIn + frame / 30f;
            // A dodged skill keeps its motion's effects but for the impact on the player.
            if (end == End.Dodge && !auto && tracks.GetTrack(path).First(e => e.Path == file).Role == NpcTimelineVfxRole.Impact) continue;
            files.Add((file, at));
        }
        // A guarded auto-attack strikes nobody, so All adds nothing to its motion.
        if (row != null && end != End.Dodge && !(auto && end == End.Guard))
            files.AddRange(AtStrike(row, p => files.Exists(f => f.Path.Equals(p, StringComparison.OrdinalIgnoreCase))).ConvertAll(p => (p, LeadIn + Windup)));
        return Sorted(files);
    }

    /// <summary>The C012 and C173 entries of a timeline: path and frame.</summary>
    private static IEnumerable<(string, int)> Authored(byte[] tmb)
    {
        int At(int o) => BinaryPrimitives.ReadInt32LittleEndian(tmb.AsSpan(o));
        for (int i = 0, o = 12; i < At(8); o += At(o + 4), i++)
        {
            if (Encoding.ASCII.GetString(tmb, o, 4) is not ("C012" or "C173")) continue;
            var start = o + 8 + At(o + 20);
            var file = Encoding.UTF8.GetString(tmb, start, Array.IndexOf(tmb, (byte)0, start) - start);
            if (file.EndsWith(".avfx")) yield return (file, Math.Max((short)0, BinaryPrimitives.ReadInt16LittleEndian(tmb.AsSpan(o + 10))));
        }
    }

    /// <summary>The calls AnimationController and TelegraphSystem make for one swing at the player.</summary>
    private static List<(string Path, float At)> Limited(string path, NpcTimelineVfxTrackProvider tracks, ActionData? row, bool auto, End end)
    {
        var policy = new SkillVfxPolicy();
        var use = policy.Begin(1, 1, auto, atPlayer: true, 8f)!;
        var files = new List<(string Path, float At)>();
        var pending = new List<(float At, NpcTimelineVfxEvent Event)>();
        bool started = false, struck = false;
        for (var now = 0f; now < 90f; now += Dt)
        {
            policy.Tick(Dt);
            for (var i = pending.Count - 1; i >= 0; i--)
            {
                if (pending[i].At > now || use.Waits) continue;
                if (use.Due(pending[i].Event.Role == NpcTimelineVfxRole.Impact, targetIsPlayer: true) is MotionEffect.Play or MotionEffect.OnPlayer)
                    files.Add((pending[i].Event.Path, now));
                pending.RemoveAt(i);
            }
            if (struck) continue;
            use.Hold(end != End.Dodge);
            if (!started && now >= LeadIn)
            {
                started = true;
                foreach (var e in tracks.GetTrack(path)) { use.InMotion(e.Path); pending.Add((now + e.DelaySeconds, e)); }
            }
            if (now < LeadIn + Windup) continue;
            struck = true;
            use.Contact(end != End.Dodge, last: true);
            // TelegraphSystem: a hit asks for the row's files, a guarded skill too; the model's own motion has no row.
            if (end == End.Dodge || row == null || (end == End.Guard && auto)) continue;
            check2(use.Shown && use.Strike() == (true, true));
            files.AddRange(AtStrike(row, use.IsInMotion).ConvertAll(p => (p, now)));
        }
        return Sorted(files);
        static void check2(bool ok) { if (!ok) throw new Exception("the strike is not shown"); }
    }
}
