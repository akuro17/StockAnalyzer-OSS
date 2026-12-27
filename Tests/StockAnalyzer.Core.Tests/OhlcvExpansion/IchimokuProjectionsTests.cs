using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Diagnostics.Tracing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class IchimokuProjectionsTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.IchimokuProjections;
    private static readonly string[] Keys = ["Wave", "NTarget", "VTarget", "ETarget", "NTTarget", "TimeHit"];
    private static readonly string[] PriceKeys = ["NTarget", "VTarget", "ETarget", "NTTarget"];
    private static CoreCandleData Bar(int t, decimal c, long volume = 100)
        => new(new DateTime(2020, 1, 1).AddDays(t), c, c, c, c, volume);
    private static CoreCandleData[] Case(params decimal[] prices)
        => prices.Select((price, index) => Bar(index, price)).ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmedTriplePersistsWithInclusiveBasicTimeHits(bool bearish)
    {
        var prices = bearish ? new decimal[] { 10, 20, 10, 15, 14 } : [20m, 10m, 20m, 15m, 16m];
        var bars = Case(prices.Concat(Enumerable.Repeat(prices[^1], 35)).ToArray());
        var ci = new CoreIchimokuProjectionsIndicator();
        var full = ci.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        Assert.Same(full.MainValues, full.GetSeries("Wave"));
        decimal[] expected = bearish ? [-1m, 5m, 5m, 0m, 10m] : [1m, 25m, 25m, 30m, 20m];
        for (int t = 0; t < bars.Length; t++)
        {
            for (int k = 0; k < expected.Length; k++)
                Assert.Equal(t < 4 ? null : expected[k], full.GetSeries(Keys[k])[t]);
            Assert.Equal(t < 4 ? null : t is 11 or 19 or 28 ? 1m : 0m, full.GetSeries("TimeHit")[t]);
        }
        for (int count = 1; count <= bars.Length; count++)
        {
            var prefix = ci.Calculate(bars[..count]);
            foreach (string key in Keys) Assert.Equal(full.GetSeries(key).Take(count), prefix.GetSeries(key));
        }
        log.WriteLine($"side={expected[0]} wave/N/V/E/NT={string.Join(",", expected)} time hits=11,19,28; {bars.Length} prefixes exact");
    }

    [Fact]
    public void DelayedConfirmationDoesNotBackfillAndNewInvalidTripleClearsAllColumns()
    {
        var values = new List<decimal> { 20, 10, 20, 15 };
        values.AddRange(Enumerable.Repeat(15m, 9));
        values.Add(16m);
        values.AddRange(Enumerable.Repeat(16m, 18));
        values.AddRange(new decimal[] { 30, 27 });
        var ci = new CoreIchimokuProjectionsIndicator();
        var result = ci.Calculate(Case(values.ToArray()));
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        foreach (string key in Keys) Assert.All(result.GetSeries(key).Take(13), Assert.Null);
        Assert.Equal(1m, result.MainValues[13]);
        Assert.Equal(0m, result.GetSeries("TimeHit")[13]);
        Assert.Equal(1m, result.GetSeries("TimeHit")[19]);
        Assert.Equal(1m, result.GetSeries("TimeHit")[28]);
        Assert.Equal(1m, result.MainValues[^2]);
        foreach (string key in Keys) Assert.Null(result.GetSeries(key)[^1]);
    }

    [Fact]
    public void ExistingDrawingOperationOrderIsAuthoritativeEvenAtDecimalBoundaries()
    {
        var ci = new CoreIchimokuProjectionsIndicator();
        decimal[][] cases =
        [
            [5e28m, 4e28m, 5e28m, 4.5e28m, 4.8e28m],
            [5m, 9m, 5m, 6.0000000000000000000000000001m, 5m]
        ];
        decimal[][] expected =
        [
            [5.5e28m, 5.5e28m, 6e28m, 5e28m],
            [2.0000000000000000000000000001m, 3.9999999999999999999999999999m, 1m, 3.0000000000000000000000000002m]
        ];
        var scratch = new ProjectionTargetResult[TargetPriceProjectionValues.MaxTargets];
        for (int j = 0; j < cases.Length; j++)
        {
            var x = cases[j];
            var full = ci.Calculate(Case(x));
            Assert.True(full.IsSuccessful, full.ErrorMessage);
            int count = TargetPriceProjectionValues.Targets(x[1], x[2], x[3], new(true, false, true, true, true), scratch);
            Assert.Equal(4, count);
            Assert.Equal(new[] { "V", "N", "E", "NT" }, scratch.Take(count).Select(s => s.Name));
            for (int k = 0; k < PriceKeys.Length; k++)
            {
                decimal drawing = scratch[k == 0 ? 1 : k == 1 ? 0 : k].Price;
                Assert.Equal(expected[j][k], drawing);
                Assert.Equal(drawing, full.GetSeries(PriceKeys[k])[^1]);
            }
            log.WriteLine($"sample{j + 1}: {string.Join(",", expected[j])}");
        }
    }

    [Fact]
    public void ActualOverflowPreservesEarlierOutputsAndRestartsAllColumns()
    {
        var prefix = Case(5e28m, 4e28m, 5e28m, 4.5e28m, 4.8e28m, 2e28m, 6e28m, 4e28m, 4.5e28m);
        var suffix = Case(20, 10, 20, 15, 16, 16);
        var bars = prefix.Concat(suffix.Select((x, i) => x with { Timestamp = prefix[^1].Timestamp.AddDays(i + 1) })).ToArray();
        var ci = new CoreIchimokuProjectionsIndicator();
        var result = ci.Calculate(bars);
        var before = ci.Calculate(prefix[..^1]);
        var recovery = ci.Calculate(bars[prefix.Length..]);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(6e28m, result.GetSeries("ETarget")[4]);
        foreach (string key in Keys)
        {
            Assert.Equal(before.GetSeries(key), result.GetSeries(key).Take(prefix.Length - 1));
            Assert.Null(result.GetSeries(key)[prefix.Length - 1]);
            Assert.Equal(recovery.GetSeries(key), result.GetSeries(key).Skip(prefix.Length));
        }
        Assert.Equal(30m, result.GetSeries("ETarget")[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void BadBarsResetAndZeroVolumeIsValid(int variant)
    {
        var bars = Case(20, 10, 20, 15, 16, 16, 20, 10, 20, 15, 16, 16);
        bars[5] = variant switch
        {
            0 => bars[5] with { Volume = -1 },
            1 => bars[5] with { Low = -1 },
            2 => bars[5] with { High = 1 },
            _ => bars[5] with { Open = 0 }
        };
        bars[10] = bars[10] with { Volume = 0 };
        var ci = new CoreIchimokuProjectionsIndicator();
        var r = ci.Calculate(bars);
        var pre = ci.Calculate(bars[..5]);
        var post = ci.Calculate(bars[6..]);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        foreach (string key in Keys)
        {
            Assert.Equal(pre.GetSeries(key), r.GetSeries(key).Take(5));
            Assert.Null(r.GetSeries(key)[5]);
            Assert.Equal(post.GetSeries(key), r.GetSeries(key).Skip(6));
        }
        Assert.Equal(1m, r.MainValues[10]);
    }

    [Fact]
    public void NullEmptyFlatAndNonIncreasingTimeDoNotPublishStaleValues()
    {
        var ci = new CoreIchimokuProjectionsIndicator();
        var bars = Case(20, 10, 20, 15, 16);
        foreach (var bad in new IReadOnlyList<CoreCandleData>[] { null!, [bars[0], bars[0]], [bars[1], bars[0]], [bars[0], null!] })
        {
            Assert.NotNull(ci.Calculate(bars).MainValues[^1]);
            var failure = ci.Calculate(bad!);
            Assert.False(failure.IsSuccessful);
            Assert.Contains(bad is null ? "null" : "index 1", failure.ErrorMessage);
            Assert.Empty(ci.Wave); Assert.Empty(ci.NTarget); Assert.Empty(ci.VTarget);
            Assert.Empty(ci.ETarget); Assert.Empty(ci.NTTarget); Assert.Empty(ci.TimeHit);
        }
        Assert.Empty(ci.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.All(ci.Calculate(bars[..1]).MainValues, Assert.Null);
        Assert.All(ci.Calculate(Case(Enumerable.Repeat(100m, 30).ToArray())).MainValues, Assert.Null);
    }

    [Fact]
    public void PlotFourPricesOnlyAndKeepAllSixNamedDataValues()
    {
        Assert.False(IndicatorFactory.IsRegisteredStatic(Type));
        Assert.DoesNotContain(DefaultCoreIndicatorSettings.GetDefault(), s => s.TypeEnum == Type);
        var settings = new CoreIchimokuProjectionsIndicator().GetDefaultSettings();
        Assert.True(settings.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Trend, settings.Category);
        Assert.Equal(PriceKeys, settings.SeriesColors.Select(s => s.Name));
        var original = settings.SeriesColors.ToArray();
        original[0].IsVisible = false;
        DefaultCoreIndicatorSettings.AutoHeal(settings);
        Assert.Equal(original, settings.SeriesColors);
        Assert.False(original[0].IsVisible);
        foreach (string key in new[] { "Main", "Wave", "TimeHit" }) Assert.True(IndicatorChartSuppression.IsSuppressed(Type, key));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, "Main"));
        Assert.Null(IndicatorOutputUnitCatalog.GetSeriesUnits(Type));
        foreach (string key in Keys) Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, key));
        foreach (string key in PriceKeys)
        {
            Assert.False(IndicatorChartSuppression.IsSuppressed(Type, key));
        }
        var rule = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = Type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
    }

    [Fact]
    public void TimeNumbersRetainTheCanonicalOrderAndBasicSubset()
    {
        Assert.Equal(new[] { 9, 17, 26, 33, 42, 51, 65, 76, 83, 97, 101, 129, 172, 226, 676 }, IchimokuTimeNumbers.AllNumbers.ToArray());
        Assert.Equal(new[] { 9, 17, 26 }, IchimokuTimeNumbers.BasicNumbers.ToArray());
        Assert.Equal(676, IchimokuTimeNumbers.GrandCycle);
    }

    [Fact]
    public void PureLoopAllocatesNothingAndRentalReturnsOnCancellation()
    {
        var input = Case(20, 10, 20, 15, 16, 16, 30, 27, 36, 27, 34);
        var bars = input.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var columns = Keys.Select(_ => new decimal?[bars.Length]).ToArray();
        var scratch = new ProjectionTargetResult[TargetPriceProjectionValues.MaxTargets];
        var ctx = new PatternSeriesContext(bars, bars.Length);
        void Run() => IchimokuProjectionsMath.Fill(ctx, columns[0], columns[1], columns[2], columns[3], columns[4], columns[5], scratch, default);
        Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
        var ci = new CoreIchimokuProjectionsIndicator();
        using var cancel = new CancellationTokenSource();
        using var watch = new PoolWatch(cancel);
        watch.Thread = Environment.CurrentManagedThreadId;
        Assert.ThrowsAny<OperationCanceledException>(() => ci.CalculateAsync(input, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        watch.Thread = 0;
        Assert.Single(watch.Rented);
        Assert.Equal(watch.Rented, watch.Returned);
        Assert.Equal(1m, ci.Calculate(input).MainValues[4]);
        log.WriteLine($"loop={allocated} B; rent={watch.Rented.Count}; return={watch.Returned.Count}; same handle=true");
    }

    private sealed class PoolWatch(CancellationTokenSource cancel) : EventListener
    {
        internal int Thread; internal readonly List<int> Rented = new(), Returned = new();
        private readonly int pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode();
        protected override void OnEventSourceCreated(EventSource src) { if (src.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(src, EventLevel.Verbose); }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Thread == 0 || Thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p || p[2] is not int id || id != pool || p[0] is not int buffer) return;
            if (e.EventName == "BufferRented") { Rented.Add(buffer); cancel.Cancel(); }
            if (e.EventName == "BufferReturned") Returned.Add(buffer);
        }
    }
}
