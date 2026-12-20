# Architecture

Combat Simulator is one plugin assembly, divided into 13 modules on 6 layers. A module is a folder under
`CombatSimulator/`.

```mermaid
flowchart TB
    App["<b>App</b><br/>entry point, composition, settings"]
    Gui["<b>Gui</b><br/>windows, overlays"]
    subgraph play [Play]
        Actors["<b>Actors</b><br/>enemies, allies, spectators,<br/>navigation"]
        Battles["<b>Battles</b><br/>duties, quests, maps,<br/>battle recipes"]
    end
    subgraph features [Features]
        Ragdoll["<b>Ragdoll</b>"]
        Body["<b>Body</b>"]
        Animation["<b>Animation</b>"]
        Camera["<b>Camera</b>"]
        Effects["<b>Effects</b>"]
        Voice["<b>Voice</b>"]
    end
    subgraph foundation [Foundation]
        Combat["<b>Combat</b><br/>rules, settlement, AI decisions"]
        GameData["<b>GameData</b><br/>skeletons, meshes, sheets,<br/>collision"]
    end
    Core["<b>Core</b><br/>hooks, services, integrations"]
    App --> Gui --> play --> features --> foundation --> Core
```

## The rules

1. A module may use only modules on the layers **below** it.
2. Modules side by side on one layer do not use each other.
3. A lower module that needs something from above declares an interface (or an event); the upper module implements it.
4. A feature reads its settings through a small interface of its own. Below the entry point, only the main window,
   which is the settings editor, sees the whole `Configuration` object.

The rules are checked by [`Tests/ArchCheck`](../Tests/ArchCheck), a Roslyn-based tool that resolves every type
reference in the source and reports the ones that point the wrong way:

```bash
bash Tests/ArchCheck/run.sh --max 0
```

It needs the game libraries that Dalamud provides, so it runs on a development machine and not in CI.

## Rules and presentation

The combat rules decide what happens; they do not know how it looks. `Combat` declares what it needs from the rest of
the plugin, and the modules above implement it:

| Interface in `Combat` | Purpose | Implemented by |
| --- | --- | --- |
| `ICombatWorld` | positions, facing and movement of the fighters | `Actors` |
| `IAttackSink` | where an attack goes once it is decided | `Actors` |
| `ICombatPresentation` | attacks, hits, deaths and stances on screen | `Animation` |
| `IWindupPresentation`, `ISkillShow` | an attack's windup, and whether its effects are shown | `Animation` |
| `IPlayerActionPresentation`, `IPlayerGuardPresentation`, `IHitFeedbackPresentation` | the player's attacks, guard and hit feedback | `Animation` |
| `IPlayerRagdoll` | handing the player's body over to physics | `Ragdoll` |

This is what lets the AI and the damage settlement run offline against a fake world (`Tests/CombatReplay`).

## One frame

`Plugin.cs` owns the frame and calls the modules in a fixed order. The composition root (`App/Composition`) creates the
systems and connects them, with a little timing glue (for example spreading ragdoll start-ups over frames). Because the order of creation, subscription and update is
behaviour too, `Tests/PluginOrder` compares it with a recorded sequence.

## Ragdoll physics

The physics is a separate, game-independent library, [AdvancedRagdoll](https://github.com/zysilm/AdvancedRagdoll),
published on NuGet and built on [BepuPhysics 2](https://github.com/bepu/bepuphysics2). The plugin supplies the host: it
reads the character's skeleton and meshes from the game, answers ground and water queries, and writes the simulated
pose back. See also:

- [Joint model](RAGDOLL_JOINT_MODEL.md): joint frames and anatomical range of motion
- [Fitted hulls](RAGDOLL_FITTED_HULLS.md): collision shapes fitted to the character's own mesh
- [Water and exact ground](WATER_AND_EXACT_GROUND.md): buoyancy, and collision with the map's triangles

## Combat numbers

Player, allies and enemies share one damage and MP model; enemy tiers set hit points, and bosses also hit harder:
[the budget model](COMBAT_BUDGET_MODEL.md).

## Testing without the game

The plugin runs inside a live game, so most of the tests link the production sources and replace the game around them.

| Test | What it does |
| --- | --- |
| `CombatReplay` | fixed-seed fights, compared frame by frame with recorded decisions and damage |
| `RagdollReplay` | re-simulates recordings made in game and compares the bodies bit by bit; what-if runs with other settings |
| `TargetingSim`, `CombatBalance` | whole fights on a simple model, to judge target selection and balance by numbers |
| `Navigation` | navigation mesh cases: houses, ramps, places that cannot be reached |
| `DeathShots`, `DuelCamera` | camera solvers, measured on recorded deaths and on synthetic duels |
| `PluginOrder`, `ArchCheck` | start-up and update order; the layer rules above |

Each is a console program: `dotnet run -c Release --project Tests/<name>`.
