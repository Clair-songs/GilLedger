using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Automation;
using GilLedger.Core;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>
/// Buying with scrips and tomestones (<see cref="Coins"/>), and going to a vendor for what the market board ran out of.
/// Each purchase is chosen by the item's id in the shop's own list, its question must name the item before it's answered
/// yes (else you're asked), and what it took of the currency is checked after. Gil limits have no part in these: only what you hold does.
/// </summary>
public sealed partial class RunEngine
{
    /// <summary>What a vendor was tried for since the market step began, and in which currency (0: gil), each once.</summary>
    private readonly HashSet<(uint Item, uint Currency)> vendorTried = new();

    /// <summary>The vendors gone to for what the market ran out of, for the words of a pause.</summary>
    private readonly List<string> alsoVendors = new();

    private static string Coin(VendorOffer v, long amount) => Coins.Words(amount, InGame.ItemName(v.Currency));

    /// <summary>
    /// The vendor to go to for a market line that's still short, or null: for gil at no more than the run's price for the
    /// item and within what's left of its gil, else for scrips or tomestones you hold enough of for at least one,
    /// else for gil as far as what's left goes. At any price a vendor dearer than the run's price waits for the
    /// <paramref name="last"/> look, once no other world has it within that price: another may have it for a fraction.
    /// </summary>
    private VendorOffer? VendorFor(RunStep step, RunLine line, bool last = false)
    {
        if (!config.TryVendors || line.Consumable || line.Hq || !vendors.Ready) return null;
        var missing = StepMath.Missing(step.Kind, line, Have(line));
        if (missing <= 0) return null;
        var lines = LinesFor(step, line.Item);
        var left = GilForVendor(lines);
        var most = Math.Min(left, last && AnyPrice ? MarketRule.NoLimit : lines.Max(l => l.MaxPrice));
        var gil = !vendorTried.Contains((line.Item, 0)) && vendors.Choose(line.Item, null, null, 0, Usable) is { } g && g.Price <= most ? g : null;
        if (gil != null && (long)gil.Price * missing <= left) return gil;
        return vendors.Offers(line.Item).Select(o => o.Currency).Distinct().Where(c => c != 0 && !vendorTried.Contains((line.Item, c)))
            .Select(c => vendors.Choose(line.Item, null, null, c, Usable)).OfType<VendorOffer>()
            .Select(o => (Offer: o, Times: Coins.Exchanges(missing, o.Gives, o.Price, InGame.CoinCount(o.Currency)))).Where(o => o.Times > 0)
            .OrderByDescending(o => o.Times * o.Offer.Gives).Select(o => o.Offer).FirstOrDefault() ?? gil;
    }

    /// <summary>What a vendor may take in gil for an item the market ran out of: what's left of its lines' gil, of the run's and of yours.</summary>
    private long GilForVendor(IReadOnlyCollection<RunLine> lines) => Math.Min(AnyPrice ? MarketRule.NoLimit : GilLeft(lines), Math.Min(GilCap - RunSpent, InGame.Gil()));

    /// <summary>
    /// Vendors for what the market still owes, put in as the step's next parts (the dearest on the market first, as they
    /// may want the same scrips), then another look at what's missing. False when there's none to go to.
    /// </summary>
    private bool GoToVendors(RunStep step, IEnumerable<RunLine> lines, bool last = false)
    {
        var chosen = lines.Select(l => (Line: l, Offer: VendorFor(step, l, last))).Where(c => c.Offer != null).Select(c => (c.Line, Offer: c.Offer!))
            .Where(c => !last || WorthItsPrice(step, c.Line, c.Offer))
            .OrderByDescending(c => (double)c.Line.MaxPrice * c.Offer.Gives / Math.Max(1, c.Offer.Price)).ToList();
        if (chosen.Count == 0) return false;
        foreach (var (line, offer) in chosen)
        {
            vendorTried.Add((line.Item, offer.Currency));
            var who = offer.Where();
            if (!alsoVendors.Contains(who)) alsoVendors.Add(who);
            Say(HelperNames.Ledger, $"{offer.NpcName} in {offer.PlaceName} sells {InGame.ItemName(line.Item)} for {(offer.Currency == 0 ? $"{offer.Price:N0} gil" : Coin(offer, offer.Price))}: trying there.");
        }
        var parts = VendorParts(step, chosen, true);
        parts.Add(new Part("Checking what's still missing", () => new List<Step> { Step.Act("Check what's still missing", () => BoardsDone(step)) }, HelperNames.Ledger));
        segments.InsertRange(segment + 1, parts);
        return true;
    }

    /// <summary>
    /// Exchanges scrips or tomestones for a line's item in the open shop, a purchase at a time, until the line has what it
    /// needs or the currency runs out.
    /// </summary>
    /// <param name="extra">The line is a market one: what can't be bought here is left for the next place, without a pause.</param>
    private List<Step> ExchangeSteps(RunStep step, RunLine line, VendorOffer v, bool extra)
    {
        var name = InGame.ItemName(line.Item);
        var stack = InGame.StackSize(line.Item);
        var before = 0;
        var bagsWant = 0;
        long held = 0, cost = 0;
        DateTime? paidWait = null;
        // The questions answered of this purchase, and when the last was: the game may ask a second one.
        var answers = 0;
        var answered = DateTime.MinValue;
        DateTime? unnamed = null; // since when a question is up that doesn't name the item
        // A scrip exchange's lists: the item's own first, then the page's others (the game may hide some and count on), then its own again.
        var lists = v.Page < 0 ? new List<int>() : Enumerable.Range(1, Math.Max(v.SubPages, v.SubPage)).OrderBy(i => Math.Abs(i - v.SubPage)).Append(v.SubPage).ToList();
        var list = 0;

        Step PickPage() => new()
        {
            Label = $"Open the page of {v.NpcName}'s list ({ErrandTable.ExchangePage.Describe()})",
            IsAction = true,
            Run = () =>
            {
                GameUi.PickInList(ErrandTable.InclusionShop, ErrandTable.ExchangePageList, v.Page);
                return GameUi.Fire(ErrandTable.ExchangePage, UiCallValues.Of(("page", v.Page))) ? StepOutcome.Done : StepOutcome.Halt($"{v.NpcName}'s shop closed.");
            },
        };
        Step PickList() => new()
        {
            Label = $"Open the list with {name} ({ErrandTable.ExchangeList.Describe()})",
            IsAction = true,
            Delay = TimeSpan.FromMilliseconds(400), // the page fills first
            Run = () => GameUi.Fire(ErrandTable.ExchangeList, UiCallValues.Of(("list", lists[list]))) ? StepOutcome.Done : StepOutcome.Halt($"{v.NpcName}'s shop closed."),
        };
        Step Find()
        {
            var since = DateTime.MinValue;
            return new Step
            {
                Label = $"Find {name} in {v.NpcName}'s list",
                Timeout = TimeSpan.FromSeconds(10),
                Delay = TimeSpan.FromMilliseconds(400), // the last list's rows go first
                Run = () =>
                {
                    if (!ShopOpen(v)) return StepOutcome.Halt($"{v.NpcName}'s shop closed.");
                    if (since == DateTime.MinValue) since = DateTime.UtcNow;
                    if (InGame.ExchangeRow(v, line.Item) >= 0) return StepOutcome.Done;
                    if (DateTime.UtcNow - since < TimeSpan.FromSeconds(1.5)) return StepOutcome.Waiting;
                    if (++list < lists.Count)
                    {
                        queue.InsertNext(new[] { PickList(), Find() });
                        return StepOutcome.Done;
                    }
                    Say(HelperNames.Ledger, $"{name} isn't in {v.NpcName}'s list (it may need a quest first): left for you.");
                    return Finished();
                },
            };
        }
        List<Step> Once() => new()
        {
            new Step
            {
                Label = $"Buy {name} from {v.NpcName} for {InGame.ItemName(v.Currency)}",
                IsAction = true,
                Timeout = TimeSpan.FromSeconds(15),
                TimeoutMessage = $"{name} went from {v.NpcName}'s list.",
                Run = () =>
                {
                    if (SettlePurchase()) return StepOutcome.Waiting;
                    if (PaidFor(line.Item) is { } paidFor) return StepOutcome.Halt(paidFor);
                    var missing = StepMath.Missing(step.Kind, line, Have(line));
                    if (missing <= 0) return Finished();
                    if (!ShopOpen(v)) return StepOutcome.Halt($"{v.NpcName}'s shop closed.");
                    if (!extra && line.Price > 0 && !Coins.WithinPrice(v.Price, v.Gives, line.Price, line.Gives))
                        return StepOutcome.Halt($"{v.NpcName} sells {name} for {Coin(v, v.Price)}, more than the run's {line.Price:N0}.");
                    held = InGame.CoinCount(v.Currency);
                    var times = Math.Min(Coins.Exchanges(missing, v.Gives, v.Price, held), Math.Max(1, Math.Min(MaxPerPurchase, stack) / v.Gives));
                    if (times <= 0)
                    {
                        Say(HelperNames.Ledger, $"You have {Coin(v, held)}, and {name} costs {v.Price:N0}: {missing} left.");
                        return Finished();
                    }
                    var room = InGame.FreeSlots() - Math.Max(0, config.KeepFreeSlots);
                    if (!InGame.IsCrystal(line.Item) && room < MarketRule.NewSlots(InGame.NqCount(line.Item), times * v.Gives, stack)) return StepOutcome.Halt($"{BagsNearlyFull()}.");
                    var row = InGame.ExchangeRow(v, line.Item);
                    if (row < 0) return StepOutcome.Waiting; // the list fills again after a purchase
                    before = InGame.HeldCount(line.Item);
                    bagsWant = before + times * v.Gives;
                    cost = (long)v.Price * times;
                    answers = 0;
                    unnamed = null;
                    paidWait = null;
                    Doing = $"Buying {name} from {v.NpcName} · {HelperNames.Ledger}";
                    var call = v.Page >= 0 ? ErrandTable.ScripBuy : ErrandTable.TomestoneBuy;
                    if (!GameUi.Fire(call, UiCallValues.Of(("row", row), ("count", times)))) return StepOutcome.Halt($"{v.NpcName}'s shop closed.");
                    purchase = new Purchase(line, false, 0, before, InGame.Gil(), DateTime.UtcNow) { Coin = v.Currency, CoinBefore = held, CoinCost = cost };
                    return StepOutcome.Done;
                },
            },
            Comes(),
        };
        // The shop's question (a window of its own, or a yes/no), answered when it names the item, and then the item itself.
        Step Comes() => new()
        {
            Label = $"{name} comes to your bags",
            Timeout = TimeSpan.FromSeconds(12),
            TimeoutMessage = $"{name} didn't come to your bags.",
            Run = () =>
            {
                var now = InGame.HeldCount(line.Item);
                if (now >= bagsWant)
                {
                    // The currency may go a frame or two after the item comes.
                    paidWait ??= DateTime.UtcNow;
                    if (InGame.CoinCount(v.Currency) >= held && DateTime.UtcNow - paidWait.Value < TimeSpan.FromSeconds(1.5)) return StepOutcome.Waiting;
                    var paid = Math.Max(0, held - InGame.CoinCount(v.Currency));
                    purchase = null;
                    Say(HelperNames.Ledger, $"Bought {now - before} × {name} for {Coin(v, paid)}.");
                    Touch(true);
                    if (paid > cost) return StepOutcome.Halt($"{name} cost {Coin(v, paid)}, more than the {cost:N0} planned.");
                    if (!StepMath.LineDone(step.Kind, line, Have(line))) queue.InsertNext(Once());
                    return StepOutcome.Done;
                }
                if (now > before || answers >= 3 || DateTime.UtcNow - answered < TimeSpan.FromSeconds(0.6)) return StepOutcome.Waiting;
                if (AsksCantEquip())
                {
                    queue.InsertNext(new[] { BuyUnequippable(name), Comes() });
                    answers++;
                    return StepOutcome.Done;
                }
                if (Question() is not { } window) return StepOutcome.Waiting;
                if (!NamesItem(window))
                {
                    // It may still be filling. Then it's yours to answer: its words go in the run's log, for the next version to know.
                    unnamed ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - unnamed.Value < TimeSpan.FromSeconds(1.5)) return StepOutcome.Waiting;
                    var words = MarketRule.WindowWords(Texts(window));
                    Say(HelperNames.Ledger, $"{v.NpcName}'s question doesn't name {name} ({window}): {(words.Length > 0 ? words : "no words")}");
                    Services.Log.Warning($"Gil Ledger: {GameUi.DumpValues(window, 60)}");
                    guessByHand = () => !GameUi.IsOpen(window);
                    queue.InsertNext(new[] { AskYou(window), Comes() });
                }
                else queue.InsertNext(new[] { Confirm(window), Comes() });
                unnamed = null;
                answers++;
                return StepOutcome.Done;
            },
        };
        string? Question() => GameUi.IsOpen(UiTable.YesNo) ? UiTable.YesNo : ErrandTable.ExchangeQuestions.FirstOrDefault(GameUi.IsOpen);
        // What a window says: its values' texts, and those it shows.
        IEnumerable<string> Texts(string window) => GameUi.TextValues(window).Values.Concat(GameUi.ShownTexts(window));
        bool NamesItem(string window) =>
            (window != UiTable.YesNo && GameUi.Values(window).Any(x => x.Number == line.Item)) || Texts(window).Any(t => MarketRule.MentionsItem(t, name));
        Step Confirm(string window) => new()
        {
            Label = $"Confirm {name} ({window})",
            IsAction = true,
            Run = () =>
            {
                // Checked again: a moment has gone by.
                if (!GameUi.IsOpen(window)) return StepOutcome.Halt("The shop's question closed before it was answered.");
                if (NamesItem(window)) return SayYes(window);
                GameUi.Close(window);
                return StepOutcome.Halt("The question changed before it was answered: said no.");
            },
        };
        // The question doesn't name the item: held for you, whatever Trust the new clicks says.
        Step AskYou(string window) => new()
        {
            Label = $"{v.NpcName} asks something that doesn't name {name}. Check the game's window: Continue says yes to it, Stop says no.",
            IsAction = true,
            Key = Ask,
            Run = () =>
            {
                guessByHand = null;
                // Closed: you answered it yourself.
                return GameUi.IsOpen(window) ? SayYes(window) : StepOutcome.Done;
            },
        };
        StepOutcome SayYes(string window)
        {
            answered = DateTime.UtcNow;
            // (However long you took to answer, it's from now that the item may take a moment to come.)
            if (purchase is { } p) purchase = p with { At = answered };
            if (window == UiTable.YesNo) return GameUi.Fire(UiTable.YesNoYes) ? StepOutcome.Done : StepOutcome.Halt("The yes/no closed.");
            if (window == ErrandTable.ExchangeCurrencyDialog && GameUi.ClickButton(window, ErrandTable.ExchangeCurrencyButton)) return StepOutcome.Done;
            GameUi.Fire(new UiCall(window, ErrandTable.ExchangeYes, true, "GatherBuddy Reborn"));
            GameUi.Close(window);
            return StepOutcome.Done;
        }

        var steps = new List<Step>();
        if (v.Page >= 0) steps.AddRange(new[] { PickPage(), PickList() });
        steps.Add(Find());
        steps.AddRange(Once());
        return steps;
    }

    /// <summary>The window an offer's shop opens in.</summary>
    private static string ShopWindow(VendorOffer v) => v.Currency == 0 ? ErrandTable.Shop : v.Page >= 0 ? ErrandTable.InclusionShop : ErrandTable.ExchangeCurrency;

    private static bool ShopOpen(VendorOffer v) => GameUi.IsOpen(ShopWindow(v));
}
