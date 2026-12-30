using GilLedger.Core;
using Xunit;

namespace GilLedger.Tests;

public class HandInTests
{
    [Theory]
    [InlineData("Turning in collectables...", true)]
    [InlineData("Gathering...", false)]
    [InlineData("Idle...", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_its_own_words_for_it_count(string? status, bool under) => Assert.Equal(under, HandIn.Under(status));
}
