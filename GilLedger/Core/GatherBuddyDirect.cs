using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace GilLedger.Core;

/// <summary>
/// GatherBuddy Reborn's auto-gather lists, reached directly in its loaded code, for the versions whose IPC has no
/// lists (upstream: its maintainers turned down list IPC in pull request 638; on 8 Dec 2026 they added their own
/// gathering IPC, AutoGather.StartList with a temporary list, which this plugin doesn't use yet).
/// Does what its Auto-Gather tab's buttons do, through the same methods, so its own saving and checks run.
/// Every call throws when something isn't where it was (another version): the caller catches that
/// (<see cref="IpcGuard"/>) and falls back to the list by hand. No Dalamud or game references, so it's tested.
/// </summary>
/// <remarks>
/// What's used, checked in 7.5.8.9 (FFXIV-CombatReborn/GatherBuddyReborn, commit 24f24fd, 28 Nov 2026) and in its
/// built GatherBuddyReborn.dll, and unchanged in 7.5.8.30 (commit cde1b8f, 22 Dec 2026); all still there in
/// 7.5.8.36, with which runs have gathered in the game, and in main's code of 28 Dec 2026 (commit 6eea0d0, 7.5.8.37 out by then):
/// <list type="bullet">
/// <item><c>GatherBuddy.GatherBuddy</c>: static <c>AutoGather</c> (its <c>AutoGather.AutoGather</c>), whose private
/// <c>_plugin</c> is the plugin, whose internal field <c>AutoGatherListsManager</c> is the lists; static
/// <c>GameData</c>, whose <c>Gatherables</c> and <c>Fishes</c> are item id → the item (FrozenDictionary&lt;uint, …&gt;).</item>
/// <item><c>AutoGather.Lists.AutoGatherListsManager</c>: <c>Lists</c>, <c>AddList(list, folder)</c> (saves),
/// <c>DeleteList(list)</c>, <c>ToggleList(list)</c> (with its perception and bait checks, which may refuse).</item>
/// <item><c>AutoGather.Lists.AutoGatherList</c>: a new one is off; <c>Name</c>, <c>Description</c>,
/// <c>Enabled</c>, <c>Add(item, quantity)</c>. A quantity is how many to own in all, as a run line's need.</item>
/// </list>
/// </remarks>
public sealed class GatherBuddyDirect
{
    public const string AssemblyName = "GatherBuddyReborn";

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic;
    private readonly Func<IEnumerable<Assembly>> loaded;

    /// <param name="loaded">Where to look (tests hand in their own); by default every assembly loaded.</param>
    public GatherBuddyDirect(Func<IEnumerable<Assembly>>? loaded = null) =>
        this.loaded = loaded ?? (() => AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name == AssemblyName));

    private sealed record Found(object Manager, object GameData, Type ListType);

    /// <summary>The lists (name → on). Where two have one name, the first.</summary>
    public Dictionary<string, bool> Lists()
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var list in All(Find())) result.TryAdd(NameOf(list), EnabledOf(list));
        return result;
    }

    /// <summary>
    /// Makes the list (off), in place of any of that name: item → how many to own. How many items it took (those it
    /// knows how to gather); none taken, no list made.
    /// </summary>
    public int SetList(string name, IReadOnlyDictionary<uint, uint> items, string description)
    {
        var f = Find();
        var list = Activator.CreateInstance(f.ListType) ?? throw Missing("a new AutoGatherList");
        Set(list, "Name", name);
        Set(list, "Description", description);
        var add = f.ListType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .FirstOrDefault(m => m.Name == "Add" && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType == typeof(uint))
            ?? throw Missing("AutoGatherList.Add");
        var gatherables = Get(f.GameData, "Gatherables");
        var fishes = Get(f.GameData, "Fishes");
        var added = 0;
        foreach (var (id, quantity) in items)
        {
            var item = Lookup(gatherables, id) ?? Lookup(fishes, id);
            if (item != null && Invoke(add, list, item, quantity) is true) added++;
        }
        if (added == 0) return 0;
        foreach (var old in Named(f, name)) Call(f.Manager, "DeleteList", old);
        Call(f.Manager, "AddList", list, null);
        return added;
    }

    /// <summary>Turns the list on or off (the first of that name): whether it now is (false: not found, or refused by its checks).</summary>
    public bool SetListEnabled(string name, bool enabled)
    {
        var f = Find();
        var list = Named(f, name).FirstOrDefault();
        if (list == null) return false;
        if (EnabledOf(list) != enabled) Call(f.Manager, "ToggleList", list);
        return EnabledOf(list) == enabled;
    }

    /// <summary>Deletes every list of that name: whether there was one.</summary>
    public bool DeleteList(string name)
    {
        var f = Find();
        var named = Named(f, name);
        foreach (var list in named) Call(f.Manager, "DeleteList", list);
        return named.Count > 0;
    }

    /// <summary>
    /// The item auto-gather is after now (its <c>_activeItemList</c>'s <c>_currentItem</c>, a <c>GatherTarget</c>), or
    /// null when it's after none. Its IPC doesn't say.
    /// </summary>
    public uint? Target()
    {
        var auto = Static(MainType(Newest()), "AutoGather") ?? throw Missing("GatherBuddy.AutoGather (not started yet?)");
        var list = Field(auto, "_activeItemList") ?? throw Missing("AutoGather._activeItemList");
        var item = Field(list, "_currentItem") is { } target ? Get(target, "Item") : null;
        return item != null && Get(item, "ItemId") is uint and not 0 and var id ? id : null;
    }

    // ---- finding it ----------------------------------------------------------------------------------------

    /// <summary>
    /// The loaded GatherBuddy Reborn's lists and game data. Only the newest load: an update or a reload leaves the
    /// old one behind for a while, and its lists are no longer the ones saved.
    /// </summary>
    private Found Find()
    {
        var assembly = Newest();
        var main = MainType(assembly);
        var auto = Static(main, "AutoGather") ?? throw Missing("GatherBuddy.AutoGather (not started yet?)");
        var plugin = Field(auto, "_plugin") ?? throw Missing("AutoGather._plugin");
        var manager = Field(plugin, "AutoGatherListsManager") ?? throw Missing("GatherBuddy.AutoGatherListsManager");
        var data = Static(main, "GameData") ?? throw Missing("GatherBuddy.GameData");
        var listType = assembly.GetType("GatherBuddy.AutoGather.Lists.AutoGatherList") ?? throw Missing("AutoGatherList");
        return new Found(manager, data, listType);
    }

    private Assembly Newest() => loaded().LastOrDefault() ?? throw new InvalidOperationException($"{AssemblyName} isn't loaded.");

    private static Type MainType(Assembly assembly) => assembly.GetType("GatherBuddy.GatherBuddy") ?? throw Missing("GatherBuddy.GatherBuddy");

    private static IEnumerable<object> All(Found f) =>
        (Get(f.Manager, "Lists") as IEnumerable ?? throw Missing("AutoGatherListsManager.Lists")).Cast<object>();

    private static List<object> Named(Found f, string name) => All(f).Where(l => NameOf(l) == name).ToList();

    private static string NameOf(object list) => Get(list, "Name") as string ?? string.Empty;

    private static bool EnabledOf(object list) => Get(list, "Enabled") is true;

    /// <summary>An item by id from one of its tables (a dictionary of some kind), or null.</summary>
    private static object? Lookup(object? table, uint id)
    {
        switch (table)
        {
            case null:
                return null;
            case IDictionary d:
                return d.Contains(id) ? d[id] : null;
        }
        var tryGet = table.GetType().GetMethods().FirstOrDefault(m => m.Name == "TryGetValue" && m.GetParameters().Length == 2)
            ?? throw Missing("TryGetValue on its item table");
        var args = new object?[] { id, null };
        return Invoke(tryGet, table, args) is true ? args[1] : null;
    }

    // ---- reflection, unwrapped -----------------------------------------------------------------------------

    private static InvalidOperationException Missing(string what) =>
        new($"{AssemblyName}: {what} wasn't found (another version?); the list has to be imported by hand.");

    private static object? Static(Type type, string name) =>
        (type.GetProperty(name, Any | BindingFlags.Static) ?? throw Missing($"{type.Name}.{name}")).GetValue(null);

    private static object? Field(object target, string name) =>
        (target.GetType().GetField(name, Any | BindingFlags.Instance) ?? throw Missing($"{target.GetType().Name}.{name}")).GetValue(target);

    private static object? Get(object target, string name) =>
        (target.GetType().GetProperty(name, Any | BindingFlags.Instance) ?? throw Missing($"{target.GetType().Name}.{name}")).GetValue(target);

    private static void Set(object target, string name, object value) =>
        (target.GetType().GetProperty(name, Any | BindingFlags.Instance) ?? throw Missing($"{target.GetType().Name}.{name}")).SetValue(target, value);

    private static void Call(object target, string name, params object?[] args)
    {
        var method = target.GetType().GetMethods(Any | BindingFlags.Instance)
            .FirstOrDefault(m => m.Name == name && m.GetParameters().Length == args.Length)
            ?? throw Missing($"{target.GetType().Name}.{name}");
        Invoke(method, target, args);
    }

    private static object? Invoke(MethodInfo method, object target, params object?[] args)
    {
        try
        {
            return method.Invoke(target, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
    }
}
