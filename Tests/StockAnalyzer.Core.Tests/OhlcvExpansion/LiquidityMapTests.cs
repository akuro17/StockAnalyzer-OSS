using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Smc;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class LiquidityMapTests(ITestOutputHelper log)
{
    private static readonly string[] Keys = ["BuyLevel","SellLevel","EqualHigh","EqualLow","Illiquidity"];
    private static CoreCandleData B(int i, decimal close = 100m, decimal? high = null, decimal? low = null, long volume = 5) =>
        new(new DateTime(1900, 1, 1).AddMinutes(i), close, high ?? close, low ?? close, close, volume);
    private static CandleData Raw(CoreCandleData b) => new(b.Timestamp,b.Open,b.High,b.Low,b.Close,b.Volume);
    private static CoreLiquidityMapIndicator Create() => new();
    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main" }.Concat(Keys), r.SeriesNamesList);
        Assert.Same(r.MainValues,r.GetSeries("BuyLevel"));
        return r;
    }

    [Fact]
    public void IlliquidityUsesTradedValueAndKeepsLegacyAmihudSeparate()
    {
        var bars = new[] { B(0,8), B(1,10), B(2,10,volume:0), B(3,16), B(4,20), B(5,20) };
        var r = Run(bars);
        Assert.Equal(new decimal?[] {null,.005m,null,.0075m,.0025m,0m}, r.GetSeries("Illiquidity"));
        Assert.All(r.GetSeries("EqualLow"), v=>Assert.Equal(0m,v));
        var legacy = IndicatorFactory.CreateStatic(IndicatorType.AmihudIlliquidity,new CoreSmaParameter { Period=1 }).Calculate(bars);
        Assert.True(legacy.IsSuccessful); Assert.Equal(.05m,legacy.MainValues[1]);
        var adjusted = Run([B(0,4,volume:10),B(1,5,volume:10)]);
        Assert.Equal(r.GetSeries("Illiquidity")[1],adjusted.GetSeries("Illiquidity")[1]);
        log.WriteLine("8→10, V=5: r=0.25, turnover=50, I=" + r.GetSeries("Illiquidity")[1] + "; legacy=" + legacy.MainValues[1]);
    }

    [Fact]
    public void CataloguePlacementHistoryAndFailures()
    {
        const IndicatorType type = IndicatorType.LiquidityMap;
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        var condition = new ScreenerIndicatorEntry { LeftHand = new ScreenerIndicatorSideConfig { IndicatorType = type } };
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        var ind = Create();
        Assert.False(IndicatorFactory.IsRegisteredStatic(type));
        Assert.DoesNotContain(DefaultCoreIndicatorSettings.GetDefault(), s => s.TypeEnum == type);
        var settings = ind.GetDefaultSettings();
        Assert.IsType<CoreLiquidityMapParameter>(settings.ParameterObject); Assert.True(settings.IsOverlay);
        Assert.Equal(Keys[..2],Keys.Where(k => !IndicatorChartSuppression.IsSuppressed(type,k)));
        Assert.Equal(Keys,Keys.Where(k => !IndicatorChartSuppression.IsDataWindowSuppressed(type,k)));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Main")); Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        Assert.False(ind.CalculateSeries(new decimal?[] {1,2}).IsSuccessful);
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        foreach(var bad in new[] { B(0), B(-1), null })
        {
            var r = ind.Calculate(new[] { B(0),bad! }); Assert.False(r.IsSuccessful); Assert.Contains("index 1",r.ErrorMessage);
        }
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
    }

    private static void SameBits(decimal a,decimal b) => Assert.Equal(decimal.GetBits(a),decimal.GetBits(b));
    private static void SameValues(IEnumerable<decimal?> a,IEnumerable<decimal?> b)
    {
        var expected=a.ToArray();var actual=b.ToArray();Assert.Equal(expected.Length,actual.Length);
        for(int i=0;i<expected.Length;i++)
        {
            Assert.Equal(expected[i].HasValue,actual[i].HasValue);
            if(expected[i] is decimal e) SameBits(e,actual[i]!.Value);
        }
    }

    [Theory]
    [InlineData(1000000,70000)]
    [InlineData(800000,87500)]
    public void ShrinkingHighCapCrossesOnlyAtEvaluationPrefix(int high,int boundary)
    {
        var bars = Enumerable.Range(0,boundary+2).Select(i=>Raw(B(i,high-1,i==0?high:high-0.5m,high-2))).ToArray();
        var ctx = new PatternSeriesContext(bars,14,3);
        for(int t=0;t<bars.Length;t++)
        {
            ctx.AppendValidBar();
            if(t < boundary-2) continue;
            var old=new PatternSeriesContext(bars,t+1);
            bool cached=ctx.TryGetContextStats(t-4,14,out decimal body,out decimal atr);
            Assert.Equal(t < boundary,cached);
            Assert.Equal(cached,old.TryGetContextStats(t-4,14,out decimal ob,out decimal oa));
            SameBits(ob,body); SameBits(oa,atr);
            Assert.True(PatternMath.TryAtrCtx(ctx,t-4,14,out atr,out body));
            Assert.True(PatternMath.TryAtrCtx(old,t-4,14,out oa,out ob));
            SameBits(ob,body); SameBits(oa,atr);
            log.WriteLine($"length={t+1} maxHigh={high} cached={cached} ATR={atr} bits={string.Join(",",decimal.GetBits(atr))}");
        }
    }

    [Fact]
    public void PrefixAndDirectChoicesIncludeTheCurrentBarBeforeHistoricalReadsAndReset()
    {
        const int n=14,right=5;
        var bars=Enumerable.Range(0,140).Select(i=>Raw(B(i,100,i==0?101.25m:i is 42 or 102?101.0000000000000000000m:101,100))).ToArray();
        var ctx=new PatternSeriesContext(bars,n,right);
        int start=0,matched=0;
        for(int t=0;t<bars.Length;t++)
        {
            if(t==65){start=t;ctx.ResetValidSegment(start);}
            ctx.AppendValidBar();
            var old=new PatternSeriesContext(bars[start..(t+1)],t-start+1);
            foreach(int lag in new[]{1,2,right+1})
            {
                int end=t-start-lag;
                bool want=PatternMath.TryAtrCtx(old,end,n,out decimal oldAtr,out decimal oldBody);
                Assert.Equal(want,PatternMath.TryAtrCtx(ctx,end,n,out decimal atr,out decimal body));
                SameBits(oldAtr,atr);SameBits(oldBody,body);
                if(!want)continue;
                bool cached=old.TryGetContextStats(end,n,out oldBody,out oldAtr);
                Assert.Equal(t<42 || t>=65 && t<102,cached);
                Assert.Equal(cached,ctx.TryGetContextStats(end,n,out body,out atr));SameBits(oldBody,body);SameBits(oldAtr,atr);matched++;
            }
        }
        Assert.True(matched>250); log.WriteLine($"old/current cache choice, 4 decimal bits, lags 1/2/6: {matched} matches");
    }

    [Theory]
    [InlineData(1009, true)]
    [InlineData(1010, true)]
    [InlineData(1011, false)]
    public void ActualAtrEpsilonIncludesEqualityAndTracksRealTouch(int tenth,bool expected)
    {
        decimal price=tenth/10m;
        var source=Enumerable.Range(0,30).Select(i=>Raw(B(i,100,101m,100))).ToArray();
        var ctx=new PatternSeriesContext(source,14,3);
        for(int i=0;i<24;i++)ctx.AppendValidBar();
        Assert.True(PatternMath.TryAtrCtx(ctx,22,14,out decimal eps,out _));Assert.Equal(1m,eps);
        var pools=new SmcAnalysisEngine.SmcLiquidityPoolRecord[4];int count=0,id=1;bool inducement=false;
        bool Add(decimal x,int pivot,int t) => SmcAnalysisEngine.ClusterAndInsertPool(ctx,pools,ref count,4,ref id,
            SmcDirection.Bearish,x,pivot,t,14,1,0,1,60,500,0,-1,-1,ref inducement);
        Assert.False(Add(100m,16,20)); Assert.Equal(expected,Add(price,20,23));
        Assert.Equal(expected?2:1,pools[0].TouchCount);Assert.Equal(expected?1:2,count);
        log.WriteLine($"price={price} base=100 eps={eps} touch={pools[0].TouchCount} newCount={count}");
    }

    private static CoreCandleData[] Waves(int n) => Enumerable.Range(0,n).Select(i=>
    {
        decimal c=100+decimal.Abs(i%24-12)*2+(i/48)%2;
        return B(i,c,c+2m,c-2m,50);
    }).ToArray();

    [Fact]
    public void PrefixStableAllFiveOutputsAndBadBarsRestartFromNextValidBar()
    {
        var ordinary=Waves(140);
        var baseLine=Run(ordinary);
        Assert.Contains(baseLine.GetSeries("BuyLevel"),x=>x.HasValue);
        Assert.Contains(baseLine.GetSeries("SellLevel"),x=>x.HasValue);
        foreach(var changed in new[] {B(65,0), B(65,volume:-1), B(65,decimal.MaxValue,volume:2)})
        {
            var bars=(CoreCandleData[])ordinary.Clone();bars[65]=changed;
            var whole=Run(bars);var suffix=Run(bars[66..]);
            foreach(string key in Keys)
            {
                Assert.Null(whole.GetSeries(key)[65]);SameValues(baseLine.GetSeries(key).Take(65),whole.GetSeries(key).Take(65));
                SameValues(suffix.GetSeries(key),whole.GetSeries(key).Skip(66));
            }
            for(int n=1;n<=bars.Length;n++)
            {
                var pref=Run(bars[..n]);
                foreach(string key in Keys)SameValues(whole.GetSeries(key).Take(n),pref.GetSeries(key));
            }
        }
        var extreme=Run([B(0,1e-28m),B(1,decimal.MaxValue,volume:1),B(2,3)]);
        foreach(string key in Keys)Assert.Null(extreme.GetSeries(key)[1]);
        Assert.Null(extreme.GetSeries("Illiquidity")[2]);Assert.Equal(0m,extreme.GetSeries("EqualLow")[2]);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void ObserverAllocatesNothingThroughPivotsAndMatchedEvents(bool scale19,bool withBreaks)
    {
        var source=Waves(600).Select(Raw).ToArray();
        if(withBreaks)
        {
            foreach(var (i,shift) in new[]{(420,-10m),(460,50m),(461,50m),(480,-30m)})
            {
                var b=source[i];
                source[i]=new CandleData(b.Timestamp,b.Open+shift,b.High+shift,b.Low+shift,b.Close+shift,b.Volume);
            }
        }
        if(scale19)
        {
            var b=source[257];
            source[257]=new CandleData(b.Timestamp,b.Open,b.High+0.0000000000000000000m,b.Low,b.Close,b.Volume);
            Assert.Equal(19,source[257].High.Scale);
        }
        var p=new CoreSmcLiquiditySweepParameter();
        var ctx=new PatternSeriesContext(source,Math.Max(p.AtrPeriod,PatternSpecConstants.AtrPeriod),p.RightBars);
        using var ob=new SmcAnalysisEngine.LiquidityObserver(ctx,p,source.Length);
        var output=Enumerable.Range(0,5).Select(_=>new decimal?[source.Length]).ToArray();
        void Loop() => LiquidityMapMath.Run(source,source.Length,ctx,ob,output[0],output[1],output[2],output[3],output[4],default);
        for(int i=0;i<32;i++)Loop();
        Assert.Contains(output[2].Concat(output[3]), v=>v==1);
        long bytes=AllocationProbe.Minimum(Loop);
        Assert.Equal(0,bytes);
        if(withBreaks)
        {
            var structure=StructureShiftEngine.Analyze(new PatternSeriesContext(source,source.Length),new CoreStructureShiftParameter());
            Assert.Contains(structure.Events,e=>e.Bar==420 && e.Kind==StructureShiftKind.Bos && e.Direction==-1);
            Assert.Contains(structure.Events,e=>e.Bar==460 && e.Kind==StructureShiftKind.Choch && e.Direction==1);
            Assert.NotNull(output[0][459]);Assert.Null(output[0][460]);
            // Inspect the owner's existing scratch after each transition, outside the allocation measurement.
            const System.Reflection.BindingFlags fields=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            var owner=typeof(SmcAnalysisEngine.LiquidityObserver);
            var pool=(SmcAnalysisEngine.SmcLiquidityPoolRecord[])owner.GetField("_buys",fields)!.GetValue(ob)!;
            var count=owner.GetField("_buyCount",fields)!;
            ctx.ResetValidSegment(0);ob.Reset();int[] pending=[];
            for(int i=0;i<=461;i++)
            {
                ctx.AppendValidBar();ob.Advance(i);
                if(i==460)pending=pool.Take((int)count.GetValue(ob)!).Where(p=>p.Status==SmcLiquidityStatus.PendingSweep).Select(p=>p.PoolId).ToArray();
            }
            Assert.NotEmpty(pending);
            Assert.Contains(pool.Take((int)count.GetValue(ob)!),x=>pending.Contains(x.PoolId) && x.Status==SmcLiquidityStatus.Consumed);
            log.WriteLine($"BOS=420/-1 CHoCH=460/+1; buy loss=460 pending IDs={string.Join(",",pending)}; matching ID consumed=461");
        }
        log.WriteLine($"warmed steps={source.Length} matches={output[2].Concat(output[3]).Count(v=>v==1)} allocation={bytes}");
    }
    [Fact]
    public void TwoSidedPivotsTouchFlagsAndStrictEligiblePrices()
    {
        var bars=Enumerable.Range(0,87).Select(i => i>=20 && (i-20)%12==0 ? B(i,100,104,96) : B(i,100,101,99)).ToArray();
        bars[84]=B(84,105,106,99); // strict breach of the 104 buy level: now pending, not active.
        bars[85]=B(85,104,105,99); // recovers at equality, still no eligible buy.
        var result=Run(bars);
        for(int i=0;i<bars.Length;i++)
        {
            decimal? buy=i is >=23 and <84 ? 104m : null;
            decimal? sell=i>=23 ? 96m : null;
            int flag=i>=35 && i<=83 && (i-35)%12==0 ? 1 : 0;
            Assert.Equal(buy,result.GetSeries("BuyLevel")[i]); Assert.Equal(sell,result.GetSeries("SellLevel")[i]);
            Assert.Equal(flag,result.GetSeries("EqualHigh")[i]); Assert.Equal(flag,result.GetSeries("EqualLow")[i]);
        }
        log.WriteLine("outside H104/L96 t20→both at t23, repeated touches both at 35/47/59/71/83, t84/85 no active buy");
    }

    [Theory]
    [InlineData(135,false,1)]
    [InlineData(125,false,0)]
    [InlineData(95,false,1)]
    [InlineData(135,true,1)]
    [InlineData(125,true,0)]
    [InlineData(95,true,1)]
    public void StreamingStructureOrderAndOutsideBarCardinality(int close,bool mirror,int emitted)
    {
        (int T,decimal C)[] anchors=[(0,100),(20,100),(30,120),(40,108),(50,130),(60,118),(66,129),(67,129)];
        decimal Anchor(int i)
        {
            for(int k=1;k<anchors.Length;k++)
                if(i<=anchors[k].T){var (a,x)=anchors[k-1];var (b,y)=anchors[k];return x+(y-x)*(i-a)/(b-a);}
            throw new ArgumentOutOfRangeException(nameof(i));
        }
        var bars=Enumerable.Range(0,68).Select(i=>
        {
            decimal c=i==67?close:Anchor(i),o=i==0?c:Anchor(i-1);
            decimal h=i==67?145:Math.Max(o,c)+.3m,l=i==67?90:Math.Min(o,c)-.3m;
            return Raw(mirror?B(i,200-c,200-l,200-h) with {Open=200-o}:B(i,c,h,l) with {Open=o});
        }).ToArray();
        var par=new CoreStructureShiftParameter();
        var reference=StructureShiftEngine.Analyze(new PatternSeriesContext(bars,bars.Length),par);
        var ctx=new PatternSeriesContext(bars,14,3);var cursor=new StructureShiftEngine.Cursor(ctx,par,bars.Length);
        for(int i=0;i<bars.Length;i++)
        {
            ctx.AppendValidBar();var e=cursor.Advance(i);
            var expected=reference.Events.Where(x=>x.Bar==i).ToArray();
            Assert.True(expected.Length<=1);
            Assert.Equal(expected.Length,e.HasValue?1:0);
            if(e.HasValue)Assert.Equal(expected[0],e.Value);
            Assert.Equal(reference.TrendState[i],cursor.Trend);Assert.Equal(reference.ProtectedSwingBar[i],cursor.ProtectedSwingBar);
        }
        Assert.Equal(emitted,reference.Events.Count(e=>e.Bar==67));
        log.WriteLine($"outside bar67: mirror={mirror}, close={bars[67].Close}, emitted={emitted}");
    }

    [Fact]
    public void NecessaryEvaluationOverflowInsideZigzagAndClusteringIsNotCacheRejection()
    {
        // Zero volume skips turnover. On the second bar the positive upswing divided by 1e-28 overflows in Z.Advance.
        var zr=Run([B(0,1e-28m,volume:0),B(1,decimal.MaxValue,volume:0),B(2,4,volume:1)]);
        foreach(var k in Keys)Assert.Null(zr.GetSeries(k)[1]);
        Assert.Equal(0m,zr.GetSeries("EqualHigh")[2]);Assert.Null(zr.GetSeries("Illiquidity")[2]);
        // A tiny-scale bar disables the optional prefix cache but has no required arithmetic overflow.
        var varied=Enumerable.Range(0,60).Select(i=>B(i,100,i==42?101.0000000000000000000m:101m,100)).ToArray();
        var good=Run(varied); Assert.Equal(0m,good.GetSeries("EqualHigh")[42]); Assert.Equal(0m,good.GetSeries("Illiquidity")[42]);
    }
    [Fact]
    public void ClusterAtrOverflowIsARealTransitionFailure()
    {
        const int firstFailure=18;
        var bars=Enumerable.Range(0,109).Select(i=>B(i,100,i is 15 or 17?decimal.MaxValue-10:i==21?decimal.MaxValue:101,99)).ToArray();
        var raw=bars.Select(Raw).ToArray();
        var p=new CoreSmcLiquiditySweepParameter();var ctx=new PatternSeriesContext(raw,14,p.RightBars);
        using var observer=new SmcAnalysisEngine.LiquidityObserver(ctx,p,bars.Length);
        for(int i=0;i<firstFailure;i++){ctx.AppendValidBar();observer.Advance(i);}
        ctx.AppendValidBar();
        Assert.False(ctx.TryGetContextStats(firstFailure-1,14,out _,out _));
        Assert.True(SmcPivotExtractor.TryExtractAt(ctx,firstFailure,p.LeftBars,p.RightBars,p.AtrPeriod,p.MinSwingProminenceAtrRatio,out var pivot));
        Assert.True(pivot.HasHigh);
        var failure=Assert.Throws<OverflowException>(()=>observer.Advance(firstFailure));
        Assert.Contains(nameof(SmcAnalysisEngine.ClusterAndInsertPool),failure.StackTrace);

        var full=Run(bars);var before=Run(bars[..firstFailure]);var after=Run(bars[(firstFailure+1)..]);
        Assert.Equal(new[]{firstFailure},Enumerable.Range(0,bars.Length).Where(i=>Keys.All(k=>full.GetSeries(k)[i] is null)));
        foreach(string key in Keys)
        {
            var v=full.GetSeries(key);
            SameValues(before.GetSeries(key),v.Take(firstFailure));
            Assert.Null(v[firstFailure]);
            SameValues(after.GetSeries(key),v.Skip(firstFailure+1));
        }
        Assert.Equal(0m,full.GetSeries("EqualHigh")[firstFailure+1]);
        Assert.Null(full.GetSeries("Illiquidity")[firstFailure+1]);
        log.WriteLine("First ClusterAndInsertPool ATR overflow t18; all 5 null only on t18. Old-origin 90 and new-origin 450 cells match in four decimal words.");
    }


    [Fact]
    public void InclusiveAgeAndIntervalAndOrderedTieUseLegacyClusterRules()
    {
        var rows=Waves(45).Select(Raw).ToArray();
        var ctx=new PatternSeriesContext(rows,rows.Length);
        SmcAnalysisEngine.SmcLiquidityPoolRecord Pool(int id,int at,decimal price) => new()
            {PoolId=id,Type=SmcLiquidityType.SingleHigh,Status=SmcLiquidityStatus.Active,Price=price,LastPivotIndex=10,ConfirmedAtIndex=at,TouchCount=1};
        bool Add(SmcAnalysisEngine.SmcLiquidityPoolRecord[] a,int length,int ix,int t)
        {
            int id=10;bool tagged=false;
            return SmcAnalysisEngine.ClusterAndInsertPool(ctx,a,ref length,a.Length,ref id,SmcDirection.Bearish,
                100,ix,t,14,0,1,2,6,9,0,-1,-1,ref tagged);
        }
        foreach(int d in new[]{1,2,6,7})
        {
            var a=new[]{Pool(1,10,100),default};
            Assert.Equal(d is 2 or 6,Add(a,1,10+d,10+d+3));
        }
        foreach(int d in new[]{9,10})
        {
            var a=new[]{Pool(1,10,100),default};
            Assert.Equal(d==9,Add(a,1,16,10+d));
        }
        var ties=new[]{Pool(1,14,99),Pool(2,15,101),Pool(3,15,99),default};
        Assert.True(Add(ties,3,16,19));
        Assert.Equal(new[]{1,1,2},ties.Take(3).Select(x=>x.TouchCount));
        log.WriteLine("interval [2,6] inclusive; age <= 9; equal distance -> latest confirmation, then largest ID");
    }

    [Fact]
    public void ReadOnlyObservationExcludesIneligiblePoolsAfterSameBarTouchAndConsumption()
    {
        var rows=Waves(50).Select(Raw).ToArray();
        var ctx=new PatternSeriesContext(rows,rows.Length);
        var a=new SmcAnalysisEngine.SmcLiquidityPoolRecord[10];
        int n=0,id=1;bool tagged=false;
        bool Add(int ix,int t) => SmcAnalysisEngine.ClusterAndInsertPool(ctx,a,ref n,a.Length,ref id,SmcDirection.Bearish,100,
            ix,t,14,0,0,1,60,500,0,-1,-1,ref tagged);
        Assert.False(Add(14,17));bool equalHigh=Add(24,27);
        var bar=Raw(B(27,100,101,99));
        SmcAnalysisEngine.EvaluatePoolsAtBar(a,n,in bar,27,false,500,2,true,true,true,1,1,null,out bool swept);
        Assert.True(equalHigh);Assert.True(swept);Assert.Equal(SmcLiquidityStatus.Swept,a[0].Status);
        var nearest=typeof(SmcAnalysisEngine.LiquidityObserver).GetMethod("Nearest",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
        decimal? Observe(bool buy,decimal close) => (decimal?)nearest.Invoke(null,[a,n,close,buy]);
        Assert.Null(Observe(true,99)); // a touch occurred, but the very same bar removed eligibility.
        foreach(var s in new[]{SmcLiquidityStatus.Active,SmcLiquidityStatus.PendingSweep,SmcLiquidityStatus.Consumed,SmcLiquidityStatus.Swept,SmcLiquidityStatus.Expired})
        {
            a[0].Status=s;a[0].Type=SmcLiquidityType.SingleHigh;a[0].Price=101;
            Assert.Equal(s==SmcLiquidityStatus.Active?101m:(decimal?)null,Observe(true,100));Assert.Null(Observe(true,101));
            a[0].Type=SmcLiquidityType.EqualLows;a[0].Price=99;
            Assert.Equal(s==SmcLiquidityStatus.Active?99m:(decimal?)null,Observe(false,100));Assert.Null(Observe(false,99));
            a[0].Type=SmcLiquidityType.Inducement;
            Assert.Null(Observe(true,98));Assert.Null(Observe(false,100));
        }
        log.WriteLine("owner phases: touch=true then swept=true, final BuyLevel=null. Inactive statuses, inducement and equal close excluded.");
    }

    [Fact]
    public void ActualArithmeticResetReopensCausalCacheAtTheNextValidOrigin()
    {
        var bars=Waves(96).Select(Raw).ToArray();
        var b=bars[18];
        bars[18]=new CandleData(b.Timestamp,b.Open,b.High+0.0000000000000000000m,b.Low,b.Close,b.Volume);
        bars[33]=Raw(B(33,decimal.MaxValue,volume:2));
        var p=new CoreSmcLiquiditySweepParameter();
        var ctx=new PatternSeriesContext(bars,Math.Max(p.AtrPeriod,PatternSpecConstants.AtrPeriod),p.RightBars);
        using var ob=new SmcAnalysisEngine.LiquidityObserver(ctx,p,bars.Length);
        var d=Enumerable.Range(0,5).Select(_=>new decimal?[bars.Length]).ToArray();int matched=0;
        foreach(int len in Enumerable.Range(34,63))
        {
            LiquidityMapMath.Run(bars,len,ctx,ob,d[0],d[1],d[2],d[3],d[4],default);
            Assert.All(d,a=>Assert.Null(a[33]));Assert.Equal(len-34,ctx.Count);
            var reference=new PatternSeriesContext(bars[34..len],len-34);
            foreach(var lag in new[]{1,2,p.RightBars+1})
            {
                int end=ctx.Count-1-lag;
                bool ready=PatternMath.TryAtrCtx(reference,end,14,out var wantAtr,out var wantBody);
                Assert.Equal(ready,PatternMath.TryAtrCtx(ctx,end,14,out var gotAtr,out var gotBody));
                SameBits(wantAtr,gotAtr);SameBits(wantBody,gotBody);
                if(!ready)continue; // same public guard as PatternMath: raw prefix lookup requires a full window.
                bool cached=reference.TryGetContextStats(end,14,out var eb,out var ea);
                Assert.Equal(cached,ctx.TryGetContextStats(end,14,out var ab,out var aa));
                SameBits(eb,ab);SameBits(ea,aa);
                if(cached)matched++;
            }
        }
        Assert.True(matched>100);log.WriteLine($"true arithmetic overflow at 33 -> origin 34; {matched} post-reset ATR/body pairs, four words identical");
    }

    [Fact]
    public void PoolLeasesReturnedOnCancellationAndNonArithmeticFailure()
    {
        foreach(bool cancel in new[] {false,true})
        {
            using var cts=new CancellationTokenSource();
            var bars=Waves(60).Select(Raw).ToArray();
            var source=new InterruptingSource(bars,()=>{if(cancel)cts.Cancel();else throw new InvalidOperationException("probe");});
            var d=Enumerable.Range(0,5).Select(_=>new decimal?[bars.Length]).ToArray();
            using var observer=new PoolEvents();observer.Start();
            void RunFill() => LiquidityMapMath.Fill(source,bars.Length,d[0],d[1],d[2],d[3],d[4],cts.Token);
            if(cancel)Assert.ThrowsAny<OperationCanceledException>(RunFill);else Assert.Throws<InvalidOperationException>(RunFill);
            observer.Stop();Assert.Equal(2,observer.RentIds.Count);
            Assert.Equal(observer.RentIds.OrderBy(x=>x),observer.ReturnIds.OrderBy(x=>x));
            log.WriteLine($"cancel={cancel} rented={string.Join(",",observer.RentIds)} returned={string.Join(",",observer.ReturnIds)}");
        }
    }
    private sealed class InterruptingSource(CandleData[] bars,Action interrupt):IReadOnlyList<CandleData>
    {
        public int Count=>bars.Length;
        public CandleData this[int index] {get{if(index==8)interrupt();return bars[index];}}
        public IEnumerator<CandleData> GetEnumerator()=>((IEnumerable<CandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }
    private sealed class PoolEvents:System.Diagnostics.Tracing.EventListener
    {
        private int _thread,_pool;
        internal readonly List<int> RentIds=[],ReturnIds=[];
        internal void Start(){_pool=System.Buffers.ArrayPool<SmcAnalysisEngine.SmcLiquidityPoolRecord>.Shared.GetHashCode();_thread=Environment.CurrentManagedThreadId;}
        internal void Stop()=>_thread=0;
        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource s)
        {if(s.Name=="System.Buffers.ArrayPoolEventSource")EnableEvents(s,System.Diagnostics.Tracing.EventLevel.Verbose);}
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if(_thread==0||_thread!=Environment.CurrentManagedThreadId||e.Payload is not {Count:>=3} p||p[2] is not int pool||pool!=_pool||p[0] is not int id)return;
            if(e.EventName=="BufferRented")RentIds.Add(id);else if(e.EventName=="BufferReturned")ReturnIds.Add(id);
        }
    }
}
