using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Media;
using Avalonia.Headless;
using Avalonia.Input;
using SkiaSharp;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;
using Point = Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public class LayeredDrawingSceneTests
{
    internal static (DrawingDocumentState Document,Guid Id) GroupFixture(DrawingDeclaration d,GroupTransform2D world,bool doubleMirror=false)
    {
        Guid id=Guid.NewGuid(),gid=Guid.NewGuid(),parent=Guid.NewGuid();DateTime at=DateTime.UnixEpoch;
        var dom=d.CoordinateKind==DrawingCoordinateKind.UtcTime?GroupCoordinateDomain.DataTimePriceLinear:GroupCoordinateDomain.NormalizedScreenOverlay;
        var obj=new DrawingObjectRecord(id,d.Key switch {"path"=>"VectorPathObject","freehand"=>"FreehandObject",_=>"TextObject"},
            PanelKey.Main,d.CoordinateKind,null,null,d){StoredLineage=new(Guid.NewGuid(),1,at,id)};
        var g=new AdoptedTransformedGroup(new(gid,"G",DrawingOwnerKind.User,dom,world,new[]{new TransformedGroupChildRef(id,false,dom)}),new(Guid.NewGuid(),1,at,gid));
        var p=new AdoptedTransformedGroup(new(parent,"P",DrawingOwnerKind.User,dom,new(.5,.5,0,0,0,1,-1),new[]{new TransformedGroupChildRef(gid,true,dom)}),new(Guid.NewGuid(),1,at,parent));
        return(new(2,new("MSFT",TimeframeType.Daily),2,new[]{new DrawingContextState("Standard",new[]{new DrawingLayerRecord(Guid.NewGuid(),"L",PanelKey.Main,true,false,new[]{id},dom==GroupCoordinateDomain.NormalizedScreenOverlay)},new[]{obj},null,doubleMirror?new[]{p,g}:new[]{g})}),id);
    }

    [Theory]
    [InlineData(0,1,1,false)] [InlineData(90,1,1,false)] [InlineData(0,2,.5,false)]
    [InlineData(0,2,-.5,false)] [InlineData(90,-2,.5,false)] [InlineData(0,2,-.5,true)]
    public void GroupScene_GlyphOrientationIndependentOfScale(double deg,double sx,double sy,bool twice)
    {
        var d=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateViewportNormalized(.5m,.5m),"FLg",new(){RotationDegrees=23,FontSizePx=18});
        var (doc,id)=GroupFixture(d,new(.5,.5,0,0,deg,sx,sy),twice);
        string before=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.SerializeToJson(doc);
        using var staged=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(doc);var manager=new ChartObjectManager();
        manager.LoadSnapshot(staged.Objects);staged.DetachObjects();try{
            var layers=new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();layers.InitializeLayers(staged.Layers[ChartDrawingContextType.Standard]);
            Assert.True(LayeredDrawingSceneFactory.TryBuildSnapshotScene(manager,layers,null,false,out var scene,out _));
            const int w=224,h=160;
            using var gui=new SKBitmap(w,h);using var g=new SKCanvas(gui);g.Clear(SKColors.Transparent);
            var tf=new ScreenSpaceCoordinateTransform(w,h);scene!.RenderPanel(g,PanelKey.Main,tf);Assert.Equal(id,scene.HitTest(PanelKey.Main,new(w/2,h/2),tf));
            var world=DrawingGroupWorld.Leaves(doc.Contexts[0].TransformedGroups!.Select(x=>x.Group).ToArray())[id];
            using var image=new SKBitmap(w,h);using var ic=new SKCanvas(image);ic.Clear(SKColors.Transparent);
            var plot=new StockAnalyzer.Core.Rendering.AiChartPlotTransform(0,0,w,h,0,100,30);
            var a=new[]{new StockAnalyzer.Core.Rendering.AiChartDrawingPoint(.5,.5m)};
            var item=new StockAnalyzer.Core.Rendering.AiChartDrawing(StockAnalyzer.Core.Rendering.AiChartDrawingKind.Declaration,a,Declaration:d,GroupWorld:world);
            StockAnalyzer.Core.Rendering.AiChartImageRenderer.DrawGroupedSaved(ic,new(StockAnalyzer.Core.Rendering.AiChartPanelKind.Price,0,h),plot,new[]{item},SKColors.Black,default);
            Assert.Equal(gui.Pixels,image.Pixels);
            // Independent construction: place the unscaled original at centre, orient its x basis,
            // then mirror only its local y basis. The intrinsic angle is accounted for once.
            double theta=deg+(sx<0?180:0);if(twice)theta=-theta;
            bool reflect=(sx*sy<0)^twice;
            using var expected=new SKBitmap(w,h);using var ec=new SKCanvas(expected);ec.Clear(SKColors.Transparent);
            ec.Translate(w/2,h/2);ec.RotateDegrees((float)theta+23);if(reflect)ec.Scale(1,-1);ec.Translate(-w/2,-h/2);
            var neutral=DrawingDeclaration.CaptureText(d.Controls[0],d.Text!,d.TextStyle! with{RotationDegrees=0});
            StockAnalyzer.Core.Rendering.DrawingDeclarationRenderer.Draw(0,ec,neutral,a,plot,new(0,0,w,h),null,PriceScaleType.Linear);
            Assert.Equal(expected.Pixels,gui.Pixels);Assert.Equal(before,StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.SerializeToJson(doc));
        }finally{manager.Clear();}
    }

    [Theory]
    [InlineData(200,200,"freehand")] [InlineData(256,144,"freehand")] [InlineData(256,144,"path")]
    public void GroupScene_LockedHitOuterPixelRadiusAndWarmCache(int w,int h,string kind)
    {
        var d=kind=="path"?DrawingDeclaration.CapturePath(new(){Style=new(){StrokeWidthPx=2},Commands=new[]{VectorPathCommand.MoveTo(VectorPathPoint.Viewport(.3,.5)),VectorPathCommand.LineTo(VectorPathPoint.Viewport(.7,.5))}}):
            DrawingDeclaration.CaptureFreehand(new[]{DrawingStoredPoint.CreateViewportNormalized(.3m,.5m),DrawingStoredPoint.CreateViewportNormalized(.7m,.5m)},StockAnalyzer.Core.Drawing.StrokeSmoothingSettings.Default);
        var (doc,id)=GroupFixture(d,new(.5,.5,0,0,0,2,.5));
        using var staged=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(doc);
        var top=Assert.Single(staged.Objects[ChartDrawingContextType.Standard]);var bottom=new TestOrderTrackingChartObject();
        var scene=new LayeredDrawingScene();var tf=new ScreenSpaceCoordinateTransform(w,h);
        scene.UpdateScene(ChartDrawingContextType.Standard,3,5,1,new[]{new DrawingLayerRecord(Guid.NewGuid(),"back",PanelKey.Main,true,false,new[]{bottom.Id}),new DrawingLayerRecord(Guid.NewGuid(),"front",PanelKey.Main,true,false,new[]{top.Id})},
            new Dictionary<Guid,IChartObject>{{bottom.Id,bottom},{top.Id,top}},includeGroups:true);
        Assert.Equal(id,scene.HitTest(PanelKey.Main,new(w*.2,h*.5+2.9),tf,3));
        Assert.Equal(bottom.Id,scene.HitTest(PanelKey.Main,new(w*.2,h*.5+4.2),tf,3));
        top.IsLocked=true;
        Assert.False(scene.HandleEraserAt(PanelKey.Main,new(w*.2,h*.5),tf,out var target,out var blocked));Assert.Null(target);Assert.True(blocked);
        using var bmp=new SKBitmap(w,h);using var canvas=new SKCanvas(bmp);bottom.IsVisible=false;
        for(int i=0;i<10;i++){scene.RenderPanel(canvas,PanelKey.Main,tf);scene.HitTest(PanelKey.Main,new(w/2,h/2),tf,3);}
        long a=GC.GetAllocatedBytesForCurrentThread();for(int i=0;i<100;i++){scene.RenderPanel(canvas,PanelKey.Main,tf);scene.HitTest(PanelKey.Main,new(w/2,h/2),tf,3);}
        Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-a);
    }

    [Theory] [InlineData(1d,1d)] [InlineData(2d,.5d)]
    public void GroupArc_OriginalCurveAndFixedStroke(double sx,double sy)
    {
        const int w=240,h=160;
        var declaration=DrawingDeclaration.CapturePath(new(){Style=new(){StrokeWidthPx=4},Commands=new[]{
            VectorPathCommand.MoveTo(VectorPathPoint.Viewport(.32,.45)),VectorPathCommand.LineTo(VectorPathPoint.Viewport(.45,.45)),
            VectorPathCommand.ArcTo(.12,.09,25,false,true,VectorPathPoint.Viewport(.67,.58))}});
        var (doc,id)=GroupFixture(declaration,new(.5,.5,0,0,0,sx,sy));
        using var staged=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(doc);
        var leaf=Assert.Single(staged.Objects[ChartDrawingContextType.Standard]);var scene=new LayeredDrawingScene();
        scene.UpdateScene(ChartDrawingContextType.Standard,1,1,1,new[]{new DrawingLayerRecord(Guid.NewGuid(),"L",PanelKey.Main,true,false,new[]{leaf.Id})},new Dictionary<Guid,IChartObject>{{leaf.Id,leaf}},includeGroups:true);
        var world=DrawingGroupWorld.Leaves(doc.Contexts[0].TransformedGroups!.Select(g=>g.Group).ToArray())[id];
        using var gui=new SKBitmap(w,h);using var c=new SKCanvas(gui);c.Clear(SKColors.Transparent);
        var tf=new ScreenSpaceCoordinateTransform(w,h);scene.RenderPanel(c,PanelKey.Main,tf);
        var plot=new StockAnalyzer.Core.Rendering.AiChartPlotTransform(0,0,w,h,0,100,20);
        using var img=new SKBitmap(w,h);using var ci=new SKCanvas(img);ci.Clear(SKColors.Transparent);
        var item=new StockAnalyzer.Core.Rendering.AiChartDrawing(StockAnalyzer.Core.Rendering.AiChartDrawingKind.Declaration,declaration.Controls.Select(v=>new StockAnalyzer.Core.Rendering.AiChartDrawingPoint((double)v.XValue!.Value,v.YValue)).ToArray(),Declaration:declaration,GroupWorld:world);
        StockAnalyzer.Core.Rendering.AiChartImageRenderer.DrawGroupedSaved(ci,new(StockAnalyzer.Core.Rendering.AiChartPanelKind.Price,0,h),plot,new[]{item},SKColors.Black,default);
        Assert.Equal(gui.Pixels,img.Pixels);
        int sampleX=(int)Math.Round((.5+(.38-.5)*sx)*w),sampleY=(int)Math.Round((.5+(.45-.5)*sy)*h);
        Assert.Equal(4,Enumerable.Range(sampleY-8,17).Count(y=>gui.GetPixel(sampleX,y).Alpha>128));
        Assert.Equal(id,scene.HitTest(PanelKey.Main,new(sampleX,sampleY),tf));
        Assert.True(gui.Pixels.Count(px=>px.Alpha>128)>145);
    }

    [global::Avalonia.Headless.XUnit.AvaloniaFact]
    public void GroupScene_RealChartPointerSelectsCommittedLeafAndShiftCannotErase()
    {
        var date=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        using var vm=new StockAnalyzer.Avalonia.ViewModels.ChartViewModel{Candles=Enumerable.Range(0,40).Select(i=>new CoreCandleData(date.AddDays(i),100,110,90,105,100)).ToList(),CurrentTool=DrawingTool.Pointer};
        vm.UpdateDrawingCoordinator();
        var a=DrawingStoredPoint.CreateViewportNormalized(.25m,.30m);var b=DrawingStoredPoint.CreateViewportNormalized(.75m,.30m);
        var (doc,id)=GroupFixture(DrawingDeclaration.CaptureFreehand(new[]{a,b},Core.Drawing.StrokeSmoothingSettings.Default),new(.5,.3,0,.3,0,1.5,.5));
        using var staged=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(doc);
        var model=staged.Objects[ChartDrawingContextType.Standard].Single();
        vm.ObjectManager.LoadSnapshot(staged.Objects);staged.DetachObjects();vm.LayerService.InitializeLayers(staged.Layers[ChartDrawingContextType.Standard]);
        var chart=new StockAnalyzer.Avalonia.Views.Chart.ChartBaseControl{ViewModel=vm};
        var win=new global::Avalonia.Controls.Window{Width=800,Height=600,Content=chart};
        try{
            win.Show();void Render(){AvaloniaHeadlessPlatform.ForceRenderTimerTick();global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();}
            Render();Render();StockAnalyzer.Avalonia.Tests.TestHelpers.HeadlessWindowInput.WaitUntilHittable(win,new Point(100,120));
            var host=(StockAnalyzer.Avalonia.Views.Chart.ChartDataCoordinator)typeof(StockAnalyzer.Avalonia.Views.Chart.ChartBaseControl).GetField("_dataCoordinator",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(chart)!;
            var tf=host.Transform;Point at=new(chart.ChartMarginLeft+Math.Round(.5*tf.CanvasWidth),chart.ChartMarginTop+Math.Round(.6*tf.CanvasHeight));
            win.MouseMove(at);win.MouseDown(at,MouseButton.Left);win.MouseUp(at,MouseButton.Left);Render();
            Assert.Same(model,vm.ObjectManager.SelectedObject);Assert.Equal(id,TransformedGroupRegistry.Binding(model)!.PersistentId);
            string? refusal=null;vm.ObjectManager.ReportGroupRefusal=s=>refusal=s;int undo=vm.DrawingEditCoordinator!.UndoCount;
            win.MouseDown(at,MouseButton.Left,global::Avalonia.Input.RawInputModifiers.Shift);win.MouseUp(at,MouseButton.Left,global::Avalonia.Input.RawInputModifiers.Shift);Render();
            Assert.NotNull(refusal);Assert.Same(model,Assert.Single(vm.ObjectManager.Objects));Assert.Equal(undo,vm.DrawingEditCoordinator.UndoCount);
        }finally{win.Close();}
    }

    [Theory]
    [InlineData("HorizontalLine",false)] [InlineData("VerticalLine",false)] [InlineData("TrendLine",false)] [InlineData("Ray",false)]
    [InlineData("ParallelChannel",false)] [InlineData("ParallelChannel",true)]
    public void GroupLegacy_SourceEdgesAreTransformedOnceForLayerHitAndImage(string type,bool flat)
    {
        const int w=240,h=160;Guid id=Guid.NewGuid(),gid=Guid.NewGuid();var at=DateTime.UnixEpoch;const GroupCoordinateDomain dom=GroupCoordinateDomain.NormalizedScreenOverlay;
        var source=new[]{DrawingStoredPoint.CreateViewportNormalized(.30m,.40m),DrawingStoredPoint.CreateViewportNormalized(.65m,.55m),DrawingStoredPoint.CreateViewportNormalized(.50m,.72m)};
        int count=type is "HorizontalLine" or "VerticalLine"?1:type=="ParallelChannel"?3:2;
        var controls=source.Take(count).ToArray();var group=new GroupTransform2D(.5,.5,0,0,90,1.5,.5);
        var style=new Dictionary<string,object?>{{"color","#FFFF00FF"},{"thickness",4d}};
        if(type=="ParallelChannel"){style["isFilled"]=false;style["channelMode"]=flat?"FlatOpposite":"Parallel";}
        var record=new DrawingObjectRecord(id,type+"Object",PanelKey.Main,DrawingCoordinateKind.ViewportNormalized,controls,style){StoredLineage=new(Guid.NewGuid(),1,at,id)};
        var ag=new AdoptedTransformedGroup(new(gid,"g",DrawingOwnerKind.User,dom,group,new[]{new TransformedGroupChildRef(id,false,dom)}),new(Guid.NewGuid(),1,at,gid));
        var layer=new DrawingLayerRecord(Guid.NewGuid(),"L",PanelKey.Main,true,false,new[]{id},true);
        var state=new DrawingDocumentState(2,new("MSFT",TimeframeType.Daily),1,new[]{new DrawingContextState("Standard",new[]{layer},new[]{record},null,new[]{ag})});
        state=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.DeserializeFromJson(StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.SerializeToJson(state));
        var snap=Core.Services.ChartSpec.WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
        var workspace=new Core.Models.Settings.WorkspaceSettings{Name="LegacyGroup",SelectedTicker="MSFT",SelectedTimeframe="Daily",MaxCandleCount=30,ChartType="Candlestick"};
        var spec=Core.Services.ChartSpec.WorkspaceChartSpecAdapter.FromWorkspace(workspace,snap,drawings:state,options:new(WidthPx:400,HeightPx:240,IncludeSavedDrawings:true)).Value!;
        var json=Core.Models.ChartSpec.ChartSpecJsonOptions.Create();
        var round=System.Text.Json.JsonSerializer.Deserialize<Core.Models.ChartSpec.ChartSpecV1>(System.Text.Json.JsonSerializer.Serialize(spec,json),json)!;
        var bars=Enumerable.Range(0,30).Select(i=>new CandleData(at.AddDays(i),100,110,90,105,20)).ToArray();
        var projected=Core.Services.ChartSpec.ChartSpecImageProjector.Project(round,bars,snap);Assert.True(projected.IsSuccess);
        var item=Assert.Single(projected.Value!.Request.Drawings!);
        if(type=="ParallelChannel")Assert.Equal(flat?Core.Drawing.ChannelMode.FlatOpposite:Core.Drawing.ChannelMode.Parallel,item.ChannelMode);
        Assert.Equal(4d,item.UserPaint!.StrokeWidthPx);Assert.Equal((uint)SKColors.Magenta,item.UserPaint.StrokeArgb);
        using var mat=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(state);
        var manager=new ChartObjectManager();manager.LoadSnapshot(mat.Objects);mat.DetachObjects();
        try{
            var layers=new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();layers.InitializeLayers(mat.Layers[ChartDrawingContextType.Standard]);
            Assert.True(LayeredDrawingSceneFactory.TryBuildSnapshotScene(manager,layers,null,false,out var scene,out _));
            var tf=new ScreenSpaceCoordinateTransform(w,h);using var gui=new SKBitmap(w,h);using var raster=new SKBitmap(w,h);
            using var g=new SKCanvas(gui);using var c=new SKCanvas(raster);g.Clear(SKColors.Transparent);c.Clear(SKColors.Transparent);scene!.RenderPanel(g,PanelKey.Main,tf);
            var plot=new Core.Rendering.AiChartPlotTransform(0,0,w,h,0,100,30);
            var placed=Core.Rendering.AiChartImageRenderer.DrawGroupedSaved(c,new(Core.Rendering.AiChartPanelKind.Price,0,h),plot,new[]{item},SKColors.Black,default);
            Assert.True(Assert.Single(placed).IsVisible);Assert.Contains(gui.Pixels,v=>v==SKColors.Magenta);Assert.Equal(gui.Pixels,raster.Pixels);
            (double x,double y)=type switch{"HorizontalLine"=>(.51,.40),"VerticalLine"=>(.30,.65),"ParallelChannel"=>(.50,.72),_=>(.475,.475)};
            var hit=new Point((.5-.5*(y-.5))*w,(.5+1.5*(x-.5))*h);Assert.Equal(id,scene.HitTest(PanelKey.Main,hit,tf,2));
            if(type=="HorizontalLine" || type=="VerticalLine"){
                bool vertical=type=="HorizontalLine";var n=vertical?new global::Avalonia.Vector(1,0):new global::Avalonia.Vector(0,1);
                Assert.Equal(id,scene.HitTest(PanelKey.Main,hit+n*2.75,tf,3));Assert.Null(scene.HitTest(PanelKey.Main,hit+n*4.25,tf,3));
                Assert.Equal(4,Enumerable.Range(-8,17).Count(off=>gui.GetPixel((int)Math.Round(hit.X+n.X*off),(int)Math.Round(hit.Y+n.Y*off)).Alpha>128));}
            for(int i=0;i<12;i++){scene.RenderPanel(g,PanelKey.Main,tf);scene.HitTest(PanelKey.Main,hit,tf,2);}
            long before=GC.GetAllocatedBytesForCurrentThread();for(int i=0;i<100;i++){scene.RenderPanel(g,PanelKey.Main,tf);scene.HitTest(PanelKey.Main,hit,tf,2);}
            Assert.Equal(0,GC.GetAllocatedBytesForCurrentThread()-before);
        }finally{manager.Clear();}
    }

    [Fact]
    public void GroupLegacy_OrdinaryHorizontalRemainsHorizontalWithoutGroup()
    {
        const int w=160,h=80;var plot=new Core.Rendering.AiChartPlotTransform(0,0,w,h,0,100,30);
        var legacy=new Core.Rendering.AiChartDrawing(Core.Rendering.AiChartDrawingKind.HorizontalLine,new[]{new Core.Rendering.AiChartDrawingPoint(10,40)});
        using var a=new SKBitmap(w,h);using var b=new SKBitmap(w,h);using var ac=new SKCanvas(a);using var bc=new SKCanvas(b);
        ac.Clear(SKColors.Transparent);bc.Clear(SKColors.Transparent);var panel=new Core.Rendering.AiChartPanelRect(Core.Rendering.AiChartPanelKind.Price,0,h);
        var old=Core.Rendering.AiChartSavedDrawingRenderer.Draw(ac,panel,plot,new[]{legacy},SKColors.Magenta,default);
        var dispatch=Core.Rendering.AiChartImageRenderer.DrawGroupedSaved(bc,panel,plot,new[]{legacy},SKColors.Magenta,default);
        Assert.Equal(Assert.Single(old).Points,Assert.Single(dispatch).Points);Assert.Equal(a.Pixels,b.Pixels);
        int y=(int)plot.YPx(40);Assert.True(a.GetPixel(5,y).Alpha>0 && a.GetPixel(w-5,y).Alpha>0 && a.GetPixel(w/2,y-3).Alpha==0);
    }

    private class TestOrderTrackingChartObject : IChartObject
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public ChartObjectType Type => ChartObjectType.TrendLine;
        public string? CustomName { get; set; }
        public DrawingMoveAxisMode MoveAxisMode { get; set; } = DrawingMoveAxisMode.XY;
        public bool IsMoveAxisModeExplicit { get; set; }
        public List<ChartPoint> Points { get; set; } = new();
        public Color Color { get; set; } = Colors.Black;
        public double Thickness { get; set; } = 1.0;
        public bool IsSelected { get; set; }
        public bool IsVisible { get; set; } = true;
        public bool IsLocked { get; set; } = false;
        public int ZIndex { get; set; } = 0;
        public int Priority { get; set; } = 0;
        public int AnchorPointIndex { get; set; } = 0;
        public int PanelIndex { get; set; } = -1;
        public SKColor SkiaColor => SKColors.Black;

        public static readonly List<Guid> GlobalRenderExecutionLog = new();
        public bool ShouldHit { get; set; } = true;

        public void Render(SKCanvas canvas, ICoordinateTransform transform)
        {
            GlobalRenderExecutionLog.Add(Id);
        }

        public bool HitTest(Point screenPoint, ICoordinateTransform transform, double tolerance = ChartConstants.DefaultHitTestTolerance)
        {
            return ShouldHit;
        }

        public void Translate(TimeSpan timeDelta, decimal priceDelta) { }
    }

    private static ICoordinateTransform CreateTransform() =>
        new GenericCoordinateTransform(ChartAxisMode.Time, 1000, 500);

    [Fact]
    public void RenderAndHitTest_MaintainsExactOrderParity()
    {
        TestOrderTrackingChartObject.GlobalRenderExecutionLog.Clear();

        var scene = new LayeredDrawingScene();
        var mainKey = PanelKey.Main;
        var transform = CreateTransform();

        // 2 layers, 2 objects each (4 objects total)
        var obj0 = new TestOrderTrackingChartObject();
        var obj1 = new TestOrderTrackingChartObject();
        var obj2 = new TestOrderTrackingChartObject();
        var obj3 = new TestOrderTrackingChartObject();

        var pid0 = Guid.NewGuid();
        var pid1 = Guid.NewGuid();
        var pid2 = Guid.NewGuid();
        var pid3 = Guid.NewGuid();

        var dict = new Dictionary<Guid, IChartObject>
        {
            [pid0] = obj0,
            [pid1] = obj1,
            [pid2] = obj2,
            [pid3] = obj3
        };

        var layer1 = new DrawingLayerRecord(Guid.NewGuid(), "Layer Bottom", mainKey, isVisible: true, isEditLocked: false, new[] { pid0, pid1 });
        var layer2 = new DrawingLayerRecord(Guid.NewGuid(), "Layer Top", mainKey, isVisible: true, isEditLocked: false, new[] { pid2, pid3 });

        scene.UpdateScene(ChartDrawingContextType.Standard, 1, 1, new[] { layer1, layer2 }, dict);

        // 1. Verify Render order: forward scan 0, 1, 2, 3
        using var bitmap = new SKBitmap(100, 100);
        using var canvas = new SKCanvas(bitmap);

        scene.RenderPanel(canvas, mainKey, transform);

        Assert.Equal(4, TestOrderTrackingChartObject.GlobalRenderExecutionLog.Count);
        Assert.Equal(obj0.Id, TestOrderTrackingChartObject.GlobalRenderExecutionLog[0]);
        Assert.Equal(obj1.Id, TestOrderTrackingChartObject.GlobalRenderExecutionLog[1]);
        Assert.Equal(obj2.Id, TestOrderTrackingChartObject.GlobalRenderExecutionLog[2]);
        Assert.Equal(obj3.Id, TestOrderTrackingChartObject.GlobalRenderExecutionLog[3]);

        // 2. Verify HitTest order: backward scan picks top-most (pid3)
        var hitResult = scene.HitTest(mainKey, new Point(10, 10), transform);
        Assert.Equal(pid3, hitResult);
    }

    [Fact]
    public void HitTest_WhenTopLayerHidden_PicksObjectFromUnderlyingLayer()
    {
        var scene = new LayeredDrawingScene();
        var mainKey = PanelKey.Main;
        var transform = CreateTransform();

        var obj0 = new TestOrderTrackingChartObject();
        var obj1 = new TestOrderTrackingChartObject();
        var pid0 = Guid.NewGuid();
        var pid1 = Guid.NewGuid();

        var dict = new Dictionary<Guid, IChartObject>
        {
            [pid0] = obj0,
            [pid1] = obj1
        };

        // Layer 1 is visible, Layer 2 is hidden
        var layer1 = new DrawingLayerRecord(Guid.NewGuid(), "Layer Bottom", mainKey, isVisible: true, isEditLocked: false, new[] { pid0 });
        var layer2 = new DrawingLayerRecord(Guid.NewGuid(), "Layer Top", mainKey, isVisible: false, isEditLocked: false, new[] { pid1 });

        scene.UpdateScene(ChartDrawingContextType.Standard, 1, 1, new[] { layer1, layer2 }, dict);

        var hitResult = scene.HitTest(mainKey, new Point(10, 10), transform);
        Assert.Equal(pid0, hitResult); // Must pick pid0 since pid1 is in hidden layer
    }

    [Fact]
    public void HandleEraserAt_WhenTopObjectIsLocked_BlocksWithoutPenetration()
    {
        var scene = new LayeredDrawingScene();
        var mainKey = PanelKey.Main;
        var transform = CreateTransform();

        var backgroundObj = new TestOrderTrackingChartObject { IsLocked = false };
        var topLockedObj = new TestOrderTrackingChartObject { IsLocked = true }; // Deletion protection enabled

        var bgPid = Guid.NewGuid();
        var topPid = Guid.NewGuid();

        var dict = new Dictionary<Guid, IChartObject>
        {
            [bgPid] = backgroundObj,
            [topPid] = topLockedObj
        };

        var layer = new DrawingLayerRecord(Guid.NewGuid(), "Layer", mainKey, isVisible: true, isEditLocked: false, new[] { bgPid, topPid });
        scene.UpdateScene(ChartDrawingContextType.Standard, 1, 1, new[] { layer }, dict);

        bool deleted = scene.HandleEraserAt(
            mainKey,
            new Point(10, 10),
            transform,
            out var deletedPid,
            out bool isProtectedBlocked);

        Assert.False(deleted);
        Assert.Null(deletedPid);
        Assert.True(isProtectedBlocked); // Must stop at top locked object and not delete background object
    }

    [Fact]
    public void HandleEraserAt_WhenLayerIsEditLocked_BlocksWithoutPenetration()
    {
        var scene = new LayeredDrawingScene();
        var mainKey = PanelKey.Main;
        var transform = CreateTransform();

        var backgroundObj = new TestOrderTrackingChartObject { IsLocked = false };
        var topObj = new TestOrderTrackingChartObject { IsLocked = false };

        var bgPid = Guid.NewGuid();
        var topPid = Guid.NewGuid();

        var dict = new Dictionary<Guid, IChartObject>
        {
            [bgPid] = backgroundObj,
            [topPid] = topObj
        };

        var layer = new DrawingLayerRecord(Guid.NewGuid(), "Locked Layer", mainKey, isVisible: true, isEditLocked: true, new[] { bgPid, topPid });
        scene.UpdateScene(ChartDrawingContextType.Standard, 1, 1, new[] { layer }, dict);

        bool deleted = scene.HandleEraserAt(
            mainKey,
            new Point(10, 10),
            transform,
            out var deletedPid,
            out bool isProtectedBlocked);

        Assert.False(deleted);
        Assert.Null(deletedPid);
        Assert.True(isProtectedBlocked);
    }

    [Fact]
    public void HandleEraserAt_WhenUnprotected_ReturnsTopMostObject()
    {
        var scene = new LayeredDrawingScene();
        var mainKey = PanelKey.Main;
        var transform = CreateTransform();

        var backgroundObj = new TestOrderTrackingChartObject { IsLocked = false };
        var topObj = new TestOrderTrackingChartObject { IsLocked = false };

        var bgPid = Guid.NewGuid();
        var topPid = Guid.NewGuid();

        var dict = new Dictionary<Guid, IChartObject>
        {
            [bgPid] = backgroundObj,
            [topPid] = topObj
        };

        var layer = new DrawingLayerRecord(Guid.NewGuid(), "Normal Layer", mainKey, isVisible: true, isEditLocked: false, new[] { bgPid, topPid });
        scene.UpdateScene(ChartDrawingContextType.Standard, 1, 1, new[] { layer }, dict);

        bool deleted = scene.HandleEraserAt(
            mainKey,
            new Point(10, 10),
            transform,
            out var deletedPid,
            out bool isProtectedBlocked);

        Assert.True(deleted);
        Assert.Equal(topPid, deletedPid);
        Assert.False(isProtectedBlocked);
    }
}
