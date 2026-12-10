using System;
using StockAnalyzer.Core.Services.UserSeries;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.UserSeries;

public sealed class UserSeriesCellParserTimePartTests
{
    [Theory]
    [InlineData("2026-03-02T09:00")]
    [InlineData("2026-03-02T09:00:30")]
    [InlineData("2026-03-02T09:00:30.123")]
    [InlineData("2026-03-02 09:00")]
    [InlineData("2026-03-02 09:00:00Z")]
    [InlineData("2026-03-02T09:00:00+09:00")]
    [InlineData("2026-03-02T09:00:00-05:30")]
    [InlineData("  2026-03-02T09:00  ")]
    public void ADateWithATimePart_IsRecognized_AndStillReadByTheDateRule(string cell)
    {
        Assert.True(UserSeriesCellParser.HasTimePart(cell));
        Assert.True(UserSeriesCellParser.TryParseDate(cell, out DateTime date));
        Assert.Equal(new DateTime(2026, 3, 2), date);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-03-02")]
    [InlineData("2026/03/02")]
    [InlineData("20260302")]
    [InlineData("2026/03/02 09:00")]
    [InlineData("2026-03-02T")]
    [InlineData("2026-03-02T24:00")]
    [InlineData("2026-03-02T09:60")]
    [InlineData("2026-03-02T09")]
    [InlineData("2026-03-02T09:00:00.")]
    [InlineData("2026-03-02T09:00:00+15:00")]
    [InlineData("2026-03-02X09:00")]
    [InlineData("09:00")]
    [InlineData("not a date at all")]
    public void ACellWithoutAValidTimePart_IsNotRecognized(string cell)
    {
        Assert.False(UserSeriesCellParser.HasTimePart(cell));
    }

    [Fact]
    public void TheDateRule_IsUnchanged_ByTheNewFunction()
    {
        Assert.True(UserSeriesCellParser.TryParseDate("2026-03-02", out DateTime plain));
        Assert.Equal(new DateTime(2026, 3, 2), plain);
        Assert.False(UserSeriesCellParser.TryParseDate("2026/03/02 09:00", out _));
        Assert.False(UserSeriesCellParser.TryParseDate("2026-03-02T25:00", out _));
    }
}
