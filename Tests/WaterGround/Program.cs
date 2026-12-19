// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
// GroundQuery on the collision files of real maps. "Before" is what the plugin did until 2026-12-19: the first surface
// with the ground bit (0x4000) is the floor, and water is what has the fishing bit (0x8000).
using System.Numerics;
using CombatSimulator.Animation;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Lumina.Excel.Sheets;

var sqpack = Environment.GetEnvironmentVariable("FFXIV_SQPACK") ??
    @"C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
using var game = new Lumina.GameData(sqpack);
var territories = game.GetExcelSheet<TerritoryType>()!;
var scenes = new Dictionary<uint, CollisionScene>();
CollisionScene Scene(uint zone) => scenes.TryGetValue(zone, out var s) ? s : scenes[zone] = new(game, territories.GetRow(zone).Bg.ExtractText());

var failures = 0;
void Check(bool ok, string what)
{
    if (!ok) failures++;
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
}
static bool Near(float a, float b) => MathF.Abs(a - b) < 0.002f;
static string Y(float y) => float.IsNaN(y) ? "none" : $"{y:F3}";

float Before(CollisionScene s, Vector3 from, float reach)
    => s.Cast(from, -Vector3.UnitY, reach, 0x4000, 0x4000, out var hit) ? hit.Point.Y : float.NaN;
float Now(CollisionScene s, Vector3 from, float reach, out RaycastHit hit)
    => GroundQuery.Raycast(s, from, -Vector3.UnitY, reach, out hit) ? hit.Point.Y : float.NaN;
float WaterBefore(CollisionScene s, Vector3 p)
    => s.Cast(p + Vector3.UnitY * 30f, -Vector3.UnitY, 90f, 0x8000, 0x8000, out var hit) ? hit.Point.Y : float.NaN;
float WaterNow(CollisionScene s, Vector3 p) => GroundQuery.TryFindWater(s, p, 30f, 60f, out var y) ? y : float.NaN;
// The floor characters stand on by the game's own movement rule: material 0x2000 and not 0x800.
static bool Standing(ulong material) => (material & 0x2800) == 0x2000;

// One place: the long ray of the rig build (from 10 m up, 80 m) and the short one of the handoff (1.1 m up, 1.6 m).
void Place(uint zone, string name, Vector3 root, float ground, float water)
{
    var s = Scene(zone);
    Console.WriteLine($"{name} (zone {zone}) at {root}");
    foreach (var (y, t) in s.Column(root.X, root.Z).Where(c => c.Y < root.Y + 30f && c.Y > root.Y - 90f))
        Console.WriteLine($"       {y,9:F3}  0x{t.Material:X}  {t.Source}");
    var from = root + Vector3.UnitY * 10f;
    var now = Now(s, from, 80f, out var hit);
    var found = WaterNow(s, root + Vector3.UnitY * 0.1f);
    Console.WriteLine($"     ground: before {Y(Before(s, from, 80f))}, now {Y(now)}; water: before {Y(WaterBefore(s, root + Vector3.UnitY * 0.1f))}, now {Y(found)}");
    Check(float.IsNaN(ground) ? float.IsNaN(now) : Near(now, ground), $"ground {Y(ground)}");
    Check(MathF.Abs(Vector3.Dot(hit.Point - hit.V1, hit.Normal)) < 0.01f && MathF.Abs(Vector3.Dot(hit.V2 - hit.V1, hit.Normal)) < 0.01f, "point, normal and triangle of the hit belong together");
    Check(float.IsNaN(water) ? float.IsNaN(found) : Near(found, water), $"water {Y(water)}");
    var shortRay = Now(s, root + Vector3.UnitY * 1.1f, 1.6f, out _);
    Check(float.IsNaN(shortRay) || Near(shortRay, ground), $"the short ray never answers with the water over it ({Y(shortRay)})");
}

// The skeleton roots in dalamud.log, 2026-12-19 09:49 to 09:50: deaths in 0.26 m of water (three) and on dry land.
foreach (var (x, z) in new[] { (-104.670f, -21.661f), (-103.108f, -22.609f), (-100.291f, -22.122f) })
    Place(1041, "Brayflox, hellbender", new(x, -2.382f, z), -2.382f, -2.123f);
Place(1041, "Brayflox, dry", new(-114.305f, -0.896f, -55.373f), -0.896f, -2.123f);
Place(1043, "Castrum Meridianum, 6.4 m deep", new(157.638f, -49.247f, 276.176f), -55.640f, -49.247f);
Place(135, "Lower La Noscea, sea, 9.8 m deep", new(161.807f, -0.6f, 561.433f), -9.75f, 0f);
Place(1039, "shallow water without ground or fishing bit", new(132.984f, -23.67f, -172.282f), -23.668f, -23.248f);
Place(146, "Southern Thanalan, sand with the fishing bit", new(577.131f, -10.826f, 1172.558f), -10.826f, float.NaN);
Place(564, "Palace of the Dead, water with nothing under it", new(-333.047f, -6.154f, -314.768f), -6.154f, float.NaN);

// ---------------------------------------------------------------- whole maps
foreach (var zone in new uint[] { 1041, 1037, 1043, 1039, 145, 155, 146 })
{
    var s = Scene(zone);
    int flooded = 0, groundBefore = 0, groundNow = 0, waterBefore = 0, waterNow = 0, dry = 0, dryChanged = 0, caves = 0, cavesBefore = 0, cavesNow = 0;
    foreach (var t in s.Triangles)
    {
        if (!Standing(t.Material) || (t.Material & 0x4000) == 0 || Vector3.Normalize(Vector3.Cross(t.B - t.A, t.C - t.A)).Y < 0.7f) continue;
        var p = (t.A + t.B + t.C) / 3f;
        var column = s.Column(p.X, p.Z);
        // What is just over this floor: the next water, or the next ground.
        var above = column.Where(c => c.Y > p.Y + 0.03f).OrderBy(c => c.Y).FirstOrDefault(c => (c.Tri.Material & 0x4800) != 0);
        var from = p + Vector3.UnitY * 1.1f;
        if (above.Tri.Source == null || (above.Tri.Material & 0x800) == 0)
        {
            // Dry: the same answer as before, unless water lay within the ray.
            if (column.Any(c => (c.Tri.Material & 0x800) != 0 && c.Y > p.Y - 0.5f && c.Y <= from.Y)) continue;
            dry++;
            if (!Near(Before(s, from, 1.6f), Now(s, from, 1.6f, out _))) dryChanged++;
            // Under another floor that has water on it: no water here.
            if (above.Tri.Source == null || above.Y < p.Y + 1f || above.Y > p.Y + 25f ||
                column.Any(c => (c.Tri.Material & 0x800) != 0 && c.Y > p.Y - 60f && c.Y < above.Y + 0.5f) ||
                !column.Any(c => (c.Tri.Material & 0x8000) != 0 && c.Y > above.Y && c.Y < p.Y + 30f)) continue;
            caves++;
            if (float.IsNaN(WaterBefore(s, p))) cavesBefore++;
            if (float.IsNaN(WaterNow(s, p))) cavesNow++;
            continue;
        }
        // Only water the short ray starts over, with no other floor in the ray's way.
        if (above.Y > p.Y + 1f || column.Any(c => (c.Tri.Material & 0x4800) == 0x4000 && c.Y > p.Y + 0.002f && c.Y <= from.Y)) continue;
        flooded++;
        if (Near(Before(s, from, 1.6f), p.Y)) groundBefore++;
        if (Near(Now(s, from, 1.6f, out _), p.Y)) groundNow++;
        if (Near(WaterBefore(s, p + Vector3.UnitY * 0.1f), above.Y)) waterBefore++;
        if (Near(WaterNow(s, p + Vector3.UnitY * 0.1f), above.Y)) waterNow++;
        else if (args.Contains("--misses")) Console.WriteLine($"    {p} water {above.Y:F3}, found {Y(WaterNow(s, p + Vector3.UnitY * 0.1f))}: {string.Join(" ", column.Select(c => $"{c.Y:F2}:{c.Tri.Material:X}"))}");
    }
    Console.WriteLine($"zone {zone}: {flooded} floors under up to 1 m of water: the floor found {groundBefore} -> {groundNow}, the water found " +
        $"{waterBefore} -> {waterNow}; {dry} dry floors, {dryChanged} changed; {caves} floors under another one with water on it, told dry {cavesBefore} -> {cavesNow}");
    Check(groundNow == flooded && waterNow == flooded && dryChanged == 0 && cavesNow == caves, "every floor and all water found, dry ground as before");
}

// ---------------------------------------------------------------- the exact ground patch
(int All, int Level, bool Here) Patch(uint zone, Vector3 at, float level, bool before)
{
    var s = Scene(zone);
    var min = at - new Vector3(6f, 8f, 6f);
    var max = at + new Vector3(6f, 8f, 6f);
    List<Vector3> triangles = new(), water = new();
    foreach (var t in s.Triangles)
    {
        var lo = Vector3.Min(t.A, Vector3.Min(t.B, t.C));
        var hi = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
        if (lo.X > max.X || hi.X < min.X || lo.Y > max.Y || hi.Y < min.Y || lo.Z > max.Z || hi.Z < min.Z) continue;
        var list = before ? (t.Material & 0x4000) != 0 ? triangles : null
            : GroundQuery.IsDryGround(t.Material) ? triangles : GroundQuery.IsWaterWithGroundBit(t.Material) ? water : null;
        list?.AddRange(new[] { t.A, t.B, t.C });
    }
    if (!before) GroundQuery.AddFloors(s, water, min, max, triangles);
    var flat = 0;
    var here = false;
    for (var i = 0; i < triangles.Count; i += 3)
        if (Near(triangles[i].Y, level) && Near(triangles[i + 1].Y, level) && Near(triangles[i + 2].Y, level)) flat++;
    for (var i = 0; i < triangles.Count; i += 3)
    {
        float Side(Vector3 a, Vector3 b) => (b.X - a.X) * (at.Z - a.Z) - (b.Z - a.Z) * (at.X - a.X);
        var (u, v, w) = (Side(triangles[i], triangles[i + 1]), Side(triangles[i + 1], triangles[i + 2]), Side(triangles[i + 2], triangles[i]));
        here |= u >= 0f && v >= 0f && w >= 0f || u <= 0f && v <= 0f && w <= 0f;
    }
    return (triangles.Count / 3, flat, here);
}
foreach (var (zone, at, level, kept) in new[]
{
    (1041u, new Vector3(-104.67f, -2.382f, -21.661f), -2.1231f, false),
    (1043u, new Vector3(157.638f, -49.247f, 276.176f), -49.2471f, false),
    (564u, new Vector3(-333.047f, -6.154f, -314.768f), float.NaN, true),
})
{
    var old = Patch(zone, at, level, true);
    var now = Patch(zone, at, level, false);
    Console.WriteLine($"zone {zone}: exact patch {old.All} -> {now.All} triangles, at the water level {old.Level} -> {now.Level}");
    Check(now.Here && (kept || old.Level > 0 && now.Level == 0), kept ? "the only floor stays" : "the water surface is gone, the bottom is there");
}

// ---------------------------------------------------------------- rays
int Count(uint zone, Vector3 from, float reach)
{
    var s = Scene(zone);
    var start = s.Rays;
    Now(s, from, reach, out _);
    return s.Rays - start;
}
int dryRays = Count(1041, new(-114.305f, 0.2f, -55.373f), 1.6f), shallow = Count(1041, new(-104.67f, -1.28f, -21.661f), 1.6f),
    deep = Count(1043, new(157.638f, -48.6f, 276.176f), 1.6f);
Console.WriteLine($"game rays per ground question (1 before): dry {dryRays}, shallow water {shallow}, over deep water with the ground bit {deep}");
Check(dryRays == 1 && shallow == 1 && deep <= 3, "one ray wherever there is ground in reach");

Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) FAILED.");
return failures == 0 ? 0 : 1;
