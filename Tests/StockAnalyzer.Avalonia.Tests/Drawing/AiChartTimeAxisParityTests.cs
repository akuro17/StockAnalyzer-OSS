using System;
using System.Linq;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

/// <summary>
/// The time to bar-position rule of the AI chart image (<see cref="AiChartTimeAxis"/>, Core) must be the rule of the application's chart: <see cref="GenericCoordinateTransform.GetFractionalIndex"/>
/// of the Gapless time axis. This compares the two on the same time maps, on a bar, between bars, over a weekend, before the first and after the last bar, and for maps that span no time.
/// </summary>
public sealed class AiChartTimeAxisParityTests
{
    private static DateTime[] WeekdayBars(int count)
    {
        var times = new System.Collections.Generic.List<DateTime>();
        DateTime day = new(2026, 1, 5);
        while (times.Count < count)
        {
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                times.Add(day);
            }

            day = day.AddDays(1);
        }

        return times.ToArray();
    }

    [Fact]
    public void GroupFullAxis_InverseEndpointsWeekendPrependAndRange()
    {
        var friday=new DateTime(2026,1,9);
        var map=new[]{friday,friday.AddDays(3)};
        Assert.False(AiChartTimeAxis.TryTimeAt(Array.Empty<DateTime>(),0,out _));
        foreach(double x in new[]{-2d,0d,.5d,1d,2d}) {
            Assert.True(AiChartTimeAxis.TryTimeAt(map,x,out var t));Assert.Equal(x,AiChartTimeAxis.BarPosition(map,t),10);
        }
        Assert.True(AiChartTimeAxis.TryTimeAt(new[]{friday},-1,out var before));Assert.Equal(friday.AddDays(-1),before);
        Assert.False(AiChartTimeAxis.TryTimeAt(new[]{DateTime.MinValue},-1,out _));
        Assert.False(AiChartTimeAxis.TryTimeAt(new[]{DateTime.MaxValue},1,out _));
        var longer=new[]{friday.AddDays(-1),friday,map[1]};var sample=friday.AddHours(36);
        foreach(double scale in new[]{1d,2d}) {
            double a=AiChartTimeAxis.BarPosition(map,sample)*scale+3;
            double b=AiChartTimeAxis.BarPosition(longer,sample)*scale+3-1;
            Assert.Equal(scale-1,b-a,10);
        }
    }

    [Theory]
    [InlineData(0,"text")] [InlineData(2,"text")] [InlineData(0,"path")] [InlineData(2,"path")] [InlineData(0,"freehand")]
    public void GroupFullAxis_RealLayerAndImageUseSameWindow(int start,string kind)
    {
        const int width=300,height=164;var times=WeekdayBars(7);int size=times.Length-start;
        var a=times[4].AddHours(12);var b=times[5].AddHours(6);
        var raw=DrawingStoredPoint.CreateUtc(DateTime.SpecifyKind(a,DateTimeKind.Utc),40m);
        var raw2=DrawingStoredPoint.CreateUtc(DateTime.SpecifyKind(b,DateTimeKind.Utc),60m);
        var d=kind=="text"?DrawingDeclaration.CaptureText(raw,"FL",new(){RotationDegrees=17}):
          kind=="path"?DrawingDeclaration.CapturePath(new(){Domain=VectorPathCoordinateDomain.DataTimePrice,Style=new(){StrokeWidthPx=2},
             Commands=new[]{VectorPathCommand.MoveTo(VectorPathPoint.Data(raw.UtcTime!.Value,40)),VectorPathCommand.LineTo(VectorPathPoint.Data(raw2.UtcTime!.Value,60))}}):
          DrawingDeclaration.CaptureFreehand(new[]{raw,raw2},Core.Drawing.StrokeSmoothingSettings.Default);
        var (doc,id)=LayeredDrawingSceneTests.GroupFixture(d,new(0,0,.25,4,0,.85,1));
        using var staged=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(doc);
        var tf=new GenericCoordinateTransform(ChartAxisMode.GaplessTime,width,height);tf.SetTimeMap(times);
        tf.UpdateCanvasSize(width,height,0,0,width,height);tf.SetTimeRange(times[start],times[^1]);tf.SetPriceRange(0,100);
        var manager=new ChartObjectManager();manager.LoadSnapshot(staged.Objects);staged.DetachObjects();
        try {
            var layers=new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();layers.InitializeLayers(staged.Layers[ChartDrawingContextType.Standard]);
            Assert.True(LayeredDrawingSceneFactory.TryBuildSnapshotScene(manager,layers,null,false,out var scene,out _));
            using var gui=new SkiaSharp.SKBitmap(width,height);using var image=new SkiaSharp.SKBitmap(width,height);
            using var g=new SkiaSharp.SKCanvas(gui);using var c=new SkiaSharp.SKCanvas(image);g.Clear(SkiaSharp.SKColors.Transparent);c.Clear(SkiaSharp.SKColors.Transparent);
            scene!.RenderPanel(g,PanelKey.Main,tf);
            int top=(int)tf.GetYFromPrice(100),bottom=(int)tf.GetYFromPrice(0);
            var axis=new AiChartPlotTransform(0,top,width,bottom-top,0,100,size);
            Assert.Equal(axis.CenterXPx(0d),tf.GetXFromIndex(start),8);
            var world=DrawingGroupWorld.Leaves(doc.Contexts[0].TransformedGroups!.Select(x=>x.Group).ToArray())[id] with {FullTimeMap=times,WindowStart=start};
            var controls=d.Controls.Select(q=>new AiChartDrawingPoint(AiChartTimeAxis.BarPosition(times,q.UtcTime!.Value)-start,q.YValue)).ToArray();
            var candles=times.Skip(start).Select(t=>new Core.Models.CandleData(t,35,80,20,55,10)).ToArray();
            var entry=new AiChartDrawing(AiChartDrawingKind.Declaration,controls,Declaration:d,GroupWorld:world);
            var placed=AiChartImageRenderer.DrawGroupedSaved(c,new(AiChartPanelKind.Price,top,bottom-top),axis,new[]{entry},SkiaSharp.SKColors.Black,default,candles)[0];
            var pos=AiChartTimeAxis.BarPosition(times,a)*.85+.25;var x=tf.GetXFromIndex(pos);var y=tf.GetYFromPrice(44);
            Assert.Equal(x,placed.Points[0].XPx,6);Assert.Equal(y,placed.Points[0].YPx,6);
            Assert.Equal(id,scene.HitTest(PanelKey.Main,new(x,y),tf,3));Assert.Contains(gui.Pixels,v=>v.Alpha!=0);
            Assert.Equal(gui.Pixels,image.Pixels);
            var f=TransformedGroupRegistry.Binding(manager.Objects.Single())!;
            var reverse=f.ScreenToChart(new(x,y));Assert.InRange(Math.Abs((reverse.Time-a).Ticks),0,1);Assert.Equal(40m,decimal.Round(reverse.Price,8));
        } finally{manager.Clear();}
    }

    [Theory] [InlineData(2d,0d)] [InlineData(1d,15d)]
    public void GroupLogPath_TransformsPriceBeforeLogAndHitsSameEdge(double scale,double translate)
    {
        const int width=320,height=180;var times=WeekdayBars(8);
        var a=DrawingStoredPoint.CreateUtc(DateTime.SpecifyKind(times[2],DateTimeKind.Utc),20m);
        var b=DrawingStoredPoint.CreateUtc(DateTime.SpecifyKind(times[4],DateTimeKind.Utc),20m);
        var path=DrawingDeclaration.CapturePath(new(){Domain=VectorPathCoordinateDomain.DataTimePrice,Style=new(){StrokeWidthPx=3},Commands=new[]{
            VectorPathCommand.MoveTo(VectorPathPoint.Data(a.UtcTime!.Value,a.YValue)),VectorPathCommand.LineTo(VectorPathPoint.Data(b.UtcTime!.Value,b.YValue))}});
        var(doc,id)=LayeredDrawingSceneTests.GroupFixture(path,new(3,0,0,translate,0,scale,scale));using var staged=StockAnalyzer.Avalonia.Drawing.Serialization.DrawingDocumentCodec.Materialize(doc);
        var tf=new GenericCoordinateTransform(ChartAxisMode.GaplessTime,width,height){PriceScale=Core.Models.PriceScaleType.Log};tf.SetTimeMap(times);
        tf.UpdateCanvasSize(width,height,0,0,width,height);tf.SetTimeRange(times[0],times[^1]);tf.SetPriceRange(10,100);
        var manager=new ChartObjectManager();manager.LoadSnapshot(staged.Objects);staged.DetachObjects();
        try{
            var layers=new StockAnalyzer.Avalonia.Services.Drawing.DrawingLayerService();layers.InitializeLayers(staged.Layers[ChartDrawingContextType.Standard]);
            Assert.True(LayeredDrawingSceneFactory.TryBuildSnapshotScene(manager,layers,null,false,out var scene,out _));
            using var gu=new SkiaSharp.SKBitmap(width,height);using var pn=new SkiaSharp.SKBitmap(width,height);using var g=new SkiaSharp.SKCanvas(gu);using var c=new SkiaSharp.SKCanvas(pn);
            g.Clear(SkiaSharp.SKColors.Transparent);c.Clear(SkiaSharp.SKColors.Transparent);scene!.RenderPanel(g,PanelKey.Main,tf);
            var q=20m*(decimal)scale+(decimal)translate;double expectedY=tf.GetYFromPrice(q),expectedX=tf.GetXFromIndex(3);
            Assert.Equal(id,scene.HitTest(PanelKey.Main,new(expectedX,expectedY),tf,2));
            Assert.Null(scene.HitTest(PanelKey.Main,new(expectedX,tf.GetYFromPrice(20m)),tf,2));
            int top=(int)tf.GetYFromPrice(100),bottom=(int)tf.GetYFromPrice(10);
            var plot=new AiChartPlotTransform(0,top,width,bottom-top,10,100,times.Length,Core.Models.PriceScaleType.Log);
            var controls=new[]{new AiChartDrawingPoint(2,20),new AiChartDrawingPoint(4,20)};
            var world=DrawingGroupWorld.Leaves(doc.Contexts[0].TransformedGroups!.Select(x=>x.Group).ToArray())[id] with{FullTimeMap=times};
            var candles=times.Select(t=>new Core.Models.CandleData(t,25,90,10,55,150)).ToArray();
            var placement=AiChartImageRenderer.DrawGroupedSaved(c,new(AiChartPanelKind.Price,top,bottom-top),plot,new[]{new AiChartDrawing(AiChartDrawingKind.Declaration,controls,Declaration:path,GroupWorld:world)},SkiaSharp.SKColors.Black,default,candles,Core.Models.PriceScaleType.Log)[0];
            Assert.Equal(plot.YPx(q),placement.Points[0].YPx,6);Assert.Contains(gu.Pixels,x=>x.Alpha>0);Assert.Equal(gu.Pixels,pn.Pixels);
        }finally{manager.Clear();}
    }

    private static double Chart(DateTime[] map, DateTime time)
    {
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 1000, 500);
        transform.SetTimeMap(map);
        return transform.GetFractionalIndex(time);
    }

    public static TheoryData<int> MapSizes => new() { 1, 2, 3, 5, 12, 60 };

    [Theory]
    [MemberData(nameof(MapSizes))]
    public void TheImageRuleEqualsTheChartRule_OnBars_BetweenBars_OverWeekends_AndOutsideTheMap(int count)
    {
        DateTime[] map = WeekdayBars(count);
        DateTime first = map[0];
        DateTime last = map[^1];

        var probes = map
            .Concat(new[] { last.AddHours(7), last.AddDays(12), first.AddMinutes(1) })
            .Concat(map.Select(t => t.AddHours(30)))
            .Concat(map.Select(t => t.AddMinutes(-90)))
            .Concat(new[] { first })
            .ToArray();

        foreach (DateTime time in probes)
        {
            Assert.Equal(Chart(map, time), AiChartTimeAxis.BarPosition(map, time), 9);
        }
    }

    [Theory]
    [MemberData(nameof(MapSizes))]
    public void BeforeFirstBar_ChartAndImageAgreeAndRoundTrip(int count)
    {
        DateTime[] map = WeekdayBars(count);
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 1000, 500);
        transform.SetTimeMap(map);

        var probes = new[] { map[0].AddHours(-5), map[0].AddDays(-9), map[0].AddDays(-40) };
        foreach (DateTime time in probes)
        {
            double position = AiChartTimeAxis.BarPosition(map, time);
            Assert.True(position < 0);
            Assert.InRange(Math.Abs((transform.GetTimeFromFractionalIndex(position) - time).TotalSeconds), 0, 1);
        }
        Assert.True(probes.All(t => transform.GetFractionalIndex(t) < 0),
            string.Join("; ", probes.Select(t => FormattableString.Invariant(
                $"{t:O} chart={transform.GetFractionalIndex(t):R} image={AiChartTimeAxis.BarPosition(map, t):R}"))));
        foreach (var time in probes)
        {
            double index = transform.GetFractionalIndex(time);
            Assert.Equal(AiChartTimeAxis.BarPosition(map, time), index, 9);
            Assert.InRange(Math.Abs((transform.GetTimeFromFractionalIndex(index) - time).TotalMilliseconds), 0, 1);
        }
    }

    [Fact]
    public void HalfDayBeforeTwoDailyBars_DoesNotAliasSecondBar()
    {
        var map = WeekdayBars(2);
        Assert.Equal(-1d, Chart(map, map[0].AddHours(-12)));
        Assert.Equal(0d, Chart(map, map[0]));
        Assert.Equal(1d, Chart(map, map[1]));
    }

    [Theory]
    [InlineData(1, 600, 600)]
    [InlineData(2, 525, 675)]
    [InlineData(3, 440, 760)]
    [InlineData(120, 22.67667516011294, 1177.3233248398872)]
    public void DailyFullRange_ProjectsBothEdgesInsidePlot(int count, double firstX, double lastX)
    {
        var map = Enumerable.Range(0, count).Select(i => new DateTime(2026, 1, 5).AddDays(i)).ToArray();
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, 1200, 500);
        transform.SetTimeMap(map);
        // One daily interval on each side plus the half-interval transform padding.
        transform.SetTimeRange(map[0].AddHours(-36), map[^1].AddHours(36));
        Assert.Equal(firstX, transform.GetXFromTime(map[0]), 6);
        Assert.Equal(lastX, transform.GetXFromTime(map[^1]), 6);
    }

    [Fact]
    public void ATimeMapThatSpansNoTime_UsesTheSameOneDayInterval()
    {
        DateTime[] equal = { new(2026, 1, 5), new(2026, 1, 5), new(2026, 1, 5) };

        foreach (DateTime time in new[] { equal[0].AddDays(-1), equal[0], equal[0].AddDays(3) })
        {
            Assert.Equal(Chart(equal, time), AiChartTimeAxis.BarPosition(equal, time), 9);
        }
    }
}
