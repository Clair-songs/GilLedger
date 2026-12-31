using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using GilLedger.Core;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;

namespace GilLedger.Game;

/// <summary>An NPC selling an item for gil, or for scrips or tomestones, and where they stand: what a vendor step needs to walk there and buy it.</summary>
/// <param name="Price">Gil for one (the item's PriceMid, what a gil shop asks), or what one exchange costs in <see cref="Currency"/>.</param>
/// <param name="ShopName">The shop's name as the NPC's menu lists it, or empty.</param>
/// <param name="District">A residential district's key ("mist") when the NPC stands in one, else null.</param>
public sealed record VendorOffer(uint Price, uint NpcId, string NpcName, uint ShopId, string ShopName, uint TerritoryId, string PlaceName, Vector3? Position, string? District)
{
    /// <summary>What it's paid in (<see cref="Coins"/>): the currency's item, or 0 for gil.</summary>
    public uint Currency { get; init; }

    /// <summary>How many one exchange gives (for gil always 1).</summary>
    public int Gives { get; init; } = 1;

    /// <summary>In a scrip exchange (the game's InclusionShop, <see cref="ShopId"/>): the item's page in its list of kinds, from 0. -1: another shop.</summary>
    public int Page { get; init; } = -1;

    /// <summary>In a scrip exchange: the shop within the page, from 1, and how many the page has.</summary>
    public int SubPage { get; init; }

    public int SubPages { get; init; }

    /// <summary>The words of the NPC's menu entries on the way to the shop (for gil: the headings its name is under, if any).</summary>
    public IReadOnlyList<string> Menus { get; init; } = Array.Empty<string>();

    /// <summary>The quests that must be done for the NPC to offer the shop, for the shop to sell it, or for you to get to its district.</summary>
    public IReadOnlyList<uint> Quests { get; init; } = Array.Empty<uint>();

    public bool Located => TerritoryId != 0 && Position != null;

    public string Where() => $"{NpcName}, {(PlaceName.Length > 0 ? PlaceName : "somewhere not known")}";
}

/// <summary>The residential districts' outdoor areas (Decorium's plugin's Residential).</summary>
public static class Residential
{
    /// <summary>The district's key for a ward's territory name ("s1h1" Mist … "r1h1" Empyreum), or null.</summary>
    public static string? DistrictOf(string territoryName)
    {
        var n = territoryName.ToLowerInvariant();
        if (n.Length != 4 || n[1] != '1' || n[2] != 'h' || n[3] != '1') return null;
        return n[0] switch
        {
            's' => "mist",
            'f' => "lavender-beds",
            'w' => "goblet",
            'e' => "shirogane",
            'r' => "empyreum",
            _ => null,
        };
    }

    /// <summary>The aetheryte of the city whose Residential District Aethernet goes to a district (Lifestream's ResidentialAetheryteKind).</summary>
    public static uint CityAetheryte(string? district) => district switch
    {
        "mist" => 8,
        "lavender-beds" => 2,
        "goblet" => 9,
        "shirogane" => 111,
        "empyreum" => 70,
        _ => 0,
    };

    /// <summary>The quest that opens a district to you: "Where the Heart Is", "I Dream of Shirogane", "Ascending to Empyreum".</summary>
    public static uint Quest(string? district) => district switch
    {
        "lavender-beds" => 66748,
        "goblet" => 66749,
        "mist" => 66750,
        "shirogane" => 68167,
        "empyreum" => 69708,
        _ => 0,
    };

    /// <summary>What an ENpcBase's ENpcData row is, by its range (the id's high 16 bits).</summary>
    public static int KindOf(uint dataId) => (int)(dataId >> 16);

    public const int GilShop = 0x0004;
    public const int CustomTalk = 0x000B;
    public const int TopicSelect = 0x0032;
    public const int PreHandler = 0x0036;
    public const int SpecialShop = 0x001B;
    public const int InclusionShop = 0x003A;
}

/// <summary>
/// Which NPCs sell which items for gil, scrips or tomestones, and where they stand: worked out once from the game's
/// data, in the background, when the plugin loads (it goes through every NPC and every such shop), then kept.
/// Until it's ready every item has no offers. As Decorium's plugin's VendorData: an NPC's shops
/// are found from its ENpcBase's ENpcData (a GilShop itself, or one reached through a TopicSelect, a
/// PreHandler or a CustomTalk's script arguments), and so are the shops that take scrips and
/// tomestones (a SpecialShop itself, or a page of an InclusionShop, the scrip exchanges); its spot is its Level row, or the zone's own layout
/// files (the residential districts' NPCs have no Level row, nor have some cities' merchants).
/// Only zones with an aetheryte, and the wards: a vendor step teleports there.
/// </summary>
public sealed class Vendors
{
    private volatile Dictionary<uint, List<VendorOffer>>? byItem;

    private volatile Dictionary<(string Name, uint Territory), List<Vector3>>? spotsByName;

    public bool Ready => byItem != null;

    public void WarmUp() => System.Threading.Tasks.Task.Run(() =>
    {
        try
        {
            var started = DateTime.UtcNow;
            Build();
            Services.Log.Debug($"Gil Ledger read the vendors: {byItem?.Count ?? 0} items in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "Gil Ledger couldn't read the game's vendors: vendor steps can't find them");
            byItem = new Dictionary<uint, List<VendorOffer>>();
            spotsByName = new Dictionary<(string, uint), List<Vector3>>();
        }
    });

    /// <summary>Every NPC selling an item for gil, scrips or tomestones (each place they stand), or none.</summary>
    public IReadOnlyList<VendorOffer> Offers(uint itemId) =>
        byItem is { } t && t.TryGetValue(itemId, out var list) ? list : (IReadOnlyList<VendorOffer>)Array.Empty<VendorOffer>();

    /// <summary>Everywhere an NPC of that name stands in a territory (a ward's main division and its subdivision each have one).</summary>
    public IReadOnlyList<Vector3> SpotsOf(string npcName, uint territory) =>
        spotsByName is { } s && s.TryGetValue((npcName, territory), out var list) ? list : (IReadOnlyList<Vector3>)Array.Empty<Vector3>();

    /// <summary>
    /// The offers a vendor line may mean, all as cheap, the best first: of the NPC and zone the site named when one matches,
    /// else of that NPC anywhere, else of everyone standing somewhere known; outside the residential districts before
    /// in them. <paramref name="usable"/> rules out what can't be used (an aetheryte not attuned, a quest not done).
    /// </summary>
    /// <param name="currency">What it's paid in: 0 for gil.</param>
    public IReadOnlyList<VendorOffer> Options(uint itemId, string? npc, string? zone, uint currency, Func<VendorOffer, bool> usable)
    {
        var offers = Offers(itemId).Where(o => o.Currency == currency && o.Located && usable(o)).ToList();
        bool Same(string a, string? b) => b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        var named = offers.Where(o => Same(o.NpcName, npc)).ToList();
        if (named.Any(o => Same(o.PlaceName, zone))) named.RemoveAll(o => !Same(o.PlaceName, zone));
        if (named.Count > 0) offers = named;
        if (offers.Count == 0) return offers;
        double Each(VendorOffer o) => (double)o.Price / o.Gives;
        var least = offers.Min(Each);
        // (For scrips and tomestones the newest NPC, as the site names it: the old cities' may want quests of their own.)
        return offers.Where(o => Each(o) <= least).OrderBy(o => o.District != null).ThenBy(o => currency == 0 ? o.NpcId : uint.MaxValue - o.NpcId).ToList();
    }

    /// <summary>The best of <see cref="Options"/>, or null.</summary>
    public VendorOffer? Choose(uint itemId, string? npc, string? zone, uint currency, Func<VendorOffer, bool> usable) =>
        Options(itemId, npc, zone, currency, usable).FirstOrDefault();

    private sealed record Exchange(uint Item, int Gives, uint Cost, uint Coin, uint[] Quests);

    private readonly record struct Spot(uint Territory, Vector3 Position);

    /// <summary>The game's quests' rows begin here.</summary>
    private const uint FirstQuest = 0x10000;

    private void Build()
    {
        var items = Services.Data.GetExcelSheet<Item>();
        var shopItems = new Dictionary<uint, List<uint>>();
        foreach (var row in Services.Data.GetSubrowExcelSheet<GilShopItem>())
            foreach (var sub in row)
            {
                var id = sub.Item.RowId;
                if (id == 0) continue;
                // Behind a quest or an achievement: left out (the shop may not show it).
                if (sub.AchievementRequired.RowId != 0) continue;
                var quest = false;
                foreach (var q in sub.QuestRequired)
                    quest |= q.RowId != 0;
                if (quest) continue;
                if (!shopItems.TryGetValue(row.RowId, out var list)) shopItems[row.RowId] = list = new List<uint>();
                list.Add(id);
            }

        var shopNames = new Dictionary<uint, string>();
        var shopQuests = new Dictionary<uint, uint[]>();
        var gilShops = Services.Data.GetExcelSheet<GilShop>();
        foreach (var id in shopItems.Keys.ToList())
        {
            var known = gilShops.TryGetRow(id, out var shop);
            var quest = known ? shop.Quest.RowId : 0;
            // Not a quest's row: something else opens it (the shops of the relic weapons' replicas). Left out.
            if (quest is > 0 and < FirstQuest)
            {
                shopItems.Remove(id);
                continue;
            }
            shopNames[id] = known ? shop.Name.ExtractText() : string.Empty;
            // Their menu doesn't have the shop until it's done (the allied societies' vendors).
            shopQuests[id] = quest == 0 ? Array.Empty<uint>() : new[] { quest };
        }

        // What the shops that take scrips or tomestones sell: one item for one of those currencies.
        var tomestones = new Dictionary<uint, uint>();
        foreach (var t in Services.Data.GetExcelSheet<TomestonesItem>())
            if (t.Tomestones.RowId != 0) tomestones[t.Tomestones.RowId] = t.Item.RowId;
        var exchanges = new Dictionary<uint, List<Exchange>>();
        var specials = Services.Data.GetExcelSheet<SpecialShop>();
        foreach (var shop in specials)
            foreach (var e in shop.Item)
            {
                var gets = e.ReceiveItems.Where(r => r.Item.RowId != 0 && r.ReceiveCount > 0).ToList();
                var costs = e.ItemCosts.Where(c => c.ItemCost.RowId != 0 && c.CurrencyCost > 0).ToList();
                if (gets.Count != 1 || costs.Count != 1 || gets[0].ReceiveHq || costs[0].CollectabilityCost > 0 || e.AchievementUnlock.RowId != 0 || shop.RequiredFestival.RowId != 0) continue;
                var coin = Coins.Of(costs[0].ItemCost.RowId, shop.UseCurrencyType, tomestones);
                if (coin == 0) continue;
                if (!exchanges.TryGetValue(shop.RowId, out var list)) exchanges[shop.RowId] = list = new List<Exchange>();
                list.Add(new Exchange(gets[0].Item.RowId, (int)gets[0].ReceiveCount, costs[0].CurrencyCost, coin, new[] { shop.Quest.RowId, e.Quest.RowId }.Where(q => q != 0).ToArray()));
            }
        // A scrip exchange's pages, each a list of such shops.
        var pages = new Dictionary<uint, List<(uint Shop, int Page, int SubPage, int SubPages)>>();
        var inclusions = Services.Data.GetExcelSheet<InclusionShop>();
        var series = Services.Data.GetSubrowExcelSheet<InclusionShopSeries>();
        foreach (var shop in inclusions)
            for (var page = 0; page < shop.Category.Count; page++)
            {
                if (shop.Category[page].RowId == 0 || shop.Category[page].ValueNullable is not { } category) continue;
                if (!series.TryGetRow(category.InclusionShopSeries.RowId, out var subs)) continue;
                foreach (var sub in subs)
                {
                    if (!exchanges.ContainsKey(sub.SpecialShop.RowId)) continue;
                    if (!pages.TryGetValue(shop.RowId, out var list)) pages[shop.RowId] = list = new();
                    list.Add((sub.SpecialShop.RowId, page, sub.SubrowId + 1, subs.Count));
                }
            }

        var topics = Services.Data.GetExcelSheet<TopicSelect>();
        var handlers = Services.Data.GetExcelSheet<PreHandler>();
        var talks = Services.Data.GetExcelSheet<CustomTalk>();
        var reached = new Dictionary<uint, uint[]>();
        void ShopsOf(uint dataId, HashSet<uint> into, int depth)
        {
            if (dataId == 0 || depth > 3) return;
            var kind = Residential.KindOf(dataId);
            if (kind == Residential.GilShop)
            {
                if (shopItems.ContainsKey(dataId)) into.Add(dataId);
                return;
            }
            if (kind is Residential.SpecialShop or Residential.InclusionShop)
            {
                if (exchanges.ContainsKey(dataId) || pages.ContainsKey(dataId)) into.Add(dataId);
                return;
            }
            if (kind is not (Residential.TopicSelect or Residential.PreHandler or Residential.CustomTalk)) return;
            if (reached.TryGetValue(dataId, out var known))
            {
                into.UnionWith(known);
                return;
            }
            var found = new HashSet<uint>();
            switch (kind)
            {
                case Residential.TopicSelect:
                    if (topics.TryGetRow(dataId, out var topic))
                        foreach (var s in topic.Shop)
                            ShopsOf(s.RowId, found, depth + 1);
                    break;
                case Residential.PreHandler:
                    if (handlers.TryGetRow(dataId, out var pre)) ShopsOf(pre.Target.RowId, found, depth + 1);
                    break;
                default:
                    if (talks.TryGetRow(dataId, out var talk))
                        foreach (var s in talk.Script)
                            if (Residential.KindOf(s.ScriptArg) is Residential.GilShop or Residential.SpecialShop or Residential.InclusionShop) ShopsOf(s.ScriptArg, found, depth + 1);
                    break;
            }
            reached[dataId] = found.ToArray();
            into.UnionWith(found);
        }
        // The words of the menu entries from an NPC's list to one of their shops, or null when it doesn't lead there.
        List<string>? WayTo(uint dataId, uint shop, int depth)
        {
            if (dataId == 0 || depth > 3) return null;
            List<string> With(List<string> rest, params string[] words) => words.Where(w => w.Trim().Length > 0).Concat(rest).ToList();
            if (dataId == shop)
                return With(new(), specials.TryGetRow(shop, out var special) ? special.Name.ExtractText() : string.Empty, inclusions.TryGetRow(shop, out var inclusion) ? inclusion.ShopName.ExtractText() : string.Empty);
            switch (Residential.KindOf(dataId))
            {
                case Residential.TopicSelect when topics.TryGetRow(dataId, out var topic):
                    foreach (var s in topic.Shop)
                        if (WayTo(s.RowId, shop, depth + 1) is { } rest) return With(rest, topic.Name.ExtractText());
                    break;
                case Residential.PreHandler when handlers.TryGetRow(dataId, out var pre):
                    if (WayTo(pre.Target.RowId, shop, depth + 1) is { } after) return With(after, pre.Unknown0.ExtractText());
                    break;
                case Residential.CustomTalk when talks.TryGetRow(dataId, out var talk):
                    foreach (var s in talk.Script)
                        if (s.ScriptArg == shop) return With(WayTo(shop, shop, depth + 1)!, talk.Name.ExtractText(), talk.MainOption.ExtractText(), talk.SubOption.ExtractText());
                    break;
            }
            return null;
        }
        var npcShops = new Dictionary<uint, HashSet<uint>>();
        var scratch = new HashSet<uint>();
        foreach (var npc in Services.Data.GetExcelSheet<ENpcBase>())
        {
            scratch.Clear();
            foreach (var d in npc.ENpcData)
                ShopsOf(d.RowId, scratch, 0);
            if (scratch.Count > 0) npcShops[npc.RowId] = new HashSet<uint>(scratch);
        }

        var spots = new Dictionary<uint, List<Spot>>();
        void AddSpot(uint npc, Spot spot)
        {
            if (!spots.TryGetValue(npc, out var list)) spots[npc] = list = new List<Spot>();
            if (list.All(s => s.Territory != spot.Territory || Vector3.Distance(s.Position, spot.Position) > 3)) list.Add(spot);
        }
        foreach (var level in Services.Data.GetExcelSheet<Level>())
        {
            var npc = level.Object.RowId;
            if (npc == 0 || !npcShops.ContainsKey(npc) || level.Territory.RowId == 0) continue;
            AddSpot(npc, new Spot(level.Territory.RowId, new Vector3(level.X, level.Y, level.Z)));
        }
        var territories = Services.Data.GetExcelSheet<TerritoryType>();
        var teleports = Services.Data.GetExcelSheet<Aetheryte>().Where(a => a.IsAetheryte && a.Territory.RowId != 0).Select(a => a.Territory.RowId).ToHashSet();
        var layoutsRead = new HashSet<string>();
        foreach (var t in territories)
        {
            var ward = Residential.DistrictOf(t.Name.ExtractText()) != null;
            if (!ward && !teleports.Contains(t.RowId)) continue;
            var bg = t.Bg.ExtractText();
            var cut = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (cut < 0 || !layoutsRead.Add(bg[..cut])) continue;
            foreach (var file in ward ? new[] { "planevent.lgb", "planlive.lgb", "bg.lgb" } : new[] { "planevent.lgb", "planlive.lgb" })
            {
                LgbFile? lgb = null;
                try
                {
                    lgb = Services.Data.GetFile<LgbFile>($"bg/{bg[..cut]}/level/{file}");
                }
                catch (Exception ex)
                {
                    Services.Log.Debug(ex, $"Couldn't read {file} of {t.Name.ExtractText()}");
                }
                if (lgb == null) continue;
                foreach (var layer in lgb.Layers)
                    foreach (var obj in layer.InstanceObjects)
                    {
                        if (obj.AssetType != LayerEntryType.EventNPC || obj.Object is not LayerCommon.ENPCInstanceObject e) continue;
                        var npc = e.ParentData.ParentData.BaseId;
                        if (!npcShops.ContainsKey(npc)) continue;
                        var p = obj.Transform.Translation;
                        AddSpot(npc, new Spot(t.RowId, new Vector3(p.X, p.Y, p.Z)));
                    }
            }
        }

        var residents = Services.Data.GetExcelSheet<ENpcResident>();
        var places = new Dictionary<uint, (string Place, string? District)>();
        (string Place, string? District) PlaceOf(uint territory)
        {
            if (places.TryGetValue(territory, out var p)) return p;
            p = territories.TryGetRow(territory, out var t)
                ? (t.PlaceName.ValueNullable?.Name.ExtractText() ?? string.Empty, Residential.DistrictOf(t.Name.ExtractText()))
                : (string.Empty, null);
            places[territory] = p;
            return p;
        }
        var offers = new Dictionary<uint, List<VendorOffer>>();
        var bases = Services.Data.GetExcelSheet<ENpcBase>();
        var names = new Dictionary<(string, uint), List<Vector3>>();
        foreach (var (npc, shops) in npcShops)
        {
            var name = residents.TryGetRow(npc, out var res) ? NpcName(res.Singular.ExtractText()) : string.Empty;
            if (name.Length == 0) name = "Vendor";
            var at = spots.TryGetValue(npc, out var list) ? list : new List<Spot>();
            foreach (var spot in at)
            {
                if (!names.TryGetValue((name, spot.Territory), out var where)) names[(name, spot.Territory)] = where = new List<Vector3>();
                where.Add(spot.Position);
            }
            void Offer(uint item, VendorOffer offer)
            {
                if (!offers.TryGetValue(item, out var l)) offers[item] = l = new List<VendorOffer>();
                foreach (var spot in at)
                {
                    var (place, district) = PlaceOf(spot.Territory);
                    var quest = Residential.Quest(district);
                    l.Add(offer with
                    {
                        TerritoryId = spot.Territory, PlaceName = place, Position = spot.Position, District = district,
                        Quests = quest == 0 ? offer.Quests : offer.Quests.Append(quest).ToArray(),
                    });
                }
            }
            foreach (var shop in shops)
            {
                if (at.Count == 0) continue;
                var menus = bases.TryGetRow(npc, out var who) ? who.ENpcData.Select(d => WayTo(d.RowId, shop, 0)).FirstOrDefault(w => w != null) : null;
                menus ??= new List<string>();
                if (shopItems.TryGetValue(shop, out var sold))
                {
                    foreach (var item in sold)
                        if (items.TryGetRow(item, out var it) && it.PriceMid != 0) Offer(item, new VendorOffer(it.PriceMid, npc, name, shop, shopNames[shop], 0, string.Empty, null, null) { Menus = menus, Quests = shopQuests[shop] });
                    continue;
                }
                var unlock = inclusions.TryGetRow(shop, out var book) ? book.UnlockQuest.RowId : 0;
                foreach (var (within, page, subPage, subPages) in pages.TryGetValue(shop, out var in_) ? in_ : new() { (shop, -1, 0, 0) })
                    foreach (var e in exchanges[within])
                        Offer(e.Item, new VendorOffer(e.Cost, npc, name, shop, string.Empty, 0, string.Empty, null, null)
                        {
                            Currency = e.Coin, Gives = e.Gives, Page = page, SubPage = subPage, SubPages = subPages,
                            Menus = menus, Quests = unlock == 0 ? e.Quests : e.Quests.Append(unlock).ToArray(),
                        });
            }
        }
        spotsByName = names;
        byItem = offers;
    }

    /// <summary>An NPC's name as the game writes it in a sentence ("material supplier") with capitals, as on its nameplate.</summary>
    private static string NpcName(string singular) =>
        singular.Length > 0 && char.IsLower(singular[0]) ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(singular) : singular;
}
