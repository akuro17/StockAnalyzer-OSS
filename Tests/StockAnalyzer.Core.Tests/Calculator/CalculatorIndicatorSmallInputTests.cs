#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// Inputs of 1, 2 and 3 bars for every <c>ind_*</c> row (BUG-1): the output length always equals the input length, and the
/// engines' "fewer than 2 bars" empty series is absorbed by the bridge only for a single bar.
/// </summary>
public sealed class CalculatorIndicatorSmallInputTests
{
    public static IEnumerable<object[]> RowOutputsByBarCount()
    {
        foreach (object[] rowOutput in CalculatorIndicatorTestSupport.RowOutputs())
        {
            for (int bars = 1; bars <= 3; bars++)
            {
                yield return new object[] { rowOutput[0], rowOutput[1], bars };
            }
        }
    }

    public static IEnumerable<object[]> TwoBarMinimumRowsAndFills()
    {
        foreach (string id in new[] { "rsi", "atr" })
        {
            foreach (decimal fill in new[] { 0m, 1m, 0.5m })
            {
                yield return new object[] { id, fill };
            }
        }
    }

    [Theory]
    [MemberData(nameof(RowOutputsByBarCount))]
    public void EveryRowAndOutputReturnsExactlyOneValuePerInputBarForOneToThreeBars(string id, int outputIndex, int barCount)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Prefix(CalculatorIndicatorTestSupport.Generate(), barCount);

        decimal[] byDefaults = CalculatorIndicatorTestSupport.RunBridge(row, bars, Array.Empty<decimal>(), outputIndex, 0m);
        decimal[] byOverrides = CalculatorIndicatorTestSupport.RunBridge(row, bars, CalculatorIndicatorTestSupport.OverridesOf(row), outputIndex, 0m);

        Assert.Equal(barCount, byDefaults.Length);
        Assert.Equal(barCount, byOverrides.Length);
    }

    [Theory]
    [MemberData(nameof(TwoBarMinimumRowsAndFills))]
    public void AOneBarInputOfATwoBarMinimumIndicatorIsExactlyTheFill(string id, decimal fill)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Prefix(CalculatorIndicatorTestSupport.Generate(), 1);

        decimal[] result = CalculatorIndicatorTestSupport.RunBridge(row, bars, Array.Empty<decimal>(), 0, fill);

        Assert.Equal(new[] { fill }, result);
    }

    [Theory]
    [InlineData("ind_rsi(c, {0}, 14)")]
    [InlineData("ind_atr(h, l, c, {0}, 14)")]
    public void TheOfficialMaskMarksAOneBarInputAsWarmUp(string template)
    {
        // The documented idiom arr_zip_sub(f(...,0,...), f(...,1,...)): -1 = warm-up bar, 0 = valid bar.
        string expression = $"arr_zip_sub({string.Format(CultureInfo.InvariantCulture, template, 0)}, {string.Format(CultureInfo.InvariantCulture, template, 1)})";
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["h"] = new[] { 101m },
            ["l"] = new[] { 99m },
            ["c"] = new[] { 100m },
        };
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", expression) };

        ExpressionCalculator.CalculatorBatchResult result = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default)[0];

        Assert.True(result.IsOk, $"{expression} => {result.Error?.Code}: {result.Error?.Message}");
        Assert.Equal(new[] { -1m }, result.ArrayValues!.ToArray());
    }

    [Theory]
    [InlineData(0, 1, "PadWithFill")]
    [InlineData(0, 2, "Mismatch")]
    [InlineData(0, 3, "Mismatch")]
    [InlineData(1, 1, "Exact")]
    [InlineData(2, 2, "Exact")]
    [InlineData(512, 512, "Exact")]
    [InlineData(1, 2, "Mismatch")]
    [InlineData(2, 1, "Mismatch")]
    [InlineData(0, 0, "Exact")]
    public void SeriesLengthIsClassifiedByTheDocumentedRule(int seriesCount, int barCount, string expected)
    {
        Assert.Equal(expected, DslIndicatorBridge.ClassifySeriesLength(seriesCount, barCount).ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(0.5)]
    public void NatrOneBarInputReturnsFillViaExactSeriesLength(decimal fill)
    {
        DslIndicatorBinding natr = CalculatorIndicatorTestSupport.Row("natr");
        IndicatorTestBars oneBar = CalculatorIndicatorTestSupport.Prefix(CalculatorIndicatorTestSupport.Generate(), 1);
        CoreCandleData[] candles = CalculatorIndicatorTestSupport.RealCandles(oneBar, CalculatorIndicatorTestSupport.StandardTimestamp);

        IReadOnlyList<decimal?> direct = CalculatorIndicatorTestSupport.DirectSeries(natr, 0, Array.Empty<decimal>(), candles);
        Assert.Single(direct);
        Assert.Null(direct[0]);
        Assert.Equal(DslIndicatorBridge.SeriesLengthResolution.Exact, DslIndicatorBridge.ClassifySeriesLength(direct.Count, oneBar.Count));

        decimal[] result = CalculatorIndicatorTestSupport.RunBridge(natr, oneBar, Array.Empty<decimal>(), 0, fill);
        Assert.Equal(new[] { fill }, result);
    }

    [Fact]
    public void NatrOfficialMaskMarksAOneBarInputAsWarmUp()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["h"] = new[] { 101m },
            ["l"] = new[] { 99m },
            ["c"] = new[] { 100m },
        };
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", "arr_zip_sub(ind_natr(h, l, c, 0, 14), ind_natr(h, l, c, 1, 14))") };

        ExpressionCalculator.CalculatorBatchResult result = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default)[0];

        Assert.True(result.IsOk, $"{result.Error?.Code}: {result.Error?.Message}");
        Assert.Equal(new[] { -1m }, result.ArrayValues!.ToArray());
    }
}
