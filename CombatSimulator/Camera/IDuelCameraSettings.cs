// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CombatSimulator.Camera.Duel;

namespace CombatSimulator.Camera;

/// <summary>Camera mode "Duel": the mode switches and its framing (docs/PLUGIN_ARCHITECTURE.md §7). Read-only.</summary>
public interface IDuelCameraSettings
{
    bool EnableDuelCamera { get; }
    bool EnableActiveCamera { get; }
    bool EnableDynamicCamera { get; }

    DuelFraming DuelCameraFraming { get; }
    /// <summary>Steps from the framing's own distance: below 0 closer, above 0 further.</summary>
    int DuelCameraDistance { get; }
}
