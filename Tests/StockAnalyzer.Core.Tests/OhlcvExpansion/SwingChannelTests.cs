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

public class SwingChannelTests(ITestOutputHelper log)
{
    private static readonly string[] Names = ["Support", "Upper", "Break"];
    private static CoreCandleData Bar(int i, decimal p) => new(new DateTime(2024,1,1).AddDays(i),p,p,p,p,0);
    private static CoreCandleData[] Bars(params decimal[] p) => p.Select((v,i) => Bar(i,v)).ToArray();
    private static PatternSeriesContext Context(CoreCandleData[] bars) =>
        new(bars.Select(c => new CandleData(c.Timestamp,c.Open,c.High,c.Low,c.Close,c.Volume)).ToArray(), bars.Length);
    private static CoreSwingChannelIndicator Create() => Assert.IsType<CoreSwingChannelIndicator>(IndicatorFactory.CreateStatic(IndicatorType.SwingChannel));

    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful,r.ErrorMessage);
        Assert.Equal(new[] {"Main","Support","Upper","Break"},r.SeriesNamesList);
        Assert.Same(r.MainValues,r.GetSeries("Support"));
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
    public void PublishedOnNextBarWithSameAnchorsAtBothTimes()
    {
        // Low anchors at 0 and 2, confirmed at 1 and 3. Width = 14 - (10+1) = 3.
        var bars=Bars(10,14,12,14,18,14,16,19);
        var r=Run(bars);
        foreach (var name in Names) Assert.All(r.GetSeries(name).Take(4), Assert.Null);
        Assert.Equal(14m,r.MainValues[4]); Assert.Equal(17m,r.GetSeries("Upper")[4]);
        Assert.Equal(1m,r.GetSeries("Break")[4]);
        Assert.Equal(-1m,r.GetSeries("Break")[5]);
        var eq=Run(Bars(10,14,12,14,17,18,20));
        Assert.Equal(0m,eq.GetSeries("Break")[4]);
        Assert.Equal(0m,eq.GetSeries("Break")[5]); // consecutive exact touches do not cross
        Assert.Equal(1m,eq.GetSeries("Break")[6]); // prior upper equality suffices
        Prefixes(bars,r);
        log.WriteLine($"indices 0,2 -> x=4: support={r.MainValues[4]}, upper={r.GetSeries("Upper")[4]}, breaks[4..5]={r.GetSeries("Break")[4]},{r.GetSeries("Break")[5]}");
    }

    [Fact]
    public void LowerEnvelopeEqualityAgeAndWidthBoundaries()
    {
        var p=Enumerable.Repeat(14m,252).ToArray(); p[0]=10; p[1]=14;p[2]=12;
        var bars=Bars(p); var ctx=Context(bars);
        static SwingChannelMath.Channel Pair(int end=2) {
            var state=new SwingChannelMath.Channel();
            state.Accept(new(0,10,false,1)); state.Accept(new(end,12,false,3)); return state;
        }
        var pair=Pair();
        Assert.Equal((14m,17m,0m),pair.Evaluate(ctx,4,default));
        Assert.Equal((260m,263m,-0m),pair.Evaluate(ctx,250,default));
        Assert.Equal(default,pair.Evaluate(ctx,251,default));
        bars[1]=bars[1] with {Low=11m}; pair=Pair();
        Assert.Equal(14m,pair.Evaluate(Context(bars),4,default).Support);
        bars[1]=bars[1] with {Low=10m}; pair=Pair(); ctx=Context(bars);
        Assert.Equal(default,pair.Evaluate(ctx,4,default)); Assert.Equal(default,pair.Evaluate(ctx,5,default));
        bars=Bars(10,11,12,14,15); pair=Pair(); Assert.Equal(default,pair.Evaluate(Context(bars),4,default));
        pair=Pair(0); Assert.Equal(default,pair.Evaluate(Context(bars),4,default));
    }

    [Fact]
    public void PreflightAndBadBarsNeverReuseAnotherSegmentsPivots()
    {
        var ind=Create(); var witness=Bars(10,14,12,14,18);
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new[]{witness[0],witness[0] with { Timestamp=witness[0].Timestamp.AddTicks(-1) },null})
        {
            var failure=ind.Calculate(new[]{witness[0],bad!});
            Assert.False(failure.IsSuccessful); Assert.Contains("index 1",failure.ErrorMessage);
        }
        foreach(var bad in new[]{Bar(5,0),Bar(5,-1),Bar(5,2) with {High=1},Bar(5,2) with {Volume=-1}})
        {
            var bars=witness.Append(bad).Concat(witness.Select((b,i)=>b with { Timestamp=Bar(6+i,1).Timestamp })).ToArray();
            var r=Run(bars);
            foreach (var name in Names) {
                Assert.Null(r.GetSeries(name)[5]);
                Assert.Equal(r.GetSeries(name).Take(5),r.GetSeries(name).Skip(6));
            }
            Prefixes(bars,r);
        }
        foreach (var name in Names) Assert.All(Run(Bars(decimal.MaxValue,decimal.MaxValue)).GetSeries(name), Assert.Null);
        Assert.Equal(14m,ind.Calculate(witness).MainValues[^1]);
        Assert.NotEmpty(ind.Upper); ind.Calculate(Array.Empty<CoreCandleData>());Assert.Empty(ind.Upper);Assert.Empty(ind.Break);
    }

    [Fact]
    public void ChannelOverflowResetsBothMachinesAndPreservesEarlierOutput()
    {
        decimal scale=decimal.Floor(decimal.MaxValue/20m);
        decimal[] prefix=[10,14,12,14,18,18,18,18,18];
        var prices=prefix.Select(p=>p*scale).Concat(new decimal[]{10,14,12,14,18}).ToArray();
        var bars=Bars(prices);var r=Run(bars);
        Assert.Equal(20m*scale,r.GetSeries("Upper")[7]);
        foreach (var name in Names) {
            Assert.Null(r.GetSeries(name)[8]);
            Assert.Equal(Run(Bars(10,14,12,14,18)).GetSeries(name),r.GetSeries(name).Skip(9));
        }
        Prefixes(bars,r);
        log.WriteLine($"overflow at 8; upper[7]={r.GetSeries("Upper")[7]}; recovered support[13]={r.MainValues[13]}");
    }

    [Fact]
    public void UnitsAndHistoryBelongToThePublicRegistration()
    {
        const IndicatorType type=IndicatorType.SwingChannel;
        var settings=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==type));
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        Assert.IsType<CoreSwingChannelParameter>(settings.ParameterObject); Assert.True(settings.IsOverlay);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal("price",units["Support"]); Assert.Equal("price",units["Upper"]); Assert.Equal("signal",units["Break"]);
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Break"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Break"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(type,"Upper"));Assert.False(IndicatorChartSuppression.IsSuppressed(type,"Support"));
        var condition=new ScreenerIndicatorEntry {LeftHand=new ScreenerIndicatorSideConfig {IndicatorType=type}};
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
    }

    [Fact]
    public void AllocationFreeKernelAndCancellationReturnsRentedBuffer()
    {
        var bars=Bars(10,14,12,14,18);
        var ctx=Context(bars);var a=new decimal?[5];var b=new decimal?[5];var c=new decimal?[5];
        void Fill()=>SwingChannelMath.Fill(ctx,a,b,c,default);
        for(int i=0;i<64;i++) Fill();
        long bytes=AllocationProbe.Minimum(()=>{for(int i=0;i<1000;i++)Fill();});
        Assert.Equal(0L,bytes);Assert.Equal(14m,a[4]);Assert.Equal(17m,b[4]);Assert.Equal(1m,c[4]);
        using var cancel=new CancellationTokenSource();using var obs=new CandlePoolObserver();
        var ind=Create();obs.Start();
        var ex=Assert.ThrowsAny<OperationCanceledException>(()=>ind.CalculateAsync(
            new InterruptingList(bars,cancel,bars.Length+2),new CoreExecutionContext(null,cancel.Token)).GetAwaiter().GetResult());
        obs.Stop();
        Assert.Equal(cancel.Token,ex.CancellationToken);Assert.Equal(1,obs.Rents);Assert.Equal(1,obs.Returns);Assert.Equal(obs.RentId,obs.ReturnId);
        Assert.Empty(ind.Upper);Assert.Equal(14m,ind.Calculate(bars).MainValues[^1]);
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
