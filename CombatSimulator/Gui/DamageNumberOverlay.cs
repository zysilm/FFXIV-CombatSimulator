// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using CombatSimulator.Camera;
using CombatSimulator.Simulation;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace CombatSimulator.Gui;

/// <summary>
/// Damage numbers: every landed hit rises above the head of whoever took it and fades. White on
/// enemies, red on the player's side; a critical hit is larger and gold. A hit on the player, or by
/// the player, is much larger than the rest of the battle's, so the player's own fight reads at a
/// glance in a crowd. Drawn by the plugin itself, since the game's own flytext does not show for
/// client-side actors. A hit that carries a word (<see cref="DamageResult.Label"/>: a counter) has it over the
/// number, slanted, as wide as the number and a third of its height, one unit with it. A camera close enough to
/// put the float point out of the frame (the duel camera) slides the number back onto the screen near its actor,
/// and sizes are capped against the screen (<see cref="DamageNumberLayout"/>).
/// </summary>
public sealed unsafe class DamageNumberOverlay
{
    private const float LifeSeconds = 1.1f;
    private const float RiseMeters = 0.7f;
    private const int MaxNumbers = 160;
    // Text size against the font: the battle's hits, and the player's own (struck or striking).
    private const float BattleScale = 1.6f;
    private const float BattleCriticalScale = 2.1f;
    private const float OwnScale = 5.2f;
    private const float OwnCriticalScale = 6.6f;

    private static readonly Vector4 OnEnemy = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 OnFriend = new(1f, 0.35f, 0.3f, 1f);
    private static readonly Vector4 Critical = new(1f, 0.8f, 0.25f, 1f);
    // The player's own: what the player lands in orange-gold, what lands on the player in bright red
    // with a minus; both with a heavy outline, rising straight up without drifting.
    private static readonly Vector4 OwnDealt = new(1f, 0.62f, 0.1f, 1f);
    private static readonly Vector4 OwnDealtCritical = new(1f, 0.9f, 0.2f, 1f);
    private static readonly Vector4 OwnTaken = new(1f, 0.15f, 0.12f, 1f);
    // What lands on the player shows at the chest, apart from what the player lands on others.
    private const float ChestDrop = 0.75f;

    private readonly IGameGui gameGui;
    private readonly IDamageNumberSettings config;
    private readonly Func<SimulatedEntityState, nint> resolveAddress;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<Number> numbers = new();
    private readonly Random random = new();

    private sealed class Number
    {
        public nint Address;
        public Vector3 Anchor;      // where it started, used once the actor is gone
        public float Born;
        public float Drift;         // sideways spread, so a flurry of hits does not stack into one
        public string Text = string.Empty;
        public Vector4 Color;
        public float Scale;
        public bool Own;
        public float Lower;         // metres below the head it starts (the player's chest)
        public string? Label;       // a word over the number (a counter), or null
    }

    public DamageNumberOverlay(IGameGui gameGui, IDamageNumberSettings config, Func<SimulatedEntityState, nint> resolveAddress)
    {
        this.gameGui = gameGui;
        this.config = config;
        this.resolveAddress = resolveAddress;
    }

    /// <summary>A hit landed on this target (struck by <paramref name="source"/>, when known).</summary>
    public void Add(SimulatedEntityState target, DamageResult hit, SimulatedEntityState? source)
    {
        if (!config.ShowDamageNumbers || hit.Damage <= 0)
            return;

        var address = resolveAddress(target);
        if (address == nint.Zero || !TryHead(address, out var head))
            return;

        var friend = target.IsPlayer || target.IsCompanion;
        var taken = target.IsPlayer;
        var dealt = !taken && source?.IsPlayer == true;
        var own = taken || dealt;
        if (numbers.Count >= MaxNumbers)
            numbers.RemoveAt(0);
        numbers.Add(new Number
        {
            Address = address,
            Anchor = head,
            Born = (float)clock.Elapsed.TotalSeconds,
            Drift = own ? 0f : (float)(random.NextDouble() * 2 - 1),
            Text = (taken ? "-" : "") + (hit.IsDirectHit ? $"{hit.Damage}!" : $"{hit.Damage}"),
            Color = taken ? OwnTaken
                : dealt ? hit.IsCritical ? OwnDealtCritical : OwnDealt
                : hit.IsCritical ? Critical : friend ? OnFriend : OnEnemy,
            Own = own,
            Lower = taken ? ChestDrop : 0f,
            Label = string.IsNullOrEmpty(hit.Label) ? null : hit.Label,
            Scale = own
                ? hit.IsCritical ? OwnCriticalScale : OwnScale
                : hit.IsCritical ? BattleCriticalScale : BattleScale,
        });
    }

    public void Clear() => numbers.Clear();

    public void Draw()
    {
        if (numbers.Count == 0)
            return;

        var now = (float)clock.Elapsed.TotalSeconds;
        var drawList = ImGui.GetBackgroundDrawList();
        var font = ImGui.GetFont();
        var fontSize = ImGui.GetFontSize();
        var shadow = new Vector4(0f, 0f, 0f, 0.8f);
        var viewport = ImGui.GetMainViewport();
        var camera = GameCameraView.TryRead(out var view) ? view.Position : (Vector3?)null;

        for (var i = numbers.Count - 1; i >= 0; i--)
        {
            var n = numbers[i];
            var age = now - n.Born;
            if (age >= LifeSeconds)
            {
                numbers.RemoveAt(i);
                continue;
            }

            var t = age / LifeSeconds;
            var rise = 1f - (1f - t) * (1f - t);
            // The actor may have moved (or fallen): follow it while it is there.
            var head = TryHead(n.Address, out var live) ? live : n.Anchor;
            var world = head + new Vector3(0f, RiseMeters * rise - n.Lower, 0f);

            // Pop in, hold, fade out. A principal number shrinks a little when the camera is right on it, and no
            // number grows past a share of the screen (DamageNumberLayout).
            var pop = t < 0.12f ? 1f + 0.35f * (1f - t / 0.12f) : 1f;
            var alpha = t < 0.7f ? 1f : 1f - (t - 0.7f) / 0.3f;
            var distance = camera is { } eye ? Vector3.Distance(eye, world) : float.PositiveInfinity;
            var size = DamageNumberLayout.FontSize(fontSize * n.Scale * pop, n.Own, distance, viewport.Size.Y);
            var extent = ImGui.CalcTextSize(n.Text) * (size / fontSize);
            var labelHeight = n.Label != null ? MathF.Max(8f, size * LabelHeightShare) - size * LabelOverlap : 0f;

            // Kept on screen when a close camera puts the float point above the frame or behind the camera.
            var number = Project(world);
            var body = Project(head - new Vector3(0f, BodyBelowHead, 0f));
            if (!DamageNumberLayout.Place(number, body, extent, labelHeight, n.Drift, rise, viewport.Pos, viewport.Size, out var pos))
                continue;

            var shadowColor = ImGui.ColorConvertFloat4ToU32(shadow with { W = shadow.W * alpha });
            var color = ImGui.ColorConvertFloat4ToU32(n.Color with { W = alpha });
            if (n.Label != null)
                DrawLabel(drawList, font, n.Label, pos, extent.X, size, n.Own, color, shadowColor);
            if (n.Own)
            {
                // A heavy outline all round, so the player's own numbers read over anything.
                var thick = MathF.Max(2f, size * 0.06f);
                for (var k = 0; k < 8; k++)
                {
                    var a = k * MathF.PI / 4f;
                    drawList.AddText(font, size, pos + new Vector2(MathF.Cos(a), MathF.Sin(a)) * thick, shadowColor, n.Text);
                }
            }
            else
                drawList.AddText(font, size, pos + new Vector2(2f, 2f), shadowColor, n.Text);
            drawList.AddText(font, size, pos, color, n.Text);
        }
    }

    // The word over a number: a third of the number's height, exactly the number's width, slanted.
    private const float LabelHeightShare = 1f / 3f;
    private const float LabelSlant = 0.22f;      // sideways lean per unit of height (the font has no italic face)
    private const float LabelOverlap = 0.12f;    // of the number's line height the word sits down into (the line's empty top)

    /// <summary>
    /// The word of a labelled number, drawn with the number's own colour, outline and fade, moving with it.
    /// <paramref name="numberPos"/> is the number's top-left, <paramref name="numberWidth"/> its width,
    /// <paramref name="numberSize"/> its font size.
    /// </summary>
    private static void DrawLabel(ImDrawListPtr drawList, ImFontPtr font, string label, Vector2 numberPos,
        float numberWidth, float numberSize, bool heavyOutline, uint color, uint shadowColor)
    {
        var size = MathF.Max(8f, numberSize * LabelHeightShare);
        var natural = ImGui.CalcTextSize(label) * (size / ImGui.GetFontSize());
        if (natural.X < 1f || numberWidth < 1f)
            return;
        var pos = new Vector2(MathF.Round(numberPos.X), MathF.Round(numberPos.Y - natural.Y + numberSize * LabelOverlap));

        if (heavyOutline)
        {
            var thick = MathF.Max(1f, size * 0.06f);
            for (var k = 0; k < 8; k++)
            {
                var a = k * MathF.PI / 4f;
                AddFittedText(drawList, font, size, pos, new Vector2(MathF.Cos(a), MathF.Sin(a)) * thick, shadowColor, label, natural, numberWidth);
            }
        }
        else
            AddFittedText(drawList, font, size, pos, new Vector2(1f, 1f), shadowColor, label, natural, numberWidth);
        AddFittedText(drawList, font, size, pos, Vector2.Zero, color, label, natural, numberWidth);
    }

    /// <summary>
    /// Text fitted to a width and slanted. The glyphs are laid out by ImGui at their own shape (so they stay as
    /// sharp as any text of that size), then their quads are moved: spread evenly when the text is narrower than
    /// the width, squeezed when it is wider, and sheared for the slant.
    /// </summary>
    private static void AddFittedText(ImDrawListPtr drawList, ImFontPtr font, float size, Vector2 pos, Vector2 offset,
        uint color, string text, Vector2 natural, float width)
    {
        var first = drawList.VtxBuffer.Size;
        drawList.AddText(font, size, pos, color, text);
        var count = drawList.VtxBuffer.Size - first;
        if (count <= 0)
            return;

        var vertices = drawList.VtxBuffer.Data + first;
        // Four vertices a glyph, in reading order, when none was clipped away at the screen's edge.
        var glyphs = count / 4;
        var spread = width > natural.X && glyphs > 1 && glyphs * 4 == count && glyphs == text.Length;
        var gap = spread ? (width - natural.X) / (glyphs - 1) : 0f;
        var squeeze = spread ? 1f : width / natural.X;
        var bottom = pos.Y + natural.Y;
        // The slant pushes the top to the right: start half of that to the left, so the word stays centred.
        var lean = natural.Y * LabelSlant * 0.5f;
        for (var i = 0; i < count; i++)
        {
            ref var v = ref vertices[i];
            var x = pos.X + (v.Pos.X - pos.X) * squeeze + MathF.Round(i / 4 * gap);
            v.Pos = new Vector2(x + (bottom - v.Pos.Y) * LabelSlant - lean + offset.X, v.Pos.Y + offset.Y);
        }
    }

    // The actor's upper body under its anchor (0.3 m over the head's top): where a number goes when its own point
    // is behind the camera, and what must be in the frame for it to be drawn at all.
    private const float BodyBelowHead = 0.8f;

    private DamageNumberLayout.Projected Project(Vector3 world)
    {
        // The two-out overload fills the position off screen too; false only behind the camera.
        var inFront = gameGui.WorldToScreen(world, out var screen, out var inView);
        return new DamageNumberLayout.Projected(screen, inFront, inView);
    }

    private static bool TryHead(nint address, out Vector3 head)
    {
        head = default;
        if (address == nint.Zero)
            return false;
        var obj = (GameObject*)address;
        if (obj->DrawObject == null)
            return false;
        head = new Vector3(obj->Position.X, obj->Position.Y + MathF.Max(1.2f, obj->Height) + 0.3f, obj->Position.Z);
        return true;
    }
}
