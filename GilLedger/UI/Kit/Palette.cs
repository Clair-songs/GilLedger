using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace GilLedger.UI;

/// <summary>
/// Gil Ledger's colours, as the site has them (its style.css): a black ground, near-black boxes with hairline edges, grey
/// words, and one blue for what goes ahead, what's live and what's yours; green for gains and
/// red for losses, always with a sign or an arrow beside them.
/// </summary>
public static class Palette
{
    // Surfaces.
    public static readonly Vector4 Ground = Hex(0x000000);                 // the window
    public static readonly Vector4 Footer = Hex(0x06090f);                 // the title bar, the window's foot
    public static readonly Vector4 Card = Hex(0x0b0f16);                   // boxes
    public static readonly Vector4 Raised = Hex(0x0e131c);                 // a box inside a box, table heads
    public static readonly Vector4 Float = Hex(0x090d14);                  // menus, tooltips, toasts
    public static readonly Vector4 Field = Hex(0x0e131c);                  // fields
    public static readonly Vector4 Tile = Hex(0x121926);                   // icon wells, the quiet tag
    public static readonly Vector4 ButtonFill = Rgba(0, 0, 0, 0);          // an outlined button's inside
    public static readonly Vector4 Picked = Rgba(255, 255, 255, 0.12f);   // the picked one in a pick-one pill

    // Words, brightest to quietest.
    public static readonly Vector4 White = Hex(0xffffff);
    public static readonly Vector4 Ink = Hex(0xeef3fa);
    public static readonly Vector4 Soft = Hex(0xcfd6e2);                   // words in boxes
    public static readonly Vector4 Light = Hex(0xb1bccd);                  // quiet buttons, links
    public static readonly Vector4 Muted = Hex(0x8593a8);                  // labels
    public static readonly Vector4 Dim = Hex(0x6f7d93);                    // small mono labels, times in the log
    public static readonly Vector4 Faint = Hex(0x56647a);                  // what hardly needs reading

    // Blue: what goes ahead, what's live, the tool's own icons.
    public static readonly Vector4 Blue = Hex(0x4da3ff);
    public static readonly Vector4 BlueHover = Hex(0x74b8ff);
    public static readonly Vector4 BlueSoft = Hex(0x8cc4ff);               // blue words on the dark
    public static readonly Vector4 BlueText = Hex(0x8cc4ff);               // blue notes
    public static readonly Vector4 BlueDeep = Hex(0x1f6fd0);               // a progress bar's fill inside a table
    public static readonly Vector4 BlueDim = Hex(0x1c4f8f);                // the step strip's step under way, not lit
    public static readonly Vector4 OnBlue = Hex(0x00142b);                 // ink on the blue
    public static readonly Vector4 BlueWash = Hex(0x050f1c);               // a live box's fill (the blue at 7% on black)
    public static readonly Vector4 BlueTile = Hex(0x0c2340);               // the round wells behind its icons
    public static readonly Vector4 BlueRow = Rgba(77, 163, 255, 0.07f);    // the step under way in the table
    public static readonly Vector4 BlueEdge = Hex(0x1b4170);               // a live box's edge (the blue at 35% on black)

    // Gains and losses.
    public static readonly Vector4 Gain = Hex(0x5ee6a8);
    public static readonly Vector4 Loss = Hex(0xff8a8a);

    // States.
    public static readonly Vector4 Danger = Hex(0xff8a8a);
    public static readonly Vector4 DangerWash = Rgba(255, 79, 79, 0.1f);
    public static readonly Vector4 DangerEdge = Rgba(255, 79, 79, 0.45f);
    public static readonly Vector4 Success = Hex(0x5ee6a8);
    public static readonly Vector4 SuccessWash = Rgba(94, 230, 168, 0.1f);
    public static readonly Vector4 SuccessEdge = Rgba(94, 230, 168, 0.4f);

    // Lines.
    public static readonly Vector4 LineFaint = Rgba(255, 255, 255, 0.06f); // dividers in boxes, hover fills
    public static readonly Vector4 LinePicked = Rgba(255, 255, 255, 0.09f);
    public static readonly Vector4 Line = Hex(0x1a2332);                   // boxes
    public static readonly Vector4 LineStrong = Hex(0x2c394e);             // things you press or type in
    public static readonly Vector4 LineHover = Hex(0x40516b);              // any edge pointed at
    public static readonly Vector4 RowStripe = Rgba(255, 255, 255, 0.025f); // every other row of a table
    public static readonly Vector4 Track = Hex(0x1c2635);                  // a progress bar's track

    // Radii (CSS px, before Dalamud's global scale): the site's corners.
    public const float RadiusMd = 12;    // fields, menu rows, list rows
    public const float RadiusLg = 16;    // boxes, menus
    public const float RadiusXl = 22;    // windows, the question's card

    /// <summary>Everything drawn is multiplied by this (0.5 for a disabled button, 0.4 for a small control).</summary>
    public static float Opacity { get; set; } = 1f;

    public static Vector4 Hex(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, alpha);

    public static Vector4 Rgba(int r, int g, int b, float a) => new(r / 255f, g / 255f, b / 255f, a);

    /// <summary>A translucent colour flattened over an opaque one.</summary>
    public static Vector4 Over(Vector4 top, Vector4 under) =>
        new(under.X + (top.X - under.X) * top.W, under.Y + (top.Y - under.Y) * top.W, under.Z + (top.Z - under.Z) * top.W, 1f);

    public static Vector4 WithAlpha(Vector4 c, float a) => new(c.X, c.Y, c.Z, a);

    public static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(new Vector4(c.X, c.Y, c.Z, c.W * Opacity));
}
