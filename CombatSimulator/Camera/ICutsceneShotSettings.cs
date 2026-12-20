// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Camera;

/// <summary>The cutscene shots chosen for victory and death, by id; empty: off (docs/PLUGIN_ARCHITECTURE.md §7).
/// Read-only.</summary>
public interface ICutsceneShotSettings
{
    string CutsceneVictoryShot { get; }
    string CutsceneDeathShot { get; }
}
