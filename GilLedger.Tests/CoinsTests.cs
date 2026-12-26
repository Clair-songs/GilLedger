using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class CoinsTests
{
    private static readonly Dictionary<uint, uint> Tomestones = new() { [1] = 28, [2] = 48, [3] = 49, [4] = 47 };

    [Theory]
    [InlineData(2, 16, 33913)] // scrips by their number
    [InlineData(4, 16, 33914)]
    [InlineData(6, 16, 41784)]
    [InlineData(7, 16, 41785)]
    [InlineData(2, 4, 48)] // tomestones by theirs
    [InlineData(1, 4, 28)]
    [InlineData(33913, 2, 33913)] // by their item
    [InlineData(28, 0, 28)]
    public void A_shops_cost_is_one_of_the_currencies_a_run_may_spend(uint cost, byte kind, uint coin) => Assert.Equal(coin, Coins.Of(cost, kind, Tomestones));

    [Theory]
    [InlineData(0, 16)]
    [InlineData(9, 16)] // no such scrip
    [InlineData(9, 4)]
    [InlineData(2, 0)] // a number, and no kind to read it by
    [InlineData(1, 0)] // gil
    [InlineData(26807, 0)] // Bicolor Gemstones
    [InlineData(20, 0)] // Storm Seals
    [InlineData(5, 16)]
    public void Other_currencies_are_never_spent(uint cost, byte kind) => Assert.Equal(0u, Coins.Of(cost, kind, Tomestones));

    [Theory]
    [InlineData(13, 1, 500, 4000, 8)] // as far as the scrips go
    [InlineData(3, 1, 500, 4000, 3)]
    [InlineData(10, 3, 20, 2000, 4)] // whole exchanges
    [InlineData(3, 1, 500, 499, 0)]
    [InlineData(0, 1, 500, 4000, 0)]
    [InlineData(3, 1, 0, 4000, 0)]
    public void Exchanges_bring_whats_missing_as_far_as_the_currency_goes(int missing, int gives, long price, long held, int times) =>
        Assert.Equal(times, Coins.Exchanges(missing, gives, price, held));

    [Fact]
    public void An_exchange_dearer_than_the_runs_line_is_told()
    {
        Assert.True(Coins.WithinPrice(500, 1, 500, 1));
        Assert.True(Coins.WithinPrice(20, 5, 5, 1));
        Assert.False(Coins.WithinPrice(501, 1, 500, 1));
        Assert.False(Coins.WithinPrice(20, 1, 20, 5));
    }

    [Theory]
    [InlineData(4000, "Purple Crafters' Scrip", "4,000 Purple Crafters' Scrips")]
    [InlineData(10, "Allagan Tomestone of Mathematics", "10 Allagan Tomestones of Mathematics")]
    [InlineData(1, "Purple Crafters' Scrip", "1 Purple Crafters' Scrip")]
    public void Amounts_are_said_in_words(long amount, string name, string words) => Assert.Equal(words, Coins.Words(amount, name));

    [Fact]
    public void A_vendor_line_keeps_its_currency_through_the_run_file()
    {
        // As the site sends it.
        var run = RunFile.Parse("""
            {"format":"market-ledger-run","version":1,"id":"00000000-0000-0000-0000-000000000001","maxGil":0,"steps":[
              {"id":"s1","kind":"vendor","lines":[
                {"item":46252,"amount":8,"need":8,"price":500,"currency":33913,"npc":"Scrip Exchange","zone":"Solution Nine"},
                {"item":45987,"amount":6,"need":6,"price":20,"currency":48,"gives":3,"npc":"Zircon","zone":"Solution Nine"},
                {"item":5,"amount":1,"need":1,"price":9,"npc":null,"zone":null}]}]}
            """);
        foreach (var lines in new[] { run.Steps[0].Lines, RunFile.Parse(run.ToJson().ToJsonString()).Steps[0].Lines })
        {
            Assert.Equal(new[] { 33913u, 48u, 0u }, lines.Select(l => l.Currency));
            Assert.Equal(new[] { 1, 3, 1 }, lines.Select(l => l.Gives));
            Assert.Equal(new[] { 500L, 20L, 9L }, lines.Select(l => l.Price));
        }
    }
}
