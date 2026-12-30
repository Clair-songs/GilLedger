using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>
/// Materials got before a craft because your bags were short of them: the craft step's id, the gather lines, and the parts
/// made (craft steps whose ids don't count: they get their own, <see cref="Materials.Apply"/>).
/// </summary>
public sealed record MaterialGather(string Before, IReadOnlyList<RunLine> Lines, IReadOnlyList<RunStep>? Crafts = null);

/// <summary>A recipe the run may add to make a part: its row, its job, that job's level for it, and how many it makes.</summary>
public sealed record PartRecipe(uint Id, string Job, int Level, int Yield);

/// <summary>What the crafts still to do are short of, and how to get it.</summary>
/// <param name="Lines">What's gathered.</param>
/// <param name="Crafts">The parts made after that, each after those it's made of.</param>
/// <param name="Used">Everything the crafts that can be made take.</param>
/// <param name="Unmet">What of it is short and can't be gathered or made.</param>
public sealed record MaterialsPlan(IReadOnlyList<RunLine> Lines, IReadOnlyList<RunStep> Crafts, IReadOnlySet<uint> Used, IReadOnlySet<uint> Unmet);

/// <summary>
/// Materials the run counted on your bags for and that they don't hold anymore (another run used them): what's missing
/// for the crafts still to do, and the run with it gathered or made first. Pure, so it's tested.
/// </summary>
public static class Materials
{
    /// <summary>
    /// What the craft step at <paramref name="index"/> and the crafts still waiting take that your bags don't hold and no
    /// step still to do gets: gathered, or made from what is. Left alone: what's in a step you skipped, parts whose craft
    /// failed (Retry is for those), and crafts that can't be made whatever is got. Nothing is got when that's so of the
    /// craft at <paramref name="index"/> itself.
    /// </summary>
    /// <param name="have">How many of a line's item count towards it.</param>
    /// <param name="ingredients">What one synthesis takes, by recipe.</param>
    /// <param name="node">Where you can gather an item, or null when you can't.</param>
    /// <param name="recipe">The recipe you can make an item with, or null. (One the run has is taken first.)</param>
    public static MaterialsPlan Missing(IReadOnlyList<RunStep> steps, IReadOnlyList<StepState> states, int index, Func<uint, int> bags,
        Func<RunLine, int> have, Func<uint, IReadOnlyList<(uint Item, int Amount)>> ingredients, Func<uint, GatherNode?> node, Func<uint, PartRecipe?> recipe)
    {
        var todo = steps.Where((_, i) => i == index || states[i] == StepState.Waiting).ToList();
        var crafts = todo.Where(s => s.Kind == RunStepKind.Craft).ToList();
        var leave = steps.Where((s, i) => s.Kind != RunStepKind.Entrust && (states[i] == StepState.Skipped || (s.Kind == RunStepKind.Craft && states[i] == StepState.Failed)))
            .SelectMany(s => s.Lines).Select(l => l.Item).ToHashSet();
        // (Lines of the same item add up in their needs: the most of them is what your bags come to.)
        var coming = todo.Where(s => s.Kind is not (RunStepKind.Craft or RunStepKind.Entrust)).SelectMany(s => s.Lines).GroupBy(l => l.Item)
            .ToDictionary(g => g.Key, g => g.Max(l => StepMath.Missing(RunStepKind.Gather, l, have(l))));

        var nodes = new Dictionary<uint, GatherNode?>();
        GatherNode? Node(uint item)
        {
            if (!nodes.TryGetValue(item, out var n)) nodes[item] = n = leave.Contains(item) ? null : node(item);
            return n;
        }
        var recipes = new Dictionary<uint, PartRecipe?>();
        PartRecipe? Recipe(uint item)
        {
            if (recipes.TryGetValue(item, out var r)) return r;
            if (!leave.Contains(item))
                r = steps.FirstOrDefault(s => s.Kind == RunStepKind.Craft && s.Line.Item == item && s.Job != null) is { } own
                    ? new PartRecipe(own.Recipe, own.Job!, 0, StepMath.Yield(own)) : recipe(item);
            return recipes[item] = r;
        }
        // What there is or will be of an item without getting more: the bags, the steps to come, and the crafts that can be made.
        int Has(uint item) => Math.Max(0, bags(item)) + coming.GetValueOrDefault(item)
                              + crafts.Where(s => s.Line.Item == item).Sum(s => StepMath.CraftsLeft(s, have(s.Line)) * StepMath.Yield(s));
        bool CanGet(uint item, IReadOnlyList<uint> forItems) => Node(item) != null
            || (!forItems.Contains(item) && Recipe(item) is { } r && ingredients(r.Id) is { Count: > 0 } parts
                && parts.All(p => Has(p.Item) >= p.Amount || CanGet(p.Item, forItems.Append(item).ToList())));

        // One that can't be made may be what another is made of.
        while (crafts.Where(s => ingredients(s.Recipe).Any(p => Has(p.Item) < p.Amount && !CanGet(p.Item, new[] { s.Line.Item }))).ToList() is { Count: > 0 } cant)
            crafts = crafts.Except(cant).ToList();

        var used = new Dictionary<uint, int>();
        void Use(uint of, int times)
        {
            foreach (var (item, amount) in ingredients(of)) used[item] = used.GetValueOrDefault(item) + amount * times;
        }
        foreach (var s in crafts) Use(s.Recipe, StepMath.CraftsLeft(s, have(s.Line)));

        var gathered = new Dictionary<uint, int>();
        var made = new Dictionary<uint, int>();
        var unmet = new HashSet<uint>();
        int Lacks(uint item) => used[item] - Has(item) - gathered.GetValueOrDefault(item) - made.GetValueOrDefault(item) * (made.ContainsKey(item) ? Recipe(item)!.Yield : 0);
        // A part's own parts may be short in turn. (Recipes don't go round in circles; the count is in case one does.)
        for (var turn = 0; turn < 20 && used.Keys.Where(i => !unmet.Contains(i) && Lacks(i) > 0).ToList() is { Count: > 0 } shortOf; turn++)
            foreach (var item in shortOf)
            {
                var lacks = Lacks(item);
                if (Node(item) != null) gathered[item] = gathered.GetValueOrDefault(item) + lacks;
                else if (Recipe(item) is { } r && CanGet(item, Array.Empty<uint>()))
                {
                    var times = (lacks + r.Yield - 1) / r.Yield;
                    // (What can't be got must be there for all of them, past what the other crafts take.)
                    if (ingredients(r.Id).Any(p => !CanGet(p.Item, new[] { item }) && Has(p.Item) - used.GetValueOrDefault(p.Item) < p.Amount * times)) unmet.Add(item);
                    else
                    {
                        made[item] = made.GetValueOrDefault(item) + times;
                        Use(r.Id, times);
                    }
                }
                else unmet.Add(item);
            }

        var lines = new List<RunLine>();
        var parts = new List<RunStep>();
        if (crafts.Contains(steps[index]))
        {
            foreach (var (item, n) in gathered)
                lines.Add(new RunLine(item, n, Math.Max(0, bags(item)) + n) { Job = Node(item)!.Job, Zone = Node(item)!.Zone, Timed = Node(item)!.Timed });
            var put = new HashSet<uint>();
            void Put(uint item)
            {
                if (!made.TryGetValue(item, out var times) || !put.Add(item)) return;
                var r = Recipe(item)!;
                foreach (var p in ingredients(r.Id)) Put(p.Item);
                parts.Add(new RunStep(string.Empty, RunStepKind.Craft, new[] { new RunLine(item, times * r.Yield, Math.Max(0, bags(item)) + times * r.Yield) })
                    { Recipe = r.Id, Job = r.Job, Crafts = times });
            }
            foreach (var item in made.Keys) Put(item);
        }
        return new MaterialsPlan(lines, parts, used.Keys.ToHashSet(), unmet);
    }

    /// <summary>The run with those got right before their craft step (unchanged when that isn't there): gathered, then made ("s3-g1", "s3-c1").</summary>
    public static RunFile Apply(RunFile file, MaterialGather add)
    {
        var steps = file.Steps.ToList();
        var at = steps.FindIndex(s => s.Id == add.Before);
        if (at < 0) return file;
        var added = GatherInstead.Steps(file, add.Before, add.Lines);
        var k = 1;
        foreach (var craft in add.Crafts ?? Array.Empty<RunStep>())
        {
            while (steps.Any(s => s.Id == $"{add.Before}-c{k}")) k++;
            added.Add(craft with { Id = $"{add.Before}-c{k++}" });
        }
        if (added.Count == 0) return file;
        steps.InsertRange(at, added);
        return file with { Steps = steps };
    }

    /// <summary>Which of an item's nodes to gather it at with these job levels: one that's open all day first; null when you can't.</summary>
    public static GatherNode? Best(IEnumerable<GatherNode> nodes, IReadOnlyDictionary<string, int> levels) =>
        nodes.Where(n => levels.GetValueOrDefault(n.Job) >= n.Level).OrderBy(n => n.Timed != null).FirstOrDefault();

    /// <summary>Which of an item's recipes to make it with: the lowest level's, as the site's planner takes it; null when you can't.</summary>
    public static PartRecipe? Best(IEnumerable<PartRecipe> recipes, IReadOnlyDictionary<string, int> levels) =>
        recipes.Where(r => levels.GetValueOrDefault(r.Job) >= r.Level).OrderBy(r => r.Level).FirstOrDefault();
}
