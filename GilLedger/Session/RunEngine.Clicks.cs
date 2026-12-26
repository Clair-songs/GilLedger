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
/// Lifestream's teleports, aethernet and world visits, vnavmesh's walking.
/// </summary>
public sealed partial class RunEngine
{
    private readonly record struct Part(string Title, Func<List<Step>> Steps, string Who);

    private readonly List<Part> segments = new();
    private int segment = -1;

    /// <summary>While a click not yet seen working is held: true once you've done it by hand (the item moved), so the run carries on.</summary>
    private Func<bool>? guessByHand;

    private void Add(string title, Func<List<Step>> steps, string who = HelperNames.Ledger) => segments.Add(new Part(title, steps, who));

    private void BeginClicks(RunStep step)
    {
        segments.Clear();
        segment = -1;
        if (!Nav.Installed || !Travel.Installed)
        {
            StepProblem(Nav.Installed ? HelperCheck.StepProblem(HelperNames.Lifestream, Travel.State) : HelperCheck.StepProblem(HelperNames.Vnavmesh, Nav.State));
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
        var words = string.Join(", ", short_.Select(l => $"{StepMath.Missing(step.Kind, l, Have(l))} × {InGame.ItemName(l.Item)}"));
        var also = alsoTried.Count + alsoVendors.Count > 0 ? $" Also tried: {string.Join("; ", alsoVendors.Concat(alsoTried))}." : string.Empty;
        StepProblem(step.Kind switch
        {
            RunStepKind.Market when Consumables.Adds(step) => $"Not bought: {words} (none listed in the quality Artisan uses). Buy them yourself and Resume, or Skip.",
            RunStepKind.Market => $"Not bought: {words} ({(AnyPrice ? "none listed, or your gil or market ceiling ran out" : "none listed at or under the run's price, or the gil agreed ran out")}). Buy them yourself and Resume, or Skip.{also}",
            RunStepKind.Vendor => $"Not bought: {words}{(short_.Any(l => l.Currency != 0) ? " (too few scrips or tomestones, or a quest or aetheryte for the vendor is missing)" : string.Empty)}. Buy them yourself and Resume, or Skip.",
            RunStepKind.Withdraw => $"Not taken: {words}. Take them yourself and Resume, or Skip.",
            _ => $"Still in your bags: {words}. Entrust them yourself and Resume, or Skip.",
        });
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
    /// Walks (vnavmesh) to within <paramref name="within"/> yalms of a spot, found when the walk starts. When
    /// vnavmesh can't get that close (an NPC behind a counter, a board behind a rail), stopping within
    /// <see cref="TalkFrom"/> yalms across (and 2.5 up or down) is close enough to talk to it or use it from.
    /// </summary>
    private List<Step> WalkSteps(string what, Func<Vector3?> where, float within = Reach)
    {
        var started = DateTime.MinValue;
        var tries = 0;
        Vector3? to = null;
        var mounting = false;
        var sprintTried = DateTime.MinValue;
        var gotDown = false;
        var downAt = DateTime.MinValue;
        var movedFrom = Vector3.Zero;
        var movedAt = DateTime.MinValue;
        DateTime? restartAt = null;
        void SayIt(string s) => Say(HelperNames.Ledger, s.Trim());
        return new List<Step>
        {
            WaitFor("vnavmesh has this zone's map", () => Nav.Ready, TimeSpan.FromSeconds(90),
                "vnavmesh's map of this zone wasn't ready in 90 s (is vnavmesh installed and on?)."),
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
            Step.Act($"Walk to {what} (vnavmesh)", () =>
            {
                to = where();
                if (to == null) return StepOutcome.Halt($"Couldn't find {what} here. Near you: {InGame.NamesNear(40)}.");
                if (InGame.DistanceTo(to.Value) <= within) return StepOutcome.Done;
                // Up to within reach: the path ends there, in front of a counter rather than round it.
                if (!Nav.MoveCloseTo(to.Value, within * 0.8f)) return StepOutcome.Halt($"vnavmesh wouldn't walk to {what}.");
                started = DateTime.UtcNow;
                movedAt = started;
                movedFrom = InGame.Me ?? Vector3.Zero;
                tries = 1;
                Doing = $"Walking to {what} · {HelperNames.Vnavmesh}";
                return StepOutcome.Done;
            }),
            new Step
            {
                Label = $"Arrive at {what}",
                Run = () =>
                {
                    if (to == null) return StepOutcome.Done;
                    var d = InGame.DistanceTo(to.Value);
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
                    // Walking (a path found, not still being worked out) but not moved half a yalm in 12 s
                    // (caught on a wall or a rail): stopped, and asked again a moment later, as stopping short is.
                    // Moved, not closer: a detour round a building gets no closer for a while.
                    var now = DateTime.UtcNow;
                    if (restartAt is { } again)
                    {
                        // (And the zone's map ready again, should the stop have had vnavmesh reload it.)
                        if (now < again || !Nav.Ready) return StepOutcome.Waiting;
                        restartAt = null;
                    }
                    else
                    {
                        var me = InGame.Me;
                        if (!Nav.Walking || me is not { } pos || Vector3.Distance(pos, movedFrom) > 0.5f)
                        {
                            movedFrom = me ?? movedFrom;
                            movedAt = now;
                        }
                        // Already near enough to use it from, and not moving for 2 s: pressed against it (a board's
                        // edge), as close as the floor goes.
                        if (Nav.Walking && now - movedAt > TimeSpan.FromSeconds(2) && me is { } still && CloseEnough(still, to.Value, TalkFrom))
                        {
                            SayIt($"vnavmesh can't get closer to {what} than {d:0.0} yalms: close enough from here.");
                            Nav.Stop();
                            return StepOutcome.Done;
                        }
                        if (Nav.Walking && now - movedAt > TimeSpan.FromSeconds(12))
                        {
                            SayIt($"Not moving toward {what} for 12 s ({d:0} yalms away): walking there again.");
                            Nav.Stop();
                            restartAt = now + TimeSpan.FromMilliseconds(300);
                            return StepOutcome.Waiting;
                        }
                        if (Nav.Busy || now - started < TimeSpan.FromSeconds(2)) return StepOutcome.Waiting;
                    }
                    // Stopped short, but near enough to talk to it from (an NPC behind a counter, whose own spot the
                    // floor doesn't reach: it was walked at twice, then the run stopped).
                    if (InGame.Me is { } here && CloseEnough(here, to.Value, TalkFrom))
                    {
                        SayIt($"vnavmesh can't get closer to {what} than {d:0.0} yalms (behind a counter?): close enough from here.");
                        Nav.Stop();
                        return StepOutcome.Done;
                    }
                    // Stopped short: once more, to the nearest floor it can reach by it (the front of a counter),
                    // then it's no way through.
                    if (tries >= 2)
                    {
                        return StepOutcome.Halt($"vnavmesh couldn't find a way to {what} (it stopped {d:0} yalms away).");
                    }
                    tries++;
                    started = now;
                    movedAt = now;
                    if (Nav.NearestReachable(to.Value, TalkFrom, 2.5f) is { } front && CloseEnough(front, to.Value, TalkFrom))
                    {
                        SayIt($"Stopped {d:0} yalms from {what}: walking to the nearest floor that reaches it, {Vector3.Distance(front, to.Value):0.0} yalms from it.");
                        return Nav.MoveCloseTo(front, 0.5f) ? StepOutcome.Waiting : StepOutcome.Halt($"vnavmesh wouldn't walk to {what}.");
                    }
                    return Nav.MoveCloseTo(to.Value, within * 0.8f) ? StepOutcome.Waiting : StepOutcome.Halt($"vnavmesh wouldn't walk to {what}.");
                },
                Timeout = WalkWait,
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
    /// "Unable to execute action from this position"), the steps to try from somewhere else instead, or null for none.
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

    /// <summary>The part has nothing left to do: its remaining steps are passed.</summary>
    private StepOutcome Finished()
    {
        queue.FinishAfterThis();
        return StepOutcome.Done;
    }
}
