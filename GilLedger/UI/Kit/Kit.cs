using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

using static GilLedger.UI.Theme;

namespace GilLedger.UI;

/// <summary>The four buttons of the design system.</summary>
public enum Btn
{
    /// <summary>The one blue pill on a screen, dark words on it: what goes ahead.</summary>
    Primary,

    /// <summary>An outline with the strong edge: everything else you press.</summary>
    Glass,

    /// <summary>Words only, a faint fill when pointed at.</summary>
    Quiet,

    /// <summary>A danger outline: Stop.</summary>
    Danger,

    /// <summary>A toggle that's on: the blue wash and edge.</summary>
    Picked,

    /// <summary>The ink pill: near white, dark words (a second thing that goes ahead, beside the blue one).</summary>
    Ink,
}

/// <summary>Control heights, as the site's: 30 compact, 36 default, 44 for the one big call.</summary>
public enum BtnSize
{
    Tiny,
    Sm,
    Md,
    Lg,
}

/// <summary>The colour of a status pill.</summary>
public enum Tone
{
    /// <summary>Green: done, sent.</summary>
    Success,

    /// <summary>Blue, its dot breathing: a run under way.</summary>
    Live,

    /// <summary>Blue, quieter: paused, or waiting for you or a timed node.</summary>
    Waiting,

    /// <summary>Grey: nothing going on.</summary>
    Neutral,

    /// <summary>Red: something's wrong.</summary>
    Danger,
}

/// <summary>
/// The site's controls, as Koko's plugins draw them, with ImGui's draw lists: pill buttons
/// (the blue one goes ahead, the rest outlined), round icon buttons, switches, segmented pills,
/// status pills, cards with 1px edges, the dashed "add" outline, the progress bar, tick boxes,
/// steppers, fields. Each takes the screen position to draw at (layout is the views'), hit-tests with
/// an invisible ImGui button (so keyboard navigation works), and shows hover (edges lighten), press,
/// focus (a 2px white ring, 2px out) and disabled (50% for buttons, 40% for small controls). Made
/// from Decorium's plugin kit (by way of Raid Planner's), in Gil Ledger's blue.
/// </summary>
public static partial class Kit
{
    /// <summary>While a dialog is open, everything under it is drawn but can't be pointed at or pressed.</summary>
    public static bool Blocked { get; set; }

    // ---------------------------------------------------------------------------------------------
    // Layout: a stack of boxes (left edge and width) the views lay rows into, top to bottom.

    private static readonly Stack<(float Left, float Width)> Boxes = new();

    public static void PushBox(float left, float width) => Boxes.Push((left, MathF.Max(0, width)));

    /// <summary>At the start of each frame: nothing left over from a frame whose drawing threw part way.</summary>
    public static void ResetFrame()
    {
        Boxes.Clear();
        Panels.Clear();
        Panes.Clear();
        ScrollCards.Clear();
        ColumnSets.Clear();
        // A control that threw while drawn disabled left the whole window faded (1.0.0).
        Palette.Opacity = 1f;
    }

    public static void PopBox() => Boxes.Pop();

    public static float Left => Boxes.Count > 0 ? Boxes.Peek().Left : ImGui.GetCursorScreenPos().X;

    public static float Width => Boxes.Count > 0 ? Boxes.Peek().Width : ImGui.GetContentRegionAvail().X;

    public static float Right => Left + Width;

    /// <summary>Where the next row starts: the box's left edge, at the cursor's height.</summary>
    public static Vector2 At => new(Left, ImGui.GetCursorScreenPos().Y);

    /// <summary>Takes up a row's space, so the next row goes under it.</summary>
    public static void Reserve(Vector2 start, float width, float height)
    {
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(MathF.Max(width, 1), MathF.Max(height, 0)));
    }

    /// <summary>A vertical gap of CSS pixels.</summary>
    public static void Gap(float px)
    {
        var at = At;
        Reserve(at, 1, S(px));
    }

    public static ImDrawListPtr Dl => ImGui.GetWindowDrawList();

    // ---------------------------------------------------------------------------------------------
    // Hit testing.

    /// <summary>An invisible button over a rectangle: (clicked, hovered, held). Disabled and blocked areas never react.</summary>
    public static (bool Clicked, bool Hovered, bool Held) Hit(string id, Vector2 pos, Vector2 size, bool disabled = false)
    {
        var keep = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(pos);
        var clicked = ImGui.InvisibleButton(id, Vector2.Max(size, new Vector2(1)));
        var live = !disabled && !Blocked;
        var hovered = live && ImGui.IsItemHovered();
        var held = live && ImGui.IsItemActive();
        if (hovered) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.SetCursorScreenPos(keep);
        return (clicked && live, hovered, held);
    }

    /// <summary>The focus ring (white, 2px out, as the site's), when the keyboard is driving and the last item has focus.</summary>
    public static void FocusRing(Vector2 min, Vector2 max, float radius)
    {
        if (Blocked || !ImGui.IsItemFocused() || !ImGui.GetIO().NavVisible) return;
        var o = S(2);
        Dl.AddRect(min - new Vector2(o + S(1)), max + new Vector2(o + S(1)), Palette.U32(Palette.Ink), radius + o + S(1), ImDrawFlags.None, S(2));
    }

    // ---------------------------------------------------------------------------------------------
    // Buttons.

    private static (float Height, float Pad, int Px) Spec(BtnSize size) => size switch
    {
        BtnSize.Tiny => (30, 12, 13),
        BtnSize.Sm => (30, 12, 13),
        BtnSize.Lg => (44, 22, 14),
        _ => (36, 16, 13),
    };

    private static Face FaceOf(Btn style) => Face.SansMedium;

    public static float ButtonHeight(BtnSize size) => S(Spec(size).Height);

    public static float ButtonWidth(string label, BtnSize size = BtnSize.Md, Icon? icon = null, Btn style = Btn.Glass)
    {
        var (h, pad, px) = Spec(size);
        if (label.Length == 0) return S(h);
        var text = Txt.Measure(label, FaceOf(style), px).X;
        return S(pad) * 2 + text + (icon != null ? S(16 + 8) : 0);
    }

    /// <summary>A pill button. Width 0 fits its words; an empty label makes it a round icon button.</summary>
    public static bool Button(string id, Vector2 pos, string label, Btn style = Btn.Glass, BtnSize size = BtnSize.Md, Icon? icon = null,
        float width = 0, bool disabled = false, string? tip = null, float height = 0)
    {
        var (hCss, padCss, px) = Spec(size);
        var h = height > 0 ? height : S(hCss);
        var w = width > 0 ? width : label.Length == 0 ? h : ButtonWidth(label, size, icon, style);
        var (clicked, hovered, held) = Hit(id, pos, new Vector2(w, h), disabled);
        if (tip != null && !Blocked && ImGui.IsMouseHoveringRect(pos, pos + new Vector2(w, h)) && ImGui.IsWindowHovered()) Tooltip(tip);

        var old = Palette.Opacity;
        if (disabled) Palette.Opacity = old * 0.5f;
        Vector4 fill, edge, ink;
        var iconInk = (Vector4?)null;
        switch (style)
        {
            case Btn.Primary:
                fill = held ? Palette.BlueDeep : hovered ? Palette.BlueHover : Palette.Blue;
                edge = fill;
                ink = Palette.OnBlue;
                break;
            case Btn.Ink:
                fill = held ? Palette.Soft : hovered ? Palette.White : Palette.Ink;
                edge = fill;
                ink = Palette.Ground;
                break;
            case Btn.Quiet:
                fill = held ? Palette.LinePicked : hovered ? Palette.LineFaint : Vector4.Zero;
                edge = Vector4.Zero;
                ink = hovered ? Palette.Ink : Palette.Light;
                break;
            case Btn.Danger:
                fill = held ? Palette.DangerWash : Vector4.Zero;
                edge = hovered ? Palette.Danger : Palette.DangerEdge;
                ink = Palette.Danger;
                break;
            case Btn.Picked:
                fill = Palette.BlueWash;
                edge = hovered ? Palette.Blue : Palette.BlueEdge;
                ink = Palette.BlueSoft;
                iconInk = Palette.Blue;
                break;
            default:
                fill = hovered ? Palette.LineFaint : Palette.ButtonFill;
                edge = hovered ? Palette.LineHover : Palette.LineStrong;
                ink = Palette.Ink;
                break;
        }
        var dl = Dl;
        var max = pos + new Vector2(w, h);
        var r = h / 2;
        if (fill.W > 0) dl.AddRectFilled(pos, max, Palette.U32(fill), r);
        if (style == Btn.Glass && held) dl.AddRectFilled(pos, max, Palette.U32(Palette.LinePicked), r);
        if (edge.W > 0) dl.AddRect(pos + new Vector2(0.5f), max - new Vector2(0.5f), Palette.U32(edge), r, ImDrawFlags.None, 1f);

        var face = FaceOf(style);
        var iconPx = S(h >= S(40) ? 18 : 16);
        // A label wider than a button of a set width is cut to fit (1.0.0: it ran past the pill and the window).
        if (width > 0 && label.Length > 0)
            label = Txt.Fit(label, face, px, MathF.Max(0, w - S(padCss) * 2 - (icon != null ? iconPx + S(8) : 0) + 1));
        var textW = label.Length > 0 ? Txt.Measure(label, face, px).X : 0;
        var content = (icon != null ? iconPx : 0) + (icon != null && label.Length > 0 ? S(8) : 0) + textW;
        var x = pos.X + (w - content) / 2;
        if (icon is { } ic)
        {
            Icons.Draw(dl, ic, new Vector2(x, pos.Y + (h - iconPx) / 2), iconPx, iconInk ?? ink);
            x += iconPx + (label.Length > 0 ? S(8) : 0);
        }
        if (label.Length > 0) Txt.Line(dl, new Vector2(x, pos.Y), label, face, px, ink, h / S(1));
        Palette.Opacity = old;
        FocusRing(pos, max, r);
        return clicked;
    }

    /// <summary>A round (or square-pill) button with only an icon; its words are the tooltip, as aria-label is.</summary>
    public static bool IconButton(string id, Vector2 pos, Icon icon, string tip, float size = 40, Btn style = Btn.Glass, bool disabled = false) =>
        Button(id, pos, string.Empty, style, BtnSize.Md, icon, S(size), disabled, tip, S(size));

    // ---------------------------------------------------------------------------------------------
    // Switch, segmented pill, chips, pills.

    /// <summary>The site's switch, 44×24: an outline with a grey knob, filled blue with a dark knob when on. Returns true when flipped.</summary>
    public static bool Switch(string id, Vector2 pos, bool on, bool disabled = false)
    {
        var size = new Vector2(S(44), S(24));
        var (clicked, hovered, _) = Hit(id, pos, size, disabled);
        var storage = ImGui.GetStateStorage();
        var key = ImGui.GetID(KnobId(id));
        var target = on ? 1f : 0f;
        var t = storage.GetFloat(key, target);
        // The site's 160ms.
        t = ReducedMotion ? target : MoveTowards(t, target, ImGui.GetIO().DeltaTime / 0.16f);
        storage.SetFloat(key, t);

        var old = Palette.Opacity;
        if (disabled) Palette.Opacity = old * 0.4f;
        var dl = Dl;
        var max = pos + size;
        var r = size.Y / 2;
        var e = Ease(t);
        if (e > 0) dl.AddRectFilled(pos, max, Palette.U32(Palette.WithAlpha(Palette.Blue, e)), r);
        var edge = on ? Palette.Blue : hovered ? Palette.LineHover : Palette.LineStrong;
        dl.AddRect(pos + new Vector2(0.5f), max - new Vector2(0.5f), Palette.U32(edge), r, ImDrawFlags.None, 1f);
        var knob = pos + new Vector2(S(4 + 8) + S(20) * e, size.Y / 2);
        var knobColor = Mix(Palette.Muted, Palette.OnBlue, e);
        dl.AddCircleFilled(knob, S(8), Palette.U32(knobColor), 24);
        Palette.Opacity = old;
        FocusRing(pos, max, r);
        return clicked;
    }

    private static readonly Dictionary<string, string> KnobIds = new();

    /// <summary>The id the switch keeps its knob's place under, made once per switch rather than every frame.</summary>
    private static string KnobId(string id)
    {
        if (KnobIds.TryGetValue(id, out var k)) return k;
        if (KnobIds.Count > 256) KnobIds.Clear();
        return KnobIds[id] = id + "##knob";
    }

    private static float MoveTowards(float v, float target, float step) =>
        v < target ? MathF.Min(target, v + step) : MathF.Max(target, v - step);

    /// <summary>cubic-bezier(.3,.7,.4,1), near enough.</summary>
    private static float Ease(float t) => 1 - MathF.Pow(1 - t, 3);

    private static Vector4 Mix(Vector4 a, Vector4 b, float t) => a + (b - a) * t;

    private static (Vector4 Fill, Vector4 Ink, Vector4 Dot) ToneColors(Tone tone) => tone switch
    {
        Tone.Success => (Palette.SuccessWash, Palette.Success, Palette.Success),
        Tone.Live => (Palette.BlueWash, Palette.BlueSoft, Palette.Blue),
        Tone.Waiting => (Palette.Card, Palette.BlueSoft, Palette.Blue),
        Tone.Danger => (Palette.DangerWash, Palette.Danger, Palette.Danger),
        _ => (Palette.Card, Palette.Soft, Palette.Faint),
    };

    public static float StatusPillWidth(string text) => S(12) * 2 + S(7) + S(8) + Txt.Measure(text, Face.Sans, 12).X;

    /// <summary>"Running · step 3 of 7 · 1:04:12": 28 tall, a 7px dot, 12px words, as the site's pill over its title. The live one's dot breathes.</summary>
    public static float StatusPill(Vector2 pos, string text, Tone tone, bool pulse = false, float maxWidth = 0)
    {
        var (fill, ink, dot) = ToneColors(tone);
        var full = StatusPillWidth(text);
        if (maxWidth > 0 && full > maxWidth) text = Txt.Fit(text, Face.Sans, 12, maxWidth - (full - Txt.Measure(text, Face.Sans, 12).X));
        var w = StatusPillWidth(text);
        var h = S(28);
        var dl = Dl;
        dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(fill), h / 2);
        dl.AddRect(pos + new Vector2(0.5f), pos + new Vector2(w, h) - new Vector2(0.5f), Palette.U32(tone switch
        {
            Tone.Live => Palette.BlueEdge,
            Tone.Success => Palette.SuccessEdge,
            Tone.Danger => Palette.DangerEdge,
            _ => Palette.LineStrong,
        }), h / 2, ImDrawFlags.None, 1f);
        var c = pos + new Vector2(S(12) + S(3.5f), h / 2);
        if (pulse)
        {
            var p = Pulse();
            dl.AddCircleFilled(c, S(3.5f) + S(3) * p, Palette.U32(Palette.WithAlpha(dot, 0.25f * (1 - p))), 16);
        }
        dl.AddCircleFilled(c, S(3.5f), Palette.U32(dot), 16);
        Txt.Line(dl, new Vector2(pos.X + S(12 + 7 + 8), pos.Y), text, Face.Sans, 12, ink, 28);
        return w;
    }

    /// <summary>The small outlined chip ("0 of 11 done"), 24 tall; green with a tick when it's all done.</summary>
    public static float Chip(Vector2 pos, string text, bool done = false)
    {
        var tick = done ? S(12 + 6) : 0;
        var w = S(10) * 2 + tick + Txt.Measure(text, Face.Sans, 12).X;
        var h = S(24);
        var dl = Dl;
        if (done) dl.AddRectFilled(pos, pos + new Vector2(w, h), Palette.U32(Palette.SuccessWash), h / 2);
        else dl.AddRect(pos + new Vector2(0.5f), pos + new Vector2(w, h) - new Vector2(0.5f), Palette.U32(Palette.LineStrong), h / 2, ImDrawFlags.None, 1f);
        var x = pos.X + S(10);
        if (done)
        {
            Icons.Draw(dl, Icon.Check, new Vector2(x, pos.Y + (h - S(12)) / 2), S(12), Palette.Success, 2.2f);
            x += tick;
        }
        Txt.Line(dl, new Vector2(x, pos.Y), text, Face.Sans, 12, done ? Palette.Success : Palette.Soft, 24);
        return w;
    }

    // ---------------------------------------------------------------------------------------------
    // Small things.

    /// <summary>A dye's swatch: a 10px dot in its colour with the 0.34 edge (an empty ring when undyed).</summary>
    public static void Swatch(ImDrawListPtr dl, Vector2 center, uint? rgb)
    {
        var r = S(5);
        if (rgb is { } v) dl.AddCircleFilled(center, r, Palette.U32(Palette.Hex(v)), 16);
        dl.AddCircle(center, r - 0.5f, Palette.U32(Palette.LineHover), 16, 1f);
    }

    /// <summary>A round well with an icon (the blue wash and blue, green for done).</summary>
    public static void Round(Vector2 pos, float diameter, Icon icon, float iconPx, Vector4 fill, Vector4 ink, float stroke = 1.8f)
    {
        var dl = Dl;
        var c = pos + new Vector2(diameter / 2);
        dl.AddCircleFilled(c, diameter / 2, Palette.U32(fill), 48);
        Icons.Draw(dl, icon, c - new Vector2(iconPx / 2), iconPx, ink, stroke);
    }

    /// <summary>A tick box, 18px with a 5px radius: the hover edge, blue with a dark tick when ticked.</summary>
    public static void TickBox(Vector2 pos, bool on, bool hovered)
    {
        var dl = Dl;
        var s = S(18);
        var r = S(5);
        if (on)
        {
            dl.AddRectFilled(pos, pos + new Vector2(s), Palette.U32(hovered ? Palette.BlueHover : Palette.Blue), r);
            Icons.Draw(dl, Icon.Check, pos + new Vector2(S(2)), S(14), Palette.OnBlue, 2.6f);
        }
        else
        {
            dl.AddRectFilled(pos, pos + new Vector2(s), Palette.U32(Palette.Field), r);
            dl.AddRect(pos + new Vector2(0.5f), pos + new Vector2(s) - new Vector2(0.5f), Palette.U32(hovered ? Palette.Ink : Palette.LineHover), r, ImDrawFlags.None, 1f);
        }
    }

    /// <summary>A stepper for a number in Settings: − value +, a 36px pill. Returns −1, 0 or +1.</summary>
    public static int Stepper(string id, Vector2 pos, string value, bool canDown, bool canUp)
    {
        var dl = Dl;
        var h = S(36);
        var valueW = MathF.Max(S(56), Txt.Measure(value, Face.Mono, 13).X + S(16));
        var w = h * 2 + valueW;
        dl.AddRect(pos + new Vector2(0.5f), pos + new Vector2(w, h) - new Vector2(0.5f), Palette.U32(Palette.LineStrong), h / 2, ImDrawFlags.None, 1f);
        var result = 0;
        // The two ends, without making an array or ids each frame.
        for (var end = 0; end < 2; end++)
        {
            var dir = end == 0 ? -1 : 1;
            var x = end == 0 ? pos.X : pos.X + h + valueW;
            var icon = end == 0 ? Icon.Minus : Icon.Plus;
            var can = end == 0 ? canDown : canUp;
            var p = new Vector2(x, pos.Y);
            var (clicked, hovered, held) = Hit(Ids.Of(id, dir), p, new Vector2(h), !can);
            if (clicked) result = dir;
            var old = Palette.Opacity;
            if (!can) Palette.Opacity = old * 0.4f;
            if (hovered || held) dl.AddCircleFilled(p + new Vector2(h / 2), h / 2 - S(4), Palette.U32(held ? Palette.LinePicked : Palette.LineFaint), 32);
            Icons.Draw(dl, icon, p + new Vector2((h - S(16)) / 2), S(16), hovered ? Palette.Ink : Palette.Muted);
            Palette.Opacity = old;
            FocusRing(p + new Vector2(S(4)), p + new Vector2(h - S(4)), h / 2 - S(4));
        }
        var tw = Txt.Measure(value, Face.Mono, 13).X;
        Txt.Line(dl, new Vector2(pos.X + h + (valueW - tw) / 2, pos.Y), value, Face.Mono, 13, Palette.Ink, 36);
        return result;
    }

    public static float StepperWidth(string value) => S(36) * 2 + MathF.Max(S(56), Txt.Measure(value, Face.Mono, 13).X + S(16));

    /// <summary>
    /// A field you type in, as the site's: 36 tall, radius 12, the strong edge (white while you type in
    /// it), its dark fill, an icon before the words, the hint in faint. Returns true when the text changed.
    /// </summary>
    /// <param name="flags">ImGui's own, as Password for a secret.</param>
    public static bool Field(string id, Vector2 pos, float width, ref string text, string hint, Icon? icon = null, int maxLength = 128,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.None)
    {
        var dl = Dl;
        var h = S(36);
        var r = S(Palette.RadiusMd);
        var max = pos + new Vector2(width, h);
        dl.AddRectFilled(pos, max, Palette.U32(Palette.Field), r);
        var x = pos.X + S(12);
        if (icon is { } ic)
        {
            Icons.Draw(dl, ic, new Vector2(x, pos.Y + (h - S(16)) / 2), S(16), Palette.Faint);
            x += S(16 + 10);
        }
        bool changed;
        bool active;
        using (Txt.Fonts.Push(Face.Sans, 13))
        {
            var fh = ImGui.GetFontSize();
            ImGui.PushStyleColor(ImGuiCol.Text, Palette.Ink);
            ImGui.PushStyleColor(ImGuiCol.TextDisabled, Palette.Faint);
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(0, (h - fh) / 2));
            var keep = ImGui.GetCursorScreenPos();
            ImGui.SetCursorScreenPos(new Vector2(x, pos.Y));
            ImGui.SetNextItemWidth(MathF.Max(S(20), max.X - S(14) - x));
            if (Blocked) ImGui.BeginDisabled();
            changed = ImGui.InputTextWithHint(id, hint, ref text, maxLength, flags);
            if (Blocked) ImGui.EndDisabled();
            active = ImGui.IsItemActive();
            var hovered = ImGui.IsItemHovered() && !Blocked;
            ImGui.PopStyleVar();
            ImGui.PopStyleColor(2);
            ImGui.SetCursorScreenPos(keep);
            var edge = active ? Palette.Ink : hovered ? Palette.LineHover : Palette.LineStrong;
            dl.AddRect(pos + new Vector2(0.5f), max - new Vector2(0.5f), Palette.U32(edge), r, ImDrawFlags.None, 1f);
        }
        return changed;
    }

    /// <summary>The progress bar (8px unless told): a dark track and a blue fill, both pills.</summary>
    public static void Progress(Vector2 pos, float width, float fraction, float heightCss = 8, Vector4? fill = null)
    {
        var dl = Dl;
        var h = S(heightCss);
        dl.AddRectFilled(pos, pos + new Vector2(width, h), Palette.U32(Palette.Track), h / 2);
        fraction = float.IsNaN(fraction) ? 0 : Math.Clamp(fraction, 0, 1);
        if (fraction > 0) dl.AddRectFilled(pos, pos + new Vector2(MathF.Max(h, width * fraction), h), Palette.U32(fill ?? Palette.Blue), h / 2);
    }

    /// <summary>
    /// An eyebrow over a title, as the site has them ("Step 3 of 7", "The run in hand"): 12px words in
    /// grey (or a colour), cut with "…" to fit. Returns its height.
    /// </summary>
    public static float Eyebrow(Vector2 pos, string text, Vector4? color = null, float maxWidth = 0)
    {
        var shown = maxWidth > 0 ? Txt.Fit(text, Face.SansMedium, 12, maxWidth) : text;
        Txt.Draw(Dl, pos, shown, Face.SansMedium, 12, color ?? Palette.Muted);
        return Txt.Natural(Face.SansMedium, 12);
    }

    /// <summary>A row divider: the faint line.</summary>
    public static void Divider(float x0, float x1, float y) => Dl.AddLine(new Vector2(x0, y + 0.5f), new Vector2(x1, y + 0.5f), Palette.U32(Palette.LineFaint), 1f);

    // ---------------------------------------------------------------------------------------------
    // Panels: the content is laid first, the glass is drawn behind it at the height it had last frame.

    private static readonly Dictionary<uint, float> Heights = new();
    private static readonly Stack<(uint Id, Vector2 Start, float Width, float PadBottom, Vector4 Edge, float Radius)> Panels = new();

    /// <summary>
    /// A panel, as the site's cards (its near-black fill, the 1px line edge, radius 16). Lay its rows
    /// between this and <see cref="EndPanel"/>; padding is CSS pixels (top, right, bottom, left).
    /// </summary>
    public static void BeginPanel(string id, float padTop, float padX, float padBottom, Vector4? fill = null, Vector4? edge = null, float radius = Palette.RadiusLg)
    {
        var at = At;
        var w = Width;
        var key = ImGui.GetID(id);
        var r = S(radius);
        if (Heights.TryGetValue(key, out var h) && h > 0)
            Dl.AddRectFilled(at, at + new Vector2(w, h), Palette.U32(fill ?? Palette.Card), r);
        Panels.Push((key, at, w, S(padBottom), edge ?? Palette.Line, r));
        ImGui.SetCursorScreenPos(at + new Vector2(0, S(padTop)));
        ImGui.Dummy(Vector2.Zero);
        ImGui.SetCursorScreenPos(at + new Vector2(0, S(padTop)));
        PushBox(at.X + S(padX), w - S(padX) * 2);
    }

    /// <summary>The panel being laid: its top-left and width (for rows that go edge to edge).</summary>
    public static (Vector2 Start, float Width, float Radius) Panel => Panels.Count > 0 ? (Panels.Peek().Start, Panels.Peek().Width, Panels.Peek().Radius) : (At, Width, 0);

    public static void EndPanel()
    {
        PopBox();
        var (key, start, w, padBottom, edge, r) = Panels.Pop();
        var bottom = ImGui.GetCursorScreenPos().Y + padBottom;
        var h = bottom - start.Y;
        Heights[key] = h;
        var dl = Dl;
        var max = start + new Vector2(w, h);
        dl.AddRect(start + new Vector2(0.5f), max - new Vector2(0.5f), Palette.U32(edge), r, ImDrawFlags.None, 1f);
        Reserve(start, w, h);
    }

    /// <summary>A row inside a panel pointed at: a fill edge to edge, rounded where it meets the panel's corners.</summary>
    public static void RowFill(Vector2 min, Vector2 max, Vector4 color, bool first, bool last)
    {
        var (start, w, r) = Panel;
        var flags = (first ? ImDrawFlags.RoundCornersTop : 0) | (last ? ImDrawFlags.RoundCornersBottom : 0);
        if (flags == 0) flags = ImDrawFlags.RoundCornersNone;
        var a = new Vector2(start.X + 1, min.Y + (first ? 1 : 0));
        var b = new Vector2(start.X + w - 1, max.Y - (last ? 1 : 0));
        Dl.AddRectFilled(a, b, Palette.U32(color), r - 1, flags);
    }

    // ---------------------------------------------------------------------------------------------
    // Tooltips and menus.

    /// <summary>A tooltip as the site's: its menu black, radius 12, the line edge, 13px words.</summary>
    public static void Tooltip(string text)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(S(12), S(8)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, S(Palette.RadiusMd));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Palette.Over(Palette.Float, Palette.Ground));
        ImGui.PushStyleColor(ImGuiCol.Border, Palette.Line);
        ImGui.PushStyleColor(ImGuiCol.Text, Palette.Ink);
        using (Txt.Fonts.Push(Face.Sans, 13))
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(S(300));
            ImGui.TextUnformatted(text);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar(3);
    }
}
