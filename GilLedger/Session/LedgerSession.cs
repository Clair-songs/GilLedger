using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using GilLedger.Core;
using GilLedger.Game;
using GilLedger.Ipc;

namespace GilLedger.Session;

/// <summary>
/// Everything the windows read and do, in one place: the link to the site, the runs sent from it, the
/// run in hand, the helper plugins, and the character you're playing. Framework thread only (the
/// windows draw on it; <see cref="Tick"/> runs on it).
/// </summary>
public sealed class LedgerSession : IDisposable
{
    private readonly Vendors vendors = new();
    private readonly HoldingsReader holdings = new();
    private readonly AllaganTools allagan = new();
    private readonly RunStore runs;
    private readonly RunEngine engine;
    private readonly SiteSync sync;
    private readonly List<Guid> later = new();

    public LedgerSession(Configuration config)
    {
        // A file for each run in hand: another game client's run is kept apart from this one's.
        runs = new RunStore(Path.Combine(Services.PluginInterface.GetPluginConfigDirectory(), "runs"),
            (ex, what) => Services.Log.Warning(ex, $"Gil Ledger (the run in hand) {what}"));
        config.MoveRun(runs);
        engine = new RunEngine(config, vendors, runs);
        sync = new SiteSync(config, engine, holdings, allagan);
        engine.CharacterKey = () => sync.Character?.Key;
        sync.ActiveSeen += PickUp;
        sync.FinalTaken += (id, status) =>
        {
            // The site has heard this run's end: it's nobody's to pick up again.
            if (RunWords.Finished(status)) runs.Forget(id);
        };
        vendors.WarmUp();
        InGame.WarmUpBoardItems();
        InGame.WarmUpNames();
        BoardListings.Hook();
        Services.Chat.ChatMessage += OnChat;
        Services.PluginInterface.ActivePluginsChanged += OnPluginsChanged;
        CheckHelpers();
    }

    /// <summary>Set when Dalamud loads or unloads a plugin (on any thread): the helpers are checked again next frame.</summary>
    private volatile bool pluginsChanged;

    private void OnPluginsChanged(IActivePluginsChangedEventArgs args) => pluginsChanged = true;

    // ---------------------------------------------------------------------------------------------
    // What the windows read.

    public LinkState Link => sync.Link;

    /// <summary>Runs sent from the site, not started: the oldest first, those you said "later" to after.</summary>
    public IReadOnlyList<WaitingRun> Inbox
    {
        get
        {
            var key = (sync.Version, laterVersion, engine.File?.Guid);
            if (inboxFor != key)
            {
                inboxFor = key;
                var runs = sync.Waiting.Where(w => !engine.Taken.Contains(w.Id))
                    .Select(w => new WaitingRun(w.Id, w.Name, w.SentAt, w.File, later.Contains(w.Id)));
                inbox = RunOrder.Inbox(runs, w => w.Id, w => w.SentAt, later);
            }
            return inbox;
        }
    }

    private IReadOnlyList<WaitingRun> inbox = Array.Empty<WaitingRun>();
    private (int, int, Guid?) inboxFor = (-1, -1, null);
    private int laterVersion;

    /// <summary>The run in hand (null if none), made afresh when it changes, and at most four times a second for your bags' counts.</summary>
    public RunState? Current
    {
        get
        {
            if (engine.File is not { } file) return null;
            var now = DateTime.UtcNow;
            if (current != null && currentFor == engine.Version && now - currentAt < TimeSpan.FromMilliseconds(250)) return current;
            currentFor = engine.Version;
            currentAt = now;
            var steps = engine.StepsNow();
            current = new RunState
            {
                File = file,
                Status = engine.Status,
                StepIndex = engine.StepIndex,
                Steps = steps.Select((s, i) =>
                {
                    var step = file.Steps[i];
                    return new StepProgress(s.State, s.Done, s.Of, s.Note, StepMath.Label(step, InGame.ItemName), RunWords.Of(step.Kind), StepMath.By(step.Kind));
                }).ToList(),
                Spent = engine.Spent,
                StartedAt = engine.StartedAt,
                EndedAt = engine.EndedAt,
                Log = engine.Log.Select(l => new LogLine(l.At, l.Who, l.Text)).ToList(),
                Message = engine.Message,
                Doing = engine.Doing,
                Left = engine.Left(),
                HeldForYou = engine.HeldForYou,
                CopyText = engine.CopyText,
                OverLimit = engine.OverLimit,
            };
            return current;
        }
    }

    private RunState? current;
    private int currentFor = -1;
    private DateTime currentAt;

    public IReadOnlyList<HelperStatus> Helpers { get; private set; } = Array.Empty<HelperStatus>();

    // ---------------------------------------------------------------------------------------------
    // Installing helpers (the Plugins tab), as Questionable does: only on your click.

    private readonly object installLock = new();
    private readonly HashSet<string> installing = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Text, bool Bad)> installNotes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>It's being installed now.</summary>
    public bool Installing(string internalName)
    {
        lock (installLock) return installing.Contains(internalName);
    }

    /// <summary>Some helper is being installed now (the Plugins tab's buttons wait for it).</summary>
    public bool InstallingAny
    {
        get
        {
            lock (installLock) return installing.Count > 0;
        }
    }

    /// <summary>How its last install or repository went ("Installed", "Couldn't install it: …"), or null.</summary>
    public (string Text, bool Bad)? InstallNote(string internalName)
    {
        lock (installLock) return installNotes.TryGetValue(internalName, out var n) ? n : null;
    }

    private readonly Dictionary<string, (DateTime Until, bool Added)> repoAdded = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Its repository is in Dalamud's Custom Plugin Repositories (true for one from Dalamud's own list); read again every 2 seconds.</summary>
    public bool RepoAdded(string internalName)
    {
        if (!HelperRepos.ByPlugin.TryGetValue(internalName, out var r) || r.Url == null) return true;
        var now = DateTime.UtcNow;
        lock (installLock)
            if (repoAdded.TryGetValue(internalName, out var k) && now < k.Until) return k.Added;
        var added = PluginInstaller.HasRepo(r.Url);
        lock (installLock) repoAdded[internalName] = (now + TimeSpan.FromSeconds(2), added);
        return added;
    }

    private void Note(string internalName, string text, bool bad)
    {
        lock (installLock)
        {
            installNotes[internalName] = (text, bad);
            repoAdded.Clear();
        }
        Changed?.Invoke();
    }

    /// <summary>Adds its repository to Dalamud's Custom Plugin Repositories.</summary>
    public void AddRepo(string internalName)
    {
        if (!HelperRepos.ByPlugin.TryGetValue(internalName, out var r) || r.Url == null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await PluginInstaller.AddRepo(r.Url).ConfigureAwait(false);
                Note(internalName, $"Added {r.From} to Dalamud.", false);
            }
            catch (Exception ex)
            {
                Services.Log.Warning(ex, $"Gil Ledger: adding {r.Url} failed");
                Note(internalName, "Couldn't add its repository. Add it yourself in Dalamud's settings, under Experimental.", true);
            }
        });
    }

    /// <summary>Installs it from its repository (added first), then checks the helpers again.</summary>
    public void Install(string internalName, string name) => InstallAll(new[] { (internalName, name) });

    /// <summary>Installs every needed helper that isn't installed, one after another.</summary>
    public void InstallNeeded() =>
        InstallAll(Helpers.Where(h => h.Needed && h.State == HelperState.Missing).Select(h => (h.InternalName, h.Name)).ToList());

    /// <summary>Installs each in turn (marked as installing from the start), says how each went, then checks the helpers again.</summary>
    private void InstallAll(IReadOnlyList<(string InternalName, string Name)> plugins)
    {
        var mine = new List<(string InternalName, string Name)>();
        lock (installLock)
            foreach (var p in plugins)
                if (installing.Add(p.InternalName)) mine.Add(p);
        if (mine.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var (internalName, name) in mine)
            {
                var repo = HelperRepos.ByPlugin.TryGetValue(internalName, out var r) ? r.Url : null;
                var why = await PluginInstaller.Install(internalName, repo).ConfigureAwait(false);
                lock (installLock) installing.Remove(internalName);
                Note(internalName, why == null ? "Installed." : $"Couldn't install it. {why}", why != null);
                Services.Chat.Print(why == null ? $"Installed {name}." : $"Couldn't install {name}. {why}", "Gil Ledger");
            }
            await Services.Framework.RunOnFrameworkThread(CheckHelpers).ConfigureAwait(false);
        });
    }

    /// <summary>The runs that ended, newest first, from the site (asked for while the History tab is open).</summary>
    public IReadOnlyList<PastRun> History => sync.History;

    /// <summary>When the history came from the site, or null while it hasn't.</summary>
    public DateTime? HistoryAt => sync.HistoryAt;

    /// <summary>Why the history couldn't be had, or null.</summary>
    public string? HistoryProblem => sync.HistoryProblem;

    /// <summary>The History tab is being drawn (each frame): the history is kept fresh meanwhile.</summary>
    public void WatchHistory() => sync.WatchHistory();

    /// <summary>The history asked for again now.</summary>
    public void RefreshHistory() => sync.HistoryChanged();

    public CharacterSnapshot? Character => sync.Character;

    /// <summary>
    /// What became of Start, in words for players: that the run is being taken from the site, or (for half a minute)
    /// why it can't start.
    /// </summary>
    public string? Notice => Starting != null || Deleting != null || Remaking != null || DateTime.UtcNow < noticeUntil ? notice : null;

    /// <summary>The notice says why something didn't go (red), not what's going on or what went well.</summary>
    public bool NoticeIsProblem { get; private set; }

    private string? notice;
    private DateTime noticeUntil;

    /// <summary>Something the windows show changed.</summary>
    public event Action? Changed;

    // ---------------------------------------------------------------------------------------------
    // What the windows do.

    /// <summary>The run being taken from the site (Start pressed, the site not answered yet), or null.</summary>
    public Guid? Starting { get; private set; }

    /// <summary>The run being deleted on the site (Delete answered yes, the site not answered yet), or null.</summary>
    public Guid? Deleting { get; private set; }

    /// <summary>The run being made again (Run again pressed in History, the site not answered yet), or null.</summary>
    public Guid? Remaking { get; private set; }

    /// <summary>
    /// Starts a run from the inbox. Everything that would stop it is checked first, then the site is asked
    /// for it (<see cref="SiteSync.Claim"/>: one plugin takes a run once, and not one stopped there); only when
    /// it says yes is a run in hand stopped (the window asks you before) and this one begun.
    /// </summary>
    public void Start(Guid runId)
    {
        var waiting = sync.Waiting.FirstOrDefault(w => w.Id == runId);
        if (waiting.File == null)
        {
            Notify("That run isn't in the inbox anymore.");
            return;
        }
        if (Starting != null)
        {
            Notify("Another run is being taken from the site. Wait a moment.");
            return;
        }
        if (Deleting == runId)
        {
            Notify("That run is being deleted.");
            return;
        }
        if (engine.CanStart(waiting.File, overRunInHand: true) is { } why)
        {
            Notify($"\"{waiting.Name}\" can't start: {why}");
            return;
        }
        Claim(waiting.File, waiting.Name);
    }

    /// <summary>Takes a run from the site and, when it says yes, begins it.</summary>
    private void Claim(RunFile file, string name)
    {
        var runId = file.Guid;
        Starting = runId;
        notice = $"Taking \"{name}\" from the site…";
        NoticeIsProblem = false;
        Changed?.Invoke();
        sync.Claim(file, r =>
        {
            Starting = null;
            if (!r.Ok)
            {
                Notify($"\"{name}\" can't start: {r.Why ?? "the site didn't take it."}");
                sync.RunChanged();
                return;
            }
            notice = null;
            later.Remove(runId);
            laterVersion++;
            // Asked a moment ago: something may have come up meanwhile (combat, say). Then it's in hand, paused.
            var now = engine.CanStart(file, overRunInHand: true);
            engine.Start(file, now == null ? null : $"It couldn't start yet: {now} Resume when it can.");
            sync.RunChanged();
            Changed?.Invoke();
        });
    }

    /// <summary>
    /// The first inbox after loading, and after each character you log in with: the run this plugin had in hand (<see cref="RunStore"/>), if the
    /// site still has it going, is picked up again, paused; one the site can't hand back is said to be stopped.
    /// Runs taken by another install are left alone, and so is one another of your characters is carrying out
    /// (another game client on this PC shares the plugin's folder: only that client picks it up).
    /// </summary>
    private void PickUp(IReadOnlyList<ActiveRun> active)
    {
        if (engine.Active || runs.PickUp(sync.Character?.Key, active.Select(a => (a.Id, a.TakenKey)).ToList(), engine.PutListsBack) is not { } mine) return;
        var run = active.First(a => a.Id == mine);
        if (run.File is { } file && file.Guid == mine)
        {
            engine.Adopt(file, run.Progress, run.TakenKey);
            sync.RunChanged();
            Changed?.Invoke();
            return;
        }
        if (runs.Get(mine) is { } left) engine.PutListsBack(mine, left);
        // The site didn't send the run itself: it can't be carried on, so the site hears it's stopped.
        var message = "Stopped: the plugin was reloaded and couldn't pick the run up again. To carry on, open it on the site and press Carry on in a new run: it does what's left, counted from your bags.";
        JsonObject? progress = null;
        if (run.Progress is { } p) progress = (p with { Status = RunStatus.Stopped, Message = message, UpdatedAt = DateTime.UtcNow }).ToJson();
        sync.QueueFinal(mine, run.Name ?? mine.ToString(), RunStatus.Stopped, progress, run.TakenKey);
        runs.Forget(mine);
    }

    /// <summary>
    /// Deletes a run on the site, then here: one waiting in the inbox, or the one that ended here (one still in
    /// hand is stopped first). The window asks you before.
    /// </summary>
    public void Delete(Guid runId)
    {
        var ended = engine.File is { } file && file.Guid == runId ? file : null;
        if (ended != null && engine.Active)
        {
            Notify("Stop the run before deleting it.");
            return;
        }
        if (Starting == runId)
        {
            Notify("That run is being taken from the site. Wait a moment.");
            return;
        }
        if (Deleting != null)
        {
            Notify("Another run is being deleted. Wait a moment.");
            return;
        }
        var name = ended?.Name ?? sync.Waiting.FirstOrDefault(w => w.Id == runId).Name ?? sync.History.FirstOrDefault(h => h.Id == runId)?.Name ?? "The run";
        Deleting = runId;
        notice = $"Deleting \"{name}\"…";
        NoticeIsProblem = false;
        Changed?.Invoke();
        sync.Delete(runId, ended != null ? engine.RunKey ?? sync.Character?.Key : sync.Character?.Key, r =>
        {
            Deleting = null;
            if (!r.Ok)
            {
                Notify($"\"{name}\" couldn't be deleted: {r.Why ?? "the site didn't answer."}");
                return;
            }
            notice = null;
            if (later.Remove(runId)) laterVersion++;
            engine.Forget(runId);
            runs.Forget(runId);
            Changed?.Invoke();
        });
    }

    /// <summary>
    /// Run again (History): a new run with the steps of one that ended, each line's need counted from what your
    /// bags hold now, sent to this plugin's inbox (Home) to start like any. <paramref name="sent"/> runs once
    /// it's there.
    /// </summary>
    public void RunAgain(Guid runId, Action? sent = null)
    {
        var name = sync.History.FirstOrDefault(h => h.Id == runId)?.Name ?? "The run";
        if (Remaking != null)
        {
            Notify("Another run is being made again. Wait a moment.");
            return;
        }
        if (!Services.ClientState.IsLoggedIn || Services.Objects.LocalPlayer == null)
        {
            Notify($"\"{name}\" can't be run again yet: log in first, so the plugin can count what your bags hold.");
            return;
        }
        Remaking = runId;
        notice = $"Making \"{name}\" again…";
        NoticeIsProblem = false;
        Changed?.Invoke();
        var also = string.Empty;
        sync.RunAgain(runId, file =>
        {
            also = Core.RunAgain.TopUpWords(Core.RunAgain.TopUp(file, InGame.BagCount, InGame.RecipeIngredients), InGame.ItemName);
            return Core.RunAgain.Make(file, Guid.NewGuid(), DateTime.UtcNow, InGame.BagCount, InGame.RecipeIngredients);
        }, (r, again) =>
        {
            Remaking = null;
            if (!r.Ok || again == null)
            {
                Notify($"\"{name}\" couldn't be run again: {r.Why ?? "the site didn't answer."}");
                return;
            }
            notice = $"\"{again.Name}\" is in Home, its amounts counted from your bags: start it there.{also}";
            NoticeIsProblem = false;
            noticeUntil = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            Changed?.Invoke();
            sent?.Invoke();
        });
    }

    /// <summary>
    /// Tries again what failed: one step, or every one (null). In the run in hand, right there; for one that has ended, in a
    /// new run of just those steps, made on the site and started.
    /// </summary>
    public void Retry(string? stepId)
    {
        if (engine.Active)
        {
            if (engine.Retry(stepId) is { } not) Notify($"Not tried again: {not}");
            return;
        }
        if (Starting != null || Deleting != null || Remaking != null)
        {
            Notify("Another run is being made, taken or deleted. Wait a moment.");
            return;
        }
        if (engine.File is not { } from || engine.RetryRun(stepId) is not { } again)
        {
            Notify("There are no failed steps to retry.");
            return;
        }
        if (engine.CanStart(again) is { } why)
        {
            Notify($"Not tried again: {why}");
            return;
        }
        Remaking = from.Guid;
        notice = $"Making a new run of what failed in \"{from.Name}\"…";
        NoticeIsProblem = false;
        Changed?.Invoke();
        sync.SendAgain(from.Guid, again, r =>
        {
            Remaking = null;
            if (!r.Ok)
            {
                Notify($"What failed couldn't be tried again: {r.Why ?? "the site didn't answer."}");
                return;
            }
            // (Another run started meanwhile, or combat, say: it waits in Home like any other.)
            if (Starting != null || engine.CanStart(again) is not null)
            {
                Notify($"\"{again.Name}\" is in Home: start it there.");
                return;
            }
            Claim(again, again.Name);
        });
    }

    public void Pause() => engine.Pause("Paused by you.");

    /// <summary>Carries on after a pause (the step starts again), or lets a held click or question go.</summary>
    public void Resume() => engine.Resume();

    public void Stop() => engine.Stop("Stopped by you.");

    /// <summary>The run buys at any price from now on (<see cref="RunEngine.BuyAtAnyPrice"/>); a paused run carries on.</summary>
    public void BuyAtAnyPrice()
    {
        engine.BuyAtAnyPrice();
        if (engine.Status == RunStatus.Paused) engine.Resume();
    }

    public void SkipStep() => engine.Skip();

    /// <summary>Gathers what can be of what a market step would go past the gil agreed for (<see cref="RunEngine.GatherInsteadOfBuying"/>). Returns why not, or null.</summary>
    public string? GatherInstead() => engine.GatherInsteadOfBuying();

    /// <summary>An item's name, as the game has it.</summary>
    public static string ItemName(uint id) => InGame.ItemName(id);

    /// <summary>Leaves a waiting run for after the others.</summary>
    public void Later(Guid runId)
    {
        later.Remove(runId);
        later.Add(runId);
        laterVersion++;
        Changed?.Invoke();
    }

    /// <summary>Checks each helper again: installed, its version, and whether its IPC answers.</summary>
    public void CheckHelpers()
    {
        var list = new List<HelperStatus>();
        HelperStatus Make(string name, string internalName, bool needed, HelperState state, string? version, (int Answered, int Asked) probe, string what, string? note, string calls)
        {
            var found = state == HelperState.Running;
            return new(name, needed, found, version, HelperCheck.Judge(found, probe.Answered, probe.Asked), what, note) { InternalName = internalName, Calls = calls, State = state };
        }

        var a = engine.Artisan;
        var aState = a.State;
        var aFound = aState == HelperState.Running;
        list.Add(Make(HelperNames.Artisan, Artisan.InternalName, true, aState, a.Version, aFound ? a.Probe() : (0, 1),
            "Crafts each recipe the set number of times (its Endurance mode); the plugin watches your bags.",
            null, Artisan.Calls));

        var g = engine.GatherBuddy;
        var gState = g.State;
        var gFound = gState == HelperState.Running;
        var lists = gFound ? g.ListsWay : ListsWay.ByHand;
        list.Add(Make(HelperNames.GatherBuddy, GatherBuddy.InternalName, true, gState, g.PluginVersion, gFound ? g.Probe() : (0, 1),
            "Gathers each run's materials with auto-gather, timed nodes and all; the plugin watches your bags.",
            !gFound ? null
            : lists == ListsWay.Ipc ? "Its IPC takes lists: each run gets its own auto-gather list (your own lists are turned off meanwhile, and back on after)."
            : lists == ListsWay.Direct ? "Its IPC has no list calls the plugin uses, so the plugin makes each run's auto-gather list in GatherBuddy Reborn directly (your own lists are turned off meanwhile, and back on after). Should an update of it change that, the run asks you to import the list instead."
            : "Its lists couldn't be reached (its IPC has no list calls the plugin uses, and reaching them directly didn't work: see /xllog): for each gathering step you import the run's list (Import from TeamCraft), then the plugin turns auto-gather on and watches your bags.", GatherBuddy.Calls));

        var n = engine.Nav;
        var nState = n.State;
        var nFound = nState == HelperState.Running;
        var nProbe = nFound ? n.Probe() : (Answered: 0, Asked: 1);
        list.Add(Make(n.Name, n.Name, true, nState, n.Version, nProbe,
            "Walks to vendors, bells and market boards (GatherBuddy Reborn walks with it too, or with the one its settings name).",
            WalkWith.Note(Plugins.State(HelperNames.MappingTheRealm), Plugins.State(HelperNames.Vnavmesh), nProbe.Answered > 0), Navigator.Calls));

        var l = engine.Travel;
        var lState = l.State;
        var lFound = lState == HelperState.Running;
        list.Add(Make(HelperNames.Lifestream, Lifestream.InternalName, true, lState, l.Version, lFound ? l.Probe() : (0, 1),
            "Teleports, the aethernet, and other worlds' market boards (and back home).",
            null, Lifestream.Calls));

        var r = engine.AutoRetainer;
        var rState = r.State;
        var rFound = rState == HelperState.Running;
        list.Add(Make(HelperNames.AutoRetainer, AutoRetainer.InternalName, false, rState, r.Version, rFound ? r.Probe() : (0, 1),
            "Held while a run goes, so it doesn't open retainers meanwhile; names your retainers.",
            r.NotHere ? "It isn't running in this game window (with two open, it runs in one only), so there's nothing to hold here."
            : "It has no IPC to take things from retainers or give things to them: the plugin does that at the bell itself.", AutoRetainer.Calls));

        var t = allagan;
        var tState = t.State;
        var tFound = tState == HelperState.Running;
        list.Add(Make(HelperNames.AllaganTools, AllaganTools.InternalName, false, tState, t.Version, tFound ? t.Probe() : (0, 1),
            "What your retainers hold, without opening each, so the site plans around it.",
            null, AllaganTools.Calls));

        Helpers = list;
        helpersAt = DateTime.UtcNow;
        Changed?.Invoke();
    }

    private DateTime helpersAt;

    /// <summary>Links to the site afresh, with the token in the settings (and the inbox is asked at once).</summary>
    public void Refresh()
    {
        // Linked again (even with the same token: a link the site turned down is tried afresh).
        sync.Relinked();
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------------------------------------
    // Every frame.

    private int engineSeen = -1;
    private int syncSeen = -1;

    private RunStatus lastStatus;

    public void Tick()
    {
        Safely(engine.Tick, "Gil Ledger's run failed");
        Safely(sync.Tick, "Gil Ledger couldn't keep in step with the site");
        Safely(StartLater, "Gil Ledger couldn't start the next run");
        if (pluginsChanged)
        {
            // A helper turned on, off, installed or updated: said at once, not at the next 30 s check.
            pluginsChanged = false;
            Plugins.Forget();
            CheckHelpers();
        }
        else if (DateTime.UtcNow - helpersAt > TimeSpan.FromSeconds(30) && !engine.Active) CheckHelpers();
        if (engine.Version != engineSeen || sync.Version != syncSeen)
        {
            engineSeen = engine.Version;
            syncSeen = sync.Version;
            Changed?.Invoke();
        }
    }

    /// <summary>A run just finished (done): the one you said "after this run" to starts (the site asked first).</summary>
    private void StartLater()
    {
        var status = engine.File != null ? engine.Status : RunStatus.Accepted;
        var justDone = status == RunStatus.Done && lastStatus != RunStatus.Done;
        lastStatus = status;
        if (!justDone || Starting != null) return;
        if (RunPickup.NextLater(sync.Waiting.Select(w => w.Id), later) is { } next)
        {
            var name = sync.Waiting.First(w => w.Id == next).Name;
            engine.Say(HelperNames.Ledger, $"Next: \"{name}\", as you asked.");
            Start(next);
        }
    }

    private static void Safely(Action a, string what)
    {
        try
        {
            a();
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, what);
        }
    }

    private void OnChat(Dalamud.Game.Chat.IHandleableChatMessage message)
    {
        try
        {
            if (message.LogKind == XivChatType.TellIncoming) engine.Tell();
        }
        catch (Exception ex)
        {
            Services.Log.Debug(ex, "Gil Ledger couldn't read a chat message");
        }
    }

    private void Notify(string words)
    {
        notice = words;
        NoticeIsProblem = true;
        noticeUntil = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        Services.Chat.PrintError(words, "Gil Ledger");
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Safely(() => Services.Chat.ChatMessage -= OnChat, "Gil Ledger couldn't stop listening to chat");
        Safely(() => Services.PluginInterface.ActivePluginsChanged -= OnPluginsChanged, "Gil Ledger couldn't stop listening for plugins");
        // A run in hand is left paused ("The plugin was unloaded."), and the site hears so (2 s at most): it's
        // picked up again when the plugin loads.
        Safely(() =>
        {
            if (engine.Unload() is { } last) sync.QueueFinal(last.File, last.Progress, engine.RunKey);
            sync.FlushOnUnload(TimeSpan.FromSeconds(2));
        }, "Gil Ledger couldn't pause the run while unloading");
        Safely(engine.Dispose, "Gil Ledger couldn't let go of the run's helpers");
        Safely(BoardListings.Unhook, "Gil Ledger couldn't stop listening to the market board");
        Safely(sync.Dispose, "Gil Ledger couldn't close its link to the site");
    }
}
