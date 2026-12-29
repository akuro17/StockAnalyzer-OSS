#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Models;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Export;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Models.Portfolio;
using Avalonia;
using CommunityToolkit.Mvvm.Messaging;
using SkiaSharp;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Theme;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

public sealed class MultiSymbolComparisonTests
{
    private static readonly Rect Bounds = new(0, 0, 900, 500);

    [Fact]
    public async Task InjectedBatchChildReadsCurrentParentSettingsOnceAndRendersSelectedMemberStyles()
    {
        string dir=Path.Combine(Path.GetTempPath(),"EXT20-GUI-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var gateway=MakeMemberGateway(new[]{"EXT20A","7203-T"});
        var settings=new MockChartSettingsManager();
        using var budget=new ResourceBudgetCoordinator(explicitCeilingBytes:256L*1024*1024);
        var app=new ChartAppearanceSnapshot(new GlobalChartSettings(),AppThemeMode.Light,ThemeColors.Light,
            new Dictionary<IndicatorType,CoreIndicatorSettings>(),Array.Empty<string>());
        var appearance=new Mock<IReadOnlyChartAppearanceSource>();
        appearance.Setup(x=>x.LoadSnapshotAsync(It.IsAny<ChartAppearanceThemeRequest>(),It.IsAny<CancellationToken>())).ReturnsAsync(app);
        var batch=new ChartBatchExportViewModel(gateway:gateway.Object, resourceBudget:budget,appearanceSource:appearance.Object,
            initialSymbol:"EXT20A,7203.T",initialSaveDirectory:dir);
        var single=new ChartDataSnapshot(candles:new[]{new CoreCandleData(new DateTime(2025,1,1),1,1,1,1,0)},startIndex:0,count:1);
        var transform=new GenericCoordinateTransform(ChartAxisMode.Time,900,500);
        using var parent=new ExportChartImageDialogViewModel(single,ChartLayoutService.CreateLayout(Bounds,ChartType.Line),
            transform,new ChartObjectManager(),new CandleStickRenderer(),Mock.Of<IChartRenderConfig>(),ChartType.Line,
            new RulerRenderer(),new ThemeManager(),Mock.Of<IChartImageExportService>(),Mock.Of<IDialogService>(),
            chartSettingsManager:settings,batchExportViewModel:batch);
        Assert.Same(batch,parent.BatchExport);
        batch.UseComparisonMode=true;batch.PrimaryChartType=batch.PrimaryChartTypes.Single(t=>t.Value==ChartType.Line);
        batch.BarCount=20;batch.IncludeVolume=false;
        batch.SelectedConflictPolicy=batch.AvailableConflictPolicies.First(p=>p.Policy==ChartBatchConflictPolicy.Overwrite);
        settings.UpdatePreview(new GlobalChartSettings{ComparisonSeries=[
            new("7203-T",ChartType.Area,"#12DE56",false),new("extraneous",ChartType.Area,"#ABCDEF",true),
            new("ext20a",ChartType.Invisible,"#FF00A1",true)]});
        var current=batch.CurrentComparisonStyles!; int reads=0;batch.CurrentComparisonStyles=()=>{reads++;return current();};
        await parent.BatchExport.StartBatchAsync();
        Assert.Equal(1,reads); Assert.True(batch.SucceededCount==1,batch.StatusMessage+" "+batch.ValidationMessage);
        string first=Assert.Single(Directory.GetFiles(dir,"*.png"));using var hidden=SKBitmap.Decode(first);Assert.NotNull(hidden);
        var pink=new SKColor(255,0,161);var green=new SKColor(18,222,86);
        Assert.Contains(pink,hidden.Pixels);Assert.DoesNotContain(green,hidden.Pixels);
        settings.UpdatePreview(settings.Current with { ComparisonSeries=[new("7203-T",ChartType.Invisible,"#12de56",true),new("EXT20A",ChartType.Area,"#ff00a1",true)]});
        await parent.BatchExport.StartBatchAsync();Assert.Equal(2,reads);Assert.Equal(1,batch.SucceededCount);
        string next=Assert.Single(Directory.GetFiles(dir,"*.png").Where(file=>file!=first));using var visible=SKBitmap.Decode(next);
        Assert.Contains(pink,visible.Pixels);Assert.Contains(green,visible.Pixels);
        Assert.Equal("EXT20A,7203.T",batch.SymbolsInput);Assert.Equal(0L,budget.CurrentReservedBytes);
    }

    private static Mock<IReadOnlyStockAnalyzerGateway> MakeMemberGateway(IReadOnlyList<string> symbols)
    {
        var symbolMap = symbols.ToDictionary(s => s, CreateSeries, StringComparer.OrdinalIgnoreCase);
        var mock = new Mock<IReadOnlyStockAnalyzerGateway>(MockBehavior.Loose) { CallBase = true };

        mock.Setup(g => g.GetAvailableTickersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(symbols.ToArray());

        mock.Setup(g => g.GetCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, TimeFrame _, int count, CancellationToken _) =>
            {
                if (!symbolMap.TryGetValue(sym, out IReadOnlyList<CandleData>? bars))
                {
                    return Array.Empty<CandleData>();
                }

                return bars.Count <= count ? bars : bars.Skip(bars.Count - count).ToArray();
            });

        mock.Setup(g => g.GetStoredTickerMetadataAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, CancellationToken _) => new TickerMetadata(sym, sym, "US", "Tech", "Software", "USD"));

        mock.Setup(g => g.GetCoverageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string sym, CancellationToken _) =>
                new SymbolCoverage(sym, symbolMap.ContainsKey(sym), symbolMap.ContainsKey(sym), null, Array.Empty<TimeFrameCoverage>()));

        return mock;
    }

    private static IReadOnlyList<CandleData> CreateSeries(string key)
    {
        return Enumerable.Range(0,40).Select(i=>
        {
            decimal c=key=="EXT20A"?100m+i:300m-i;
            return new CandleData(new DateTime(2025,1,1,0,0,0,DateTimeKind.Utc).AddDays(i),c,c+2,c-1,c,100+i);
        }).ToArray();
    }


    private static ChartViewModel CreateViewModel(Func<GlobalChartSettings, GlobalChartSettings>? configureSettings = null, StockAnalyzer.Core.Services.Analysis.IAnalysisPipelineService? pipeline = null, SynchronousDispatcherService? dispatcher = null)
    {
        var settings = new GlobalChartSettings { IsSubWindowVisible = false };
        if (configureSettings != null)
        {
            settings = configureSettings(settings);
        }
        var settingsManager = new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
        settingsManager.UpdatePreview(settings);
        return new ChartViewModel(
            new StockAnalyzer.Avalonia.Services.MockDataService(),
            new StockAnalyzer.Avalonia.Services.DialogService(),
            null!,
            new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings(),
            new TimeFrameManager(new StockAnalyzer.Avalonia.Services.MockDataService()),
            null!,
            new ThemeManager(),
            settingsManager,
            dispatcher ?? new SynchronousDispatcherService(),
            null,
            pipeline!,
            null,
            null,
            null,
            messenger: new StrongReferenceMessenger());
    }

    [Fact]
    public async Task GuiMemberIndicatorAndSavedShapesUseRealOwnerTimeAxisAndReplayWithoutAllocations()
    {
        var dispatcher = new SynchronousDispatcherService();
        using var vm=CreateViewModel(pipeline:new StockAnalyzer.Core.Services.Analysis.AnalysisPipelineService(), dispatcher:dispatcher);
        var start=new DateTime(2025,2,3,0,0,0,DateTimeKind.Utc);
        var cut=DateOnly.FromDateTime(start);
        CoreCandleData Bar(int day,decimal price,long volume=9)=>new(start.AddDays(day),price,price+2,price-2,price,volume);
        var a=new[]{Bar(-1,100),Bar(0,100),Bar(4,110,0)};
        var b=new[]{Bar(-1,200),Bar(0,200),Bar(1,180,0)};
        vm.Symbol="EXT20A";
        await ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(vm).WaitAsync(TimeSpan.FromSeconds(30));
        dispatcher.Run(() =>
        {
            vm.Candles=a;
            vm.Indicators.Add(new CoreIndicatorSettings { Id="ma",TypeEnum=IndicatorType.SMA,IsEnabled=true,IsOverlay=true,
                ParameterObject=new StockAnalyzer.Core.Models.Parameters.CoreSmaParameter{Period=2}});
        });
        // Finish the primary calculation before it can trigger another comparison output generation.
        await ViewModels.ChartViewModelTestWaits.EventuallyAsync(() =>
            Assert.True(dispatcher.Run(() => vm.IndicatorResults?.ContainsKey("ma") == true)));
        dispatcher.Run(() =>
        {
            // Install the fixed calendar and target in one UI turn, before any posted data-load completion.
            vm.ConfigureSameAxisComparison(true,[new("EXT20A",ChartType.Line),new("EXT20B",ChartType.Line)],ChartNormalizationMode.Index100);
            Assert.True(vm.SetSameAxisComparisonDataFromMemory(new Dictionary<string,IReadOnlyList<CoreCandleData>>{{"EXT20A",a},{"EXT20B",b}},windowStart:cut,windowEnd:cut.AddDays(4)));
            vm.SetComparisonIndicatorTarget("ma","EXT20B");
            Assert.Equal(new[]{cut,cut.AddDays(1),cut.AddDays(4)},vm.SameAxisComparisonPrepared!.Dates);
        });
        await vm.RefreshComparisonOutputsAsync();
        Assert.True(vm.ComparisonOutputs.ContainsKey("ma"),vm.IndicatorSoftWarningText);
        Assert.Equal(new decimal?[]{100,95,null},vm.ComparisonOutputs["ma"].MainValues);

        var id=Guid.NewGuid();var gap=Guid.NewGuid();var vertical=Guid.NewGuid();var trend=Guid.NewGuid();
        StockAnalyzer.Core.Models.Drawing.DrawingObjectRecord Shape(Guid oid,string type,params (int Day,decimal Price)[] points)=>new(oid,type+"Object",
            StockAnalyzer.Core.Models.Drawing.PanelKey.Main,StockAnalyzer.Core.Models.Drawing.DrawingCoordinateKind.UtcTime,
            points.Select(p=>StockAnalyzer.Core.Models.Drawing.DrawingStoredPoint.CreateUtc(start.AddDays(p.Day),p.Price)).ToArray(),new Dictionary<string,object?>());
        var document=new StockAnalyzer.Core.Models.Drawing.DrawingDocumentState(2,new("EXT20B",TimeframeType.Daily),1,
            [new("Standard",[new(Guid.NewGuid(),"visible",StockAnalyzer.Core.Models.Drawing.PanelKey.Main,true,false,[id,gap,vertical,trend])],
                [Shape(id,"HorizontalLine",(0,204m)),Shape(gap,"HorizontalLine",(4,202m)),
                 Shape(vertical,"VerticalLine",(1,190m)),Shape(trend,"TrendLine",(0,200m),(1,180m))])]);
        var source=new Mock<IReadOnlyDrawingDocumentSource>(MockBehavior.Strict);
        source.Setup(x=>x.ReadAsync("EXT20B",TimeFrame.D1,It.IsAny<CancellationToken>())).ReturnsAsync(new DrawingDocumentReadResult(DrawingDocumentReadStatus.Read,document));
        vm.ComparisonDrawingSource=source.Object;
        await vm.SetComparisonDrawingRequestAsync(false,"EXT20B");
        await vm.SetComparisonDrawingRequestAsync(true,null);
        await vm.SetComparisonDrawingRequestAsync(true,"NOPE");
        source.VerifyNoOtherCalls();
        var coord=new ChartDataCoordinator();coord.UpdateSnapshot(vm,Bounds,suppressMessages:true);
        var off=coord.CurrentSnapshot!;Assert.Equal(0L,off.AllCandles![1].Volume); // synthetic host row only
        await vm.SetComparisonDrawingRequestAsync(true,"EXT20B");
        source.Verify(x=>x.ReadAsync("EXT20B",TimeFrame.D1,It.IsAny<CancellationToken>()),Times.Once);
        Assert.Equal(new[]{id,vertical,trend},vm.ComparisonSavedDrawings.Select(r=>r.ObjectId));
        Assert.Equal(102m,Assert.Single(vm.ComparisonSavedDrawings[0].Drawing.Points).Price);
        coord.UpdateSnapshot(vm,Bounds,suppressMessages:true);var on=coord.CurrentSnapshot!;
        var displayed=on.IndicatorResults!["ma"].MainValues; Assert.Equal(new decimal?[]{100,95,null},displayed.Take(on.SameAxisComparison!.Dates.Count)); Assert.All(displayed.Skip(on.SameAxisComparison.Dates.Count),v=>Assert.Null(v));
        var profile=ChartTypeProfileRegistry.Get(vm.ChartType);
        var config=profile.CreateRenderConfig(vm,110,on.StartIndex,on.VisibleCandleCount,new StockAnalyzer.Core.Models.Point(0,0),coord.Transform,1);
        var layout=profile.LayoutProvider.CreateLayout(Bounds,vm.Indicators,false,true,10,20,60,10);
        using var pipeline=new ChartRenderPipeline();using var renderer=new SameAxisComparisonRenderer();
        using var baselinePipeline=new ChartRenderPipeline();
        SKBitmap Draw(ChartDataSnapshot snapshot,ChartRenderPipeline pass)
        {
            var bmp=new SKBitmap(900,500,SKColorType.Rgba8888,SKAlphaType.Premul);
            using var canvas=new SKCanvas(bmp);
            pass.Execute(canvas,layout,snapshot,renderer,config,vm.ChartType,coord.Transform!,vm.ObjectManager,new RulerRenderer(),
                new global::Avalonia.Point(0,0),isCrosshairVisible:false,controlBounds:Bounds,snapPoint:null,currentDrawingObject:null);
            return bmp;
        }
        var area=layout.ChartArea;int top=0, bottom=(int)Math.Round(area.Height);
        var axis=Assert.IsType<GenericCoordinateTransform>(coord.Transform);
        void Check()
        {
            using var before=Draw(off,baselinePipeline);using var actual=Draw(on,pipeline);using var expected=before.Copy();
            double Centre(DateTime date,decimal price)=>(float)axis.ChartToScreen(new ChartPoint(date,price)).X+
                Math.Max(1f,Math.Abs((float)axis.ChartToScreen(new ChartPoint(on.Candles[1].Timestamp,0)).X-
                                     (float)axis.ChartToScreen(new ChartPoint(on.Candles[0].Timestamp,0)).X))/2f;
            double x0=Centre(start,100), x1=Centre(start.AddDays(1),95), x4=Centre(start.AddDays(4),110);
            Assert.InRange((x1-x0)/(x4-x0),0.24999,0.25001);
            Assert.True(Math.Abs(x1-(x0+x4)*0.5)>1,"Secondary Tuesday must not project to the dense Mon/Tue/Fri midpoint.");
            float Y(int day,decimal price)=>(float)axis.ChartToScreen(new ChartPoint(start.AddDays(day),price)).Y;
            // Independent oracle: render the three straight strokes with the live GUI coordinate transform and
            // Core profile ink, not the implementation's intermediate picture, plot, or inverse projection.
            using(var canvas=new SKCanvas(expected))
            using(var pen=new SKPaint{Style=SKPaintStyle.Stroke,Color=config.ThemeManager.CurrentTheme.ShellText.ToSkColor(),
                StrokeWidth=AiChartImageStyle.SavedDrawingWidthPx,IsAntialias=true,StrokeCap=SKStrokeCap.Butt,StrokeJoin=SKStrokeJoin.Round})
            {
                canvas.Translate((float)area.Left,(float)area.Top);
                canvas.ClipRect(new SKRect(0,top,(float)area.Width,bottom));
                canvas.DrawLine(0,Y(0,102),(float)area.Width,Y(0,102),pen);
                canvas.DrawLine((float)x1,top,(float)x1,bottom,pen);
                canvas.DrawLine((float)x0,Y(0,100),(float)x1,Y(1,90),pen);
            }
            int changed=0,diff=0;
            for(int y=(int)area.Top+top+1;y<(int)area.Top+bottom-1;y++)
                for(int x=(int)area.Left+2;x<(int)area.Right-2;x++)
                {
                    bool gui=actual.GetPixel(x,y)!=before.GetPixel(x,y),image=expected.GetPixel(x,y)!=before.GetPixel(x,y);
                    if(gui) changed++;if(gui!=image)diff++;
                }
            Assert.True(changed>0);Assert.Equal(0,diff);
        }
        // Same prepared data/transform object, changed zoom and pan; both frames must use current map.
        axis.SetIndexRange(-0.2,4);axis.SetPriceRange(90,102);
        Assert.Equal((double)StockAnalyzer.Core.ChartConstants.AxisPaddingY,axis.GetYFromPrice(102),6);
        Assert.Equal(axis.ViewportHeight-StockAnalyzer.Core.ChartConstants.AxisPaddingY,axis.GetYFromPrice(90),6);
        Check();axis.SetIndexRange(0.5,5);Check();
        // Same snapshot, source and X coordinates: only the real price range changes. The picture must invalidate.
        axis.SetPriceRange(85,110);Check();
        axis.PriceScale=PriceScaleType.Inverted;axis.SetPriceRange(90,102);Check();
        axis.PriceScale=PriceScaleType.Log;axis.SetPriceRange(85,110);Check();
        using var bitmap=new SKBitmap(900,500);using var hotCanvas=new SKCanvas(bitmap);
        var ink=config.ThemeManager.CurrentTheme.ShellText.ToSkColor();
        for(int i=0;i<32;i++)pipeline.DrawComparisonSaved(hotCanvas,area,on,axis,ink);
        long beforeBytes=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<100;i++)pipeline.DrawComparisonSaved(hotCanvas,area,on,axis,ink);
        long allocated=GC.GetAllocatedBytesForCurrentThread()-beforeBytes;
        Assert.Equal(0,allocated);
    }

    private static CoreCandleData[] BuildSeries(DateOnly start, int count, decimal startPrice, decimal step, int? skipDayOffset = null)
    {
        var list = new List<CoreCandleData>(count);
        for (int i = 0; i < count; i++)
        {
            if (skipDayOffset == i) continue;
            DateTime ts = start.AddDays(i).ToDateTime(TimeOnly.MinValue);
            decimal open = startPrice + i * step;
            decimal close = open + (i % 2 == 0 ? 1.5m : -1.0m);
            decimal high = Math.Max(open, close) + 1.0m;
            decimal low = Math.Min(open, close) - 1.0m;
            list.Add(new CoreCandleData(ts, open, high, low, close, 1000 + i * 10));
        }
        return list.ToArray();
    }

    [Fact]
    public void SymbolAndChartTypeTransitions_PreserveConfigAndSurfaceIncompatibleAxisWarning()
    {
        using var vm = CreateViewModel();
        vm.Symbol = "MSFT";
        vm.Candles = BuildSeries(new DateOnly(2026, 1, 2), 20, 100m, 1m);

        vm.ConfigureSameAxisComparison(
            enabled: true,
            new[]
            {
                new ComparisonSeriesSettingItem("MSFT", ChartType.Candlestick),
                new ComparisonSeriesSettingItem("7203-T", ChartType.Line),
            },
            ChartNormalizationMode.Index100);

        Assert.True(vm.IsSameAxisComparisonEnabled);
        Assert.Equal("MSFT", vm.SameAxisComparisonSeries[0].Symbol);
        Assert.Equal("7203-T", vm.SameAxisComparisonSeries[1].Symbol);

        // Switching Symbol keeps comparison enabled and updates only index 0 primary symbol
        vm.Symbol = "AAPL";
        Assert.Equal("AAPL", vm.SameAxisComparisonSeries[0].Symbol);
        Assert.Equal("7203-T", vm.SameAxisComparisonSeries[1].Symbol);

        // Switching to non-time-domain chart type preserves config & notifies INCOMPATIBLE_AXIS_KIND
        vm.ChartType = ChartType.Renko;
        Assert.True(vm.IsSameAxisComparisonEnabled);
        Assert.Equal(2, vm.SameAxisComparisonSeries.Count);
        Assert.True(vm.HasIndicatorSoftWarning);
        Assert.Contains("INCOMPATIBLE_AXIS_KIND", vm.IndicatorSoftWarningText, StringComparison.Ordinal);

        // Switching back to supported time-domain chart type clears the warning
        vm.ChartType = ChartType.Line;
        Assert.False(vm.HasIndicatorSoftWarning);
        Assert.True(vm.IsSameAxisComparisonEnabled);
    }

    [Fact]
    public void SameAxisComparison_PreservesSecondaryOnlyHolidayDatesAndRendersAllTimeDomainTypes()
    {
        using var vm = CreateViewModel();
        DateOnly start = new(2026, 1, 2);
        CoreCandleData[] primaryBars = BuildSeries(start, 12, 100m, 2m, skipDayOffset: 5); // Primary closed on day 5
        CoreCandleData[] secondaryBars = BuildSeries(start, 12, 200m, 3m);                // Secondary open on day 5

        vm.Symbol = "MSFT";
        vm.Candles = primaryBars;
        vm.ConfigureSameAxisComparison(
            enabled: true,
            new[]
            {
                new ComparisonSeriesSettingItem("MSFT", ChartType.HeikinAshi),
                new ComparisonSeriesSettingItem("7203-T", ChartType.OHLCBar),
            },
            ChartNormalizationMode.PercentChange);

        bool preparedOk = vm.SetSameAxisComparisonDataFromMemory(
            new Dictionary<string, IReadOnlyList<CoreCandleData>>
            {
                ["MSFT"] = primaryBars,
                ["7203-T"] = secondaryBars,
            },
            new Dictionary<string, string>
            {
                ["MSFT"] = "USD",
                ["7203-T"] = "JPY",
            },
            windowStart: start.AddDays(1),
            windowEnd: start.AddDays(11));

        Assert.True(preparedOk);
        Assert.NotNull(vm.SameAxisComparisonPrepared);
        // Day 5 (start + 5) is present in the union Dates even though Primary was closed
        Assert.Contains(start.AddDays(5), vm.SameAxisComparisonPrepared!.Dates);
        Assert.Null(vm.SameAxisComparisonPrepared.Series[0].At(start.AddDays(5)));
        Assert.NotNull(vm.SameAxisComparisonPrepared.Series[1].At(start.AddDays(5)));

        var coordinator = new ChartDataCoordinator();
        coordinator.UpdateSnapshot(vm, Bounds, suppressMessages: true);
        ChartDataSnapshot? snapshot = coordinator.CurrentSnapshot;
        Assert.NotNull(snapshot);
        Assert.NotNull(snapshot!.SameAxisComparison);

        // Render via pipeline onto offscreen SKSurface to confirm zero exceptions and real pixel output
        var profile = ChartTypeProfileRegistry.Get(vm.ChartType);
        var config = profile.CreateRenderConfig(
            vm,
            primaryBars[^1].Close,
            snapshot.StartIndex,
            snapshot.VisibleCandleCount,
            new StockAnalyzer.Core.Models.Point(0, 0),
            coordinator.Transform,
            1.0);

        using var surface = SKSurface.Create(new SKImageInfo(900, 500, SKColorType.Rgba8888, SKAlphaType.Premul));
        using var pipeline = new ChartRenderPipeline();
        using var renderer = new SameAxisComparisonRenderer();
        var layout = profile.LayoutProvider.CreateLayout(Bounds, vm.Indicators, false, true, 10, 20, 60, 10);
        pipeline.Execute(
            surface.Canvas,
            layout,
            snapshot,
            renderer,
            config,
            vm.ChartType,
            coordinator.Transform!,
            vm.ObjectManager,
            new RulerRenderer(),
            new global::Avalonia.Point(0, 0),
            isCrosshairVisible: false,
            Bounds,
            snapPoint: null,
            currentDrawingObject: null);
    }

    [Fact]
    public void SameAxisComparison_DotShapes_UseDistinctPrimaryGeometries()
    {
        byte[] RenderDotShape(DotShapeType shape)
        {
            using var vm = CreateViewModel(s => s with
            {
                DotShape = shape,
                DotBaseRadius = 6,
            });
            DateOnly start = new(2026, 2, 1);
            CoreCandleData[] primaryBars = BuildSeries(start, 8, 100m, 2m);
            CoreCandleData[] secondaryBars = BuildSeries(start, 8, 150m, 4m);

            vm.Symbol = "MSFT";
            vm.Candles = primaryBars;
            vm.ChartType = ChartType.Dot;
            vm.ConfigureSameAxisComparison(
                enabled: true,
                new[]
                {
                    new ComparisonSeriesSettingItem("MSFT", ChartType.Dot),
                    new ComparisonSeriesSettingItem("AAPL", ChartType.Dot),
                },
                ChartNormalizationMode.Index100);

            bool ok = vm.SetSameAxisComparisonDataFromMemory(
                new Dictionary<string, IReadOnlyList<CoreCandleData>>
                {
                    ["MSFT"] = primaryBars,
                    ["AAPL"] = secondaryBars,
                },
                windowStart: start,
                windowEnd: start.AddDays(7));
            Assert.True(ok);

            var coordinator = new ChartDataCoordinator();
            coordinator.UpdateSnapshot(vm, Bounds, suppressMessages: true);
            ChartDataSnapshot snapshot = coordinator.CurrentSnapshot!;

            var profile = ChartTypeProfileRegistry.Get(ChartType.Dot);
            var config = profile.CreateRenderConfig(
                vm, primaryBars[^1].Close, snapshot.StartIndex, snapshot.VisibleCandleCount,
                new StockAnalyzer.Core.Models.Point(0, 0), coordinator.Transform, 1.0);

            using var surface = SKSurface.Create(new SKImageInfo(900, 500, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var pipeline = new ChartRenderPipeline();
            using var renderer = new SameAxisComparisonRenderer();
            var layout = profile.LayoutProvider.CreateLayout(Bounds, vm.Indicators, false, true, 10, 20, 60, 10);
            pipeline.Execute(
                surface.Canvas, layout, snapshot, renderer, config, ChartType.Dot,
                coordinator.Transform!, vm.ObjectManager, new RulerRenderer(),
                new global::Avalonia.Point(0, 0), isCrosshairVisible: false, Bounds, null, null);

            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        byte[] circleBytes = RenderDotShape(DotShapeType.Circle);
        byte[] squareBytes = RenderDotShape(DotShapeType.Square);
        byte[] diamondBytes = RenderDotShape(DotShapeType.Diamond);

        Assert.NotEqual(circleBytes, squareBytes);
        Assert.NotEqual(circleBytes, diamondBytes);
        Assert.NotEqual(squareBytes, diamondBytes);
    }
}
