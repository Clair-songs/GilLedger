using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Lumina.Excel.Sheets;

namespace GilLedger.Game;

/// <summary>
/// Where miners and botanists gather each item, from the game's data (as the site's build-data.py works it out): one node
/// for each job, one that's open all day when there is one. Read once, when first asked for.
/// </summary>
public static class GatherNodes
{
    private static Dictionary<uint, List<GatherNode>>? all;

    public static IReadOnlyList<GatherNode> Of(uint item) => (all ??= Read()).TryGetValue(item, out var nodes) ? nodes : Array.Empty<GatherNode>();

    private static Dictionary<uint, List<GatherNode>> Read()
    {
        // (By the gathering item's own row, which a node lists.)
        var items = new Dictionary<uint, (uint Item, int Level)>();
        foreach (var g in Services.Data.GetExcelSheet<GatheringItem>())
            if (g.Item.RowId != 0 && g.GatheringItemLevel.ValueNullable is { } level) items[g.RowId] = (g.Item.RowId, level.GatheringItemLevel);

        var times = Services.Data.GetExcelSheet<GatheringPointTransient>();
        var spots = new Dictionary<uint, List<(string Zone, TimedWindow? Timed)>>();
        foreach (var p in Services.Data.GetExcelSheet<GatheringPoint>())
        {
            // Out in the open world only: not the Diadem or an island.
            if (p.TerritoryType.ValueNullable is not { } t || t.TerritoryIntendedUse.RowId != 1) continue;
            if (t.PlaceName.ValueNullable?.Name.ExtractText() is not { Length: > 0 } zone) continue;
            if (!spots.TryGetValue(p.GatheringPointBase.RowId, out var at)) spots[p.GatheringPointBase.RowId] = at = new();
            at.Add((zone, times.TryGetRow(p.RowId, out var when) ? Window(when) : null));
        }

        var found = new Dictionary<uint, List<GatherNode>>();
        foreach (var b in Services.Data.GetExcelSheet<GatheringPointBase>())
        {
            if (b.GatheringType.RowId > 3 || !spots.TryGetValue(b.RowId, out var at)) continue;
            var job = b.GatheringType.RowId <= 1 ? "MIN" : "BTN";
            foreach (var row in b.Item)
            {
                if (!items.TryGetValue(row.RowId, out var g)) continue;
                if (!found.TryGetValue(g.Item, out var nodes)) found[g.Item] = nodes = new();
                foreach (var (zone, timed) in at)
                {
                    var i = nodes.FindIndex(n => n.Job == job);
                    if (i < 0) nodes.Add(new GatherNode(job, g.Level, zone, timed));
                    else if (nodes[i].Timed != null && timed == null) nodes[i] = new GatherNode(job, g.Level, zone, null);
                }
            }
        }
        return found;
    }

    private static TimedWindow? Window(GatheringPointTransient when)
    {
        // (Times are written 1330 for 13:30.)
        static int Minutes(int hhmm) => hhmm / 100 * 60 + hhmm % 100;
        if (when.GatheringRarePopTimeTable.ValueNullable is { } table)
        {
            var at = table.StartTime.Zip(table.Duration).Where(x => x.First < 2400 && x.Second > 0).ToList();
            if (at.Count > 0) return new TimedWindow(at.Select(x => x.First / 100).ToArray(), Minutes(at[0].Second));
        }
        int from = when.EphemeralStartTime, to = when.EphemeralEndTime;
        return from <= 2400 && to <= 2400 && from != to ? new TimedWindow(new[] { from / 100 % 24 }, (Minutes(to) - Minutes(from) + 1440) % 1440) : null;
    }
}
