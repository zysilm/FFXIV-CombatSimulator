using System;
using System.Collections.Generic;
using CombatSimulator.ActionCombat;

namespace CombatSimulator.Animation;

/// <summary>What becomes of an effect inside a use's motion when it is due (<see cref="SkillUse.Due"/>).</summary>
internal enum MotionEffect { Play, OnPlayer, Wait, Drop }

/// <summary>
/// One attack by someone other than the player, in Limited. An auto-attack is always shown. A skill is shown while it
/// holds a slot, or without one while it is at the player: from its start until it is known to miss, and for good once
/// it hits.
/// </summary>
internal sealed class SkillUse(SkillVfxPolicy policy, float cameraDistance, bool atPlayer, bool auto = false) : ISkillShow
{
    private bool atPlayer = atPlayer, decided, missed, struck, impactOnPlayer;
    private readonly HashSet<string> motionFiles = new(StringComparer.OrdinalIgnoreCase);
    private double until;
    private int heldFrame = policy.Frame;

    internal bool Auto { get; } = auto;
    internal float CameraDistance { get; } = cameraDistance;
    internal bool HasSlot { get; set; }
    /// <summary>When its slot was taken.</summary>
    internal double Since { get; set; }
    /// <summary>A contact reached the player; guarding it counts.</summary>
    internal bool HitsPlayer { get; private set; }
    /// <summary>The player stands in the strike now, or stood in the last contact.</summary>
    internal bool ReachesPlayer { get; private set; } = atPlayer;
    /// <summary>An effect of it has been on screen (for the log).</summary>
    internal bool Started { get; set; }

    /// <summary>Whether its effects may start now. One already playing always plays on.</summary>
    internal bool Shown => Auto || HasSlot || atPlayer;

    /// <summary>Not shown, but its strike may still reach the player: an effect of its motion that is due waits for that.</summary>
    internal bool Waits => !Shown && !decided && policy.Frame - heldFrame <= 1;

    /// <summary>
    /// A contact of its strike, before the effects of that contact are asked for. Reaching the player shows the skill
    /// and gives its slot back. Only the <paramref name="last"/> contact can make it a miss: one that was shown for
    /// being at the player then needs a slot like any other.
    /// </summary>
    internal void Contact(bool reachesPlayer, bool last)
    {
        if (Auto) return;
        ReachesPlayer = reachesPlayer;
        if (reachesPlayer)
        {
            HitsPlayer = atPlayer = decided = true;
            policy.Free(this);
        }
        else if (last && !decided)
        {
            decided = true;
            if (!atPlayer) return;
            atPlayer = false;
            missed = true;
            policy.TakeSlot(this);
        }
    }

    /// <summary>
    /// What a contact still has to show. A swing with several shows its effects at the first; the impact is shown
    /// again only when a later one is the first to hit the player. Each contact of an auto-attack shows its own.
    /// </summary>
    internal (bool Caster, bool Impact) Strike()
    {
        var first = Auto || !struck;
        var impact = first || (HitsPlayer && !impactOnPlayer);
        struck = true;
        impactOnPlayer |= HitsPlayer;
        return (first, impact);
    }

    /// <summary>Its motion plays this file itself, at the motion's own time.</summary>
    internal void InMotion(string path) => motionFiles.Add(path);

    /// <summary>Whether the strike leaves this file out: its motion has it.</summary>
    internal bool IsInMotion(string path) => motionFiles.Contains(path);

    /// <summary>
    /// An effect of its motion is due. The motion of an attack that was shown plays to its end even when it misses;
    /// only an <paramref name="impact"/> is left out then, as nothing is struck. An impact is on the player whenever the
    /// strike is. An auto-attack plays all of them, as the game would.
    /// </summary>
    internal MotionEffect Due(bool impact, bool targetIsPlayer)
        => Waits ? MotionEffect.Wait
            : !Shown && !missed ? MotionEffect.Drop
            : !impact || Auto ? MotionEffect.Play
            : ReachesPlayer ? MotionEffect.OnPlayer
            : targetIsPlayer ? MotionEffect.Drop : MotionEffect.Play;

    /// <summary>An effect of this use lasts for this long from now.</summary>
    internal void Play(float seconds) => until = Math.Max(until, policy.Now + seconds);

    /// <summary>Still winding up, or an effect of it is alive: asked again every frame, so one that stops asking cannot keep its slot.</summary>
    internal void Hold() => heldFrame = policy.Frame;

    /// <summary>The same for a telegraph, which also knows whether the player stands in its strike now.</summary>
    internal void Hold(bool reachesPlayer)
    {
        ReachesPlayer = reachesPlayer;
        Hold();
    }

    // What its telegraph uses.
    bool ISkillShow.Auto => Auto;
    void ISkillShow.Contact(bool reachesPlayer, bool last) => Contact(reachesPlayer, last);
    void ISkillShow.Hold(bool reachesPlayer) => Hold(reachesPlayer);

    internal bool Over => until <= policy.Now &&
        (policy.Frame - heldFrame > 1 || policy.Now - Since >= SkillVfxPolicy.MaxHoldSeconds);
}

/// <summary>
/// "Others' skill effects". Limited (1): auto-attacks and every skill that hits the player show all their effects; the
/// other skills share a few slots, preferably those near the camera. An effect that plays is never cut short.
/// </summary>
internal sealed class SkillVfxPolicy
{
    /// <summary>Skills that do not hit the player that may show effects at the same time.</summary>
    internal const int MaxSkills = 4;
    /// <summary>From the camera, in metres; a skill that hits the player is shown from any distance.</summary>
    internal const float MaxDistance = 20f;
    /// <summary>Slots that skills from farther away than most may hold.</summary>
    internal const int FarSlots = 1;
    /// <summary>However long a use keeps asking, it loses its slot after this.</summary>
    internal const float MaxHoldSeconds = 30f;

    private readonly List<SkillUse> slots = new();
    private float average = float.NaN;
    private readonly Dictionary<uint, SkillUse> current = new();

    internal double Now { get; private set; }
    internal int Frame { get; private set; }
    internal int Playing => slots.Count;

    /// <summary>Whether a caster's skill effects are shown (else its basic presentation: motion and damage numbers).</summary>
    internal static bool Shows(bool enabled, bool player, int mode, SkillUse? use)
        => enabled && (player || mode <= 0 || (mode == 1 && use is { Shown: true }));

    /// <summary>
    /// Whether the game may play a caster's skill itself: its real action id, and a motion with the effects in it. In
    /// Limited never for others: the plugin's files are then the only source, so they play once and on one target.
    /// </summary>
    internal static bool GamePlaysSkill(bool player, int mode) => player || mode != 1;

    /// <summary>The one target that shows a skill's impact: the player if it is hit (a guard is not in the list), else the main target, which comes first.</summary>
    internal static ulong ImpactTarget(IReadOnlyList<ulong> struck, ulong player, bool hitsPlayer)
    {
        foreach (var id in struck)
            hitsPlayer |= id == player;
        return hitsPlayer ? player : struck.Count > 0 ? struck[0] : 0;
    }

    /// <summary>
    /// A caster starts an attack, and its previous use is no longer its current one. Null in the other modes.
    /// <paramref name="atPlayer"/>: a hostile attack aimed at the player, or one whose area the player stands in.
    /// </summary>
    internal SkillUse? Begin(uint caster, int mode, bool autoAttack, bool atPlayer, float cameraDistance)
    {
        current.Remove(caster);
        if (mode != 1) return null;
        var use = new SkillUse(this, cameraDistance, atPlayer, autoAttack);
        if (!use.Shown) TakeSlot(use);
        return current[caster] = use;
    }

    /// <summary>The attack this caster is in, or null.</summary>
    internal SkillUse? Current(uint caster) => current.GetValueOrDefault(caster);

    /// <summary>
    /// A free slot, if there is one for it: skills arrive one by one and cannot wait to be compared, so the farther half
    /// of them, by the average distance of the recent ones, may hold only <see cref="FarSlots"/>.
    /// </summary>
    internal void TakeSlot(SkillUse use)
    {
        var distance = use.CameraDistance;
        if (!(distance <= MaxDistance)) return;
        average = float.IsNaN(average) ? distance : average + 0.1f * (distance - average);
        if (slots.Count >= MaxSkills || (distance > average && slots.FindAll(s => s.CameraDistance > average).Count >= FarSlots)) return;
        use.HasSlot = true;
        use.Since = Now;
        slots.Add(use);
    }

    internal void Free(SkillUse use)
    {
        use.HasSlot = false;
        slots.Remove(use);
    }

    /// <summary>Once a frame, before anything asks for its slot: free those whose effects are over.</summary>
    internal void Tick(float deltaTime)
    {
        Now += deltaTime;
        Frame++;
        for (var i = slots.Count - 1; i >= 0; i--)
            if (slots[i].Over)
                Free(slots[i]);
    }

    internal void Reset()
    {
        while (slots.Count > 0) Free(slots[^1]);
        current.Clear();
        average = float.NaN;
    }
}
