using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

/// <summary>A crystal bag with no room left for what a gather step still wants.</summary>
public class CrystalsTests
{
    private static readonly RunLine Earth = new(11, 9999, 12000);
    private static readonly RunLine Ore = new(5111, 50, 50);

    private static uint[] Stuck(RunLine[] missing, int earth, double minutes) =>
        Crystals.Stuck(missing, l => l.Item == 11 ? earth : 0, TimeSpan.FromMinutes(minutes)).Select(l => l.Item).ToArray();

    [Fact]
    public void KnowsWhatGoesInTheCrystalBag()
    {
        Assert.False(Crystals.Is(1));
        Assert.True(Crystals.Is(2));
        Assert.True(Crystals.Is(19));
        Assert.False(Crystals.Is(20));
    }

    [Fact]
    public void FullIsSaidAtOnce() => Assert.Equal(new uint[] { 11 }, Stuck(new[] { Earth }, 9999, 0));

    [Fact]
    public void FullWaitsForWhatElseIsStillToCome()
    {
        // GatherBuddy Reborn leaves a full crystal out and gathers the rest, however long that takes.
        Assert.Empty(Stuck(new[] { Earth, Ore }, 9999, 0));
        Assert.Empty(Stuck(new[] { Earth, Ore }, 9999, 30));
    }

    [Fact]
    public void NearlyFullOnlyOnceNothingComes()
    {
        Assert.Empty(Stuck(new[] { Earth }, 9990, 2.9));
        Assert.Equal(new uint[] { 11 }, Stuck(new[] { Earth }, 9990, 3));
        // It's gone for before what else is listed, so that doesn't come either.
        Assert.Equal(new uint[] { 11 }, Stuck(new[] { Earth, Ore }, 9950, 3));
    }

    [Fact]
    public void WithRoomLeftItsNeverTheCrystals()
    {
        Assert.Empty(Stuck(new[] { Earth }, 9949, 60));
        Assert.Empty(Stuck(new[] { Ore }, 0, 60));
    }
}
