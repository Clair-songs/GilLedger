using System.Collections.Generic;
using GilLedger.Core;
using GilLedger.Session;
using Dalamud.Plugin.Ipc;

namespace GilLedger.Ipc;

/// <summary>How GatherBuddy Reborn's auto-gather lists are reached.</summary>
public enum ListsWay
{
    /// <summary>Its IPC has lists (the fork).</summary>
    Ipc,

    /// <summary>In its loaded code (<see cref="GatherBuddyDirect"/>).</summary>
    Direct,

    /// <summary>Neither: each run's list is imported by you.</summary>
    ByHand,
}

/// <summary>
/// GatherBuddy Reborn (FFXIV-CombatReborn/GatherBuddyReborn), through its IPC: its auto-gather, and
/// (where its IPC has them) its auto-gather lists. Every call is wrapped (<see cref="IpcGuard"/>).
/// Framework thread.
/// </summary>
/// <remarks>
/// Its IPC is <c>GatherBuddy/Plugin/GatherBuddyIpc.cs</c>, each method published by its own EzIPC as
/// <c>GatherBuddyReborn.Name</c> (<c>GatherBuddy/Plugin/EzIpc.cs</c>, the prefix its InternalName).
/// <para>Upstream (main, commit a204f2f, 20 Sep 2026; its IpcVersion 2): <c>Version</c> → int,
/// <c>Identify</c> (string) → uint, <c>IsAutoGatherEnabled</c> → bool, <c>GetAutoGatherStatusText</c> →
/// string, <c>SetAutoGatherEnabled</c> (bool), <c>IsAutoGatherWaiting</c> → bool. No lists: auto-gather
/// gathers whatever lists are enabled in its own window.</para>
/// <para>HenryBaylis/GatherBuddyReborn, branch <c>feature/autogather-list-ipc</c> (commit 240b220, 28 Sep
/// 2026; IpcVersion 5) adds the lists: <c>GetAutoGatherLists</c> → Dictionary&lt;string, bool&gt; (name →
/// enabled), <c>GetAutoGatherListItems</c> (string) → Dictionary&lt;uint, uint&gt;, <c>SetAutoGatherList</c>
/// (string name, Dictionary&lt;uint, uint&gt; item → quantity, string? description) → int added (makes the
/// list, disabled, or replaces its items), <c>SetAutoGatherListEnabled</c> (string, bool) → bool,
/// <c>DeleteAutoGatherList</c> (string) → bool. A list's quantity is how many to own in all
/// (<c>AutoGather.Gather.cs</c>: it gathers while <c>GetTotalCount() &lt; Quantity</c>), the same as a run
/// line's <c>need</c>.</para>
/// Which one is installed is found by asking <c>GetAutoGatherLists</c>: answered, the lists are used;
/// not, the same is done directly in its loaded code (<see cref="GatherBuddyDirect"/>); and when that fails too
/// (another version), the list by hand (DETAILS.md, "Gathering").
/// </remarks>
public sealed class GatherBuddy
{
    public const string InternalName = "GatherBuddyReborn";

    private readonly IpcGuard guard = Plugins.Guard(HelperNames.GatherBuddy);

    /// <summary>Its lists reached directly; a failure there is logged as a warning (the run falls back to the list by hand).</summary>
    private readonly GatherBuddyDirect direct = new();

    private readonly IpcGuard directGuard = new($"{HelperNames.GatherBuddy} (lists, directly)", (ex, what) => Services.Log.Warning(ex, what));
    private readonly ICallGateSubscriber<bool> isEnabled;
    private readonly ICallGateSubscriber<string> statusText;
    private readonly ICallGateSubscriber<bool, object> setEnabled;
    private readonly ICallGateSubscriber<bool> isWaiting;
    private readonly ICallGateSubscriber<Dictionary<string, bool>> getLists;
    private readonly ICallGateSubscriber<string, Dictionary<uint, uint>, string?, int> setList;
    private readonly ICallGateSubscriber<string, bool, bool> setListEnabled;
    private readonly ICallGateSubscriber<string, bool> deleteList;

    public GatherBuddy()
    {
        var pi = Services.PluginInterface;
        isEnabled = pi.GetIpcSubscriber<bool>("GatherBuddyReborn.IsAutoGatherEnabled");
        statusText = pi.GetIpcSubscriber<string>("GatherBuddyReborn.GetAutoGatherStatusText");
        setEnabled = pi.GetIpcSubscriber<bool, object>("GatherBuddyReborn.SetAutoGatherEnabled");
        isWaiting = pi.GetIpcSubscriber<bool>("GatherBuddyReborn.IsAutoGatherWaiting");
        getLists = pi.GetIpcSubscriber<Dictionary<string, bool>>("GatherBuddyReborn.GetAutoGatherLists");
        setList = pi.GetIpcSubscriber<string, Dictionary<uint, uint>, string?, int>("GatherBuddyReborn.SetAutoGatherList");
        setListEnabled = pi.GetIpcSubscriber<string, bool, bool>("GatherBuddyReborn.SetAutoGatherListEnabled");
        deleteList = pi.GetIpcSubscriber<string, bool>("GatherBuddyReborn.DeleteAutoGatherList");
    }

    public static string Calls => "SetAutoGatherEnabled · IsAutoGatherEnabled · IsAutoGatherWaiting · GetAutoGatherStatusText; lists: GetAutoGatherLists · SetAutoGatherList · SetAutoGatherListEnabled · DeleteAutoGatherList, else its AutoGatherListsManager directly";

    public bool Installed => Plugins.Loaded(InternalName);

    /// <summary>Missing, turned off, held back for an update, or running.</summary>
    public HelperState State => Plugins.State(InternalName);

    public string? PluginVersion => Plugins.Version(InternalName);

    public bool? Enabled => guard.Call<bool?>("IsAutoGatherEnabled", () => isEnabled.InvokeFunc(), null);

    public bool SetEnabled(bool on) => guard.Do("SetAutoGatherEnabled", () => setEnabled.InvokeAction(on));

    /// <summary>Auto-gather is on but has nothing to gather now (a timed node's window not open), or null.</summary>
    public bool? Waiting => guard.Call<bool?>("IsAutoGatherWaiting", () => isWaiting.InvokeFunc(), null);

    /// <summary>What auto-gather says it's doing ("Gathering...", "Teleporting..."), or null.</summary>
    public string? Status => guard.Call<string?>("GetAutoGatherStatusText", () => statusText.InvokeFunc(), null);

    /// <summary>Its lists over IPC (name → enabled), or null when its IPC has none (upstream: it has its own gathering IPC instead, not used yet).</summary>
    private Dictionary<string, bool>? IpcLists => guard.Call<Dictionary<string, bool>?>("GetAutoGatherLists", () => getLists.InvokeFunc(), null);

    private bool ByIpc => IpcLists != null;

    /// <summary>Its auto-gather lists (name → enabled), over IPC or directly; null when neither works (the list goes by hand).</summary>
    public Dictionary<string, bool>? Lists => IpcLists ?? DirectLists;

    /// <summary>Its lists reached directly, or null.</summary>
    private Dictionary<string, bool>? DirectLists => Installed ? directGuard.Call<Dictionary<string, bool>?>("its lists", direct.Lists, null) : null;

    /// <summary>How its lists are reached: over IPC, directly, or not at all (by hand).</summary>
    public ListsWay ListsWay => ByIpc ? ListsWay.Ipc : DirectLists != null ? ListsWay.Direct : ListsWay.ByHand;

    /// <summary>Makes (or replaces the items of) a list, off: item → how many to own. How many items it took (-1: it couldn't be asked).</summary>
    public int SetList(string name, Dictionary<uint, uint> items, string description) => ByIpc
        ? guard.Call("SetAutoGatherList", () => setList.InvokeFunc(name, items, description), -1)
        : directGuard.Call("making a list", () => direct.SetList(name, items, description), -1);

    /// <summary>Whether the list now has that state (false: not found, refused by its checks, or not asked).</summary>
    public bool SetListEnabled(string name, bool enabled) => ByIpc
        ? guard.Call("SetAutoGatherListEnabled", () => setListEnabled.InvokeFunc(name, enabled), false)
        : directGuard.Call("turning a list on or off", () => direct.SetListEnabled(name, enabled), false);

    public bool DeleteList(string name) => ByIpc
        ? guard.Call("DeleteAutoGatherList", () => deleteList.InvokeFunc(name), false)
        : directGuard.Call("deleting a list", () => direct.DeleteList(name), false);

    /// <summary>The item auto-gather is after now, read directly (its IPC doesn't say), or null.</summary>
    public uint? Target => Installed ? directGuard.Call<uint?>("the item it's after", direct.Target, null) : null;

    public (int Answered, int Asked) Probe()
    {
        guard.Reset();
        directGuard.Reset();
        var answered = 0;
        if (Enabled != null) answered++;
        if (Waiting != null) answered++;
        if (Status != null) answered++;
        return (answered, 3);
    }
}
