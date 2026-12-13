using System.Globalization;
using System.Text;
using SkiaSharp;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Draws headless chart images: optional header band, price panel (grid, candles, overlay lines, markers, legend), volume panel, oscillator panels, axis labels, and PNG.
/// Style decisions are injected exclusively through <see cref="ChartRenderProfile"/> (palette, series style assigner, text policy, header renderer) with zero style branching inside the renderer.
/// Every Skia drawing object lives for one call only (<c>using</c>); the cancellation token is checked between steps.
/// Shapes with straight horizontal or vertical edges (bodies, wicks, grid, borders, volume bars) are whole-pixel rectangles without anti-aliasing; lines, markers and text are anti-aliased.
/// </summary>
public static class AiChartImageRenderer
{
    /// <summary>Maximum allowed image width or height in pixels.</summary>
    public const int MaxImageDimensionPx = 4096;

    /// <summary>Maximum allowed RGBA8888 backing surface size in bytes (64 MiB).</summary>
    public const long MaxPixelBufferBytes = 67_108_864L;

    /// <summary>Maximum absolute bar-index coordinate permitted on a saved drawing control point.</summary>
    public const double MaxDrawingBarIndexAbs = 1_000_000d;

    /// <summary>Warning code emitted when a non-linear price scale is requested and rendered with linear fallback.</summary>
    public const string LogScaleFallbackWarning = "LOG_SCALE_NOT_SUPPORTED_FALLBACK_LINEAR";

    private static readonly float[] DashIntervals = [6f, 3f];
    private static readonly float[] DotIntervals = [2f, 3f];
    private static readonly int[] SingleDateIndex = [0];

    /// <summary>Renders using the fixed "AiRecognitionV1" profile.</summary>
    public static AiChartImageResult Render(AiChartImageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using ChartRenderProfile profile = ChartRenderProfile.CreateAiRecognitionV1(request.Background);
        return Render(request, profile, cancellationToken);
    }

    /// <summary>Renders using an injected immutable 4-axis <see cref="ChartRenderProfile"/>.</summary>
    public static AiChartImageResult Render(AiChartImageRequest request, ChartRenderProfile profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        profile.ThrowIfDisposed();

        IReadOnlyList<CandleData> candles = request.Candles;
        if (candles.Count == 0)
        {
            throw new ArgumentException("At least one candle.", nameof(request));
        }

        IReadOnlyList<AiChartOverlay> overlays = request.Overlays ?? Array.Empty<AiChartOverlay>();
        IReadOnlyList<AiChartOscillator> oscillators = request.Oscillators ?? Array.Empty<AiChartOscillator>();
        IReadOnlyList<AiChartMarker> markers = request.Markers ?? Array.Empty<AiChartMarker>();
        IReadOnlyList<AiChartDrawing> drawings = request.Drawings ?? Array.Empty<AiChartDrawing>();
        int headerHeightPx = profile.HeaderRenderer.HeaderHeightPx;

        ValidateRequest(request, candles.Count, overlays, oscillators, markers, drawings, headerHeightPx);

        List<string>? warnings = null;
        if (request.PriceScale != PriceScaleType.Linear)
        {
            warnings = new List<string>(1) { LogScaleFallbackWarning };
        }

        var layout = AiChartLayout.Create(request.WidthPx, request.HeightPx, request.IncludeVolume, oscillators.Count, headerHeightPx);
        AiChartPanelRect pricePanel = layout.PricePanel;
        ChartRenderPalette palette = profile.Palette;

        IReadOnlyList<AiChartStyledLine> overlayLines = profile.SeriesAssigner.AssignOverlays(overlays);
        var overlayValueSeries = new List<IReadOnlyList<decimal?>>(overlayLines.Count);
        for (int i = 0; i < overlayLines.Count; i++)
        {
            overlayValueSeries.Add(overlayLines[i].Values);
        }

        (decimal priceMin, decimal priceMax) = AiChartPriceRange.Compute(candles, overlayValueSeries, pricePanel.HeightPx);
        var priceTransform = new AiChartPlotTransform(layout.PlotLeftPx, pricePanel.TopPx, layout.PlotWidthPx, pricePanel.HeightPx, priceMin, priceMax, candles.Count);

        AiChartPanelRect? volumePanel = request.IncludeVolume ? layout.Panels[1] : null;
        (decimal volumeMin, decimal volumeMax) = AiChartPriceRange.ComputeVolume(candles);
        AiChartPlotTransform? volumeTransform = volumePanel is { } vp
            ? new AiChartPlotTransform(layout.PlotLeftPx, vp.TopPx, layout.PlotWidthPx, vp.HeightPx, volumeMin, volumeMax, candles.Count)
            : null;

        int firstOscillatorPanel = request.IncludeVolume ? 2 : 1;
        var oscillatorPanels = new List<OscillatorPanel>(oscillators.Count);
        for (int i = 0; i < oscillators.Count; i++)
        {
            AiChartPanelRect rect = layout.Panels[firstOscillatorPanel + i];
            IReadOnlyList<AiChartStyledLine> lines = profile.SeriesAssigner.AssignOscillator(oscillators[i]);
            var oscValueSeries = new List<IReadOnlyList<decimal?>>(lines.Count);
            for (int j = 0; j < lines.Count; j++)
            {
                oscValueSeries.Add(lines[j].Values);
            }

            (decimal min, decimal max) = AiChartPriceRange.ComputeOscillator(
                oscValueSeries,
                oscillators[i].FixedMin,
                oscillators[i].FixedMax,
                oscillators[i].IncludeZeroBaseline,
                oscillators[i].HistogramValues);
            var transform = new AiChartPlotTransform(layout.PlotLeftPx, rect.TopPx, layout.PlotWidthPx, rect.HeightPx, min, max, candles.Count);
            oscillatorPanels.Add(new OscillatorPanel(oscillators[i], rect, transform, lines, min, max));
        }

        int bodyWidth = BodyWidthPx(priceTransform.RawBodyWidthPx);
        List<AiChartBarPosition> bars = Positions(candles, priceTransform);
        IReadOnlyList<int> dateIndices = DateLabelIndices(layout.PlotWidthPx, bars.Count);

        using SKSurface surface = SKSurface.Create(new SKImageInfo(request.WidthPx, request.HeightPx, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("SkiaSharp could not create a drawing surface for the image.");
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(palette.Background.ToSKColor());

        cancellationToken.ThrowIfCancellationRequested();
        profile.HeaderRenderer.Draw(canvas, layout, palette, profile.TextPolicy, request.HeaderMetadata, candles);

        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };

        cancellationToken.ThrowIfCancellationRequested();
        DrawGridAndBorders(canvas, fill, palette, layout, bars, dateIndices);
        for (int i = 0; i < oscillatorPanels.Count; i++)
        {
            DrawZeroLine(canvas, palette, oscillatorPanels[i], layout);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (volumeTransform is not null && volumePanel is { } volume)
        {
            DrawVolume(canvas, fill, palette, candles, volumeTransform, volume, bars, bodyWidth);
        }

        for (int i = 0; i < overlays.Count; i++)
        {
            if (overlays[i].Cloud is { } cloud)
            {
                DrawCloud(canvas, palette, pricePanel, priceTransform, cloud, bars);
            }
        }

        DrawCandles(canvas, fill, palette, candles, bars, bodyWidth);
        cancellationToken.ThrowIfCancellationRequested();

        DrawLines(canvas, pricePanel, priceTransform, overlayLines, bars);
        IReadOnlyList<AiChartDrawingPlacement> placements = AiChartSavedDrawingRenderer.Draw(
            canvas,
            pricePanel,
            priceTransform,
            drawings,
            palette.SavedDrawing.ToSKColor(),
            cancellationToken);
        DrawMarkers(canvas, palette, pricePanel, bars, markers);
        for (int i = 0; i < oscillatorPanels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OscillatorPanel panel = oscillatorPanels[i];
            if (panel.Oscillator.HistogramValues is { } histogram)
            {
                DrawHistogram(canvas, fill, palette, panel, histogram, bars, bodyWidth);
            }

            DrawLines(canvas, panel.Rect, panel.Transform, panel.Lines, bars);
        }

        int totalLegendCount = overlayLines.Count;
        for (int i = 0; i < oscillatorPanels.Count; i++)
        {
            totalLegendCount += oscillatorPanels[i].Lines.Count;
        }

        var legend = new List<AiChartLegendEntry>(totalLegendCount);
        for (int i = 0; i < overlayLines.Count; i++)
        {
            AiChartStyledLine line = overlayLines[i];
            legend.Add(new AiChartLegendEntry(line.Label, line.ColorHex, line.LineStyle, line.WidthPx, line.Shape));
        }

        for (int i = 0; i < oscillatorPanels.Count; i++)
        {
            IReadOnlyList<AiChartStyledLine> oscLines = oscillatorPanels[i].Lines;
            for (int j = 0; j < oscLines.Count; j++)
            {
                AiChartStyledLine line = oscLines[j];
                legend.Add(new AiChartLegendEntry(line.Label, line.ColorHex, line.LineStyle, line.WidthPx, line.Shape));
            }
        }

        int legendDrawn = DrawLegend(canvas, palette, profile.TextPolicy, layout, legend);
        DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, priceTransform, volumePanel, volumeMax, oscillatorPanels, bars, dateIndices);

        using SKImage image = surface.Snapshot();
        using SKData data = image.Encode(SKEncodedImageFormat.Png, AiChartImageStyle.PngQuality);
        byte[] png = data.ToArray();

        var panels = new List<AiChartPanelInfo>(1 + (volumePanel.HasValue ? 1 : 0) + oscillatorPanels.Count)
        {
            new("price", AiChartPanelKind.Price, pricePanel.TopPx, pricePanel.BottomPx, priceMin, priceMax),
        };
        if (volumePanel is { } v)
        {
            panels.Add(new AiChartPanelInfo("volume", AiChartPanelKind.Volume, v.TopPx, v.BottomPx, volumeMin, volumeMax));
        }

        for (int i = 0; i < oscillatorPanels.Count; i++)
        {
            OscillatorPanel panel = oscillatorPanels[i];
            panels.Add(new AiChartPanelInfo(panel.Oscillator.Id, AiChartPanelKind.Oscillator, panel.Rect.TopPx, panel.Rect.BottomPx, panel.Min, panel.Max));
        }

        var axes = new AiChartAxes(
            priceMin,
            priceMax,
            layout.PlotLeftPx,
            layout.PlotRightPx,
            pricePanel.TopPx,
            pricePanel.BottomPx,
            AiChartPlotTransform.Snap(priceTransform.BarSpacingPx),
            bars[0].XPx);
        return new AiChartImageResult(png, request.WidthPx, request.HeightPx, axes, panels, bars, legend, legendDrawn, drawings.Count > 0 ? placements : null, warnings);
    }

    private sealed record OscillatorPanel(
        AiChartOscillator Oscillator,
        AiChartPanelRect Rect,
        AiChartPlotTransform Transform,
        IReadOnlyList<AiChartStyledLine> Lines,
        decimal Min,
        decimal Max);

    private static void ValidateRequest(
        AiChartImageRequest request,
        int barCount,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings,
        int headerHeightPx)
    {
        if (request.WidthPx > MaxImageDimensionPx || request.HeightPx > MaxImageDimensionPx)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"Image dimensions {request.WidthPx}x{request.HeightPx} exceed the maximum allowed {MaxImageDimensionPx}x{MaxImageDimensionPx} pixels.");
        }

        long pixelBufferBytes = (long)request.WidthPx * request.HeightPx * 4L;
        if (request.WidthPx > 0 && request.HeightPx > 0 && pixelBufferBytes > MaxPixelBufferBytes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                $"Image pixel buffer ({pixelBufferBytes} bytes) exceeds the maximum allowed {MaxPixelBufferBytes} bytes.");
        }

        AiChartSizeCheck check = AiChartLayout.CheckSize(request.WidthPx, request.HeightPx, barCount, request.IncludeVolume, oscillators.Count, headerHeightPx);
        if (!check.IsValid)
        {
            throw new ArgumentException($"The image size {request.WidthPx}x{request.HeightPx} does not hold {barCount} bars with these panels; check AiChartLayout.CheckSize first.", nameof(request));
        }

        for (int i = 0; i < overlays.Count; i++)
        {
            AiChartOverlay overlay = overlays[i];
            for (int j = 0; j < overlay.Series.Count; j++)
            {
                RequireWindowLength(overlay.Series[j], barCount, overlay.Id);
            }

            if (overlay.Cloud is { } cloud && (cloud.SpanA.Count != barCount || cloud.SpanB.Count != barCount))
            {
                throw new ArgumentException($"The cloud of '{overlay.Id}' needs {barCount} values per boundary, one per drawn bar.");
            }
        }

        for (int i = 0; i < oscillators.Count; i++)
        {
            AiChartOscillator oscillator = oscillators[i];
            for (int j = 0; j < oscillator.Series.Count; j++)
            {
                RequireWindowLength(oscillator.Series[j], barCount, oscillator.Id);
            }

            if (oscillator.HistogramValues is { } histogram && histogram.Count != barCount)
            {
                throw new ArgumentException($"The histogram of '{oscillator.Id}' has {histogram.Count} values for {barCount} drawn bars.");
            }
        }

        for (int i = 0; i < markers.Count; i++)
        {
            AiChartMarker marker = markers[i];
            if (marker.BarIndex < 0 || marker.BarIndex >= barCount)
            {
                throw new ArgumentException($"A marker names bar {marker.BarIndex}, outside the {barCount} drawn bars.", nameof(request));
            }
        }

        for (int i = 0; i < drawings.Count; i++)
        {
            AiChartDrawing drawing = drawings[i];
            int needed = drawing.Kind switch
            {
                AiChartDrawingKind.HorizontalLine or AiChartDrawingKind.VerticalLine => 1,
                AiChartDrawingKind.TrendLine or AiChartDrawingKind.Ray => 2,
                AiChartDrawingKind.ParallelChannel => 3,
                _ => throw new ArgumentException($"Unknown drawing kind {drawing.Kind}.", nameof(request)),
            };
            if (drawing.Points.Count != needed)
            {
                throw new ArgumentException($"A {drawing.Kind} needs {needed} point(s), not {drawing.Points.Count}.", nameof(request));
            }

            for (int p = 0; p < drawing.Points.Count; p++)
            {
                double barIndex = drawing.Points[p].BarIndex;
                if (!double.IsFinite(barIndex) || Math.Abs(barIndex) > MaxDrawingBarIndexAbs)
                {
                    throw new ArgumentException(
                        $"A {drawing.Kind} point has an invalid BarIndex ({barIndex}); value must be finite and within +/-{MaxDrawingBarIndexAbs}.",
                        nameof(request));
                }
            }
        }
    }

    private static void RequireWindowLength(AiChartLineSeries series, int barCount, string id)
    {
        if (series.Values.Count != barCount)
        {
            throw new ArgumentException($"The series '{series.Name}' of '{id}' has {series.Values.Count} values for {barCount} drawn bars.");
        }
    }

    /// <summary>The candle body width in whole pixels: the transformation layer's width cut down to an odd number, at least the style's minimum.</summary>
    internal static int BodyWidthPx(double rawWidth)
    {
        int width = (int)Math.Floor(rawWidth);
        if (width % 2 == 0)
        {
            width--;
        }

        return Math.Max(AiChartImageStyle.MinBodyWidthPx, width);
    }

    private static List<AiChartBarPosition> Positions(IReadOnlyList<CandleData> candles, AiChartPlotTransform transform)
    {
        var bars = new List<AiChartBarPosition>(candles.Count);
        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            bars.Add(new AiChartBarPosition(
                i,
                c.Timestamp,
                AiChartPlotTransform.Snap(transform.CenterXPx(i)),
                AiChartPlotTransform.Snap(transform.YPx(c.Open)),
                AiChartPlotTransform.Snap(transform.YPx(c.High)),
                AiChartPlotTransform.Snap(transform.YPx(c.Low)),
                AiChartPlotTransform.Snap(transform.YPx(c.Close))));
        }

        return bars;
    }

    private static void FillRect(SKCanvas canvas, SKPaint paint, int left, int top, int width, int height, SKColor color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }

        paint.Color = color;
        canvas.DrawRect(left, top, width, height, paint);
    }

    private static IReadOnlyList<decimal> GridFractions(AiChartPanelKind kind) => kind switch
    {
        AiChartPanelKind.Price => AiChartImageStyle.PriceTickFractions,
        AiChartPanelKind.Volume => AiChartImageStyle.VolumeTickFractions,
        _ => AiChartImageStyle.OscillatorTickFractions,
    };

    private static void DrawGridAndBorders(
        SKCanvas canvas,
        SKPaint fill,
        ChartRenderPalette palette,
        AiChartLayout layout,
        IReadOnlyList<AiChartBarPosition> bars,
        IReadOnlyList<int> dateIndices)
    {
        SKColor grid = palette.Grid.ToSKColor();
        SKColor border = palette.Border.ToSKColor();
        int left = layout.PlotLeftPx;
        int width = layout.PlotWidthPx;

        for (int p = 0; p < layout.Panels.Count; p++)
        {
            AiChartPanelRect panel = layout.Panels[p];
            IReadOnlyList<decimal> fractions = GridFractions(panel.Kind);
            for (int f = 0; f < fractions.Count; f++)
            {
                FillRect(canvas, fill, left, TickRow(panel, fractions[f]), width, AiChartImageStyle.GridWidthPx, grid);
            }
        }

        // Vertical grid lines at the date labels, over the whole stack of panels.
        int top = layout.Panels[0].TopPx;
        int bottom = layout.Panels[^1].BottomPx;
        for (int i = 0; i < dateIndices.Count; i++)
        {
            int index = dateIndices[i];
            FillRect(canvas, fill, AiChartPlotTransform.PixelOf(bars[index].XPx), top, AiChartImageStyle.GridWidthPx, bottom - top, grid);
        }

        for (int p = 0; p < layout.Panels.Count; p++)
        {
            AiChartPanelRect panel = layout.Panels[p];
            int b = AiChartImageStyle.BorderWidthPx;
            FillRect(canvas, fill, left, panel.TopPx, width, b, border);
            FillRect(canvas, fill, left, panel.BottomPx - b, width, b, border);
            FillRect(canvas, fill, left, panel.TopPx, b, panel.HeightPx, border);
            FillRect(canvas, fill, left + width - b, panel.TopPx, b, panel.HeightPx, border);
        }
    }

    /// <summary>The pixel row of a tick at a fraction of the panel height measured from its bottom.</summary>
    private static int TickRow(AiChartPanelRect panel, decimal fraction)
        => Math.Clamp(panel.BottomPx - (int)Math.Round(panel.HeightPx * fraction, MidpointRounding.AwayFromZero), panel.TopPx, panel.BottomPx - 1);

    /// <summary>A dashed line at zero in an oscillator panel that asks for a zero baseline, when zero is inside its range.</summary>
    private static void DrawZeroLine(SKCanvas canvas, ChartRenderPalette palette, OscillatorPanel panel, AiChartLayout layout)
    {
        if (!panel.Oscillator.IncludeZeroBaseline || panel.Min >= 0m || panel.Max <= 0m)
        {
            return;
        }

        float y = AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(panel.Transform.YPx(0m))) + AiChartImageStyle.PixelCentreOffsetPx;
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = false,
            Color = palette.ZeroLine.ToSKColor(),
            StrokeWidth = AiChartImageStyle.GridWidthPx,
        };
        using SKPathEffect? effect = DashEffect(AiChartLineStyle.Dash);
        paint.PathEffect = effect;
        try
        {
            canvas.DrawLine(layout.PlotLeftPx, y, layout.PlotRightPx, y, paint);
        }
        finally
        {
            paint.PathEffect = null;
        }
    }

    private static void DrawCandles(SKCanvas canvas, SKPaint fill, ChartRenderPalette palette, IReadOnlyList<CandleData> candles, IReadOnlyList<AiChartBarPosition> bars, int bodyWidth)
    {
        SKColor up = palette.Up.ToSKColor();
        SKColor down = palette.Down.ToSKColor();
        SKColor doji = palette.Doji.ToSKColor();
        int half = (bodyWidth - 1) / 2;

        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            AiChartBarPosition bar = bars[i];
            SKColor color = c.Close > c.Open ? up : c.Close < c.Open ? down : doji;
            int column = AiChartPlotTransform.PixelOf(bar.XPx);
            int highRow = AiChartPlotTransform.PixelOf(bar.HighYPx);
            int lowRow = AiChartPlotTransform.PixelOf(bar.LowYPx);
            int openRow = AiChartPlotTransform.PixelOf(bar.OpenYPx);
            int closeRow = AiChartPlotTransform.PixelOf(bar.CloseYPx);
            int bodyTop = Math.Min(openRow, closeRow);
            int bodyBottom = Math.Max(openRow, closeRow);

            // The wick is a 1 px column from the high row to the low row; the body is a filled rectangle that includes the open row and the close row.
            FillRect(canvas, fill, column, highRow, AiChartImageStyle.WickWidthPx, lowRow - highRow + 1, color);
            FillRect(canvas, fill, column - half, bodyTop, bodyWidth, bodyBottom - bodyTop + 1, color);
        }
    }

    private static void DrawVolume(
        SKCanvas canvas,
        SKPaint fill,
        ChartRenderPalette palette,
        IReadOnlyList<CandleData> candles,
        AiChartPlotTransform transform,
        AiChartPanelRect panel,
        IReadOnlyList<AiChartBarPosition> bars,
        int bodyWidth)
    {
        SKColor upColor = palette.VolumeUp.ToSKColor();
        SKColor downColor = palette.VolumeDown.ToSKColor();
        SKColor neutralColor = palette.VolumeNeutral.ToSKColor();
        int half = (bodyWidth - 1) / 2;
        int inner = AiChartImageStyle.BorderWidthPx;
        int floor = panel.BottomPx - inner;
        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            if (c.Volume <= 0)
            {
                continue;
            }

            SKColor color = c.Close > c.Open ? upColor : c.Close < c.Open ? downColor : neutralColor;
            int topRow = Math.Clamp(AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(c.Volume))), panel.TopPx + inner, floor - 1);
            FillRect(canvas, fill, AiChartPlotTransform.PixelOf(bars[i].XPx) - half, topRow, bodyWidth, floor - topRow, color);
        }
    }

    /// <summary>
    /// Draws lines through the centres of the bars inside a panel (clipped to it). A missing value breaks the line; a single value between two gaps is a dot.
    /// Points are at the centre of the pixel column and row of the bar and the value, as the candles are.
    /// </summary>
    private static void DrawLines(SKCanvas canvas, AiChartPanelRect panel, AiChartPlotTransform transform, IReadOnlyList<AiChartStyledLine> lines, IReadOnlyList<AiChartBarPosition> bars)
    {
        if (lines.Count == 0)
        {
            return;
        }

        canvas.Save();
        canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx, transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));

        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = true,
            StrokeJoin = SKStrokeJoin.Round,
        };
        using var dotPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };
        using var path = new SKPath();

        for (int l = 0; l < lines.Count; l++)
        {
            AiChartStyledLine line = lines[l];
            SKColor lineColor = AiChartImageStyle.Color(line.ColorHex);
            if (line.Shape == AiChartLineShape.Dots)
            {
                DrawDots(canvas, dotPaint, transform, line, lineColor, bars);
                continue;
            }

            strokePaint.Color = lineColor;
            strokePaint.StrokeWidth = line.WidthPx;
            strokePaint.StrokeCap = line.LineStyle == AiChartLineStyle.Solid ? SKStrokeCap.Round : SKStrokeCap.Butt;
            dotPaint.Color = lineColor;

            using SKPathEffect? effect = DashEffect(line.LineStyle);
            strokePaint.PathEffect = effect;
            try
            {
                path.Rewind();
                int runLength = 0;
                SKPoint single = default;
                for (int i = 0; i <= line.Values.Count; i++)
                {
                    decimal? value = i < line.Values.Count ? line.Values[i] : null;
                    if (value is null)
                    {
                        if (runLength == 1 && line.LineStyle == AiChartLineStyle.Solid)
                        {
                            canvas.DrawCircle(single, line.WidthPx / 2f, dotPaint);
                        }

                        runLength = 0;
                        continue;
                    }

                    var point = new SKPoint(
                        AiChartPlotTransform.PixelOf(bars[i].XPx) + AiChartImageStyle.PixelCentreOffsetPx,
                        AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(value.Value))) + AiChartImageStyle.PixelCentreOffsetPx);
                    if (runLength == 0)
                    {
                        path.MoveTo(point);
                        single = point;
                    }
                    else
                    {
                        path.LineTo(point);
                    }

                    runLength++;
                }

                canvas.DrawPath(path, strokePaint);
            }
            finally
            {
                strokePaint.PathEffect = null;
            }
        }

        canvas.Restore();
    }

    /// <summary>One filled circle of the style dot radius at the value of every bar that has one, in the centre of the pixel column and row of the bar and the value (inside the clip of the panel).</summary>
    private static void DrawDots(SKCanvas canvas, SKPaint dotPaint, AiChartPlotTransform transform, AiChartStyledLine line, SKColor color, IReadOnlyList<AiChartBarPosition> bars)
    {
        dotPaint.Color = color;
        for (int i = 0; i < line.Values.Count; i++)
        {
            if (line.Values[i] is not { } value)
            {
                continue;
            }

            canvas.DrawCircle(
                AiChartPlotTransform.PixelOf(bars[i].XPx) + AiChartImageStyle.PixelCentreOffsetPx,
                Row(transform, value),
                AiChartImageStyle.DotRadiusPx,
                dotPaint);
        }
    }

    /// <summary>
    /// The cloud between two boundaries: between two neighbouring bars that both have both values it is the quadrilateral of the four points, in the up colour where the first boundary is at
    /// or above the second and in the down colour where it is below (a crossing between the bars splits the quadrilateral at the crossing). Every colour is one path, so the seams between
    /// the quadrilaterals take no extra paint; the fill is the transparent colour of the style, clipped to the price panel. A bar without a value breaks the cloud.
    /// </summary>
    private static void DrawCloud(SKCanvas canvas, ChartRenderPalette palette, AiChartPanelRect panel, AiChartPlotTransform transform, AiChartCloud cloud, IReadOnlyList<AiChartBarPosition> bars)
    {
        using var bullish = new SKPath();
        using var bearish = new SKPath();
        for (int i = 0; i + 1 < bars.Count; i++)
        {
            if (cloud.SpanA[i] is not { } a0 || cloud.SpanB[i] is not { } b0 || cloud.SpanA[i + 1] is not { } a1 || cloud.SpanB[i + 1] is not { } b1)
            {
                continue;
            }

            float x0 = AiChartPlotTransform.PixelOf(bars[i].XPx) + AiChartImageStyle.PixelCentreOffsetPx;
            float x1 = AiChartPlotTransform.PixelOf(bars[i + 1].XPx) + AiChartImageStyle.PixelCentreOffsetPx;
            float ya0 = Row(transform, a0);
            float yb0 = Row(transform, b0);
            float ya1 = Row(transform, a1);
            float yb1 = Row(transform, b1);
            decimal d0 = a0 - b0;
            decimal d1 = a1 - b1;
            if ((d0 > 0m && d1 < 0m) || (d0 < 0m && d1 > 0m))
            {
                // The boundaries cross between the bars at the share t of the way (in value, so the crossing does not depend on the pixel scale).
                float t = (float)(d0 / (d0 - d1));
                float xc = x0 + ((x1 - x0) * t);
                float yc = ya0 + ((ya1 - ya0) * t);
                AddTriangle(d0 > 0m ? bullish : bearish, x0, ya0, xc, yc, x0, yb0);
                AddTriangle(d1 > 0m ? bullish : bearish, xc, yc, x1, ya1, x1, yb1);
            }
            else
            {
                AddQuad(d0 + d1 >= 0m ? bullish : bearish, x0, ya0, x1, ya1, x1, yb1, x0, yb0);
            }
        }

        canvas.Save();
        canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx, transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        paint.Color = palette.CloudBullish.ToSKColor();
        canvas.DrawPath(bullish, paint);
        paint.Color = palette.CloudBearish.ToSKColor();
        canvas.DrawPath(bearish, paint);
        canvas.Restore();
    }

    /// <summary>The centre of the pixel row that holds a value, as the lines are drawn.</summary>
    private static float Row(AiChartPlotTransform transform, decimal value)
        => AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(value))) + AiChartImageStyle.PixelCentreOffsetPx;

    private static void AddTriangle(SKPath path, float x0, float y0, float x1, float y1, float x2, float y2)
    {
        path.MoveTo(x0, y0);
        path.LineTo(x1, y1);
        path.LineTo(x2, y2);
        path.Close();
    }

    private static void AddQuad(SKPath path, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3)
    {
        path.MoveTo(x0, y0);
        path.LineTo(x1, y1);
        path.LineTo(x2, y2);
        path.LineTo(x3, y3);
        path.Close();
    }

    /// <summary>
    /// The bars of an oscillator histogram, from the zero row to the value row: the width of a candle body, half transparent, in the up colour for a value of zero or more and in the down
    /// colour below zero, inside the borders of the panel; a bar is at least one pixel tall. They are drawn behind the lines of the panel.
    /// </summary>
    private static void DrawHistogram(SKCanvas canvas, SKPaint fill, ChartRenderPalette palette, OscillatorPanel panel, IReadOnlyList<decimal?> values, IReadOnlyList<AiChartBarPosition> bars, int bodyWidth)
    {
        int half = (bodyWidth - 1) / 2;
        int inner = AiChartImageStyle.BorderWidthPx;
        int minRow = panel.Rect.TopPx + inner;
        int maxRow = panel.Rect.BottomPx - inner;
        int zeroRow = Math.Clamp(AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(panel.Transform.YPx(0m))), minRow, maxRow - 1);
        SKColor nonNegative = palette.HistogramNonNegative.ToSKColor();
        SKColor negative = palette.HistogramNegative.ToSKColor();
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value)
            {
                continue;
            }

            int valueRow = Math.Clamp(AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(panel.Transform.YPx(value))), minRow, maxRow - 1);
            int top = Math.Min(valueRow, zeroRow);
            int height = Math.Max(1, Math.Abs(valueRow - zeroRow));
            FillRect(canvas, fill, AiChartPlotTransform.PixelOf(bars[i].XPx) - half, top, bodyWidth, height, value >= 0m ? nonNegative : negative);
        }
    }

    /// <summary>
    /// Buy markers point up under the low of their bar, sell markers point down over the high; filled triangles of the style's side length in the signal colour, clipped to the price panel.
    /// </summary>
    private static void DrawMarkers(SKCanvas canvas, ChartRenderPalette palette, AiChartPanelRect panel, IReadOnlyList<AiChartBarPosition> bars, IReadOnlyList<AiChartMarker> markers)
    {
        if (markers.Count == 0)
        {
            return;
        }

        float side = AiChartImageStyle.MarkerSidePx;
        float height = side * AiChartImageStyle.MarkerHeightRatio;
        canvas.Save();
        canvas.ClipRect(new SKRect(0, panel.TopPx, canvas.DeviceClipBounds.Right, panel.BottomPx));
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = palette.Signal.ToSKColor() };
        using var path = new SKPath();
        for (int i = 0; i < markers.Count; i++)
        {
            AiChartMarker marker = markers[i];
            AiChartBarPosition bar = bars[marker.BarIndex];
            float x = AiChartPlotTransform.PixelOf(bar.XPx) + AiChartImageStyle.PixelCentreOffsetPx;
            path.Rewind();
            if (marker.IsBuy)
            {
                float apex = AiChartPlotTransform.PixelOf(bar.LowYPx) + 1 + AiChartImageStyle.MarkerGapPx;
                path.MoveTo(x, apex);
                path.LineTo(x - (side / 2f), apex + height);
                path.LineTo(x + (side / 2f), apex + height);
            }
            else
            {
                float apex = AiChartPlotTransform.PixelOf(bar.HighYPx) - AiChartImageStyle.MarkerGapPx;
                path.MoveTo(x, apex);
                path.LineTo(x - (side / 2f), apex - height);
                path.LineTo(x + (side / 2f), apex - height);
            }

            path.Close();
            canvas.DrawPath(path, paint);
        }

        canvas.Restore();
    }

    private static int DrawLegend(SKCanvas canvas, ChartRenderPalette palette, IChartTextPolicy textPolicy, AiChartLayout layout, IReadOnlyList<AiChartLegendEntry> legend)
    {
        if (legend.Count == 0)
        {
            return 0;
        }

        int count = Math.Min(legend.Count, AiChartImageStyle.MaxLegendEntries);
        AiChartPanelRect panel = layout.PricePanel;
        int pad = AiChartImageStyle.LegendPaddingPx;
        int rowHeight = AiChartImageStyle.LegendRowHeightPx;
        float labelWidth = 0;
        var labels = new string[count];
        for (int i = 0; i < count; i++)
        {
            labels[i] = textPolicy.Sanitize(legend[i].Label);
            labelWidth = Math.Max(labelWidth, textPolicy.MeasureText(labels[i], AiChartImageStyle.FontSizePx));
        }

        float boxWidth = pad + AiChartImageStyle.LegendSwatchWidthPx + pad + labelWidth + pad;
        float boxLeft = layout.PlotRightPx - boxWidth - pad;
        float boxTop = panel.TopPx + pad;
        using var boxPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false, Color = palette.LegendFill.ToSKColor() };
        canvas.DrawRect(boxLeft, boxTop, boxWidth, (count * rowHeight) + pad, boxPaint);

        using var linePaint = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true };
        using var dotPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        SKColor textColor = palette.Text.ToSKColor();

        for (int i = 0; i < count; i++)
        {
            float y = boxTop + (pad / 2f) + (i * rowHeight) + (rowHeight / 2f);
            SKColor swatchColor = AiChartImageStyle.Color(legend[i].ColorHex);
            if (legend[i].Shape == AiChartLineShape.Dots)
            {
                DrawLegendDots(canvas, dotPaint, boxLeft + pad, y, swatchColor);
            }
            else
            {
                linePaint.Color = swatchColor;
                linePaint.StrokeWidth = legend[i].LineWidthPx;
                using SKPathEffect? effect = DashEffect(legend[i].LineStyle);
                linePaint.PathEffect = effect;
                try
                {
                    canvas.DrawLine(boxLeft + pad, y, boxLeft + pad + AiChartImageStyle.LegendSwatchWidthPx, y, linePaint);
                }
                finally
                {
                    linePaint.PathEffect = null;
                }
            }

            textPolicy.DrawText(
                canvas,
                labels[i],
                boxLeft + pad + AiChartImageStyle.LegendSwatchWidthPx + pad,
                y + (AiChartImageStyle.FontSizePx * AiChartImageStyle.TextCentreRatio),
                AiChartImageStyle.FontSizePx,
                textColor);
        }

        return count;
    }

    /// <summary>The swatch of a dotted series: a row of dots of the style radius, centred in the swatch.</summary>
    private static void DrawLegendDots(SKCanvas canvas, SKPaint dotPaint, float swatchLeft, float y, SKColor color)
    {
        dotPaint.Color = color;
        float first = swatchLeft + ((AiChartImageStyle.LegendSwatchWidthPx - ((AiChartImageStyle.LegendDotCount - 1) * AiChartImageStyle.LegendDotGapPx)) / 2f);
        for (int i = 0; i < AiChartImageStyle.LegendDotCount; i++)
        {
            canvas.DrawCircle(first + (i * AiChartImageStyle.LegendDotGapPx), y, AiChartImageStyle.DotRadiusPx, dotPaint);
        }
    }

    /// <summary>The dash pattern of a line style, to be disposed by the caller; null for a solid line.</summary>
    internal static SKPathEffect? DashEffect(AiChartLineStyle style) => style switch
    {
        AiChartLineStyle.Dash => SKPathEffect.CreateDash(DashIntervals, 0),
        AiChartLineStyle.Dot => SKPathEffect.CreateDash(DotIntervals, 0),
        _ => null,
    };

    private static void DrawAxisLabels(
        SKCanvas canvas,
        ChartRenderPalette palette,
        IChartTextPolicy textPolicy,
        AiChartLayout layout,
        AiChartPlotTransform priceTransform,
        AiChartPanelRect? volumePanel,
        decimal volumeMax,
        IReadOnlyList<OscillatorPanel> oscillatorPanels,
        IReadOnlyList<AiChartBarPosition> bars,
        IReadOnlyList<int> dateIndices)
    {
        float labelX = layout.PlotRightPx + AiChartImageStyle.AxisLabelOffsetPx;
        float baseline = AiChartImageStyle.FontSizePx * AiChartImageStyle.TextCentreRatio;
        SKColor textColor = palette.Text.ToSKColor();

        for (int i = 0; i < AiChartImageStyle.PriceTickFractions.Count; i++)
        {
            decimal fraction = AiChartImageStyle.PriceTickFractions[i];
            int row = TickRow(layout.PricePanel, fraction);
            textPolicy.DrawText(
                canvas,
                FormatPrice(priceTransform.ValueAt(row + AiChartImageStyle.PixelCentreOffsetPx)),
                labelX,
                row + AiChartImageStyle.PixelCentreOffsetPx + baseline,
                AiChartImageStyle.FontSizePx,
                textColor);
        }

        if (volumePanel is { } panel)
        {
            for (int i = 0; i < AiChartImageStyle.VolumeTickFractions.Count; i++)
            {
                decimal fraction = AiChartImageStyle.VolumeTickFractions[i];
                int row = TickRow(panel, fraction);
                textPolicy.DrawText(
                    canvas,
                    FormatVolume(volumeMax * fraction),
                    labelX,
                    row + AiChartImageStyle.PixelCentreOffsetPx + baseline,
                    AiChartImageStyle.FontSizePx,
                    textColor);
            }
        }

        for (int o = 0; o < oscillatorPanels.Count; o++)
        {
            OscillatorPanel oscillator = oscillatorPanels[o];
            for (int i = 0; i < AiChartImageStyle.OscillatorTickFractions.Count; i++)
            {
                decimal fraction = AiChartImageStyle.OscillatorTickFractions[i];
                int row = TickRow(oscillator.Rect, fraction);
                textPolicy.DrawText(
                    canvas,
                    FormatPrice(oscillator.Transform.ValueAt(row + AiChartImageStyle.PixelCentreOffsetPx)),
                    labelX,
                    row + AiChartImageStyle.PixelCentreOffsetPx + baseline,
                    AiChartImageStyle.FontSizePx,
                    textColor);
            }
        }

        float dateY = layout.Panels[^1].BottomPx + AiChartImageStyle.FontSizePx + AiChartImageStyle.DateLabelOffsetPx;
        for (int i = 0; i < dateIndices.Count; i++)
        {
            int index = dateIndices[i];
            string text = bars[index].Date.ToString(AiChartImageStyle.DateFormat, CultureInfo.InvariantCulture);
            float width = textPolicy.MeasureText(text, AiChartImageStyle.FontSizePx);
            float x = Math.Clamp((float)bars[index].XPx - (width / 2f), AiChartImageStyle.DateLabelEdgePx, layout.WidthPx - width - AiChartImageStyle.DateLabelEdgePx);
            textPolicy.DrawText(canvas, text, x, dateY, AiChartImageStyle.FontSizePx, textColor);
        }
    }

    /// <summary>The bars that carry a date label: evenly spread, as many as fit with <c>DateLabelMinSpacingPx</c>, at most <c>MaxDateLabels</c>, always the first bar.</summary>
    internal static IReadOnlyList<int> DateLabelIndices(int plotWidthPx, int barCount)
    {
        int labels = Math.Clamp(plotWidthPx / AiChartImageStyle.DateLabelMinSpacingPx, 1, Math.Min(AiChartImageStyle.MaxDateLabels, barCount));
        if (labels == 1)
        {
            return SingleDateIndex;
        }

        var indices = new List<int>(labels);
        for (int k = 0; k < labels; k++)
        {
            int idx = (int)Math.Round((barCount - 1) * (double)k / (labels - 1), MidpointRounding.AwayFromZero);
            if (indices.Count == 0 || indices[^1] != idx)
            {
                indices.Add(idx);
            }
        }

        return indices;
    }

    /// <summary>A price label: two decimals from 1 upward, four below 1 (the instrument's price unit).</summary>
    internal static string FormatPrice(decimal value)
        => value.ToString(Math.Abs(value) >= AiChartImageStyle.PriceFewDecimalsFrom ? AiChartImageStyle.PriceFormatFewDecimals : AiChartImageStyle.PriceFormatManyDecimals, CultureInfo.InvariantCulture);

    /// <summary>A volume label with a K, M or B suffix from a thousand upward.</summary>
    internal static string FormatVolume(decimal value)
    {
        decimal abs = Math.Abs(value);
        for (int i = 0; i < AiChartImageStyle.VolumeUnits.Count; i++)
        {
            (decimal unit, string suffix) = AiChartImageStyle.VolumeUnits[i];
            if (abs >= unit)
            {
                return (value / unit).ToString(AiChartImageStyle.VolumeScaledFormat, CultureInfo.InvariantCulture) + suffix;
            }
        }

        return value.ToString(AiChartImageStyle.VolumePlainFormat, CultureInfo.InvariantCulture);
    }

    /// <summary>The text with every character outside printable ASCII replaced by '?' (fast-path returns the original string when already printable ASCII).</summary>
    internal static string Ascii(string text)
    {
        bool needsRewrite = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c < ' ' || c > '~')
            {
                needsRewrite = true;
                break;
            }
        }

        if (!needsRewrite)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            builder.Append(c is >= ' ' and <= '~' ? c : '?');
        }

        return builder.ToString();
    }
}
