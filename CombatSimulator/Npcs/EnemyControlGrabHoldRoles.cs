using System;
using System.Collections.Generic;

namespace CombatSimulator.Npcs;

/// <summary>
/// Which grab pairs carry the body and which only lean it against the enemy (the library's
/// <c>GrabHold.Hand</c> / <c>GrabHold.Leaning</c>). Decided automatically, with no setting.
///
/// A pair whose enemy end is a hand or a finger carries the body. Every other pair (the enemy's chest or head, say)
/// only leans the body against it. If no pair is on a hand, the first pair carries the body. So a profile that holds
/// the head against the chest and the pelvis in the fingers hangs the body from the fingers, with the head resting on
/// the chest, instead of nailing both ends in place: that turned the body into a plank and stretched or squashed the
/// spine whenever the two points were not exactly a body length apart.
///
/// Pure: the offline tests compile this file as it is.
/// </summary>
public static class EnemyControlGrabHoldRoles
{
    // The game's human hand and finger bones: the hand, then the thumb, index, middle, ring and little fingers.
    private static readonly string[] HandBonePrefixes = ["j_te_", "j_oya_", "j_hito_", "j_naka_", "j_kusu_", "j_ko_"];

    /// <summary>True for the game's human hand and finger bone names (<c>j_te_r</c>, <c>j_hito_b_r</c>, …).
    /// A creature's hand with other names is recognised from its skeleton instead
    /// (<see cref="EnemyControlGrabConformSolver.IsOnDigitHand"/>).</summary>
    public static bool IsHandBoneName(string? bone)
    {
        if (string.IsNullOrWhiteSpace(bone)) return false;
        var name = bone.Trim();
        foreach (var prefix in HandBonePrefixes)
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Which pairs carry the body, given whether each pair's enemy end is on a hand: every pair on a hand,
    /// or the first pair when none is.</summary>
    public static bool[] Carrying(IReadOnlyList<bool> onHand)
    {
        var carrying = new bool[onHand.Count];
        var any = false;
        for (var i = 0; i < onHand.Count; i++)
        {
            carrying[i] = onHand[i];
            any |= onHand[i];
        }
        if (!any && carrying.Length > 0) carrying[0] = true;
        return carrying;
    }
}
