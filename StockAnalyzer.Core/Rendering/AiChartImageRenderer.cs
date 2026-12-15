using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using SkiaSharp;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Draws headless chart images: optional header band, price panel (grid, candles/close-line/close-area/baseline-split, overlay lines, markers, legend),
/// volume panel, oscillator panels, standalone indicator panels, axis labels, and PNG.
/// Style decisions are injected exclusively through <see cref="ChartRenderProfile"/> (palette, series style assigner, text policy, header renderer)
/// with primary series rendering delegated to <see cref="IPrimarySeriesRenderer"/>.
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

    /// <summary>Warning code emitted when a compact or line/area series has more bars than plot width pixels.</summary>
    public const string OverplottedSeriesWarning = "OVERPLOTTED_SERIES";

    private static readonly float[] DashIntervals = [6f, 3f];
    private static readonly float[] DotIntervals = [2f, 3f];
    private static readonly int[] SingleDateIndex = [0];

    /// <summary>Renders using the fixed "AiRecognitionV1" profile.</summary>
    public static AiChartImageResult Render(AiChartImageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Background == AiChartBackground.Transparent)
        {
            throw new ArgumentException("Transparent background is not allowed under the AiRecognitionV1 profile.", nameof(request));
        }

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

        if (request.LayoutOptions is { } layoutOptions)
        {
            return RenderExtended(request, profile, layoutOptions, candles, overlays, oscillators, markers, drawings, cancellationToken);
        }

        if (profile.IsAiRecognitionV1 && request.Background == AiChartBackground.Transparent)
        {
            throw new ArgumentException("Transparent background is not allowed under the AiRecognitionV1 profile.", nameof(request));
        }

        return RenderLegacyStandard(request, profile, candles, overlays, oscillators, markers, drawings, cancellationToken);
    }

    /// <summary>
    /// Preserves the exact bit-for-bit legacy rendering path when <see cref="AiChartImageRequest.LayoutOptions"/> is null (R-01 regression gate).
    /// </summary>
    private static AiChartImageResult RenderLegacyStandard(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        IReadOnlyList<CandleData> candles,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings,
        CancellationToken cancellationToken)
    {
        int headerHeightPx = profile.HeaderRenderer.HeaderHeightPx;
        ValidateRequest(request, candles.Count, overlays, oscillators, markers, drawings, headerHeightPx, layoutOptions: null);

        List<string>? warnings = null;
        if (request.PriceScale != PriceScaleType.Linear)
        {
            warnings = new List<string>(1) { LogScaleFallbackWarning };
        }

        var layout = AiChartLayout.Create(request.WidthPx, request.HeightPx, request.IncludeVolume, oscillators.Count, headerHeightPx);
        AiChartPanelRect pricePanel = layout.PricePanel;
        ChartRenderPalette palette = ResolvePalette(request.Background, profile.Palette);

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
        canvas.Clear(palette.IsTransparentBackground ? SKColors.Transparent : palette.Background.ToSKColor());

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
                DrawCloud(canvas, palette, pricePanel, priceTransform, cloud, bars, useSubpixel: false);
            }
        }

        CandlestickSeriesRenderer.Instance.Draw(
            canvas,
            new PrimarySeriesRenderContext
            {
                Candles = candles,
                SeriesValues = ReadOnlySpan<decimal>.Empty,
                Bars = bars,
                Panel = pricePanel,
                Transform = priceTransform,
                Palette = palette,
                FillPaint = fill,
                BodyWidthPx = bodyWidth,
                SeriesType = AiChartPrimarySeriesType.Candlestick,
                UseSubpixelX = false,
                ResolvedBaseline = null,
                BaselineOptions = null,
            });
        cancellationToken.ThrowIfCancellationRequested();

        DrawLines(canvas, pricePanel, priceTransform, overlayLines, bars, useSubpixel: false);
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

            DrawLines(canvas, panel.Rect, panel.Transform, panel.Lines, bars, useSubpixel: false);
        }

        List<AiChartLegendEntry> legend = BuildLegendEntries(overlayLines, oscillatorPanels);
        int legendDrawn = DrawLegend(canvas, palette, profile.TextPolicy, layout, legend);
        DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, priceTransform, volumePanel, volumeMax, oscillatorPanels, bars, dateIndices, standaloneKind: null);

        byte[] png = EncodeSurfaceToPng(surface);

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

    /// <summary>
    /// Extended rendering path supporting Sparkline/compact layouts, CloseLine/CloseArea normalization and 2-path baseline splitting,
    /// transparent backgrounds, chrome toggles, and standalone indicator export (<see cref="AiChartPrimarySeriesType.None"/>).
    /// </summary>
    private static AiChartImageResult RenderExtended(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        AiChartLayoutOptions layoutOptions,
        IReadOnlyList<CandleData> candles,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings,
        CancellationToken cancellationToken)
    {
        ValidateExtendedOptions(request, profile, layoutOptions, overlays, oscillators, markers, drawings);

        int effectiveHeaderHeightPx = layoutOptions.IncludeHeader
            ? profile.HeaderRenderer.HeaderHeightPx
            : 0;

        ValidateRequest(request, candles.Count, overlays, oscillators, markers, drawings, effectiveHeaderHeightPx, layoutOptions);

        List<string>? warnings = null;
        if (request.PriceScale != PriceScaleType.Linear)
        {
            AddWarning(ref warnings, LogScaleFallbackWarning);
        }

        AiChartLayout layout = AiChartLayout.Create(
            request.WidthPx,
            request.HeightPx,
            request.IncludeVolume,
            oscillators.Count,
            effectiveHeaderHeightPx,
            layoutOptions);

        if (layout.PlotWidthPx < candles.Count)
        {
            AddWarning(ref warnings, OverplottedSeriesWarning);
        }

        ChartRenderPalette palette = ResolvePalette(request.Background, profile.Palette);
        bool isCompact = layoutOptions.IsCompact(request.WidthPx, request.HeightPx);
        bool useSubpixel = layoutOptions.UsesSubpixelX(request.WidthPx, request.HeightPx);

        if (layoutOptions.SeriesType == AiChartPrimarySeriesType.None)
        {
            return RenderIndicatorOnly(
                request,
                profile,
                layoutOptions,
                layout,
                palette,
                candles,
                overlays,
                oscillators,
                isCompact,
                useSubpixel,
                warnings,
                cancellationToken);
        }

        if (layoutOptions.SeriesType is AiChartPrimarySeriesType.CloseLine or AiChartPrimarySeriesType.CloseArea)
        {
            return RenderCloseSeriesWithBuffers(
                request,
                profile,
                layoutOptions,
                layout,
                palette,
                candles,
                overlays,
                oscillators,
                markers,
                drawings,
                isCompact,
                useSubpixel,
                warnings,
                cancellationToken);
        }

        return RenderPrimaryChart(
            request,
            profile,
            layoutOptions,
            layout,
            palette,
            candles,
            seriesValues: ReadOnlySpan<decimal>.Empty,
            normalizationBaseClose: null,
            resolvedBaseline: null,
            overlays,
            oscillators,
            markers,
            drawings,
            isCompact,
            useSubpixel,
            warnings,
            cancellationToken);
    }

    private static AiChartImageResult RenderCloseSeriesWithBuffers(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        AiChartLayoutOptions layoutOptions,
        AiChartLayout layout,
        ChartRenderPalette palette,
        IReadOnlyList<CandleData> candles,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings,
        bool isCompact,
        bool useSubpixel,
        List<string>? warnings,
        CancellationToken cancellationToken)
    {
        int count = candles.Count;
        CandleData[]? rentedCandles = null;
        decimal[]? rentedSeries = null;

        try
        {
            ReadOnlySpan<CandleData> candleSpan;
            if (candles is List<CandleData> candleList)
            {
                candleSpan = CollectionsMarshal.AsSpan(candleList);
            }
            else if (candles is CandleData[] candleArray)
            {
                candleSpan = candleArray.AsSpan();
            }
            else
            {
                rentedCandles = ArrayPool<CandleData>.Shared.Rent(count);
                for (int i = 0; i < count; i++)
                {
                    rentedCandles[i] = candles[i];
                }

                candleSpan = rentedCandles.AsSpan(0, count);
            }

            Span<decimal> seriesSpan = count <= MathBufferLimits.DecimalStackAllocThreshold
                ? stackalloc decimal[count]
                : (rentedSeries = ArrayPool<decimal>.Shared.Rent(count)).AsSpan(0, count);

            decimal baseClose;
            decimal? reportedBaseClose;
            if (layoutOptions.Normalization == ChartNormalizationMode.None)
            {
                for (int i = 0; i < count; i++)
                {
                    seriesSpan[i] = candleSpan[i].Close;
                }

                if (layoutOptions.RequestedBarCount is { } requested && count < requested)
                {
                    AddWarning(ref warnings, ChartSeriesNormalizer.InsufficientBarsPartialWarningCode);
                }

                baseClose = candleSpan[0].Close;
                reportedBaseClose = null;
            }
            else
            {
                ChartNormalizationResult normResult = ChartSeriesNormalizer.Normalize(
                    candleSpan,
                    seriesSpan,
                    layoutOptions.Normalization,
                    layoutOptions.MinBarsToRender,
                    layoutOptions.RequestedBarCount);

                if (!normResult.IsSuccess)
                {
                    string code = normResult.FailureCode ?? AiChartRenderException.InsufficientBarsCode;
                    string message = code == AiChartRenderException.InvalidBaseValueCode
                        ? "Cannot normalize close series because the initial close value is non-positive or caused arithmetic overflow."
                        : $"At least {layoutOptions.MinBarsToRender} bars are required to render this series (received {count}).";
                    throw new AiChartRenderException(code, message);
                }

                if (!string.IsNullOrEmpty(normResult.WarningCode))
                {
                    AddWarning(ref warnings, normResult.WarningCode);
                }

                baseClose = normResult.BaseClose ?? candleSpan[0].Close;
                reportedBaseClose = baseClose;
            }

            decimal? resolvedBaseline = ResolveBaseline(layoutOptions.Baseline, layoutOptions.Normalization, baseClose);

            return RenderPrimaryChart(
                request,
                profile,
                layoutOptions,
                layout,
                palette,
                candles,
                seriesSpan,
                reportedBaseClose,
                resolvedBaseline,
                overlays,
                oscillators,
                markers,
                drawings,
                isCompact,
                useSubpixel,
                warnings,
                cancellationToken);
        }
        finally
        {
            if (rentedSeries is not null)
            {
                ArrayPool<decimal>.Shared.Return(rentedSeries);
            }

            if (rentedCandles is not null)
            {
                ArrayPool<CandleData>.Shared.Return(rentedCandles);
            }
        }
    }

    private static AiChartImageResult RenderPrimaryChart(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        AiChartLayoutOptions layoutOptions,
        AiChartLayout layout,
        ChartRenderPalette palette,
        IReadOnlyList<CandleData> candles,
        ReadOnlySpan<decimal> seriesValues,
        decimal? normalizationBaseClose,
        decimal? resolvedBaseline,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings,
        bool isCompact,
        bool useSubpixel,
        List<string>? warnings,
        CancellationToken cancellationToken)
    {
        AiChartPanelRect pricePanel = layout.PricePanel;

        IReadOnlyList<AiChartStyledLine> overlayLines = profile.SeriesAssigner.AssignOverlays(overlays);
        var overlayValueSeries = new List<IReadOnlyList<decimal?>>(overlayLines.Count);
        for (int i = 0; i < overlayLines.Count; i++)
        {
            overlayValueSeries.Add(overlayLines[i].Values);
        }

        (decimal priceMin, decimal priceMax) = layoutOptions.SeriesType is AiChartPrimarySeriesType.CloseLine or AiChartPrimarySeriesType.CloseArea
            ? AiChartPriceRange.ComputeSeriesRange(
                seriesValues,
                resolvedBaseline,
                isCompact,
                layoutOptions.CompactVerticalPaddingPercent,
                pricePanel.HeightPx,
                overlaySeries: layoutOptions.Normalization == ChartNormalizationMode.None ? overlayValueSeries : null)
            : AiChartPriceRange.Compute(candles, overlayValueSeries, pricePanel.HeightPx);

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
        List<AiChartBarPosition> bars = layoutOptions.SeriesType is AiChartPrimarySeriesType.CloseLine or AiChartPrimarySeriesType.CloseArea
            ? PositionsFromSeries(candles, seriesValues, priceTransform)
            : Positions(candles, priceTransform);
        IReadOnlyList<int> dateIndices = DateLabelIndices(layout.PlotWidthPx, bars.Count);

        using SKSurface surface = SKSurface.Create(new SKImageInfo(request.WidthPx, request.HeightPx, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("SkiaSharp could not create a drawing surface for the image.");
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(palette.IsTransparentBackground ? SKColors.Transparent : palette.Background.ToSKColor());

        cancellationToken.ThrowIfCancellationRequested();
        if (layout.HeaderHeightPx > 0)
        {
            profile.HeaderRenderer.Draw(canvas, layout, palette, profile.TextPolicy, request.HeaderMetadata, candles);
        }

        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };

        cancellationToken.ThrowIfCancellationRequested();
        if (layout.IncludeGrid)
        {
            DrawGridAndBorders(canvas, fill, palette, layout, bars, dateIndices);
        }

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
                DrawCloud(canvas, palette, pricePanel, priceTransform, cloud, bars, useSubpixel);
            }
        }

        IPrimarySeriesRenderer primaryRenderer = SelectPrimaryRenderer(layoutOptions.SeriesType, resolvedBaseline);
        primaryRenderer.Draw(
            canvas,
            new PrimarySeriesRenderContext
            {
                Candles = candles,
                SeriesValues = seriesValues,
                Bars = bars,
                Panel = pricePanel,
                Transform = priceTransform,
                Palette = palette,
                FillPaint = fill,
                BodyWidthPx = bodyWidth,
                SeriesType = layoutOptions.SeriesType,
                UseSubpixelX = useSubpixel,
                ResolvedBaseline = resolvedBaseline,
                BaselineOptions = layoutOptions.Baseline,
            });
        cancellationToken.ThrowIfCancellationRequested();

        DrawLines(canvas, pricePanel, priceTransform, overlayLines, bars, useSubpixel);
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

            DrawLines(canvas, panel.Rect, panel.Transform, panel.Lines, bars, useSubpixel);
        }

        List<AiChartLegendEntry> legend = BuildLegendEntries(overlayLines, oscillatorPanels);
        int legendDrawn = layout.IncludeLegend
            ? DrawLegend(canvas, palette, profile.TextPolicy, layout, legend)
            : 0;

        if (layout.IncludePriceAxis || layout.IncludeTimeAxis)
        {
            DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, priceTransform, volumePanel, volumeMax, oscillatorPanels, bars, dateIndices, standaloneKind: null);
        }

        byte[] png = EncodeSurfaceToPng(surface);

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

        return new AiChartImageResult(
            png,
            request.WidthPx,
            request.HeightPx,
            axes,
            panels,
            bars,
            legend,
            legendDrawn,
            drawings.Count > 0 ? placements : null,
            warnings,
            normalizationBaseClose,
            resolvedBaseline);
    }

    private static AiChartImageResult RenderIndicatorOnly(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        AiChartLayoutOptions layoutOptions,
        AiChartLayout layout,
        ChartRenderPalette palette,
        IReadOnlyList<CandleData> candles,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        bool isCompact,
        bool useSubpixel,
        List<string>? warnings,
        CancellationToken cancellationToken)
    {
        AiChartPanelRect primaryPanel = layout.PrimaryPanel;
        AiChartYAxisScaleMode scaleMode = layoutOptions.YAxisScaleMode ?? AiChartYAxisScaleMode.IndicatorAuto;

        string panelId;
        IReadOnlyList<AiChartStyledLine> styledLines;
        AiChartCloud? cloud = null;
        IReadOnlyList<decimal?>? histogramValues = null;
        bool includeZeroBaseline = false;
        decimal min;
        decimal max;

        if (overlays.Count == 1)
        {
            AiChartOverlay overlay = overlays[0];
            panelId = overlay.Id;
            cloud = overlay.Cloud;
            styledLines = profile.SeriesAssigner.AssignOverlays(overlays);

            var valueSeries = new List<IReadOnlyList<decimal?>>(styledLines.Count);
            for (int i = 0; i < styledLines.Count; i++)
            {
                valueSeries.Add(styledLines[i].Values);
            }

            (min, max) = AiChartPriceRange.ComputeStandaloneIndicatorRange(
                candles,
                valueSeries,
                cloud,
                scaleMode,
                fixedMin: null,
                fixedMax: null,
                includeZeroBaseline: false,
                histogramValues: null,
                isCompact,
                layoutOptions.CompactVerticalPaddingPercent,
                primaryPanel.HeightPx);
        }
        else
        {
            AiChartOscillator oscillator = oscillators[0];
            panelId = oscillator.Id;
            histogramValues = oscillator.HistogramValues;
            includeZeroBaseline = oscillator.IncludeZeroBaseline;
            styledLines = profile.SeriesAssigner.AssignOscillator(oscillator);

            var valueSeries = new List<IReadOnlyList<decimal?>>(styledLines.Count);
            for (int i = 0; i < styledLines.Count; i++)
            {
                valueSeries.Add(styledLines[i].Values);
            }

            (min, max) = AiChartPriceRange.ComputeStandaloneIndicatorRange(
                candles,
                valueSeries,
                cloud: null,
                AiChartYAxisScaleMode.IndicatorAuto,
                oscillator.FixedMin,
                oscillator.FixedMax,
                oscillator.IncludeZeroBaseline,
                oscillator.HistogramValues,
                isCompact,
                layoutOptions.CompactVerticalPaddingPercent,
                primaryPanel.HeightPx);
        }

        var transform = new AiChartPlotTransform(layout.PlotLeftPx, primaryPanel.TopPx, layout.PlotWidthPx, primaryPanel.HeightPx, min, max, candles.Count);
        int bodyWidth = BodyWidthPx(transform.RawBodyWidthPx);
        List<AiChartBarPosition> bars = Positions(candles, transform);
        IReadOnlyList<int> dateIndices = DateLabelIndices(layout.PlotWidthPx, bars.Count);

        using SKSurface surface = SKSurface.Create(new SKImageInfo(request.WidthPx, request.HeightPx, SKColorType.Rgba8888, SKAlphaType.Premul))
            ?? throw new InvalidOperationException("SkiaSharp could not create a drawing surface for the image.");
        SKCanvas canvas = surface.Canvas;
        canvas.Clear(palette.IsTransparentBackground ? SKColors.Transparent : palette.Background.ToSKColor());

        cancellationToken.ThrowIfCancellationRequested();
        if (layout.HeaderHeightPx > 0)
        {
            profile.HeaderRenderer.Draw(canvas, layout, palette, profile.TextPolicy, request.HeaderMetadata, candles);
        }

        using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };

        cancellationToken.ThrowIfCancellationRequested();
        if (layout.IncludeGrid)
        {
            DrawGridAndBorders(canvas, fill, palette, layout, bars, dateIndices);
        }

        if (includeZeroBaseline && min < 0m && max > 0m)
        {
            DrawZeroLine(canvas, palette, transform, layout);
        }

        if (cloud is not null)
        {
            DrawCloud(canvas, palette, primaryPanel, transform, cloud, bars, useSubpixel);
        }

        NoneSeriesRenderer.Instance.Draw(
            canvas,
            new PrimarySeriesRenderContext
            {
                Candles = candles,
                SeriesValues = ReadOnlySpan<decimal>.Empty,
                Bars = bars,
                Panel = primaryPanel,
                Transform = transform,
                Palette = palette,
                FillPaint = fill,
                BodyWidthPx = bodyWidth,
                SeriesType = AiChartPrimarySeriesType.None,
                UseSubpixelX = useSubpixel,
                ResolvedBaseline = null,
                BaselineOptions = null,
            });

        if (histogramValues is not null)
        {
            DrawHistogram(canvas, fill, palette, primaryPanel, transform, histogramValues, bars, bodyWidth);
        }

        cancellationToken.ThrowIfCancellationRequested();
        DrawLines(canvas, primaryPanel, transform, styledLines, bars, useSubpixel);

        var legend = new List<AiChartLegendEntry>(styledLines.Count);
        for (int i = 0; i < styledLines.Count; i++)
        {
            AiChartStyledLine line = styledLines[i];
            legend.Add(new AiChartLegendEntry(line.Label, line.ColorHex, line.LineStyle, line.WidthPx, line.Shape));
        }

        int legendDrawn = layout.IncludeLegend
            ? DrawLegend(canvas, palette, profile.TextPolicy, layout, legend)
            : 0;

        if (layout.IncludePriceAxis || layout.IncludeTimeAxis)
        {
            AiChartPanelKind tickKind = scaleMode == AiChartYAxisScaleMode.PriceRange
                ? AiChartPanelKind.Price
                : AiChartPanelKind.Oscillator;
            DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, transform, volumePanel: null, volumeMax: 0m, Array.Empty<OscillatorPanel>(), bars, dateIndices, standaloneKind: tickKind);
        }

        byte[] png = EncodeSurfaceToPng(surface);

        var panels = new List<AiChartPanelInfo>(1)
        {
            new(panelId, primaryPanel.Kind, primaryPanel.TopPx, primaryPanel.BottomPx, min, max),
        };

        var axes = new AiChartAxes(
            min,
            max,
            layout.PlotLeftPx,
            layout.PlotRightPx,
            primaryPanel.TopPx,
            primaryPanel.BottomPx,
            AiChartPlotTransform.Snap(transform.BarSpacingPx),
            bars[0].XPx);

        return new AiChartImageResult(
            png,
            request.WidthPx,
            request.HeightPx,
            axes,
            panels,
            bars,
            legend,
            legendDrawn,
            Drawings: null,
            Warnings: warnings,
            NormalizationBaseClose: null,
            ResolvedBaseline: null);
    }

    private static IPrimarySeriesRenderer SelectPrimaryRenderer(AiChartPrimarySeriesType seriesType, decimal? resolvedBaseline)
    {
        return seriesType switch
        {
            AiChartPrimarySeriesType.None => NoneSeriesRenderer.Instance,
            AiChartPrimarySeriesType.Candlestick => CandlestickSeriesRenderer.Instance,
            AiChartPrimarySeriesType.CloseLine => resolvedBaseline.HasValue
                ? BaselineSplitSeriesRenderer.Instance
                : CloseLineSeriesRenderer.Instance,
            AiChartPrimarySeriesType.CloseArea => resolvedBaseline.HasValue
                ? BaselineSplitSeriesRenderer.Instance
                : CloseAreaSeriesRenderer.Instance,
            _ => throw new ArgumentOutOfRangeException(nameof(seriesType), seriesType, "Unknown primary series type."),
        };
    }

    private static decimal? ResolveBaseline(
        AiChartBaselineOptions? baseline,
        ChartNormalizationMode normalization,
        decimal baseClose)
    {
        if (baseline is null || baseline.Mode == AiChartBaselineMode.Off)
        {
            return null;
        }

        return baseline.Mode switch
        {
            AiChartBaselineMode.Auto => normalization switch
            {
                ChartNormalizationMode.Index100 => 100m,
                ChartNormalizationMode.PercentChange => 0m,
                _ => null,
            },
            AiChartBaselineMode.FirstClose => normalization switch
            {
                ChartNormalizationMode.Index100 => 100m,
                ChartNormalizationMode.PercentChange => 0m,
                _ => baseClose,
            },
            AiChartBaselineMode.Value => baseline.Value ?? throw new ArgumentException("Baseline value is required when baseline mode is Value."),
            _ => throw new ArgumentOutOfRangeException(nameof(baseline), baseline.Mode, "Unknown baseline mode."),
        };
    }

    private static void ValidateExtendedOptions(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        AiChartLayoutOptions options,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings)
    {
        if (!Enum.IsDefined(request.Background))
        {
            throw new ArgumentOutOfRangeException(nameof(request), request.Background, "Unknown chart background mode.");
        }

        if (!Enum.IsDefined(options.SeriesType))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.SeriesType, "Unknown primary series type.");
        }

        if (!Enum.IsDefined(options.Normalization))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Normalization, "Unknown normalization mode.");
        }

        if (options.Preset is { } preset && !Enum.IsDefined(preset))
        {
            throw new ArgumentOutOfRangeException(nameof(options), preset, "Unknown chart preset.");
        }

        if (options.YAxisScaleMode is { } yMode && !Enum.IsDefined(yMode))
        {
            throw new ArgumentOutOfRangeException(nameof(options), yMode, "Unknown Y-axis scale mode.");
        }

        int requiredMinBars = options.Normalization == ChartNormalizationMode.None ? 1 : 2;
        if (options.MinBarsToRender < requiredMinBars)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MinBarsToRender, $"Minimum bars to render must be at least {requiredMinBars}.");
        }

        if (options.RequestedBarCount is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.RequestedBarCount, "Requested bar count must be at least 1 when specified.");
        }

        if (options.CompactVerticalPaddingPercent < 0m || options.CompactVerticalPaddingPercent > 20m)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.CompactVerticalPaddingPercent, "Compact vertical padding percent must be between 0 and 20.");
        }

        if (options.MinLineBarSpacingPx <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MinLineBarSpacingPx, "Minimum line bar spacing must be positive.");
        }

        if (options.MinCompactImageWidthPx < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MinCompactImageWidthPx, "Minimum compact image width must be at least 1 pixel.");
        }

        if (options.MinCompactImageHeightPx < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.MinCompactImageHeightPx, "Minimum compact image height must be at least 1 pixel.");
        }

        if (options.CompactChartMaxPixels < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.CompactChartMaxPixels, "Compact chart pixel threshold must be non-negative.");
        }

        if (options.Minimal is { } minimal && (minimal.PaddingPx < 0 || minimal.PaddingPx > AiChartMinimalOptions.MaxPaddingPx))
        {
            throw new ArgumentOutOfRangeException(nameof(options), minimal.PaddingPx, $"Minimal padding must be between 0 and {AiChartMinimalOptions.MaxPaddingPx} pixels.");
        }

        if (profile.IsAiRecognitionV1)
        {
            if (request.Background == AiChartBackground.Transparent)
            {
                throw new ArgumentException("Transparent background is not allowed under the AiRecognitionV1 profile.", nameof(request));
            }

            if (request.WidthPx < AiChartImageStyle.MinImageWidthPx || request.HeightPx < AiChartImageStyle.MinImageHeightPx)
            {
                throw new ArgumentException($"AiRecognitionV1 requires dimensions of at least {AiChartImageStyle.MinImageWidthPx}x{AiChartImageStyle.MinImageHeightPx}.", nameof(request));
            }

            if (options.Preset is not null
                || options.Normalization != ChartNormalizationMode.None
                || options.SeriesType != AiChartPrimarySeriesType.Candlestick
                || options.Baseline is { Mode: not AiChartBaselineMode.Off }
                || options.Minimal is not null
                || options.YAxisScaleMode is not null
                || options.CompactVerticalPaddingPercent != AiChartLayoutOptions.DefaultCompactVerticalPaddingPercent
                || options.MinLineBarSpacingPx != AiChartLayoutOptions.DefaultMinLineBarSpacingPx
                || options.MinCompactImageWidthPx != AiChartLayoutOptions.DefaultMinCompactImageWidthPx
                || options.MinCompactImageHeightPx != AiChartLayoutOptions.DefaultMinCompactImageHeightPx
                || options.CompactChartMaxPixels != AiChartLayoutOptions.DefaultCompactChartMaxPixels
                || !options.IncludeHeader)
            {
                throw new ArgumentException("Extended layout options (preset, normalization, non-candlestick series, baseline, minimal chrome, yAxisScaleMode, or compact/header overrides) are not allowed under the AiRecognitionV1 profile.", nameof(request));
            }
        }

        if (options.Baseline is { } baseline)
        {
            if (!Enum.IsDefined(baseline.Mode))
            {
                throw new ArgumentOutOfRangeException(nameof(options), baseline.Mode, "Unknown baseline mode.");
            }

            if (!Enum.IsDefined(baseline.LineStyle))
            {
                throw new ArgumentOutOfRangeException(nameof(options), baseline.LineStyle, "Unknown baseline line style.");
            }

            if (baseline.Mode == AiChartBaselineMode.Value)
            {
                if (baseline.Value is not { } bv)
                {
                    throw new ArgumentException("Baseline value is required when baseline mode is Value.", nameof(request));
                }

                if (!BaselineCrossingMath.IsWithinBaselineRange(bv))
                {
                    throw new ArgumentOutOfRangeException(nameof(request), bv, $"Baseline value must be within +/-{BaselineCrossingMath.MaxAbsBaselineValue}.");
                }
            }

            ValidateOptionalHexColor(baseline.AboveColorHex, "baseline.AboveColorHex");
            ValidateOptionalHexColor(baseline.BelowColorHex, "baseline.BelowColorHex");
            ValidateOptionalHexColor(baseline.LineColorHex, "baseline.LineColorHex");
        }

        if (options.SeriesType == AiChartPrimarySeriesType.Candlestick)
        {
            if (options.Normalization != ChartNormalizationMode.None)
            {
                throw new ArgumentException("Normalization is only supported for CloseLine and CloseArea series types.", nameof(request));
            }

            if (options.Baseline is { Mode: not AiChartBaselineMode.Off })
            {
                throw new ArgumentException("Baseline splitting is only supported for CloseLine and CloseArea series types.", nameof(request));
            }
        }

        if (options.SeriesType == AiChartPrimarySeriesType.None)
        {
            if (request.IncludeVolume)
            {
                throw new ArgumentException("Volume panel cannot be included when seriesType is None.", nameof(request));
            }

            if (markers.Count > 0)
            {
                throw new ArgumentException("Markers cannot be included when seriesType is None.", nameof(request));
            }

            if (drawings.Count > 0)
            {
                throw new ArgumentException("Saved drawings cannot be included when seriesType is None.", nameof(request));
            }

            if (options.Normalization != ChartNormalizationMode.None)
            {
                throw new ArgumentException("Normalization cannot be enabled when seriesType is None.", nameof(request));
            }

            if (options.Baseline is { Mode: not AiChartBaselineMode.Off })
            {
                throw new ArgumentException("Baseline cannot be enabled when seriesType is None.", nameof(request));
            }

            if (options.Preset == AiChartPreset.Sparkline)
            {
                throw new ArgumentException("Sparkline preset cannot be combined with seriesType None.", nameof(request));
            }

            if (overlays.Count + oscillators.Count != 1)
            {
                throw new ArgumentException("Standalone indicator export (seriesType None) requires exactly one overlay or one oscillator indicator.", nameof(request));
            }

            if (oscillators.Count == 1)
            {
                if (options.YAxisScaleMode == AiChartYAxisScaleMode.PriceRange)
                {
                    throw new ArgumentException("PriceRange Y-axis scale mode is only supported for overlay indicators.", nameof(request));
                }

                AiChartOscillator osc = oscillators[0];
                if (osc.Type is { } oscType && AiChartUndrawableTypes.Contains(oscType))
                {
                    throw new AiChartRenderException(
                        AiChartRenderException.UnsupportedIndicatorCode,
                        $"Indicator type '{oscType}' is not supported for chart image rendering.");
                }

                if (!HasAnyNonNullValue(osc.Series, cloud: null, osc.HistogramValues))
                {
                    throw new AiChartRenderException(
                        AiChartRenderException.IndicatorAllNullCode,
                        $"Indicator '{osc.Id}' has no non-null values in the drawn window.");
                }
            }
            else
            {
                AiChartOverlay overlay = overlays[0];
                if (AiChartUndrawableTypes.Contains(overlay.Type))
                {
                    throw new AiChartRenderException(
                        AiChartRenderException.UnsupportedIndicatorCode,
                        $"Indicator type '{overlay.Type}' is not supported for chart image rendering.");
                }

                if (!HasAnyNonNullValue(overlay.Series, overlay.Cloud, histogramValues: null))
                {
                    throw new AiChartRenderException(
                        AiChartRenderException.IndicatorAllNullCode,
                        $"Indicator '{overlay.Id}' has no non-null values in the drawn window.");
                }
            }
        }
    }

    private static void ValidateOptionalHexColor(string? hex, string fieldName)
    {
        if (hex is not null && !HexColorParser.TryParse(hex, out _, out string? error))
        {
            throw new ArgumentException($"Invalid hex color for {fieldName}: {error}");
        }
    }

    private static bool HasAnyNonNullValue(
        IReadOnlyList<AiChartLineSeries> series,
        AiChartCloud? cloud,
        IReadOnlyList<decimal?>? histogramValues)
    {
        for (int s = 0; s < series.Count; s++)
        {
            IReadOnlyList<decimal?> values = series[s].Values;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i].HasValue)
                {
                    return true;
                }
            }
        }

        if (cloud is not null)
        {
            for (int i = 0; i < cloud.SpanA.Count; i++)
            {
                if (cloud.SpanA[i].HasValue)
                {
                    return true;
                }
            }

            for (int i = 0; i < cloud.SpanB.Count; i++)
            {
                if (cloud.SpanB[i].HasValue)
                {
                    return true;
                }
            }
        }

        if (histogramValues is not null)
        {
            for (int i = 0; i < histogramValues.Count; i++)
            {
                if (histogramValues[i].HasValue)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ChartRenderPalette ResolvePalette(AiChartBackground background, ChartRenderPalette profilePalette)
        => background == AiChartBackground.Transparent && !profilePalette.IsTransparentBackground
            ? profilePalette.WithTransparentBackground()
            : profilePalette;

    private static void AddWarning(ref List<string>? warnings, string code)
    {
        warnings ??= new List<string>(2);
        for (int i = 0; i < warnings.Count; i++)
        {
            if (string.Equals(warnings[i], code, StringComparison.Ordinal))
            {
                return;
            }
        }

        warnings.Add(code);
    }

    private static byte[] EncodeSurfaceToPng(SKSurface surface)
    {
        using SKImage image = surface.Snapshot()
            ?? throw new InvalidOperationException("SkiaSharp could not snapshot the rendered image surface.");
        using SKData data = image.Encode(SKEncodedImageFormat.Png, AiChartImageStyle.PngQuality)
            ?? throw new InvalidOperationException("SkiaSharp could not encode the rendered image as PNG.");
        return data.ToArray();
    }

    private static List<AiChartLegendEntry> BuildLegendEntries(
        IReadOnlyList<AiChartStyledLine> overlayLines,
        IReadOnlyList<OscillatorPanel> oscillatorPanels)
    {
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

        return legend;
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
        int headerHeightPx,
        AiChartLayoutOptions? layoutOptions)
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

        AiChartSizeCheck check = layoutOptions is null
            ? AiChartLayout.CheckSize(request.WidthPx, request.HeightPx, barCount, request.IncludeVolume, oscillators.Count, headerHeightPx)
            : AiChartLayout.CheckSize(request.WidthPx, request.HeightPx, barCount, request.IncludeVolume, oscillators.Count, headerHeightPx, layoutOptions);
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

    private static List<AiChartBarPosition> PositionsFromSeries(
        IReadOnlyList<CandleData> candles,
        ReadOnlySpan<decimal> seriesValues,
        AiChartPlotTransform transform)
    {
        var bars = new List<AiChartBarPosition>(candles.Count);
        for (int i = 0; i < candles.Count; i++)
        {
            double x = AiChartPlotTransform.Snap(transform.CenterXPx(i));
            double y = AiChartPlotTransform.Snap(transform.YPx(seriesValues[i]));
            bars.Add(new AiChartBarPosition(i, candles[i].Timestamp, x, y, y, y, y));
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
    {
        int maxRow = panel.BottomPx - 1;
        if (maxRow < panel.TopPx)
        {
            return panel.TopPx;
        }

        return Math.Clamp(panel.BottomPx - (int)Math.Round(panel.HeightPx * fraction, MidpointRounding.AwayFromZero), panel.TopPx, maxRow);
    }

    /// <summary>A dashed line at zero in an oscillator panel that asks for a zero baseline, when zero is inside its range.</summary>
    private static void DrawZeroLine(SKCanvas canvas, ChartRenderPalette palette, OscillatorPanel panel, AiChartLayout layout)
    {
        if (!panel.Oscillator.IncludeZeroBaseline || panel.Min >= 0m || panel.Max <= 0m)
        {
            return;
        }

        DrawZeroLine(canvas, palette, panel.Transform, layout);
    }

    private static void DrawZeroLine(SKCanvas canvas, ChartRenderPalette palette, AiChartPlotTransform transform, AiChartLayout layout)
    {
        float y = AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(0m))) + AiChartImageStyle.PixelCentreOffsetPx;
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
        int minRow = panel.TopPx + inner;
        int maxRow = floor - 1;
        if (maxRow < minRow)
        {
            return;
        }

        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            if (c.Volume <= 0)
            {
                continue;
            }

            SKColor color = c.Close > c.Open ? upColor : c.Close < c.Open ? downColor : neutralColor;
            int topRow = Math.Clamp(AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(c.Volume))), minRow, maxRow);
            FillRect(canvas, fill, AiChartPlotTransform.PixelOf(bars[i].XPx) - half, topRow, bodyWidth, floor - topRow, color);
        }
    }

    /// <summary>
    /// Draws lines through the centres of the bars inside a panel (clipped to it). A missing value breaks the line; a single value between two gaps is a dot.
    /// </summary>
    private static void DrawLines(
        SKCanvas canvas,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        IReadOnlyList<AiChartStyledLine> lines,
        IReadOnlyList<AiChartBarPosition> bars,
        bool useSubpixel)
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
                DrawDots(canvas, dotPaint, transform, line, lineColor, bars, useSubpixel);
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
                        if (runLength == 1)
                        {
                            canvas.DrawCircle(single, line.WidthPx / 2f, dotPaint);
                        }

                        runLength = 0;
                        continue;
                    }

                    var point = useSubpixel
                        ? new SKPoint(transform.SubpixelXPx(i), transform.SubpixelYPx(value.Value))
                        : new SKPoint(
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

    /// <summary>One filled circle of the style dot radius at the value of every bar that has one.</summary>
    private static void DrawDots(
        SKCanvas canvas,
        SKPaint dotPaint,
        AiChartPlotTransform transform,
        AiChartStyledLine line,
        SKColor color,
        IReadOnlyList<AiChartBarPosition> bars,
        bool useSubpixel)
    {
        dotPaint.Color = color;
        for (int i = 0; i < line.Values.Count; i++)
        {
            if (line.Values[i] is not { } value)
            {
                continue;
            }

            float x = useSubpixel
                ? transform.SubpixelXPx(i)
                : AiChartPlotTransform.PixelOf(bars[i].XPx) + AiChartImageStyle.PixelCentreOffsetPx;
            float y = useSubpixel
                ? transform.SubpixelYPx(value)
                : Row(transform, value);

            canvas.DrawCircle(x, y, AiChartImageStyle.DotRadiusPx, dotPaint);
        }
    }

    /// <summary>
    /// The cloud between two boundaries (e.g. Ichimoku Kumo).
    /// </summary>
    private static void DrawCloud(
        SKCanvas canvas,
        ChartRenderPalette palette,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        AiChartCloud cloud,
        IReadOnlyList<AiChartBarPosition> bars,
        bool useSubpixel)
    {
        using var bullish = new SKPath();
        using var bearish = new SKPath();
        for (int i = 0; i + 1 < bars.Count; i++)
        {
            if (cloud.SpanA[i] is not { } a0 || cloud.SpanB[i] is not { } b0 || cloud.SpanA[i + 1] is not { } a1 || cloud.SpanB[i + 1] is not { } b1)
            {
                continue;
            }

            float x0 = useSubpixel
                ? transform.SubpixelXPx(i)
                : AiChartPlotTransform.PixelOf(bars[i].XPx) + AiChartImageStyle.PixelCentreOffsetPx;
            float x1 = useSubpixel
                ? transform.SubpixelXPx(i + 1)
                : AiChartPlotTransform.PixelOf(bars[i + 1].XPx) + AiChartImageStyle.PixelCentreOffsetPx;
            float ya0 = useSubpixel ? transform.SubpixelYPx(a0) : Row(transform, a0);
            float yb0 = useSubpixel ? transform.SubpixelYPx(b0) : Row(transform, b0);
            float ya1 = useSubpixel ? transform.SubpixelYPx(a1) : Row(transform, a1);
            float yb1 = useSubpixel ? transform.SubpixelYPx(b1) : Row(transform, b1);
            decimal sa0 = a0;
            decimal sb0 = b0;
            decimal sa1 = a1;
            decimal sb1 = b1;
            if (Math.Abs(sa0) > BaselineCrossingMath.HalfMax
                || Math.Abs(sb0) > BaselineCrossingMath.HalfMax
                || Math.Abs(sa1) > BaselineCrossingMath.HalfMax
                || Math.Abs(sb1) > BaselineCrossingMath.HalfMax)
            {
                sa0 /= 2m;
                sb0 /= 2m;
                sa1 /= 2m;
                sb1 /= 2m;
            }

            decimal d0;
            decimal d1;
            try
            {
                checked
                {
                    d0 = sa0 - sb0;
                    d1 = sa1 - sb1;
                }
            }
            catch (OverflowException)
            {
                AddQuad(sa0 >= sb0 ? bullish : bearish, x0, ya0, x1, ya1, x1, yb1, x0, yb0);
                continue;
            }

            if (BaselineCrossingMath.TryComputeCrossingT(d0, d1, 0m, out decimal tDec))
            {
                float t = (float)tDec;
                float xc = x0 + ((x1 - x0) * t);
                float yc = ya0 + ((ya1 - ya0) * t);
                AddTriangle(d0 > 0m ? bullish : bearish, x0, ya0, xc, yc, x0, yb0);
                AddTriangle(d1 > 0m ? bullish : bearish, xc, yc, x1, ya1, x1, yb1);
            }
            else
            {
                decimal sumD0 = d0;
                decimal sumD1 = d1;
                if (Math.Abs(sumD0) > BaselineCrossingMath.HalfMax || Math.Abs(sumD1) > BaselineCrossingMath.HalfMax)
                {
                    sumD0 /= 2m;
                    sumD1 /= 2m;
                }

                AddQuad(sumD0 + sumD1 >= 0m ? bullish : bearish, x0, ya0, x1, ya1, x1, yb1, x0, yb0);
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
    /// The bars of an oscillator histogram, from the zero row to the value row.
    /// </summary>
    private static void DrawHistogram(SKCanvas canvas, SKPaint fill, ChartRenderPalette palette, OscillatorPanel panel, IReadOnlyList<decimal?> values, IReadOnlyList<AiChartBarPosition> bars, int bodyWidth)
        => DrawHistogram(canvas, fill, palette, panel.Rect, panel.Transform, values, bars, bodyWidth);

    private static void DrawHistogram(
        SKCanvas canvas,
        SKPaint fill,
        ChartRenderPalette palette,
        AiChartPanelRect rect,
        AiChartPlotTransform transform,
        IReadOnlyList<decimal?> values,
        IReadOnlyList<AiChartBarPosition> bars,
        int bodyWidth)
    {
        int half = (bodyWidth - 1) / 2;
        int inner = AiChartImageStyle.BorderWidthPx;
        int minRow = rect.TopPx + inner;
        int maxRow = rect.BottomPx - inner - 1;
        if (maxRow < minRow)
        {
            return;
        }

        int zeroRow = Math.Clamp(AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(0m))), minRow, maxRow);
        SKColor nonNegative = palette.HistogramNonNegative.ToSKColor();
        SKColor negative = palette.HistogramNegative.ToSKColor();
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] is not { } value)
            {
                continue;
            }

            int valueRow = Math.Clamp(AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(value))), minRow, maxRow);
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
        AiChartPanelRect panel = layout.PrimaryPanel;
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
        AiChartPlotTransform primaryTransform,
        AiChartPanelRect? volumePanel,
        decimal volumeMax,
        IReadOnlyList<OscillatorPanel> oscillatorPanels,
        IReadOnlyList<AiChartBarPosition> bars,
        IReadOnlyList<int> dateIndices,
        AiChartPanelKind? standaloneKind)
    {
        float labelX = layout.PlotRightPx + AiChartImageStyle.AxisLabelOffsetPx;
        float baseline = AiChartImageStyle.FontSizePx * AiChartImageStyle.TextCentreRatio;
        SKColor textColor = palette.Text.ToSKColor();

        if (layout.IncludePriceAxis)
        {
            if (standaloneKind is { } kind)
            {
                IReadOnlyList<decimal> fractions = GridFractions(kind);
                for (int i = 0; i < fractions.Count; i++)
                {
                    int row = TickRow(layout.PrimaryPanel, fractions[i]);
                    textPolicy.DrawText(
                        canvas,
                        FormatPrice(primaryTransform.ValueAt(row + AiChartImageStyle.PixelCentreOffsetPx)),
                        labelX,
                        row + AiChartImageStyle.PixelCentreOffsetPx + baseline,
                        AiChartImageStyle.FontSizePx,
                        textColor);
                }
            }
            else
            {
                for (int i = 0; i < AiChartImageStyle.PriceTickFractions.Count; i++)
                {
                    decimal fraction = AiChartImageStyle.PriceTickFractions[i];
                    int row = TickRow(layout.PricePanel, fraction);
                    textPolicy.DrawText(
                        canvas,
                        FormatPrice(primaryTransform.ValueAt(row + AiChartImageStyle.PixelCentreOffsetPx)),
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
            }
        }

        if (layout.IncludeTimeAxis)
        {
            float dateY = layout.Panels[^1].BottomPx + AiChartImageStyle.FontSizePx + AiChartImageStyle.DateLabelOffsetPx;
            for (int i = 0; i < dateIndices.Count; i++)
            {
                int index = dateIndices[i];
                string text = bars[index].Date.ToString(AiChartImageStyle.DateFormat, CultureInfo.InvariantCulture);
                float width = textPolicy.MeasureText(text, AiChartImageStyle.FontSizePx);
                float minX = AiChartImageStyle.DateLabelEdgePx;
                float maxX = layout.WidthPx - width - AiChartImageStyle.DateLabelEdgePx;
                float x = maxX < minX
                    ? minX
                    : Math.Clamp((float)bars[index].XPx - (width / 2f), minX, maxX);
                textPolicy.DrawText(canvas, text, x, dateY, AiChartImageStyle.FontSizePx, textColor);
            }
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
