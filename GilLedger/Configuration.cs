using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Configuration;

namespace GilLedger;

/// <summary>The plugin's settings, kept by Dalamud with the plugin's config.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>The token from the site (under The plugin), "mlp_" and 43 letters. Never logged.</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>
    /// This install's own salt for characters' keys (<see cref="Core.SiteLink.CharacterKey"/>): made once,
    /// so the site never sees a content id.
    /// </summary>
    public string Salt { get; set; } = string.Empty;

    /// <summary>A run pauses when someone sends you a tell.</summary>
    public bool PauseOnTell { get; set; } = true;

    /// <summary>Bag slots a run leaves free: it pauses rather than fill them (buying, taking from retainers).</summary>
    public int KeepFreeSlots { get; set; } = 5;

    /// <summary>The most the market board may spend in one run, all together, in gil (0: only the gil agreed for the run).</summary>
    public int MarketCeiling { get; set; }

    /// <summary>What a run's planned worlds run out of is looked for on the others it may buy on (Universalis is asked which).</summary>
    public bool TryOtherWorlds { get; set; } = true;

    /// <summary>What a run's planned worlds run out of is bought from a vendor when one sells it: for gil, scrips or tomestones.</summary>
    public bool TryVendors { get; set; } = true;

    /// <summary>What GatherBuddy Reborn can't get to is bought instead (<see cref="Core.BuyInstead"/>). Off: the run pauses for it, once the rest is gathered.</summary>
    public bool BuyIfStuck { get; set; } = true;

    /// <summary>
    /// Clicks not yet seen working in the game (opening a retainer's item menu, entrusting) go without
    /// holding for you. Off: the run holds before each until you press Continue.
    /// </summary>
    public bool TrustClicks { get; set; }

    /// <summary>AutoRetainer is held (its "suppressed" state) while a run goes, and let be after.</summary>
    public bool HoldAutoRetainer { get; set; } = true;

    /// <summary>The small window over the game while a run goes.</summary>
    public bool ShowHud { get; set; } = true;

    /// <summary>The site may pause, resume, skip and stop a run in hand (its buttons on the run's page).</summary>
    public bool LetSiteControl { get; set; } = true;

    /// <summary>Pauses, stops and the end of a run said in chat.</summary>
    public bool ChatMessages { get; set; } = true;

    // Before 0.1.33 the run in hand was kept here, one for both game clients: read once into Core.RunStore
    // (MoveRun), then left empty.

    public string RunInHand { get; set; } = string.Empty;

    public Dictionary<string, long> LineSpent { get; set; } = new();

    public string AnyPriceRun { get; set; } = string.Empty;

    public string GatherInsteadRun { get; set; } = string.Empty;

    public string GatherInstead { get; set; } = string.Empty;

    /// <summary>A run in hand kept in the settings by an earlier version goes to its own file (unless it has one).</summary>
    public void MoveRun(Core.RunStore runs)
    {
        if (RunInHand.Length == 0 && LineSpent.Count == 0 && AnyPriceRun.Length == 0 && GatherInsteadRun.Length == 0) return;
        if (Guid.TryParse(RunInHand, out var run) && !runs.Has(run))
            runs.Put(run, new Core.RunRecord
            {
                LineSpent = LineSpent,
                AnyPrice = AnyPriceRun == RunInHand,
                GatherInstead = GatherInsteadRun == RunInHand ? GatherInstead : string.Empty,
            });
        RunInHand = AnyPriceRun = GatherInsteadRun = GatherInstead = string.Empty;
        LineSpent = new();
        Save();
    }

    /// <summary>
    /// Saves the settings. Two game clients on this PC share the file, so a setting this one didn't change since it
    /// last read or wrote the file is taken from the file first (the other's change kept, not written over).
    /// </summary>
    public void Save()
    {
        try
        {
            if (seen != null && ReadFile() is { } disk)
                foreach (var p in Kept)
                    if (disk.TryGetPropertyValue(p.Name, out var there) && there != null
                        && JsonNode.DeepEquals(Of(p), seen[p.Name]) && !JsonNode.DeepEquals(Of(p), there))
                        p.SetValue(this, there.Deserialize(p.PropertyType));
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "Gil Ledger couldn't read its settings file before saving: saved as they are here");
        }
        Services.PluginInterface.SavePluginConfig(this);
        Remember();
    }

    /// <summary>What the settings were as this client last read or wrote them (<see cref="Save"/>).</summary>
    public void Remember() => seen = new JsonObject(Kept.Select(p => KeyValuePair.Create(p.Name, Of(p))));

    private JsonObject? seen;

    private static readonly PropertyInfo[] Kept = typeof(Configuration).GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite).ToArray();

    private JsonNode? Of(PropertyInfo p) => JsonSerializer.SerializeToNode(p.GetValue(this), p.PropertyType);

    /// <summary>The settings file as it is now, without the type names Dalamud writes in it.</summary>
    private static JsonObject? ReadFile()
    {
        var file = Services.PluginInterface.ConfigFile;
        if (!file.Exists) return null;
        var node = JsonNode.Parse(File.ReadAllText(file.FullName));
        Untyped(node);
        return node as JsonObject;
    }

    private static void Untyped(JsonNode? node)
    {
        if (node is not JsonObject o) return;
        o.Remove("$type");
        foreach (var (_, v) in o.ToList()) Untyped(v);
    }
}
