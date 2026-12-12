using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Network.Structures;

namespace GilLedger.Game;

/// <summary>
/// The market board's listings for the item whose listings are open, as the game receives them
/// (Dalamud's market board service: each batch of up to ten, in the order the list shows them).
/// Decorium's plugin read them from the game's item search proxy first, which never said they'd come.
/// Each listing's row is its place in that order.
/// </summary>
public static class BoardListings
{
    private static readonly object Gate = new();
    private static readonly List<InGame.BoardListing> Received = new();
    private static uint item;
    private static DateTime lastAt = DateTime.MinValue;
    private static uint askedItem;
    private static DateTime askedAt = DateTime.MaxValue;
    private static bool hooked;
    private static bool answered;
    private static int request;
    private static bool whole;
    private static uint shown;

    /// <summary>How long after the last of a list's batches it's taken, for the window to show it too.</summary>
    private static readonly TimeSpan WholeSettle = TimeSpan.FromMilliseconds(250);

    /// <summary>Listening to the market board service (else the game's item search proxy is read).</summary>
    public static bool Hooked => hooked;

    public static void Hook()
    {
        if (hooked) return;
        try
        {
            Services.MarketBoard.OfferingsReceived += OnOfferings;
            Services.MarketBoard.HistoryReceived += OnHistory;
            hooked = true;
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "Couldn't listen to the market board's listings");
        }
    }

    public static void Unhook()
    {
        if (!hooked) return;
        Services.MarketBoard.OfferingsReceived -= OnOfferings;
        Services.MarketBoard.HistoryReceived -= OnHistory;
        hooked = false;
    }

    /// <summary>
    /// The item whose listings opened since they were last asked for (its sale history or listings came:
    /// the board sends its history even when none is listed), or 0 while that isn't known. A search's row
    /// can open another item than the one meant; this tells them apart.
    /// </summary>
    public static uint Shown
    {
        get { lock (Gate) return shown; }
    }

    /// <summary>Listings of this item are about to be asked for: what came for another is forgotten.</summary>
    public static void Expect(uint itemId)
    {
        lock (Gate)
        {
            item = itemId;
            Received.Clear();
            answered = false;
            whole = false;
            lastAt = DateTime.MinValue;
            askedItem = itemId;
            askedAt = DateTime.UtcNow;
            shown = 0;
        }
    }

    /// <summary>
    /// A listing was bought (or is gone): taken out, and the rows after it moved up one, as the board's
    /// own list does; a list the board sends again after the purchase replaces it anyway.
    /// </summary>
    public static void Gone(ulong listingId)
    {
        lock (Gate)
        {
            var i = Received.FindIndex(r => r.ListingId == listingId);
            if (i < 0) return;
            Received.RemoveAt(i);
            for (var k = i; k < Received.Count; k++) Received[k] = Received[k] with { Row = Received[k].Row - 1 };
        }
    }

    /// <summary>When this item's listings were last asked for (<see cref="DateTime.MaxValue"/> if they weren't).</summary>
    public static DateTime AskedAt(uint itemId)
    {
        lock (Gate) return askedItem == itemId ? askedAt : DateTime.MaxValue;
    }

    /// <summary>
    /// The listings to choose from while the item's listings window is open: as received, or none when
    /// nothing came 10 s after they were asked for; null when the window isn't open (or they're coming).
    /// </summary>
    public static List<InGame.BoardListing>? Open(uint itemId)
    {
        if (!GilLedger.Automation.GameUi.IsOpen(GilLedger.Automation.ErrandTable.ItemSearchResult)) return null;
        if (InGame.Listings(itemId) is { } l) return l;
        // Nothing came at all: none listed after 10 s (a slow or busy board took 4 s in Decorium's runs),
        // unless what opened is known to be another item's.
        var other = Shown is var s && s != 0 && s != itemId;
        return !other && (DateTime.UtcNow - AskedAt(itemId)).TotalSeconds > 10 ? new List<InGame.BoardListing>() : null;
    }

    /// <summary>
    /// The item's listings once none has come for <paramref name="settle"/> (they come in batches of
    /// ten), sooner when the last batch wasn't full (so no more come), or null while none has come (or
    /// they're another item's).
    /// </summary>
    public static List<InGame.BoardListing>? For(uint itemId, TimeSpan settle)
    {
        lock (Gate)
        {
            // An answer with nothing in it is "none listed" (as is no answer at all, after a while: Open).
            if (item != itemId || (Received.Count == 0 && !answered) || DateTime.UtcNow - lastAt < (whole && WholeSettle < settle ? WholeSettle : settle)) return null;
            return new List<InGame.BoardListing>(Received);
        }
    }

    private static void OnOfferings(IMarketBoardCurrentOfferings offerings)
    {
        lock (Gate)
        {
            // Another request's, or a request's own list sent again later (after a purchase, say), whose
            // rows have moved: taken afresh. A batch of the same request that was only slow is added.
            var late = DateTime.UtcNow - lastAt > TimeSpan.FromSeconds(1.5);
            if (offerings.RequestId != request || (late && (whole || Received.Exists(r => offerings.ItemListings.Any(l => l.ListingId == r.ListingId)))))
                Received.Clear();
            request = offerings.RequestId;
            answered = true;
            whole = offerings.ItemListings.Count(l => l.ItemQuantity > 0) < 10;
            foreach (var l in offerings.ItemListings)
            {
                if (l.ItemId != item)
                {
                    // Another item's listings (you opened another): they're what's open now.
                    item = l.ItemId;
                    Received.Clear();
                }
                if (l.ItemQuantity == 0 || Received.Exists(r => r.ListingId == l.ListingId)) continue;
                Received.Add(new InGame.BoardListing(Received.Count, l.ListingId, l.PricePerUnit, (int)l.ItemQuantity, l.TotalTax, l.IsHq));
            }
            lastAt = DateTime.UtcNow;
            if (offerings.ItemListings.FirstOrDefault() is { } first) shown = first.ItemId;
        }
    }

    private static void OnHistory(IMarketBoardHistory history)
    {
        lock (Gate) shown = history.ItemId;
    }
}
