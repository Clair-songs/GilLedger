using System;
using System.Collections.Generic;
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

    /// <summary>What you chose to gather in place of buying past the gil agreed (<see cref="Core.GatherInstead.Save"/>), or empty.</summary>
    public string GatherInstead { get; set; } = string.Empty;

    /// <summary>The list made for it in GatherBuddy Reborn, or empty.</summary>
    public string GatherList { get; set; } = string.Empty;

    /// <summary>Your own lists it turned off there meanwhile (null: it hasn't yet).</summary>
    public List<string>? ListsOff { get; set; }

    /// <summary>GatherBuddy Reborn's lists aren't as they were before the run (<see cref="GatherLists.PutBack"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ListsToPutBack => GatherList.Length > 0 || ListsOff is { Count: > 0 };
}

/// <summary>
/// The runs in hand on this PC, a file each (<see cref="JsonFolder{T}"/>), by the site's id: with two game clients
/// open, each character's run is kept apart from the other's. Pure, so it's tested.
/// </summary>
public sealed class RunStore
{
    private readonly JsonFolder<RunRecord> files;

    public RunStore(string folder, Action<Exception, string> problem) => files = new JsonFolder<RunRecord>(folder, problem);

    private static string Name(Guid run) => run.ToString("D");

    public bool Has(Guid run) => files.Has(Name(run));

    public RunRecord? Get(Guid run) => files.Get(Name(run));

    public void Put(Guid run, RunRecord record) => files.Put(Name(run), record);

    public void Remove(Guid run) => files.Remove(Name(run));

    /// <summary>The runs kept that are this character's, or nobody's known, the latest first.</summary>
    public IReadOnlyList<Guid> Of(string? character) =>
        files.Names().Where(n => Guid.TryParse(n, out _)).Select(Guid.Parse)
            .Where(id => Get(id) is { } r && (r.Character.Length == 0 || r.Character == character)).ToList();

    /// <summary>A run begun by a character: any other kept for the same one (or nobody known) isn't in hand any more.</summary>
    public void Began(Guid run, string character)
    {
        foreach (var other in Of(character))
            if (other != run) Remove(other);
    }

    /// <summary>
    /// The run to pick up again for <paramref name="character"/>, of those the site still has going
    /// (<paramref name="active"/>: each with the character it was taken by, when known), or null. One of this
    /// character's that the site doesn't have going any more is forgotten (<paramref name="gone"/> has its record first);
    /// another character's is left alone.
    /// </summary>
    public Guid? PickUp(string? character, IReadOnlyCollection<(Guid Id, string? TakenKey)> active, Action<RunRecord>? gone = null)
    {
        Guid? pick = null;
        foreach (var id in Of(character))
        {
            var there = active.Where(a => a.Id == id).ToList();
            if (there.Count == 0)
            {
                if (Get(id) is { } record) gone?.Invoke(record);
                Remove(id);
            }
            else if (pick == null && (string.IsNullOrEmpty(there[0].TakenKey) || there[0].TakenKey == character)) pick = id;
        }
        return pick;
    }
}
