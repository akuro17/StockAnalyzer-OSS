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
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class DowConfirmationTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.DowConfirmation;
    private static CoreCandleData Bar(int t, decimal c, long volume = 100)
        => new(new DateTime(2020, 1, 1).AddDays(t), c, c, c, c, volume);
    private static CoreCandleData[] Case(int side = 1)
        => Enumerable.Range(0, 48).Select(t =>
        {
            decimal c = 100 + (t % 2) * 30 + side * t;
            return Bar(t, c, t % 2 == 1 ? 180 : 90);
        }).ToArray();

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void FourConfirmedPivotsUseTheirConfirmationBarAndVolumeIsIndependent(int side)
    {
        var bars = Case(side);
        var ci = IndicatorFactory.CreateStatic(Type);
        var full = ci.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        Assert.Same(full.MainValues, full.GetSeries("Trend"));
        var confirmation = full.GetSeries("VolumeConfirmed");
        Assert.All(full.MainValues.Take(4), Assert.Null);
        Assert.All(confirmation.Take(20), Assert.Null);
        for (int t = 4; t < bars.Length; t++)
        {
            Assert.Equal((decimal)side, full.MainValues[t]);
            if (t >= 20)
            {
                // Alternating volumes: prior mean = (10*90 + 10*180)/20 = 135.
                decimal want = side == 1 && t % 2 == 1 ? 1m : 0m;
                Assert.Equal(want, confirmation[t]);
            }
        }
        for (int n = 1; n <= bars.Length; n++)
        {
            var shortRun = ci.Calculate(bars[..n]);
            Assert.Equal(full.MainValues.Take(n), shortRun.MainValues);
            Assert.Equal(confirmation.Take(n), shortRun.GetSeries("VolumeConfirmed"));
        }
        log.WriteLine($"side={side}, t4={full.MainValues[4]}/{confirmation[4]}, t20={full.MainValues[20]}/{confirmation[20]}, t21={full.MainValues[21]}/{confirmation[21]}");
    }

    [Fact]
    public void ZeroAndEqualVolumesAndOpposingPivotsNeverConfirm()
    {
        var ci = IndicatorFactory.CreateStatic(Type);
        var bars = Enumerable.Range(0, 26).Select(i => Bar(i, i % 2 == 0 ? 100 - i : 130 + i)).ToArray();
        bars[21] = bars[21] with { Volume = 0 };
        var result = ci.Calculate(bars);
        Assert.Equal(0m, result.MainValues[21]);
        Assert.Null(result.GetSeries("VolumeConfirmed")[21]);
        Assert.Equal(0m, result.GetSeries("VolumeConfirmed")[20]);
        bars = Case().Select(c => c with { Volume = 0 }).ToArray();
        bars[21] = bars[21] with { Volume = 10 };
        result = ci.Calculate(bars);
        Assert.Equal(1m, result.MainValues[21]);
        Assert.Null(result.GetSeries("VolumeConfirmed")[21]);
        bars = Case().Select(c => c with { Volume = long.MaxValue }).ToArray();
        result = ci.Calculate(bars);
        Assert.Equal(1m, result.MainValues[21]);
        Assert.Equal(0m, result.GetSeries("VolumeConfirmed")[21]);
        bars = Case(-1);
        bars[20] = bars[20] with { Volume = 136 };
        Assert.Equal(1m, ci.Calculate(bars).GetSeries("VolumeConfirmed")[20]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void BadInputOrOverflowRestartsOnlyTheNewSegment(int kind)
    {
        var ci = IndicatorFactory.CreateStatic(Type);
        var bars = Case().Concat(Case().Select(c => c with { Timestamp = c.Timestamp.AddDays(48) })).ToArray();
        if (kind == 3)
        {
            bars[24] = Bar(24, 0.0000000000000000000000000001m);
            bars[25] = Bar(25, decimal.MaxValue);
            // A strictly lower confirmed extreme followed by a jump which cannot be expressed as a decimal ratio.
        }
        else bars[25] = kind switch { 0 => Bar(25, 0), 1 => bars[25] with { High = 1 }, _ => bars[25] with { Volume = -1 } };
        var result = ci.Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        var prefix = ci.Calculate(bars[..25]);
        var suffix = ci.Calculate(bars[26..]);
        foreach (string key in new[] { "Trend", "VolumeConfirmed" })
        {
            Assert.Equal(prefix.GetSeries(key), result.GetSeries(key).Take(25));
            Assert.Null(result.GetSeries(key)[25]);
            Assert.Equal(suffix.GetSeries(key), result.GetSeries(key).Skip(26));
            Assert.Contains(result.GetSeries(key).Skip(26), v => v.HasValue);
        }
    }

    [Fact]
    public void NullFlatAndOutOfOrderInputsDoNotPublishStaleValues()
    {
        var ci = (CoreDowConfirmationIndicator)IndicatorFactory.CreateStatic(Type);
        var bars = Case();
        foreach (var bad in new IReadOnlyList<CoreCandleData>[] { null!, new[] { bars[0], bars[0] }, new[] { bars[1], bars[0] }, new[] { bars[0], null! } })
        {
            Assert.NotNull(ci.Calculate(bars).MainValues[^1]);
            var failed = ci.Calculate(bad!);
            Assert.False(failed.IsSuccessful);
            Assert.Contains(bad is null ? "null" : "index 1", failed.ErrorMessage);
            Assert.Empty(ci.Trend);
            Assert.Empty(ci.VolumeConfirmed);
        }
        Assert.Empty(ci.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Null(ci.Calculate(bars[..1]).MainValues[0]);
        Assert.All(ci.Calculate(Enumerable.Range(0, 48).Select(i => Bar(i, 100)).ToArray()).MainValues, Assert.Null);
    }

    [Fact]
    public void PlotTrendOnlyAndKeepConfirmationInTheDataWindow()
    {
        var settings = IndicatorFactory.CreateStatic(Type).GetDefaultSettings();
        Assert.False(settings.IsOverlay);
        Assert.Equal(CoreIndicatorCategory.Trend, settings.Category);
        Assert.Equal(-1m, settings.MinValue);
        Assert.Equal(1m, settings.MaxValue);
        Assert.Equal("Trend", Assert.Single(settings.SeriesColors).Name);
        var original = settings.SeriesColors.Single();
        original.IsVisible = false;
        foreach (string key in new[] { "Main", "VolumeConfirmed" }) settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
        DefaultCoreIndicatorSettings.AutoHeal(settings);
        DefaultCoreIndicatorSettings.AutoHeal(settings);
        Assert.Same(original, Assert.Single(settings.SeriesColors));
        Assert.False(original.IsVisible);
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "VolumeConfirmed"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "Trend"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, "VolumeConfirmed"));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal("dimensionless", units["Trend"]);
        Assert.Equal("boolean", units["VolumeConfirmed"]);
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
        var ctx = new PatternSeriesContext(bars, bars.Length);
        void Run() => DowConfirmationMath.Fill(ctx, phases, durations, default);
        Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, allocated);
        var ci = (CoreDowConfirmationIndicator)IndicatorFactory.CreateStatic(Type);
        using var cancel = new CancellationTokenSource();
        using var watch = new PoolWatch(cancel);
        watch.Thread = Environment.CurrentManagedThreadId;
        Assert.ThrowsAny<OperationCanceledException>(() => ci.CalculateAsync(input, new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        watch.Thread = 0;
        Assert.Single(watch.Rented);
        Assert.Equal(watch.Rented, watch.Returned);
        Assert.Equal(1m, ci.Calculate(input).MainValues[20]);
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
