using System;
using System.Numerics;
using GilLedger.Core;
using GilLedger.Session;
using Xunit;

namespace GilLedger.Tests;

/// <summary>Walking with MappingTheRealm since vnavmesh was retired (31 December 2026), and gathering with neither.</summary>
public class WalkWithTests
{
    [Theory]
    // vnavmesh turned off or removed: MappingTheRealm walks.
    [InlineData(HelperState.Running, HelperState.Off, "MappingTheRealm", HelperState.Running)]
    [InlineData(HelperState.Running, HelperState.Missing, "MappingTheRealm", HelperState.Running)]
    // vnavmesh on: its calls are still its own, with MappingTheRealm there or not.
    [InlineData(HelperState.Running, HelperState.Running, "vnavmesh", HelperState.Running)]
    [InlineData(HelperState.Missing, HelperState.Running, "vnavmesh", HelperState.Running)]
    // Neither: MappingTheRealm is the one to get, turn on or update.
    [InlineData(HelperState.Missing, HelperState.Missing, "MappingTheRealm", HelperState.Missing)]
    [InlineData(HelperState.Missing, HelperState.Off, "MappingTheRealm", HelperState.Missing)]
    [InlineData(HelperState.Off, HelperState.Outdated, "MappingTheRealm", HelperState.Off)]
    public void The_one_that_walks(HelperState mapping, HelperState vnavmesh, string name, HelperState state) =>
        Assert.Equal((name, state), WalkWith.Pick(mapping, vnavmesh));

    [Fact]
    public void What_to_know_about_it()
    {
        Assert.Null(WalkWith.Note(HelperState.Running, HelperState.Off, true));
        Assert.Null(WalkWith.Note(HelperState.Missing, HelperState.Missing, false));
        Assert.Contains("turn it off", WalkWith.Note(HelperState.Running, HelperState.Running, true));
        Assert.Contains("still works", WalkWith.Note(HelperState.Off, HelperState.Running, true));
        Assert.Contains("/mtr vnavipc on", WalkWith.Note(HelperState.Running, HelperState.Missing, false));
    }

    private const string NoNav = "Waiting for Gathering Point... (No Nav Mode)";

    private static readonly DateTime Start = new(2026, 12, 31, 17, 59, 10, DateTimeKind.Utc);

    /// <summary>Looks every half second: when it first says there's nothing to walk with, in seconds (null: never).</summary>
    private static double? Told(double seconds, Func<double, string?> status, Func<double, Vector3>? me = null, Func<double, bool>? got = null)
    {
        var watch = new NoNavigation();
        watch.Begin();
        for (var t = 0.0; t <= seconds; t += 0.5)
            if (watch.Look(Start.AddSeconds(t), got?.Invoke(t) == true, status(t), me?.Invoke(t) ?? Vector3.Zero)) return t;
        return null;
    }

    [Fact]
    public void Standing_still_with_nothing_to_walk_with_is_told_after_half_a_minute() =>
        Assert.Equal(30, Told(600, _ => NoNav)!.Value, 0.6);

    [Fact]
    public void Walking_to_the_nodes_yourself_is_fine() =>
        Assert.Null(Told(600, _ => NoNav, me: t => new Vector3((float)t, 0, 0)));

    [Fact]
    public void Gathering_or_anything_else_it_does_begins_it_again()
    {
        Assert.Null(Told(600, _ => NoNav, got: t => t % 20 == 0));
        Assert.Null(Told(600, t => t % 20 < 1 ? "Gathering..." : NoNav));
        Assert.Null(Told(600, _ => "Moving to far node..."));
        Assert.Null(Told(600, _ => null));
    }
}
