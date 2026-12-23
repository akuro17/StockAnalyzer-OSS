using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class ExtremeDataWindowTests(ITestOutputHelper log)
{
    private static readonly AnalysisPipelineService Pipeline = new();
    private static readonly DateTime Start = new(2026,12,10);
    private static CoreCandleData Bar(DateTime t, decimal h, decimal l, decimal c) => new(t,c,h,l,c,1200);
    private static CoreIndicatorSettings New(IndicatorType t, int n, string id)
    {
        var s = DefaultCoreIndicatorSettings.GetDefault().First(x => x.TypeEnum == t);
        s.Id = id; s.IsEnabled = true;
        if (s.ParameterObject is CoreSmaParameter p) p.Period=n;
        return s;
    }
    private static async Task<Dictionary<string,IIndicatorResult>> Run(IReadOnlyList<CoreCandleData> bars, params CoreIndicatorSettings[] settings)
        => (await Pipeline.CalculateChartIndicatorsWithDiagnosticsAsync(bars,settings,null,null,TimeFrame.D1,null,default)).Results;
    private static ExtremeObservation? E(IIndicatorResult r,int i,bool upper=true) => ((IExtremeDisplayEvidence)r).ReadExtreme(i,upper);
    private static CoreCandleData[] Fixture() => new[]{0,1,4,5,6,7}.Select((d,i)=>Bar(Start.AddDays(d),
        new decimal[]{18,20,20,16,15,14}[i],new decimal[]{9,8,10,9,12,11}[i],new decimal[]{12,16,16,12,12,13}[i])).ToArray();
    [Fact]
    public async Task FixedFixture_BothBoundaries_TiesExpiryAndLegacyContracts()
    {
        var a=Fixture();
        var settings = new[]{New(IndicatorType.Highest,3,"H"),New(IndicatorType.Lowest,3,"L"),New(IndicatorType.Donchian,3,"D")};
        var res=await Run(a,settings); var legacy=await Pipeline.CalculateIndicatorsAsync(a,settings,null,TimeFrame.D1,default(CancellationToken));
        foreach(var (k,r) in res)
        {
            Assert.Equal(legacy[k].SeriesNamesList.ToArray(), r.SeriesNamesList.ToArray());
            foreach(var name in r.SeriesNames) Assert.Equal(legacy[k].GetSeries(name).ToArray(),r.GetSeries(name).ToArray());
            Assert.Null(((IndicatorResult)legacy[k]).ExtremeEvidence);
        }
        Assert.Equal(new[]{"UpperBand","Main","LowerBand","Position"},res["D"].SeriesNamesList);
        for(int i=0;i<a.Length;i++)
        {
            foreach(bool upper in new[]{true,false})
            {
                var r=res[upper?"H":"L"]; var e=E(r,i,upper);var band=E(res["D"],i,upper);
                if(i<2){Assert.Null(e); Assert.Null(band);continue;}
                var window=Enumerable.Range(i-2,3);
                decimal extreme=upper?window.Max(k=>a[k].High):window.Min(k=>a[k].Low);
                int j=window.Last(k=>(upper?a[k].High:a[k].Low)==extreme);
                decimal pct=(a[i].Close-extreme)/extreme*100m;
                Assert.Equal(extreme,r[i]); Assert.Equal(new ExtremeObservation(a[j].Timestamp,i-j,pct),e);
                Assert.Equal(new ExtremeObservation(a[j].Timestamp,i-j,null),band);
                log.WriteLine(FormattableString.Invariant($"EDW|{i}|{upper}|{r[i]}|{e!.Value.Timestamp:yyyy-MM-dd}|{e.Value.ElapsedBars}|{e.Value.CloseDeviationPercent}"));
            }
        }
        Assert.Equal(14m,res["D"][3]); Assert.Equal(4m/12m,res["D"].GetSeries("Position")[3]);
        Assert.Equal(-40m,E(res["H"],3)!.Value.CloseDeviationPercent); Assert.Equal(50m,E(res["L"],3,false)!.Value.CloseDeviationPercent);
        Assert.Empty(await Run([],settings));
    }
    [Fact]
    public async Task OneBar_All15Sources_IncludingWicksEqualZeroNegativeAndOverflow()
    {
        var a=new[]{Bar(Start,110m,90m,100m)};
        Assert.Equal(15,Enum.GetValues<PriceType>().Length);
        foreach(var src in Enum.GetValues<PriceType>())
        {
            var s=New(IndicatorType.Highest,1,"h");s.PriceSource=src;
            var r=(await Run(a,s))["h"];var x=PriceDataHelper.ExtractPriceSeries(a,src)[0]!.Value;
            Assert.Equal(new ExtremeObservation(Start,0,(100m-x)/x*100m),E(r,0));
            log.WriteLine($"input={src} extreme={x} deviation={E(r,0)!.Value.CloseDeviationPercent}");
        }
        var l=New(IndicatorType.Lowest,1,"l");
        Assert.Equal((100m-90m)/90m*100m,E((await Run(a,l))["l"],0,false)!.Value.CloseDeviationPercent);
        var h=New(IndicatorType.Highest,1,"h"); var dc=New(IndicatorType.Donchian,1,"d");
        var flat=await Run([Bar(Start,2,2,2)],h,dc);
        Assert.Equal(0m,E(flat["h"],0)!.Value.CloseDeviationPercent);Assert.Equal(.5m,flat["d"].GetSeries("Position")[0]);
        foreach(var (hi,lo,cl,pct) in new (decimal,decimal,decimal,decimal?)[]{
            (-20,-31,-30,50),(0,-2,-1,null),(decimal.MaxValue,decimal.MinValue,decimal.MinValue,null),
            (0.0000000000000000000000000001m,decimal.MinValue/2,decimal.MinValue/2,null)})
        {
            var r=(await Run([Bar(Start,hi,lo,cl)],h))["h"];
            Assert.Equal(new ExtremeObservation(Start,0,pct),E(r,0));
        }
    }
    [Theory]
    [InlineData(IndicatorType.SMA,true)] [InlineData(IndicatorType.RSI,false)] [InlineData(IndicatorType.ATR,false)]
    [InlineData(IndicatorType.MACD,false)] [InlineData(IndicatorType.Volume,false)]
    public async Task UpstreamUnits_IgnoreUserPanel_AndInheritThroughSma(IndicatorType type,bool comparable)
    {
        var bars=Enumerable.Range(0,110).Select(i=>Bar(Start.AddDays(i),115+i%7,85+i%5,100+i%11)).ToArray();
        var source=New(type,2,"src");var middle=New(IndicatorType.SMA,2,"ma");middle.SourceIndicatorId="src";
        var h=New(IndicatorType.Highest,2,"h");h.SourceIndicatorId="ma";
        foreach(bool overlay in new[]{false,true})
        {
            source.IsOverlay=overlay;middle.IsOverlay=!overlay;h.IsOverlay=overlay;
            var rs=await Run(bars,h,middle,source); var r=rs["h"];var e=E(r,bars.Length-1);
            Assert.NotNull(e);Assert.Equal(comparable,e.Value.CloseDeviationPercent.HasValue);
            log.WriteLine($"source={type} overlay={overlay} extreme={r[^1]} bars={e.Value.ElapsedBars} percent={e.Value.CloseDeviationPercent}");
        }
        if(type==IndicatorType.SMA)
        {
            h.SourceIndicatorId="src";
            var sample=new[]{10m,12m,10m}.Select((c,i)=>Bar(Start.AddDays(i),c,c,c)).ToArray();
            var r=(await Run(sample,h,source))["h"];
            Assert.Equal(new ExtremeObservation(Start.AddDays(2),0,-1m/11m*100m),E(r,2));
        }
    }
    [Fact]
    public async Task ActualSelectedSeries_AndUnresolvedInputs()
    {
        var d=New(IndicatorType.Donchian,2,"d");var h=New(IndicatorType.Highest,2,"h");h.SourceIndicatorId="d";
        foreach(string series in new[]{"UpperBand","Position","not-present"})
        {
            h.SourceOutputSeriesName=series;
            var r=(await Run(Fixture(),d,h))["h"];var e=E(r,5);
            Assert.NotNull(e);
            Assert.Equal(series!="Position",e.Value.CloseDeviationPercent.HasValue);
        }
        h.SourceIndicatorId="not-found";
        var fallback=(await Run(Fixture(),h))["h"];
        Assert.NotNull(E(fallback,5));Assert.Null(E(fallback,5)!.Value.CloseDeviationPercent);
    }
    [Theory]
    [InlineData(IndicatorTimeframe.Weekly)] [InlineData(IndicatorTimeframe.Monthly)]
    public async Task DatedFrameMaps_EvidenceAndNumberUseSameClosedSource_NotLiveClose(IndicatorTimeframe frame)
    {
        var first=new DateTime(2026,1,5);
        DateTime next(int n)=>frame==IndicatorTimeframe.Weekly?first.AddDays(n*7):first.AddMonths(n);
        var a=new[]{Bar(next(0),80,70,75),Bar(next(1),100,80,90),Bar(next(2),105,98,103),Bar(next(2).AddDays(1),109,98,104)};
        var s=New(IndicatorType.Highest,1,"h");s.Timeframe=frame;
        var old=(await Run(a,s))["h"]; var r=(await Run(a.Append(Bar(next(3),200,150,170)).ToArray(),s))["h"];
        var expected=frame==IndicatorTimeframe.Weekly?next(1):new DateTime(next(1).Year,next(1).Month,1);
        Assert.Null(E(r,0));Assert.Null(E(r,1));
        Assert.Equal(new ExtremeObservation(expected,0,-10m),E(r,2));
        Assert.Equal(E(r,2),E(r,3));Assert.Equal(100m,r[3]);
        for(int i=0;i<a.Length;i++){Assert.Equal(old[i],r[i]);Assert.Equal(E(old,i),E(r,i));}
        log.WriteLine($"frame={frame} close=90 extreme={r[2]} currentDayClose=103 actual={E(r,2)}");
    }
    [Fact]
    public async Task StorageDiscoveryAndNativeWeekMonth_AreUnchanged()
    {
        var settings=new[]{New(IndicatorType.Highest,2,"h"),New(IndicatorType.Lowest,2,"l"),New(IndicatorType.Donchian,2,"d")};
        var options=StockAnalyzer.Core.Services.WorkspaceSerializationService.SharedJsonOptions;
        string Snapshot() => System.Text.Json.JsonSerializer.Serialize(settings,options);
        string[] Names() => settings.SelectMany(s=>StockAnalyzer.Core.Services.IndicatorOutputSeriesResolver.GetDisplayNames(s.TypeEnum!.Value)
            .Select(n=>$"{s.TypeEnum}:{n}")).ToArray();
        string before=Snapshot();var names=Names();
        foreach(var frame in new[]{TimeFrame.W1,TimeFrame.MN1})
        {
            var d0=new DateTime(2026,1,6);
            var b=Enumerable.Range(0,3).Select(i=>Bar(frame==TimeFrame.W1 ? d0.AddDays(i*7) : d0.AddMonths(i),
                i==2?90:100,50,75)).ToArray();
            var rs=(await Pipeline.CalculateChartIndicatorsWithDiagnosticsAsync(b,settings,null,null,frame,null,default)).Results;
            Assert.Equal(new ExtremeObservation(b[1].Timestamp,1,-25m), E(rs["h"],2));
            Assert.Equal(new ExtremeObservation(b[1].Timestamp,1,null), E(rs["d"],2));
            Assert.Equal(new ExtremeObservation(b[2].Timestamp,0,50m), E(rs["l"],2,false));
            log.WriteLine($"native={frame} high={E(rs["h"],2)} low={E(rs["l"],2,false)}");
        }
        string after=Snapshot();Assert.Equal(before,after);Assert.Equal(names,Names());
        Assert.DoesNotContain("ExtremeEvidence",after);
        log.WriteLine($"serialized bytes before/after={System.Text.Encoding.UTF8.GetByteCount(before)}/{System.Text.Encoding.UTF8.GetByteCount(after)} diff=0 discovery={string.Join(",",names)}");
    }

    [Fact]
    public void MissingWindowRecovers_OnlyAffectedSideAndOutsideWindowAreMissing()
    {
        decimal?[] x=[5,5,null,6,6,4];int[] idx=new int[x.Length];
        var res=RollingExtremeHelper.CalculateRollingExtreme(x,2,true,idx);
        Assert.Equal(new decimal?[]{null,5,null,null,6,6},res);
        Assert.Equal(1,idx[1]);Assert.Equal(4,idx[4]);Assert.Equal(4,idx[5]);
        var c=new ExtremeWinnerCapture();
        int[] up=c.Allocate(2,true), down=c.Allocate(2,false);up[1]=down[1]=1;
        var r=IndicatorResult.Success(new Dictionary<string,IReadOnlyList<decimal?>>{
            ["Main"]=new decimal?[]{null,null},["UpperBand"]=new decimal?[]{null,5},["LowerBand"]=new decimal?[]{null,null}});
        c.Bind(r,[Bar(Start,5,3,4),Bar(Start,5,3,4)],true);
        Assert.NotNull(c.ReadExtreme(1,true));Assert.Null(c.ReadExtreme(1,false));Assert.Null(c.ReadExtreme(-1,true));
    }
}
