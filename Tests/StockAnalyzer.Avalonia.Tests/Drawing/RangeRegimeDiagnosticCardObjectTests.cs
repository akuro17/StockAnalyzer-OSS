using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Behaviors;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Drawing.Values;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using Point = global::Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

/// <summary>The range regime diagnostic card (DSL expansion run D-8): the object around <see cref="RangeRegimeDiagnosticCardValues"/>.</summary>
[Collection("DrawingThemeContext State")]
public sealed class RangeRegimeDiagnosticCardObjectTests
{
    private static readonly DateTime BaseTime = new(2026, 1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new ChartObjectJsonConverter(), new AvaloniaColorJsonConverter(), new JsonStringEnumConverter() },
    };

#if !DEBUG
    [Fact]
    public void ReleaseCardR6ForcedAndUnchangedNativePaths()
    {
        DateTime start=new(2020,1,1,0,0,0,DateTimeKind.Utc);
        var bars=Enumerable.Range(0,2000).Select(i=>{decimal x=100m+i%37+i/1000m;return new CoreCandleData(start.AddDays(i),x,x,x,x,1000);}).ToList();
        using var card=Create(bars,0,1999);card.VisibleSections=RangeRegimeDiagnosticCardValues.SectionMask;
        using var bitmap=new SKBitmap(800,600);using var canvas=new SKCanvas(bitmap);
        var tx=new LinearCoordinateTransform(start,bars[^1].Timestamp,90m,150m,800,600);var hit=new Point(45,35);
        void Force(){DrawingRecalculation.AfterMoveFrame(card,bars);DrawingRecalculation.AfterMoveCompleted(card,new DrawingCalculationContext(bars));}
        for(int i=0;i<20;i++){Force();card.Render(canvas,tx);card.HitTest(hit,tx);}
        Assert.Equal(19,card.GetCalculatedValues(start).Count);
        var times=new double[100];
        for(int i=0;i<times.Length;i++){long t=System.Diagnostics.Stopwatch.GetTimestamp();Force();times[i]=System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds;}
        for(int i=0;i<20;i++){card.Render(canvas,tx);card.HitTest(hit,tx);}
        long before=GC.GetAllocatedBytesForCurrentThread();for(int i=0;i<1000;i++)card.Render(canvas,tx);
        long render=GC.GetAllocatedBytesForCurrentThread()-before;
        int hits=0;before=GC.GetAllocatedBytesForCurrentThread();for(int i=0;i<1000;i++)if(card.HitTest(hit,tx))hits++;
        long hitBytes=GC.GetAllocatedBytesForCurrentThread()-before;
        Array.Sort(times);_output.WriteLine($"Release G host={Environment.MachineName}, runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, 2000 D1 Holm all, warm20 forced100, median={(times[49]+times[50])/2:R} ms, p95={times[94]:R} ms, comparison=16.67ms, render1000={render} B hit1000={hitBytes} B, sorted={string.Join(",",times.Select(x=>x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)))}");
        Assert.Equal(1000,hits);Assert.Equal(0,render);Assert.Equal(0,hitBytes);
    }
#endif
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public RangeRegimeDiagnosticCardObjectTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData(true,0)] [InlineData(true,1)] [InlineData(false,0)] [InlineData(false,1)]
    public void ExplicitXHandlePreservesPriceDuringVerticalPointerExcursion(bool extended,int handle)
    {
        var b=MakeCandles(45);using var vm=new StockAnalyzer.Avalonia.ViewModels.ChartViewModel{Candles=b};
        var tx=new LinearCoordinateTransform(BaseTime,b[^1].Timestamp,70m,150m,800,600);
        using var card=Create(b,10,20);card.VisibleSections=extended?(RegimeCardSection)7:0;
        card.MoveAxisMode=DrawingMoveAxisMode.X;card.IsMoveAxisModeExplicit=true;
        vm.ObjectManager.AddObject(card);vm.ObjectManager.SelectObject(card.Id);card.Recalculate(b);
        var controller=new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(new MagnetSnapService(),new DialogService(),new SmartGuideService());
        controller.SetActiveObjectManager(vm.ObjectManager);
        Assert.True(vm.ObjectManager.HasExplicitMoveAxisMode(card.Id));
        Assert.Equal(DrawingMoveAxisMode.X,vm.ObjectManager.GetMoveAxisMode(card.Id));
        var p=tx.ChartToScreen(card.Points[handle]);var price=card.Points[handle].Price;var date=b[handle==0?12:22].Timestamp;
        var other = card.Points[1-handle];
        Assert.True(controller.TryHandleSelectionHandle(p,p,vm,tx));Assert.Equal(extended?19:10,card.GetCalculatedValues(date).Count);
        var moved=tx.ChartToScreen(new ChartPoint(date,price+7m));
        Assert.True(controller.HandleObjectDrag(moved,new StockAnalyzer.Avalonia.Views.Chart.ChartDataSnapshot(b),tx,0,0,modifiers:global::Avalonia.Input.KeyModifiers.Alt,allCandles:b,layerService:vm.LayerService));
        _output.WriteLine($"explicit X={card.IsMoveAxisModeExplicit} {card.MoveAxisMode} extended={extended} handle={handle} before={price:G29} after={card.Points[handle].Price:G29} date={card.Points[handle].Time:O}");
        Assert.Equal(date,card.Points[handle].Time);Assert.Equal(price,card.Points[handle].Price);
        Assert.Equal(other,card.Points[1-handle]);
        var tracked=new ObservedCandles(b);((RangeAnalysisObjectBase)card).Recalculate(tracked,100);((IRangeAnalysisDrawing)card).Recalculate(tracked);
        if(extended){Assert.Equal(0,tracked.Reads);Assert.Empty(card.GetCalculatedValues(date)); AssertSixRecalculationEntriesDoNotRead(card,b);}
        controller.HandlePointerReleased(vm,tx);
        Assert.Equal(other,card.Points[1-handle]);
        using var fresh=new RangeRegimeDiagnosticCardObject(card.Points[0],card.Points[1]){VisibleSections=card.VisibleSections};fresh.Recalculate(b);
        Assert.True(fresh.GetCalculatedValues(date).SequenceEqual(card.GetCalculatedValues(date)));
    }

    [Fact]
    public void CardGuiSavedOracleAtBothEvaluationDates()
    {
        DateTime start=new(2020,1,1,0,0,0,DateTimeKind.Utc);
        var bars=Enumerable.Range(0,2001).Select(i=>{decimal x=100m+i%37+i/1000m;return new CoreCandleData(start.AddDays(i),x,x,x,x,1000);}).ToList();
        using var card=Create(bars,0,2000);
        card.ApplySettings(365,RangeRegimeDiagnosticCardValues.SectionMask,StockAnalyzer.Core.MathUtils.MultipleTestingMethod.BenjaminiYekutieli);
        var manager=new ChartObjectManager();manager.AddObject(card);
        var doc=DrawingDocumentCodec.Capture(manager,new DrawingDocumentKey("GEXT",TimeframeType.Daily),revision:1);
        using var restored=DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(doc)));
        var copy=Assert.IsType<RangeRegimeDiagnosticCardObject>(Assert.Single(restored.Objects[ChartDrawingContextType.Standard]));
        foreach(int n in new[]{2000,2001})
        {
            var slice=bars.GetRange(0,n);card.Recalculate(slice);copy.Recalculate(slice);
            var rows=card.GetCalculatedValues(slice[^1].Timestamp);Assert.Equal(n==2000?19:20,rows.Count);
            Assert.True(rows.SequenceEqual(copy.GetCalculatedValues(slice[^1].Timestamp)));
            _output.WriteLine("G_GUI_ORACLE "+JsonSerializer.Serialize(new {n,values=rows.Select(v=>new{key=v.Key,label=v.Label,value=v.NumericValue,text=v.FormattedText})}));
        }
    }

    [Theory]
    [InlineData(0,false)] [InlineData(1,false)] [InlineData(0,true)] [InlineData(1,true)]
    public void DefaultXyHandleRemainsIdenticalToOrdinaryCardOnSamePhysicalInput(int handle,bool vertical)
    {
        var bars=MakeCandles(45);
        var tx=new LinearCoordinateTransform(BaseTime,bars[^1].Timestamp,70m,150m,800,600);
        var date=bars[handle==0?12:22].Timestamp;decimal original=bars[handle==0?10:20].Close;
        var moved=tx.ChartToScreen(new ChartPoint(date,original+(vertical?7:0)));
        decimal exactProjection=tx.ScreenToChart(moved).Price;
        ChartPoint[] Move(bool enabled)
        {
            using var vm=new StockAnalyzer.Avalonia.ViewModels.ChartViewModel {Candles=bars};
            using var card=Create(bars,10,20);card.VisibleSections=enabled?(RegimeCardSection)7:0;
            vm.ObjectManager.AddObject(card);vm.ObjectManager.SelectObject(card.Id);card.Recalculate(bars);
            var ctl=new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(new MagnetSnapService(),new DialogService(),new SmartGuideService());
            ctl.SetActiveObjectManager(vm.ObjectManager);
            var p=tx.ChartToScreen(card.Points[handle]);Assert.True(ctl.TryHandleSelectionHandle(p,p,vm,tx));
            Assert.Equal(enabled?19:10,card.GetCalculatedValues(date).Count);
            Assert.True(ctl.HandleObjectDrag(moved,new StockAnalyzer.Avalonia.Views.Chart.ChartDataSnapshot(bars),tx,0,0,modifiers:global::Avalonia.Input.KeyModifiers.Alt,allCandles:bars,layerService:vm.LayerService));
            ctl.HandlePointerReleased(vm,tx);
            return card.Points.ToArray();
        }
        var old=Move(false);var ext=Move(true);
        Assert.Equal(old,ext);Assert.Equal(date,ext[handle].Time);Assert.Equal(exactProjection,ext[handle].Price);
        Assert.NotEqual(original,ext[handle].Price);
        if(vertical)Assert.True(ext[handle].Price>original+6m);
        _output.WriteLine($"default XY handle={handle} vertical={vertical} original={original:G29} actual={ext[handle].Price:G29} exactLegacy={old[handle].Price:G29}");
    }

    [Theory]
    [InlineData(true,0)] [InlineData(true,1)] [InlineData(false,0)] [InlineData(false,1)]
    public void RealHandlesAndWholeMoveRespectCardPublication(bool extended, int handle)
    {
        var b=MakeCandles(45);
        using var vm=new StockAnalyzer.Avalonia.ViewModels.ChartViewModel { Candles=b };
        // XY at 0.125 price units per pixel: this horizontal move is exactly representable in both coordinate systems.
        var tx=new LinearCoordinateTransform(BaseTime,b[^1].Timestamp,70m,150m,800,640);
        var snapshot=new StockAnalyzer.Avalonia.Views.Chart.ChartDataSnapshot(b);
        using var obj=new RangeRegimeDiagnosticCardObject(new(b[10].Timestamp,100.25m),new(b[20].Timestamp,110.125m));obj.VisibleSections=extended?(RegimeCardSection)7:0;
        vm.ObjectManager.AddObject(obj);vm.ObjectManager.SelectObject(obj.Id);obj.Recalculate(b);
        var controller=new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(new MagnetSnapService(),new DialogService(),new StockAnalyzer.Avalonia.Services.Drawing.SmartGuideService());
        var p=tx.ChartToScreen(obj.Points[handle]);var price=obj.Points[handle].Price;var date=b[handle==0?12:22].Timestamp;
        Assert.True(controller.TryHandleSelectionHandle(p,p,vm,tx));
        Assert.Equal(extended?19:10,obj.GetCalculatedValues(date).Count);
        var moved=tx.ChartToScreen(new ChartPoint(date,price));
        Assert.True(controller.HandleObjectDrag(moved,snapshot,tx,0,0,modifiers:global::Avalonia.Input.KeyModifiers.Alt,allCandles:b,layerService:vm.LayerService));
        Assert.Equal(date,obj.Points[handle].Time);Assert.Equal(price,obj.Points[handle].Price);
        var observed=new ObservedCandles(b);
        ((RangeAnalysisObjectBase)obj).Recalculate(observed,12);((IRangeAnalysisDrawing)obj).Recalculate(observed);
        if(extended)Assert.Equal(0,observed.Reads);
        Assert.Equal(extended?0:10,obj.GetCalculatedValues(date).Count);
        controller.HandlePointerReleased(vm,tx);
        using var fresh=new RangeRegimeDiagnosticCardObject(obj.Points[0],obj.Points[1]){VisibleSections=obj.VisibleSections};
        fresh.Recalculate(b);Assert.Equal(fresh.GetCalculatedValues(date),obj.GetCalculatedValues(date));
        DrawingRecalculation.AfterMoveFrame(obj,b);obj.Recalculate(b);
        Assert.Equal(extended?0:10,obj.GetCalculatedValues(date).Count);
        DrawingRecalculation.AfterMoveCompleted(obj,new DrawingCalculationContext());obj.Recalculate(b);
        Assert.Equal(fresh.GetCalculatedValues(date),obj.GetCalculatedValues(date));
    }


    private void AssertSixRecalculationEntriesDoNotRead(RangeRegimeDiagnosticCardObject card,List<CoreCandleData> bars)
    {
        RangeAnalysisObjectBase baseEntry = card;
        IRangeAnalysisDrawing interfaceEntry = card;
        Action<IReadOnlyList<CoreCandleData>>[] entry =
        [
            x => card.Recalculate(x), x => card.Recalculate(x,0),
            x => baseEntry.Recalculate(x), x => baseEntry.Recalculate(x,0),
            x => interfaceEntry.Recalculate(x), x => interfaceEntry.Recalculate(x,0)
        ];
        for (int i=0;i<entry.Length;i++)
        {
            var tracked = new ObservedCandles(bars);
            entry[i](tracked);
            Assert.Equal(0,tracked.Reads);
            Assert.Empty(tracked.Accesses);
            Assert.Empty(card.GetCalculatedValues(BaseTime));
            _output.WriteLine($"drag entry {i}: Count/index reads={tracked.Reads}, enumeration prohibited");
        }
    }

    [Theory]
    [InlineData(false,false)] [InlineData(false,true)] [InlineData(true,false)] [InlineData(true,true)]
    public void RealControllerBodyPressMoveReleasePreservesAxesAndPublishesFreshResults(bool extended,bool xOnly)
    {
        var bars = MakeCandles(41);
        using var vm = new StockAnalyzer.Avalonia.ViewModels.ChartViewModel { Candles=bars,CurrentTool=DrawingTool.Pointer };
        var tx = new LinearCoordinateTransform(BaseTime,bars[^1].Timestamp,70m,150m,800,640);
        using var card = Create(bars,8,24);
        card.VisibleSections = extended ? (RegimeCardSection)7 : 0;
        if (xOnly) { card.MoveAxisMode=DrawingMoveAxisMode.X;card.IsMoveAxisModeExplicit=true; }
        vm.ObjectManager.AddObject(card);vm.ObjectManager.SelectObject(card.Id);card.Recalculate(bars);
        using var bitmap=new SKBitmap(800,640);using var canvas=new SKCanvas(bitmap);
        card.Render(canvas,tx);
        var panel=(SKRect)typeof(RangeRegimeDiagnosticCardObject).GetField("_panel",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(card)!;
        var pointer=new Point(panel.Left+20,panel.Top+20);
        Assert.True(card.HitTest(pointer,tx,0));
        var controller=new StockAnalyzer.Avalonia.Views.Chart.ChartInteractionController(new MagnetSnapService(),new DialogService(),new SmartGuideService());
        controller.SetActiveObjectManager(vm.ObjectManager);
        var old=card.Points.ToArray();
        var ready=card.GetCalculatedValues(BaseTime);
        Assert.True(controller.HandlePointerPressed(pointer,pointer,vm,tx,global::Avalonia.Input.KeyModifiers.None,1));
        Assert.Same(card,controller.DraggedObject);Assert.Equal(-1,controller.DraggedHandleIndex);
        Assert.Same(ready,card.GetCalculatedValues(BaseTime));
        var moved=new Point(pointer.X+60,pointer.Y+40);
        var timeDelta=tx.ScreenToChart(moved).Time-tx.ScreenToChart(pointer).Time;
        var priceDelta=tx.ScreenToChart(moved).Price-tx.ScreenToChart(pointer).Price;
        Assert.Equal(TimeSpan.FromDays(3),timeDelta);Assert.Equal(-5m,priceDelta);
        Assert.True(controller.HandleObjectDrag(moved,new StockAnalyzer.Avalonia.Views.Chart.ChartDataSnapshot(bars),tx,0,0,modifiers:global::Avalonia.Input.KeyModifiers.Alt,allCandles:bars,layerService:vm.LayerService));
        for(int i=0;i<2;i++)
        {
            Assert.Equal(old[i].Time.Add(timeDelta),card.Points[i].Time);
            Assert.Equal(old[i].Price+(xOnly?0m:priceDelta),card.Points[i].Price);
        }
        if(extended) AssertSixRecalculationEntriesDoNotRead(card,bars);
        controller.HandlePointerReleased(vm,tx);
        Assert.Null(controller.DraggedObject);Assert.Equal(-1,controller.DraggedHandleIndex);
        using var fresh=new RangeRegimeDiagnosticCardObject(card.Points[0],card.Points[1]) { VisibleSections=card.VisibleSections };
        fresh.Recalculate(bars);
        Assert.Equal(fresh.GetCalculatedValues(BaseTime),card.GetCalculatedValues(BaseTime));
        Assert.Equal(extended?19:10,card.GetCalculatedValues(BaseTime).Count);
        _output.WriteLine($"whole extended={extended} X={xOnly}, points {old[0].Time:O}/{old[0].Price:G29} {old[1].Time:O}/{old[1].Price:G29} -> {card.Points[0].Time:O}/{card.Points[0].Price:G29} {card.Points[1].Time:O}/{card.Points[1].Price:G29}; fresh rows={card.GetCalculatedValues(BaseTime).Count}");
    }

    [Fact]
    public void RealDeferredBudgetIsPartOfTheCalculationAndCacheKey()
    {
        var bars=MakeCandles(150);
        using var card=Create(bars);
        card.VisibleSections=(RegimeCardSection)7;
        var range=StatisticalRangeWindow.Resolve(bars,card.Points[0].Time,card.Points[1].Time);
        Assert.True(DeferredComputationRecalculator.TryRecalculate(card,new DrawingCalculationContext(bars,MaxDslExecutionOps:0)));
        var limited=card.GetCalculatedValues(BaseTime);
        var low=RangeRegimeDiagnosticCardValues.CalculateExtended(range,card.PeriodsPerYear,card.VisibleSections,card.PAdjustMethod,0);
        Assert.Equal(StockAnalyzer.Core.MathUtils.MathErrorCode.BudgetExceeded,low.Cells[5].KernelError);
        Assert.Equal(RangeRegimeDiagnosticCardValues.RowsExtended(low,limited[1].Color),limited);
        Assert.True(DeferredComputationRecalculator.TryRecalculate(card,new DrawingCalculationContext(bars)));
        var ordinary=card.GetCalculatedValues(BaseTime);
        var full=RangeRegimeDiagnosticCardValues.CalculateExtended(range,card.PeriodsPerYear,card.VisibleSections,card.PAdjustMethod);
        Assert.NotNull(full.Cells[5].Value);
        Assert.Equal(RangeRegimeDiagnosticCardValues.RowsExtended(full,ordinary[1].Color),ordinary);
        Assert.NotEqual(limited[15],ordinary[15]);
        Assert.Equal(limited.Where(x=>x.Key!="RegimePsr"),ordinary.Where(x=>x.Key!="RegimePsr"));
        Assert.True(DeferredComputationRecalculator.TryRecalculate(card,new DrawingCalculationContext(bars,MaxDslExecutionOps:0)));
        Assert.Equal(limited,card.GetCalculatedValues(BaseTime));
        _output.WriteLine($"Deferred 0: {limited[15]} vs default: {ordinary[15]} (both exact Core)");
    }

    [Fact]
    public void NonemptyNoOverlapAfterReadyClearsRowsAndDrawnPanelThenRecovers()
    {
        var bars=MakeCandles(150);
        using var card=Create(bars);
        card.VisibleSections=(RegimeCardSection)7;
        using var bitmap=new SKBitmap(900,600);using var canvas=new SKCanvas(bitmap);
        var tx=MakeTransform();
        card.Recalculate(bars);card.Render(canvas,tx);
        var ready=card.GetCalculatedValues(BaseTime);
        var panel=(SKRect)typeof(RangeRegimeDiagnosticCardObject).GetField("_panel",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(card)!;
        var hit=new Point(panel.Left+20,panel.Top+20);
        Assert.True(card.HitTest(hit,tx,0));Assert.NotEmpty(ready);
        var later=bars.Select(c=>c with {Timestamp=c.Timestamp.AddYears(1)}).ToList();
        card.Recalculate(later);card.Render(canvas,tx);
        Assert.Empty(card.GetCalculatedValues(BaseTime));Assert.False(card.HitTest(hit,tx,0));
        card.Recalculate(bars);card.Render(canvas,tx);
        Assert.Equal(ready,card.GetCalculatedValues(BaseTime));Assert.True(card.HitTest(hit,tx,0));
    }

    [Fact]
    public void DefinedCagrOverflowAfterReadyClearsRowsAndPanelThenRecovers()
    {
        var bars=MakeCandles(41);
        using var card=Create(bars,8,9);
        card.ApplySettings(4,(RegimeCardSection)7,StockAnalyzer.Core.MathUtils.MultipleTestingMethod.Holm);
        using var bitmap=new SKBitmap(800,640);using var canvas=new SKCanvas(bitmap);
        var tx=new LinearCoordinateTransform(BaseTime,bars[^1].Timestamp,70m,150m,800,640);
        card.Recalculate(bars);card.Render(canvas,tx);
        var ready=card.GetCalculatedValues(BaseTime);
        var panel=(SKRect)typeof(RangeRegimeDiagnosticCardObject).GetField("_panel",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(card)!;
        var hit=new Point(panel.Left+30,panel.Top+20);
        Assert.True(card.HitTest(hit,tx,0));Assert.NotEmpty(ready);
        var bad=bars.ToList();bad[8]=bad[8] with {Close=1m};bad[9]=bad[9] with {Close=100000000m};
        Assert.Throws<OverflowException>(()=>card.Recalculate(bad));
        card.Render(canvas,tx);
        Assert.Empty(card.GetCalculatedValues(BaseTime));Assert.False(card.HitTest(hit,tx,0));
        card.Recalculate(bars);card.Render(canvas,tx);
        Assert.Equal(ready,card.GetCalculatedValues(BaseTime));Assert.True(card.HitTest(hit,tx,0));
    }


    [Theory]
    [InlineData(0)] [InlineData(-1)]
    public void DefinedSortinoOverflowAtLastNonPositiveCloseClearsReadyPanelAndRecovers(int last)
    {
        var bars=MakeCandles(41);
        using var card=Create(bars,8,10);
        card.VisibleSections=(RegimeCardSection)7;
        using var bitmap=new SKBitmap(800,640);using var canvas=new SKCanvas(bitmap);
        var tx=new LinearCoordinateTransform(BaseTime,bars[^1].Timestamp,70m,150m,800,640);
        card.Recalculate(bars);card.Render(canvas,tx);
        var ready=card.GetCalculatedValues(BaseTime);
        var panel=(SKRect)typeof(RangeRegimeDiagnosticCardObject).GetField("_panel",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(card)!;
        var hit=new Point(panel.Left+25,panel.Top+20);
        Assert.True(card.HitTest(hit,tx,0));Assert.Equal(19,ready.Count);
        var bad=bars.ToList();bad[8]=bad[8] with {Close=1m};bad[9]=bad[9] with {Close=10000000000000000m};bad[10]=bad[10] with {Close=last};
        Assert.Throws<OverflowException>(()=>card.Recalculate(bad));
        card.Render(canvas,tx);
        Assert.Empty(card.GetCalculatedValues(BaseTime));Assert.False(card.HitTest(hit,tx,0));
        var valid=bars.ToList();valid[10]=valid[10] with {Close=last};
        card.Recalculate(valid);card.Render(canvas,tx);
        var rows=card.GetCalculatedValues(BaseTime);
        Assert.Equal(19,rows.Count);
        Assert.Equal(RangeRegimeDiagnosticCardValues.Calculate(RangeRegimeDiagnosticCardValues.Calculate(valid,8,10,252),rows[1].Color),rows.Take(10).ToArray());
        Assert.All(rows.Skip(10),v=>Assert.Equal("Domain N/A",v.FormattedText));
        Assert.True(card.HitTest(hit,tx,0));
        card.Recalculate(bars);card.Render(canvas,tx);
        Assert.Equal(ready,card.GetCalculatedValues(BaseTime));Assert.True(card.HitTest(hit,tx,0));
    }

    private sealed class ObservedCandles(IReadOnlyList<CoreCandleData> source) : IReadOnlyList<CoreCandleData>
    {
        public List<int> Accesses { get; } = [];
        public int Reads { get; private set; }
        public int Count { get { Reads++; return source.Count; } }
        public CoreCandleData this[int index] { get { Reads++; Accesses.Add(index);return source[index]; } }
        public IEnumerator<CoreCandleData> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void PreSearchCardGateWorksThroughBaseAndInterfaceWithoutTouchingDraggingInput()
    {
        var bars=MakeCandles(5);
        using var obj=Create(bars,3,4);obj.VisibleSections=(RegimeCardSection)7;
        RangeAnalysisObjectBase viaBase=obj;IRangeAnalysisDrawing viaInterface=obj;
        viaBase.Recalculate(bars);Assert.NotEmpty(obj.GetCalculatedValues(BaseTime));
        var descending=new ObservedCandles(bars.AsEnumerable().Reverse().ToArray());
        Assert.Throws<ArgumentException>(()=>viaBase.Recalculate(descending));
        Assert.DoesNotContain(2,descending.Accesses);Assert.Empty(obj.GetCalculatedValues(BaseTime));
        obj.Points[0]=At(bars,0);obj.Points[1]=At(bars,4);
        Assert.Throws<ArgumentException>(()=>viaInterface.Recalculate(descending,0));
        var duplicate=bars.ToList();duplicate[2]=duplicate[2] with {Timestamp=duplicate[1].Timestamp};
        obj.Points.Reverse();viaInterface.Recalculate(duplicate,0);
        Assert.Equal(5m,obj.GetCalculatedValues(BaseTime)[9].NumericValue);
        viaInterface.Recalculate([],0);Assert.Empty(obj.GetCalculatedValues(BaseTime));
        viaBase.Recalculate(null!);Assert.Empty(obj.GetCalculatedValues(BaseTime));
        var old=obj.Points[1];obj.Points.RemoveAt(1);viaBase.Recalculate(bars);Assert.Empty(obj.GetCalculatedValues(BaseTime));obj.Points.Add(old);
        viaInterface.Recalculate(bars,0);Assert.NotEmpty(obj.GetCalculatedValues(BaseTime));
        DrawingRecalculation.AfterMoveFrame(obj,bars);
        var observed=new ObservedCandles(bars);
        viaBase.Recalculate(observed,1234);viaInterface.Recalculate(observed);
        Assert.Equal(0,observed.Reads);Assert.Empty(obj.GetCalculatedValues(BaseTime));
        DrawingRecalculation.AfterMoveCompleted(obj,DrawingCalculationContext.Empty);viaBase.Recalculate(bars);
        Assert.NotEmpty(obj.GetCalculatedValues(BaseTime));
        obj.Points[0]=At(bars,3);obj.Points[1]=At(bars,4);
        obj.VisibleSections=0;viaBase.Recalculate(descending);Assert.Empty(obj.GetCalculatedValues(BaseTime));
        using var other=new GarchVolatilityConeObject(At(bars,3),At(bars,4));RangeAnalysisObjectBase untouched=other;
        untouched.Recalculate(descending);Assert.Empty(untouched.GetCalculatedValues(BaseTime));
        untouched.Recalculate(bars,123);var fromBase=untouched.GetCalculatedValues(BaseTime).ToArray();
        other.Recalculate(bars,123);Assert.Equal(fromBase,other.GetCalculatedValues(BaseTime));
    }

    [Fact]
    public void ExtendedDraftCodecColorInteriorAndPanelBounds()
    {
        var b=MakeCandles(200);using var obj=Create(b);obj.Recalculate(b);
        var vm=new StockAnalyzer.Avalonia.ViewModels.Dialogs.DrawingObjectSettingsViewModel(obj);var draft=vm.RegimeDraft!;
        draft.PresetIndex=3;draft.MethodIndex=1;draft.Annual=365; Assert.Equal(0,draft.PresetIndex);
        Assert.Equal(10,obj.GetCalculatedValues(BaseTime).Count);draft.Commit(obj);Assert.Empty(obj.GetCalculatedValues(BaseTime));
        obj.Recalculate(b);var first=obj.GetCalculatedValues(BaseTime);Assert.Equal(19,first.Count);
        draft.Commit(obj);obj.Recalculate(b);Assert.Same(first,obj.GetCalculatedValues(BaseTime));
        b[70]=b[70] with {Close=121m};obj.Recalculate(b);Assert.NotEqual(first[1],obj.GetCalculatedValues(BaseTime)[1]);
        obj.Color=global::Avalonia.Media.Colors.Red;var colored=obj.GetCalculatedValues(BaseTime);
        Assert.Equal(IndicatorColor.Gray,colored[0].Color);Assert.Equal(IndicatorColor.FromRgb(255,0,0),colored[10].Color);
        var manager=new ChartObjectManager();manager.AddObject(obj);
        var doc=DrawingDocumentCodec.Capture(manager,new DrawingDocumentKey("G",TimeframeType.Daily),revision:1);
        using var loaded=DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(doc)));
        var clone=Assert.IsType<RangeRegimeDiagnosticCardObject>(loaded.Objects[ChartDrawingContextType.Standard].Single());
        clone.Recalculate(b);Assert.Equal(colored,clone.GetCalculatedValues(BaseTime));
        using var bitmap=new SKBitmap(160,100);using var canvas=new SKCanvas(bitmap); var tx=MakeTransform();
        obj.Render(canvas,tx);
        var panel=(SKRect)typeof(RangeRegimeDiagnosticCardObject).GetField("_panel",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(obj)!;
        Assert.InRange(panel.Left,6,154);Assert.InRange(panel.Right,panel.Left,154);Assert.InRange(panel.Bottom,panel.Top,94);
        Assert.True(obj.HitTest(new(panel.Left,panel.Top),tx,0));Assert.False(obj.HitTest(new(panel.Right,panel.Bottom),tx,0));
        var font=typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.FontSize))!;
        var measured=typeof(RangeRegimeDiagnosticCardObject).GetField("_measuredSize",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
        float oldSize=DrawingThemeContext.FontSize;
        try
        {
            font.SetValue(null,oldSize+3);obj.Render(canvas,tx);Assert.Equal(oldSize+3,(float)measured.GetValue(obj)!);
            canvas.Save();canvas.Scale(1.25f);obj.Render(canvas,tx);canvas.Restore();
            var scale=typeof(RangeRegimeDiagnosticCardObject).GetField("_measuredScaleX",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            Assert.Equal(1.25f,(float)scale.GetValue(obj)!);
        }
        finally { font.SetValue(null,oldSize); }
        canvas.ClipRect(new SKRect(0,0,10,10));obj.Render(canvas,tx);Assert.False(obj.HitTest(new(7,7),tx,0));
        obj.Dispose();obj.VisibleSections=0;obj.Recalculate(b);Assert.Empty(obj.GetCalculatedValues(BaseTime));Assert.False(obj.HitTest(new(50,50),tx));
    }

    private static List<CoreCandleData> MakeCandles(int count)
    {
        var list = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            decimal close = 100m + (i * 0.2m) + Math.Round((decimal)(Math.Sin(i * 0.25) * 4.0) + (decimal)(Math.Cos(i * 1.7) * 0.8), 4);
            list.Add(new CoreCandleData(BaseTime.AddDays(i), close, close + 0.5m, close - 0.5m, close, 1000L + i));
        }

        return list;
    }

    private static LinearCoordinateTransform MakeTransform(int width = 900, int height = 600)
        => new(BaseTime, BaseTime.AddDays(170), 70m, 150m, width, height);

    private static ChartPoint At(List<CoreCandleData> candles, int index) => new(candles[index].Timestamp, candles[index].Close);

    private static RangeRegimeDiagnosticCardObject Create(List<CoreCandleData> candles, int first = 20, int last = 120)
        => new(At(candles, first), At(candles, last));

    private static SKColor[] Snapshot(IChartObject obj)
    {
        using var bitmap = new SKBitmap(900, 600);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Black);
        canvas.ClipRect(new SKRect(0, 0, 900, 600));
        obj.Render(canvas, MakeTransform());
        return bitmap.Pixels;
    }

    private static int CountNonBlack(IChartObject obj) => Snapshot(obj).Count(p => p != SKColors.Black);

    [Fact]
    public void Registration_ToolBehaviourCategoryAndEnums()
    {
        Assert.Equal(2, DrawingToolBehaviorRegistry.GetBehavior(DrawingTool.RangeRegimeDiagnosticCard)!.RequiredSteps);
        var algorithms = DrawingToolCategoryService.GetCategories().Single(c => c.NameKey == "DrawCat_Algorithms");
        Assert.Contains(algorithms.Tools, t => t.Tool == DrawingTool.RangeRegimeDiagnosticCard && t.NameKey == "DrawTool_RangeRegimeDiagnosticCard");
        Assert.Equal(DrawingTool.BootstrapConfidenceBand + 1, DrawingTool.RangeRegimeDiagnosticCard);
        Assert.Equal(ChartObjectType.BootstrapConfidenceBand + 1, ChartObjectType.RangeRegimeDiagnosticCard);
        Assert.Equal(ChartObjectType.RangeRegimeDiagnosticCard, new RangeRegimeDiagnosticCardObject().Type);
        Assert.IsAssignableFrom<IRangeAnalysisDrawing>(new RangeRegimeDiagnosticCardObject());
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public void LocaleKeys_ExistForTheToolAndItsParameter(string code)
    {
        string root = AppContext.BaseDirectory;
        while (root != null && !File.Exists(Path.Combine(root, "StockAnalyzer.Avalonia", "Resources", "Locales", $"{code}.json")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        Assert.NotNull(root);
        using var stream = File.OpenRead(Path.Combine(root!, "StockAnalyzer.Avalonia", "Resources", "Locales", $"{code}.json"));
        JsonElement locale = JsonDocument.Parse(stream).RootElement;
        foreach (string key in new[] { "DrawTool_RangeRegimeDiagnosticCard", "Param_PeriodsPerYear" })
        {
            Assert.True(locale.TryGetProperty(key, out JsonElement value) && !string.IsNullOrWhiteSpace(value.GetString()), $"[{code}] missing {key}");
        }
    }

    [Fact]
    public void Behavior_CreatesTwoAnchorsAndDoesNotCalculateWhilePlacing()
    {
        var candles = MakeCandles(200);
        var behavior = new RangeRegimeDiagnosticCardBehavior();

        using var obj = (RangeRegimeDiagnosticCardObject)behavior.CreateObject(At(candles, 20), candles);
        behavior.UpdatePoint(obj, 1, At(candles, 120), candles);

        Assert.Equal(2, obj.Points.Count);
        Assert.Equal(candles[120].Timestamp, obj.Points[1].Time);
        Assert.False(obj.Card.HasRange);
        Assert.Empty(obj.GetCalculatedValues(candles[120].Timestamp));
    }

    [Fact]
    public void Recalculate_ComputesTheCard_AndTheValuesAreTheOnesTheCatalogueGives()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        obj.PeriodsPerYear = 52;

        Assert.True(DeferredComputationRecalculator.TryRecalculate(obj, candles));

        Assert.Equal(101, obj.Card.RangeBars);
        IReadOnlyList<DrawingCalculatedValue> values = obj.GetCalculatedValues(candles[120].Timestamp);
        Assert.Equal("Ann: 52/yr", values[0].FormattedText);
        Assert.Same(values, obj.GetCalculatedValues(candles[120].Timestamp));   // cached while nothing changes

        // The GUI object and the headless catalogue entry share one definition: the same rows for the same anchors and options.
        Assert.True(DrawingValueCatalog.TryGet("RangeRegimeDiagnosticCard", out DrawingValueDescriptor descriptor));
        var anchors = new[] { new DrawingAnchor(candles[20].Timestamp, candles[20].Close), new DrawingAnchor(candles[120].Timestamp, candles[120].Close) };
        var request = new DrawingValueRequest(anchors, candles[120].Timestamp, candles[120].Close, IndicatorColor.Gray, new DrawingValueOptions { RegimeCardPeriodsPerYear = 52 }, candles);
        Assert.Equal(
            descriptor.Calculate(request).Select(v => (v.Key, v.Label, v.NumericValue, v.FormattedText)),
            values.Select(v => (v.Key, v.Label, v.NumericValue, v.FormattedText)));
    }

    [Fact]
    public void PeriodsPerYear_IsClampedAndPickedUpByTheNextRecalculation()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        obj.Recalculate(candles);
        Assert.Equal(252, obj.Card.PeriodsPerYear);

        obj.PeriodsPerYear = 5000;
        Assert.Equal(366, obj.PeriodsPerYear);
        obj.PeriodsPerYear = 0;
        Assert.Equal(1, obj.PeriodsPerYear);
        obj.PeriodsPerYear = 12;
        obj.Recalculate(candles);
        Assert.Equal(12, obj.Card.PeriodsPerYear);
        Assert.Equal(252, new RangeRegimeDiagnosticCardObject().PeriodsPerYear);
    }

    [Theory]
    [InlineData(365, 365)]
    [InlineData(0, 1)]
    [InlineData(5000, 366)]
    public void ChangedAnnualization_HidesStaleRowsAndPanel_UntilCompletion(int input, int effective)
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        var anchors = obj.Points.ToArray();
        var timestamp = candles[120].Timestamp;
        var bare = Snapshot(obj);
        obj.Recalculate(candles);
        var prior = obj.GetCalculatedValues(timestamp);
        Assert.Equal("Ann: 252/yr", prior[0].FormattedText);
        var previousPanel = Snapshot(obj);

        obj.PeriodsPerYear = input;
        Assert.Equal(effective, obj.PeriodsPerYear);
        Assert.Empty(obj.GetCalculatedValues(timestamp));
        Assert.True(bare.SequenceEqual(Snapshot(obj)));
        var transform = MakeTransform();
        Assert.False(obj.HitTest(new Point(transform.ChartToScreen(anchors[0]).X + 30, 40), transform, 0));

        DrawingRecalculation.AfterMoveCompleted(obj, new DrawingCalculationContext(candles));
        var rows = AssertFresh(candles, obj, effective);
        Assert.False(previousPanel.SequenceEqual(Snapshot(obj)));
        obj.PeriodsPerYear = effective;
        obj.PeriodsPerYear = input; // An equal clamped value must leave the ready cache alone.
        Assert.Same(rows, obj.GetCalculatedValues(timestamp));
        Assert.Equal(anchors, obj.Points);
    }

    [Fact]
    public void InteriorCloseCorrection_RefreshesRowsAndRenderedLines_WithoutMovingAnchors()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        obj.Recalculate(candles);
        var prior = obj.GetCalculatedValues(candles[120].Timestamp);
        var priorPanel = Snapshot(obj);
        var anchors = obj.Points.ToArray();
        var original = candles[70];
        candles[70] = original with { Close = original.High };

        DrawingRecalculation.AfterMoveCompleted(obj, new DrawingCalculationContext(candles));
        var rows = AssertFresh(candles, obj, 252);
        Assert.False(prior.SequenceEqual(rows));
        Assert.False(priorPanel.SequenceEqual(Snapshot(obj)));
        Assert.Equal(anchors, obj.Points);
    }

    private static IReadOnlyList<DrawingCalculatedValue> AssertFresh(List<CoreCandleData> candles, RangeRegimeDiagnosticCardObject obj, int periods)
    {
        var expected = RangeRegimeDiagnosticCardValues.Calculate(candles, 20, 120, periods);
        var color = obj.Color;
        var expectedRows = RangeRegimeDiagnosticCardValues.Calculate(expected, new IndicatorColor(color.A, color.R, color.G, color.B));
        var actual = obj.GetCalculatedValues(candles[120].Timestamp);
        Assert.Equal(10, actual.Count);
        Assert.Equal(expectedRows.ToArray(), actual.ToArray());
        Assert.Equal(RangeRegimeDiagnosticCardValues.Lines(expected), RangeRegimeDiagnosticCardValues.Lines(obj.Card));
        using var fresh = Create(candles);
        fresh.PeriodsPerYear = periods;
        fresh.Recalculate(candles);
        Assert.True(Snapshot(fresh).SequenceEqual(Snapshot(obj)));
        return actual;
    }

    [Fact]
    public void DisposedCard_IgnoresAnnualizationWritesAndRecalculation()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        obj.PeriodsPerYear = 365;
        obj.Recalculate(candles);
        obj.Dispose();
        obj.PeriodsPerYear = 12;
        obj.Recalculate(candles);
        Assert.Equal(365, obj.PeriodsPerYear);
        Assert.Empty(obj.GetCalculatedValues(candles[120].Timestamp));
    }

    [Fact]
    public void Dispatcher_AfterMoveFrame_KeepsTheResult_AfterMoveCompleted_Recalculates()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        Assert.True(DeferredComputationRecalculator.TryRecalculate(obj, candles));
        RangeRegimeDiagnosticCard before = obj.Card;

        obj.Translate(TimeSpan.FromDays(10), 0m);
        DrawingRecalculation.AfterMoveFrame(obj, candles);
        Assert.Same(before, obj.Card);
        Assert.Empty(obj.GetCalculatedValues(candles[130].Timestamp));

        DrawingRecalculation.AfterMoveCompleted(obj, new DrawingCalculationContext(candles));
        Assert.NotSame(before, obj.Card);
        Assert.NotEmpty(obj.GetCalculatedValues(candles[130].Timestamp));
    }

    [Fact]
    public void Render_DrawsThePanel_AndHitTestFindsIt_OnlyAfterTheResultExists()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        LinearCoordinateTransform transform = MakeTransform();
        SKColor[] edgesOnly = Snapshot(obj);   // no result yet: the range edges and the faint band only

        obj.Recalculate(candles);
        SKColor[] withCard = Snapshot(obj);

        Assert.False(edgesOnly.SequenceEqual(withCard), "the card changed nothing on the canvas");   // whatever the theme colours are, the panel differs from the bare band
        Point left = transform.ChartToScreen(obj.Points[0]);
        Assert.True(obj.HitTest(new Point(left.X + 30, 40), transform, 3.0), $"left {left.X}");       // inside the panel (top left of the range)
        Assert.False(obj.HitTest(new Point(left.X + 30, 580), transform, 3.0));     // the range interior below the panel is not a hit
    }

    [Fact]
    public void ShortRange_ShowsDashes_AndRendersWithoutThrowing()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles, 40, 44);

        obj.Recalculate(candles);

        IReadOnlyList<DrawingCalculatedValue> values = obj.GetCalculatedValues(candles[44].Timestamp);
        Assert.Equal("-", values.Single(v => v.Key == "RegimeKpss").FormattedText);
        Assert.Equal(5, values.Single(v => v.Key == "RangeBars").NumericValue);
        Assert.True(CountNonBlack(obj) > 0);
    }

    [Fact]
    public void RangeWithoutBars_HasNoValues_AndDisposeIsSafe()
    {
        var candles = MakeCandles(200);
        var obj = new RangeRegimeDiagnosticCardObject(new ChartPoint(BaseTime.AddDays(-50), 100m), new ChartPoint(BaseTime.AddDays(-30), 100m));
        obj.Recalculate(candles);
        Assert.Empty(obj.GetCalculatedValues(BaseTime));

        using var bitmap = new SKBitmap(900, 600);
        using var canvas = new SKCanvas(bitmap);
        obj.Dispose();
        obj.Dispose();
        obj.Render(canvas, MakeTransform());
        Assert.False(obj.HitTest(new Point(100, 40), MakeTransform(), 3.0));
    }

    [Fact]
    public void BothPersistencePaths_KeepThePeriodsPerYear_AndNoComputedState()
    {
        var candles = MakeCandles(200);
        using var obj = Create(candles);
        obj.PeriodsPerYear = 52;
        obj.Recalculate(candles);

        string json = JsonSerializer.Serialize<IChartObject>(obj, JsonOptions);
        using var restored = Assert.IsType<RangeRegimeDiagnosticCardObject>(JsonSerializer.Deserialize<IChartObject>(json, JsonOptions));
        Assert.Equal(52, restored.PeriodsPerYear);
        using JsonDocument document = JsonDocument.Parse(json);
        string[] names = document.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.True(!names.Any(n => n.Contains("card", StringComparison.OrdinalIgnoreCase) || n.Contains("lines", StringComparison.OrdinalIgnoreCase) || n.Contains("panelwidth", StringComparison.OrdinalIgnoreCase) || n.Contains("cachedvalues", StringComparison.OrdinalIgnoreCase)), string.Join(",", names));

        var manager = new ChartObjectManager();
        manager.AddObject(obj);
        var state = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("REG", TimeframeType.Daily), revision: 1L);
        using var materialized = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(state)));
        var codecRestored = Assert.IsType<RangeRegimeDiagnosticCardObject>(materialized.Objects[ChartDrawingContextType.Standard].Single());
        Assert.Equal(52, codecRestored.PeriodsPerYear);
        Assert.False(codecRestored.Card.HasRange);   // computed again on load
    }

    [Fact]
    public void SavedObject_ReadsBackThroughTheStoredOptions_ForBothNewTools()
    {
        var candles = MakeCandles(200);
        using var card = Create(candles);
        card.PeriodsPerYear = 52;
        using var cone = new GarchVolatilityConeObject(At(candles, 20), At(candles, 120)) { ForecastBars = 33 };
        var manager = new ChartObjectManager();
        manager.AddObject(card);
        manager.AddObject(cone);

        var state = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("OPT", TimeframeType.Daily), revision: 1L);
        IReadOnlyList<DrawingObjectRecord> records = state.Contexts.Single(c => c.ContextName == DrawingContextNames.Standard).Objects;

        var cardRecord = records.Single(r => r.TypeName == nameof(RangeRegimeDiagnosticCardObject));
        var coneRecord = records.Single(r => r.TypeName == nameof(GarchVolatilityConeObject));
        Assert.Equal(52, DrawingStoredOptions.Read(ParametersAfterTheFile(cardRecord)).RegimeCardPeriodsPerYear);
        Assert.Equal(33, DrawingStoredOptions.Read(ParametersAfterTheFile(coneRecord)).GarchForecastBars);
        Assert.Equal(252, DrawingStoredOptions.Read(ParametersAfterTheFile(coneRecord)).RegimeCardPeriodsPerYear);   // an option of another tool keeps its default
        Assert.True(DrawingValueCatalog.TryGetStored(cardRecord.TypeName, null, out DrawingValueDescriptor cardTool));
        Assert.Equal("RangeRegimeDiagnosticCard", cardTool.Name);
    }

    [Fact]
    public void MetricLayout_HidesAndReordersOnCanvas_WhilePreservingFullDataTabRows_AndCodecOmitsDefault()
    {
        var candles = MakeCandles(200);
        using var card = Create(candles);
        card.Recalculate(candles);

        var defaultParams = DrawingDocumentCodec.ExtractParameters(card);
        Assert.False(defaultParams.ContainsKey("metricLayout"));

        SKColor[] baseline = Snapshot(card);
        var reordered = new List<MetricLayoutItemRecord>
        {
            new() { Key = "RegimeKpss", IsVisible = true },
            new() { Key = "RegimeSharpe", IsVisible = false },
            new() { Key = "RegimeSortino", IsVisible = false },
            new() { Key = "RegimeCagr", IsVisible = false },
            new() { Key = "RegimeCvar95", IsVisible = false },
            new() { Key = "RegimeHurstRs", IsVisible = false },
            new() { Key = "RegimeHurstDfa", IsVisible = false },
            new() { Key = "RegimeAdf", IsVisible = false }
        };
        card.MetricLayout = reordered;

        Assert.False(baseline.SequenceEqual(Snapshot(card)));
        // Data-tab rows remain completely independent of canvas visibility/order
        var dataTabRows = card.GetCalculatedValues(candles[^1].Timestamp);
        Assert.Equal(10, dataTabRows.Count);
        Assert.Contains(dataTabRows, r => r.Key == "RegimeSharpe");

        var manager = new ChartObjectManager();
        manager.AddObject(card);
        var doc = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("MLCARD", TimeframeType.Daily), revision: 1L);
        var json = DrawingDocumentCodec.SerializeToJson(doc);
        using var restoredMgr = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(json));
        var restored = Assert.IsType<RangeRegimeDiagnosticCardObject>(Assert.Single(restoredMgr.Objects[ChartDrawingContextType.Standard]));
        Assert.Equal("RegimeKpss", restored.MetricLayout[0].Key);
        Assert.False(restored.MetricLayout[1].IsVisible);
    }

    [Fact]
    public void StatsPlacement_PositionsOutside_ClampsToViewport_AndSkipsOffScreenRenderAndHitTest()
    {
        var candles = MakeCandles(200);
        using var card = Create(candles, 80, 120);
        card.Recalculate(candles);

        var tx = new LinearCoordinateTransform(candles[0].Timestamp, candles[^1].Timestamp, 80m, 140m, 1600, 600);
        var panelField = typeof(RangeRegimeDiagnosticCardObject).GetField("_panel", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        SKRect RenderPanel(LinearCoordinateTransform transform, int width = 1600)
        {
            using var bmp = new SKBitmap(width, 600);
            using var canvas = new SKCanvas(bmp);
            canvas.Clear(SKColors.Black);
            card.Render(canvas, transform);
            return (SKRect)panelField.GetValue(card)!;
        }

        double leftX = tx.ChartToScreen(card.Points[0]).X;
        double rightX = tx.ChartToScreen(card.Points[1]).X;

        card.StatsPlacement = RangeStatsBoxPlacement.OutsideLeftTop;
        SKRect olt = RenderPanel(tx);
        Assert.False(olt.IsEmpty);
        Assert.True(olt.Right <= leftX + 0.1);
        Assert.True(olt.Top < 200f);
        Assert.True(card.HitTest(new Point(olt.MidX, olt.MidY), tx, 0));

        card.StatsPlacement = RangeStatsBoxPlacement.OutsideLeftBottom;
        SKRect olb = RenderPanel(tx);
        Assert.True(olb.Right <= leftX + 0.1);
        Assert.True(olb.Bottom >= 500f);

        card.StatsPlacement = RangeStatsBoxPlacement.OutsideRightTop;
        SKRect ort = RenderPanel(tx);
        Assert.True(ort.Left >= rightX - 0.1);
        Assert.True(ort.Top < 200f);

        card.StatsPlacement = RangeStatsBoxPlacement.OutsideRightBottom;
        SKRect orb = RenderPanel(tx);
        Assert.True(orb.Left >= rightX - 0.1);
        Assert.True(orb.Bottom >= 500f);
        Assert.True(card.HitTest(new Point(orb.MidX, orb.MidY), tx, 0));

        // Outside placements never relocate onto the main chart when overflowing the viewport edge;
        // partial overhang remains outside the range edge (clipped at viewport) and full overhang hides the card.
        card.StatsPlacement = RangeStatsBoxPlacement.OutsideLeftTop;
        var tightLeftTx = new LinearCoordinateTransform(candles[75].Timestamp, candles[^1].Timestamp, 80m, 140m, 900, 600);
        SKRect partialLeft = RenderPanel(tightLeftTx, 900);
        double tightLeftX = tightLeftTx.ChartToScreen(card.Points[0]).X;
        Assert.False(partialLeft.IsEmpty);
        Assert.True(partialLeft.Left < 0f);
        Assert.True(partialLeft.Right <= tightLeftX - 6.0 + 0.1);

        var hiddenOutsideLeftTx = new LinearCoordinateTransform(candles[80].Timestamp, candles[^1].Timestamp, 80m, 140m, 900, 600);
        SKRect hiddenOutsideLeft = RenderPanel(hiddenOutsideLeftTx, 900);
        Assert.True(hiddenOutsideLeft.IsEmpty);
        Assert.False(card.HitTest(new Point(12, 12), hiddenOutsideLeftTx, 0));

        card.StatsPlacement = RangeStatsBoxPlacement.OutsideRightTop;
        var hiddenOutsideRightTx = new LinearCoordinateTransform(candles[0].Timestamp, candles[120].Timestamp, 80m, 140m, 900, 600);
        SKRect hiddenOutsideRight = RenderPanel(hiddenOutsideRightTx, 900);
        Assert.True(hiddenOutsideRight.IsEmpty);
        Assert.False(card.HitTest(new Point(888, 12), hiddenOutsideRightTx, 0));

        // InsideTop also never pushes back rightward when rangeLeft has scrolled past clip.Left,
        // nor leftward past rangeLeft when approaching clip.Right on a normal chart viewport.
        card.StatsPlacement = RangeStatsBoxPlacement.InsideTop;
        var scrolledLeftInsideTx = new LinearCoordinateTransform(candles[85].Timestamp, candles[^1].Timestamp, 80m, 140m, 900, 600);
        SKRect scrolledInside = RenderPanel(scrolledLeftInsideTx, 900);
        Assert.True(scrolledInside.IsEmpty || scrolledInside.Left < 0f);

        var rightEdgeInsideTx = new LinearCoordinateTransform(candles[0].Timestamp, candles[90].Timestamp, 80m, 140m, 900, 600);
        double rightEdgeLeftX = rightEdgeInsideTx.ChartToScreen(card.Points[0]).X;
        SKRect rightEdgeInside = RenderPanel(rightEdgeInsideTx, 900);
        Assert.False(rightEdgeInside.IsEmpty);
        Assert.True(rightEdgeInside.Left >= rightEdgeLeftX + 5.9);

        // Completely off-screen left: box must NOT clamp into the visible viewport edge.
        var offLeftTx = new LinearCoordinateTransform(candles[150].Timestamp, candles[^1].Timestamp, 80m, 140m, 900, 600);
        SKRect offPanel = RenderPanel(offLeftTx, 900);
        Assert.True(offPanel.IsEmpty);
        Assert.False(card.HitTest(new Point(12, 12), offLeftTx, 0));
    }

    [Fact]
    public void StatsColors_FixedAlphaRgbOverwrite_LuminanceAdaptiveCud_DraftAndCodecRoundTrip()
    {
        var candles = MakeCandles(200);
        using var card = Create(candles);
        card.Recalculate(candles);

        var defaults = DrawingDocumentCodec.ExtractParameters(card);
        Assert.False(defaults.ContainsKey("statsPlacement"));
        Assert.False(defaults.ContainsKey("statsFontColorArgb"));
        Assert.False(defaults.ContainsKey("statsBackgroundColorArgb"));

        Assert.Equal(new SKColor(0x11, 0x22, 0x33, 240), DrawingThemeContext.GetCardBackgroundColor(0x20112233u, 240));
        Assert.Equal(new SKColor(180, 70, 0, 255), DrawingThemeContext.GetMetricSeverityTextColor(MetricDisplaySeverity.Alert, new SKColor(255, 255, 255, 240)));
        Assert.Equal(new SKColor(213, 94, 0, 255), DrawingThemeContext.GetMetricSeverityTextColor(MetricDisplaySeverity.Alert, new SKColor(18, 18, 18, 240)));
        Assert.Equal(new SKColor(180, 83, 9, 255), DrawingThemeContext.GetMetricSeverityTextColor(MetricDisplaySeverity.Caution, new SKColor(255, 255, 255, 240)));
        Assert.Equal(new SKColor(230, 159, 0, 255), DrawingThemeContext.GetMetricSeverityTextColor(MetricDisplaySeverity.Caution, new SKColor(18, 18, 18, 240)));

        SKColor[] baseline = Snapshot(card);
        var draft = new StockAnalyzer.Avalonia.ViewModels.Dialogs.RegimeSettingsDraft(card)
        {
            StatsPlacement = RangeStatsBoxPlacement.OutsideRightBottom,
            StatsFontColorArgb = 0xFF00AAFFu,
            StatsBackgroundColorArgb = 0x20FFFFFFu
        };
        draft.Commit(card);

        Assert.False(baseline.SequenceEqual(Snapshot(card)));
        var mgr = new ChartObjectManager();
        mgr.AddObject(card);
        var doc = DrawingDocumentCodec.Capture(mgr, new DrawingDocumentKey("STYLECARD", TimeframeType.Daily), revision: 1L);
        using var restoredMgr = DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(doc)));
        var restored = Assert.IsType<RangeRegimeDiagnosticCardObject>(Assert.Single(restoredMgr.Objects[ChartDrawingContextType.Standard]));
        Assert.Equal(RangeStatsBoxPlacement.OutsideRightBottom, restored.StatsPlacement);
        Assert.Equal(0xFF00AAFFu, restored.StatsFontColorArgb);
        Assert.Equal(0x20FFFFFFu, restored.StatsBackgroundColorArgb);

        // Custom light background with null font resolves dark neutral text instead of theme white-on-white
        Assert.Equal(new SKColor(51, 65, 85, 255), DrawingThemeContext.ResolveCardLabelColor(null, new SKColor(255, 255, 255, 240), hasCustomBackground: true));
        Assert.Equal(new SKColor(15, 23, 42, 255), DrawingThemeContext.GetMetricSeverityTextColor(MetricDisplaySeverity.Neutral, new SKColor(255, 255, 255, 240), customNeutralArgb: null, hasCustomBackground: true));
        Assert.Equal(new SKColor(248, 250, 252, 255), DrawingThemeContext.GetMetricSeverityTextColor(MetricDisplaySeverity.Neutral, new SKColor(18, 18, 18, 240), customNeutralArgb: null, hasCustomBackground: true));

        // Style/layout-only ApplySettings on an extended card must not wipe cached statistics
        card.VisibleSections = RangeRegimeDiagnosticCardValues.SectionMask;
        card.Recalculate(candles);
        var beforeStyle = card.GetCalculatedValues(candles[^1].Timestamp);
        Assert.Equal(19, beforeStyle.Count);
        card.ApplySettings(
            card.PeriodsPerYear,
            card.VisibleSections,
            card.PAdjustMethod,
            metricLayout: new List<MetricLayoutItemRecord> { new() { Key = "RegimeKpss", IsVisible = true } },
            statsPlacement: RangeStatsBoxPlacement.OutsideLeftTop,
            statsFontColorArgb: null,
            statsBackgroundColorArgb: 0xFFFFFFFFu,
            applyStatsStyle: true);
        Assert.Same(beforeStyle, card.GetCalculatedValues(candles[^1].Timestamp));
    }

    /// <summary>The parameters of a record as the reader sees them: after a trip through the JSON of the file.</summary>
    private static IReadOnlyDictionary<string, object?> ParametersAfterTheFile(DrawingObjectRecord record)
    {
        string json = JsonSerializer.Serialize(record.StyleAndParameters, DrawingDocumentCodec.SerializerOptions);
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone());
    }
}
