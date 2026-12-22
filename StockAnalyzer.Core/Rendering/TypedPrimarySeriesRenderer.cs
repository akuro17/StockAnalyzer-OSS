using SkiaSharp;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Utils;

namespace StockAnalyzer.Core.Rendering;

internal sealed class TypedPrimarySeriesRenderer : IPrimarySeriesRenderer
{
    public static TypedPrimarySeriesRenderer Instance { get; } = new();
    private static readonly CoordinateTransform Coordinates = new();

    // Use the existing coordinate transformation for XY volume as a horizontal continuous domain.
    public static double ProjectVolume(decimal volume, ChartTypeSeries series, AiChartPlotTransform transform)
    {
        var bounds = series.XYBounds!;
        return transform.PlotLeftPx + Coordinates.GetY(volume, bounds.MaxVolume, bounds.MinVolume, transform.PlotWidthPx, isInverted: true);
    }

    public static double ProjectIndex(int index, ChartTypeSeries series, AiChartPlotTransform transform)
    {
        if (series.Columns is not { Length: > 0 } columns)
            return transform.CenterXPx(index);
        int count = columns[^1] - columns[0] + 1;
        return transform.PlotLeftPx + Coordinates.GetX(columns[index] - columns[0], count, transform.PlotWidthPx);
    }

    public void Draw(SKCanvas canvas, PrimarySeriesRenderContext context)
    {
        ChartTypeSeries series = context.TypedSeries!;
        ChartType type = series.Metadata.EffectiveParameters.ChartType;
        if (type == ChartType.Invisible) return;

        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        KagiPrimaryAppearance? kagiAppearance = series.Metadata.EffectiveParameters.KagiAppearance;
        DotPrimaryAppearance? dot = series.Metadata.EffectiveParameters.DotAppearance;
        if (type == ChartType.Dot && dot is null)
            throw new ArgumentException("Typed Dot requires effective GUI marker settings.");
        using var dotPath = dot?.Shape == DotShapeType.Diamond ? new SKPath() : null;
        float dotRadius = dot is null ? 0f : DotPrimaryGeometry.CalculateRadius(dot.BaseRadius, (float)context.Transform.BarSpacingPx);
        float diamondRadius = DotPrimaryGeometry.CalculateDiamondRadius(dotRadius);
        decimal? previousDotClose = series.PrecedingDotClose;
        canvas.Save();
        try
        {
            float pnfClipExtension = type == ChartType.PointAndFigure
                ? PointAndFigurePrimaryGeometry.ClipExtension(context.Transform.SubpixelYPx(context.Candles[0].Low),
                    context.Transform.SubpixelYPx(context.Candles[0].Low + series.Metadata.EffectiveSize!.Value)) : 0f;
            canvas.ClipRect(new SKRect(context.Transform.PlotLeftPx, context.Panel.TopPx - pnfClipExtension,
                context.Transform.PlotLeftPx + context.Transform.PlotWidthPx, context.Panel.BottomPx + pnfClipExtension));
            switch (type)
            {
                case ChartType.ReverseWatch:
                    DrawReverseWatch(canvas, context, paint, series);
                    return;
                case ChartType.RelativePerformance:
                    DrawComparison(canvas, context, paint, series);
                    return;
            }

            AiChartBarPosition? previous = null;
            bool previousYang = false;
            SKColor previousColor = default;
            for (int i = 0; i < context.Candles.Count; i++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                CandleData c = context.Candles[i];
                AiChartBarPosition bar = context.Bars[i];
                float x = (float)bar.XPx;
                float open = (float)bar.OpenYPx;
                float close = (float)bar.CloseYPx;
                float half = context.BodyWidthPx / 2f;
                bool up = c.Close >= c.Open;
                paint.Color = (up ? context.Palette.Up : context.Palette.Down).ToSKColor();
                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 1f;

                switch (type)
                {
                    case ChartType.Dot:
                        paint.Style = SKPaintStyle.Fill;
                        paint.Color = (DotPrimaryGeometry.Direction(c.Close, previousDotClose) switch
                        {
                            > 0 => dot!.Up,
                            < 0 => dot!.Down,
                            _ => dot!.Neutral,
                        }).ToSKColor();
                        previousDotClose = c.Close;
                        DotPrimaryGeometry.Draw(new DotTarget(canvas, paint, dotPath), dot!.Shape, x, close,
                            dotRadius, dotRadius * 2f, diamondRadius);
                        break;
                    case ChartType.OHLCBar:
                        canvas.DrawLine(x, (float)bar.HighYPx, x, (float)bar.LowYPx, paint);
                        canvas.DrawLine(x - half, open, x, open, paint);
                        canvas.DrawLine(x, close, x + half, close, paint);
                        break;
                    case ChartType.Renko:
                    case ChartType.ThreeLineBreak:
                        paint.Style = SKPaintStyle.Fill;
                        float top = Math.Min(open, close);
                        canvas.DrawRect(x - half, top, context.BodyWidthPx, Math.Max(1f, Math.Abs(open - close)), paint);
                        break;
                    case ChartType.Kagi:
                    {
                        bool yang = series.Yang![i];
                        if (kagiAppearance is null)
                            throw new ArgumentException("Typed Kagi requires effective GUI stroke settings.");
                        var color = (up ? kagiAppearance.BullishColor : kagiAppearance.BearishColor).ToSKColor();
                        if (previous is { } last && last.XPx != bar.XPx)
                        {
                            paint.Color = previousColor;
                            paint.StrokeWidth = kagiAppearance.Width(previousYang);
                            canvas.DrawLine((float)last.XPx, (float)last.CloseYPx, x, (float)last.CloseYPx, paint);
                        }
                        paint.Color = color;
                        paint.StrokeWidth = kagiAppearance.Width(yang);
                        if (open != close)
                            canvas.DrawLine(x, open, x, close, paint);
                        previous = bar;
                        previousColor = color;
                        previousYang = yang;
                        break;
                    }
                    case ChartType.PointAndFigure:
                    {
                        var appearance = series.Metadata.EffectiveParameters.PnfAppearance
                            ?? throw new ArgumentException("Typed P&F requires effective GUI colors.");
                        var target = new PnfTarget(canvas, paint, context.Transform);
                        PointAndFigurePrimaryGeometry.DrawColumn(target, c.Open, c.High, c.Low, c.Close,
                            series.Metadata.EffectiveSize!.Value, (float)context.Transform.CenterXPx(i),
                            (float)context.Transform.BarSpacingPx, appearance.BullishColor, appearance.BearishColor,
                            context.CancellationToken, Services.Analysis.ChartSeriesCalculationService.MaxGeneratedElements);
                        break;
                    }
                }
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private readonly struct DotTarget(SKCanvas canvas, SKPaint paint, SKPath? diamondPath) : IDotPrimaryGeometryTarget
    {
        public void Circle(float x, float y, float radius) => canvas.DrawCircle(x, y, radius, paint);
        public void Rectangle(float left, float top, float width, float height) => canvas.DrawRect(left, top, width, height, paint);
        public void Diamond(float x, float y, float top, float right, float bottom, float left)
        {
            SKPath path = diamondPath!;
            path.Rewind();
            path.MoveTo(x, top);
            path.LineTo(right, y);
            path.LineTo(x, bottom);
            path.LineTo(left, y);
            path.Close();
            canvas.DrawPath(path, paint);
        }
    }

    private readonly struct PnfTarget(SKCanvas canvas, SKPaint paint, AiChartPlotTransform transform) : IPointAndFigureDrawingTarget
    {
        public float ProjectY(decimal price) => transform.SubpixelYPx(price);
        private void ApplyStroke(PointAndFigurePrimaryStroke stroke)
        {
            paint.Color = stroke.Color.ToSKColor();
            paint.Style = stroke.OutlineOnly ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
            paint.IsAntialias = stroke.IsAntialias;
            paint.StrokeWidth = stroke.Width;
            paint.StrokeCap = stroke.SquareCap ? SKStrokeCap.Square : SKStrokeCap.Butt;
        }
        public void Segment(float x1, float y1, float x2, float y2, PointAndFigurePrimaryStroke stroke)
        {
            ApplyStroke(stroke);
            canvas.DrawLine(x1, y1, x2, y2, paint);
        }
        public void Oval(float x, float y, float radiusX, float radiusY, PointAndFigurePrimaryStroke stroke)
        {
            ApplyStroke(stroke);
            canvas.DrawOval(x, y, radiusX, radiusY, paint);
        }
    }

    private static void DrawReverseWatch(SKCanvas canvas, PrimarySeriesRenderContext context, SKPaint paint, ChartTypeSeries series)
    {
        paint.Color = context.Palette.Signal.ToSKColor();
        AiChartBarPosition? last = null;
        foreach (var next in context.Bars)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (last is { } prev)
                canvas.DrawLine((float)prev.XPx, (float)prev.CloseYPx, (float)next.XPx, (float)next.CloseYPx, paint);
            last = next;
        }
    }

    private static void DrawComparison(SKCanvas canvas, PrimarySeriesRenderContext context, SKPaint paint, ChartTypeSeries series)
    {
        foreach (var pair in series.Comparison!.Series)
        {
            paint.Color = context.Palette.Signal.ToSKColor();
            SKPoint? previous = null;
            for (int i = 0; i < pair.Value.Values.Length; i++)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (pair.Value.Values[i] is not { } value)
                {
                    previous = null;
                    continue;
                }
                var point = new SKPoint(context.Transform.SubpixelXPx(i), context.Transform.SubpixelYPx(value));
                if (previous is { } last) canvas.DrawLine(last, point, paint);
                previous = point;
            }
        }
    }
}

/// <summary>Primitive barrier: adapters own transforms, Skia handles and their lifetimes, not P&F geometry.</summary>
public interface IPointAndFigureDrawingTarget
{
    float ProjectY(decimal price);
    void Segment(float x1, float y1, float x2, float y2, PointAndFigurePrimaryStroke stroke);
    void Oval(float x, float y, float radiusX, float radiusY, PointAndFigurePrimaryStroke stroke);
}

/// <summary>The complete platform-neutral paint recipe for a P&amp;F primary primitive.</summary>
public readonly record struct PointAndFigurePrimaryStroke
{
    internal PointAndFigurePrimaryStroke(IndicatorColor color, float width, bool squareCap) =>
        (Color, Width, SquareCap) = (color, width, squareCap);

    public IndicatorColor Color { get; }
    public float Width { get; }
    public bool SquareCap { get; }
    public bool OutlineOnly => true;
    public bool IsAntialias => true;
}

/// <summary>Existing GUI P&F primary-column rules, shared without a second financial or geometry algorithm.</summary>
public static class PointAndFigurePrimaryGeometry
{
    private const float DenseColumnWidth = 2f;
    private const float MinimumRadius = 0.5f;
    private const float MinimumStroke = 1f;
    private const float MaximumStroke = 5f;
    private const float StrokeDivisor = 10f;
    private const float OvalExpansionDivisor = 4f;

    public static float ClipExtension(float firstY, float secondY)
    {
        float height = Math.Abs(firstY - secondY);
        return height <= 0.1f ? 1f : height;
    }

    public static void DrawColumn<TTarget>(TTarget target, decimal open, decimal high, decimal low, decimal close,
        decimal boxSize, float centerX, float columnWidth, IndicatorColor bullish, IndicatorColor bearish,
        CancellationToken cancellationToken = default, int? maximumRows = null) where TTarget : struct, IPointAndFigureDrawingTarget
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool up = close >= open;
        IndicatorColor color = up ? bullish : bearish;
        float yTopMost = target.ProjectY(high + boxSize);
        float yBottomMost = target.ProjectY(low);
        bool dense = columnWidth <= DenseColumnWidth;
        decimal snapLow = 0m;
        int boxCount = 0;
        if (!dense || maximumRows.HasValue)
        {
            snapLow = Math.Round(low / boxSize) * boxSize;
            decimal snapHigh = Math.Round(high / boxSize) * boxSize;
            decimal lastRow = Math.Round((snapHigh - snapLow) / boxSize);
            if (maximumRows is { } maximum)
            {
                decimal rows = Math.Max(1m, lastRow + 1m);
                if (rows > maximum)
                    throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Point and Figure geometry exceeds its permitted output size.");
                boxCount = (int)rows;
            }
            else
            {
                // Preserve the original GUI's cast-then-add and unchecked int overflow before the floor.
                boxCount = Math.Max(1, unchecked((int)lastRow + 1));
            }
        }
        if (dense)
        {
            target.Segment(centerX, yTopMost, centerX, yBottomMost, new(color, Math.Max(MinimumStroke, columnWidth), up));
            return;
        }
        for (int j = 0; j < boxCount; j++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            decimal price = snapLow + j * boxSize;
            float centerY = target.ProjectY(price + boxSize / 2m);
            float boxHeight = Math.Abs(target.ProjectY(price + boxSize) - target.ProjectY(price));
            float radiusY = Math.Max(MinimumRadius, boxHeight / 2f);
            float radiusX = Math.Max(MinimumRadius, columnWidth / 2f);
            float strokeWidth = Math.Clamp(Math.Min(boxHeight, columnWidth) / StrokeDivisor, MinimumStroke, MaximumStroke);
            var stroke = new PointAndFigurePrimaryStroke(color, strokeWidth, up);
            if (up)
            {
                target.Segment(centerX - radiusX, centerY - radiusY, centerX + radiusX, centerY + radiusY, stroke);
                target.Segment(centerX + radiusX, centerY - radiusY, centerX - radiusX, centerY + radiusY, stroke);
            }
            else target.Oval(centerX, centerY, radiusX + strokeWidth / OvalExpansionDivisor,
                radiusY + strokeWidth / OvalExpansionDivisor, stroke);
        }
    }
}

/// <summary>Painted Dot primitives with already projected coordinates, independent of drawing technology.</summary>
public interface IDotPrimaryGeometryTarget
{
    void Circle(float x, float y, float radius);
    void Rectangle(float left, float top, float width, float height);
    void Diamond(float x, float y, float top, float right, float bottom, float left);
}

/// <summary>The shared main-chart Dot direction, spacing and marker geometry.</summary>
public static class DotPrimaryGeometry
{
    // 10 percent gap between adjacent markers; diamond has the same area as a circle of radius r.
    public const float SpacingMarginFactor = 0.45f;
    public const float MinimumEffectiveRadius = (float)StockAnalyzer.Core.Models.Settings.ChartSettingsConstants.MinDotBaseRadius;
    public const float DiamondScaleFactor = 1.2533f;

    public static float CalculateRadius(float baseRadius, float barSpacing)
        => Math.Max(MinimumEffectiveRadius, Math.Min(baseRadius, barSpacing * SpacingMarginFactor));

    public static float CalculateDiamondRadius(float effectiveRadius) => effectiveRadius * DiamondScaleFactor;

    public static int Direction(decimal current, decimal? previous)
        => previous.HasValue ? decimal.Compare(current, previous.Value) : 0;

    public static void Draw<T>(T target, DotShapeType shape, float x, float y, float radius, float diameter, float diamondRadius)
        where T : struct, IDotPrimaryGeometryTarget
    {
        switch (shape)
        {
            case DotShapeType.Square:
                target.Rectangle(x - radius, y - radius, diameter, diameter);
                break;
            case DotShapeType.Diamond:
                target.Diamond(x, y, y - diamondRadius, x + diamondRadius, y + diamondRadius, x - diamondRadius);
                break;
            default:
                target.Circle(x, y, radius);
                break;
        }
    }
}
