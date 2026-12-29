using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Behaviors;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using Point = global::Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

[Collection("LocalizationSharedState")]
public sealed class DistributionRangeObjectTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public DistributionRangeObjectTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private static readonly DateTime BaseTime = new(2026, 1, 1);

    private static List<CoreCandleData> MakeWavyCandles(int count = 45)
    {
        var candles = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal close = 100m + i * 0.3m + Math.Round((decimal)(Math.Sin(i * 0.4) * 3.5), 4);
            candles.Add(new CoreCandleData(BaseTime.AddDays(i), close - 0.2m, close + 0.8m, close - 0.8m, close, 1000L + i));
        }
        return candles;
    }

    private static LinearCoordinateTransform MakeTransform(int width = 800, int height = 600)
        => new(BaseTime, BaseTime.AddDays(50), 80m, 140m, width, height);

    [Fact]
    public void OrdinarySavedDistributionOmitsDefaultNewFieldsButRetainsExplicitTuning()
    {
        using var d=new DistributionRangeObject(new(BaseTime,1m),new(BaseTime.AddDays(2),1m));
        var values=DrawingDocumentCodec.ExtractParameters(d);
        foreach(string key in new[]{"overlayFlags","showExtendedStatistics","trimFraction","tailConfidence"})
            Assert.False(values.ContainsKey(key));
        d.TrimFraction=.2m; values=DrawingDocumentCodec.ExtractParameters(d);
        Assert.Equal(.2m,values["trimFraction"]); Assert.False(d.ShowExtendedStatistics);
        DrawingDocumentCodec.ApplyParameters(d,d.GetType(),new Dictionary<string,object?> {["overlayFlags"]=31});
        Assert.Equal(DistributionRangeParameters.OverlayMask,d.OverlayFlags);
        Assert.Throws<FormatException>(()=>DrawingDocumentCodec.ApplyParameters(d,d.GetType(),new Dictionary<string,object?>{["overlayFlags"]="futureFlag"}));
    }

    [Fact]
    public void ExtendedSavedGuiMatchesBothFixedHistoricalWindows()
    {
        var begin=new DateTime(2020,1,1,0,0,0,DateTimeKind.Utc);
        var bars=Enumerable.Range(0,2001).Select(i=>{decimal v=100m+i%37+i/1000m;return new CoreCandleData(begin.AddDays(i),v,v,v,v,1000);}).ToList();
        var manager=new ChartObjectManager();
        using var drawing=new DistributionRangeObject(new(bars[0].Timestamp,100m),new(bars[^1].Timestamp,100m))
            {OverlayFlags=DistributionRangeParameters.OverlayMask,ShowExtendedStatistics=true,TrimFraction=.2m,TailConfidence=.975m};
        manager.AddObject(drawing);
        var doc=DrawingDocumentCodec.Capture(manager,new DrawingDocumentKey("DREXT",TimeframeType.Daily),revision:1);
        var json=DrawingDocumentCodec.SerializeToJson(doc);
        using var materialized=DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(json));
        var restored=Assert.IsType<DistributionRangeObject>(Assert.Single(materialized.Objects[ChartDrawingContextType.Standard]));
        Assert.Equal(drawing.OverlayFlags,restored.OverlayFlags); Assert.Equal(.2m,restored.TrimFraction);Assert.Equal(.975m,restored.TailConfidence);
        foreach (int n in new[]{2000,2001})
        {
            var slice=bars.GetRange(0,n);
            drawing.Recalculate(slice);restored.Recalculate(slice);
            var a=drawing.GetCalculatedValues(slice[^1].Timestamp);var b=restored.GetCalculatedValues(slice[^1].Timestamp);
            Assert.True(a.SequenceEqual(b));Assert.Equal(n==2000?22:23,a.Count);
            _output.WriteLine("GUI_ORACLE "+System.Text.Json.JsonSerializer.Serialize(new {n,values=a.Select(v=>new{key=v.Key,label=v.Label,value=v.NumericValue,text=v.FormattedText})}));
        }
    }

    [Fact]
    public void RankCvarLocalizesPresentationNotRawOrDuplicateSelectors()
    {
        var candles=MakeWavyCandles(50);
        var chart=new StockAnalyzer.Avalonia.ViewModels.ChartViewModel();
        var manager=chart.ObjectManager;
        var dataWindow=new StockAnalyzer.Avalonia.ViewModels.DataWindowViewModel(chart,chart.Messenger,chart.DispatcherService,new LocalizationService());
        var update=typeof(StockAnalyzer.Avalonia.ViewModels.DataWindowViewModel).GetMethod("UpdateDrawingItems", System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
        using var d1=new DistributionRangeObject(new(candles[0].Timestamp,100m),new(candles[^1].Timestamp,100m)) {CustomName="same",ShowExtendedStatistics=true};
        using var d2=new DistributionRangeObject(new(candles[1].Timestamp,100m),new(candles[^1].Timestamp,100m)) {CustomName="same",ShowExtendedStatistics=true};
        manager.AddObject(d1);manager.AddObject(d2);d1.Recalculate(candles);d2.Recalculate(candles);
        var raw=d1.GetCalculatedValues(candles[^1].Timestamp).ToArray();
        var cv=raw.Single(v=>v.Key=="EmpiricalCvar");
        Assert.Equal("rank CVaR",DistributionRangeObject.DisplayMetricLabel(d1,in cv,k=>k));
        Assert.Equal("rank CVaR",DistributionRangeObject.DisplayMetricLabel(d1,in cv,k=>"["+k+"]"));
        var old=LocalizationManager.Instance.CurrentLanguage;
        try
        {
            foreach(var (lang,label) in new[]{("ja","\u9806\u4F4DCVaR"),("en","rank CVaR")})
            {
                LocalizationManager.Instance.Initialize(lang);
                Assert.Equal(label,DistributionRangeObject.DisplayMetricLabel(d1,in cv,k=>LocalizationManager.Instance[k]));
                update.Invoke(dataWindow,[candles[^1]]);
                Assert.Equal(2,dataWindow.DrawingItems.SelectMany(item=>item.Children).Count(child=>child.Name==label));
                var a=ChartInformationDataProvider.Extract(candles,null,null,manager,candles[^1].Timestamp);
                var rows=a.Drawings.Where(x=>x.MetricLabel==label).ToArray();Assert.Equal(2,rows.Length);
                Assert.Equal("same - "+label,rows[0].FullLabel);Assert.Equal("same - rank CVaR",rows[0].ResolvedItemKey);
                Assert.Equal("same - rank CVaR (#2)",rows[1].ResolvedItemKey);
                Assert.Equal(cv.FormattedText,rows[0].FormattedValue);Assert.True(raw.SequenceEqual(d1.GetCalculatedValues(candles[^1].Timestamp)));
                foreach(var v in raw.Where(x=>x.Key!="EmpiricalCvar")) Assert.Equal(v.Label,DistributionRangeObject.DisplayMetricLabel(d1,in v,k=>"wrong"));
            }
            d2.IsVisible=false; d1.ShowExtendedStatistics=false;d1.Recalculate(candles);
            Assert.DoesNotContain(ChartInformationDataProvider.Extract(candles,null,null,manager,candles[^1].Timestamp).Drawings,x=>x.MetricLabel.Contains("CVaR"));
        }
        finally { LocalizationManager.Instance.Initialize(old); }
    }

    [Fact]
    public void ExplicitRefreshCannotPublishUntilTheActiveDragCompletes()
    {
        var b=MakeWavyCandles(40);
        using var obj=new DistributionRangeObject(new(b[0].Timestamp,100m),new(b[^1].Timestamp,101m)) { ShowExtendedStatistics=true };
        obj.Recalculate(b);
        DrawingRecalculation.AfterMoveFrame(obj,b); obj.Recalculate(b);
        Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp));
        DrawingRecalculation.AfterMoveCompleted(obj,new DrawingCalculationContext(b));
        Assert.Equal(22,obj.GetCalculatedValues(b[^1].Timestamp).Count);
    }

    [Theory]
    [InlineData(false,false,0)] [InlineData(true,false,0)] [InlineData(true,true,0)]
    [InlineData(false,false,1)] [InlineData(true,false,1)] [InlineData(true,true,1)]
    public void ControllerHandleDragUsesActualMoveAndRelease(bool extended,bool locked,int handle)
    {
        var b=MakeWavyCandles(45);
        using var vm=new StockAnalyzer.Avalonia.ViewModels.ChartViewModel { Candles=b };
        var tx=MakeTransform();
        var snapshot=new StockAnalyzer.Avalonia.Views.Chart.ChartDataSnapshot(b);
        using var obj=new DistributionRangeObject(new(b[10].Timestamp,100m),new(b[20].Timestamp,110m))
            {ShowExtendedStatistics=extended,LockRange=locked,RangeBars=11};
        vm.ObjectManager.AddObject(obj); vm.ObjectManager.SelectObject(obj.Id); obj.Recalculate(b);
        var controller=new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(
            new MagnetSnapService(),new StockAnalyzer.Avalonia.Services.DialogService(),new SmartGuideService());
        var p=tx.ChartToScreen(obj.Points[handle]);
        Assert.True(controller.TryHandleSelectionHandle(p,p,vm,tx));
        Assert.Equal(extended?22:9,obj.GetCalculatedValues(b[^1].Timestamp).Count);
        controller.HandlePointerReleased(vm,tx);
        Assert.Equal(extended?22:9,obj.GetCalculatedValues(b[^1].Timestamp).Count);
        Assert.True(controller.TryHandleSelectionHandle(p,p,vm,tx));
        var moved=tx.ChartToScreen(new ChartPoint(b[handle==0?12:22].Timestamp,obj.Points[handle].Price));
        Assert.True(controller.HandleObjectDrag(moved,snapshot,tx,0,0,modifiers:global::Avalonia.Input.KeyModifiers.Alt,allCandles:b,layerService:vm.LayerService));
        Assert.Equal(b[handle==0 || locked?12:10].Timestamp,obj.Points[0].Time);
        Assert.Equal(b[handle==1 || locked?22:20].Timestamp,obj.Points[1].Time);
        Assert.Equal(100m,obj.Points[0].Price); Assert.Equal(110m,obj.Points[1].Price);
        obj.Recalculate(b);
        _output.WriteLine($"extended={extended} locked={locked} handle={handle} rows during handle={obj.GetCalculatedValues(b[^1].Timestamp).Count}");
        Assert.Equal(extended?0:9,obj.GetCalculatedValues(b[^1].Timestamp).Count);
        controller.HandlePointerReleased(vm,tx);
        using var fresh=new DistributionRangeObject(obj.Points[0],obj.Points[1]) { ShowExtendedStatistics=extended };
        fresh.Recalculate(b);
        Assert.Equal(fresh.GetCalculatedValues(b[^1].Timestamp),obj.GetCalculatedValues(b[^1].Timestamp));
    }

    [Fact]
    public void CompletedDragWithNoCandlesCanRecoverOnTheNextRefresh()
    {
        var b = MakeWavyCandles(40);
        using var obj = new DistributionRangeObject(new(b[0].Timestamp,100m),new(b[^1].Timestamp,101m)) { ShowExtendedStatistics = true };
        obj.Recalculate(b);
        DrawingRecalculation.AfterMoveFrame(obj,b);
        DrawingRecalculation.AfterMoveCompleted(obj,DrawingCalculationContext.Empty);
        Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp));
        obj.Recalculate(b);
        Assert.Equal(22,obj.GetCalculatedValues(b[^1].Timestamp).Count);
    }

    [Fact]
    public void APartialLegacyPrefixNeverRemainsReady()
    {
        var b = MakeWavyCandles(4);
        using var obj = new DistributionRangeObject(new(b[0].Timestamp,100m),new(b[^1].Timestamp,101m)) { ShowExtendedStatistics = true,
            DataMode = DistributionDataMode.Price, ReferenceDistribution = ReferenceDistributionType.None };
        obj.Recalculate(b); Assert.Equal(22,obj.GetCalculatedValues(b[^1].Timestamp).Count);
        const decimal x = 7e27m;
        var extreme = b.Select((bar,i) => { decimal v = i < 2 ? -x : x; return bar with { Open=v, High=v, Low=v, Close=v }; }).ToArray();
        Assert.Throws<OverflowException>(()=>obj.Recalculate(extreme));
        Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp));
        obj.Recalculate(b); Assert.Equal(22,obj.GetCalculatedValues(b[^1].Timestamp).Count);
    }

    [Fact]
    public void HiddenStatisticsTruncationWarningIsNotCoveredByHorizontalBars()
    {
        const int width = 800, height = 600;
        var b = Enumerable.Range(0,2001).Select(i => { decimal v=138m+i%5*.4m; return new CoreCandleData(BaseTime.AddDays(i),v,v,v,v,1000); }).ToArray();
        using var obj = new DistributionRangeObject(new(b[0].Timestamp,139m),new(b[^1].Timestamp,139m)) { ShowExtendedStatistics=true,
            DataMode=DistributionDataMode.Price, ShowStatsLabel=false, ReferenceDistribution=ReferenceDistributionType.None,
            BarOpacity=1, BarColor=Colors.Blue };
        obj.Recalculate(b);
        var tx=new LinearCoordinateTransform(b[0].Timestamp,b[^1].Timestamp,80m,140m,width,height);
        using var bitmap=new SKBitmap(width,height); using var canvas=new SKCanvas(bitmap);
        obj.DisplayStyle=DistributionDisplayStyle.HorizontalPriceProfile;
        int[] Amber(double opacity)
        {
            obj.BarOpacity=opacity; canvas.Clear(SKColors.White); obj.Render(canvas,tx);
            var pixels=bitmap.Pixels; return Enumerable.Range(0,pixels.Length).Where(i=>pixels[i]==new SKColor(230,159,0)).ToArray();
        }
        var reference=Amber(0);
        var horizontal=Amber(1);
        _output.WriteLine($"Amber pixels: profile opacity=0 {reference.Length}, opacity=1 {horizontal.Length}");
        Assert.NotEmpty(reference); Assert.Equal(reference,horizontal);
    }

    [Fact]
    public void DraftChangesAreStagedAndARepeatedIdenticalCommitDoesNotInvalidate()
    {
        var b=MakeWavyCandles(40);
        using var obj=new DistributionRangeObject(new(b[0].Timestamp,100m),new(b[^1].Timestamp,101m)) { ShowExtendedStatistics=true };
        obj.Recalculate(b); var old=obj.GetCalculatedValues(b[^1].Timestamp);
        var draft=new StockAnalyzer.Avalonia.ViewModels.Dialogs.DistributionSettingsDraft(obj) { Trim=.2m, Confidence=.99m, Robust=true };
        Assert.Same(old,obj.GetCalculatedValues(b[^1].Timestamp));
        draft.Commit(obj,obj.GetParameters() with { DataMode=DistributionDataMode.Price, BinningRule=DistributionBinningRule.FixedCount, FixedBinCount=7 },25);
        Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp));
        obj.Recalculate(b); var committed=obj.GetCalculatedValues(b[^1].Timestamp);
        Assert.Equal(22,committed.Count); Assert.Equal(25,committed[0].NumericValue);
        Assert.Equal(.2m,obj.TrimFraction); Assert.Equal(.99m,obj.TailConfidence);
        Assert.Equal(DistributionDataMode.Price,obj.DataMode); Assert.Equal(7,obj.CachedResult.Bins.Count);
        Assert.Equal(b[24].Timestamp,obj.Points[1].Time);
        draft.Commit(obj); Assert.Same(committed,obj.GetCalculatedValues(b[^1].Timestamp));
    }

    [Fact]
    public void ExtendedMarks_AreIndependentAndSuppressedInHorizontalProfile()
    {
        var b=MakeWavyCandles(45);
        using var obj=new DistributionRangeObject(new(b[0].Timestamp,b[0].Close),new(b[^1].Timestamp,b[^1].Close)){ShowExtendedStatistics=true};
        var tx=MakeTransform(500,420);
        using var bitmap=new SKBitmap(500,420);
        using var canvas=new SKCanvas(bitmap);
        byte[] Frame(DistributionOverlayFlags flags)
        {
            obj.OverlayFlags=flags; obj.Recalculate(b); canvas.Clear(SKColors.White); obj.Render(canvas,tx);
            return bitmap.Bytes;
        }
        var baseline=Frame(DistributionOverlayFlags.None);
        foreach(var flag in new[]{DistributionOverlayFlags.RobustLocations,DistributionOverlayFlags.TailLines,DistributionOverlayFlags.ZScoreMarker,
            DistributionOverlayFlags.CdfCurve,DistributionRangeParameters.OverlayMask}) Assert.False(baseline.SequenceEqual(Frame(flag)));
        obj.DataMode=DistributionDataMode.Price;obj.DisplayStyle=DistributionDisplayStyle.HorizontalPriceProfile;
        Assert.True(Frame(DistributionOverlayFlags.None).SequenceEqual(Frame(DistributionRangeParameters.OverlayMask)));
        obj.DisplayStyle=DistributionDisplayStyle.HistogramWithCurve;
        Assert.True(Frame(DistributionOverlayFlags.None).SequenceEqual(Frame(DistributionOverlayFlags.TailLines)));
        obj.DataMode=DistributionDataMode.LogReturn;obj.DisplayStyle=DistributionDisplayStyle.HorizontalPriceProfile;
        Assert.True(Frame(DistributionOverlayFlags.None).SequenceEqual(Frame(DistributionRangeParameters.OverlayMask)));
    }

    [Fact]
    public void ParameterReads_AreLazyOnlyForOrdinaryObjectsWithCandleInput()
    {
        var b=MakeWavyCandles();var ts=b[^1].Timestamp;
        using var d=new DistributionRangeObject(new(b[0].Timestamp,100m),new(ts,101m));
        d.Recalculate(b);d.DataMode=DistributionDataMode.Price;
        Assert.Equal(b.Count,d.GetCalculatedValues(ts)[0].NumericValue);
        d.ShowExtendedStatistics=true;Assert.Empty(d.GetCalculatedValues(ts));d.Recalculate(b);Assert.Equal(22,d.GetCalculatedValues(ts).Count);
        d.TrimFraction=.25m;Assert.Empty(d.GetCalculatedValues(ts));d.RecalculateRange(b,b[1].Timestamp,ts);
        Assert.Equal(b.Count-1,d.GetCalculatedValues(ts)[0].NumericValue);
        d.TrimFraction=.10m;Assert.Empty(d.GetCalculatedValues(ts));
        d.ShowExtendedStatistics=false;d.RecalculateRange(b,b[1].Timestamp,ts);
        d.DataMode=DistributionDataMode.LogReturn;Assert.Empty(d.GetCalculatedValues(ts));
    }

    [Fact]
    public void ExtendedEmptyOrOverflowAfterSuccessClearsEveryRead()
    {
        var b=MakeWavyCandles(20);
        using var d=new DistributionRangeObject(new(b[0].Timestamp,1m),new(b[^1].Timestamp,1m)){ShowExtendedStatistics=true,DataMode=DistributionDataMode.Price};
        d.Recalculate(b); Assert.NotEmpty(d.GetCalculatedValues(b[^1].Timestamp));
        d.Recalculate(Array.Empty<CoreCandleData>()); Assert.Empty(d.GetCalculatedValues(b[^1].Timestamp));
        d.Recalculate(b); var extreme=new CoreCandleData(b[0].Timestamp,decimal.MaxValue,decimal.MaxValue,decimal.MaxValue,decimal.MaxValue,1000);
        Assert.Throws<OverflowException>(()=>d.Recalculate(new[]{extreme}));
        Assert.Empty(d.GetCalculatedValues(b[^1].Timestamp));
        d.Recalculate(b); Assert.NotEmpty(d.GetCalculatedValues(b[^1].Timestamp));
    }

    [Fact]
    public void ExtendedRefreshDragAndDraft_DoNotLeakStaleResults()
    {
        var b = MakeWavyCandles(65);
        using var obj = new DistributionRangeObject(new(b[0].Timestamp, 1m), new(b[^1].Timestamp, 2m)) { ShowExtendedStatistics = true };
        obj.Recalculate(b); var first = obj.GetCalculatedValues(b[^1].Timestamp);
        b[18] = b[18] with { Close = b[18].Close + 40m }; obj.Recalculate(b);
        Assert.NotEqual(first[9].NumericValue, obj.GetCalculatedValues(b[^1].Timestamp)[9].NumericValue);
        var draft = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DistributionSettingsDraft(obj) { PresetIndex = 2 };
        Assert.Equal(DistributionOverlayFlags.None, obj.OverlayFlags);
        draft.Trim = .2m; Assert.Equal(0, draft.PresetIndex); Assert.True(draft.Tails); draft.Commit(obj);
        Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp)); obj.Recalculate(b); Assert.Equal(22, obj.GetCalculatedValues(b[^1].Timestamp).Count);
        DrawingRecalculation.AfterMoveFrame(obj,b); Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp)); obj.Recalculate(b);
        obj.Dispose(); obj.TrimFraction=.3m; Assert.Equal(.2m,obj.TrimFraction); Assert.Empty(obj.GetCalculatedValues(b[^1].Timestamp));
    }

#if !DEBUG
    [Fact]
    public void ReleaseExtendedDrawing_R6ComputationsAndWarmedNativePaths()
    {
        var start = new DateTime(2020,1,1,0,0,0,DateTimeKind.Utc);
        var bars = Enumerable.Range(0,2000).Select(i => {decimal x=100m+i%37+i/1000m; return new CoreCandleData(start.AddDays(i),x,x,x,x,1000);}).ToList();
        using var obj = new DistributionRangeObject(new(bars[0].Timestamp,100m),new(bars[^1].Timestamp,130m))
            { ShowExtendedStatistics=true, OverlayFlags=DistributionRangeParameters.OverlayMask };
        using var bitmap = new SKBitmap(800,600); using var canvas=new SKCanvas(bitmap);
        var tx = new LinearCoordinateTransform(start,bars[^1].Timestamp,90m,150m,800,600); var hit=new Point(400,300);
        void Force() { DrawingRecalculation.AfterMoveFrame(obj,bars); DrawingRecalculation.AfterMoveCompleted(obj,new DrawingCalculationContext(bars)); }
        for(int i=0;i<20;i++){Force();obj.Render(canvas,tx);obj.HitTest(hit,tx);}
        var spans = new double[100];
        for(int i=0;i<100;i++){long tick=System.Diagnostics.Stopwatch.GetTimestamp();Force();spans[i]=System.Diagnostics.Stopwatch.GetElapsedTime(tick).TotalMilliseconds;}
        Array.Sort(spans);
        // Forced recomputations invalidate the cached picture. Warm the unchanged hit path itself before measuring it.
        for (int i=0;i<20;i++) { obj.Render(canvas,tx); obj.HitTest(hit,tx); }
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) obj.Render(canvas,tx);
        long rendering=GC.GetAllocatedBytesForCurrentThread()-before; int hits=0;
        before=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<1000;i++) if(obj.HitTest(hit,tx)) hits++;
        long testing=GC.GetAllocatedBytesForCurrentThread()-before;
        _output.WriteLine($"Release D, forced=100, median={(spans[49]+spans[50])/2:R} ms, p95={spans[94]:R} ms; render1000={rendering} B; hit1000={testing} B; exact times(ms)={string.Join(",",spans.Select(x=>x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)))}");
        Assert.Equal(1000,hits); Assert.Equal(0,rendering); Assert.Equal(0,testing);
    }
#endif

    [Fact]
    public void CategoryAndBehaviorRegistry_ExposeDistributionRangeUnderCycles()
    {
        var categories = DrawingToolCategoryService.GetCategories();
        var cycles = categories.Single(c => c.NameKey == "DrawCat_Cycles");
        var toolInfo = cycles.Tools.SingleOrDefault(t => t.Tool == DrawingTool.DistributionRange);

        Assert.NotNull(toolInfo);
        Assert.Equal("DrawTool_DistributionRange", toolInfo!.NameKey);

        var behavior = DrawingToolBehaviorRegistry.GetBehavior(DrawingTool.DistributionRange);
        Assert.IsType<DistributionRangeBehavior>(behavior);
        Assert.Equal(2, behavior!.RequiredSteps);
        Assert.False(behavior.FinishesOnRelease);
    }

    [Fact]
    public void PointsReversal_ProducesIdenticalResultAndCalculatedValues()
    {
        var candles = MakeWavyCandles(40);
        var p1 = new ChartPoint(candles[5].Timestamp, candles[5].Close);
        var p2 = new ChartPoint(candles[35].Timestamp, candles[35].Close);

        using var forward = new DistributionRangeObject(p1, p2);
        using var backward = new DistributionRangeObject(p2, p1);
        forward.Recalculate(candles);
        backward.Recalculate(candles);

        Assert.Equal(forward.CachedResult.SampleCount, backward.CachedResult.SampleCount);
        Assert.Equal(forward.CachedResult.Mean, backward.CachedResult.Mean);
        Assert.Equal(forward.CachedResult.Skewness, backward.CachedResult.Skewness);
        Assert.Equal(forward.CachedResult.ExcessKurtosis, backward.CachedResult.ExcessKurtosis);
        Assert.Equal(
            forward.GetCalculatedValues(candles[10].Timestamp),
            backward.GetCalculatedValues(candles[10].Timestamp));
    }

    [Fact]
    public void HitTest_MatchesRangeBoundsAndToleranceOnly()
    {
        var candles = MakeWavyCandles(40);
        var transform = MakeTransform();
        var p1 = new ChartPoint(candles[5].Timestamp, 90m);
        var p2 = new ChartPoint(candles[25].Timestamp, 110m);
        using var obj = new DistributionRangeObject(p1, p2);
        obj.Recalculate(candles);

        double x1 = transform.ChartToScreen(p1).X;
        double x2 = transform.ChartToScreen(p2).X;
        double midX = (x1 + x2) * 0.5;

        Assert.True(obj.HitTest(new Point(midX, 300), transform));
        Assert.True(obj.HitTest(new Point(x1 - 3, 300), transform, tolerance: 5));
        Assert.False(obj.HitTest(new Point(x1 - 15, 300), transform, tolerance: 5));
        Assert.False(obj.HitTest(new Point(midX, 700), transform, tolerance: 5));

        obj.IsVisible = false;
        Assert.False(obj.HitTest(new Point(midX, 300), transform));
    }

    [Theory]
    [InlineData(DistributionDataMode.LogReturn, DistributionDisplayStyle.Histogram, false)]
    [InlineData(DistributionDataMode.LogReturn, DistributionDisplayStyle.HistogramWithCurve, false)]
    [InlineData(DistributionDataMode.LogReturn, DistributionDisplayStyle.HorizontalPriceProfile, false)]
    [InlineData(DistributionDataMode.Price, DistributionDisplayStyle.HorizontalPriceProfile, false)]
    [InlineData(DistributionDataMode.Price, DistributionDisplayStyle.HorizontalPriceProfile, true)]
    public void Render_AcrossModesAndNarrowViewport_DoesNotThrow(
        DistributionDataMode mode,
        DistributionDisplayStyle style,
        bool rtl)
    {
        var candles = MakeWavyCandles(40);
        using var obj = new DistributionRangeObject(
            new ChartPoint(candles[2].Timestamp, candles[2].Close),
            new ChartPoint(candles[35].Timestamp, candles[35].Close))
        {
            DataMode = mode,
            DisplayStyle = style,
            RightToLeft = rtl,
            IsSelected = true
        };
        obj.Recalculate(candles);

        // Standard viewport
        using (var bmp = new SKBitmap(800, 600))
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.ClipRect(new SKRect(0, 0, 800, 600));
            obj.Render(canvas, MakeTransform(800, 600));
        }

        // Narrow viewport guard (label box leaves < MinPlotHeightPx)
        using (var tinyBmp = new SKBitmap(400, 48))
        using (var tinyCanvas = new SKCanvas(tinyBmp))
        {
            tinyCanvas.ClipRect(new SKRect(0, 0, 400, 48));
            obj.Render(tinyCanvas, MakeTransform(400, 48));
        }
    }

    [Fact]
    public async Task RenderAndDispose_ConcurrentSafety_DoesNotThrow()
    {
        var candles = MakeWavyCandles(40);
        var obj = new DistributionRangeObject(
            new ChartPoint(candles[1].Timestamp, 95m),
            new ChartPoint(candles[30].Timestamp, 115m));
        obj.Recalculate(candles);
        var transform = MakeTransform();

        Task renderTask = Task.Run(() =>
        {
            using var bmp = new SKBitmap(640, 480);
            using var canvas = new SKCanvas(bmp);
            for (int i = 0; i < 40; i++)
            {
                obj.Render(canvas, transform);
            }
        });

        Task disposeTask = Task.Run(() => obj.Dispose());
        await Task.WhenAll(renderTask, disposeTask);
        obj.Dispose(); // Double-dispose safe
    }

    [Fact]
    public void TranslateBars_AndLockRange_PreserveBarCountAndRespectAfterMoveFrameExclusion()
    {
        var candles = MakeWavyCandles(40);
        using var obj = new DistributionRangeObject(
            new ChartPoint(candles[5].Timestamp, 100m),
            new ChartPoint(candles[15].Timestamp, 110m))
        {
            LockRange = true
        };
        obj.Recalculate(candles);
        Assert.Equal(11, obj.RangeBars);
        Assert.True(BarLockedTranslation.IsBarLocked(obj));

        Assert.True(BarLockedTranslation.TryTranslate(obj, candles[5].Timestamp, candles[8].Timestamp, candles));
        Assert.Equal(candles[8].Timestamp, obj.Points[0].Time);
        Assert.Equal(candles[18].Timestamp, obj.Points[1].Time);

        // AfterMoveFrame excludes heavy DistributionRangeObject recomputation
        decimal? beforeMean = obj.CachedResult.Mean;
        DrawingRecalculation.AfterMoveFrame(obj, candles);
        Assert.Equal(beforeMean, obj.CachedResult.Mean);

        // AfterMoveCompleted recalculates
        DrawingRecalculation.AfterMoveCompleted(obj, new DrawingCalculationContext(candles));
        Assert.Equal(11, obj.RangeBars);
        Assert.NotEqual(beforeMean, obj.CachedResult.Mean);
    }

    [Fact]
    public void DrawingDocumentCodec_RoundTrip_PreservesAllDistributionRangeProperties()
    {
        var candles = MakeWavyCandles(40);
        var manager = new ChartObjectManager();
        var dist = new DistributionRangeObject(
            new ChartPoint(candles[3].Timestamp, candles[3].Close),
            new ChartPoint(candles[28].Timestamp, candles[28].Close))
        {
            DataMode = DistributionDataMode.Price,
            PriceSource = PriceType.Weighted,
            DisplayStyle = DistributionDisplayStyle.HorizontalPriceProfile,
            BinningRule = DistributionBinningRule.FixedCount,
            FixedBinCount = 14,
            ReferenceDistribution = ReferenceDistributionType.Gev,
            OverrideStudentTDegreesOfFreedom = true,
            StudentTDegreesOfFreedom = 7.5m,
            GevShapeParameter = -0.25m,
            BandwidthMultiplier = 1.5,
            IncludeKde = false,
            ShowStatsLabel = false,
            PlotHeightRatio = 0.60,
            RightToLeft = true,
            LockRange = true,
            FillOpacity = 25,
            BarOpacity = 0.55,
            BarColor = Color.Parse("#FF5722"),
            KdeColor = Color.Parse("#4CAF50"),
            ReferenceCurveColor = Color.Parse("#9C27B0")
        };
        dist.Recalculate(candles);
        manager.AddObject(dist);

        var state = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("DIST", TimeframeType.Daily), revision: 1L);
        string json = DrawingDocumentCodec.SerializeToJson(state);
        DrawingDocumentState restoredState = DrawingDocumentCodec.DeserializeFromJson(json);
        using var materialized = DrawingDocumentCodec.Materialize(restoredState);

        var restored = Assert.IsType<DistributionRangeObject>(
            Assert.Single(materialized.Objects[ChartDrawingContextType.Standard]));

        Assert.Equal(ChartObjectType.DistributionRange, restored.Type);
        Assert.Equal(DistributionDataMode.Price, restored.DataMode);
        Assert.Equal(PriceType.Weighted, restored.PriceSource);
        Assert.Equal(DistributionDisplayStyle.HorizontalPriceProfile, restored.DisplayStyle);
        Assert.Equal(DistributionBinningRule.FixedCount, restored.BinningRule);
        Assert.Equal(14, restored.FixedBinCount);
        Assert.Equal(ReferenceDistributionType.Gev, restored.ReferenceDistribution);
        Assert.True(restored.OverrideStudentTDegreesOfFreedom);
        Assert.Equal(7.5m, restored.StudentTDegreesOfFreedom);
        Assert.Equal(-0.25m, restored.GevShapeParameter);
        Assert.Equal(1.5, restored.BandwidthMultiplier);
        Assert.False(restored.IncludeKde);
        Assert.False(restored.ShowStatsLabel);
        Assert.Equal(0.60, restored.PlotHeightRatio);
        Assert.True(restored.RightToLeft);
        Assert.True(restored.LockRange);
        Assert.Equal(25, restored.FillOpacity);
        Assert.Equal(0.55, restored.BarOpacity);
        Assert.Equal(Color.Parse("#FF5722"), restored.BarColor);
        Assert.Equal(Color.Parse("#4CAF50"), restored.KdeColor);
        Assert.Equal(Color.Parse("#9C27B0"), restored.ReferenceCurveColor);
    }

    private static DistributionRangeObject Followup2Object(DateTime a, DateTime b, bool extended = true)
        => new(new ChartPoint(a, 110m), new ChartPoint(b, 120m))
        {
            ShowExtendedStatistics = extended,
            IncludeKde = false,
            ReferenceDistribution = ReferenceDistributionType.None
        };

    private sealed class Followup2RecordingList(CoreCandleData[] bars) : IReadOnlyList<CoreCandleData>
    {
        public List<int> Reads { get; } = new();
        public int CountReads { get; private set; }
        public int EnumerationCount { get; private set; }
        public int Count { get { CountReads++; return bars.Length; } }
        public CoreCandleData this[int index] { get { Reads.Add(index); return bars[index]; } }
        public IEnumerator<CoreCandleData> GetEnumerator()
        {
            EnumerationCount++;
            return ((IEnumerable<CoreCandleData>)bars).GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Followup2RejectsDescendingBeforePendingSnapAndRetainsPending(bool settingsRoute, bool reverseAnchors)
    {
        var bars = Enumerable.Range(0, 5).Select(i => new CoreCandleData(
            BaseTime.AddDays(i), 100m+i, 100m+i, 100m+i, 100m+i, 1000)).ToArray();
        DateTime a = bars[reverseAnchors ? 4 : 3].Timestamp, b = bars[reverseAnchors ? 3 : 4].Timestamp;
        using var d = Followup2Object(a, b);
        d.Recalculate(bars);
        Assert.Equal(22, d.GetCalculatedValues(b).Count);
        d.TrackMainVisibleStart = settingsRoute;
        d.RangeBars = 3;
        d.RangeBars = 2;
        var original = d.Points.ToArray();
        void Snap(DistributionRangeObject obj, IReadOnlyList<CoreCandleData> input)
        {
            if (settingsRoute) ((IMainVisibleStartFrameTool)obj).ApplyPendingRangeBarsSnap(input);
            else obj.Recalculate(input);
        }

        var trace = new Followup2RecordingList(bars.Reverse().ToArray());
        Assert.Throws<ArgumentException>(() => Snap(d, trace));
        Assert.Equal(new[] { 1, 0 }, trace.Reads);
        Assert.Equal(original, d.Points.ToArray());
        Assert.Equal(2, d.RangeBars);
        Assert.Empty(d.GetCalculatedValues(b));
        Assert.Equal(0, d.CachedResult.SampleCount);

        var corrected = bars.Take(4).Append(bars[3] with
        {
            Timestamp = bars[3].Timestamp.AddHours(12),
            Open = 140m, High = 140m, Low = 140m, Close = 140m
        }).Append(bars[4]).ToArray();
        using var fresh = Followup2Object(a, b);
        fresh.TrackMainVisibleStart = settingsRoute;
        fresh.RangeBars = 2;
        Snap(d, corrected);
        Snap(fresh, corrected);
        Assert.Equal(fresh.Points.ToArray(), d.Points.ToArray());
        Assert.Equal(bars[3].Timestamp.AddHours(12), d.Points[reverseAnchors ? 0 : 1].Time);
        Assert.Equal(original.Select(p => p.Price), d.Points.Select(p => p.Price));
        d.Recalculate(corrected);
        fresh.Recalculate(corrected);
        Assert.Equal(fresh.GetCalculatedValues(b).ToArray(), d.GetCalculatedValues(b).ToArray());
        Assert.Equal(1m, d.GetCalculatedValues(b)[0].NumericValue);
    }

    [Fact]
    public void Followup2PendingSnapAcceptsDuplicatesAndPreservesLegacySearch()
    {
        var bars = new[]
        {
            new CoreCandleData(BaseTime, 100, 100, 100, 100, 1000),
            new CoreCandleData(BaseTime.AddDays(1), 102, 102, 102, 102, 1000),
            new CoreCandleData(BaseTime.AddDays(1), 107, 107, 107, 107, 1000),
            new CoreCandleData(BaseTime.AddDays(2), 105, 105, 105, 105, 1000),
            new CoreCandleData(BaseTime.AddDays(3), 109, 109, 109, 109, 1000)
        };
        using var d = Followup2Object(bars[0].Timestamp, bars[^1].Timestamp);
        using var legacy = Followup2Object(bars[0].Timestamp, bars[^1].Timestamp, false);
        d.RangeBars = legacy.RangeBars = 3;
        d.Recalculate(bars);
        legacy.Recalculate(bars);
        Assert.Equal(bars[2].Timestamp, d.Points[1].Time);
        Assert.Equal(legacy.Points.ToArray(), d.Points.ToArray());
        Assert.Equal(3, d.RangeBars);
        Assert.Equal(2m, d.GetCalculatedValues(bars[^1].Timestamp)[0].NumericValue);
        Assert.Equal(legacy.GetCalculatedValues(bars[^1].Timestamp).ToArray(),
            d.GetCalculatedValues(bars[^1].Timestamp).Take(9).ToArray());

        legacy.RangeBars = 4;
        // The ordinary path does not gain the extended-only chronological rejection.
        var ordinaryTrace = new Followup2RecordingList(bars.Reverse().ToArray());
        legacy.Recalculate(ordinaryTrace);
        Assert.Equal(2, ordinaryTrace.Reads[0]);
    }

    [Fact]
    public void Followup2BudgetReachesExtendedCoreAndCacheDoesNotCrossLimits()
    {
        decimal[] prices = [100,101,104,99,105,102,108,103,110,102,107,105,114,102,107,109];
        var bars = prices.Select((v, i) => new CoreCandleData(BaseTime.AddDays(i), v,v,v,v,1000)).ToArray();
        DateTime a = bars[0].Timestamp, b = bars[^1].Timestamp;
        using var d = Followup2Object(a, b);
        d.DataMode = DistributionDataMode.Price;
        var p = d.GetParameters();

        foreach (int? budget in new int?[] { null, 0, 0, 1, null })
        {
            Assert.True(DeferredComputationRecalculator.TryRecalculate(d, new DrawingCalculationContext(bars, MaxDslExecutionOps: budget)));
            var core = DistributionRangeExtendedCalculator.CalculateExtended(bars, a, b, p, operationLimit: budget);
            var color = new IndicatorColor(d.Color.A, d.Color.R, d.Color.G, d.Color.B);
            var rows = StockAnalyzer.Core.Drawing.Values.DistributionRangeValues.FromResult(core, p, color);
            Assert.Equal(rows.ToArray(), d.GetCalculatedValues(b).ToArray());
            var robust = rows.Where(r => r.Key is "HuberLocation" or "BiweightLocation").ToArray();
            Assert.Equal(2, robust.Length);
            if (budget == null) Assert.All(robust, r => Assert.NotNull(r.NumericValue));
            else Assert.All(robust, r => { Assert.Null(r.NumericValue); Assert.Equal("Domain N/A", r.FormattedText); });
            var prior = d.GetCalculatedValues(b);
            DeferredComputationRecalculator.TryRecalculate(d, new DrawingCalculationContext(bars, MaxDslExecutionOps: budget));
            Assert.Same(prior, d.GetCalculatedValues(b));
            d.Color = d.Color == Colors.Red ? Colors.Blue : Colors.Red;
            var changed = d.GetCalculatedValues(b);
            Assert.Equal(prior.Select(r => r.NumericValue), changed.Select(r => r.NumericValue));
            Assert.Equal(prior.Select(r => r.FormattedText), changed.Select(r => r.FormattedText));
        }

        using var smallFirst = Followup2Object(a, b);
        smallFirst.DataMode = DistributionDataMode.Price;
        Assert.True(DeferredComputationRecalculator.TryRecalculate(smallFirst, new DrawingCalculationContext(bars, MaxDslExecutionOps: 0)));
        Assert.All(smallFirst.GetCalculatedValues(b).Where(r => r.Key is "HuberLocation" or "BiweightLocation"),
            r => Assert.Null(r.NumericValue));
        smallFirst.Recalculate(bars);
        Assert.All(smallFirst.GetCalculatedValues(b).Where(r => r.Key is "HuberLocation" or "BiweightLocation"),
            r => Assert.NotNull(r.NumericValue));

        using var legacy = Followup2Object(a, b, false);
        legacy.DataMode = DistributionDataMode.Price;
        legacy.Recalculate(bars);
        var ordinary = legacy.GetCalculatedValues(b).ToArray();
        Assert.Equal(9, ordinary.Length);
        Assert.True(DeferredComputationRecalculator.TryRecalculate(legacy, new DrawingCalculationContext(bars, MaxDslExecutionOps: 0)));
        Assert.Equal(ordinary, legacy.GetCalculatedValues(b).ToArray());
    }

    [Theory]
    [InlineData(DistributionDataMode.LogReturn)]
    [InlineData(DistributionDataMode.SimpleReturn)]
    public void Followup2StaticReturnProfileBannerRemainsOutsideReady(DistributionDataMode mode)
    {
        var bars = Enumerable.Range(0, 12).Select(i =>
        {
            decimal v = 100 + ((i+1)*7)%13;
            return new CoreCandleData(BaseTime.AddDays(i), v,v,v,v,1000);
        }).ToArray();
        DateTime a = bars[1].Timestamp, b = bars[10].Timestamp;
        using var ordinary = Followup2Object(a, b, false);
        using var d = Followup2Object(a, b);
        ordinary.DataMode = d.DataMode = mode;
        ordinary.ShowStatsLabel = d.ShowStatsLabel = false;
        var transform = new LinearCoordinateTransform(bars[0].Timestamp, bars[^1].Timestamp, 90m, 150m, 800, 300);

        byte[] Render(DistributionRangeObject obj)
        {
            using var bmp = new SKBitmap(800, 300);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Transparent);
            obj.Render(canvas, transform);
            canvas.Flush();
            return bmp.Bytes;
        }
        ordinary.DisplayStyle = DistributionDisplayStyle.HistogramWithCurve;
        byte[] noBanner = Render(ordinary);
        ordinary.DisplayStyle = d.DisplayStyle = DistributionDisplayStyle.HorizontalPriceProfile;
        byte[] banner = Render(ordinary);
        Assert.False(noBanner.SequenceEqual(banner));
        void AssertOnlyBanner()
        {
            Assert.Empty(d.GetCalculatedValues(b));
            Assert.True(banner.SequenceEqual(Render(d)), "Static incompatibility banner differs from ordinary return profile.");
        }
        AssertOnlyBanner();
        d.Recalculate(bars);
        Assert.Equal(22, d.GetCalculatedValues(b).Count);
        byte[] ready = Render(d);
        Assert.False(noBanner.SequenceEqual(ready));
        d.TrimFraction = .2m;
        AssertOnlyBanner();
        d.Recalculate(bars);
        DrawingRecalculation.AfterMoveFrame(d, bars);
        var input = new Followup2RecordingList(bars);
        d.Recalculate(input);
        Assert.Equal(0, input.CountReads);
        Assert.Empty(input.Reads);
        Assert.Equal(0, input.EnumerationCount);
        AssertOnlyBanner();
        DrawingRecalculation.AfterMoveCompleted(d, new DrawingCalculationContext(bars));
        Assert.Equal(22, d.GetCalculatedValues(b).Count);
        Assert.True(ready.SequenceEqual(Render(d)));
        d.DisplayStyle = DistributionDisplayStyle.HistogramWithCurve;
        d.TrimFraction = .3m;
        Assert.True(noBanner.SequenceEqual(Render(d)));
        d.DisplayStyle = DistributionDisplayStyle.HorizontalPriceProfile;
        d.DataMode = DistributionDataMode.Price;
        Assert.True(noBanner.SequenceEqual(Render(d)));
    }

    [Fact]
    public void ReferenceLineMode_DefaultsZero_OmitsDefaultOnSave_AndRendersInsideReturnPlotOnly()
    {
        var candles = MakeWavyCandles(60);
        using var obj = new DistributionRangeObject(new(candles[0].Timestamp, 100m), new(candles[^1].Timestamp, 100m));
        Assert.Equal(DistributionReferenceLineMode.Zero, obj.ReferenceLineMode);
        var defaultParams = DrawingDocumentCodec.ExtractParameters(obj);
        Assert.False(defaultParams.ContainsKey("referenceLineMode"));
        Assert.False(defaultParams.ContainsKey("metricLayout"));
        Assert.Equal(DistributionReferenceLineMode.Zero, StockAnalyzer.Core.Drawing.DrawingStoredOptions.ReadReferenceLineMode(defaultParams));

        obj.Recalculate(candles);
        var tx = MakeTransform(800, 600);
        byte[] RenderBytes(DistributionRangeObject d)
        {
            using var bmp = new SKBitmap(800, 600);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.White);
            d.Render(canvas, tx);
            return bmp.Bytes;
        }

        byte[] zeroBytes = RenderBytes(obj);
        obj.ReferenceLineMode = DistributionReferenceLineMode.None;
        byte[] noneBytes = RenderBytes(obj);
        obj.ReferenceLineMode = DistributionReferenceLineMode.Mean;
        byte[] meanBytes = RenderBytes(obj);

        Assert.False(zeroBytes.SequenceEqual(noneBytes));
        Assert.False(noneBytes.SequenceEqual(meanBytes));

        // Price mode skips out-of-range Zero reference line
        obj.DataMode = DistributionDataMode.Price;
        obj.Recalculate(candles);
        obj.ReferenceLineMode = DistributionReferenceLineMode.Zero;
        byte[] priceZero = RenderBytes(obj);
        obj.ReferenceLineMode = DistributionReferenceLineMode.None;
        byte[] priceNone = RenderBytes(obj);
        Assert.True(priceZero.SequenceEqual(priceNone));

        // Codec roundtrip preserves Mean and None, and restores Zero when missing
        obj.ReferenceLineMode = DistributionReferenceLineMode.Mean;
        var mgr = new ChartObjectManager();
        mgr.AddObject(obj);
        var doc = DrawingDocumentCodec.Capture(mgr, new DrawingDocumentKey("REFLINE", TimeframeType.Daily), revision: 1L);
        using var restoredMgr = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(doc)));
        var restored = Assert.IsType<DistributionRangeObject>(Assert.Single(restoredMgr.Objects[ChartDrawingContextType.Standard]));
        Assert.Equal(DistributionReferenceLineMode.Mean, restored.ReferenceLineMode);
    }

    [Fact]
    public void ExtendedMetricsDefaultOff_PreventsPlotDisappearance_AndDataTabKeepsHiddenMetrics()
    {
        var candles = MakeWavyCandles(60);
        using var obj = new DistributionRangeObject(new(candles[0].Timestamp, 100m), new(candles[^1].Timestamp, 100m))
        {
            ShowExtendedStatistics = true,
            BarColor = Colors.Blue,
            BarOpacity = 1.0
        };
        obj.Recalculate(candles);

        var tx = new LinearCoordinateTransform(candles[0].Timestamp, candles[^1].Timestamp, 80m, 130m, 800, 420);
        using var bmp = new SKBitmap(800, 420);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        obj.Render(canvas, tx);
        Assert.Contains(bmp.Pixels, p => p == SKColors.Blue || (p.Blue > p.Red + 40 && p.Blue > p.Green + 40));

        // Turn ALL 21 metrics ON -> height cap (+N more) still leaves room for histogram bars
        obj.MetricLayout = StockAnalyzer.Core.Drawing.Values.DistributionRangeValues.CanvasCatalog
            .Select(d => new MetricLayoutItemRecord { Key = d.Key, IsVisible = true })
            .ToList();
        canvas.Clear(SKColors.White);
        obj.Render(canvas, tx);
        Assert.Contains(bmp.Pixels, p => p.Blue > p.Red + 40 && p.Blue > p.Green + 40);

        // Turn ALL metrics OFF on canvas -> Data tab still returns all 22 rows
        obj.MetricLayout = StockAnalyzer.Core.Drawing.Values.DistributionRangeValues.CanvasCatalog
            .Select(d => new MetricLayoutItemRecord { Key = d.Key, IsVisible = false })
            .ToList();
        Assert.Equal(22, obj.GetCalculatedValues(candles[^1].Timestamp).Count);
    }

    [Fact]
    public void StatsPlacement_InsideTopUsesTwoPairGrid_OutsideHitTestsSafely_AndGuardsPreventGhostHits()
    {
        var candles = MakeWavyCandles(60);
        using var obj = new DistributionRangeObject(new(candles[22].Timestamp, 100m), new(candles[38].Timestamp, 100m));
        obj.Recalculate(candles);

        var defaults = DrawingDocumentCodec.ExtractParameters(obj);
        Assert.False(defaults.ContainsKey("statsPlacement"));
        Assert.False(defaults.ContainsKey("statsFontColorArgb"));
        Assert.False(defaults.ContainsKey("statsBackgroundColorArgb"));

        var rectField = typeof(DistributionRangeObject).GetField("_summaryRect", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        SKRect RenderRect(LinearCoordinateTransform tx, int width = 1600)
        {
            using var bmp = new SKBitmap(width, 600);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.White);
            canvas.ClipRect(new SKRect(0, 0, width, 600));
            obj.Render(canvas, tx);
            return (SKRect)rectField.GetValue(obj)!;
        }

        // Wide range (bars 22..38 -> width=512px >= 320px inside 1600px viewport, leaving 544px outer margin on each side)
        var wideTx = new LinearCoordinateTransform(candles[5].Timestamp, candles[55].Timestamp, 80m, 140m, 1600, 600);
        SKRect wideInside = RenderRect(wideTx);
        obj.StatsPlacement = StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideLeftTop;
        SKRect outsideLeft = RenderRect(wideTx);
        Assert.False(wideInside.IsEmpty);
        Assert.False(outsideLeft.IsEmpty);
        Assert.True(wideInside.Height < outsideLeft.Height);

        double leftX = wideTx.ChartToScreen(obj.Points[0]).X;
        double rightX = wideTx.ChartToScreen(obj.Points[1]).X;
        Assert.True(outsideLeft.Right <= leftX + 0.1);
        Assert.True(obj.HitTest(new Point(outsideLeft.MidX, outsideLeft.MidY), wideTx, 0));

        obj.StatsPlacement = StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightBottom;
        SKRect outsideRightBottom = RenderRect(wideTx);
        Assert.True(outsideRightBottom.Left >= rightX - 0.1);
        Assert.True(outsideRightBottom.Bottom >= 500f);
        Assert.True(obj.HitTest(new Point(outsideRightBottom.MidX, outsideRightBottom.MidY), wideTx, 0));

        // Outside placements stay outside the vertical line even when overflowing the viewport edge;
        // partial overhang stays left of rangeLeft and full overhang hides the box rather than relocating onto the chart.
        obj.StatsPlacement = StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideLeftTop;
        var tightLeftTx = new LinearCoordinateTransform(candles[20].Timestamp, candles[55].Timestamp, 80m, 140m, 900, 600);
        SKRect partialLeft = RenderRect(tightLeftTx, 900);
        double tightLeftX = tightLeftTx.ChartToScreen(obj.Points[0]).X;
        Assert.False(partialLeft.IsEmpty);
        Assert.True(partialLeft.Left < 0f);
        Assert.True(partialLeft.Right <= tightLeftX - DistributionRangeObject.PlotTopLabelMarginPx + 0.1);

        var hiddenOutsideLeftTx = new LinearCoordinateTransform(candles[22].Timestamp, candles[55].Timestamp, 80m, 140m, 900, 600);
        SKRect hiddenOutsideLeft = RenderRect(hiddenOutsideLeftTx, 900);
        Assert.True(hiddenOutsideLeft.IsEmpty);
        Assert.False(obj.HitTest(new Point(-10, 10), hiddenOutsideLeftTx, 0));

        obj.StatsPlacement = StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightTop;
        var hiddenOutsideRightTx = new LinearCoordinateTransform(candles[0].Timestamp, candles[38].Timestamp, 80m, 140m, 900, 600);
        SKRect hiddenOutsideRight = RenderRect(hiddenOutsideRightTx, 900);
        Assert.True(hiddenOutsideRight.IsEmpty);
        Assert.False(obj.HitTest(new Point(910, 10), hiddenOutsideRightTx, 0));

        // InsideTop stays centered and never pushes horizontally into the chart when range center is offscreen
        obj.StatsPlacement = StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.InsideTop;
        var offCenterInsideTx = new LinearCoordinateTransform(candles[36].Timestamp, candles[58].Timestamp, 80m, 140m, 900, 600);
        SKRect offCenterInside = RenderRect(offCenterInsideTx, 900);
        Assert.True(offCenterInside.IsEmpty || offCenterInside.Left < 0f);

        // Disabling ShowStatsLabel must clear _summaryRect immediately (no ghost hits outside the range)
        obj.ShowStatsLabel = false;
        SKRect hiddenRect = RenderRect(wideTx);
        Assert.True(hiddenRect.IsEmpty);
        Assert.False(obj.HitTest(new Point(outsideRightBottom.MidX, outsideRightBottom.MidY), wideTx, 0));

        // Re-enable and render completely off-screen left: box must clear and skip viewport-edge clamping
        obj.ShowStatsLabel = true;
        var offLeftTx = new LinearCoordinateTransform(candles[45].Timestamp, candles[^1].Timestamp, 80m, 140m, 900, 600);
        SKRect offRect = RenderRect(offLeftTx, 900);
        Assert.True(offRect.IsEmpty);
        Assert.False(obj.HitTest(new Point(10, 10), offLeftTx, 0));
    }

    [Fact]
    public void StatsColors_DefaultChartBackground_CustomColors_AndCodecDraftRoundTrip()
    {
        var candles = MakeWavyCandles(60);
        using var obj = new DistributionRangeObject(new(candles[0].Timestamp, 100m), new(candles[^1].Timestamp, 100m));
        obj.Recalculate(candles);
        var tx = MakeTransform(800, 600);

        byte[] SnapshotBytes()
        {
            using var bmp = new SKBitmap(800, 600);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.White);
            obj.Render(canvas, tx);
            return bmp.Bytes;
        }

        byte[] baseline = SnapshotBytes();
        var draft = new StockAnalyzer.Avalonia.ViewModels.Dialogs.DistributionSettingsDraft(obj)
        {
            StatsPlacement = StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightTop,
            StatsFontColorArgb = 0xFF1E293Bu,
            StatsBackgroundColorArgb = 0x40F8FAFCu
        };
        draft.Commit(obj);

        Assert.False(baseline.SequenceEqual(SnapshotBytes()));
        var mgr = new ChartObjectManager();
        mgr.AddObject(obj);
        var doc = DrawingDocumentCodec.Capture(mgr, new DrawingDocumentKey("STYLEDIST", TimeframeType.Daily), revision: 1L);
        using var restoredMgr = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(doc)));
        var restored = Assert.IsType<DistributionRangeObject>(Assert.Single(restoredMgr.Objects[ChartDrawingContextType.Standard]));
        Assert.Equal(StockAnalyzer.Core.Drawing.Values.RangeStatsBoxPlacement.OutsideRightTop, restored.StatsPlacement);
        Assert.Equal(0xFF1E293Bu, restored.StatsFontColorArgb);
        Assert.Equal(0x40F8FAFCu, restored.StatsBackgroundColorArgb);
    }
}
