using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Diagnostics.Tracing;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class MarketPhasesTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.MarketPhases;
    private static CoreCandleData Bar(int i, decimal close, decimal high, decimal low, long volume = 0)
        => new(new DateTime(2020, 1, 1).AddDays(i), close, high, low, close, volume);
    private static CoreCandleData[] Case()
    {
        var bars = Enumerable.Range(0, 68).Select(i => Bar(i, 102, 105, 100)).ToArray();
        bars[20] = Bar(20, 105, 105, 100);
        bars[22] = Bar(22, 106, 106, 106);
        bars[44] = Bar(44, 99, 99, 99);
        for (int i = 45; i < bars.Length; i++) bars[i] = Bar(i, 100, 101, 99);
        return bars;
    }

    [Fact]
    public void LimitsAreStrictAndDurationsIncludeTheTransitionBar()
    {
        var bars = Case();
        var ci = IndicatorFactory.CreateStatic(Type);
        var full = ci.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        Assert.Same(full.MainValues, full.GetSeries("Phase"));
        var duration = full.GetSeries("BarsInState");
        for (int t = 0; t < 20; t++) { Assert.Null(full.MainValues[t]); Assert.Null(duration[t]); }
        foreach (var (index, phase, age) in new[] { (20, 0, 1), (21, 0, 2), (22, 2, 1), (23, 2, 2), (42, 2, 21), (43, 3, 1), (44, 4, 1), (63, 4, 20), (64, 1, 1), (65, 1, 2) })
        {
            Assert.Equal(phase, full.MainValues[index]);
            Assert.Equal(age, duration[index]);
            log.WriteLine($"t={index}: Phase={full.MainValues[index]}, BarsInState={duration[index]}");
        }
        for (int n = 1; n <= bars.Length; n++)
        {
            var shortRun = ci.Calculate(bars[..n]);
            Assert.Equal(full.MainValues.Take(n), shortRun.MainValues);
            Assert.Equal(duration.Take(n), shortRun.GetSeries("BarsInState"));
        }
        Assert.NotEqual(full.MainValues[43], ci.Calculate(bars[23..44]).MainValues[^1]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void InvalidBarRestartsUnknownAndDoesNotKeepTheOldDuration(int kind)
    {
        var bars = Case();
        bars[23] = kind switch { 0 => bars[23] with { Low = 0m }, 1 => bars[23] with { High = 1m }, _ => bars[23] with { Volume = -1 } };
        var result = IndicatorFactory.CreateStatic(Type).Calculate(bars);
        Assert.Equal(2m, result.MainValues[22]);
        foreach (string name in new[] { "Phase", "BarsInState" })
            Assert.All(result.GetSeries(name).Skip(23).Take(21), Assert.Null);
        Assert.Equal(4m, result.MainValues[44]);
        Assert.Equal(1m, result.GetSeries("BarsInState")[44]);
    }

    [Fact]
    public void BreakTakesPrecedenceOverNarrowRangeAndBoundaryEqualityIsNotABreak()
    {
        var bars = Enumerable.Range(0, 24).Select(i => Bar(i, 100, 100, 100)).ToArray();
        bars[20] = Bar(20, 105, 105, 100);
        bars[21] = Bar(21, 100, 105, 100);
        bars[22] = Bar(22, 99, 99, 99);
        bars[23] = Bar(23, 106, 106, 106);
        var actual = IndicatorFactory.CreateStatic(Type).Calculate(bars);
        Assert.Equal(new decimal?[] { 2, 3, 4, 2 }, actual.MainValues.Skip(20));
        Assert.All(actual.GetSeries("BarsInState").Skip(20), value => Assert.Equal(1m, value));
        bars[20] = Bar(20, 105.0001m, 105.0001m, 100);
        Assert.Equal(2m, IndicatorFactory.CreateStatic(Type).Calculate(bars).MainValues[21]);
    }

    [Fact]
    public void AllValidDecimalsAreRepresentableAndBadTimestampsDoNotPublishPartialResults()
    {
        var ci = (CoreMarketPhasesIndicator)IndicatorFactory.CreateStatic(Type);
        var bars = Enumerable.Range(0, 23).Select(i => Bar(i, decimal.MaxValue, decimal.MaxValue, 0.0000000000000000000000000001m)).ToArray();
        var r = ci.Calculate(bars);
        Assert.Equal(new decimal?[] { 0, 0, 0 }, r.MainValues.Skip(20));
        Assert.Equal(new decimal?[] { 1, 2, 3 }, r.GetSeries("BarsInState").Skip(20));
        Assert.Null(ci.Calculate(bars[..1]).MainValues[0]);
        Assert.Empty(ci.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new IReadOnlyList<CoreCandleData>[] { null!, new[] { bars[0], bars[0] }, new[] { bars[1], bars[0] }, new[] { bars[0], null! } })
        {
            var failed = ci.Calculate(bad!);
            Assert.False(failed.IsSuccessful);
            Assert.Contains(bad is null ? "null" : "index 1", failed.ErrorMessage);
            Assert.Empty(ci.BarsInState);
        }
        Assert.Equal(r.MainValues, ci.Calculate(bars).MainValues);
    }

    [Fact]
    public void PlotPhaseOnlyAndKeepDurationInTheDataWindow()
    {
        var settings = IndicatorFactory.CreateStatic(Type).GetDefaultSettings();
        Assert.False(settings.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Trend, settings.Category);
        Assert.Equal(0m, settings.MinValue);
        Assert.Equal(4m, settings.MaxValue);
        Assert.Equal("Phase", Assert.Single(settings.SeriesColors).Name);
        var original = settings.SeriesColors.Single();
        original.IsVisible = false;
        foreach (string key in new[] { "Main", "BarsInState" }) settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
        DefaultCoreIndicatorSettings.AutoHeal(settings);
        DefaultCoreIndicatorSettings.AutoHeal(settings);
        Assert.Same(original, Assert.Single(settings.SeriesColors));
        Assert.False(original.IsVisible);
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "BarsInState"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "Phase"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, "BarsInState"));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal("dimensionless", units["Phase"]);
        Assert.Equal("bars", units["BarsInState"]);
        var rule = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = Type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(rule));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(rule));
    }

    [Fact]
    public void PureLoopAllocatesNothingAndRentalReturnsOnCancellation()
    {
        var input = Case();
        var bars = input.Select(c => new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var phases = new decimal?[bars.Length];
        var durations = new decimal?[bars.Length];
        void Run() => MarketPhasesMath.Fill(bars, phases, durations, default);
        Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
        var ci = (CoreMarketPhasesIndicator)IndicatorFactory.CreateStatic(Type);
        using var cancel = new CancellationTokenSource();
        using var watch = new PoolWatch(cancel);
        watch.Thread = Environment.CurrentManagedThreadId;
        Assert.ThrowsAny<OperationCanceledException>(() => ci.CalculateAsync(input, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        watch.Thread = 0;
        Assert.Single(watch.Rented);
        Assert.Equal(watch.Rented, watch.Returned);
        Assert.Equal(0m, ci.Calculate(input).MainValues[20]);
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
