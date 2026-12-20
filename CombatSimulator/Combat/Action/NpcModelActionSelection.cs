// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.Animation;

/// <param name="MotionOnly">Play the timeline without any VFX, its own included: a big move's swing lent to an auto-attack.</param>
public readonly record struct NpcModelActionSelection(uint ActionId, ushort TimelineId, bool MotionOnly = false);
