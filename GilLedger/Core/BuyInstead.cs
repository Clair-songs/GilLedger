using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace GilLedger.Core;

/// <summary>
/// Gathering that gets nowhere: GatherBuddy Reborn keeps freeing itself on the way to a node it can't reach (up on an
/// island where you can't fly, or under water) and nothing comes to your bags. Pure, so it's tested.
/// </summary>
public sealed class GatherStall
{
    /// <summary>How long it may try with nothing gathered. Waiting for a timed node to open doesn't count.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    /// <summary>How often it must have freed itself meanwhile, the last time no longer than <see cref="Recent"/> ago: a long way there isn't getting nowhere.</summary>
    public const int Frees = 3;

    public static readonly TimeSpan Recent = TimeSpan.FromMinutes(1);

    /// <summary>The most one look counts for: the time the step wasn't looked at (GatherBuddy Reborn restarting, say) isn't trying.</summary>
    private static readonly TimeSpan MostEach = TimeSpan.FromSeconds(5);

    private DateTime? last;
    private TimeSpan tried, freedAt;
    private int frees;
    private bool freeing;

    /// <summary>A gather step begins.</summary>
    public void Begin()
    {
        last = null;
        Reset();
    }

    private void Reset()
    {
        tried = freedAt = TimeSpan.Zero;
        frees = 0;
        freeing = false;
    }

    /// <summary>One look at it: whether it's been getting nowhere for <see cref="Limit"/>.</summary>
    /// <param name="got">Something was gathered since the last look, or you're at a node.</param>
    /// <param name="waiting">It waits for a node to open: not trying.</param>
    /// <param name="status">What it says it's doing.</param>
    public bool Look(DateTime utc, bool got, bool waiting, string? status)
    {
        var passed = last is { } l && utc > l ? utc - l : TimeSpan.Zero;
        last = utc;
        if (got)
        {
            Reset();
            return false;
        }
        if (waiting) return false;
        tried += passed < MostEach ? passed : MostEach;
        // (Its words: "Advanced unstuck in progress!".)
        var now = status?.Contains("unstuck", StringComparison.OrdinalIgnoreCase) == true;
        if (now)
        {
            if (!freeing) frees++;
            freedAt = tried;
        }
        freeing = now;
        return tried >= Limit && frees >= Frees && tried - freedAt <= Recent;
    }
}

/// <summary>
/// Gathering with nothing to walk with: GatherBuddy Reborn's navigation plugin is off or gone (its setting still on
/// vnavmesh, say), so it waits at once for you to walk to the nodes yourself, and says so. Pure, so it's tested.
/// </summary>
public sealed class NoNavigation
{
    /// <summary>How long it may say so, with nothing gathered and you standing still: walking to the nodes yourself is fine.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>Going further than this is walking, in yalms.</summary>
    public const float Walked = 3f;

    private DateTime? since;
    private Vector3 at;

    /// <summary>A gather step begins.</summary>
    public void Begin() => since = null;

    /// <summary>One look at it: whether it's been waiting for you to walk for <see cref="Limit"/>.</summary>
    /// <param name="got">Something was gathered since the last look, or you're at a node.</param>
    /// <param name="status">What it says it's doing.</param>
    public bool Look(DateTime utc, bool got, string? status, Vector3 me)
    {
        // (Its words: "Waiting for Gathering Point... (No Nav Mode)".)
        if (got || status?.Contains("No Nav Mode", StringComparison.OrdinalIgnoreCase) != true)
        {
            since = null;
            return false;
        }
        if (since is { } s && Vector3.Distance(me, at) <= Walked) return utc - s >= Limit;
        since = utc;
        at = me;
        return false;
    }
}

/// <summary>An item a gather step couldn't get, bought instead: the <see cref="Amount"/> still missing, up to <see cref="Need"/> in your bags.</summary>
/// <param name="From">The gather step's id.</param>
/// <param name="Step">The id of the market step that buys it.</param>
/// <param name="MaxPrice">The most for one, as a market line's.</param>
/// <param name="World">Where it costs the least, or null for the world you're on.</param>
public sealed record BuyAdd(string From, string Step, uint Item, int Amount, int Need, long MaxPrice, string? World);

/// <summary>
/// Buying what can't be gathered: at what price, and the run made again with the item bought in place of gathered.
/// Pure, so it's tested.
/// </summary>
public static class BuyInstead
{
    /// <summary>A price when no world is known to list it: any listing is past it, so the run asks you at the board.</summary>
    public const long Ask = 1;

    /// <summary>
    /// Where to buy it and the most to give for one: the price of the listings it takes and 15%, as the site plans a
    /// market line, with room for a stack bigger than needed (a listing is sold whole). Within the gil left when it can
    /// be; else past it, and the board step asks you. Null when nobody lists it.
    /// </summary>
    public static (string World, long MaxPrice)? Price(uint item, int missing, long gilLeft, IReadOnlyDictionary<uint, List<Offer>> offers, Func<uint, string, bool> mayTry, string here)
    {
        var any = new StillWanted(item, missing, false, MarketRule.NoLimit, MarketRule.NoLimit);
        if ((Elsewhere.Next(new[] { any with { GilLeft = gilLeft } }, offers, mayTry, here) ?? Elsewhere.Next(new[] { any }, offers, mayTry, here)) is not { } best) return null;
        var there = Elsewhere.Taken(any, offers[item].Where(o => o.World == best.World));
        var got = there.Sum(o => o.Quantity);
        if (got < missing) there.AddRange(Elsewhere.Taken(any with { Missing = missing - got }, offers[item].Where(o => o.World != best.World && mayTry(item, o.World))));
        var each = Math.Max(there.Max(o => (long)o.UnitPrice), (there.Sum(o => (long)o.UnitPrice * o.Quantity) + missing - 1) / missing);
        return (best.World, (each * 115 + 99) / 100);
    }

    /// <summary>
    /// The market step to buy with: one already added for these gather steps and not begun yet, so one trip gets it all,
    /// else a new one's id ("s7-b1").
    /// </summary>
    public static string StepFor(RunFile file, IReadOnlyList<StepState> states, int gather, IReadOnlyCollection<BuyAdd> before)
    {
        var after = GatherOrder.Block(file.Steps, gather).End + 1;
        for (var i = after; i < file.Steps.Count && before.Any(b => b.Step == file.Steps[i].Id); i++)
            if (states[i] == StepState.Waiting) return file.Steps[i].Id;
        var n = 1;
        while (file.Steps.Any(s => s.Id == $"{file.Steps[gather].Id}-b{n}")) n++;
        return $"{file.Steps[gather].Id}-b{n}";
    }

    /// <summary>
    /// The run with the item bought instead: its gather lines are left with nothing to gather, and a market step after
    /// the gather steps in that row (the rest is gathered first) buys it.
    /// </summary>
    public static RunFile Apply(RunFile file, BuyAdd add)
    {
        var steps = file.Steps.ToList();
        var from = steps.FindIndex(s => s.Id == add.From && s.Kind == RunStepKind.Gather);
        if (from < 0 || add.Amount <= 0) return file;
        steps[from] = steps[from] with { Lines = steps[from].Lines.Select(l => l.Item == add.Item ? l with { Amount = 0, Need = 0 } : l).ToList() };
        var line = new RunLine(add.Item, add.Amount, add.Need) { MaxPrice = add.MaxPrice, World = add.World };
        var at = steps.FindIndex(s => s.Id == add.Step);
        if (at >= 0) steps[at] = steps[at] with { Lines = steps[at].Lines.Append(line).ToList() };
        else
        {
            // (After any added there before.)
            var after = GatherOrder.Block(steps, from).End + 1;
            while (after < steps.Count && steps[after].Kind == RunStepKind.Market && steps[after].Id.Contains("-b", StringComparison.Ordinal)) after++;
            steps.Insert(after, new RunStep(add.Step, RunStepKind.Market, new[] { line }));
        }
        return file with { Steps = steps };
    }
}
