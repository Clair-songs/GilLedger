using System;
using System.Collections.Generic;
using System.Linq;

namespace GilLedger.Core;

/// <summary>
/// Putting GatherBuddy Reborn's lists back as they were before a run: the run's own list deleted, yours that it
/// turned off on again. What to put back is kept with the run (<see cref="RunRecord"/>), so it's still known after a
/// crash. Pure (the calls are handed in), so it's tested.
/// </summary>
public static class GatherLists
{
    /// <summary>
    /// Puts them back, and forgets them in <paramref name="record"/>. A list renamed, deleted or on already is left
    /// alone. Returns those of yours turned on, and those that wouldn't be; or null, with nothing forgotten, when its
    /// lists can't be reached yet (<paramref name="lists"/> null, or none read: it's still loading).
    /// </summary>
    public static (List<string> On, List<string> Refused)? PutBack(RunRecord record, IReadOnlyDictionary<string, bool>? lists,
        Func<string, bool, bool> enable, Func<string, bool> delete)
    {
        var (on, refused) = (new List<string>(), new List<string>());
        if (!record.ListsToPutBack) return (on, refused);
        if (lists == null || lists.Count == 0) return null;
        if (record.GatherList.Length > 0 && lists.ContainsKey(record.GatherList))
        {
            enable(record.GatherList, false);
            delete(record.GatherList);
        }
        foreach (var name in record.ListsOff ?? new())
            if (lists.TryGetValue(name, out var already) && !already)
                (enable(name, true) ? on : refused).Add(name);
        record.GatherList = string.Empty;
        record.ListsOff = null;
        return (on, refused);
    }
}
