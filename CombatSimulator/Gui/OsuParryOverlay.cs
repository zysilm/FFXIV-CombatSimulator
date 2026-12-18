// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Numerics;
using CombatSimulator.ActionCombat;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace CombatSimulator.Gui;

/// <summary>
/// Action-Mode parry-timing UI: an osu!-style approach circle drawn on the player.
/// A steady inner "target" ring marks where to aim the timing; an outer ring starts wide
/// and faint and shrinks onto the inner ring over the enemy windup. When the two align
/// (the guard window) both rings flash — that's the moment to guard. On resolve the rings
/// briefly show the outcome: a red collapse on a hit, a quiet fade on a dodge; a guard plays its
/// reward (flash, cyan shockwave, shards, "GUARD"), upgraded to gold with a streak to the enemy,
/// a screen-edge flash and "COUNTER ×N" when it also lands a counter (<see cref="ParryRewardLayout"/>,
/// all gone within 0.35 s but the counter's text). Screen-space (the rings keep a clean circular shape regardless
/// of camera angle), but anchored to a world point so they track the character and scale
/// with distance. Action Mode only; nothing draws in normal mode (no telegraphs exist).
/// </summary>
public sealed class OsuParryOverlay
{
    private const int Segments = 64;
    private const float RecoveryDuration = 0.3f; // mirrors TelegraphSystem recovery
    private const float FallbackPixelsPerYalm = 180f;
    /// <summary>A counter reported this soon after a guard upgrades that guard's reward (both come in one frame).</summary>
    private const double CounterJoinsGuardSeconds = 0.1;

    // Colour language: calm at rest → warm as it approaches → gold-white flash at the
    // window → red on a hit → cyan on a perfect guard.
    private static readonly Vector3 RestColor = new(0.60f, 0.85f, 1.00f);
    private static readonly Vector3 ApproachColor = new(1.00f, 0.78f, 0.30f);
    private static readonly Vector3 WindowColor = new(1.00f, 0.96f, 0.78f);
    private static readonly Vector3 HitColor = new(1.00f, 0.27f, 0.20f);
    private static readonly Vector3 GuardColor = new(0.55f, 1.00f, 0.92f);
    // The guard / counter reward.
    private static readonly Vector3 White = new(1f, 1f, 1f);
    private static readonly Vector3 ShardColor = new(0.85f, 1.00f, 0.97f);
    private static readonly Vector3 Gold = new(1.00f, 0.78f, 0.22f);
    private static readonly Vector3 GoldWhite = new(1.00f, 0.95f, 0.75f);

    private readonly TelegraphSystem telegraphs;
    private readonly IGameGui gameGui;
    private readonly IActionOverlaySettings config;
    private readonly PlayerGuardController guard;

    // Chain-guard display state.
    private int lastChainCount;
    private float absorbPop;     // 1→0 burst on each absorb
    private float countFade;     // keeps the count visible briefly after the chain ends

    // The reward of the latest guard (restarted by each absorbed attack), gold when it landed a counter.
    private int seenGuardSerial;
    private int seenCounterSerial;
    private double rewardStart = double.NegativeInfinity;
    private bool rewardCounter;
    private float rewardMultiplier;
    private Vector3? rewardTarget;
    private uint rewardSeed = 0x2545F491;
    private double lastDrawTime = double.NegativeInfinity;

    // Each telegraph's ring opacity factor (ParryRingLayout.ThreatFade): it fades out over 0.1 s when the
    // telegraph stops threatening the player and back in when it threatens again.
    private readonly Dictionary<ActiveTelegraph, float> fades = new();
    private readonly List<ActiveTelegraph> fadesGone = new();

    public OsuParryOverlay(TelegraphSystem telegraphs, IGameGui gameGui, IActionOverlaySettings config, PlayerGuardController guard)
    {
        this.telegraphs = telegraphs;
        this.gameGui = gameGui;
        this.config = config;
        this.guard = guard;
        seenGuardSerial = guard.GuardSuccessSerial;
        seenCounterSerial = guard.CounterSerial;
    }

    public void Draw()
    {
        var now = ImGui.GetTime();
        UpdateReward(now);
        if (!config.OsuCircleEnabled)
            return;

        var rewardT = (float)(now - rewardStart);
        var rewardShown = rewardT >= 0f && rewardT < ParryRewardLayout.End(rewardCounter);
        var list = telegraphs.Active;
        UpdateFades(list, ImGui.GetIO().DeltaTime);
        // Keep drawing while guarding (chain window open), while the count lingers or a guard's reward plays,
        // even with no active telegraph — the guard-active ring/count must show between/without incoming attacks.
        if (list.Count == 0 && !guard.IsGuardActive && countFade <= 0f && !rewardShown)
            return;

        var player = Core.Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return;

        // Anchor at chest height; derive a world→pixel scale from a 0.5y reference so the
        // rings stay proportional to the character on screen at any camera distance (never smaller
        // than ParryRingLayout.MinInnerRadiusPx, so they read at a far camera).
        if (!TryResolveAnchor(player.Position, out var center, out var pixelsPerYalm))
            return;

        var innerR = ParryRingLayout.InnerRadius(config.OsuInnerRadius, pixelsPerYalm);
        var outerStart = MathF.Max(1.2f, config.OsuOuterStartScale);

        var drawList = ImGui.GetBackgroundDrawList();
        var time = (float)ImGui.GetTime();
        UpdateChainState();

        // The optional dark backing goes under everything, out to the outermost ring drawn this frame.
        if (config.OsuCircleBacking)
        {
            var outermost = guard.IsGuardActive ? ParryRingLayout.ChainGuardRadius(innerR, absorbPop) : 0f;
            var opacity = guard.IsGuardActive ? 1f : 0f;
            foreach (var t in list)
            {
                var fade = FadeOf(t);
                if (!IsShown(t, fade))
                    continue;
                outermost = MathF.Max(outermost, OutermostRadius(t, innerR, outerStart));
                opacity = MathF.Max(opacity, t.Resolved && t.PlayerOutcome == TelegraphOutcome.Hit ? 1f : fade);
            }
            if (outermost > 0f)
            {
                var (r, g, b, a) = ParryRingLayout.BackingColor;
                drawList.AddCircleFilled(center, ParryRingLayout.BackingRadius(outermost),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, a * opacity)), Segments);
            }
        }

        // Every attack whose strike reaches the player (aimed at them or not), fading out as it stops reaching them.
        foreach (var t in list)
        {
            var fade = FadeOf(t);
            if (!IsShown(t, fade))
                continue;

            if (!t.Resolved)
                DrawApproach(drawList, center, innerR, outerStart, t, time, fade);
            else
                DrawResolved(drawList, center, innerR, t, fade);
        }

        if (rewardShown)
            DrawReward(drawList, center, innerR, rewardT);

        DrawChainGuard(drawList, center, innerR, time);
    }

    // Each attack a guard absorbs starts the reward again; the counter it lands (reported in the same frame) turns
    // that reward gold. A counter with no guard reward just before it starts its own.
    private void UpdateReward(double now)
    {
        // Not drawn for a while (no fight on): what happened meanwhile is old news, not a reward to play now.
        var stale = now - lastDrawTime > 0.25;
        lastDrawTime = now;
        if (stale)
        {
            seenGuardSerial = guard.GuardSuccessSerial;
            seenCounterSerial = guard.CounterSerial;
            return;
        }

        if (guard.GuardSuccessSerial != seenGuardSerial)
        {
            seenGuardSerial = guard.GuardSuccessSerial;
            rewardStart = now;
            rewardCounter = false;
            rewardTarget = null;
            rewardSeed = rewardSeed * 1664525u + 1013904223u;
        }

        if (guard.CounterSerial != seenCounterSerial)
        {
            seenCounterSerial = guard.CounterSerial;
            if (guard.LastCounter is { } counter)
            {
                if (now - rewardStart > CounterJoinsGuardSeconds)
                    rewardStart = now;
                rewardCounter = true;
                rewardMultiplier = counter.Multiplier;
                rewardTarget = counter.Target;
            }
        }
    }

    /// <summary>
    /// Step each ring's fade toward whether its telegraph threatens the player now
    /// (<see cref="ActiveTelegraph.PlayerThreatened"/>, live); forget telegraphs that are gone.
    /// </summary>
    private void UpdateFades(IReadOnlyList<ActiveTelegraph> list, float dt)
    {
        foreach (var t in list)
        {
            if (!t.IsApproachActive)
                continue;
            fades[t] = ParryRingLayout.ThreatFade(fades.TryGetValue(t, out var f) ? f : null, t.PlayerThreatened, dt);
        }

        if (fades.Count == 0)
            return;
        fadesGone.Clear();
        foreach (var t in fades.Keys)
            if (!Contains(list, t))
                fadesGone.Add(t);
        foreach (var t in fadesGone)
            fades.Remove(t);
    }

    private float FadeOf(ActiveTelegraph t) => fades.TryGetValue(t, out var f) ? f : 0f;

    private static bool Contains(IReadOnlyList<ActiveTelegraph> list, ActiveTelegraph item)
    {
        for (var i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], item)) return true;
        return false;
    }

    /// <summary>
    /// Whether the telegraph draws a ring on the player: while pending, while its ring has not faded out
    /// (<paramref name="fade"/>: it threatens the player, or stopped doing so under 0.1 s ago); once resolved, its
    /// outcome for the player while that still shows (<see cref="ActiveTelegraph.PlayerOutcome"/>). A dodge's quiet
    /// ring only finishes the fade: stepping out shows nothing more.
    /// </summary>
    private static bool IsShown(ActiveTelegraph t, float fade)
    {
        if (!t.IsApproachActive)
            return false;
        if (!t.Resolved)
            return fade > 0f;
        return t.PlayerOutcome switch
        {
            TelegraphOutcome.Pending => false,
            // A guard's outcome is the reward (DrawReward), which outlives the telegraph's recovery.
            TelegraphOutcome.Guarded => false,
            TelegraphOutcome.Hit => t.RecoveryRemaining > 0f,
            _ => t.RecoveryRemaining > 0f && fade > 0f,
        };
    }

    /// <summary>The outermost ring a shown telegraph draws this frame (pulses included), for the backing.</summary>
    private static float OutermostRadius(ActiveTelegraph t, float innerR, float outerStart)
    {
        var pulsed = innerR * 1.1f;
        if (t.Resolved || t.InGrace)
            return pulsed;
        return MathF.Max(pulsed, ParryRingLayout.OuterRadius(innerR, outerStart, t.Progress));
    }

    private void UpdateChainState()
    {
        var dt = ImGui.GetIO().DeltaTime;
        var live = guard.ChainCount;
        if (live > lastChainCount && live > 0)
            absorbPop = 1f; // a new attack was just absorbed
        lastChainCount = live;
        if (absorbPop > 0f)
            absorbPop = MathF.Max(0f, absorbPop - dt * 4.5f);

        if (guard.IsGuardActive)
            countFade = 1f;
        else if (countFade > 0f)
            countFade = MathF.Max(0f, countFade - dt * 1.6f);
    }

    // Chain-guard indicator: a steady bright ring while the guard window is open (absorbing), a
    // quick outward pop on each absorbed attack, and an "xN" count for a chain of 2+.
    private void DrawChainGuard(ImDrawListPtr drawList, Vector2 center, float innerR, float time)
    {
        var guarding = guard.IsGuardActive;
        if (guarding)
        {
            // "Guard up, absorbing" ring — pulses, and pops outward briefly on each absorb.
            var pulse = 0.7f + 0.3f * MathF.Sin(time * 12f);
            DrawRingGlow(drawList, center, ParryRingLayout.ChainGuardRadius(innerR, absorbPop), GuardColor, 0.9f * pulse, 2.6f);
        }

        var count = guarding ? guard.ChainCount : guard.LastChainGuardCount;
        if (count >= 2 && (guarding || countFade > 0f))
        {
            var alpha = guarding ? 1f : countFade;
            var label = $"x{count}";
            var scale = 1.8f * (1f + 0.25f * absorbPop);
            var size = ImGui.GetFontSize() * scale;
            var dim = ImGui.CalcTextSize(label) * scale;
            var pos = new Vector2(center.X - dim.X * 0.5f, center.Y - ParryRingLayout.CountOffset(innerR) - dim.Y * 0.5f);
            drawList.AddText(ImGui.GetFont(), size, pos, Col(WindowColor, alpha), label);
        }
    }

    // fade: the ring's opacity factor (ParryRingLayout.ThreatFade); the rings keep the telegraph's real progress.
    private void DrawApproach(ImDrawListPtr drawList, Vector2 center, float innerR, float outerStart, ActiveTelegraph t, float time, float fade)
    {
        var progress = t.Progress;
        var pulse = 1f + 0.10f * MathF.Sin(time * 18f); // subtle "press now" pulse

        if (t.InGrace)
        {
            // Late-tolerance grace: rings are aligned and still pressable. Keep the gold flash and
            // let the outer ring overshoot inward toward the centre as the grace runs out.
            var graceFrac = t.GraceTotal > 0f ? Math.Clamp(t.GraceRemaining / t.GraceTotal, 0f, 1f) : 0f;
            var overshoot = innerR * (0.35f + 0.65f * graceFrac);
            DrawRingGlow(drawList, center, innerR * pulse, WindowColor, 0.95f * fade, 2.4f);
            DrawRingGlow(drawList, center, overshoot, WindowColor, 0.9f * fade, 2.6f);
            return;
        }

        // The guard window is the last GuardActiveWindow seconds of the windup; map it to a
        // progress band so the rings flash exactly when guarding starts to be effective.
        var windowFrac = t.WindupTotal > 0f
            ? Math.Clamp(config.GuardActiveWindow / t.WindupTotal, 0.02f, 0.9f)
            : 0.2f;
        var inWindow = progress >= 1f - windowFrac;

        // Outer ring shrinks linearly (osu-style — predictable timing) from outerStart→1.
        var outerR = ParryRingLayout.OuterRadius(innerR, outerStart, progress);
        var outerAlpha = Lerp(0.10f, 0.92f, progress);
        var approach = Vector3.Lerp(RestColor, ApproachColor, progress);

        // Inner target ring: steady and calm, brightening as the strike nears.
        var innerColor = inWindow ? WindowColor : Vector3.Lerp(RestColor, WindowColor, progress * 0.6f);
        var innerAlpha = inWindow ? 0.95f : Lerp(0.35f, 0.6f, progress);
        var pop = inWindow ? pulse : 1f;

        DrawRingGlow(drawList, center, innerR * pop, innerColor, innerAlpha * fade, 2.2f);

        if (inWindow)
            DrawRingGlow(drawList, center, MathF.Max(outerR, innerR), WindowColor, 0.95f * fade, 2.6f);
        else
            DrawRingGlow(drawList, center, outerR, approach, outerAlpha * fade, 2.6f);
    }

    // threatFade: the ring's opacity factor; only a dodge's quiet ring follows it (a hit's flash is unaffected).
    private void DrawResolved(ImDrawListPtr drawList, Vector2 center, float innerR, ActiveTelegraph t, float threatFade)
    {
        var fade = Math.Clamp(t.RecoveryRemaining / RecoveryDuration, 0f, 1f); // 1→0
        var k = 1f - fade; // 0→1 over the recovery

        switch (t.PlayerOutcome)
        {
            case TelegraphOutcome.Hit:
                // Red flash that collapses inward.
                var hitR = innerR * (1f - 0.4f * k);
                DrawRingGlow(drawList, center, hitR, HitColor, fade, 3.0f);
                break;

            default:
                // Dodge / no-op: quiet fade of the target ring.
                DrawRingGlow(drawList, center, innerR, RestColor, fade * 0.5f * threatFade, 1.8f);
                break;
        }
    }

    // A crisp ring over a dark outline (reads over bright skill effects), with a soft wider glow behind it.
    // Thickness is the authored one; ParryRingLayout.Stroke scales it.
    private static void DrawRingGlow(ImDrawListPtr drawList, Vector2 center, float radius, Vector3 color, float alpha, float thickness)
    {
        if (radius <= 1f || alpha <= 0.01f)
            return;

        var stroke = ParryRingLayout.Stroke(thickness);
        drawList.AddCircle(center, radius, Col(color, alpha * 0.28f), Segments, stroke + ParryRingLayout.GlowExtraPx);
        drawList.AddCircle(center, radius, Col(Vector3.Zero, ParryRingLayout.OutlineOpacity(alpha)), Segments,
            ParryRingLayout.OutlineStroke(stroke));
        drawList.AddCircle(center, radius, Col(color, alpha), Segments, stroke);
    }

    // The guard's reward, t seconds in (ParryRewardLayout holds every phase); gold and bigger on a counter.
    private void DrawReward(ImDrawListPtr drawList, Vector2 center, float innerR, float t)
    {
        var counter = rewardCounter;
        var mult = rewardMultiplier;

        var flash = ParryRewardLayout.FlashAlpha(t, counter);
        if (flash > 0.01f)
            drawList.AddCircleFilled(center, innerR, Col(counter ? Gold : White, flash), Segments);

        DrawRingGlow(drawList, center, innerR, counter ? GoldWhite : White, ParryRewardLayout.InnerRingAlpha(t, counter), 2.4f);

        if (ParryRewardLayout.Shockwave(t, counter, mult) is { } wave)
            DrawStrokeRing(drawList, center, innerR * wave.Radius, counter ? Gold : GuardColor, wave.Alpha, wave.Stroke);
        if (ParryRewardLayout.Shockwave(t, counter, mult, second: true) is { } second)
            DrawStrokeRing(drawList, center, innerR * second.Radius, White, second.Alpha, second.Stroke);

        if (ParryRewardLayout.Shard(t, counter, mult) is { } shard)
        {
            var count = ParryRewardLayout.ShardCount(counter, mult);
            for (var i = 0; i < count; i++)
            {
                var a = ParryRewardLayout.ShardAngle(i, count, rewardSeed);
                var dir = new Vector2(MathF.Cos(a), MathF.Sin(a));
                DrawStrokeLine(drawList, center + dir * innerR * shard.Inner, center + dir * innerR * shard.Outer,
                    counter ? Gold : ShardColor, shard.Alpha, ParryRewardLayout.ShardStroke);
            }
        }

        if (counter)
        {
            DrawCounterStreak(drawList, center, innerR, t);
            DrawEdgeFlash(drawList, t, mult);
        }

        var (scale, rise, alpha) = ParryRewardLayout.Text(t, counter);
        if (alpha > 0.01f)
        {
            var text = counter ? ParryRewardLayout.CounterText(mult) : "GUARD";
            var size = Math.Clamp(innerR * (counter ? 0.6f : 0.5f), counter ? 22f : 20f, counter ? 54f : 44f) * scale;
            var dim = ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize());
            var mid = new Vector2(center.X, center.Y - innerR * (1.35f + rise));
            DrawRewardText(drawList, mid - dim * 0.5f, size, dim, text, counter ? Gold : GuardColor, alpha);
        }
    }

    // The gold streak from the ring's edge to the countered enemy's chest, and the burst there when it arrives.
    private void DrawCounterStreak(ImDrawListPtr drawList, Vector2 center, float innerR, float t)
    {
        if (rewardTarget is not { } world || !gameGui.WorldToScreen(world, out var enemy))
            return;
        var toEnemy = enemy - center;
        var distance = toEnemy.Length();
        if (distance <= innerR * 1.05f)
            return;
        var dir = toEnemy / distance;
        var start = center + dir * innerR;

        if (ParryRewardLayout.Streak(t) is { } streak && streak.Alpha > 0.01f)
            DrawStrokeLine(drawList, start, Vector2.Lerp(start, enemy, streak.Head), Gold, streak.Alpha, streak.Stroke);

        if (ParryRewardLayout.Burst(t) is { } burst)
        {
            var size = MathF.Max(26f, innerR * 0.7f);
            if (burst.FlashAlpha > 0.01f)
                drawList.AddCircleFilled(enemy, size * 0.6f, Col(GoldWhite, burst.FlashAlpha), Segments);
            for (var i = 0; i < ParryRewardLayout.BurstRays; i++)
            {
                var a = (i + 0.5f) * MathF.Tau / ParryRewardLayout.BurstRays;
                var ray = new Vector2(MathF.Cos(a), MathF.Sin(a));
                DrawStrokeLine(drawList, enemy + ray * size * burst.RayInner, enemy + ray * size * burst.RayOuter, Gold, burst.RayAlpha, 2.5f);
            }
        }
    }

    // A thin glowing gold border round the main viewport, brighter and wider for a bigger counter.
    private static void DrawEdgeFlash(ImDrawListPtr drawList, float t, float multiplier)
    {
        var (alpha, width) = ParryRewardLayout.EdgeFlash(t, multiplier);
        if (alpha <= 0.01f || width <= 0f)
            return;
        var viewport = ImGui.GetMainViewport();
        const int bands = 4;
        var band = width / bands;
        for (var i = 0; i < bands; i++)
        {
            // Brightest at the edge, fading inward.
            var inset = band * (i + 0.5f);
            var min = viewport.Pos + new Vector2(inset, inset);
            var max = viewport.Pos + viewport.Size - new Vector2(inset, inset);
            drawList.AddRect(min, max, Col(Gold, alpha * (1f - i / (float)bands)), 0f, ImDrawFlags.None, band + 0.5f);
        }
    }

    // A ring of an exact pixel stroke over the dark outline the other rings use.
    private static void DrawStrokeRing(ImDrawListPtr drawList, Vector2 center, float radius, Vector3 color, float alpha, float stroke)
    {
        if (radius <= 1f || alpha <= 0.01f)
            return;
        drawList.AddCircle(center, radius, Col(Vector3.Zero, ParryRingLayout.OutlineOpacity(alpha)), Segments, ParryRingLayout.OutlineStroke(stroke));
        drawList.AddCircle(center, radius, Col(color, alpha), Segments, stroke);
    }

    // A line over the same dark outline.
    private static void DrawStrokeLine(ImDrawListPtr drawList, Vector2 a, Vector2 b, Vector3 color, float alpha, float stroke)
    {
        if (alpha <= 0.01f || Vector2.DistanceSquared(a, b) < 1f)
            return;
        drawList.AddLine(a, b, Col(Vector3.Zero, ParryRingLayout.OutlineOpacity(alpha)), ParryRingLayout.OutlineStroke(stroke));
        drawList.AddLine(a, b, Col(color, alpha), stroke);
    }

    private const float RewardTextSlant = 0.2f; // sideways lean per unit of height (the font has no italic face)

    // Bold slanted text with a dark outline all round (like the player's damage numbers). Bold: the fill is
    // drawn twice a pixel apart (the font has no bold face).
    private static void DrawRewardText(ImDrawListPtr drawList, Vector2 pos, float size, Vector2 dim, string text, Vector3 color, float alpha)
    {
        var font = ImGui.GetFont();
        var outline = Col(Vector3.Zero, 0.85f * alpha);
        var thick = MathF.Max(2f, size * 0.07f);
        for (var k = 0; k < 8; k++)
        {
            var a = k * MathF.PI / 4f;
            AddSlantedText(drawList, font, size, pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * thick, dim.Y, outline, text);
        }
        var fill = Col(color, alpha);
        AddSlantedText(drawList, font, size, pos, dim.Y, fill, text);
        AddSlantedText(drawList, font, size, pos + new Vector2(1f, 0f), dim.Y, fill, text);
    }

    private static unsafe void AddSlantedText(ImDrawListPtr drawList, ImFontPtr font, float size, Vector2 pos, float height, uint color, string text)
    {
        var first = drawList.VtxBuffer.Size;
        drawList.AddText(font, size, pos, color, text);
        var count = drawList.VtxBuffer.Size - first;
        if (count <= 0)
            return;
        var vertices = drawList.VtxBuffer.Data + first;
        var bottom = pos.Y + height;
        var lean = height * RewardTextSlant * 0.5f; // keep the word centred
        for (var i = 0; i < count; i++)
        {
            ref var v = ref vertices[i];
            v.Pos = new Vector2(v.Pos.X + (bottom - v.Pos.Y) * RewardTextSlant - lean, v.Pos.Y);
        }
    }

    private bool TryResolveAnchor(Vector3 playerPos, out Vector2 center, out float pixelsPerYalm)
    {
        var viewport = ImGui.GetMainViewport();
        var fallbackCenter = viewport.Pos + new Vector2(viewport.Size.X * 0.5f, viewport.Size.Y * 0.58f);

        Span<float> heights = stackalloc float[]
        {
            config.OsuAnchorHeight,
            1.6f,
            1.1f,
            0.6f,
            0.15f,
        };

        foreach (var height in heights)
            if (TryProjectAnchor(playerPos + new Vector3(0f, height, 0f), out center, out pixelsPerYalm))
                return true;

        center = fallbackCenter;
        pixelsPerYalm = FallbackPixelsPerYalm;
        return true;
    }

    private bool TryProjectAnchor(Vector3 anchorWorld, out Vector2 center, out float pixelsPerYalm)
    {
        if (!gameGui.WorldToScreen(anchorWorld, out center))
        {
            pixelsPerYalm = FallbackPixelsPerYalm;
            return false;
        }

        if (gameGui.WorldToScreen(anchorWorld + new Vector3(0f, 0.5f, 0f), out var refUp))
            pixelsPerYalm = MathF.Max(1f, Vector2.Distance(center, refUp) / 0.5f);
        else if (gameGui.WorldToScreen(anchorWorld - new Vector3(0f, 0.5f, 0f), out var refDown))
            pixelsPerYalm = MathF.Max(1f, Vector2.Distance(center, refDown) / 0.5f);
        else
            pixelsPerYalm = FallbackPixelsPerYalm;

        return true;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    private static uint Col(Vector3 rgb, float a)
        => ImGui.ColorConvertFloat4ToU32(new Vector4(rgb.X, rgb.Y, rgb.Z, Math.Clamp(a, 0f, 1f)));
}
