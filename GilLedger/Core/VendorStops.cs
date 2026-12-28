using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>Somewhere an item can be bought: an NPC in a zone, and whether that's a residential district.</summary>
public readonly record struct VendorStop(uint Npc, uint Territory, bool District);

/// <summary>Which vendors to go to for several items, in few stops. Pure, so it's tested.</summary>
public static class VendorStops
{
    /// <summary>
    /// For each item's vendors (best first, all as cheap, at least one each), which of them to buy it from: the vendor who
    /// sells most of what's left, over and over, so one who has nearly all of it saves going to one after another. As many
    /// from two of them: the one outside the residential districts, then the best for the first item still without one.
    /// </summary>
    public static int[] Pick(IReadOnlyList<IReadOnlyList<VendorStop>> items)
    {
        var picks = new int[items.Count];
        var left = Enumerable.Range(0, items.Count).ToList();
        while (left.Count > 0)
        {
            var stop = left.SelectMany(i => items[i]).Distinct()
                .OrderByDescending(s => left.Count(i => items[i].Contains(s))).ThenBy(s => s.District).First();
            foreach (var i in left.Where(i => items[i].Contains(stop)).ToList())
            {
                picks[i] = items[i].ToList().IndexOf(stop);
                left.Remove(i);
            }
        }
        return picks;
    }
}
