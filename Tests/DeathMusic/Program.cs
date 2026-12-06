using CombatSimulator.Effects;

// Offline check of "Stop music while you are down" (CombatSimulator/Effects/DeathMusicMute.cs):
// down -> muted -> up -> restored, the user's own setting always wins, and every interruption gives the music back.
int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }

(DeathMusicMute mute, FakeSwitch sw, List<string> log) Make(bool startMuted)
{
    var sw = new FakeSwitch { Muted = startMuted };
    var log = new List<string>();
    return (new DeathMusicMute(sw, log.Add), sw, log);
}
void Frames(DeathMusicMute m, bool silent, int n = 30, string reason = "player back up")
{
    for (var i = 0; i < n; i++) m.Update(silent, reason);
}

// 1. BGM on: down mutes once, revive unmutes once; one log line each.
{
    var (m, sw, log) = Make(false);
    Frames(m, false);
    Check(sw.Writes == 0 && log.Count == 0, "touched the music while alive");
    Frames(m, true);
    Check(sw.Muted && sw.Writes == 1 && m.OwnsMute, "down did not mute exactly once");
    Frames(m, false, reason: "player back up (revive)");
    Check(!sw.Muted && sw.Writes == 2 && !m.OwnsMute, "revive did not restore");
    Check(log.Count == 2 && log[0].Contains("muted") && log[1].Contains("restored") && log[1].Contains("revive"),
        "expected one mute and one restore line: " + string.Join(" | ", log));
}

// 2. BGM already muted by the user: never written, still muted afterwards.
{
    var (m, sw, log) = Make(true);
    Frames(m, true);
    Frames(m, false);
    Check(sw.Muted && sw.Writes == 0 && !m.OwnsMute, "a user's mute was touched");
    Check(log.Count == 1 && log[0].Contains("already muted"), "missing 'already muted' line");
}

// 3. User turns the music back on while down: theirs; not muted again this time down; next time down muted again.
{
    var (m, sw, _) = Make(false);
    Frames(m, true);
    sw.Muted = false; // user unmutes in System Configuration
    Frames(m, true);
    Check(!sw.Muted && sw.Writes == 1 && !m.OwnsMute, "re-muted over the user's unmute");
    Frames(m, false);
    Check(!sw.Muted && sw.Writes == 1, "wrote on revive after the user took over");
    Frames(m, true);
    Check(sw.Muted && sw.Writes == 2 && m.OwnsMute, "next time down did not mute");
    Frames(m, false);
    Check(!sw.Muted, "second revive did not restore");
}

// 4. User unmutes, then mutes again while down: their final mute stays after revive.
{
    var (m, sw, _) = Make(false);
    Frames(m, true);
    sw.Muted = false;
    Frames(m, true, 5);
    sw.Muted = true;
    Frames(m, true, 5);
    Frames(m, false);
    Check(sw.Muted && sw.Writes == 1, "undid the user's own mute");
}

// 5. Every interruption gives the music back while the mute is ours.
foreach (var reason in new[] { "simulation stopped", "option turned off", "logged out", "player back up (reset)" })
{
    var (m, sw, log) = Make(false);
    Frames(m, true);
    Frames(m, false, reason: reason);
    Check(!sw.Muted && !m.OwnsMute && log[^1].Contains(reason), $"'{reason}' did not restore");
}
foreach (var reason in new[] { "zone change", "plugin unloaded" })
{
    var (m, sw, log) = Make(false);
    Frames(m, true);
    m.Release(reason);
    Check(!sw.Muted && !m.OwnsMute && log[^1].Contains(reason), $"Release('{reason}') did not restore");
    m.Release(reason);
    Check(sw.Writes == 2, "a second Release wrote again");
}

// 6. Release when nothing is ours: no write (user's mute, or never down).
{
    var (m, sw, _) = Make(true);
    m.Release("plugin unloaded");
    Frames(m, true);
    m.Release("plugin unloaded");
    Check(sw.Muted && sw.Writes == 0, "Release touched a mute that was not ours");
    var (m2, sw2, _) = Make(false);
    m2.Release("plugin unloaded");
    Check(!sw2.Muted && sw2.Writes == 0, "Release wrote when never down");
}

// 7. User unmuted, then an interruption: nothing to restore, no write.
{
    var (m, sw, _) = Make(false);
    Frames(m, true);
    sw.Muted = false;
    m.Release("plugin unloaded");
    Check(!sw.Muted && sw.Writes == 1, "Release wrote after the user had unmuted");
}

// 8. Config unreadable: nothing happens until it can be read, then it mutes.
{
    var (m, sw, _) = Make(false);
    sw.ReadFails = true;
    Frames(m, true, 10);
    Check(sw.Writes == 0 && !m.OwnsMute, "acted on an unreadable setting");
    sw.ReadFails = false;
    Frames(m, true);
    Check(sw.Muted && sw.Writes == 1, "did not mute once readable");
}

// 9. Mute write fails: not ours, not retried every frame, revive writes nothing.
{
    var (m, sw, log) = Make(false);
    sw.WriteFails = true;
    Frames(m, true);
    Check(!m.OwnsMute && sw.WriteAttempts == 1, "retried a failing mute every frame");
    sw.WriteFails = false;
    Frames(m, false);
    Check(!sw.Muted && sw.Writes == 0 && log.Count == 1 && log[0].Contains("failed"), "acted after a failed mute");
}

// 10. Restore write fails: logged, not retried forever.
{
    var (m, sw, log) = Make(false);
    Frames(m, true);
    sw.WriteFails = true;
    Frames(m, false);
    Check(!m.OwnsMute && sw.WriteAttempts == 2 && log[^1].Contains("failed"), "restore failure not handled once");
}

Console.WriteLine($"DeathMusic: {checks} checks passed.");

sealed class FakeSwitch : IMusicMuteSwitch
{
    public bool Muted;
    public bool ReadFails, WriteFails;
    public int Writes, WriteAttempts;

    public bool TryRead(out bool muted)
    {
        muted = Muted;
        return !ReadFails;
    }

    public bool TryWrite(bool muted)
    {
        WriteAttempts++;
        if (WriteFails)
            return false;
        Writes++;
        Muted = muted;
        return true;
    }
}
