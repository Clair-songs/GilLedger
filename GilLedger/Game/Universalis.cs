using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using GilLedger.Core;

namespace GilLedger.Game;

/// <summary>
/// Asks Universalis (universalis.app, the players' record of the market boards) who else lists what a run couldn't
/// buy. It's sent the items' ids and the places' names, nothing about you or your run.
/// </summary>
public static class Universalis
{
    /// <summary>The listings of <paramref name="items"/> in each of the places, together. Throws only when no place answered.</summary>
    public static async Task<Dictionary<uint, List<Offer>>> OffersAsync(IReadOnlyList<string> places, IReadOnlyCollection<uint> items)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 16 * 1024 * 1024 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GilLedger");
        // Four at a time: Universalis takes eight from one address.
        var found = new Dictionary<uint, List<Offer>>();
        Exception? problem = null;
        var answered = false;
        foreach (var some in places.Chunk(4))
        {
            var asked = some.Select(async place =>
            {
                try
                {
                    return (Offers: Elsewhere.Read(await http.GetStringAsync(Elsewhere.Url(place, items)).ConfigureAwait(false), place), Problem: (Exception?)null);
                }
                catch (Exception ex)
                {
                    return (Offers: new Dictionary<uint, List<Offer>>(), Problem: ex);
                }
            });
            foreach (var (offers, why) in await Task.WhenAll(asked).ConfigureAwait(false))
            {
                if (why == null) answered = true;
                else problem = why;
                foreach (var (item, list) in offers)
                    if (!found.TryAdd(item, list)) found[item].AddRange(list);
            }
        }
        return answered || problem == null ? found : throw problem;
    }
}
