using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

public enum ConsumableKind
{
    Food,
    Medicine,
    Manual,
    SquadronManual,
}

/// <summary>Something Artisan uses before a craft: which item, and whether only its high quality will do (else only its normal quality).</summary>
public readonly record struct Consumable(uint Item, bool Hq, ConsumableKind Kind);

/// <summary>A craft step's consumables, and whether Artisan refuses to craft without them.</summary>
public sealed record CraftConsumables(IReadOnlyList<Consumable> Items, bool Stops)
{
    public static CraftConsumables None { get; } = new(Array.Empty<Consumable>(), false);
}

/// <summary>One item of a step that buys consumables.</summary>
public sealed class ConsumableLine
{
    public uint Item { get; set; }

    /// <summary>How many it buys, and how many your bags then hold (both qualities, as a line's need).</summary>
    public int Amount { get; set; }

    public int Need { get; set; }

    public bool Hq { get; set; }
}

/// <summary>A step the plugin added to buy consumables, kept with the run so a reload makes the same run again.</summary>
public sealed class ConsumableBuy
{
    public string Id { get; set; } = string.Empty;

    /// <summary>The step it comes right before.</summary>
    public string Before { get; set; } = string.Empty;

    public List<ConsumableLine> Lines { get; set; } = new();
}

/// <summary>
/// The food, medicine and manuals a run's crafts use: how many the crafts left take, and the market step that buys
/// them (a run sent with Buy consumables if needed, <see cref="RunFile.ConsumablesGil"/>). Pure, so it's tested.
/// </summary>
public static class Consumables
{
    /// <summary>About how long one craft takes in Artisan (48 s measured, a little room).</summary>
    public const double CraftSeconds = 55;

    /// <summary>Artisan uses another when less than this is left of one.</summary>
    public const double AlmostOut = 10;

    /// <summary>What a recipe's settings come to for you: nothing far below your level, nor in quick synthesis.</summary>
    public static CraftConsumables Of(ArtisanConsumables a, int jobLevel, int recipeLevel, bool canQuick)
    {
        if (Math.Max(0, jobLevel - recipeLevel) > a.LevelGap || (a.QuickWithout && canQuick)) return CraftConsumables.None;
        var items = new List<Consumable>();
        if (a.Food != 0) items.Add(new(a.Food, a.FoodHq, ConsumableKind.Food));
        if (a.Medicine != 0) items.Add(new(a.Medicine, a.MedicineHq, ConsumableKind.Medicine));
        if (a.Manual != 0) items.Add(new(a.Manual, false, ConsumableKind.Manual));
        if (a.SquadronManual != 0) items.Add(new(a.SquadronManual, false, ConsumableKind.SquadronManual));
        return new CraftConsumables(items, a.StopsWithout);
    }

    /// <summary>
    /// How many of each the crafts take, one craft after another: another is used when the last is almost out, or
    /// when one of the same kind took its place (two foods can't be up at once).
    /// </summary>
    /// <param name="crafts">Each step left, in order: its crafts and what they want (nothing: the time still passes).</param>
    /// <param name="left">How many seconds of it are up now.</param>
    /// <param name="lasts">How many seconds one lasts.</param>
    public static Dictionary<Consumable, int> Uses(IEnumerable<(int Crafts, IReadOnlyList<Consumable> Wants)> crafts,
        Func<Consumable, double> left, Func<Consumable, double> lasts)
    {
        var uses = new Dictionary<Consumable, int>();
        var up = new Dictionary<Consumable, double>();
        foreach (var (count, wants) in crafts)
            for (var i = 0; i < count; i++)
            {
                foreach (var w in wants)
                {
                    if (!up.TryGetValue(w, out var s)) up[w] = s = left(w);
                    if (s > AlmostOut) continue;
                    uses[w] = uses.GetValueOrDefault(w) + 1;
                    foreach (var other in up.Keys.Where(o => o.Kind == w.Kind).ToList()) up[other] = 0;
                    up[w] = Math.Max(CraftSeconds, lasts(w));
                }
                foreach (var w in up.Keys.ToList()) up[w] -= CraftSeconds;
            }
        return uses;
    }

    /// <summary>
    /// What a new run of the rest of one may spend on them: what's left of their gil, and never none (that would read as
    /// not ticked): with 1 gil the run still looks for them, and says what they cost or, at any price, goes past it.
    /// </summary>
    public static long GilLeft(long limit, long spent) => limit <= 0 ? 0 : Math.Max(1, limit - spent);

    /// <summary>
    /// What stops the cheapest listing found (<paramref name="cheapest"/>) from being bought, of the gil of their own,
    /// your market ceiling and your gil, and what to do: buying at any price only gets past the first.
    /// </summary>
    public static string TooDear(long cheapest, long limitLeft, long ceilingLeft, long gil, bool anyPrice)
    {
        var left = gil < Math.Min(limitLeft, ceilingLeft) ? $"you have {gil:N0} gil"
            : $"{Math.Min(limitLeft, ceilingLeft):N0} gil is left for food and medicine{(ceilingLeft < limitLeft ? " (your market ceiling in Settings)" : string.Empty)}";
        var helps = !anyPrice && limitLeft < cheapest && cheapest <= Math.Min(ceilingLeft, gil);
        return $"{left}. Buy them yourself and Resume, {(helps ? "buy at any price, " : string.Empty)}or Skip.";
    }

    public static bool Adds(RunStep step) => step.Lines.Any(l => l.Consumable);

    /// <summary>The run with the step that buys them put in right before its step (unchanged when that isn't there).</summary>
    public static RunFile Apply(RunFile file, ConsumableBuy buy)
    {
        var at = file.Steps.ToList().FindIndex(s => s.Id == buy.Before);
        if (at < 0 || buy.Lines.Count == 0 || file.Steps.Any(s => s.Id == buy.Id)) return file;
        var steps = file.Steps.ToList();
        steps.Insert(at, new RunStep(buy.Id, RunStepKind.Market, buy.Lines
            .Select(l => new RunLine(l.Item, l.Amount, l.Need, l.Hq) { Consumable = true }).ToList()));
        return file with { Steps = steps };
    }

    /// <summary>An id for the next one added, not one the run has.</summary>
    public static string NewId(RunFile file)
    {
        var n = 1;
        while (file.Steps.Any(s => s.Id == $"consumables-{n}")) n++;
        return $"consumables-{n}";
    }
}
