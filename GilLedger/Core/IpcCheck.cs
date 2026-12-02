using System;
using System.Collections.Generic;
using System.Globalization;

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

        /// <summary>The calls that have failed since the last <see cref="Reset"/>.</summary>
        public IReadOnlyCollection<string> Failed => failed;

        /// <summary>Calls it; on any throw, <paramref name="fallback"/> (and the first throw of each call is logged).</summary>
        public T Call<T>(string what, Func<T> call, T fallback)
        {
            try
            {
                var v = call();
                return v;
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
    }
}
