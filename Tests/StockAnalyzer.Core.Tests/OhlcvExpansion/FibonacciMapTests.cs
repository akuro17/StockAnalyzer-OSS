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
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class FibonacciMapTests(ITestOutputHelper log)
{
    private static readonly string[] Names = ["Retrace", "Extension", "TimeHit"];
    private static CoreCandleData Bar(int i, decimal p) => new(new DateTime(2024,1,1).AddDays(i),p,p,p,p,0);
    private static CoreCandleData[] Bars(params decimal[] p) => p.Select((v,i) => Bar(i,v)).ToArray();
    private static PatternSeriesContext Context(CoreCandleData[] bars) =>
        new(bars.Select(c => new CandleData(c.Timestamp,c.Open,c.High,c.Low,c.Close,c.Volume)).ToArray(), bars.Length);
    private static CoreFibonacciMapIndicator Create() => Assert.IsType<CoreFibonacciMapIndicator>(IndicatorFactory.CreateStatic(IndicatorType.FibonacciMap));

    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful,r.ErrorMessage);
        Assert.Equal(new[] {"Main","Retrace","Extension","TimeHit"},r.SeriesNamesList);
        Assert.Same(r.MainValues,r.GetSeries("Retrace"));
        return r;
    }

    private static void Prefixes(CoreCandleData[] bars, IIndicatorResult whole)
    {
        for (int i=1;i<=bars.Length;i++)
        {
            var prefix=Run(bars[..i]);
            foreach (var name in Names) Assert.Equal(whole.GetSeries(name).Take(i),prefix.GetSeries(name));
        }
    }

    [Fact]
    public void ConfirmedTripleAvailableNowUsesOriginalPivotBarAndNeverBackfills()
    {
        decimal[] points = [10,20,14,14,14,14,16, ..Enumerable.Repeat(16m,91)];
        var bars = Bars(points);
        var r = Run(bars);
        foreach (var name in Names) Assert.All(r.GetSeries(name).Take(6), Assert.Null);
        int[] hits = [1,2,3,5,8,13,21,34,55,89];
        for (int i=6; i<bars.Length; i++)
        {
            Assert.Equal(13.82m,r.MainValues[i]);
            Assert.Equal(30.18m,r.GetSeries("Extension")[i]);
            Assert.Equal(hits.Contains(i-2) ? 1m : 0m,r.GetSeries("TimeHit")[i]);
        }
        Prefixes(bars,r);
        var ind=Create();
        ind.Configure(new CoreFibonacciMapParameter { RetracementRatio=0.5m, ExtensionRatio=1m });
        var known=ind.Calculate(Bars(10,20,14,16,14));
        Assert.Equal(15m,known.MainValues[3]); Assert.Equal(24m,known.GetSeries("Extension")[3]);
        Assert.Equal(1m,known.GetSeries("TimeHit")[3]);
        // The new descending triple (20,14,16) replaces the old triple on its confirmation bar.
        Assert.Equal(17m,known.MainValues[4]); Assert.Equal(10m,known.GetSeries("Extension")[4]);
        Assert.Equal(1m,known.GetSeries("TimeHit")[4]);
        log.WriteLine("A=10,B=20,C=14 r=.5 s=1 => 15,24; defaults => 13.82,30.18; delayed age4=0 age5=1 age89=1 age90=0");
    }

    [Fact]
    public void ExactSelectableRatiosAndDrawingParityAtCommonLevels()
    {
        var ind=Create();
        var bars=Bars(10,20,14,16);
        var a=new DrawingAnchor(bars[0].Timestamp,10); var b=new DrawingAnchor(bars[1].Timestamp,20);
        var c=new DrawingAnchor(bars[2].Timestamp,14);
        var drawR=FibonacciRetracementValues.Calculate(a,b,null,IndicatorColor.Gray,false);
        var drawS=FibonacciExpansionValues.Calculate(a,b,c,IndicatorColor.Gray);
        foreach (var r in new decimal[] {0.236m,0.382m,0.5m,0.618m,0.786m})
        foreach (var s in new decimal[] {1m,1.272m,1.618m,2.618m})
        {
            ind.Configure(new CoreFibonacciMapParameter { RetracementRatio=r, ExtensionRatio=s });
            var z=ind.Calculate(bars);
            Assert.Equal(20m-r*10m,z.MainValues[3]); Assert.Equal(14m+s*10m,z.GetSeries("Extension")[3]);
            Assert.Equal(drawR.Single(row=>row.Key==FormattableString.Invariant($"Fib_{r:F3}")).NumericValue,z.MainValues[3]);
            if (s!=1.272m)
                Assert.Equal(drawS.Single(row=>row.Key==FormattableString.Invariant($"Exp_{s:F3}")).NumericValue,z.GetSeries("Extension")[3]);
        }
        Assert.Throws<ArgumentOutOfRangeException>(()=>ind.Configure(new CoreFibonacciMapParameter { RetracementRatio=0.499m }));
        Assert.Throws<ArgumentOutOfRangeException>(()=>ind.Configure(new CoreFibonacciMapParameter { ExtensionRatio=0.618m }));
    }

    [Fact]
    public void PreflightInvalidOverflowAndCancelDoNotReuseOldAnchorsOrOutputs()
    {
        var ind=Create();var sample=Bars(10,20,14,16);
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach(var b in new[]{sample[0],sample[0] with {Timestamp=sample[0].Timestamp.AddTicks(-1)},null})
        {
            var bad=ind.Calculate(new[]{sample[0],b!});
            Assert.False(bad.IsSuccessful);Assert.Contains("index 1",bad.ErrorMessage);
        }
        foreach(var bad in new[]{Bar(4,0),Bar(4,-1),Bar(4,2) with {High=1},Bar(4,2) with {Volume=-1}})
        {
            var bars=sample.Append(bad).Concat(sample.Select((p,i)=>p with {Timestamp=Bar(i+5,1).Timestamp})).ToArray();
            var actual=Run(bars);
            foreach(var k in Names) { Assert.Null(actual.GetSeries(k)[4]); Assert.Equal(actual.GetSeries(k).Take(4),actual.GetSeries(k).Skip(5)); }
            Prefixes(bars,actual);
        }
        var scale=decimal.Floor(decimal.MaxValue/22m);
        var prices=new decimal[]{10,20,14,16,0,10*scale,20*scale,14*scale,16*scale,10,20,14,16};
        var large=Run(Bars(prices));
        foreach(var k in Names) {
            Assert.NotNull(large.GetSeries(k)[3]);Assert.Null(large.GetSeries(k)[8]);
            Assert.Equal(large.GetSeries(k).Take(4),large.GetSeries(k).Skip(9));
        }
        Prefixes(Bars(prices),large);
        foreach(var k in Names) Assert.All(Run(Bars(decimal.MaxValue,decimal.MaxValue)).GetSeries(k),Assert.Null);
        Assert.Equal(13.82m,ind.Calculate(sample).MainValues[^1]);
        ind.Calculate(Array.Empty<CoreCandleData>());Assert.Empty(ind.Extension);Assert.Empty(ind.TimeHit);
    }

    [Fact]
    public void UnitsHistoryAndUnprovenSeries()
    {
        const IndicatorType type=IndicatorType.FibonacciMap;
        var settings=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==type));
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        Assert.IsType<CoreFibonacciMapParameter>(settings.ParameterObject); Assert.True(settings.IsOverlay);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal("price",units["Retrace"]); Assert.Equal("price",units["Extension"]);Assert.Equal("boolean",units["TimeHit"]);
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"TimeHit")); Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type,"Extension")); Assert.False(IndicatorChartSuppression.IsSuppressed(type,"Retrace"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,"TimeHit"));
        var condition=new ScreenerIndicatorEntry {LeftHand=new ScreenerIndicatorSideConfig {IndicatorType=type}};
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.False(Create().CalculateSeries(new decimal?[]{1,2,3}).IsSuccessful);
    }

    [Fact]
    public void AllocationFreeKernelAndCancellationReturnsRentedBuffer()
    {
        var bars=Bars(10,20,14,16,14);
        var ctx=Context(bars);var a=new decimal?[5];var b=new decimal?[5];var c=new decimal?[5];
        void Fill()=>FibonacciMapMath.Fill(ctx,0.5m,1m,a,b,c,default);
        for(int i=0;i<64;i++) Fill();
        long bytes=AllocationProbe.Minimum(()=>{for(int i=0;i<1000;i++)Fill();});
        Assert.Equal(0L,bytes);Assert.Equal(17m,a[4]);Assert.Equal(10m,b[4]);Assert.Equal(1m,c[4]);
        using var cancel=new CancellationTokenSource();using var obs=new CandlePoolObserver();
        var ind=Create();obs.Start();
        var ex=Assert.ThrowsAny<OperationCanceledException>(()=>ind.CalculateAsync(
            new InterruptingList(bars,cancel,bars.Length+2),new CoreExecutionContext(null,cancel.Token)).GetAwaiter().GetResult());
        obs.Stop();
        Assert.Equal(cancel.Token,ex.CancellationToken);Assert.Equal(1,obs.Rents);Assert.Equal(1,obs.Returns);Assert.Equal(obs.RentId,obs.ReturnId);
        Assert.Empty(ind.Extension);Assert.Equal(17.708m,ind.Calculate(bars).MainValues[^1]);
        log.WriteLine($"1000 loops/window minimum={bytes} bytes; pool rented={obs.Rents} returned={obs.Returns} same={obs.RentId==obs.ReturnId}");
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
