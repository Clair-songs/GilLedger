using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>
/// The counts a run goes by. Every line says how many must be in your bags once its step is done
/// (<see cref="RunLine.Need"/>), and how many the step itself gets (<see cref="RunLine.Amount"/>): so
/// what a step has done is worked out from your bags, and a step started again after a stop picks up
/// where it was. Pure, so it's tested.
/// </summary>
public static class StepMath
{
    /// <summary>
    /// How many are still to come to your bags (or, for an entrust line, still to leave them: its
    /// <see cref="RunLine.Need"/> is what's left in your bags after).
    /// </summary>
    public static int Missing(RunStepKind kind, RunLine line, int have) =>
        kind == RunStepKind.Entrust ? Math.Max(0, have - line.Need) : Math.Max(0, line.Need - have);

    /// <summary>
    /// How many of the line's own amount are done, as your bags say: what's in them past what the step
    /// started from (need less amount), or for an entrust line what's gone from them.
    /// </summary>
    public static int Done(RunStepKind kind, RunLine line, int have)
    {
        var done = kind == RunStepKind.Entrust ? line.Need + line.Amount - have : have - (line.Need - line.Amount);
        return Math.Clamp(done, 0, Math.Max(0, line.Amount));
    }

    public static bool LineDone(RunStepKind kind, RunLine line, int have) => Missing(kind, line, have) == 0;

    /// <summary>
    /// Lines taken in an order of their own: each line's <see cref="RunLine.Need"/> worked out again for that
    /// order (the same item from two places adds up), so each place is asked for no more than its part.
    /// </summary>
    public static List<RunLine> InOrder(IReadOnlyList<RunLine> lines)
    {
        var have = new Dictionary<uint, int>();
        foreach (var l in lines) have[l.Item] = Math.Min(have.GetValueOrDefault(l.Item, int.MaxValue), l.Need - l.Amount);
        var ordered = new List<RunLine>();
        foreach (var l in lines)
        {
            have[l.Item] += l.Amount;
            ordered.Add(l with { Need = have[l.Item] });
        }
        return ordered;
    }

    /// <summary>A step's progress: its lines' done and amounts together.</summary>
    public static (int Done, int Of) Progress(RunStep step, Func<RunLine, int> have)
    {
        int done = 0, of = 0;
        foreach (var l in step.Lines)
        {
            done += Done(step.Kind, l, have(l));
            of += Math.Max(0, l.Amount);
        }
        return (done, of);
    }

    /// <summary>Every line of the step is where it should be in your bags.</summary>
    public static bool StepDone(RunStep step, Func<RunLine, int> have) => step.Lines.All(l => LineDone(step.Kind, l, have(l)));

    /// <summary>How many one synthesis of a craft step makes (its amount over its crafts, at least 1).</summary>
    public static int Yield(RunStep craft) =>
        craft.Crafts <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling(craft.Line.Amount / (double)craft.Crafts));

    /// <summary>
    /// The syntheses still to start for a craft step: enough for what's missing, never more than the
    /// step planned (its materials were planned for that many).
    /// </summary>
    public static int CraftsLeft(RunStep craft, int have)
    {
        var missing = Missing(RunStepKind.Craft, craft.Line, have);
        if (missing <= 0) return 0;
        var left = (int)Math.Ceiling(missing / (double)Yield(craft));
        return Math.Clamp(left, 0, Math.Max(0, craft.Crafts));
    }

    /// <summary>The first step from <paramref name="from"/> still to do (not done, skipped or failed), or -1 when none is left.</summary>
    public static int NextStep(IReadOnlyList<StepState> states, int from = 0)
    {
        for (var i = Math.Max(0, from); i < states.Count; i++)
            if (states[i] is not (StepState.Done or StepState.Skipped or StepState.Failed)) return i;
        return -1;
    }

    /// <summary>Who does a kind of step, as the window and the site say it.</summary>
    public static string By(RunStepKind kind) => kind switch
    {
        RunStepKind.Gather => HelperNames.GatherBuddy,
        RunStepKind.Craft => HelperNames.Artisan,
        RunStepKind.Vendor or RunStepKind.Market => HelperNames.Lifestream + " · " + HelperNames.Ledger,
        _ => HelperNames.Ledger,
    };

    /// <summary>Why a step already through when it begins has nothing to do: your bags have it, or it's got another way (its lines left with nothing to get).</summary>
    public static string NothingToDo(RunStep step, bool stowed)
    {
        var instead = step.Kind == RunStepKind.Gather ? "bought" : "gathered";
        var have = stowed ? "your bags and Armoury Chest have" : "your bags have";
        return step.Lines.All(l => l.Amount == 0) ? $"it's all being {instead} instead."
            : step.Lines.Any(l => l.Amount == 0) ? $"nothing left to do here ({have} what isn't being {instead} instead)."
            : $"{have} it all already.";
    }

    /// <summary>"Gather Ra'Kaznar Ore and 1 more", "Craft Gemdraught of Strength": a step in a few words.</summary>
    public static string Label(RunStep step, Func<uint, string> name)
    {
        var first = step.Lines.Count == 0 ? string.Empty : name(step.Lines[0].Item);
        var more = step.Lines.Count - 1;
        var what = more > 0 ? $"{first} and {more} more" : first;
        return step.Kind switch
        {
            RunStepKind.Gather => $"Gather {what}",
            RunStepKind.Craft => $"Craft {what}",
            RunStepKind.Withdraw => $"Take {what} from retainers",
            RunStepKind.Vendor => $"Buy {what} from vendors",
            RunStepKind.Market => $"Buy {what} on the market",
            _ => $"Entrust {what}",
        };
    }
}

/// <summary>
/// Gear, which the game may put in your Armoury Chest in place of your bags (one of its settings): what comes there during a
/// run counts as come. What was there or worn before doesn't, as the site plans from your bags. Pure, so it's tested.
/// </summary>
public static class Gear
{
    /// <summary>How many a run has: those in your bags, and those stowed or worn past what was when it began. Never fewer than your bags hold.</summary>
    public static int Have(int bags, int stowed, int stowedBefore) => bags + Math.Max(0, stowed - stowedBefore);

    /// <summary>What was stowed or worn when a run began, for one kept before that was noted: what's there now, less what the run has bought.</summary>
    public static int Before(int stowed, int bought) => Math.Max(0, stowed - bought);
}

/// <summary>Shards, crystals and clusters (items 2–19), which have a bag of their own: at most 9,999 of each. Pure, so it's tested.</summary>
public static class Crystals
{
    /// <summary>The most of one you can hold.</summary>
    public const int Most = 9999;

    /// <summary>
    /// From here on GatherBuddy Reborn may leave one be: it doesn't take a crystal when a swing's worth wouldn't fit, though
    /// it still counts it as to be gathered, and goes on from node to node.
    /// </summary>
    public const int NearlyFull = 9950;

    /// <summary>How long nothing of a step may come to your bags, with a crystal nearly full, before that's what it's down to.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(3);

    public static bool Is(uint item) => item is >= 2 and <= 19;

    /// <summary>
    /// The crystals a gather step can't get more of: full ones when nothing else is still to come, nearly full ones too
    /// when nothing at all has come for <see cref="Wait"/>. Empty while the step may go on.
    /// </summary>
    public static List<RunLine> Stuck(IReadOnlyList<RunLine> missing, Func<RunLine, int> have, TimeSpan sinceGot)
    {
        var full = missing.Where(l => Is(l.Item) && have(l) >= Most).ToList();
        if (full.Count > 0 && full.Count == missing.Count) return full;
        return sinceGot < Wait ? new() : missing.Where(l => Is(l.Item) && have(l) is >= NearlyFull and < Most).ToList();
    }
}

/// <summary>A saved gear set: its number (from 0; the game shows it plus 1), its name and its item level as saved.</summary>
public readonly record struct GearSet(int Id, string Name, int ItemLevel);

/// <summary>Which of a job's gear sets to wear for its crafts. Pure, so it's tested.</summary>
public static class GearChoice
{
    /// <summary>The highest item level; among equals, the lowest number. Null when there's none.</summary>
    public static GearSet? Best(IEnumerable<GearSet> sets)
    {
        GearSet? best = null;
        foreach (var s in sets)
            if (best is not { } b || s.ItemLevel > b.ItemLevel || (s.ItemLevel == b.ItemLevel && s.Id < b.Id))
                best = s;
        return best;
    }
}

/// <summary>
/// The order gathering steps are taken in. Gather steps one after another need nothing from each other,
/// so among them the one whose node opens soonest goes first (a step with an untimed node is open now),
/// and the others wait their turn: no waiting for one window while another is open. Pure, so it's tested.
/// </summary>
public static class GatherOrder
{
    /// <summary>
    /// The step to begin instead of <paramref name="index"/>: if it's a gather step, the one of its gather
    /// steps in a row (itself, or one not begun yet) that opens soonest; on a tie, the earlier one.
    /// (<paramref name="nodes"/> and <paramref name="needed"/>: as in <see cref="Wait"/>.)
    /// </summary>
    public static int Soonest(IReadOnlyList<RunStep> steps, IReadOnlyList<StepState> states, int index, DateTime utc,
        NodeWatch? nodes = null, Func<RunLine, bool>? needed = null)
    {
        if (index < 0 || index >= steps.Count || steps[index].Kind != RunStepKind.Gather) return index;
        var (start, end) = Block(steps, index);
        var best = index;
        var bestWait = Wait(steps[index], utc, nodes, needed);
        for (var i = start; i <= end; i++)
        {
            if (i == index || states[i] != StepState.Waiting) continue;
            var wait = Wait(steps[i], utc, nodes, needed);
            if (wait < bestWait || (wait == bestWait && i < best)) (best, bestWait) = (i, wait);
        }
        return best;
    }

    /// <summary>
    /// The step to go on with while the one in hand waits for its node: one that opens before it does,
    /// or null when it's right to wait where it is.
    /// </summary>
    public static int? Meanwhile(IReadOnlyList<RunStep> steps, IReadOnlyList<StepState> states, int current, DateTime utc,
        NodeWatch? nodes = null, Func<RunLine, bool>? needed = null)
    {
        var soonest = Soonest(steps, states, current, utc, nodes, needed);
        return soonest != current && Wait(steps[soonest], utc, nodes, needed) < Wait(steps[current], utc, nodes, needed) ? soonest : null;
    }

    /// <summary>
    /// The step after <paramref name="current"/> is through: one before it still waiting comes first (a gather step
    /// passed over for one that opened sooner, or a failed step you asked to retry); else the next still to do.
    /// </summary>
    public static int After(IReadOnlyList<StepState> states, int current)
    {
        for (var i = 0; i < Math.Min(current, states.Count); i++)
            if (states[i] == StepState.Waiting) return i;
        return StepMath.NextStep(states, current + 1);
    }

    /// <summary>A gather step still to gather something, none of which can be got to.</summary>
    private static bool OutOfReach(RunStep step, Func<RunLine, bool> needed, Func<uint, bool> unreached) =>
        step.Kind == RunStepKind.Gather && step.Lines.Any(needed) && step.Lines.Where(needed).All(l => unreached(l.Item));

    /// <summary>
    /// The steps' states with those waiting that can only gather what can't be got to (<paramref name="unreached"/>)
    /// as skipped: <see cref="Soonest"/> and <see cref="Meanwhile"/> pass them over.
    /// </summary>
    public static IReadOnlyList<StepState> InReach(IReadOnlyList<RunStep> steps, IReadOnlyList<StepState> states, Func<RunLine, bool> needed, Func<uint, bool> unreached) =>
        states.Select((s, i) => s == StepState.Waiting && OutOfReach(steps[i], needed, unreached) ? StepState.Skipped : s).ToList();

    /// <summary>
    /// The step to begin instead of <paramref name="index"/> when nothing it still gathers can be got to: another of its
    /// gather steps in a row not begun yet, or itself when none is left (the run pauses there).
    /// </summary>
    public static int Past(IReadOnlyList<RunStep> steps, IReadOnlyList<StepState> states, int index, Func<RunLine, bool> needed, Func<uint, bool> unreached)
    {
        if (index < 0 || index >= steps.Count || !OutOfReach(steps[index], needed, unreached)) return index;
        var reach = InReach(steps, states, needed, unreached);
        var (start, end) = Block(steps, index);
        for (var i = start; i <= end; i++)
            if (i != index && reach[i] == StepState.Waiting) return i;
        return index;
    }

    /// <summary>
    /// How long until a step's soonest node opens (zero when one is open, or isn't timed). With
    /// <paramref name="nodes"/>, a node used up for now counts from its next window; with
    /// <paramref name="needed"/>, only the lines still to gather count.
    /// </summary>
    public static TimeSpan Wait(RunStep step, DateTime utc, NodeWatch? nodes = null, Func<RunLine, bool>? needed = null)
    {
        var wait = TimeSpan.MaxValue;
        foreach (var l in step.Lines)
        {
            if (needed != null && !needed(l)) continue;
            if (l.Timed is not { } w) return TimeSpan.Zero;
            var (opens, _, open) = nodes?.Next(l.Item, w, utc) ?? Eorzea.NextWindow(w, utc);
            var t = open ? TimeSpan.Zero : opens - utc;
            if (t < wait) wait = t;
        }
        return wait == TimeSpan.MaxValue ? TimeSpan.Zero : wait;
    }

    /// <summary>The gather steps one after another that <paramref name="index"/> is in: first and last.</summary>
    public static (int Start, int End) Block(IReadOnlyList<RunStep> steps, int index)
    {
        int start = index, end = index;
        while (start > 0 && steps[start - 1].Kind == RunStepKind.Gather) start--;
        while (end + 1 < steps.Count && steps[end + 1].Kind == RunStepKind.Gather) end++;
        return (start, end);
    }
}

/// <summary>
/// The timed nodes of a run: which are used up until they open again. A node gives only so much each time it
/// opens, and GatherBuddy Reborn then has nothing to gather though the window is still open. A node counts as
/// used up when something was gathered since it opened and GatherBuddy Reborn has been idle since. Pure, so it's tested.
/// </summary>
public sealed class NodeWatch
{
    /// <summary>How long GatherBuddy Reborn is idle at an open node before it's taken as used up.</summary>
    public static readonly TimeSpan IdleWait = TimeSpan.FromSeconds(20);

    private readonly Dictionary<uint, int> had = new();
    private readonly Dictionary<uint, DateTime> gotAt = new();
    private readonly Dictionary<uint, DateTime> usedUntil = new();

    /// <summary>A run taken in hand: what was kept of its nodes before a reload (nothing for a new one).</summary>
    public void Load(RunRecord record)
    {
        had.Clear();
        gotAt.Clear();
        usedUntil.Clear();
        foreach (var (item, at) in record.NodesGotAt) gotAt[item] = at;
        foreach (var (item, until) in record.NodesUsedUntil) usedUntil[item] = until;
    }

    /// <summary>What's known of the nodes, kept with the run: a reload in a used up node's window still knows it is.</summary>
    public void Save(RunRecord record)
    {
        record.NodesGotAt = new(gotAt);
        record.NodesUsedUntil = new(usedUntil);
    }

    /// <summary>A step begins: what came to your bags before it wasn't gathered by it.</summary>
    public void Begin() => had.Clear();

    /// <summary>
    /// What your bags hold of an item now: more than last time was gathered. True when it's the first gathered of
    /// it for a minute (worth keeping: <see cref="Save"/>).
    /// </summary>
    public bool Count(uint item, int have, DateTime utc)
    {
        var got = had.TryGetValue(item, out var before) && have > before;
        had[item] = have;
        if (!got) return false;
        var first = !gotAt.TryGetValue(item, out var last) || utc - last > TimeSpan.FromMinutes(1);
        gotAt[item] = utc;
        return first;
    }

    /// <summary>The node's window now or next (<see cref="Eorzea.NextWindow"/>), the one after when it's used up for now.</summary>
    public (DateTime OpensAt, DateTime ClosesAt, bool Open) Next(uint item, TimedWindow w, DateTime utc)
    {
        if (!usedUntil.TryGetValue(item, out var until) || until <= utc) return Eorzea.NextWindow(w, utc);
        var (opens, closes, _) = Eorzea.NextWindow(w, until);
        return (opens, closes, false);
    }

    /// <summary>
    /// How long GatherBuddy Reborn has had something open and not gathered it: since it went idle, or
    /// since the last of these lines' open nodes opened, if that's later.
    /// </summary>
    public TimeSpan Idle(IReadOnlyList<RunLine> missing, DateTime idleSince, DateTime utc)
    {
        var since = idleSince;
        foreach (var l in missing)
            if (l.Timed is { } w && Next(l.Item, w, utc) is { Open: true } n && n.OpensAt > since) since = n.OpensAt;
        return utc - since;
    }

    /// <summary>
    /// Takes the open nodes of a step's missing lines as used up until they open again, when GatherBuddy Reborn
    /// has been idle for <see cref="IdleWait"/> after gathering from the step in this window (one node can hold
    /// several of its lines). The lines that are, or none: then it may be unable to gather them at all.
    /// </summary>
    public IReadOnlyList<RunLine> UseUp(RunStep step, IReadOnlyList<RunLine> missing, DateTime idleSince, DateTime utc)
    {
        var open = missing.Where(l => l.Timed is { } w && Next(l.Item, w, utc).Open).ToList();
        if (open.Count == 0 || Idle(missing, idleSince, utc) < IdleWait) return Array.Empty<RunLine>();
        var got = step.Lines.Any(l => l.Timed is { } w && gotAt.TryGetValue(l.Item, out var at)
                                      && Eorzea.NextWindow(w, utc) is { Open: true } n && at >= n.OpensAt);
        if (!got) return Array.Empty<RunLine>();
        foreach (var l in open) usedUntil[l.Item] = Eorzea.NextWindow(l.Timed!, utc).ClosesAt;
        return open;
    }
}

/// <summary>The helpers' names, as the log and the window say them.</summary>
public static class HelperNames
{
    public const string Ledger = "Gil Ledger";
    public const string Artisan = "Artisan";
    public const string GatherBuddy = "GatherBuddy Reborn";
    public const string MappingTheRealm = "MappingTheRealm";
    public const string Vnavmesh = "vnavmesh";
    public const string Lifestream = "Lifestream";
    public const string AutoRetainer = "AutoRetainer";
    public const string AllaganTools = "Allagan Tools";
}

/// <summary>The runs sent from the site and not started, in the order they're offered.</summary>
public static class RunOrder
{
    /// <summary>The oldest sent first; those you said "later" to after the rest, in the order you said it.</summary>
    public static List<T> Inbox<T>(IEnumerable<T> runs, Func<T, Guid> id, Func<T, DateTime> sentAt, IReadOnlyList<Guid> later)
    {
        int Rank(T r)
        {
            var i = -1;
            for (var k = 0; k < later.Count; k++)
                if (later[k] == id(r)) i = k;
            return i;
        }
        return runs.OrderBy(r => Rank(r) >= 0 ? 1 : 0).ThenBy(Rank).ThenBy(sentAt).ToList();
    }
}

/// <summary>A run picked up again (after the plugin loads) from the progress the site kept. Pure, so it's tested.</summary>
public static class RunPickup
{
    /// <summary>
    /// Each step's state and note as the progress had them (matched by the step's id): a step through, skipped
    /// or failed stays so; any other starts again from your bags. The step it was on, kept within the run.
    /// </summary>
    public static (StepState[] States, string?[] Notes, int Step) Restore(RunFile file, RunProgress? progress)
    {
        var states = new StepState[file.Steps.Count];
        var notes = new string?[file.Steps.Count];
        var byId = new Dictionary<string, ProgressStep>(StringComparer.Ordinal);
        foreach (var s in progress?.Steps ?? Array.Empty<ProgressStep>()) byId.TryAdd(s.Id, s);
        for (var i = 0; i < file.Steps.Count; i++)
        {
            if (!byId.TryGetValue(file.Steps[i].Id, out var p)) continue;
            states[i] = p.State is StepState.Done or StepState.Skipped or StepState.Failed ? p.State : StepState.Waiting;
            notes[i] = p.Note;
        }
        // Its place by the step's id: the run then may have had steps added since that aren't known here anymore.
        var step = progress?.Step ?? 0;
        if (progress != null && step >= 0 && step < progress.Steps.Count && file.Steps.ToList().FindIndex(s => s.Id == progress.Steps[step].Id) is >= 0 and var at) step = at;
        step = Math.Clamp(step, 0, Math.Max(0, file.Steps.Count - 1));
        return (states, notes, step);
    }

    /// <summary>The run to start once the one in hand is done: the first you said "after this run" to that's still waiting.</summary>
    public static Guid? NextLater(IEnumerable<Guid> waiting, IReadOnlyList<Guid> later)
    {
        var set = waiting.ToHashSet();
        foreach (var id in later)
            if (set.Contains(id)) return id;
        return null;
    }
}

/// <summary>A run's log: the newest lines first, at most <see cref="Keep"/> kept.</summary>
public sealed class RunLog
{
    public const int Keep = 200;

    private readonly List<ProgressLog> lines = new();

    public IReadOnlyList<ProgressLog> Lines => lines;

    /// <summary>Goes up with each line.</summary>
    public int Version { get; private set; }

    public void Add(DateTime at, string who, string text)
    {
        // The same line again at once (a wait said each frame) isn't kept twice.
        if (lines.Count > 0 && lines[0].Who == who && lines[0].Text == text && at - lines[0].At < TimeSpan.FromSeconds(30)) return;
        lines.Insert(0, new ProgressLog(at, who, text));
        if (lines.Count > Keep) lines.RemoveRange(Keep, lines.Count - Keep);
        Version++;
    }

    public void Clear()
    {
        lines.Clear();
        Version++;
    }
}

/// <summary>Eorzea time: it runs 3600/175 times as fast as real time, from the same start (1970).</summary>
public static class Eorzea
{
    private const long DayMs = 24L * 60 * 60 * 1000;

    /// <summary>Eorzea time in ms since 1970 (whole numbers: real ms × 3600 / 175).</summary>
    public static long EorzeaMs(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds() * 3600 / 175;

    /// <summary>The real time (UTC) an Eorzea time comes, to the ms after.</summary>
    public static DateTime RealTime(long eorzeaMs) => DateTimeOffset.FromUnixTimeMilliseconds((eorzeaMs * 175 + 3599) / 3600).UtcDateTime;

    /// <summary>The Eorzea hour and minute now.</summary>
    public static (int Hours, int Minutes) Now(DateTime utc)
    {
        var et = EorzeaMs(utc) % DayMs;
        return ((int)(et / 3_600_000), (int)(et / 60_000 % 60));
    }

    /// <summary>"16:00 ET".</summary>
    public static string Format(int hours, int minutes) => $"{hours:00}:{minutes:00} ET";

    /// <summary>
    /// A timed node's window now or next: when it opens and closes (real time, UTC), and whether it's
    /// open now. A window open now gives its own opening (in the past).
    /// </summary>
    public static (DateTime OpensAt, DateTime ClosesAt, bool Open) NextWindow(TimedWindow w, DateTime utc)
    {
        var now = EorzeaMs(utc);
        var dayStart = now - now % DayMs;
        long bestOpen = long.MaxValue, bestClose = 0;
        var duration = Math.Max(1, w.Duration) * 60_000L;
        foreach (var h in w.Spawns)
            for (var d = -1; d <= 1; d++)
            {
                var open = dayStart + d * DayMs + h * 3_600_000L;
                var close = open + duration;
                if (close <= now) continue;
                if (open < bestOpen)
                {
                    bestOpen = open;
                    bestClose = close;
                }
            }
        if (bestOpen == long.MaxValue) return (utc, utc, false);
        return (RealTime(bestOpen), RealTime(bestClose), bestOpen <= now);
    }
}
