using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace GilLedger.Core;

/// <summary>What's kept of a run in hand besides what the site has, so it's the same run after a reload.</summary>
public sealed class RunRecord
{
    /// <summary>The site's key of the character carrying it out (empty: not known, a run kept before 0.1.33).</summary>
    public string Character { get; set; } = string.Empty;

    /// <summary>What each market line has spent ("step id/line"), so its budget holds across a reload.</summary>
    public Dictionary<string, long> LineSpent { get; set; } = new();

    /// <summary>You sent it to buy at any price in the plugin.</summary>
    public bool AnyPrice { get; set; }

    /// <summary>How far its needs were moved when it started, for what your bags held then (<see cref="RunAgain.Shift"/>), by item.</summary>
    public Dictionary<uint, int> Shift { get; set; } = new();

    /// <summary>What you chose to gather in place of buying past the gil agreed (<see cref="Core.GatherInstead.Save"/>), or empty.</summary>
    public string GatherInstead { get; set; } = string.Empty;

    /// <summary>Materials gathered before a craft as your bags were short of them (<see cref="Core.Materials"/>), oldest first.</summary>
    public List<MaterialGather> Materials { get; set; } = new();

    /// <summary>What couldn't be gathered and is bought instead (<see cref="Core.BuyInstead"/>), oldest first.</summary>
    public List<BuyAdd> BuyInstead { get; set; } = new();

    /// <summary>The steps added to it to buy consumables, oldest first.</summary>
    public List<ConsumableBuy> Consumables { get; set; } = new();

    /// <summary>What those have spent, against their own gil.</summary>
    public long ConsumablesSpent { get; set; }

    /// <summary>You skipped one of those: no more are bought this run.</summary>
    public bool NoConsumables { get; set; }

    /// <summary>How many each failed craft step was short of when it failed, by step id: what a retry of it makes (<see cref="RunRetry.Left"/>).</summary>
    public Dictionary<string, int> ShortBy { get; set; } = new();

    /// <summary>What your bags are to hold after each step tried again for less than planned, by step id.</summary>
    public Dictionary<string, int> Needs { get; set; } = new();

    /// <summary>How many of the gear it gets were in your Armoury Chest or worn when it began, by item (<see cref="Gear"/>; null: not noted yet).</summary>
    public Dictionary<uint, int>? Stowed { get; set; }

    /// <summary>What was paid for (its gil, scrips or tomestones gone) but not seen to come, by item: looked for again before another is bought.</summary>
    public Dictionary<uint, PaidNotSeen> NotSeen { get; set; } = new();

    /// <summary>The list made for it in GatherBuddy Reborn, or empty.</summary>
    public string GatherList { get; set; } = string.Empty;

    /// <summary>Your own lists it turned off there meanwhile (null: it hasn't yet).</summary>
    public List<string>? ListsOff { get; set; }

    /// <summary>When each timed node's item was last gathered, and until when its node is used up (<see cref="NodeWatch"/>).</summary>
    public Dictionary<uint, DateTime> NodesGotAt { get; set; } = new();

    public Dictionary<uint, DateTime> NodesUsedUntil { get; set; } = new();

    /// <summary>GatherBuddy Reborn's lists aren't as they were before the run (<see cref="GatherLists.PutBack"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ListsToPutBack => GatherList.Length > 0 || ListsOff is { Count: > 0 };
}

/// <summary>A purchase paid for and not seen to come: what it cost, in words, and how many of the item you held before it.</summary>
public sealed record PaidNotSeen(string Cost, int Before);

/// <summary>
/// The runs in hand on this PC, a file each (<see cref="JsonFolder{T}"/>), by the site's id: with two game clients
/// open, each character's run is kept apart from the other's. Pure, so it's tested.
/// </summary>
public sealed class RunStore
{
    /// <summary>The ended runs whose gear is remembered.</summary>
    private const int MostGear = 20;

    private readonly JsonFolder<RunRecord> files;
    private readonly JsonFolder<Dictionary<uint, int>> gear;

    public RunStore(string folder, Action<Exception, string> problem)
    {
        files = new JsonFolder<RunRecord>(folder, problem);
        gear = new JsonFolder<Dictionary<uint, int>>(Path.Combine(folder, "gear"), problem);
    }

    private static string Name(Guid run) => run.ToString("D");

    public bool Has(Guid run) => files.Has(Name(run));

    public RunRecord? Get(Guid run) => files.Get(Name(run));

    public void Put(Guid run, RunRecord record) => files.Put(Name(run), record);

    /// <summary>
    /// What a run that ended noted of your gear when it began (<see cref="RunRecord.Stowed"/>), kept for a run of what it
    /// left (under its own id, or that run's): what came to your Armoury Chest in the first counts in the next.
    /// </summary>
    public void KeepGear(Guid run, Dictionary<uint, int>? stowed)
    {
        if (stowed is not { Count: > 0 }) return;
        gear.Put(Name(run), stowed);
        foreach (var old in gear.Names().Skip(MostGear)) gear.Remove(old);
    }

    /// <summary>What was kept (<see cref="KeepGear"/>) for a new run, or for the run it's the rest of; null when nothing was.</summary>
    public Dictionary<uint, int>? GearFor(Guid run, string? restOf) =>
        gear.Get(Name(run)) ?? (Guid.TryParse(restOf, out var before) ? gear.Get(Name(before)) : null);

    /// <summary>
    /// A run no longer in hand: its file goes, unless GatherBuddy Reborn's lists are still to be put back as they were
    /// before it. Then it stays until they are (<see cref="PickUp"/> hands it over again at the next login).
    /// </summary>
    public void Forget(Guid run)
    {
        if (Get(run) is not { ListsToPutBack: true }) files.Remove(Name(run));
    }

    /// <summary>The runs kept that are this character's, or nobody's known, the latest first.</summary>
    public IReadOnlyList<Guid> Of(string? character) =>
        files.Names().Where(n => Guid.TryParse(n, out _)).Select(Guid.Parse)
            .Where(id => Get(id) is { } r && (r.Character.Length == 0 || r.Character == character)).ToList();

    /// <summary>A run begun by a character: any other kept for the same one (or nobody known) isn't in hand any more.</summary>
    public void Began(Guid run, string character)
    {
        foreach (var other in Of(character))
            if (other != run) Forget(other);
    }

    /// <summary>
    /// The run to pick up again for <paramref name="character"/>, of those the site still has going
    /// (<paramref name="active"/>: each with the character it was taken by, when known), or null. One of this
    /// character's that the site doesn't have going any more is forgotten (<paramref name="gone"/> has it first, when its
    /// lists are still to be put back); another character's is left alone. One whose file was damaged (a power cut as
    /// it was written) is picked up too, when the site says it's this character's.
    /// </summary>
    public Guid? PickUp(string? character, IReadOnlyCollection<(Guid Id, string? TakenKey)> active, Action<Guid, RunRecord>? gone = null)
    {
        Guid? pick = null;
        foreach (var id in Of(character))
        {
            var there = active.Where(a => a.Id == id).ToList();
            if (there.Count == 0)
            {
                if (Get(id) is { ListsToPutBack: true } record) gone?.Invoke(id, record);
                Forget(id);
            }
            else if (pick == null && (string.IsNullOrEmpty(there[0].TakenKey) || there[0].TakenKey == character)) pick = id;
        }
        foreach (var a in active)
            if (pick == null && !string.IsNullOrEmpty(a.TakenKey) && a.TakenKey == character && files.Damaged(Name(a.Id))) pick = a.Id;
        return pick;
    }
}
