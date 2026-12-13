using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin;
using GilLedger.Core;

namespace GilLedger.Game;

/// <summary>
/// Installs a helper plugin from its repository, as Questionable's setup does (through ECommons' DalamudReflector):
/// Dalamud has no API for it, so its own internals are reached by name. The repository goes into Dalamud's
/// Custom Plugin Repositories (and is saved), then Dalamud's plugin manager installs the plugin from it. Only ever
/// on your click. Should an update of Dalamud move these, each step says so and the Plugins tab's other buttons
/// (Dalamud's settings and installer) still work.
/// </summary>
internal static class PluginInstaller
{
    /// <summary>Dalamud's own list of plugins (the official repository).</summary>
    public const string MainRepo = "https://kamori.goats.dev/Plugin/PluginMaster";

    private static Assembly Dalamud => Services.PluginInterface.GetType().Assembly;

    /// <summary>One install or repository at a time (two plugins can share a repository).</summary>
    private static readonly SemaphoreSlim One = new(1, 1);

    /// <summary>A method's arguments: those named, the rest their defaults (Dalamud adds optional ones now and then).</summary>
    private static object?[] Args(MethodBase m, IReadOnlyDictionary<string, object?> named) =>
        m.GetParameters().Select(p => p.Name != null && named.TryGetValue(p.Name, out var v) ? v
            : p.HasDefaultValue ? p.DefaultValue : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();

    /// <summary>The plugins in a repository's list (Dalamud's manifests for them), read afresh as Dalamud's installer reads it.</summary>
    private static async Task<List<object>> PluginMaster(string url)
    {
        var repo = Activator.CreateInstance(Dalamud.GetType("Dalamud.Plugin.Internal.Types.PluginRepository", true)!,
            Service("Dalamud.Networking.Http.HappyHttpClient"), url, true)!;
        var reload = repo.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).First(m => m.Name == "ReloadAsync");
        if (reload.Invoke(repo, Args(reload, new Dictionary<string, object?>())) is Task t) await t.ConfigureAwait(false);
        return (Member(repo, "PluginMaster") as IEnumerable)?.Cast<object>().ToList() ?? new List<object>();
    }

    private static object Service(string type) =>
        Dalamud.GetType("Dalamud.Service`1", true)!.MakeGenericType(Dalamud.GetType(type, true)!)
            .GetMethod("Get", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)
        ?? throw new InvalidOperationException($"Dalamud's {type} isn't there.");

    private static object? Member(object o, string name)
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var t = o.GetType();
        return t.GetProperty(name, all)?.GetValue(o) ?? t.GetField(name, all)?.GetValue(o);
    }

    private static IList RepoList() =>
        Member(Service("Dalamud.Configuration.Internal.DalamudConfiguration"), "ThirdRepoList") as IList
        ?? throw new InvalidOperationException("Dalamud's list of custom repositories isn't there.");

    /// <summary>The repository is in Dalamud's Custom Plugin Repositories (false when that can't be read).</summary>
    public static bool HasRepo(string url)
    {
        try
        {
            foreach (var r in RepoList())
                if (HelperRepos.Same(Member(r, "Url") as string, url)) return true;
        }
        catch (Exception ex)
        {
            Services.Log.Debug(ex, "Gil Ledger: Dalamud's custom repositories couldn't be read");
        }
        return false;
    }

    /// <summary>Adds the repository to Dalamud's Custom Plugin Repositories (turned on), saves Dalamud's settings and reloads its plugin lists.</summary>
    public static async Task AddRepo(string url)
    {
        await One.WaitAsync().ConfigureAwait(false);
        try
        {
            await AddRepoOnce(url).ConfigureAwait(false);
        }
        finally
        {
            One.Release();
        }
    }

    private static async Task AddRepoOnce(string url)
    {
        // Dalamud's settings window reads the list on the game's thread: change it there.
        await Services.Framework.RunOnFrameworkThread(() =>
        {
            if (HasRepo(url)) return;
            var setting = Activator.CreateInstance(Dalamud.GetType("Dalamud.Configuration.ThirdPartyRepoSettings", true)!)!;
            setting.GetType().GetProperty("Url")!.SetValue(setting, url);
            setting.GetType().GetProperty("IsEnabled")!.SetValue(setting, true);
            RepoList().Add(setting);
            var config = Service("Dalamud.Configuration.Internal.DalamudConfiguration");
            config.GetType().GetMethod("QueueSave", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)!.Invoke(config, null);
            Services.Log.Information($"Gil Ledger: added {url} to Dalamud's custom plugin repositories");
        }).ConfigureAwait(false);
        var manager = Service("Dalamud.Plugin.Internal.PluginManager");
        var reload = manager.GetType().GetMethod("SetPluginReposFromConfigAsync", BindingFlags.Public | BindingFlags.Instance);
        if (reload?.Invoke(manager, Args(reload, new Dictionary<string, object?> { ["notify"] = true })) is Task t)
            await t.ConfigureAwait(false);
    }

    /// <summary>
    /// Installs <paramref name="internalName"/> from <paramref name="repoUrl"/> (null: Dalamud's own list), adding the
    /// repository first. Returns why not (a sentence or two), or null once it's installed and loaded.
    /// </summary>
    public static async Task<string?> Install(string internalName, string? repoUrl)
    {
        await One.WaitAsync().ConfigureAwait(false);
        try
        {
            if (repoUrl != null) await AddRepoOnce(repoUrl).ConfigureAwait(false);
            // The plugin's entry in its repository's list.
            var manifest = (await PluginMaster(repoUrl ?? MainRepo).ConfigureAwait(false))
                .FirstOrDefault(m => string.Equals(Member(m, "InternalName") as string, internalName, StringComparison.OrdinalIgnoreCase));
            if (manifest == null) return "Its repository's list doesn't have it. Install it from Dalamud's installer instead.";
            var manager = Service("Dalamud.Plugin.Internal.PluginManager");
            var install = manager.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name == "InstallPluginAsync").OrderBy(m => m.GetParameters().Length).FirstOrDefault();
            if (install == null) return "This version of Dalamud can't be asked to install plugins. Install it from Dalamud's installer instead.";
            var args = Args(install, new Dictionary<string, object?> { ["repoManifest"] = manifest, ["useTesting"] = false, ["reason"] = PluginLoadReason.Installer });
            if (install.Invoke(manager, args) is not Task task) return "Dalamud didn't start installing it. Install it from Dalamud's installer instead.";
            await task.ConfigureAwait(false);
            var local = task.GetType().GetProperty("Result")?.GetValue(task);
            return local != null && Member(local, "IsLoaded") is true ? null : "It was installed but didn't load. Dalamud's installer says why.";
        }
        catch (Exception ex)
        {
            Services.Log.Warning(ex, $"Gil Ledger: installing {internalName} failed");
            var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
            return $"Dalamud said \"{inner.Message.TrimEnd('.')}\". Install it from Dalamud's installer instead.";
        }
        finally
        {
            One.Release();
        }
    }
}
