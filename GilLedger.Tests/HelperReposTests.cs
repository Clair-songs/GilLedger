using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class HelperReposTests
{
    [Theory]
    [InlineData("https://github.com/NightmareXIV/MyDalamudPlugins/raw/main/pluginmaster.json",
        "https://raw.githubusercontent.com/NightmareXIV/MyDalamudPlugins/main/pluginmaster.json")]
    [InlineData("https://love.puni.sh/ment.json", "https://puni.sh/api/plugins")]
    [InlineData("https://puni.sh/api/repository/veyn/", "HTTPS://puni.sh/api/repository/veyn")]
    public void SameRepoWrittenEitherWay(string a, string b) => Assert.True(HelperRepos.Same(a, b));

    [Fact]
    public void DifferentReposDiffer() =>
        Assert.False(HelperRepos.Same("https://love.puni.sh/ment.json", "https://puni.sh/api/repository/veyn"));

    [Fact]
    public void EveryHelperHasItsSource()
    {
        foreach (var name in new[] { "Artisan", "GatherBuddyReborn", HelperNames.MappingTheRealm, HelperNames.Vnavmesh, "Lifestream", "AutoRetainer", "InventoryTools" })
            Assert.True(HelperRepos.ByPlugin.ContainsKey(name), name);
        Assert.Null(HelperRepos.ByPlugin["InventoryTools"].Url);
    }
}
