using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.Text.SeStringHandling;
using GilLedger.Automation;
using GilLedger.Core;
using GilLedger.Game;
using GilLedger.Ipc;

namespace GilLedger.Session;

/// <summary>
/// Carries a run out, step by step, on the framework thread (one <see cref="Tick"/> a frame), the way
/// Decorium's plugin's errand runner does: one helper driving at a time (Artisan crafts,
/// GatherBuddy Reborn gathers, and the plugin's own clicks take from retainers, buy and entrust, with
/// Lifestream and MappingTheRealm to get about), every wait with a timeout, every action logged.
///
/// What a step has done is read from your bags (each line says how many must be there once it's done),
/// so a step paused or stopped halfway starts again from where your bags are. Anything it didn't expect
/// pauses the run and says why: combat, a duty or a duty pop, a cutscene, logging out, a zone change no
/// travel asked for, a tell (if you like), full bags, too little gil, a price above the line's, the gil
/// agreed for the run, a window that doesn't open, a helper that stops answering. Resume starts the step
/// again; Skip goes on to the next; Stop ends the run and lets go of everything it started.
/// </summary>
public sealed partial class RunEngine : IDisposable
{
    private static readonly TimeSpan WindowWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan YouWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan WalkWait = TimeSpan.FromMinutes(3);

    /// <summary>How long MappingTheRealm may be taking you somewhere else before a walk of the run's.</summary>
    private static readonly TimeSpan ElsewhereWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TravelWait = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan WorldWait = TimeSpan.FromMinutes(5);

    /// <summary>How close is close enough to use something; how near an NPC before talking to them.</summary>
    private const float Reach = 3f;

    /// <summary>A walk under way that hasn't moved half a yalm in this long is stuck.</summary>
    private static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(6);

    private const float NpcReach = 2f;

    /// <summary>
    /// How near is near enough to talk to someone or use something when the walk can't get closer (an NPC
    /// behind a counter): yalms across, center to center (as Decorium's plugin 1.0.4).
    /// </summary>
    private const float TalkFrom = 4.5f;

    /// <summary>Within <paramref name="across"/> yalms across and 2.5 up or down.</summary>
    private static bool CloseEnough(Vector3 a, Vector3 b, float across) =>
        Vector2.Distance(new Vector2(a.X, a.Z), new Vector2(b.X, b.Z)) <= across && MathF.Abs(a.Y - b.Y) <= 2.5f;

    /// <summary>How long what's walked to may take to appear after a loading screen.</summary>
    private static readonly TimeSpan SightWait = TimeSpan.FromSeconds(10);

    /// <summary>A gil shop sells at most this many in one purchase.</summary>
    private const int MaxPerPurchase = 99;

    /// <summary>A click not yet seen working: held for you until you trust the new clicks.</summary>
    private const string Guess = "guess";

    /// <summary>A step's <see cref="Step.Key"/> that's always yours to let go, new clicks trusted or not; its label says why.</summary>
    private const string Ask = "ask";

    private readonly Configuration config;
    private readonly Vendors vendors;
    private readonly RunStore runs;
    private readonly StepQueue queue = new(() => DateTime.UtcNow);
    private readonly RunLog log = new();

    public RunEngine(Configuration config, Vendors vendors, RunStore runs)
    {
        this.config = config;
        this.vendors = vendors;
        this.runs = runs;
        queue.StepsPerTick = 4;
        queue.ActionGap = TimeSpan.FromMilliseconds(300);
        queue.Trace += (step, what) =>
        {
            // Why the steps ended (stopped, a step that failed or timed out), and the step it was on.
            if (what != "start" && what != "done")
                Say(HelperNames.Ledger, step.Label == "end" ? what : $"{what} (at: {step.Label})");
        };
        queue.Timed += (step, took) =>
        {
            if (step.IsAction) Services.Log.Debug($"Gil Ledger: → {step.Label} ({took.TotalMilliseconds:0} ms)");
        };
        Services.Toasts.ErrorToast += OnRefusal;
    }

    /// <summary>The last thing the game refused, in its own words ("Unable to execute action from this location."), and when.</summary>
    private (string Words, DateTime At) refusal = (string.Empty, DateTime.MinValue);

    private void OnRefusal(ref SeString message, ref bool isHandled) => refusal = (message.TextValue.Trim(), DateTime.UtcNow);

    public Artisan Artisan { get; } = new();
    public GatherBuddy GatherBuddy { get; } = new();
    public Navigator Nav { get; } = new();
    public Lifestream Travel { get; } = new();
    public AutoRetainer AutoRetainer { get; } = new();

    // ---------------------------------------------------------------------------------------------
    // What the window and the site see.

    public RunFile? File { get; private set; }

    public RunStatus Status { get; private set; } = RunStatus.Accepted;

    public int StepIndex { get; private set; }

    private StepState[] states = Array.Empty<StepState>();
    private string?[] notes = Array.Empty<string?>();

    /// <summary>Gil spent so far, vendors and the market together (and, for a run picked up again, what it had spent before).</summary>
    public long Spent => VendorSpent + MarketSpent;

    public long VendorSpent { get; private set; }

    public long MarketSpent { get; private set; }

    public DateTime? StartedAt { get; private set; }

    /// <summary>When it was done, stopped or failed (null while it's in hand).</summary>
    public DateTime? EndedAt { get; private set; }

    public string? Message { get; private set; }

    public string? Doing { get; private set; }

    public bool HeldForYou { get; private set; }

    public string? CopyText { get; private set; }

    public IReadOnlyList<ProgressLog> Log => log.Lines;

    /// <summary>A run is in hand and not finished.</summary>
    public bool Active => File != null && !RunWords.Finished(Status);

    /// <summary>The run that ended here let go (it was deleted): Home shows none until the next one. Never one still in hand.</summary>
    public bool Forget(Guid id)
    {
        if (File is not { } file || file.Guid != id || Active) return false;
        File = null;
        Touch(true);
        return true;
    }

    /// <summary>The key of the character you're playing (the site's id for it), or null when not known; set by the session.</summary>
    public Func<string?> CharacterKey { get; set; } = () => null;

    /// <summary>The runs this plugin has had in hand since it loaded: never offered or started again.</summary>
    public IReadOnlyCollection<Guid> Taken => taken;

    private readonly HashSet<Guid> taken = new();

    /// <summary>The character (content id) the run is being carried out by: another one logged in pauses it.</summary>
    private ulong runBy;

    /// <summary>The key of the character carrying the run out (the site's <c>p_key</c>, its <c>taken_key</c>), or null when not known.</summary>
    public string? RunKey { get; private set; }

    /// <summary>What each line bought for has spent in gil this run (its budget holds across pauses, resumes and the plugin reloading).</summary>
    private readonly Dictionary<RunLine, long> lineSpent = new(ReferenceEqualityComparer.Instance);

    /// <summary>What's kept of the run in hand for after a reload (<see cref="Keep"/>).</summary>
    private RunRecord kept = new();

    /// <summary>The ids of the steps the run came with: any other was added here.</summary>
    private HashSet<string> ownSteps = new();

    /// <summary>A purchase answered yes to and not seen to come yet: a run that pauses meanwhile still counts it.</summary>
    private Purchase? purchase;

    private readonly record struct Purchase(RunLine Line, bool Market, long Cost, int BagsBefore, long GilBefore, DateTime At)
    {
        /// <summary>Paid in scrips or tomestones (0: in gil): which, how many you had, and what it costs.</summary>
        public uint Coin { get; init; }
        public long CoinBefore { get; init; }
        public long CoinCost { get; init; }
    }

    /// <summary>
    /// How long a purchase answered yes to may take to show (its item, or its gil gone) before it's let go: no other is
    /// bought meanwhile. Longer than a listing's own wait (<see cref="ListingComeWait"/>), so one that comes late on a
    /// slow server is still counted.
    /// </summary>
    private static readonly TimeSpan PurchaseWait = TimeSpan.FromSeconds(20);

    /// <summary>How long a market listing answered yes to is waited for before the next one is tried (from the Yes).</summary>
    private static readonly TimeSpan ListingComeWait = TimeSpan.FromSeconds(10);

    /// <summary>The run has been to another world's market and isn't known to be home again.</summary>
    private bool visited;

    /// <summary>A site command not obeyed (Settings), said in the progress for a while.</summary>
    private (string Text, DateTime Until)? siteNote;

    /// <summary>A run came to its end (done, stopped or failed): its last progress, for the site.</summary>
    public event Action<RunFile, RunProgress>? Ended;

    /// <summary>Goes up whenever anything above changes (the session makes its RunState afresh).</summary>
    public int Version { get; private set; }

    /// <summary>The status or the step changed: the site should hear at once (not just on the 15 s beat).</summary>
    public event Action? Changed;

    private void Touch(bool important = false)
    {
        Version++;
        if (important) Changed?.Invoke();
    }

    /// <summary>A line in the run's log (and Dalamud's), by who did it.</summary>
    public void Say(string who, string text)
    {
        log.Add(DateTime.UtcNow, who, text);
        Services.Log.Information($"Gil Ledger [{who}] {text}");
        Touch();
    }

    /// <summary>
    /// How many of a line's item your bags hold now, HQ and NQ together, as the site counts a line's need
    /// (a market line wanting HQ buys HQ listings only, so what it adds is HQ). Gear that came to your Armoury Chest
    /// since the run began counts too (<see cref="Gear"/>), so it's also what's still to be entrusted.
    /// </summary>
    private int Have(RunLine line) => InGame.BagCount(line.Item) + NewlyStowed(line.Item);

    /// <summary>How many of a piece of gear came to your Armoury Chest (or were put on) since the run began.</summary>
    private int NewlyStowed(uint item)
    {
        if (!InGame.IsGear(item)) return 0;
        if (kept.Stowed?.ContainsKey(item) != true && NoteGear()) Keep();
        return kept.Stowed is { } before && before.TryGetValue(item, out var was) ? Gear.Have(0, InGame.StowedCount(item), was) : 0;
    }

    /// <summary>Notes, once for each, what your Armoury Chest and what you wear hold of the run's gear, before it gets any. True when it noted some.</summary>
    private bool NoteGear()
    {
        if (File is not { } file || !InGame.ArmouryRead) return false;
        var stowed = kept.Stowed ??= new();
        var noted = stowed.Count;
        foreach (var g in file.Steps.SelectMany(s => s.Lines).Where(l => InGame.IsGear(l.Item)).GroupBy(l => l.Item))
            stowed.TryAdd(g.Key, Gear.Before(InGame.StowedCount(g.Key), g.Where(l => lineSpent.GetValueOrDefault(l) > 0).Sum(l => l.Amount)));
        return stowed.Count > noted;
    }

    private RunStep? Current => File != null && StepIndex >= 0 && StepIndex < File.Steps.Count ? File.Steps[StepIndex] : null;

    /// <summary>Each step's progress, as your bags say it now (a finished step keeps what it had).</summary>
    public List<ProgressStep> StepsNow()
    {
        var list = new List<ProgressStep>();
        if (File == null) return list;
        for (var i = 0; i < File.Steps.Count; i++)
        {
            var s = File.Steps[i];
            var (done, of) = StepMath.Progress(s, l => Have(l));
            if (states[i] == StepState.Done) done = Math.Max(done, of);
            // (Food and medicine are bought again on their own: not told.)
            var added = !ownSteps.Contains(s.Id) && !s.Line.Consumable;
            list.Add(new ProgressStep(s.Id, states[i], done, of, notes[i]) { Added = added ? s : null });
        }
        return list;
    }

    /// <summary>The progress as the site takes it (<c>ml_plugin_run_update</c>).</summary>
    public RunProgress Progress()
    {
        var note = siteNote is { } n && DateTime.UtcNow < n.Until ? n.Text : null;
        return new(Status, Math.Clamp(StepIndex, 0, Math.Max(0, (File?.Steps.Count ?? 1) - 1)), StepsNow(), Spent, StartedAt, DateTime.UtcNow,
            log.Lines.Take(RunProgress.LogLines).ToList(), Message ?? note)
        {
            Doing = Doing,
            HeldForYou = HeldForYou,
            ConsumablesSpent = ConsumablesSpent,
            AnyPrice = AnyPrice,
            Shift = kept.Shift,
        };
    }

    // ---------------------------------------------------------------------------------------------
    // Starting, pausing, stopping.

    /// <summary>Why a run can't start now, or null when it can.</summary>
    public string? CanStart(RunFile file, bool overRunInHand = false)
    {
        if (Active && !overRunInHand) return "Another run is in hand: stop it first.";
        if (taken.Contains(file.Guid) && File?.Guid != file.Guid) return "This run has been in hand already: to run it again, use Run again in History (or on the site).";
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null) return "Log in first.";
        if (OtherCharacter(file) is { } who) return who;
        if (InGame.Blocked(false) is { } why) return why;
        var kinds = file.Steps.Select(s => s.Kind).ToHashSet();
        if (kinds.Contains(RunStepKind.Craft) && !Artisan.Installed) return $"The run crafts: {HelperCheck.Fix(HelperNames.Artisan, Artisan.State)} first.";
        if (kinds.Contains(RunStepKind.Gather) && !GatherBuddy.Installed) return $"The run gathers: {HelperCheck.Fix(HelperNames.GatherBuddy, GatherBuddy.State)} first.";
        if (kinds.Overlaps(new[] { RunStepKind.Vendor, RunStepKind.Market, RunStepKind.Withdraw, RunStepKind.Entrust })
            || (file.ConsumablesGil > 0 && kinds.Contains(RunStepKind.Craft)))
        {
            if (!Nav.Installed) return $"The run walks to vendors, bells and boards: {HelperCheck.Fix(Nav.Name, Nav.State)} first.";
            if (!Travel.Installed) return $"The run travels: {HelperCheck.Fix(HelperNames.Lifestream, Travel.State)} first.";
        }
        return null;
    }

    /// <summary>Why the run isn't this character's (null when it is, or when the run names nobody).</summary>
    private string? OtherCharacter(RunFile file)
    {
        if (string.IsNullOrEmpty(file.Character)) return null;
        var me = CharacterKey();
        if (me == null) return "Your character isn't read yet: try again in a moment.";
        return string.Equals(me, file.Character, StringComparison.Ordinal) ? null
            : "It was planned for another of your characters (its bags, retainers and gil). Log in with that one, or plan it again for this one.";
    }

    /// <summary>
    /// Starts a run (the site has given it to this plugin: <see cref="SiteSync.Claim"/>). With
    /// <paramref name="pausedWhy"/>, it's in hand but paused, saying why (something came up while the site
    /// was asked): Resume starts it.
    /// </summary>
    public void Start(RunFile file, string? pausedWhy = null)
    {
        if (Active) Stop($"Put aside for \"{file.Name}\".");
        // (The rest of an ended run: the gear that one got to your Armoury Chest counts.)
        // The site counted from the bags it was last told of, maybe before another run brought more.
        var shift = Services.Objects.LocalPlayer == null ? new() : RunAgain.Shift(file, InGame.BagCount, InGame.RecipeIngredients);
        Take(file, new RunRecord { Stowed = runs.GearFor(file.Guid, file.RestOf), Shift = shift });
        runs.Began(file.Guid, RunKey ?? string.Empty);
        NoteGear();
        Keep();
        states = File!.Steps.Select(_ => StepState.Waiting).ToArray();
        notes = new string?[File.Steps.Count];
        StepIndex = 0;
        StartedAt = DateTime.UtcNow;
        Say(HelperNames.Ledger, $"Started \"{file.Name}\": {file.Steps.Count} step{(file.Steps.Count == 1 ? string.Empty : "s")}, {file.AgreedWords}.");
        if (shift.Count > 0)
            Say(HelperNames.Ledger, $"Your bags changed since the site counted them, so the run counts from what they hold now: {string.Join(", ", shift.Keys.Take(5).Select(i => $"{InGame.BagCount(i)} × {InGame.ItemName(i)}"))}{(shift.Count > 5 ? $" and {shift.Count - 5} more" : string.Empty)}.");
        if (pausedWhy != null)
        {
            Status = RunStatus.Paused;
            Message = pausedWhy;
            Say(HelperNames.Ledger, $"Paused: {pausedWhy}");
            Touch(true);
            return;
        }
        Status = RunStatus.Running;
        HoldHelpers();
        BeginStep(NextFrom(0));
        Touch(true);
    }

    /// <summary>
    /// A run this plugin had in hand when it was unloaded, picked up again from the progress the site kept:
    /// paused (your bags say where each step is; Resume carries on). What it had spent still counts against
    /// the gil agreed.
    /// </summary>
    public void Adopt(RunFile file, RunProgress? progress, string? takenKey = null)
    {
        if (Active) return;
        var record = runs.Get(file.Guid);
        // (What was kept here is lost: the site still has what its needs were moved by, and whether it buys at any price.)
        Take(file, record ?? new RunRecord { AnyPrice = progress?.AnyPrice == true, Shift = progress?.Shift.ToDictionary(x => x.Key, x => x.Value) ?? new() });
        // The character it was being carried out by, as the site has it: only that one carries it on.
        if (!string.IsNullOrEmpty(takenKey)) RunKey = takenKey;
        var (s, n, step) = RunPickup.Restore(File!, progress);
        states = s;
        notes = n;
        StepIndex = step;
        // Spent before counts against the run's gil, and (to be safe) against your market ceiling too.
        MarketSpent = Math.Max(0, progress?.Spent ?? 0);
        ConsumablesSpent = Math.Min(MarketSpent, Math.Max(kept.ConsumablesSpent, progress?.ConsumablesSpent ?? 0));
        foreach (var st in File!.Steps)
            for (var i = 0; i < st.Lines.Count; i++)
                if (kept.LineSpent.TryGetValue($"{st.Id}/{i}", out var gil)) lineSpent[st.Lines[i]] = gil;
        NoteGear();
        Keep();
        // Left as they were when the game crashed, say (put back already if the plugin was unloaded).
        PutListsBack(file.Guid, kept);
        StartedAt = progress?.StartedAt ?? DateTime.UtcNow;
        foreach (var l in (progress?.Log ?? Array.Empty<ProgressLog>()).Reverse()) log.Add(l.At, l.Who, l.Text);
        Status = RunStatus.Paused;
        Message = "Picked up again after the plugin loaded. Press Resume to carry on from what your bags hold.";
        Say(HelperNames.Ledger, $"Picked up \"{file.Name}\" again ({Spent:N0} gil spent before): paused until you Resume.");
        if (record == null)
            Say(HelperNames.Ledger, "What was kept of it on this PC was damaged (the power went, say): what each line had spent, Any price or Gather instead if you chose them, and what was bought instead of gathered, are forgotten. Its total spending still counts. If it was gathering, check that your own GatherBuddy Reborn lists are on.");
        Touch(true);
    }

    private void Take(RunFile file, RunRecord record)
    {
        kept = record;
        ownSteps = file.Steps.Select(s => s.Id).ToHashSet();
        // Sent to buy at any price in the plugin (BuyAtAnyPrice): still so after a reload.
        File = record.AnyPrice ? file with { AnyPrice = true } : file;
        // What the bags held when it started, in place of what the site counted.
        File = RunAgain.Shifted(File, record.Shift);
        // Items chosen to be gathered in place of bought (GatherInsteadOfBuying): still so after a reload.
        foreach (var (stepId, adds) in Core.GatherInstead.Load(record.GatherInstead))
            File = Core.GatherInstead.Apply(File, stepId, adds);
        // Materials your bags were short of, got before their craft: too.
        foreach (var add in record.Materials) File = Materials.Apply(File, add);
        gotFor.Clear();
        // What couldn't be gathered and is bought instead: too.
        foreach (var buy in record.BuyInstead) File = Core.BuyInstead.Apply(File, buy);
        // Steps added to buy consumables: there again too.
        foreach (var buy in record.Consumables) File = Consumables.Apply(File, buy);
        // Failed steps tried again for less than they were planned for.
        File = RunRetry.WithNeeds(File, record.Needs);
        OverLimit = null;
        taken.Add(file.Guid);
        lineSpent.Clear();
        noShop.Clear();
        noTalk.Clear();
        unreached.Clear();
        purchase = null;
        visited = false;
        EndedAt = null;
        VendorSpent = MarketSpent = ConsumablesSpent = 0;
        unreadSaid = false;
        Message = null;
        Doing = null;
        HeldForYou = false;
        CopyText = null;
        siteNote = null;
        gatherHeld = false;
        nodes.Load(record);
        log.Clear();
        lastTerritory = InGame.Territory;
        runBy = Services.PlayerState.ContentId;
        RunKey = CharacterKey();
    }

    /// <summary>"Your bags are nearly full (3 free slots, 5 kept free)".</summary>
    private string BagsNearlyFull()
    {
        var free = InGame.FreeSlots();
        return $"Your bags are nearly full ({free} free slot{(free == 1 ? string.Empty : "s")}, {Math.Max(0, config.KeepFreeSlots)} kept free)";
    }

    /// <summary>AutoRetainer held for the run, when that's asked for (on starting, and on resuming a run picked up again).</summary>
    private void HoldHelpers()
    {
        if (config.HoldAutoRetainer && AutoRetainer.Installed && !AutoRetainer.Held)
            Say(HelperNames.AutoRetainer, AutoRetainer.Hold() ? "Held until the run's done."
                : AutoRetainer.NotHere ? "Not running in this game window (with two open, it runs in one only): nothing to hold here."
                : "Didn't answer: not held.");
    }

    /// <summary>Pauses: whatever a helper is doing stops, the step starts again on Resume.</summary>
    public void Pause(string why)
    {
        if (!Active || Status == RunStatus.Paused) return;
        var bought = purchase;
        HaltStep();
        // It paused on a purchase whose gil is gone and whose item isn't seen: that's what to say, not that it was sold to someone else.
        if (bought is { } p && purchase == null && PaidFor(p.Line.Item) is { } paidFor)
        {
            if (StepIndex >= 0 && StepIndex < notes.Length && notes[StepIndex] == why) notes[StepIndex] = paidFor;
            why = paidFor;
        }
        Status = RunStatus.Paused;
        Message = why;
        HeldForYou = false;
        Doing = null;
        // "Paused by you." says so itself.
        var said = why.StartsWith("Paused", StringComparison.Ordinal) ? why : $"Paused: {why}";
        Say(HelperNames.Ledger, said);
        if (config.ChatMessages) Services.Chat.Print(said, "Gil Ledger");
        Touch(true);
    }

    /// <summary>
    /// The run buys at any price from now on, as if it had been sent so from the site (<see cref="RunFile.AnyPrice"/>):
    /// past the gil agreed and each line's price; your gil and your market ceiling still hold. For
    /// the rest of this run (a market step under way from its next listing).
    /// </summary>
    public void BuyAtAnyPrice()
    {
        if (!Active || File is not { } file || file.AnyPrice) return;
        File = file with { AnyPrice = true };
        kept.AnyPrice = true;
        Keep();
        Say(HelperNames.Ledger, "Buying at any price from now on, as you said: past the gil agreed, each line's price and the gil for food and medicine, where it costs the least, once no world has it within them.");
        Touch(true);
    }

    /// <summary>
    /// The question when a market step would go past the gil agreed: gather what can be instead, or buy at any
    /// price (null when there's none; asked while the run is paused, and gone once it carries on).
    /// </summary>
    public OverLimit? OverLimit { get; private set; }

    private int overLimits;

    /// <summary>
    /// The answer to <see cref="OverLimit"/>: what can be gathered is, in gather steps right after the market
    /// step (its market lines left with nothing to buy), and the run carries on. Returns why not, or null.
    /// </summary>
    public string? GatherInsteadOfBuying()
    {
        var why = GatherInsteadNow();
        // Not done: said where the run says things too (the HUD has no other place for it).
        if (why != null && Active && Status == RunStatus.Paused)
        {
            Message = $"Not gathered: {why}";
            Touch(true);
        }
        return why;
    }

    private string? GatherInsteadNow()
    {
        if (!Active || File is not { } file || OverLimit is not { } over) return "there's nothing to choose now.";
        if (Current is not { Kind: RunStepKind.Market } step || step.Id != over.StepId) return "the run has moved on from that step.";
        var adds = Core.GatherInstead.Adds(step, over);
        if (adds.Count == 0) return "none of it can be gathered.";
        if (WhyNotOn() is { } blocked) return blocked;
        var batches = Core.GatherInstead.Load(kept.GatherInstead);
        batches.Add((step.Id, adds));
        StepsAdded(Core.GatherInstead.Apply(file, step.Id, adds));
        kept.GatherInstead = Core.GatherInstead.Save(batches);
        Keep();
        OverLimit = null;
        Say(HelperNames.Ledger, $"Gathering instead of buying, as you said: {string.Join(", ", adds.Select(a => $"{a.Amount} × {InGame.ItemName(a.Item)}"))}.");
        if (Status == RunStatus.Paused)
        {
            CarryOn();
            BeginStep(NextFrom(StepIndex));
        }
        Touch(true);
        return null;
    }

    /// <summary>The run with steps added: each step keeps its state and note, and the added ones wait.</summary>
    private void StepsAdded(RunFile changed)
    {
        var byId = File!.Steps.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        states = changed.Steps.Select(s => byId.TryGetValue(s.Id, out var i) ? states[i] : StepState.Waiting).ToArray();
        notes = changed.Steps.Select(s => byId.TryGetValue(s.Id, out var i) ? notes[i] : null).ToArray();
        File = changed;
    }

    /// <summary>
    /// Tries again what failed: that step (null: every one), after any that failed to get what it's made of. Under way,
    /// they come right after the step in hand; a paused run carries on with them. Returns why not, or null.
    /// </summary>
    public string? Retry(string? stepId)
    {
        if (!Active || File is not { } file) return "that run has ended.";
        var again = RunRetry.Steps(file.Steps, states, stepId, InGame.RecipeIngredients);
        if (again.Count == 0) return "that step is no longer marked as failed.";
        foreach (var i in again)
        {
            states[i] = StepState.Waiting;
            notes[i] = null;
        }
        Say(HelperNames.Ledger, $"Retrying, as you asked: {string.Join(", ", again.Select(i => StepMath.Label(file.Steps[i], InGame.ItemName)))}.");
        if (Status == RunStatus.Paused)
        {
            if (WhyNotOn() is { } blocked) Message = $"Can't retry yet: {blocked} Resume when you can.";
            else
            {
                if (states[StepIndex] == StepState.Running) states[StepIndex] = StepState.Waiting;
                CarryOn();
                BeginStep(NextFrom(0));
            }
        }
        Touch(true);
        return null;
    }

    /// <summary>A new run of what failed in the one that ended here (that step; null: every one), or null when nothing did.</summary>
    public RunFile? RetryRun(string? stepId)
    {
        if (Active || File is not { } file) return null;
        var again = RunRetry.Steps(file.Steps, states, stepId, InGame.RecipeIngredients, ended: true);
        // (Each for what it was short of, as BeginStep has it for a run still in hand.)
        var needs = again.Select(i => file.Steps[i]).Where(s => kept.ShortBy.ContainsKey(s.Id))
            .ToDictionary(s => s.Id, s => RunRetry.Left(s, Have(s.Line), kept.ShortBy[s.Id]).Line.Need);
        var run = RunRetry.Make(RunRetry.WithNeeds(file, needs), states, again, RunSpent, ConsumablesSpent, Guid.NewGuid(), DateTime.UtcNow);
        if (run.Steps.Count == 0) return null;
        runs.KeepGear(run.Guid, kept.Stowed);
        return run;
    }

    /// <summary>
    /// Carries on: from a pause, the step starts again (from what your bags hold); while it waits for you
    /// (a click not yet seen working, a list to import), it's the go-ahead.
    /// </summary>
    public void Resume()
    {
        if (!Active) return;
        if (Status == RunStatus.Waiting)
        {
            if (queue.State == QueueState.AwaitingContinue)
            {
                Say(HelperNames.Ledger, "Going ahead, as you said.");
                queue.Continue();
            }
            else if (gatherHeld)
            {
                gatherHeld = false;
                Say(HelperNames.Ledger, "Going on with GatherBuddy Reborn's list, as you said.");
            }
            Status = RunStatus.Running;
            HeldForYou = false;
            Message = null;
            Touch(true);
            return;
        }
        if (Status != RunStatus.Paused) return;
        if (WhyNotOn() is { } blocked)
        {
            Message = $"Can't resume yet: {blocked}";
            Touch(true);
            return;
        }
        CarryOn();
        Say(HelperNames.Ledger, "Resumed.");
        BeginStep(NextFrom(StepIndex));
        Touch(true);
    }

    /// <summary>Why a paused run can't be carried on now, or null when it can.</summary>
    private string? WhyNotOn() =>
        !Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null ? "log in first."
        : File != null && OtherCharacter(File) is { } other ? other
        : RunKey != null && CharacterKey() is { } me && me != RunKey ? "another of your characters was carrying this run out: log in with that one."
        : InGame.Blocked(false);

    /// <summary>A paused run is running again, for the character logged in.</summary>
    private void CarryOn()
    {
        Status = RunStatus.Running;
        Message = null;
        // (What couldn't be gathered is tried again.)
        unreached.Clear();
        lastTerritory = InGame.Territory;
        runBy = Services.PlayerState.ContentId;
        if (RunKey == null && CharacterKey() is { } key)
        {
            RunKey = key;
            Keep();
        }
        HoldHelpers();
    }

    /// <summary>Leaves the step as it is and goes on to the next.</summary>
    public void Skip()
    {
        if (!Active || Current is not { } step) return;
        // From a pause it carries the run on, so it's checked as resuming is.
        var wasPaused = Status == RunStatus.Paused;
        if (wasPaused && WhyNotOn() is { } blocked)
        {
            Message = $"Can't skip yet: {blocked}";
            Touch(true);
            return;
        }
        HaltStep();
        states[StepIndex] = StepState.Skipped;
        // Skipping what buys consumables means doing without: no other is added.
        if (Consumables.Adds(step)) kept.NoConsumables = true;
        // And without what was paid for and never seen.
        foreach (var l in step.Lines) kept.NotSeen.Remove(l.Item);
        Keep();
        Say(HelperNames.Ledger, $"Skipped: {StepMath.Label(step, InGame.ItemName)}.");
        Status = RunStatus.Running;
        Message = null;
        HeldForYou = false;
        if (wasPaused) CarryOn();
        BeginStep(NextAfter());
        Touch(true);
    }

    /// <summary>Ends the run: walking, travel, gathering and crafting stop, the windows it opened close, AutoRetainer is let be.</summary>
    public void Stop(string why)
    {
        if (!Active) return;
        HaltStep();
        OverLimit = null;
        if (Current != null && states[StepIndex] == StepState.Running) states[StepIndex] = StepState.Failed;
        Status = RunStatus.Stopped;
        EndedAt = DateTime.UtcNow;
        Message = why;
        Doing = null;
        HeldForYou = false;
        CopyText = null;
        LetGo();
        // "Stopped by you." says so itself.
        var said = why.StartsWith("Stopped", StringComparison.Ordinal) ? why : $"Stopped: {why}";
        Say(HelperNames.Ledger, $"{said.TrimEnd('.')} ({Spent:N0} gil spent).");
        if (config.ChatMessages) Services.Chat.PrintError(said, "Gil Ledger");
        Touch(true);
        RaiseEnded();
    }

    private void RaiseEnded()
    {
        if (File is not { } file) return;
        runs.KeepGear(file.Guid, kept.Stowed);
        try
        {
            Ended?.Invoke(file, Progress());
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "Gil Ledger couldn't note the run's end for the site");
        }
    }

    private void Finish()
    {
        Status = RunStatus.Done;
        EndedAt = DateTime.UtcNow;
        Message = null;
        Doing = null;
        HeldForYou = false;
        CopyText = null;
        LetGo();
        var short_ = states.Count(st => st == StepState.Failed);
        Say(HelperNames.Ledger, short_ == 0 ? $"Done: every step's through, {Spent:N0} gil spent." : $"Done, {short_} step{(short_ == 1 ? string.Empty : "s")} short (see {(short_ == 1 ? "its note" : "their notes")}); {Spent:N0} gil spent.");
        if (config.ChatMessages) Services.Chat.Print($"\"{File?.Name}\" is done.", "Gil Ledger");
        Touch(true);
        RaiseEnded();
    }

    /// <summary>Lets go of everything a run took hold of.</summary>
    private void LetGo()
    {
        AutoRetainer.LetBe();
        if (File is { } file && kept.ListsToPutBack && !PutBackNow(file.Guid, kept)) PutListsBack(file.Guid, kept);
    }

    /// <summary>
    /// Stops whatever the current step started: walking, travel, helpers, the clicks' windows. While the run is paused that
    /// was done at the pause: what goes on since is yours, or another plugin's (gathering for Hand &amp; Land Quests, say),
    /// and is left alone.
    /// </summary>
    private void HaltStep()
    {
        SettlePurchase(true);
        guessByHand = null;
        if (queue.State is QueueState.Running or QueueState.AwaitingContinue) queue.Abort("Stopped.");
        if (Status != RunStatus.Paused) HaltOthers();
        segments.Clear();
        segment = -1;
        gatherHeld = false;
        workWaits = false;
    }

    /// <summary>What the step has under way outside this plugin, stopped, and the windows it uses, closed.</summary>
    private void HaltOthers()
    {
        Nav.Stop();
        if (travelling || Travel.Busy) Travel.Abort();
        travelling = false;
        if (Current?.Kind == RunStepKind.Gather || gatherStarted)
        {
            if (GatherBuddy.SetEnabled(false)) Say(HelperNames.GatherBuddy, "Auto-gather off.");
            gatherStarted = false;
        }
        if (Current?.Kind == RunStepKind.Craft && craftStarted)
        {
            if (Artisan.StopEndurance()) Say(HelperNames.Artisan, "Asked to stop after the craft under way.");
            craftStarted = false;
        }
        CloseWindows();
    }

    // ---------------------------------------------------------------------------------------------
    // Steps.

    /// <summary>The next step still to do from there, else one before it.</summary>
    private int NextFrom(int from) => StepMath.NextStep(states, from) is >= 0 and var next ? next : StepMath.NextStep(states);

    /// <summary>The step after the one in hand: one before it that still waits (passed over, or to be tried again) comes first.</summary>
    private int NextAfter() => GatherOrder.After(states, StepIndex);

    private void BeginStep(int index)
    {
        if (File == null) return;
        if (index < 0)
        {
            Finish();
            return;
        }
        // What GatherBuddy Reborn couldn't get to comes after the rest of the gathering.
        var past = GatherOrder.Past(File.Steps, states, index, ToGather, unreached.ContainsKey);
        if (past != index)
        {
            if (states[index] == StepState.Running) states[index] = StepState.Waiting;
            index = past;
        }
        // Among gather steps one after another, the one whose node opens soonest goes first.
        var soonest = GatherOrder.Soonest(File.Steps, StatesInReach(), index, DateTime.UtcNow, nodes, InReach);
        if (soonest != index)
        {
            if (states[index] == StepState.Running) states[index] = StepState.Waiting;
            Say(HelperNames.Ledger, $"{StepMath.Label(File.Steps[soonest], InGame.ItemName)} opens sooner: that step first.");
            index = soonest;
        }
        StepIndex = index;
        var step = File.Steps[index];
        OverLimit = null;
        states[index] = StepState.Running;
        notes[index] = null;
        CopyText = null;
        HeldForYou = false;
        slotsAtStepStart = InGame.FreeSlots();
        leavingLogSince = null;
        gatheringSince = null;
        workWaits = false;
        // It fell short before: only what it was short of then is made, not what was made and used since as well.
        if (kept.ShortBy.Remove(step.Id, out var shortBy))
        {
            var rest = RunRetry.Left(step, Have(step.Line), shortBy);
            if (!ReferenceEquals(rest, step))
            {
                kept.Needs[step.Id] = rest.Line.Need;
                File = RunRetry.WithNeeds(File, kept.Needs);
                step = rest;
            }
            Keep();
        }
        Touch(true);
        // (A market step left on another world still has its way home to go.)
        var away = step.Kind == RunStepKind.Market && visited && InGame.CurrentWorld() != InGame.HomeWorld();
        if (!away && StepMath.StepDone(step, l => Have(l)))
        {
            Say(HelperNames.Ledger, $"{StepMath.Label(step, InGame.ItemName)}: {StepMath.NothingToDo(step, step.Lines.Any(l => NewlyStowed(l.Item) > 0))}");
            EndStep();
            return;
        }
        if (AskPaidFor(step) is { } paidFor)
        {
            StepProblem(paidFor);
            return;
        }
        // Consumables the crafts will be short of: bought on the same trip to the market.
        if (step.Kind == RunStepKind.Market && !Consumables.Adds(step) && BuyConsumablesBefore(index)) return;
        Say(HelperNames.Ledger, $"Step {index + 1}: {StepMath.Label(step, InGame.ItemName)}.");
        if (step.Kind == RunStepKind.Craft)
        {
            if (ConsumablesReady(step)) BeginCraft();
        }
        // Gathering, shopping and retainers take travel, which the game refuses until you're out of crafting and gathering.
        else if (FreeToTravel(step, DateTime.UtcNow)) BeginWork(step);
        else workWaits = true;
    }

    /// <summary>The craft steps their missing materials were just got for: begun next as they are, whatever came of that.</summary>
    private readonly HashSet<string> gotFor = new();

    private MaterialsPlan MissingMaterials(RunFile file, int craft)
    {
        var levels = PlayerReader.JobLevels();
        return Materials.Missing(file.Steps, states, craft, InGame.BagCount, l => Have(l), InGame.RecipeIngredients,
            item => unreached.ContainsKey(item) || !GatherBuddy.Installed ? null : Materials.Best(GatherNodes.Of(item), levels),
            item => Materials.Best(PartRecipes.Of(item), levels));
    }

    /// <summary>
    /// Materials the crafts still to do are short of (the run counted on your bags, and another run used them): puts steps
    /// that gather or make them right before the craft step <paramref name="index"/> and begins those. False when there's
    /// nothing to get. Asked with no craft under way: its materials have left your bags, and what it makes isn't there yet.
    /// </summary>
    private bool GetMaterialsBefore(int index)
    {
        if (File is not { } file || gotFor.Remove(file.Steps[index].Id)) return false;
        var plan = MissingMaterials(file, index);
        if (plan.Lines.Count + plan.Crafts.Count == 0) return false;
        var add = new MaterialGather(file.Steps[index].Id, plan.Lines, plan.Crafts);
        gotFor.Add(add.Before);
        if (states[index] == StepState.Running) states[index] = StepState.Waiting;
        kept.Materials.Add(add);
        StepsAdded(Materials.Apply(file, add));
        Keep();
        var how = plan.Crafts.Count == 0 ? "gathering" : plan.Lines.Count == 0 ? "making" : "gathering and making";
        Say(HelperNames.Ledger, $"Your bags are short of {string.Join(", ", plan.Lines.Concat(plan.Crafts.Select(c => c.Line)).Select(l => $"{l.Amount} × {InGame.ItemName(l.Item)}"))} for the crafts to come (used by another run, maybe): {how} what's missing first.");
        BeginStep(index);
        return true;
    }

    /// <summary>
    /// Your retainers had less than the run counted on, but all that's missing is only for crafts and can be gathered or made
    /// before them (<see cref="GetMaterialsBefore"/>): the step is through.
    /// </summary>
    private bool RestGotLater(RunStep step, IReadOnlyList<RunLine> missing)
    {
        if (step.Kind != RunStepKind.Withdraw || File is not { } file) return false;
        var craft = Enumerable.Range(0, file.Steps.Count).Where(i => states[i] == StepState.Waiting && file.Steps[i].Kind == RunStepKind.Craft).DefaultIfEmpty(-1).First();
        if (craft < 0 || missing.Any(l => file.Targets.Any(t => t.Item == l.Item))) return false;
        var plan = MissingMaterials(file, craft);
        if (missing.Any(l => !plan.Used.Contains(l.Item) || plan.Unmet.Contains(l.Item))) return false;
        var why = $"Your retainers had less than planned: {string.Join(", ", missing.Select(l => $"{StepMath.Missing(step.Kind, l, Have(l))} × {InGame.ItemName(l.Item)}"))} missing. What the crafts need of it is got before them.";
        notes[StepIndex] = why;
        Say(HelperNames.Ledger, why);
        EndStep();
        return true;
    }

    /// <summary>The step in hand isn't begun yet: it waits for you to be out of crafting and gathering (<see cref="FreeToTravel"/>).</summary>
    private bool workWaits;

    /// <summary>Out of the crafting log and, unless the step gathers itself (GatherBuddy goes on from a node), away from a node.</summary>
    private bool FreeToTravel(RunStep step, DateTime now) =>
        OutOfCrafting(now) && (step.Kind == RunStepKind.Gather || OutOfGathering(now));

    private void BeginWork(RunStep step)
    {
        if (step.Kind == RunStepKind.Gather) BeginGather(step);
        else BeginClicks(step);
    }

    private void TickWaits(RunStep step)
    {
        var now = DateTime.UtcNow;
        if (FreeToTravel(step, now))
        {
            workWaits = false;
            BeginWork(step);
            return;
        }
        if (leavingLogSince == null)
        {
            WaitForNode(now);
            return;
        }
        if (now - leavingLogSince > LeaveCraftWait)
        {
            StepProblem("You're still crafting (or the crafting log is open?): finish and close it, then Resume.");
            return;
        }
        var waiting = $"Waiting for crafting to end · {HelperNames.Ledger}";
        if (Doing == waiting) return;
        Doing = waiting;
        Touch();
    }

    /// <summary>The step is through: on to the next (or the end).</summary>
    private void EndStep()
    {
        if (Current is not { } step) return;
        states[StepIndex] = StepState.Done;
        if (step.Lines.Count(l => kept.NotSeen.Remove(l.Item)) > 0) Keep();
        var (done, of) = StepMath.Progress(step, l => Have(l));
        Say(HelperNames.Ledger, $"Step {StepIndex + 1} done ({done} of {of}).");
        Doing = null;
        BeginStep(NextAfter());
    }

    /// <summary>
    /// The step is as far as it can go and fell short (a craft whose materials ran out: the site leaves
    /// out what nobody can get): marked failed with why, and the run goes on to the next step.
    /// </summary>
    private void FailStep(string why)
    {
        if (Current is not { } step) return;
        HaltStep();
        // How many it's short of now, for a retry: what it did make may be used by then.
        kept.ShortBy[step.Id] = StepMath.Missing(step.Kind, step.Line, Have(step.Line));
        Keep();
        states[StepIndex] = StepState.Failed;
        notes[StepIndex] = why;
        Doing = null;
        Say(HelperNames.Ledger, $"Step {StepIndex + 1} fell short: {why}");
        if (config.ChatMessages) Services.Chat.PrintError($"{StepMath.Label(step, InGame.ItemName)} fell short: {why}", "Gil Ledger");
        BeginStep(NextAfter());
        Touch(true);
    }

    /// <summary>The step can't go on: the run pauses, saying why (Resume tries the step again, Skip goes on).</summary>
    private void StepProblem(string why)
    {
        if (StepIndex >= 0 && StepIndex < notes.Length) notes[StepIndex] = why;
        Pause(why);
    }

    // ---------------------------------------------------------------------------------------------
    // Every frame.

    private uint lastTerritory;
    private bool travelling;
    private int slotsAtStepStart;

    public void Tick()
    {
        PutBackWaiting();
        if (!Active) return;
        try
        {
            TickSafely();
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "Gil Ledger's run failed");
            // Failed first, so a let-go that throws too never has this run tried again every frame.
            Status = RunStatus.Failed;
            EndedAt = DateTime.UtcNow;
            if (Current != null && states[StepIndex] == StepState.Running) states[StepIndex] = StepState.Failed;
            Message = $"Something went wrong ({ex.Message}); stopped to be safe.";
            Doing = null;
            HeldForYou = false;
            Quietly(HaltStep);
            Quietly(LetGo);
            Say(HelperNames.Ledger, Message);
            Touch(true);
            RaiseEnded();
        }
    }

    private static void Quietly(Action a)
    {
        try
        {
            a();
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, "Gil Ledger couldn't let go of something");
        }
    }

    private void TickSafely()
    {
        if (Status == RunStatus.Paused)
        {
            SettlePurchase(true);
            return;
        }
        var step = Current;
        // Gathering travels by itself (GatherBuddy Reborn teleports to its nodes).
        var travelOk = travelling || step?.Kind == RunStepKind.Gather;
        if (!Services.ClientState.IsLoggedIn)
        {
            Pause("You logged out.");
            return;
        }
        if (InGame.Blocked(travelOk) is { } why)
        {
            Pause(why);
            return;
        }
        if (runBy != 0 && Services.PlayerState.ContentId is var me && me != 0 && me != runBy)
        {
            Pause("Another character is logged in.");
            return;
        }
        var t = InGame.Territory;
        if (t != lastTerritory)
        {
            lastTerritory = t;
            if (!travelOk)
            {
                Pause("You changed zones when no travel was asked for.");
                return;
            }
        }
        if (step == null)
        {
            Finish();
            return;
        }
        if (workWaits)
        {
            TickWaits(step);
            return;
        }
        switch (step.Kind)
        {
            case RunStepKind.Gather:
                TickGather(step);
                break;
            case RunStepKind.Craft:
                TickCraft(step);
                break;
            default:
                TickClicks();
                break;
        }
    }

    /// <summary>A tell came (the session listens to chat): pauses when you asked for that.</summary>
    public void Tell()
    {
        if (!config.PauseOnTell || !Active || Status is RunStatus.Paused) return;
        // Never who from: what's said here goes to the site.
        Pause("Someone sent you a tell.");
    }

    /// <summary>What the site asked (<c>ml_plugin_run_update</c>'s command), when you let it.</summary>
    public void Command(RunCommand command)
    {
        if (!Active) return;
        if (!config.LetSiteControl)
        {
            var text = $"The site asked to {RunWords.Of(command)}; that's turned off in the plugin's Settings (Let the site pause and stop).";
            Say(HelperNames.Ledger, text);
            siteNote = (text, DateTime.UtcNow + TimeSpan.FromMinutes(2));
            Touch(true);
            return;
        }
        switch (command)
        {
            case RunCommand.Pause:
                Pause("Paused from the site.");
                break;
            case RunCommand.Resume when HeldForYou:
                // What's held is held for someone watching the game (a click not yet seen working, a list to import).
                var held = "The site asked to resume; what the run's waiting for needs you in the game: press Resume there.";
                Say(HelperNames.Ledger, held);
                siteNote = (held, DateTime.UtcNow + TimeSpan.FromMinutes(2));
                Touch(true);
                break;
            case RunCommand.Resume:
                Resume();
                break;
            case RunCommand.Skip:
                Skip();
                break;
            case RunCommand.Stop:
                Stop("Stopped from the site.");
                break;
        }
    }

    /// <summary>About how long is left: the site's estimate for the steps not done, scaled by how much of the current one is.</summary>
    public TimeSpan? Left()
    {
        if (!Active || File == null || File.Estimate.Minutes <= 0 || File.Steps.Count == 0) return null;
        var steps = StepsNow();
        double total = 0, done = 0;
        foreach (var s in steps)
        {
            total += Math.Max(1, s.Of);
            done += s.State is StepState.Done or StepState.Skipped ? Math.Max(1, s.Of) : Math.Min(s.Done, Math.Max(1, s.Of));
        }
        if (total <= 0) return null;
        var fraction = Math.Clamp(done / total, 0, 1);
        return TimeSpan.FromMinutes(File.Estimate.Minutes * (1 - fraction));
    }

    /// <summary>
    /// The plugin is going: whatever the run started stops, and it's left paused ("The plugin was unloaded."),
    /// so the plugin picks it up again when it loads. Its progress then, for the site's last word (null when no
    /// run was in hand).
    /// </summary>
    public (RunFile File, RunProgress Progress)? Unload()
    {
        unloaded = true;
        if (!Active || File is not { } file)
        {
            Quietly(LetGo);
            return null;
        }
        Quietly(HaltStep);
        Quietly(LetGo);
        Status = RunStatus.Paused;
        Message = "The plugin was unloaded.";
        Doing = null;
        HeldForYou = false;
        Say(HelperNames.Ledger, "Paused: the plugin was unloaded.");
        return (file, Progress());
    }

    private bool unloaded;

    public void Dispose()
    {
        Services.Toasts.ErrorToast -= OnRefusal;
        if (!unloaded) Unload();
    }

    private static void CloseWindows()
    {
        // A purchase's question first: said no to (closed), never left up under what comes next.
        foreach (var name in new[] { UiTable.YesNo, UiTable.ContextMenu }.Concat(ErrandTable.ShopWindows).Concat(new[] { ErrandTable.ItemSearchResult, ErrandTable.ItemSearch, ErrandTable.SelectIconString }))
            GameUi.Close(name);
        foreach (var name in ErrandTable.RetainerInventory) GameUi.Close(name);
        // The retainer's menu and list last (closing the menu says goodbye to the retainer).
        GameUi.Close(ErrandTable.SelectString);
        GameUi.Close(ErrandTable.RetainerList);
    }
}
