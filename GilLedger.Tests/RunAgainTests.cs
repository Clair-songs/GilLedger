using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class RunAgainTests
{
    private static readonly Guid NewId = Guid.Parse("11111111-2222-4333-8444-555555555555");
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static RunFile Again(Dictionary<uint, int> bags, Dictionary<uint, (uint, int)[]>? recipes = null) =>
        RunAgain.Make(RunFile.Parse(RunFileTests.Sample), NewId, Now, i => bags.GetValueOrDefault(i),
            r => recipes != null && recipes.TryGetValue(r, out var x) ? x : Array.Empty<(uint, int)>());

    [Fact]
    public void A_new_run_with_the_same_steps()
    {
        var from = RunFile.Parse(RunFileTests.Sample);
        var f = Again(new());
        Assert.Equal(NewId.ToString(), f.Id);
        Assert.Equal("2026-12-04T12:00:00.000Z", f.CreatedAt);
        Assert.Equal(from.Name, f.Name);
        Assert.Equal(from.MaxGil, f.MaxGil);
        Assert.Equal(from.Steps.Select(s => (s.Id, s.Kind, s.Recipe, s.Crafts, s.Lines.Count)), f.Steps.Select(s => (s.Id, s.Kind, s.Recipe, s.Crafts, s.Lines.Count)));
        Assert.Equal("Mimi", f.Steps[0].Lines[0].Retainer);
        Assert.Equal(1150, f.Steps[2].Lines[0].MaxPrice);
        // It reads back as the site will hold it.
        Assert.Equal(f.Steps.Count, RunFile.From(f.ToJson()).Steps.Count);
    }

    [Fact]
    public void Needs_are_counted_from_the_bags_through_the_steps()
    {
        // 50 shards in the bags, 5 of the craft's result already, 3 of the gathered ore.
        var f = Again(new() { [5] = 50, [43900] = 5, [43976] = 3 },
            new() { [35500] = new[] { (43976u, 10), (5u, 1) }, [35580] = new[] { (43900u, 2), (44051u, 1) } });
        Assert.Equal(50 + 240, f.Steps[0].Lines[0].Need);   // withdraw: what's there plus what comes
        Assert.Equal(12, f.Steps[0].Lines[1].Need);
        Assert.Equal(3 + 280, f.Steps[3].Lines[0].Need);    // gather
        // BSM: 14 crafts take 140 ore and 14 shards; 42 made on top of the 5 there.
        Assert.Equal(5 + 42, f.Steps[5].Line.Need);
        // ALC: 20 crafts take 40 of those; 60 made.
        Assert.Equal(60, f.Steps[6].Line.Need);
        // Entrust leaves its 60 with a retainer.
        Assert.Equal(0, f.Steps[7].Lines[0].Need);
    }

    [Fact]
    public void An_entrust_never_needs_below_zero()
    {
        var f = Again(new() { [44162] = 7 });
        Assert.Equal(7 + 60, f.Steps[6].Line.Need);
        Assert.Equal(7, f.Steps[7].Lines[0].Need);
    }

    [Fact]
    public void Any_price_is_read_written_and_kept()
    {
        var plain = RunFile.Parse(RunFileTests.Sample);
        Assert.False(plain.AnyPrice);
        Assert.False(plain.ToJson().ContainsKey("anyPrice"));
        var any = RunFile.Parse(RunFileTests.Sample.Replace("\"maxGil\": 52000,", "\"maxGil\": 52000, \"anyPrice\": true,"));
        Assert.True(any.AnyPrice);
        Assert.True(RunFile.From(any.ToJson()).AnyPrice);
        Assert.True(RunAgain.Make(any, NewId, Now, _ => 0, _ => Array.Empty<(uint, int)>()).AnyPrice);
    }

    [Theory]
    [InlineData("Gems (copy)", "Gems")]
    [InlineData("Gems (rest)", "Gems")]
    [InlineData("Gems (copy) for me", "Gems (copy) for me")]
    [InlineData("  ", "A run")]
    public void The_name_loses_its_copy_tail(string name, string expected) => Assert.Equal(expected, RunAgain.Name(name));
}
