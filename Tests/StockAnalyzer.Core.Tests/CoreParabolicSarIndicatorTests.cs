using Xunit;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Parameters;
using System;
using System.Collections.Generic;
using System.Linq;

namespace StockAnalyzer.Core.Tests;

public class CoreParabolicSarIndicatorTests
{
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
        var indicator = new CoreParabolicSarIndicator();
        var candles = CreateTestCandles(new[]
        {
            (10m, 12m, 9m, 11m),
            (11m, 13m, 10m, 12m),
            (12m, 14m, 11m, 13m),
            (13m, 15m, 12m, 14m),
            (14m, 12m, 9m, 10m) // Sharper reversal
        });

        indicator.Calculate(candles);

        Assert.Equal(5, indicator.Values.Count);
        Assert.Null(indicator.Values[0]);
        Assert.NotNull(indicator.Values[1]);
        // The SAR should be below the price in an uptrend
        Assert.True(indicator.Values[1] < candles[1].Low);
        Assert.True(indicator.Values[2] < candles[2].Low);
        Assert.True(indicator.Values[3] < candles[3].Low);
        // The SAR should be above the price in a downtrend
        Assert.True(indicator.Values[4] > candles[4].High);
    }

    [Fact]
    public void Calculate_WithEmptyData_ReturnsEmpty()
    {
        var indicator = new CoreParabolicSarIndicator();
        indicator.Calculate(new List<CoreCandleData>());
        Assert.Empty(indicator.Values);
    }

    [Fact]
    public void Calculate_WithSingleBar_ReturnsSingleNull()
    {
        var indicator = new CoreParabolicSarIndicator();
        var candles = CreateTestCandles(new[] { (10m, 12m, 9m, 11m) });

        var result = indicator.Calculate(candles);

        Assert.True(result.IsSuccessful);
        Assert.Equal(new decimal?[] { null }, indicator.Values);
        Assert.Equal(new decimal?[] { null }, result.GetSeries("IsUpTrend"));
    }

    [Fact]
    public void ParameterValidate_RejectsAccelerationStartGreaterThanAccelerationMax()
    {
        var parameters = new CoreParabolicSarParameter
        {
            AccelerationStart = 0.25m,
            AccelerationStep = 0.02m,
            AccelerationMax = 0.20m,
        };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => parameters.Validate());
        Assert.Equal(nameof(CoreParabolicSarParameter.AccelerationStart), ex.ParamName);
    }

    [Fact]
    public void ParameterValidate_AcceptsAccelerationStartEqualToAccelerationMax()
    {
        var parameters = new CoreParabolicSarParameter
        {
            AccelerationStart = 0.20m,
            AccelerationStep = 0.02m,
            AccelerationMax = 0.20m,
        };

        parameters.Validate();

        var indicator = new CoreParabolicSarIndicator();
        indicator.Configure(parameters);
        var candles = CreateTestCandles(new[]
        {
            (10m, 12m, 9m, 11m),
            (11m, 13m, 10m, 12m),
            (12m, 14m, 11m, 13m),
        });

        var result = indicator.Calculate(candles);
        Assert.True(result.IsSuccessful);
        Assert.Equal(3, indicator.Values.Count);
        Assert.NotNull(indicator.Values[1]);
        Assert.NotNull(indicator.Values[2]);
    }
}
