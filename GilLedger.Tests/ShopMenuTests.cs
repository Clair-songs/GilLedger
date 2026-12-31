using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class ShopMenuTests
{
    // Faezghim's, in Limsa Lominsa (seen in game on 30 December 2026).
    private static readonly string[] Headings = { "Purchase Disciple of War Arms", "Purchase Disciple of Magic Arms", "Nothing" };
    private static readonly string[] Shops = { "Purchase Weapons (Lv. 1-9)", "Purchase Weapons (Lv. 10-19)", "Purchase Weapons (Lv. 40-49)", "Nothing" };

    [Fact]
    public void TheHeadingFirstThenTheShop()
    {
        var way = new[] { "Purchase Disciple of Magic Arms" };
        Assert.Equal(1, ShopMenu.Pick(Headings, "Purchase Weapons (Lv. 40-49)", way));
        Assert.Equal(2, ShopMenu.Pick(Shops, "Purchase Weapons (Lv. 40-49)", way));
    }

    [Fact]
    public void AShopInTheFirstMenu()
    {
        Assert.Equal(1, ShopMenu.Pick(new[] { "Purchase Tools", "Purchase Items", "Nothing" }, "purchase items ", System.Array.Empty<string>()));
        Assert.Equal(0, ShopMenu.Pick(new[] { "Purchase Items (Lv. 1-9)", "Nothing" }, "Purchase Items", System.Array.Empty<string>()));
    }

    [Fact]
    public void AScripShopHasOnlyTheWayToIt()
    {
        var way = new[] { "Scrip Exchange", "Crafters' Scrips (Materials)." };
        Assert.Equal(0, ShopMenu.Pick(new[] { "Scrip Exchange", "Nothing" }, "", way));
        Assert.Equal(1, ShopMenu.Pick(new[] { "Scrip Exchange", "Crafters' Scrips (Materials)" }, "", way));
    }

    [Fact]
    public void NoneWhenNothingLeadsThere()
    {
        Assert.Equal(-1, ShopMenu.Pick(Headings, "Purchase Weapons (Lv. 40-49)", System.Array.Empty<string>()));
        Assert.Equal(-1, ShopMenu.Pick(new[] { "", " " }, "Purchase Items", new[] { "" }));
        Assert.Equal(-1, ShopMenu.Pick(Headings, "", System.Array.Empty<string>()));
    }
}
