using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Diagnostics.Tracing;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class DailyAmdTests(ITestOutputHelper log)
{
    private static readonly DateTime Start = new(2024, 1, 1);
    private static CoreCandleData Bar(int t, decimal low = 100, decimal high = 104, decimal close = 102) =>
        new(Start.AddDays(t), close, high, low, close, 0);
    private static CoreCandleData[] Range(int n) => Enumerable.Range(0, n).Select(i => Bar(i)).ToArray();
    private static CoreDailyAmdIndicator Create() => Assert.IsType<CoreDailyAmdIndicator>(IndicatorFactory.CreateStatic(IndicatorType.DailyAmd));
    private static IReadOnlyList<CoreCandleData> Proven(CoreCandleData[] x, int start = 0) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(start == 0 ? x : x[start..], x, TimeFrame.D1);
    private static IIndicatorResult Run(CoreCandleData[] x)
    {
        var r = Create().Calculate(Proven(x));
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "Phase", "Side" }, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("Phase"));
        return r;
    }
    private static void AssertPrefixes(CoreCandleData[] x, IIndicatorResult r)
    {
        for (int i = 1; i <= x.Length; i++)
        {
            var prefix = Run(x[..i]);
            foreach (string key in r.SeriesNamesList) Assert.Equal(r.GetSeries(key).Take(i), prefix.GetSeries(key));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenRangeSweptThenClosedBeyondOppositeEdge(bool mirror)
    {
        var x = Range(14);
        x[10] = Bar(10, 99, 103, 101); x[11] = Bar(11, 101, 106, 105);
        if (mirror) x = x.Select(b => b with { Open = 204 - b.Open, High = 204 - b.Low, Low = 204 - b.High, Close = 204 - b.Close }).ToArray();
        var r = Run(x);
        Assert.All(r.MainValues.Take(9), Assert.Null);
        Assert.All(r.GetSeries("Side").Take(9), Assert.Null);
        Assert.Equal(new decimal?[] { 1, 2, 3, 0, 0 }, r.MainValues.Skip(9));
        int sign = mirror ? -1 : 1;
        Assert.Equal(new decimal?[] { 0, sign, sign, 0, 0 }, r.GetSeries("Side").Skip(9));
        var tail = Create().Calculate(Proven(x, 11));
        foreach (string key in r.SeriesNamesList) Assert.Equal(r.GetSeries(key).Skip(11), tail.GetSeries(key));
        AssertPrefixes(x, r);
    }

    [Theory]
    [InlineData(99, 106, 105, 0)]
    [InlineData(99, 106, 101, 0)]
    [InlineData(99, 104, 100, 0)]
    [InlineData(100, 106, 104, 0)]
    [InlineData(100, 104, 104, 2)]
    [InlineData(100, 104, 100, 2)]
    [InlineData(100, 106, 105, 3)]
    public void DualBreachPrecedesDistributionAndWickWithoutClosingBreakResets(int low, int high, int close, int expected)
    {
        var x = Range(12); x[10] = Bar(10, 99, 104, 100); x[11] = Bar(11, low, high, close);
        var r = Run(x);
        Assert.Equal(2m, r.MainValues[10]); Assert.Equal(expected, r.MainValues[11]);
        Assert.Equal(expected == 0 ? 0m : 1m, r.GetSeries("Side")[11]);
    }

    [Theory]
    [InlineData(false, 10, 2)]
    [InlineData(false, 11, 0)]
    [InlineData(true, 10, 3)]
    [InlineData(true, 11, 0)]
    public void AgeIsSinceTheCurrentPhaseEntryAndTenIsInclusive(bool inSecond, int age, int expected)
    {
        int end = (inSecond ? 10 : 9) + age;
        var x = Range(end + 1);
        if (inSecond) x[10] = Bar(10, 99, 103, 101);
        x[end] = inSecond ? Bar(end, 101, 106, 105) : Bar(end, 99, 103, 101);
        var r = Run(x);
        Assert.Equal(expected, r.MainValues[^1]); Assert.Equal(expected == 0 ? 0m : 1m, r.GetSeries("Side")[^1]);
        AssertPrefixes(x, r);
    }

    [Fact]
    public void AccumulationRequiresPositiveWidthAndInsideCloseAndUsesOnlyTenBars()
    {
        var x = Range(12);
        x[9] = Bar(9, 100, 105, 105); x[10] = Bar(10, 100, 106, 106);
        var r = Run(x); Assert.Equal(1m, r.MainValues[9]); Assert.Equal(0m, r.MainValues[10]);
        x[9] = Bar(9, 100, 105.01m, 104); Assert.Equal(0m, Run(x).MainValues[9]);
        x = Range(11); x[0] = Bar(0, 90, 111, 100); var y = Run(x);
        Assert.Equal(0m, y.MainValues[9]); Assert.Equal(1m, y.MainValues[10]);
        foreach (decimal flat in new[] { 1m, decimal.MaxValue })
        {
            var z = Run(Enumerable.Range(0, 10).Select(i => Bar(i, flat, flat, flat)).ToArray());
            Assert.Equal(0m, z.MainValues[^1]);
        }
        // The allowed positive domain bounds U-D and 0.05*D by MaxValue, even at this extreme.
        var extreme = Range(10); extreme[^1] = Bar(9, 0.0000000000000000000000000001m, decimal.MaxValue, 102);
        Assert.Equal(0m, Run(extreme).MainValues[^1]);
    }

    [Fact]
    public void CanonicalInputAndBadBarRecoveryNeverReuseStaleOutputs()
    {
        var x = Range(23); var ind = Create();
        foreach (var bar in new[] { Bar(10, 0, 104, 102), Bar(10, -1, 104, 102), Bar(10, 105, 104, 102), Bar(10) with { Volume = -1 } })
        {
            x[10] = bar;
            var r = ind.Calculate(Proven(x)); Assert.True(r.IsSuccessful, r.ErrorMessage);
            foreach (string k in r.SeriesNamesList)
            {
                Assert.All(r.GetSeries(k).Skip(10).Take(10), Assert.Null);
                Assert.Equal(Run(Range(13)).GetSeries(k).Take(12), r.GetSeries(k).Skip(11));
            }
            Assert.Equal(1m, r.MainValues[20]);
            AssertPrefixes(x, r);
        }
        Assert.False(ind.Calculate(x).IsSuccessful); Assert.Empty(ind.Side);
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new[] { x[0], x[0] with { Timestamp = Start.AddTicks(-1) }, null })
        {
            var r = ind.Calculate(Proven(new[] { x[0], bad! })); Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage); Assert.Empty(ind.Side);
        }
        Assert.False(ind.CalculateSeries([1m, 2m]).IsSuccessful);
    }

    [Fact]
    public void DeclaredStateOutputsAndCanonicalFullHistoryAreRegistered()
    {
        const IndicatorType type = IndicatorType.DailyAmd;
        var s = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        Assert.IsType<CoreDailyAmdParameter>(s.ParameterObject); Assert.False(s.IsOverlay);
        Assert.Contains("D1_BAR_APPROX", Create().Name);
        Assert.True(IndicatorTimeframePolicy.RequiresCanonicalDaily(type));
        Assert.Equal(10, s.ParameterObject!.GetRequiredWarmupBars());
        var cond = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(cond));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(cond));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(2, units.Count);
        foreach (string k in new[] { "Phase", "Side" })
        {
            Assert.Equal("dimensionless", units[k]); Assert.False(IndicatorChartSuppression.IsSuppressed(type, k));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, k));
        }
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Main"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type, "Main"));
    }

    [Fact]
    public void NoAllocationInFillAndReturnTheRentedBufferOnCancellation()
    {
        var x = Range(13);
        x[10] = Bar(10, 99, 103, 101); x[11] = Bar(11, 101, 106, 105);
        var bars = x.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var p = new decimal?[x.Length]; var s = new decimal?[x.Length];
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) DailyAmdMath.Fill(bars, 0, p, s, default); });
        Assert.Equal(0L, bytes); Assert.Equal(3m, p[11]); Assert.Equal(1m, s[11]);
        using var cancellation = new CancellationTokenSource();
        var proven = Proven(x); var ind = Create();
        using var listener = new PoolWatch(cancellation); listener.Thread = Environment.CurrentManagedThreadId;
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => ind.CalculateAsync(proven, new CoreExecutionContext(null, cancellation.Token)).GetAwaiter().GetResult());
        listener.Thread = 0; Assert.Equal(cancellation.Token, ex.CancellationToken);
        Assert.Single(listener.Rented); Assert.Equal(listener.Rented, listener.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={listener.Rented.Count}, return={listener.Returned.Count}, same={listener.Rented.SequenceEqual(listener.Returned)}");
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
