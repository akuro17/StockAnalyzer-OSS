using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class BoundaryBreakoutTests(ITestOutputHelper log)
{
    private static readonly string[] FlagKeys = ["Rectangle", "RisingWedge", "FallingWedge", "AscendingTriangle", "DescendingTriangle", "SymmetricTriangle", "Pennant"];

    private static CoreCandleData Bar(int t, decimal price) =>
        new(new DateTime(2024,1,1).AddDays(t),price,price,price,price,0);
    private static CoreCandleData[] Bars(params decimal[] prices) => prices.Select((p,i)=>Bar(i,p)).ToArray();
    private static PatternSeriesContext Context(CoreCandleData[] bars) => new(
        bars.Select(b=>new CandleData(b.Timestamp,b.Open,b.High,b.Low,b.Close,b.Volume)).ToArray(), bars.Length);
    private static CoreBoundaryBreakoutIndicator Create() =>
        Assert.IsType<CoreBoundaryBreakoutIndicator>(IndicatorFactory.CreateStatic(IndicatorType.BoundaryBreakout));
    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r=Create().Calculate(bars);
        Assert.True(r.IsSuccessful,r.ErrorMessage); Assert.Equal(new[]{"Main","Shape","Break"}.Concat(FlagKeys),r.SeriesNamesList);
        Assert.Same(r.MainValues,r.GetSeries("Shape"));
        return r;
    }

    // Four confirmed, alternating anchors. Their last-first span is three, but a
    // rail uses only its own two like-sided anchors, which are two bars apart.
    private static BoundaryBreakoutMath.TupleState Quad(decimal u0, decimal d1, decimal u2, decimal d3,
        int first=0, int span=3)
    {
        var s=new BoundaryBreakoutMath.TupleState();
        s.Accept(new(first,u0,true,first+1));s.Accept(new(first+1,d1,false,first+2));
        s.Accept(new(first+span-1,u2,true,first+span));s.Accept(new(first+span,d3,false,first+span+1));
        return s;
    }

    [Theory]
    [InlineData(30,4,30,4,1)] // rectangle
    [InlineData(30,4,31,6,2)] // rising wedge, lower rail rises faster
    [InlineData(30,4,28,3,3)] // falling wedge, upper rail falls faster
    [InlineData(30,4,30,5,4)]
    [InlineData(30,4,29,4,5)]
    [InlineData(30,4,29,5,6)]
    [InlineData(30,4,31,5,0)] // parallel non-flat
    [InlineData(30,4,31,3,0)] // divergent
    public void DistinctShapeCodes(int uh,int dl,int uh2,int dl2,int expected)
    {
        var s=Quad(uh,dl,uh2,dl2);
        Assert.Equal(((decimal?)expected,(decimal?)0),s.Evaluate(Context(Bars(10,10,10,10,10,10)),5,0));
    }

    [Fact]
    public void AbsoluteChangeIsMeasuredAcrossTheWholeSpanNotPerBar()
    {
        var b=Bars(Enumerable.Repeat(10m,24).ToArray());var ctx=Context(b);
        // U(0)=12,U(20)=11; D(0)=8,D(20)=9. Price change 1 exceeds 0.1,
        // although the per-bar slope 0.05 does not. No ten preceding bars: not a pennant.
        var s=new BoundaryBreakoutMath.TupleState();
        s.Accept(new(0,12,true,1));s.Accept(new(1,8.05m,false,2));
        s.Accept(new(19,11.05m,true,20));s.Accept(new(20,9,false,21));
        Assert.Equal(((decimal?)6,(decimal?)0),s.Evaluate(ctx,22,0));
        // Equal threshold: delta 1% of first close 15 over span 3 gives a flat upper.
        var eq=Quad(30,4,30.10m,5);var large=Quad(30,4,30.11m,5);
        var fifteen=Context(Bars(15,15,15,15,15,15));
        Assert.Equal(4m,eq.Evaluate(fifteen,5,0).Shape);Assert.Equal(2m,large.Evaluate(fifteen,5,0).Shape);
    }

    [Fact]
    public void PoleUsesSegmentLocalTenBarsInclusiveTenPercentAndSpanFifteen()
    {
        var bars=Bars(Enumerable.Repeat(100m,40).ToArray());bars[10]=Bar(10,110);
        var ctx=Context(bars);var inclusive=Quad(150,50,140,60,10,15);
        Assert.Equal(7m,inclusive.Evaluate(ctx,27,0).Shape);
        Assert.Equal(6m,inclusive.Evaluate(ctx,27,1).Shape);
        var longer=Quad(150,50,140,60,10,16);
        Assert.Equal(6m,longer.Evaluate(ctx,28,0).Shape);
        bars[10]=Bar(10,109.99m);Assert.Equal(6m,inclusive.Evaluate(Context(bars),27,0).Shape);
        bars[10]=Bar(10,90m);Assert.Equal(7m,inclusive.Evaluate(Context(bars),27,0).Shape);
    }

    [Fact]
    public void DurationAgeAndCrossingRailsHaveExplicitZero()
    {
        var ctx=Context(Bars(Enumerable.Repeat(10m,94).ToArray()));
        var shortTuple=Quad(20,8,20,8,0,2);Assert.Equal(((decimal?)0,(decimal?)0),shortTuple.Evaluate(ctx,4,0));
        var max=Quad(20,8,20,8,0,60); Assert.Equal(1m,max.Evaluate(ctx,90,0).Shape);
        Assert.Equal(((decimal?)0,(decimal?)0),max.Evaluate(ctx,91,0));
        var tooLong=Quad(20,8,20,8,0,61); Assert.Equal(0m,tooLong.Evaluate(ctx,63,0).Shape);
        var crossing=Quad(12,8,10,10);Assert.Equal(((decimal?)0,(decimal?)0),crossing.Evaluate(ctx,5,0));
        var equalAtFirst=Quad(10,10,12,10);Assert.Equal(0m,equalAtFirst.Evaluate(ctx,5,0).Shape);
    }

    [Fact]
    public void FirstCrossUsesSameRailsAndResetsOnlyOnNewTuple()
    {
        var bars=Bars(10,10,10,10,20,20,21,4,3,22);
        var ctx=Context(bars);var s=Quad(20,4,20,4);
        Assert.Equal(((decimal?)1,(decimal?)0),s.Evaluate(ctx,5,0));
        Assert.Equal(((decimal?)1,(decimal?)1),s.Evaluate(ctx,6,0)); // equality on prior bar qualifies
        Assert.Equal(0m,s.Evaluate(ctx,8,0).Break); // cannot re-fire with opposite sign
        s.Accept(new(6,20,true,7));
        Assert.Equal(-1m,s.Evaluate(ctx,8,0).Break); // new tuple, lower equality then strict downside
        Assert.Equal(0m,s.Evaluate(ctx,9,0).Break);
    }

    [Fact]
    public void FactoryPreservesCausalPrefixReadinessAndSegmentResets()
    {
        decimal[] motif=[20,4,19,5,10,10,21,22,10,10,20];
        var witness=Run(Bars(motif));
        Assert.All(witness.MainValues.Take(5),Assert.Null);
        Assert.Equal(6m,witness.MainValues[5]); Assert.Equal(1m,witness.GetSeries("Break")[6]);
        var rectangle=Run(Bars(20,6,20,6,15,21,23));
        Assert.Equal(1m,rectangle.MainValues[5]);Assert.Equal(1m,rectangle.GetSeries("Break")[5]);Assert.Equal(0m,rectangle.GetSeries("Break")[6]);
        CheckPrefixes(Bars(motif));
        foreach(var bad in new[] {Bar(0,0),Bar(0,-1),Bar(0,2) with {High=1},Bar(0,2) with {Volume=-1}})
        {
            var prices=motif.Concat(new decimal[]{1}).Concat(motif).ToArray();var bars=Bars(prices);
            bars[motif.Length]=bad with {Timestamp=bars[motif.Length].Timestamp};
            var r=Run(bars);
            foreach(var key in new[]{"Shape","Break"})
            {
                Assert.Null(r.GetSeries(key)[motif.Length]);Assert.Equal(witness.GetSeries(key),r.GetSeries(key).Skip(motif.Length+1));
            }
            CheckPrefixes(bars);
        }
        var overflow=Bars(new[]{0.0000000000000000000000000001m,decimal.MaxValue}.Concat(motif).ToArray());
        var ov=Run(overflow);
        foreach(var key in new[]{"Shape","Break"})
        {
            Assert.Null(ov.GetSeries(key)[1]);Assert.Equal(witness.GetSeries(key),ov.GetSeries(key).Skip(2));
        }
        CheckPrefixes(overflow);
        log.WriteLine($"first={witness.MainValues[5]} forwardBreak={witness.GetSeries("Break")[6]} rectangleBreak={rectangle.GetSeries("Break")[5]}");
    }

    private static void CheckPrefixes(CoreCandleData[] bars)
    {
        var full=Run(bars);
        for(int n=1;n<=bars.Length;n++)
        {
            var part=Run(bars[..n]);
            foreach(var key in full.SeriesNames) Assert.Equal(full.GetSeries(key).Take(n),part.GetSeries(key));
            decimal? last = part.MainValues[n-1];
            for(int k=0;k<FlagKeys.Length;k++)
                Assert.Equal(last is null ? (decimal?)null : last == k+1 ? 1m : 0m,part.GetSeries(FlagKeys[k])[n-1]);
        }
    }

    [Fact]
    public void FactoryMetadataAndPublicHistoryAreRegistered()
    {
        const IndicatorType type=IndicatorType.BoundaryBreakout;
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        var s=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(x=>x.TypeEnum==type));
        Assert.IsType<CoreBoundaryBreakoutParameter>(s.ParameterObject);Assert.False(s.IsOverlay);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(new[]{"Shape","Break"}.Concat(FlagKeys),units.Keys);Assert.Equal("dimensionless",units["Shape"]);Assert.Equal("signal",units["Break"]);
        Assert.Equal(IndicatorOutputUnitCatalog.MixedUnitToken,IndicatorOutputUnitCatalog.GetIndicatorUnit(units));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Break"));Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Shape")); Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Shape"));
        foreach(var k in FlagKeys) { Assert.Equal("boolean",units[k]); Assert.False(IndicatorChartSuppression.IsSuppressed(type,k)); Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,k)); }Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Break"));
        var condition=new ScreenerIndicatorEntry {LeftHand=new ScreenerIndicatorSideConfig {IndicatorType=type}};
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        var options=new JsonSerializerOptions {TypeInfoResolver=WorkspacePolymorphicResolver.CreateResolver()};
        var restored=JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(s,options),options)!;
        Assert.IsType<CoreBoundaryBreakoutParameter>(restored.ParameterObject);Assert.Equal(type,restored.TypeEnum);
    }

    [Fact]
    public void StructuralFailuresDoNotPublishStaleValues()
    {
        var i=Create();var b=Bars(20,4,19,5,10,10);
        var r=i.Calculate(b); Assert.Equal(6m,i.Shape[5]);
        foreach(var bad in new CoreCandleData?[]{null,b[0],b[0] with {Timestamp=b[0].Timestamp.AddTicks(-1)}})
        {
            var failure=i.Calculate([b[0],bad!]);Assert.False(failure.IsSuccessful);Assert.Contains("index 1",failure.ErrorMessage);
            Assert.Empty(i.Shape);Assert.Empty(i.Break);
            foreach(var k in FlagKeys) Assert.Empty((IReadOnlyList<decimal?>)i.GetType().GetProperty(k)!.GetValue(i)!);
        }
        Assert.False(i.Calculate(null!).IsSuccessful); Assert.Empty(i.Calculate([]).MainValues);
        Assert.Null(i.Calculate([b[0]]).MainValues[0]);Assert.False(i.CalculateSeries([1m]).IsSuccessful);
        Assert.Equal(6m,r.GetSeries("Shape")[5]);
    }

    [Fact]
    public void AllocationFreeAndCancellationReturnsTheRentedBuffer()
    {
        var b=Bars(20,4,19,5,10,10,21);
        var ctx=Context(b);var a=new decimal?[b.Length];var br=new decimal?[b.Length];
        void Fill()=>BoundaryBreakoutMath.Fill(ctx,a,br,default);
        for(int i=0;i<64;i++) Fill();
        long bytes=AllocationProbe.Minimum(()=>{for(int n=0;n<1000;n++) Fill();});
        Assert.Equal(0,bytes);Assert.Equal(6m,a[5]);Assert.Equal(1m,br[6]);
        var ind=Create();using var early=new CancellationTokenSource();early.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>{ind.CalculateAsync(b,new CoreExecutionContext(null,early.Token)).GetAwaiter().GetResult();});
        using var stop=new CancellationTokenSource();using var pool=new CandlePoolObserver();pool.Start();
        var ex=Assert.ThrowsAny<OperationCanceledException>(()=>{ind.CalculateAsync(new InterruptingList(b,stop,b.Length+2),new CoreExecutionContext(null,stop.Token)).GetAwaiter().GetResult();});
        pool.Stop();Assert.Equal(stop.Token,ex.CancellationToken);Assert.Equal(1,pool.Rents);Assert.Equal(1,pool.Returns);Assert.Equal(pool.RentId,pool.ReturnId);
        log.WriteLine($"7000 steps: bytes={bytes} pool rent={pool.Rents} return={pool.Returns} same={pool.RentId==pool.ReturnId}");
    }
    [Theory]
    [InlineData(1,30,4,30,4)]
    [InlineData(2,30,4,31,6)]
    [InlineData(3,30,4,28,3)]
    [InlineData(4,30,4,30,5)]
    [InlineData(5,30,4,29,4)]
    [InlineData(6,30,4,29,5)]
    [InlineData(7,30,4,29,5)]
    public void MinimumUsesOnlyTheFinalShapeAndInclusiveSourceLength(int code,int h1,int l1,int h2,int l2)
    {
        var bars=Bars(Enumerable.Repeat(10m,26).ToArray()); int first=code==7 ? 10 : 2;
        if (code==7) bars[first]=Bar(first,11m);
        var ctx=Context(bars);
        var p=new CoreBoundaryBreakoutParameter();
        foreach(string key in FlagKeys)
            p.GetType().GetProperty("Min"+key+"FormationBars")!.SetValue(p, key=="Pennant" ? 16 : 61);
        var own=p.GetType().GetProperty("Min"+FlagKeys[code-1]+"FormationBars")!;
        foreach(int minimum in new[]{7,8,9})
        {
            own.SetValue(p,minimum);
            var state=new BoundaryBreakoutMath.TupleState();
            state.Accept(new(first,h1,true,first+1));state.Accept(new(first+2,l1,false,first+3));
            state.Accept(new(first+3,h2,true,first+4));state.Accept(new(first+7,l2,false,first+8));
            var r=state.Evaluate(ctx,first+9,0,p);
            Assert.Equal(minimum<=8 ? code : 0m,r.Shape);
            Assert.Equal(0m,r.Break);
        }
    }

    [Fact]
    public void RejectingShortRectangleDoesNotConsumeAnOtherwiseFirstCross()
    {
        var state=Quad(20,4,20,4);var ctx=Context(Bars(10,10,10,10,10,21));
        var p=new CoreBoundaryBreakoutParameter {MinRectangleFormationBars=5};
        Assert.Equal(((decimal?)0,(decimal?)0),state.Evaluate(ctx,5,0,p));
        p.MinRectangleFormationBars=4;
        Assert.Equal(((decimal?)1,(decimal?)1),state.Evaluate(ctx,5,0,p));
    }

    [Fact]
    public void AllSevenMinimumsValidateAndCloneIndependently()
    {
        foreach (string key in FlagKeys)
        {
            var p=new CoreBoundaryBreakoutParameter();
            var prop=p.GetType().GetProperty("Min"+key+"FormationBars")!;
            int max=key=="Pennant" ? 16 : 61;
            Assert.Equal(4,prop.GetValue(p));
            foreach(int invalid in new[]{-1,0,3,max+1})
            {
                prop.SetValue(p,invalid);Assert.Throws<ArgumentOutOfRangeException>(p.Validate);
            }
            prop.SetValue(p,max);p.Validate();
            var clone=(CoreBoundaryBreakoutParameter)p.Clone();prop.SetValue(clone,4);
            Assert.Equal(max,prop.GetValue(p));Assert.Equal(4,prop.GetValue(clone));
        }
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
