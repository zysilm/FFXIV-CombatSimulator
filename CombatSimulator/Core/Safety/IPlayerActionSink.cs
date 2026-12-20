// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace CombatSimulator.ActionCombat;

/// <summary>
/// The Action-Mode player input sink. <see cref="UseActionHook"/> routes every
/// intercepted combat action here during a simulation; the real
/// action never fires. The pressed <c>actionId</c> is mapped to a role via the
/// configured map and queued for the framework thread to drain.
/// </summary>
public interface IPlayerActionSink
{
    void OnAction(uint actionType, uint actionId, ulong targetId, uint extraParam);
}
