using System;
using System.Collections.Generic;

namespace GilLedger.UI
{
    /// <summary>The Lucide icons the window uses (the site's own icon set).</summary>
    public enum Icon
    {
        Play,
        Pause,
        Square,
        X,
        Clipboard,
        Refresh,
        Check,
        Minus,
        Plus,
        Store,
        Hammer,
        Send,
        Link,
        AlertTriangle,
        ExternalLink,
        Inbox,
        Coins,
        SkipForward,
        ShoppingCart,
        Pickaxe,
        ArrowDownToLine,
        ArrowUpFromLine,
        Trash,
    }
}

namespace GilLedger.UI.Model
{
    /// <summary>
    /// Each icon's Lucide path data (circles and rects written as paths), game-free so a test parses
    /// every one: a path <see cref="SvgPath"/> can't read would throw the first time its icon is drawn.
    /// Lucide (https://lucide.dev) is under the ISC License: copyright (c) for portions of Lucide are
    /// held by Cole Bemis 2013-2022 as part of Feather (MIT); all other copyright (c) for Lucide are held
    /// by Lucide Contributors 2022.
    /// </summary>
    public static class IconPaths
    {
        /// <summary>The most points one stroke of an icon may have (the draw buffer's size).</summary>
        public const int MaxPoints = 128;

        /// <summary>Each icon's SVG elements as path data (circles, rects and lines written as paths).</summary>
        public static readonly IReadOnlyDictionary<Icon, (string[] Paths, bool Filled)> Source = new Dictionary<Icon, (string[] Paths, bool Filled)> 
        {
            [Icon.Play] = (new[] { "M7 4 20 12 7 20 7 4Z" }, true),
            [Icon.Pause] = (new[] { Rect(14, 4, 4, 16, 1), Rect(6, 4, 4, 16, 1) }, false),
            [Icon.Square] = (new[] { Rect(5, 5, 14, 14, 2) }, false),
            [Icon.X] = (new[] { "M18 6 6 18", "m6 6 12 12" }, false),
            [Icon.Clipboard] = (new[] { Rect(8, 2, 8, 4, 1), "M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2" }, false),
            [Icon.Refresh] = (new[] { "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8", "M3 3v5h5" }, false),
            [Icon.Check] = (new[] { "M20 6 9 17l-5-5" }, false),
            [Icon.Minus] = (new[] { "M5 12h14" }, false),
            [Icon.Plus] = (new[] { "M5 12h14", "M12 5v14" }, false),
            [Icon.Store] = (new[] { "M3 9 4.5 4h15L21 9", "M3 9h18v2a3 3 0 0 1-6 0 3 3 0 0 1-6 0 3 3 0 0 1-6 0z", "M5 13v7h14v-7", "M10 20v-5h4v5" }, false),
            [Icon.Hammer] = (new[] { "m15 12-8.5 8.5a2.1 2.1 0 0 1-3-3L12 9", "M17.6 15 22 10.6", "M20.9 11.7 12.3 3.1a2 2 0 0 0-2.8 0L7 5.6l7.4 7.4" }, false),
            [Icon.Send] = (new[] { "m22 2-7 20-4-9-9-4z", "M22 2 11 13" }, false),
            [Icon.Link] = (new[] { "M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7", "M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7" }, false),
            [Icon.AlertTriangle] = (new[] { "M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z", "M12 9v4", "M12 17h.01" }, false),
            // 0.7's site link: Take a shot, the visitor panel's like, save and stamp, Open on the site, From the site.
            [Icon.ExternalLink] = (new[] { "M15 3h6v6", "M10 14 21 3", "M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6" }, false),
            [Icon.Coins] = (new[] { Circle(8, 8, 6), "M18.09 10.37A6 6 0 1 1 10.34 18", "M7 6h1v4", "m16.71 13.88.7.71-2.82 2.82" }, false),
            [Icon.SkipForward] = (new[] { "M5 4 15 12 5 20Z", "M19 5v14" }, false),
            [Icon.ShoppingCart] = (new[] { Circle(8, 21, 1), Circle(19, 21, 1), "M2.05 2.05h2l2.66 12.42a2 2 0 0 0 2 1.58h9.78a2 2 0 0 0 1.95-1.57l1.65-7.43H5.12" }, false),
            [Icon.Pickaxe] = (new[]
            {
                "M14.531 12.469 6.619 20.38a1 1 0 1 1-3-3l7.912-7.912",
                "M15.686 4.314A12.5 12.5 0 0 0 5.461 2.958 1 1 0 0 0 5.58 4.71a22 22 0 0 1 6.318 3.393",
                "M17.7 3.7a1 1 0 0 0-1.4 0l-4.6 4.6a1 1 0 0 0 0 1.4l2.6 2.6a1 1 0 0 0 1.4 0l4.6-4.6a1 1 0 0 0 0-1.4z",
                "M19.686 8.314a12.501 12.501 0 0 1 1.356 10.225 1 1 0 0 1-1.751-.119 22 22 0 0 0-3.393-6.319",
            }, false),
            [Icon.ArrowDownToLine] = (new[] { "M12 17V3", "m6 11 6 6 6-6", "M19 21H5" }, false),
            [Icon.ArrowUpFromLine] = (new[] { "m18 9-6-6-6 6", "M12 3v14", "M5 21h14" }, false),
            [Icon.Trash] = (new[] { "M3 6h18", "M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6", "M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2", "M10 11v6", "M14 11v6" }, false),
            [Icon.Inbox] = (new[] { "M22 12h-6l-2 3h-4l-2-3H2", "M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z" }, false),
        };

        public static string Circle(float cx, float cy, float r) => FormattableString.Invariant($"M{cx - r} {cy}a{r} {r} 0 1 0 {2 * r} 0a{r} {r} 0 1 0 {-2 * r} 0Z");

        public static string Rect(float x, float y, float w, float h, float rx) => FormattableString.Invariant(
            $"M{x + rx} {y}h{w - 2 * rx}a{rx} {rx} 0 0 1 {rx} {rx}v{h - 2 * rx}a{rx} {rx} 0 0 1 {-rx} {rx}h{-(w - 2 * rx)}a{rx} {rx} 0 0 1 {-rx} {-rx}v{-(h - 2 * rx)}a{rx} {rx} 0 0 1 {rx} {-rx}Z");
    }
}
