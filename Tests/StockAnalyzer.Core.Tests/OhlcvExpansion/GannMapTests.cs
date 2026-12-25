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

public class GannMapTests(ITestOutputHelper log)
{
    private static readonly string[] Names = ["Ray", "Balance", "Cross", "SquareUp", "SquareDown"];
    private static CoreCandleData Bar(int i, decimal p) => new(new DateTime(2024,1,1).AddDays(i),p,p,p,p,0);
    private static CoreCandleData[] Bars(params decimal[] p) => p.Select((v,i) => Bar(i,v)).ToArray();
    private static PatternSeriesContext Context(CoreCandleData[] bars) =>
        new(bars.Select(c => new CandleData(c.Timestamp,c.Open,c.High,c.Low,c.Close,c.Volume)).ToArray(), bars.Length);
    private static CoreGannMapIndicator Create() => Assert.IsType<CoreGannMapIndicator>(IndicatorFactory.CreateStatic(IndicatorType.GannMap));

    private static IIndicatorResult Run(CoreCandleData[] bars)
    {
        var r = Create().Calculate(bars);
        Assert.True(r.IsSuccessful,r.ErrorMessage);
        Assert.Equal(new[] {"Main","Ray","Balance","Cross","SquareUp","SquareDown"},r.SeriesNamesList);
        Assert.Same(r.MainValues,r.GetSeries("Ray"));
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
    public void PairMustBeConfirmedStrictlyBeforeCurrentBarAndCrossUsesOneRay()
    {
        var bars = Bars(10, 20, 14, 50, 19, 25, 10);
        var r = Run(bars);
        foreach (var k in Names) Assert.All(r.GetSeries(k).Take(3), Assert.Null);
        Assert.Equal(40m, r.MainValues[3]); // A=10@0, B=20@1 confirmed at 2
        Assert.Equal(1.5m, r.GetSeries("Balance")[3]);
        Assert.Equal(1m, r.GetSeries("Cross")[3]); // 14 <= 30; 50 > 40
        Assert.Equal(2m, r.MainValues[4]); // A=20@1, B=14@2 confirmed at 3
        Assert.Equal(0m, Run(Bars(10, 20, 14, 40)).GetSeries("Cross")[3]);
        Assert.Equal(-1m, Run(Bars(100, 90, 97, 65)).GetSeries("Cross")[3]);
        Prefixes(bars, r);
        log.WriteLine("10,20,14,50: first ray at index 3 = 40, balance 30/20 = 1.5, cross +1; next ray 2.");
    }

    [Fact]
    public void EverySquareMatchesDrawingAndEverySelectableFanUsesBars()
    {
        var ind = Create();
        foreach (decimal p in new[] { 4m, 100m, 123.456m, 0m, -1m, decimal.MaxValue })
        {
            var drawing = GannSquareOfNineValues.Calculate(new DrawingAnchor(Bar(0,p).Timestamp,p), IndicatorColor.Gray);
            for (int k=1; k<=8; k++)
            {
                var (up,down) = GannSquareOfNineValues.SingleLevel(p,k);
                string label = GannSquareOfNineValues.Labels[k-1];
                Assert.Equal(drawing.Where(v=>v.Key=="Res_"+label).Select(v=>v.NumericValue).SingleOrDefault(),up);
                Assert.Equal(drawing.Where(v=>v.Key=="Sup_"+label).Select(v=>v.NumericValue).SingleOrDefault(),down);
            }
        }
        Assert.Equal((105.0625m,95.0625m), GannSquareOfNineValues.SingleLevel(100m,1));
        Assert.Equal((144m,64m), GannSquareOfNineValues.SingleLevel(100m,8));
        Assert.Null(GannSquareOfNineValues.SingleLevel(4m,8).Down);
        Assert.Equal(9,GannFanValues.Ratios.Length);
        var bars=Bars(90,100,90,98);
        foreach (var (time,price) in GannFanValues.Ratios)
        for (int k=1;k<=8;k++)
        {
            ind.Configure(new CoreGannMapParameter { TimeRatio=time,PriceRatio=price,SquareStep=k });
            var r=ind.Calculate(bars);
            Assert.Equal(100m+10m*2*price/time,r.MainValues[3]);
            Assert.Equal(2m/20m,r.GetSeries("Balance")[3]);
            var (up,down)=GannSquareOfNineValues.SingleLevel(100m,k);
            Assert.Equal(up,r.GetSeries("SquareUp")[3]);Assert.Equal(down,r.GetSeries("SquareDown")[3]);
        }
        foreach (var invalid in new[] { new CoreGannMapParameter { SquareStep=0 },new() { SquareStep=9 },
            new() { TimeRatio=0 },new() { PriceRatio=-1 },new() { TimeRatio=2,PriceRatio=2 } })
            Assert.Throws<ArgumentOutOfRangeException>(()=>ind.Configure(invalid));
        log.WriteLine("B=100, k=1 => 105.0625/95.0625; k=8 => 144/64. B=4, k=8 => lower null; 9x8 settings.");
    }

    [Fact]
    public void InvalidInputsAndOverflowDropWholeBarAndRestartAtNextBar()
    {
        var ind=Create();var sample=Bars(10,20,14,16);
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var next in new[] { sample[0],sample[0] with { Timestamp=sample[0].Timestamp.AddTicks(-1) },null })
        {
            var bad=ind.Calculate(new[]{sample[0],next!});
            Assert.False(bad.IsSuccessful);Assert.Contains("index 1",bad.ErrorMessage);
        }
        foreach (var bad in new[]{Bar(4,0), Bar(4,-1), Bar(4,2) with { High=1 }, Bar(4,2) with { Volume=-1 }})
        {
            var bars=sample.Append(bad).Concat(sample.Select((c,i)=>c with {Timestamp=Bar(5+i,1).Timestamp})).ToArray();
            var r=Run(bars);
            foreach(var k in Names) { Assert.Null(r.GetSeries(k)[4]);Assert.Equal(r.GetSeries(k).Take(4),r.GetSeries(k).Skip(5)); }
            Prefixes(bars,r);
        }
        decimal scale=decimal.Floor(decimal.MaxValue/32m);
        var data=Bars(10*scale,20*scale,14*scale,16*scale,10,20,14,16);
        var large=Run(data); var expected=Run(sample);
        foreach (var k in Names)
        {
            Assert.Null(large.GetSeries(k)[3]); // true ray 40*scale exceeds decimal.MaxValue
            Assert.Equal(expected.GetSeries(k),large.GetSeries(k).Skip(4));
        }
        Prefixes(data,large);
        var flat=Run(Bars(decimal.MaxValue,decimal.MaxValue,decimal.MaxValue));
        foreach (var k in Names) Assert.All(flat.GetSeries(k), Assert.Null);
        Assert.Equal(40m,ind.Calculate(sample).MainValues[^1]);
        ind.Calculate(Array.Empty<CoreCandleData>());Assert.Empty(ind.SquareUp);Assert.Empty(ind.Balance);
    }

    [Fact]
    public void UnitsAndHistoryKeepMixedSeriesOffPriceChart()
    {
        const IndicatorType type=IndicatorType.GannMap;
        var settings=Assert.Single(DefaultCoreIndicatorSettings.GetDefault().Where(s=>s.TypeEnum==type));
        Assert.Contains(type,IndicatorFactory.GetRegisteredTypesStatic());
        Assert.IsType<CoreGannMapParameter>(settings.ParameterObject);Assert.True(settings.IsOverlay);
        var units=IndicatorOutputUnitCatalog.GetSeriesUnits(type)!;
        Assert.Equal(new[]{"price","ratio","signal","price","price"}, Names.Select(k=>units[k]));
        foreach (var k in Names)
        {
            Assert.Equal(k=="Balance" || k=="Cross",IndicatorChartSuppression.IsSuppressed(type,k));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(type,k));
        }
        Assert.True(IndicatorChartSuppression.IsSuppressed(type,"Main"));
        var condition=new ScreenerIndicatorEntry {LeftHand=new ScreenerIndicatorSideConfig {IndicatorType=type}};
        Assert.True(ScreenerHistoryRequirements.NeedsVerifiedHistory(type));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(condition));
        Assert.Equal(0,ScreenerHistoryRequirements.GetRequiredCandleCount(condition));
        Assert.False(Create().CalculateSeries(new decimal?[]{10,20,14,16}).IsSuccessful);
    }

    [Fact]
    public void ZeroHotAllocationsAndPoolReturnOnCancellation()
    {
        var bars=Bars(10,20,14,16,14);var ctx=Context(bars);
        var d=Enumerable.Range(0,5).Select(_=>new decimal?[5]).ToArray();
        void Fill()=>GannMapMath.Fill(ctx,1,1,1,d[0],d[1],d[2],d[3],d[4],default);
        for(int i=0;i<64;i++) Fill();
        long bytes=AllocationProbe.Minimum(()=>{for(int i=0;i<1000;i++)Fill();});
        Assert.Equal(0L,bytes);Assert.Equal(2m,d[0][4]);
        using var cancel=new CancellationTokenSource();using var obs=new CandlePoolObserver();
        var ind=Create();obs.Start();
        var ex=Assert.ThrowsAny<OperationCanceledException>(()=>ind.CalculateAsync(
            new InterruptingList(bars,cancel,bars.Length+2),new CoreExecutionContext(null,cancel.Token)).GetAwaiter().GetResult());
        obs.Stop();
        Assert.Equal(cancel.Token,ex.CancellationToken);Assert.Equal(1,obs.Rents);Assert.Equal(1,obs.Returns);Assert.Equal(obs.RentId,obs.ReturnId);
        Assert.Empty(ind.SquareDown);Assert.Equal(2m,ind.Calculate(bars).MainValues[^1]);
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
