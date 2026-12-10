using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

public sealed class UserSeriesSymbolPolicyTests
{
    [Theory]
    [InlineData("abc", "USR-ABC")]
    [InlineData("  my.series  ", "USR-MY-SERIES")]
    [InlineData("A", "USR-A")]
    [InlineData("123456789012", "USR-123456789012")]     // 12 characters: the longest name
    [InlineData("usr-abc", "USR-ABC")]                    // the prefix is not added twice
    [InlineData("USR-ABC", "USR-ABC")]
    [InlineData("USR-USR-A", "USR-USR-A")]                // only the first prefix counts: the name is "USR-A"
    [InlineData("a-b", "USR-A-B")]
    public void ANameBecomesTheSymbolWithTheReservedPrefix(string input, string expected)
    {
        Assert.True(UserSeriesSymbolPolicy.TryNormalize(input, out string symbol));
        Assert.Equal(expected, symbol);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("USR-")]                                   // no name after the prefix
    [InlineData("1234567890123")]                          // 13 characters
    [InlineData("USR-1234567890123")]
    [InlineData("A B")]                                    // inner white space
    [InlineData("A+B")]                                    // a formula operator
    [InlineData("A/B")]
    [InlineData("A*B")]
    [InlineData("A_B")]                                    // not in the plain symbol format
    [InlineData("日本")]
    [InlineData("A:B")]
    [InlineData("..")]
    public void AnythingThatIsNotAPlainNameOfOneToTwelveCharactersIsRefused(string? input)
    {
        Assert.False(UserSeriesSymbolPolicy.TryNormalize(input, out string symbol));
        Assert.Equal(string.Empty, symbol);
    }

    [Fact]
    public void ADeviceNameIsSafeOnceTheyArePrefixed()
    {
        Assert.True(UserSeriesSymbolPolicy.TryNormalize("CON", out string symbol));
        Assert.Equal("USR-CON", symbol);
    }

    [Theory]
    [InlineData("USR-ABC", true)]
    [InlineData("usr-abc", true)]
    [InlineData("  USR-ABC", true)]
    [InlineData("USR-", true)]
    [InlineData("USRABC", false)]
    [InlineData("AUSR-A", false)]
    [InlineData("AAPL", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AReservedSymbolIsOneThatStartsWithThePrefix(string? symbol, bool expected)
    {
        Assert.Equal(expected, UserSeriesSymbolPolicy.IsReserved(symbol));
    }

    [Fact]
    public void TheNormalizedSymbolIsAlwaysReserved_AndNormalizingItAgainChangesNothing()
    {
        Assert.True(UserSeriesSymbolPolicy.TryNormalize("gold.2026", out string symbol));
        Assert.True(UserSeriesSymbolPolicy.IsReserved(symbol));
        Assert.True(UserSeriesSymbolPolicy.TryNormalize(symbol, out string again));
        Assert.Equal(symbol, again);
    }
}
