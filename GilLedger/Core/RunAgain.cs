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
    /// crafts; an entrust leaves its amount with a retainer.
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
        foreach (var s in run.Steps)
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
        };
    }
}
