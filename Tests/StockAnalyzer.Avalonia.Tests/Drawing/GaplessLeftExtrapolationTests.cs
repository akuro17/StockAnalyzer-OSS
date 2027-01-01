using System;
using System.Linq;
using Avalonia;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class GaplessLeftExtrapolationTests
{
    private const int Width = 1200;
    private const int Height = 500;
    private static readonly DateTime First = new(2026, 1, 5);
    private static readonly DateTime Last = First.AddDays(1);
    private static readonly DateTime Before = First.AddHours(-12);

    private static GenericCoordinateTransform CreateTransform()
    {
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, Width, Height);
        transform.SetTimeMap(new[] { First, Last });
        transform.SetTimeRange(First.AddDays(-1), Last.AddHours(36));
        transform.SetPriceRange(10m, 100m);
        return transform;
    }

    [Fact]
    public void EmptyAndExtremeMaps_PreserveFallbackAndSignedOrdering()
    {
        var transform = new GenericCoordinateTransform(ChartAxisMode.GaplessTime, Width, Height);
        Assert.Equal(0d, transform.GetFractionalIndex(First));
        Assert.Equal(DateTime.MinValue, transform.GetTimeFromFractionalIndex(-1));
        transform.SetTimeMap(Array.Empty<DateTime>());
        Assert.Equal(0d, transform.GetFractionalIndex(First));
        Assert.Equal(DateTime.MinValue, transform.GetTimeFromFractionalIndex(-1));

        transform.SetTimeMap(new[] { DateTime.MinValue.AddDays(1), DateTime.MaxValue });
        Assert.True(transform.GetFractionalIndex(DateTime.MinValue) < 0);
        Assert.Equal(1d, transform.GetFractionalIndex(DateTime.MaxValue));
        transform.SetTimeMap(new[] { First });
        Assert.True(transform.GetFractionalIndex(First.AddTicks(-1)) < 0);
        Assert.Equal(-1d, transform.GetFractionalIndex(First.AddDays(-1)));
        Assert.Equal(1d, transform.GetFractionalIndex(Last));
    }

    [Fact]
    public void GaplessPixels_RoundTripOnBothSidesOfFirstBar()
    {
        var transform = CreateTransform();
        double previous = double.NegativeInfinity;
        foreach (var time in new[] { Before, First, First.AddHours(6), Last, Last.AddHours(12) })
        {
            var pixel = transform.ChartToScreen(new ChartPoint(time, 50m));
            Assert.True(pixel.X > previous);
            previous = pixel.X;
            var restored = transform.ScreenToChart(pixel);
            Assert.InRange(Math.Abs((restored.Time - time).TotalMilliseconds), 0, 1);
            Assert.Equal(pixel.X, transform.GetXFromTime(restored.Time), 6);
        }
    }

    [Fact]
    public void CyclicLines_DrawAndHitThePreFirstAnchorAndItsOneBarOffset()
    {
        var transform = CreateTransform();
        var anchor = new ChartPoint(Before, 50m);
        var lines = new CyclicLinesObject(anchor, new ChartPoint(Last, 50m))
        {
            IsCustomRangeEnabled = true,
            CustomMode = CyclicLinesCustomMode.AnchorForwardDays,
            CustomRangeText = "1",
            Color = global::Avalonia.Media.Colors.Black,
            Thickness = 2
        };
        using var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        lines.Render(canvas, transform);
        canvas.Flush();

        const int tolerance = 2;
        // Six intervals plus two half slots. The anchor is 1.5 slots from the left.
        const double slot = Width / 7d;
        foreach (int offset in new[] { 0, 1 })
        {
            double x = (1.5 + offset) * slot;
            Assert.Equal(x, DrawingMath.GetScreenXFromOffsetDays(anchor, offset, transform), 6);
            Assert.True(lines.HitTest(new Point(x, Height / 2), transform, tolerance));
            int column = (int)Math.Round(x);
            Assert.True(Enumerable.Range(column - tolerance, 2 * tolerance + 1).Any(px =>
                Enumerable.Range(Height / 4, Height / 2).Any(py => bitmap.GetPixel(px, py).Alpha > 0)));
        }
        Assert.False(lines.HitTest(new Point(3.5 * slot, Height / 2), transform, tolerance));
    }

    [Fact]
    public void IndexMode_RealTimesUseSignedPositionsAndPointerStillClampsToZero()
    {
        var transform = CreateTransform();
        transform.SetMode(ChartAxisMode.Index);
        transform.SetIndexRange(-2, 4);
        Assert.Equal(transform.GetXFromIndex(-1), transform.GetXFromTime(Before));
        Assert.Equal(transform.GetXFromIndex(0), transform.GetXFromTime(First));
        Assert.Equal(transform.GetXFromIndex(1), transform.GetXFromTime(new DateTime(1)));
        Assert.Equal(First, transform.ScreenToChart(new Point(transform.GetXFromIndex(-1), Height / 2)).Time);
    }

    [Theory]
    [InlineData(ChartAxisMode.Time)]
    [InlineData(ChartAxisMode.Volume)]
    public void ContinuousAxesIgnoreTheTimeMap(ChartAxisMode mode)
    {
        var transform = new GenericCoordinateTransform(mode, Width, Height);
        void SetBounds()
        {
            if (mode == ChartAxisMode.Time) transform.SetTimeRange(First.AddDays(-1), Last);
            else transform.SetVolumeRange(0m, 100m);
        }
        SetBounds();
        var probe = mode == ChartAxisMode.Time ? Before : new DateTime(50);
        double originalX = transform.GetXFromTime(probe);
        transform.SetTimeMap(new[] { First, Last });
        SetBounds();
        Assert.Equal(originalX, transform.GetXFromTime(probe));
    }
}
