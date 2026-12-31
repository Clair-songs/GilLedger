using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using GilLedger.Automation;
using GilLedger.Core;
using GilLedger.Game;

namespace GilLedger.Session;

/// <summary>
/// The steps the plugin does with its own clicks (taking from retainers, buying, entrusting): each is a
/// list of parts (getting to a bell, opening a retainer, buying one line…), each part a list of small
/// actions run by a <see cref="StepQueue"/>, as Decorium's plugin's errands are. Getting about:
/// Lifestream's teleports, aethernet and world visits, MappingTheRealm's (or vnavmesh's) walking.
/// </summary>
public sealed partial class RunEngine
{
    private readonly record struct Part(string Title, Func<List<Step>> Steps, string Who)
    {
        /// <summary>The line it buys from a vendor, and where.</summary>
        public (RunLine Line, VendorOffer Offer)? Buys { get; init; }
    }

    private readonly List<Part> segments = new();
    private int segment = -1;

    /// <summary>While a click not yet seen working is held: true once you've done it by hand (the item moved), so the run carries on.</summary>
    private Func<bool>? guessByHand;

    private void Add(string title, Func<List<Step>> steps, string who = HelperNames.Ledger) => segments.Add(new Part(title, steps, who));

    private void BeginClicks(RunStep step)
    {
        segments.Clear();
        segment = -1;
        noAethernet.Clear();
        noShopLines.Clear();
        if (!Nav.Installed || !Travel.Installed)
        {
            StepProblem(Nav.Installed ? HelperCheck.StepProblem(HelperNames.Lifestream, Travel.State) : HelperCheck.StepProblem(Nav.Name, Nav.State));
            return;
        }
        // One helper at a time: gathering and crafting have stopped before the plugin's own clicks.
        if (GatherBuddy.Installed && GatherBuddy.Enabled == true && GatherBuddy.SetEnabled(false)) Say(HelperNames.GatherBuddy, "Auto-gather off.");
        switch (step.Kind)
        {
            case RunStepKind.Withdraw:
                AddWithdraw(step);
                break;
            case RunStepKind.Vendor:
                AddVendors(step);
                break;
            case RunStepKind.Market:
                AddMarket(step);
                break;
            default:
                AddEntrust(step);
                break;
        }
        if (Status == RunStatus.Paused) return;
        NextPart();
    }

    private void NextPart()
    {
        segment++;
        if (segment >= segments.Count)
        {
            ClicksDone();
            return;
        }
        var p = segments[segment];
        Say(p.Who, $"{p.Title}.");
        Doing = $"{p.Title} · {p.Who}";
        Touch();
        queue.Begin(p.Steps(), WindowCleanup());
    }

    /// <summary>Every part has run: the step's done when your bags say so, else the run pauses saying what's short.</summary>
    private void ClicksDone()
    {
        if (Current is not { } step) return;
        var short_ = step.Lines.Where(l => !StepMath.LineDone(step.Kind, l, Have(l))).ToList();
        if (short_.Count == 0)
        {
            EndStep();
            return;
        }
        if (step.Kind == RunStepKind.Vendor && OtherVendors(step, short_)) return;
        if (RestGotLater(step, short_)) return;
        var words = string.Join(", ", short_.Select(l => $"{StepMath.Missing(step.Kind, l, Have(l))} × {InGame.ItemName(l.Item)}"));
        var also = alsoTried.Count + alsoVendors.Count > 0 ? $" Also tried: {string.Join("; ", alsoVendors.Concat(alsoTried))}." : string.Empty;
        StepProblem(step.Kind switch
        {
            RunStepKind.Market when Consumables.Adds(step) => $"Not bought: {words}{NotEaten(short_)}{also}",
            RunStepKind.Market => $"Not bought: {words} ({(AnyPrice ? "none listed, or your gil or market ceiling ran out" : "none listed at or under the run's price, or the gil agreed ran out")}). Buy them yourself and Resume, or Skip.{also}",
            RunStepKind.Vendor => $"Not bought: {words}{(short_.Any(l => l.Currency != 0) ? " (too few scrips or tomestones, or a quest or aetheryte for the vendor is missing)" : NoVendorWords(short_))}. Buy them yourself and Resume, or Skip.",
            RunStepKind.Withdraw => $"Not taken: {words}. Take them yourself and Resume, or Skip.",
            _ => $"Still to entrust: {words}. Entrust them yourself and Resume, or Skip.",
        });
    }

    /// <summary>Why a gil vendor's lines weren't bought, for those no vendor can be gone to for; empty when there is one.</summary>
    private string NoVendorWords(IEnumerable<RunLine> lines)
    {
        var why = lines.Where(l => OptionsFor(l).Count == 0).Select(NoVendorWhy).Distinct().ToList();
        return why.Count == 0 ? string.Empty : $" (no vendor the plugin can buy from: {string.Join(", ", why)})";
    }

    private void TickClicks()
    {
        // Clicks not yet seen working wait for you (Continue) until you trust them.
        var ask = queue.Current is { IsAction: true, Key: Ask };
        queue.StepByStep = ask || (!config.TrustClicks && queue.Current is { IsAction: true, Key: Guess });
        if (queue.State == QueueState.AwaitingContinue)
        {
            // Done by hand meanwhile (the item moved), or the new clicks trusted since: carried on, as Continue would.
            if (config.TrustClicks && !ask)
            {
                guessByHand = null;
                queue.Continue();
            }
            else if (guessByHand?.Invoke() == true)
            {
                guessByHand = null;
                Say(HelperNames.Ledger, "You did that by hand: carrying on.");
                queue.Continue();
            }
            else
            {
                var words = ask ? queue.Current!.Label : $"Next: {queue.Current?.Label}. This click hasn't been seen working in the game yet: watch it, and press Continue to let it go (or do it yourself). Settings → Trust the new clicks stops this.";
                if (!HeldForYou || Message != words)
                {
                    Status = RunStatus.Waiting;
                    HeldForYou = true;
                    Message = words;
                    Touch(true);
                }
                return;
            }
        }
        switch (queue.State)
        {
            case QueueState.Running:
                queue.Tick();
                var you = queue.Current?.Label is { } l && l.StartsWith("You:", StringComparison.Ordinal) && queue.Elapsed > TimeSpan.FromSeconds(0.5);
                if (you && (Status != RunStatus.Waiting || HeldForYou))
                {
                    Status = RunStatus.Waiting;
                    HeldForYou = false;
                    Message = queue.Current!.Label["You:".Length..].Trim();
                    Touch(true);
                }
                else if (!you && Status == RunStatus.Waiting)
                {
                    Status = RunStatus.Running;
                    HeldForYou = false;
                    Message = null;
                    Touch(true);
                }
                if (queue.State == QueueState.Finished) NextPart();
                else if (queue.State == QueueState.Stopped) StepProblem(queue.Message ?? "A step didn't work.");
                return;
            case QueueState.AwaitingContinue:
                return;
            case QueueState.Finished:
            case QueueState.Idle:
                NextPart();
                return;
            default:
                StepProblem(queue.Message ?? "A step didn't work.");
                return;
        }
    }

    private List<Step> WindowCleanup() => new()
    {
        new Step
        {
            Label = "Close the windows the run opened",
            Run = () =>
            {
                Nav.Stop();
                CloseWindows();
                return StepOutcome.Done;
            },
        },
    };

    // ---------------------------------------------------------------------------------------------
    // Objects by name.

    private static readonly List<string> BellNames = new();
    private static readonly List<string> BoardNames = new();

    private static IReadOnlyCollection<string> Bells()
    {
        if (BellNames.Count == 0) BellNames.AddRange(ErrandTable.SummoningBellWords.Append(InGame.EObjName(ErrandTable.SummoningBellRow)).Where(n => n.Length > 0).Distinct());
        return BellNames;
    }

    private static IReadOnlyCollection<string> Boards()
    {
        if (BoardNames.Count == 0) BoardNames.AddRange(ErrandTable.MarketBoardWords.Append(InGame.EObjName(ErrandTable.MarketBoardRow)).Where(n => n.Length > 0).Distinct());
        return BoardNames;
    }

    private static readonly ObjectKind[] UsableKinds = { ObjectKind.EventObj, ObjectKind.HousingEventObject };

    // ---------------------------------------------------------------------------------------------
    // Getting about: teleports, worlds, walking.

    /// <summary>
    /// To Limsa Lominsa's Hawkers' Alley, where the boards and bells are: nothing when you're there with
    /// one of <paramref name="near"/> in sight, or (null) at a city aetheryte a world visit leaves from.
    /// </summary>
    private List<Step> HubSteps(IReadOnlyCollection<string>? near) => new()
    {
        Step.Act("To a market city", () =>
        {
            var there = near == null
                ? InGame.AtAWorldVisitAetheryte
                : InGame.AtABoardCity && InGame.Me is { } me && InGame.Nearest(near, me, 150, UsableKinds) != null;
            if (!there && InGame.Territory != InGame.HubTerritory) queue.InsertNext(TeleportSteps(InGame.HubTerritory, InGame.HubName));
            return StepOutcome.Done;
        }),
    };

    private List<Step> TeleportSteps(uint territory, string where)
    {
        var aetheryte = InGame.AetheryteOf(territory);
        var firstTry = DateTime.MinValue;
        var lastTry = DateTime.MinValue;
        var asks = 0;
        return new List<Step>
        {
            new Step
            {
                Label = $"Teleport to {where} (Lifestream, aetheryte {aetheryte})",
                IsAction = true,
                Run = () =>
                {
                    if (InGame.Territory == territory) return StepOutcome.Done;
                    if (aetheryte == 0) return StepOutcome.Halt($"No aetheryte for {where} is known.");
                    return AskToGo(ref firstTry, ref lastTry, () =>
                    {
                        Doing = $"On the way to {where} · {HelperNames.Lifestream}";
                        if (!Travel.Teleport(aetheryte)) return false;
                        Say(HelperNames.Lifestream, $"Teleporting to {where}.");
                        return true;
                    }, $"Lifestream wouldn't teleport to {where} for 20 s. Close any open window and finish what you're doing, then Resume. (If it keeps happening, check that Lifestream is up to date.)");
                },
                Timeout = TimeSpan.FromSeconds(25),
            },
            new Step
            {
                Label = $"Arrive in {where}",
                Run = () =>
                {
                    if (InGame.Territory != territory && Again(ref lastTry, ref asks, () => Travel.Teleport(aetheryte)) is { } stop) return stop;
                    if (InGame.Territory != territory || !InGame.Settled || Travel.Busy) return StepOutcome.Waiting;
                    Arrived();
                    return StepOutcome.Done;
                },
                Timeout = TravelWait,
                TimeoutMessage = $"Didn't arrive in {where} within {TravelWait.TotalMinutes:0} minutes.",
            },
        };
    }

    /// <summary>To a ward of a residential district (Lifestream: the city's aetheryte, then its Residential District Aethernet, to ward 1).</summary>
    private List<Step> DistrictSteps(string district, string name)
    {
        var city = Residential.CityAetheryte(district);
        var firstTry = DateTime.MinValue;
        var lastTry = DateTime.MinValue;
        var asks = 0;
        var arrivedAt = DateTime.MinValue;
        bool There() => Residential.DistrictOf(InGame.TerritoryName(InGame.Territory)) == district;
        bool Ask() => Travel.GoToWard(InGame.CurrentWorldId(), city);
        return new List<Step>
        {
            new Step
            {
                Label = $"To {name} (Lifestream: the city's Residential District Aethernet, ward 1)",
                IsAction = true,
                Run = () =>
                {
                    if (There()) return StepOutcome.Done;
                    if (city == 0) return StepOutcome.Halt($"No way to {name} is known.");
                    return AskToGo(ref firstTry, ref lastTry, Ask, $"Lifestream wouldn't go to {name} for 20 s. Close any open window and finish what you're doing, then Resume. (If it keeps happening, check that Lifestream is up to date.)");
                },
                Timeout = TimeSpan.FromSeconds(25),
            },
            new Step
            {
                Label = $"Arrive in {name}",
                Run = () =>
                {
                    if (!There() && Again(ref lastTry, ref asks, Ask, 20) is { } stop) return stop;
                    if (!There() || !InGame.Settled)
                    {
                        arrivedAt = DateTime.MinValue;
                        return StepOutcome.Waiting;
                    }
                    // Lifestream walks on to the address's plot after the aethernet: stopped a moment after
                    // arriving, so the vendor is walked to instead.
                    if (arrivedAt == DateTime.MinValue) arrivedAt = DateTime.UtcNow;
                    if (DateTime.UtcNow - arrivedAt < TimeSpan.FromMilliseconds(1500)) return StepOutcome.Waiting;
                    if (Travel.Busy) Travel.Abort();
                    Arrived();
                    return StepOutcome.Done;
                },
                Timeout = TravelWait,
                TimeoutMessage = $"Didn't arrive in {name} within {TravelWait.TotalMinutes:0} minutes.",
            },
        };
    }

    private List<Step> WorldSteps(string world)
    {
        var lastTry = DateTime.MinValue;
        var asks = 0;
        return new List<Step>
        {
            Step.Act($"Go to {world} (Lifestream)", () =>
            {
                if (InGame.CurrentWorld() == world) return StepOutcome.Done;
                // Only a world on this data center: Lifestream's world change would cross to another data
                // center too, which a run never asks for (and one it can't say about isn't gone to).
                if (Travel.CanVisit(world) != true) return StepOutcome.Halt($"Lifestream doesn't say {world} is on your data center: not visited.");
                travelling = true;
                visited |= world != InGame.HomeWorld();
                lastTry = DateTime.UtcNow;
                Doing = $"Visiting {world} · {HelperNames.Lifestream}";
                Say(HelperNames.Lifestream, $"Visiting {world}.");
                return Travel.ChangeWorld(world) ? StepOutcome.Done : StepOutcome.Halt($"Lifestream wouldn't go to {world}.");
            }),
            new Step
            {
                Label = $"Arrive on {world}",
                Run = () =>
                {
                    if (InGame.CurrentWorld() != world && Again(ref lastTry, ref asks, () => Travel.CanVisit(world) == true && Travel.ChangeWorld(world), 25) is { } stop) return stop;
                    if (InGame.CurrentWorld() != world || !InGame.Settled || Travel.Busy) return StepOutcome.Waiting;
                    visited = world != InGame.HomeWorld();
                    Arrived();
                    return StepOutcome.Done;
                },
                Timeout = WorldWait,
                TimeoutMessage = $"Didn't arrive on {world} within {WorldWait.TotalMinutes:0} minutes.",
            },
        };
    }

    /// <summary>Travel is over: zone changes count as unexpected again.</summary>
    private void Arrived()
    {
        travelling = false;
        lastTerritory = InGame.Territory;
    }

    /// <summary>
    /// The first ask for a trip. Lifestream says no while it (or you) is still busy: asked again every 2 s,
    /// for 20 s, then <paramref name="refused"/>. Done once it's on the way.
    /// </summary>
    private StepOutcome AskToGo(ref DateTime firstTry, ref DateTime lastTry, Func<bool> ask, string refused)
    {
        var now = DateTime.UtcNow;
        if (firstTry == DateTime.MinValue) firstTry = now;
        if (InGame.Settled && !Travel.Busy && now - lastTry > TimeSpan.FromSeconds(2))
        {
            lastTry = now;
            travelling = true;
            if (ask()) return StepOutcome.Done;
            travelling = false;
        }
        return now - firstTry > TimeSpan.FromSeconds(20) ? StepOutcome.Halt(refused) : StepOutcome.Waiting;
    }

    /// <summary>
    /// Travel asked for that never started (settled, Lifestream idle and still not there
    /// <paramref name="afterSeconds"/> s after): asked again, twice, then stopped. Null: carry on waiting.
    /// </summary>
    private StepOutcome? Again(ref DateTime lastTry, ref int asks, Func<bool> ask, int afterSeconds = 12)
    {
        var now = DateTime.UtcNow;
        if (lastTry == DateTime.MinValue) lastTry = now;
        if (!InGame.Settled || Travel.Busy || InGame.Moving || now - lastTry < TimeSpan.FromSeconds(afterSeconds)) return null;
        if (asks >= 2) return StepOutcome.Halt("Lifestream didn't take you there (asked three times).");
        asks++;
        lastTry = now;
        travelling = true;
        Say(HelperNames.Lifestream, "Not on the way yet: asking again.");
        ask();
        return null;
    }

    /// <summary>
    /// Walks (<see cref="Nav"/>) to within <paramref name="within"/> yalms of a spot, found when the walk starts. When
    /// it can't get that close (an NPC behind a counter, a board behind a rail), stopping within
    /// <see cref="TalkFrom"/> yalms across (and 2.5 up or down) is close enough to talk to it or use it from.
    /// A walk that isn't moving is freed (<see cref="Unstuck"/>): steps aside, then, once (not <paramref name="afresh"/>),
    /// back to the zone's aetheryte. In a city the aethernet comes first when it saves a walk (<see cref="Aethernet"/>), unless the walk is <paramref name="optional"/>:
    /// one to the aethernet itself, which doesn't stop the run when it fails, nor teleports back. While MappingTheRealm
    /// takes you somewhere else, it waits, then walks on.
    /// </summary>
    private List<Step> WalkSteps(string what, Func<Vector3?> where, float within = Reach, bool afresh = false, bool optional = false)
    {
        var started = DateTime.MinValue;
        var tries = 0;
        Vector3? to = null;
        var mounting = false;
        var sprintTried = DateTime.MinValue;
        var gotDown = false;
        var downAt = DateTime.MinValue;
        var still = new StillWatch();
        DateTime? restartAt = null;
        // The way it's walking (a spot, and how near), taken again once unstuck; how often stuck, and where last.
        var goal = (To: Vector3.Zero, Range: 0f);
        var stuck = 0;
        var stuckAt = Vector3.Zero;
        (Vector3 To, DateTime Until)? aside = null;
        bool Go(Vector3 spot, float range)
        {
            goal = (spot, range);
            started = DateTime.UtcNow;
            still.Begin(started, InGame.Me ?? Vector3.Zero);
            return Nav.MoveCloseTo(spot, range);
        }
        void SayIt(string s) => Say(HelperNames.Ledger, s.Trim());
        // Just off a loading screen, what's around you may not be there yet: looked for a while before it's missed.
        Step InSight(Func<bool> look) => Step.Wait($"See {what}", () => !look() || where() != null, SightWait, StepStatus.Done);
        var rode = false;
        var elsewhere = false;
        // No way there: the run stops, or for an optional walk only the walk does.
        StepOutcome NoWay(string why)
        {
            if (!optional) return StepOutcome.Halt(why);
            SayIt(why);
            Nav.Stop();
            to = null;
            return StepOutcome.Done;
        }
        return new List<Step>
        {
            WaitFor($"{Nav.Name} has this zone's map", () => Nav.Ready, TimeSpan.FromSeconds(90),
                $"{Nav.Name}'s map of this zone wasn't ready in 90 s (is it on, and does it answer in the Plugins tab?)."),
            // (Asked meanwhile, or while it works out a way for another plugin, it would only say no.)
            WaitFor($"{Nav.Name} is free", () => !Nav.Elsewhere && !Nav.Pathfinding, ElsewhereWait,
                $"{Nav.Name} has been taking you somewhere else for {ElsewhereWait.TotalMinutes:0} minutes. Stop it (/mtr stop), then Resume."),
            InSight(() => true),
            new Step
            {
                Label = "The aethernet, if it's shorter",
                Run = () =>
                {
                    if (!optional && !noAethernet.Contains(InGame.Territory) && InGame.Me is { } me && where() is { } there
                        && Aethernet.Way(me, there, AethernetMap.StopsIn(InGame.Territory).Where(s => InGame.Attuned(s.Id)).ToArray()) is { } way)
                    {
                        rode = true;
                        queue.InsertNext(AethernetSteps(way.From, way.To, what, where, Vector3.Distance(me, there), way.Walk));
                    }
                    return StepOutcome.Done;
                },
            },
            // (Off the aethernet's loading screen, looked for again.)
            InSight(() => rode),
            new Step
            {
                Label = "Mount up, or sprint",
                IsAction = true,
                Run = () =>
                {
                    mounting = false;
                    gotDown = false;
                    to = where();
                    if (to == null) return StepOutcome.Done;
                    var d = InGame.DistanceTo(to.Value);
                    if (d <= within) return StepOutcome.Done;
                    mounting = Movement.SpeedUp(d, SayIt);
                    sprintTried = DateTime.UtcNow;
                    return StepOutcome.Done;
                },
            },
            new Step
            {
                Label = "On the mount",
                Timeout = TimeSpan.FromSeconds(5),
                OnTimeout = StepStatus.Done,
                Run = () => !mounting || (Movement.Mounted && InGame.Settled) ? StepOutcome.Done : StepOutcome.Waiting,
            },
            Step.Act($"Walk to {what} ({Nav.Name})", () =>
            {
                to = where();
                if (to == null) return StepOutcome.Halt($"Couldn't find {what} here. Near you: {InGame.NamesNear(40)}.");
                if (InGame.DistanceTo(to.Value) <= within) return StepOutcome.Done;
                // Up to within reach: the path ends there, in front of a counter rather than round it.
                if (!Go(to.Value, within * 0.8f)) return NoWay($"{Nav.Name} wouldn't walk to {what}.");
                tries = 1;
                Doing = $"Walking to {what} · {Nav.Name}";
                return StepOutcome.Done;
            }),
            new Step
            {
                Label = $"Arrive at {what}",
                Run = () =>
                {
                    if (to == null) return StepOutcome.Done;
                    var d = InGame.DistanceTo(to.Value);
                    if (Nav.Elsewhere)
                    {
                        if (!elsewhere) SayIt($"{Nav.Name} is taking you somewhere else: walking on to {what} after that.");
                        elsewhere = true;
                        aside = null;
                        goal = (to.Value, within * 0.8f);
                        restartAt = DateTime.UtcNow + TimeSpan.FromMilliseconds(300);
                        return StepOutcome.Waiting;
                    }
                    elsewhere = false;
                    if (d <= within)
                    {
                        Nav.Stop();
                        return StepOutcome.Done;
                    }
                    if (!Movement.Mounted && d > 15 && DateTime.UtcNow - sprintTried > TimeSpan.FromSeconds(3))
                    {
                        sprintTried = DateTime.UtcNow;
                        Movement.TrySprint(SayIt);
                    }
                    var now = DateTime.UtcNow;
                    if (aside is { } side)
                    {
                        if (now < side.Until && InGame.DistanceTo(side.To) > 0.8f) return StepOutcome.Waiting;
                        Nav.Stop();
                        aside = null;
                        restartAt = now + TimeSpan.FromMilliseconds(300);
                        return StepOutcome.Waiting;
                    }
                    if (restartAt is { } again)
                    {
                        // (And the zone's map ready again, should the stop have had it reloaded.)
                        if (now < again || !Nav.Ready) return StepOutcome.Waiting;
                        restartAt = null;
                        return Go(goal.To, goal.Range) ? StepOutcome.Waiting : NoWay($"{Nav.Name} wouldn't walk to {what}.");
                    }
                    var me = InGame.Me;
                    still.Look(now, me, Nav.Walking);
                    // Already near enough to use it from, and not moving for 2 s: pressed against it (a board's
                    // edge), as close as the floor goes.
                    if (still.Still > TimeSpan.FromSeconds(2) && me is { } near && CloseEnough(near, to.Value, TalkFrom))
                    {
                        SayIt($"{Nav.Name} can't get closer to {what} than {d:0.0} yalms: close enough from here.");
                        Nav.Stop();
                        return StepOutcome.Done;
                    }
                    // Walking (a path found, not still being worked out) but not moved half a yalm in 6 s, or given up
                    // by MappingTheRealm meanwhile (caught on a wall or a rail, or held by something): stopped, freed,
                    // and asked again a moment later.
                    // Moved, not closer: a detour round a building gets no closer for a while.
                    if (me is { } spot && still.Stuck(StuckAfter, !Nav.Busy) && !CloseEnough(spot, to.Value, TalkFrom))
                    {
                        stuck = Vector3.Distance(spot, stuckAt) > Unstuck.SamePlace ? 1 : stuck + 1;
                        stuckAt = spot;
                        var ahead = Nav.Ahead;
                        var held = Nav.Held;
                        var next = ahead.Count > 0 ? $" The path goes on to {ahead[0].X:0.0}, {ahead[0].Y:0.0}, {ahead[0].Z:0.0}." : string.Empty;
                        SayIt($"Not moving toward {what} for {still.Still.TotalSeconds:0} s ({d:0} yalms away). {InGame.Doing()}{next}{(held ? " Another plugin is holding it still." : string.Empty)}");
                        Nav.Stop();
                        if (held) Nav.LetGo();
                        var aetheryte = InGame.AetheryteOf(InGame.Territory);
                        switch (Unstuck.Next(stuck, !optional && !afresh && aetheryte != 0 && InGame.Attuned(aetheryte)))
                        {
                            case UnstuckMove.GiveUp:
                                return NoWay($"Stuck on the way to {what}, {d:0} yalms away: {Nav.Name} has a way there, but you're not moving.{(optional ? string.Empty : " Close any open window, take a few steps yourself, then Resume.")}");
                            case UnstuckMove.Teleport:
                                SayIt("Still stuck: starting the walk again from the aetheryte.");
                                queue.InsertNext(BackToAetheryteSteps(aetheryte).Concat(WalkSteps(what, where, within, true)));
                                return StepOutcome.Done;
                            default:
                                Movement.TryJump(SayIt);
                                var beside = Unstuck.Spot(spot, to.Value, stuck);
                                beside = Nav.NearestReachable(beside, 2.5f, 2.5f) ?? beside;
                                SayIt("Jumping and stepping aside, then walking on.");
                                Nav.MoveCloseTo(beside, 0.5f);
                                aside = (beside, now + TimeSpan.FromSeconds(3));
                                return StepOutcome.Waiting;
                        }
                    }
                    if (Nav.Busy || now - started < TimeSpan.FromSeconds(2)) return StepOutcome.Waiting;
                    // Stopped short, but near enough to talk to it from (an NPC behind a counter, whose own spot the
                    // floor doesn't reach: it was walked at twice, then the run stopped).
                    if (InGame.Me is { } here && CloseEnough(here, to.Value, TalkFrom))
                    {
                        SayIt($"{Nav.Name} can't get closer to {what} than {d:0.0} yalms (behind a counter?): close enough from here.");
                        Nav.Stop();
                        return StepOutcome.Done;
                    }
                    // Stopped short: once more, to the nearest floor it can reach by it (the front of a counter),
                    // then it's no way through.
                    if (tries >= 2)
                    {
                        return NoWay($"{Nav.Name} couldn't find a way to {what} (it stopped {d:0} yalms away).");
                    }
                    tries++;
                    if (Nav.NearestReachable(to.Value, TalkFrom, 2.5f) is { } front && CloseEnough(front, to.Value, TalkFrom))
                    {
                        SayIt($"Stopped {d:0} yalms from {what}: walking to the nearest floor that reaches it, {Vector3.Distance(front, to.Value):0.0} yalms from it.");
                        return Go(front, 0.5f) ? StepOutcome.Waiting : NoWay($"{Nav.Name} wouldn't walk to {what}.");
                    }
                    return Go(to.Value, within * 0.8f) ? StepOutcome.Waiting : NoWay($"{Nav.Name} wouldn't walk to {what}.");
                },
                Timeout = WalkWait,
                OnTimeout = optional ? StepStatus.Done : StepStatus.Stop,
                TimeoutMessage = $"Didn't get to {what} within {WalkWait.TotalMinutes:0} minutes.",
            },
            // Off the mount before using something, and landed: the game uses nothing while the dismount's jump lasts.
            new Step
            {
                Label = "Get down from the mount",
                Timeout = TimeSpan.FromSeconds(5),
                OnTimeout = StepStatus.Done,
                Run = () =>
                {
                    if (Movement.Mounted)
                    {
                        if (!gotDown && Movement.GetDown(SayIt))
                        {
                            gotDown = true;
                            downAt = DateTime.UtcNow;
                        }
                        return StepOutcome.Waiting;
                    }
                    if (!gotDown) return Movement.Landed ? StepOutcome.Done : StepOutcome.Waiting;
                    return Movement.Landed && DateTime.UtcNow - downAt > TimeSpan.FromMilliseconds(900) ? StepOutcome.Done : StepOutcome.Waiting;
                },
            },
        };
    }

    /// <summary>Zones whose aethernet didn't take you in this step: walked from then on.</summary>
    private readonly HashSet<uint> noAethernet = new();

    /// <summary>
    /// By a city's aethernet (Lifestream) from the stop near you to the one near where you're going. When it doesn't happen,
    /// nothing's lost: the walk goes on from where you are.
    /// </summary>
    private List<Step> AethernetSteps(AethernetStop from, AethernetStop to, string what, Func<Vector3?> where, float walk, float left)
    {
        var reached = false;
        var asked = false;
        var went = false;
        var arrived = false;
        var trip = new TripWatch();
        var steps = new List<Step>();
        // Lifestream walks up to the city's aetheryte itself from within 30 yalms; a shard is walked to.
        if (Movement.Mounted || InGame.DistanceTo(from.At) > (from.Main ? 25f : 4f))
            steps.AddRange(WalkSteps($"the aethernet at {from.Name}", () => from.At, from.Main ? 10f : 4f, optional: true));
        steps.Add(new Step
        {
            Label = $"By aethernet to {to.Name} (Lifestream, aetheryte {to.Id})",
            IsAction = true,
            Timeout = TimeSpan.FromSeconds(10),
            OnTimeout = StepStatus.Done,
            Run = () =>
            {
                if (Nav.Busy) Nav.Stop();
                reached = InGame.DistanceTo(from.At) <= (from.Main ? 30f : 8f);
                if (!reached) return StepOutcome.Done;
                if (!InGame.Settled || Travel.Busy || !FreeToUse()) return StepOutcome.Waiting;
                if (!Travel.Aethernet(to.Id)) return StepOutcome.Done;
                travelling = true;
                asked = true;
                Doing = $"On the way to {what} · {HelperNames.Lifestream}";
                Say(HelperNames.Lifestream, $"Taking the aethernet to {to.Name}: {left:0} yalms to walk to {what} instead of {walk:0}.");
                return StepOutcome.Done;
            },
        });
        steps.Add(new Step
        {
            Label = $"Arrive at {to.Name}",
            Timeout = TimeSpan.FromSeconds(30),
            OnTimeout = StepStatus.Done,
            Run = () =>
            {
                if (!asked) return StepOutcome.Done;
                went |= InGame.Loading;
                // Lifestream is done once it has clicked the stop, a moment before the loading screen: it gave up only
                // when it's been idle for a while and you're still here.
                var gaveUp = trip.GaveUp(!InGame.Settled || Travel.Busy, DateTime.UtcNow);
                if (!InGame.Settled || Travel.Busy) return StepOutcome.Waiting;
                arrived = went || InGame.DistanceTo(to.At) <= 30;
                return arrived || gaveUp ? StepOutcome.Done : StepOutcome.Waiting;
            },
        });
        steps.Add(new Step
        {
            Label = "Off the aethernet",
            Timeout = TravelWait,
            TimeoutMessage = $"The aethernet's loading screen didn't end within {TravelWait.TotalMinutes:0} minutes.",
            Run = () =>
            {
                if (!reached)
                {
                    Say(HelperNames.Ledger, $"Couldn't get to the aethernet: walking to {what}.");
                    return StepOutcome.Done;
                }
                if (Travel.Busy) Travel.Abort();
                // Still loading: not over yet (a zone change after it would count as unexpected).
                went |= asked && InGame.Loading;
                if (asked && !InGame.Settled) return StepOutcome.Waiting;
                if (asked) Arrived();
                if (arrived || went) return StepOutcome.Done;
                foreach (var window in new[] { "TelepotTown", ErrandTable.SelectString }) GameUi.Close(window);
                noAethernet.Add(InGame.Territory);
                Say(HelperNames.Lifestream, $"The aethernet didn't take you to {to.Name}: walking.");
                return StepOutcome.Done;
            },
        });
        // What's walked to may take a moment to appear after the loading screen.
        steps.Add(Step.Wait($"{what} in sight", () => where() != null, TimeSpan.FromSeconds(8), StepStatus.Done));
        return steps;
    }

    /// <summary>To the aetheryte of the zone you're already in (a walk stuck on its way). When it doesn't happen, the walk goes on from where you are.</summary>
    private List<Step> BackToAetheryteSteps(uint aetheryte)
    {
        var firstTry = DateTime.MinValue;
        var lastTry = DateTime.MinValue;
        var went = false;
        return new List<Step>
        {
            new Step
            {
                Label = $"Teleport back to the aetheryte (Lifestream, aetheryte {aetheryte})",
                IsAction = true,
                Run = () => AskToGo(ref firstTry, ref lastTry, () => Travel.Teleport(aetheryte),
                    "Stuck on the way, and Lifestream wouldn't teleport back to the aetheryte for 20 s. Close any open window, take a few steps yourself, then Resume."),
                Timeout = TimeSpan.FromSeconds(25),
            },
            new Step
            {
                Label = "Arrive at the aetheryte",
                Timeout = TimeSpan.FromSeconds(30),
                OnTimeout = StepStatus.Done,
                Run = () =>
                {
                    went |= InGame.Loading;
                    return went && InGame.Settled && !Travel.Busy ? StepOutcome.Done : StepOutcome.Waiting;
                },
            },
            new Step
            {
                Label = "Travel over",
                Timeout = TravelWait,
                TimeoutMessage = $"The teleport back to the aetheryte didn't end within {TravelWait.TotalMinutes:0} minutes.",
                Run = () =>
                {
                    if (!InGame.Settled) return StepOutcome.Waiting;
                    Arrived();
                    return StepOutcome.Done;
                },
            },
        };
    }

    /// <summary>You're free to use something: landed, and the game not busy with a bell, an event or a menu still closing.</summary>
    private static bool FreeToUse() => Movement.Landed && NotBusy();

    /// <summary>The game isn't busy with a bell, an event or a menu still closing: it takes a gear change then.</summary>
    private static bool NotBusy()
    {
        var c = Services.Condition;
        return !c[ConditionFlag.OccupiedSummoningBell] && !c[ConditionFlag.OccupiedInEvent]
               && !c[ConditionFlag.OccupiedInQuestEvent] && !c[ConditionFlag.Occupied] && !c[ConditionFlag.Occupied30]
               && !c[ConditionFlag.Occupied33] && !c[ConditionFlag.Occupied38] && !c[ConditionFlag.Occupied39] && !c[ConditionFlag.Casting];
    }

    /// <summary>
    /// Uses something (a bell, a board) once you're free to, and waits for its window; used again every 2.5 s it hasn't
    /// opened, four times at most. <paramref name="elsewhere"/>: after two uses that opened nothing (the game may say
    /// "Unable to execute action from this location."), the steps to try from somewhere else instead, or null for none.
    /// </summary>
    private Step UseUntil(string what, Func<IGameObject?> find, string window, Func<bool> opened, Func<IGameObject, List<Step>?>? elsewhere = null)
    {
        var uses = 0;
        var usedAt = DateTime.MinValue;
        IGameObject? used = null;
        return new Step
        {
            Label = $"Use {what} ({window} opens)",
            IsAction = true,
            Timeout = TimeSpan.FromSeconds(20),
            TimeoutMessage = $"{window} didn't open.",
            Run = () =>
            {
                if (opened()) return StepOutcome.Done;
                if (uses > 0 && DateTime.UtcNow - usedAt < TimeSpan.FromSeconds(2.5)) return StepOutcome.Waiting;
                if (!FreeToUse()) return StepOutcome.Waiting;
                if (uses >= 2 && elsewhere != null && used != null)
                {
                    var from = used;
                    var more = elsewhere(from);
                    elsewhere = null;
                    if (more is { Count: > 0 })
                    {
                        queue.InsertNext(more);
                        return StepOutcome.Done;
                    }
                }
                if (uses >= 4) return StepOutcome.Halt($"{window} didn't open (used {what} {uses} times).");
                if (find() is not { } o) return StepOutcome.Halt($"Couldn't find {what} within reach. Near you: {InGame.NamesNear(15)}.");
                if (InGame.TargetFirst(o)) return StepOutcome.Waiting;
                uses++;
                used = o;
                usedAt = DateTime.UtcNow;
                InGame.Interact(o);
                return StepOutcome.Waiting;
            },
        };
    }

    /// <summary>Talks to (or uses) the object <paramref name="find"/> finds, near you.</summary>
    private static Step Use(string what, Func<IGameObject?> find) => new()
    {
        Label = $"Use {what}",
        IsAction = true,
        Run = () =>
        {
            var o = find();
            if (o == null) return StepOutcome.Halt($"Couldn't find {what} within reach. Near you: {InGame.NamesNear(15)}.");
            if (InGame.TargetFirst(o)) return StepOutcome.Waiting;
            return InGame.Interact(o) ? StepOutcome.Done : StepOutcome.Halt($"Couldn't use {what}.");
        },
    };

    private static Step WaitFor(string label, Func<bool> until, TimeSpan timeout, string message) => new()
    {
        Label = label,
        Run = () => until() ? StepOutcome.Done : StepOutcome.Waiting,
        Timeout = timeout,
        TimeoutMessage = message,
    };

    /// <summary>Waits for you to do something (only if it isn't done already); the run says it's waiting for you.</summary>
    private static Step You(string what, Func<bool> done, TimeSpan? timeout = null) => new()
    {
        Label = $"You: {what}",
        Run = () => done() ? StepOutcome.Done : StepOutcome.Waiting,
        Timeout = timeout ?? YouWait,
        TimeoutMessage = $"Waited {(timeout ?? YouWait).TotalMinutes:0} minutes for you to {what[..1].ToLowerInvariant()}{what[1..]}.",
    };

    /// <summary>Clicks through an NPC's (or a retainer's) words until <paramref name="done"/>, a click every half second; if they don't move on, you're asked to.</summary>
    private Step ClickThrough(string who, Func<bool> done)
    {
        var clicks = 0;
        var next = DateTime.MinValue;
        DateTime? began = null;
        return new Step
        {
            Label = $"Click through what {who} says ({ErrandTable.TalkNext.Describe()})",
            Run = () =>
            {
                if (done()) return StepOutcome.Done;
                var now = DateTime.UtcNow;
                began ??= now;
                if (clicks >= 15 || now - began.Value > TimeSpan.FromSeconds(15))
                {
                    queue.InsertNext(new[] { You($"Click through what {who} says", done, TimeSpan.FromMinutes(1)) });
                    return StepOutcome.Done;
                }
                if (!GameUi.IsOpen(ErrandTable.Talk) || now < next) return StepOutcome.Waiting;
                clicks++;
                next = now + TimeSpan.FromMilliseconds(500);
                GameUi.Fire(ErrandTable.TalkNext);
                return StepOutcome.Waiting;
            },
            Timeout = TimeSpan.FromMinutes(2),
            TimeoutMessage = $"{who}'s words didn't end.",
        };
    }

    /// <summary>Answers the game's yes (a purchase checked before), only while it's still that question.</summary>
    private static Step Yes(string question) => new()
    {
        Label = $"Answer yes to \"{question}\"",
        IsAction = true,
        Run = () =>
        {
            // A moment has gone by since it was checked (the gap between clicks): the window may be another's now.
            if (GameUi.YesNoText() != question)
            {
                GameUi.Close(UiTable.YesNo);
                return StepOutcome.Halt("The question changed before it was answered: said no.");
            }
            return GameUi.Fire(UiTable.YesNoYes) ? StepOutcome.Done : StepOutcome.Halt("The yes/no closed.");
        },
    };

    /// <summary>When the last question about gear you can't equip was answered: its window may take a moment to go.</summary>
    private DateTime cantEquipAnswered = DateTime.MinValue;

    /// <summary>
    /// The game asks whether to buy gear you can't equip (as the job you're on, say). It doesn't name the item or its price: it's
    /// only answered about a purchase of the plugin's own, chosen and checked before.
    /// </summary>
    private bool AsksCantEquip() =>
        DateTime.UtcNow - cantEquipAnswered > TimeSpan.FromSeconds(0.6) && MarketRule.Asks(GameUi.YesNoText(), InGame.CantEquipQuestions);

    /// <summary>Ticks that question's box and says yes to it.</summary>
    private Step BuyUnequippable(string name)
    {
        var ticked = DateTime.MinValue;
        return new Step
        {
            Label = $"Buy {name} though you can't equip it now",
            IsAction = true,
            Timeout = TimeSpan.FromSeconds(6),
            TimeoutMessage = $"The game asked whether to buy {name} though you can't equip it, and its box couldn't be ticked: said no. Buy it yourself and Resume, or Skip.",
            Run = () =>
            {
                // (Answered by you meanwhile.)
                if (!AsksCantEquip()) return StepOutcome.Done;
                var tick = DateTime.UtcNow - ticked > TimeSpan.FromSeconds(1.5);
                if (tick) ticked = DateTime.UtcNow;
                if (!GameUi.YesReady(tick)) return StepOutcome.Waiting;
                if (!GameUi.Fire(UiTable.YesNoYes)) return StepOutcome.Halt("The yes/no closed.");
                cantEquipAnswered = DateTime.UtcNow;
                // (It's from now that the item may take a moment to come.)
                if (purchase is { } p) purchase = p with { At = cantEquipAnswered };
                Say(HelperNames.Ledger, $"You can't equip {name} now: buying it all the same, as planned.");
                return StepOutcome.Done;
            },
        };
    }

    /// <summary>The part has nothing left to do: its remaining steps are passed.</summary>
    private StepOutcome Finished()
    {
        queue.FinishAfterThis();
        return StepOutcome.Done;
    }
}
