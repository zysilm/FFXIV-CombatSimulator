// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Reflection;
using AdvancedRagdoll;

namespace CombatSimulator.Animation;

/// <summary>
/// Ragdoll tab > Ragdoll Trigger > "Now" (Ragdoll starts = After a fixed delay): start the ragdoll of a body that is
/// still waiting for its fixed delay, and keep the time it waited as the delay.
/// <para>
/// The library (AdvancedRagdoll 0.1.0-beta.9) keeps the wait private: the seconds since activation (<c>elapsed</c>),
/// the start rule (<c>trigger</c>) and the spread after it (<c>triggerStagger</c>). They are reached by reflection,
/// so a ragdoll waiting this way is started by its own normal path on its next frame (the rig built from the pose
/// sampled until then, death guidance, OnPhysicsStarted, armour waiting for the ragdoll): the rule is replaced by a
/// fixed delay of zero, the spread cleared. When a library version renames them, <see cref="Available"/> is false
/// and the button stays disabled; <c>Tests/RagdollStartNow</c> checks them against the package the plugin uses.
/// A library release could offer this as an internal method instead.
/// </para>
/// </summary>
internal static class RagdollStartNow
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly FieldInfo? ElapsedField = Field("elapsed", typeof(float));
    private static readonly FieldInfo? StaggerField = Field("triggerStagger", typeof(float));
    private static readonly FieldInfo? TriggerField = typeof(Ragdoll).GetField("trigger", Private);
    private static readonly PropertyInfo? AutomaticProperty =
        TriggerField?.FieldType.GetProperty("Automatic", BindingFlags.Public | BindingFlags.Instance);
    private static readonly ConstructorInfo? TriggerConstructor =
        TriggerField?.FieldType.GetConstructor(new[] { typeof(RagdollTriggerMode), typeof(float) });

    /// <summary>The library's fields were found: the button can work.</summary>
    public static bool Available => ElapsedField != null && StaggerField != null && TriggerField != null &&
                                    AutomaticProperty?.PropertyType == typeof(bool) && TriggerConstructor != null;

    private static FieldInfo? Field(string name, Type type)
        => typeof(Ragdoll).GetField(name, Private) is { } f && f.FieldType == type ? f : null;

    /// <summary>
    /// The ragdoll is active, its physics has not started and it starts after a fixed delay (not at a moment found
    /// from the animation or the fall); <paramref name="waited"/> is the seconds since it was activated (the death).
    /// </summary>
    public static bool IsWaiting(Ragdoll? ragdoll, out float waited)
    {
        waited = 0f;
        if (ragdoll == null || !Available || !ragdoll.IsActive || ragdoll.PhysicsStarted) return false;
        var trigger = TriggerField!.GetValue(ragdoll);
        if (trigger != null && (bool)AutomaticProperty!.GetValue(trigger)!) return false;
        waited = (float)ElapsedField!.GetValue(ragdoll)!;
        return true;
    }

    /// <summary>Starts a waiting ragdoll (<see cref="IsWaiting"/>) on its next frame, by its normal start.</summary>
    public static bool Start(Ragdoll ragdoll)
    {
        if (!IsWaiting(ragdoll, out _)) return false;
        TriggerField!.SetValue(ragdoll, TriggerConstructor!.Invoke(new object[] { RagdollTriggerMode.FixedDelay, 0f }));
        StaggerField!.SetValue(ragdoll, 0f);
        return true;
    }

    /// <summary>The delay to keep from a wait: tenths of a second (the slider's step), within 0..<paramref name="maximum"/>.</summary>
    public static float DelayFor(float waited, float maximum)
        => float.IsFinite(waited) ? MathF.Round(Math.Clamp(waited, 0f, maximum), 1) : 0f;

    /// <summary>
    /// Which waiting body to start: the player's when it waits, else the most recent death (the shortest wait).
    /// Index into <paramref name="waiting"/>, or -1 when it is empty.
    /// </summary>
    public static int Choose(IReadOnlyList<(bool Player, float Waited)> waiting)
    {
        var best = -1;
        for (var i = 0; i < waiting.Count; i++)
        {
            if (waiting[i].Player) return i;
            if (best < 0 || waiting[i].Waited < waiting[best].Waited) best = i;
        }
        return best;
    }
}
