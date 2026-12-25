using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using System.Text.Json;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class CausalHaarTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.CausalHaar;
    private static CoreCandleData Bar(int i, decimal value) => new(new DateTime(2024,1,1).AddMinutes(i),value,value,value,value,0);
    private static CoreCausalHaarIndicator Create(int j = 2) =>
        Assert.IsType<CoreCausalHaarIndicator>(IndicatorFactory.CreateStatic(Type,new CoreCausalHaarParameter { Level = j }));

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
    public void IndependentHalfWindowMeansAndEveryPrefix(int j)
    {
        int n = 1 << j;
        var bars = Enumerable.Range(0,n+9).Select(i=>Bar(i,((i*i+3*i+5)%37+1)/8m)).ToArray();
        var subject=Create(j);
        var full=subject.Calculate(bars);
        Assert.True(full.IsSuccessful,full.ErrorMessage);
        var a=full.GetSeries("Approximation")!;
        var d=full.GetSeries("Detail")!;
        Assert.Same(full.MainValues,a);
        for(int i=0;i<bars.Length;i++)
        {
            decimal? mean=null,contrast=null;
            if(i>=n-1)
            {
                decimal older=0m,newer=0m;
                for(int k=i+1-n;k<=i-n/2;k++) older+=bars[k].Close;
                for(int k=i+1-n/2;k<=i;k++) newer+=bars[k].Close;
                mean=(newer+older)/n; contrast=(newer-older)/n;
            }
            Assert.Equal(mean,a[i]); Assert.Equal(contrast,d[i]);
            var prefix=subject.Calculate(bars[..(i+1)]);
            Assert.Equal(a.Take(i+1),prefix.MainValues);
            Assert.Equal(d.Take(i+1),prefix.GetSeries("Detail")!);
        }
        log.WriteLine($"J={j}; points={bars.Length}; first={n-1}; prefixes exact");
    }

    [Fact]
    public void DefaultWitnessOverflowAndResetAreDistinctFromWarmup()
    {
        var ind=Create();
        var witness=ind.Calculate(new[]{Bar(0,1),Bar(1,2),Bar(2,3),Bar(3,4)});
        Assert.Equal(2.5m,witness.MainValues[^1]); Assert.Equal(1m,witness.GetSeries("Detail")![^1]);
        var constant=ind.Calculate(Enumerable.Range(0,9).Select(i=>Bar(i,7)).ToArray());
        Assert.All(constant.MainValues.Skip(3),v=>Assert.Equal(7m,v));
        Assert.All(constant.GetSeries("Detail")!.Skip(3),v=>Assert.Equal(0m,v));

        const decimal x=40000000000000000000000000000m;
        var bars=new[] { Bar(0,x),Bar(1,x),Bar(2,1),Bar(3,1),Bar(4,1),Bar(5,1) };
        var full=ind.Calculate(bars);
        Assert.True(full.IsSuccessful, full.ErrorMessage);
        Assert.All(full.MainValues.Take(5),v=>Assert.Null(v));
        Assert.Equal(1m,full.MainValues[5]); Assert.Equal(0m,full.GetSeries("Detail")![5]);
        var tail=ind.Calculate(bars[1..5]);
        Assert.Equal(10000000000000000000000000000m,tail.MainValues[^1]);
        Assert.Equal(-10000000000000000000000000000m,tail.GetSeries("Detail")![^1]);
        var maximal=ind.Calculate(new[]{Bar(0,decimal.MaxValue),Bar(1,decimal.MaxValue),Bar(2,2),Bar(3,2),Bar(4,2),Bar(5,2)});
        Assert.Null(maximal.MainValues[4]);Assert.Equal(2m,maximal.MainValues[5]);
        Assert.Equal(4,new CoreCausalHaarParameter().GetRequiredWarmupBars());
        var side=new ScreenerIndicatorEntry { LeftHand=new ScreenerIndicatorSideConfig { IndicatorType=Type,Offset=4 } };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(side));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(side));
        log.WriteLine($"witness={witness.MainValues[^1]},{witness.GetSeries("Detail")![^1]}; full[4]=null/null; tail[4]={tail.MainValues[^1]}/{tail.GetSeries("Detail")![^1]}; full[5]=1/0");
    }

    [Fact]
    public void InvalidInputFailsOrRestartsWithoutStaleResults()
    {
        var ind=Create();
        Assert.False(ind.Calculate(null!).IsSuccessful);
        Assert.Empty(ind.Calculate([]).MainValues);
        foreach(var bad in new CoreCandleData?[]{null,Bar(0,2),Bar(-1,2)})
        {
            var result=ind.Calculate([Bar(0,1),bad!]); Assert.False(result.IsSuccessful);
            Assert.Contains("index 1",result.ErrorMessage);
        }
        foreach(var bad in new[]{Bar(4,0),Bar(4,-1),Bar(4,3) with { Low=4 },Bar(4,2) with { Volume=-1 }})
        {
            var bars=Enumerable.Range(0,9).Select(i=>Bar(i,2)).ToArray(); bars[4]=bad;
            var result=ind.Calculate(bars); Assert.Equal(2m,result.MainValues[3]);
            foreach(var s in result.SeriesNamesList) Assert.All(result.GetSeries(s)!.Skip(4).Take(4),x=>Assert.Null(x));
            Assert.Equal(2m,result.MainValues[8]); Assert.Equal(0m,result.GetSeries("Detail")![8]);
            Assert.False(ind.Calculate([null!]).IsSuccessful);Assert.Empty(ind.Detail);Assert.Empty(ind.Approximation);
        }
        Assert.False(ind.CalculateSeries([1m,2m,3m,4m]).IsSuccessful);
        foreach(int j in new[] {0,9}) Assert.Throws<ArgumentOutOfRangeException>(()=>ind.Configure(new CoreCausalHaarParameter{Level=j}));
    }

    [Fact]
    public void ChunkBoundariesCarryStateNoPrefixBackfill()
    {
        var ind=Create(8);
        var bars=Enumerable.Range(0,10269).Select(i=>Bar(i,i%37+1)).ToArray();
        var full=ind.Calculate(bars);
        foreach(int length in new[]{9999,10000,10001,10255,10269})
        {
            var slice=ind.Calculate(bars[..length]);
            Assert.True(slice.IsSuccessful,slice.ErrorMessage);
            Assert.Equal(full.MainValues.Take(length),slice.MainValues);
            Assert.Equal(full.GetSeries("Detail")!.Take(length),slice.GetSeries("Detail")!);
            int i=length-1;
            decimal newest=bars[(i-127)..length].Sum(b=>b.Close);
            decimal oldest=bars[(i-255)..(i-127)].Sum(b=>b.Close);
            Assert.Equal((newest+oldest)/256m,slice.MainValues[i]);
            Assert.Equal((newest-oldest)/256m,slice.GetSeries("Detail")![i]);
        }
        log.WriteLine("chunk samples=9999,10000,10001,10255,10269; same-prefix, A and D exact");
    }

    [Fact]
    public void KernelDoesNotAllocateOrReadOutsideCount()
    {
        var bars=Enumerable.Range(0,257).Select(i=>new CandleData(Bar(i,2).Timestamp,2,2,2,2,0)).ToArray();
        var a=new decimal?[257]; var d=new decimal?[257]; a[^1]=d[^1]=-777;
        var history=new decimal[255];
        void Run() {int age=0;CausalHaarMath.FillChunk(bars,256,8,history,ref age,a,d,default);}
        for(int i=0;i<16;i++) Run();
        long allocated=AllocationProbe.Minimum(()=>{for(int i=0;i<16;i++)Run();});
        Assert.Equal(0L,allocated);Assert.Equal(2m,a[255]);Assert.Equal(0m,d[255]);Assert.Equal(-777m,a[^1]);Assert.Equal(-777m,d[^1]);
        log.WriteLine($"warmed kernel bytes={allocated}");
    }

    private sealed class CancelDuringRead(CoreCandleData[] bars,CancellationTokenSource cts) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count=>bars.Length;
        public CoreCandleData this[int index] {get {if(++_reads==Count+4)cts.Cancel();return bars[index];}}
        public IEnumerator<CoreCandleData> GetEnumerator()=>((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator()=>GetEnumerator();
    }
    private sealed class Pools : EventListener
    {
        private int _thread, _barPool, _historyPool;
        public readonly int[] Rents=new int[2], Returns=new int[2], RentId=new int[2], ReturnId=new int[2];
        public void Start() { _barPool=ArrayPool<CandleData>.Shared.GetHashCode();_historyPool=ArrayPool<decimal>.Shared.GetHashCode();_thread=Environment.CurrentManagedThreadId; }
        public void Stop()=>_thread=0;
        protected override void OnEventSourceCreated(EventSource s) {if(s.Name=="System.Buffers.ArrayPoolEventSource")EnableEvents(s,EventLevel.Verbose);}
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (_thread==0 || Environment.CurrentManagedThreadId!=_thread || e.Payload is not {Count:>=3} p || p[0] is not int id || p[2] is not int pool) return;
            int n=pool==_barPool ? 0 : pool==_historyPool ? 1 : -1;
            if(n<0)return;
            if(e.EventName=="BufferRented"){Rents[n]++;RentId[n]=id;}
            if(e.EventName=="BufferReturned"){Returns[n]++;ReturnId[n]=id;}
        }
    }
    [Fact]
    public void CancelReturnsBothPoolsAndInstanceCanBeReused()
    {
        var ind=Create();var bars=Enumerable.Range(0,14).Select(i=>Bar(i,i+1)).ToArray();
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>ind.CalculateAsync(bars,new CoreExecutionContext(null,cancelled.Token)).GetAwaiter().GetResult());
        using var mid=new CancellationTokenSource(); using var obs=new Pools();obs.Start();
        Assert.ThrowsAny<OperationCanceledException>(()=>ind.CalculateAsync(new CancelDuringRead(bars,mid),new CoreExecutionContext(null,mid.Token)).GetAwaiter().GetResult());
        obs.Stop();
        Assert.Equal(new[]{1,1},obs.Rents); Assert.Equal(obs.Rents,obs.Returns);Assert.Equal(obs.RentId,obs.ReturnId);Assert.Empty(ind.Detail);
        Assert.Equal(12.5m,ind.Calculate(bars).MainValues[^1]);Assert.Equal(1m,ind.Detail[^1]);
        log.WriteLine("mid-cancel bars/history rentals=1/1 returns=1/1; identical buffer IDs");
    }

    [Fact]
    public void RegistryAndUnitsKeepPriceLevelSeparateFromPriceDifference()
    {
        Assert.Contains(Type,IndicatorFactory.GetRegisteredTypesStatic());
        var setting=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==Type));
        var parameter = Assert.IsType<CoreCausalHaarParameter>(setting.ParameterObject);
        Assert.Equal(2,parameter.Level); Assert.True(setting.IsOverlay);
        parameter.Level = 8;
        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        var restored = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(setting, options), options)!;
        Assert.Equal(Type,restored.TypeEnum); Assert.Equal(8,Assert.IsType<CoreCausalHaarParameter>(restored.ParameterObject).Level);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(units["Approximation"],units["Detail"]);
        foreach(bool overlay in new[]{false,true})
        {
            Assert.Equal(ComparisonIndicatorTransformKind.PriceLevel,IndicatorOutputUnitCatalog.ClassifyForComparison(Type,"Approximation",overlay));
            Assert.Equal(ComparisonIndicatorTransformKind.PriceDifference,IndicatorOutputUnitCatalog.ClassifyForComparison(Type,"Detail",overlay));
            Assert.Equal(ComparisonIndicatorTransformKind.PriceDifference,IndicatorOutputUnitCatalog.ClassifyForComparison(Type,"detail",overlay));
        }
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type,"Detail"));
        Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type,"Detail"));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type,"Main"));Assert.False(IndicatorChartSuppression.IsSuppressed(Type,"Approximation"));
    }
}
