// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace CombatSimulator.Animation.Hosting;

/// <summary>
/// The scale the game renders a character with. The render skeleton's root transform (<c>Skeleton-&gt;Transform</c>) is
/// what the game multiplies the model pose by when it draws: its scale is the draw object's scale
/// (<c>DrawObject.Scale</c>, which the NPC Scale effect writes) times the character's race / height scale
/// (CharacterBase ModelScale, +0x2A4). <c>DrawObject.Scale</c> alone leaves the height scale out (a player of
/// height scale 1.04 reads 1.00), so a ragdoll converted with it is drawn scaled by that factor about the skeleton
/// root: ~3–4 cm off on a body lying near its feet, 13 cm into the ground for a rider whose root stays at the saddle.
/// </summary>
internal static unsafe class FfxivRenderScale
{
    /// <summary>The skeleton root's scale when the actor has a character draw object with a skeleton and a usable
    /// scale; otherwise the draw object's scale (what was read before). False without a draw object.</summary>
    public static bool TryGet(GameObject* actor, out Vector3 scale)
    {
        scale = Vector3.One;
        if (actor == null || actor->DrawObject == null) return false;
        var draw = actor->DrawObject;
        if (draw->Object.GetObjectType() == FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType.CharacterBase && TryGet((CharacterBase*)draw, out scale))
            return true;
        var s = draw->Scale;
        scale = new Vector3(s.X, s.Y, s.Z);
        return true;
    }

    /// <summary>The render skeleton root's scale, when there is a skeleton and its scale is finite and non-zero.</summary>
    public static bool TryGet(CharacterBase* characterBase, out Vector3 scale)
    {
        scale = Vector3.One;
        if (characterBase == null || characterBase->Skeleton == null) return false;
        var t = characterBase->Skeleton->Transform.Scale;
        var s = new Vector3(t.X, t.Y, t.Z);
        if (!float.IsFinite(s.X) || !float.IsFinite(s.Y) || !float.IsFinite(s.Z) ||
            MathF.Abs(s.X) < 1e-6f || MathF.Abs(s.Y) < 1e-6f || MathF.Abs(s.Z) < 1e-6f)
            return false;
        scale = s;
        return true;
    }
}
