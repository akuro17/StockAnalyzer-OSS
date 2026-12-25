using System;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Tests.Common;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class ConfirmedLegsTests(ITestOutputHelper log)
{
    private static readonly decimal[] Witness = [10, 11, 14, 17, 20, 19, 17, 15, 16, 20, 23, 25, 23];
    private static readonly CausalZigZagOptions Options = new(5m, 0m, 0, 14);
    private static readonly string[] Series = ["Main", "PivotPrice", "PivotSide", "PriceRatio", "TimeRatio", "Symmetric", "Depth", "RecoveryBars"];

    private static CoreCandleData Bar(int i, decimal p) => new(new DateTime(2020, 1, 1).AddDays(i), p, p, p, p, 1);
    private static CoreCandleData[] Bars(params decimal[] prices) => prices.Select((p, i) => Bar(i, p)).ToArray();
    private static PatternSeriesContext Context(CoreCandleData[] bars, int count = -1)
        => new(bars.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray(), count < 0 ? bars.Length : count);
    private static ICoreIndicator Create() => Assert.IsType<CoreConfirmedLegsIndicator>(IndicatorFactory.CreateStatic(IndicatorType.ConfirmedLegs));
    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(Series, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("PivotPrice"));
        return r;
    }

    private static void AllPrefixes(CoreCandleData[] bars, IIndicatorResult whole)
    {
        var ind = Create();
        for (int n = 1; n <= bars.Length; n++)
        {
            var prefix = ind.Calculate(bars.Take(n).ToArray());
            Assert.True(prefix.IsSuccessful, prefix.ErrorMessage);
            foreach (var name in Series)
                Assert.Equal(whole.GetSeries(name).Take(n), prefix.GetSeries(name));
        }
    }

    private void Dump(string label, CoreCandleData[] bars, IIndicatorResult result)
    {
        log.WriteLine(label + "_CLOSE=" + string.Join(",", bars.Select(b => b.Close.ToString(CultureInfo.InvariantCulture))));
        foreach (var name in Series)
            log.WriteLine(label + "_" + name + "=" + string.Join(",", result.GetSeries(name).Select(x => x?.ToString(CultureInfo.InvariantCulture) ?? "null")));
    }

    [Fact]
    public void PublicFactoryWitnessNoBackfillAllPrefixesAndOwnedResults()
    {
        var bars = Bars(Witness);
        var r = Run(bars);
        var owner = CausalZigZag.Extract(Context(bars), Options);
        Assert.Equal(new ConfirmedPivot[] { new(0,10,false,1), new(4,20,true,5), new(7,15,false,8), new(11,25,true,12) }, owner);
        Assert.Equal(new decimal?[] { null,10,null,null,null,20,null,null,15,null,null,null,25 }, r.MainValues);
        Assert.Equal(new decimal?[] { null,-1,null,null,null,1,null,null,-1,null,null,null,1 }, r.GetSeries("PivotSide"));
        foreach (var name in new[] { "PriceRatio", "TimeRatio", "Symmetric" })
        {
            Assert.All(r.GetSeries(name).Take(12), x => Assert.Null(x));
            Assert.Equal(1m, r.GetSeries(name)[12]);
        }
        Assert.Equal(0.5m, r.GetSeries("Depth")[8]);
        Assert.Null(r.GetSeries("Depth")[7]);
        Assert.Equal(2m, r.GetSeries("RecoveryBars")[9]);
        Assert.Null(r.GetSeries("RecoveryBars")[8]);
        AllPrefixes(bars, r);
        Dump("P12_WITNESS", bars, r);
        var ind = Create();
        var first = ind.Calculate(bars);
        var old = first.GetSeries("PivotPrice").ToArray();
        ind.Calculate(Bars(50, 45, 60));
        Assert.Equal(old, first.GetSeries("PivotPrice"));
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.Calculate(null!).IsSuccessful);
    }

    [Theory]
    [InlineData(249,249,249)]
    [InlineData(249,250,249)]
    [InlineData(249,251,null)]
    [InlineData(250,250,250)]
    [InlineData(250,251,null)]
    [InlineData(251,251,null)]
    public void DelayedPublicationAgeBoundary(int hitAge, int confirmAge, int? expected)
    {
        const int c = 2;
        int end = c + Math.Max(hitAge, confirmAge);
        var candles = Enumerable.Range(0, end + 1).Select(i => Bar(i, i == c + hitAge ? 20m : 15m)).ToArray();
        var ctx = Context(candles);
        var state = new ConfirmedLegsMath.LegState();
        decimal? observed = null;
        for (int t = 0; t <= end; t++)
        {
            ConfirmedPivot? pivot = t == 1 ? new(0,10,false,1) : t == 2 ? new(1,20,true,2)
                : t == c + confirmAge ? new(c,15,false,t) : null;
            var r = state.Advance(ctx, t, pivot, CancellationToken.None);
            if (!r.RecoveryBars.HasValue) continue;
            Assert.Null(observed);
            Assert.Equal(Math.Max(hitAge,confirmAge) + c, t);
            observed = r.RecoveryBars;
        }
        Assert.Equal(expected.HasValue ? (decimal?)expected.Value : null, observed);
        log.WriteLine($"Recovery hitAge={hitAge}; confirmAge={confirmAge}; actual={observed?.ToString() ?? "null"}");
    }

    [Fact]
    public void RecoveryTestsBeforeNextHighConfirmationAndThenClears()
    {
        // Direct leg consumption isolates publication order without pretending
        // that an unreachable delayed confirmation is itself a ZigZag output.
        var ctx = Context(Bars(10, 20, 15, 16, 17, 20, 22));
        var state = new ConfirmedLegsMath.LegState();
        state.Advance(ctx, 1, new(0,10,false,1), CancellationToken.None);
        state.Advance(ctx, 2, new(1,20,true,2), CancellationToken.None);
        Assert.Null(state.Advance(ctx, 3, new(2,15,false,3), CancellationToken.None).RecoveryBars);
        Assert.Null(state.Advance(ctx, 4, null, CancellationToken.None).RecoveryBars);
        Assert.Equal(3m, state.Advance(ctx, 5, new(4,25,true,5), CancellationToken.None).RecoveryBars);
        Assert.Null(state.Advance(ctx, 6, null, CancellationToken.None).RecoveryBars);

        state = default;
        state.Advance(ctx, 1, new(0,10,false,1), CancellationToken.None);
        state.Advance(ctx, 2, new(1,20,true,2), CancellationToken.None);
        state.Advance(ctx, 3, new(2,15,false,3), CancellationToken.None);
        state.Advance(ctx, 4, new(3,25,true,4), CancellationToken.None);
        Assert.Null(state.Advance(ctx, 5, null, CancellationToken.None).RecoveryBars);
    }

    [Theory]
    [InlineData(9,9,1)]
    [InlineData(11,11,1)]
    [InlineData(8,10,0)]
    [InlineData(10,12,0)]
    public void SymmetryClosedInterval(int amplitude, int time, int expected)
    {
        var ctx = Context(Enumerable.Range(0,40).Select(i => Bar(i,11)).ToArray());
        var state = new ConfirmedLegsMath.LegState();
        state.Advance(ctx, 1, new(0,10,false,1), CancellationToken.None);
        state.Advance(ctx, 11, new(10,20,true,11), CancellationToken.None);
        state.Advance(ctx, 13, new(12,15,false,13), CancellationToken.None);
        var r = state.Advance(ctx, 13+time, new(12+time,15+amplitude,true,13+time), CancellationToken.None);
        Assert.Equal(amplitude/10m, r.PriceRatio);
        Assert.Equal(time/10m, r.TimeRatio);
        Assert.Equal((decimal)expected, r.Symmetric);
    }

    [Fact]
    public void ZeroRatiosAreIndependentlyUnavailable()
    {
        var ctx = Context(Bars(10,10,10,10,10,10));
        var state = new ConfirmedLegsMath.LegState();
        state.Advance(ctx, 1, new(0,10,false,1), CancellationToken.None);
        state.Advance(ctx, 2, new(1,10,true,2), CancellationToken.None);
        state.Advance(ctx, 3, new(2,5,false,3), CancellationToken.None);
        var r = state.Advance(ctx, 4, new(3,15,true,4), CancellationToken.None);
        Assert.Null(r.PriceRatio);
        Assert.Equal(1m, r.TimeRatio);
        Assert.Null(r.Symmetric);
        state = default;
        state.Advance(ctx, 1, new(0,10,false,1), CancellationToken.None);
        state.Advance(ctx, 2, new(0,20,true,2), CancellationToken.None);
        state.Advance(ctx, 3, new(2,5,false,3), CancellationToken.None);
        r = state.Advance(ctx, 4, new(3,15,true,4), CancellationToken.None);
        Assert.Equal(1m, r.PriceRatio);
        Assert.Null(r.TimeRatio);
        Assert.Null(r.Symmetric);
    }

    [Fact]
    public void InvalidInputResetsAndTimestampsFailBeforePublication()
    {
        var first = Bars(Witness);
        int boundary = first.Length;
        var combined = first.Concat(Bars(1).Select(b => b with { Timestamp = first[^1].Timestamp.AddDays(1) }))
            .Concat(Witness.Select((p,i) => Bar(boundary + 1 + i,p))).ToArray();
        foreach (var bad in new[] { Bar(boundary,-1), Bar(boundary,0), Bar(boundary,2) with { High=1 }, Bar(boundary,2) with { Volume=-1 } })
        {
            combined[boundary] = bad;
            var r = Run(combined);
            var expected = Run(first);
            foreach (var name in Series)
            {
                Assert.Equal(expected.GetSeries(name), r.GetSeries(name).Take(boundary));
                Assert.Null(r.GetSeries(name)[boundary]);
                Assert.Equal(expected.GetSeries(name), r.GetSeries(name).Skip(boundary+1));
            }
            AllPrefixes(combined, r);
        }

        var a = Bar(2,1);
        foreach (var b in new[] { a, a with { Timestamp=a.Timestamp.AddTicks(-1) }, null })
        {
            var r = Create().Calculate(new[] { a,b! });
            Assert.False(r.IsSuccessful);
            Assert.Contains("index 1", r.ErrorMessage);
            Assert.Empty(r.SeriesNamesList);
        }
        var flat = Bars(1,1,1,1);
        flat[1] = flat[1] with { Volume=0 };
        foreach (var name in Series) Assert.All(Run(flat).GetSeries(name), x => Assert.Null(x));
        foreach (var name in Series) Assert.All(Run(Bars(decimal.MaxValue,decimal.MaxValue)).GetSeries(name), x => Assert.Null(x));
    }

    [Fact]
    public void LegacyOverflowStillThrowsAndNewIndicatorPreservesEveryPrefix()
    {
        const decimal tiny = 0.0000000000000000000000000001m;
        var bars = Bars(10,11,10,tiny,20,21,22,20);
        Assert.Equal(new ConfirmedPivot[] { new(0,10,false,1), new(1,11,true,2) }, CausalZigZag.Extract(Context(bars,4), Options));
        Assert.Throws<OverflowException>(() => CausalZigZag.Extract(Context(bars,5), Options));
        Assert.Throws<OverflowException>(() => CausalZigZag.Extract(Context(bars), Options));
        var r = Run(bars);
        Assert.Equal(10m, r.MainValues[1]);
        Assert.Equal(11m, r.MainValues[2]);
        var suffix = Run(bars.Skip(5).ToArray());
        foreach (var name in Series)
        {
            Assert.Null(r.GetSeries(name)[4]);
            Assert.Equal(suffix.GetSeries(name), r.GetSeries(name).Skip(5));
        }
        AllPrefixes(bars,r);
        Dump("P12_OWNER_OVERFLOW",bars,r);
    }

    [Fact]
    public void DownstreamOverflowResetsBothMachinesWithoutLosingPrefix()
    {
        // First AB is exactly 10^-27. D has grown far beyond it after
        // C has already confirmed; the owner itself does not overflow.
        const decimal low = 0.000000000000000000000000001m;
        var prices = new[] { low,2*low,1.5m*low,2*low,decimal.MaxValue,decimal.MaxValue/2m, 10m,11m,14m,17m,20m,19m };
        var bars = Bars(prices);
        var owner = CausalZigZag.Extract(Context(bars,6),Options);
        Assert.Equal(4,owner.Count);
        Assert.Equal(5,owner[^1].ConfirmedAtIndex);
        Assert.Throws<OverflowException>(() => Math.Abs(owner[3].Price-owner[2].Price)/Math.Abs(owner[1].Price-owner[0].Price));
        var r = Run(bars);
        Assert.Equal(low,r.MainValues[1]);
        Assert.Equal(2*low,r.MainValues[2]);
        Assert.Equal(1.5m*low,r.MainValues[3]);
        var suffix = Run(bars.Skip(6).ToArray());
        foreach (var name in Series)
        {
            Assert.Null(r.GetSeries(name)[5]);
            Assert.Equal(suffix.GetSeries(name),r.GetSeries(name).Skip(6));
        }
        AllPrefixes(bars,r);
        Dump("P12_DOWNSTREAM_OVERFLOW",bars,r);
    }

    [Fact]
    public void LegacyNondefaultAtrFractalAndInvalidSkipRemainExact()
    {
        var bars = Bars(10,11,14,17,20,19,17,15,16,20,23,25,23,21,24,26,22,18,20,17,24,26,21,20,19,22,25);
        bars[6] = bars[6] with { High=bars[6].High-1 };
        var ctx = Context(bars);
        var expected = new ConfirmedPivot[] { new(0,10,false,1),new(4,20,true,5),new(7,15,false,8),new(11,25,true,12),
            new(13,21,false,14),new(15,26,true,16),new(17,18,false,18),new(18,20,true,19),new(19,17,false,20),new(21,26,true,22),new(24,19,false,25) };
        Assert.Equal(expected,CausalZigZag.Extract(ctx,Options));
        var delayed = expected.Select(p => p with { ConfirmedAtIndex=Math.Max(p.ConfirmedAtIndex,p.Index+4) }).ToArray();
        Assert.Equal(delayed,CausalZigZag.Extract(ctx,new(5m,0m,4,14)));
        var atr = new ConfirmedPivot[] { new(0,10,false,4),new(11,25,true,13),new(13,21,false,15),new(15,26,true,17),
            new(19,17,false,21),new(21,26,true,23),new(24,19,false,26) };
        Assert.Equal(atr,CausalZigZag.Extract(ctx,new(5m,1m,2,3)));
    }

    [Fact]
    public void WarmInnerLoopAllocatesZeroAndCancellationPropagates()
    {
        var ctx = Context(Bars(Witness));
        var buffers = Enumerable.Range(0,7).Select(_ => new decimal?[ctx.Count]).ToArray();
        void Fill() => ConfirmedLegsMath.Fill(ctx,buffers[0],buffers[1],buffers[2],buffers[3],buffers[4],buffers[5],buffers[6],CancellationToken.None);
        for (int i=0;i<64;i++) Fill();
        long allocated = AllocationProbe.Minimum(() =>
        {
            for (int i=0;i<1000;i++) Fill();
        });
        Assert.Equal(0L,allocated);
        Assert.Equal(25m,buffers[0][^1]);
        log.WriteLine($"Warm successful loops=1000/window (max {AllocationProbe.Samples} windows); minimum allocated={allocated} B");

        using var cancel = new CancellationTokenSource();
        var bars = Bars(Witness);
        var ind = Create();
        using var observer = new CandlePoolObserver();
        observer.Start();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            ind.CalculateAsync(new InterruptingList(bars,cancel,bars.Length+3),new CoreExecutionContext(null,cancel.Token)).GetAwaiter().GetResult());
        observer.Stop();
        Assert.Equal(cancel.Token,ex.CancellationToken);
        Assert.Equal(1,observer.Rents);
        Assert.Equal(1,observer.Returns);
        Assert.Equal(observer.RentId,observer.ReturnId);
        Assert.Equal(25m,ind.Calculate(bars).MainValues[^1]);
        log.WriteLine($"Mid-conversion cancellation: pool rents={observer.Rents}, returns={observer.Returns}, same={observer.RentId==observer.ReturnId}");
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

    [Fact]
    public void PublicRegistrationFullHistoryUnitsAndChart()
    {
        const IndicatorType type = IndicatorType.ConfirmedLegs;
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        var settings = Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum==type));
        Assert.IsType<CoreConfirmedLegsParameter>(settings.ParameterObject);
        Assert.True(settings.IsOverlay);
        Assert.True(IndicatorTimeframePolicy.SupportsIndicatorTimeframe(type,settings.ParameterObject));
        var options = new JsonSerializerOptions { TypeInfoResolver=WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings,options),options)!;
        Assert.Equal(type,restored.TypeEnum);
        Assert.IsType<CoreConfirmedLegsParameter>(restored.ParameterObject);
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal("price",units["PivotPrice"]);
        Assert.Equal("dimensionless",units["PivotSide"]);
        Assert.Equal("ratio",units["PriceRatio"]);
        Assert.Equal("ratio",units["TimeRatio"]);
        Assert.Equal("ratio",units["Depth"]);
        Assert.Equal("boolean",units["Symmetric"]);
        Assert.Equal("bars",units["RecoveryBars"]);
        Assert.Equal("mixed",IndicatorOutputUnitCatalog.GetIndicatorUnit(units));
        Assert.Equal(SeriesPrimitiveType.Dot,Assert.Single(settings.SeriesColors!).RenderPrimitive);
        Assert.False(IndicatorChartSuppression.IsSuppressed(type,"PivotPrice"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Main"));
        Assert.All(Series.Where(n => n!="Main" && n!="PivotPrice"),n => {
            Assert.True(IndicatorChartSuppression.IsSuppressed(type,n));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,n));
        });
        var side = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(side));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(side));
    }
}
