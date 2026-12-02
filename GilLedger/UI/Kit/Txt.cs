using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static GilLedger.UI.Theme;

namespace GilLedger.UI;

/// <summary>
/// Text as the browser lays it out: line boxes of a CSS line height with the glyphs centered in them
/// (half-leading), letter-spacing drawn glyph by glyph, and ellipses.
/// </summary>
public static class Txt
{
    public static Fonts Fonts { get; set; } = null!;

    public static Vector2 Measure(string text, Face face, int px)
    {
        using (Fonts.Push(face, px)) return ImGui.CalcTextSize(text);
    }

    /// <summary>The font's own line (ImGui's font size): CSS "line-height: normal".</summary>
    public static float Natural(Face face, int px)
    {
        using (Fonts.Push(face, px)) return ImGui.GetFontSize();
    }

    /// <summary>The ascent, for lining up baselines of different sizes.</summary>
    public static float Ascent(Face face, int px)
    {
        using (Fonts.Push(face, px)) return ImGui.GetFont().Ascent;
    }

    /// <summary>Draws text with its glyph box's top at <paramref name="pos"/>; returns its width.</summary>
    public static float Draw(ImDrawListPtr dl, Vector2 pos, string text, Face face, int px, Vector4 color)
    {
        using (Fonts.Push(face, px))
        {
            dl.AddText(Snap(pos), Palette.U32(color), text);
            return ImGui.CalcTextSize(text).X;
        }
    }

    /// <summary>Draws one line centered in a CSS line box <paramref name="lineCss"/> tall (0: the font's own line).</summary>
    public static float Line(ImDrawListPtr dl, Vector2 lineTop, string text, Face face, int px, Vector4 color, float lineCss = 0)
    {
        using (Fonts.Push(face, px))
        {
            var size = ImGui.GetFontSize();
            var box = lineCss > 0 ? S(lineCss) : size;
            dl.AddText(Snap(lineTop + new Vector2(0, (box - size) / 2)), Palette.U32(color), text);
            return ImGui.CalcTextSize(text).X;
        }
    }

    /// <summary>The height of a CSS line box in screen pixels.</summary>
    public static float LineBox(Face face, int px, float lineCss) => lineCss > 0 ? S(lineCss) : Natural(face, px);

    /// <summary>
    /// Letter-spaced text (CSS letter-spacing, which also follows the last letter): eyebrows at
    /// .18em, stamps at .1em. Returns the width.
    /// </summary>
    public static float Spaced(ImDrawListPtr dl, Vector2 pos, string text, Face face, int px, Vector4 color, float em)
    {
        using (Fonts.Push(face, px))
        {
            var spacing = S(px * em);
            var x = pos.X;
            var col = Palette.U32(color);
            foreach (var ch in text)
            {
                var s = Glyph(ch);
                dl.AddText(Snap(new Vector2(x, pos.Y)), col, s);
                x += ImGui.CalcTextSize(s).X + spacing;
            }
            return x - pos.X;
        }
    }

    private static readonly Dictionary<char, string> Glyphs = new();

    /// <summary>A letter as a string, made once (spaced labels are drawn letter by letter every frame).</summary>
    private static string Glyph(char ch)
    {
        if (Glyphs.TryGetValue(ch, out var s)) return s;
        return Glyphs[ch] = ch.ToString();
    }

    private static readonly Dictionary<(string Text, int Width, Face Face, int Px), string> Cut = new();
    private static int cutFor = -1;

    /// <summary>
    /// The text cut to fit a width, with an ellipsis. What's cut is kept (by text, width, face and
    /// size), so a long name in a narrow row isn't cut again, string by string, every frame.
    /// </summary>
    public static string Fit(string text, Face face, int px, float width)
    {
        using (Fonts.Push(face, px))
        {
            if (ImGui.CalcTextSize(text).X <= width) return text;
            if (!Fonts.Ready) return Shorten(text, width);
            if (cutFor != Fonts.Generation)
            {
                cutFor = Fonts.Generation;
                Cut.Clear();
            }
            var key = (text, (int)MathF.Floor(width), face, px);
            if (Cut.TryGetValue(key, out var cut)) return cut;
            if (Cut.Count > 400) Cut.Clear();
            return Cut[key] = Shorten(text, width);
        }
    }

    /// <summary>The longest start of the text that fits with "…" after it (the font already pushed).</summary>
    private static string Shorten(string text, float width)
    {
        const string dots = "…";
        var lo = 0;
        var hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid].TrimEnd() + dots).X <= width) lo = mid;
            else hi = mid - 1;
        }
        return lo == 0 ? dots : text[..lo].TrimEnd() + dots;
    }

    private static Vector2 Snap(Vector2 p) => new(MathF.Round(p.X), MathF.Round(p.Y));
}
