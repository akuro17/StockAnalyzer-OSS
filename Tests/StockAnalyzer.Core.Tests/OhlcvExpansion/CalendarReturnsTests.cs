using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class CalendarReturnsTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.CalendarReturns;
    private static CoreCandleData Bar(int i, decimal close, long volume = 1) =>
        new(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, volume);
    private static CandleData Raw(CoreCandleData c) => new(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
    private static CoreCalendarReturnsIndicator Create() =>
        Assert.IsType<CoreCalendarReturnsIndicator>(IndicatorFactory.CreateStatic(Type));
    private static IReadOnlyList<CoreCandleData> Proven(IReadOnlyList<CoreCandleData> bars) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars, bars, TimeFrame.D1);

    [Fact]
    public void PriorReturnsUseTheJointTradingMonthAndWeekdayWithoutYearReset()
    {
        // Every Jan. 8/15/22/29 and Feb. 5 below is Monday, Jan. 7 is Sunday.
        var bars = new[] { (2024, 1, 7, 100m), (2024, 1, 8, 110m), (2024, 1, 15, 55m),
            (2024, 1, 22, 55m), (2024, 1, 29, 55m), (2024, 2, 5, 66m), (2025, 1, 6, 66m) }
            .Select(v => new CoreCandleData(new DateTime(v.Item1, v.Item2, v.Item3, 23, 30, 0, DateTimeKind.Utc),
                v.Item4, v.Item4, v.Item4, v.Item4, 0)).ToArray();
        var ind = Create();
        var r = ind.Calculate(Proven(bars));
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "Samples", "Mean", "WinRate" }, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("Samples"));
        Assert.Equal(new decimal?[] { 0, 0, 1, 2, 3, 0, 4 }, r.MainValues);
        Assert.Equal(new decimal?[] { null, null, .1m, -.2m, -.4m / 3, null, -.1m }, r.GetSeries("Mean"));
        Assert.Equal(new decimal?[] { null, null, 1, .5m, 1m / 3, null, .25m }, r.GetSeries("WinRate"));
        var sliced = ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars[2..], bars, TimeFrame.D1));
        foreach (var name in r.SeriesNamesList)
            Assert.Equal(r.GetSeries(name).Skip(2), sliced.GetSeries(name));
        var u = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(3, u.Count); Assert.False(u.ContainsKey("Main")); // Alias is not a display series.
        Assert.Equal("bars", u["Samples"]); Assert.Equal("ratio", u["Mean"]); Assert.Equal("ratio", u["WinRate"]);
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type,"Samples"));
        foreach (var name in new[] { "Mean", "WinRate" })
        {
            Assert.True(IndicatorChartSuppression.IsSuppressed(Type,name));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type,name));
        }
        log.WriteLine("Samples=0,0,1,2,3,0,4; prior win fractions=null,null,1,0.5,1/3,null,0.25.");
    }

    [Fact]
    public void AllPrefixesAgreeWithIndependentGrouping()
    {
        var bars = Enumerable.Range(0, 103).Select(i => Bar(i, 75 + (7 * i * i + 3 * i) % 23)).ToArray();
        var ind = Create(); var full = ind.Calculate(Proven(bars));
        for (int t = 0; t < bars.Length; t++)
        {
            var date = bars[t].Timestamp;
            var past = Enumerable.Range(1, Math.Max(0, t-1))
                .Where(i => bars[i].Timestamp.Month == date.Month && bars[i].Timestamp.DayOfWeek == date.DayOfWeek)
                .Select(i => bars[i].Close / bars[i-1].Close - 1m).ToArray();
            Assert.Equal((decimal)past.Length, full.MainValues[t]);
            Assert.Equal(past.Length == 0 ? null : past.Sum() / past.Length, full.GetSeries("Mean")[t]);
            Assert.Equal(past.Length == 0 ? null : (decimal)past.Count(v => v > 0m) / past.Length, full.GetSeries("WinRate")[t]);
            var prefix = ind.Calculate(Proven(bars[..(t+1)]));
            foreach (var name in full.SeriesNamesList) Assert.Equal(full.GetSeries(name).Take(t+1), prefix.GetSeries(name));
        }
    }

    [Fact]
    public void BadBarOrOverflowInvalidatesWholeBarAndAllBuckets()
    {
        var ind = Create();
        foreach (var bad in new[] { Bar(28, 0), Bar(28,-1), Bar(28, 2) with { Low=3 }, Bar(28,2,-1), Bar(28,decimal.MaxValue) })
        {
            var bars = Enumerable.Range(0, 31).Select(i => Bar(i, i==27 ? 1e-28m : 1m)).ToArray();
            bars[28] = bad;
            var r = ind.Calculate(Proven(bars));
            Assert.True(r.IsSuccessful,r.ErrorMessage);
            Assert.True(r.MainValues[27] > 0m);
            foreach (var name in r.SeriesNamesList) Assert.Null(r.GetSeries(name)[28]);
            Assert.Equal(0m,r.MainValues[29]); Assert.Null(r.GetSeries("Mean")[29]); Assert.Null(r.GetSeries("WinRate")[30]);
        }
        // Each individual return fits, but adding two huge returns to the same bucket does not.
        var o = Enumerable.Range(0, 24).Select(i => Bar(i, (i==7 || i==14) ? decimal.MaxValue : 1m)).ToArray();
        var sum = ind.Calculate(Proven(o)); Assert.Equal(0m, sum.MainValues[7]);
        foreach (var name in sum.SeriesNamesList) Assert.Null(sum.GetSeries(name)[14]);
        Assert.Equal(0m,sum.MainValues[15]); Assert.Equal(0m,sum.MainValues[21]);
        var a = ind.Calculate(Proven(Enumerable.Range(0,24).Select(i => Bar(i,decimal.MaxValue)).ToArray()));
        Assert.Equal(0m,a.GetSeries("Mean")[23]); Assert.Equal(0m,a.GetSeries("WinRate")[23]);
        Assert.False(ind.Calculate(o).IsSuccessful); Assert.Empty(ind.Mean); Assert.Empty(ind.WinRate);
        Assert.False(ind.Calculate(null!).IsSuccessful); Assert.Empty(ind.Calculate([]).MainValues);
        foreach (var bad in new CoreCandleData?[]{null,Bar(0,1),Bar(-1,1)})
            Assert.False(ind.Calculate(Proven(new[]{Bar(0,1),bad!})).IsSuccessful);
        Assert.False(ind.CalculateSeries([1m,2m]).IsSuccessful);
    }

    [Fact]
    public void PureKernelUsesOnlyRequestedInputAndAllocatesNothing()
    {
        var bars = Enumerable.Range(0, 100).Select(i => Raw(Bar(i, i + 1))).ToArray();
        var a = new decimal?[100]; var b = new decimal?[100]; var d = new decimal?[100];
        a[^1] = b[^1] = d[^1] = -99m;
        long bytes = AllocationProbe.Minimum(() => { for (int k = 0; k < 100; k++)
            CalendarReturnsMath.Fill(bars, 99, 0, a, b, d, default); });
        Assert.Equal(0L, bytes); Assert.NotNull(a[98]); Assert.Equal(-99m, a[^1]);
        Assert.Equal(-99m, b[^1]); Assert.Equal(-99m, d[^1]);
        log.WriteLine($"P17 warmed pure loop: {bytes} B");
    }
    private sealed class RecordingDailySource(CandleData[] bars) : IDataService
    {
        public List<(TimeFrame Frame, int Count, DateTime First)> Reads { get; } = new();
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame frame, int count = 100)
        {
            var values = count == 0 ? bars : bars.TakeLast(count).ToArray();
            Reads.Add((frame, count, values[0].Timestamp));
            return Task.FromResult<IReadOnlyList<CandleData>>(values);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SameOriginAcrossChartFilterAndPreparedBacktest(bool overflow)
    {
        var bars = Enumerable.Range(0, 41).Select(i => Bar(i, i + 1)).ToArray();
        if (overflow) { bars[39] = Bar(39, 1e-28m); bars[40] = Bar(40, decimal.MaxValue); }
        var raw = bars.Select(Raw).ToArray();
        var factory = new IndicatorFactory();
        var condition = new ScreenerIndicatorEntry
        {
            LeftHand = new() { IndicatorType = Type, CategoryType = ScreenerItemCategoryType.Indicator },
            Operator = ComparisonOperator.GreaterThanOrEqual, TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = 1m, IsEnabled = true
        };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.Equal(1, new CoreCalendarReturnsParameter().GetRequiredWarmupBars());
        var provider = new RecordingDailySource(raw);
        var service = new ScreenerService(provider, new StockAnalyzer.Core.Tests.TestHelpers.PythonIpcTestSettingsBase(),
            Array.Empty<IMarketDataProvider>());
        var matched = await service.ScreenAsync(new List<string> { "TEST" }, condition, TimeFrame.D1, new Progress<int>(), default);
        Assert.Equal(!overflow, matched.Contains("TEST"));
        Assert.Contains((TimeFrame.D1, 0, bars[0].Timestamp), provider.Reads);
        var setting = Create().GetDefaultSettings(); setting.Id = "p17"; setting.IsEnabled = true;
        var pipe = new AnalysisPipelineService(indicatorFactory: factory);
        var saved = new StockAnalyzer.Core.Models.Settings.WorkspaceSettings(); saved.Indicators.Add(setting);
        WorkspaceSettingsNormalizer.Normalize(saved);
        Assert.Equal(IndicatorTimeframe.SameAsChart, setting.Timeframe);
        var result = await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, TimeFrame.D1);
        Assert.True(result["p17"].IsSuccessful, result["p17"].ErrorMessage);
        var req = new[] { new StrategyIndicatorRequest("p17", Type, null) };
        var pre = ConditionSeriesEvaluator.PrepareIndicators(factory, CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw, raw, TimeFrame.D1), TimeFrame.D1, req);
        for (int i = 0; i < raw.Length; i++) Assert.Equal(result["p17"].MainValues[i], pre.ValueAt("p17", i));
        var ex = new ScreenerValueExtractor();
        Assert.Equal(result["p17"].MainValues[^1], ex.ExtractValueNullable(condition.LeftHand, Proven(bars)));
        Assert.Null(ex.ExtractValueNullable(condition.LeftHand, bars));
        Assert.Throws<InvalidOperationException>(() => ConditionSeriesEvaluator.PrepareIndicators(factory, raw, TimeFrame.D1, req));
        foreach (var frame in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
            Assert.False((await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, frame))["p17"].IsSuccessful);
        foreach (var frame in new[] { IndicatorTimeframe.Weekly, IndicatorTimeframe.Monthly })
        {
            setting.Timeframe = frame;
            Assert.False((await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, TimeFrame.D1))["p17"].IsSuccessful);
        }
        log.WriteLine($"same-origin input={bars[0].Timestamp:O}, cutoff={bars[^1].Timestamp:O}, reads={string.Join(';',provider.Reads)}; chart/screen/backtest={result["p17"].MainValues[^1]?.ToString() ?? "null"}; matched={matched.Contains("TEST")}");
    }

    [Fact]
    public void CancellationAfterRentReturnsTheSameBuffer()
    {
        var bars = Enumerable.Range(0, 42).Select(i => Bar(i, 100)).ToArray();
        var ind = Create();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(Proven(bars), new CoreExecutionContext(null, cancelled.Token)).GetAwaiter().GetResult(); });
        Assert.Equal(cancelled.Token, ex.CancellationToken);
        using var mid = new CancellationTokenSource();
        var interrupting = new InterruptingList(bars, mid, bars.Length + 3);
        using var observer = new CandlePoolObserver();
        observer.Start();
        ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(Proven(interrupting), new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult(); });
        observer.Stop();
        Assert.Equal(mid.Token, ex.CancellationToken);
        Assert.Equal(1, observer.Rents);
        Assert.Equal(1, observer.Returns);
        Assert.Equal(observer.RentId, observer.ReturnId);
        log.WriteLine($"P17 pool rents={observer.Rents} returns={observer.Returns} identical={observer.RentId == observer.ReturnId}");
        Assert.NotNull(ind.Calculate(Proven(bars)).MainValues[^1]);
    }

    private sealed class CandlePoolObserver : System.Diagnostics.Tracing.EventListener
    {
        private int _thread, _pool;
        public int Rents, Returns, RentId, ReturnId;
        public void Start() { _pool = System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode(); _thread = Environment.CurrentManagedThreadId; }
        public void Stop() => _thread = 0;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {
            if (source.Name == "System.Buffers.ArrayPoolEventSource")
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (_thread == 0 || _thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p ||
                p[2] is not int pool || pool != _pool || p[0] is not int id) return;
            if (e.EventName == "BufferRented") { Rents++; RentId = id; }
            if (e.EventName == "BufferReturned") { Returns++; ReturnId = id; }
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars, CancellationTokenSource cancel, int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count => bars.Length;
        public CoreCandleData this[int i] { get { if (++_reads == stop) cancel.Cancel(); return bars[i]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

}
