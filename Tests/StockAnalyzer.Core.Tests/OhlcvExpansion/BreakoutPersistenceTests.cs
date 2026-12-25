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

public sealed class BreakoutPersistenceTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.BreakoutPersistence;
    private static CoreCandleData Bar(int i, decimal close, long volume = 1) =>
        new(new DateTime(2024, 1, 1).AddDays(i), close, close, close, close, volume);
    private static CandleData Raw(CoreCandleData c) => new(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);
    private static CoreBreakoutPersistenceIndicator Create() =>
        Assert.IsType<CoreBreakoutPersistenceIndicator>(IndicatorFactory.CreateStatic(Type));
    private static IReadOnlyList<CoreCandleData> Proven(IReadOnlyList<CoreCandleData> bars) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars, bars, TimeFrame.D1);
    private static CoreCandleData[] Witness(int count) => Enumerable.Range(0, count)
        .Select(i => Bar(i, i switch { 19 or 21 => 1e-28m, 20 => decimal.MaxValue, 39 => 2e-28m, _ => 1m })).ToArray();
    private static string Csv(IEnumerable<decimal?> values) =>
        string.Join(",", values.Select(v => v?.ToString(CultureInfo.InvariantCulture) ?? "null"));

    [Fact]
    public void FirstCalculationAndWindowWitness()
    {
        foreach (var length in new[] { 1, 39, 40, 41 })
        {
            var c = Enumerable.Range(0, length).Select(i => Bar(i, i + 1, 0)).ToArray();
            var r = Create().Calculate(Proven(c));
            Assert.True(r.IsSuccessful, r.ErrorMessage);
            Assert.Equal(new[] { "Main", "HighRate", "LowRate", "AdverseRatio" }, r.SeriesNamesList);
            Assert.Same(r.MainValues, r.GetSeries("HighRate"));
            for (int i = 0; i < length; i++)
            {
                Assert.Equal(i >= 39 ? 1m : null, r.MainValues[i]);
                Assert.Equal(i >= 39 ? 0m : null, r.GetSeries("LowRate")[i]);
                Assert.Equal(i >= 39 ? 0m : null, r.GetSeries("AdverseRatio")[i]);
            }
        }
        var raw = new[] { 10m, 10m, 14m, 12m, 15m }.Select((c, i) => Raw(Bar(i, c))).ToArray();
        var a = new decimal?[5]; var b = new decimal?[5]; var d = new decimal?[5];
        BreakoutPersistenceMath.Fill(raw, 5, 0, 2, new (bool, bool)[3], a, b, d, default);
        Assert.Equal(2m / 3m, a[4]); Assert.Equal(0m, b[4]); Assert.Equal(0.4m, d[4]);
        log.WriteLine($"small witness high={a[4]}, low={b[4]}, D/net={d[4]}");
        var flat = Enumerable.Range(0, 41).Select(i => Bar(i, decimal.MaxValue)).ToArray();
        var f = Create().Calculate(Proven(flat));
        Assert.Equal(0m, f.MainValues[^1]); Assert.Equal(0m, f.GetSeries("LowRate")[^1]); Assert.Null(f.GetSeries("AdverseRatio")[^1]);
    }

    [Fact]
    public void OverflowChangesHistoryEligibilityAndRecoversOnFortiethNewBar()
    {
        var bars = Witness(83);
        Assert.All(bars, c => Assert.True(Raw(c).IsValid()));
        var ind = Create();
        var full = ind.Calculate(Proven(bars));
        for (int i = 39; i < 79; i++)
            foreach (var name in full.SeriesNamesList) Assert.Null(full.GetSeries(name)[i]);
        Assert.Equal(0m, full.MainValues[79]);
        Assert.Equal(0m, full.GetSeries("LowRate")[79]);
        Assert.Null(full.GetSeries("AdverseRatio")[79]);
        var deliberatelyChangedOrigin = ind.Calculate(Proven(bars[1..41]));
        Assert.Equal(0m, deliberatelyChangedOrigin.MainValues[^1]);
        Assert.Equal(0m, deliberatelyChangedOrigin.GetSeries("LowRate")[^1]);
        Assert.Null(deliberatelyChangedOrigin.GetSeries("AdverseRatio")[^1]);
        var windowOnOriginal = ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars[39..], bars, TimeFrame.D1));
        foreach (var name in full.SeriesNamesList) Assert.Equal(full.GetSeries(name).Skip(39), windowOnOriginal.GetSeries(name));
        AssertPrefixes(bars, full, ind);
        log.WriteLine("full[39]=null/null/null full[40]=null/null/null last40[40]=0/0/null full[79]=0/0/null");
    }

    private static void AssertPrefixes(CoreCandleData[] bars, IIndicatorResult full, ICoreIndicator ind)
    {
        for (int k = 1; k <= bars.Length; k++)
        {
            var r = ind.Calculate(Proven(bars[..k]));
            Assert.True(r.IsSuccessful, r.ErrorMessage);
            foreach (var name in full.SeriesNamesList) Assert.Equal(full.GetSeries(name).Take(k), r.GetSeries(name));
        }
    }

    [Fact]
    public void AllSeriesAndPrefixesAgreeWithPairwiseDefinition()
    {
        var bars = Enumerable.Range(0, 137).Select(i =>
        {
            decimal c = 105 + (i * 17 % 53) - (i * 3 % 11) + i / 5;
            return Bar(i, c) with { High = c + (i % 9), Low = c - (i % 7) };
        }).ToArray();
        var ind = Create(); var full = ind.Calculate(Proven(bars));
        for (int t = 39; t < bars.Length; t++)
        {
            var ids = Enumerable.Range(t - 19, 20).ToArray();
            decimal h = ids.Count(j => bars[j].High > bars.Skip(j - 20).Take(20).Max(c => c.High)) / 20m;
            decimal l = ids.Count(j => bars[j].Low < bars.Skip(j - 20).Take(20).Min(c => c.Low)) / 20m;
            var closes = bars.Skip(t - 20).Take(21).Select(c => c.Close).ToArray();
            decimal dd = closes.SelectMany((p, i) => closes.Skip(i).Select(q => p - q)).Max();
            decimal rise = closes[^1] - closes[0];
            Assert.Equal(h, full.MainValues[t]); Assert.Equal(l, full.GetSeries("LowRate")[t]);
            Assert.Equal(rise > 0m ? dd / rise : null, full.GetSeries("AdverseRatio")[t]);
        }
        AssertPrefixes(bars, full, ind);
        foreach (var name in full.SeriesNamesList) log.WriteLine("P11_" + name + "=" + Csv(full.GetSeries(name)));
    }

    [Fact]
    public void InvalidBarsResetAndRejectedReentryClearsOutput()
    {
        var ind = Create();
        foreach (var invalid in new[] { Bar(40, -1), Bar(40, 0), Bar(40, 4, -1), Bar(40, 4) with { High = 3 } })
        {
            var bars = Enumerable.Range(0, 82).Select(i => Bar(i, i + 1)).ToArray();
            bars[40] = invalid;
            var r = ind.Calculate(Proven(bars));
            Assert.Equal(1m, r.MainValues[39]);
            foreach (var name in r.SeriesNamesList) Assert.All(r.GetSeries(name).Skip(40).Take(40), Assert.Null);
            Assert.Equal(1m, r.MainValues[80]);
        }
        var valid = Enumerable.Range(0, 45).Select(i => Bar(i, 50 - i)).ToArray();
        Assert.Equal(1m, ind.Calculate(Proven(valid)).GetSeries("LowRate")[^1]);
        Assert.False(ind.Calculate(valid).IsSuccessful); Assert.Empty(ind.HighRate); Assert.Empty(ind.LowRate); Assert.Empty(ind.AdverseRatio);
        Assert.False(ind.Calculate(null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.Calculate(Proven(new[] { valid[0], valid[0] })).IsSuccessful);
        Assert.False(ind.Calculate(Proven(new[] { valid[1], valid[0] })).IsSuccessful);
        Assert.False(ind.Calculate(Proven(new[] { valid[0], null! })).IsSuccessful);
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
        var bars = overflow ? Witness(41) : Enumerable.Range(0, 41).Select(i => Bar(i, i + 1)).ToArray();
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
        Assert.Equal(40, new CoreBreakoutPersistenceParameter().GetRequiredWarmupBars());
        var provider = new RecordingDailySource(raw);
        var service = new ScreenerService(provider, new StockAnalyzer.Core.Tests.TestHelpers.PythonIpcTestSettingsBase(),
            Array.Empty<IMarketDataProvider>());
        var matched = await service.ScreenAsync(new List<string> { "TEST" }, condition, TimeFrame.D1, new Progress<int>(), default);
        Assert.Equal(!overflow, matched.Contains("TEST"));
        Assert.Contains((TimeFrame.D1, 0, bars[0].Timestamp), provider.Reads);
        var setting = Create().GetDefaultSettings(); setting.Id = "p11"; setting.IsEnabled = true;
        var pipe = new AnalysisPipelineService(indicatorFactory: factory);
        var saved = new StockAnalyzer.Core.Models.Settings.WorkspaceSettings(); saved.Indicators.Add(setting);
        WorkspaceSettingsNormalizer.Normalize(saved);
        Assert.Equal(IndicatorTimeframe.SameAsChart, setting.Timeframe);
        var result = await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, TimeFrame.D1);
        Assert.True(result["p11"].IsSuccessful, result["p11"].ErrorMessage);
        var req = new[] { new StrategyIndicatorRequest("p11", Type, null) };
        var pre = ConditionSeriesEvaluator.PrepareIndicators(factory, CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw, raw, TimeFrame.D1), TimeFrame.D1, req);
        for (int i = 0; i < raw.Length; i++) Assert.Equal(result["p11"].MainValues[i], pre.ValueAt("p11", i));
        var ex = new ScreenerValueExtractor();
        Assert.Equal(result["p11"].MainValues[^1], ex.ExtractValueNullable(condition.LeftHand, Proven(bars)));
        Assert.Null(ex.ExtractValueNullable(condition.LeftHand, bars));
        Assert.Throws<InvalidOperationException>(() => ConditionSeriesEvaluator.PrepareIndicators(factory, raw, TimeFrame.D1, req));
        foreach (var frame in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
            Assert.False((await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, frame))["p11"].IsSuccessful);
        foreach (var frame in new[] { IndicatorTimeframe.Weekly, IndicatorTimeframe.Monthly })
        {
            setting.Timeframe = frame;
            Assert.False((await pipe.CalculateIndicatorsAsync(Proven(bars), saved.Indicators, null, TimeFrame.D1))["p11"].IsSuccessful);
        }
        log.WriteLine($"same-origin input={bars[0].Timestamp:O}, cutoff={bars[^1].Timestamp:O}, reads={string.Join(';',provider.Reads)}; chart/screen/backtest={result["p11"].MainValues[^1]?.ToString() ?? "null"}; matched={matched.Contains("TEST")}");
    }

    [Fact]
    public void PureKernelAllocatesNothingAndStopsAtCount()
    {
        var bars = Enumerable.Range(0, 100).Select(i => Raw(Bar(i, i + 1))).ToArray();
        var ring = new (bool, bool)[20];
        var highs = new decimal?[100]; var lows = new decimal?[100]; var ratios = new decimal?[100];
        highs[^1] = lows[^1] = ratios[^1] = -99m;
        void Run() => BreakoutPersistenceMath.Fill(bars, 99, 0, 20, ring, highs, lows, ratios, default);
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 100; i++) Run(); });
        Assert.Equal(0L, bytes); Assert.Equal(1m, highs[98]);
        Assert.Equal(-99m, highs[99]); Assert.Equal(-99m, lows[99]); Assert.Equal(-99m, ratios[99]);
        log.WriteLine($"P11 inner loop allocated={bytes} B");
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
        log.WriteLine($"P11 pool rents={observer.Rents} returns={observer.Returns} identical={observer.RentId == observer.ReturnId}");
        Assert.Equal(0m, ind.Calculate(Proven(bars)).MainValues[^1]);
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
