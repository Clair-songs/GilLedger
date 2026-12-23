using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public sealed class GatherListsTests
{
    private readonly Dictionary<string, bool> lists = new() { ["Gil Ledger · Gems"] = true, ["Plugin"] = false, ["Mine"] = false, ["Off anyway"] = false, ["On by hand"] = true };

    private bool Enable(string name, bool on)
    {
        if (!lists.ContainsKey(name)) return false;
        lists[name] = on;
        return true;
    }

    private static RunRecord Record(params string[] off) => new() { Character = "clair", GatherList = "Gil Ledger · Gems", ListsOff = off.ToList() };

    [Fact]
    public void After_a_crash_the_runs_list_goes_and_yours_come_back()
    {
        var folder = Path.Combine(Path.GetTempPath(), "gl-" + Guid.NewGuid().ToString("N"));
        try
        {
            var run = Guid.NewGuid();
            new RunStore(folder, (ex, _) => throw ex).Put(run, Record("Plugin", "On by hand", "Renamed since"));
            // The game crashed: another load of the plugin reads it.
            var read = new RunStore(folder, (ex, _) => throw ex).Get(run)!;
            var done = GatherLists.PutBack(read, new Dictionary<string, bool>(lists), Enable, lists.Remove)!.Value;
            Assert.Equal(new[] { "Plugin" }, done.On);
            Assert.Empty(done.Refused);
            Assert.Equal(new Dictionary<string, bool> { ["Plugin"] = true, ["Mine"] = false, ["Off anyway"] = false, ["On by hand"] = true }, lists);
            Assert.False(read.ListsToPutBack);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Nothing_is_forgotten_while_GatherBuddy_cannot_be_reached()
    {
        var record = Record("Plugin");
        Assert.Null(GatherLists.PutBack(record, null, Enable, lists.Remove));
        Assert.Null(GatherLists.PutBack(record, new Dictionary<string, bool>(), Enable, lists.Remove));
        Assert.True(record.ListsToPutBack);
        Assert.Equal(new[] { "Plugin" }, record.ListsOff);
    }

    [Fact]
    public void A_list_it_refuses_is_said_and_a_second_time_does_nothing()
    {
        var record = Record("Plugin");
        var done = GatherLists.PutBack(record, new Dictionary<string, bool>(lists), (_, _) => false, _ => true)!.Value;
        Assert.Equal(new[] { "Plugin" }, done.Refused);
        var again = GatherLists.PutBack(record, lists, (_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException())!.Value;
        Assert.Empty(again.On);
        Assert.Empty(again.Refused);
    }

    [Fact]
    public void A_run_gone_from_the_site_is_kept_until_its_lists_are_back()
    {
        var folder = Path.Combine(Path.GetTempPath(), "gl-" + Guid.NewGuid().ToString("N"));
        try
        {
            var (store, run) = (new RunStore(folder, (ex, _) => throw ex), Guid.NewGuid());
            store.Put(run, Record("Plugin"));
            var gone = new List<RunRecord>();
            Assert.Null(store.PickUp("someone else", Array.Empty<(Guid, string?)>(), (_, r) => gone.Add(r)));
            Assert.Empty(gone);
            // The run's end was heard, but the game closes before the lists are back: handed over again at each login.
            store.Forget(run);
            store.Began(Guid.NewGuid(), "clair");
            for (var login = 1; login <= 2; login++)
            {
                Assert.Null(store.PickUp("clair", Array.Empty<(Guid, string?)>(), (_, r) => gone.Add(r)));
                Assert.Equal(login, gone.Count);
                Assert.Equal(new[] { "Plugin" }, gone[^1].ListsOff);
                Assert.True(store.Has(run));
            }
            // They're back: it's forgotten the next time, and nothing is turned on again.
            Assert.NotNull(GatherLists.PutBack(gone[^1], new Dictionary<string, bool>(lists), Enable, lists.Remove));
            store.Put(run, gone[^1]);
            Assert.Null(store.PickUp("clair", Array.Empty<(Guid, string?)>(), (_, r) => gone.Add(r)));
            Assert.Equal(2, gone.Count);
            Assert.False(store.Has(run));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
