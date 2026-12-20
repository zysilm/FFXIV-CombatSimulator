// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace CombatSimulator.Animation;

/// <summary>
/// What is ground and what is water in the game's collision (docs/WATER_AND_EXACT_GROUND.md). A water surface is a
/// collision triangle like any other; on some maps it even has the ground bit, so a plain ground ray stops on it.
/// The game's own character movement looks for a surface, and when that surface is water (material 0x800) looks again
/// for one that is not. Same rule here, with one exception: a water surface with no ground beneath it stays ground.
/// </summary>
internal static class GroundQuery
{
    /// <summary>Material bit the plugin's ground rays ask for.</summary>
    public const ulong Ground = 0x4000;
    /// <summary>Material bit of a water surface, the one the game's movement goes by.</summary>
    public const ulong Water = 0x800;
    /// <summary>Material bit of what can be fished in: most open water, but also sand and lava characters walk on.</summary>
    public const ulong Fishing = 0x8000;

    private const float BeneathReach = 80f;  // how far under a water surface ground is looked for
    private const float StoreyClearance = 0.5f;
    private const int MaxStoreys = 4;

    /// <summary>The nearest surface along a ray whose material, under the mask, equals the value.</summary>
    public interface IRays
    {
        bool Cast(Vector3 origin, Vector3 direction, float maxDistance, ulong mask, ulong value, out RaycastHit hit);
    }

    public static bool IsDryGround(ulong material) => (material & (Ground | Water)) == Ground;
    public static bool IsWaterWithGroundBit(ulong material) => (material & (Ground | Water)) == (Ground | Water);

    private static bool Dry<T>(T rays, Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit) where T : IRays
        => rays.Cast(origin, direction, maxDistance, Ground | Water, Ground, out hit);

    private static bool GroundBeneath<T>(T rays, Vector3 point) where T : IRays
        => Dry(rays, point, -Vector3.UnitY, BeneathReach, out _);

    /// <summary>
    /// The ground along a ray. One ray wherever there is dry ground in reach; a second one when there is none, and a
    /// third only when that one met a water surface. Water over ground that is out of reach is a miss.
    /// </summary>
    public static bool Raycast<T>(T rays, Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit) where T : IRays
    {
        if (Dry(rays, origin, direction, maxDistance, out hit)) return true;
        if (rays.Cast(origin, direction, maxDistance, Ground, Ground, out hit) && !GroundBeneath(rays, hit.Point)) return true;
        hit = default;
        return false;
    }

    /// <summary>
    /// The water surface over or under a point. Water above another floor overhead (a lake over a cave) is passed over,
    /// and a surface that is itself the floor (nothing beneath it) is not water to float in.
    /// </summary>
    public static bool TryFindWater<T>(T rays, Vector3 position, float searchAbove, float searchBelow, out float surfaceY) where T : IRays
    {
        var down = -Vector3.UnitY;
        var top = position.Y + searchAbove;
        var bottom = position.Y - searchBelow;
        for (var storey = 0; storey < MaxStoreys && top > bottom; storey++)
        {
            var from = position with { Y = top };
            surfaceY = float.NegativeInfinity;
            if (rays.Cast(from, down, top - bottom, Water, Water, out var water)) surfaceY = water.Point.Y;
            if (rays.Cast(from, down, top - bottom, Fishing, Fishing, out water)) surfaceY = MathF.Max(surfaceY, water.Point.Y);
            if (!float.IsFinite(surfaceY)) break;

            var overhead = surfaceY - (position.Y + StoreyClearance);
            if (overhead > 0f && Dry(rays, position with { Y = surfaceY }, down, overhead, out var floor))
            {
                top = floor.Point.Y - 0.01f;
                continue;
            }
            if (!Raycast(rays, position with { Y = surfaceY + 0.05f }, down, BeneathReach, out var ground) ||
                ground.Point.Y < surfaceY - 0.01f)
                return true;
            break;
        }
        surfaceY = 0f;
        return false;
    }

    /// <summary>
    /// Adds those water triangles (three vertices each) that are the only floor there is: no ground beneath any part of
    /// them inside the box. <paramref name="water"/> holds triangles with the ground bit.
    /// </summary>
    public static void AddFloors<T>(T rays, List<Vector3> water, Vector3 min, Vector3 max, List<Vector3> triangles) where T : IRays
    {
        Span<Vector3> polygon = stackalloc Vector3[8];
        for (var i = 0; i + 2 < water.Count; i += 3)
        {
            polygon[0] = water[i];
            polygon[1] = water[i + 1];
            polygon[2] = water[i + 2];
            var count = Clip(polygon, 3, Vector3.UnitX, min.X);
            count = Clip(polygon, count, -Vector3.UnitX, -max.X);
            count = Clip(polygon, count, Vector3.UnitZ, min.Z);
            count = Clip(polygon, count, -Vector3.UnitZ, -max.Z);
            if (count == 0) continue;
            var middle = Vector3.Zero;
            for (var k = 0; k < count; k++) middle += polygon[k] / count;
            var beneath = GroundBeneath(rays, middle);
            for (var k = 0; k < count && !beneath; k++) beneath = GroundBeneath(rays, Vector3.Lerp(middle, polygon[k], 0.9f));
            if (beneath) continue;
            triangles.Add(water[i]);
            triangles.Add(water[i + 1]);
            triangles.Add(water[i + 2]);
        }
    }

    // Cuts a convex polygon by a plane in place, keeping the side where dot(normal, p) >= offset.
    private static int Clip(Span<Vector3> polygon, int count, Vector3 normal, float offset)
    {
        Span<Vector3> kept = stackalloc Vector3[8];
        var n = 0;
        for (var i = 0; i < count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % count];
            var da = Vector3.Dot(normal, a) - offset;
            var db = Vector3.Dot(normal, b) - offset;
            if (da >= 0f && n < kept.Length) kept[n++] = a;
            if (da >= 0f != db >= 0f && n < kept.Length) kept[n++] = Vector3.Lerp(a, b, da / (da - db));
        }
        kept[..n].CopyTo(polygon);
        return n;
    }

    /// <summary>The ground along a ray in the current map: <see cref="BGCollisionModule.RaycastMaterialFilter"/> with its
    /// default filter, but not stopping on water that has ground beneath it.</summary>
    public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance)
        => Raycast(new GameRays(), origin, direction, maxDistance, out hit);

    /// <summary>The game's own rays (active colliders of the default layer, under the game's lock).</summary>
    public readonly struct GameRays : IRays
    {
        public unsafe bool Cast(Vector3 origin, Vector3 direction, float maxDistance, ulong mask, ulong value, out RaycastHit hit)
        {
            hit = default;
            var framework = Framework.Instance();
            if (framework == null) return false;
            var module = framework->BGCollisionModule;
            if (module == null || module->ShuttingDown) return false;
            var filter = stackalloc ulong[] { mask, value };
            fixed (RaycastHit* result = &hit)
                return module->RaycastMaterialFilter(result, &origin, &direction, maxDistance, 1, (int*)filter);
        }
    }
}
