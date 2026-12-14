using System.Numerics;
using CombatSimulator.Gui;
using P = CombatSimulator.Gui.DamageNumberLayout.Projected;

// Offline checks of where damage numbers go and how big they are (CombatSimulator/Gui/DamageNumberLayout.cs), against
// the overlay's old rule: drawn only when the float point projects in view, centred on it (+ drift × 28 px), at
// font × scale × pop.
int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }

// The overlay's scales (DamageNumberOverlay.cs) and its float: head anchor, rising 0.7 m, eased.
const float BattleScale = 1.6f, BattleCriticalScale = 2.1f, OwnScale = 5.2f, OwnCriticalScale = 6.6f;
const float RiseMeters = 0.7f, BodyBelowHead = 0.8f;
float[] Pops = { 1f, 1.1f, 1.2f, 1.35f };
float Rise(float t) => 1f - (1f - t) * (1f - t);
float Pop(float t) => t < 0.12f ? 1f + 0.35f * (1f - t / 0.12f) : 1f;

// A pinhole camera like the game's: vertical lens 45°, the screen's aspect.
P Project(Vector3 eye, Vector3 forward, Vector2 screen, Vector3 world)
{
    forward = Vector3.Normalize(forward);
    var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
    var up = Vector3.Cross(forward, right);
    var d = world - eye;
    var z = Vector3.Dot(d, forward);
    var tanV = MathF.Tan(MathF.PI / 8f);
    var tanH = tanV * screen.X / screen.Y;
    var zz = MathF.Abs(z) < 1e-4f ? 1e-4f : z;
    var sx = screen.X / 2f * (1f + Vector3.Dot(d, right) / zz / tanH);
    var sy = screen.Y / 2f * (1f - Vector3.Dot(d, up) / zz / tanV);
    var inFront = z > 0.1f;
    return new P(new Vector2(sx, sy), inFront, inFront && sx >= 0 && sx <= screen.X && sy >= 0 && sy <= screen.Y);
}

// Text sizes: a few digits at the font's size; the overlay scales them with the font size.
Vector2 Extent(string text, float fontSize, float size) => new Vector2(text.Length * 0.55f * fontSize, fontSize) * (size / fontSize);
float LabelHeight(float size) => MathF.Max(8f, size / 3f) - size * 0.12f;

bool Inside(Vector2 topLeft, Vector2 extent, float labelHeight, Vector2 screen) =>
    topLeft.X >= -0.5f && topLeft.Y - labelHeight >= -0.5f &&
    topLeft.X + extent.X <= screen.X + 0.5f && topLeft.Y + extent.Y <= screen.Y + 0.5f;

Vector2[] Screens = { new(1280, 720), new(1920, 1080), new(2560, 1440), new(3840, 2160) };
float[] Fonts = { 13f, 17f, 22f };
float[] Drifts = { -1f, -0.3f, 0f, 0.6f, 1f };

// ---- 1. Normal camera distances: identical to the old rule ----
// The game's camera 4–20 m behind and above an actor, looking at its chest, the actor anywhere in the middle half.
int normal = 0, normalDrawn = 0, nearEdge = 0, clipped = 0;
float worstPos = 0f, worstSize = 0f;
foreach (var screen in Screens)
foreach (var font in Fonts)
foreach (var dist in new[] { 4f, 6f, 9f, 13f, 20f })
foreach (var side in new[] { -0.25f, 0f, 0.25f })
foreach (var scale in new[] { BattleScale, BattleCriticalScale, OwnScale, OwnCriticalScale })
foreach (var drift in Drifts)
for (var k = 0; k <= 10; k++)
{
    // Dalamud's default font is ~17 px at 100% UI scale, whatever the window; a font past 1/42 of the window's
    // height (17 px on 720p) is a scaled-up UI on a small window, where the cap can trim a critical hit's pop.
    if (font > screen.Y / 42f) continue;
    var t = k / 10.5f;
    var own = scale >= OwnScale;
    var height = 1.7f;
    var head = new Vector3(0f, height + 0.3f, 0f);
    var chest = new Vector3(0f, height * 0.6f, 0f);
    var eye = new Vector3(side * dist, 1.6f + dist * 0.35f, -dist);
    var forward = chest - eye;
    // Turned so the actor sits off centre (but on screen).
    forward = Vector3.Transform(forward, Quaternion.CreateFromAxisAngle(Vector3.UnitY, side * 0.6f));
    var world = head + new Vector3(0f, RiseMeters * Rise(t), 0f);
    var number = Project(eye, forward, screen, world);
    var body = Project(eye, forward, screen, head - new Vector3(0f, BodyBelowHead, 0f));
    var camDist = Vector3.Distance(eye, world);
    var natural = font * scale * Pop(t);
    var size = DamageNumberLayout.FontSize(natural, own, camDist, screen.Y);
    var extent = Extent("12345", font, size);
    var oldExtent = Extent("12345", font, natural);
    var drawn = DamageNumberLayout.Place(number, body, extent, 0f, drift, Rise(t), Vector2.Zero, screen, out var pos);
    var oldDrawn = number.InFront && number.InView;
    normal++;
    if (camDist < DamageNumberLayout.FarDistance) continue; // not a normal distance after all
    Check(oldDrawn, $"normal scene: the number is in view (dist {dist}, side {side})");
    Check(drawn, "and is drawn");
    normalDrawn++;
    var oldPos = number.Screen + new Vector2(drift * 28f - oldExtent.X / 2f, -oldExtent.Y / 2f);
    worstSize = MathF.Max(worstSize, MathF.Abs(size - natural));
    // The old box clear of the top band (edge gap + the rise band still ahead of it) and the other edges: unchanged.
    var band = screen.Y * (DamageNumberLayout.EdgeShare + DamageNumberLayout.RiseShare * (1f - Rise(t)));
    var edge = screen.Y * DamageNumberLayout.EdgeShare;
    var clear = oldPos.Y >= band && oldPos.X >= edge && oldPos.X + oldExtent.X <= screen.X - edge && oldPos.Y + oldExtent.Y <= screen.Y - edge;
    if (!clear)
    {
        // Near an edge: the old rule clipped it (or was about to); now it is held inside.
        nearEdge++;
        if (oldPos.Y < 0f) clipped++;
        Check(Inside(pos, extent, 0f, screen), "near an edge at a normal distance: held on screen");
        continue;
    }
    worstPos = MathF.Max(worstPos, (pos - oldPos).Length());
}
Check(worstSize < 1e-3f, $"normal distances: size equals the old size (worst {worstSize:0.000} px)");
Check(worstPos < 1e-2f, $"normal distances: position equals the old position (worst {worstPos:0.000} px)");
Console.WriteLine($"normal: {normalDrawn} of {normal} cases at ≥{DamageNumberLayout.FarDistance} m; {normalDrawn - nearEdge} clear of the edges, {nearEdge} near an edge ({clipped} of them clipped off the top by the old rule) now held inside; on the clear ones worst size Δ {worstSize:0.0000} px, worst position Δ {worstPos:0.0000} px");

// ---- 2. Duel camera, closest framing (head to hips): the player's head anchor leaves the frame ----
int duel = 0, oldVisible = 0, newVisible = 0, playerOld = 0, playerNew = 0, playerAll = 0;
float maxShare = 0f;
var rising = true;
foreach (var screen in Screens)
foreach (var font in Fonts)
foreach (var back in new[] { 0.6f, 0.9f, 1.2f, 1.6f })
foreach (var lift in new[] { 1.3f, 1.5f, 1.7f })
foreach (var label in new[] { false, true })
{
    // Camera behind the player's shoulder, looking past them at the opponent 2.5 m ahead.
    var player = Vector3.Zero;
    var opponent = new Vector3(0f, 0f, 2.5f);
    var eye = new Vector3(0.45f, lift, -back);
    var forward = new Vector3(0f, 1.2f, 2.5f) - eye;
    float? lastY = null;
    foreach (var (who, lower) in new[] { (player, 0.75f), (opponent, 0f) })
    for (var k = 0; k <= 10; k++)
    {
        var t = k / 10.5f;
        var head = who + new Vector3(0f, 2.0f, 0f);
        var world = head + new Vector3(0f, RiseMeters * Rise(t) - lower, 0f);
        var number = Project(eye, forward, screen, world);
        var body = Project(eye, forward, screen, head - new Vector3(0f, BodyBelowHead, 0f));
        var size = DamageNumberLayout.FontSize(font * OwnCriticalScale * Pop(t), true, Vector3.Distance(eye, world), screen.Y);
        var extent = Extent("123456!", font, size);
        var lh = label ? LabelHeight(size) : 0f;
        duel++;
        if (who == player) playerAll++;
        if (number.InFront && number.InView) { oldVisible++; if (who == player) playerOld++; }
        if (!DamageNumberLayout.Place(number, body, extent, lh, 0f, Rise(t), Vector2.Zero, screen, out var pos))
        {
            Check(!(body.InFront && body.InView), "a duel number whose actor is in frame is drawn");
            continue;
        }
        newVisible++;
        if (who == player) playerNew++;
        Check(Inside(pos, extent, lh, screen), $"duel: the number (and its word) are on screen ({pos}, {extent})");
        Check(size <= screen.Y * DamageNumberLayout.PrincipalMaxShare + 1e-3f, "duel: the number is no taller than the cap");
        maxShare = MathF.Max(maxShare, size / screen.Y);
        if (who == player && k >= 2)
        {
            // Past the pop: still floating up (or held), never sinking.
            if (lastY is { } y && pos.Y > y + 0.5f) rising = false;
            lastY = pos.Y;
        }
    }
}
Check(newVisible > oldVisible, "the duel camera shows numbers the old rule dropped");
Check(rising, "a number held at the top still rises over its life");
Console.WriteLine($"duel (closest framings): {duel} numbers, old rule drew {oldVisible}, new draws {newVisible} (the player's own: {playerOld} → {playerNew} of {playerAll}); tallest {maxShare:P1} of the screen");

// ---- 3. Behind the camera: the float point behind, the body in front ----
foreach (var screen in Screens)
for (var k = 0; k <= 10; k++)
{
    var t = k / 10.5f;
    var behind = new P(new Vector2(-123456f, 98765f), false, false);
    var body = new P(new Vector2(screen.X * 0.7f, screen.Y * 0.3f), true, true);
    var size = DamageNumberLayout.FontSize(17f * OwnScale * Pop(t), true, 0.3f, screen.Y);
    var extent = Extent("-4321", 17f, size);
    var lh = LabelHeight(size);
    Check(DamageNumberLayout.Place(behind, body, extent, lh, 0f, Rise(t), Vector2.Zero, screen, out var pos), "behind the camera, the body in view: drawn");
    Check(Inside(pos, extent, lh, screen), "behind the camera: on screen");
    Check(MathF.Abs(pos.X + extent.X / 2f - screen.X * 0.7f) < 1f, "behind the camera: over the body");
    Check(pos.Y - lh <= screen.Y * (DamageNumberLayout.EdgeShare + DamageNumberLayout.RiseShare) + 1f, "behind the camera: in the top band");
}
// Nobody in the frame: not drawn.
Check(!DamageNumberLayout.Place(new P(new(5000, 5000), true, false), new P(new(5000, 6000), true, false), new(100, 50), 0f, 0f, 0.5f,
    Vector2.Zero, new(1920, 1080), out _), "an actor out of the frame: not drawn");
Check(!DamageNumberLayout.Place(new P(default, false, false), new P(default, false, false), new(100, 50), 0f, 0f, 0.5f,
    Vector2.Zero, new(1920, 1080), out _), "an actor behind the camera: not drawn");
// An offset viewport (multi-monitor ImGui) is respected.
Check(DamageNumberLayout.Place(new P(new(100, -500), true, false), new P(new(120, 300), true, true), new(200, 80), 0f, 0f, 1f,
    new Vector2(1000, 200), new(1920, 1080), out var off) && off.X >= 1000 && off.Y >= 200, "clamped into an offset viewport");

// ---- 4. Principal numbers stay much bigger than the rest ----
var worstRatio = float.MaxValue;
foreach (var h in new[] { 360f, 480f, 720f, 1080f, 1440f, 2160f, 4320f })
foreach (var font in new[] { 8f, 10f, 13f, 17f, 22f, 30f, 40f })
foreach (var pop in Pops)
for (var d = 0.05f; d < 60f; d *= 1.15f)
for (var e = 0.05f; e < 60f; e *= 1.6f)
{
    var principal = DamageNumberLayout.FontSize(font * OwnScale * pop, true, d, h);
    var other = DamageNumberLayout.FontSize(font * BattleCriticalScale * pop, false, e, h);
    worstRatio = MathF.Min(worstRatio, principal / other);
}
var promised = MathF.Min(DamageNumberLayout.CloseShrink * OwnScale / BattleCriticalScale, DamageNumberLayout.PrincipalMaxShare / DamageNumberLayout.OtherMaxShare);
Check(worstRatio >= promised - 1e-3f, $"principal ≥ {promised:0.00}× any other number (worst {worstRatio:0.000})");
Check(promised >= 1.9f, "the promised ratio is at least 1.9");
Console.WriteLine($"ratio: smallest principal (×{OwnScale}) over largest other (×{BattleCriticalScale} critical) = {worstRatio:0.000} (promised {promised:0.000})");

// Closeness: 1 far, CloseShrink near, monotonic.
Check(DamageNumberLayout.Closeness(float.PositiveInfinity) == 1f && DamageNumberLayout.Closeness(4f) == 1f, "far: own size");
Check(MathF.Abs(DamageNumberLayout.Closeness(1.5f) - 0.8f) < 1e-5f && MathF.Abs(DamageNumberLayout.Closeness(0.1f) - 0.8f) < 1e-5f, "near: 0.8");
for (var d = 0.1f; d < 5f; d += 0.05f)
    Check(DamageNumberLayout.Closeness(d) <= DamageNumberLayout.Closeness(d + 0.05f) + 1e-6f, "closeness grows with distance");

Console.WriteLine($"All {checks} checks passed.");
