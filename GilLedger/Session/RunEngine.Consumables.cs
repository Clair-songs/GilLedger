using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>
/// The food, medicine and manuals Artisan uses for the run's crafts. A run sent with Buy consumables if needed
/// (<see cref="RunFile.ConsumablesGil"/>) buys what's missing on the market: with the run's first market step, else
/// right before the craft that lacks it; on the other worlds the run may buy on too, when yours has it only past what's
/// left of that gil. Any run pauses before a craft Artisan would refuse for want of them.
/// </summary>
public sealed partial class RunEngine
{
    /// <summary>What went on consumables, of <see cref="MarketSpent"/>: against their own gil, not the run's.</summary>
    public long ConsumablesSpent { get; private set; }

    /// <summary>What went on the run's own purchases.</summary>
    private long RunSpent => Math.Max(0, Spent - ConsumablesSpent);

    /// <summary>What's left of the gil for consumables.</summary>
    private long ConsumablesLeft => Math.Max(0, (File?.ConsumablesGil ?? 0) - ConsumablesSpent);

    /// <summary>The most for consumables: the gil of their own, or no end once <see cref="foodPastGil"/>.</summary>
    private long FoodCap => foodPastGil ? MarketRule.NoLimit : File?.ConsumablesGil ?? 0;

    /// <summary>What a listing of them may cost now: what's left of that, of your market ceiling and of your gil.</summary>
    private long FoodGilLeft => Math.Min(MarketRule.MarketLeft(FoodCap, ConsumablesSpent, config.MarketCeiling, MarketSpent), InGame.Gil());

    /// <summary>Why food or medicine wasn't bought: too dear for the gil left for it, or not listed in the quality Artisan uses.</summary>
    private string NotEaten(IReadOnlyCollection<RunLine> lines)
    {
        static long CostOf(Offer o) => MarketRule.Cost(o.UnitPrice, o.Quantity, o.Tax);
        var dear = lines.Select(l => (Line: l, Offers: foodSeen.Where(s => s.Key.Item == l.Item && s.Key.Hq == l.Hq).SelectMany(s => s.Value).ToList())).Where(d => d.Offers.Count > 0)
            .Select(d => (d.Line, Least: d.Offers.MinBy(CostOf)!)).ToList();
        if (dear.Count == 0) return " (none listed in the quality Artisan uses). Buy them yourself and Resume, or Skip.";
        var words = string.Join("; ", dear.Select(d => $"the cheapest listing of {(d.Line.Hq ? "HQ " : string.Empty)}{InGame.ItemName(d.Line.Item)} is {d.Least.Quantity} for {CostOf(d.Least):N0} gil on {d.Least.World}"));
        var ceilingLeft = MarketRule.MarketLeft(MarketRule.NoLimit, 0, config.MarketCeiling, MarketSpent);
        return $": {words}, and {Consumables.TooDear(dear.Min(d => CostOf(d.Least)), Math.Max(0, FoodCap - ConsumablesSpent), ceilingLeft, InGame.Gil(), AnyPrice)}";
    }

    private bool BuysConsumables => File is { ConsumablesGil: > 0 } && !kept.NoConsumables;

    /// <summary>It was said that Artisan's settings can't be read (once a run).</summary>
    private bool unreadSaid;

    private static string NameOf(Consumable c) => (c.Hq ? "HQ " : string.Empty) + InGame.ItemName(c.Item);

    /// <summary>A craft step's consumables as Artisan is set (none when it can't be read: Artisan crafts as it's set).</summary>
    private CraftConsumables ConsumablesOf(RunStep step)
    {
        if (step.Kind != RunStepKind.Craft) return CraftConsumables.None;
        if (Artisan.ConsumablesOf(step.Recipe) is not { } set)
        {
            if (BuysConsumables && !unreadSaid)
            {
                unreadSaid = true;
                Say(HelperNames.Ledger, "Artisan's food and medicine settings couldn't be read (another version?), so no food or medicine will be bought: have what it uses in your bags.");
            }
            return CraftConsumables.None;
        }
        var (level, canQuick) = InGame.RecipeInfo(step.Recipe);
        return Consumables.Of(set, step.Job is { } job ? PlayerReader.JobLevels().GetValueOrDefault(job) : 0, level, canQuick);
    }

    /// <summary>What Artisan would refuse this craft for: not in your bags, and none up. None when its materials aren't there either (Artisan says so).</summary>
    private List<Consumable> Lacking(RunStep step, CraftConsumables wants) =>
        InGame.RecipeIngredients(step.Recipe).Any(p => InGame.BagCount(p.Item) < p.Amount) ? new()
        : wants.Items.Where(c => InGame.Held(c) == 0 && InGame.SecondsLeft(c) <= Consumables.AlmostOut).ToList();

    /// <summary>How many more of each the crafts still to do take than you have.</summary>
    private List<(Consumable Item, int Count)> ConsumablesShort()
    {
        if (File is not { } file) return new();
        var crafts = file.Steps.Where((s, i) => s.Kind == RunStepKind.Craft && states[i] is StepState.Waiting or StepState.Running)
            .Select(s => (StepMath.CraftsLeft(s, Have(s.Line)), ConsumablesOf(s).Items)).ToList();
        return Consumables.Uses(crafts, InGame.SecondsLeft, InGame.SecondsOf)
            .Select(u => (u.Key, u.Value - InGame.Held(u.Key))).Where(u => u.Item2 > 0).ToList();
    }

    /// <summary>Puts a step that buys what's short right before step <paramref name="index"/> and begins it. False when there's nothing to buy.</summary>
    private bool BuyConsumablesBefore(int index)
    {
        if (!BuysConsumables || File is not { } file) return false;
        var buy = ConsumablesShort().Where(s => InGame.OnBoard(s.Item.Item)).ToList();
        if (buy.Count == 0) return false;
        var step = new ConsumableBuy { Id = Consumables.NewId(file), Before = file.Steps[index].Id };
        var need = new Dictionary<uint, int>();
        foreach (var (c, n) in buy)
        {
            need[c.Item] = need.GetValueOrDefault(c.Item, InGame.BagCount(c.Item)) + n;
            step.Lines.Add(new ConsumableLine { Item = c.Item, Amount = n, Need = need[c.Item], Hq = c.Hq });
        }
        if (states[index] == StepState.Running) states[index] = StepState.Waiting;
        kept.Consumables.Add(step);
        StepsAdded(Consumables.Apply(file, step));
        Keep();
        Say(HelperNames.Ledger, $"The remaining crafts need {string.Join(", ", buy.Select(b => $"{b.Count} more × {NameOf(b.Item)}"))} than you have: buying what's missing (up to {ConsumablesLeft:N0} gil{(AnyPrice ? ", or past it if no world has it for that" : string.Empty)}).");
        BeginStep(index);
        return true;
    }

    /// <summary>
    /// Whether a craft step may begin: Artisan has the consumables it won't craft without. Else they're bought first,
    /// or the run pauses saying what's missing.
    /// </summary>
    private bool ConsumablesReady(RunStep step)
    {
        var wants = ConsumablesOf(step);
        var lacking = Lacking(step, wants);
        if (lacking.Count == 0 || BuyConsumablesBefore(StepIndex)) return lacking.Count == 0;
        if (!wants.Stops) return true;
        var names = string.Join(", ", lacking.Select(NameOf));
        var rest = File is { ConsumablesGil: > 0 }
            ? kept.NoConsumables ? "You skipped buying them." : "The market board doesn't sell them."
            : "To have the run buy them, tick Buy consumables if needed in the site's planner.";
        StepProblem($"Artisan is set to use {names} for {InGame.ItemName(step.Line.Item)}, and you have none. Get some and Resume, or Skip. {rest}");
        return false;
    }

    /// <summary>Artisan stopped because its consumables ran out: the step starts again, which gets more or pauses.</summary>
    private bool ConsumablesRanOut(RunStep step)
    {
        var wants = ConsumablesOf(step);
        if (!wants.Stops || Lacking(step, wants).Count == 0) return false;
        HaltStep();
        BeginStep(StepIndex);
        return true;
    }
}
