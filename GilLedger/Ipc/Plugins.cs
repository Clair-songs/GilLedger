using System;
using System.Collections.Generic;
using System.Linq;
using GilLedger.Core;
using GilLedger.Session;

namespace GilLedger.Ipc;

/// <summary>
/// Where another plugin stands, by its internal name, from Dalamud's list: missing, turned off, held back
/// for an update, or loaded; and its version. Checked before any of its IPC is called, so a missing plugin
/// is told apart from one turned off, and from one that failed. The list (every installed plugin, loaded
/// or not) is read at most every 2 seconds (the window asks every frame), and afresh when Dalamud says a
/// plugin was loaded or unloaded (<see cref="Forget"/>).
/// </summary>
public static class Plugins
{
    private static readonly Dictionary<string, (DateTime Until, HelperState State, string? Version)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Loaded: its IPC can be asked.</summary>
    public static bool Loaded(string internalName) => Read(internalName).State == HelperState.Running;

    public static HelperState State(string internalName) => Read(internalName).State;

    /// <summary>"4.0.5.21", or null when it isn't installed.</summary>
    public static string? Version(string internalName) => Read(internalName).Version;

    /// <summary>Reads the list again next time (a plugin was loaded, unloaded, installed or removed).</summary>
    public static void Forget() => Known.Clear();

    private static (HelperState State, string? Version) Read(string internalName)
    {
        var now = DateTime.UtcNow;
        if (Known.TryGetValue(internalName, out var k) && now < k.Until) return (k.State, k.Version);
        var state = HelperState.Missing;
        string? version = null;
        try
        {
            // A plugin can be there twice (a dev copy and the installed one): the loaded one counts.
            var p = Services.PluginInterface.InstalledPlugins
                .Where(p => string.Equals(p.InternalName, internalName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.IsLoaded)
                .FirstOrDefault();
            state = HelperCheck.StateOf(p != null, p?.IsLoaded == true, p != null && (p.IsOutdated || p.IsBanned || p.IsDecommissioned));
            version = p?.Version.ToString();
        }
        catch (Exception)
        {
            state = HelperState.Missing;
        }
        Known[internalName] = (now + TimeSpan.FromSeconds(2), state, version);
        return (state, version);
    }

    /// <summary>A guard for one plugin's calls, logging each call's first failure (at debug: a missing plugin is normal).</summary>
    public static IpcGuard Guard(string plugin) => new(plugin, (ex, what) => Services.Log.Debug(ex, what));
}
