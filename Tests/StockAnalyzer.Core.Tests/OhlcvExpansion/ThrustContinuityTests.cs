using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Serialization;
using System.Text;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class ThrustContinuityTests(ITestOutputHelper log)
{
    private static CoreCandleData Bar(int i, decimal o, decimal c, long volume = 0)
        => new(new DateTime(2020, 1, 1).AddDays(i), o, Math.Max(o, c), Math.Min(o, c), c, volume);

    private static ICoreIndicator Create() => Assert.IsType<CoreThrustContinuityIndicator>(IndicatorFactory.CreateStatic(IndicatorType.ThrustContinuity));

    [Fact]
    public void PublicFactory_ExactRatioBoundariesAllPrefixesAndOwnedResults()
    {
        var ind = Create();
        var bars = Enumerable.Range(0, 44).Select(i => Bar(i, 10m, 10m + (i * 7) % 17)).ToArray();
        var result = ind.Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(new[] { "Main", "UpRun", "DownRun", "BodyRatio" }, result.SeriesNamesList);
        Assert.Same(result.MainValues, result.GetSeries("UpRun"));
        var keys = result.SeriesNamesList;
        var snapshot = keys.ToDictionary(k => k, k => result.GetSeries(k).ToArray());
        for (int i = 0; i < bars.Length; i++)
        {
            var shorter = ind.Calculate(bars.Take(i + 1).ToArray());
            Assert.True(shorter.IsSuccessful, shorter.ErrorMessage);
            foreach (var k in keys)
                Assert.Equal(snapshot[k].Take(i + 1), shorter.GetSeries(k));
            if (i < 20) Assert.Null(snapshot["BodyRatio"][i]);
            else
            {
                var prior = bars.Skip(i - 20).Take(20).Select(b => Math.Abs(b.Close - b.Open)).OrderBy(x => x).ToArray();
                Assert.Equal(Math.Abs(bars[i].Close - bars[i].Open) / ((prior[9] + prior[10]) / 2m), snapshot["BodyRatio"][i]);
            }
        }
        foreach (var k in keys) Assert.Equal(snapshot[k], result.GetSeries(k));
        log.WriteLine("P07_BODIES=" + string.Join(",", bars.Select(b => b.Close - b.Open)));
        log.WriteLine("P07_RATIOS=" + string.Join(",", snapshot["BodyRatio"].Select(x => x?.ToString(CultureInfo.InvariantCulture) ?? "null")));
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.Calculate(null!).IsSuccessful);
    }

    [Fact]
    public void RunsAreStrictAndUseAllPriorBars()
    {
        var prices = new[] { 5m, 6m, 7m, 7m, 6m, 5m, 5m };
        var r = Create().Calculate(prices.Select((p, i) => Bar(i, p, p)).ToArray());
        Assert.Equal(new decimal?[] { 0, 1, 2, 0, 0, 0, 0 }, r.GetSeries("UpRun"));
        Assert.Equal(new decimal?[] { 0, 0, 0, 0, 1, 2, 0 }, r.GetSeries("DownRun"));
        r = Create().Calculate(Enumerable.Range(0, 39).Select(i => Bar(i, i + 1, i + 1)).ToArray());
        Assert.Equal(38m, r.MainValues[^1]);
        Assert.All(r.GetSeries("BodyRatio"), x => Assert.Null(x));
        var side = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.ThrustContinuity } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(side));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(side));
    }

    [Fact]
    public void InvalidCandlesResetAllFieldsAndRequireTwentyNewBodies()
    {
        var valid = Enumerable.Range(0, 46).Select(i => Bar(i, 10, 12)).ToArray();
        foreach (var invalid in new[] { valid[22] with { High = 9 }, valid[22] with { Low = 0 }, Bar(22, -2, -1), valid[22] with { Volume = -1 } })
        {
            var bars = (CoreCandleData[])valid.Clone();
            bars[22] = invalid;
            var r = Create().Calculate(bars);
            Assert.True(r.IsSuccessful, r.ErrorMessage);
            foreach (var k in r.SeriesNamesList) Assert.Null(r.GetSeries(k)[22]);
            Assert.Equal(0m, r.MainValues[23]);
            Assert.Null(r.GetSeries("BodyRatio")[42]);
            Assert.Equal(1m, r.GetSeries("BodyRatio")[43]);
        }
    }

    [Fact]
    public void InvalidTimestampsAndNullRowsFailBeforeAnyOutput()
    {
        var a = Bar(2, 1, 1);
        foreach (var b in new[] { a, a with { Timestamp = a.Timestamp.AddTicks(-1) }, null })
        {
            var r = Create().Calculate(new[] { a, b! });
            Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage);
            Assert.Empty(r.SeriesNamesList);
        }
    }

    [Fact]
    public void DecimalOverflowResetsEvenTheRuns_AndNewSegmentRecovers()
    {
        var bars = Enumerable.Range(0, 43).Select(i => i <= 20 ? Bar(i, 1, decimal.MaxValue) : Bar(i, 10, 12)).ToArray();
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        foreach (var k in r.SeriesNamesList) Assert.Null(r.GetSeries(k)[20]);
        Assert.Equal(0m, r.MainValues[21]);
        Assert.Null(r.GetSeries("BodyRatio")[40]);
        Assert.Equal(1m, r.GetSeries("BodyRatio")[41]);
    }

    [Fact]
    public void ShortWitnessAndWarmKernelAllocateZero()
    {
        var bodies = new[] { 1m, 2m, 3m, 6m, 12m };
        var bars = bodies.Select((b, i) => new CandleData(new DateTime(2020, 1, 1).AddDays(i), 1, b + 1, 1, b + 1, 0)).ToArray();
        var ring = new decimal[4];
        var scratch = new decimal[4];
        var up = new decimal?[5];
        var down = new decimal?[5];
        var ratio = new decimal?[5];
        void Run() => ThrustContinuityMath.Fill(bars, bars.Length, ring, scratch, up, down, ratio, CancellationToken.None);
        for (int k = 0; k < 32; k++) Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 128; k++) Run();
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0L, delta);
        Assert.Equal(new decimal?[] { null, null, null, null, 4.8m }, ratio);
        log.WriteLine($"Bodies=[1,2,3,6,12]; prior n=4; BodyRatio[4]={ratio[4]}; warm runs=128; allocated={delta}B");
    }

    [Fact]
    public void CancellationIsPropagatedAndInstanceCanBeReused()
    {
        var bars = Enumerable.Range(0, 33).Select(i => Bar(i, 1, i + 2)).ToArray();
        var ind = Create();
        using var source = new CancellationTokenSource();
        source.Cancel();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(bars, new CoreExecutionContext(null, source.Token)).GetAwaiter().GetResult(); });
        Assert.Equal(source.Token, ex.CancellationToken);
        using var mid = new CancellationTokenSource();
        // Cancel during the second (conversion) pass, after the pool rent.
        var interrupting = new InterruptingList(bars, mid, bars.Length + 3);
        using var observer = new CandlePoolObserver();
        observer.Start();
        ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(interrupting, new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult(); });
        observer.Stop();
        Assert.Equal(1, observer.Rents);
        Assert.Equal(1, observer.Returns);
        Assert.Equal(observer.RentId, observer.ReturnId);
        log.WriteLine($"Mid-conversion cancelled: candle-pool rents={observer.Rents}, returns={observer.Returns}, identical buffer={observer.RentId == observer.ReturnId}");
        Assert.Equal(mid.Token, ex.CancellationToken);
        var retry = ind.Calculate(bars);
        Assert.True(retry.IsSuccessful, retry.ErrorMessage);
        Assert.Equal(32m, retry.MainValues[^1]);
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

    [Fact]
    public void RegisteredDefaultsUnitsAndChartDoNotMixDifferentScales()
    {
        const IndicatorType type = IndicatorType.ThrustContinuity;
        Assert.Contains(type, IndicatorFactory.GetRegisteredTypesStatic());
        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        Assert.IsType<CoreThrustContinuityParameter>(settings.ParameterObject);
        Assert.False(settings.IsOverlay);
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(type, restored.TypeEnum);
        Assert.IsType<CoreThrustContinuityParameter>(restored.ParameterObject);
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal("bars", units["UpRun"]);
        Assert.Equal("bars", units["DownRun"]);
        Assert.Equal("ratio", units["BodyRatio"]);
        Assert.Equal("mixed", IndicatorOutputUnitCatalog.GetIndicatorUnit(units));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Main"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type, "Main"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "BodyRatio"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, "BodyRatio"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, "UpRun"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, "DownRun"));
    }

    [Fact]
    public void OriginalFlagCatalogRemainsUnchanged()
    {
        var start = new DateTime(2020, 1, 1);
        var bars = Enumerable.Range(0, 240).Select(i =>
        {
            decimal open = 50 + i % 7 + (i / 3) % 5, close = open + (i % 5) - 2;
            return new CoreCandleData(start.AddDays(i), open, Math.Max(open, close) + 1, Math.Min(open, close) - 1, close, 100 + i * 3);
        }).ToArray();
        var text = new StringBuilder();
        // Only the original 63 rows are frozen: future additions are allowed.
        var rows = PatternFlagIndicatorCatalog.Rows.Where(r => (int)r.Type <= (int)IndicatorType.SmcInversionFvg).ToArray();
        Assert.Equal(63, rows.Length);
        foreach (var row in rows)
        {
            var settings = DefaultCoreIndicatorSettings.CreatePatternFlag(row);
            var parameter = settings.ParameterObject!;
            var json = JsonSerializer.Serialize(parameter, parameter.GetType());
            var restored = JsonSerializer.Deserialize(json, parameter.GetType());
            Assert.Equal(json, JsonSerializer.Serialize(restored, parameter.GetType()));
            var indicator = IndicatorFactory.CreateStatic(row.Type, parameter)!;
            var result = indicator.Calculate(bars);
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            text.Append((int)row.Type).Append(':').Append(row.Type).Append(':').Append(json).Append('\n');
            foreach (var name in result.SeriesNamesList)
            {
                text.Append(name).Append(':');
                foreach (var value in result.GetSeries(name)) text.Append(value?.ToString(CultureInfo.InvariantCulture) ?? "null").Append(';');
                text.Append('\n');
            }
        }
        var bytes = Encoding.UTF8.GetBytes(text.ToString());
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
        log.WriteLine($"Original flags: {rows.Length}; input bars: {bars.Length}; canonical bytes: {bytes.Length}; digest: {digest}");
        Assert.Equal("6B7846C3A2366C3B8E6CA3ADDC7DDEDA6E2473E51C83673BDDF8CF022E221517", digest);
    }
}