using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace GilLedger.Core;

/// <summary>A listing on another world, as Universalis last saw it (<see cref="Tax"/>: its whole tax).</summary>
public sealed record Offer(string World, uint UnitPrice, int Quantity, uint Tax, bool Hq);

/// <summary>What a market step still wants of an item once its own worlds have run out: at most this for one, and in all.</summary>
/// <param name="Exact">Only the quality asked for (Artisan set to a food's normal quality doesn't use its high quality).</param>
public sealed record StillWanted(uint Item, int Missing, bool Hq, long MaxPrice, long GilLeft, bool Exact = false);

/// <summary>
/// Where to buy what a market step's own worlds ran out of: the listings Universalis has for the places the run may
/// buy on, and the world to try next. Pure, so it's tested; the board there still has the last word.
/// </summary>
public static class Elsewhere
{
    /// <summary>The most worlds tried past the planned ones, each time the step runs.</summary>
    public const int MostWorlds = 4;

    /// <summary>What one more world visit counts as, in gil, when places are compared (about a minute and a half).</summary>
    public const long TripGil = 1_500;

    private const int MostPlaces = 16, MostItems = 100, ListingsEach = 100;

    /// <summary>
    /// The places to look in, as Universalis names them: where the site was set to buy (<see cref="RunFile.BuyOn"/>),
    /// else only the worlds the run already buys on.
    /// </summary>
    public static IReadOnlyList<string> Places(RunFile file) =>
        (file.BuyOn.Count > 0 ? file.BuyOn
            : file.Steps.Where(s => s.Kind == RunStepKind.Market).SelectMany(s => s.Lines).Where(l => !l.Consumable && !string.IsNullOrEmpty(l.World)).Select(l => l.World!))
        .Distinct(StringComparer.OrdinalIgnoreCase).Take(MostPlaces).ToList();

    /// <summary>Universalis' address for the cheapest listings of <paramref name="items"/> in a place. Nothing else is told to it.</summary>
    public static string Url(string place, IEnumerable<uint> items) =>
        $"https://universalis.app/api/v2/{Uri.EscapeDataString(place)}/{string.Join(",", items.Distinct().Take(MostItems).Select(i => i.ToString(CultureInfo.InvariantCulture)))}?entries=0&listings={ListingsEach}";

    /// <summary>Universalis' answer read: by item, or one item alone. A world's own answer doesn't name it in each listing: that's <paramref name="place"/>.</summary>
    public static Dictionary<uint, List<Offer>> Read(string json, string place)
    {
        var found = new Dictionary<uint, List<Offer>>();
        if (JsonNode.Parse(json) is not JsonObject root) return found;
        foreach (var o in root["items"] is JsonObject many ? many.Select(p => p.Value) : new JsonNode?[] { root })
        {
            if (o is not JsonObject item || JsonRead.Long(item, "itemID") is not (> 0 and <= uint.MaxValue and var id) || item["listings"] is not JsonArray listings) continue;
            var offers = found[(uint)id] = new List<Offer>();
            foreach (var n in listings)
            {
                // (A mannequin's isn't bought from the board.)
                if (n is not JsonObject l || JsonRead.Bool(l, "onMannequin")) continue;
                var price = JsonRead.Long(l, "pricePerUnit") ?? 0;
                var count = JsonRead.Long(l, "quantity") ?? 0;
                if (price is <= 0 or > uint.MaxValue || count is <= 0 or > 9_999) continue;
                offers.Add(new Offer(JsonRead.Str(l, "worldName") ?? place, (uint)price, (int)count, (uint)Math.Clamp(JsonRead.Long(l, "tax") ?? 0, 0, uint.MaxValue), JsonRead.Bool(l, "hq")));
            }
        }
        return found;
    }

    /// <summary>
    /// Universalis' listings with those of the boards the run read itself (<paramref name="seen"/>: none, when it had
    /// none to buy) in place of what it says of them.
    /// </summary>
    public static Dictionary<uint, List<Offer>> WithSeen(IReadOnlyDictionary<uint, List<Offer>> offers, IReadOnlyDictionary<(uint Item, string World, bool Hq), List<Offer>> seen)
    {
        var all = offers.ToDictionary(o => o.Key, o => o.Value.Where(l => !seen.ContainsKey((o.Key, l.World, l.Hq))).ToList());
        foreach (var (board, own) in seen)
        {
            if (!all.TryGetValue(board.Item, out var list)) all[board.Item] = list = new List<Offer>();
            list.AddRange(own);
        }
        return all;
    }

    /// <summary>The listings the board's own way of buying (cheapest for what's still wanted first) would take of these.</summary>
    public static List<Offer> Taken(StillWanted want, IEnumerable<Offer> offers) => Buy(offers, want, want.Missing).Taken;

    /// <summary>What the board's own way of buying would get of these, and for how much.</summary>
    private static (int Got, long Cost, List<Offer> Taken) Buy(IEnumerable<Offer> offers, StillWanted w, int missing)
    {
        var taken = new List<Offer>();
        var left = offers.Where(o => MarketRule.WhyNot(o.UnitPrice, o.Quantity, o.Tax, w.MaxPrice, missing, w.GilLeft, MarketRule.NoLimit, MarketRule.NoLimit, w.Hq, o.Hq) == null
            && (!w.Exact || o.Hq == w.Hq)).ToList();
        var got = 0;
        long cost = 0;
        while (got < missing && left.Count > 0)
        {
            var next = left.MinBy(o => MarketRule.CostPerWanted(o.UnitPrice, o.Quantity, o.Tax, missing - got))!;
            left.Remove(next);
            var its = MarketRule.Cost(next.UnitPrice, next.Quantity, next.Tax);
            if (cost + its > w.GilLeft) continue;
            cost += its;
            got += Math.Min(next.Quantity, missing - got);
            taken.Add(next);
        }
        return (got, cost, taken);
    }

    /// <summary>What the listings of any world would get of it, and for how much: to weigh a vendor against.</summary>
    public static (int Got, long Cost) Cheapest(StillWanted want, IReadOnlyDictionary<uint, List<Offer>> offers)
    {
        var (got, cost, _) = Buy(offers.GetValueOrDefault(want.Item) ?? new List<Offer>(), want, want.Missing);
        return (got, cost);
    }

    /// <summary>
    /// The world to try next, and what to buy there, or null when none that <paramref name="mayTry"/> allows has any
    /// within the prices: the one that gets the most in the end for the least, counting what it leaves to the others and
    /// the trip there (none to <paramref name="here"/>, the world you're on).
    /// </summary>
    public static (string World, IReadOnlyList<uint> Items)? Next(IReadOnlyList<StillWanted> wanted, IReadOnlyDictionary<uint, List<Offer>> offers, Func<uint, string, bool> mayTry, string? here = null)
    {
        var usable = wanted.Where(w => w.Missing > 0)
            .Select(w => (Want: w, Offers: (offers.GetValueOrDefault(w.Item) ?? new List<Offer>()).Where(o => mayTry(w.Item, o.World)).ToList())).ToList();
        (string World, IReadOnlyList<uint> Items)? best = null;
        var (most, least) = (0, long.MaxValue);
        foreach (var world in usable.SelectMany(u => u.Offers).Select(o => o.World).Distinct())
        {
            var items = new List<uint>();
            var got = 0;
            var cost = here == null || world == here ? 0 : TripGil;
            foreach (var (want, all) in usable)
            {
                var there = Buy(all.Where(o => o.World == world), want, want.Missing);
                if (there.Got > 0) items.Add(want.Item);
                var rest = there.Got >= want.Missing ? (Got: 0, Cost: 0L, there.Taken)
                    : Buy(all.Where(o => o.World != world), want with { GilLeft = want.GilLeft - there.Cost }, want.Missing - there.Got);
                got += there.Got + rest.Got;
                cost += there.Cost + rest.Cost + (rest.Got > 0 ? TripGil : 0);
            }
            if (items.Count == 0 || got < most || (got == most && cost >= least)) continue;
            best = (world, items);
            (most, least) = (got, cost);
        }
        return best;
    }
}
