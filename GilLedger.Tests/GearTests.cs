using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class GearTests
{
    private static readonly RunLine Sledgehammer = new(2538, 1, 1);

    [Fact]
    public void GearThatCameToTheArmouryChestIsBought()
    {
        // The run of 27 December 2026: bought, none in the bags, and one more in the Armoury Chest than before.
        Assert.False(StepMath.LineDone(RunStepKind.Market, Sledgehammer, Gear.Have(0, 0, 0)));
        Assert.True(StepMath.LineDone(RunStepKind.Market, Sledgehammer, Gear.Have(0, 1, 0)));
        Assert.True(StepMath.LineDone(RunStepKind.Market, Sledgehammer, Gear.Have(1, 0, 0)));
    }

    [Fact]
    public void GearYouHadBeforeIsnt()
    {
        Assert.Equal(0, Gear.Have(0, 1, 1));
        Assert.Equal(1, Gear.Have(0, 2, 1));
        // An old one gone meanwhile (sold, say) takes nothing from what your bags hold: never bought twice for it.
        Assert.Equal(1, Gear.Have(1, 0, 1));
    }

    [Fact]
    public void ARunKeptBeforeItWasNotedCountsWhatItBought()
    {
        Assert.Equal(1, Gear.Have(0, 1, Gear.Before(1, 1)));
        Assert.Equal(0, Gear.Have(0, 1, Gear.Before(1, 0)));
        Assert.Equal(0, Gear.Before(0, 1));
    }
}
