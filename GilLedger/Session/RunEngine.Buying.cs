using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using GilLedger.Automation;
using GilLedger.Core;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>
/// Buying (Decorium's plugin's errand buying): at gil shops, the line's price; on the market
/// board, the cheapest listings at or under the line's <c>maxPrice</c> (<see cref="MarketRule"/>). Never
/// past the gil agreed for the run (<c>maxGil</c>), your market ceiling or your gil, and never into the
/// bag slots you keep free (a run sent at any price, <see cref="RunFile.AnyPrice"/>, skips the gil agreed and
/// each line's price, but only once no world has it within them). What the planned worlds ran out of is looked for at vendors, then on other worlds
/// (<see cref="BoardsDone"/>); scrips and tomestones are spent only in <see cref="ExchangeSteps"/>. Every
/// purchase question the game asks is checked against what was chosen (the price, and the item's name at a shop) before it's answered yes; anything else is said no to.
/// </summary>
public sealed partial class RunEngine
{
    private long MaxGil => File?.MaxGil ?? 0;

    /// <summary>The run buys at any price (<see cref="RunFile.AnyPrice"/>): past its gil and each line's price.</summary>
    private bool AnyPrice => File?.AnyPrice == true;

    /// <summary>The most the run may spend: its gil agreed, or no end at any price (your gil still is one).</summary>
    private long GilCap => AnyPrice ? long.MaxValue / 4 : MaxGil;

    /// <summary>Counts a purchase's gil, against the run's (and, on the market, its line's) budget.</summary>
    private void Count(RunLine line, bool market, long gil)
    {
        purchase = null;
        if (market) MarketSpent += gil;
        else VendorSpent += gil;
        if (line.Consumable) kept.ConsumablesSpent = ConsumablesSpent += gil;
        lineSpent[line] = lineSpent.GetValueOrDefault(line) + gil;
        Keep();
    }

    /// <summary>The run in hand kept in its own file (<see cref="RunStore"/>), its market lines' spending with it, to be picked up again after a reload.</summary>
    private void Keep()
    {
        if (File is not { } file) return;
        kept.Character = RunKey ?? string.Empty;
        kept.LineSpent = new();
        foreach (var s in file.Steps)
            for (var i = 0; i < s.Lines.Count; i++)
                if (lineSpent.TryGetValue(s.Lines[i], out var gil)) kept.LineSpent[$"{s.Id}/{i}"] = gil;
        nodes.Save(kept);
        runs.Put(file.Guid, kept);
    }

    /// <summary>
    /// A purchase the run paused on before it was seen to come: counted once its item is in your bags or its
    /// gil is gone, let go when neither shows in time. True while it's still not known.
    /// </summary>
    /// <param name="now">Counted as soon as its gil is gone (the run is pausing, or paused); else its item is waited for a while.</param>
    private bool SettlePurchase(bool now = false)
    {
        if (purchase is not { } p) return false;
        // Logged out, another character or between zones: your bags and gil can't be gone by.
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null || Services.PlayerState.ContentId != runBy) return true;
        var came = InGame.HeldCount(p.Line.Item) > p.BagsBefore;
        var paid = p.Coin == 0 ? InGame.Gil() < p.GilBefore : InGame.CoinCount(p.Coin) < p.CoinBefore;
        var waited = DateTime.UtcNow - p.At >= PurchaseWait;
        if (paid && !came && !now && !waited) return true;
        if (came || paid)
        {
            // Paid for and not seen: looked for again before another is bought (kept with the run, for after a reload too).
            if (!came) kept.NotSeen[p.Line.Item] = new PaidNotSeen(p.Coin == 0 ? $"{p.Cost:N0} gil" : Coins.Words(p.CoinCost, InGame.ItemName(p.Coin)), p.BagsBefore);
            if (p.Coin != 0)
            {
                purchase = null;
                Keep();
                Say(HelperNames.Ledger, $"The last purchase of {InGame.ItemName(p.Line.Item)} went through: {Coins.Words(p.CoinCost, InGame.ItemName(p.Coin))}.");
                Touch(true);
                return false;
            }
            Count(p.Line, p.Market, p.Cost);
            Say(HelperNames.Ledger, $"The last purchase of {InGame.ItemName(p.Line.Item)} went through: {p.Cost:N0} gil counted.");
            Touch(true);
            return false;
        }
        if (!waited) return true;
        purchase = null;
        return false;
    }

    /// <summary>Why another of an item isn't bought now, when one was paid for and hasn't been seen to come yet; null when none is owed.</summary>
    private string? PaidFor(uint item)
    {
        if (!kept.NotSeen.TryGetValue(item, out var paid)) return null;
        if (InGame.HeldCount(item) > paid.Before)
        {
            kept.NotSeen.Remove(item);
            Keep();
            return null;
        }
        return $"{InGame.ItemName(item)} is paid for ({paid.Cost}), but it isn't in {PlacesFor(item)} yet. Resume looks for it again before buying another.";
    }

    /// <summary>
    /// The question before another is bought of something a step still wants that was paid for and never seen: asked once,
    /// then Resume buys another. Null when there's none.
    /// </summary>
    private string? AskPaidFor(RunStep step)
    {
        if (step.Kind is not (RunStepKind.Market or RunStepKind.Vendor)) return null;
        foreach (var line in step.Lines)
        {
            if (StepMath.LineDone(step.Kind, line, Have(line)) || PaidFor(line.Item) == null) continue;
            kept.NotSeen.Remove(line.Item, out var paid);
            Keep();
            return $"{InGame.ItemName(line.Item)} was paid for ({paid!.Cost}), but it still isn't in {PlacesFor(line.Item)}. Press Resume to buy another, or Skip to go on without.";
        }
        return null;
    }

    private static string PlacesFor(uint item) => InGame.IsGear(item) ? "your bags or Armoury Chest" : "your bags";

    private bool Usable(VendorOffer o) => InReach(o) && o.Quests.All(InGame.QuestDone) && !noShop.Contains((o.NpcId, o.ShopId)) && !noTalk.Contains(o.NpcId);

    private static bool InReach(VendorOffer o)
    {
        var aetheryte = o.District != null ? Residential.CityAetheryte(o.District) : InGame.AetheryteOf(o.TerritoryId);
        return aetheryte != 0 && InGame.Attuned(aetheryte);
    }

    // ---------------------------------------------------------------------------------------------
    // Vendors.

    /// <summary>The shops an NPC's menu turned out not to have in this run: someone else is gone to.</summary>
    private readonly HashSet<(uint Npc, uint Shop)> noShop = new();

    /// <summary>The NPCs whose shop didn't open in this run: someone else is gone to.</summary>
    private readonly HashSet<uint> noTalk = new();

    /// <summary>A vendor step's lines that were to be bought in such a shop, or from such an NPC.</summary>
    private readonly List<RunLine> noShopLines = new();

    private void AddVendors(RunStep step)
    {
        var lines = step.Lines.Where(l => !StepMath.LineDone(step.Kind, l, Have(l))).ToList();
        if (!vendors.Ready)
        {
            StepProblem("The game's vendors are still being read (a few seconds after loading): Resume in a moment.");
            return;
        }
        // Nobody else has it: whose menu didn't have the shop, or whose shop didn't open, is tried again (after Resume, say).
        // The others stay left out.
        foreach (var l in lines.Where(l => OptionsFor(l).Count == 0))
            foreach (var o in vendors.Offers(l.Item).Where(o => o.Currency == l.Currency))
            {
                noShop.Remove((o.NpcId, o.ShopId));
                noTalk.Remove(o.NpcId);
            }
        PlanVendors(step, lines);
    }

    private IReadOnlyList<VendorOffer> OptionsFor(RunLine l) => vendors.Options(l.Item, l.Npc, l.Zone, l.Currency, Usable);

    /// <summary>Puts the vendors to go to for a step's lines at the end of its parts, in few stops (<see cref="VendorStops"/>). False when there's none.</summary>
    private bool PlanVendors(RunStep step, IReadOnlyList<RunLine> lines)
    {
        var found = lines.Select(l => (Line: l, Options: OptionsFor(l))).ToList();
        var none = found.Where(f => f.Options.Count == 0).Select(f => $"{InGame.ItemName(f.Line.Item)} ({NoVendorWhy(f.Line)})").ToList();
        if (none.Count > 0) Say(HelperNames.Ledger, $"No vendor the plugin can buy from sells {string.Join(", ", none)}: left for you.");
        found.RemoveAll(f => f.Options.Count == 0);
        var picks = VendorStops.Pick(found.Select(f => f.Options.Select(o => new VendorStop(o.NpcId, o.TerritoryId, o.District != null)).ToList()).ToList());
        segments.AddRange(VendorParts(step, found.Select((f, i) => (f.Line, f.Options[picks[i]])).ToList(), false));
        return found.Count > 0;
    }

    private string NoVendorWhy(RunLine line)
    {
        var near = vendors.Offers(line.Item).Where(o => o.Currency == line.Currency && o.Located && InReach(o)).ToList();
        return near.Count == 0 ? "an aetheryte not attuned?" : near.Any(o => noTalk.Contains(o.NpcId)) ? "the vendor's shop didn't open" : near.Any(o => noShop.Contains((o.NpcId, o.ShopId))) ? "not in the vendor's menu" : "a quest to do first";
    }

    /// <summary>
    /// The NPC's menu doesn't have the shop (something of theirs still to do, that the game's data doesn't say): what was
    /// to be bought in it is taken out of the step's parts, to be bought from someone else (<see cref="OtherVendors"/>; a market
    /// step looks again by itself).
    /// </summary>
    private StepOutcome WithoutShop(VendorOffer v, string shop, IEnumerable<string> shows)
    {
        noShop.Add((v.NpcId, v.ShopId));
        LeaveOut(b => b.NpcId == v.NpcId && b.ShopId == v.ShopId);
        Say(HelperNames.Ledger, $"{v.NpcName}'s menu doesn't have {(shop.Length > 0 ? $"\"{shop}\"" : "the shop")} (it shows: {string.Join(" | ", shows)}): looking for another vendor.");
        return Finished();
    }

    /// <summary>
    /// The NPC's shop didn't open: what was to be bought from them, in any of their shops, is bought from someone else, as in
    /// <see cref="WithoutShop"/>.
    /// </summary>
    private StepOutcome WithoutVendor(VendorOffer v, string words)
    {
        noTalk.Add(v.NpcId);
        LeaveOut(b => b.NpcId == v.NpcId);
        Say(HelperNames.Ledger, $"{v.NpcName}'s shop didn't open{words}: looking for another vendor.");
        return Finished();
    }

    /// <summary>Takes what was still to be bought in those shops out of the step's parts.</summary>
    private void LeaveOut(Func<VendorOffer, bool> which)
    {
        for (var i = segments.Count - 1; i > segment; i--)
        {
            if (segments[i].Buys is not { } b || !which(b.Offer)) continue;
            noShopLines.Add(b.Line);
            vendorTried.Remove((b.Line.Item, b.Offer.Currency));
            segments.RemoveAt(i);
        }
    }

    /// <summary>Goes on to other vendors for the lines whose shop wasn't in the NPC's menu. False when there's nothing (more) to go for.</summary>
    private bool OtherVendors(RunStep step, IEnumerable<RunLine> missing)
    {
        var lines = missing.Where(noShopLines.Contains).ToList();
        noShopLines.Clear();
        segment = segments.Count - 1;
        if (lines.Count == 0 || !PlanVendors(step, lines)) return false;
        NextPart();
        return true;
    }

    /// <summary>
    /// Going to each vendor, buying each line and closing the shop. <paramref name="extra"/>: for a market step's lines,
    /// what the board ran out of (<see cref="GoToVendors"/>).
    /// </summary>
    private List<Part> VendorParts(RunStep step, IReadOnlyList<(RunLine Line, VendorOffer Offer)> chosen, bool extra)
    {
        var parts = new List<Part>();
        void Add(string title, Func<List<Step>> steps, string? who = null, (RunLine, VendorOffer)? buys = null) => parts.Add(new Part(title, steps, who ?? HelperNames.Ledger) { Buys = buys });
        // One visit per NPC and place: each of their shops in turn.
        foreach (var g in chosen.GroupBy(c => (c.Offer.NpcId, c.Offer.TerritoryId)))
        {
            var v = g.First().Offer;
            Add($"Going to {v.Where()}", () => VendorTravelSteps(v), HelperNames.Lifestream);
            VendorOffer? open = null;
            foreach (var shop in g.GroupBy(c => c.Offer.ShopId))
            {
                var offer = shop.First().Offer;
                var last = open;
                Add($"Opening {v.NpcName}'s shop", () => OpenShopSteps(offer, last));
                open = offer;
                foreach (var (line, o) in shop)
                    Add($"Buying {InGame.ItemName(line.Item)} from {v.NpcName}", () => o.Currency == 0 ? BuySteps(step, line, o, extra) : ExchangeSteps(step, line, o, extra), null, (line, o));
            }
            Add($"Closing {v.NpcName}'s shop", () => new List<Step> { LeaveVendor(v.NpcName) });
        }
        return parts;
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
    /// Closes a vendor's shop and menus and waits until the game has let go of you: their menu can come back a moment after
    /// the shop closes. A try every half second, as the close button does and as Escape does, in turn.
    /// </summary>
    private static Step LeaveVendor(string name)
    {
        DateTime? free = null;
        var next = DateTime.MinValue;
        var tries = 0;
        return new Step
        {
            Label = $"{name}'s shop closes",
            Timeout = TimeSpan.FromSeconds(10),
            OnTimeout = StepStatus.Done,
            Run = () =>
            {
                var now = DateTime.UtcNow;
                if (NotBusy() && InGame.MenuEntries() == null && !ErrandTable.ShopWindows.Any(GameUi.IsOpen))
                {
                    free ??= now;
                    return now - free >= TimeSpan.FromMilliseconds(500) ? StepOutcome.Done : StepOutcome.Waiting;
                }
                free = null;
                if (now < next) return StepOutcome.Waiting;
                next = now + TimeSpan.FromMilliseconds(500);
                if (GameUi.IsOpen(ErrandTable.Talk)) GameUi.Fire(ErrandTable.TalkNext);
                else if (tries++ % 2 == 0)
                    foreach (var window in ErrandTable.ShopWindows.Append(ErrandTable.SelectIconString).Append(ErrandTable.SelectString)) GameUi.Close(window);
                else
                    foreach (var leave in ErrandTable.MenuLeave) GameUi.Fire(leave);
                return StepOutcome.Waiting;
            },
        };
    }

    /// <summary>
    /// Talks to the vendor and goes through their menus until their shop opens. <paramref name="last"/>: the shop of theirs
    /// that's open, if this is another: it's closed first, and they're talked to again unless their menu came back by itself.
    /// When it doesn't open after three tries, someone else is gone to (<see cref="WithoutVendor"/>).
    /// </summary>
    private List<Step> OpenShopSteps(VendorOffer v, VendorOffer? last)
    {
        // (Another of their shops, after one didn't open.)
        if (noTalk.Contains(v.NpcId)) return new();
        var menus = 0;
        var used = DateTime.MinValue;
        var again = 0;
        var shopWords = v.Currency == 0 ? v.ShopName : string.Join(" / ", v.Menus);
        Step Opens() => new()
        {
            Label = $"{v.NpcName}'s shop opens",
            Run = () =>
            {
                if (used == DateTime.MinValue) used = DateTime.UtcNow;
                if (ShopOpen(v)) return StepOutcome.Done;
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
                // Nothing opened (the game refused, mid-jump say): talk to them again, twice at most, sooner when it said no;
                // then someone else is gone to. (Not while the game's busy with them: something of theirs may still be opening.)
                var no = refusal.At >= used;
                if (DateTime.UtcNow - used > TimeSpan.FromSeconds(no ? 1 : 2.5) && InGame.Settled && FreeToUse() && InGame.NpcOrNamed(v.NpcId, v.NpcName, Reach + 3) is { } npc
                    && !InGame.TargetFirst(npc))
                {
                    if (again == 2) return WithoutVendor(v, no ? $" (the game says \"{refusal.Words}\")" : string.Empty);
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
            Label = $"Choose \"{shopWords}\" in {v.NpcName}'s menu",
            IsAction = true,
            Run = () =>
            {
                if (InGame.MenuEntries() is not { } menu) return StepOutcome.Halt($"{v.NpcName}'s menu closed.");
                var i = ShopMenu.Pick(menu.Entries, v.ShopName, v.Menus);
                if (i < 0) return WithoutShop(v, shopWords, menu.Entries);
                var call = menu.Addon == ErrandTable.SelectIconString ? ErrandTable.IconMenuPick : ErrandTable.MenuPick;
                return GameUi.Fire(call, UiCallValues.Of(("index", i))) ? StepOutcome.Done : StepOutcome.Halt($"{v.NpcName}'s menu closed.");
            },
        };
        var talk = new List<Step>
        {
            Use(v.NpcName, () => InGame.NpcOrNamed(v.NpcId, v.NpcName, Reach + 3)),
            Opens(),
        };
        if (last == null) return talk;
        // Under another heading, whose shops may have the same names: from their first menu.
        if (!last.Menus.SequenceEqual(v.Menus)) return talk.Prepend(LeaveVendor(v.NpcName)).ToList();
        var closedAt = DateTime.MinValue;
        return new List<Step>
        {
            Step.Act("Close the last shop", () =>
            {
                foreach (var name in ErrandTable.ShopWindows) GameUi.Close(name);
                return StepOutcome.Done;
            }),
            new Step
            {
                Label = $"The shop closes ({v.NpcName}'s menu may come back)",
                Run = () =>
                {
                    if (ErrandTable.ShopWindows.Any(GameUi.IsOpen)) return StepOutcome.Waiting;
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

    /// <param name="extra">The line is a market one: bought with what's left of its gil, and what can't be is left for the next place, without a pause.</param>
    private List<Step> BuySteps(RunStep step, RunLine line, VendorOffer v, bool extra)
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
                    if (PaidFor(line.Item) is { } paidFor) return StepOutcome.Halt(paidFor);
                    var missing = StepMath.Missing(step.Kind, line, Have(line));
                    if (missing <= 0) return Finished();
                    if (!GameUi.IsOpen(ErrandTable.Shop)) return StepOutcome.Halt($"{v.NpcName}'s shop closed.");
                    if (!AnyPrice && v.Price > price) return StepOutcome.Halt($"{v.NpcName} sells {name} for {v.Price:N0} gil, more than the run's {price:N0}.");
                    n = Math.Min(missing, Math.Min(MaxPerPurchase, stack));
                    if (extra && (n = (int)Math.Min(n, Math.Max(0, GilForVendor(LinesFor(step, line.Item))) / Math.Max(1, v.Price))) <= 0)
                    {
                        Say(HelperNames.Ledger, $"{name} costs {v.Price:N0} gil here, more than what's left for it: {missing} left.");
                        return Finished();
                    }
                    if (MarketRule.VendorWhyNot(v.Price, n, GilCap, RunSpent, InGame.Gil()) is { } why) return StepOutcome.Halt($"Not bought: {why}.");
                    var room = InGame.FreeSlots() - Math.Max(0, config.KeepFreeSlots);
                    if (!InGame.IsCrystal(line.Item) && room < MarketRule.NewSlots(InGame.NqCount(line.Item), n, stack)) return StepOutcome.Halt($"{BagsNearlyFull()}.");
                    var row = InGame.ShopRow(v.ShopId, line.Item);
                    if (row < 0)
                    {
                        Say(HelperNames.Ledger, $"{name} isn't in {v.NpcName}'s list (it may need a quest first): left for you.");
                        return Finished();
                    }
                    before = InGame.HeldCount(line.Item);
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
                var now = InGame.HeldCount(line.Item);
                if (now < before + n)
                {
                    if (now == before && AsksCantEquip())
                    {
                        queue.InsertNext(new[] { BuyUnequippable(name), Bought() });
                        return StepOutcome.Done;
                    }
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
        ForgetElsewhere();
        var lines = step.Lines.Where(l => !StepMath.LineDone(step.Kind, l, Have(l))).ToList();
        var here = InGame.CurrentWorld();
        // The world you're on (and "any") first, then each other world.
        var byWorld = lines.GroupBy(l => string.IsNullOrEmpty(l.World) ? here : l.World!, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => string.Equals(g.Key, here, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var g in byWorld) segments.AddRange(BoardParts(step, g.Key, g.ToList(), g == byWorld[^1], false));
        foreach (var g in byWorld) AddHome(g.Key);
        AddHome(InGame.HomeWorld());
    }

    /// <summary>
    /// A world's board: going there, buying each line, closing it. After the <paramref name="last"/> one, what's still
    /// missing is looked for elsewhere (<see cref="BoardsDone"/>); <paramref name="extra"/>: this one is such a world.
    /// </summary>
    private List<Part> BoardParts(RunStep step, string world, IReadOnlyList<RunLine> lines, bool last, bool extra)
    {
        var parts = new List<Part> { new($"Going to a market board on {world}", () => BoardSteps(world), HelperNames.Lifestream) };
        foreach (var line in lines)
            parts.Add(new Part($"Buying {InGame.ItemName(line.Item)} on the market board", () => ListingSteps(step, line, extra), HelperNames.Ledger));
        parts.Add(new Part("Closing the market board", () => new List<Step>
        {
            Step.Act("Close the board", () =>
            {
                GameUi.Close(ErrandTable.ItemSearchResult);
                GameUi.Close(ErrandTable.ItemSearch);
                return last ? BoardsDone(step) : StepOutcome.Done;
            }),
        }, HelperNames.Ledger));
        return parts;
    }

    /// <summary>Home again as the step's last part, once, when it goes to <paramref name="world"/> (or you're away already).</summary>
    private void AddHome(string world)
    {
        var home = InGame.HomeWorld();
        // Food bought right before a market step: that one goes on from this world, and home at its end.
        if (Current is { } step && Consumables.Adds(step) && File is { } file && StepIndex + 1 < file.Steps.Count
            && file.Steps[StepIndex + 1].Kind == RunStepKind.Market && states[StepIndex + 1] == StepState.Waiting) return;
        if (goesHome || home.Length == 0 || (!visited && string.Equals(world, home, StringComparison.OrdinalIgnoreCase))) return;
        goesHome = true;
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
        steps.AddRange(BoardUseSteps(new List<Vector3>(), false));
        return steps;
    }

    /// <summary>
    /// Walks to the nearest market board not given up on (<paramref name="refused"/>) and uses it. When the game won't
    /// let it be used from where you stopped ("Unable to execute action from this location.": the far side, say), you
    /// walk right up to it, then to another board, three boards at most.
    /// </summary>
    private List<Step> BoardUseSteps(List<Vector3> refused, bool closer)
    {
        IGameObject? Board(float within) => InGame.Me is { } me ? InGame.NearestExcept(Boards(), me, within, refused, UsableKinds) : null;
        var steps = WalkSteps("a market board", () => Board(150)?.Position, closer ? 1.2f : Reach);
        steps.Add(UseUntil("the market board", () => Board(Reach + 2), "The board's search",
            () => GameUi.IsOpen(ErrandTable.ItemSearch) || GameUi.IsOpen(ErrandTable.ItemSearchResult), board =>
            {
                if (!closer)
                {
                    Say(HelperNames.Ledger, "The market board didn't open from here: walking right up to it.");
                    return BoardUseSteps(refused, true);
                }
                refused.Add(board.Position);
                if (refused.Count >= 3 || Board(150) == null) return null;
                Say(HelperNames.Ledger, "The market board didn't open from there either: going to another.");
                return BoardUseSteps(refused, false);
            }));
        return steps;
    }

    /// <param name="extra">On a world the line wasn't planned for: at the price and with the gil of all the item's lines.</param>
    private List<Step> ListingSteps(RunStep step, RunLine line, bool extra)
    {
        var name = InGame.ItemName(line.Item);
        boardsRead.Add((line.Item, InGame.CurrentWorld()));
        var lines = extra ? LinesFor(step, line.Item) : new List<RunLine> { line };
        // Read as each listing is chosen: the Any price button can change them while the step runs.
        // Consumables have gil of their own. At any price both are gone past only once no world has it within them.
        var eat = line.Consumable;
        long MaxPrice() => eat ? MarketRule.NoLimit : PriceLimit(lines);
        long Left() => eat ? MarketRule.NoLimit : GilLeft(lines);
        long Cap() => eat ? FoodCap : GilCap;
        long SpentOfIt() => eat ? ConsumablesSpent : RunSpent;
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
        var answeredAt = DateTime.MinValue;
        DateTime? gilWait = null;
        // What this board still lists of it, in the quality wanted: another world may have it for less (BoardsDone).
        void See(IEnumerable<InGame.BoardListing> listings)
        {
            var world = InGame.CurrentWorld();
            var left = listings.Where(l => !tried.Contains(l.ListingId)).Select(l => new Offer(world, l.UnitPrice, l.Quantity, l.TotalTax, l.Hq)).ToList();
            foreach (var hq in eat || line.Hq ? new[] { line.Hq } : new[] { false, true })
                listed[(line.Item, world, hq)] = left.Where(o => o.Hq == hq).ToList();
        }
        // answered: Yes was said, so the purchase may still come late: it stays known (SettlePurchase counts it, and
        // holds the next listing back until then).
        StepOutcome Missed(string why, bool answered = false)
        {
            gone = true;
            if (!answered) purchase = null;
            misses++;
            BoardListings.Gone(listing);
            if (misses > 3)
            {
                Say(HelperNames.Ledger, $"{name}: {why}; tried {misses} listings, so it's left for now.");
                See(BoardListings.Open(line.Item) ?? new List<InGame.BoardListing>());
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
                    // The last purchase, answered yes to and not seen yet: counted (or let go) before anything else.
                    if (SettlePurchase()) return StepOutcome.Waiting;
                    if (PaidFor(line.Item) is { } paidFor) return StepOutcome.Halt(paidFor);
                    var missing = StepMath.Missing(step.Kind, line, Have(line));
                    if (missing <= 0) return Finished();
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
                    var runLeft = MarketRule.MarketLeft(Cap(), SpentOfIt(), config.MarketCeiling, MarketSpent);
                    var byCeiling = MarketRule.ByCeiling(Cap(), SpentOfIt(), config.MarketCeiling, MarketSpent);
                    string? firstWhy = null;
                    var roomShort = false;
                    var maxPrice = MaxPrice();
                    var lineLeft = Left();
                    // Cheapest for what's still wanted first (a listing is bought whole), then by its price each.
                    foreach (var l in listings.OrderBy(l => MarketRule.CostPerWanted(l.UnitPrice, l.Quantity, l.TotalTax, missing)).ThenBy(l => l.UnitPrice))
                    {
                        // (Artisan set to a food's normal quality doesn't use its high quality.)
                        if (tried.Contains(l.ListingId) || (eat && l.Hq != line.Hq)) continue;
                        var why = MarketRule.WhyNot(l.UnitPrice, l.Quantity, l.TotalTax, maxPrice, missing, lineLeft, runLeft, gil, line.Hq, l.Hq, byCeiling, eat);
                        if (why != null)
                        {
                            firstWhy ??= why;
                            continue;
                        }
                        var room = InGame.FreeSlots() - Math.Max(0, config.KeepFreeSlots);
                        if (!InGame.IsCrystal(line.Item) && room < MarketRule.NewSlots(l.Hq ? 0 : InGame.NqCount(line.Item), l.Quantity, InGame.StackSize(line.Item)))
                        {
                            firstWhy ??= $"your bags have {Math.Max(0, room)} free slot{(Math.Max(0, room) == 1 ? string.Empty : "s")} past the {config.KeepFreeSlots} kept free";
                            roomShort = true;
                            continue;
                        }
                        cost = MarketRule.Cost(l.UnitPrice, l.Quantity, l.TotalTax);
                        unit = l.UnitPrice;
                        quantity = l.Quantity;
                        tried.Add(l.ListingId);
                        listing = l.ListingId;
                        before = InGame.HeldCount(line.Item);
                        gilBefore = gil;
                        Doing = $"Buying {name} on the market board · {HelperNames.Ledger}";
                        Say(HelperNames.Ledger, $"Buying {l.Quantity} × {name} at {l.UnitPrice:N0} gil each ({cost:N0} with tax).");
                        firedAt = DateTime.UtcNow;
                        return GameUi.Fire(ErrandTable.ListingBuy, UiCallValues.Of(("index", l.Row))) ? StepOutcome.Done : StepOutcome.Halt($"{name}'s listings closed.");
                    }
                    // A listing it would have bought but for your bags: no other board helps, so the run waits for room.
                    if (roomShort)
                        return StepOutcome.Halt($"{BagsNearlyFull()}: {missing} × {name} still to buy. Make room and Resume.");
                    See(listings);
                    // Listings it would buy at any price, but not within the run's prices and the gil agreed: you choose.
                    if (!AnyPrice && !eat)
                    {
                        var anyLeft = MarketRule.MarketLeft(MarketRule.NoLimit, RunSpent, config.MarketCeiling, MarketSpent);
                        var anyByCeiling = MarketRule.ByCeiling(MarketRule.NoLimit, RunSpent, config.MarketCeiling, MarketSpent);
                        var fits = listings.Where(l => !tried.Contains(l.ListingId)
                            && MarketRule.WhyNot(l.UnitPrice, l.Quantity, l.TotalTax, MarketRule.NoLimit, missing, MarketRule.NoLimit, anyLeft, gil, line.Hq, l.Hq, anyByCeiling) == null).ToList();
                        // Only its price is in the way: another world may have it for less, so it's asked about after those.
                        // (And a vendor may have it, whatever is in the way here.)
                        if ((fits.Count > 0 && VendorFor(step, line) != null)
                            || (fits.Any(l => MarketRule.Cost(l.UnitPrice, l.Quantity, l.TotalTax) <= runLeft) && (extra || MayLookElsewhere(line.Item))))
                        {
                            if (!tooDear.TryGetValue(line.Item, out var was) || fits.Min(l => l.UnitPrice) < was.Fits.Min(l => l.UnitPrice)) tooDear[line.Item] = (line, fits);
                            Say(HelperNames.Ledger, $"{name} is listed here only past the run's prices or gil: {missing} left.");
                            return Finished();
                        }
                        if (fits.Count > 0) return AskOverLimit(step, line, fits);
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
                    answeredAt = DateTime.UtcNow;
                    purchase = new Purchase(line, true, cost, before, gilBefore, answeredAt);
                    return StepOutcome.Done;
                },
            },
            Comes(),
        };
        Step Comes() => new()
        {
            Label = $"{name} comes to your bags",
            Run = () =>
            {
                if (!gone)
                {
                    var came = InGame.HeldCount(line.Item);
                    // Asked after the board's own question, for gear you can't equip.
                    if (came <= before && InGame.Gil() >= gilBefore && AsksCantEquip())
                    {
                        queue.InsertNext(new[] { BuyUnequippable(name), Comes() });
                        return StepOutcome.Done;
                    }
                    // (The wait for the item begins again then.)
                    if (cantEquipAnswered > answeredAt) answeredAt = cantEquipAnswered;
                    // Its full wait from the Yes (the question itself can take seconds to come after the click).
                    if (came <= before && DateTime.UtcNow - answeredAt < ListingComeWait) return StepOutcome.Waiting;
                    // The gil has gone: it's bought and on its way (a slow server). Never another listing meanwhile.
                    if (came <= before && InGame.Gil() < gilBefore) return StepOutcome.Waiting;
                    if (came <= before) Missed("it didn't come to your bags (sold to someone else first?)", true);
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
                var now = InGame.HeldCount(line.Item);
                BoardListings.Gone(listing);
                var spent = Math.Max(0, gilBefore - InGame.Gil());
                // Counted at no less than the listing's cost: gil the game hasn't taken off yet still counts.
                Count(line, true, Math.Max(spent, cost));
                Say(HelperNames.Ledger, $"Bought {now - before} × {name} for {spent:N0} gil.");
                Touch(true);
                if (spent > cost + 1) return StepOutcome.Halt($"That listing cost {spent:N0} gil, more than the {cost:N0} it showed.");
                if (!AnyPrice && !eat && RunSpent > MaxGil) return StepOutcome.Halt($"The run has spent {RunSpent:N0} gil, past the {MaxGil:N0} agreed.");
                if (!StepMath.LineDone(step.Kind, line, Have(line))) queue.InsertNext(Once());
                return StepOutcome.Done;
            },
            Timeout = TimeSpan.FromSeconds(15),
            TimeoutMessage = $"{name} didn't come to your bags (sold to someone else first?).",
        };
        var steps = SearchSteps(line.Item, name);
        steps.AddRange(Once());
        return steps;
    }

    /// <summary>
    /// Buying <paramref name="line"/> would go past the gil agreed (or its price): the run pauses with the question
    /// (<see cref="OverLimit"/>), what's left priced by these listings for its item and the run's prices for the rest.
    /// </summary>
    private StepOutcome AskOverLimit(RunStep step, RunLine line, List<InGame.BoardListing> fits)
    {
        long Live(int count)
        {
            long cost = 0;
            var got = 0;
            foreach (var l in fits.OrderBy(l => l.UnitPrice))
            {
                if (got >= count) break;
                cost += MarketRule.Cost(l.UnitPrice, l.Quantity, l.TotalTax);
                got += l.Quantity;
            }
            return got >= count ? cost : cost + MarketRule.LineBudget(count - got, line.MaxPrice);
        }
        var over = GatherInstead.Build(++overLimits, step, l => Have(l), line.Item, Live, MaxGil, RunSpent, PlayerReader.JobLevels(), GatherBuddy.Installed, DateTime.UtcNow);
        OverLimit = over;
        var name = InGame.ItemName(line.Item);
        var past = over.Cost > over.Left ? $"the {MaxGil:N0} gil agreed" : "the run's price for it";
        var gather = over.Gatherable.Count();
        return StepOutcome.Halt(gather > 0
            ? $"Buying {name} would go past {past}. Gather {(over.Items.Count == 1 ? "the last item" : $"{gather} of the {over.Items.Count} items still to get")} instead, or buy at any price."
            : $"Buying {name} would go past {past}, and none of what's left can be gathered now. Buy at any price, buy it yourself and Resume, or Skip.");
    }

    /// <summary>How long a board search's results take to come (the server's, so not a pace).</summary>
    private static readonly TimeSpan BoardResultsWait = TimeSpan.FromMilliseconds(1500);

    /// <summary>How long the searches and the rows to try may take in all (they come to under two minutes on a slow board) before you're asked to open the listings.</summary>
    private static readonly TimeSpan SearchLimit = TimeSpan.FromMinutes(2);

    /// <summary>The first results tried one by one, after the rows around where the item ought to be.</summary>
    private const int RowsToTry = 12;

    /// <summary>
    /// The rows of the board's results to open, in turn, until the item's listings do: where it ought to be
    /// (<see cref="InGame.GuessedSearchRow"/>) and the two either side, then the first dozen. The game's own lists
    /// don't hold a search by words' results (seen in game), so the row is worked out.
    /// </summary>
    private static List<int> RowsToTryFor(uint itemId, string name)
    {
        var guess = InGame.GuessedSearchRow(itemId, name);
        var near = guess < 0 ? Enumerable.Empty<int>() : new[] { 0, 1, -1, 2, -2 }.Select(d => guess + d);
        return near.Concat(Enumerable.Range(0, RowsToTry)).Where(i => i >= 0).Distinct().ToList();
    }

    /// <summary>The open listings window's title (the item's name), or null.</summary>
    private static string? ListingsTitle() => GameUi.TextValues(ErrandTable.ItemSearchResult).TryGetValue(2, out var t) ? t.Trim() : null;

    /// <summary>
    /// Another item's listings are open, not <paramref name="name"/>'s: by the window's title (the item's name),
    /// else by what the board sent last (which can be the last item's, coming late) or the game's search.
    /// </summary>
    private static bool OtherItemOpen(uint itemId, string name)
    {
        if (ListingsTitle() is { Length: > 0 } title) return !string.Equals(title, name, StringComparison.OrdinalIgnoreCase);
        var shown = BoardListings.Shown;
        var other = InGame.ListingsItem();
        return (shown != 0 && shown != itemId) || (other != 0 && other != itemId);
    }

    /// <summary>
    /// Searches the board for the item and opens its listings: the rows of <see cref="RowsToTryFor"/> in turn (a row
    /// is opened by its number, in view or not), each checked to be the item (<see cref="OtherItemOpen"/>). When
    /// it can't be opened, you're asked to, and the log says why.
    /// </summary>
    private List<Step> SearchSteps(uint itemId, string name)
    {
        var index = -1;
        var picks = 0;
        var searches = 1;
        var pickedAt = DateTime.MinValue;
        DateTime? redoAt = null;
        DateTime? began = null;
        bool TitleIs(string? title) => title is { Length: > 0 } && string.Equals(title, name, StringComparison.OrdinalIgnoreCase);
        // Types the name into the board's search and searches.
        bool Search() => GameUi.FireValues(ErrandTable.ItemSearch, true, ErrandTable.SearchByWords, null, null, name, name, null, null, null);
        bool Opened()
        {
            if (!GameUi.IsOpen(ErrandTable.ItemSearchResult) || OtherItemOpen(itemId, name)) return false;
            if (InGame.Listings(itemId) != null) return true;
            if ((DateTime.UtcNow - BoardListings.AskedAt(itemId)).TotalSeconds <= 10) return false;
            // Nothing came for 10 s: none listed, only when the board sent this item's history (it always does when
            // it answers; a board asked too often doesn't).
            return BoardListings.Shown == itemId || (!BoardListings.Hooked && TitleIs(ListingsTitle()));
        }
        Step YouOpen(string what, string why)
        {
            BoardListings.Expect(itemId);
            Say(HelperNames.Ledger, $"{why}: {what[..1].ToLowerInvariant()}{what[1..]} {name} and open its listings yourself, and the run goes on.");
            return You($"{what} {name} and open its listings", Opened);
        }
        // The rows to open in turn, from the first (again after each search).
        var tries = new List<int>();
        var tried = 0;
        var reopens = 0;
        var stale = 0;
        var repeats = 0;
        // A search by words lists only items with all of them in their name: one without is the last search's
        // results, not replaced yet.
        var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool LastSearchs(string? title) => title is { Length: > 0 } && !words.All(w => title.Contains(w, StringComparison.OrdinalIgnoreCase));
        void FirstRow()
        {
            tries = RowsToTryFor(itemId, name);
            tried = 0;
            index = tries[0];
        }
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
                    if (name.Length == 0 || GameUi.IsOpen(ErrandTable.ItemSearchResult) || !Search())
                    {
                        queue.InsertNext(new[] { YouOpen("Search the board for", "The board's search couldn't be used") });
                        return StepOutcome.Done;
                    }
                    FirstRow();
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
                    if (index < 0) FirstRow();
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
                    began ??= now;
                    if (now - began > SearchLimit)
                    {
                        if (GameUi.IsOpen(ErrandTable.ItemSearchResult)) GameUi.Close(ErrandTable.ItemSearchResult);
                        queue.InsertNext(new[] { YouOpen("Find", $"{name}'s listings didn't come in {SearchLimit.TotalMinutes:0} minutes") });
                        return StepOutcome.Done;
                    }
                    // Just closed for the next try: it can still be there a few frames, and isn't judged twice.
                    if (now < pickedAt) return StepOutcome.Waiting;
                    var resultOpen = GameUi.IsOpen(ErrandTable.ItemSearchResult);
                    var title = resultOpen ? ListingsTitle() : null;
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
                    if (wrong && LastSearchs(title))
                    {
                        GameUi.Close(ErrandTable.ItemSearchResult);
                        switch (MarketRule.OnOldResults(++stale, repeats))
                        {
                            case OldResults.OpenAgain:
                                // The same row again a moment later, in the new results.
                                Services.Log.Information($"Gil Ledger: the board's row {index} opened {title}, from the last search's results: opening it again in a moment.");
                                picks = 0;
                                pickedAt = now + TimeSpan.FromSeconds(1);
                                return StepOutcome.Waiting;
                            case OldResults.SearchAgain:
                                // The board didn't take the search: its results never came.
                                Say(HelperNames.Ledger, $"The board still shows the last search's results: searching for {name} again.");
                                stale = 0;
                                repeats++;
                                redoAt = pickedAt = now + TimeSpan.FromSeconds(1);
                                return StepOutcome.Waiting;
                            default:
                                queue.InsertNext(new[] { YouOpen("Search the board for", $"The board kept showing the last search's results, {repeats + 1} searches in a row") });
                                return StepOutcome.Done;
                        }
                    }
                    if (wrong)
                    {
                        Services.Log.Information($"Gil Ledger: the board's row {index} opened {(title is { Length: > 0 } ? title : shown != 0 ? $"{InGame.ItemName(shown)} ({shown}, by the board)" : "an item it couldn't tell")}, not {name} ({itemId}).");
                        GameUi.Close(ErrandTable.ItemSearchResult);
                        // The next row to try.
                        if (++tried < tries.Count)
                        {
                            index = tries[tried];
                            picks = 0;
                            pickedAt = now + TimeSpan.FromSeconds(1);
                            return StepOutcome.Waiting;
                        }
                        Services.Log.Information($"Gil Ledger didn't find {name} ({itemId}) among the board's results (tried rows {string.Join(", ", tries)}); {InGame.SearchState()}");
                        queue.InsertNext(new[] { YouOpen("Find", $"{name} wasn't found among the board's results") });
                        return StepOutcome.Done;
                    }
                    if (redoAt is { } r && now >= r)
                    {
                        redoAt = null;
                        if (!Search())
                        {
                            queue.InsertNext(new[] { YouOpen("Search the board for", "The board's search couldn't be used") });
                            return StepOutcome.Done;
                        }
                        // From the first row to try again, in the new results.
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
                        if (index < 0) FirstRow();
                        BoardListings.Expect(itemId);
                        GameUi.Fire(ErrandTable.SearchResultPick, UiCallValues.Of(("index", index)));
                        picks++;
                        pickedAt = now;
                        return StepOutcome.Waiting;
                    }
                    if (searches < 3 && GameUi.IsOpen(ErrandTable.ItemSearch))
                    {
                        // (Counted apart from the searches the board didn't take.)
                        searches++;
                        redoAt = now;
                        return StepOutcome.Waiting;
                    }
                    queue.InsertNext(new[] { YouOpen("Find", $"{name}'s listings didn't open") });
                    return StepOutcome.Done;
                },
                // (It asks you itself before that.)
                Timeout = SearchLimit + TimeSpan.FromSeconds(10),
                TimeoutMessage = $"{name}'s listings didn't come.",
            },
        };
    }
}
