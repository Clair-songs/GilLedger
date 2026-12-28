using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GilLedger.Core;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>
/// What a market step's own worlds ran out of (or list only above the run's price), looked for at vendors
/// (<see cref="GoToVendors"/>), then on the others the run may buy on (<see cref="Core.Elsewhere"/>), one world at a
/// time, before the run goes home: at the same prices, and within the same gil. Food and medicine for the crafts are
/// too (not at vendors), within the gil of their own. At any price the run goes past all of these only once no world has
/// it within them, and then where it costs the least (<see cref="AtAnyPrice"/>).
/// </summary>
public sealed partial class RunEngine
{
    /// <summary>The boards read for each item since the step began.</summary>
    private readonly HashSet<(uint Item, string World)> boardsRead = new();

    /// <summary>The worlds tried past the planned ones.</summary>
    private readonly List<string> alsoTried = new();

    /// <summary>What was listed only above the run's price: asked about (<see cref="AskOverLimit"/>) once no other world has it for less.</summary>
    private readonly Dictionary<uint, (RunLine Line, List<InGame.BoardListing> Fits)> tooDear = new();

    /// <summary>What the boards read still list, past the run's prices or the gil for food (none, when a board has none): at any price the cheapest of it is gone back to, and it's said when the run pauses for want of food.</summary>
    private readonly Dictionary<(uint Item, string World, bool Hq), List<Offer>> listed = new();

    /// <summary>What's still wanted may go past the run's prices, and food and medicine past the gil of their own: the run buys at any price, and no world has it within them.</summary>
    private bool pastPrices;

    /// <summary>How many worlds were tried past the planned ones, in this look (<see cref="pastPrices"/> begins another).</summary>
    private int worldsTried;

    private Task<Dictionary<uint, List<Offer>>>? offers;

    /// <summary>The step has a part that goes home at its end.</summary>
    private bool goesHome;

    private void ForgetElsewhere()
    {
        boardsRead.Clear();
        alsoTried.Clear();
        vendorTried.Clear();
        alsoVendors.Clear();
        tooDear.Clear();
        listed.Clear();
        pastPrices = false;
        worldsTried = 0;
        offers = null;
        goesHome = false;
    }

    /// <summary>A step's market lines for an item: another world buys for them all, at their highest price and with what's left of their gil.</summary>
    private static List<RunLine> LinesFor(RunStep step, uint item) => step.Lines.Where(l => l.Item == item && !l.Consumable).ToList();

    private bool PastPrices => AnyPrice && pastPrices;

    private long PriceLimit(IReadOnlyCollection<RunLine> lines) => PastPrices ? MarketRule.NoLimit : lines.Max(l => l.MaxPrice);

    private long GilLeft(IReadOnlyCollection<RunLine> lines) =>
        PastPrices ? MarketRule.NoLimit : lines.Sum(l => MarketRule.LineBudget(l.Amount, l.MaxPrice) - lineSpent.GetValueOrDefault(l));

    /// <summary>What the step still wants, each with the line that says how many your bags should hold in the end.</summary>
    private List<(StillWanted Want, RunLine Line)> WantedElsewhere(RunStep step)
    {
        var left = Math.Min(MarketRule.MarketLeft(GilCap, RunSpent, config.MarketCeiling, MarketSpent), InGame.Gil());
        return step.Lines.GroupBy(l => (l.Item, Food: l.Consumable, Hq: l.Consumable && l.Hq)).Select(g =>
        {
            var lines = g.ToList();
            var last = lines.MaxBy(l => l.Need)!;
            if (last.Consumable)
                return (new StillWanted(last.Item, StepMath.Missing(step.Kind, last, Have(last)), last.Hq, MarketRule.NoLimit, FoodGilLeft, true), last);
            return (new StillWanted(last.Item, StepMath.Missing(step.Kind, last, Have(last)), last.Hq, PriceLimit(lines), Math.Min(GilLeft(lines), left)), last);
        }).Where(w => w.Item1.Missing > 0).ToList();
    }

    /// <summary>Whether another world may still be tried for any of these items (at any price, one whose board was read is too).</summary>
    private bool MayLookElsewhere(params uint[] items) =>
        (config.TryOtherWorlds || PastPrices) && worldsTried < Elsewhere.MostWorlds && File is { } file
        && Elsewhere.Places(file).Any(p => items.Any(i => !boardsRead.Contains((i, p))));

    /// <summary>The last board is closed: what's still missing is looked for at vendors, then on another world, or, when there's none left to try, asked about.</summary>
    private StepOutcome BoardsDone(RunStep step)
    {
        // Any price pressed since something was too dear: nothing to ask (AtAnyPrice goes back for it).
        if (AnyPrice) tooDear.Clear();
        var wanted = WantedElsewhere(step);
        if (wanted.Count == 0) return StepOutcome.Done;
        // A vendor first, for gil, scrips or tomestones: a fixed price, and none run out.
        if (GoToVendors(step, wanted.Select(w => w.Line))) return StepOutcome.Done;
        var items = wanted.Select(w => w.Want.Item).ToArray();
        if (!MayLookElsewhere(items)) return NowhereElse(step);
        segments.Insert(segment + 1, new Part($"Looking on other worlds for {string.Join(", ", items.Select(InGame.ItemName))}", () => ElsewhereSteps(step), HelperNames.Ledger));
        return StepOutcome.Done;
    }

    /// <summary>
    /// No other world is left to try. At any price: a vendor dearer than the run's price, when no listing is known to cost
    /// less, then the cheapest listings there are. Else what's too dear is asked about.
    /// </summary>
    private StepOutcome NowhereElse(RunStep step) =>
        GoToVendors(step, WantedElsewhere(step).Select(w => w.Line), true) || AtAnyPrice(step) ? StepOutcome.Done : AskTooDear(step);

    /// <summary>
    /// At any price, what no world has within the run's prices (food and medicine: within the gil of their own): looked for
    /// once more without them where it costs the least, the boards read already too. False when there's nothing to look for
    /// (or it was done).
    /// </summary>
    private bool AtAnyPrice(RunStep step)
    {
        if (!AnyPrice || pastPrices) return false;
        var wanted = WantedElsewhere(step);
        if (wanted.Count == 0) return false;
        pastPrices = true;
        worldsTried = 0;
        var items = wanted.Select(w => w.Want.Item).ToHashSet();
        var names = string.Join(", ", items.Select(InGame.ItemName));
        boardsRead.RemoveWhere(b => items.Contains(b.Item));
        Say(HelperNames.Ledger, $"No world has {names} within {(wanted.All(w => w.Line.Consumable) ? "the gil for food and medicine" : "the run's prices")}. The run buys at any price, so it goes past that, where it costs the least.");
        segments.Insert(segment + 1, new Part($"Looking for the cheapest {names}", () => ElsewhereSteps(step), HelperNames.Ledger));
        return true;
    }

    /// <summary>At any price, whether a vendor dearer than the run's price is worth going to: no listing known (Universalis' and the boards read) gets it all for less.</summary>
    private bool WorthItsPrice(RunStep step, RunLine line, VendorOffer vendor)
    {
        // (The cheapest listings were tried, and it's still missing.)
        if (vendor.Currency != 0 || pastPrices) return true;
        var missing = StepMath.Missing(step.Kind, line, Have(line));
        var known = Elsewhere.WithSeen(offers is { IsCompletedSuccessfully: true } o ? o.Result : new Dictionary<uint, List<Offer>>(), listed);
        var (got, cost) = Elsewhere.Cheapest(new StillWanted(line.Item, missing, line.Hq, MarketRule.NoLimit, InGame.Gil()), known);
        return got < missing || (long)vendor.Price * missing <= cost;
    }

    /// <summary>The question about what was listed only above the run's price, now that no other world has it for less (none: carry on).</summary>
    private StepOutcome AskTooDear(RunStep step)
    {
        foreach (var (line, fits) in tooDear.Values)
            if (LinesFor(step, line.Item).Any(l => !StepMath.LineDone(step.Kind, l, Have(l)))) return AskOverLimit(step, line, fits);
        return StepOutcome.Done;
    }

    private List<Step> ElsewhereSteps(RunStep step) => new()
    {
        new Step
        {
            Label = "Ask Universalis which world has it",
            Timeout = TimeSpan.FromSeconds(75),
            OnTimeout = StepStatus.Done,
            Run = () =>
            {
                if (File is not { } file) return StepOutcome.Done;
                var wanted = WantedElsewhere(step);
                // (Off in Settings, only the boards read already are looked at, at any price.)
                offers ??= config.TryOtherWorlds ? Universalis.OffersAsync(Elsewhere.Places(file), wanted.Select(w => w.Want.Item).ToList())
                    : Task.FromResult(new Dictionary<uint, List<Offer>>());
                if (!offers.IsCompleted) return StepOutcome.Waiting;
                if (!offers.IsCompletedSuccessfully)
                {
                    Services.Log.Warning(offers.Exception, "Gil Ledger couldn't ask Universalis");
                    Say(HelperNames.Ledger, "Universalis didn't answer, so no other world is tried.");
                    offers = Task.FromResult(new Dictionary<uint, List<Offer>>());
                    if (!pastPrices) return NowhereElse(step);
                }
                var known = PastPrices ? Elsewhere.WithSeen(offers.Result, listed) : offers.Result;
                var here = InGame.CurrentWorld();
                var reach = new Dictionary<string, bool>();
                bool MayTry(uint item, string world)
                {
                    if (boardsRead.Contains((item, world))) return false;
                    if (!reach.TryGetValue(world, out var can)) reach[world] = can = world == here || Travel.CanVisit(world) == true;
                    return can;
                }
                if (Elsewhere.Next(wanted.Select(w => w.Want).ToList(), known, MayTry, here) is not { } next)
                {
                    Say(HelperNames.Ledger, $"No other world the run may buy on has {(wanted.Count == 1 ? "it" : "them")} listed{(PastPrices ? " for the gil you have" : wanted.All(w => w.Want.Exact) ? " within the gil for food and medicine" : " within the run's prices")}.");
                    return NowhereElse(step);
                }
                worldsTried++;
                if (!alsoTried.Contains(next.World)) alsoTried.Add(next.World);
                Say(HelperNames.Ledger, next.Items.All(i => listed.Any(s => s.Key.Item == i && s.Key.World == next.World && s.Value.Count > 0))
                    ? $"{next.World} has the cheapest {string.Join(", ", next.Items.Select(InGame.ItemName))}: buying there."
                    : $"{next.World} has {string.Join(", ", next.Items.Select(InGame.ItemName))} listed, says Universalis: trying there.");
                segments.InsertRange(segment + 1, BoardParts(step, next.World, wanted.Where(w => next.Items.Contains(w.Want.Item)).Select(w => w.Line).ToList(), true, true));
                AddHome(next.World);
                return StepOutcome.Done;
            },
        },
    };
}
