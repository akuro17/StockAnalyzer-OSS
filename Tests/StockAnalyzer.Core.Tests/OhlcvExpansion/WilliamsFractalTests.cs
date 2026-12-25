using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.Json;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.PatternFlags;
using StockAnalyzer.Core.Models.Indicators.PatternFlags.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class WilliamsFractalTests(ITestOutputHelper log)
{
    private static CoreCandleData Bar(int i, decimal h, decimal l)
        => new(new DateTime(2020, 1, 1).AddDays(i), l, h, l, l, 0);

    private static CoreCandleData[] Bars(decimal[] highs, decimal[] lows)
        => highs.Select((h, i) => Bar(i, h, lows[i])).ToArray();

    private static ICoreIndicator Create(PatternDirectionMode mode = PatternDirectionMode.Both)
        => Assert.IsType<CoreWilliamsFractalIndicator>(
            IndicatorFactory.CreateStatic(IndicatorType.WilliamsFractal, new CoreWilliamsFractalParameter { DirectionMode = mode }));

    [Fact]
    public void StrictFiveBarsConfirmAtFifth_AndDslPlateauIsNotStrictWilliams()
    {
        decimal[] unique = [1m, 2m, 4m, 3m, 2m];
        decimal[] tied = [1m, 4m, 4m, 3m, 2m];
        decimal[] low = [1m, 1m, 1m, 1m, 1m];
        foreach (decimal[] highs in new[] { unique, tied })
        {
            var result = Create().Calculate(Bars(highs, low));
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            bool strict = ReferenceEquals(highs, unique);
            Assert.Equal(new decimal?[] { null, null, null, null, strict ? 1m : 0m }, result.MainValues);
            Assert.Equal(strict ? -1m : 0m, result.GetSeries("BearishWilliamsFractal")[4]);
            decimal[] causal = new decimal[5];
            DslSwingAndWaveformMath.PivotCausal(highs, 2, 2, -100m, true, causal);
            Assert.Equal(4m, causal[4]);
            log.WriteLine($"high=[{string.Join(",", highs)}]; strict={result.MainValues[4]}; DSL@t4={causal[4]}");
        }

        var mirror = Create().Calculate(Bars([5, 5, 5, 5, 5], [4, 3, 1, 2, 3]));
        Assert.Equal(1m, mirror.GetSeries("BullishWilliamsFractal")[4]);
        Assert.Equal(1m, mirror.GetSeries("Direction")[4]);
        var lowTie = Create().Calculate(Bars([5, 5, 5, 5, 5], [4, 1, 1, 2, 3]));
        Assert.Equal(0m, lowTie.MainValues[4]);
    }

    [Theory]
    [InlineData(PatternDirectionMode.Both, 1, -1, 1)]
    [InlineData(PatternDirectionMode.BullishOnly, 1, 0, 1)]
    [InlineData(PatternDirectionMode.BearishOnly, 0, -1, -1)]
    public void OutsideCenterKeepsBothSidesAndModeIsAppliedBeforeAggregation(PatternDirectionMode mode, int bull, int bear, int direction)
    {
        var result = Create(mode).Calculate(Bars([5, 5, 7, 5, 5], [3, 3, 1, 3, 3]));
        Assert.Equal(new[] { "Main", "Direction", "BullishWilliamsFractal", "BearishWilliamsFractal" }, result.SeriesNamesList);
        Assert.Equal(1m, result.MainValues[4]);
        Assert.Equal((decimal)bull, result.GetSeries("BullishWilliamsFractal")[4]);
        Assert.Equal((decimal)bear, result.GetSeries("BearishWilliamsFractal")[4]);
        Assert.Equal((decimal)direction, result.GetSeries("Direction")[4]);
        log.WriteLine($"Outside mode={mode}; Main=1 Direction={direction} Bullish={bull} Bearish={bear}");
    }

    [Fact]
    public void FourNullsThenExactFullPrefixAndRetainedResult()
    {
        var bars = Enumerable.Range(0, 47).Select(i => Bar(i, 22 + (i * 7) % 17, 1 + (i * 11) % 13)).ToArray();
        var indicator = Create();
        var full = indicator.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        var snapshot = full.SeriesNamesList.ToDictionary(k => k, k => full.GetSeries(k).ToArray());
        for (int n = 1; n <= bars.Length; n++)
        {
            var shorter = indicator.Calculate(bars.Take(n).ToArray());
            Assert.True(shorter.IsSuccessful, shorter.ErrorMessage);
            foreach (var pair in snapshot) Assert.Equal(pair.Value.Take(n), shorter.GetSeries(pair.Key));
        }
        foreach (var pair in snapshot) Assert.Equal(pair.Value, full.GetSeries(pair.Key));
        foreach (var series in snapshot.Values) Assert.All(series.Take(4), x => Assert.Null(x));
        Assert.All(snapshot["Main"].Skip(4), x => Assert.NotNull(x));
        Assert.Empty(indicator.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(indicator.Calculate(null!).IsSuccessful);
        log.WriteLine("P08_H=" + string.Join(",", bars.Select(x => x.High)));
        log.WriteLine("P08_L=" + string.Join(",", bars.Select(x => x.Low)));
        foreach(var pair in snapshot) log.WriteLine("P08_" + pair.Key + "=" + string.Join(",", pair.Value.Select(x => x?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")));
    }

    [Fact]
    public void InvalidRowsResetFiveBarReadinessButZeroVolumeIsValid()
    {
        var bars = Enumerable.Range(0, 14).Select(i => Bar(i, 3, 2)).ToArray();
        foreach (var invalid in new[] { bars[6] with { High = 1 }, bars[6] with { Low = 0 }, Bar(6, -1, -2), bars[6] with { Volume = -1 } })
        {
            var sample = (CoreCandleData[])bars.Clone();
            sample[6] = invalid;
            var result = Create().Calculate(sample);
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            foreach (var key in result.SeriesNamesList)
            {
                Assert.All(result.GetSeries(key).Skip(6).Take(5), x => Assert.Null(x));
                Assert.Equal(0m, result.GetSeries(key)[11]);
            }
        }
    }

    [Fact]
    public void ChronologicalErrorsRejectEntireInputWithIndex()
    {
        var a = Bar(3, 3, 2);
        foreach (var b in new[] { a, a with { Timestamp = a.Timestamp.AddTicks(-1) }, null })
        {
            var result = Create().Calculate(new[] { a, b! });
            Assert.False(result.IsSuccessful);
            Assert.Contains("index 1", result.ErrorMessage);
            Assert.Empty(result.SeriesNamesList);
        }
    }

    [Fact]
    public void DecimalMaxValueRequiresNoOverflowProneArithmetic()
    {
        var result = Create().Calculate(Bars([2, 2, decimal.MaxValue, 2, 2], [1, 1, 1, 1, 1]));
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(-1m, result.GetSeries("BearishWilliamsFractal")[4]);
    }

    [Fact]
    public void StrictPredicateIsAllocationFreeWhenWarmedAndIgnoresUnusedTail()
    {
        var bars = Bars([5, 5, 7, 5, 5, 20], [3, 3, 1, 3, 3, 1])
            .Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, x.Volume)).ToArray();
        int both = 0;
        for (int k = 0; k < 64; k++) WilliamsFractalMath.StrictAt(bars, 4);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 1000; k++)
        {
            var (h, l) = WilliamsFractalMath.StrictAt(bars, 4);
            if (h && l) both++;
        }
        long delta = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1000, both);
        Assert.Equal(0L, delta);
        log.WriteLine($"strict kernel 1000 calls={both} both, alloc={delta}B");
    }

    [Fact]
    public void CancellationAfterPoolRentReturnsSameBuffer_AndCallCanBeRepeated()
    {
        var i = Create();
        var bars = Enumerable.Range(0, 60).Select(t => Bar(t, 3, 2)).ToArray();
        using (var pre = new CancellationTokenSource())
        {
            pre.Cancel();
            var ex = Assert.ThrowsAny<OperationCanceledException>(() => { i.CalculateAsync(bars, new CoreExecutionContext(null, pre.Token)).GetAwaiter().GetResult(); });
            Assert.Equal(pre.Token, ex.CancellationToken);
        }
        using var mid = new CancellationTokenSource();
        using var observer = new PoolObserver(mid);
        observer.Start();
        var error = Assert.ThrowsAny<OperationCanceledException>(() => { i.CalculateAsync(bars, new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult(); });
        observer.Stop();
        Assert.Equal(mid.Token, error.CancellationToken);
        Assert.Equal(1, observer.Rents);
        Assert.Equal(1, observer.Returns);
        Assert.Equal(observer.RentId, observer.ReturnId);
        Assert.True(i.Calculate(bars).IsSuccessful);
        log.WriteLine($"Candle pool cancel after rent: {observer.Rents}/{observer.Returns}; same buffer={observer.RentId == observer.ReturnId}");
    }

    private sealed class PoolObserver(CancellationTokenSource cancel) : System.Diagnostics.Tracing.EventListener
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
            if (e.EventName == "BufferRented") { Rents++; RentId = id; cancel.Cancel(); }
            if (e.EventName == "BufferReturned") { Returns++; ReturnId = id; }
        }
    }

    [Fact]
    public void FactoryScreenerUnitsAndWorkspaceRoundTripUseExistingContracts()
    {
        var type = IndicatorType.WilliamsFractal;
        Assert.Contains(type, IndicatorFactory.GetRegisteredTypesStatic());
        Assert.Equal(64, PatternFlagIndicatorCatalog.Rows.Count(r => (int)r.Type <= (int)IndicatorType.WilliamsFractal));
        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        Assert.False(settings.IsOverlay);
        var p = Assert.IsType<CoreWilliamsFractalParameter>(settings.ParameterObject);
        Assert.Equal(PatternDirectionMode.Both, p.DirectionMode);
        Assert.Equal(PatternFlagParameterLimits.WarmupBars, p.GetRequiredWarmupBars());
        Assert.Equal(5, PatternFlagIndicatorCatalog.Get(type).MinBars);
        p.DirectionMode = PatternDirectionMode.BearishOnly;
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        Assert.Equal(type, restored.TypeEnum);
        Assert.Equal(PatternDirectionMode.BearishOnly, Assert.IsType<CoreWilliamsFractalParameter>(restored.ParameterObject).DirectionMode);
        Assert.Throws<ArgumentOutOfRangeException>(() => Create((PatternDirectionMode)999));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal("boolean", units["Main"]);
        Assert.Equal("signal", units["Direction"]);
        Assert.Equal("signal", units["BullishWilliamsFractal"]);
        Assert.Equal("signal", units["BearishWilliamsFractal"]);
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Main"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Direction"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type, "BullishWilliamsFractal"));
        var config = new ScreenerIndicatorSideConfig { IndicatorType = type };
        var actual = new ScreenerValueExtractor().ExtractValueNullable(config, Bars([1, 2, 4, 3, 2], [1, 1, 1, 1, 1]));
        Assert.Equal(1m, actual);
    }
}
