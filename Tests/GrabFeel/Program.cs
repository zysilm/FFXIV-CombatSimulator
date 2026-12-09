// Offline checks of the grab's feel on the plugin side (docs/ENEMY_CONTROL_GRAB.md §2 "Holds"). Run: dotnet run -c Release
using System.Numerics;
using CombatSimulator.Npcs;

int checks = 0, failures = 0;
void Check(bool ok, string what)
{
    checks++;
    if (ok) return;
    failures++;
    Console.WriteLine($"FAIL: {what}");
}

// ── 1. Which pairs carry the body ──
foreach (var hand in new[] { "j_te_r", "j_te_l", "j_hito_b_r", "j_oya_a_l", "j_naka_c_r", "j_kusu_a_l", "j_ko_b_r", " J_TE_R " })
    Check(EnemyControlGrabHoldRoles.IsHandBoneName(hand), $"'{hand}' is a hand bone");
foreach (var other in new[] { "j_kao", "j_kubi", "j_sebo_c", "j_kosi", "j_ude_b_r", "j_asi_h_f_l", "j_mimi_l", "n_buki_r", "", null })
    Check(!EnemyControlGrabHoldRoles.IsHandBoneName(other), $"'{other}' is not a hand bone");

bool Same(bool[] a, params bool[] b) => a.SequenceEqual(b);
// grabby: the enemy's chest -> head, a finger -> pelvis. The finger carries, the chest leans.
Check(Same(EnemyControlGrabHoldRoles.Carrying([false, true]), false, true), "grabby: the finger carries, the chest leans");
// grabby2/3: the enemy's head -> head first, the hand -> pelvis second.
Check(Same(EnemyControlGrabHoldRoles.Carrying([false, true]), false, true), "grabby2: the hand carries even when listed second");
// Embrace: three hands, all carry.
Check(Same(EnemyControlGrabHoldRoles.Carrying([true, true, true]), true, true, true), "Embrace: every hand carries");
// No hand at all (a handless creature, or a chest/head-only profile): the first pair carries.
Check(Same(EnemyControlGrabHoldRoles.Carrying([false, false]), true, false), "no hand: the first pair carries");
Check(Same(EnemyControlGrabHoldRoles.Carrying([false]), true), "a single non-hand pair carries");
Check(EnemyControlGrabHoldRoles.Carrying([]).Length == 0, "no pairs: nothing");
Console.WriteLine("Holds: hand/finger names, grabby/grabby2/Embrace/handless profiles");

// ── 2. Target smoothing ──
const float fps = 60f;
var dt = 1f / fps;

// The first sample passes unchanged (no lag at grab start).
{
    var f = new EnemyControlGrabTargetFilter();
    var start = new Vector3(3f, 1.4f, -2f);
    Check(f.Step(start, 0f) == start, "first sample (dt 0) passes unchanged");
    var g = new EnemyControlGrabTargetFilter();
    Check(g.Step(start, dt) == start, "first sample (dt > 0) passes unchanged");
}

// Idle: breathing (3 mm, 0.3 Hz) plus tremor (~1 mm at 7-13 Hz and 0.3 mm noise). The tremor's acceleration is what a
// held body feels; it must drop by far more than the breathing, which is slow and must still come through.
float TremorAcceleration(bool filtered, float rate, out float breathingKept)
{
    var f = new EnemyControlGrabTargetFilter();
    var rnd = new Random(3);
    var step = 1f / rate;
    var outs = new List<Vector3>();
    var breathIn = new List<float>();
    var n = (int)(rate * 12f);
    for (var i = 0; i < n; i++)
    {
        var t = i * step;
        var breath = 0.003f * MathF.Sin(2f * MathF.PI * 0.3f * t);
        var raw = new Vector3(1f, 1.4f + breath, 0f)
                  + 0.0008f * new Vector3(MathF.Sin(2f * MathF.PI * 9f * t), MathF.Sin(2f * MathF.PI * 13f * t), MathF.Sin(2f * MathF.PI * 7f * t))
                  + 0.0003f * new Vector3((float)rnd.NextDouble() * 2 - 1, (float)rnd.NextDouble() * 2 - 1, (float)rnd.NextDouble() * 2 - 1);
        outs.Add(filtered ? f.Step(raw, i == 0 ? 0f : step) : raw);
        breathIn.Add(breath);
    }
    double acc = 0; var count = 0;
    for (var i = (int)rate * 2; i < outs.Count - 1; i++)
    {
        acc += ((outs[i + 1] - 2 * outs[i] + outs[i - 1]) * rate * rate).LengthSquared();
        count++;
    }
    // How much of the breathing's swing survives (peak-to-peak of the output's Y after the first 2 s).
    var ys = outs.Skip((int)rate * 2).Select(v => v.Y).ToList();
    breathingKept = (ys.Max() - ys.Min()) / 0.006f;
    return (float)Math.Sqrt(acc / count);
}
foreach (var rate in new[] { 30f, 60f, 144f })
{
    var raw = TremorAcceleration(false, rate, out _);
    var smooth = TremorAcceleration(true, rate, out var kept);
    Console.WriteLine($"Idle tremor at {rate:F0} fps: acceleration RMS {raw:F2} -> {smooth:F3} m/s² ({raw / smooth:F0}x less), breathing swing kept {kept * 100f:F0}%");
    Check(smooth < raw / 10f, $"tremor at {rate} fps is cut at least 10x ({raw:F2} -> {smooth:F3})");
    Check(kept > 0.5f, $"breathing at {rate} fps still comes through ({kept * 100f:F0}%)");
}

// A deliberate move: the hand jerks 0.4 m sideways in 0.25 s, then holds. Followed closely, settled quickly.
foreach (var rate in new[] { 30f, 60f, 144f })
{
    var f = new EnemyControlGrabTargetFilter();
    var step = 1f / rate;
    var start = new Vector3(0f, 1.4f, 0f);
    f.Step(start, 0f);
    float worst = 0f, atEnd = 0f, settleTime = -1f;
    var moveSteps = (int)MathF.Round(0.25f * rate);
    var total = (int)(1.0f * rate);
    for (var i = 1; i <= total; i++)
    {
        var raw = start + Vector3.UnitX * 0.4f * MathF.Min(1f, i / (float)moveSteps);
        var lag = Vector3.Distance(f.Step(raw, step), raw);
        worst = MathF.Max(worst, lag);
        if (i == moveSteps) atEnd = lag;
        if (i > moveSteps && lag > 0.005f) settleTime = (i - moveSteps) * step;
    }
    Console.WriteLine($"0.4 m jerk in 0.25 s at {rate:F0} fps: worst lag {worst * 1000f:F0} mm, {atEnd * 1000f:F0} mm when the hand stops, within 5 mm {MathF.Max(0f, settleTime) * 1000f:F0} ms later");
    Check(worst < 0.05f, $"jerk lag at {rate} fps under 5 cm ({worst * 1000f:F0} mm)");
    Check(settleTime < 0.15f, $"jerk settles within 150 ms at {rate} fps ({settleTime * 1000f:F0} ms)");
}

// Walking and running grabbers: a steady 1.5 and 6 m/s carry, lag after a second.
foreach (var speed in new[] { 1.5f, 6f })
{
    var f = new EnemyControlGrabTargetFilter();
    var p = new Vector3(0f, 1.4f, 0f);
    f.Step(p, 0f);
    var lag = 0f;
    for (var i = 1; i <= 60; i++)
    {
        p += Vector3.UnitZ * speed * dt;
        lag = Vector3.Distance(f.Step(p, dt), p);
    }
    Console.WriteLine($"Steady {speed:F1} m/s: lag {lag * 1000f:F0} mm after 1 s");
    Check(lag < 0.03f, $"steady {speed} m/s lag under 3 cm ({lag * 1000f:F0} mm)");
}

// A jump (teleport, re-resolved bone) is taken as it is; a bad sample does not poison the filter.
{
    var f = new EnemyControlGrabTargetFilter();
    f.Step(Vector3.Zero, 0f);
    f.Step(new Vector3(0.001f, 0f, 0f), dt);
    var far = new Vector3(5f, 0f, 0f);
    Check(f.Step(far, dt) == far, "a jump over 1.5 m passes unchanged");
    var nan = new Vector3(float.NaN, 0f, 0f);
    f.Step(nan, dt);
    var next = f.Step(far, dt);
    Check(float.IsFinite(next.X) && Vector3.Distance(next, far) < 1e-4f, "a non-finite sample is passed through and forgotten");
    f.Reset();
    var after = new Vector3(1f, 2f, 3f);
    Check(f.Step(after, dt) == after, "after Reset the next sample passes unchanged");
}

Console.WriteLine(failures == 0 ? $"PASS: {checks} checks" : $"FAILED: {failures} of {checks} checks");
return failures == 0 ? 0 : 1;
