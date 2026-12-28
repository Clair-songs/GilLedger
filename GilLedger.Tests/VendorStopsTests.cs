using System.Linq;
using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class VendorStopsTests
{
    private static readonly VendorStop Sylph = new(1005569, 152, false);
    private static readonly VendorStop Amaljaa = new(1005554, 146, false);
    private static readonly VendorStop Engerrand = new(1001204, 129, false);
    private static readonly VendorStop Fridurih = new(1001966, 131, false);
    private static readonly VendorStop Mist = new(1005633, 339, true);
    private static readonly VendorStop Goblet = new(1005640, 341, true);

    private static VendorStop[] Picked(params VendorStop[][] items) => VendorStops.Pick(items).Select((p, i) => items[i][p]).ToArray();

    [Fact]
    public void OneVendorWithNearlyAllOfItSavesTheOthers()
    {
        // The run of 27 December 2026: straw, cloth and yarn, rivets, rubber, lumber.
        var picked = Picked(new[] { Sylph, Mist, Goblet }, new[] { Sylph, Mist, Goblet }, new[] { Amaljaa, Mist, Goblet }, new[] { Engerrand, Fridurih }, new[] { Mist, Goblet });
        Assert.Equal(new[] { Mist, Mist, Mist, Engerrand, Mist }, picked);
    }

    [Fact]
    public void OutsideTheDistrictsWhenItTakesNoMoreStops()
    {
        Assert.Equal(new[] { Sylph }, Picked(new[] { Mist, Sylph }));
        Assert.Equal(new[] { Sylph, Sylph }, Picked(new[] { Mist, Sylph }, new[] { Mist, Sylph }));
    }

    [Fact]
    public void TheBestOfTheFirstItemWhenAllElseIsEqual() =>
        Assert.Equal(new[] { Fridurih, Fridurih }, Picked(new[] { Fridurih, Engerrand }, new[] { Engerrand, Fridurih }));

    [Fact]
    public void EachItemFromSomeoneWhoSellsIt()
    {
        Assert.Equal(new[] { Engerrand, Amaljaa }, Picked(new[] { Engerrand }, new[] { Amaljaa }));
        Assert.Empty(VendorStops.Pick(System.Array.Empty<VendorStop[]>()));
    }
}
