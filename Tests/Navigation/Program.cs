using System.Diagnostics;
using System.Numerics;
using CombatSimulator.Battle.Rules;
using CombatSimulator.Navigation;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Crowd;

// Offline checks of the navigation mesh (DotRecast) on a scene built to reproduce the reported
// failures: open ground, a house with a door and a walkable flat roof, a ramp, and a raised island
// that cannot be reached. Run: dotnet run -c Release --project Tests/Navigation

static void Check(bool condition, string reason) { if (!condition) throw new Exception(reason); }

// Study mode: rebuild the mesh from an input saved in game (navmesh-last-input.bin in the plugin's
// configuration folder) and report how it is connected.
if (args.Length > 0 && args[0].EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
{
    var input = NavMeshBuild.LoadTriangles(args[0], out var center);
    var studyClock = Stopwatch.StartNew();
    float Arg(int i, float fallback) => args.Length > i ? float.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture) : fallback;
    var studySettings = new NavMeshBuild.Settings { TileCells = (int)Arg(1, 64), AgentClimb = Arg(2, 0.6f), CellSize = Arg(3, 0.3f), CellHeight = Arg(4, 0.2f), AgentRadius = Arg(5, 0.4f), MaxSlopeDegrees = Arg(6, 55f) };
    Console.WriteLine($"settings: {studySettings}");
    var studied = NavMeshBuild.Build(input, studySettings, threads: Environment.ProcessorCount);
    Console.WriteLine($"{input.Count / 3:N0} triangles around {center}; built in {studyClock.ElapsedMilliseconds} ms");
    if (studied == null) { Console.WriteLine("nothing walkable"); return 1; }
    Console.WriteLine("links: " + NavMeshBuild.DescribeLinks(studied));
    var studyQuery = new DtNavMeshQuery(studied);
    studyQuery.FindNearestPoly(NavMeshBuild.ToRc(center), new RcVec3f(1.5f, 2.5f, 1.5f), new DtQueryDefaultFilter(), out var seedRef, out var seedPt, out _);
    Console.WriteLine($"seed under the build centre: {seedRef} at {NavMeshBuild.ToVector(seedPt)}");
    // Connected pieces, largest first, with their extents.
    var pieceOf = new Dictionary<long, int>();
    var pieces = new List<(int Size, Vector3 Min, Vector3 Max)>();
    for (var ti = 0; ti < studied.GetMaxTiles(); ti++)
    {
        var tile = studied.GetTile(ti);
        if (tile?.data?.header == null) continue;
        var baseRef = studied.GetPolyRefBase(tile);
        for (var p = 0; p < tile.data.header.polyCount; p++)
        {
            var start = baseRef | (long)p;
            if (pieceOf.ContainsKey(start)) continue;
            var id = pieces.Count; var size = 0; var mn = new Vector3(float.MaxValue); var mx = new Vector3(float.MinValue);
            var open = new Queue<long>(); open.Enqueue(start); pieceOf[start] = id;
            while (open.Count > 0)
            {
                var cur = open.Dequeue(); size++;
                var c = NavMeshBuild.ToVector(studied.GetPolyCenter(cur)); mn = Vector3.Min(mn, c); mx = Vector3.Max(mx, c);
                studied.GetTileAndPolyByRefUnsafe(cur, out var ct, out var cp);
                for (var l = cp.firstLink; l != DtDetour.DT_NULL_LINK; l = ct.links[l].next)
                {
                    var n = ct.links[l].refs;
                    if (n != 0 && pieceOf.TryAdd(n, id)) open.Enqueue(n);
                }
            }
            pieces.Add((size, mn, mx));
        }
    }
    Console.WriteLine($"{pieces.Count} connected pieces; the seed is in piece {(pieceOf.TryGetValue(seedRef, out var sp) ? sp : -1)}");
    foreach (var (piece, idx) in pieces.Select((x, i) => (x, i)).OrderByDescending(x => x.x.Size).Take(8))
        Console.WriteLine($"  piece {idx}: {piece.Size} polygons, centres from {piece.Min:F0} to {piece.Max:F0}");
    if (pieceOf.TryGetValue(seedRef, out var seedPiece))
        Console.WriteLine($"  seed piece {seedPiece}: {pieces[seedPiece].Size} polygons, from {pieces[seedPiece].Min:F0} to {pieces[seedPiece].Max:F0}");
    // A top-down picture (BMP, 2 px a metre): mesh pieces coloured, the seed's piece red, steep
    // collision (walls) black, the build centre a white cross.
    {
        const int size = 384; const float scale = 2f;
        var pixels = new byte[size * size * 3];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = 235;
        (int, int) Px(Vector3 w) => ((int)((w.X - center.X) * scale + size / 2), (int)((w.Z - center.Z) * scale + size / 2));
        void Put(int x, int y, byte r, byte g, byte b) { if (x < 0 || y < 0 || x >= size || y >= size) return; var o = ((size - 1 - y) * size + x) * 3; pixels[o] = b; pixels[o + 1] = g; pixels[o + 2] = r; }
        void FillTri(Vector3 a3, Vector3 b3, Vector3 c3, byte r, byte g, byte b)
        {
            var (ax, ay) = Px(a3); var (bx, by) = Px(b3); var (cx, cy) = Px(c3);
            int minX = Math.Max(0, Math.Min(ax, Math.Min(bx, cx))), maxX = Math.Min(size - 1, Math.Max(ax, Math.Max(bx, cx)));
            int minY = Math.Max(0, Math.Min(ay, Math.Min(by, cy))), maxY = Math.Min(size - 1, Math.Max(ay, Math.Max(by, cy)));
            float Edge(int x0, int y0, int x1, int y1, int x, int y) => (x1 - x0) * (y - y0) - (y1 - y0) * (x - x0);
            var area = Edge(ax, ay, bx, by, cx, cy); if (MathF.Abs(area) < 0.5f) return;
            for (var y = minY; y <= maxY; y++) for (var x = minX; x <= maxX; x++)
            {
                var w0 = Edge(bx, by, cx, cy, x, y) / area; var w1 = Edge(cx, cy, ax, ay, x, y) / area; var w2 = 1 - w0 - w1;
                if (w0 >= 0 && w1 >= 0 && w2 >= 0) Put(x, y, r, g, b);
            }
        }
        for (var ti = 0; ti < studied.GetMaxTiles(); ti++)
        {
            var tile = studied.GetTile(ti); var data = tile?.data;
            if (data?.header == null) continue;
            var baseRef = studied.GetPolyRefBase(tile);
            for (var p = 0; p < data.header.polyCount; p++)
            {
                var poly = data.polys[p];
                var piece = pieceOf.TryGetValue(baseRef | (long)p, out var pc) ? pc : 0;
                byte r = (byte)(80 + piece * 53 % 150), g = (byte)(90 + piece * 97 % 150), b = (byte)(100 + piece * 31 % 150);
                if (piece == seedPiece) { r = 230; g = 30; b = 30; }
                Vector3 V(int k) { var v = poly.verts[k] * 3; return new Vector3(data.verts[v], data.verts[v + 1], data.verts[v + 2]); }
                for (var k = 2; k < poly.vertCount; k++) FillTri(V(0), V(k - 1), V(k), r, g, b);
            }
        }
        for (var i = 0; i + 2 < input.Count; i += 3)
        {
            var n = Vector3.Cross(input[i + 1] - input[i], input[i + 2] - input[i]);
            if (n.LengthSquared() < 1e-8f) continue;
            n = Vector3.Normalize(n);
            if (MathF.Abs(n.Y) > 0.5f) continue; // only steep faces
            var lo = MathF.Min(input[i].Y, MathF.Min(input[i + 1].Y, input[i + 2].Y));
            if (lo > center.Y + 25f || lo < center.Y - 25f) continue;
            foreach (var (pa, pb) in new[] { (input[i], input[i + 1]), (input[i + 1], input[i + 2]), (input[i + 2], input[i]) })
            {
                var (x0, y0) = Px(pa); var (x1, y1) = Px(pb);
                var steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) + 1;
                for (var t = 0; t <= steps; t++) Put(x0 + (x1 - x0) * t / steps, y0 + (y1 - y0) * t / steps, 0, 0, 0);
            }
        }
        for (var d = -6; d <= 6; d++) { Put(size / 2 + d, size / 2, 255, 255, 255); Put(size / 2, size / 2 + d, 255, 255, 255); }
        var file = System.IO.Path.ChangeExtension(args[0], ".bmp");
        using var bmp = new System.IO.BinaryWriter(System.IO.File.Create(file));
        bmp.Write((byte)'B'); bmp.Write((byte)'M'); bmp.Write(54 + pixels.Length); bmp.Write(0); bmp.Write(54);
        bmp.Write(40); bmp.Write(size); bmp.Write(size); bmp.Write((short)1); bmp.Write((short)24); bmp.Write(0); bmp.Write(pixels.Length); bmp.Write(2835); bmp.Write(2835); bmp.Write(0); bmp.Write(0);
        bmp.Write(pixels);
        Console.WriteLine($"picture: {file}");
    }
    var cutOff = NavMeshBuild.MarkUnreachable(studied, seedRef);
    Console.WriteLine($"cut off from the seed: {cutOff}");
    return 0;
}

var tris = new List<Vector3>();
void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { tris.AddRange(new[] { a, b, c, a, c, d }); }
void Box(Vector3 min, Vector3 max)
{
    var (x0, y0, z0, x1, y1, z1) = (min.X, min.Y, min.Z, max.X, max.Y, max.Z);
    Quad(new(x0, y1, z0), new(x0, y1, z1), new(x1, y1, z1), new(x1, y1, z0)); // top
    Quad(new(x0, y0, z0), new(x1, y0, z0), new(x1, y0, z1), new(x0, y0, z1)); // bottom
    Quad(new(x0, y0, z0), new(x0, y0, z1), new(x0, y1, z1), new(x0, y1, z0));
    Quad(new(x1, y0, z0), new(x1, y1, z0), new(x1, y1, z1), new(x1, y0, z1));
    Quad(new(x0, y0, z0), new(x0, y1, z0), new(x1, y1, z0), new(x1, y0, z0));
    Quad(new(x0, y0, z1), new(x1, y0, z1), new(x1, y1, z1), new(x0, y1, z1));
}

// Ground 80 × 80 at y = 0.
Quad(new(-40, 0, -40), new(-40, 0, 40), new(40, 0, 40), new(40, 0, -40));
// A house 10 × 10, walls 4 m, a 2 m door in the south wall, a flat roof on top.
Box(new(-5, 0, 4.7f), new(5, 4, 5));        // north wall
Box(new(-5, 0, -5), new(-4.7f, 4, 5));      // west wall
Box(new(4.7f, 0, -5), new(5, 4, 5));        // east wall
Box(new(-5, 0, -5), new(-1, 4, -4.7f));     // south wall, left of the door
Box(new(1, 0, -5), new(5, 4, -4.7f));       // south wall, right of the door
Box(new(-1, 2.6f, -5), new(1, 4, -4.7f));   // lintel over the door
Box(new(-5.2f, 4, -5.2f), new(5.2f, 4.3f, 5.2f)); // roof slab
// A ramp to a 3 m terrace east of the house.
Quad(new(10, 0, -4), new(10, 0, 4), new(20, 3, 4), new(20, 3, -4));
Box(new(20, 0, -4), new(30, 3, 4));
// An island raised 10 m, unreachable (sheer sides).
Box(new(-30, 0, 20), new(-20, 10, 30));
// A yard walled off on every side (walls 6 m, no gate), north-east: its floor cannot be walked to (2026-11-15:
// "enemies spawned behind walls get stuck").
Box(new(24, 0, 16), new(36, 6, 16.4f));     // south wall
Box(new(24, 0, 27.6f), new(36, 6, 28));     // north wall
Box(new(24, 0, 16), new(24.4f, 6, 28));     // west wall
Box(new(35.6f, 0, 16), new(36, 6, 28));     // east wall

var sw = Stopwatch.StartNew();
var tileCells = args.Length > 0 ? int.Parse(args[0]) : 64;
var mesh = NavMeshBuild.Build(tris, new NavMeshBuild.Settings { TileCells = tileCells }, threads: Environment.ProcessorCount);
Console.WriteLine($"built {tris.Count / 3} triangles in {sw.ElapsedMilliseconds} ms");
Check(mesh != null, "no mesh");
var query = new DtNavMeshQuery(mesh!);
var filter = new DtQueryDefaultFilter();

// Snap a point to the walkable floor with a small vertical search (±1.5 m around its own height).
(long Ref, Vector3 Pos) Snap(Vector3 p, float vertical = 1.5f)
{
    query.FindNearestPoly(NavMeshBuild.ToRc(p), new RcVec3f(2f, vertical, 2f), filter, out var r, out var pt, out _);
    return (r, NavMeshBuild.ToVector(pt));
}

var cases = new (string, Action)[]
{
    ("neighbouring tiles are linked: a long path over open ground reaches its end", () => {
        var a = Snap(new Vector3(-35, 0, -35)); var b = Snap(new Vector3(35, 0, -30));
        Span<long> path = stackalloc long[512];
        query.FindPath(a.Ref, b.Ref, NavMeshBuild.ToRc(a.Pos), NavMeshBuild.ToRc(b.Pos), filter, path, out var n, 512);
        Console.WriteLine($"      {n} polys, ends at the goal: {n > 0 && path[n - 1] == b.Ref}");
        Check(n > 0 && path[n - 1] == b.Ref, "the path stopped at a tile edge");
    }),
    ("inside the house the floor is found, never the roof", () => {
        var inside = Snap(new Vector3(0, 0.3f, 0));
        Console.WriteLine($"      inside at y 0.3 -> poly {inside.Ref}, y {inside.Pos.Y:F2}");
        Check(inside.Ref != 0 && MathF.Abs(inside.Pos.Y) < 0.4f, "inside the house did not snap to the floor");
        var roof = Snap(new Vector3(0, 4.5f, 0));
        Console.WriteLine($"      on the roof at y 4.5 -> poly {roof.Ref}, y {roof.Pos.Y:F2}");
        Check(roof.Ref != 0 && roof.Pos.Y > 4f, "the roof surface is its own layer");
    }),
    ("a path into the house goes through the door, and stays on the floor", () => {
        var from = Snap(new Vector3(0, 0, -15)); var to = Snap(new Vector3(0, 0, 2));
        Span<long> path = stackalloc long[256];
        query.FindPath(from.Ref, to.Ref, NavMeshBuild.ToRc(from.Pos), NavMeshBuild.ToRc(to.Pos), filter, path, out var n, 256);
        Span<DtStraightPath> straight = stackalloc DtStraightPath[64];
        query.FindStraightPath(NavMeshBuild.ToRc(from.Pos), NavMeshBuild.ToRc(to.Pos), path, n, straight, out var sn, 64, 0);
        var maxY = 0f; var throughDoor = false;
        for (var i = 0; i < sn; i++)
        {
            var p = NavMeshBuild.ToVector(straight[i].pos);
            maxY = MathF.Max(maxY, p.Y);
            if (MathF.Abs(p.Z + 4.85f) < 1.5f && MathF.Abs(p.X) < 1f) throughDoor = true;
            Console.WriteLine($"      corner {i}: {p.X:F1}, {p.Y:F1}, {p.Z:F1}");
        }
        Check(n > 0 && sn >= 2 && maxY < 0.5f, "the path left the floor");
        Check(sn == 2 || throughDoor, "the path did not go through the door");
    }),
    ("the ramp and terrace are walkable; the raised island is a separate layer", () => {
        var terrace = Snap(new Vector3(25, 3.2f, 0));
        var island = Snap(new Vector3(-25, 10.2f, 25));
        Check(terrace.Ref != 0 && MathF.Abs(terrace.Pos.Y - 3f) < 0.4f, "terrace");
        var start = Snap(new Vector3(0, 0, -15));
        Span<long> path = stackalloc long[256];
        query.FindPath(start.Ref, terrace.Ref, NavMeshBuild.ToRc(start.Pos), NavMeshBuild.ToRc(terrace.Pos), filter, path, out var n1, 256);
        var terraceReached = n1 > 0 && path[n1 - 1] == terrace.Ref;
        query.FindPath(start.Ref, island.Ref, NavMeshBuild.ToRc(start.Pos), NavMeshBuild.ToRc(island.Pos), filter, path, out var n2, 256);
        var last = n2 > 0 ? path[n2 - 1] : 0;
        var ramp = Snap(new Vector3(15, 1.5f, 0));
        query.FindPath(start.Ref, ramp.Ref, NavMeshBuild.ToRc(start.Pos), NavMeshBuild.ToRc(ramp.Pos), filter, path, out var nr, 256);
        Console.WriteLine($"      to the ramp: {nr} polys, reached {nr > 0 && path[nr - 1] == ramp.Ref}, last centre {NavMeshBuild.ToVector(mesh!.GetPolyCenter(path[Math.Max(0, nr - 1)]))}");
        for (var x = 8f; x <= 22f; x += 1f) { var q = Snap(new Vector3(x, 0.3f * (x - 10f) + 0.3f, 0), 3f); Console.WriteLine($"        x {x}: poly {q.Ref % 100000} y {q.Pos.Y:F2}"); }
        Console.WriteLine($"      terrace poly {terrace.Ref} at {terrace.Pos}, ramp poly {ramp.Ref} at {ramp.Pos}; terrace reached {terraceReached}; island reachable: {island.Ref != 0 && last == island.Ref}");
        Check(terraceReached, "the terrace is not reachable over the ramp");
        Check(island.Ref == 0 || last != island.Ref, "the sheer island was reachable");
    }),
    ("a crowd of 50 closes on a target, stops, and does not orbit; and it is cheap", () => {
        // Run once to warm .NET up (it re-compiles hot code during the first seconds, and longer when
        // the machine is busy), then measure a second, identical run: the steady cost.
        RunCrowd(report: false);
        RunCrowd(report: true);
    }),
    ("someone spawned on the unreachable island is put on the nearest ground the player can walk to", () => {
        var pieces = NavMeshBuild.FindPieces(mesh!);
        var start = Snap(new Vector3(0, 0, -15));
        var playerPiece = pieces.PieceOf[start.Ref];
        var spawn = new Vector3(-25, 10.2f, 25);
        var onIsland = Snap(spawn);
        Check(onIsland.Ref != 0 && pieces.PieceOf[onIsland.Ref] != playerPiece, "the island is not a piece of its own");
        var only = new NavMeshBuild.PieceFilter(pieces, playerPiece);
        query.FindNearestPoly(NavMeshBuild.ToRc(spawn), new RcVec3f(20f, 12f, 20f), only, out var r, out var pt, out _);
        var placed = NavMeshBuild.ToVector(pt);
        Span<long> path = stackalloc long[512];
        query.FindPath(start.Ref, r, NavMeshBuild.ToRc(start.Pos), NavMeshBuild.ToRc(placed), filter, path, out var n, 512);
        var flat = new Vector2(placed.X - spawn.X, placed.Z - spawn.Z).Length();
        Console.WriteLine($"      island piece {pieces.PieceOf[onIsland.Ref]}, player's {playerPiece}; placed at {placed} ({flat:F1} m sideways, y {placed.Y:F2}); walkable from the player: {n > 0 && path[n - 1] == r}");
        Check(r != 0 && pieces.PieceOf[r] == playerPiece, "not put on the player's piece");
        Check(n > 0 && path[n - 1] == r, "the spot is not walkable from the player");
        Check(flat < 8f, "put far from where it spawned");
    }),
    ("a spawn spot or patrol post that cannot be walked to moves to the nearest that can (outward search)", () => {
        ReachableSpots();
    }),
    ("a kneel spot beside a body is within 0.3 m of it, on the mesh, clear of other kneelers and the fallen", () => {
        KneelSpots();
    }),
    ("an enemy standing to fight is not shoved by the player standing in or walking into it; one walking past still goes round", () => {
        HoldGround();
    }),
    ("the player pushing into an enemy: it gives way with weight (ramps up, capped, the big one slower), stops smoothly, stays on the mesh; enemies keep apart", () => {
        PushWithWeight();
    }),
    // Last: it changes the mesh's flags.
    ("only what can be walked to from where the player stands is kept: roof and island are cut off", () => {
        CutOff();
    }),
};

// One frame of the crowd as the plugin steps it, the player (radius 0.5) at `player`. Weighted (2026-12-09 on): the
// player is not in the crowd; each actor not holding its ground is pushed first (CrowdMover.PushAside →
// CombatSimulator/Navigation/CrowdPush.cs, linked), then the crowd steps. Before: the player was an obstacle agent,
// taken out and put back where it is every frame with no update flags (the old CrowdMover.SetObstacle), so DtCrowd's
// collision pass shoved whoever it overlapped out at once.
void CrowdFrame(DtCrowd crowd, bool weighted, Vector3 player, Vector3 playerVelocity, ref DtCrowdAgent? playerAgent,
    (DtCrowdAgent Agent, float Radius, bool Holding)[] actors, Vector3[] push, float dt)
{
    if (weighted)
    {
        var pusher = new CrowdPush.Pusher(player, 0.5f, playerVelocity);
        for (var i = 0; i < actors.Length; i++)
            push[i] = actors[i].Holding ? Vector3.Zero : CrowdPush.Advance(crowd, actors[i].Agent, actors[i].Radius, push[i], pusher, dt);
    }
    else
    {
        if (playerAgent != null) crowd.RemoveAgent(playerAgent);
        var p = CrowdAgentParams.For(0.5f, 0.5f); p.updateFlags = 0;
        playerAgent = crowd.AddAgent(NavMeshBuild.ToRc(Snap(player).Pos), p);
    }
    crowd.Update(dt, null);
}

// An enemy standing to fight (no goal) with the player standing in it or walking into it, stepped as the plugin steps
// it; the agents' parameters are the production ones (CombatSimulator/Navigation/CrowdAgentParams.cs, linked). Before
// (2026-12-08) every agent had a collision query range, so DtCrowd's collision pass pushed the standing enemy out to a
// radius sum from the player: enemies were pushed away from the player, the more so as the player walked into them.
void HoldGround()
{
    const float dt = 1f / 60f;
    var at = Snap(new Vector3(-20, 0, -25)).Pos;
    // How far the standing enemy (radius enemyR) is moved: the player (0.5) put at `playerAt(t)` every frame.
    float Shoved(bool hold, float enemyR, Func<float, Vector3> playerAt, float seconds, bool weighted = true)
    {
        var crowd = new DtCrowd(new DtCrowdConfig(1.5f), mesh!);
        var enemy = crowd.AddAgent(NavMeshBuild.ToRc(at), CrowdAgentParams.For(enemyR, 9f, hold));
        var actors = new[] { (enemy, enemyR, hold) };
        var push = new Vector3[1];
        DtCrowdAgent? player = null;
        var worst = 0f;
        for (var f = 0; f < seconds / dt; f++)
        {
            CrowdFrame(crowd, weighted, playerAt(f * dt), (playerAt((f + 1) * dt) - playerAt(f * dt)) / dt, ref player, actors, push, dt);
            worst = MathF.Max(worst, Vector2.Distance(new(enemy.npos.X, enemy.npos.Z), new(at.X, at.Z)));
        }
        return worst;
    }
    // A walking enemy sent past one holding its ground (0.2 m off the line between them).
    (float HolderMoved, float Closest, float Left) WalkPast(bool hold)
    {
        var crowd = new DtCrowd(new DtCrowdConfig(1.5f), mesh!);
        var holder = crowd.AddAgent(NavMeshBuild.ToRc(at), CrowdAgentParams.For(0.5f, 9f, hold));
        var walker = crowd.AddAgent(NavMeshBuild.ToRc(Snap(at + new Vector3(-4, 0, 0.2f)).Pos), CrowdAgentParams.For(0.5f, 9f));
        var goal = Snap(at + new Vector3(4, 0, 0));
        crowd.RequestMoveTarget(walker, goal.Ref, NavMeshBuild.ToRc(goal.Pos));
        var (moved, closest) = (0f, float.MaxValue);
        for (var f = 0; f < 4f / dt; f++)
        {
            crowd.Update(dt, null);
            moved = MathF.Max(moved, Vector2.Distance(new(holder.npos.X, holder.npos.Z), new(at.X, at.Z)));
            closest = MathF.Min(closest, Vector2.Distance(new(walker.npos.X, walker.npos.Z), new(holder.npos.X, holder.npos.Z)));
        }
        return (moved, closest, Vector2.Distance(new(walker.npos.X, walker.npos.Z), new(goal.Pos.X, goal.Pos.Z)));
    }

    Vector3 Standing(float t) => at + new Vector3(0.5f, 0, 0);
    // From 3 m off at a run (6 m/s) into the enemy's centre, then standing there.
    Vector3 WalkingIn(float t) => at + new Vector3(MathF.Max(0f, 3f - 6f * t), 0, 0.05f);
    foreach (var (hold, weighted) in new[] { (false, false), (false, true), (true, false), (true, true) })
    {
        var stand = Shoved(hold, 0.5f, Standing, 2f, weighted);
        var walkIn = Shoved(hold, 0.5f, WalkingIn, 2f, weighted);
        var big = Shoved(hold, 1.5f, WalkingIn, 2f, weighted);
        var past = WalkPast(hold);
        Console.WriteLine($"      {(hold ? "holding its ground" : "not holding      ")}, {(weighted ? "pushed with weight" : "before (in crowd) ")}: player 0.5 m off -> enemy moved {stand:F2} m; player walks into it -> {walkIn:F2} m " +
                          $"(a big one, radius 1.5: {big:F2} m); a walker passing it: holder moved {past.HolderMoved:F2} m, closest centres {past.Closest:F2} m, walker {past.Left:F2} m from its goal");
        if (!hold)
        {
            // The option off ("Hold ground when standing still", default): overlapping bodies still end apart (the
            // standing player 0.5 m into it: pushed out to touching), only now with weight (PushWithWeight).
            Check(stand > 0.4f && walkIn > 0.4f && big > 0.4f, "with hold ground off a standing enemy is no longer pushed out of the player");
            continue;
        }
        Check(stand < 0.05f && walkIn < 0.05f && big < 0.05f, "the player still shoves a standing enemy");
        Check(past.HolderMoved < 0.05f, "a walker shoves an enemy holding its ground");
        Check(past.Left < 0.5f, "a walker did not get past an enemy holding its ground");
        Check(past.Closest > 0.5f, "a walker went through an enemy holding its ground");
    }
}

// The player walking into a standing enemy (no goal, "Hold ground when standing still" off) and pushing on, then
// stopping, before (the player an obstacle agent in the crowd: shoved out at once) and after (pushed with weight,
// CrowdPush): the enemy's speed over time, its overlap with the player, and how it stops; a line of enemies pushed
// together keeps apart; an enemy pushed into a wall and off the edge of the mesh stays on it.
void PushWithWeight()
{
    const float dt = 1f / 60f;
    var at = Snap(new Vector3(-20, 0, -25)).Pos;
    // On the walkable floor: the nearest polygon's point within a centimetre sideways.
    bool OnMesh(RcVec3f p)
    {
        query.FindNearestPoly(p, new RcVec3f(0.05f, 1f, 0.05f), filter, out var r, out var q, out _);
        return r != 0 && new Vector2(q.X - p.X, q.Z - p.Z).Length() < 0.01f;
    }

    // The player from 1 m short of touching, walking +X (0.05 m off the line) at `speed` for `pushFor` seconds after
    // touching, then standing; `rest` more seconds.
    (float[] Speed, float Overlap, int Contact, int Stop, int Apart, int OffMesh, float BackStep) Run(bool weighted, float r, float speed, float pushFor = 1.5f, float rest = 3f, bool hold = false)
    {
        var crowd = new DtCrowd(new DtCrowdConfig(1.5f), mesh!);
        var enemy = crowd.AddAgent(NavMeshBuild.ToRc(at), CrowdAgentParams.For(r, 6f, hold));
        var actors = new[] { (enemy, r, hold) };
        var push = new Vector3[1];
        DtCrowdAgent? playerAgent = null;
        var start = at + new Vector3(-(r + 0.5f + 1f), 0, 0.05f);
        var walkFor = 1f / speed + pushFor;
        Vector3 PlayerAt(float t) => start + new Vector3(speed * MathF.Min(t, walkFor), 0, 0);
        var frames = (int)((walkFor + rest) / dt);
        var speeds = new float[frames];
        var (overlap, contact, offMesh, backStep, apart) = (0f, -1, 0, 0f, -1);
        var stop = (int)MathF.Ceiling(walkFor / dt);
        for (var f = 0; f < frames; f++)
        {
            var player = PlayerAt(f * dt);
            var before = NavMeshBuild.ToVector(enemy.npos);
            CrowdFrame(crowd, weighted, player, (PlayerAt((f + 1) * dt) - player) / dt, ref playerAgent, actors, push, dt);
            var now = NavMeshBuild.ToVector(enemy.npos);
            var step = new Vector3(now.X - before.X, 0, now.Z - before.Z);
            speeds[f] = step.Length() / dt;
            var away = new Vector3(now.X - player.X, 0, now.Z - player.Z);
            var depth = r + 0.5f - away.Length();
            overlap = MathF.Max(overlap, depth);
            if (contact < 0 && depth > 0f) contact = f;
            if (apart < 0 && f >= stop && depth <= 0f) apart = f;
            if (!OnMesh(enemy.npos)) offMesh++;
            // Once the player stands: never a step back toward it (a snap back).
            if (f > stop && away.LengthSquared() > 1e-6f)
                backStep = MathF.Max(backStep, -Vector3.Dot(step, Vector3.Normalize(away)));
        }
        return (speeds, overlap, contact, stop, apart, offMesh, backStep);
    }

    float At(float[] s, int f) => f >= 0 && f < s.Length ? s[f] : 0f;
    Console.WriteLine("      enemy speed (m/s) at t s after first contact; the player stops (stands where it is) at 1.5 s. Overlap: deepest, m.");
    Console.WriteLine("      Out: s after the stop until the bodies no longer overlap; slide: m moved after that; rest: s after that until it stands.");
    var marks = new[] { 0f, 0.05f, 0.1f, 0.25f, 0.5f, 1f, 1.45f, 1.6f, 1.75f, 2f, 2.5f, 3f };
    Console.WriteLine("      " + "case".PadRight(30) + string.Concat(marks.Select(m => $"{m,6:0.##}")) + "   peak  max accel  overlap    out  slide   rest");
    foreach (var (r, speed, label) in new[] { (0.5f, 2.4f, "r 0.5, walk 2.4"), (0.5f, 6f, "r 0.5, run 6.0"), (1.5f, 2.4f, "r 1.5, walk 2.4"), (1.5f, 6f, "r 1.5, run 6.0") })
    {
        foreach (var weighted in new[] { false, true })
        {
            var run = Run(weighted, r, speed);
            var s = run.Speed;
            var c = run.Contact;
            var peak = s.Max();
            var accel = 0f;
            for (var f = 1; f < s.Length; f++) accel = MathF.Max(accel, MathF.Abs(s[f] - s[f - 1]) / dt);
            accel = MathF.Max(accel, s[0] / dt);
            var apart = run.Apart;
            var slide = 0f;
            if (apart >= 0) for (var f = apart + 1; f < s.Length; f++) slide += s[f] * dt;
            var rest = 0f;
            if (apart >= 0) for (var f = s.Length - 1; f > apart; f--) if (s[f] > 0f) { rest = (f - apart) * dt; break; }
            var stood = apart >= 0 && s[^1] == 0f;
            Console.WriteLine($"      {(weighted ? "after " : "before")} {label,-23}" + string.Concat(marks.Select(m => $"{At(s, c + (int)MathF.Round(m / dt)),6:F2}")) +
                              $" {peak,6:F2} {accel,9:F1} {run.Overlap,8:F2} {(apart < 0 ? "  never" : $"{(apart - run.Stop) * dt,7:F2}")} {slide,6:F2} {rest,6:F2}" +
                              (run.OffMesh > 0 ? $"  OFF MESH {run.OffMesh} frames" : ""));
            if (!weighted) continue;
            var light = CrowdPush.Acceleration(r);
            Check(At(s, c) <= light * dt * 1.01f + 1e-3f, $"{label}: the push does not start from rest");
            Check(accel <= light * CrowdPush.BrakeScale * 1.01f + 0.05f, $"{label}: the push changes speed faster than its weight allows ({accel:F1} m/s²)");
            Check(peak <= CrowdPush.MaxSpeed(r) + 0.01f, $"{label}: pushed faster than its top speed");
            Check(run.OffMesh == 0, $"{label}: left the mesh");
            Check(run.BackStep < 1e-3f, $"{label}: snapped back toward the player after it stopped ({run.BackStep:F4} m)");
            Check(stood, $"{label}: still moving (or still inside the player) {rest:F1} s after the player stopped");
            // Once apart it only brakes: at most v²/(2·brake) from the top speed.
            var most = CrowdPush.MaxSpeed(r) * CrowdPush.MaxSpeed(r) / (2f * light * CrowdPush.BrakeScale);
            Check(slide <= most + 0.02f, $"{label}: slid {slide:F2} m once apart (at most {most:F2})");
        }
    }
    // Heavier is slower to give way, at the same push: a lower top speed, and longer to get to 1 m/s.
    float ToOneMetre((float[] Speed, float Overlap, int Contact, int Stop, int Apart, int OffMesh, float BackStep) run)
    {
        for (var f = run.Contact; f < run.Speed.Length; f++) if (run.Speed[f] >= 1f) return (f - run.Contact) * dt;
        return float.PositiveInfinity;
    }
    foreach (var speed in new[] { 2.4f, 6f })
    {
        var (lightRun, heavyRun) = (Run(true, 0.5f, speed), Run(true, 1.5f, speed));
        var (light, heavy) = (lightRun.Speed.Max(), heavyRun.Speed.Max());
        var (lightUp, heavyUp) = (ToOneMetre(lightRun), ToOneMetre(heavyRun));
        Console.WriteLine($"      at {speed} m/s: fastest {light:F2} m/s (r 0.5) vs {heavy:F2} m/s (r 1.5); to 1 m/s in {lightUp:F2} s vs {(float.IsInfinity(heavyUp) ? "never" : $"{heavyUp:F2} s")}");
        Check(heavy < light * 0.8f && heavyUp > lightUp * 3f, $"at {speed} m/s the big enemy is not slower to give way");
    }
    // Holding its ground ("Hold ground when standing still" on): not moved at all.
    var held = Run(true, 0.5f, 6f, hold: true).Speed.Max();
    var heldBig = Run(true, 1.5f, 2.4f, hold: true).Speed.Max();
    Console.WriteLine($"      holding its ground, pushed with weight: fastest {held:F3} m/s (r 0.5 at a run), {heldBig:F3} m/s (r 1.5 at a walk)");
    Check(held == 0f && heldBig == 0f, "an enemy holding its ground was pushed");

    // A line of three standing enemies (r 0.5, touching) with the player walking into the first for 3 s, then 2 s
    // standing: how close any two come, and at the end. And six standing on top of each other with no player: the
    // crowd separates them exactly as before (with no one pushing, the push is not applied at all).
    (float Closest, float End, int OffMesh, Vector3[] Final) Line(bool weighted, bool player, Vector3[] starts)
    {
        var crowd = new DtCrowd(new DtCrowdConfig(1.5f), mesh!);
        var actors = starts.Select(s => (crowd.AddAgent(NavMeshBuild.ToRc(Snap(s).Pos), CrowdAgentParams.For(0.5f, 6f)), 0.5f, false)).ToArray();
        var push = new Vector3[actors.Length];
        DtCrowdAgent? playerAgent = null;
        var origin = at + new Vector3(-2f, 0, 0.05f);
        var (closest, offMesh) = (float.MaxValue, 0);
        float MinSpacing()
        {
            var m = float.MaxValue;
            for (var i = 0; i < actors.Length; i++)
                for (var j = i + 1; j < actors.Length; j++)
                    m = MathF.Min(m, new Vector2(actors[i].Item1.npos.X - actors[j].Item1.npos.X, actors[i].Item1.npos.Z - actors[j].Item1.npos.Z).Length());
            return m;
        }
        for (var f = 0; f < 5f / dt; f++)
        {
            var t = f * dt;
            if (player)
            {
                var p = origin + new Vector3(2.4f * MathF.Min(t, 3f), 0, 0);
                CrowdFrame(crowd, weighted, p, t < 3f ? new Vector3(2.4f, 0, 0) : Vector3.Zero, ref playerAgent, actors, push, dt);
            }
            else
                crowd.Update(dt, null);
            if (f > 60) closest = MathF.Min(closest, MinSpacing());
            foreach (var a in actors) if (!OnMesh(a.Item1.npos)) offMesh++;
        }
        return (closest, MinSpacing(), offMesh, actors.Select(a => NavMeshBuild.ToVector(a.Item1.npos)).ToArray());
    }
    var line = new[] { at + new Vector3(0, 0, 0), at + new Vector3(1, 0, 0), at + new Vector3(2, 0, 0) };
    var heap = Enumerable.Range(0, 6).Select(i => at + new Vector3(0.1f * MathF.Cos(i), 0, 0.1f * MathF.Sin(i))).ToArray();
    foreach (var weighted in new[] { false, true })
    {
        var l = Line(weighted, true, line);
        Console.WriteLine($"      {(weighted ? "after " : "before")}: three enemies in a line, the player walks into the first for 3 s: closest centres after the first second {l.Closest:F2} m, at the end {l.End:F2} m (touching 1.00); off the mesh {l.OffMesh} frames");
        Check(l.OffMesh == 0, "an enemy in the line left the mesh");
        if (weighted) Check(l.End > 0.9f, "pushed enemies end up inside each other");
    }
    var heapBefore = Line(false, false, heap);
    var heapAfter = Line(true, false, heap);
    var same = heapBefore.Final.Zip(heapAfter.Final).All(p => p.First == p.Second);
    Console.WriteLine($"      six enemies on top of each other, no player: closest at the end {heapBefore.End:F2} m before, {heapAfter.End:F2} m after; positions identical: {same}");
    Check(same, "the crowd separates enemies differently with no one pushing");

    // Pushed at a run into the house's south wall (east of the door), and toward the far edge of the ground (x 40).
    foreach (var (enemyAt, toward, label) in new[] { (new Vector3(3, 0, -6.2f), Vector3.UnitZ, "into a wall"), (new Vector3(38.6f, 0, 0), Vector3.UnitX, "off the edge of the mesh") })
    {
        var crowd = new DtCrowd(new DtCrowdConfig(1.5f), mesh!);
        var enemy = crowd.AddAgent(NavMeshBuild.ToRc(Snap(enemyAt).Pos), CrowdAgentParams.For(0.5f, 6f));
        var actors = new[] { (enemy, 0.5f, false) };
        var push = new Vector3[1];
        DtCrowdAgent? playerAgent = null;
        var (offMesh, furthest) = (0, float.MinValue);
        var startAt = enemyAt - toward * 2f;
        for (var f = 0; f < 3f / dt; f++)
        {
            var p = startAt + toward * MathF.Min(6f * f * dt, 3.4f);
            CrowdFrame(crowd, true, p, toward * 6f, ref playerAgent, actors, push, dt);
            if (!OnMesh(enemy.npos)) offMesh++;
            furthest = MathF.Max(furthest, Vector3.Dot(NavMeshBuild.ToVector(enemy.npos), toward));
        }
        Console.WriteLine($"      pushed at a run {label}: furthest {furthest:F2} m along the push (the enemy started at {Vector3.Dot(enemyAt, toward):F2}); off the mesh {offMesh} frames; ends {push[0].Length():F2} m/s");
        Check(offMesh == 0, $"pushed {label}, the enemy left the mesh");
    }
}

void RunCrowd(bool report)
{
        var crowd = new DtCrowd(new DtCrowdConfig(0.6f), mesh!);
        var agentParams = new DtCrowdAgentParams
        {
            radius = 0.45f, height = 2f, maxAcceleration = 20f, maxSpeed = 6f,
            collisionQueryRange = 4f, pathOptimizationRange = 12f, separationWeight = 1.5f,
            updateFlags = DtCrowdAgentUpdateFlags.DT_CROWD_ANTICIPATE_TURNS | DtCrowdAgentUpdateFlags.DT_CROWD_OBSTACLE_AVOIDANCE |
                          DtCrowdAgentUpdateFlags.DT_CROWD_SEPARATION | DtCrowdAgentUpdateFlags.DT_CROWD_OPTIMIZE_VIS |
                          DtCrowdAgentUpdateFlags.DT_CROWD_OPTIMIZE_TOPO,
            obstacleAvoidanceType = 2,
        };
        var random = new Random(4);
        var agents = new List<(DtCrowdAgent Agent, Vector3 Goal)>();
        var target = new Vector3(-15, 0, -15);
        for (var i = 0; i < 50; i++)
        {
            var start = Snap(new Vector3(random.Next(-35, 35), 0, random.Next(-35, -12)));
            var agent = crowd.AddAgent(NavMeshBuild.ToRc(start.Pos), agentParams);
            // Each its own spot around the target, fixed in world directions, on rings 1.2 m apart with
            // spots 1.2 m apart along them (the agents are 0.9 m wide).
            var (ring, slot, perRing) = (0, i, 0);
            while (true) { perRing = (int)(MathF.Tau * (2f + ring * 1.2f) / 1.2f); if (slot < perRing) break; slot -= perRing; ring++; }
            var angle = slot * MathF.Tau / perRing;
            var ringRadius = 2f + ring * 1.2f;
            var goal = Snap(target + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * ringRadius);
            crowd.RequestMoveTarget(agent, goal.Ref, NavMeshBuild.ToRc(goal.Pos));
            agents.Add((agent, goal.Pos));
        }

        var dt = 1f / 60f; var updateTicks = 0L; var frames = 0; var worst = 0.0; var firstMs = 0.0; var openingWorst = 0.0; var spikes = 0; var spikesWithGc = 0; var gcAt = GC.CollectionCount(0); var gcStart = gcAt; var allocStart = GC.GetAllocatedBytesForCurrentThread();
        var lastPositions = agents.Select(a => NavMeshBuild.ToVector(a.Agent.npos)).ToArray();
        float travelledLastSecond = 0f; var travelled = new float[agents.Count]; var arrived = new bool[agents.Count];
        for (var f = 0; f < 60 * 25; f++)
        {
            var t0 = Stopwatch.GetTimestamp();
            crowd.Update(dt, null);
            var ticks = Stopwatch.GetTimestamp() - t0;
            updateTicks += ticks; frames++;
            if (f == 0) firstMs = ticks * 1000.0 / Stopwatch.Frequency;
            else if (f < 60) openingWorst = Math.Max(openingWorst, ticks * 1000.0 / Stopwatch.Frequency);
            else { worst = Math.Max(worst, ticks * 1000.0 / Stopwatch.Frequency); if (ticks * 1000.0 / Stopwatch.Frequency > 3.0) { spikes++; if (GC.CollectionCount(0) != gcAt) spikesWithGc++; } }
            gcAt = GC.CollectionCount(0);
            // Arrived: stop asking to move.
            for (var i = 0; i < agents.Count; i++)
            {
                var (agent, goal) = agents[i];
                if (agent.targetState == DtMoveRequestState.DT_CROWDAGENT_TARGET_VALID &&
                    Vector2.Distance(new(agent.npos.X, agent.npos.Z), new(goal.X, goal.Z)) < 0.5f)
                {
                    crowd.ResetMoveTarget(agent);
                    arrived[i] = true;
                }
            }
            if (f >= 60 * 24)
                for (var i = 0; i < agents.Count; i++)
                {
                    var p = NavMeshBuild.ToVector(agents[i].Agent.npos);
                    travelledLastSecond += Vector3.Distance(p, lastPositions[i]);
                    travelled[i] += Vector3.Distance(p, lastPositions[i]);
                    lastPositions[i] = p;
                }
            else
                for (var i = 0; i < agents.Count; i++) lastPositions[i] = NavMeshBuild.ToVector(agents[i].Agent.npos);
        }
        if (!report) return;
        Console.WriteLine($"      updates over 3 ms after the first second: {spikes} of {frames - 60}, {spikesWithGc} of them during a GC; {GC.CollectionCount(0) - gcStart} gen-0 GCs; {(GC.GetAllocatedBytesForCurrentThread() - allocStart) / frames / 1024.0:F1} KB allocated per update");
        var meanMs = updateTicks * 1000.0 / Stopwatch.Frequency / frames;
        var near = agents.Count(a => Vector2.Distance(new(a.Agent.npos.X, a.Agent.npos.Z), new(target.X, target.Z)) < 8f);
        var maxY = agents.Max(a => MathF.Abs(a.Agent.npos.Y));
        Console.WriteLine($"      crowd update: mean {meanMs:F3} ms, worst {worst:F2} ms after the first second (first update {firstMs:F1} ms, JIT; rest of the first second {openingWorst:F2} ms) for 50 agents; {near}/50 within 8 m of the target after 25 s; " +
                          $"all of them moved {travelledLastSecond:F2} m in the last second; highest y {maxY:F2}");
        var settled = Enumerable.Range(0, agents.Count).Where(i => arrived[i]).Select(i => travelled[i]).DefaultIfEmpty(0f).Max();
        Console.WriteLine($"      {arrived.Count(a => a)}/50 reached their own spot (the rest stand behind those already there); in the last second the busiest agent moved {travelled.Max():F2} m, an arrived one {settled:F2} m");
        Check(near == 50, "the crowd did not close on the target");
        Check(settled < 0.1f, "an agent moves again after arriving");
        Check(travelled.Max() < 0.6f, "an agent keeps walking (orbiting) once the crowd has gathered");
        Check(maxY < 0.5f, "an agent left the ground floor");
        Check(meanMs < 2.0 && spikes <= (frames - 60) / 50, "the crowd update is too slow");
}

// The kneel spot (CombatSimulator/Battle/Rules/KneelSpot.cs, linked), its floor asked of the mesh as
// CrowdMover.TryFloorWithin asks it (NavMeshService.TryFloor: 3 m up and down, `within` sideways), and the
// straight walk to it as NavMeshService.WalkableStraight checks it.
void KneelSpots()
{
    bool FloorNear(Vector3 point, float within, out Vector3 floor)
    {
        var status = query.FindNearestPoly(NavMeshBuild.ToRc(point), new RcVec3f(within, 3f, within), filter, out var r, out var pt, out _);
        floor = NavMeshBuild.ToVector(pt);
        return status.Succeeded() && r != 0;
    }
    bool OnMesh(Vector3 spot)
    {
        query.FindNearestPoly(NavMeshBuild.ToRc(spot), new RcVec3f(0.05f, 0.5f, 0.05f), filter, out var r, out var pt, out _);
        return r != 0 && KneelSpot.Flat(NavMeshBuild.ToVector(pt), spot) < 0.02f;
    }
    bool Straight(Vector3 from, Vector3 to)
    {
        var start = Snap(from);
        Span<long> path = stackalloc long[32];
        var status = query.Raycast(start.Ref, NavMeshBuild.ToRc(start.Pos), NavMeshBuild.ToRc(to), filter, out var t, out _, path, out _, path.Length);
        return status.Succeeded() && t >= 1f;
    }
    var none = new List<Vector3>();
    void Good(string what, Vector3 body, Vector3 spot)
    {
        var d = KneelSpot.Flat(spot, body);
        Console.WriteLine($"      {what}: spot {spot.X:F2}, {spot.Y:F2}, {spot.Z:F2}, {d:F2} m from the body, on the mesh {OnMesh(spot)}");
        Check(d <= KneelSpot.MaxFromBody + 1e-4f, $"{what}: the spot is {d:F2} m from the body");
        Check(OnMesh(spot), $"{what}: the spot is not on the mesh");
        Check(MathF.Abs(spot.Y) < 0.4f, $"{what}: the spot is not on the floor");
    }

    // Open ground, the body's pelvis 0.2 m up, approached from the east: 0.25 m toward the approach.
    var body = new Vector3(0, 0.2f, -20);
    var from = new Vector3(3, 0, -20);
    Check(KneelSpot.TryChoose(body, from, none, none, FloorNear, out var open), "open ground: no spot");
    Good("open ground", body, open);
    Check(MathF.Abs(open.X - KneelSpot.Offset) < 0.05f && MathF.Abs(open.Z + 20f) < 0.05f, "open ground: not toward the approach");
    Check(Straight(from, open), "open ground: the straight walk to the spot is blocked");

    // Against the outside of the east wall (x 4.7..5), approached from inside the house: the spot toward the
    // approach is in the wall, so it goes round to the walkable side; the walk from inside is not straight.
    var byWall = new Vector3(5.45f, 0.2f, 0);
    var inside = new Vector3(3, 0, 0);
    Check(KneelSpot.TryChoose(byWall, inside, none, none, FloorNear, out var wallSpot), "by the wall: no spot");
    Good("by the wall", byWall, wallSpot);
    Check(wallSpot.X > 5f, "by the wall: the spot is not on the outside");
    Check(!Straight(inside, wallSpot), "by the wall: a straight walk through the wall was allowed");

    // In the wall itself: no walkable floor within 0.3 m, no spot (kneels where it is, as before).
    var inWall = new Vector3(4.85f, 0.2f, 0);
    Check(!KneelSpot.TryChoose(inWall, inside, none, none, FloorNear, out _), "in the wall: a spot was found");
    Console.WriteLine("      in the wall: no spot (kneels where it is)");

    // Two bodies 0.6 m apart, both approached from the west: the second kneeler goes round, clear of the first.
    var bodyA = new Vector3(0, 0.2f, -20);
    var bodyB = new Vector3(0.6f, 0.2f, -20);
    var west = new Vector3(-3, 0, -20);
    Check(KneelSpot.TryChoose(bodyA, west, none, none, FloorNear, out var first), "two bodies: no first spot");
    Check(KneelSpot.TryChoose(bodyB, west, new List<Vector3> { first }, none, FloorNear, out var second), "two bodies: no second spot");
    Good("two bodies, first", bodyA, first);
    Good("two bodies, second", bodyB, second);
    Console.WriteLine($"      two bodies: the kneelers {KneelSpot.Flat(first, second):F2} m apart");
    Check(KneelSpot.Flat(first, second) >= KneelSpot.Clearance - 1e-4f, "two bodies: the kneelers overlap");
    // One body never has two kneelers: every spot beside it is within 0.6 m of the first.
    Check(!KneelSpot.TryChoose(bodyA, west, new List<Vector3> { first }, none, FloorNear, out _), "one body: a second kneeler found room");

    // One who knelt here before and fell here: the next kneels on another side of the body.
    var fallen = new List<Vector3> { first };
    Check(KneelSpot.TryChoose(bodyA, west, none, fallen, FloorNear, out var next), "beside the fallen: no spot");
    Good("beside the fallen", bodyA, next);
    Check(KneelSpot.Flat(next, first) >= KneelSpot.CorpseClearance - 1e-4f, "beside the fallen: knelt on the fallen");
}

// NavMeshBuild.NearestOnPiece, as NavMeshService.TryNearestReachable asks it (the player's piece, searched
// outward from the point up to a radius): spawns (NpcSpawner.ReachableSpot, CrowdMover.Drive for someone new to
// the fight), patrol posts and patrol points (NpcAiController.EnsureReachablePost / SentryGoal).
void ReachableSpots()
{
    var pieces = NavMeshBuild.FindPieces(mesh!);
    var player = Snap(new Vector3(0, 0, -15));
    var only = new NavMeshBuild.PieceFilter(pieces, pieces.PieceOf[player.Ref]);
    bool Walkable(Vector3 spot)
    {
        var to = Snap(spot, 0.5f);
        if (to.Ref == 0) return false;
        Span<long> path = stackalloc long[512];
        query.FindPath(player.Ref, to.Ref, NavMeshBuild.ToRc(player.Pos), NavMeshBuild.ToRc(to.Pos), filter, path, out var n, 512);
        return n > 0 && path[n - 1] == to.Ref;
    }
    float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();

    // Inside the walled yard, its middle: out over the nearest wall (6 m to the inside face, +0.4 m wall, + the
    // agent's 0.4 m clearance), on reachable ground.
    var inYard = new Vector3(30, 0, 22);
    Check(Snap(inYard).Ref != 0 && pieces.PieceOf[Snap(inYard).Ref] != pieces.PieceOf[player.Ref], "the yard floor is not a piece of its own");
    Check(NavMeshBuild.NearestOnPiece(query, only, inYard, 96f, out var outOfYard), "yard: no reachable spot");
    Console.WriteLine($"      yard middle {inYard} -> {outOfYard} ({Flat(inYard, outOfYard):F1} m), walkable from the player {Walkable(outOfYard)}");
    Check(Walkable(outOfYard), "yard: the spot is not walkable from the player");
    Check(Flat(inYard, outOfYard) < 8f, "yard: not the nearest way out");
    var outside = outOfYard.X < 24f || outOfYard.X > 36f || outOfYard.Z < 16f || outOfYard.Z > 28f;
    Check(outside, "yard: the spot is still inside the walls");

    // On top of the 10 m island (a cliff top): down at its foot.
    var onIsland = new Vector3(-25, 10.2f, 25);
    Check(NavMeshBuild.NearestOnPiece(query, only, onIsland, 96f, out var belowIsland), "island: no reachable spot");
    Console.WriteLine($"      island top {onIsland} -> {belowIsland} ({Flat(onIsland, belowIsland):F1} m sideways, y {belowIsland.Y:F2}), walkable {Walkable(belowIsland)}");
    Check(Walkable(belowIsland) && MathF.Abs(belowIsland.Y) < 0.5f, "island: not put on the ground at its foot");
    Check(Flat(onIsland, belowIsland) < 8f, "island: put far from where it was");

    // Under ground (2 m below the open floor): up onto the floor right above.
    var underground = new Vector3(-10, -2f, -20);
    Check(NavMeshBuild.NearestOnPiece(query, only, underground, 96f, out var above), "under ground: no reachable spot");
    Console.WriteLine($"      under ground {underground} -> {above}");
    Check(Walkable(above) && Flat(underground, above) < 0.5f && MathF.Abs(above.Y) < 0.5f, "under ground: not the floor above");

    // Already on reachable ground (inside the house, by the door): where it is, on the floor, not the roof.
    var inHouse = new Vector3(0, 0.3f, 2);
    Check(NavMeshBuild.NearestOnPiece(query, only, inHouse, 96f, out var same), "house: no spot");
    Console.WriteLine($"      in the house {inHouse} -> {same}");
    Check(Flat(inHouse, same) < 0.3f && MathF.Abs(same.Y) < 0.5f, "house: a reachable spot was moved");

    // A wall's thickness (in the house's east wall): just beside it.
    var inWall = new Vector3(4.85f, 0.2f, 0);
    Check(NavMeshBuild.NearestOnPiece(query, only, inWall, 96f, out var besideWall), "wall: no spot");
    Console.WriteLine($"      in a wall {inWall} -> {besideWall} ({Flat(inWall, besideWall):F2} m)");
    Check(Walkable(besideWall) && Flat(inWall, besideWall) < 1.5f, "wall: not just beside it");

    // A re-join looks only so far up and down (CrowdMover: 20 m sideways, 12 m vertical): 4 m under the floor with
    // 1 m vertical finds nothing, however far it looks sideways (the polygons' search bounds are a little taller than the floor).
    Check(!NavMeshBuild.NearestOnPiece(query, only, new Vector3(-10, -4f, -20), 20f, out _, maxVertical: 1f), "maxVertical: found a floor 4 m above");
    Check(NavMeshBuild.NearestOnPiece(query, only, new Vector3(-10, -4f, -20), 20f, out _, maxVertical: 12f), "maxVertical 12: no floor 4 m above");

    // The piece under the player (NavMeshService: the reachable ground, looked for again while the player is off it).
    var anyPolygon = new NavMeshBuild.AnyPolygonFilter();
    var playerPieceId = pieces.PieceOf[player.Ref];
    Check(NavMeshBuild.PieceUnder(query, pieces, anyPolygon, new Vector3(0, 1f, -15), 2.5f) == playerPieceId, "standing (1 m up, a jump): not the player's piece");
    Check(NavMeshBuild.PieceUnder(query, pieces, anyPolygon, new Vector3(0, 10f, -15), 2.5f) == -1, "10 m in the air (flying): a piece was found");
    var islandPiece = NavMeshBuild.PieceUnder(query, pieces, anyPolygon, onIsland, 2.5f);
    Check(islandPiece >= 0 && islandPiece != playerPieceId, "on the island: not its own piece");
    Check(NavMeshBuild.PieceUnder(query, pieces, anyPolygon, new Vector3(float.NaN, 0, 0), 2.5f) == -1, "NaN: a piece was found");
    Console.WriteLine($"      piece under the player {playerPieceId} ({pieces.Members[playerPieceId].Count} polygons), on the island {islandPiece} ({pieces.Members[islandPiece].Count} polygons), in the air none");

    // The search stops at its radius: nothing reachable within 1 m of the yard's middle.
    Check(!NavMeshBuild.NearestOnPiece(query, only, inYard, 1f, out _), "yard: found reachable ground within 1 m");
    // Nonsense in, nothing out.
    Check(!NavMeshBuild.NearestOnPiece(query, only, new Vector3(float.NaN, 0, 0), 96f, out _), "a NaN point found a spot");

    // The search grows outward: a point 20 m outside the built area's ground has its spot at the ground's edge.
    var offMap = new Vector3(60, 0, 0);
    Check(NavMeshBuild.NearestOnPiece(query, only, offMap, 96f, out var edge), "off the map: no spot within 96 m");
    Console.WriteLine($"      off the map {offMap} -> {edge} ({Flat(offMap, edge):F1} m)");
    Check(edge.X > 38f && Walkable(edge), "off the map: not the nearest edge of the ground");
}

void CutOff()
{
        var player = Snap(new Vector3(0, 0, -15));
        var roof = Snap(new Vector3(0, 4.5f, 0)); var island = Snap(new Vector3(-25, 10.2f, 25));
        var cut = NavMeshBuild.MarkUnreachable(mesh!, player.Ref);
        var floor = Snap(new Vector3(0, 0.3f, 0)); var terrace = Snap(new Vector3(25, 3.2f, 0));
        var roofNow = Snap(new Vector3(0, 4.5f, 0), 0.6f); var islandNow = Snap(new Vector3(-25, 10.2f, 25), 0.6f);
        Console.WriteLine($"      {cut} polygons cut off; house floor kept {floor.Ref != 0}, terrace kept {terrace.Ref != 0}; roof found now {roofNow.Ref != 0}, island found now {islandNow.Ref != 0}");
        Check(roof.Ref != 0 && island.Ref != 0, "the roof or island had no mesh to cut");
        Check(floor.Ref != 0 && terrace.Ref != 0, "a reachable place was cut off");
        Check(roofNow.Ref == 0 && islandNow.Ref == 0, "an unreachable surface is still offered");
}

var failures = 0;
foreach (var (name, test) in cases)
{
    try { test(); Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failures++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}
return failures == 0 ? 0 : 1;
