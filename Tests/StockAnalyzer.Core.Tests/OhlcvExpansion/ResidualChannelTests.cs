using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public class ResidualChannelTests(ITestOutputHelper log)
{
    private const int N = CoreResidualChannelParameter.Window;
    private static CoreCandleData Bar(int i, decimal v) =>
        new(new DateTime(2024, 1, 1).AddDays(i), v, v, v, v, 1);

    private static ICoreIndicator Subject() => Assert.IsType<CoreResidualChannelIndicator>(
        IndicatorFactory.CreateStatic(IndicatorType.ResidualChannel, new CoreResidualChannelParameter()));

    [Theory]
    [InlineData("rise")]
    [InlineData("fall")]
    [InlineData("flat")]
    [InlineData("low")]
    [InlineData("typical")]
    [InlineData("high")]
    [InlineData("small")]
    [InlineData("large")]
    public void OwnersAgreeExactlyOnAllWindows(string name)
    {
        var bars = Enumerable.Range(0, 49).Select(i =>
        {
            int q = (7*i*i+3*i+5)%13;
            return Bar(i, name switch {
                "rise" => 1+i, "fall" => 80-i, "flat" => 1m, "low" => 1m+q/100m,
                "typical" => 100m+q/10m, "high" => 50000m-q,
                "small" => 100m+0.000000001m*q, _ => 1000000000000000m+0.00000000001m*q });
        }).ToArray();
        var result = Subject().Calculate(bars);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        var linear = new CoreLinearRegressionIndicator { Period = N }.Calculate(bars);
        var f=result.GetSeries("Fit")!; var u=result.GetSeries("Upper")!; var l=result.GetSeries("Lower")!;
        Assert.Same(result.MainValues, f);
        for (int i=0; i<bars.Length;i++)
        {
            if(i < N-1) { Assert.Null(f[i]); Assert.Null(u[i]); Assert.Null(l[i]); Assert.Null(linear.MainValues[i]); continue; }
            var slice=bars[(i-N+1)..(i+1)];
            var old=new RegressionService().Calculate(slice);
            var drawing=RegressionTrendValues.Calculate(RegressionTrendValues.Fit(slice,slice[0].Timestamp,slice[^1].Timestamp),
                slice[^1].Timestamp,2m,false,"U","L",IndicatorColor.Gray);
            decimal center=old.GetValueAt(N-1), width=old.StdDev*2m;
            Assert.Equal(center, f[i]); Assert.Equal(center+width, u[i]); Assert.Equal(center-width,l[i]);
            Assert.Equal(linear.MainValues[i],f[i]);
            Assert.Equal(drawing[0].NumericValue, f[i]); Assert.Equal(drawing[1].NumericValue, u[i]); Assert.Equal(drawing[2].NumericValue,l[i]);
            log.WriteLine(FormattableString.Invariant($"ROW,{name},{i},{f[i]},{u[i]},{l[i]},{old.Slope},{old.Intercept},{old.StdDev}"));
        }
    }

    [Fact]
    public void PopulationResidualsAndZeroWidth()
    {
        foreach (decimal[] input in new decimal[][] { [1,2,3], [1,2,1] })
        {
            var bars=input.Select((c,i)=>new CandleData(Bar(i,c).Timestamp,c,c,c,c,1)).ToArray();
            decimal?[] f=new decimal?[3], u=new decimal?[3], l=new decimal?[3];
            ResidualChannelMath.Fill(bars,3,3,2m,f,u,l,default);
            var old=new RegressionService().Calculate(input.Select((c,i)=>Bar(i,c)));
            decimal fit=old.GetValueAt(2), width=2m*old.StdDev;
            Assert.Equal(fit,f[2]); Assert.Equal(fit+width,u[2]); Assert.Equal(fit-width,l[2]);
            Assert.Equal(input[2]==3m ? 1m : 0m,old.Slope);
            Assert.Equal(input[2]==3m ? 3m : 4m/3m,fit);
            double variance=input[2]==3m ? 0d : 2d/9d;
            Assert.InRange(Math.Abs((double)old.StdDev*(double)old.StdDev-variance),0d,1e-14);
            log.WriteLine(FormattableString.Invariant($"KERNEL,{string.Join("/",input)},{old.Slope},{old.Intercept},{f[2]},{u[2]},{l[2]},{old.StdDev},{variance:R}"));
        }
    }

    [Fact]
    public void BadBarsResetAllColumnsWithoutLosingPrefixOrUsingAShortSuffix()
    {
        var bars=Enumerable.Range(0,85).Select(i=>Bar(i,
            i==0 ? 1000000000000000m : i==41 ? decimal.MaxValue : i==63 ? 0m : 1m)).ToArray();
        var series=Subject().Calculate(bars);
        Assert.True(series.IsSuccessful,series.ErrorMessage);
        string[] keys=["Fit","Upper","Lower"];
        for(int i=0;i<bars.Length;i++)
        {
            bool valid=i is 39 or 40 or 61 or 62 or >=83;
            foreach(var key in keys) Assert.Equal(valid ? (decimal?)1m : null,series.GetSeries(key)![i]);
            var prefix=Subject().Calculate(bars[..(i+1)]);
            foreach(var key in keys) Assert.Equal(series.GetSeries(key)!.Take(i+1),prefix.GetSeries(key)!);
        }
        var suffix=Subject().Calculate(bars[1..21]);
        foreach(var key in keys){Assert.Null(series.GetSeries(key)![20]); Assert.Equal(1m,suffix.GetSeries(key)![19]);}
        log.WriteLine("G07 full[19,20]=null/null; suffix[19]=1/1/1; prior recovery=39,40; overflow=41; recovery=61,62; invalid=63; recovery=83,84");
        var condition=new ScreenerIndicatorEntry { LeftHand=new() { IndicatorType=IndicatorType.ResidualChannel,CategoryType=ScreenerItemCategoryType.Indicator },
          Operator=ComparisonOperator.GreaterThanOrEqual,TargetMode=RightHandTargetMode.NumericValue,RightNumericValue=1m,IsEnabled=true };
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.Equal(20,new CoreResidualChannelParameter().GetRequiredWarmupBars());
        Assert.Contains("1",Subject().Calculate([Bar(0,1),Bar(0,1)]).ErrorMessage);
        Assert.Contains("1",Subject().Calculate([Bar(0,1),null!]).ErrorMessage);
    }

    [Fact]
    public void WarmKernelDoesNotAllocateAndNeverReadsTheTail()
    {
        var bars=Enumerable.Range(0,65).Select(i=>new CandleData(DateTime.UnixEpoch.AddDays(i),i+1,i+1,i+1,i+1,1)).ToArray();
        decimal?[] f=new decimal?[65], u=new decimal?[65], l=new decimal?[65];
        f[^1]=u[^1]=l[^1]=-999;
        void Run() => ResidualChannelMath.Fill(bars,64,N,2m,f,u,l,default);
        for(int i=0;i<50;i++) Run();
        long delta=AllocationProbe.Minimum(()=> { for (int i=0;i<64;i++) Run(); });
        Assert.Equal(0L,delta); Assert.Equal(64m,f[63]); Assert.Equal(-999m,f[^1]);Assert.Equal(-999m,u[^1]);Assert.Equal(-999m,l[^1]);
        log.WriteLine($"ALLOC {delta} B, 64 repeated windows sets");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("empty")]
    [InlineData("null-bar")]
    [InlineData("nonascending")]
    [InlineData("cancelled")]
    [InlineData("mid-cancel")]
    [InlineData("series-null")]
    public void FailedOrEmptyRecalculationCannotExposeOldBands(string scenario)
    {
        var bars = Enumerable.Range(0, N + 2).Select(i => Bar(i, i + 1)).ToArray();
        var ind = (CoreResidualChannelIndicator)Subject();
        var previous = ind.Calculate(bars);
        Assert.True(previous.IsSuccessful, previous.ErrorMessage);
        Assert.Equal(N + 2, ind.Fit.Count);
        Assert.Equal(N + 2, ind.Upper.Count);
        Assert.Equal(N + 2, ind.Lower.Count);
        using var token = new CancellationTokenSource();
        switch (scenario)
        {
            case "null":
                Assert.False(ind.Calculate(null!).IsSuccessful);
                break;
            case "empty":
                ind.Calculate(Array.Empty<CoreCandleData>());
                break;
            case "null-bar":
                Assert.False(ind.Calculate([Bar(0, 1), null!]).IsSuccessful);
                break;
            case "nonascending":
                Assert.False(ind.Calculate([Bar(1, 1), Bar(0, 1)]).IsSuccessful);
                break;
            case "cancelled":
                token.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => ind.CalculateAsync(bars, new CoreExecutionContext(null, token.Token)).GetAwaiter().GetResult());
                break;
            case "mid-cancel":
                var interrupting = new InterruptingList(bars, token, bars.Length + 3);
                Assert.ThrowsAny<OperationCanceledException>(() => ind.CalculateAsync(interrupting, new CoreExecutionContext(null, token.Token)).GetAwaiter().GetResult());
                break;
            case "series-null":
                Assert.False(ind.CalculateSeries(null!).IsSuccessful);
                break;
        }
        log.WriteLine($"{scenario}: Fit={ind.Fit.Count}, Upper={ind.Upper.Count}, Lower={ind.Lower.Count}");
        Assert.Empty(ind.Fit);
        Assert.Empty(ind.Upper);
        Assert.Empty(ind.Lower);
        Assert.Equal(N + 2, previous.GetSeries("Fit")![^1]);
        Assert.Equal(N + 2, previous.GetSeries("Upper")![^1]);
        Assert.Equal(N + 2, previous.GetSeries("Lower")![^1]);
        var next = ind.Calculate(bars.Select((_, i) => Bar(i, 10m)).ToArray());
        Assert.Equal(10m, next.MainValues[^1]);
        Assert.Equal(10m, ind.Fit[^1]);
        Assert.Equal(10m, ind.Upper[^1]);
        Assert.Equal(10m, ind.Lower[^1]);
    }

    [Fact]
    public void FullHistoryEvidenceRequiresExactSuffixAndKeepsTheRequestedWindow()
    {
        var all = Enumerable.Range(0, N+1).Select(i=>Bar(i,i==0 ? 1000000000000000m : 1m)).ToArray();
        var window=all[1..];
        var source=new object();
        var cutoff=DateOnly.FromDateTime(all[^1].Timestamp);
        var evidence=FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window,all,source,"P14",TimeFrame.D1,cutoff);
        var proof=Assert.IsType<FullHistoryIndicatorInput<CoreCandleData>>(evidence);
        Assert.Same(source,proof.Source);
        Assert.Equal(cutoff,proof.Cutoff);
        Assert.Equal(1,proof.StartIndex);
        Assert.True(proof.Matches(TimeFrame.D1,cutoff));
        Assert.False(proof.Matches(TimeFrame.W1,cutoff));
        Assert.False(proof.Matches(TimeFrame.D1,cutoff.AddDays(1)));
        var result=Subject().Calculate(evidence);
        Assert.Equal(N,result.MainValues.Count);
        Assert.Null(result.GetSeries("Fit")![^1]);
        Assert.Null(result.GetSeries("Upper")![^1]);
        Assert.Null(result.GetSeries("Lower")![^1]);
        window[^1]=Bar(N,2m);
        Assert.False(proof.Matches(TimeFrame.D1,cutoff));
        Assert.False(Subject().Calculate(evidence).IsSuccessful);
        Assert.Same(window,FullHistoryIndicatorInput<CoreCandleData>.FromLoadedHistory(window,all,source,"P14",TimeFrame.D1,cutoff));
        Assert.False(Subject().CalculateSeries(Enumerable.Repeat<decimal?>(1m,N).ToArray()).IsSuccessful);
    }

    [Fact]
    public void PriceSeriesRegistration()
    {
        const IndicatorType type=IndicatorType.ResidualChannel;
        var settings=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==type));
        Assert.True(settings.IsOverlay);Assert.False(settings.IsEnabled);
        Assert.IsType<CoreResidualChannelParameter>(settings.ParameterObject);
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(3,units.Count);
        foreach(string k in new[]{"Fit","Upper","Lower"})
        {
            Assert.Equal("price",units[k]); Assert.False(IndicatorChartSuppression.IsSuppressed(type,k));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,k));
        }
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(type,"Main"));
    }

    [Fact]
    public void CancellationAfterRentReturnsTheSameBuffer()
    {
        var bars = Enumerable.Range(0, N + 2).Select(i => Bar(i, 100)).ToArray();
        var ind = Subject();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(bars, new CoreExecutionContext(null, cancelled.Token)).GetAwaiter().GetResult(); });
        Assert.Equal(cancelled.Token, ex.CancellationToken);
        using var mid = new CancellationTokenSource();
        var interrupting = new InterruptingList(bars, mid, bars.Length + 3);
        using var observer = new CandlePoolObserver();
        observer.Start();
        ex = Assert.ThrowsAny<OperationCanceledException>(() => { ind.CalculateAsync(interrupting, new CoreExecutionContext(null, mid.Token)).GetAwaiter().GetResult(); });
        observer.Stop();
        Assert.Equal(mid.Token, ex.CancellationToken);
        Assert.Equal(1, observer.Rents);
        Assert.Equal(1, observer.Returns);
        Assert.Equal(observer.RentId, observer.ReturnId);
        log.WriteLine($"P14 pool rents={observer.Rents} returns={observer.Returns} identical={observer.RentId == observer.ReturnId}");
        Assert.Equal(100m, ind.Calculate(bars).MainValues[^1]);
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
                EnableEvents(source, System.Diagnostics.Tracing.EventLevel.Verbose);
        }
        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs e)
        {
            if (_thread == 0 || _thread != Environment.CurrentManagedThreadId || e.Payload is not { Count: >= 3 } p ||
                p[2] is not int pool || pool != _pool || p[0] is not int id) return;
            if (e.EventName == "BufferRented") { Rents++; RentId = id; }
            if (e.EventName == "BufferReturned") { Returns++; ReturnId = id; }
        }
    }

    private sealed class InterruptingList(CoreCandleData[] bars, CancellationTokenSource cancel, int stop) : IReadOnlyList<CoreCandleData>
    {
        private int _reads;
        public int Count => bars.Length;
        public CoreCandleData this[int i] { get { if (++_reads == stop) cancel.Cancel(); return bars[i]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
