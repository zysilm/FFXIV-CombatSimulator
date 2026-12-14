using CombatSimulator.Dev;

static class Program
{
    const float Dt = 1f / 60f;
    const int Max = 1000;
    const int Head = 0, Body = 1, Legs = 3, Neck = 6;
    static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }

    // Frames at this HP for this long; every slot tried is reported started unless listed in skip.
    // Returns the drops started, with the frame time each came out at.
    static List<(HitStripLines.Drop Drop, float At)> Run(HitStripLines s, int hp, int[] slots, float seconds,
        float start = 0f, ICollection<int>? skip = null)
    {
        var drops = new List<(HitStripLines.Drop, float)>();
        for (float t = 0; t < seconds; t += Dt)
        {
            s.Observe(hp, Max, slots);
            if (s.Next(Dt) is not { } d) continue;
            var started = skip == null || !skip.Contains(d.Slot);
            s.Done(started);
            if (started) drops.Add((d, start + t));
        }
        return drops;
    }

    // A fight that starts at full HP.
    static HitStripLines Fresh() { var s = new HitStripLines(); s.Observe(Max, Max, new[] { -1, -1, -1 }); return s; }

    static void Main()
    {
        int[] all = { Neck, Body, Legs };
        var tests = new (string, Action)[]
        {
            ("above every line nothing comes off", () => {
                var s = Fresh();
                Check(Run(s, 760, all, 2f).Count == 0, "dropped above 75%");
            }),
            ("single crossings, one line each", () => {
                var s = Fresh();
                var a = Run(s, 750, all, 1f);
                Check(a.Count == 1 && a[0].Drop.Slot == Neck && a[0].Drop.Line == 0 && a[0].Drop.HpPercent == 75, "75% line (inclusive) wrong");
                var b = Run(s, 600, all, 1f);
                Check(b.Count == 0, "fired again between lines");
                var c = Run(s, 480, all, 1f);
                Check(c.Count == 1 && c[0].Drop.Slot == Body && c[0].Drop.HpPercent == 48, "50% line wrong");
                var d = Run(s, 100, all, 1f);
                Check(d.Count == 1 && d[0].Drop.Slot == Legs && d[0].Drop.Line == 2, "25% line wrong");
                Check(Run(s, 50, all, 2f).Count == 0, "fired after every line");
            }),
            ("one hit through several lines drops them one by one, 75 then 50 then 25", () => {
                var s = Fresh();
                var a = Run(s, 200, all, 2f);
                Check(a.Count == 3, $"{a.Count} drops");
                Check(a[0].Drop.Slot == Neck && a[1].Drop.Slot == Body && a[2].Drop.Slot == Legs, "wrong order");
                Check(a[1].At - a[0].At >= HitStripLines.SpacingSeconds - 1e-4f &&
                      a[2].At - a[1].At >= HitStripLines.SpacingSeconds - 1e-4f, "not spaced");
                Check(a[1].At - a[0].At < HitStripLines.SpacingSeconds + 2 * Dt, "spaced too long");
                Check(a[0].At < Dt, "first drop not immediate");
            }),
            ("healing back above a line does not fire it again", () => {
                var s = Fresh();
                Check(Run(s, 700, all, 1f).Count == 1, "75% not fired");
                Check(Run(s, 1000, all, 1f).Count == 0, "fired on heal");
                Check(Run(s, 700, all, 1f).Count == 0, "75% fired twice in a fight");
                Check(Run(s, 450, all, 1f).Count == 1, "50% not fired after heal");
            }),
            ("a reset or revive arms every line again", () => {
                var s = Fresh();
                Check(Run(s, 100, all, 2f).Count == 3, "not all fired");
                s.Rearm();
                Check(Run(s, 1000, all, 1f).Count == 0, "fired at full HP after rearm");
                var a = Run(s, 400, all, 2f);
                Check(a.Count == 2 && a[0].Drop.Slot == Neck && a[1].Drop.Slot == Body, "not fired again after rearm");
            }),
            ("rearm drops what was waiting", () => {
                var s = Fresh();
                s.Observe(100, Max, all);
                Check(s.Pending == 3, "not queued");
                s.Rearm();
                Check(s.Pending == 0 && !s.Fired(0), "rearm kept state");
            }),
            ("None rows are skipped", () => {
                var s = Fresh();
                var a = Run(s, 100, new[] { HitStripLines.NoSlot, Body, HitStripLines.NoSlot }, 2f);
                Check(a.Count == 1 && a[0].Drop.Slot == Body && a[0].Drop.Line == 1, "None row dropped something");
                Check(s.Fired(0) && s.Fired(2), "None lines not spent");
                var n = Fresh();
                Check(Run(n, 10, new[] { -1, -1, -1 }, 2f).Count == 0, "all None dropped something");
            }),
            ("a skipped slot (not worn) does not hold up the next one", () => {
                var s = Fresh();
                var a = Run(s, 200, all, 2f, skip: new[] { Neck });
                Check(a.Count == 2 && a[0].Drop.Slot == Body && a[0].At < 2 * Dt, "skip delayed or blocked the next");
            }),
            ("a fight starting below a line leaves it dormant until HP has been above it", () => {
                var s = new HitStripLines();
                Check(Run(s, 600, all, 1f).Count == 0, "75% fired without a crossing");
                var a = Run(s, 450, all, 1f);
                Check(a.Count == 1 && a[0].Drop.Slot == Body, "50% crossing did not fire alone");
                Check(Run(s, 800, all, 1f).Count == 0, "fired on heal above 75%");
                var b = Run(s, 700, all, 1f);
                Check(b.Count == 1 && b[0].Drop.Slot == Neck, "75% did not fire after HP had been above it");
            }),
            ("a partial-HP revive leaves the lines above it dormant", () => {
                var s = Fresh();
                Check(Run(s, 100, all, 2f).Count == 3, "not all fired before the knockout");
                s.Rearm();                                    // revived at 30%
                Check(Run(s, 300, all, 1f).Count == 0, "75/50 fired at the revive");
                var a = Run(s, 200, all, 1f);
                Check(a.Count == 1 && a[0].Drop.Slot == Legs, "25% did not fire on its crossing");
            }),
            ("heal above a dormant line, then cross it", () => {
                var s = new HitStripLines();
                Run(s, 300, all, 1f);                         // revive / start at 30%
                Check(Run(s, 600, all, 1f).Count == 0, "heal to 60% fired something");
                var a = Run(s, 490, all, 1f);
                Check(a.Count == 1 && a[0].Drop.Slot == Body && a[0].Drop.Line == 1, "50% did not fire after heal-above");
                Check(Run(s, 760, all, 1f).Count == 0 && Run(s, 740, all, 1f).Count == 1, "75% after heal-above wrong");
            }),
            ("dead or no HP observes nothing; death drops what was waiting", () => {
                var s = Fresh();
                s.Observe(0, Max, all);
                Check(s.Pending == 0 && !s.Fired(0), "fired at 0 HP");
                s.Observe(500, 0, all);
                Check(s.Pending == 0, "fired without max HP");
                s.Observe(100, Max, all);
                s.DropPending();
                Check(s.Pending == 0 && s.Fired(2), "pending kept or lines unspent after death");
            }),
        };
        foreach (var (name, test) in tests) { test(); Console.WriteLine($"PASS {name}"); }
    }
}
