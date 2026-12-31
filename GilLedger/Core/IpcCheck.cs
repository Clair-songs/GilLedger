using System;
using System.Collections.Generic;

namespace GilLedger.Session
{
    /// <summary>How well a helper's IPC answered when last checked.</summary>
    public enum HelperIpc
    {
        /// <summary>Not at all (not installed, not loaded, or every call failed).</summary>
        No,

        /// <summary>Some calls answered and some didn't (another version, or a part it doesn't have).</summary>
        Partly,

        Ok,
    }

    /// <summary>Where a helper plugin stands in Dalamud's list.</summary>
    public enum HelperState
    {
        /// <summary>Not in the list: never installed (or removed).</summary>
        Missing,

        /// <summary>Installed but not loaded: turned off in /xlplugins, or it failed to load.</summary>
        Off,

        /// <summary>Installed, but Dalamud won't load it: made for an older Dalamud, or banned or retired.</summary>
        Outdated,

        /// <summary>Loaded: its IPC can be asked.</summary>
        Running,
    }
}

namespace GilLedger.Core
{
    using GilLedger.Session;

    /// <summary>
    /// Calling another plugin, wrapped: a call that isn't there (not installed, another version's
    /// signature) or throws means "can't", and each call's first failure is logged once, not every
    /// frame. Pure (the logging is handed in), so it's tested.
    /// </summary>
    public sealed class IpcGuard
    {
        private readonly string plugin;
        private readonly Action<Exception, string> log;
        private readonly HashSet<string> failed = new(StringComparer.Ordinal);

        public IpcGuard(string plugin, Action<Exception, string> log)
        {
            this.plugin = plugin;
            this.log = log;
        }

        /// <summary>Calls it; on any throw, <paramref name="fallback"/> (and the first throw of each call is logged).</summary>
        public T Call<T>(string what, Func<T> call, T fallback)
        {
            try
            {
                return call();
            }
            catch (Exception ex)
            {
                if (failed.Add(what)) log(ex, $"{plugin} didn't answer {what}");
                return fallback;
            }
        }

        /// <summary>An action: true when it went, false when it couldn't be called.</summary>
        public bool Do(string what, Action call) => Call(what, () =>
        {
            call();
            return true;
        }, false);

        /// <summary>Forget the failures (a "Check again", or the plugin was installed meanwhile): logged again next time.</summary>
        public void Reset() => failed.Clear();
    }

    /// <summary>Judging a helper from its checks. Pure, so it's tested.</summary>
    public static class HelperCheck
    {
        /// <summary>How its IPC did: none of <paramref name="asked"/> answered, some, or all.</summary>
        public static HelperIpc Judge(bool found, int answered, int asked) =>
            !found || asked <= 0 || answered <= 0 ? HelperIpc.No : answered < asked ? HelperIpc.Partly : HelperIpc.Ok;

        /// <summary>
        /// Its state from Dalamud's list: whether it's <paramref name="listed"/> at all, <paramref name="loaded"/>,
        /// and whether Dalamud holds it back (<paramref name="heldBack"/>: outdated, banned or retired).
        /// </summary>
        public static HelperState StateOf(bool listed, bool loaded, bool heldBack) =>
            !listed ? HelperState.Missing : loaded ? HelperState.Running : heldBack ? HelperState.Outdated : HelperState.Off;

        /// <summary>"Artisan isn't installed", "Artisan is turned off (or didn't load)", "Artisan needs an update".</summary>
        public static string Problem(string name, HelperState state) => state switch
        {
            HelperState.Off => $"{name} is turned off (or didn't load)",
            HelperState.Outdated => $"{name} needs an update",
            _ => $"{name} isn't installed",
        };

        /// <summary>What to do about it: "install Artisan from the Plugins tab", "turn Artisan on in /xlplugins", "update Artisan in /xlplugins" (or "it").</summary>
        public static string Fix(string name, HelperState state) => state switch
        {
            HelperState.Off => $"turn {name} on in /xlplugins",
            HelperState.Outdated => $"update {name} in /xlplugins",
            _ => $"install {name} from the Plugins tab",
        };

        /// <summary>A step that can't go without it: "Artisan is turned off (or didn't load): turn it on in /xlplugins, then Resume; or Skip this step."</summary>
        public static string StepProblem(string name, HelperState state) =>
            $"{Problem(name, state)}: {Fix("it", state)}, then Resume; or Skip this step.";
    }

    /// <summary>
    /// Which plugin walks: vnavmesh while it's on, since MappingTheRealm leaves its calls to it then, else MappingTheRealm,
    /// which replaced it (and is the one to get when neither is on). Pure, so it's tested.
    /// </summary>
    public static class WalkWith
    {
        public static (string Name, HelperState State) Pick(HelperState mapping, HelperState vnavmesh) =>
            vnavmesh == HelperState.Running ? (HelperNames.Vnavmesh, vnavmesh) : (HelperNames.MappingTheRealm, mapping);

        /// <summary>What to know about the one walking, in the Plugins tab, or null.</summary>
        /// <param name="answers">It answers its walking calls.</param>
        public static string? Note(HelperState mapping, HelperState vnavmesh, bool answers) =>
            vnavmesh == HelperState.Running
                ? mapping == HelperState.Running
                    ? "vnavmesh is obsolete: turn it off in /xlplugins, and MappingTheRealm, which you have on, walks instead."
                    : "vnavmesh is obsolete, and MappingTheRealm (from the Puni.sh repository) replaces it. Until you switch, vnavmesh still works here."
                : mapping == HelperState.Running && !answers
                    ? "It isn't answering the calls it took over from vnavmesh: type /mtr vnavipc on, then press Check again."
                    : null;
    }
}
