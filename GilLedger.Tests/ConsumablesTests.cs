using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Xunit;

// A stand-in for Artisan 5.0.4.0, shaped as ArtisanDirect finds it (the same names, kinds and access).
namespace Artisan
{
    public class Configuration
    {
        public Dictionary<uint, CraftingLogic.RecipeConfig> RecipeConfigs = new();
        public bool AbortIfNoFoodPot = true;
        public bool QuickSynthMode = false;
        public bool UseConsumablesQuickSynth = false;
        public int ConsumableLevelGapDifference = 10;
        public CraftingLogic.RecipeConfig DefaultConsumables = new() { requiredFood = 1, requiredPotion = 1, requiredManual = 1, requiredSquadronManual = 1, requiredFoodHQ = false, requiredPotionHQ = false };
    }

    public class Artisan
    {
        internal static Artisan P = null!;
        internal Configuration Config = new();

        public static Configuration Start()
        {
            P = new Artisan();
            return P.Config;
        }
    }
}

namespace Artisan.CraftingLogic
{
    public class RecipeConfig
    {
        public uint requiredFood, requiredPotion, requiredManual, requiredSquadronManual;
        public bool requiredFoodHQ = true, requiredPotionHQ = true;

        private static RecipeConfig Default => global::Artisan.Artisan.P.Config.DefaultConsumables;

        public uint RequiredFood => requiredFood == 0 ? Default.requiredFood : requiredFood;
        public uint RequiredPotion => requiredPotion == 0 ? Default.requiredPotion : requiredPotion;
        public uint RequiredManual => requiredManual == 0 ? Default.requiredManual : requiredManual;
        public uint RequiredSquadronManual => requiredSquadronManual == 0 ? Default.requiredSquadronManual : requiredSquadronManual;
        public bool RequiredFoodHQ => requiredFood == 0 ? Default.requiredFoodHQ : requiredFoodHQ;
        public bool RequiredPotionHQ => requiredPotion == 0 ? Default.requiredPotionHQ : requiredPotionHQ;
    }
}

namespace GilLedger.Tests
{
    public class ConsumablesTests
    {
        private const uint Steak = 44091, Soup = 44096, Tea = 44169;
        private static readonly Consumable HqSteak = new(Steak, true, ConsumableKind.Food);
        private static readonly Consumable HqSoup = new(Soup, true, ConsumableKind.Food);
        private static readonly Consumable HqTea = new(Tea, true, ConsumableKind.Medicine);
        private static readonly ArtisanDirect Direct = new(() => new[] { typeof(global::Artisan.Artisan).Assembly });

        private static Dictionary<Consumable, int> Uses(double left, params (int, Consumable[])[] crafts) =>
            Consumables.Uses(crafts.Select(c => (c.Item1, (IReadOnlyList<Consumable>)c.Item2)), _ => left, c => c.Kind == ConsumableKind.Medicine ? 900 : 1800);

        [Fact]
        public void Artisans_settings_are_read_by_recipe()
        {
            var config = global::Artisan.Artisan.Start();
            config.RecipeConfigs[36065] = new() { requiredFood = Steak };
            Assert.Equal(new ArtisanConsumables(Steak, true, 0, false, 0, 0, true, 10, false), Direct.Read(36065));
            // A recipe without settings goes by the defaults: none, then a tea of normal quality.
            Assert.Equal(new ArtisanConsumables(0, false, 0, false, 0, 0, true, 10, false), Direct.Read(1));
            config.DefaultConsumables.requiredPotion = Tea;
            config.AbortIfNoFoodPot = false;
            config.QuickSynthMode = true;
            Assert.Equal(new ArtisanConsumables(0, false, Tea, false, 0, 0, false, 10, true), Direct.Read(1));
        }

        [Fact]
        public void Another_Artisan_says_what_it_misses()
        {
            Assert.Throws<InvalidOperationException>(() => new ArtisanDirect(() => Array.Empty<System.Reflection.Assembly>()).Read(1));
            Assert.Throws<MissingMemberException>(() => new ArtisanDirect(() => new[] { typeof(string).Assembly }).Read(1));
        }

        [Fact]
        public void Easy_and_quick_crafts_use_none()
        {
            var set = new ArtisanConsumables(Steak, true, Tea, false, 0, 0, true, 10, false);
            var wants = Consumables.Of(set, 100, 100, true);
            Assert.True(wants.Stops);
            Assert.Equal(new[] { HqSteak, new Consumable(Tea, false, ConsumableKind.Medicine) }, wants.Items);
            Assert.NotEmpty(Consumables.Of(set, 100, 90, false).Items);
            Assert.Empty(Consumables.Of(set, 100, 89, false).Items);
            Assert.Empty(Consumables.Of(set with { QuickWithout = true }, 100, 100, true).Items);
            Assert.NotEmpty(Consumables.Of(set with { QuickWithout = true }, 100, 100, false).Items);
        }

        [Fact]
        public void As_many_as_the_crafts_take()
        {
            // The run it's for: 7, 10 and 17 crafts, 28 that want nothing, then 16 more. 78 × 55 s.
            Assert.Equal(3, Uses(0, (34, new[] { HqSteak }), (28, Array.Empty<Consumable>()), (16, new[] { HqSteak }))[HqSteak]);
            Assert.Equal(1, Uses(0, (1, new[] { HqSteak }))[HqSteak]);
            Assert.Empty(Uses(0, (5, Array.Empty<Consumable>())));
            // One up already lasts for the first of them.
            Assert.Empty(Uses(1000, (5, new[] { HqSteak })));
            Assert.Equal(1, Uses(5, (5, new[] { HqSteak }))[HqSteak]);
            // A medicine lasts half as long, beside the food.
            var both = Uses(0, (30, new[] { HqSteak, HqTea }));
            Assert.Equal((1, 2), (both[HqSteak], both[HqTea]));
            // Two foods take each other's place.
            var turns = Uses(0, (1, new[] { HqSteak }), (1, new[] { HqSoup }), (1, new[] { HqSteak }));
            Assert.Equal((2, 1), (turns[HqSteak], turns[HqSoup]));
        }

        [Fact]
        public void The_step_that_buys_them_goes_before_its_step_and_survives_a_reload()
        {
            var run = RunFile.Parse(RunFileTests.Sample) with { ConsumablesGil = 10_000 };
            var before = run.Steps[2].Id;
            var buy = new ConsumableBuy { Id = Consumables.NewId(run), Before = before, Lines = { new ConsumableLine { Item = Steak, Amount = 3, Need = 4, Hq = true } } };
            var with = Consumables.Apply(run, buy);
            Assert.Equal(run.Steps.Count + 1, with.Steps.Count);
            Assert.Equal((RunStepKind.Market, before), (with.Steps[2].Kind, with.Steps[3].Id));
            Assert.True(Consumables.Adds(with.Steps[2]));
            Assert.False(Consumables.Adds(with.Steps[3]));
            Assert.Equal(new RunLine(Steak, 3, 4, true) { Consumable = true }, with.Steps[2].Line);
            Assert.Equal("consumables-2", Consumables.NewId(with));
            Assert.Same(with, Consumables.Apply(with, buy));

            var record = System.Text.Json.JsonSerializer.Deserialize<RunRecord>(System.Text.Json.JsonSerializer.Serialize(new RunRecord { Consumables = { buy }, ConsumablesSpent = 7 }))!;
            var again = Consumables.Apply(run, Assert.Single(record.Consumables));
            Assert.Equal(with.Steps[2].Line, again.Steps[2].Line);
            Assert.Equal(7, record.ConsumablesSpent);

            // On the step after it when the plugin went: still there when what was added is forgotten.
            var steps = with.Steps.Select((s, i) => new ProgressStep(s.Id, i < 3 ? StepState.Done : StepState.Waiting, 0, 1)).ToList();
            var progress = new RunProgress(RunStatus.Paused, 3, steps, 0, null, DateTime.UtcNow, Array.Empty<ProgressLog>());
            Assert.Equal(3, RunPickup.Restore(with, progress).Step);
            Assert.Equal(2, RunPickup.Restore(run, progress).Step);
        }

        [Fact]
        public void Their_gil_is_read_and_written_back()
        {
            var json = System.Text.Json.Nodes.JsonNode.Parse(RunFileTests.Sample)!.AsObject();
            Assert.Equal(0, RunFile.From(json).ConsumablesGil);
            Assert.False(RunFile.From(json).ToJson().ContainsKey("consumablesGil"));
            json["consumablesGil"] = 10_000;
            var run = RunFile.From(RunFile.From(json).ToJson());
            Assert.Equal((10_000, run.MaxGil + 10_000), (run.ConsumablesGil, run.Agreed));
            var p = new RunProgress(RunStatus.Running, 0, Array.Empty<ProgressStep>(), 900, null, DateTime.UtcNow, Array.Empty<ProgressLog>()) { ConsumablesSpent = 400 };
            Assert.Equal(400, RunProgress.From(p.ToJson())!.ConsumablesSpent);
        }

        [Fact]
        public void The_rest_of_a_run_still_looks_for_them_when_their_gil_is_used_up()
        {
            Assert.Equal((0, 0), (Consumables.GilLeft(0, 0), Consumables.GilLeft(0, 50)));
            Assert.Equal((300, 1, 1), (Consumables.GilLeft(500, 200), Consumables.GilLeft(500, 500), Consumables.GilLeft(500, 9_000)));
        }

        [Fact]
        public void Buying_at_any_price_is_suggested_only_when_it_would_help()
        {
            const string any = "buy at any price";
            // Past their own limit: it helps, unless the run does so already.
            Assert.Equal("3,703 gil is left for food and medicine. Buy them yourself and Resume, buy at any price, or Skip.", Consumables.TooDear(47_234, 3_703, MarketRule.NoLimit, 800_000, false));
            Assert.DoesNotContain(any, Consumables.TooDear(47_234, 3_703, MarketRule.NoLimit, 800_000, true));
            // Your own gil is short, whatever the limit says.
            Assert.Equal("you have 2,000 gil. Buy them yourself and Resume, or Skip.", Consumables.TooDear(47_234, 3_703, MarketRule.NoLimit, 2_000, false));
            Assert.DoesNotContain(any, Consumables.TooDear(47_234, 3_703, MarketRule.NoLimit, 20_000, false));
            // So is your market ceiling.
            Assert.Contains("5 gil is left for food and medicine (your market ceiling in Settings).", Consumables.TooDear(47_234, 3_703, 5, 800_000, false));
            Assert.DoesNotContain(any, Consumables.TooDear(47_234, 3_703, 20_000, 800_000, false));
        }
    }

    public class RunRetryTests
    {
        // Lapis (1) and lumber (2), a ring of both (3), felt (4), a shirt of felt (5).
        private static RunStep Craft(string id, uint item, uint recipe) => new(id, RunStepKind.Craft, new[] { new RunLine(item, 1, 1) }) { Recipe = recipe, Crafts = 1 };
        private static readonly RunStep[] Steps =
        {
            new("s1", RunStepKind.Market, new[] { new RunLine(9, 4, 4) { MaxPrice = 10 } }),
            Craft("s2", 1, 101), Craft("s3", 2, 102), Craft("s4", 3, 103), Craft("s5", 4, 104), Craft("s6", 5, 105),
        };

        private static IReadOnlyList<(uint, int)> Parts(uint recipe) => recipe switch
        {
            101 or 102 or 104 => new[] { (9u, 1) },
            103 => new[] { (1u, 2), (2u, 2) },
            105 => new[] { (4u, 1) },
            _ => Array.Empty<(uint, int)>(),
        };

        private const StepState D = StepState.Done, F = StepState.Failed, W = StepState.Waiting, R = StepState.Running;

        [Fact]
        public void A_failed_step_comes_with_the_failed_ones_its_made_of()
        {
            var states = new[] { D, F, F, F, D, F };
            Assert.Equal(new[] { 1, 2, 3 }, RunRetry.Steps(Steps, states, "s4", Parts));
            Assert.Equal(new[] { 1 }, RunRetry.Steps(Steps, states, "s2", Parts));
            Assert.Equal(new[] { 5 }, RunRetry.Steps(Steps, states, "s6", Parts));
            Assert.Equal(new[] { 1, 2, 3, 5 }, RunRetry.Steps(Steps, states, null, Parts));
            Assert.Empty(RunRetry.Steps(Steps, states, "s5", Parts));
            Assert.Empty(RunRetry.Steps(Steps, states, "nope", Parts));
        }

        [Fact]
        public void An_ended_run_takes_the_parts_it_never_came_to()
        {
            var states = new[] { W, W, D, F, W, W };
            Assert.Equal(new[] { 3 }, RunRetry.Steps(Steps, states, "s4", Parts));
            Assert.Equal(new[] { 0, 1, 3 }, RunRetry.Steps(Steps, states, "s4", Parts, ended: true));
        }

        [Fact]
        public void Retried_steps_come_right_after_the_one_in_hand_and_the_run_goes_on_from_there()
        {
            // On s5; s2 and s3 asked for again, s4 left failed.
            var states = new[] { D, W, W, F, R, W };
            states[4] = D;
            Assert.Equal(1, GatherOrder.After(states, 4));
            states[1] = D;
            Assert.Equal(2, GatherOrder.After(states, 1));
            states[2] = F;
            Assert.Equal(5, GatherOrder.After(states, 2));
            states[5] = D;
            Assert.Equal(-1, GatherOrder.After(states, 5));
        }

        [Fact]
        public void A_retried_craft_makes_only_what_it_was_short_of()
        {
            var lapis = new RunStep("s2", RunStepKind.Craft, new[] { new RunLine(1, 7, 7) }) { Recipe = 101, Crafts = 7 };
            int Makes(int have, int shortBy) => StepMath.CraftsLeft(RunRetry.Left(lapis, have, shortBy), have);
            // 3 of 7 made: 4 left, whether those 3 are still there, used since, or some of each.
            Assert.Equal((4, 4, 4), (Makes(3, 4), Makes(0, 4), Makes(1, 4)));
            // None made: all of them; bought by hand meanwhile: none.
            Assert.Equal((7, 0, 2), (Makes(0, 7), Makes(7, 7), Makes(5, 7)));
            Assert.Same(lapis, RunRetry.Left(lapis, 3, 4));
            Assert.Same(Steps[0], RunRetry.Left(Steps[0], 0, 1));

            // The same after a reload.
            var run = RunFile.Parse(RunFileTests.Sample) with { Steps = new[] { Steps[0], lapis } };
            var again = RunRetry.WithNeeds(run, new Dictionary<string, int> { ["s2"] = 4, ["gone"] = 1 });
            Assert.Equal((4, 4), (again.Steps[0].Line.Need, again.Steps[1].Line.Need));
            Assert.Equal(7, again.Steps[1].Line.Amount);
            Assert.Same(run.Steps[0], again.Steps[0]);
        }

        [Fact]
        public void What_a_run_may_spend_in_words()
        {
            var run = RunFile.Parse(RunFileTests.Sample) with { MaxGil = 0 };
            Assert.Equal("no gil agreed", run.AgreedWords);
            Assert.Equal("up to 10 gil for food and medicine", (run with { ConsumablesGil = 10 }).AgreedWords);
            Assert.Equal("up to 5 gil agreed", (run with { MaxGil = 5 }).AgreedWords);
            Assert.Equal("up to 5 gil agreed, and up to 10 for food and medicine", (run with { MaxGil = 5, ConsumablesGil = 10 }).AgreedWords);
            Assert.Equal("buying at any price", (run with { AnyPrice = true }).AgreedWords);
        }

        [Fact]
        public void The_new_run_has_just_those_steps_and_the_gil_left()
        {
            var run = RunFile.Parse(RunFileTests.Sample) with { Name = new string('x', 90), MaxGil = 1_000, ConsumablesGil = 500, Steps = Steps };
            var id = Guid.NewGuid();
            var made = RunRetry.Make(run, new[] { D, F, D, F, D, D }, new[] { 3, 1 }, 400, 200, id, DateTime.UtcNow);
            Assert.Equal((id, run.Id), (made.Guid, made.RestOf));
            Assert.Equal(new[] { ("s1", 101u), ("s2", 103u) }, made.Steps.Select(s => (s.Id, s.Recipe)));
            Assert.Equal(80, made.Name.Length);
            Assert.EndsWith(" (rest)", made.Name);
            Assert.Equal((0, 300), (made.MaxGil, made.ConsumablesGil));
            Assert.Equal(600, RunRetry.Make(run, new[] { F, F, D, D, D, D }, new[] { 0, 1 }, 400, 900, id, DateTime.UtcNow).MaxGil);
            Assert.Equal(1, RunRetry.Make(run, new[] { F, F, D, D, D, D }, new[] { 0, 1 }, 400, 900, id, DateTime.UtcNow).ConsumablesGil);
            // Steps never come to (or skipped) are left out: the run isn't the rest, so the site still offers that.
            Assert.Null(RunRetry.Make(run, new[] { D, F, W, F, D, D }, new[] { 3, 1 }, 0, 0, id, DateTime.UtcNow).RestOf);
            Assert.Null(RunRetry.Make(run, new[] { D, F, StepState.Skipped, F, D, D }, new[] { 3, 1 }, 0, 0, id, DateTime.UtcNow).RestOf);
            // It reads back as the site will hold it; run again, it's no one's rest.
            Assert.Equal(run.Id, RunFile.From(made.ToJson()).RestOf);
            Assert.Null(RunAgain.Make(made, id, DateTime.UtcNow, _ => 0, _ => Array.Empty<(uint, int)>()).RestOf);
        }
    }
}
