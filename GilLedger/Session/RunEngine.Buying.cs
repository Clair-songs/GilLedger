using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using GilLedger.Automation;
using GilLedger.Core;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>
/// Buying (Decorium's plugin's errand buying): at gil shops, the line's price; on the market
/// board, the cheapest listings at or under the line's <c>maxPrice</c> (<see cref="MarketRule"/>). Never
/// past the gil agreed for the run (<c>maxGil</c>), your market ceiling or your gil, and never into the
/// bag slots you keep free (a run sent at any price, <see cref="RunFile.AnyPrice"/>, skips the gil agreed and
/// buys up to 3 times each line's price). Every purchase question the game asks is checked against what was chosen
/// (the price, and the item's name at a shop) before it's answered yes; anything else is said no to.
/// </summary>
public sealed partial class RunEngine
{
    private long MaxGil => File?.MaxGil ?? 0;

    /// <summary>The run buys at any price (<see cref="RunFile.AnyPrice"/>): past its gil, and up to 3 times each line's price.</summary>
    private bool AnyPrice => File?.AnyPrice == true;

    /// <summary>The most the run may spend: its gil agreed, or no end at any price (your gil still is one).</summary>
    private long GilCap => AnyPrice ? long.MaxValue / 4 : MaxGil;

    /// <summary>Counts a purchase's gil, against the run's (and, on the market, its line's) budget.</summary>
    private void Count(RunLine line, bool market, long gil)
    {
        purchase = null;
        if (!market)
        {
            VendorSpent += gil;
            return;
        }
        MarketSpent += gil;
        lineSpent[line] = lineSpent.GetValueOrDefault(line) + gil;
        KeepLineSpent();
    }

    /// <summary>The market lines' spending kept in the settings, for a run picked up again after a reload.</summary>
    private void KeepLineSpent()
    {
        var kept = new Dictionary<string, long>();
        foreach (var s in File?.Steps ?? Array.Empty<RunStep>())
            for (var i = 0; i < s.Lines.Count; i++)
                if (lineSpent.TryGetValue(s.Lines[i], out var gil)) kept[$"{s.Id}/{i}"] = gil;
        if (kept.Count == 0 && config.LineSpent.Count == 0) return;
        config.LineSpent = kept;
        config.Save();
    }

    /// <summary>
    /// A purchase the run paused on before it was seen to come: counted once its item is in your bags or its
    /// gil is gone, let go when neither shows in time. True while it's still not known.
    /// </summary>
    private bool SettlePurchase()
    {
        if (purchase is not { } p) return false;
        // Logged out, another character or between zones: your bags and gil can't be gone by.
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null || Services.PlayerState.ContentId != runBy) return true;
        if (InGame.BagCount(p.Line.Item) > p.BagsBefore || InGame.Gil() < p.GilBefore)
        {
            Count(p.Line, p.Market, p.Cost);
            Say(HelperNames.Ledger, $"The last purchase of {InGame.ItemName(p.Line.Item)} went through: {p.Cost:N0} gil counted.");
            Touch(true);
            return false;
        }
        if (DateTime.UtcNow - p.At < PurchaseWait) return true;
        purchase = null;
        return false;
    }

    private bool Usable(VendorOffer o)
    {
        var aetheryte = o.District != null ? Residential.CityAetheryte(o.District) : InGame.AetheryteOf(o.TerritoryId);
        return aetheryte != 0 && InGame.Attuned(aetheryte);
    }

    // ---------------------------------------------------------------------------------------------
    // Vendors.

    private void AddVendors(RunStep step)
    {
        var lines = step.Lines.Where(l => !StepMath.LineDone(step.Kind, l, Have(l))).ToList();
        if (!vendors.Ready)
        {
            StepProblem("The game's vendors are still being read (a few seconds after loading): Resume in a moment.");
            return;
        }
        var chosen = new List<(RunLine Line, VendorOffer Offer)>();
        var none = new List<string>();
        foreach (var l in lines)
        {
            if (vendors.Choose(l.Item, l.Npc, l.Zone, Usable) is { } o) chosen.Add((l, o));
            else none.Add(InGame.ItemName(l.Item));
        }
        if (none.Count > 0) Say(HelperNames.Ledger, $"No vendor the plugin can get to sells {string.Join(", ", none)} (an aetheryte not attuned?): left for you.");
        // One visit per NPC and place: each of their shops in turn.
        foreach (var g in chosen.GroupBy(c => (c.Offer.NpcId, c.Offer.TerritoryId)))
        {
            var v = g.First().Offer;
            Add($"Going to {v.Where()}", () => VendorTravelSteps(v), HelperNames.Lifestream);
            var first = true;
            foreach (var shop in g.GroupBy(c => c.Offer.ShopId))
            {
                var offer = shop.First().Offer;
                var another = !first;
                Add($"Opening {v.NpcName}'s shop", () => OpenShopSteps(offer, another));
                first = false;
                foreach (var (line, o) in shop)
                    Add($"Buying {InGame.ItemName(line.Item)} from {v.NpcName}", () => BuySteps(step, line, o));
            }
            Add($"Closing {v.NpcName}'s shop", () => new List<Step>
            {
                Step.Act("Close the shop", () =>
                {
                    GameUi.Close(ErrandTable.Shop);
                    GameUi.Close(ErrandTable.SelectIconString);
                    GameUi.Close(ErrandTable.SelectString);
                    return StepOutcome.Done;
                }),
                Step.Wait("The shop closes", () => !GameUi.IsOpen(ErrandTable.Shop), TimeSpan.FromSeconds(3), StepStatus.Done),
            });
        }
    }

    private List<Step> VendorTravelSteps(VendorOffer v)
    {
        var steps = new List<Step>();
        if (v.District != null) steps.AddRange(DistrictSteps(v.District, v.PlaceName));
        else steps.AddRange(TeleportSteps(v.TerritoryId, v.PlaceName.Length > 0 ? v.PlaceName : "the vendor's zone"));
        var at = v.Position!.Value;
        // The one in sight, else the nearest spot of an NPC of that name in this zone (a ward's
        // subdivision has its own merchant, and the two divisions can't be walked between).
        Vector3 Target()
        {
            if (InGame.NpcOrNamed(v.NpcId, v.NpcName, 60) is { } seen) return seen.Position;
            var nearest = vendors.SpotsOf(v.NpcName, InGame.Territory).Select(p => (Vector3?)p).OrderBy(p => InGame.DistanceTo(p!.Value)).FirstOrDefault();
            return nearest ?? at;
        }
        steps.AddRange(WalkSteps(v.NpcName, () => Target(), NpcReach));
        return steps;
    }

    /// <summary>
    /// Talks to the vendor and goes through their menus until their shop opens. <paramref name="another"/>:
    /// another of their shops, after one: the open one is closed first, and they're talked to again unless
    /// their menu came back by itself.
    /// </summary>
    private List<Step> OpenShopSteps(VendorOffer v, bool another)
    {
        var menus = 0;
        var used = DateTime.MinValue;
        var again = 0;
        Step Opens() => new()
        {
            Label = $"{v.NpcName}'s shop opens",
            Run = () =>
            {
                if (used == DateTime.MinValue) used = DateTime.UtcNow;
                if (GameUi.IsOpen(ErrandTable.Shop)) return StepOutcome.Done;
                if (InGame.MenuEntries() != null)
                {
                    if (++menus > 3) return StepOutcome.Halt($"{v.NpcName}'s menus went on and on.");
                    queue.InsertNext(new[] { PickShop(), Opens() });
                    return StepOutcome.Done;
                }
                if (GameUi.IsOpen(ErrandTable.Talk))
                {
                    queue.InsertNext(new[] { ClickThrough(v.NpcName, () => !GameUi.IsOpen(ErrandTable.Talk)), Opens() });
                    return StepOutcome.Done;
                }
                // Nothing opened (the game refused, mid-jump say): talk to them again, twice at most.
                if (DateTime.UtcNow - used > TimeSpan.FromSeconds(2.5) && again < 2 && InGame.Settled && InGame.NpcOrNamed(v.NpcId, v.NpcName, Reach + 3) is { } npc
                    && !InGame.TargetFirst(npc))
                {
                    again++;
                    used = DateTime.UtcNow;
                    InGame.Interact(npc);
                }
                return StepOutcome.Waiting;
            },
            Timeout = WindowWait,
            TimeoutMessage = $"{v.NpcName}'s shop didn't open.",
        };
        Step PickShop() => new()
        {
            Label = $"Choose \"{v.ShopName}\" in {v.NpcName}'s menu",
            IsAction = true,
            Run = () =>
            {
                if (InGame.MenuEntries() is not { } menu) return StepOutcome.Halt($"{v.NpcName}'s menu closed.");
                var i = v.ShopName.Length == 0 ? -1 : menu.Entries.FindIndex(e => string.Equals(e.Trim(), v.ShopName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (i < 0 && v.ShopName.Length > 0)
                    i = menu.Entries.FindIndex(e => e.Trim().Length > 0
                                                    && (e.Contains(v.ShopName.Trim(), StringComparison.OrdinalIgnoreCase) || v.ShopName.Contains(e.Trim(), StringComparison.OrdinalIgnoreCase)));
                if (i < 0) return StepOutcome.Halt($"{v.NpcName}'s menu has no \"{v.ShopName}\" (it shows: {string.Join(" | ", menu.Entries)}).");
                var call = menu.Addon == ErrandTable.SelectIconString ? ErrandTable.IconMenuPick : ErrandTable.MenuPick;
                return GameUi.Fire(call, UiCallValues.Of(("index", i))) ? StepOutcome.Done : StepOutcome.Halt($"{v.NpcName}'s menu closed.");
            },
        };
        if (!another)
            return new List<Step>
            {
                Use(v.NpcName, () => InGame.NpcOrNamed(v.NpcId, v.NpcName, Reach + 3)),
                Opens(),
            };
        var closedAt = DateTime.MinValue;
        return new List<Step>
        {
            Step.Act("Close the last shop", () =>
            {
                GameUi.Close(ErrandTable.Shop);
                return StepOutcome.Done;
            }),
            new Step
            {
                Label = $"The shop closes ({v.NpcName}'s menu may come back)",
                Run = () =>
                {
                    if (GameUi.IsOpen(ErrandTable.Shop)) return StepOutcome.Waiting;
                    if (InGame.MenuEntries() != null) return StepOutcome.Done;
                    if (closedAt == DateTime.MinValue) closedAt = DateTime.UtcNow;
                    return FreeToUse() && DateTime.UtcNow - closedAt > TimeSpan.FromMilliseconds(400) ? StepOutcome.Done : StepOutcome.Waiting;
                },
                Timeout = TimeSpan.FromSeconds(5),
                TimeoutMessage = $"{v.NpcName}'s shop didn't close.",
            },
            new Step
            {
                Label = $"Talk to {v.NpcName} again (unless their menu is up)",
                IsAction = true,
                Run = () =>
                {
                    if (InGame.MenuEntries() != null) return StepOutcome.Done;
                    if (InGame.NpcOrNamed(v.NpcId, v.NpcName, Reach + 3) is not { } npc) return StepOutcome.Halt($"Couldn't find {v.NpcName} within reach. Near you: {InGame.NamesNear(15)}.");
                    if (InGame.TargetFirst(npc)) return StepOutcome.Waiting;
                    return InGame.Interact(npc) ? StepOutcome.Done : StepOutcome.Halt($"Couldn't talk to {v.NpcName}.");
                },
            },
            Opens(),
        };
    }

    private List<Step> BuySteps(RunStep step, RunLine line, VendorOffer v)
    {
        var before = 0;
        long gilBefore = 0;
        var n = 0;
        DateTime? gilWait = null;
        var stack = InGame.StackSize(line.Item);
        var name = InGame.ItemName(line.Item);
        // The run's price for one: the site's (what it agreed), never above it.
        var price = line.Price > 0 ? line.Price : v.Price;
        List<Step> Once() => new()
        {
            new Step
            {
                Label = $"Buy {name} from {v.NpcName} ({ErrandTable.ShopBuy.Describe()})",
                IsAction = true,
                Timeout = TimeSpan.FromSeconds(15),
                Run = () =>
                {
                    if (SettlePurchase()) return StepOutcome.Waiting;
                    var missing = StepMath.Missing(step.Kind, line, Have(line));
                    if (missing <= 0) return Finished();
                    if (!GameUi.IsOpen(ErrandTable.Shop)) return StepOutcome.Halt($"{v.NpcName}'s shop closed.");
                    if (!AnyPrice && v.Price > price) return StepOutcome.Halt($"{v.NpcName} sells {name} for {v.Price:N0} gil, more than the run's {price:N0}.");
                    n = Math.Min(missing, Math.Min(MaxPerPurchase, stack));
                    if (MarketRule.VendorWhyNot(v.Price, n, GilCap, Spent, InGame.Gil()) is { } why) return StepOutcome.Halt($"Not bought: {why}.");
                    var room = InGame.FreeSlots() - Math.Max(0, config.KeepFreeSlots);
                    if (!InGame.IsCrystal(line.Item) && room < MarketRule.NewSlots(InGame.NqCount(line.Item), n, stack)) return StepOutcome.Halt($"Your bags are nearly full ({InGame.FreeSlots()} free slot{(InGame.FreeSlots() == 1 ? string.Empty : "s")}, {config.KeepFreeSlots} kept free).");
                    var row = InGame.ShopRow(v.ShopId, line.Item);
                    if (row < 0)
                    {
                        Say(HelperNames.Ledger, $"{name} isn't in {v.NpcName}'s list (it may need a quest first): left for you.");
                        return Finished();
                    }
                    before = InGame.BagCount(line.Item);
                    gilBefore = InGame.Gil();
                    Doing = $"Buying {name} from {v.NpcName} · {HelperNames.Ledger}";
                    if (!GameUi.Fire(ErrandTable.ShopBuy, UiCallValues.Of(("row", row), ("count", n)))) return StepOutcome.Halt($"{v.NpcName}'s shop closed.");
                    purchase = new Purchase(line, false, (long)v.Price * n, before, gilBefore, DateTime.UtcNow);
                    return StepOutcome.Done;
                },
            },
            Bought(),
        };
        Step Bought() => new()
        {
            Label = $"{name} comes to your bags",
            Run = () =>
            {
                var now = InGame.BagCount(line.Item);
                if (now < before + n)
                {
                    if (GameUi.YesNoText() is { } question && now == before)
                    {
                        // Only a question about this purchase is answered yes: its price and the item's name.
                        if (!MarketRule.QuestionMatches(question, v.Price, n, (long)v.Price * n) || !MarketRule.MentionsItem(question, name))
                        {
                            GameUi.Close(UiTable.YesNo);
                            purchase = null;
                            return StepOutcome.Halt($"The shop asked \"{question}\", not {n} × {name} for {(long)v.Price * n:N0} gil: said no.");
                        }
                        queue.InsertNext(new[] { Yes(question), Bought() });
                        return StepOutcome.Done;
                    }
                    return StepOutcome.Waiting;
                }
                // The gil may go a frame or two after the item comes: waited for (1.5 s), so it's counted.
                gilWait ??= DateTime.UtcNow;
                if (InGame.Gil() >= gilBefore && DateTime.UtcNow - gilWait.Value < TimeSpan.FromSeconds(1.5)) return StepOutcome.Waiting;
                gilWait = null;
                var spent = Math.Max(0, gilBefore - InGame.Gil());
                // Counted at no less than its price: gil the game hasn't taken off yet (a slow server) still counts against the run's.
                Count(line, false, Math.Max(spent, (long)v.Price * n));
                Say(HelperNames.Ledger, $"Bought {now - before} × {name} for {spent:N0} gil.");
                Touch(true);
                if (spent > (long)v.Price * n) return StepOutcome.Halt($"{name} cost {spent:N0} gil, more than the {(long)v.Price * n:N0} planned.");
                if (!StepMath.LineDone(step.Kind, line, Have(line))) queue.InsertNext(Once());
                return StepOutcome.Done;
            },
            Timeout = TimeSpan.FromSeconds(12),
            TimeoutMessage = $"{name} didn't come to your bags.",
        };
        return Once();
    }

    // ---------------------------------------------------------------------------------------------
    // The market board.

    private void AddMarket(RunStep step)
    {
        var lines = step.Lines.Where(l => !StepMath.LineDone(step.Kind, l, Have(l))).ToList();
        var home = InGame.HomeWorld();
        var here = InGame.CurrentWorld();
        // Your own world's (and "any") first, then each other world.
        var byWorld = lines.GroupBy(l => string.IsNullOrEmpty(l.World) ? here : l.World!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => string.Equals(g.Key, here, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in byWorld)
        {
            var world = g.Key;
            Add($"Going to a market board on {world}", () => BoardSteps(world), HelperNames.Lifestream);
            foreach (var l in g)
            {
                var line = l;
                Add($"Buying {InGame.ItemName(line.Item)} on the market board", () => ListingSteps(step, line));
            }
            Add("Closing the market board", () => new List<Step>
            {
                Step.Act("Close the board", () =>
                {
                    GameUi.Close(ErrandTable.ItemSearchResult);
                    GameUi.Close(ErrandTable.ItemSearch);
                    return StepOutcome.Done;
                }),
            });
        }
        if (home.Length > 0 && (visited || byWorld.Any(g => !string.Equals(g.Key, home, StringComparison.OrdinalIgnoreCase))))
            Add($"Back to {home}", () => InGame.CurrentWorld() == home ? new List<Step>() : HubSteps(null).Concat(WorldSteps(home)).ToList(), HelperNames.Lifestream);
    }

    private List<Step> BoardSteps(string world)
    {
        var steps = new List<Step>();
        if (InGame.CurrentWorld() != world)
        {
            // A world visit leaves from a city's aetheryte.
            steps.AddRange(HubSteps(null));
            steps.AddRange(WorldSteps(world));
        }
        steps.AddRange(HubSteps(Boards()));
        steps.AddRange(WalkSteps("a market board", () => InGame.Me is { } p ? InGame.Nearest(Boards(), p, 150, UsableKinds)?.Position : null));
        steps.Add(UseUntil("the market board", () => InGame.Me is { } me ? InGame.Nearest(Boards(), me, Reach + 2, UsableKinds) : null,
            "The board's search", () => GameUi.IsOpen(ErrandTable.ItemSearch) || GameUi.IsOpen(ErrandTable.ItemSearchResult)));
        return steps;
    }

    private List<Step> ListingSteps(RunStep step, RunLine line)
    {
        var name = InGame.ItemName(line.Item);
        var maxPrice = AnyPrice ? MarketRule.AnyPriceTop(line.MaxPrice) : line.MaxPrice;
        var budget = AnyPrice ? long.MaxValue / 4 : MarketRule.LineBudget(line.Amount, line.MaxPrice);
        var before = 0;
        long gilBefore = 0;
        long cost = 0;
        uint unit = 0;
        var quantity = 0;
        var tried = new HashSet<ulong>();
        ulong listing = 0;
        var gone = false;
        var retryPending = false;
        var misses = 0;
        var firedAt = DateTime.MinValue;
        DateTime? gilWait = null;
        StepOutcome Missed(string why)
        {
            gone = true;
            purchase = null;
            misses++;
            BoardListings.Gone(listing);
            if (misses > 3)
            {
                Say(HelperNames.Ledger, $"{name}: {why}; tried {misses} listings, so it's left for now.");
                return Finished();
            }
            Say(HelperNames.Ledger, $"{name}: {why}. Trying the next listing.");
            retryPending = true;
            return StepOutcome.Done;
        }
        List<Step> Once() => new()
        {
            new Step
            {
                Label = $"Buy a listing of {name} ({ErrandTable.ListingBuy.Describe()})",
                IsAction = true,
                Run = () =>
                {
                    var missing = StepMath.Missing(step.Kind, line, Have(line));
                    if (missing <= 0) return Finished();
                    // The last purchase, paused on before it came: not another until it's known.
                    if (SettlePurchase()) return StepOutcome.Waiting;
                    // A late question from the last listing: no, first.
                    if (GameUi.YesNoText() != null)
                    {
                        GameUi.Close(UiTable.YesNo);
                        return StepOutcome.Waiting;
                    }
                    if (GameUi.IsOpen(ErrandTable.ItemSearchResult) && OtherItemOpen(line.Item, name))
                        return StepOutcome.Halt($"Another item's listings opened in place of {name}'s.");
                    if (BoardListings.Open(line.Item) is not { } listings)
                        return GameUi.IsOpen(ErrandTable.ItemSearchResult) ? StepOutcome.Waiting : StepOutcome.Halt($"{name}'s listings closed.");
                    gone = false;
                    var gil = InGame.Gil();
                    var runLeft = MarketRule.MarketLeft(GilCap, Spent, config.MarketCeiling, MarketSpent);
                    var byCeiling = MarketRule.ByCeiling(GilCap, Spent, config.MarketCeiling, MarketSpent);
                    string? firstWhy = null;
                    // Cheapest for what's still wanted first (a listing is bought whole), then by its price each.
                    foreach (var l in listings.OrderBy(l => MarketRule.CostPerWanted(l.UnitPrice, l.Quantity, l.TotalTax, missing)).ThenBy(l => l.UnitPrice))
                    {
                        if (tried.Contains(l.ListingId)) continue;
                        var why = MarketRule.WhyNot(l.UnitPrice, l.Quantity, l.TotalTax, maxPrice, missing, budget - lineSpent.GetValueOrDefault(line), runLeft, gil, line.Hq, l.Hq, byCeiling);
                        if (why != null)
                        {
                            firstWhy ??= why;
                            continue;
                        }
                        var room = InGame.FreeSlots() - Math.Max(0, config.KeepFreeSlots);
                        if (!InGame.IsCrystal(line.Item) && room < MarketRule.NewSlots(l.Hq ? 0 : InGame.NqCount(line.Item), l.Quantity, InGame.StackSize(line.Item)))
                        {
                            firstWhy ??= $"your bags have {Math.Max(0, room)} free slot{(Math.Max(0, room) == 1 ? string.Empty : "s")} past the {config.KeepFreeSlots} kept free";
                            continue;
                        }
                        cost = MarketRule.Cost(l.UnitPrice, l.Quantity, l.TotalTax);
                        unit = l.UnitPrice;
                        quantity = l.Quantity;
                        tried.Add(l.ListingId);
                        listing = l.ListingId;
                        before = InGame.BagCount(line.Item);
                        gilBefore = gil;
                        Doing = $"Buying {name} on the market board · {HelperNames.Ledger}";
                        Say(HelperNames.Ledger, $"Buying {l.Quantity} × {name} at {l.UnitPrice:N0} gil each ({cost:N0} with tax).");
                        firedAt = DateTime.UtcNow;
                        return GameUi.Fire(ErrandTable.ListingBuy, UiCallValues.Of(("index", l.Row))) ? StepOutcome.Done : StepOutcome.Halt($"{name}'s listings closed.");
                    }
                    Say(HelperNames.Ledger, $"No listing of {name} to buy here ({firstWhy ?? "none listed"}): {missing} left.");
                    return Finished();
                },
                Timeout = TimeSpan.FromSeconds(25),
                TimeoutMessage = $"{name}'s listings didn't come.",
            },
            new Step
            {
                // No question in 5 s: the listing has gone (bought by someone else first); the next one.
                Label = "The board asks to confirm",
                Timeout = TimeSpan.FromSeconds(8),
                Run = () =>
                {
                    if (GameUi.YesNoText() != null) return StepOutcome.Done;
                    if (DateTime.UtcNow - firedAt < TimeSpan.FromSeconds(5)) return StepOutcome.Waiting;
                    return Missed("the board didn't ask to confirm (sold to someone else first?)");
                },
            },
            new Step
            {
                Label = $"Answer yes (buy {name})",
                IsAction = true,
                Run = () =>
                {
                    if (gone) return StepOutcome.Done;
                    // Only the listing chosen: the question must name its cost (another row's is said no to).
                    var question = GameUi.YesNoText();
                    if (!MarketRule.BoardQuestionMatches(question, quantity, cost, (long)unit * quantity))
                    {
                        GameUi.Close(UiTable.YesNo);
                        return Missed($"the board asked \"{question}\", not the {cost:N0} gil listing chosen: said no");
                    }
                    if (!GameUi.Fire(UiTable.YesNoYes)) return StepOutcome.Halt("The yes/no closed.");
                    purchase = new Purchase(line, true, cost, before, gilBefore, DateTime.UtcNow);
                    return StepOutcome.Done;
                },
            },
            new Step
            {
                Label = $"{name} comes to your bags",
                Run = () =>
                {
                    if (!gone)
                    {
                        var came = InGame.BagCount(line.Item);
                        if (came <= before && DateTime.UtcNow - firedAt < TimeSpan.FromSeconds(10)) return StepOutcome.Waiting;
                        // The gil has gone: it's bought and on its way (a slow server). Never another listing meanwhile.
                        if (came <= before && InGame.Gil() < gilBefore) return StepOutcome.Waiting;
                        if (came <= before) Missed("it didn't come to your bags (sold to someone else first?)");
                    }
                    if (gone)
                    {
                        if (retryPending)
                        {
                            retryPending = false;
                            queue.InsertNext(Once());
                        }
                        return StepOutcome.Done;
                    }
                    gilWait ??= DateTime.UtcNow;
                    if (InGame.Gil() >= gilBefore && DateTime.UtcNow - gilWait.Value < TimeSpan.FromSeconds(1.5)) return StepOutcome.Waiting;
                    gilWait = null;
                    var now = InGame.BagCount(line.Item);
                    BoardListings.Gone(listing);
                    var spent = Math.Max(0, gilBefore - InGame.Gil());
                    // Counted at no less than the listing's cost: gil the game hasn't taken off yet still counts.
                    Count(line, true, Math.Max(spent, cost));
                    Say(HelperNames.Ledger, $"Bought {now - before} × {name} for {spent:N0} gil.");
                    Touch(true);
                    if (spent > cost + 1) return StepOutcome.Halt($"That listing cost {spent:N0} gil, more than the {cost:N0} it showed.");
                    if (!AnyPrice && Spent > MaxGil) return StepOutcome.Halt($"The run has spent {Spent:N0} gil, past the {MaxGil:N0} agreed.");
                    if (!StepMath.LineDone(step.Kind, line, Have(line))) queue.InsertNext(Once());
                    return StepOutcome.Done;
                },
                Timeout = TimeSpan.FromSeconds(15),
                TimeoutMessage = $"{name} didn't come to your bags (sold to someone else first?).",
            },
        };
        var steps = SearchSteps(line.Item, name);
        steps.AddRange(Once());
        return steps;
    }

    /// <summary>How long a board search's results take to come (the server's, so not a pace).</summary>
    private static readonly TimeSpan BoardResultsWait = TimeSpan.FromMilliseconds(1500);

    /// <summary>The most results tried one by one from the first when the item isn't found among them by its ID or its name.</summary>
    private const int RowsToTry = 12;

    /// <summary>
    /// The rows to try, in turn, when the item isn't found among the results by its ID or its name: where it ought
    /// to be (<see cref="InGame.GuessedSearchRow"/>) and the two either side, then the first dozen.
    /// </summary>
    private static List<int> RowsToTryFor(uint itemId, string name)
    {
        var guess = InGame.GuessedSearchRow(itemId, name);
        var near = guess < 0 ? Enumerable.Empty<int>() : new[] { 0, 1, -1, 2, -2 }.Select(d => guess + d);
        return near.Concat(Enumerable.Range(0, RowsToTry)).Where(i => i >= 0).Distinct().ToList();
    }

    /// <summary>
    /// Another item's listings are open, not <paramref name="name"/>'s: by the window's title (the item's name),
    /// else by what the board sent last (which can be the last item's, coming late) or the game's search.
    /// </summary>
    private static bool OtherItemOpen(uint itemId, string name)
    {
        var title = GameUi.TextValues(ErrandTable.ItemSearchResult).TryGetValue(2, out var t) ? t.Trim() : string.Empty;
        if (title.Length > 0) return !string.Equals(title, name, StringComparison.OrdinalIgnoreCase);
        var shown = BoardListings.Shown;
        var other = InGame.ListingsItem();
        return (shown != 0 && shown != itemId) || (other != 0 && other != itemId);
    }

    /// <summary>
    /// Searches the board for the item and opens its listings. Its row among the results is found by its ID in
    /// the game's list of them (any row, in view or not: a row is opened by its number, never by scrolling),
    /// else by its name in the window; else the results are tried one by one. Whatever opens is checked to be
    /// the item. When it can't be opened, you're asked to, and the log says why.
    /// </summary>
    private List<Step> SearchSteps(uint itemId, string name)
    {
        var index = -1;
        var byId = false;
        var rows = 0;
        var picks = 0;
        var searches = 1;
        var pickedAt = DateTime.MinValue;
        DateTime? redoAt = null;
        DateTime? searchedAt = null;
        // What the listings window shows, by the board's own word (BoardListings.Shown), else its title.
        bool TitleIs(string? title) => title is { Length: > 0 } && string.Equals(title, name, StringComparison.OrdinalIgnoreCase);
        string? Title() => GameUi.TextValues(ErrandTable.ItemSearchResult).TryGetValue(2, out var t) ? t.Trim() : null;
        bool Opened()
        {
            if (!GameUi.IsOpen(ErrandTable.ItemSearchResult) || OtherItemOpen(itemId, name)) return false;
            if (InGame.Listings(itemId) != null) return true;
            if ((DateTime.UtcNow - BoardListings.AskedAt(itemId)).TotalSeconds <= 10) return false;
            // Nothing came for 10 s: none listed, only when the board sent this item's history (it always does when
            // it answers; a board asked too often doesn't).
            return BoardListings.Shown == itemId || (!BoardListings.Hooked && TitleIs(Title()));
        }
        Step YouOpen(string what, string why)
        {
            BoardListings.Expect(itemId);
            Say(HelperNames.Ledger, $"{why}: {what[..1].ToLowerInvariant()}{what[1..]} {name} and open its listings yourself, and the run goes on.");
            return You($"{what} {name} and open its listings", Opened);
        }
        // The item's row: by its ID in the game's results (how many there are kept too), else by its name.
        var coming = false;
        List<int>? tries = null;
        var tried = 0;
        var wrongs = 0;
        var reopens = 0;
        bool FindRow()
        {
            var (row, count, more) = InGame.SearchResultRow(itemId);
            coming = more;
            if (count > 0) rows = count;
            // Where it ought to be (the board lists a search's results in the order of their IDs: seen in game);
            // then the rows around it and the first dozen, if another item opens.
            var guess = InGame.GuessedSearchRow(itemId, name);
            if (guess >= 0)
            {
                byId = false;
                index = guess;
                tries = RowsToTryFor(itemId, name).Where(i => i != guess).ToList();
                tried = -1;
                return true;
            }
            byId = row >= 0;
            if (byId)
            {
                index = row;
                return true;
            }
            var named = InGame.SearchResultIndex(name);
            if (named < 0) return false;
            index = named;
            return true;
        }
        string NotAmong() => rows > 0 ? $"{name} wasn't found among the board's {rows} results" : $"{name} wasn't found among the board's results";
        return new List<Step>
        {
            Step.Act("Close the last item's listings", () =>
            {
                if (GameUi.IsOpen(ErrandTable.ItemSearchResult) && InGame.ListingsItem() != itemId) GameUi.Close(ErrandTable.ItemSearchResult);
                return StepOutcome.Done;
            }),
            Step.Wait("The board's search", () => Opened() || (GameUi.IsOpen(ErrandTable.ItemSearch) && !GameUi.IsOpen(ErrandTable.ItemSearchResult)), WindowWait, StepStatus.Done),
            new Step
            {
                Label = $"Search the board for \"{name}\"",
                IsAction = true,
                Run = () =>
                {
                    if (Opened()) return StepOutcome.Done;
                    if (name.Length == 0 || GameUi.IsOpen(ErrandTable.ItemSearchResult)
                        || !GameUi.FireValues(ErrandTable.ItemSearch, true, ErrandTable.SearchByWords, null, null, name, name, null, null, null))
                    {
                        queue.InsertNext(new[] { YouOpen("Search the board for", "The board's search couldn't be used") });
                        return StepOutcome.Done;
                    }
                    searchedAt = DateTime.UtcNow;
                    return StepOutcome.Done;
                },
            },
            new Step
            {
                Label = $"Find {name} in the results",
                Run = () =>
                {
                    if (Opened() || searchedAt == null) return StepOutcome.Done;
                    if (FindRow()) return StepOutcome.Done;
                    // A long list comes in parts: waited for while it does (up to 10 s).
                    var waited = DateTime.UtcNow - searchedAt.Value;
                    if (waited < BoardResultsWait || (coming && waited < TimeSpan.FromSeconds(10))) return StepOutcome.Waiting;
                    // Neither its ID nor its name among them: where it ought to be is tried, then the first results.
                    tries = RowsToTryFor(itemId, name);
                    tried = 0;
                    index = tries.Count > 0 ? tries[0] : 0;
                    return StepOutcome.Done;
                },
            },
            new Step
            {
                Label = $"Open {name}'s listings ({ErrandTable.SearchResultPick.Describe()})",
                IsAction = true,
                Run = () =>
                {
                    if (Opened()) return StepOutcome.Done;
                    if (index < 0) index = 0;
                    BoardListings.Expect(itemId);
                    if (!GameUi.Fire(ErrandTable.SearchResultPick, UiCallValues.Of(("index", index))))
                        queue.InsertNext(new[] { YouOpen("Search the board for", "The board's results couldn't be clicked") });
                    pickedAt = DateTime.UtcNow;
                    picks = 1;
                    return StepOutcome.Done;
                },
            },
            new Step
            {
                Label = $"{name}'s listings come",
                Run = () =>
                {
                    if (Opened()) return StepOutcome.Done;
                    var now = DateTime.UtcNow;
                    var resultOpen = GameUi.IsOpen(ErrandTable.ItemSearchResult);
                    var title = resultOpen ? Title() : null;
                    var shown = BoardListings.Shown;
                    var waited = (now - BoardListings.AskedAt(itemId)).TotalSeconds > 10;
                    // Its own window, but the board sent nothing for it in 10 s (asked too often): opened again a little later.
                    if (resultOpen && TitleIs(title) && waited && redoAt == null)
                    {
                        GameUi.Close(ErrandTable.ItemSearchResult);
                        if (++reopens > 3)
                        {
                            queue.InsertNext(new[] { YouOpen("Find", $"The board sent nothing for {name}, {reopens - 1} times") });
                            return StepOutcome.Done;
                        }
                        Services.Log.Information($"Gil Ledger: {name}'s listings opened, but the board sent nothing in 10 s: opening them again.");
                        picks = 0;
                        pickedAt = now + TimeSpan.FromSeconds(3);
                        return StepOutcome.Waiting;
                    }
                    // Another item's, by its title (or the board's word); or nothing to tell it by after 10 s.
                    var unknown = BoardListings.Hooked && shown == 0 && !TitleIs(title) && waited;
                    var wrong = resultOpen && (OtherItemOpen(itemId, name) || unknown);
                    if (wrong)
                    {
                        Services.Log.Information($"Gil Ledger: the board's row {index} opened {(title is { Length: > 0 } ? title : shown != 0 ? $"{InGame.ItemName(shown)} ({shown}, by the board)" : "an item it couldn't tell")}, not {name} ({itemId})."
                                                 + (wrongs++ == 0 ? $" {InGame.SearchState()}" : string.Empty));
                        GameUi.Close(ErrandTable.ItemSearchResult);
                        if (!byId)
                        {
                            // Not known by its ID: the next row to try (its name's row was another item's: all of them).
                            if (tries == null)
                            {
                                tries = RowsToTryFor(itemId, name).Where(i => i != index).ToList();
                                tried = -1;
                            }
                            if (++tried < tries.Count)
                            {
                                index = tries[tried];
                                picks = 0;
                                pickedAt = now + TimeSpan.FromSeconds(1);
                                return StepOutcome.Waiting;
                            }
                            Services.Log.Information($"Gil Ledger didn't find {name} ({itemId}) among the board's results (tried rows {string.Join(", ", tries)}); {InGame.SearchState()}");
                            queue.InsertNext(new[] { YouOpen("Find", NotAmong()) });
                            return StepOutcome.Done;
                        }
                        // Its row by its ID was another item's: the results changed under it, so they're searched again.
                        if (searches >= 3)
                        {
                            queue.InsertNext(new[] { YouOpen("Find", $"Another item opened in place of {name}, {searches} times") });
                            return StepOutcome.Done;
                        }
                        redoAt = now + TimeSpan.FromMilliseconds(600);
                        return StepOutcome.Waiting;
                    }
                    if (redoAt is { } r && now >= r)
                    {
                        redoAt = null;
                        searches++;
                        if (!GameUi.FireValues(ErrandTable.ItemSearch, true, ErrandTable.SearchByWords, null, null, name, name, null, null, null))
                        {
                            queue.InsertNext(new[] { YouOpen("Search the board for", "The board's search couldn't be used") });
                            return StepOutcome.Done;
                        }
                        // Its row is found again in the new results before the next pick.
                        index = -1;
                        pickedAt = now + BoardResultsWait;
                        picks = 0;
                        return StepOutcome.Waiting;
                    }
                    if (redoAt != null || resultOpen) return StepOutcome.Waiting;
                    // Nothing opened: the pick went before the results were there. Picked again every 1.2 s, three times, then searched again.
                    if (now < pickedAt + TimeSpan.FromMilliseconds(picks == 0 ? 0 : 1200)) return StepOutcome.Waiting;
                    if (picks < 3 && GameUi.IsOpen(ErrandTable.ItemSearch))
                    {
                        if (index < 0 && !FindRow()) index = 0;
                        BoardListings.Expect(itemId);
                        GameUi.Fire(ErrandTable.SearchResultPick, UiCallValues.Of(("index", index)));
                        picks++;
                        pickedAt = now;
                        return StepOutcome.Waiting;
                    }
                    if (searches < 3 && GameUi.IsOpen(ErrandTable.ItemSearch))
                    {
                        redoAt = now;
                        return StepOutcome.Waiting;
                    }
                    queue.InsertNext(new[] { YouOpen("Find", $"{name}'s listings didn't open") });
                    return StepOutcome.Done;
                },
                Timeout = TimeSpan.FromSeconds(60),
                TimeoutMessage = $"{name}'s listings didn't come.",
            },
        };
    }
}
