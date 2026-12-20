// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;

namespace CombatSimulator.Camera;

/// <summary>The right and up axes of a view without roll, from its forward axis. The same formula as
/// DynamicCameraSolver.BasisFromForward, which stays self-contained because it is also compiled on its own.</summary>
internal static class ViewBasis
{
    public static void FromForward(Vector3 fwd, out Vector3 right, out Vector3 up)
    {
        var r = Vector3.Cross(Vector3.UnitY, fwd);
        if (r.LengthSquared() < 1e-6f)
        {
            // Looking straight up/down: the horizontal cross product degenerates.
            var yaw = MathF.Atan2(-fwd.X, -fwd.Z);
            r = new Vector3(-MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        }
        right = Vector3.Normalize(r);
        up = Vector3.Cross(fwd, right);
    }
}
