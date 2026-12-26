using System;
using System.Numerics;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class AethernetTests
{
    // Solution Nine's, from the game's files.
    private static readonly AethernetStop Plaza = new(217, "Solution Nine Aetheryte Plaza", new(0, 9, 0), true);
    private static readonly AethernetStop Nexus = new(235, "Nexus Arcade", new(-160, 0, 21.6f), false);
    private static readonly AethernetStop Info = new(230, "Information Center", new(-30.4f, -6.1f, 209.3f), false);
    private static readonly AethernetStop[] All = { Info, Plaza, Nexus };

    [Fact]
    public void TakesTheShardByTheVendorWhenItSavesAWalk()
    {
        var way = Aethernet.Way(new(5, 8, 5), new(-187.7f, 0.7f, -30.9f), All);
        Assert.Equal((217u, 235u), (way!.Value.From.Id, way.Value.To.Id));
        Assert.InRange(way.Value.Walk, 50, 80);
    }

    [Fact]
    public void WalksWhenItSavesTooLittle()
    {
        Assert.Null(Aethernet.Way(new(5, 8, 5), new(-60, 5, 5), All));
        // Halfway there already: back to the plaza wouldn't pay.
        Assert.Null(Aethernet.Way(new(-75, 5, 0), new(-187.7f, 0.7f, -30.9f), All));
    }

    [Fact]
    public void GoesFromAShardTooAndBackToThePlaza()
    {
        var way = Aethernet.Way(new(-165, 0, 20), new(8, 9, 8), All);
        Assert.Equal((235u, 217u), (way!.Value.From.Id, way.Value.To.Id));
    }

    [Fact]
    public void ASlowTripIsntGivenUpJustBeforeItsLoadingScreen()
    {
        var trip = new TripWatch();
        var at = new DateTime(2026, 12, 26, 12, 0, 0);
        Assert.False(trip.GaveUp(false, at));
        // Eight seconds to walk up to the aetheryte and click, then idle for a second before the loading screen.
        for (var s = 1; s <= 8; s++) Assert.False(trip.GaveUp(true, at.AddSeconds(s)));
        Assert.False(trip.GaveUp(false, at.AddSeconds(9)));
        Assert.False(trip.GaveUp(true, at.AddSeconds(10)));
        // Idle for six seconds on end: it isn't coming.
        Assert.False(trip.GaveUp(false, at.AddSeconds(11)));
        Assert.True(trip.GaveUp(false, at.AddSeconds(17)));
    }

    [Fact]
    public void NoAethernetOrOneStopMeansWalking()
    {
        Assert.Null(Aethernet.Way(Vector3.Zero, new(300, 0, 0), Array.Empty<AethernetStop>()));
        Assert.Null(Aethernet.Way(Vector3.Zero, new(300, 0, 0), new[] { Plaza }));
    }
}
