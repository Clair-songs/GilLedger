using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class ElsewhereTests
{
    private const uint Abrasive = 46252, Skin = 45987;

    private static readonly Func<uint, string, bool> Anywhere = (_, _) => true;

    private static Offer Of(string world, uint price, int count = 1, bool hq = false) => new(world, price, count, 0, hq);

    private static StillWanted Want(uint item, int missing, long price = MarketRule.NoLimit, long gil = MarketRule.NoLimit, bool hq = false) => new(item, missing, hq, price, gil);

    private static (string World, IReadOnlyList<uint> Items)? Next(StillWanted want, params Offer[] offers) =>
        Elsewhere.Next(new[] { want }, new Dictionary<uint, List<Offer>> { [want.Item] = offers.ToList() }, Anywhere);

    private static RunFile Run(string extra = "", string world2 = "\"Phantom\"") => RunFile.Parse($$"""
        {"format":"market-ledger-run","version":1,"id":"00000000-0000-0000-0000-000000000001","maxGil":1000{{extra}},"steps":[
          {"id":"s1","kind":"market","lines":[
            {"item":46252,"amount":18,"need":18,"maxPrice":15520,"world":"Lich"},
            {"item":46252,"amount":23,"need":41,"maxPrice":14229,"world":{{world2}}},
            {"item":45987,"amount":1,"need":1,"maxPrice":9}]},
          {"id":"s2","kind":"market","lines":[{"item":5,"amount":1,"need":1,"maxPrice":9,"world":"Lich"}]}]}
        """);

    [Fact]
    public void Looks_where_the_site_was_set_to_buy()
    {
        var run = Run(",\"buyOn\":[\"Chaos\",\" Light \",\"\",7]");
        Assert.Equal(new[] { "Chaos", "Light" }, Elsewhere.Places(run));
        // Kept in the file written back (a retry, or Run again).
        Assert.Equal(new[] { "Chaos", "Light" }, RunFile.From(JsonNode.Parse(run.ToJson().ToJsonString())).BuyOn);
    }

    [Fact]
    public void Looks_only_on_the_runs_own_worlds_when_the_site_didnt_say()
    {
        Assert.Equal(new[] { "Lich", "Phantom" }, Elsewhere.Places(Run()));
        Assert.Equal(new[] { "Lich" }, Elsewhere.Places(Run(world2: "null")));
        Assert.False(Run().ToJson().ContainsKey("buyOn"));
        Assert.Empty(Run(",\"buyOn\":\"Light\"").BuyOn);
    }

    [Fact]
    public void Asks_for_the_items_and_the_place_only() =>
        Assert.Equal("https://universalis.app/api/v2/North-America/5,6?entries=0&listings=100", Elsewhere.Url("North-America", new uint[] { 5, 6, 5 }));

    [Fact]
    public void Reads_one_items_answer_and_several()
    {
        // A data center's names each listing's world; a world's own doesn't.
        var one = Elsewhere.Read("""{"itemID":46252,"listings":[{"pricePerUnit":11496,"quantity":4,"worldName":"Alpha","hq":false,"tax":2299,"onMannequin":false},{"pricePerUnit":1,"quantity":1,"worldName":"Alpha","onMannequin":true},{"pricePerUnit":0,"quantity":1},{"quantity":3}]}""", "Light");
        Assert.Equal(new[] { new Offer("Alpha", 11496, 4, 2299, false) }, one[Abrasive]);
        var many = Elsewhere.Read("""{"itemIDs":[1,2],"items":{"1":{"itemID":1,"listings":[{"pricePerUnit":10,"quantity":2,"hq":true,"tax":1}]},"2":{"itemID":2,"listings":[]}}}""", "Odin");
        Assert.Equal(new[] { new Offer("Odin", 10, 2, 1, true) }, many[1]);
        Assert.Empty(many[2]);
        Assert.Empty(Elsewhere.Read("[]", "Odin"));
    }

    [Fact]
    public void Takes_the_world_that_has_it_for_the_least()
    {
        // The 13 the Gold Thumb's run was short of (25 December 2026).
        var next = Next(Want(Abrasive, 13), Of("Moogle", 13500, 11), Of("Moogle", 13500, 10), Of("Alpha", 11496, 4), Of("Alpha", 11498, 5), Of("Alpha", 11499, 7), Of("Shiva", 13999, 13));
        Assert.Equal("Shiva", next!.Value.World);
        // 13 at 13,999 cost less than Alpha's 16 (each listing is bought whole); wanting all 16, Alpha.
        Assert.Equal("Alpha", Next(Want(Abrasive, 16), Of("Alpha", 11496, 4), Of("Alpha", 11498, 5), Of("Alpha", 11499, 7), Of("Shiva", 13999, 13), Of("Shiva", 13999, 3))!.Value.World);
    }

    [Fact]
    public void One_trip_goes_before_two_a_little_cheaper()
    {
        Assert.Equal("Odin", Next(Want(1, 2), Of("Alpha", 100), Of("Lich", 100), Of("Odin", 200, 2))!.Value.World);
        // Not when it's much dearer.
        Assert.NotEqual("Odin", Next(Want(1, 2), Of("Alpha", 100), Of("Lich", 100), Of("Odin", 9000, 2))!.Value.World);
    }

    [Fact]
    public void Keeps_to_the_price_the_gil_and_the_quality()
    {
        Assert.Null(Next(Want(1, 1, price: 99), Of("Alpha", 100)));
        Assert.NotNull(Next(Want(1, 1, price: 100), Of("Alpha", 100)));
        // 100 and its 5% tax.
        Assert.Null(Next(Want(1, 1, gil: 104), Of("Alpha", 100)));
        Assert.NotNull(Next(Want(1, 1, gil: 105), Of("Alpha", 100)));
        Assert.Null(Next(Want(1, 1, hq: true), Of("Alpha", 100)));
        Assert.NotNull(Next(Want(1, 1, hq: true), Of("Alpha", 100, hq: true)));
        Assert.Null(Next(Want(1, 0), Of("Alpha", 100)));
        Assert.Null(Next(Want(1, 1)));
    }

    [Fact]
    public void At_any_price_the_cheapest_world_is_gone_to_when_it_saves_more_than_the_trip()
    {
        // The sledgehammer of 27 December 2026: Phoenix, where the run was, against Sagittarius.
        var offers = new Dictionary<uint, List<Offer>> { [2538] = new() { Of("Phoenix", 9_998), Of("Sagittarius", 5_000) } };
        string World(string here) => Elsewhere.Next(new[] { Want(2538, 1) }, offers, Anywhere, here)!.Value.World;
        Assert.Equal("Sagittarius", World("Phoenix"));
        // A little cheaper elsewhere isn't worth the trip.
        offers[2538] = new() { Of("Phoenix", 1_400), Of("Sagittarius", 1_000) };
        Assert.Equal("Phoenix", World("Phoenix"));
        Assert.Equal("Sagittarius", World("Sagittarius"));
        Assert.Equal("Sagittarius", World("Lich"));
    }

    [Fact]
    public void Says_what_the_listings_come_to_against_a_vendor()
    {
        var offers = new Dictionary<uint, List<Offer>> { [1] = new() { Of("Alpha", 2_000), Of("Odin", 1_000) } };
        Assert.Equal((1, 1_050L), Elsewhere.Cheapest(Want(1, 1), offers));
        Assert.Equal(2, Elsewhere.Cheapest(Want(1, 3), offers).Got);
        Assert.Equal((0, 0L), Elsewhere.Cheapest(Want(2, 1), offers));
    }

    [Fact]
    public void Leaves_out_boards_already_read_item_by_item()
    {
        var wanted = new[] { Want(Abrasive, 1), Want(Skin, 1) };
        var offers = new Dictionary<uint, List<Offer>> { [Abrasive] = new() { Of("Phantom", 10) }, [Skin] = new() { Of("Phantom", 10) } };
        var next = Elsewhere.Next(wanted, offers, (item, world) => (item, world) != (Abrasive, "Phantom"));
        Assert.Equal("Phantom", next!.Value.World);
        Assert.Equal(new[] { Skin }, next.Value.Items);
        Assert.Null(Elsewhere.Next(wanted, offers, (_, _) => false));
    }

    [Fact]
    public void A_world_with_everything_goes_first()
    {
        var wanted = new[] { Want(1, 1), Want(2, 1) };
        var offers = new Dictionary<uint, List<Offer>> { [1] = new() { Of("Alpha", 100), Of("Odin", 150) }, [2] = new() { Of("Lich", 100), Of("Odin", 150) } };
        var next = Elsewhere.Next(wanted, offers, Anywhere);
        Assert.Equal("Odin", next!.Value.World);
        Assert.Equal(new uint[] { 1, 2 }, next.Value.Items);
    }

    // The food of the Crested gathering run (27 December 2026): one steak more wanted, 3,703 gil left for food.
    private const uint Steak = 44091;

    private static StillWanted Food(long gil) => new(Steak, 1, true, MarketRule.NoLimit, gil, true);

    [Fact]
    public void Food_too_dear_at_home_is_bought_where_it_fits_its_own_gil()
    {
        var home = Of("Lich", 2999, 15, true);
        Assert.Null(Next(Food(3_703), home));
        Assert.Equal("Zodiark", Next(Food(3_703), home, Of("Shiva", 1199, 99, true), Of("Zodiark", 1480, 2, true))!.Value.World);
    }

    [Fact]
    public void Food_is_bought_only_in_the_quality_asked_for()
    {
        Assert.Null(Next(Food(3_703), Of("Shiva", 100)));
        Assert.Null(Next(Food(3_703) with { Hq = false }, Of("Shiva", 100, hq: true)));
        Assert.NotNull(Next(Food(3_703) with { Hq = false }, Of("Shiva", 100)));
        // A material in normal quality may be high quality.
        Assert.NotNull(Next(Want(Steak, 1), Of("Shiva", 100, hq: true)));
    }

    [Fact]
    public void A_board_the_run_read_itself_goes_before_what_Universalis_says_of_it()
    {
        var says = new Dictionary<uint, List<Offer>> { [Steak] = new() { Of("Lich", 500, 1, true), Of("Lich", 90, 3), Of("Shiva", 60_000, 1, true) }, [Skin] = new() { Of("Odin", 1) } };
        var all = Elsewhere.WithSeen(says, new Dictionary<(uint, string, bool), List<Offer>> { [(Steak, "Lich", true)] = new() { Of("Lich", 2999, 15, true) }, [(Abrasive, "Lich", false)] = new() { Of("Lich", 7) } });
        Assert.Equal(new[] { Of("Lich", 90, 3), Of("Shiva", 60_000, 1, true), Of("Lich", 2999, 15, true) }, all[Steak]);
        Assert.Equal(new[] { Of("Lich", 7) }, all[Abrasive]);
        Assert.Single(all[Skin]);
        Assert.Equal(3, says[Steak].Count);
        // At any price the cheapest is taken, home's own board included.
        Assert.Equal("Lich", Elsewhere.Next(new[] { Food(MarketRule.NoLimit) }, all, Anywhere)!.Value.World);
        // A board that turned out to have none isn't gone back to for what Universalis still lists there.
        var none = Elsewhere.WithSeen(says, new Dictionary<(uint, string, bool), List<Offer>> { [(Steak, "Lich", true)] = new() });
        Assert.Equal("Shiva", Elsewhere.Next(new[] { Food(MarketRule.NoLimit) }, none, Anywhere)!.Value.World);
    }
}
