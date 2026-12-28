using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace GilLedger.Core;

/// <summary>
/// Run again (the History tab): a new run made from one that ended, its steps as they were, each line's
/// <see cref="RunLine.Need"/> counted again from what your bags hold now, as the site does it when it sends
/// a run (<c>fill</c> in the site's app.js: change both together).
/// </summary>
public static class RunAgain
{
    private static readonly Regex Tail = new(@" \((rest|copy)\)$", RegexOptions.CultureInvariant);

    /// <summary>The run's name without the site's " (copy)" or " (rest)" at its end.</summary>
    public static string Name(string name)
    {
        var n = Tail.Replace(name.Trim(), string.Empty).Trim();
        return n.Length > 0 ? n : "A run";
    }

    /// <summary>
    /// The new run: a new id, made now, the same steps, each line's need counted from <paramref name="bags"/>
    /// (how many of an item the bags and crystal bag hold) through the steps before it. A craft takes its
    /// ingredients (<paramref name="ingredients"/>: one synthesis's, by recipe; none when not known) times its
    /// crafts; an entrust leaves its amount with a retainer. Materials the run counted on your bags for and that they don't
    /// hold anymore are got too (<see cref="TopUp"/>).
    /// </summary>
    public static RunFile Make(RunFile run, Guid id, DateTime now, Func<uint, int> bags, Func<uint, IReadOnlyList<(uint Item, int Amount)>> ingredients)
    {
        var have = new Dictionary<uint, int>();
        int Get(uint item)
        {
            if (!have.TryGetValue(item, out var n)) have[item] = n = Math.Max(0, bags(item));
            return n;
        }

        var steps = new List<RunStep>();
        foreach (var s in TopUp(run, bags, ingredients).Steps)
        {
            var lines = new List<RunLine>();
            foreach (var l in s.Lines)
            {
                int need;
                if (s.Kind == RunStepKind.Entrust)
                {
                    need = Math.Max(0, Get(l.Item) - l.Amount);
                }
                else
                {
                    if (s.Kind == RunStepKind.Craft)
                        foreach (var (item, amount) in ingredients(s.Recipe))
                            have[item] = Math.Max(0, Get(item) - amount * s.Crafts);
                    need = Get(l.Item) + l.Amount;
                }
                have[l.Item] = need;
                lines.Add(l with { Need = need });
            }
            steps.Add(s with { Lines = lines });
        }

        return run with
        {
            Id = id.ToString(),
            Name = Name(run.Name),
            CreatedAt = RunProgress.Iso(now),
            Steps = steps,
            RestOf = null,
            Continues = false,
        };
    }

    /// <summary>
    /// A run's steps, getting what its crafts use up and your bags don't hold: it was planned when they held more. The last
    /// step that gets an item gets the rest too (not a withdrawal: the retainer may have no more), and a craft that makes
    /// one makes more. Also how many more of what (<c>More</c>), and what's still missing as no step gets it
    /// (<c>Short</c>). The site's <c>topUp</c> (app.js) does the same: change both together.
    /// </summary>
    public static (List<RunStep> Steps, Dictionary<uint, int> More, Dictionary<uint, int> Short) TopUp(RunFile run, Func<uint, int> bags, Func<uint, IReadOnlyList<(uint Item, int Amount)>> ingredients)
    {
        Dictionary<uint, int> used = new(), got = new(), wanted = new(), more = new();
        void Add(Dictionary<uint, int> to, uint item, int n) => to[item] = to.GetValueOrDefault(item) + n;
        void Uses(RunStep craft, int crafts)
        {
            foreach (var (item, amount) in ingredients(craft.Recipe)) Add(used, item, amount * crafts);
        }

        var steps = run.Steps.ToList();
        foreach (var s in steps)
        {
            if (s.Kind == RunStepKind.Craft) Uses(s, s.Crafts);
            if (s.Kind != RunStepKind.Entrust)
                foreach (var l in s.Lines) Add(got, l.Item, l.Amount);
        }
        // What it's for is made on top of what its other crafts use.
        foreach (var t in run.Targets.GroupBy(t => t.Item)) wanted[t.Key] = Math.Min(t.Sum(x => x.Amount), got.GetValueOrDefault(t.Key));
        int Lacks(uint item) => used.TryGetValue(item, out var n) ? n + wanted.GetValueOrDefault(item) - Math.Max(0, bags(item)) - got.GetValueOrDefault(item) : 0;

        // Backwards: what a craft takes more of is got before it.
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            if (steps[i].Kind is RunStepKind.Entrust or RunStepKind.Withdraw) continue;
            for (var j = steps[i].Lines.Count - 1; j >= 0; j--)
            {
                var (s, l) = (steps[i], steps[i].Lines[j]);
                var lacks = Lacks(l.Item);
                if (lacks <= 0) continue;
                var each = s.Kind == RunStepKind.Craft ? StepMath.Yield(s) : s.Kind == RunStepKind.Vendor ? Math.Max(1, l.Gives) : 1;
                var times = (lacks + each - 1) / each;
                var lines = s.Lines.ToList();
                lines[j] = l with { Amount = l.Amount + times * each };
                steps[i] = s with { Lines = lines, Crafts = s.Kind == RunStepKind.Craft ? s.Crafts + times : s.Crafts };
                Add(got, l.Item, times * each);
                Add(more, l.Item, times * each);
                if (s.Kind == RunStepKind.Craft) Uses(s, times);
            }
        }
        return (steps, more, used.Keys.Where(i => Lacks(i) > 0).ToDictionary(i => i, Lacks));
    }

    /// <summary>What <see cref="TopUp"/> changed and what's missing, to say after another sentence; empty when neither.</summary>
    public static string TopUpWords((List<RunStep> Steps, Dictionary<uint, int> More, Dictionary<uint, int> Short) top, Func<uint, string> name)
    {
        string List(Dictionary<uint, int> of) =>
            string.Join(", ", of.Take(4).Select(x => $"{x.Value:N0} × {name(x.Key)}")) + (of.Count > 4 ? $" and {of.Count - 4} more" : string.Empty);
        return (top.More.Count > 0 ? $" Your bags have less than when it was planned, so it also gets {List(top.More)}." : string.Empty)
               + (top.Short.Count > 0 ? $" Your bags are short of {List(top.Short)}, and no step gets that: plan it again on your site." : string.Empty);
    }

    /// <summary>
    /// How far the needs of a run about to start are off, by item: the site counted them from what your bags held the last
    /// time it was told, and more may have come (or gone) since. What the run gets for you counts from what they hold now
    /// (<paramref name="bags"/>), so it gets as many as you asked for. What its crafts use up doesn't: enough for them is
    /// what's wanted, so more in your bags means less to get, and less means more. What's both counts only what came.
    /// Empty for a run that carries on another: its lines go until your bags hold what they say.
    /// </summary>
    public static Dictionary<uint, int> Shift(RunFile run, Func<uint, int> bags, Func<uint, IReadOnlyList<(uint Item, int Amount)>> ingredients)
    {
        var shift = new Dictionary<uint, int>();
        if (run.RestOf != null || run.Continues) return shift;
        var used = new Dictionary<uint, int>();
        var counted = new Dictionary<uint, int>();
        foreach (var s in run.Steps)
        {
            if (s.Kind == RunStepKind.Craft)
                foreach (var (item, amount) in ingredients(s.Recipe))
                    used[item] = used.GetValueOrDefault(item) + amount * s.Crafts;
            // What the site took your bags to hold, by the item's first line.
            foreach (var l in s.Lines)
                counted.TryAdd(l.Item, Math.Max(0, s.Kind == RunStepKind.Entrust ? l.Need + l.Amount : l.Need - l.Amount) + used.GetValueOrDefault(l.Item));
        }
        foreach (var (item, was) in counted)
        {
            var off = Math.Max(0, bags(item)) - was;
            if (used.ContainsKey(item)) off = run.Targets.Any(t => t.Item == item) ? Math.Max(0, off) : 0;
            if (off != 0) shift[item] = off;
        }
        return shift;
    }

    /// <summary>The run with its needs moved by <see cref="Shift"/>.</summary>
    public static RunFile Shifted(RunFile run, IReadOnlyDictionary<uint, int> shift) => shift.Count == 0 ? run : run with
    {
        Steps = run.Steps.Select(s => s with { Lines = s.Lines.Select(l => shift.TryGetValue(l.Item, out var off) ? l with { Need = Math.Max(0, l.Need + off) } : l).ToList() }).ToList(),
    };
}
