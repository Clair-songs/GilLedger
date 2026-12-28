using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class BuyInsteadTests
{
    private const uint Mistletoe = 12943, Boll = 12597;

    private static readonly DateTime Start = new(2026, 12, 28, 5, 29, 36, DateTimeKind.Utc);

    /// <summary>Looks every half second: when it first says it's getting nowhere, in seconds (null: never).</summary>
    private static double? Stalled(double seconds, Func<double, string> status, Func<double, bool>? got = null, Func<double, bool>? waiting = null)
    {
        var stall = new GatherStall();
        stall.Begin();
        for (var t = 0.0; t <= seconds; t += 0.5)
            if (stall.Look(Start.AddSeconds(t), got?.Invoke(t) == true, waiting?.Invoke(t) == true, status(t))) return t;
        return null;
    }

    private static string Looping(double t) => t % 20 < 2 ? "Advanced unstuck in progress!" : "Moving to far node...";

    [Fact]
    public void Stuck_over_and_over_with_nothing_gathered_is_nowhere_after_five_minutes() =>
        Assert.Equal(300, Stalled(900, Looping)!.Value, 1.0);

    [Fact]
    public void The_run_that_was_stuck_on_Dravanian_Mistletoe_would_have_gone_on()
    {
        // 28 December 2026: teleported and walked for three and a half minutes, then freed itself again and again.
        var freed = new[] { 211.0, 226, 248, 269, 290 };
        Assert.Equal(300, Stalled(400, t => freed.Any(f => t >= f && t < f + 2) ? "Advanced unstuck in progress!" : "Moving to far node...")!.Value, 1.0);
    }

    [Fact]
    public void A_long_way_there_isnt_nowhere()
    {
        Assert.Null(Stalled(1200, _ => "Moving to far node..."));
        // Stuck three times on the way, then going again.
        Assert.Null(Stalled(1200, t => t < 60 ? Looping(t) : "Moving to far node..."));
    }

    [Fact]
    public void Anything_gathered_begins_it_again()
    {
        Assert.Null(Stalled(1200, Looping, got: t => t > 0 && t % 240 == 0));
        Assert.Equal(500, Stalled(1200, Looping, got: t => t == 200)!.Value, 1.0);
    }

    [Fact]
    public void Waiting_for_a_node_to_open_doesnt_count()
    {
        // Three minutes at it, an hour until the node opens again, two more minutes at it.
        Assert.Equal(180 + 3600 + 120, Stalled(6000, Looping, waiting: t => t is > 180 and <= 3780)!.Value, 2.0);
    }

    [Fact]
    public void Time_it_wasnt_looked_at_doesnt_count()
    {
        var stall = new GatherStall();
        stall.Begin();
        stall.Look(Start, false, false, Looping(0));
        for (var i = 1; i <= 6; i++) Assert.False(stall.Look(Start.AddMinutes(i * 4), false, false, i % 2 == 0 ? "Advanced unstuck in progress!" : "Idle..."));
    }

    private static Offer Of(string world, uint price, int count) => new(world, price, count, 0, false);

    private static (string World, long MaxPrice)? Price(int missing, long gil, params Offer[] offers) =>
        BuyInstead.Price(Mistletoe, missing, gil, new Dictionary<uint, List<Offer>> { [Mistletoe] = offers.ToList() }, (_, w) => w != "Omega", "Lich");

    [Fact]
    public void Its_price_has_room_for_the_stack_it_takes()
    {
        // 8 wanted, 14 in the stack: 1,722 gil and tax must fit the line.
        var (world, most) = Price(8, 6654, Of("Twintania", 123, 14), Of("Odin", 290, 7), Of("Phoenix", 293, 4))!.Value;
        Assert.Equal("Twintania", world);
        Assert.Null(MarketRule.WhyNot(123, 14, 87, most, 8, MarketRule.LineBudget(8, most), 6654, 100_000));
        Assert.InRange(most, 216, 260);
    }

    [Fact]
    public void Its_price_covers_the_dearest_listing_it_needs()
    {
        var (world, most) = Price(8, 100_000, Of("Odin", 100, 5), Of("Odin", 300, 3), Of("Odin", 9000, 1))!.Value;
        Assert.Equal("Odin", world);
        Assert.Equal(345, most);
        // The rest from another world.
        Assert.Equal(460, Price(8, 100_000, Of("Odin", 100, 5), Of("Shiva", 400, 3))!.Value.MaxPrice);
    }

    [Fact]
    public void Past_the_runs_gil_its_real_price_is_kept_so_the_board_asks()
    {
        var (_, most) = Price(8, 500, Of("Odin", 1000, 8))!.Value;
        Assert.Equal(1150, most);
        Assert.NotNull(MarketRule.WhyNot(1000, 8, 400, most, 8, MarketRule.LineBudget(8, most), 500, 100_000));
    }

    [Fact]
    public void No_price_when_nobody_it_may_visit_lists_it()
    {
        Assert.Null(Price(8, 6654));
        Assert.Null(Price(8, 6654, Of("Omega", 1, 99)));
        Assert.Null(BuyInstead.Price(Mistletoe, 8, 6654, new Dictionary<uint, List<Offer>>(), (_, _) => true, "Lich"));
    }

    private static RunFile File()
    {
        RunStep Gather(string id, params RunLine[] lines) => new(id, RunStepKind.Gather, lines);
        var run = RunFile.Parse(RunFileTests.Sample);
        return run with
        {
            Steps = new[]
            {
                new RunStep("s1", RunStepKind.Market, new[] { new RunLine(5, 1, 1) { MaxPrice = 9 } }),
                Gather("s2", new RunLine(Boll, 9, 9), new RunLine(7, 3, 3)),
                Gather("s3", new RunLine(Mistletoe, 8, 8)),
                Gather("s4", new RunLine(8, 2, 2)),
                new RunStep("s5", RunStepKind.Craft, new[] { new RunLine(100, 1, 1) }) { Recipe = 1, Crafts = 1 },
            },
        };
    }

    private static StepState[] States(params int[] done) => Enumerable.Range(0, 7).Select(i => done.Contains(i) ? StepState.Done : StepState.Waiting).ToArray();

    [Fact]
    public void Its_bought_after_the_rest_is_gathered_and_before_the_crafts()
    {
        var file = File();
        var id = BuyInstead.StepFor(file, States(0, 1), 2, Array.Empty<BuyAdd>());
        Assert.Equal("s3-b1", id);
        // Three of the eight were gathered.
        var after = BuyInstead.Apply(file, new BuyAdd("s3", id, Mistletoe, 5, 8, 230, "Twintania"));
        Assert.Equal(new[] { "s1", "s2", "s3", "s4", "s3-b1", "s5" }, after.Steps.Select(s => s.Id));
        Assert.True(StepMath.StepDone(after.Steps[2], _ => 0));
        var line = Assert.Single(after.Steps[4].Lines);
        Assert.Equal((Mistletoe, 5, 8, 230L, "Twintania"), (line.Item, line.Amount, line.Need, line.MaxPrice, line.World));
        Assert.Equal(RunStepKind.Market, after.Steps[4].Kind);
    }

    [Fact]
    public void The_steps_other_items_are_still_gathered()
    {
        var after = BuyInstead.Apply(File(), new BuyAdd("s2", "s2-b1", Boll, 9, 9, 400, null));
        Assert.Equal(new[] { 0, 3 }, after.Steps[1].Lines.Select(l => l.Need));
    }

    [Fact]
    public void Another_is_bought_on_the_same_trip_unless_that_one_has_begun()
    {
        var first = new BuyAdd("s2", "s2-b1", Boll, 9, 9, 400, "Odin");
        var file = BuyInstead.Apply(File(), first);
        Assert.Equal("s2-b1", BuyInstead.StepFor(file, States(0, 1), 2, new[] { first }));
        var both = BuyInstead.Apply(file, new BuyAdd("s3", "s2-b1", Mistletoe, 8, 8, 230, "Twintania"));
        Assert.Equal(6, both.Steps.Count);
        Assert.Equal(new[] { Boll, Mistletoe }, both.Steps[4].Lines.Select(l => l.Item));
        Assert.Same(file.Steps[4].Lines[0], both.Steps[4].Lines[0]);
        // Bought already: another step, after it.
        Assert.Equal("s3-b1", BuyInstead.StepFor(file, States(0, 1, 4), 2, new[] { first }));
        Assert.Equal(new[] { "s4", "s2-b1", "s3-b1", "s5" }, BuyInstead.Apply(file, new BuyAdd("s3", "s3-b1", Mistletoe, 8, 8, 230, null)).Steps.Skip(3).Select(s => s.Id));
    }

    [Fact]
    public void What_cant_be_got_to_comes_after_the_rest_of_the_gathering()
    {
        var steps = File().Steps;
        var got = new HashSet<uint>();
        var out_ = new HashSet<uint> { Mistletoe };
        bool Needed(RunLine l) => !got.Contains(l.Item);
        StepState[] Of5(params int[] done) => States(done).Take(steps.Count).ToArray();
        int Past(StepState[] states, int index) => GatherOrder.Past(steps, states, index, Needed, out_.Contains);
        // Its own step is passed over for those beside it, the first not begun yet.
        Assert.Equal(1, Past(Of5(0), 2));
        Assert.Equal(3, Past(Of5(0, 1), 2));
        // None left: that step again, where the run pauses. Not the craft after them.
        Assert.Equal(2, Past(Of5(0, 1, 3), 2));
        // The others' own order isn't changed, nor is any step's that isn't gathering.
        Assert.Equal(3, Past(Of5(0), 3));
        Assert.Equal(4, Past(Of5(0, 1, 2, 3), 4));
        // And it isn't gone back to for being ready first.
        var reach = GatherOrder.InReach(steps, Of5(0), Needed, out_.Contains);
        Assert.Equal(new[] { StepState.Done, StepState.Waiting, StepState.Skipped, StepState.Waiting }, reach.Take(4));
        // A step with something else to gather isn't passed over, until that's gathered.
        out_.Add(Boll);
        Assert.Equal(1, Past(Of5(0), 1));
        got.Add(7);
        Assert.Equal(3, Past(Of5(0), 1));
        // One you got yourself meanwhile is through when it begins.
        got.Add(Mistletoe);
        Assert.Equal(2, Past(Of5(0, 1, 3), 2));
        Assert.Equal(StepState.Waiting, GatherOrder.InReach(steps, Of5(0), Needed, out_.Contains)[2]);
    }

    [Fact]
    public void A_step_with_nothing_to_do_says_why()
    {
        var file = BuyInstead.Apply(File(), new BuyAdd("s2", "s2-b1", Boll, 9, 9, 400, null));
        Assert.Equal("nothing left to do here (your bags have what isn't being bought instead).", StepMath.NothingToDo(file.Steps[1], false));
        file = BuyInstead.Apply(file, new BuyAdd("s3", "s2-b1", Mistletoe, 8, 8, 230, null));
        Assert.Equal("it's all being bought instead.", StepMath.NothingToDo(file.Steps[2], false));
        Assert.Equal("your bags have it all already.", StepMath.NothingToDo(file.Steps[0], false));
        Assert.Equal("your bags and Armoury Chest have it all already.", StepMath.NothingToDo(file.Steps[0], true));
        var market = file.Steps[0] with { Lines = new[] { file.Steps[0].Lines[0] with { Amount = 0, Need = 0 } } };
        Assert.Equal("it's all being gathered instead.", StepMath.NothingToDo(market, false));
    }

    [Fact]
    public void Its_the_same_run_after_a_reload()
    {
        var record = new RunRecord { BuyInstead = { new BuyAdd("s2", "s2-b1", Boll, 9, 9, 400, null), new BuyAdd("s3", "s2-b1", Mistletoe, 5, 8, 230, "Twintania") } };
        var back = JsonSerializer.Deserialize<RunRecord>(JsonSerializer.Serialize(record))!;
        Assert.Equal(record.BuyInstead, back.BuyInstead);
        // A record from before this has none.
        Assert.Empty(JsonSerializer.Deserialize<RunRecord>("{}")!.BuyInstead);
        // A step that isn't there any more changes nothing.
        var file = File();
        Assert.Same(file, BuyInstead.Apply(file, new BuyAdd("s9", "s9-b1", Boll, 9, 9, 400, null)));
    }
}
