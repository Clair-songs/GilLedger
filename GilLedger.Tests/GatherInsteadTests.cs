using System.Text.Json.Nodes;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class GatherInsteadTests
{
    /// <summary>The real time when Eorzea's clock shows this hour (an Eorzea hour is 175 s).</summary>
    private static DateTime At(int etHour) => DateTime.UnixEpoch.AddSeconds(etHour * 175);

    private static readonly GatherNode Cotton = new("BTN", 51, "Coerthas Western Highlands", null);
    private static readonly GatherNode Darksteel = new("MIN", 50, "Coerthas Central Highlands", new TimedWindow(new[] { 1 }, 180));

    /// <summary>A market step: Darksteel Ore (timed node) on two worlds, Rainbow Cotton Boll, and Wyvern Leather (no node).</summary>
    private static RunStep Market() => new("s2", RunStepKind.Market, new[]
    {
        new RunLine(5121, 4, 4) { MaxPrice = 300, World = "Odin", Gather = Darksteel },
        new RunLine(5121, 2, 6) { MaxPrice = 320, World = "Twintania", Gather = Darksteel },
        new RunLine(12597, 9, 9) { MaxPrice = 350, World = "Odin", Gather = Cotton },
        new RunLine(5291, 1, 1) { MaxPrice = 700, World = "Odin" },
    });

    private static RunFile File()
    {
        var run = RunFile.Parse(RunFileTests.Sample);
        var steps = run.Steps.ToList();
        steps[2] = Market() with { Id = "s3" };
        return run with { Steps = steps };
    }

    [Fact]
    public void AMarketLinesGatherNodeIsReadAndWrittenBack()
    {
        var json = JsonNode.Parse(RunFileTests.Sample)!.AsObject();
        json["steps"]![2]!["lines"]![0]!["gather"] = JsonNode.Parse("""{ "job": "MIN", "level": 50, "zone": "Coerthas Central Highlands", "timed": { "spawns": [1], "duration": 180 } }""");
        var run = RunFile.Parse(json.ToJsonString());
        var node = run.Steps[2].Lines[0].Gather!;
        Assert.Equal(("MIN", 50, "Coerthas Central Highlands"), (node.Job, node.Level, node.Zone));
        Assert.Equal(new[] { 1 }, node.Timed!.Spawns);
        Assert.Null(run.Steps[2].Lines[1].Gather);
        var again = RunFile.Parse(run.ToJson().ToJsonString());
        Assert.Equal(180, again.Steps[2].Lines[0].Gather!.Timed!.Duration);
    }

    [Fact]
    public void TheQuestionSaysWhatsLeftWhatItCostsAndWhatCanBeGathered()
    {
        var levels = new Dictionary<string, int> { ["MIN"] = 60, ["BTN"] = 45 };
        // 1 Darksteel Ore in your bags already.
        int Have(RunLine l) => l.Item == 5121 ? 1 : 0;
        var over = GatherInstead.Build(1, Market(), Have, 5121, n => n * 500L, 10_000, 9_000, levels, true, At(0));
        Assert.Equal(new uint[] { 5121, 12597, 5291 }, over.Items.Select(i => i.Item));
        var ore = over.Items[0];
        // The worlds' lines add up: 6 wanted, 1 had.
        Assert.Equal(5, ore.Missing);
        Assert.Equal(2_500, ore.Cost);
        Assert.True(ore.CanGather);
        // At 0:00 ET the 1:00 window opens in an Eorzea hour (175 s).
        Assert.Equal(At(1), ore.OpensAt);
        Assert.Equal("your BTN is level 45 (it needs 51)", over.Items[1].NotGathered);
        Assert.Equal("can't be gathered", over.Items[2].NotGathered);
        Assert.Equal(1_000, over.Left);
        Assert.Equal(2_500, over.Saves);
        // 5 picks, one window, a zone, and the wait for the window.
        Assert.Equal(5 * 0.07 + 1 + 1 + 175 / 60.0, over.Minutes, 3);
        Assert.Equal(175 / 60.0, over.WaitMinutes, 3);
        Assert.Equal(5121u, over.WaitFor);
        Assert.Null(over.Items[2].Node);
    }

    [Fact]
    public void MoreThanOneWindowGivesIsWaitedForAgain()
    {
        var node = new GatherNode("MIN", 50, "Coerthas Central Highlands", new TimedWindow(new[] { 1, 13 }, 120));
        // An Eorzea hour is 175 s. 45 take three windows (1:00, 13:00, 1:00): from 0:00, the last opens 25 hours on.
        var (total, wait, waitFor) = GatherInstead.Time(new[] { (5121u, 45, node) }, At(0));
        var visit = (45 * 0.07 + 3) / 3 + 1;
        Assert.Equal(25 * 175 / 60.0 + visit, total, 2);
        Assert.Equal(total - 3 * visit, wait, 2);
        // (Several waits: no one window to name.)
        Assert.Equal(0u, waitFor);
        // What one window gives is as before.
        var one = GatherInstead.Time(new[] { (5121u, 20, node) }, At(0));
        Assert.Equal(175 / 60.0, one.Wait, 2);
        Assert.Equal(5121u, one.WaitFor);
    }

    [Fact]
    public void AnotherNodeIsGatheredWhileOneIsUsedUp()
    {
        var early = new GatherNode("MIN", 50, "A", new TimedWindow(new[] { 1, 13 }, 120));
        var late = new GatherNode("MIN", 50, "B", new TimedWindow(new[] { 6, 18 }, 120));
        // A at 1:00, B at 6:00, A again at 13:00: no longer than A's two windows alone.
        var both = GatherInstead.Time(new[] { (1u, 30, early), (2u, 10, late) }, At(0));
        var alone = GatherInstead.Time(new[] { (1u, 30, early) }, At(0));
        Assert.Equal(alone.Total, both.Total, 2);
        Assert.True(both.Wait < alone.Wait);
    }

    [Fact]
    public void WithoutGatherBuddyNothingCanBeGathered()
    {
        var over = GatherInstead.Build(1, Market(), _ => 0, 5121, null, 10_000, 0, new Dictionary<string, int> { ["MIN"] = 90, ["BTN"] = 90 }, false, At(2));
        Assert.Empty(over.Gatherable);
        Assert.Equal(0, over.Minutes);
    }

    [Fact]
    public void GatheringInsteadEmptiesTheMarketLinesAndAddsGatherStepsAfterIt()
    {
        var file = File();
        var adds = new List<GatherAdd> { new(5121, 5, 6), new(12597, 9, 9) };
        var run = GatherInstead.Apply(file, "s3", adds);
        Assert.Equal(file.Steps.Count + 2, run.Steps.Count);
        var market = run.Steps[2];
        Assert.All(market.Lines.Where(l => l.Item != 5291), l => Assert.Equal((0, 0), (l.Amount, l.Need)));
        Assert.Equal((1, 1), (market.Lines[3].Amount, market.Lines[3].Need));
        // The node that isn't timed in one step, the timed window in its own.
        Assert.Equal(("s3-g1", RunStepKind.Gather), (run.Steps[3].Id, run.Steps[3].Kind));
        Assert.Equal(12597u, run.Steps[3].Lines.Single().Item);
        Assert.Equal("s3-g2", run.Steps[4].Id);
        var ore = run.Steps[4].Lines.Single();
        Assert.Equal((5121u, 5, 6, "MIN"), (ore.Item, ore.Amount, ore.Need, ore.Job));
        Assert.NotNull(ore.Timed);
        Assert.Equal("s4", run.Steps[5].Id);
        // An item with no node isn't gathered: nothing changes.
        var more = GatherInstead.Apply(run, "s3", new List<GatherAdd> { new(5291, 1, 1) });
        Assert.Same(run, more);
    }

    [Fact]
    public void TheChoicesAreKeptAsText()
    {
        var batches = new List<(string, IReadOnlyList<GatherAdd>)> { ("s3", new[] { new GatherAdd(5121, 5, 6), new GatherAdd(12597, 9, 9) }), ("s5", new[] { new GatherAdd(1, 2, 3) }) };
        var text = GatherInstead.Save(batches);
        Assert.Equal("s3|5121:5:6,12597:9:9;s5|1:2:3", text);
        var back = GatherInstead.Load(text);
        Assert.Equal(2, back.Count);
        Assert.Equal(("s3", 2), (back[0].StepId, back[0].Adds.Count));
        Assert.Equal(new GatherAdd(1, 2, 3), back[1].Adds[0]);
        Assert.Empty(GatherInstead.Load(""));
        Assert.Empty(GatherInstead.Load("junk;|;s1|x:y"));
    }
}
