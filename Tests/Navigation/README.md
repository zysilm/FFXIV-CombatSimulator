# Navigation mesh (DotRecast)

```powershell
dotnet run --project Tests/Navigation -c Release [tileCells]
```

Builds the plugin's navigation mesh (`CombatSimulator/Navigation/NavMeshBuild.cs`, linked) over a scene
made to reproduce the movement bugs reported in game (docs/AI_MOVEMENT_REWRITE.md): open ground, a
house with a door and a walkable flat roof, a ramp to a terrace, and a raised island with sheer sides.

Checks:
- neighbouring tiles are linked (a long path over open ground reaches its end);
- inside the house the floor is found with a small vertical search, never the roof (the roof is its
  own layer, found only from on top of it) — the "actor pops onto the roof" bug;
- a path into the house goes through the door and stays on the floor;
- the ramp leads to the terrace; the sheer island is not reachable — the "spawned off the map" bug;
- a DetourCrowd of 50 agents closes on a target, those that reach their spot stay still and none keeps
  walking once the crowd has gathered — the "circling" bug — and the update is cheap;
- a flood fill from where the player stands cuts off what cannot be walked to (the roof, the island),
  keeping the house floor and the terrace — the "mesh outside the bridge" seen in game.

Measured on the development machine (2026-11-13, tile 64 cells = 19 m, the game running alongside): the
scene builds in about 0.15 s. The crowd is run twice and the second run measured, because .NET re-compiles
hot code during the first seconds (first-run updates of up to 8–12 ms; none with
`DOTNET_TieredCompilation=0`): warmed up, 50 agents cost 0.34 ms an update on average, at worst 1–3 ms,
none over 3 ms. The plugin must warm the crowd up the same way before a fight (phase B). 34–40 of 50 reach
their exact spot; the rest stand just behind them, all within 8 m of the target.

Kneel spot (2026-11-15, `CombatSimulator/Battle/Rules/KneelSpot.cs`, linked): on open ground the spot is 0.25 m from the
body toward the approach and on the mesh; a body against the outside of a wall approached from inside gets a spot on the
walkable side within 0.3 m, and the straight walk through the wall is refused (the navmesh raycast
`NavMeshService.WalkableStraight` uses); a body inside the wall has no spot (kneels where it is); two bodies 0.6 m apart
get kneelers at least 0.8 m apart, and one body never gets a second kneeler; one who fell at the first spot is not knelt on.

Holding its ground (2026-12-08, `CombatSimulator/Navigation/CrowdAgentParams.cs`, linked): an agent standing with no goal, the
player put in the crowd as an obstacle every frame as `CrowdMover.SetObstacle` does. With the old parameters DtCrowd's collision
pass pushes the standing enemy out to a radius sum: 0.50 m with the player 0.5 m off, 0.99 m as the player walks into it, 2.00 m
for a radius-1.5 enemy. Holding its ground (collision query range 0): 0.00 m in all three; a walker sent past it still goes round
(closest centres 1.01 m) and reaches its goal, the same as before.

Pushed with weight (2026-12-09, `CombatSimulator/Navigation/CrowdPush.cs`, linked): the player is no longer a crowd agent;
`CrowdFrame` steps the crowd as `CrowdMover.Update` does (each actor's push first, then the crowd), or the old way (the
player an obstacle agent) for the "before" rows. The player walks (2.4 m/s) or runs (6 m/s) into a standing r 0.5 and r 1.5
enemy, pushes 1.5 s and stands; the table prints the enemy's speed over time, peak, largest speed change per second, deepest
overlap and how it comes to rest. Before: full speed in the first frames (70–177 m/s²), overlap ≤ 0.10 m. After: from
rest at the enemy's acceleration (r 0.5: 20 m/s², r 1.5: 2.2 m/s²), capped (5.0 / 1.67 m/s), overlap 0.25 m (r 0.5 walking)
to 1.93 m (r 1.5 run through), never a step back toward the player, stood still within 0.25 s of the bodies parting.
Holding its ground: 0. A line of three enemies pushed together keeps 1.00 m apart; six on one spot with no player end
bit-identical to before. Pushed at a run into a wall and toward the mesh's outer edge: never off the mesh.
