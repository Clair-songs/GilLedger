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
/// time, before the run goes home: at the same prices, and within the same gil. Food and medicine aren't: they're
/// bought where you are.
/// </summary>
public sealed partial class RunEngine
{
    /// <summary>The boards read for each item since the step began.</summary>
    private readonly HashSet<(uint Item, string World)> boardsRead = new();

    /// <summary>The worlds tried past the planned ones.</summary>
    private readonly List<string> alsoTried = new();

    /// <summary>What was listed only above the run's price: asked about (<see cref="AskOverLimit"/>) once no other world has it for less.</summary>
    private readonly Dictionary<uint, (RunLine Line, List<InGame.BoardListing> Fits)> tooDear = new();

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
        offers = null;
        goesHome = false;
    }

    /// <summary>A step's market lines for an item: another world buys for them all, at their highest price and with what's left of their gil.</summary>
    private static List<RunLine> LinesFor(RunStep step, uint item) => step.Lines.Where(l => l.Item == item && !l.Consumable).ToList();

    private long PriceLimit(IReadOnlyCollection<RunLine> lines) => AnyPrice ? MarketRule.NoLimit : lines.Max(l => l.MaxPrice);

    private long GilLeft(IReadOnlyCollection<RunLine> lines) =>
        AnyPrice ? MarketRule.NoLimit : lines.Sum(l => MarketRule.LineBudget(l.Amount, l.MaxPrice) - lineSpent.GetValueOrDefault(l));

    /// <summary>What the step still wants, each with the line that says how many your bags should hold in the end.</summary>
    private List<(StillWanted Want, RunLine Line)> WantedElsewhere(RunStep step)
    {
        var left = Math.Min(MarketRule.MarketLeft(GilCap, RunSpent, config.MarketCeiling, MarketSpent), InGame.Gil());
        return step.Lines.Where(l => !l.Consumable).GroupBy(l => l.Item).Select(g =>
        {
            var lines = g.ToList();
            var last = lines.MaxBy(l => l.Need)!;
            return (new StillWanted(g.Key, StepMath.Missing(step.Kind, last, Have(last)), last.Hq, PriceLimit(lines), Math.Min(GilLeft(lines), left)), last);
        }).Where(w => w.Item1.Missing > 0).ToList();
    }

    /// <summary>Whether another world may still be tried for any of these items.</summary>
    private bool MayLookElsewhere(params uint[] items) =>
        config.TryOtherWorlds && alsoTried.Count < Elsewhere.MostWorlds && File is { } file
        && Elsewhere.Places(file).Any(p => items.Any(i => !boardsRead.Contains((i, p))));

    /// <summary>The last board is closed: what's still missing is looked for at vendors, then on another world, or, when there's none left to try, asked about.</summary>
    private StepOutcome BoardsDone(RunStep step)
    {
        // Any price pressed since something was too dear: its boards count as not read.
        if (AnyPrice && tooDear.Count > 0)
        {
            boardsRead.RemoveWhere(b => tooDear.ContainsKey(b.Item));
            tooDear.Clear();
        }
        var wanted = WantedElsewhere(step);
        if (wanted.Count == 0) return StepOutcome.Done;
        // A vendor first, for gil, scrips or tomestones: a fixed price, and none run out.
        if (GoToVendors(step, wanted.Select(w => w.Line))) return StepOutcome.Done;
        var items = wanted.Select(w => w.Want.Item).ToArray();
        if (!MayLookElsewhere(items)) return NowhereElse(step);
        segments.Insert(segment + 1, new Part($"Looking on other worlds for {string.Join(", ", items.Select(InGame.ItemName))}", () => ElsewhereSteps(step), HelperNames.Ledger));
        return StepOutcome.Done;
    }

    /// <summary>No other world is left to try: at any price, a vendor dearer than the run's price is, then what's too dear is asked about.</summary>
    private StepOutcome NowhereElse(RunStep step) =>
        GoToVendors(step, WantedElsewhere(step).Select(w => w.Line), true) ? StepOutcome.Done : AskTooDear(step);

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
                offers ??= Universalis.OffersAsync(Elsewhere.Places(file), wanted.Select(w => w.Want.Item).ToList());
                if (!offers.IsCompleted) return StepOutcome.Waiting;
                if (!offers.IsCompletedSuccessfully)
                {
                    Services.Log.Warning(offers.Exception, "Gil Ledger couldn't ask Universalis");
                    Say(HelperNames.Ledger, "Universalis didn't answer, so no other world is tried.");
                    return NowhereElse(step);
                }
                var here = InGame.CurrentWorld();
                var reach = new Dictionary<string, bool>();
                bool MayTry(uint item, string world)
                {
                    if (boardsRead.Contains((item, world))) return false;
                    if (!reach.TryGetValue(world, out var can)) reach[world] = can = world == here || Travel.CanVisit(world) == true;
                    return can;
                }
                if (Elsewhere.Next(wanted.Select(w => w.Want).ToList(), offers.Result, MayTry) is not { } next)
                {
                    Say(HelperNames.Ledger, $"No other world the run may buy on has {(wanted.Count == 1 ? "it" : "them")} listed{(AnyPrice ? string.Empty : " within the run's prices")}.");
                    return NowhereElse(step);
                }
                alsoTried.Add(next.World);
                Say(HelperNames.Ledger, $"{next.World} has {string.Join(", ", next.Items.Select(InGame.ItemName))} listed, says Universalis: trying there.");
                segments.InsertRange(segment + 1, BoardParts(step, next.World, wanted.Where(w => next.Items.Contains(w.Want.Item)).Select(w => w.Line).ToList(), true, true));
                AddHome(next.World);
                return StepOutcome.Done;
            },
        },
    };
}
