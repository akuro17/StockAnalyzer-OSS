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
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class GapRecoveryTests(ITestOutputHelper log)
{
    private static CoreCandleData Bar(int i, decimal open, decimal close, decimal? low = null, decimal? high = null, long volume = 0)
        => new(new DateTime(2021,1,1).AddDays(i), open, high ?? Math.Max(open,close), low ?? Math.Min(open,close), close, volume);

    internal static IReadOnlyList<CoreCandleData> Proven(IReadOnlyList<CoreCandleData> history) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(history, history, TimeFrame.D1);

    private static ICoreIndicator Create() => Assert.IsType<CoreGapRecoveryIndicator>(IndicatorFactory.CreateStatic(IndicatorType.GapRecovery));

    [Fact]
    public void SameDayAndTwoSimultaneousFillsHaveCausalMaturity()
    {
        var bars = Enumerable.Range(0, 47).Select(i => Bar(i, 110,110)).ToArray();
        bars[0] = Bar(0,100,100);
        bars[1] = Bar(1,105,105,100);
        bars[2] = Bar(2,110,110);
        bars[3] = Bar(3,115,110);
        bars[4] = Bar(4,110,110,105);
        var r = Create().Calculate(Proven(bars));
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[]{"Main","FilledCount","NewestFillAge","ActiveCount","MaturedHit","Probability"},r.SeriesNamesList);
        Assert.Same(r.MainValues,r.GetSeries("FilledCount"));
        Assert.Equal(0m,r.MainValues[0]);
        Assert.Equal(1m,r.MainValues[1]); Assert.Equal(0m,r.GetSeries("NewestFillAge")[1]);
        Assert.Equal(1m,r.GetSeries("ActiveCount")[2]);
        // The gap at 3 fills on its own bar since Low=110 equals the previous Close.
        Assert.Equal(1m,r.MainValues[3]); Assert.Equal(1m,r.MainValues[4]);
        Assert.Null(r.GetSeries("Probability")[20]);
        Assert.Equal(1m,r.GetSeries("MaturedHit")[21]); Assert.Equal(1m,r.GetSeries("Probability")[21]);
        Assert.Equal(1m,r.GetSeries("MaturedHit")[22]);
        foreach(var name in r.SeriesNamesList) log.WriteLine(name+"="+string.Join(",",r.GetSeries(name).Select(v=>v?.ToString()??"null")));
    }

    [Theory]
    [InlineData(20,true)]
    [InlineData(21,false)]
    public void InclusiveAgeAndFullHistorySlice(int age, bool hit)
    {
        var bars = Enumerable.Range(0, 45).Select(i => Bar(i,105,105)).ToArray();
        bars[0] = Bar(0,100,100);
        bars[1+age] = Bar(1+age,105,105,100);
        var ind = Create(); var r = ind.Calculate(Proven(bars));
        Assert.Equal(hit ? 1m : 0m, r.GetSeries("MaturedHit")[21]);
        Assert.Equal(hit ? 1m : 0m, r.GetSeries("Probability")[^1]);
        Assert.Equal(hit ? 1m : 0m,r.MainValues[age+1]);
        Assert.Equal(hit ? age : (decimal?)null, r.GetSeries("NewestFillAge")[age+1]);
        var window = bars.Skip(25).ToArray();
        var sliced = ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(window,bars,TimeFrame.D1));
        foreach (var key in r.SeriesNamesList) Assert.Equal(r.GetSeries(key).Skip(25),sliced.GetSeries(key));
        Assert.Null(ind.Calculate(Proven(window)).GetSeries("Probability")[^1]);
        for (int i=1;i<=bars.Length;i++)
        {
            var prefix=ind.Calculate(Proven(bars[..i]));
            foreach(var key in r.SeriesNamesList) Assert.Equal(r.GetSeries(key).Take(i),prefix.GetSeries(key));
        }
        log.WriteLine($"age={age} hit={r.GetSeries("MaturedHit")[21]}, probability={r.GetSeries("Probability")[^1]}");
    }

    [Fact]
    public void OverlappingGapsAndResetBoundaries()
    {
        var bars = Enumerable.Range(0,50).Select(i=>Bar(i,120,120)).ToArray();
        bars[0]=Bar(0,100,100);
        bars[1]=Bar(1,110,110);
        bars[2]=Bar(2,120,120);
        bars[3]=Bar(3,120,120,100);
        bars[25]=Bar(25,-1,-1);
        var r=Create().Calculate(Proven(bars));
        Assert.Equal(2m,r.MainValues[3]); Assert.Equal(1m,r.GetSeries("NewestFillAge")[3]); Assert.Equal(0m,r.GetSeries("ActiveCount")[3]);
        Assert.Equal(1m,r.GetSeries("Probability")[22]);
        foreach(var name in r.SeriesNamesList) Assert.Null(r.GetSeries(name)[25]);
        Assert.Null(r.GetSeries("Probability")[^1]); Assert.Equal(0m,r.MainValues[26]);
        var extreme=new[]{Bar(0,decimal.MaxValue,decimal.MaxValue),Bar(1,decimal.MaxValue,decimal.MaxValue)};
        Assert.Equal(new decimal?[]{0,0}, Create().Calculate(Proven(extreme)).MainValues);
    }

    [Fact]
    public void MixedMaturedHitsUseCumulativeMaturedDenominator()
    {
        var bars = Enumerable.Range(0,32).Select(i=>Bar(i,110,110)).ToArray();
        bars[0]=Bar(0,100,100);
        bars[2]=Bar(2,120,110,110,120);
        bars[4]=Bar(4,120,110,110,120);
        var r=Create().Calculate(Proven(bars));
        var matured=r.GetSeries("MaturedHit");
        var probability=r.GetSeries("Probability");
        Assert.Null(probability[20]);
        Assert.Equal(0m,matured[21]); Assert.Equal(0m,probability[21]);
        Assert.Equal(1m,matured[22]); Assert.Equal(0.5m,probability[22]);
        Assert.Null(matured[23]); Assert.Equal(0.5m,probability[23]);
        Assert.Equal(1m,matured[24]); Assert.Equal(2m/3m,probability[24]);
        log.WriteLine("Mixed MaturedHit="+string.Join(",",matured.Select(v=>v?.ToString()??"null")));
        log.WriteLine("Mixed Probability="+string.Join(",",probability.Select(v=>v?.ToString()??"null")));
    }

    [Fact]
    public void UnprovenRepeatedInputInvalidCandleAndCancellation()
    {
        var bars=new[]{Bar(0,100,100),Bar(1,101,101,100)};
        var indicator=Create();
        Assert.True(indicator.Calculate(Proven(bars)).IsSuccessful);
        Assert.False(indicator.Calculate(bars).IsSuccessful); Assert.Empty(indicator.Values);
        Assert.False(indicator.Calculate(null!).IsSuccessful); Assert.Empty(indicator.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        Assert.False(indicator.Calculate(Proven(new[]{bars[0],bars[0]})).IsSuccessful);
        Assert.False(indicator.Calculate(Proven(new[]{bars[1],bars[0]})).IsSuccessful);
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        var core=bars.Select(b=>new CandleData(b.Timestamp,b.Open,b.High,b.Low,b.Close,b.Volume)).ToArray();
        var ring=new GapRecoveryMath.Gap[21]; var a=new decimal?[2];var b=new decimal?[2];var c=new decimal?[2];var d=new decimal?[2];var e=new decimal?[2];
        void Fill(CancellationToken token)=>GapRecoveryMath.Fill(core,core.Length,0,ring,a,b,c,d,e,token);
        Assert.Throws<OperationCanceledException>(()=>Fill(cancel.Token));
        long bytes=AllocationProbe.Minimum(()=>{for(int i=0;i<1000;i++)Fill(default);});
        Assert.Equal(0L,bytes); log.WriteLine("GapRecovery allocation bytes="+bytes);
    }
}
