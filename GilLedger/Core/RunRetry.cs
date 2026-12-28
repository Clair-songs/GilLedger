using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>
/// Retry (the Run tab): the steps to do again when one that failed is asked for again, and, for a run that has
/// ended (the site takes nothing more for it), a new run of just those. Pure, so it's tested.
/// </summary>
public static class RunRetry
{
    /// <summary>
    /// The failed step (<paramref name="stepId"/>; null: every failed step) and, before it, the steps that failed to
    /// get what it's made of. In a run that <paramref name="ended"/>, those it never came to as well.
    /// In the run's order; empty when nothing of it failed.
    /// </summary>
    public static List<int> Steps(IReadOnlyList<RunStep> steps, IReadOnlyList<StepState> states, string? stepId,
        Func<uint, IReadOnlyList<(uint Item, int Amount)>> ingredients, bool ended = false)
    {
        var found = new SortedSet<int>();
        void Take(int index)
        {
            if (!found.Add(index) || steps[index].Kind != RunStepKind.Craft) return;
            var parts = ingredients(steps[index].Recipe).Select(p => p.Item).ToHashSet();
            for (var i = 0; i < index; i++)
                if (steps[i].Kind != RunStepKind.Entrust && steps[i].Lines.Any(l => parts.Contains(l.Item))
                    && (states[i] == StepState.Failed || (ended && states[i] is StepState.Waiting or StepState.Running)))
                    Take(i);
        }
        for (var i = 0; i < steps.Count; i++)
            if (states[i] == StepState.Failed && (stepId == null || steps[i].Id == stepId)) Take(i);
        return found.ToList();
    }

    /// <summary>
    /// A craft step tried again: for what it was short of when it failed (<paramref name="shortBy"/>) on top of what your
    /// bags hold now, never past what it was planned for. What it made before it failed may be used up by now.
    /// </summary>
    public static RunStep Left(RunStep step, int have, int shortBy)
    {
        if (step.Kind != RunStepKind.Craft || have + shortBy >= step.Line.Need) return step;
        return step with { Lines = new[] { step.Line with { Need = have + shortBy } } };
    }

    /// <summary>The run with these steps' needs (<see cref="RunRecord.Needs"/>) in place of their own.</summary>
    public static RunFile WithNeeds(RunFile run, IReadOnlyDictionary<string, int> needs) => needs.Count == 0 ? run : run with
    {
        Steps = run.Steps.Select(s => s.Kind == RunStepKind.Craft && needs.TryGetValue(s.Id, out var need)
            ? s with { Lines = new[] { s.Line with { Need = need } } } : s).ToList(),
    };

    /// <summary>
    /// A new run of <paramref name="which"/> steps of one that ended, as the site's Carry on in a new run makes it: each
    /// line still goes until your bags hold its need, so nothing already bought or made is done twice. It says it's the
    /// rest of that run (<see cref="RunFile.RestOf"/>) only when it has every step not done: the site's Carry on in a new
    /// run goes away then.
    /// </summary>
    /// <param name="spent">What the run spent of its gil (consumables left out): the rest is what this one may.</param>
    /// <param name="consumablesSpent">And of its gil for consumables.</param>
    public static RunFile Make(RunFile run, IReadOnlyList<StepState> states, IReadOnlyCollection<int> which, long spent, long consumablesSpent, Guid id, DateTime now)
    {
        const string tail = " (rest)";
        var steps = which.OrderBy(i => i).Select(i => run.Steps[i]).Where(s => !Consumables.Adds(s)).Select((s, i) => s with { Id = $"s{i + 1}" }).ToList();
        var name = RunAgain.Name(run.Name);
        if (name.Length > 80 - tail.Length) name = name[..(80 - tail.Length)].TrimEnd();
        return run with
        {
            Id = id.ToString(),
            Name = name + tail,
            CreatedAt = RunProgress.Iso(now),
            RestOf = Enumerable.Range(0, run.Steps.Count).All(i => states[i] == StepState.Done || which.Contains(i) || Consumables.Adds(run.Steps[i])) ? run.Id : null,
            Continues = true,
            MaxGil = steps.Any(s => s.Kind is RunStepKind.Market or RunStepKind.Vendor) ? Math.Max(0, run.MaxGil - spent) : 0,
            ConsumablesGil = Consumables.GilLeft(run.ConsumablesGil, consumablesSpent),
            Steps = steps,
            Estimate = RunEstimate.None,
        };
    }
}
