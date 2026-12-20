# Water buoyancy and exact ground collision

Both options are on the Ragdoll tab under **Ground Detection**. The physics is in the
[AdvancedRagdoll](https://github.com/zysilm/AdvancedRagdoll) library (paths below marked "library" are under its
`src/AdvancedRagdoll/`), what is read from the game in this repository (`CombatSimulator/`).

## Float in water (on by default, as Water)

Library: `World/WaterBuoyancy.cs` (pure), and `UpdateProbe` / `ApplyForces` in `Ragdoll/Ragdoll.Water.cs`.

- **Detection.** Water surfaces are collision triangles with material bit `0x800`; `0x8000` marks what can
  be fished in, which is most open water but also some sand characters walk on. `GroundQuery.TryFindWater`
  raycasts for either above and below the corpse, at activation, twice a second, and after the corpse has
  moved 1.5 m. It passes over water above another floor overhead (a lake over a cave), and a surface that is
  itself the only floor is not water.
- **Forces, per body, per fixed step.** Lift `g x submerged share / relative density` upward, then
  implicit drag (linear 2.5 /s plus 1.5 /m x speed, angular 3 /s, all scaled by the submerged share)
  toward the water's own vertical motion. Nothing poses the body.
- **Densities.** Anatomical proportions (chest 0.78, pelvis 0.96, head 1.02, thighs 1.03, arms 1.04,
  hands 1.08, shins and feet 1.09), divided by the density of the liquid. The dropdown offers two:
  **Water** (1.0): 0.92 for a whole body, about 8% of it above the surface, as a real body floats;
  **Dense liquid** (2.0): 0.46, about 54% above the surface. Either way chest up, legs trailing.
- **Surface.** Three deep-water wave trains (5 m / 2.7 m / 1.3 m long, 2.5 / 1.4 / 0.7 cm high). The
  game's own water animation cannot be read, so the swell is kept small enough not to disagree with it.
- A body in water never goes to rest, and the heavy-fall gravity boost is off while any part is wet.

## Water is not ground

Some water surfaces (38 of 596 maps) also carry the ground bit `0x4000`, so a plain ground ray stops on them.
`GameData/GroundQuery.cs` is the one rule for every ragdoll ground question (handoff, rig build, patches, exact
triangles, moved skeleton, hair, dropped weapons and gear) and for the floor characters are put on: a surface with
`0x800` is not ground when there is ground within 80 m beneath it; with nothing beneath, it stays ground. The game's
own movement uses the same bit. One game ray wherever there is dry ground in reach, at most three.

How much a body floats depends on the depth: in 0.26 m the chest of a lying body is lifted by about 6-18 cm and the body keeps bobbing
just under the surface (measured offline with the library's test humanoid).

Limits: only the player's and NPCs' ragdoll bodies float; dropped weapons, gear and garments do not.
Water with no collider (decorative puddles, some streams) is not detected. The swell is not the
visible one.

## Exact ground collision (off by default)

`GameData/WorldCollisionMesh.cs` (reads game memory); library: `World/CollisionMeshGeometry.cs` (pure) and
`TryAddExactGround` in `Ragdoll/Ragdoll.Ground.cs`.

The default ground is a 13 x 13 grid of heights raycast every metre, which smooths over steps, edges
and props. With the option on, each terrain patch also takes the game's own collision triangles within
6 m horizontally and 8 m vertically: mesh colliders triangle by triangle, box, cylinder and sphere
colliders tessellated, with the same gates a ground raycast applies (collider active, layer 1,
effective material has `0x4000` and is not water with ground beneath it). Both windings of every triangle are added. The sampled grid stays as a
safety net 0.25 m lower. More than 20 000 triangles, or an unreadable scene, falls back to the grid.

Patch size follows the body (`CollisionMeshGeometry.PatchFor`): the ground always extends at least
twice the body's reach past its centre, and never less than 2 m. A human gets a 6 m radius and a new
patch once its centre is 4 m from every existing one; a monster reaching 5 m gets 20 m and 10 m; the
radius is capped at 30 m. The triangle budget grows with the patch area, up to 80 000, and the sampled
grid coarsens so it never exceeds 25 samples a side.

Only the local player's ragdoll uses it. Every ragdoll has its own simulation, and building the static
mesh was measured at 2-17 ms for 500-5 000 triangles (32 ms for 80 000), so enemies and companions keep
the sampled grid and a wave of deaths costs nothing extra. Off by default for the cost of building each patch.

The scene is walked under the same shared lock the game's raycasts take. Not used together with
Rendered Mesh Body Collision. Weapon and gear drops still use their own sampled ground.

Note this is the game's *collision* mesh, which is what characters stand on; it can still differ from
the visible ground where the two were authored differently.

## Verification

`dotnet run --project Tests/WaterGround -c Release`: ground, water and exact triangles on the collision files of real
maps, before and after the rule above.

In the library, `dotnet run --project tests/WorldPhysics -c Release`: floating share and bobbing, sinking, a 5 m fall
into water (deepest 1.0 m, afloat again in 1.9 s), rising from 3 m (4.0 s, at most 0.9 m/s), whole-body
density, surface bounds and speed, drag passivity; material rules, collider tessellation and patch
culling. None of this reads the game; detection and the in-game look are unverified.
