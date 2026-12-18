// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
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
/// briefly show the outcome: a cyan burst for a perfect guard, a red collapse on a hit,
/// a quiet fade on a dodge. Screen-space (the rings keep a clean circular shape regardless
/// of camera angle), but anchored to a world point so they track the character and scale
/// with distance. Action Mode only; nothing draws in normal mode (no telegraphs exist).
/// </summary>
public sealed class OsuParryOverlay
{
    private const int Segments = 64;
    private const float RecoveryDuration = 0.3f; // mirrors TelegraphSystem recovery
    private const float GuardConfirmDuration = 0.055f;
    private const float FallbackPixelsPerYalm = 180f;

    // Colour language: calm at rest → warm as it approaches → gold-white flash at the
    // window → red on a hit → cyan on a perfect guard.
    private static readonly Vector3 RestColor = new(0.60f, 0.85f, 1.00f);
    private static readonly Vector3 ApproachColor = new(1.00f, 0.78f, 0.30f);
    private static readonly Vector3 WindowColor = new(1.00f, 0.96f, 0.78f);
    private static readonly Vector3 HitColor = new(1.00f, 0.27f, 0.20f);
    private static readonly Vector3 GuardColor = new(0.55f, 1.00f, 0.92f);

    private readonly TelegraphSystem telegraphs;
    private readonly IGameGui gameGui;
    private readonly IActionOverlaySettings config;
    private readonly PlayerGuardController guard;

    // Chain-guard display state.
    private int lastChainCount;
    private float absorbPop;     // 1→0 burst on each absorb
    private float countFade;     // keeps the count visible briefly after the chain ends

    public OsuParryOverlay(TelegraphSystem telegraphs, IGameGui gameGui, IActionOverlaySettings config, PlayerGuardController guard)
    {
        this.telegraphs = telegraphs;
        this.gameGui = gameGui;
        this.config = config;
        this.guard = guard;
    }

    public void Draw()
    {
        if (!config.OsuCircleEnabled)
            return;

        var list = telegraphs.Active;
        // Keep drawing while guarding (chain window open) or while the count lingers, even with no
        // active telegraph — the guard-active ring/count must show between/without incoming attacks.
        if (list.Count == 0 && !guard.IsGuardActive && countFade <= 0f)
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
            foreach (var t in list)
                if (IsShown(t))
                    outermost = MathF.Max(outermost, OutermostRadius(t, innerR, outerStart));
            if (outermost > 0f)
            {
                var (r, g, b, a) = ParryRingLayout.BackingColor;
                drawList.AddCircleFilled(center, ParryRingLayout.BackingRadius(outermost),
                    ImGui.ColorConvertFloat4ToU32(new Vector4(r, g, b, a)), Segments);
            }
        }

        // Every attack that threatens the player: aimed at them, or with the player standing in its area.
        foreach (var t in list)
        {
            if (!IsShown(t))
                continue;

            if (!t.Resolved)
                DrawApproach(drawList, center, innerR, outerStart, t, time);
            else
                DrawResolved(drawList, center, innerR, t);
        }

        DrawChainGuard(drawList, center, innerR, time);
    }

    /// <summary>
    /// Whether the telegraph draws a ring on the player: while pending, when it threatens the player
    /// (<see cref="ActiveTelegraph.PlayerThreatened"/>, live); once resolved, its outcome for the player while that
    /// still shows (<see cref="ActiveTelegraph.PlayerOutcome"/>).
    /// </summary>
    private static bool IsShown(ActiveTelegraph t)
    {
        if (!t.IsApproachActive)
            return false;
        if (!t.Resolved)
            return t.PlayerThreatened;
        return t.PlayerOutcome switch
        {
            TelegraphOutcome.Pending => false,
            TelegraphOutcome.Guarded => RecoveryDuration - t.RecoveryRemaining <= GuardConfirmDuration,
            _ => t.RecoveryRemaining > 0f,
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

    private void DrawApproach(ImDrawListPtr drawList, Vector2 center, float innerR, float outerStart, ActiveTelegraph t, float time)
    {
        var progress = t.Progress;
        var pulse = 1f + 0.10f * MathF.Sin(time * 18f); // subtle "press now" pulse

        if (t.InGrace)
        {
            // Late-tolerance grace: rings are aligned and still pressable. Keep the gold flash and
            // let the outer ring overshoot inward toward the centre as the grace runs out.
            var graceFrac = t.GraceTotal > 0f ? Math.Clamp(t.GraceRemaining / t.GraceTotal, 0f, 1f) : 0f;
            var overshoot = innerR * (0.35f + 0.65f * graceFrac);
            DrawRingGlow(drawList, center, innerR * pulse, WindowColor, 0.95f, 2.4f);
            DrawRingGlow(drawList, center, overshoot, WindowColor, 0.9f, 2.6f);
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

        DrawRingGlow(drawList, center, innerR * pop, innerColor, innerAlpha, 2.2f);

        if (inWindow)
            DrawRingGlow(drawList, center, MathF.Max(outerR, innerR), WindowColor, 0.95f, 2.6f);
        else
            DrawRingGlow(drawList, center, outerR, approach, outerAlpha, 2.6f);
    }

    private void DrawResolved(ImDrawListPtr drawList, Vector2 center, float innerR, ActiveTelegraph t)
    {
        var fade = Math.Clamp(t.RecoveryRemaining / RecoveryDuration, 0f, 1f); // 1→0
        var k = 1f - fade; // 0→1 over the recovery

        switch (t.PlayerOutcome)
        {
            case TelegraphOutcome.Guarded:
                // Hit-confirm ticks only: no full ring, no outer-ring jump, no lingering shape
                // that can be mistaken for another incoming telegraph.
                var elapsed = RecoveryDuration - t.RecoveryRemaining;
                if (elapsed <= GuardConfirmDuration)
                {
                    var flash = 1f - Math.Clamp(elapsed / GuardConfirmDuration, 0f, 1f);
                    DrawGuardConfirmTicks(drawList, center, innerR, flash);
                }
                break;

            case TelegraphOutcome.Hit:
                // Red flash that collapses inward.
                var hitR = innerR * (1f - 0.4f * k);
                DrawRingGlow(drawList, center, hitR, HitColor, fade, 3.0f);
                break;

            default:
                // Dodge / no-op: quiet fade of the target ring.
                DrawRingGlow(drawList, center, innerR, RestColor, fade * 0.5f, 1.8f);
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

    private static void DrawGuardConfirmTicks(ImDrawListPtr drawList, Vector2 center, float radius, float alpha)
    {
        if (radius <= 1f || alpha <= 0.01f)
            return;

        const float arcLen = 0.34f;
        var tickRadius = radius;
        var tickAlpha = MathF.Min(1f, alpha * 1.25f);
        var glowAlpha = alpha * 0.22f;
        var stroke = ParryRingLayout.Stroke(2.8f);
        for (var i = 0; i < 4; i++)
        {
            var mid = i * MathF.PI * 0.5f;
            DrawArc(drawList, center, tickRadius, mid - arcLen, mid + arcLen, GuardColor, glowAlpha, stroke + ParryRingLayout.GlowExtraPx);
            DrawArc(drawList, center, tickRadius, mid - arcLen, mid + arcLen, Vector3.Zero,
                ParryRingLayout.OutlineOpacity(tickAlpha), ParryRingLayout.OutlineStroke(stroke));
            DrawArc(drawList, center, tickRadius, mid - arcLen, mid + arcLen, WindowColor, tickAlpha, stroke);
        }
    }

    private static void DrawArc(
        ImDrawListPtr drawList,
        Vector2 center,
        float radius,
        float a0,
        float a1,
        Vector3 color,
        float alpha,
        float thickness)
    {
        if (alpha <= 0.01f || radius <= 1f)
            return;

        const int steps = 8;
        Span<Vector2> pts = stackalloc Vector2[steps + 1];
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            var a = Lerp(a0, a1, t);
            pts[i] = center + new Vector2(MathF.Cos(a), MathF.Sin(a)) * radius;
        }

        unsafe
        {
            fixed (Vector2* ptr = pts)
                drawList.AddPolyline(ref ptr[0], pts.Length, Col(color, alpha), ImDrawFlags.None, thickness);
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
