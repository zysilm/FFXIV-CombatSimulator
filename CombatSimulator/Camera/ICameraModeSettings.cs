// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Camera;

/// <summary>What decides whether the user's own camera asks for the camera (docs/PLUGIN_ARCHITECTURE.md §7).
/// Read-only.</summary>
public interface ICameraModeSettings
{
    bool EnableActiveCamera { get; }
}
