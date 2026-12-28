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

    // 10 ingots (2 ore each) into 5 rods (2 ingots and a shard each), planned when the bags held 12 ore.
    private static RunFile Rods(params RunStep[] first) => RunFile.Parse(RunFileTests.Sample) with
    {
        Targets = new[] { new Target(900, 5, false) },
        Steps = first.Concat(new[]
        {
            new RunStep("c1", RunStepKind.Craft, new[] { new RunLine(800, 10, 10) }) { Recipe = 1, Crafts = 10 },
            new RunStep("c2", RunStepKind.Craft, new[] { new RunLine(900, 5, 5) }) { Recipe = 2, Crafts = 5 },
        }).ToList(),
    };

    private static IReadOnlyList<(uint, int)> RodNeeds(uint recipe) => recipe == 1 ? new[] { (700u, 2) } : new[] { (800u, 2), (2u, 1) };

    [Fact]
    public void Materials_the_bags_no_longer_hold_are_got_too()
    {
        var run = Rods(new RunStep("s1", RunStepKind.Gather, new[] { new RunLine(700, 8, 20) }));
        RunFile Again(Dictionary<uint, int> bags) => RunAgain.Make(run, NewId, Now, i => bags.GetValueOrDefault(i), RodNeeds);
        // The 12 used up: all 20 gathered. With them there, the 8.
        Assert.Equal((20, 20), (Again(new() { [2] = 5 }).Steps[0].Line.Amount, Again(new() { [2] = 5 }).Steps[0].Line.Need));
        Assert.Equal((8, 20), (Again(new() { [2] = 5, [700] = 12 }).Steps[0].Line.Amount, Again(new() { [2] = 5, [700] = 12 }).Steps[0].Line.Need));
        // The shards are gone, and nothing gets them: said.
        var top = RunAgain.TopUp(run, _ => 0, RodNeeds);
        Assert.Equal(new() { [700] = 12 }, top.More);
        Assert.Equal(new() { [2] = 5 }, top.Short);
        Assert.Equal(" Your bags have less than when it was planned, so it also gets 12 × i700. Your bags are short of 5 × i2, and no step gets that: plan it again on your site.", RunAgain.TopUpWords(top, i => $"i{i}"));
        Assert.Equal(string.Empty, RunAgain.TopUpWords(RunAgain.TopUp(run, i => 99, RodNeeds), i => "x"));
    }

    [Fact]
    public void A_craft_that_makes_a_material_makes_more_and_takes_more()
    {
        // Planned with 6 of the 10 ingots there.
        var run = Rods(new RunStep("s1", RunStepKind.Withdraw, new[] { new RunLine(700, 3, 3) { Retainer = "Mimi" } }),
            new RunStep("s2", RunStepKind.Vendor, new[] { new RunLine(700, 5, 8) { Gives = 5 } }));
        run = run with { Steps = run.Steps.Select(s => s.Id == "c1" ? s with { Crafts = 4, Lines = new[] { new RunLine(800, 4, 10) } } : s).ToList() };
        var top = RunAgain.TopUp(run, i => i == 2 ? 5 : 0, RodNeeds);
        Assert.Equal((10, 10), (top.Steps[2].Crafts, top.Steps[2].Line.Amount));
        // 20 ore: 3 from the retainer, and 17 from the vendor, five at a time.
        Assert.Equal((3, 20), (top.Steps[0].Line.Amount, top.Steps[1].Line.Amount));
        Assert.Empty(top.Short);
        // Only a retainer has it: it may have no more, so it's said.
        var one = Rods(new RunStep("s1", RunStepKind.Withdraw, new[] { new RunLine(700, 8, 20) { Retainer = "Mimi" } }));
        Assert.Equal(new() { [700] = 12 }, RunAgain.TopUp(one, i => i == 2 ? 5 : 0, RodNeeds).Short);
        // Ingots wanted for themselves too: those on top of the 10 used.
        var both = Rods() with { Targets = new[] { new Target(900, 5, false), new Target(800, 3, false) } };
        Assert.Equal(3, RunAgain.TopUp(both, i => i == 800 ? 0 : 99, RodNeeds).More[800]);
        Assert.Empty(RunAgain.TopUp(both, _ => 99, RodNeeds).More);
    }

    [Fact]
    public void An_entrust_never_needs_below_zero()
    {
        var f = Again(new() { [44162] = 7 });
        Assert.Equal(7 + 60, f.Steps[6].Line.Need);
        Assert.Equal(7, f.Steps[7].Lines[0].Need);
    }

    private static readonly Dictionary<uint, (uint, int)[]> Recipes = new() { [35500] = new[] { (43976u, 10), (5u, 1) }, [35580] = new[] { (43900u, 2), (44051u, 1) } };

    private static Dictionary<uint, int> Shift(RunFile run, Dictionary<uint, int> bags) =>
        RunAgain.Shift(run, i => bags.GetValueOrDefault(i), r => Recipes.TryGetValue(r, out var x) ? x : Array.Empty<(uint, int)>());

    private static RunFile Ore(int amount, int need) => RunFile.Parse(RunFileTests.Sample) with
    {
        Targets = new[] { new Target(5106, amount, false) },
        Steps = new[] { new RunStep("s1", RunStepKind.Gather, new[] { new RunLine(5106, amount, need) }) },
    };

    [Fact]
    public void A_run_counts_from_what_the_bags_hold_when_it_starts()
    {
        // Sent with the site knowing of 13 ore, started with 20: 5 more all the same.
        var run = Ore(5, 18);
        var shift = Shift(run, new() { [5106] = 20 });
        Assert.Equal(new() { [5106] = 7 }, shift);
        var line = RunAgain.Shifted(run, shift).Steps[0].Line;
        Assert.Equal((5, 25), (line.Amount, line.Need));
        // Some sold since: 5 more, not those again too.
        Assert.Equal(6, RunAgain.Shifted(run, Shift(run, new() { [5106] = 1 })).Steps[0].Line.Need);
        // As the site counted them: nothing changes.
        Assert.Empty(Shift(run, new() { [5106] = 13 }));
        Assert.Same(run, RunAgain.Shifted(run, new Dictionary<uint, int>()));
    }

    [Fact]
    public void What_the_crafts_use_up_is_only_got_till_there_is_enough()
    {
        var run = RunFile.Parse(RunFileTests.Sample);
        // More ore and shards, and fewer shards than the site counted (60): the needs stay, as they're for the crafts.
        Assert.DoesNotContain(Shift(run, new() { [5] = 60, [43976] = 100, [43900] = 9 }).Keys, i => i is 5 or 43976 or 43900);
        Assert.DoesNotContain(5u, Shift(run, new() { [5] = 0 }).Keys);
        // The product: 60 more than the 4 there, all 60 entrusted.
        var moved = RunAgain.Shifted(run, Shift(run, new() { [44162] = 4 }));
        Assert.Equal((64, 4), (moved.Steps[6].Line.Need, moved.Steps[7].Lines[0].Need));
        // Wanted for itself and for a craft: what came counts on top, what went is made up for.
        var both = run with { Targets = run.Targets.Append(new Target(43900, 2, false)).ToList() };
        Assert.Equal(3, Shift(both, new() { [43900] = 3 })[43900]);
        Assert.DoesNotContain(43900u, Shift(both, new()).Keys);
    }

    [Fact]
    public void A_run_that_carries_on_another_keeps_its_needs()
    {
        var bags = new Dictionary<uint, int> { [5106] = 20 };
        Assert.Empty(Shift(Ore(5, 18) with { RestOf = "x" }, bags));
        // A retry of some steps isn't the rest of the run, and says so itself, also once the site has kept it.
        var retry = RunRetry.Make(Ore(5, 18) with { Steps = Ore(5, 18).Steps.Append(new RunStep("s2", RunStepKind.Gather, new[] { new RunLine(7, 1, 1) })).ToList() },
            new[] { StepState.Failed, StepState.Skipped }, new[] { 0 }, 0, 0, NewId, Now);
        Assert.Null(retry.RestOf);
        var back = RunFile.From(retry.ToJson());
        Assert.True(back.Continues);
        Assert.Empty(Shift(back, bags));
        // Run again, it's a run of its own; and a new run's file doesn't have the word.
        var again = RunAgain.Make(back, NewId, Now, _ => 0, _ => Array.Empty<(uint, int)>());
        Assert.False(again.Continues);
        Assert.False(again.ToJson().ContainsKey("continues"));
    }

    [Fact]
    public void What_was_moved_is_kept_and_told_to_the_site()
    {
        var record = System.Text.Json.JsonSerializer.Deserialize<RunRecord>(System.Text.Json.JsonSerializer.Serialize(new RunRecord { Shift = { [5106] = 7 } }))!;
        Assert.Equal(new() { [5106] = 7 }, record.Shift);
        Assert.Empty(System.Text.Json.JsonSerializer.Deserialize<RunRecord>("{}")!.Shift);
        var progress = new RunProgress(RunStatus.Running, 0, Array.Empty<ProgressStep>(), 0, null, Now, Array.Empty<ProgressLog>());
        Assert.False(progress.ToJson().ContainsKey("shift"));
        Assert.Equal(7, (progress with { Shift = record.Shift }).ToJson()["shift"]!["5106"]!.GetValue<int>());
        // Read back from the site, should what's kept here be lost.
        Assert.Equal(new Dictionary<uint, int> { [5106] = 7, [5] = -2 }, RunProgress.From((progress with { Shift = new Dictionary<uint, int> { [5106] = 7, [5] = -2 } }).ToJson())!.Shift);
        Assert.Empty(RunProgress.From(progress.ToJson())!.Shift);
    }

    [Fact]
    public void A_step_added_here_is_told_to_the_site_whole()
    {
        var step = new RunStep("s1-b1", RunStepKind.Market, new[] { new RunLine(5106, 5, 25) { MaxPrice = 9, World = "Odin" } });
        var steps = new[] { new ProgressStep("s1", StepState.Done, 0, 0), new ProgressStep("s1-b1", StepState.Waiting, 0, 5) { Added = step } };
        var json = new RunProgress(RunStatus.Stopped, 1, steps, 0, null, Now, Array.Empty<ProgressLog>()).ToJson()["steps"]!;
        Assert.Null(json[0]!["step"]);
        // As a run file has it: the site puts it in the new one.
        Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals((Ore(5, 25) with { Steps = new[] { step } }).ToJson()["steps"]![0], json[1]!["step"]));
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
