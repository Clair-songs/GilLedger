using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

/// <summary>Two game clients on one PC share the plugin's folder: each store here is one of them.</summary>
public sealed class RunStoreTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "gl-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> problems = new();
    private static readonly Guid RunA = Guid.NewGuid(), RunB = Guid.NewGuid();

    private RunStore Client() => new(folder, (_, what) => problems.Add(what));

    private static RunRecord Record(string character, long spent, bool any = false) =>
        new() { Character = character, LineSpent = new() { ["s1/0"] = spent }, AnyPrice = any };

    [Fact]
    public void KeepsWhatWasStowedWhenItBegan()
    {
        var record = Record("A", 1);
        Assert.Null(record.Stowed);
        record.Stowed = new() { [2538] = 1 };
        Client().Put(RunA, record);
        Assert.Equal(1, Client().Get(RunA)!.Stowed![2538]);
    }

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Assert.Empty(problems);
    }

    [Fact]
    public void Each_clients_run_keeps_its_own_spending_and_choices()
    {
        RunStore a = Client(), b = Client();
        a.Began(RunA, "anna");
        a.Put(RunA, Record("anna", 50000, true));
        b.Began(RunB, "bea");
        b.Put(RunB, Record("bea", 300));

        var active = new (Guid, string?)[] { (RunA, "anna"), (RunB, "bea") };
        Assert.Equal(RunA, Client().PickUp("anna", active));
        Assert.Equal(RunB, Client().PickUp("bea", active));
        Assert.Equal(50000, Client().Get(RunA)!.LineSpent["s1/0"]);
        Assert.True(Client().Get(RunA)!.AnyPrice);
        Assert.Equal(300, Client().Get(RunB)!.LineSpent["s1/0"]);
        Assert.False(Client().Get(RunB)!.AnyPrice);
    }

    [Fact]
    public void One_run_ending_leaves_the_other()
    {
        Client().Put(RunA, Record("anna", 1));
        Client().Put(RunB, Record("bea", 2));
        Client().Forget(RunA);
        Assert.False(Client().Has(RunA));
        Assert.Equal(RunB, Client().PickUp("bea", new (Guid, string?)[] { (RunB, "bea") }));
    }

    [Fact]
    public void A_run_the_site_does_not_have_going_is_forgotten_only_by_its_own_character()
    {
        Client().Put(RunA, Record("anna", 1));
        // The other client asked the site just before this run was taken.
        Assert.Null(Client().PickUp("bea", Array.Empty<(Guid, string?)>()));
        Assert.True(Client().Has(RunA));
        Assert.Null(Client().PickUp("anna", Array.Empty<(Guid, string?)>()));
        Assert.False(Client().Has(RunA));
    }

    [Fact]
    public void A_run_kept_before_characters_were_goes_to_the_one_the_site_names()
    {
        Client().Put(RunA, Record(string.Empty, 7));
        var active = new (Guid, string?)[] { (RunA, "anna") };
        Assert.Null(Client().PickUp("bea", active));
        Assert.Equal(RunA, Client().PickUp("anna", active));
    }

    [Fact]
    public void Beginning_a_run_puts_the_same_characters_last_one_aside()
    {
        Client().Put(RunA, Record("anna", 1));
        Client().Put(RunB, Record("bea", 1));
        var next = Guid.NewGuid();
        Client().Began(next, "anna");
        Client().Put(next, Record("anna", 0));
        Assert.False(Client().Has(RunA));
        Assert.True(Client().Has(RunB));
        Assert.Equal(next, Client().PickUp("anna", new (Guid, string?)[] { (RunA, "anna"), (next, "anna") }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"Character\": \"an")]
    [InlineData("null")]
    public void A_file_damaged_by_a_power_cut_does_not_keep_the_run_from_being_picked_up(string left)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, RunA + ".json"), left);
        // Only by the character the site names, and not while nobody is named.
        Assert.Null(Client().PickUp("bea", new (Guid, string?)[] { (RunA, "anna") }));
        Assert.Null(Client().PickUp("anna", new (Guid, string?)[] { (RunA, null) }));
        Assert.Equal(RunA, Client().PickUp("anna", new (Guid, string?)[] { (RunA, "anna") }));
        // A run with no file here is another PC's: never picked up.
        Assert.Null(Client().PickUp("anna", new (Guid, string?)[] { (RunB, "anna") }));
        // A whole one goes first.
        Client().Put(RunB, Record("anna", 1));
        Assert.Equal(RunB, Client().PickUp("anna", new (Guid, string?)[] { (RunA, "anna"), (RunB, "anna") }));
        problems.Clear();
    }

    [Fact]
    public void What_a_run_left_counts_the_gear_the_first_one_got()
    {
        Client().KeepGear(RunA, new() { [2538] = 0 });
        // Under its own id (a retry), or the id of the run it's the rest of.
        Assert.Equal(0, Client().GearFor(RunA, null)![2538]);
        Assert.Equal(0, Client().GearFor(RunB, RunA.ToString())![2538]);
        Assert.Null(Client().GearFor(RunB, null));
        Assert.Null(Client().GearFor(RunB, "not an id"));
        // Not taken for runs in hand, and only the latest are kept.
        Assert.Empty(Client().Of("anna"));
        for (var i = 0; i < 25; i++) Client().KeepGear(Guid.NewGuid(), new() { [1] = i });
        Assert.Equal(20, Directory.GetFiles(Path.Combine(folder, "gear"), "*.json").Length);
        Client().KeepGear(RunB, null);
        Assert.Null(Client().GearFor(RunB, null));
    }

    [Fact]
    public void What_was_paid_for_and_not_seen_is_kept()
    {
        var record = Record("anna", 5);
        record.NotSeen[2538] = new PaidNotSeen("10,497 gil", 0);
        Client().Put(RunA, record);
        Assert.Equal(new PaidNotSeen("10,497 gil", 0), Client().Get(RunA)!.NotSeen[2538]);
        // One kept by an earlier version has none.
        File.WriteAllText(Path.Combine(folder, RunB + ".json"), "{\"Character\":\"bea\"}");
        Assert.Empty(Client().Get(RunB)!.NotSeen);
    }

    [Fact]
    public void A_file_in_use_is_not_taken_as_damaged()
    {
        Client().Put(RunA, Record("anna", 5));
        using (File.Open(Path.Combine(folder, RunA + ".json"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(Client().PickUp("anna", new (Guid, string?)[] { (RunA, "anna") }));
        problems.Clear();
        Assert.Equal(RunA, Client().PickUp("anna", new (Guid, string?)[] { (RunA, "anna") }));
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_said_and_gone_without()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, RunA + ".json"), "{ not json");
        Assert.Null(Client().Get(RunA));
        Assert.NotEmpty(problems);
        problems.Clear();
        Client().Put(RunA, Record("anna", 5));
        Assert.Equal(5, Client().Get(RunA)!.LineSpent["s1/0"]);
        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }
}
