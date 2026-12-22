using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StockAnalyzer.Core.Tests;

public class CoreStochasticIndicatorTests
{
    [Fact]
    public void FivePublishedSeries_KeepOrderEveryValueNullAndColourTarget()
    {
        var indicator = new CoreStochasticIndicator { KPeriod = 2, DPeriod = 2, Smooth = 2 };
        // Fast %K after warmup: neutral 50, 100, 0, 50, 100 (K and D move independently).
        var candles = CreateTestCandles(new[]
        {
            (10m,10m,10m,10m), (10m,10m,10m,10m), (10m,20m,10m,20m),
            (10m,20m,10m,10m), (10m,20m,10m,15m), (10m,20m,10m,20m)
        });
        var result = indicator.Calculate(candles);
        decimal?[] expectedK = [null, null, 75m, 50m, 25m, 75m];
        decimal?[] expectedD = [null, null, null, 62.5m, 37.5m, 50m];
        string[] keys = ["Main", "Slow %K", "Slow %D", "PercentK", "PercentD"];
        Assert.Equal(keys, result.SeriesNames.ToArray());
        foreach (string key in keys)
            Assert.Equal(key is "Slow %D" or "PercentD" ? expectedD : expectedK, result.GetSeries(key).ToArray());

        var colors = DefaultCoreIndicatorSettings.GetDefault().Single(i => i.TypeEnum == IndicatorType.Stoch).SeriesColors;
        Assert.Collection(colors, k =>
        {
            Assert.Equal(("K", "%K", new IndicatorColor(255, 0, 172, 193)), (k.Name, k.DisplayName, k.Color));
            Assert.Equal(new[] { "Main", "Slow %K" }, k.TargetSeries.ToArray());
        }, v =>
        {
            Assert.Equal(("D", "%D", new IndicatorColor(255, 171, 71, 188)), (v.Name, v.DisplayName, v.Color));
            Assert.Equal(new[] { "PercentD", "Slow %D" }, v.TargetSeries.ToArray());
        });
    }

    private static List<CoreCandleData> CreateTestCandles(IEnumerable<(decimal open, decimal high, decimal low, decimal close)> values)
    {
        var startDate = DateTime.Today;
        return values.Select((v, i) => new CoreCandleData(
            startDate.AddDays(i), v.open, v.high, v.low, v.close, 1000
        )).ToList();
    }

    [Fact]
    public void Calculate_WithValidData_ReturnsCorrectValues()
    {
        var indicator = new CoreStochasticIndicator { KPeriod = 3, DPeriod = 2, Smooth = 1 };
        var candles = CreateTestCandles(new[]
        {
            (10m, 12m, 9m, 11m),
            (11m, 13m, 10m, 12m),
            (12m, 14m, 11m, 13m),
            (13m, 15m, 12m, 14m),
            (14m, 16m, 13m, 15m)
        });

        indicator.Calculate(candles);

        Assert.Equal(5, indicator.Values.Count);
        Assert.Null(indicator.Values[0]);
        Assert.Null(indicator.Values[1]);

        Assert.Equal(80m, Math.Round(indicator.PercentK[2]!.Value, 2));
        Assert.Equal(80m, Math.Round(indicator.PercentK[3]!.Value, 2));
        Assert.Equal(80m, Math.Round(indicator.PercentK[4]!.Value, 2));

        Assert.Null(indicator.PercentD[0]);
        Assert.Null(indicator.PercentD[1]);
        Assert.Null(indicator.PercentD[2]);
        Assert.Equal(80m, Math.Round(indicator.PercentD[3]!.Value, 2));
        Assert.Equal(80m, Math.Round(indicator.PercentD[4]!.Value, 2));
    }

    [Fact]
    public void Calculate_WithEmptyData_ReturnsEmpty()
    {
        var indicator = new CoreStochasticIndicator();
        indicator.Calculate(new List<CoreCandleData>());
        Assert.Empty(indicator.Values);
        Assert.Empty(indicator.PercentK);
        Assert.Empty(indicator.PercentD);
    }
}
