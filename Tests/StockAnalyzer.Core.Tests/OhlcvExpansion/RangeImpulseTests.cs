using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class RangeImpulseTests(ITestOutputHelper log)
{
    private static readonly string[] Keys = ["Equilibrium", "Position", "PremiumSide", "Impulse"];
    private static CoreCandleData Bar(int t, decimal o = 10, decimal h = 12, decimal l = 8, decimal c = 10)
        => new(new DateTime(2024, 1, 1).AddDays(t), o, h, l, c, 0);
    private static CoreCandleData[] FlatRange(int count) => Enumerable.Range(0, count).Select(i => Bar(i)).ToArray();
    private static CoreRangeImpulseIndicator Create() => Assert.IsType<CoreRangeImpulseIndicator>(
        IndicatorFactory.CreateStatic(IndicatorType.RangeImpulse));
    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "Equilibrium", "Position", "PremiumSide", "Impulse" }, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("Equilibrium"));
        return r;
    }

    private static void Prefixes(CoreCandleData[] bars, IIndicatorResult whole)
    {
        for (int n = 1; n <= bars.Length; n++)
        {
            var p = Run(bars[..n]);
            foreach (var key in Keys) Assert.Equal(whole.GetSeries(key).Take(n), p.GetSeries(key));
        }
    }

    [Fact]
    public void PriorWindowIsUnclippedAndAtrWarmupIsIndependent()
    {
        var bars = FlatRange(25);
        bars[21] = Bar(21, 13, 19, 13, 18);
        var r = Run(bars);
        Assert.All(r.MainValues.Take(20), Assert.Null);
        Assert.All(r.GetSeries("Impulse").Take(15), Assert.Null);
        Assert.Equal(0m, r.GetSeries("Impulse")[15]);
        Assert.Equal(10m, r.MainValues[20]);
        Assert.Equal(.5m, r.GetSeries("Position")[20]);
        Assert.Equal(0m, r.GetSeries("PremiumSide")[20]);
        Assert.Equal(2.5m, r.GetSeries("Position")[21]);
        Assert.Equal(1m, r.GetSeries("PremiumSide")[21]);
        Assert.Equal(1m, r.GetSeries("Impulse")[21]);
        Prefixes(bars, r);
        var flat = Run(Enumerable.Range(0, 21).Select(i => Bar(i, 7, 7, 7, 7)).ToArray());
        Assert.Equal(7m, flat.MainValues[^1]);
        foreach (var key in Keys.Skip(1)) Assert.Null(flat.GetSeries(key)[^1]);
        log.WriteLine("t20 U=12,D=8,C=10 => Eq=10,Position=0.5,PremiumSide=0,Impulse=0; t21 C=18 => 2.5,+1,+1");
    }

    [Theory]
    [InlineData(13, 18, 13, 18, 1)]  // the middle bar is bearish, still a bullish gap
    [InlineData(13, 17, 13, 17, 0)]  // body equals ATR=4
    [InlineData(12, 17, 12, 17, 0)]  // gap equality fails
    [InlineData(7, 7, 2, 2, -1)]
    [InlineData(7, 7, 3, 3, 0)]
    [InlineData(8, 8, 3, 3, 0)]
    public void StrictBodyAndStrictGapAreNotAnSmcAlias(int o, int h, int l, int c, int expected)
    {
        var bars = FlatRange(21);
        bars[19] = o >= 12 ? Bar(19, 11, 12, 8, 9) : Bar(19, 9, 12, 8, 11);
        bars[20] = Bar(20, o, h, l, c);
        var r = Run(bars);
        Assert.Equal((decimal)expected, r.GetSeries("Impulse")[20]);
        Assert.Equal((c - 8m) / 4m, r.GetSeries("Position")[20]);
        log.WriteLine($"previous ATR=4, current {o}/{h}/{l}/{c}: {r.GetSeries("Impulse")[20]}");
    }

    [Fact]
    public void OverflowMakesAFiniteSuffixDivergeAndInvalidBarsResetAllChannels()
    {
        // Bars 0..19 all Max; midpoint overflows at 20 even though bar 20 itself is ordinary.
        var bars = Enumerable.Range(0, 43).Select(i => i < 20 ?
            Bar(i, decimal.MaxValue, decimal.MaxValue, decimal.MaxValue, decimal.MaxValue) : Bar(i)).ToArray();
        var full = Run(bars);
        foreach (var key in Keys) Assert.Null(full.GetSeries(key)[20]);
        Assert.Null(full.MainValues[40]);
        Assert.Equal(10m, Run(bars[20..41]).MainValues[^1]);
        Assert.Equal(10m, full.MainValues[41]);
        Prefixes(bars, full);
        var normal = FlatRange(45);
        foreach (var bad in new[] { Bar(22,0,0,0,0), Bar(22,-1,-1,-1,-1), Bar(22) with { High=9 }, Bar(22) with { Volume=-1 } })
        {
            normal[22] = bad;
            var r = Run(normal);
            foreach (var key in Keys)
            {
                Assert.Null(r.GetSeries(key)[22]);
                Assert.Equal(Run(normal[23..]).GetSeries(key), r.GetSeries(key).Skip(23));
            }
            Prefixes(normal, r);
        }
        log.WriteLine("Max x20 + ordinary x23: full[20] all null; full[40].Equilibrium=null; suffix[20..40].Equilibrium=10; full[41]=10");
    }

    [Fact]
    public void RegistrationUnitsHistoryAndFailureRoutes()
    {
        var ind = Create();
        const IndicatorType type = IndicatorType.RangeImpulse;
        Assert.Contains(type, IndicatorFactory.GetRegisteredTypesStatic());
        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum == type));
        Assert.IsType<CoreRangeImpulseParameter>(settings.ParameterObject);
        Assert.True(settings.IsOverlay);
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(new[] { "price", "ratio", "dimensionless", "signal" }, Keys.Select(k => units[k]));
        foreach (var k in Keys)
        {
            Assert.Equal(k != "Equilibrium", IndicatorChartSuppression.IsSuppressed(type, k));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type, k));
        }
        Assert.True(IndicatorChartSuppression.IsSuppressed(type, "Main"));
        var condition = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.False(ind.CalculateSeries(new decimal?[] { 10, 10 }).IsSuccessful);
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        var sample = FlatRange(21);
        Assert.Equal(10m, ind.Calculate(sample).MainValues[^1]);
        foreach (var bad in new[] { sample[0], sample[0] with { Timestamp = sample[0].Timestamp.AddTicks(-1) }, null })
        {
            var r = ind.Calculate(new[] { sample[0], bad! });
            Assert.False(r.IsSuccessful); Assert.Contains("index 1", r.ErrorMessage);
        }
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.Empty(ind.Impulse);
        Assert.Equal(10m, ind.Calculate(sample).MainValues[^1]);
    }

    [Fact]
    public void WarmCalculationIsAllocationFreeAndCancellationReturnsSameBuffer()
    {
        var bars = FlatRange(60);
        var ctx = new PatternSeriesContext(bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray(), bars.Length);
        var d = Enumerable.Range(0, 4).Select(_ => new decimal?[bars.Length]).ToArray();
        void Fill() => RangeImpulseMath.Fill(ctx, d[0], d[1], d[2], d[3], default);
        for (int i = 0; i < 64; i++) Fill();
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 100; i++) Fill(); });
        Assert.Equal(0L, bytes); Assert.Equal(.5m, d[1][^1]);
        using var cancel = new CancellationTokenSource();
        using var obs = new CandlePoolObserver();
        var ind = Create();
        obs.Start();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => ind.CalculateAsync(
            new InterruptingList(bars, cancel, bars.Length + 2), new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Stop();
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Equal(1, obs.Rents); Assert.Equal(1, obs.Returns); Assert.Equal(obs.RentId, obs.ReturnId);
        Assert.Empty(ind.Position); Assert.Equal(10m, ind.Calculate(bars).MainValues[^1]);
        log.WriteLine($"warm 100 x 60: bytes={bytes}; rent={obs.Rents} return={obs.Returns} same={obs.RentId==obs.ReturnId}");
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
                EnableEvents(source,System.Diagnostics.Tracing.EventLevel.Verbose);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (_thread==0 || _thread!=Environment.CurrentManagedThreadId || e.Payload is not { Count:>=3 } p || p[2] is not int pool || pool!=_pool || p[0] is not int id) return;
            if (e.EventName=="BufferRented") { Rents++; RentId=id; }
            if (e.EventName=="BufferReturned") { Returns++; ReturnId=id; }
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars,CancellationTokenSource cancel,int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count => bars.Length;
        public CoreCandleData this[int i] { get { if (++_reads==stop) cancel.Cancel(); return bars[i]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
