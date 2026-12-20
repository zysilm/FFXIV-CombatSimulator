// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Collections.Generic;

namespace CombatSimulator.Animation;

/// <summary>The saved ragdoll trigger profiles, the one in use, and the trigger it sets
/// (docs/PLUGIN_ARCHITECTURE.md §7). Changes are followed by <see cref="Save"/>.</summary>
internal interface IRagdollTriggerProfileSettings
{
    /// <summary>The stored list itself: edited in place, then <see cref="Save"/>.</summary>
    List<RagdollTriggerProfile> RagdollTriggerProfiles { get; }
    /// <summary>The Id of the profile in use; empty: None.</summary>
    string ActiveRagdollTriggerProfile { get; set; }
    /// <summary>An index into RagdollTrigger.Labels.</summary>
    int RagdollTriggerMode { get; set; }
    float RagdollActivationDelay { get; set; }
    void Save();
}
