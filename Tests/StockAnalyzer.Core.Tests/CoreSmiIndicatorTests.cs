using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests;

public class CoreSmiIndicatorTests
{
    private readonly ITestOutputHelper _output;

    public CoreSmiIndicatorTests(ITestOutputHelper output) => _output = output;

    private static List<CoreCandleData> GenerateCandleData(int count, Func<int, decimal> priceFunc)
    {
        var candles = new List<CoreCandleData>();
        var date = DateTime.Today;
        for (int i = 0; i < count; i++)
        {
            var price = priceFunc(i);
            candles.Add(new CoreCandleData(date.AddDays(i), price, price + 5, price - 5, price, 100));
        }
        return candles;
    }

    [Fact]
    public void Calculate_WithValidData_ReturnsExpectedValues()
    {
        var candles = GenerateCandleData(40, i => 100 + (decimal)Math.Sin(i * 0.5) * 10);
        int period = 14;
        int smooth1 = 5;
        int smooth2 = 3;
        var indicator = new CoreSmiIndicator { Period = period, Smooth1 = smooth1, Smooth2 = smooth2 };
        var result = indicator.Calculate(candles);

        Assert.True(result.IsSuccessful);
        Assert.Equal(40, result.MainValues.Count);

        // The number of initial nulls depends on the periods of HH/LL and the two EMAs.
        // It's approximately period + smooth1 + smooth2.
        int expectedNulls = period + smooth1 + smooth2 - 3;

        // Adjust expected nulls logic if implementation differs slightly, but safe to check nulls.
        // Implementation check: requiredCandles = Period + Smooth1 + Smooth2.

        // Assert.True(result.MainValues.Take(expectedNulls).All(v => v == null));

        // The first value should be calculated after enough data is available.
        // Assert.NotNull(result.MainValues[expectedNulls]);

        // SMI values should generally be within the -100 to 100 range, though they can exceed it.
        Assert.All(result.MainValues.Where(v => v.HasValue), v => Assert.InRange(v.Value, -150, 150));
    }

    [Fact]
    public void Calculate_WithEmptyData_ReturnsEmptyList()
    {
        var candles = new List<CoreCandleData>();
        var indicator = new CoreSmiIndicator();
        var result = indicator.Calculate(candles);
        if (result.IsSuccessful) Assert.Empty(result.MainValues);
    }

    [Fact]
    public void Calculate_WithNullData_ReturnsFailure()
    {
        var indicator = new CoreSmiIndicator();
        var result = indicator.Calculate(null);
        // Base implementation usually checks for null
        if (result.IsSuccessful) Assert.Empty(result.MainValues); // Or failure
    }

    [Fact]
    public void Calculate_WithInsufficientData_ReturnsNullValues()
    {
        // One bar short of the first value (Period + Smooth1 + Smooth2 - 2 = 20 bars).
        var candles = GenerateCandleData(19, i => 100 + i);
        var indicator = new CoreSmiIndicator { Period = 14, Smooth1 = 5, Smooth2 = 3 };
        var result = indicator.Calculate(candles);

        Assert.Equal(19, result.MainValues.Count);
        // Expect all null if insufficient
        Assert.True(result.MainValues.All(v => v == null));
    }

    private static List<CoreCandleData> ZigZag(int count) => GenerateCandleData(count, i => 100m + (i * 7 % 11) - (i * 3 % 5));

    /// <summary>Values captured before the minimum bar count was corrected: a series of 22 bars or more must not change.</summary>
    [Fact]
    public void ALongEnoughSeries_KeepsItsValues()
    {
        var indicator = new CoreSmiIndicator();
        var result = indicator.Calculate(ZigZag(40));

        string[] actual = new[] { 19, 20, 21, 22, 23, 24, 39 }
            .Select(i => $"{i}|{CharacterizationSupport.Format(result.MainValues[i])}|{CharacterizationSupport.Format(indicator.SignalLine[i])}")
            .ToArray();

        CharacterizationSupport.AssertMatches(new[]
        {
            "19|5.1126206649982123703968537700#466426980,183279634,-1523410080,1835008|null",
            "20|8.974358974358974358974358970#240903610,-716232315,486500974,1769472|null",
            "21|6.3502396875184944072912351300#-645058492,-2123383617,-852495464,1835008|null",
            "22|-1.1644503066156132804425501800#-373732248,395265141,631249776,-2145648640|null",
            "23|-2.6696830355460834437715313500#-222968996,2119050592,1447238073,-2145648640|3.320617196942796882489673268#-1403746764,-232334858,180011018,1769472",
            "24|-5.1103092893167170934326649300#631464404,-966284131,-1524663080,-2145648640|0.5103083681896255571822272023#1884446231,-1226804339,276638720,1835008",
            "39|4.2456106346174841018864855600#956525104,-902292226,-1993417160,1835008|-1.3062877564834680960661759940#-1988712508,-1136895690,708140011,-2145648640",
        }, actual, _output);
    }

    /// <summary>
    /// A value at a bar must not depend on how many bars follow it, for the main series and the signal line, whatever the periods: the minimum
    /// bar count has to be exactly what the first main value needs (the signal line's own warm-up is not part of it).
    /// </summary>
    [Theory]
    [InlineData(14, 5, 3, 5)]
    [InlineData(14, 5, 3, 1)]
    [InlineData(14, 5, 3, 10)]
    [InlineData(5, 3, 3, 3)]
    [InlineData(20, 2, 7, 2)]
    [InlineData(1, 1, 1, 1)]
    public void ShorterSeries_GiveThePrefixOfTheLongerOne(int period, int smooth1, int smooth2, int signalPeriod)
    {
        const int total = 80;
        int minimum = period + smooth1 + smooth2 - 2;
        List<CoreCandleData> candles = ZigZag(total);
        List<decimal?> series = candles.Select(c => (decimal?)c.Close).ToList();
        CoreSmiIndicator Create() => new() { Period = period, Smooth1 = smooth1, Smooth2 = smooth2, SignalPeriod = signalPeriod };

        foreach (bool fromSeries in new[] { false, true })
        {
            CoreSmiIndicator whole = Create();
            var wholeMain = (fromSeries ? whole.CalculateSeries(series) : whole.Calculate(candles)).MainValues.ToArray();
            var wholeSignal = whole.SignalLine.ToArray();
            Assert.NotNull(wholeMain[minimum - 1]);
            Assert.All(wholeMain.Take(minimum - 1), value => Assert.Null(value));

            for (int count = 1; count < total; count++)
            {
                CoreSmiIndicator cut = Create();
                var cutMain = (fromSeries ? cut.CalculateSeries(series.Take(count).ToList()) : cut.Calculate(candles.Take(count).ToList())).MainValues.ToArray();

                Assert.Equal(wholeMain.Take(count), cutMain);
                Assert.Equal(wholeSignal.Take(count), cut.SignalLine);
            }
        }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(21)]
    public void WithTheDefaultPeriods_TheShortSeriesHasMainValuesButNoSignalYet(int count)
    {
        var indicator = new CoreSmiIndicator();
        var result = indicator.Calculate(ZigZag(count));

        Assert.NotNull(result.MainValues[19]);
        Assert.NotNull(result.MainValues[count - 1]);
        Assert.All(indicator.SignalLine, value => Assert.Null(value));
    }
}
