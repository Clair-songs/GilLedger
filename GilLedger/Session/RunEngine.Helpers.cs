using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GilLedger.Core;
using GilLedger.Automation;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>The steps another plugin does: gathering (GatherBuddy Reborn) and crafting (Artisan).</summary>
public sealed partial class RunEngine
{
    // ---------------------------------------------------------------------------------------------
    // Gathering: GatherBuddy Reborn's auto-gather, watched through your bags.

    private bool gatherStarted;

    /// <summary>Waiting for you to put the list into GatherBuddy Reborn by hand (its lists couldn't be reached).</summary>
    private bool gatherHeld;

    /// <summary>
    /// The runs whose lists in GatherBuddy Reborn are still to be put back (<see cref="RunRecord.GatherList"/>,
    /// <see cref="RunRecord.ListsOff"/>): it couldn't be reached then, or the game crashed. Their files stay until they are.
    /// </summary>
    private readonly List<(Guid Run, RunRecord Record)> listsWaiting = new();

    private DateTime listsNextTry;
    private DateTime? gatherOffSince;
    private DateTime gatherBegan;
    private string? gatherStatusSaid;
    private DateTime gatherStatusAt;

    /// <summary>Since when GatherBuddy Reborn hasn't answered whether it's on, and since when it's waited with nothing to wait for.</summary>
    private DateTime? gatherSilentSince;

    /// <summary>When it answered again after not answering, with auto-gather off: it was updated or reloaded, and the step goes on.</summary>
    private DateTime? gatherBackSince;

    /// <summary>GatherBuddy Reborn was off when the step began: its list is made once it's back.</summary>
    private bool gatherToBegin;

    private DateTime? gatherIdleSince;

    /// <summary>What your bags hold of the step's lines, all together, and since when it hasn't grown.</summary>
    private long gatherHad;
    private DateTime gatherGotAt;

    /// <summary>Whether the gathering gets nowhere, and the item it can't get to with who lists it (asked meanwhile).</summary>
    private readonly GatherStall stall = new();
    private readonly NoNavigation noNavigation = new();
    private (uint Item, Task<Dictionary<uint, List<Offer>>> Offers)? insteadOffers;

    /// <summary>
    /// What GatherBuddy Reborn couldn't get to and can't be bought instead, each with why ("you can't fly in … yet"):
    /// left until the rest is gathered, then the run pauses for it. Tried again when you resume.
    /// </summary>
    private readonly Dictionary<uint, string> unreached = new();

    /// <summary>The timed nodes used up until they open again.</summary>
    private readonly NodeWatch nodes = new();

    /// <summary>How long GatherBuddy Reborn may wait with nothing it can gather before the run pauses (no timed node's window to come).</summary>
    private static readonly TimeSpan GatherIdleWait = TimeSpan.FromSeconds(90);

    /// <summary>How long GatherBuddy Reborn may be off (turned off, or being updated) before the run pauses.</summary>
    private static readonly TimeSpan GatherAwayWait = TimeSpan.FromMinutes(5);

    /// <summary>How long GatherBuddy Reborn is given to finish loading once it's back.</summary>
    private static readonly TimeSpan GatherLoadWait = TimeSpan.FromSeconds(2);

    private const string GatherAway = "GatherBuddy Reborn is off (being updated?): the run goes on when it's back.";

    /// <summary>A gather line your bags don't hold all of yet.</summary>
    private bool ToGather(RunLine l) => !StepMath.LineDone(RunStepKind.Gather, l, Have(l));

    /// <summary>One that isn't left for last because it can't be got to (<see cref="unreached"/>).</summary>
    private bool InReach(RunLine l) => ToGather(l) && !unreached.ContainsKey(l.Item);

    private IReadOnlyList<StepState> StatesInReach() =>
        unreached.Count == 0 ? states : GatherOrder.InReach(File!.Steps, states, ToGather, unreached.ContainsKey);

    /// <summary>"8 × Raw Rhodochrosite, 2 × …": what your bags still lack of those lines.</summary>
    private string StillToCome(RunStep step, IEnumerable<RunLine> of) =>
        string.Join(", ", of.Select(l => $"{StepMath.Missing(step.Kind, l, Have(l))} × {InGame.ItemName(l.Item)}"));

    private void BeginGather(RunStep step)
    {
        nodes.Begin();
        stall.Begin();
        noNavigation.Begin();
        insteadOffers = null;
        gatherToBegin = false;
        gatherStarted = false;
        gatherHeld = false;
        gatherOffSince = null;
        gatherSilentSince = null;
        gatherBackSince = null;
        gatherIdleSince = null;
        gatherBegan = DateTime.UtcNow;
        gatherHad = 0;
        // Only what can't be got to is left, here and in the gather steps beside it.
        if (step.Lines.Any(ToGather) && !step.Lines.Any(InReach))
        {
            StepProblem($"{GotNowhere(step, step.Lines.Where(ToGather))}. Get it yourself, then Resume; or Skip.");
            return;
        }
        if (!GatherBuddy.Installed)
        {
            // Held back for an update, it won't come back by itself. Off, it may be being updated: waited for (TickGather).
            if (GatherBuddy.State == HelperState.Outdated) StepProblem(HelperCheck.StepProblem(HelperNames.GatherBuddy, GatherBuddy.State));
            else gatherToBegin = true;
            return;
        }
        var lines = step.Lines.Where(InReach).ToList();
        // How many to own in all, as GatherBuddy Reborn's lists count: the line's need.
        var items = new Dictionary<uint, uint>();
        foreach (var l in lines) items[l.Item] = (uint)Math.Max(items.GetValueOrDefault(l.Item), l.Need);

        var lists = GatherBuddy.Lists;
        if (lists != null && File != null)
        {
            var name = GatherList.Name(File.Name);
            var added = GatherBuddy.SetList(name, items, $"Made by Gil Ledger for the run \"{File.Name}\"; deleted when the run's done.");
            if (added > 0)
            {
                kept.GatherList = name;
                if (added < items.Count)
                    Say(HelperNames.GatherBuddy, $"Took {added} of {items.Count} items for its list (it doesn't gather the rest).");
                // Only this run's list: your own enabled lists are turned off meanwhile, and back on after.
                if (kept.ListsOff == null || listsWaiting.Count > 0)
                {
                    var off = lists.Where(l => l.Value && l.Key != name).Select(l => l.Key).ToList();
                    // Lists still off from before a crash are put back with this run's.
                    var before = listsWaiting.SelectMany(w => w.Record.ListsOff ?? new()).ToList();
                    foreach (var old in listsWaiting.Select(w => w.Record.GatherList).Where(g => g.Length > 0 && g != name)) GatherBuddy.DeleteList(old);
                    var taken = listsWaiting.Where(w => w.Run != File.Guid).ToList();
                    listsWaiting.Clear();
                    // Kept with the run first: were the game to crash, they're still known to be turned back on.
                    kept.ListsOff = before.Concat(off).Distinct().ToList();
                    Keep();
                    // (They're this run's to put back now, not the earlier ones'.)
                    foreach (var (run, record) in taken)
                    {
                        record.GatherList = string.Empty;
                        record.ListsOff = null;
                        KeepOther(run, record);
                    }
                    off.RemoveAll(l => !GatherBuddy.SetListEnabled(l, false));
                    if (off.Count > 0) Say(HelperNames.GatherBuddy, $"Turned off your lists meanwhile: {string.Join(", ", off)}.");
                }
                else Keep();
                if (!GatherBuddy.SetListEnabled(name, true))
                {
                    StepProblem("GatherBuddy Reborn wouldn't turn the run's list on (its own checks: perception, or bait for fish). Look at its Auto-Gather tab, then Resume.");
                    return;
                }
                Say(HelperNames.GatherBuddy, $"Made the list \"{name}\": {string.Join(", ", lines.Select(l => $"{l.Need} × {InGame.ItemName(l.Item)}"))} in all.");
                return;
            }
            if (added == 0)
            {
                StepProblem($"GatherBuddy Reborn doesn't gather {string.Join(", ", lines.Select(l => InGame.ItemName(l.Item)))}. Gather them yourself, then Resume; or Skip.");
                return;
            }
            // (-1: it didn't take the call after all: the way by hand, below.)
        }

        // Its lists couldn't be reached (no list IPC, and directly failed: another version): the list is handed to you
        // to import, then auto-gather is turned on.
        CopyText = GatherList.Teamcraft(lines.Select(l => (InGame.ItemName(l.Item), l.Need)));
        gatherHeld = true;
        Status = RunStatus.Waiting;
        HeldForYou = true;
        Message = "GatherBuddy Reborn couldn't be given the list (this version of it is new to Gil Ledger). Copy this list, and in GatherBuddy Reborn's Auto-Gather tab "
                  + "make a new list, press \"Import from TeamCraft\", and leave only that list on. Then press Continue, and auto-gather is turned on for you.";
        Doing = $"Waiting for you · {HelperNames.GatherBuddy}";
        Say(HelperNames.Ledger, "GatherBuddy Reborn's lists couldn't be reached (see /xllog): the list is ready to copy and import by hand.");
        Touch(true);
    }

    private void TickGather(RunStep step)
    {
        if (gatherHeld) return;
        var now = DateTime.UtcNow;
        var news = false;
        foreach (var l in step.Lines) news |= nodes.Count(l.Item, Have(l), now) && l.Timed != null;
        if (news) Keep();
        var missing = step.Lines.Where(ToGather).ToList();
        if (missing.Count == 0)
        {
            GatherGoesOn();
            if (gatherStarted && GatherBuddy.SetEnabled(false)) Say(HelperNames.GatherBuddy, "Auto-gather off: all gathered.");
            gatherStarted = false;
            if (kept.GatherList.Length > 0) GatherBuddy.SetListEnabled(kept.GatherList, false);
            EndStep();
            return;
        }
        // The rest is gathered: another gather step beside this one, or a pause for what couldn't be got to.
        missing.RemoveAll(l => !InReach(l));
        if (missing.Count == 0)
        {
            GatherAgain();
            return;
        }
        if (gatherToBegin)
        {
            if (!GatherBuddy.Installed)
            {
                gatherBackSince = null;
                GatherNotAnswering(now);
                return;
            }
            // (A moment to finish loading.)
            gatherBackSince ??= now;
            if (now - gatherBackSince.Value < GatherLoadWait) return;
            GatherGoesOn();
            Say(HelperNames.Ledger, "GatherBuddy Reborn is back: starting the gathering.");
            BeginGather(step);
            return;
        }
        if (!gatherStarted)
        {
            // One helper at a time: Artisan finishes first.
            if (Artisan.Busy == true)
            {
                Doing = $"Waiting for Artisan to finish · {HelperNames.Artisan}";
                if (now - gatherBegan > TimeSpan.FromMinutes(3)) StepProblem("Artisan is still busy after 3 minutes; stop it, then Resume.");
                return;
            }
            if (!GatherBuddy.SetEnabled(true))
            {
                GatherNotAnswering(now);
                return;
            }
            gatherSilentSince = null;
            GatherGoesOn();
            gatherStarted = true;
            gatherOffSince = null;
            gatherGotAt = now;
            Say(HelperNames.GatherBuddy, "Auto-gather on.");
            Touch(true);
            return;
        }

        // Bags filling up: paused before they're full (from what was free when the step started).
        var free = InGame.FreeSlots();
        if (free == 0 || (config.KeepFreeSlots > 0 && free < config.KeepFreeSlots && free < slotsAtStepStart))
        {
            StepProblem($"{BagsNearlyFull()}. Make room, then Resume.");
            return;
        }

        // A crystal can't go past 9,999, and GatherBuddy Reborn would go on from node to node without it.
        var had = step.Lines.Sum(l => (long)Have(l));
        var waiting = GatherBuddy.Waiting == true;
        var got = had > gatherHad;
        if (got || waiting) gatherGotAt = now;
        gatherHad = had;
        if (Crystals.Stuck(missing, Have, now - gatherGotAt) is { Count: > 0 } full)
        {
            StepProblem($"Your crystal bag has no room for {StillToCome(step, full)}: it holds at most {Crystals.Most:N0} of each, and GatherBuddy Reborn stops a little before that. Use some or put some on a retainer, then Resume; or Skip.");
            return;
        }

        var enabled = GatherBuddy.Enabled;
        var status = GatherBuddy.Status;
        if (status != null && status != gatherStatusSaid && now - gatherStatusAt > TimeSpan.FromSeconds(5))
        {
            gatherStatusSaid = status;
            gatherStatusAt = now;
            Say(HelperNames.GatherBuddy, status);
        }
        if (enabled == null)
        {
            GatherNotAnswering(now);
            return;
        }
        if (gatherSilentSince != null)
        {
            gatherSilentSince = null;
            gatherBackSince = now;
        }
        if (enabled == true) gatherBackSince = null;
        if (gatherBackSince is { } back)
        {
            GatherAfterRestart(step, back, now);
            return;
        }
        if (enabled == false)
        {
            gatherOffSince ??= now;
            if (now - gatherOffSince.Value > TimeSpan.FromSeconds(5))
                StepProblem($"GatherBuddy Reborn stopped auto-gathering{(string.IsNullOrEmpty(status) ? string.Empty : $" (\"{status}\")")} with "
                            + $"{StillToCome(step, missing)} still to gather. Resume to try again, or Skip. (If it counts your retainers' items, its \"Check Retainer Inventories\" setting, it may think it has them already.)");
            return;
        }
        gatherOffSince = null;

        // Handed in, the collectables the run gets would be gone from your bags, and gathered over again.
        if (HandIn.Under(status) && File!.Steps.Any(s => s.Lines.Any(l => InGame.CanBeCollectable(l.Item))))
        {
            StepProblem("GatherBuddy Reborn began handing in the collectables in your bags, and this run counts them. Turn off \"Auto turn in collectables\" in its settings, then Resume; or Skip.");
            return;
        }

        if (InGame.Me is { } me && noNavigation.Look(now, got || InGame.Gathering, status, me))
        {
            StepProblem("GatherBuddy Reborn has no navigation plugin to walk with, so it isn't going to the nodes. "
                        + (Nav.Installed ? string.Empty : $"{Nav.Name} walks for it: {HelperCheck.Fix("it", Nav.State)}. ")
                        + $"In its settings (/gbr cfg, auto-gather, Advanced), have \"Use navigation plugins to move\" on and \"Navigation plugin\" on {Nav.Name} or Auto, then Resume; or Skip.");
            return;
        }

        if (!stall.Look(now, got || InGame.Gathering, waiting, status)) insteadOffers = null;
        else if (GetsNowhere(step, missing)) return;

        var first = missing[0];
        if (waiting)
        {
            // Waiting is right while a timed node's window is still to open. Otherwise it has nothing it can
            // gather ("No available items to gather"): not for long, or the run would wait for ever.
            gatherIdleSince ??= now;
            var used = nodes.UseUp(step, missing, gatherIdleSince.Value, now);
            if (used.Count > 0)
            {
                Keep();
                Say(HelperNames.Ledger, $"The node is used up for now, with {StillToCome(step, used)} still to come: the rest when it opens again.");
            }
            // Another gather step's node opens before this one's: that step meanwhile. (Not when the lists are
            // imported by hand: each change of step would ask you to again.)
            if (kept.GatherList.Length > 0 && GatherOrder.Meanwhile(File!.Steps, StatesInReach(), StepIndex, now, nodes, InReach) is { } other)
            {
                HaltStep();
                states[StepIndex] = StepState.Waiting;
                GatherGoesOn();
                BeginStep(other);
                return;
            }
            var windowToCome = missing.Any(l => l.Timed is { } w && !nodes.Next(l.Item, w, now).Open);
            if (!windowToCome && nodes.Idle(missing, gatherIdleSince.Value, now) > GatherIdleWait)
            {
                StepProblem($"GatherBuddy Reborn has nothing it can gather{(string.IsNullOrEmpty(status) ? string.Empty : $" (\"{status}\")")} with "
                            + $"{StillToCome(step, missing)} still to come to your bags. "
                            + "The node may be used up until it opens again, or GatherBuddy Reborn may count what your retainers hold (its \"Check Retainer Inventories\" setting: the run counts your bags only), or may not gather them at your level. Gather them yourself and Resume, or Skip.");
                return;
            }
            var words = TimedWords(missing) ?? $"GatherBuddy Reborn is waiting{(string.IsNullOrEmpty(status) ? "." : $": {status}")}";
            if (Status != RunStatus.Waiting || Message != words)
            {
                Status = RunStatus.Waiting;
                HeldForYou = false;
                Message = words;
                Touch(true);
            }
        }
        else
        {
            gatherIdleSince = null;
            GatherGoesOn();
        }
        var doing = $"Gathering {InGame.ItemName(first.Item)} · {HelperNames.GatherBuddy}";
        if (Doing != doing)
        {
            Doing = doing;
            Touch();
        }
    }

    /// <summary>
    /// GatherBuddy Reborn has got nowhere for <see cref="GatherStall.Limit"/>: the item it's after is bought instead
    /// (<see cref="Core.BuyInstead"/>), within the run's gil, once the rest is gathered; or, when it can't be or that's off,
    /// the run pauses for it then (at once when it can't tell which item it is, or the list was imported by hand).
    /// True when the step is no longer as it was; false while Universalis is asked for its price.
    /// </summary>
    private bool GetsNowhere(RunStep step, List<RunLine> missing)
    {
        var item = insteadOffers?.Item ?? GatherBuddy.Target ?? 0;
        if (missing.All(l => l.Item != item)) item = missing.Select(l => l.Item).Distinct().Count() == 1 ? missing[0].Item : 0;
        var noFlying = InGame.NoFlying(InGame.Territory) ? $"you can't fly in {InGame.ZoneName(InGame.Territory)} yet" : string.Empty;
        var why = noFlying.Length > 0 ? $" ({noFlying})" : string.Empty;
        var file = File!;
        // What there is to gather besides it, here and in the gather steps beside this one.
        var (start, end) = GatherOrder.Block(file.Steps, StepIndex);
        var others = missing.Any(l => l.Item != item)
                     || Enumerable.Range(start, end - start + 1).Any(i => i != StepIndex && states[i] == StepState.Waiting && file.Steps[i].Lines.Any(l => l.Item != item && InReach(l)));
        var byHand = kept.GatherList.Length == 0;
        if (item == 0)
        {
            StepProblem($"GatherBuddy Reborn got nowhere for {GatherStall.Limit.TotalMinutes:0} minutes{why}, with {StillToCome(step, missing)} still to gather. Get it yourself, then Resume; or Skip.");
            return true;
        }
        if (!config.BuyIfStuck || !InGame.OnBoard(item) || (byHand && missing.Any(l => l.Item != item)))
        {
            unreached[item] = string.Join("; ", new[] { noFlying, InGame.OnBoard(item) ? string.Empty : "the market board doesn't sell it" }.Where(w => w.Length > 0));
            var its = GotNowhere(step, missing.Where(l => l.Item == item));
            // (Each change of a list imported by hand would ask you to again.)
            if (byHand) StepProblem($"{its}. Get it yourself, then Resume; or Skip.");
            else
            {
                if (others) Say(HelperNames.Ledger, $"{its}: the rest is gathered first.");
                GatherAgain();
            }
            return true;
        }
        // (Off in Settings, Universalis isn't asked: the price is asked of you, at your board.)
        insteadOffers ??= (item, config.TryOtherWorlds
            ? Universalis.OffersAsync(file.BuyOn.Count > 0 ? Elsewhere.Places(file) : Elsewhere.Places(file).Append(InGame.HomeWorld()).Distinct().ToList(), new[] { item })
            : Task.FromResult(new Dictionary<uint, List<Offer>>()));
        var asked = insteadOffers.Value.Offers;
        if (!asked.IsCompleted) return false;
        if (!asked.IsCompletedSuccessfully) Services.Log.Warning(asked.Exception, "Gil Ledger couldn't ask Universalis");
        var offers = asked.IsCompletedSuccessfully ? asked.Result : new Dictionary<uint, List<Offer>>();

        var last = missing.Where(l => l.Item == item).MaxBy(l => l.Need)!;
        var amount = StepMath.Missing(step.Kind, last, Have(last));
        var here = InGame.CurrentWorld();
        var left = Math.Min(MarketRule.MarketLeft(GilCap, RunSpent, config.MarketCeiling, MarketSpent), InGame.Gil());
        var price = Core.BuyInstead.Price(item, amount, left, offers, (_, world) => world == here || Travel.CanVisit(world) == true, here);
        var add = new BuyAdd(step.Id, Core.BuyInstead.StepFor(file, states, StepIndex, kept.BuyInstead), item, amount, last.Need, price?.MaxPrice ?? Core.BuyInstead.Ask, price?.World);

        kept.BuyInstead.Add(add);
        StepsAdded(Core.BuyInstead.Apply(file, add));
        Keep();
        var said = $"GatherBuddy Reborn got nowhere for {GatherStall.Limit.TotalMinutes:0} minutes{why}: buying {amount} × {InGame.ItemName(item)} instead{(others ? ", after the gathering that's left" : string.Empty)}"
                   + (price is { } p ? $" ({p.World} has it, says Universalis)." : ". No price is known for it, so you may be asked at the board.");
        Say(HelperNames.Ledger, said);
        if (config.ChatMessages) Services.Chat.Print(said, "Gil Ledger");
        GatherAgain();
        return true;
    }

    /// <summary>"GatherBuddy Reborn got nowhere for 5 minutes with 3 × … (you can't fly in … yet)".</summary>
    private string GotNowhere(RunStep step, IEnumerable<RunLine> of) =>
        $"GatherBuddy Reborn got nowhere for {GatherStall.Limit.TotalMinutes:0} minutes with "
        + string.Join(", ", of.Select(l => StillToCome(step, new[] { l }) + (unreached.TryGetValue(l.Item, out var why) && why.Length > 0 ? $" ({why})" : string.Empty)));

    /// <summary>The gather step in hand begun again for what it has left to get, or passed over for one beside it.</summary>
    private void GatherAgain()
    {
        HaltStep();
        states[StepIndex] = StepState.Waiting;
        GatherGoesOn();
        BeginStep(StepIndex);
    }

    /// <summary>
    /// GatherBuddy Reborn isn't answering at all: nothing to watch it by. Turned off or being updated, it may come back,
    /// and is waited for; loaded and silent, it's another version. Pauses when it takes too long.
    /// </summary>
    private void GatherNotAnswering(DateTime now)
    {
        gatherSilentSince ??= now;
        var silent = now - gatherSilentSince.Value;
        if (GatherBuddy.Installed)
        {
            if (silent > TimeSpan.FromSeconds(30))
                StepProblem("GatherBuddy Reborn isn't answering (another version?). Check it in the Plugins tab, then Resume; or Skip.");
        }
        else if (silent > GatherAwayWait)
            StepProblem($"GatherBuddy Reborn has been off for {GatherAwayWait.TotalMinutes:0} minutes. Turn it on in /xlplugins, then Resume; or Skip.");
        else if (Message != GatherAway)
        {
            Status = RunStatus.Waiting;
            HeldForYou = false;
            Message = GatherAway;
            Say(HelperNames.Ledger, GatherAway);
            Touch(true);
        }
    }

    /// <summary>
    /// GatherBuddy Reborn was updated or reloaded while the step went, which leaves auto-gather off: once its lists can be
    /// reached again, the run's list is made anew and auto-gather turned on. (Turned off by you, it answers all along: that pauses.)
    /// </summary>
    private void GatherAfterRestart(RunStep step, DateTime back, DateTime now)
    {
        // (A moment to finish loading.)
        if (now - back < GatherLoadWait) return;
        var byHand = kept.GatherList.Length == 0;
        if (!GatherBuddy.Installed || (!byHand && GatherBuddy.Lists == null))
        {
            if (now - back > TimeSpan.FromSeconds(30))
                StepProblem("GatherBuddy Reborn restarted (updated or reloaded?), and its lists can't be reached yet. Check it in the Plugins tab, then Resume; or Skip.");
            return;
        }
        gatherBackSince = null;
        GatherGoesOn();
        Say(HelperNames.Ledger, "GatherBuddy Reborn restarted (updated or reloaded?): going on with the gathering.");
        // (A list imported by hand is still there: only auto-gather is turned on again.)
        if (byHand) gatherStarted = false;
        else BeginGather(step);
    }

    /// <summary>No longer waiting for a node: the run is going again.</summary>
    private void GatherGoesOn()
    {
        if (Status != RunStatus.Waiting) return;
        Status = RunStatus.Running;
        Message = null;
        Touch(true);
    }

    /// <summary>"Waiting for Claro Walnut Log's window at 16:00 ET (in 4 min)", when a missing line is a timed node's.</summary>
    private string? TimedWords(IReadOnlyList<RunLine> missing)
    {
        var now = DateTime.UtcNow;
        (RunLine Line, DateTime Opens, bool Open)? soonest = null;
        foreach (var l in missing)
        {
            if (l.Timed is not { } w) continue;
            var (opens, _, open) = nodes.Next(l.Item, w, now);
            if (soonest == null || opens < soonest.Value.Opens) soonest = (l, opens, open);
        }
        if (soonest is not { } s) return null;
        if (s.Open) return $"{InGame.ItemName(s.Line.Item)}'s window is open: GatherBuddy Reborn is on its way.";
        var et = Eorzea.Now(s.Opens);
        var minutes = Math.Max(1, (int)Math.Ceiling((s.Opens - now).TotalMinutes));
        return $"Waiting for {InGame.ItemName(s.Line.Item)}'s window at {Eorzea.Format(et.Hours, et.Minutes)} (in {minutes} min).";
    }

    /// <summary>A run's lists in GatherBuddy Reborn are put back once it can be reached (tried every few seconds, not while a run goes).</summary>
    public void PutListsBack(Guid run, RunRecord record)
    {
        if (!record.ListsToPutBack) return;
        listsWaiting.RemoveAll(w => w.Run == run);
        listsWaiting.Add((run, record));
        listsNextTry = DateTime.UtcNow + TimeSpan.FromSeconds(3);
    }

    private void PutBackWaiting()
    {
        if (listsWaiting.Count == 0 || (Active && Status != RunStatus.Paused) || DateTime.UtcNow < listsNextTry) return;
        listsNextTry = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        listsWaiting.RemoveAll(w => PutBackNow(w.Run, w.Record));
    }

    /// <summary>The run's list in GatherBuddy Reborn deleted, and your own lists turned back on. False when it can't be reached now.</summary>
    private bool PutBackNow(Guid run, RunRecord record)
    {
        if (!GatherBuddy.Installed || GatherLists.PutBack(record, GatherBuddy.Lists, GatherBuddy.SetListEnabled, GatherBuddy.DeleteList) is not { } done) return false;
        if (done.On.Count > 0) Say(HelperNames.GatherBuddy, $"Your lists are back on: {string.Join(", ", done.On)}.");
        if (done.Refused.Count > 0) Say(HelperNames.GatherBuddy, $"Couldn't turn these lists of yours back on (do it in its Auto-Gather tab): {string.Join(", ", done.Refused)}.");
        if (ReferenceEquals(record, kept) && Active) Keep();
        else KeepOther(run, record);
        return true;
    }

    /// <summary>What's kept of a run not in hand any more, if it still has its file (the next login clears it away).</summary>
    private void KeepOther(Guid run, RunRecord record)
    {
        if (runs.Has(run)) runs.Put(run, record);
    }

    // ---------------------------------------------------------------------------------------------
    // Crafting: Artisan's Endurance mode for the syntheses left, watched through your bags.

    private bool craftStarted;

    /// <summary>What the crafts are short of has been looked for since the step began (<see cref="GetMaterialsBefore"/>).</summary>
    private bool materialsSeen;

    /// <summary>The craft's gear set is settled (put on, or left to Artisan).</summary>
    private bool gearDone;

    /// <summary>The gear set asked for and since when (the game changes a moment later), or null.</summary>
    private (GearSet Set, uint Job, DateTime At)? gearAsked;

    /// <summary>How long the game may take to put a gear set on before Artisan is left to choose.</summary>
    private static readonly TimeSpan GearWait = TimeSpan.FromSeconds(5);

    /// <summary>Since when a gear change has waited for the game not to be busy (the market board just closed), and when it was last asked for.</summary>
    private DateTime? gearBusySince;
    private DateTime gearLastAsked;
    private bool craftSeenBusy;
    private DateTime craftAskedAt;
    private DateTime craftBegan;
    private DateTime? craftIdleSince;

    /// <summary>Since when Artisan hasn't answered whether it's busy.</summary>
    private DateTime? craftSilentSince;

    private DateTime? craftDoneAt;

    /// <summary>Since when the step has waited for you to stop gathering, and when the node's window was last closed.</summary>
    private DateTime? gatheringSince;
    private DateTime nodeClosedAt;
    private int craftLastDone;
    private DateTime craftProgressAt;

    /// <summary>How long Artisan may be busy without one more made before the run pauses (a craft takes a minute or two at most).</summary>
    private static readonly TimeSpan CraftStallWait = TimeSpan.FromMinutes(10);

    private void BeginCraft()
    {
        materialsSeen = false;
        craftStarted = false;
        craftSeenBusy = false;
        craftIdleSince = null;
        craftSilentSince = null;
        craftDoneAt = null;
        gatheringSince = null;
        craftBegan = DateTime.UtcNow;
        gearDone = false;
        gearAsked = null;
        gearBusySince = null;
        if (!Artisan.Installed) StepProblem(HelperCheck.StepProblem(HelperNames.Artisan, Artisan.State));
    }

    /// <summary>How long a node's window may take to close before the run pauses.</summary>
    private static readonly TimeSpan LeaveNodeWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// True once you're not at a node. Auto-gather is turned off as soon as your bags have enough, maybe with the node's
    /// window open, and the game takes no teleport, gear change or craft "while gathering": the window is closed.
    /// </summary>
    private bool OutOfGathering(DateTime now)
    {
        if (!InGame.Gathering)
        {
            gatheringSince = null;
            return true;
        }
        gatheringSince ??= now;
        if (now - gatheringSince.Value > TimeSpan.FromSeconds(1) && now - nodeClosedAt > TimeSpan.FromSeconds(2))
        {
            nodeClosedAt = now;
            foreach (var w in UiTable.GatheringWindows) GameUi.Close(w);
        }
        return false;
    }

    /// <summary>Since when the crafting log has been waited for to close, and when it was last closed.</summary>
    private DateTime? leavingLogSince;
    private DateTime logClosedAt;

    /// <summary>How long a craft under way may take to end before a step that isn't a craft.</summary>
    private static readonly TimeSpan LeaveCraftWait = TimeSpan.FromMinutes(3);

    /// <summary>
    /// True once you're not crafting. Artisan leaves its log open when it stops itself (its food ran out) or is asked to
    /// stop, and the game takes no teleport or gear change then: the craft under way is waited for, then the log closed.
    /// </summary>
    private bool OutOfCrafting(DateTime now)
    {
        if (!InGame.Crafting)
        {
            leavingLogSince = null;
            return true;
        }
        leavingLogSince ??= now;
        if (InGame.PreparingToCraft && now - logClosedAt > TimeSpan.FromSeconds(2))
        {
            logClosedAt = now;
            foreach (var log in UiTable.CraftingLogs) GameUi.FireValues(log, true, -1);
        }
        return false;
    }

    /// <summary>
    /// Puts on the craft job's gear set with the highest item level, and waits for the game to (true once
    /// settled). A job with no set, or a set the game didn't put on, is left to Artisan, and the log says so.
    /// </summary>
    private bool WearBestGear(RunStep step, DateTime now)
    {
        if (gearAsked is { } asked)
        {
            if (InGame.CurrentGearSet() == asked.Set.Id && InGame.CurrentJob() == asked.Job)
            {
                gearAsked = null;
                gearDone = true;
                return true;
            }
            if (now - asked.At < GearWait)
            {
                // The game may have refused it (a window still closing): asked again.
                if (now - gearLastAsked > TimeSpan.FromSeconds(1.5) && NotBusy())
                {
                    gearLastAsked = now;
                    InGame.EquipGearSet(asked.Set.Id);
                }
                return false;
            }
            Say(HelperNames.Ledger, $"Gear set {asked.Set.Id + 1} didn't go on (a duty, combat, or a window open?): Artisan picks the {step.Job} set.");
            gearAsked = null;
            gearDone = true;
            return true;
        }
        gearDone = true;
        var job = PlayerReader.JobId(step.Job);
        var sets = InGame.GearSets(job);
        if (GearChoice.Best(sets) is not { } best)
        {
            if (job != 0) Say(HelperNames.Ledger, $"No saved gear set for {step.Job}: Artisan picks what to wear.");
            return true;
        }
        if (InGame.CurrentGearSet() == best.Id && InGame.CurrentJob() == job) return true;
        if (!OutOfCrafting(now) && now - leavingLogSince < GearWait)
        {
            gearDone = false;
            return false;
        }
        if (!NotBusy() && now - (gearBusySince ??= now) < GearWait)
        {
            gearDone = false;
            return false;
        }
        gearLastAsked = now;
        InGame.EquipGearSet(best.Id);
        Say(HelperNames.Ledger, $"Putting on gear set {best.Id + 1} \"{best.Name}\" (item level {best.ItemLevel}) for {step.Job}"
            + (sets.Count > 1 ? $": the highest of your {sets.Count} {step.Job} sets." : "."));
        gearDone = false;
        gearAsked = (best, job, now);
        Doing = $"Putting on the {step.Job} gear set · {HelperNames.Ledger}";
        Touch();
        return false;
    }

    /// <summary>Still at a node: says it's waited for, or pauses when it doesn't end.</summary>
    private void WaitForNode(DateTime now)
    {
        if (now - gatheringSince > LeaveNodeWait)
        {
            StepProblem("You're still gathering (a node's window is open?): close it, then Resume.");
            return;
        }
        var waiting = $"Waiting for gathering to end · {HelperNames.Ledger}";
        if (Doing == waiting) return;
        Doing = waiting;
        Touch();
    }

    private void TickCraft(RunStep step)
    {
        var now = DateTime.UtcNow;
        var name = InGame.ItemName(step.Line.Item);
        var have = Have(step.Line);
        var (done, of) = StepMath.Progress(step, l => Have(l));
        if (StepMath.LineDone(step.Kind, step.Line, have))
        {
            // Artisan finishes the craft under way and stops by itself (it was asked for no more than were missing).
            craftDoneAt ??= now;
            if (craftStarted && Artisan.Busy == true && now - craftDoneAt.Value < TimeSpan.FromSeconds(30)) return;
            if (craftStarted && Artisan.Busy == true) Artisan.StopEndurance();
            craftStarted = false;
            Say(HelperNames.Artisan, $"Made {of} × {name}.");
            EndStep();
            return;
        }
        if (Artisan.StopRequested == true)
        {
            StepProblem("Artisan has been asked to stop (by itself, entering a duty, or another plugin). Resume when it may carry on.");
            return;
        }
        if (!craftStarted)
        {
            // One helper at a time: auto-gather off first.
            if (GatherBuddy.Installed && GatherBuddy.Enabled == true && GatherBuddy.SetEnabled(false)) Say(HelperNames.GatherBuddy, "Auto-gather off before crafting.");
            var busy = Artisan.Busy;
            if (busy == null)
            {
                StepProblem("Artisan isn't answering (another version?). Check it in the Plugins tab, then Resume.");
                return;
            }
            if (busy == true)
            {
                Doing = $"Waiting for Artisan to finish what it's doing · {HelperNames.Artisan}";
                if (now - craftBegan > TimeSpan.FromMinutes(3)) StepProblem("Artisan was still busy with something else after 3 minutes. Stop it, then Resume.");
                return;
            }
            var crafts = StepMath.CraftsLeft(step, have);
            if (crafts <= 0)
            {
                EndStep();
                return;
            }
            // Artisan's idle, so no craft is under way: your bags have what they have.
            if (!materialsSeen)
            {
                materialsSeen = true;
                if (GetMaterialsBefore(StepIndex)) return;
            }
            // (Artisan turns itself off after a few refusals, so the craft waits for the node's window to close.)
            if (!OutOfGathering(now))
            {
                WaitForNode(now);
                return;
            }
            // The job's gear set with the highest item level first: Artisan, already on the job, keeps it.
            if (!gearDone && !WearBestGear(step, now)) return;
            if (!Artisan.Craft((ushort)step.Recipe, crafts))
            {
                StepProblem("Artisan didn't take the craft (another version?). Check it in the Plugins tab, then Resume.");
                return;
            }
            craftStarted = true;
            craftSeenBusy = false;
            craftIdleSince = null;
            craftAskedAt = now;
            craftLastDone = done;
            craftProgressAt = now;
            // (Counted in items, as what's made is: some recipes make several at a time.)
            Say(HelperNames.Artisan, $"Crafting {crafts * StepMath.Yield(step)} × {name} (recipe {step.Recipe}{(step.Job != null ? $", {step.Job}" : string.Empty)}).");
            Doing = $"Crafting {name} · {HelperNames.Artisan}";
            Touch(true);
            return;
        }
        var working = Artisan.Busy;
        if (working == null)
        {
            // Not answering at all (unloaded, or another version): nothing to watch it by.
            craftSilentSince ??= now;
            if (now - craftSilentSince.Value > TimeSpan.FromSeconds(30))
                StepProblem("Artisan stopped answering (unloaded, or updated?). Check it in the Plugins tab, then Resume; or Skip.");
            return;
        }
        craftSilentSince = null;
        if (working == true)
        {
            craftSeenBusy = true;
            craftIdleSince = null;
            if (done != craftLastDone)
            {
                craftLastDone = done;
                craftProgressAt = now;
            }
            else if (now - craftProgressAt > CraftStallWait)
            {
                StepProblem($"Artisan has been busy for {CraftStallWait.TotalMinutes:0} minutes without making another {name} (stuck on a window?). Look at it, then Resume; or Skip.");
                return;
            }
            var doing = $"Crafting {name} ({done} of {of}) · {HelperNames.Artisan}";
            if (Doing != doing)
            {
                Doing = doing;
                Touch();
            }
            return;
        }
        craftIdleSince ??= now;
        if (!craftSeenBusy && now - craftAskedAt > TimeSpan.FromSeconds(20))
        {
            if (ConsumablesRanOut(step)) return;
            // Nothing made at all: most likely the materials aren't there (the site leaves out what nobody can get).
            FailStep($"Artisan didn't start crafting {name} (no materials for it in your bags, or the job's gear set missing?).");
            return;
        }
        if (craftSeenBusy && now - craftIdleSince.Value > TimeSpan.FromSeconds(4) && !ConsumablesRanOut(step))
            FailStep($"Artisan stopped with {done} of {of} × {name} made (out of materials, a craft failed, or Artisan turned itself off after the game refused it: see the chat).");
    }
}
