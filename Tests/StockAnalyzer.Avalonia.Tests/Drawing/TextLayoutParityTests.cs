using System;
using System.Linq;
using SkiaSharp;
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
