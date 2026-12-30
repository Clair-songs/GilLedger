using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class MaterialsTests
{
    private const uint Fire = 8, Wind = 10, Earth = 11, GoldOre = 5118, CopperOre = 5106, Log = 27683, Sand = 27696, Mudstone = 27801,
        Stonegold = 27707, Whetstone = 27802, Deepgold = 27706, Lumber = 27689, Hatchet = 27086, Scythe = 27097;

    private static readonly GatherNode Forest = new("BTN", 26, "Central Shroud", null);

    // The run of 28 December 2026: 24 Wind Crystals counted on, used by the run before it.
    private static RunStep Craft(string id, uint item, int amount, uint recipe) =>
        new(id, RunStepKind.Craft, new[] { new RunLine(item, amount, amount) }) { Recipe = recipe, Crafts = amount };

    private static RunFile Tools() => RunFile.Parse(RunFileTests.Sample) with
    {
        Steps = new[]
        {
            new RunStep("s1", RunStepKind.Market, new[] { new RunLine(GoldOre, 9, 9), new RunLine(Mudstone, 12, 12), new RunLine(Sand, 20, 20) }),
            new RunStep("s2", RunStepKind.Gather, new[] { new RunLine(Log, 8, 8), new RunLine(Fire, 15, 36) }),
            Craft("s3", Stonegold, 1, 3827), Craft("s4", Whetstone, 1, 3838), Craft("s5", Deepgold, 4, 3817),
            Craft("s6", Lumber, 2, 3812), Craft("s7", Hatchet, 1, 4322), Craft("s8", Scythe, 1, 4333),
        },
    };

    private static IReadOnlyList<(uint, int)> Needs(uint recipe) => recipe switch
    {
        3827 => new[] { (Sand, 4), (GoldOre, 1), (Wind, 6) },
        3838 => new[] { (Mudstone, 3), (Wind, 6) },
        3817 => new[] { (Sand, 4), (CopperOre, 1), (Fire, 6) },
        3812 => new[] { (Log, 4), (Wind, 6) },
        4322 => new[] { (Deepgold, 2), (Stonegold, 1), (Lumber, 1), (Fire, 6), (Earth, 5) },
        4333 => new[] { (Deepgold, 2), (Lumber, 1), (Whetstone, 1), (Fire, 6), (Earth, 5) },
        _ => Array.Empty<(uint, int)>(),
    };

    private static Dictionary<uint, int> Bags() => new() { [Fire] = 36, [Earth] = 115, [GoldOre] = 9, [CopperOre] = 18, [Mudstone] = 12, [Sand] = 20, [Log] = 8 };

    private static List<RunLine> Missing(RunFile run, int index, Dictionary<uint, int> bags, Func<uint, GatherNode?>? node = null, params (int Step, StepState State)[] states)
    {
        var plan = Plan(run, index, bags, node, null, states);
        Assert.Empty(plan.Crafts);
        return plan.Lines.ToList();
    }

    private static MaterialsPlan Plan(RunFile run, int index, Dictionary<uint, int> bags, Func<uint, GatherNode?>? node = null, Func<uint, PartRecipe?>? recipe = null, params (int Step, StepState State)[] states)
    {
        var all = run.Steps.Select((_, i) => i < index ? StepState.Done : i == index ? StepState.Running : StepState.Waiting).ToArray();
        foreach (var (i, s) in states) all[i] = s;
        return Materials.Missing(run.Steps, all, index, i => bags.GetValueOrDefault(i), l => bags.GetValueOrDefault(l.Item), Needs, node ?? (i => i == Wind ? Forest : null), recipe ?? (_ => null));
    }

    [Fact]
    public void Crystals_another_run_used_are_gathered_for_all_the_crafts_left()
    {
        var line = Assert.Single(Missing(Tools(), 2, Bags()));
        Assert.Equal((Wind, 24, 24, "BTN", "Central Shroud"), (line.Item, line.Amount, line.Need, line.Job, line.Zone));
        // Some left: only what's short, on top of them.
        var bags = Bags();
        bags[Wind] = 10;
        line = Assert.Single(Missing(Tools(), 2, bags));
        Assert.Equal((14, 24), (line.Amount, line.Need));
        // Enough: nothing.
        bags[Wind] = 24;
        Assert.Empty(Missing(Tools(), 2, bags));
    }

    [Fact]
    public void Only_for_what_is_still_to_make()
    {
        // The nugget and the whetstone are made: the lumber's 12.
        var bags = Bags();
        bags[Stonegold] = bags[Whetstone] = 1;
        Assert.Equal(12, Assert.Single(Missing(Tools(), 4, bags)).Amount);
        // The run carried on after it fell short: its crafts again, the first of them first.
        var rest = Tools() with { RestOf = "x", Steps = Tools().Steps.Where(s => s.Id is not ("s1" or "s2" or "s5")).ToList() };
        bags = Bags();
        bags[Deepgold] = 4;
        Assert.Equal(24, Assert.Single(Missing(rest, 0, bags)).Amount);
    }

    [Fact]
    public void What_a_later_step_gets_or_you_skipped_is_not_gathered()
    {
        var run = Tools();
        var gets = run with { Steps = run.Steps.Append(new RunStep("s9", RunStepKind.Gather, new[] { new RunLine(Wind, 24, 24) })).ToList() };
        Assert.Empty(Missing(gets, 2, Bags()));
        Assert.Empty(Missing(gets, 2, Bags(), null, (8, StepState.Skipped)));
    }

    [Fact]
    public void Nothing_for_a_craft_that_cannot_be_made_anyway()
    {
        // No ore for the nugget and nowhere to gather it: its step falls short, and only then are the others' crystals got.
        var bags = Bags();
        bags[GoldOre] = 0;
        Assert.Empty(Missing(Tools(), 2, bags));
        Assert.Equal(18, Assert.Single(Missing(Tools(), 3, bags, null, (2, StepState.Failed))).Amount);
        // Your level is too low for the crystals.
        Assert.Empty(Missing(Tools(), 2, Bags(), _ => null));
        // The nugget failed, so the hatchet can't be made: no fire crystals for it, but the scythe's are got.
        bags = Bags();
        bags[Fire] = 0;
        bags[Deepgold] = 4;
        bags[Lumber] = 2;
        bags[Whetstone] = 1;
        GatherNode? Any(uint i) => i is Fire or Wind ? Forest : null;
        Assert.Empty(Missing(Tools(), 6, bags, Any, (2, StepState.Failed)));
        Assert.Equal((Fire, 6), Assert.Single(Missing(Tools(), 7, bags, Any, (2, StepState.Failed), (6, StepState.Failed))) is var l ? (l.Item, l.Amount) : default);
    }

    // The two tools alone, planned when the bags held their parts.
    private static RunFile ToolsOnly() => Tools() with { Steps = new[] { Craft("s1", Hatchet, 1, 4322), Craft("s2", Scythe, 1, 4333) } };

    private static PartRecipe? Parts(uint item) => item switch
    {
        Stonegold => new PartRecipe(3827, "GSM", 71, 1),
        Whetstone => new PartRecipe(3838, "GSM", 71, 1),
        Deepgold => new PartRecipe(3817, "BSM", 71, 1),
        Lumber => new PartRecipe(3812, "CRP", 71, 1),
        _ => null,
    };

    [Fact]
    public void Parts_another_run_used_are_made_again()
    {
        // The nuggets are gone: 4 made for both tools, from the sand and ore in the bags and fire crystals gathered.
        var bags = new Dictionary<uint, int> { [Stonegold] = 1, [Lumber] = 2, [Whetstone] = 1, [Earth] = 10, [Fire] = 12, [Sand] = 16, [CopperOre] = 4 };
        GatherNode? Crystals(uint i) => i is Fire or Wind ? Forest : null;
        var plan = Plan(ToolsOnly(), 0, bags, Crystals, Parts);
        var made = Assert.Single(plan.Crafts);
        Assert.Equal((Deepgold, 4, 4, 4, 3817u, "BSM"), (made.Line.Item, made.Line.Amount, made.Line.Need, made.Crafts, made.Recipe, made.Job));
        Assert.Equal((Fire, 24, 36), Assert.Single(plan.Lines) is var l ? (l.Item, l.Amount, l.Need) : default);
        Assert.Empty(plan.Unmet);

        // Sand for 2 only, and none to be got: the nuggets aren't begun.
        bags[Sand] = 8;
        plan = Plan(ToolsOnly(), 0, bags, Crystals, Parts);
        Assert.Empty(plan.Crafts);
        Assert.Contains(Deepgold, plan.Unmet);
        // Sand that can be gathered: it is.
        plan = Plan(ToolsOnly(), 0, bags, i => i == Sand ? Forest : Crystals(i), Parts);
        Assert.Equal(new[] { (Sand, 8), (Fire, 24) }, plan.Lines.Select(x => (x.Item, x.Amount)).OrderByDescending(x => x.Item));
        Assert.Single(plan.Crafts);
    }

    [Fact]
    public void A_part_whose_craft_failed_is_left_to_retry()
    {
        var bags = Bags();
        bags[Wind] = 24;
        bags[Deepgold] = 0;
        Assert.Empty(Plan(Tools(), 6, bags, null, Parts, (4, StepState.Failed)).Crafts);
        Assert.Empty(Plan(Tools(), 6, bags, null, Parts, (4, StepState.Skipped)).Crafts);
    }

    [Fact]
    public void The_run_makes_the_rest_of_a_part_it_makes_some_of()
    {
        // 2 nuggets counted on besides the 2 it makes, and gone: 2 more, with the recipe the run has.
        var run = Tools() with { Steps = Tools().Steps.Select(s => s.Id == "s5" ? s with { Job = "BSM", Crafts = 2, Lines = new[] { new RunLine(Deepgold, 2, 4) } } : s).ToList() };
        var bags = Bags();
        bags[Wind] = 24;
        var made = Assert.Single(Plan(run, 2, bags).Crafts);
        Assert.Equal((Deepgold, 2, 2, 3817u), (made.Line.Item, made.Line.Amount, made.Line.Need, made.Recipe));
        // Those made, its own step makes its 2.
        Assert.Equal(2, StepMath.CraftsLeft(run.Steps[4], 2));
    }

    [Fact]
    public void Parts_are_made_in_order_and_whole_syntheses()
    {
        // A tool of 3 rods; a rod is 2 ingots, made 3 at a time from an ore each.
        const uint Tool = 900, Rod = 800, Ingot = 700, Ore = 600;
        IReadOnlyList<(uint, int)> Of(uint r) => r switch { 1 => new[] { (Rod, 3) }, 2 => new[] { (Ingot, 2) }, 3 => new[] { (Ore, 1) }, _ => Array.Empty<(uint, int)>() };
        var steps = new[] { Craft("s1", Tool, 1, 1) };
        MaterialsPlan At(int ore, Func<uint, GatherNode?> node) => Materials.Missing(steps, new[] { StepState.Running }, 0, i => i == Ore ? ore : 0, _ => 0, Of, node,
            i => i switch { Rod => new PartRecipe(2, "CRP", 1, 1), Ingot => new PartRecipe(3, "BSM", 1, 3), _ => null });
        var plan = At(0, i => i == Ore ? Forest : null);
        Assert.Equal(new[] { (Ingot, 2, 6), (Rod, 3, 3) }, plan.Crafts.Select(c => (c.Line.Item, c.Crafts, c.Line.Amount)));
        Assert.Equal((Ore, 2), Assert.Single(plan.Lines) is var l ? (l.Item, l.Amount) : default);
        Assert.Empty(At(0, _ => null).Crafts);
        // Two recipes that need each other: neither, and it ends.
        plan = Materials.Missing(steps, new[] { StepState.Running }, 0, _ => 0, _ => 0, r => r switch { 1 => new[] { (Rod, 3) }, 2 => new[] { (Ingot, 1) }, _ => new[] { (Rod, 1) } },
            _ => null, i => i switch { Rod => new PartRecipe(2, "CRP", 1, 1), Ingot => new PartRecipe(3, "BSM", 1, 1), _ => null });
        Assert.Empty(plan.Crafts);
    }

    [Fact]
    public void What_a_retainer_was_short_of_can_be_told_to_be_got_later()
    {
        // The withdrawal in hand brought 4 of the 8 logs: the crafts' logs are used and can be gathered, or not.
        var run = Tools() with { Steps = Tools().Steps.Select(s => s.Id == "s2" ? new RunStep("s2", RunStepKind.Withdraw, new[] { new RunLine(Log, 8, 8) }) : s).ToList() };
        var bags = Bags();
        bags[Log] = 4;
        bags[Wind] = 24;
        var plan = Plan(run, 2, bags, i => i == Log ? Forest : null, null, (1, StepState.Running));
        Assert.True(plan.Used.Contains(Log) && !plan.Unmet.Contains(Log));
        Assert.Contains(Log, Plan(run, 2, bags, _ => null, null, (1, StepState.Running)).Unmet);
        Assert.DoesNotContain(Earth, plan.Unmet);
        Assert.DoesNotContain(1u, plan.Used);
    }

    [Fact]
    public void They_are_gathered_right_before_the_craft_and_again_after_a_reload()
    {
        var timed = new TimedWindow(new[] { 9 }, 180);
        var add = new MaterialGather("s3", new[] { new RunLine(Wind, 24, 24) { Job = "BTN", Zone = "Central Shroud" }, new RunLine(GoldOre, 1, 1) { Job = "MIN", Zone = "Eastern Thanalan", Timed = timed } });
        add = add with { Crafts = new[] { new RunStep(string.Empty, RunStepKind.Craft, new[] { new RunLine(Deepgold, 2, 2) }) { Recipe = 3817, Job = "BSM", Crafts = 2 } } };
        var run = Materials.Apply(Tools(), add);
        Assert.Equal("s3-c1", run.Steps[4].Id);
        run = run with { Steps = run.Steps.Where(s => s.Id != "s3-c1").ToList() };
        add = add with { Crafts = null };
        Assert.Equal(new[] { "s1", "s2", "s3-g1", "s3-g2", "s3" }, run.Steps.Take(5).Select(s => s.Id));
        Assert.Equal(new[] { Wind, GoldOre }, run.Steps.Skip(2).Take(2).Select(s => s.Line.Item));
        Assert.Equal("s3-g3", Materials.Apply(run, add).Steps[4].Id);
        Assert.Same(run, Materials.Apply(run, add with { Before = "s99" }));

        // Kept with the run.
        var folder = Path.Combine(Path.GetTempPath(), "gl-materials-" + Guid.NewGuid().ToString("N"));
        try
        {
            var id = Guid.NewGuid();
            var record = new RunRecord();
            record.Materials.Add(add);
            record.Materials.Add(new MaterialGather("s8", Array.Empty<RunLine>(), new[] { new RunStep(string.Empty, RunStepKind.Craft, new[] { new RunLine(Deepgold, 2, 2) }) { Recipe = 3817, Job = "BSM", Crafts = 2 } }));
            new RunStore(folder, (e, _) => throw e).Put(id, record);
            var kept = new RunStore(folder, (e, _) => throw e).Get(id)!.Materials;
            var part = Materials.Apply(Tools(), kept[1]).Steps[7];
            Assert.Equal(("s8-c1", Deepgold, 2, 3817u, "BSM"), (part.Id, part.Line.Item, part.Crafts, part.Recipe, part.Job));
            var back = kept[0];
            var again = Materials.Apply(Tools(), back);
            Assert.Equal(run.Steps.Select(s => (s.Id, s.Line.Item, s.Line.Amount, s.Line.Need, s.Line.Zone)), again.Steps.Select(s => (s.Id, s.Line.Item, s.Line.Amount, s.Line.Need, s.Line.Zone)));
            Assert.Equal((9, 180), (again.Steps[3].Line.Timed!.Spawns[0], again.Steps[3].Line.Timed!.Duration));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_node_your_level_reaches_and_one_open_all_day_first()
    {
        var timed = new GatherNode("MIN", 50, "B", new TimedWindow(new[] { 9 }, 180));
        var nodes = new[] { timed, new GatherNode("BTN", 26, "C", null) };
        Assert.Equal("C", Materials.Best(nodes, new Dictionary<string, int> { ["MIN"] = 90, ["BTN"] = 90 })!.Zone);
        Assert.Equal("B", Materials.Best(nodes, new Dictionary<string, int> { ["MIN"] = 90, ["BTN"] = 15 })!.Zone);
        Assert.Null(Materials.Best(nodes, new Dictionary<string, int> { ["MIN"] = 15 }));
        var recipes = new[] { new PartRecipe(1, "BSM", 50, 1), new PartRecipe(2, "ARM", 40, 1) };
        Assert.Equal(2u, Materials.Best(recipes, new Dictionary<string, int> { ["BSM"] = 90, ["ARM"] = 90 })!.Id);
        Assert.Null(Materials.Best(recipes, new Dictionary<string, int> { ["BSM"] = 49 }));
    }
}
