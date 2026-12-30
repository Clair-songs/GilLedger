using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GilLedger.Core;

/// <summary>
/// Something a market step still has to get, when buying it would go past the gil agreed: what it costs on
/// the market, and whether it can be gathered instead (null <see cref="NotGathered"/>) and how long that takes.
/// </summary>
public sealed record OverItem(uint Item, int Missing, long Cost, GatherNode? Node, string? NotGathered, double Minutes, DateTime? OpensAt)
{
    public bool CanGather => Node != null && NotGathered == null;
}

/// <summary>
/// The question when a market step would go past the gil agreed (or a line's price): what's left and what
/// it costs (<see cref="Cost"/>, against <see cref="Left"/> of the <see cref="Agreed"/>), and gathering
/// what can be instead: <see cref="Minutes"/> in all, <see cref="WaitMinutes"/> of it waiting for
/// timed nodes (<see cref="WaitFor"/>'s, or 0 when that's more than one wait).
/// </summary>
public sealed record OverLimit(int Id, string StepId, uint Item, long Cost, long Left, long Agreed, IReadOnlyList<OverItem> Items,
    double Minutes, double WaitMinutes, uint WaitFor)
{
    public IEnumerable<OverItem> Gatherable => Items.Where(i => i.CanGather);

    /// <summary>The market's price of what would be gathered.</summary>
    public long Saves => Gatherable.Sum(i => i.Cost);
}

/// <summary>An item a market step gathers instead: the <see cref="Amount"/> still missing, up to <see cref="Need"/> in your bags.</summary>
public sealed record GatherAdd(uint Item, int Amount, int Need);

/// <summary>
/// Gathering what a market step would go past the gil agreed for: how long it takes (the site planner's
/// model: a few seconds an item, a minute a node, a minute to reach each zone, and a timed node's window
/// waited for), and the run made again with those items gathered in place of bought.
/// </summary>
public static class GatherInstead
{
    public const double PickMinutes = 0.07, NodeMinutes = 1, ZoneMinutes = 1;

    /// <summary>About what one timed window gives.</summary>
    public const int WindowItems = 20;

    /// <summary>Minutes at the node(s) for <paramref name="count"/> of an item (no travel, no waiting).</summary>
    public static double Minutes(int count, GatherNode node) => count * PickMinutes + Visits(count, node) * NodeMinutes;

    /// <summary>Visits to its node: one, or one for each window a timed one takes.</summary>
    private static int Visits(int count, GatherNode node) => node.Timed != null ? Math.Max(1, (count + WindowItems - 1) / WindowItems) : 1;

    private static string WindowKey(string? zone, TimedWindow w) =>
        $"{zone}|{string.Join(",", w.Spawns)}|{w.Duration.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>
    /// Real minutes to gather them all from <paramref name="utc"/>, as the run would: the nodes that aren't
    /// timed together, each timed window on its own, whichever opens soonest first, and a node that's used up again at its next
    /// window. With the minutes of it spent waiting, and the item waited for when it's one window of one node (else 0).
    /// </summary>
    public static (double Total, double Wait, uint WaitFor) Time(IReadOnlyList<(uint Item, int Count, GatherNode Node)> items, DateTime utc)
    {
        // (Minutes: of one visit. From: when the node is there again.)
        var groups = new List<(TimedWindow? Window, double Minutes, uint First, int Visits, DateTime From)>();
        var open = items.Where(i => i.Node.Timed == null).ToList();
        if (open.Count > 0)
            groups.Add((null, open.Sum(i => Minutes(i.Count, i.Node)) + open.Select(i => i.Node.Zone ?? string.Empty).Distinct().Count() * ZoneMinutes, open[0].Item, 1, utc));
        foreach (var g in items.Where(i => i.Node.Timed != null).GroupBy(i => WindowKey(i.Node.Zone, i.Node.Timed!)))
        {
            var visits = g.Max(i => Visits(i.Count, i.Node));
            groups.Add((g.First().Node.Timed, g.Sum(i => Minutes(i.Count, i.Node)) / visits + ZoneMinutes, g.First().Item, visits, utc));
        }
        double t = 0, wait = 0;
        var waits = 0;
        uint waitFor = 0;
        while (groups.Count > 0)
        {
            var at = utc.AddMinutes(t);
            (double Wait, DateTime Closes) Opens(TimedWindow? w, DateTime from)
            {
                if (w == null) return (0, from);
                var start = from > at ? from : at;
                var (opens, closes, isOpen) = Eorzea.NextWindow(w, start);
                return (((isOpen ? start : opens) - at).TotalMinutes, closes);
            }
            var i = Enumerable.Range(0, groups.Count).MinBy(n => Opens(groups[n].Window, groups[n].From).Wait);
            var next = groups[i];
            var (wt, closes) = Opens(next.Window, next.From);
            if (wt > 0)
            {
                waits++;
                waitFor = next.First;
            }
            wait += wt;
            t += wt + next.Minutes;
            if (next.Visits > 1) groups[i] = next with { Visits = next.Visits - 1, From = closes };
            else groups.RemoveAt(i);
        }
        return (t, wait, waits == 1 ? waitFor : 0);
    }

    /// <summary>
    /// The question for a market step: each item it still has to get, at the price of its listings here for
    /// <paramref name="item"/> (<paramref name="liveCost"/>, for how many) and the run's prices for the rest, and whether
    /// you can gather it now (its node, your level for its job, GatherBuddy Reborn there).
    /// </summary>
    public static OverLimit Build(int id, RunStep step, Func<RunLine, int> have, uint item, Func<int, long>? liveCost, long agreed, long spent,
        IReadOnlyDictionary<string, int> levels, bool gatherer, DateTime utc)
    {
        var items = new List<OverItem>();
        foreach (var g in step.Lines.GroupBy(l => l.Item))
        {
            // The lines' needs add up, one world after another: the last says what your bags should hold.
            var last = g.OrderBy(l => l.Need).Last();
            var bags = have(last);
            var missing = StepMath.Missing(step.Kind, last, bags);
            if (missing <= 0) continue;
            long cost = 0;
            foreach (var l in g)
            {
                var part = Math.Clamp(l.Need - Math.Max(bags, l.Need - l.Amount), 0, Math.Max(0, l.Amount));
                cost += MarketRule.LineBudget(part, l.MaxPrice);
            }
            if (g.Key == item && liveCost != null) cost = liveCost(missing);
            // Only miners' and botanists' nodes: GatherBuddy Reborn's lists take those.
            var node = g.Select(l => l.Gather).FirstOrDefault(n => n is { Job: "MIN" or "BTN" });
            string? why = node == null ? "can't be gathered"
                : !gatherer ? "GatherBuddy Reborn isn't installed"
                : levels.GetValueOrDefault(node.Job) < node.Level ? $"your {node.Job} is level {levels.GetValueOrDefault(node.Job)} (it needs {node.Level})"
                : null;
            DateTime? opens = null;
            if (node?.Timed is { } w)
            {
                var (at, _, isOpen) = Eorzea.NextWindow(w, utc);
                if (!isOpen) opens = at;
            }
            items.Add(new OverItem(g.Key, missing, cost, node, why, node != null ? Minutes(missing, node) : 0, opens));
        }
        var (total, wait, waitFor) = Time(items.Where(i => i.CanGather).Select(i => (i.Item, i.Missing, i.Node!)).ToList(), utc);
        return new OverLimit(id, step.Id, item, items.Sum(i => i.Cost), Math.Max(0, agreed - spent), agreed, items, total, wait, waitFor);
    }

    /// <summary>What gathering instead adds: each gatherable item's missing amount, up to what its market lines would have made your bags hold.</summary>
    public static List<GatherAdd> Adds(RunStep step, OverLimit over) =>
        over.Gatherable.Select(i => new GatherAdd(i.Item, i.Missing, step.Lines.Where(l => l.Item == i.Item).Select(l => l.Need).DefaultIfEmpty(i.Missing).Max())).ToList();

    /// <summary>
    /// The run with a market step's items gathered instead: their market lines are left with nothing to buy,
    /// and gather steps right after it (after any it had already) get them, the nodes that aren't timed in
    /// one step and each timed window in its own (as the site plans them).
    /// </summary>
    public static RunFile Apply(RunFile file, string stepId, IReadOnlyList<GatherAdd> adds)
    {
        var at = -1;
        for (var i = 0; i < file.Steps.Count; i++)
            if (file.Steps[i].Id == stepId) at = i;
        if (at < 0 || file.Steps[at].Kind != RunStepKind.Market || adds.Count == 0) return file;
        var market = file.Steps[at];
        var nodes = new Dictionary<uint, GatherNode>();
        foreach (var l in market.Lines)
            if (l.Gather is { } n && adds.Any(a => a.Item == l.Item)) nodes.TryAdd(l.Item, n);
        var gathered = adds.Where(a => a.Amount > 0 && nodes.ContainsKey(a.Item))
            .Select(a => new RunLine(a.Item, a.Amount, a.Need) { Job = nodes[a.Item].Job, Zone = nodes[a.Item].Zone, Timed = nodes[a.Item].Timed })
            .ToList();
        if (gathered.Count == 0) return file;
        var added = Steps(file, stepId, gathered);
        var steps = file.Steps.ToList();
        steps[at] = market with { Lines = market.Lines.Select(l => nodes.ContainsKey(l.Item) ? l with { Amount = 0, Need = 0 } : l).ToList() };
        var after = at + 1;
        while (after < steps.Count && steps[after].Id.StartsWith(stepId + "-g", StringComparison.Ordinal)) after++;
        steps.InsertRange(after, added);
        return file with { Steps = steps };
    }

    /// <summary>
    /// Gather steps for these lines, to add to the run: the nodes that aren't timed in one, each timed window in its own.
    /// Their ids are <paramref name="stepId"/>'s with "-g1", "-g2" and so on, those the run doesn't have yet.
    /// </summary>
    public static List<RunStep> Steps(RunFile file, string stepId, IReadOnlyList<RunLine> gathered)
    {
        var ids = file.Steps.Select(s => s.Id).ToHashSet();
        var k = 1;
        string NewId()
        {
            while (!ids.Add($"{stepId}-g{k}")) k++;
            return $"{stepId}-g{k}";
        }
        var added = new List<RunStep>();
        var open = gathered.Where(l => l.Timed == null).ToList();
        if (open.Count > 0) added.Add(new RunStep(NewId(), RunStepKind.Gather, open));
        foreach (var g in gathered.Where(l => l.Timed != null).GroupBy(l => WindowKey(l.Zone, l.Timed!)))
            added.Add(new RunStep(NewId(), RunStepKind.Gather, g.ToList()));
        return added;
    }

    /// <summary>The choices made, kept in Settings so a reload makes the same run again: "s2|5121:6:6,12597:9:9;…".</summary>
    public static string Save(IEnumerable<(string StepId, IReadOnlyList<GatherAdd> Adds)> batches) =>
        string.Join(";", batches.Select(b => b.StepId + "|" + string.Join(",", b.Adds.Select(a =>
            string.Create(CultureInfo.InvariantCulture, $"{a.Item}:{a.Amount}:{a.Need}")))));

    public static List<(string StepId, IReadOnlyList<GatherAdd> Adds)> Load(string? text)
    {
        var batches = new List<(string, IReadOnlyList<GatherAdd>)>();
        foreach (var b in (text ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var bar = b.IndexOf('|');
            if (bar <= 0) continue;
            var adds = new List<GatherAdd>();
            foreach (var a in b[(bar + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = a.Split(':');
                if (p.Length == 3 && uint.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out var item)
                    && int.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var amount)
                    && int.TryParse(p[2], NumberStyles.None, CultureInfo.InvariantCulture, out var need))
                    adds.Add(new GatherAdd(item, amount, need));
            }
            if (adds.Count > 0) batches.Add((b[..bar], adds));
        }
        return batches;
    }
}
