using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>Which entry of an NPC's menu leads to a shop. Pure, so it's tested.</summary>
public static class ShopMenu
{
    /// <summary>
    /// The entry to choose, or -1 when none leads there: the shop's own name; else the words on the way to it (a heading
    /// with several shops under it, "Purchase Disciple of War Arms", say), the nearest the shop first; else a name that
    /// holds the shop's, or the other way round.
    /// </summary>
    public static int Pick(IReadOnlyList<string> entries, string shop, IReadOnlyList<string> way)
    {
        var name = Plain(shop);
        foreach (var words in way.Reverse().Prepend(shop).Select(Plain).Where(w => w.Length > 0))
            if (Find(e => e.Equals(words, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i) return i;
        return name.Length == 0 ? -1 : Find(e => e.Contains(name, StringComparison.OrdinalIgnoreCase) || name.Contains(e, StringComparison.OrdinalIgnoreCase));

        int Find(Func<string, bool> fits)
        {
            for (var i = 0; i < entries.Count; i++)
                if (Plain(entries[i]) is { Length: > 0 } entry && fits(entry)) return i;
            return -1;
        }
    }

    private static string Plain(string words) => words.Trim().TrimEnd('.');
}
