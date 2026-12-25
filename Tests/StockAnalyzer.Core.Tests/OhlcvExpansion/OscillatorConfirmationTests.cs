using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Text.Json;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class OscillatorConfirmationTests(ITestOutputHelper log)
{
    private static readonly string[] Series = ["Main","Converges","Reentry"];
    private static decimal[] Witness() => Enumerable.Range(100,15).Select(i => (decimal)i)
        .Concat(new[] {100m,120m,80m,110m,104m,115m,105m,95m,103m,120m,110m}).ToArray();

    private static decimal[] Lower() => new[] {100m,101m,97m}.Concat(Enumerable.Repeat(97m,12)).Append(98m).ToArray();
    private static CoreCandleData Bar(int i, decimal p) => new(new DateTime(2020,1,1).AddDays(i),p,p,p,p,1);
    private static CoreCandleData[] Bars(IEnumerable<decimal> p) => p.Select((v,i) => Bar(i,v)).ToArray();
    private static PatternSeriesContext Context(CoreCandleData[] bars)
        => new(bars.Select(b => new CandleData(b.Timestamp,b.Open,b.High,b.Low,b.Close,b.Volume)).ToArray(), bars.Length);

    private static ICoreIndicator Create() => Assert.IsType<CoreOscillatorConfirmationIndicator>(IndicatorFactory.CreateStatic(IndicatorType.OscillatorConfirmation));
    private static CoreRsiIndicator Rsi() => (CoreRsiIndicator)IndicatorFactory.CreateStatic(IndicatorType.RSI,new CoreRsiParameter { Period=14 })!;
    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var result=Create().Calculate(bars);
        Assert.True(result.IsSuccessful,result.ErrorMessage);
        Assert.Equal(Series,result.SeriesNamesList);
        Assert.Same(result.MainValues,result.GetSeries("Converges"));
        return result;
    }

    private static string Text(IEnumerable<decimal?> values) => string.Join(",",values.Select(v=>v?.ToString(CultureInfo.InvariantCulture)??"null"));
    private void Dump(string label, CoreCandleData[] bars,IIndicatorResult result,IReadOnlyList<decimal?>? rsi=null)
    {
        log.WriteLine(label+"_PRICE="+Text(bars.Select(b=>(decimal?)b.Close)));
        if(rsi!=null) log.WriteLine(label+"_RSI="+Text(rsi));
        foreach(var key in Series) log.WriteLine(label+"_"+key+"="+Text(result.GetSeries(key)));
    }

    private static void Prefixes(CoreCandleData[] bars,IIndicatorResult whole)
    {
        var ind=Create();
        for(int n=1;n<=bars.Length;n++)
        {
            var r=ind.Calculate(bars.Take(n).ToArray());
            Assert.True(r.IsSuccessful,r.ErrorMessage);
            foreach(var key in Series) Assert.Equal(whole.GetSeries(key).Take(n),r.GetSeries(key));
        }
    }

    [Fact]
    public void RealFactoryComparesSameSideOriginalRsiAndNeverBackfills()
    {
        var bars=Bars(Witness());
        var r=Run(bars);
        var rsi=Rsi().Calculate(bars).MainValues;
        var z=CausalZigZag.Extract(Context(bars),new(5m,0m,0));
        var expected=new decimal?[bars.Length];
        // Independently pair adjacent confirmations of each side. Original
        // sampling is deliberately contrasted with wrong confirmation sampling.
        bool distinguishesWrongSampling=false;
        foreach(bool high in new[]{false,true})
        {
            var side=z.Where(p=>p.IsHigh==high).ToArray();
            for(int i=1;i<side.Length;i++)
            {
                var a=side[i-1];
                var b=side[i];
                if(!rsi[a.Index].HasValue || !rsi[b.Index].HasValue) continue;
                decimal priceDiff=b.Price-a.Price;
                decimal rsiDiff=rsi[b.Index]!.Value-rsi[a.Index]!.Value;
                expected[b.ConfirmedAtIndex]=priceDiff*rsiDiff>0m?1m:0m;
                if(rsi[a.ConfirmedAtIndex].HasValue && rsi[b.ConfirmedAtIndex].HasValue)
                {
                    decimal wrong=rsi[b.ConfirmedAtIndex]!.Value-rsi[a.ConfirmedAtIndex]!.Value;
                    distinguishesWrongSampling|=(priceDiff*wrong>0m)!=(priceDiff*rsiDiff>0m);
                }
            }
        }
        Assert.True(distinguishesWrongSampling);
        Assert.Contains(0m,expected);
        Assert.Contains(1m,expected);
        Assert.Equal(expected,r.MainValues);
        for(int i=0;i<bars.Length;i++)
        {
            decimal? cross=null;
            if(i>0 && rsi[i].HasValue && rsi[i-1].HasValue)
                cross=rsi[i-1]<=20m && rsi[i]>20m ? 1m : rsi[i-1]>=80m && rsi[i]<80m ? -1m : 0m;
            Assert.Equal(cross,r.GetSeries("Reentry")[i]);
        }
        Prefixes(bars,r);
        log.WriteLine("P13_PIVOTS="+string.Join(";",z.Select(p=>$"{p.Index},{p.Price},{(p.IsHigh?1:-1)},{p.ConfirmedAtIndex}")));
        Dump("P13_WITNESS",bars,r,rsi);
        var ind=Create();
        var first=ind.Calculate(bars);
        var snapshot=first.MainValues.ToArray();
        ind.Calculate(Bars(Lower()));
        Assert.Equal(snapshot,first.MainValues);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(ind.Calculate(null!).IsSuccessful);
    }

    [Fact]
    public void ReentryIndependentOfPivotsBothDirectionsAndWarmup()
    {
        var low=Bars(Lower());
        var up=Run(low);
        var rsi=Rsi().Calculate(low).MainValues;
        Assert.Equal(100m-100m/(1m+(1m/14m)/(4m/14m)),rsi[14]); // exact decimal Wilder seed
        Assert.Null(up.GetSeries("Reentry")[14]);
        Assert.Equal(1m,up.GetSeries("Reentry")[15]);
        Assert.All(up.MainValues,x=>Assert.Null(x));
        Prefixes(low,up);
        Dump("P13_LOWER",low,up,rsi);
        var high=Bars(Lower().Select(v=>200m-v));
        var down=Run(high);
        rsi=Rsi().Calculate(high).MainValues;
        Assert.Equal(100m-100m/(1m+(4m/14m)/(1m/14m)),rsi[14]); // exact mirrored seed
        Assert.Equal(-1m,down.GetSeries("Reentry")[15]);
        Assert.All(down.MainValues,x=>Assert.Null(x));
        Prefixes(high,down);
        Dump("P13_UPPER",high,down,rsi);
        var flat=Run(Bars(Enumerable.Repeat(100m,17)));
        Assert.All(flat.MainValues,x=>Assert.Null(x));
        Assert.All(flat.GetSeries("Reentry").Take(15),x=>Assert.Null(x));
        Assert.Equal(0m,flat.GetSeries("Reentry")[15]);
    }

    [Fact]
    public void StrictSameSideEqualityMissingAndExactReentryThresholds()
    {
        var p=new OscillatorConfirmationMath.PivotState();
        Assert.Null(p.Advance(new(0,10,true,1),55m));
        Assert.Null(p.Advance(new(1,8,false,2),null));
        Assert.Equal(0m,p.Advance(new(2,12,true,3),55m));
        Assert.Null(p.Advance(new(3,7,false,4),40m));
        Assert.Equal(1m,p.Advance(new(4,13,true,5),60m));
        Assert.Equal(1m,p.Advance(new(5,6,false,6),39m));
        Assert.Equal(0m,p.Advance(new(6,13,true,7),61m));
        Assert.Null(p.Advance(new(7,5,false,8),null));
        Assert.Null(p.Advance(new(9,4,false,10),20m)); // immediate predecessor missing, not older RSI
        Assert.Equal(1m,OscillatorConfirmationMath.Reentry(20m,21m));
        Assert.Equal(-1m,OscillatorConfirmationMath.Reentry(80m,79m));
        Assert.Equal(0m,OscillatorConfirmationMath.Reentry(19m,20m));
        Assert.Equal(0m,OscillatorConfirmationMath.Reentry(81m,80m));
        Assert.Equal(0m,OscillatorConfirmationMath.Reentry(20m,20m));
        Assert.Null(OscillatorConfirmationMath.Reentry(null,21m));
        Assert.Null(OscillatorConfirmationMath.Reentry(20m,null));
    }

    [Fact]
    public void InvalidRowsResetAllStateAndTimestampsArePreflightFailures()
    {
        var prices=Witness();
        int boundary=prices.Length;
        var a=Bars(prices.Append(0m).Concat(prices));
        foreach(var invalid in new[]{ Bar(boundary,0),Bar(boundary,-1),Bar(boundary,10) with {High=9},Bar(boundary,10) with {Volume=-1} })
        {
            a[boundary]=invalid;
            var result=Run(a);
            var independent=Run(Bars(prices));
            foreach(var key in Series)
            {
                Assert.Null(result.GetSeries(key)[boundary]);
                Assert.Equal(independent.GetSeries(key),result.GetSeries(key).Take(boundary));
                Assert.Equal(independent.GetSeries(key),result.GetSeries(key).Skip(boundary+1));
            }
            Prefixes(a,result);
        }
        var b=Bar(2,100);
        foreach(var invalid in new[]{b,b with {Timestamp=b.Timestamp.AddTicks(-1)},null})
        {
            var r=Create().Calculate(new[]{b,invalid!});
            Assert.False(r.IsSuccessful);
            Assert.Contains("index 1",r.ErrorMessage);
        }
        var zeroVolume=Bars(Lower());
        zeroVolume[14]=zeroVolume[14] with {Volume=0};
        Assert.Equal(1m,Run(zeroVolume).GetSeries("Reentry")[15]);
        var max=Run(Bars(Enumerable.Repeat(decimal.MaxValue,16)));
        Assert.Equal(0m,max.GetSeries("Reentry")[15]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ActualOwnerOverflowRetainsPrefixAndRestartsBothOwners(int kind)
    {
        // Z division, Wilder seed sum, and Wilder update sum respectively.
        decimal[] segment=kind switch
        {
            0=>[10m,11m,10m,0.0000000000000000000000000001m,20m],
            1=>[1m,decimal.MaxValue,1m,decimal.MaxValue],
            _=>Enumerable.Repeat(100m,14).Concat(new[]{101m,102m,decimal.MaxValue,1m,decimal.MaxValue}).ToArray()
        };
        var c=Context(Bars(segment));
        if(kind==0) Assert.Throws<OverflowException>(()=>CausalZigZag.Extract(c,new(5m,0m,0)));
        else
        {
            // Check the actual Wilder arithmetic independently, not an
            // approximation of the overflow bound.
            var owner=Rsi();
            var state=new CoreRsiIndicator.WilderState();
            for(int i=1;i<segment.Length-1;i++) owner.AdvanceWilder(ref state,segment[i]-segment[i-1]);
            Assert.Throws<OverflowException>(()=>owner.AdvanceWilder(ref state,segment[^1]-segment[^2]));
            Assert.NotEmpty(CausalZigZag.Extract(c,new(5m,0m,0)));
        }
        var pre=Lower();
        var all=Bars(pre.Append(-1m).Concat(segment).Concat(pre));
        int bad=pre.Length+segment.Length;
        var r=Run(all);
        var prefix=Run(all.Take(bad).ToArray());
        var suffix=Run(all.Skip(bad+1).ToArray());
        Assert.Equal(1m,r.GetSeries("Reentry")[15]);
        Assert.Equal(1m,r.GetSeries("Reentry")[bad+16]);
        foreach(var key in Series)
        {
            Assert.Equal(prefix.GetSeries(key),r.GetSeries(key).Take(bad));
            Assert.Null(r.GetSeries(key)[bad]);
            Assert.Equal(suffix.GetSeries(key),r.GetSeries(key).Skip(bad+1));
        }
        Prefixes(all,r);
        log.WriteLine($"actual owner overflow kind={kind}; offending index={bad}, prefix and suffix exact");
        Dump("P13_OVERFLOW_"+kind,all,r);
    }

    [Fact]
    public void ZeroAllocationKernelAndCancellationPoolReturn()
    {
        var bars=Bars(Witness());
        var ctx=Context(bars);
        var owner=Rsi();
        var scratch=new decimal?[bars.Length];
        var converges=new decimal?[bars.Length];
        var reentry=new decimal?[bars.Length];
        void Fill()=>OscillatorConfirmationMath.Fill(ctx,owner,scratch,converges,reentry,CancellationToken.None);
        Fill();
        Assert.Equal(owner.Calculate(bars).MainValues,scratch);
        Assert.Contains(1m,converges);
        for(int i=0;i<100;i++) Fill();
        long allocation=AllocationProbe.Minimum(()=>{for(int i=0;i<1000;i++)Fill();});
        Assert.Equal(0L,allocation);
        Assert.Contains(1m,converges);
        log.WriteLine($"Warm kernel {1000*bars.Length} bars/window; min allocated={allocation}B");
        var ind=Create();
        using var cancel=new CancellationTokenSource();
        using var observer=new CandlePoolObserver();
        observer.Start();
        var ex=Assert.ThrowsAny<OperationCanceledException>(()=>ind.CalculateAsync(new InterruptingList(bars,cancel,bars.Length+3),
            new CoreExecutionContext(null,cancel.Token)).GetAwaiter().GetResult());
        observer.Stop();
        Assert.Equal(cancel.Token,ex.CancellationToken);
        Assert.Equal(1,observer.Rents);
        Assert.Equal(1,observer.Returns);
        Assert.Equal(observer.RentId,observer.ReturnId);
        Assert.Contains(1m,ind.Calculate(bars).MainValues);
        log.WriteLine($"Cancellation rents={observer.Rents}; returns={observer.Returns}; same={observer.RentId==observer.ReturnId}");
    }

    private sealed class CandlePoolObserver : System.Diagnostics.Tracing.EventListener
    {
        private int _thread,_pool;
        public int Rents,Returns,RentId,ReturnId;
        public void Start(){_pool=System.Buffers.ArrayPool<CandleData>.Shared.GetHashCode();_thread=Environment.CurrentManagedThreadId;}
        public void Stop()=>_thread=0;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource source)
        {if(source.Name=="System.Buffers.ArrayPoolEventSource")EnableEvents(source,System.Diagnostics.Tracing.EventLevel.Verbose);}
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if(_thread==0||_thread!=Environment.CurrentManagedThreadId||e.Payload is not {Count:>=3} p||p[2] is not int pool||pool!=_pool||p[0] is not int id)return;
            if(e.EventName=="BufferRented"){Rents++;RentId=id;}
            if(e.EventName=="BufferReturned"){Returns++;ReturnId=id;}
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars,CancellationTokenSource cancel,int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count=>bars.Length;
        public CoreCandleData this[int i]{get{if(++_reads==stop)cancel.Cancel();return bars[i];}}
        public IEnumerator<CoreCandleData> GetEnumerator()=>((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }

    [Fact]
    public void PublicRegistrationUnitsFullHistoryAndSettings()
    {
        const IndicatorType type=IndicatorType.OscillatorConfirmation;
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        var setting=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==type));
        Assert.False(setting.IsOverlay);
        Assert.IsType<CoreOscillatorConfirmationParameter>(setting.ParameterObject);
        Assert.True(IndicatorTimeframePolicy.SupportsIndicatorTimeframe(type,setting.ParameterObject));
        var options=new JsonSerializerOptions{TypeInfoResolver=WorkspacePolymorphicResolver.CreateResolver()};
        var restored=JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(setting,options),options)!;
        Assert.IsType<CoreOscillatorConfirmationParameter>(restored.ParameterObject);
        Assert.Equal(type,restored.TypeEnum);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        // The unit API publishes display series, not the Main helper alias.
        Assert.Equal(2,units.Count);
        Assert.DoesNotContain("Main",units.Keys);
        Assert.Equal("boolean",units["Converges"]);
        Assert.Equal("signal",units["Reentry"]);
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Main"));
        foreach(var key in new[]{"Converges","Reentry"})
        {
            Assert.False(IndicatorChartSuppression.IsSuppressed(type,key));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,key));
        }
        var side=new ScreenerIndicatorEntry{LeftHand=new ScreenerIndicatorSideConfig{IndicatorType=type}};
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(side));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(side));
    }
}
