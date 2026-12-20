<p align="center"><img src="images/logo.png" width="128" alt="Combat Simulator logo"></p>

# Combat Simulator

[![Release](https://img.shields.io/github/v/release/zysilm/FFXIV-CombatSimulator)](https://github.com/zysilm/FFXIV-CombatSimulator/releases/latest)
[![License: MPL 2.0](https://img.shields.io/badge/license-MPL--2.0-blue)](LICENSE)
[![Ragdoll library on NuGet](https://img.shields.io/nuget/vpre/AdvancedRagdoll?label=AdvancedRagdoll)](https://www.nuget.org/packages/AdvancedRagdoll)

A combat sandbox for Final Fantasy XIV: local battles against AI-driven enemies, with allies, real-time guarding and
physics-based ragdolls. It is a [Dalamud](https://github.com/goatcorp/Dalamud) plugin written in C# / .NET 10.

The simulated battle runs on your own computer only. Other players do not see it.

## Features

- **Battles**: fight field enemies, duty and quest bosses, or whole armies, alone or with AI companions. War rules
  such as hostages and lords to protect change how a side wins.
- **Enemy AI**: probabilistic target selection, crowd movement on a navigation mesh, and the skills of each enemy's own
  job or monster family.
- **Action combat**: telegraphed enemy attacks that can be guarded or countered, with hit feedback.
- **Ragdoll physics**: rigid-body ragdolls for humanoids and monsters, with collision shapes fitted to the character's
  mesh, exact ground collision, buoyancy and flexible hair.
- **Cameras**: duel, cutscene-style and automatic death cameras that find their own framing.

## Engineering

- **Layered architecture**: 13 modules on 6 layers with one-way dependencies, enforced by a Roslyn-based checker.
  See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).
- **Tested without the game**: about 40 offline test programs, including fixed-seed combat replays and ragdoll
  recordings that are re-simulated and compared bit by bit.
- **A reusable physics library**: the ragdoll lives in its own repository and NuGet package,
  [AdvancedRagdoll](https://github.com/zysilm/AdvancedRagdoll), with no dependency on the game.

| Design notes | |
| --- | --- |
| [Architecture](docs/ARCHITECTURE.md) | modules, layers, interfaces, testing |
| [Combat numbers](docs/COMBAT_BUDGET_MODEL.md) | one damage and MP model for every fighter |
| [Ragdoll joint model](docs/RAGDOLL_JOINT_MODEL.md) | joint frames and range of motion |
| [Fitted hulls](docs/RAGDOLL_FITTED_HULLS.md) | collision shapes from the character's mesh |
| [Water and exact ground](docs/WATER_AND_EXACT_GROUND.md) | buoyancy and terrain collision |

## Installation

1. In game, open the Dalamud settings with `/xlsettings` and go to the **Experimental** tab.
2. Add this URL under **Custom Plugin Repositories**, click **+**, then **Save**:
   ```
   https://raw.githubusercontent.com/zysilm/FFXIV-CombatSimulator/main/pluginmaster.json
   ```
3. Open the plugin installer with `/xlplugins` and install **Combat Simulator**.

## Usage

Open the window with `/combatsim` and choose **Start a Battle**.

| Command | Description |
| --- | --- |
| `/combatsim` | Toggle the main window |
| `/combatsim start` | Start the simulation |
| `/combatsim stop` | Stop the simulation |
| `/combatsim reset` | Reset all combat state |

## Building from source

Requires the .NET 10 SDK and Dalamud (installed by XIVLauncher).

```bash
git clone https://github.com/zysilm/FFXIV-CombatSimulator.git
cd FFXIV-CombatSimulator
dotnet build CombatSimulator/CombatSimulator.csproj -c Release -p:DefineConstants=PUBLIC_BUILD
```

## Credits

- [BepuPhysics 2](https://github.com/bepu/bepuphysics2) by Ross Nordby: rigid-body physics
- [FFXIVClientStructs](https://github.com/aers/FFXIVClientStructs): game data structures
- [DotRecast](https://github.com/ikpil/DotRecast): navigation meshes

## License

Licensed under the [Mozilla Public License 2.0](LICENSE).

If you redistribute this plugin in binary form, section 3.2 of the MPL requires you to
tell recipients how to obtain the source code. The canonical source is
<https://github.com/zysilm/FFXIV-CombatSimulator>; keep that link with any
redistribution, and keep your changes to MPL-covered files available under the same
license.

Source files covered by the MPL carry the licence notice at the top of the file.
`CombatSimulator/Dev/Experimental` is a separate module distributed under its own
terms and is not covered by this licence.

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. This project is not affiliated with or endorsed by Square Enix.
