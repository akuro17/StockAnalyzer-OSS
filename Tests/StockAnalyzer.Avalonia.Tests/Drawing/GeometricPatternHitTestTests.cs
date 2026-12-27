using System;
using System.Collections.Generic;
using System.Linq;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Models.GeometricPattern;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class GeometricPatternHitTestTests(ITestOutputHelper output)
{
    private static readonly DateTime Origin = new(2026, 1, 1);
    private const int CanvasSize = 200;
    private const double Tolerance = 4;

    private static LinearCoordinateTransform Transform() =>
        new(Origin, Origin.AddDays(20), 0m, 200m, CanvasSize, CanvasSize);

    private static DetectedFormation Formation(GeometricFormationType type, bool brokenOut, double shift = 0) =>
        new(type, 4, 14, 0, 120 + shift, 0, 100 + shift, 0.8, false, Origin.AddDays(4), Origin.AddDays(14))
        {
            IsBrokenOut = brokenOut
        };

    private static GeometricPatternObject Create(params DetectedFormation[] formations) =>
        new(new ChartPoint(Origin.AddDays(1), 40m)) { Formations = formations };

    private static void SetEnabled(GeometricPatternObject obj, bool enabled)
    {
        obj.ShowChannels = enabled;
        obj.ShowWedges = enabled;
        obj.ShowTriangles = enabled;
        obj.ShowPennantsAndFlags = enabled;
        obj.ShowMegaphone = enabled;
    }

    private static int NonTransparentPixels(GeometricPatternObject obj, ICoordinateTransform transform)
    {
        using var bitmap = new SKBitmap(CanvasSize, CanvasSize);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        obj.Render(canvas, transform);
        canvas.Flush();
        return bitmap.Pixels.Count(p => p.Alpha != 0);
    }

    [Fact]
    public void AllTypes_EnabledAndBrokenOut_RequiredForDrawingRowsAndHitTest()
    {
        var transform = Transform();
        var discrepancies = new List<string>();
        // The anchor is far from both line interiors. Do not let anchor hit disguise visibility.
        var upper = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 120m));
        var lower = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 100m));
        foreach (var type in Enum.GetValues<GeometricFormationType>())
        foreach (bool enabled in new[] { false, true })
        foreach (bool brokenOut in new[] { false, true })
        {
            var obj = Create(Formation(type, brokenOut));
            SetEnabled(obj, enabled);
            bool expected = enabled && brokenOut;
            int pixels = NonTransparentPixels(obj, transform);
            var rows = obj.GetCalculatedValues(Origin.AddDays(9));
            bool upperHit = obj.HitTest(upper, transform, Tolerance);
            bool lowerHit = obj.HitTest(lower, transform, Tolerance);
            output.WriteLine($"{type} enabled={enabled} brokenOut={brokenOut} expected={expected} upperHit={upperHit} lowerHit={lowerHit} pixels={pixels} rows={rows.Count}");
            Assert.Equal(expected, pixels > 0);
            Assert.Equal(expected ? 2 : 0, rows.Count);
            if (expected) Assert.Equal(1m, rows[0].NumericValue);
            if (upperHit != expected || lowerHit != expected)
                discrepancies.Add($"{type} enabled={enabled} brokenOut={brokenOut}: expected={expected}, upper={upperHit}, lower={lowerHit}");
        }
        Assert.Empty(discrepancies);
    }

    [Fact]
    public void AnchorAndEmptyFormations_PreserveInclusiveTolerance()
    {
        var transform = Transform();
        var obj = Create();
        var anchor = transform.ChartToScreen(obj.Points[0]);
        var boundary = new global::Avalonia.Point(anchor.X + Tolerance, anchor.Y + Tolerance);
        var outside = new global::Avalonia.Point(anchor.X + Tolerance + 0.01, anchor.Y);
        Assert.True(obj.HitTest(boundary, transform, Tolerance));
        Assert.False(obj.HitTest(outside, transform, Tolerance));
        obj.Formations = null;
        Assert.True(obj.HitTest(boundary, transform, Tolerance));
        Assert.False(obj.HitTest(outside, transform, Tolerance));
        Assert.False(new GeometricPatternObject().HitTest(anchor, transform, Tolerance));

        obj.Formations = new[] { Formation(GeometricFormationType.HorizontalBox, brokenOut: false) };
        obj.IsSelected = true;
        Assert.True(NonTransparentPixels(obj, transform) > 0); // The independent anchor handle still draws.
        Assert.True(obj.HitTest(boundary, transform, Tolerance));
        Assert.False(obj.HitTest(outside, transform, Tolerance));
    }

    [Fact]
    public void OverlappingFormations_OnlyVisibleOnesContributeToHitAndRows()
    {
        var transform = Transform();
        var obj = Create(
            Formation(GeometricFormationType.HorizontalBox, brokenOut: false, shift: 15),
            Formation(GeometricFormationType.AscendingTriangle, brokenOut: true, shift: 40),
            Formation(GeometricFormationType.HorizontalBox, brokenOut: true));
        obj.ShowTriangles = false;

        var overlap = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 120m));
        var hiddenOnly = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 135m));
        var filteredOnly = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 160m));
        bool sharedHit = obj.HitTest(overlap, transform, Tolerance);
        bool hiddenHit = obj.HitTest(hiddenOnly, transform, Tolerance);
        bool filteredHit = obj.HitTest(filteredOnly, transform, Tolerance);
        output.WriteLine($"shared={sharedHit} hiddenOnly={hiddenHit} filteredOnly={filteredHit}");
        Assert.True(sharedHit);
        Assert.False(filteredHit);
        var rows = obj.GetCalculatedValues(Origin.AddDays(9));
        Assert.Equal(2, rows.Count);
        Assert.Equal(1m, rows[0].NumericValue);
        Assert.Equal("Formation #1 (HorizontalBox)", rows[1].Label);
        Assert.False(hiddenHit);
    }

    [Fact]
    public void VisibleFormation_PreservesExistingRectangleAndTolerance()
    {
        var transform = Transform();
        var obj = Create(Formation(GeometricFormationType.HorizontalBox, brokenOut: true));
        var upper = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 120m));
        var middle = transform.ChartToScreen(new ChartPoint(Origin.AddDays(9), 110m));
        Assert.True(obj.HitTest(middle, transform, Tolerance));
        Assert.True(obj.HitTest(new global::Avalonia.Point(upper.X, upper.Y - Tolerance), transform, Tolerance));
        Assert.False(obj.HitTest(new global::Avalonia.Point(upper.X, upper.Y - Tolerance - 0.01), transform, Tolerance));
    }

    [Fact]
    public void CatalogAndFactories_StillContainTheSame29Tools()
    {
        Assert.Equal(29, DrawingValueCatalog.All.Count);
        Assert.Equal(29, DrawingValueCatalogGuardTests.Factories.Count);
        Assert.Equal(DrawingValueCatalog.All.Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal),
            DrawingValueCatalogGuardTests.Factories.Keys.OrderBy(n => n, StringComparer.Ordinal));
    }
}
