using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;
using System.Numerics;

namespace GilLedger.Game;

/// <summary>Where a city's aetheryte and aethernet shards stand: which there are from the Aetheryte sheet, their spots from the zone's layout file (planmap.lgb).</summary>
public static class AethernetMap
{
    private static readonly Dictionary<uint, IReadOnlyList<AethernetStop>> Known = new();

    /// <summary>The stops in a territory (none when it has no aethernet), read once.</summary>
    public static IReadOnlyList<AethernetStop> StopsIn(uint territory)
    {
        if (Known.TryGetValue(territory, out var stops)) return stops;
        try
        {
            stops = Read(territory);
        }
        catch (Exception ex)
        {
            Services.Log.Debug(ex, $"Couldn't read the aethernet of territory {territory}");
            stops = Array.Empty<AethernetStop>();
        }
        return Known[territory] = stops;
    }

    private static IReadOnlyList<AethernetStop> Read(uint territory)
    {
        // The invisible ones are a city's gates: they lead out of it.
        var rows = Services.Data.GetExcelSheet<Aetheryte>().Where(a => a.Territory.RowId == territory && a.AethernetGroup != 0 && !a.Invisible).ToDictionary(a => a.RowId);
        if (rows.Count < 2 || !Services.Data.GetExcelSheet<TerritoryType>().TryGetRow(territory, out var t)) return Array.Empty<AethernetStop>();
        var bg = t.Bg.ExtractText();
        var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
        if (cut < 0 || Services.Data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/planmap.lgb") is not { } layout) return Array.Empty<AethernetStop>();
        var stops = new Dictionary<uint, AethernetStop>();
        foreach (var layer in layout.Layers)
            foreach (var o in layer.InstanceObjects)
            {
                if (o.AssetType != LayerEntryType.Aetheryte || o.Object is not LayerCommon.AetheryteInstanceObject a || !rows.TryGetValue(a.ParentData.BaseId, out var row)) continue;
                var p = o.Transform.Translation;
                stops.TryAdd(row.RowId, new AethernetStop(row.RowId, row.AethernetName.ValueNullable?.Name.ExtractText() ?? string.Empty, new Vector3(p.X, p.Y, p.Z), row.IsAetheryte));
            }
        return stops.Values.ToArray();
    }
}
