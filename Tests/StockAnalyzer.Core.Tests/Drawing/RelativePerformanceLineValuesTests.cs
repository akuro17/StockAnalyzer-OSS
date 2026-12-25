using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class RelativePerformanceLineValuesTests
{
    private static readonly DateTime StartDay = new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly IndicatorColor DefaultColor = new(255, 0, 176, 80);

    private static CoreCandleData[] BuildCandles(params decimal[] closes)
    {
        var list = new CoreCandleData[closes.Length];
        for (int i = 0; i < closes.Length; i++)
        {
            decimal c = closes[i];
            list[i] = new CoreCandleData(StartDay.AddDays(i), c, c + 1m, Math.Max(0.01m, c - 1m), c, 1000L);
        }

        return list;
    }

    private static ComparisonAlignedData BuildAligned(
        string primary,
        decimal?[] primaryCloses,
        params (string Symbol, decimal?[] Closes)[] comparisons)
    {
        var timestamps = new DateTime[primaryCloses.Length];
        for (int i = 0; i < primaryCloses.Length; i++)
        {
            timestamps[i] = StartDay.AddDays(i);
        }

        var series = new Dictionary<string, CandleData?[]>(StringComparer.OrdinalIgnoreCase)
        {
            [primary] = ToCandleArray(timestamps, primaryCloses)
        };

        foreach ((string sym, decimal?[] closes) in comparisons)
        {
            series[sym] = ToCandleArray(timestamps, closes);
        }

        return new ComparisonAlignedData(primary, timestamps, series, Array.Empty<string>());
    }

    private static CandleData?[] ToCandleArray(DateTime[] timestamps, decimal?[] closes)
    {
        var arr = new CandleData?[timestamps.Length];
        for (int i = 0; i < timestamps.Length && i < closes.Length; i++)
        {
            if (closes[i] is { } c)
            {
                arr[i] = new CandleData(timestamps[i], c, c, c, c, 1000L);
            }
        }

        return arr;
    }

    [Fact]
    public void Calculate_MultiSymbolLineMode_NormalizesAllSeriesToZeroAtAnchor()
    {
        var primaryCandles = BuildCandles(80m, 100m, 110m, 120m);
        var aligned = BuildAligned(
            "AAPL",
            new decimal?[] { 80m, 100m, 110m, 120m },
            ("MSFT", new decimal?[] { 200m, 200m, 220m, 180m }),
            ("NVDA", new decimal?[] { 50m, 40m, 60m, 80m }));

        var options = new RelativePerformanceLineOptions(
            DisplayMode: RelativePerformanceDisplayMode.Line,
            ShowPreLine: true,
            PreLinePeriodBars: 1,
            ShowPostLine: true,
            PostLinePeriodBars: 2,
            ComparisonSymbols: new[] { "msft", "NVDA", "AAPL", "MSFT" }); // duplicates & primary should normalize/filter

        var result = RelativePerformanceLineValues.Calculate("AAPL", primaryCandles, StartDay.AddDays(1), options, aligned);

        Assert.True(result.IsValid);
        Assert.False(result.IsSelfComparisonMode);
        Assert.Equal(1, result.AnchorTimelineIndex);
        Assert.Equal(1, result.AnchorOffsetIndex);
        Assert.Equal(3, result.LineSeries.Count);

        // At offset 1 (anchor), every series is strictly 0%
        foreach (var s in result.LineSeries)
        {
            Assert.True(s.HasValidBase);
            Assert.Equal(0m, s.Values[result.AnchorOffsetIndex]);
        }

        // AAPL: 80->100 (-20%), 100 (0%), 110 (+10%), 120 (+20%)
        Assert.Equal(new decimal?[] { -20m, 0m, 10m, 20m }, result.LineSeries[0].Values);
        // MSFT: 200->200 (0%), 200 (0%), 220 (+10%), 180 (-10%)
        Assert.Equal(new decimal?[] { 0m, 0m, 10m, -10m }, result.LineSeries[1].Values);
        // NVDA: 50->40 (+25%), 40 (0%), 60 (+50%), 80 (+100%)
        Assert.Equal(new decimal?[] { 25m, 0m, 50m, 100m }, result.LineSeries[2].Values);
    }

    [Fact]
    public void Calculate_PreAndPostToggles_RespectIndependentVisibility()
    {
        var candles = BuildCandles(50m, 100m, 120m, 150m);
        var anchor = StartDay.AddDays(1);

        var postOnly = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            anchor,
            new RelativePerformanceLineOptions(ShowPreLine: false, PreLinePeriodBars: 5, ShowPostLine: true, PostLinePeriodBars: 2));

        Assert.Equal(0, postOnly.PreBars);
        Assert.Equal(2, postOnly.PostBars);
        Assert.Equal(3, postOnly.PlotTimestamps.Length);
        Assert.Equal(new decimal?[] { 0m, 20m, 50m }, postOnly.LineSeries[0].Values);

        var preOnly = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            anchor,
            new RelativePerformanceLineOptions(ShowPreLine: true, PreLinePeriodBars: 1, ShowPostLine: false, PostLinePeriodBars: 5));

        Assert.Equal(1, preOnly.PreBars);
        Assert.Equal(0, preOnly.PostBars);
        Assert.Equal(2, preOnly.PlotTimestamps.Length);
        Assert.Equal(new decimal?[] { -50m, 0m }, preOnly.LineSeries[0].Values);
    }

    [Fact]
    public void Calculate_EmptyComparisonSymbols_UsesLaggedSelfComparisonConvergingAtZero()
    {
        // Indices: 0:100, 1:110, 2:120 (lag base N=2), 3:100, 4:100 (anchor i0=4), 5:130
        var candles = BuildCandles(100m, 110m, 120m, 100m, 100m, 130m);
        var options = new RelativePerformanceLineOptions(
            ShowPreLine: true,
            PreLinePeriodBars: 1,
            ShowPostLine: true,
            PostLinePeriodBars: 1,
            SelfLookbackPeriodBars: 2,
            ComparisonSymbols: Array.Empty<string>());

        var result = RelativePerformanceLineValues.Calculate("AAPL", candles, StartDay.AddDays(4), options);

        Assert.True(result.IsValid);
        Assert.True(result.IsSelfComparisonMode);
        Assert.Equal(2, result.LineSeries.Count);

        var primary = result.LineSeries[0];
        var lagged = result.LineSeries[1];
        Assert.Equal("AAPL (-2)", lagged.DisplayLabel);
        Assert.True(lagged.IsSelfLag);

        // Primary at i0=4 (100): k=-1 (idx 3 -> 100 => 0%), k=0 (idx 4 -> 100 => 0%), k=+1 (idx 5 -> 130 => +30%)
        Assert.Equal(new decimal?[] { 0m, 0m, 30m }, primary.Values);

        // Lagged at j0=2 (120): k=-1 (idx 1 -> 110 => (110-120)/120*100), k=0 (idx 2 -> 120 => 0%), k=+1 (idx 3 -> 100 => (100-120)/120*100)
        Assert.Equal(0m, lagged.Values[1]);
        Assert.Equal((110m - 120m) / 120m * 100m, lagged.Values[0]);
        Assert.Equal((100m - 120m) / 120m * 100m, lagged.Values[2]);
    }

    [Fact]
    public void Calculate_BarMode_ForwardAndBackward_StrictNoSilentClamping_AndDescendingSort()
    {
        // Backward from i0=2 with K=2: start=0, end=2
        // AAPL: 80 -> 100 = +25.00% (asymmetric Backward denominator is P_{i0-K}=80, NOT 100!)
        // MSFT: 100 -> 90 = -10.00%
        // NVDA: 50 -> 75 = +50.00%
        var candles = BuildCandles(80m, 90m, 100m);
        var aligned = BuildAligned(
            "AAPL",
            new decimal?[] { 80m, 90m, 100m },
            ("MSFT", new decimal?[] { 100m, 95m, 90m }),
            ("NVDA", new decimal?[] { 50m, 60m, 75m }));

        var backward = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            StartDay.AddDays(2),
            new RelativePerformanceLineOptions(
                DisplayMode: RelativePerformanceDisplayMode.Bar,
                RateOfChangePeriodBars: 2,
                BarDirection: RelativePerformanceBarDirection.Backward,
                ComparisonSymbols: new[] { "MSFT", "NVDA" }),
            aligned);

        Assert.Equal("Backward (-2 bars)", backward.BarContextLabel);
        Assert.Equal(3, backward.BarItems.Count);
        Assert.Empty(backward.MissingBarItems);
        Assert.Equal(new[] { "NVDA", "AAPL", "MSFT" }, backward.BarItems.Select(b => b.Symbol).ToArray());
        Assert.Equal(50m, backward.BarItems[0].ChangePercent);
        Assert.Equal(25m, backward.BarItems[1].ChangePercent);
        Assert.Equal(-10m, backward.BarItems[2].ChangePercent);

        // Forward from i0=2 with K=2 (out of range: 2+2=4 >= 3): MUST NOT clamp to index 2; must mark missing!
        var forwardOutOfRange = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            StartDay.AddDays(2),
            new RelativePerformanceLineOptions(
                DisplayMode: RelativePerformanceDisplayMode.Bar,
                RateOfChangePeriodBars: 2,
                BarDirection: RelativePerformanceBarDirection.Forward,
                ComparisonSymbols: new[] { "MSFT", "NVDA" }),
            aligned);

        Assert.Empty(forwardOutOfRange.BarItems);
        Assert.Equal(3, forwardOutOfRange.MissingBarItems.Count);
        Assert.Equal("Forward (+2 bars) [Out of range]", forwardOutOfRange.BarContextLabel);
    }

    [Fact]
    public void Calculate_ZeroOrNegativeBasePrice_ProducesNullInsteadOfZero()
    {
        var candles = BuildCandles(0m, 100m);
        var aligned = BuildAligned(
            "AAPL",
            new decimal?[] { 0m, 100m },
            ("ZEROBASE", new decimal?[] { 0m, 50m }));

        var res = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            StartDay,
            new RelativePerformanceLineOptions(
                DisplayMode: RelativePerformanceDisplayMode.Line,
                ShowPreLine: false,
                ShowPostLine: true,
                PostLinePeriodBars: 1,
                ComparisonSymbols: new[] { "ZEROBASE" }),
            aligned);

        Assert.False(res.LineSeries[0].HasValidBase);
        Assert.False(res.LineSeries[1].HasValidBase);
        Assert.All(res.LineSeries[0].Values, v => Assert.Null(v));
        Assert.All(res.LineSeries[1].Values, v => Assert.Null(v));
    }

    [Fact]
    public void ComputeVisibleSymmetricHalfSpan_ScansOnlyVisibleRangeAndAppliesMinFloor()
    {
        // Off-screen spike at index 0 (+300%) must NOT blow up scale when visible window is [1..2] (+/- 10%)
        var candles = BuildCandles(400m, 100m, 110m);
        var result = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            StartDay.AddDays(1),
            new RelativePerformanceLineOptions(ShowPreLine: true, PreLinePeriodBars: 1, ShowPostLine: true, PostLinePeriodBars: 1));

        // Window offsets: 0 -> idx0 (400 => +300%), 1 -> idx1 (100 => 0%), 2 -> idx2 (110 => +10%)
        decimal visibleOnlyM = RelativePerformanceLineValues.ComputeVisibleSymmetricHalfSpan(result, minVisibleOffsetIndex: 1, maxVisibleOffsetIndex: 2);
        Assert.Equal(10m * RelativePerformanceLineDefaults.HeadroomMultiplier, visibleOnlyM);

        // Flat zero visible window (only offset 1 visible => 0%) must hit MinPercentSpan floor (1.0m)
        decimal flatM = RelativePerformanceLineValues.ComputeVisibleSymmetricHalfSpan(result, minVisibleOffsetIndex: 1, maxVisibleOffsetIndex: 1);
        Assert.Equal(RelativePerformanceLineDefaults.MinPercentSpan * RelativePerformanceLineDefaults.HeadroomMultiplier, flatM);
    }

    [Fact]
    public void Calculate_EmptyOrSingleCandle_And_NullOptions_HandleBoundariesSafely()
    {
        Assert.False(RelativePerformanceLineValues.Calculate("AAPL", null, StartDay).IsValid);
        Assert.False(RelativePerformanceLineValues.Calculate("AAPL", Array.Empty<CoreCandleData>(), StartDay).IsValid);

        var single = BuildCandles(100m);
        var singleRes = RelativePerformanceLineValues.Calculate("AAPL", single, StartDay);
        Assert.True(singleRes.IsValid);
        Assert.Equal(0, singleRes.AnchorTimelineIndex);
        Assert.Equal(0m, singleRes.LineSeries[0].Values[singleRes.AnchorOffsetIndex]);
        Assert.False(singleRes.LineSeries[1].HasValidBase); // lag j0 = -20 < 0
    }

    [Fact]
    public void NormalizeComparisonSymbols_DeduplicatesAliasesAndCapsAtMaxTargets()
    {
        var raw = new[]
        {
            " ^GSPC ", "GSPC", "7203.T", "7203-T", "MSFT", "NVDA", "AMZN", "GOOG", "META", "TSLA", "AVGO", "ORCL", "NFLX", "AMD", "INTC"
        };

        var normalized = RelativePerformanceLineValues.NormalizeComparisonSymbols("^GSPC", raw);

        Assert.Equal(RelativePerformanceLineDefaults.MaxComparisonTargets, normalized.Count);
        Assert.DoesNotContain("GSPC", normalized);
        Assert.DoesNotContain("^GSPC", normalized);
        Assert.Single(normalized, s => s.StartsWith("7203", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildCalculatedValues_FormatsInEnUsCulture()
    {
        var candles = BuildCandles(100m, 125m);
        var anchor = new DrawingAnchor(StartDay, 100m);
        var res = RelativePerformanceLineValues.Calculate(
            "AAPL",
            candles,
            StartDay,
            new RelativePerformanceLineOptions(ShowPreLine: false, ShowPostLine: true, PostLinePeriodBars: 1));

        var rows = RelativePerformanceLineValues.BuildCalculatedValues(res, anchor, StartDay.AddDays(1), DefaultColor);

        Assert.Equal("LineDate", rows[0].Key);
        Assert.Equal("Offset", rows[1].Key);
        Assert.Equal("Mode", rows[2].Key);
        Assert.Equal("Series_AAPL", rows[3].Key);
        Assert.Equal("+25.00%", rows[3].FormattedText);
        Assert.Equal(25m, rows[3].NumericValue);

        // Cursor strictly outside [PlotTimestamps] returns "-" instead of clamping to endpoint
        var outOfWindowRows = RelativePerformanceLineValues.BuildCalculatedValues(res, anchor, StartDay.AddDays(10), DefaultColor);
        Assert.Null(outOfWindowRows[3].NumericValue);
        Assert.Equal("-", outOfWindowRows[3].FormattedText);
    }
}
