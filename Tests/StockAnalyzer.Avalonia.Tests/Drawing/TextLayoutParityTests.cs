using System;
using System.Linq;
using SkiaSharp;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.ChartSpec;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using Xunit;
using Point = global::Avalonia.Point;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class TextLayoutParityTests
{
    [Theory]
    [InlineData("freehand")] [InlineData("text")]
    public void DeclaredViewport_UsesPanelNotTimeOrPriceScale(string key)
    {
        var p=DrawingStoredPoint.CreateViewportNormalized(.5m,.5m);
        var decl=key=="text"?DrawingDeclaration.CaptureText(p,"viewport",new()):DrawingDeclaration.CaptureFreehand(
            new[]{DrawingStoredPoint.CreateViewportNormalized(.25m,.25m),p,DrawingStoredPoint.CreateViewportNormalized(.75m,.75m)},
            StockAnalyzer.Core.Drawing.StrokeSmoothingSettings.Default);
        IChartObject obj=key=="text"?new TextObject(default):new FreehandObject();
        using var dispose=(IDisposable)obj; DrawingDocumentCodec.RestoreDeclaration(obj,decl);
        var normal=new LinearCoordinateTransform(new(2026,1,1),new(2026,1,15),100,200,256,192);
        var screen=new ScreenSpaceCoordinateTransform(256,192);
        using var a=new SKBitmap(256,192);using var b=new SKBitmap(256,192);using var ac=new SKCanvas(a);using var bc=new SKCanvas(b);
        ac.Clear(SKColors.Transparent);bc.Clear(SKColors.Transparent);
        obj.Render(ac,screen);obj.Render(bc,normal);Assert.Equal(a.Pixels,b.Pixels);
        Assert.Contains(b.Pixels,c=>c.Alpha>0);Assert.True(obj.HitTest(new(128,96),normal));
    }

    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void DeclarationEdit_PreservesExactCoordinateAcrossAppearanceAndGeometryChanges(bool useText)
    {
        const decimal x=.1234567890123456789012345678m;
        var original=DrawingStoredPoint.CreateViewportNormalized(x,0.25m);
        var d=useText?DrawingDeclaration.CaptureText(original,"before",new()):DrawingDeclaration.CaptureFreehand(
            new[]{original,DrawingStoredPoint.CreateViewportNormalized(.75m,.5m)},StockAnalyzer.Core.Drawing.StrokeSmoothingSettings.Default);
        var manager=new ChartObjectManager();IChartObject obj=useText?new TextObject(default):new FreehandObject();
        DrawingDocumentCodec.RestoreDeclaration(obj,d); Assert.True(manager.AddObject(obj));
        if(obj is TextObject txt)txt.Text="after";else ((FreehandObject)obj).ApplySmoothingSettings(
            StockAnalyzer.Core.Drawing.StrokeSmoothingSettings.Default with {Tension=.25,Mode=StockAnalyzer.Core.Drawing.StrokeSmoothingMode.CatmullRomUniform});
        DrawingStoredPoint Current()=>DrawingDocumentCodec.Capture(manager,new("MSFT",TimeframeType.Daily),1)
            .Contexts.Single(c=>c.Objects.Count>0).Objects.Single().Declaration!.Controls[0];
        Assert.Equal(x,Current().XValue);
        obj.Points[0]=new ChartPoint(obj.Points[0].Time,.75m);
        var changedY=Current();Assert.Equal(x,changedY.XValue);Assert.Equal(.75m,changedY.YValue);
        obj.Points[0]=new ChartPoint(obj.Points[0].Time.AddTicks(ScreenSpaceCoordinateTransform.NormalizedTimeSpanTicks/8),.75m);
        Assert.Equal(x+.125m,Current().XValue);manager.Clear();
    }

    [Theory] [InlineData("freehand")] [InlineData("text")]
    public void EditedPaintAndSubbar_RealGuiAndChartSpecImage(string kind)
    {
        var initial=DrawingStoredPoint.CreateIndex(1.5m,50m);
        var source=kind=="text"?DrawingDeclaration.CaptureText(initial,"missing"+char.ConvertFromUtf32(0x10ffff),new(){FontFamily="EXT_missing"}):
            DrawingDeclaration.CaptureFreehand(new[]{initial,DrawingStoredPoint.CreateIndex(2.25m,50m)},StockAnalyzer.Core.Drawing.StrokeSmoothingSettings.Default);
        var manager=new ChartObjectManager();IChartObject obj=kind=="text"?new TextObject(default):new FreehandObject();
        DrawingDocumentCodec.RestoreDeclaration(obj,source);Assert.True(manager.AddObject(obj));
        try
        {
            obj.Color=global::Avalonia.Media.Colors.Magenta;obj.Thickness=4;
            if(obj is TextObject t)t.Text+="!";
            var state=DrawingDocumentCodec.DeserializeFromJson(DrawingDocumentCodec.SerializeToJson(DrawingDocumentCodec.Capture(manager,new("MSFT",TimeframeType.Daily),2)));
            var snapshot=WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
            var workspace=new WorkspaceSettings{Name="T",SelectedTicker="MSFT",SelectedTimeframe="Daily",ChartType="Candlestick",MaxCandleCount=30};
            var spec=WorkspaceChartSpecAdapter.FromWorkspace(workspace,snapshot,drawings:state,options:new(WidthPx:400,HeightPx:240,IncludeSavedDrawings:true)).Value!;
            Assert.Equal(1.5m,Assert.Single(spec.Drawings).Declaration!.Controls[0].XValue);
            var candles=Enumerable.Range(0,4).Select(i=>new StockAnalyzer.Core.Models.CandleData(new DateTime(2025,1,1,0,0,0,DateTimeKind.Utc).AddDays(i),45,60,40,50,100)).ToArray();
            var projection=ChartSpecImageProjector.Project(spec,candles,snapshot);Assert.True(projection.IsSuccess);
            var drawing=Assert.Single(projection.Value!.Request.Drawings!);Assert.Equal(1.5,drawing.Points[0].BarIndex);
            Assert.Equal(0xffff00ffu,drawing.UserPaint!.StrokeArgb);Assert.Equal(4,drawing.UserPaint.StrokeWidthPx);
            var tf=new GenericCoordinateTransform(ChartAxisMode.Index,256,192);tf.SetIndexRange(0,3);tf.SetPriceRange(0,100);
            using var gui=new SKBitmap(256,192);using var image=new SKBitmap(256,192);using var gc=new SKCanvas(gui);using var ic=new SKCanvas(image);
            gc.Clear(SKColors.Transparent);ic.Clear(SKColors.Transparent);
            obj.IsSelected=false;obj.Render(gc,tf);
            var place=DrawingDeclarationRenderer.Draw(0,ic,drawing.Declaration!,drawing.Points,new(0,0,256,192,0m,100m,4),new(0,0,256,192),candles,
                PriceScaleType.Linear,userPaint:drawing.UserPaint);
            Assert.Equal(tf.GetXFromIndex(1.5),place.Points[0].XPx,8);Assert.Equal(tf.GetYFromPrice(50m),place.Points[0].YPx,8);
            static bool Magenta(SKColor c)=>c.Red==255&&c.Blue==255&&c.Green==0&&c.Alpha>0;
            Assert.Contains(gui.Pixels,Magenta);Assert.Equal(gui.Pixels.Select(Magenta),image.Pixels.Select(Magenta));
            if(obj is TextObject text){Assert.Contains(0x10ffff,place.FontReport!.MissingCodePointsSample);Assert.Equal(text.LastFontReport!.MissingGlyphCount,place.FontReport.MissingGlyphCount);}
        }finally{manager.Clear();}
    }

    [Theory] [InlineData("-0.75")] [InlineData("4000000000000000000.75")]
    public void LogicalControl_OutsideTickDomainStillReeditsWithoutLosingX(string accepted)
    {
        var x=decimal.Parse(accepted,System.Globalization.CultureInfo.InvariantCulture);
        var decl=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateIndex(x,10m),"before",new());
        var mgr=new ChartObjectManager();var text=new TextObject(default);DrawingDocumentCodec.RestoreDeclaration(text,decl);mgr.AddObject(text);
        text.Text="after";var saved=DrawingDocumentCodec.Capture(mgr,new("MSFT",TimeframeType.Daily),1);
        Assert.Equal(x,saved.Contexts.SelectMany(c=>c.Objects).Single().Declaration!.Controls[0].XValue);mgr.Clear();
    }

    private static LinearCoordinateTransform CreateTransform() =>
        new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc), 100m, 200m, 400, 400);

    [Fact]
    public void DrawingFontHelper_ResolveTypefaceWithReport_ReportsTruthfulFallback()
    {
        const string nonexistent = "MissingFamily_CMT17_Test_XYZ";
        (SKTypeface typeface, FontResolutionReport report) = DrawingFontHelper.ResolveTypefaceWithReport(
            nonexistent,
            "Sample Text",
            isBold: true,
            isItalic: false);

        Assert.NotNull(typeface);
        Assert.Equal(nonexistent, report.RequestedFamily);
        Assert.True(report.IsFamilyFallback);
        Assert.NotEqual(nonexistent, report.ResolvedFamily);
    }

    [Fact]
    public void TextObject_WordWrappingAndLineSpacing_ProduceBoundedWidthAndTallerHeight()
    {
        LinearCoordinateTransform transform = CreateTransform();
        var anchor = new ChartPoint(new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), 150m);

        using var unwrapped = new TextObject(anchor, "Short") { LineSpacingFactor = 1.0f };
        using var wrapped = new TextObject(anchor, "FirstSecondThirdFourth FifthSixthSeventhEighth")
        {
            MaxWidthPx = 70f,
            LineSpacingFactor = 1.8f,
            LetterSpacingPx = 1.5f
        };

        using var paint = new SKPaint { IsAntialias = true, TextSize = (float)wrapped.FontSize, Typeface = DrawingThemeContext.DefaultTextTypeface };
        string[] wrappedLines = MultilineTextRenderer.SplitAndWrapLines(wrapped.Text, paint, wrapped.MaxWidthPx, wrapped.LetterSpacingPx);
        Assert.True(wrappedLines.Length >= 2);

        SKSize compactSize = MultilineTextRenderer.MeasureBlock(paint, wrappedLines, 1.0f, 0f);
        SKSize expandedSize = MultilineTextRenderer.MeasureBlock(paint, wrappedLines, wrapped.LineSpacingFactor, wrapped.LetterSpacingPx);
        Assert.True(expandedSize.Height > compactSize.Height);
        Assert.True(expandedSize.Width > compactSize.Width);

        using var surface = SKSurface.Create(new SKImageInfo(400, 400));
        wrapped.Render(surface.Canvas, transform);
    }

    [Fact]
    public void TextObject_RotationAndInverseHitTest_FollowRotatedGeometry()
    {
        LinearCoordinateTransform transform = CreateTransform();
        var anchor = transform.ScreenToChart(new Point(200, 200));

        // Long narrow horizontal text rotated 90 degrees so top/bottom away from center becomes active box,
        // while far-left/right along horizontal axis exits the box.
        using var textObj = new TextObject(anchor, "WIDE_LABEL_TEXT_HERE")
        {
            RotationDegrees = 90f,
            BackgroundPadding = 4f
        };

        Point center = transform.ChartToScreen(anchor);
        Assert.True(textObj.HitTest(new Point(center.X, center.Y + 40), transform));
        Assert.False(textObj.HitTest(new Point(center.X + 40, center.Y), transform));

        using var bmp = new SKBitmap(400, 400);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.Transparent);
        textObj.Render(canvas, transform);
        Assert.Contains(bmp.Pixels, p => p.Alpha > 0);
    }

    [Fact]
    public void DrawingDocumentCodec_RoundtripsExtendedTypographyProperties()
    {
        var manager = new ChartObjectManager();
        var textObj = new TextObject(new ChartPoint(new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc), 120m), "Breakout Note")
        {
            IsBold = true,
            IsItalic = true,
            LetterSpacingPx = 1.5f,
            LineSpacingFactor = 1.6f,
            MaxWidthPx = 140f,
            RotationDegrees = -15f
        };
        manager.AddObject(textObj);

        DrawingDocumentState captured = DrawingDocumentCodec.Capture(manager, new DrawingDocumentKey("SPY", TimeframeType.Daily), revision: 1);
        string json = DrawingDocumentCodec.SerializeToJson(captured);
        DrawingDocumentState roundtripped = DrawingDocumentCodec.DeserializeFromJson(json);

        using MaterializedDrawingDocument materialized = DrawingDocumentCodec.Materialize(roundtripped);
        TextObject restored = Assert.IsType<TextObject>(Assert.Single(materialized.Objects[ChartDrawingContextType.Standard]));
        Assert.True(restored.IsBold);
        Assert.True(restored.IsItalic);
        Assert.Equal(1.5f, restored.LetterSpacingPx);
        Assert.Equal(1.6f, restored.LineSpacingFactor);
        Assert.Equal(140f, restored.MaxWidthPx);
        Assert.Equal(-15f, restored.RotationDegrees);
    }
}
