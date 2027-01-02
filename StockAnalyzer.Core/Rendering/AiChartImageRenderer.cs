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
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;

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
    internal static IReadOnlyList<AiChartDrawingPlacement> DrawGroupedSaved(SKCanvas canvas,AiChartPanelRect panel,AiChartPlotTransform transform,
        IReadOnlyList<AiChartDrawing> drawings,SKColor color,CancellationToken token,IReadOnlyList<Models.CandleData>? candles=null,PriceScaleType priceScale=PriceScaleType.Linear)
    {
        if(!drawings.Any(d=>d.GroupWorld is not null)) return AiChartSavedDrawingRenderer.Draw(canvas,panel,transform,drawings,color,token,candles,priceScale);
        var result=new List<AiChartDrawingPlacement>(drawings.Count);
        var rect=new SKRect(transform.PlotLeftPx,panel.TopPx,transform.PlotLeftPx+transform.PlotWidthPx,panel.BottomPx);
        for(int i=0;i<drawings.Count;i++)
        {
            var item=drawings[i];using var restore=new SKAutoCanvasRestore(canvas);
            canvas.ClipRect(rect);
            if(item.Declaration is {} declaration)
                result.Add(DrawingDeclarationRenderer.Draw(i,canvas,declaration,item.Points,transform,rect,candles,priceScale,token,item.UserPaint,item.GroupWorld));
            else
            {
                result.Add(item.GroupWorld is not null ? AiChartSavedDrawingRenderer.DrawGroup(i,canvas,transform,rect,item,color,token,priceScale)
                    : AiChartSavedDrawingRenderer.Draw(canvas,panel,transform,new[]{item},color,token,candles,priceScale)[0] with {Index=i});
            }
        }
        return result;
    }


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

    /// <summary>Applies pixel margins to an already resolved natural-log range, without converting to decimal prices or choosing a fallback.</summary>
    /// <remarks>The caller owns the source bounds and may supply its existing substitute span for a collapsed range.</remarks>
    public static (double Min, double Max) ApplyLogSpacePadding(
        double logMin, double logMax, double logSpan, decimal plotHeightPx, decimal paddingTopPx, decimal paddingBottomPx)
    {
        double logPerPixel = logSpan / (double)Math.Max(1m, plotHeightPx);
        return (logMin - (double)paddingBottomPx * logPerPixel, logMax + (double)paddingTopPx * logPerPixel);
    }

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
        => RenderCore(request, profile, presentation: null, cancellationToken);

    /// <summary>Connects isolated explicit raw-price time-chart presentation without changing any public request contract.</summary>
    internal static AiChartImageResult RenderPresentation(
        AiChartImageRequest request, ChartRenderProfile profile, ChartPresentationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        if (options.PriceScale is null)
        {
            if (request.TypedSeries?.Metadata.EffectiveParameters.ChartType == ChartType.Area && options.Baseline is not null)
                throw new NotSupportedException("An explicit Area presentation baseline requires an explicit price scale in this isolated path.");
            return Render(request, profile, cancellationToken);
        }

        if (profile.IsAiRecognitionV1)
            throw new ArgumentException("Explicit chart presentation requires the UserSettings profile.", nameof(profile));
        if (request.TypedSeries?.Metadata.EffectiveParameters is not
            { ChartType: ChartType.Candlestick or ChartType.HeikinAshi or ChartType.Line or ChartType.Area or ChartType.Dot or ChartType.OHLCBar or ChartType.Invisible } chart)
            throw new NotSupportedException("This isolated presentation path does not connect the selected typed chart.");
        ChartPresentationContract presentation = ChartPresentationContract.Resolve(chart, options);
        bool supportedBaseline = chart.ChartType == ChartType.Area
            ? options.Baseline is null or { Mode: AiChartBaselineMode.Off or AiChartBaselineMode.Value }
            : options.Baseline is null;
        if (presentation.ExplicitPriceScale is not (PriceScaleType.Linear or PriceScaleType.Log or PriceScaleType.Inverted)
            || (chart.ChartType == ChartType.HeikinAshi && presentation.ExplicitPriceScale == PriceScaleType.Inverted)
            || options.Normalization != ChartNormalizationMode.None
            || !supportedBaseline || options.Minimal is not null
            || request.PriceScale != PriceScaleType.Linear
            || request.LayoutOptions is { Normalization: not ChartNormalizationMode.None }
            || request.LayoutOptions?.Baseline is { Mode: not AiChartBaselineMode.Off }
            || request.Overlays is { Count: > 0 } || request.Markers is { Count: > 0 } || request.Drawings is { Count: > 0 })
            throw new NotSupportedException("This isolated presentation path connects raw Candlestick, HeikinAshi (Linear or Log), Line, Area, Dot, OHLCBar and Invisible price axes, with Off or Value baseline on Area; other combinations are not connected.");

        return RenderCore(request, profile, presentation, cancellationToken);
    }

    /// <summary>Limited positive-base raw Percent, using the first displayed typed Line date and close, without a public option.</summary>
    internal static (AiChartImageResult Image, ChartPresentationReference Reference) RenderRawPercentLine(
        AiChartImageRequest request, ChartRenderProfile profile, ChartPresentationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(options);
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal)
            || request.TypedSeries is not { Metadata.EffectiveParameters.ChartType: ChartType.Line } typed
            || options.PriceScale != PriceScaleType.Percent || options.Baseline is not null || options.Minimal is not null
            || request.PriceScale != PriceScaleType.Linear || request.IncludeVolume
            || request.LayoutOptions is { Normalization: not ChartNormalizationMode.None }
            || request.LayoutOptions?.Baseline is { Mode: not AiChartBaselineMode.Off }
            || request.Overlays is { Count: > 0 } || request.Oscillators is { Count: > 0 } || request.VolumeLines is { Count: > 0 }
            || request.Markers is { Count: > 0 } || request.Drawings is { Count: > 0 })
            throw new NotSupportedException("The raw Percent binding supports only the isolated main UserSettings typed Line.");
        ChartPresentationContract presentation = ChartPresentationContract.Resolve(typed.Metadata.EffectiveParameters, options);
        if (typed.Candles.Count == 0)
            throw new NotSupportedException("This raw Percent path requires a displayed Line close.");
        presentation = presentation.WithPositiveRawPercentReference(typed.Candles[0]);
        return (RenderCore(request, profile, presentation, cancellationToken), presentation.RawPercentReference!.Value);
    }

    // Both the rendering inputs and the saved-style inputs are snapshots supplied by the caller.
    // No public request, result, IO or profile defaults are changed by this internal connection.
    internal static (AiChartImageResult Image, SavedObjectRenderResult Objects) RenderWithSavedStyles(
        AiChartImageRequest request, ChartRenderProfile profile, DrawingDocumentKey chartOwner,
        SavedObjectRenderRequest savedObjects, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(savedObjects);
        ArgumentNullException.ThrowIfNull(savedObjects.BarTimes);
        ArgumentNullException.ThrowIfNull(savedObjects.VisiblePanels);
        cancellationToken.ThrowIfCancellationRequested();

        AiChartLayoutOptions layout = request.LayoutOptions ?? new();
        if (!string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal)
            || request.TypedSeries is not { Metadata: { AxisKind: ChartRenderAxisKind.Time, EffectiveParameters.ChartType: ChartType.Line } } typed
            || request.PriceScale != PriceScaleType.Linear || layout.Normalization != ChartNormalizationMode.None
            || layout.Preset is not null || layout.IsCompact(request.WidthPx, request.HeightPx)
            || request.IncludeVolume || request.Overlays is { Count: > 0 } || request.Oscillators is { Count: > 0 }
            || request.Drawings is { Count: > 0 } || request.Markers is { Count: > 0 }
            || savedObjects.AxisKind != ChartRenderAxisKind.Time
            || !string.Equals(savedObjects.ContextName, DrawingContextNames.Standard, StringComparison.Ordinal)
            || savedObjects.VisiblePanels.Count != 1 || !savedObjects.VisiblePanels.Contains(PanelKey.Main))
        {
            throw new ArgumentException("SavedStyles image binding requires the standard UserSettings typed Line with a raw Linear Main panel.", nameof(request));
        }

        if (savedObjects.Owner != chartOwner || savedObjects.Document.Key != chartOwner)
            throw new ArgumentException("The saved drawing document does not belong to the chart owner.", nameof(savedObjects));

        int first = savedObjects.FirstDrawnBar;
        IReadOnlyList<DateTime> times = savedObjects.BarTimes;
        if (times.Count != typed.Metadata.SourceBarCount || first != typed.Metadata.VisibleStart || first < 0
            || first > times.Count || typed.Candles.Count > times.Count - first
            || typed.Metadata.VisibleCount != typed.Candles.Count || typed.Metadata.Sources.Count != typed.Candles.Count)
        {
            throw new ArgumentException("The saved drawing time map does not match the rendered chart window.", nameof(savedObjects));
        }

        for (int i = 0; i < times.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (times[i].Kind != DateTimeKind.Utc)
                throw new ArgumentException("The saved drawing time map requires UTC dates.", nameof(savedObjects));
        }

        for (int i = 0; i < typed.Candles.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTime visibleDate = typed.Candles[i].Timestamp;
            ChartImageElementSource source = typed.Metadata.Sources[i];
            if (visibleDate.Kind != DateTimeKind.Utc || source.SourceDate.Kind != DateTimeKind.Utc
                || visibleDate.Ticks != times[first + i].Ticks || source.SourceIndex != first + i
                || source.SourceDate.Ticks != times[first + i].Ticks)
                throw new ArgumentException("The saved drawing time map does not match the rendered chart dates.", nameof(savedObjects));
        }

        // The inner contract keeps its full structural check. Refuse the existing admitted count
        // here as well, before creating a chart surface or running the price renderer.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(savedObjects.MaxObjects);
        if (savedObjects.Document.Contexts is { } contexts)
        {
            foreach (DrawingContextState documentContext in contexts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(documentContext.ContextName, savedObjects.ContextName, StringComparison.Ordinal)
                    && documentContext.Objects is { } objects && objects.Count > savedObjects.MaxObjects)
                {
                    throw new ArgumentException("The saved drawing snapshot exceeds the admitted object limit.", nameof(savedObjects));
                }
            }
        }

        var context = new SavedObjectImageContext(savedObjects);
        AiChartImageResult image = RenderCore(request, profile, presentation: null, cancellationToken, savedObjects: context);
        cancellationToken.ThrowIfCancellationRequested();
        return (image, context.Report ?? throw new InvalidOperationException("The SavedStyles image path did not produce an object report."));
    }

    private sealed class SavedObjectImageContext(SavedObjectRenderRequest request)
    {
        public SavedObjectRenderRequest Request { get; } = request;
        public SavedObjectRenderResult? Report { get; set; }
    }


    internal sealed record ComparisonLineDrawing(
        string PrimarySymbol, ChartNormalizationMode Unit, AiChartPlotTransform Transform,
        IReadOnlyList<AiChartLegendEntry> Legend, int DrawnLegendCount);

    /// <summary>Paints the validated two-Line comparison; caller owns the canvas and must discard it on failure.</summary>
    internal static ComparisonLineDrawing DrawPreparedComparisonLines(
        SKCanvas canvas, PreparedNormalizedComparison comparison, ChartRenderProfile profile,
        int width, int height, IResourceBudgetCoordinator budget, CancellationToken cancellationToken = default)
        => DrawPreparedCloseComparison(canvas, comparison, profile, width, height, budget, allowOtherTimeShapes: false, cancellationToken);

    /// <summary>Paints the validated two-member Line, Area, or Invisible comparison on a caller-owned canvas.</summary>
    internal static ComparisonLineDrawing DrawPreparedComparisonAreas(
        SKCanvas canvas, PreparedNormalizedComparison comparison, ChartRenderProfile profile,
        int width, int height, IResourceBudgetCoordinator budget, CancellationToken cancellationToken = default)
        => DrawPreparedCloseComparison(canvas, comparison, profile, width, height, budget, allowOtherTimeShapes: true, cancellationToken);

    private static ComparisonLineDrawing DrawPreparedCloseComparison(
        SKCanvas canvas, PreparedNormalizedComparison comparison, ChartRenderProfile profile,
        int width, int height, IResourceBudgetCoordinator budget, bool allowOtherTimeShapes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        profile.ThrowIfDisposed();
        if (comparison.ErrorCode is { } code)
            throw new AiChartRenderException(code, "Comparison preparation did not produce drawable observations.");

        if (!string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal)
            || comparison.Series.Count != 2
            || !AllowsTimeComparisonMember(comparison.Series[0].Chart.ChartType, allowOtherTimeShapes)
            || !AllowsTimeComparisonMember(comparison.Series[1].Chart.ChartType, allowOtherTimeShapes))
            throw new NotSupportedException("This internal comparison image binding only accepts verified two-member UserSettings time-domain combinations.");

        bool hasArea = comparison.Series[0].Chart.ChartType == ChartType.Area
            || comparison.Series[1].Chart.ChartType == ChartType.Area;

        int count = comparison.Dates.Count;
        long pixelBytes = (long)width * height * 4L;
        if (width > MaxImageDimensionPx || height > MaxImageDimensionPx || pixelBytes > MaxPixelBufferBytes
            || !AiChartLayout.CheckSize(width, height, count, false, 0, 0).IsValid)
            throw new ArgumentOutOfRangeException(nameof(width), "Comparison dates do not fit within the existing image layout limits.");

        // Charge the candidate points and verbs before touching the supplied canvas. The enclosing
        // surface is caller-owned; this does not establish a native encoder/workspace bound.
        int pathElementBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<SKPoint>() + sizeof(byte);
        // Area owns stroke and fill paths; budget also includes the two bottom/close operations
        // per run and one shared exact-size decimal buffer. Reserve before creating any paths.
        long shapeBytes = checked(count * (long)comparison.Series.Count
            * (hasArea ? 4L : 1L) * pathElementBytes + (hasArea ? (long)count * sizeof(decimal) : 0L));
        if (!budget.TryAcquire(shapeBytes, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Shared budget refused comparison line shapes.");

        using (lease)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AiChartLayout layout = AiChartLayout.Create(width, height, false, 0, 0);
            ChartRenderPalette palette = profile.Palette;
            var lines = new List<AiChartStyledLine>(comparison.Series.Count);
            List<(ChartType Type, IndicatorColor Color)>? styles = hasArea ? new(comparison.Series.Count) : null;
            var legend = new List<AiChartLegendEntry>(comparison.Series.Count);
            decimal minClose = decimal.MaxValue, maxClose = decimal.MinValue;
            for (int i = 0; i < comparison.Series.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var owner = comparison.Series[i];
                if (!owner.Visible || owner.Omission is not null || owner.VisibleObservationCount == 0)
                    continue;

                var swatch = owner.ResolveColor(i, palette.IsDark);
                string color = FormattableString.Invariant($"#{swatch.R:X2}{swatch.G:X2}{swatch.B:X2}");
                var basis = owner.Basis!.Value;
                string label = FormattableString.Invariant($"{owner.CanonicalSymbol} {basis.SessionDate:yyyy-MM-dd} {basis.Close:G29} {owner.NativeCurrency} ({comparison.Unit})");
                legend.Add(new(label, color, AiChartLineStyle.Solid, AiChartImageStyle.AuxiliaryWidthPx));
                if (owner.Chart.ChartType == ChartType.Invisible)
                    continue;

                var values = new PreparedComparisonCloseValues(comparison.Dates, owner, cancellationToken);
                foreach (decimal? close in values)
                {
                    if (close is { } price)
                    {
                        minClose = Math.Min(minClose, price);
                        maxClose = Math.Max(maxClose, price);
                    }
                }

                lines.Add(new(owner.CanonicalSymbol, IndicatorResult.MainSeriesName, label, values, color,
                    AiChartLineStyle.Solid, AiChartImageStyle.AuxiliaryWidthPx));
                styles?.Add((owner.Chart.ChartType, swatch));
            }

            AiChartPanelRect panel = layout.PricePanel;
            // An Invisible primary still supplies candle highs and lows to the price axis. The
            // shared comparison applies this to real, visible normalized bars only, not union gaps.
            var first = VisibleInvisibleMember(comparison.Series[0]);
            var second = VisibleInvisibleMember(comparison.Series[1]);
            var (min, max) = first.VisibleObservationCount != 0 || second.VisibleObservationCount != 0
                ? AiChartPriceRange.Compute(new InvisibleComparisonRangeCandles(first, second, cancellationToken),
                    lines.Select(static line => line.Values), panel.HeightPx)
                : AiChartPriceRange.ComputeSeriesRange([minClose, maxClose], null, false, 0m, panel.HeightPx);
            var transform = new AiChartPlotTransform(layout.PlotLeftPx, panel.TopPx, layout.PlotWidthPx, panel.HeightPx, min, max, count);
            var labels = DateLabelIndices(layout.PlotWidthPx, count);

            cancellationToken.ThrowIfCancellationRequested();
            canvas.Clear(palette.IsTransparentBackground ? SKColors.Transparent : palette.Background.ToSKColor());
            using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };
            DrawGridAndBorders(canvas, fill, palette, layout, Array.Empty<AiChartBarPosition>(), labels, transform);
            if (styles is null)
            {
                DrawLines(canvas, panel, transform, lines, Array.Empty<AiChartBarPosition>(), useSubpixel: true);
            }
            else
            {
                var buffer = new decimal[count];
                for (int i = 0; i < lines.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (styles[i].Type == ChartType.Area)
                    {
                        DrawComparisonAreaRuns(canvas, panel, transform, lines[i].Values, buffer,
                            palette with { Signal = styles[i].Color }, cancellationToken);
                    }
                    else
                    {
                        DrawLines(canvas, panel, transform, new[] { lines[i] }, Array.Empty<AiChartBarPosition>(), useSubpixel: true);
                    }
                }
            }

            DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, transform, null, 0m, Array.Empty<OscillatorPanel>(),
                Array.Empty<AiChartBarPosition>(), labels, standaloneKind: null, rawPercent: comparison.Unit == ChartNormalizationMode.PercentChange,
                comparisonSessions: comparison.Dates);
            int drawnLegend = DrawLegend(canvas, palette, profile.TextPolicy, layout, legend);
            cancellationToken.ThrowIfCancellationRequested();
            return new(comparison.PrimarySymbol, comparison.Unit, transform, legend.AsReadOnly(), drawnLegend);
        }
    }

    /// <summary>
    /// Renders a prepared multi-symbol normalized comparison (1..N members across all seven time-domain chart types)
    /// into a complete <see cref="AiChartImageResult"/> with axes, panels, legend, overlays, oscillators, markers, and drawings.
    /// </summary>
    internal static AiChartImageResult RenderComparison(
        PreparedNormalizedComparison comparison,
        ChartRenderProfile profile,
        int widthPx,
        int heightPx,
        IResourceBudgetCoordinator budget,
        AiChartBackground background = AiChartBackground.White,
        bool includeVolume = false,
        IReadOnlyList<AiChartOverlay>? overlays = null,
        IReadOnlyList<AiChartOscillator>? oscillators = null,
        IReadOnlyList<AiChartMarker>? markers = null,
        IReadOnlyList<AiChartDrawing>? drawings = null,
        AiChartHeaderMetadata? headerMetadata = null,
        AiChartLayoutOptions? layoutOptions = null,
        IReadOnlyList<CandleData>? unionVolumeBars = null,
        CancellationToken cancellationToken = default)
        => RenderComparisonCore(
            comparison,
            profile,
            widthPx,
            heightPx,
            budget,
            background,
            includeVolume,
            overlays,
            oscillators,
            markers,
            drawings,
            headerMetadata,
            layoutOptions,
            unionVolumeBars,
            cancellationToken,
            encoder: null);

    internal static AiChartImageResult RenderComparison(
        PreparedNormalizedComparison comparison,
        ChartRenderProfile profile,
        int widthPx,
        int heightPx,
        IResourceBudgetCoordinator budget,
        AiChartBackground background,
        bool includeVolume,
        IReadOnlyList<AiChartOverlay>? overlays,
        IReadOnlyList<AiChartOscillator>? oscillators,
        IReadOnlyList<AiChartMarker>? markers,
        IReadOnlyList<AiChartDrawing>? drawings,
        AiChartHeaderMetadata? headerMetadata,
        AiChartLayoutOptions? layoutOptions,
        IReadOnlyList<CandleData>? unionVolumeBars,
        CancellationToken cancellationToken,
        Func<SKSurface, byte[]>? encoder)
        => RenderComparisonCore(
            comparison,
            profile,
            widthPx,
            heightPx,
            budget,
            background,
            includeVolume,
            overlays,
            oscillators,
            markers,
            drawings,
            headerMetadata,
            layoutOptions,
            unionVolumeBars,
            cancellationToken,
            encoder);

    private static AiChartImageResult RenderComparisonCore(
        PreparedNormalizedComparison comparison,
        ChartRenderProfile profile,
        int widthPx,
        int heightPx,
        IResourceBudgetCoordinator budget,
        AiChartBackground background,
        bool includeVolume,
        IReadOnlyList<AiChartOverlay>? overlays,
        IReadOnlyList<AiChartOscillator>? oscillators,
        IReadOnlyList<AiChartMarker>? markers,
        IReadOnlyList<AiChartDrawing>? drawings,
        AiChartHeaderMetadata? headerMetadata,
        AiChartLayoutOptions? layoutOptions,
        IReadOnlyList<CandleData>? unionVolumeBars,
        CancellationToken cancellationToken,
        Func<SKSurface, byte[]>? encoder)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        profile.ThrowIfDisposed();

        if (comparison.ErrorCode is { } errorCode)
        {
            throw new AiChartRenderException(errorCode, "Comparison preparation did not produce drawable observations.");
        }

        if (!string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal))
        {
            throw new ArgumentException("Multi-symbol comparison rendering requires the UserSettings profile.", nameof(profile));
        }

        for (int i = 0; i < comparison.Series.Count; i++)
        {
            ResolvedChartRenderSpec chartSpec = comparison.Series[i].Chart;
            if (chartSpec.AxisKind != ChartRenderAxisKind.Time
                || chartSpec.ChartType is not (ChartType.Candlestick or ChartType.OHLCBar or ChartType.HeikinAshi
                    or ChartType.Line or ChartType.Area or ChartType.Dot or ChartType.Invisible))
            {
                throw new AiChartRenderException(ComparisonRenderContract.IncompatibleAxisCode, "Comparison requires a supported time-domain chart type.");
            }
        }

        IReadOnlyList<AiChartOverlay> safeOverlays = overlays ?? Array.Empty<AiChartOverlay>();
        IReadOnlyList<AiChartOscillator> safeOscillators = oscillators ?? Array.Empty<AiChartOscillator>();
        IReadOnlyList<AiChartMarker> safeMarkers = markers ?? Array.Empty<AiChartMarker>();
        IReadOnlyList<AiChartDrawing> safeDrawings = drawings ?? Array.Empty<AiChartDrawing>();
        int count = comparison.Dates.Count;
        bool effectiveIncludeHeader = layoutOptions?.IncludeHeader ?? (profile.HeaderRenderer.HeaderHeightPx > 0);
        int effectiveHeaderHeightPx = effectiveIncludeHeader ? profile.HeaderRenderer.HeaderHeightPx : 0;

        long pixelBytes = (long)widthPx * heightPx * 4L;
        if (widthPx > MaxImageDimensionPx || heightPx > MaxImageDimensionPx || pixelBytes > MaxPixelBufferBytes)
        {
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Comparison image dimensions exceed server buffer bounds.");
        }

        AiChartSizeCheck sizeCheck = layoutOptions is null
            ? AiChartLayout.CheckSize(widthPx, heightPx, count, includeVolume, safeOscillators.Count, effectiveHeaderHeightPx)
            : AiChartLayout.CheckSize(widthPx, heightPx, count, includeVolume, safeOscillators.Count, effectiveHeaderHeightPx, layoutOptions);
        if (!sizeCheck.IsValid)
        {
            throw new ArgumentOutOfRangeException(sizeCheck.WidthTooNarrow ? nameof(widthPx) : nameof(heightPx),
                "Comparison dates do not fit within the image layout limits.");
        }

        bool hasArea = false;
        bool hasOhlcBarType = false;
        for (int i = 0; i < comparison.Series.Count; i++)
        {
            NormalizedComparisonSeries m = comparison.Series[i];
            if (!m.Visible || m.Omission is not null || m.VisibleObservationCount == 0) continue;
            if (m.Chart.ChartType == ChartType.Area) hasArea = true;
            if (m.Chart.ChartType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.OHLCBar) hasOhlcBarType = true;
        }

        int pathElementBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<SKPoint>() + sizeof(byte);
        long shapeBytes = checked(count * (long)comparison.Series.Count
            * (hasArea ? 4L : 1L) * pathElementBytes + (hasArea ? (long)count * sizeof(decimal) : 0L));
        long totalBudgetBytes = checked(pixelBytes + shapeBytes);
        if (!budget.TryAcquire(totalBudgetBytes, out IDisposable? lease) || lease is null)
        {
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Shared budget refused comparison rendering.");
        }

        using (lease)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AiChartLayout layout = AiChartLayout.Create(widthPx, heightPx, includeVolume, safeOscillators.Count, effectiveHeaderHeightPx, layoutOptions);
            ChartRenderPalette palette = ResolvePalette(background, profile.Palette);
            AiChartPanelRect pricePanel = layout.PricePanel;

            // Materialize Heikin-Ashi raw-before-rebase authorities where requested without touching non-HA series.
            var effectiveSeries = new NormalizedComparisonSeries[comparison.Series.Count];
            for (int i = 0; i < comparison.Series.Count; i++)
            {
                effectiveSeries[i] = comparison.DisplayMember(i);
            }

            IReadOnlyList<AiChartStyledLine> overlayLines = profile.SeriesAssigner.AssignOverlays(safeOverlays);
            var overlayValueSeries = new List<IReadOnlyList<decimal?>>(overlayLines.Count);
            for (int i = 0; i < overlayLines.Count; i++)
            {
                overlayValueSeries.Add(overlayLines[i].Values);
            }

            var legend = new List<AiChartLegendEntry>(effectiveSeries.Length + overlayLines.Count);
            var rangeCandles = new List<CandleData>();
            var closeMinMax = new List<decimal>(2);
            decimal minClose = decimal.MaxValue;
            decimal maxClose = decimal.MinValue;

            for (int i = 0; i < effectiveSeries.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                NormalizedComparisonSeries owner = effectiveSeries[i];
                if (!owner.Visible || owner.Omission is not null || owner.VisibleObservationCount == 0)
                {
                    continue;
                }

                IndicatorColor swatch = owner.ResolveColor(i, palette.IsDark);
                string colorHex = FormattableString.Invariant($"#{swatch.R:X2}{swatch.G:X2}{swatch.B:X2}");
                PriorObservationComparisonBasis basis = owner.Basis!.Value;
                string label = hasOhlcBarType
                    ? FormattableString.Invariant($"{owner.CanonicalSymbol} [{owner.Chart.ChartType}] {basis.SessionDate:yyyy-MM-dd} {basis.Close:G29} {owner.NativeCurrency} ({comparison.Unit})")
                    : FormattableString.Invariant($"{owner.CanonicalSymbol} {basis.SessionDate:yyyy-MM-dd} {basis.Close:G29} {owner.NativeCurrency} ({comparison.Unit})");
                AiChartLineShape shape = owner.Chart.ChartType == ChartType.Dot ? AiChartLineShape.Dots : AiChartLineShape.Line;
                legend.Add(new AiChartLegendEntry(label, colorHex, AiChartLineStyle.Solid, AiChartImageStyle.AuxiliaryWidthPx, shape));

                ChartType memberType = owner.Chart.ChartType;
                if (memberType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.OHLCBar or ChartType.Invisible)
                {
                    for (int j = owner.WindowStart; j < owner.WindowEnd; j++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        CandleData rebased = NormalizedComparisonSeries.Rebase(owner.Authority[j].Candle, basis.Close, owner.CommonUnit);
                        rangeCandles.Add(rebased);
                    }
                }
                else
                {
                    for (int j = owner.WindowStart; j < owner.WindowEnd; j++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        decimal c = NormalizedComparisonSeries.Rebase(owner.Authority[j].Candle, basis.Close, owner.CommonUnit).Close;
                        if (c < minClose) minClose = c;
                        if (c > maxClose) maxClose = c;
                    }
                }
            }

            if (minClose != decimal.MaxValue)
            {
                closeMinMax.Add(minClose);
                closeMinMax.Add(maxClose);
            }

            (decimal priceMin, decimal priceMax) = rangeCandles.Count > 0
                ? AiChartPriceRange.Compute(
                    rangeCandles,
                    closeMinMax.Count > 0
                        ? overlayValueSeries.Concat(new IReadOnlyList<decimal?>[] { new decimal?[] { minClose, maxClose } })
                        : overlayValueSeries,
                    pricePanel.HeightPx)
                : AiChartPriceRange.ComputeSeriesRange(
                    closeMinMax.Count > 0 ? closeMinMax.ToArray() : new[] { comparison.Unit == ChartNormalizationMode.Index100 ? 100m : 0m },
                    null,
                    false,
                    0m,
                    pricePanel.HeightPx,
                    overlaySeries: overlayValueSeries);

            var priceTransform = new AiChartPlotTransform(layout.PlotLeftPx, pricePanel.TopPx, layout.PlotWidthPx, pricePanel.HeightPx, priceMin, priceMax, count);
            bool isCompact = layoutOptions?.IsCompact(widthPx, heightPx) ?? false;
            bool useSubpixel = layoutOptions?.UsesSubpixelX(widthPx, heightPx) ?? true;
            int bodyWidth = BodyWidthPx(priceTransform.RawBodyWidthPx);

            // Build bar positions aligned to the union session dates (finite coordinates for every date slot).
            var bars = new List<AiChartBarPosition>(count);
            var unionCandlesForHeader = new List<CandleData>(count);
            decimal fallbackPrice = comparison.Unit == ChartNormalizationMode.Index100 ? 100m : 0m;
            for (int t = 0; t < count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DateOnly sessionDate = comparison.Dates[t];
                CandleData? slotCandle = effectiveSeries[0].At(sessionDate);
                if (slotCandle is null)
                {
                    for (int m = 1; m < effectiveSeries.Length; m++)
                    {
                        slotCandle = effectiveSeries[m].At(sessionDate);
                        if (slotCandle is not null) break;
                    }
                }

                CandleData effective = slotCandle ?? new CandleData(
                    sessionDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    fallbackPrice, fallbackPrice, fallbackPrice, fallbackPrice, 0L);
                CandleData volEffective = unionVolumeBars is not null && t < unionVolumeBars.Count
                    ? unionVolumeBars[t]
                    : effective;
                unionCandlesForHeader.Add(volEffective);
                bars.Add(new AiChartBarPosition(
                    t,
                    sessionDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                    AiChartPlotTransform.Snap(priceTransform.CenterXPx(t)),
                    AiChartPlotTransform.Snap(priceTransform.YPx(effective.Open)),
                    AiChartPlotTransform.Snap(priceTransform.YPx(effective.High)),
                    AiChartPlotTransform.Snap(priceTransform.YPx(effective.Low)),
                    AiChartPlotTransform.Snap(priceTransform.YPx(effective.Close))));
            }

            AiChartPanelRect? volumePanel = includeVolume ? layout.Panels[1] : null;
            (decimal volumeMin, decimal volumeMax) = includeVolume
                ? AiChartPriceRange.ComputeVolume(unionCandlesForHeader)
                : (0m, 1m);
            AiChartPlotTransform? volumeTransform = volumePanel is { } vp
                ? new AiChartPlotTransform(layout.PlotLeftPx, vp.TopPx, layout.PlotWidthPx, vp.HeightPx, volumeMin, volumeMax, count)
                : null;

            int firstOscillatorPanel = includeVolume ? 2 : 1;
            var oscillatorPanels = new List<OscillatorPanel>(safeOscillators.Count);
            for (int i = 0; i < safeOscillators.Count; i++)
            {
                AiChartPanelRect rect = layout.Panels[firstOscillatorPanel + i];
                IReadOnlyList<AiChartStyledLine> lines = profile.SeriesAssigner.AssignOscillator(safeOscillators[i]);
                var oscValueSeries = new List<IReadOnlyList<decimal?>>(lines.Count);
                for (int j = 0; j < lines.Count; j++)
                {
                    oscValueSeries.Add(lines[j].Values);
                }

                (decimal min, decimal max) = AiChartPriceRange.ComputeOscillator(
                    oscValueSeries,
                    safeOscillators[i].FixedMin,
                    safeOscillators[i].FixedMax,
                    safeOscillators[i].IncludeZeroBaseline,
                    safeOscillators[i].HistogramValues);
                var transform = new AiChartPlotTransform(layout.PlotLeftPx, rect.TopPx, layout.PlotWidthPx, rect.HeightPx, min, max, count);
                oscillatorPanels.Add(new OscillatorPanel(safeOscillators[i], rect, transform, lines, min, max));
            }

            IReadOnlyList<int> dateIndices = DateLabelIndices(layout.PlotWidthPx, count);
            List<string>? warnings = null;
            if (layout.PlotWidthPx < count)
            {
                AddWarning(ref warnings, OverplottedSeriesWarning);
            }

            using SKSurface surface = SKSurface.Create(new SKImageInfo(widthPx, heightPx, SKColorType.Rgba8888, SKAlphaType.Premul))
                ?? throw new InvalidOperationException("SkiaSharp could not create a drawing surface for the comparison image.");
            SKCanvas canvas = surface.Canvas;
            canvas.Clear(palette.IsTransparentBackground ? SKColors.Transparent : palette.Background.ToSKColor());

            cancellationToken.ThrowIfCancellationRequested();
            if (effectiveHeaderHeightPx > 0)
            {
                profile.HeaderRenderer.Draw(canvas, layout, palette, profile.TextPolicy, headerMetadata, unionCandlesForHeader);
            }

            using var fill = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = false };
            bool includeGrid = layoutOptions?.Minimal?.IncludeGrid ?? true;
            if (includeGrid)
            {
                DrawGridAndBorders(canvas, fill, palette, layout, bars, dateIndices, priceTransform);
            }

            for (int i = 0; i < oscillatorPanels.Count; i++)
            {
                DrawZeroLine(canvas, palette, oscillatorPanels[i], layout);
            }

            if (volumeTransform is not null && volumePanel is { } volPanel)
            {
                DrawVolume(canvas, fill, palette, unionCandlesForHeader, volumeTransform, volPanel, bars, bodyWidth);
            }

            for (int i = 0; i < safeOverlays.Count; i++)
            {
                if (safeOverlays[i].Cloud is { } cloud)
                {
                    DrawCloud(canvas, palette, pricePanel, priceTransform, cloud, bars, useSubpixel);
                }
            }

            // Paint every non-omitted member in input order 0..n-1 with its palette hue.
            decimal[]? areaBuffer = hasArea ? new decimal[count] : null;
            for (int i = 0; i < effectiveSeries.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                NormalizedComparisonSeries owner = effectiveSeries[i];
                if (!owner.Visible || owner.Omission is not null || owner.VisibleObservationCount == 0 || owner.Chart.ChartType == ChartType.Invisible)
                {
                    continue;
                }

                IndicatorColor swatch = owner.ResolveColor(i, palette.IsDark);
                string colorHex = FormattableString.Invariant($"#{swatch.R:X2}{swatch.G:X2}{swatch.B:X2}");
                SKColor memberColor = swatch.ToSKColor();
                ChartType memberType = owner.Chart.ChartType;

                if (memberType == ChartType.Line)
                {
                    var values = new PreparedComparisonCloseValues(comparison.Dates, owner, cancellationToken);
                    var styled = new AiChartStyledLine(owner.CanonicalSymbol, IndicatorResult.MainSeriesName, owner.CanonicalSymbol,
                        values, colorHex, AiChartLineStyle.Solid, AiChartImageStyle.AuxiliaryWidthPx);
                    DrawLines(canvas, pricePanel, priceTransform, new[] { styled }, bars, useSubpixel: true);
                }
                else if (memberType == ChartType.Area)
                {
                    var values = new PreparedComparisonCloseValues(comparison.Dates, owner, cancellationToken);
                    DrawComparisonAreaRuns(canvas, pricePanel, priceTransform, values, areaBuffer!,
                        palette with { Signal = swatch }, cancellationToken);
                }
                else if (memberType == ChartType.Dot)
                {
                    DrawComparisonDots(canvas, pricePanel, priceTransform, comparison.Dates, owner, memberColor, cancellationToken);
                }
                else if (memberType is ChartType.Candlestick or ChartType.HeikinAshi)
                {
                    DrawComparisonCandles(canvas, fill, pricePanel, priceTransform, comparison.Dates, owner, bars, bodyWidth, memberColor, cancellationToken);
                }
                else if (memberType == ChartType.OHLCBar)
                {
                    DrawComparisonOhlcBars(canvas, pricePanel, priceTransform, comparison.Dates, owner, bars, bodyWidth, memberColor, cancellationToken);
                }
            }

            DrawLines(canvas, pricePanel, priceTransform, overlayLines, bars, useSubpixel);
            IReadOnlyList<AiChartDrawingPlacement> placements = DrawGroupedSaved(
                canvas,
                pricePanel,
                priceTransform,
                safeDrawings,
                palette.SavedDrawing.ToSKColor(),
                cancellationToken);
            DrawMarkers(canvas, palette, pricePanel, bars, safeMarkers);

            for (int i = 0; i < oscillatorPanels.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                OscillatorPanel oscPanel = oscillatorPanels[i];
                if (oscPanel.Oscillator.HistogramValues is { } histogram)
                {
                    DrawHistogram(canvas, fill, palette, oscPanel, histogram, bars, bodyWidth);
                }

                DrawLines(canvas, oscPanel.Rect, oscPanel.Transform, oscPanel.Lines, bars, useSubpixel);
            }

            int memberLegendCount = legend.Count;
            legend.AddRange(BuildLegendEntries(overlayLines, oscillatorPanels));
            int drawnLegend = layout.IncludeLegend
                ? DrawLegend(canvas, palette, profile.TextPolicy, layout, legend, memberLegendCount)
                : 0;

            if (layout.IncludePriceAxis || layout.IncludeTimeAxis)
            {
                DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, priceTransform, volumePanel, volumeMax,
                    oscillatorPanels, bars, dateIndices, standaloneKind: null, rawPercent: comparison.Unit == ChartNormalizationMode.PercentChange,
                    comparisonSessions: comparison.Dates);
            }

            cancellationToken.ThrowIfCancellationRequested();
            byte[] png = encoder is null ? EncodeSurfaceToPng(surface) : encoder(surface);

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
                OscillatorPanel op = oscillatorPanels[i];
                panels.Add(new AiChartPanelInfo(op.Oscillator.Id, AiChartPanelKind.Oscillator, op.Rect.TopPx, op.Rect.BottomPx, op.Min, op.Max));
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
                widthPx,
                heightPx,
                axes,
                panels,
                bars,
                legend,
                drawnLegend,
                safeDrawings.Count > 0 ? placements : null,
                warnings,
                comparison.Series[0].Basis?.Close);
        }
    }

    private static void DrawComparisonCandles(
        SKCanvas canvas,
        SKPaint fill,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        IReadOnlyList<DateOnly> dates,
        NormalizedComparisonSeries owner,
        IReadOnlyList<AiChartBarPosition> bars,
        int bodyWidth,
        SKColor memberColor,
        CancellationToken cancellationToken)
    {
        int half = (bodyWidth - 1) / 2;
        float hollowStrokeWidth = Math.Min(1.5f, Math.Max(1.0f, bodyWidth * 0.25f));
        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = false,
            Color = memberColor,
            StrokeWidth = hollowStrokeWidth,
        };

        canvas.Save();
        canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx, transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
        try
        {
            for (int t = 0; t < dates.Count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (owner.At(dates[t]) is not { } c)
                {
                    continue;
                }

                int column = AiChartPlotTransform.PixelOf(bars[t].XPx);
                int highRow = AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(c.High)));
                int lowRow = AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(c.Low)));
                int openRow = AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(c.Open)));
                int closeRow = AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(c.Close)));
                int bodyTop = Math.Min(openRow, closeRow);
                int bodyBottom = Math.Max(openRow, closeRow);
                int bodyHeight = bodyBottom - bodyTop + 1;

                FillRect(canvas, fill, column, highRow, AiChartImageStyle.WickWidthPx, lowRow - highRow + 1, memberColor);

                if (c.Close < c.Open)
                {
                    // Bearish: solid filled body in member hue.
                    FillRect(canvas, fill, column - half, bodyTop, bodyWidth, bodyHeight, memberColor);
                }
                else if (c.Close > c.Open)
                {
                    // Bullish: hollow outline body inset so narrow bars retain an un-occluded interior.
                    float left = (column - half) + (hollowStrokeWidth / 2f);
                    float top = bodyTop + (hollowStrokeWidth / 2f);
                    float w = Math.Max(1f, bodyWidth - hollowStrokeWidth);
                    float h = Math.Max(1f, bodyHeight - hollowStrokeWidth);
                    canvas.DrawRect(left, top, w, h, strokePaint);
                }
                else
                {
                    // Doji: 1px horizontal bar in member hue.
                    FillRect(canvas, fill, column - half, openRow, bodyWidth, 1, memberColor);
                }
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private static void DrawComparisonOhlcBars(
        SKCanvas canvas,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        IReadOnlyList<DateOnly> dates,
        NormalizedComparisonSeries owner,
        IReadOnlyList<AiChartBarPosition> bars,
        int bodyWidth,
        SKColor memberColor,
        CancellationToken cancellationToken)
    {
        float tickLen = Math.Max(2f, bodyWidth / 2f);
        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            IsAntialias = false,
            Color = memberColor,
        };

        canvas.Save();
        canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx, transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
        try
        {
            for (int t = 0; t < dates.Count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (owner.At(dates[t]) is not { } c)
                {
                    continue;
                }

                float x = AiChartPlotTransform.PixelOf(bars[t].XPx) + AiChartImageStyle.PixelCentreOffsetPx;
                float highY = Row(transform, c.High);
                float lowY = Row(transform, c.Low);
                float openY = Row(transform, c.Open);
                float closeY = Row(transform, c.Close);

                // Bullish / Doji: 1px stroke; Bearish: 2px stroke with guaranteed >= 2px tick visibility.
                paint.StrokeWidth = c.Close < c.Open ? 2.0f : 1.0f;
                canvas.DrawLine(x, highY, x, lowY, paint);
                canvas.DrawLine(x - tickLen, openY, x, openY, paint);
                canvas.DrawLine(x, closeY, x + tickLen, closeY, paint);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private static void DrawComparisonDots(
        SKCanvas canvas,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        IReadOnlyList<DateOnly> dates,
        NormalizedComparisonSeries owner,
        SKColor memberColor,
        CancellationToken cancellationToken)
    {
        DotPrimaryAppearance dot = owner.Chart.DotAppearance
            ?? new DotPrimaryAppearance(
                IndicatorColor.Gray,
                IndicatorColor.Gray,
                IndicatorColor.Gray,
                (float)ChartSettingsConstants.DefaultDotBaseRadius,
                DotShapeType.Circle);
        float dotRadius = DotPrimaryGeometry.CalculateRadius(dot.BaseRadius, (float)transform.BarSpacingPx);
        float diamondRadius = DotPrimaryGeometry.CalculateDiamondRadius(dotRadius);
        using var dotPath = dot.Shape == DotShapeType.Diamond ? new SKPath() : null;
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true, Color = memberColor };

        canvas.Save();
        canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx, transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
        try
        {
            for (int t = 0; t < dates.Count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (owner.At(dates[t]) is not { } c)
                {
                    continue;
                }

                float x = transform.SubpixelXPx(t);
                float y = transform.SubpixelYPx(c.Close);
                switch (dot.Shape)
                {
                    case DotShapeType.Square:
                        canvas.DrawRect(x - dotRadius, y - dotRadius, dotRadius * 2f, dotRadius * 2f, paint);
                        break;
                    case DotShapeType.Diamond:
                        dotPath!.Rewind();
                        dotPath.MoveTo(x, y - diamondRadius);
                        dotPath.LineTo(x + diamondRadius, y);
                        dotPath.LineTo(x, y + diamondRadius);
                        dotPath.LineTo(x - diamondRadius, y);
                        dotPath.Close();
                        canvas.DrawPath(dotPath, paint);
                        break;
                    default:
                        canvas.DrawCircle(x, y, dotRadius, paint);
                        break;
                }
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    private static bool AllowsTimeComparisonMember(ChartType type, bool allowOtherTimeShapes)
        => type == ChartType.Line || (allowOtherTimeShapes && type is ChartType.Area or ChartType.Invisible);

    private static NormalizedComparisonSeries VisibleInvisibleMember(NormalizedComparisonSeries member)
        => member.Visible && member.Chart.ChartType == ChartType.Invisible && member.VisibleObservationCount != 0 ? member : default;

    private sealed class InvisibleComparisonRangeCandles(
        NormalizedComparisonSeries first, NormalizedComparisonSeries second, CancellationToken cancellationToken)
        : IReadOnlyList<CandleData>
    {
        public int Count => checked(first.VisibleObservationCount + second.VisibleObservationCount);

        public CandleData this[int index]
        {
            get
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
                int firstCount = first.VisibleObservationCount;
                var member = index < firstCount ? first : second;
                int sourceIndex = member.WindowStart + (index < firstCount ? index : index - firstCount);
                return NormalizedComparisonSeries.Rebase(member.Authority[sourceIndex].Candle, member.Basis!.Value.Close, member.CommonUnit);
            }
        }

        public IEnumerator<CandleData> GetEnumerator()
        {
            int count = Count;
            for (int i = 0; i < count; i++)
                yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static void DrawComparisonAreaRuns(SKCanvas canvas, AiChartPanelRect panel, AiChartPlotTransform transform,
        IReadOnlyList<decimal?> closes, Span<decimal> scratch, ChartRenderPalette palette, CancellationToken cancellationToken)
    {
        int start = 0;
        int length = 0;
        for (int i = 0; i <= closes.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            decimal? close = i < closes.Count ? closes[i] : null;
            if (close is not null)
            {
                if (length == 0)
                    start = i;
                scratch[length++] = close.Value;
                continue;
            }

            if (length == 0)
                continue;

            // Keep every run on its original union-date x slots, with the same y range
            // and existing fill-to-panel-bottom behavior. Missing bars never enter the span.
            canvas.Save();
            try
            {
                canvas.ClipRect(new SKRect(transform.PlotLeftPx, panel.TopPx,
                    transform.PlotLeftPx + transform.PlotWidthPx, panel.BottomPx));
                canvas.Translate(transform.SubpixelXPx(start) - transform.SubpixelXPx(0), 0);
                CloseAreaSeriesRenderer.Instance.Draw(canvas, new PrimarySeriesRenderContext
                {
                    SeriesType = AiChartPrimarySeriesType.CloseArea,
                    SeriesValues = scratch[..length],
                    Panel = panel,
                    Transform = transform,
                    Palette = palette,
                    UseSubpixelX = true,
                    CancellationToken = cancellationToken,
                });
            }
            finally
            {
                canvas.Restore();
            }

            length = 0;
        }
    }

    private sealed class PreparedComparisonCloseValues(
        IReadOnlyList<DateOnly> dates, NormalizedComparisonSeries owner, CancellationToken cancellationToken)
        : IReadOnlyList<decimal?>
    {
        public int Count => dates.Count;
        public decimal? this[int i]
        {
            get
            {
                cancellationToken.ThrowIfCancellationRequested();
                return owner.At(dates[i])?.Close;
            }
        }

        public IEnumerator<decimal?> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Renders and encodes once under the existing shared reservation, without making an intermediate PNG.</summary>
    internal static ChartEncodedRender RenderEncoded(AiChartImageRequest request, ChartRenderProfile profile,
        ImageExportFormat format, int? quality, ChartImageResourceEstimate estimate,
        IResourceBudgetCoordinator budget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(estimate);
        ArgumentNullException.ThrowIfNull(budget);
        if (request.WidthPx != estimate.WidthPx || request.HeightPx != estimate.HeightPx)
        {
            throw new ArgumentException("The estimated surface does not match the render request.", nameof(estimate));
        }

        bool transparent = request.Background == AiChartBackground.Transparent || profile.Palette.IsTransparentBackground;
        ChartImageEncodingService.ValidateSelection(format, quality, transparent);
        cancellationToken.ThrowIfCancellationRequested();
        if (!budget.TryAcquire(estimate.TotalBytes, out IDisposable? lease) || lease is null)
        {
            throw new ChartImageResourceLimitException();
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ChartEncodedImage? encoded = null;
            AiChartImageResult geometry = RenderCore(request, profile, presentation: null, cancellationToken, encoder: surface =>
            {
                using SKImage image = surface.Snapshot()
                    ?? throw new InvalidOperationException("SkiaSharp could not snapshot the rendered image surface.");
                encoded = ChartImageEncodingService.EncodeValidated(image, format, quality, transparent,
                    estimate.MaxEncodedBytes, cancellationToken);
                return Array.Empty<byte>();
            });
            cancellationToken.ThrowIfCancellationRequested();
            return new ChartEncodedRender(geometry, encoded
                ?? throw new InvalidOperationException("The image encoding path produced no image."), lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static AiChartImageResult RenderCore(
        AiChartImageRequest request, ChartRenderProfile profile, ChartPresentationContract? presentation, CancellationToken cancellationToken,
        SavedObjectImageContext? savedObjects = null, Func<SKSurface, byte[]>? encoder = null)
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

        if (request.VolumeLines is { Count: > 0 }
            && !AiChartVolumeLinePolicy.TryValidateRendererCompatibility(
                request.LayoutOptions?.SeriesType ?? AiChartPrimarySeriesType.Candlestick,
                request.LayoutOptions?.Preset,
                request.TypedSeries?.Metadata.EffectiveParameters.ChartType,
                hasNativeVolume: false,
                out string? volumeLineError))
        {
            throw new ArgumentException(volumeLineError, nameof(request));
        }

        if (request.TypedSeries is { } typed)
        {
            if (profile.IsAiRecognitionV1)
                throw new ArgumentException("chartType requires the UserSettings profile.", nameof(request));

            ResolvedChartRenderSpec spec = typed.Metadata.EffectiveParameters;
            AiChartLayoutOptions options = request.LayoutOptions ?? new();
            if ((!ChartTypeCapabilitiesRegistry.Get(spec.ChartType).SupportsIndicators && (overlays.Count > 0 || oscillators.Count > 0 || request.VolumeLines is { Count: > 0 }))
                || (!ChartTypeRenderContract.AllowsVolume(spec.ChartType) && request.IncludeVolume)
                || (spec.AxisKind != ChartRenderAxisKind.Time && (markers.Count > 0 || drawings.Count > 0))
                || (options.Preset == AiChartPreset.Sparkline && !ChartTypeRenderContract.UsesCloseStyle(spec.ChartType))
                || (!ChartTypeRenderContract.UsesCloseStyle(spec.ChartType)
                    && (options.Normalization != ChartNormalizationMode.None || options.Baseline is { Mode: not AiChartBaselineMode.Off }))
                || (spec.AxisKind != ChartRenderAxisKind.Time && request.PriceScale != PriceScaleType.Linear))
                throw new ArgumentException("The selected chart type does not support the requested options.", nameof(request));

            options = options with
            {
                SeriesType = spec.ChartType switch
                {
                    ChartType.Line => AiChartPrimarySeriesType.CloseLine,
                    ChartType.Area => AiChartPrimarySeriesType.CloseArea,
                    _ => AiChartPrimarySeriesType.Candlestick,
                },
                Minimal = spec.AxisKind == ChartRenderAxisKind.XY
                    ? options.ResolveMinimalOptions() with { IncludeTimeAxis = false }
                    : options.Minimal,
                Baseline = presentation?.Options.Baseline ?? options.Baseline,
            };
            return RenderExtended(request with { Candles = typed.Candles }, profile, options, typed.Candles,
                overlays, oscillators, markers, drawings, cancellationToken, presentation, savedObjects, encoder: encoder);
        }

        if (request.LayoutOptions is { } layoutOptions)
        {
            return RenderExtended(request, profile, layoutOptions, candles, overlays, oscillators, markers, drawings, cancellationToken,
                encoder: encoder);
        }

        if (profile.IsAiRecognitionV1 && request.Background == AiChartBackground.Transparent)
        {
            throw new ArgumentException("Transparent background is not allowed under the AiRecognitionV1 profile.", nameof(request));
        }

        return RenderLegacyStandard(request, profile, candles, overlays, oscillators, markers, drawings, cancellationToken, encoder);
    }

    /// <summary>
    /// Preserves the exact bit-for-bit legacy rendering path when <see cref="AiChartImageRequest.LayoutOptions"/> is null (R-01 regression gate).
    /// </summary>
    /// <summary>Opt-in Core-only binding for a dedicated Volume histogram snapshot; public legacy entry points remain unchanged.</summary>
    internal static AiChartImageResult RenderNativeVolume(
        AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, decimal resolvedMin, decimal resolvedMax,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();
        profile.ThrowIfDisposed();

        AiChartLayoutOptions options = request.LayoutOptions ?? new();
        if (!string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal)
            || request.TypedSeries is not { Metadata.EffectiveParameters.ChartType: ChartType.Candlestick } typed
            || request.PriceScale != PriceScaleType.Linear || request.IncludeVolume
            || options.Preset is not null || options.IsCompact(request.WidthPx, request.HeightPx)
            || options.Normalization != ChartNormalizationMode.None
            || options.Baseline is { Mode: not AiChartBaselineMode.Off }
            || request.Overlays is { Count: > 0 } || request.Oscillators is { Count: > 0 } || request.VolumeLines is { Count: > 0 }
            || request.Markers is { Count: > 0 } || request.Drawings is { Count: > 0 })
            throw NativeIndicatorGeometryRenderer.Refuse("Unconnected chart or panel combination.");

        NativeVolumeGeometry nativeVolume = NativeIndicatorGeometryRenderer.PrepareVolume(
            typed, domain, input, setting, resolvedMin, resolvedMax, cancellationToken);
        return RenderExtended(request with { Candles = typed.Candles, IncludeVolume = true }, profile,
            options with { SeriesType = AiChartPrimarySeriesType.Candlestick }, typed.Candles,
            Array.Empty<AiChartOverlay>(), Array.Empty<AiChartOscillator>(), Array.Empty<AiChartMarker>(),
            Array.Empty<AiChartDrawing>(), cancellationToken, nativeVolume: nativeVolume);
    }

    /// <summary>Opt-in fixed signal-ordinal subwindow only. No price MA, public mode or legacy indicator is changed.</summary>
    internal static AiChartImageResult RenderNativeGranvilleSignals(
        AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, decimal resolvedMin, decimal resolvedMax,
        IResourceBudgetCoordinator budget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();
        profile.ThrowIfDisposed();
        AiChartLayoutOptions options = request.LayoutOptions ?? new();
        if (!string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal)
            || request.TypedSeries is not { Metadata.EffectiveParameters.ChartType: ChartType.Candlestick } typed
            || request.PriceScale != PriceScaleType.Linear || request.IncludeVolume
            || options.Preset is not null || options.IsCompact(request.WidthPx, request.HeightPx)
            || options.Normalization != ChartNormalizationMode.None
            || options.Baseline is { Mode: not AiChartBaselineMode.Off }
            || request.Overlays is { Count: > 0 } || request.Oscillators is { Count: > 0 } || request.VolumeLines is { Count: > 0 }
            || request.Markers is { Count: > 0 } || request.Drawings is { Count: > 0 })
            throw NativeIndicatorGeometryRenderer.Refuse("Unconnected chart or Granville signal panel combination.");

        using NativeGranvilleGeometry signals = NativeIndicatorGeometryRenderer.PrepareGranville(
            typed, domain, input, setting, resolvedMin, resolvedMax, budget, cancellationToken);
        // Use the existing oscillator layout/range/axis slot. No generic line or histogram receives signal data.
        var panel = new AiChartOscillator("granville-signals", Array.Empty<AiChartLineSeries>(), resolvedMin, resolvedMax, false);
        return RenderExtended(request with { Candles = typed.Candles }, profile,
            options with { SeriesType = AiChartPrimarySeriesType.Candlestick }, typed.Candles,
            Array.Empty<AiChartOverlay>(), [panel], Array.Empty<AiChartMarker>(),
            Array.Empty<AiChartDrawing>(), cancellationToken, nativeGranville: signals);
    }

    /// <summary>Internal opt-in for the registered Kagi time-series price overlay on an ordinary chart.</summary>
    internal static AiChartImageResult RenderNativeKagi(
        AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, IResourceBudgetCoordinator budget,
        CancellationToken cancellationToken = default)
        => RenderNativeBlockPriceOverlay(IndicatorType.Kagi, request, profile, domain, input, setting, budget, cancellationToken);

    /// <summary>Internal opt-in for the registered fixed-size Renko time-series overlay, not the primary chart.</summary>
    internal static AiChartImageResult RenderNativeRenko(
        AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, IResourceBudgetCoordinator budget,
        CancellationToken cancellationToken = default)
        => RenderNativeBlockPriceOverlay(IndicatorType.Renko, request, profile, domain, input, setting, budget, cancellationToken);

    /// <summary>Internal opt-in for the registered fixed-box Point and Figure time-series overlay, without primary X/O rendering.</summary>
    internal static AiChartImageResult RenderNativePointAndFigure(
        AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, IResourceBudgetCoordinator budget,
        CancellationToken cancellationToken = default)
        => RenderNativeBlockPriceOverlay(IndicatorType.PointAndFigure, request, profile, domain, input, setting, budget, cancellationToken);

    /// <summary>Internal opt-in for the registered Three Line Break overlay on a time-price panel.</summary>
    internal static AiChartImageResult RenderNativeThreeLineBreak(
        AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, IResourceBudgetCoordinator budget,
        CancellationToken cancellationToken = default)
        => RenderNativeBlockPriceOverlay(IndicatorType.ThreeLineBreak, request, profile, domain, input, setting, budget, cancellationToken);

    /// <summary>Internal Kagi crop from a single immutable causal authority, not from a caller's prebuilt chart.</summary>
    internal static AiChartImageResult RenderNativeKagiWithHistory(
        AiChartImageRequest template, ChartRenderProfile profile, NativeKagiHistory history,
        CoreIndicatorSettings setting, IResourceBudgetCoordinator budget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();
        profile.ThrowIfDisposed();
        AiChartLayoutOptions options = template.LayoutOptions ?? new();
        if (template.TypedSeries is not null || template.Candles is not { Count: 0 }
            || !AllowsNativeBlockPriceOptions(template, profile, options))
            throw NativeIndicatorGeometryRenderer.Refuse("Unconnected chart or competing candle source for the Kagi history overlay.");

        using NativeKagiHistoryImage prepared = NativeIndicatorGeometryRenderer.PrepareKagiHistory(
            history, setting, budget, cancellationToken);
        return RenderBoundNativeBlockPrice(template, profile, options, prepared.Typed, prepared.Overlay, cancellationToken);
    }

    private static AiChartImageResult RenderNativeBlockPriceOverlay(
        IndicatorType type, AiChartImageRequest request, ChartRenderProfile profile, NativeGeometryDomain domain,
        NativeGeometryInput input, CoreIndicatorSettings setting, IResourceBudgetCoordinator budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(profile);
        cancellationToken.ThrowIfCancellationRequested();
        profile.ThrowIfDisposed();
        AiChartLayoutOptions options = request.LayoutOptions ?? new();
        if (request.TypedSeries is not { Metadata.EffectiveParameters:
                { ChartType: ChartType.Candlestick, AxisKind: ChartRenderAxisKind.Time } } typed
            || !AllowsNativeBlockPriceOptions(request, profile, options))
            throw NativeIndicatorGeometryRenderer.Refuse($"Unconnected chart or {type} price-panel combination.");

        using NativeBlockPriceGeometry overlay = NativeIndicatorGeometryRenderer.PrepareBlockPriceOverlay(
            type, typed, domain, input, setting, budget, cancellationToken);
        return RenderBoundNativeBlockPrice(request, profile, options, typed, overlay, cancellationToken);
    }

    private static bool AllowsNativeBlockPriceOptions(AiChartImageRequest request, ChartRenderProfile profile, AiChartLayoutOptions options)
        => string.Equals(profile.StyleName, ChartRenderProfile.UserSettingsStyleName, StringComparison.Ordinal)
            && request.PriceScale == PriceScaleType.Linear && !request.IncludeVolume
            && options.Preset is null && !options.IsCompact(request.WidthPx, request.HeightPx)
            && options.Normalization == ChartNormalizationMode.None
            && options.Baseline is not { Mode: not AiChartBaselineMode.Off }
            && request.Overlays is not { Count: > 0 } && request.Oscillators is not { Count: > 0 }
            && request.Markers is not { Count: > 0 } && request.Drawings is not { Count: > 0 };

    private static AiChartImageResult RenderBoundNativeBlockPrice(AiChartImageRequest request, ChartRenderProfile profile,
        AiChartLayoutOptions options, ChartTypeSeries typed, NativeBlockPriceGeometry overlay, CancellationToken cancellationToken)
        => RenderExtended(request with { Candles = typed.Candles, TypedSeries = typed }, profile,
            options with { SeriesType = AiChartPrimarySeriesType.Candlestick }, typed.Candles,
            Array.Empty<AiChartOverlay>(), Array.Empty<AiChartOscillator>(), Array.Empty<AiChartMarker>(),
            Array.Empty<AiChartDrawing>(), cancellationToken, nativeBlockPrice: overlay);

    private static AiChartImageResult RenderLegacyStandard(
        AiChartImageRequest request,
        ChartRenderProfile profile,
        IReadOnlyList<CandleData> candles,
        IReadOnlyList<AiChartOverlay> overlays,
        IReadOnlyList<AiChartOscillator> oscillators,
        IReadOnlyList<AiChartMarker> markers,
        IReadOnlyList<AiChartDrawing> drawings,
        CancellationToken cancellationToken,
        Func<SKSurface, byte[]>? encoder)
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

        ValidateHorizontalLines(
            request.HorizontalLines,
            AiChartPrimarySeriesType.Candlestick,
            ChartNormalizationMode.None,
            chartType: null,
            request.PriceScale,
            hasRawPercent: false,
            hasManualBounds: false);
        bool hasExpandBounds = TryGetExpandRangeBounds(request.HorizontalLines, out decimal expandMin, out decimal expandMax);
        (decimal priceMin, decimal priceMax) = AiChartPriceRange.Compute(
            candles,
            overlayValueSeries,
            pricePanel.HeightPx,
            extraMin: hasExpandBounds ? expandMin : null,
            extraMax: hasExpandBounds ? expandMax : null);
        var priceTransform = new AiChartPlotTransform(layout.PlotLeftPx, pricePanel.TopPx, layout.PlotWidthPx, pricePanel.HeightPx, priceMin, priceMax, candles.Count);

        AiChartPanelRect? volumePanel = request.IncludeVolume ? layout.Panels[1] : null;
        (decimal volumeMin, decimal volumeMax) = AiChartPriceRange.ComputeVolume(candles);
        AiChartPlotTransform? volumeTransform = volumePanel is { } vp
            ? new AiChartPlotTransform(layout.PlotLeftPx, vp.TopPx, layout.PlotWidthPx, vp.HeightPx, volumeMin, volumeMax, candles.Count)
            : null;
        IReadOnlyList<AiChartStyledLine> volumeLines = ResolveVolumeLines(profile.SeriesAssigner, request.VolumeLines);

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
            DrawVolumeLines(canvas, volume, volumeTransform, volumeMax, volumeLines, bars, useSubpixel: false);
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
        IReadOnlyList<AiChartDrawingPlacement> placements = DrawGroupedSaved(
            canvas,
            pricePanel,
            priceTransform,
            drawings,
            palette.SavedDrawing.ToSKColor(),
            cancellationToken, candles, request.PriceScale);
        IReadOnlyList<AiChartHorizontalLinePlacement>? horizontalLinePlacements = DrawHorizontalLines(
            canvas,
            palette,
            profile.TextPolicy,
            layout,
            pricePanel,
            priceTransform,
            priceMin,
            priceMax,
            request.PriceScale,
            request.HorizontalLines,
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

        List<AiChartLegendEntry> legend = BuildLegendEntries(overlayLines, oscillatorPanels, volumeLines);
        int legendDrawn = DrawLegend(canvas, palette, profile.TextPolicy, layout, legend);
        DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, priceTransform, volumePanel, volumeMax, oscillatorPanels, bars, dateIndices, standaloneKind: null);

        byte[] png = encoder is null ? EncodeSurfaceToPng(surface) : encoder(surface);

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
        return new AiChartImageResult(png, request.WidthPx, request.HeightPx, axes, panels, bars, legend, legendDrawn, drawings.Count > 0 ? placements : null, warnings, HorizontalLines: horizontalLinePlacements);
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
        CancellationToken cancellationToken,
        ChartPresentationContract? presentation = null,
        SavedObjectImageContext? savedObjects = null,
        NativeVolumeGeometry? nativeVolume = null,
        NativeGranvilleGeometry? nativeGranville = null,
        NativeBlockPriceGeometry? nativeBlockPrice = null,
        Func<SKSurface, byte[]>? encoder = null)
    {
        ValidateExtendedOptions(request, profile, layoutOptions, overlays, oscillators, markers, drawings);

        int effectiveHeaderHeightPx = layoutOptions.IncludeHeader
            ? profile.HeaderRenderer.HeaderHeightPx
            : 0;

        ValidateRequest(request, candles.Count, overlays, oscillators, markers, drawings, effectiveHeaderHeightPx, layoutOptions);

        List<string>? warnings = null;
        if (presentation is null && request.PriceScale != PriceScaleType.Linear)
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
                cancellationToken,
                encoder);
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
                cancellationToken,
                presentation,
                savedObjects,
                encoder: encoder);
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
            cancellationToken,
            presentation,
            savedObjects,
            nativeVolume,
            nativeGranville,
            nativeBlockPrice,
            encoder);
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
        CancellationToken cancellationToken,
        ChartPresentationContract? presentation,
        SavedObjectImageContext? savedObjects,
        Func<SKSurface, byte[]>? encoder)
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
                cancellationToken,
                presentation,
                savedObjects,
                encoder: encoder);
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
        CancellationToken cancellationToken,
        ChartPresentationContract? presentation = null,
        SavedObjectImageContext? savedObjects = null,
        NativeVolumeGeometry? nativeVolume = null,
        NativeGranvilleGeometry? nativeGranville = null,
        NativeBlockPriceGeometry? nativeBlockPrice = null,
        Func<SKSurface, byte[]>? encoder = null)
    {
        AiChartPanelRect pricePanel = layout.PricePanel;
        PriceScaleType effectivePriceScale = presentation?.ExplicitPriceScale ?? request.PriceScale;
        ValidateHorizontalLines(
            request.HorizontalLines,
            layoutOptions.SeriesType,
            layoutOptions.Normalization,
            request.TypedSeries?.Metadata.EffectiveParameters.ChartType ?? presentation?.Chart.ChartType,
            effectivePriceScale,
            presentation?.RawPercentReference is not null,
            presentation?.Options.ManualBounds is not null);
        decimal logSourceMin = decimal.MaxValue;
        decimal logSourceMax = decimal.MinValue;
        if (presentation?.ExplicitPriceScale == PriceScaleType.Log)
        {
            if (presentation.Chart.ChartType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.Dot or ChartType.OHLCBar or ChartType.Invisible)
            {
                // These positions and automatic bounds consume the actual displayed OHLC,
                // which for Heikin-Ashi has already been converted before slicing by the builder.
                // Dot and Invisible still consume OHLC here even without a candle glyph.
                Span<decimal?> prices = stackalloc decimal?[4];
                for (int i = 0; i < candles.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CandleData candle = candles[i];
                    prices[0] = candle.Open;
                    prices[1] = candle.High;
                    prices[2] = candle.Low;
                    prices[3] = candle.Close;
                    presentation.ValidatePriceDomain(prices);
                    logSourceMin = Math.Min(logSourceMin, candle.Low);
                    logSourceMax = Math.Max(logSourceMax, candle.High);
                }
            }
            else
            {
                (logSourceMin, logSourceMax) = ValidateLogCloseValues(presentation, seriesValues, cancellationToken);
            }

            if (resolvedBaseline is { } baseline)
            {
                presentation.ValidatePriceDomain([baseline]);
                logSourceMin = Math.Min(logSourceMin, baseline);
                logSourceMax = Math.Max(logSourceMax, baseline);
            }

            if (TryGetExpandRangeBounds(request.HorizontalLines, out decimal logExpandMin, out decimal logExpandMax))
            {
                logSourceMin = Math.Min(logSourceMin, logExpandMin);
                logSourceMax = Math.Max(logSourceMax, logExpandMax);
            }
        }

        IReadOnlyList<AiChartStyledLine> overlayLines = profile.SeriesAssigner.AssignOverlays(overlays);
        var overlayValueSeries = new List<IReadOnlyList<decimal?>>(overlayLines.Count);
        for (int i = 0; i < overlayLines.Count; i++)
        {
            overlayValueSeries.Add(overlayLines[i].Values);
        }
        if (nativeBlockPrice is { } blockRange)
        {
            overlayValueSeries.Add(blockRange.Close);
            overlayValueSeries.Add(blockRange.Reversal);
            if (blockRange.Update is { } updates)
                overlayValueSeries.Add(updates);
        }

        bool hasExpandBounds = TryGetExpandRangeBounds(request.HorizontalLines, out decimal expandMin, out decimal expandMax);
        bool usesCloseRange = layoutOptions.SeriesType is AiChartPrimarySeriesType.CloseLine or AiChartPrimarySeriesType.CloseArea;
        (decimal priceMin, decimal priceMax) = presentation?.Options.ManualBounds is { } manual
            ? (manual.Min, manual.Max)
            : presentation?.ExplicitPriceScale == PriceScaleType.Log
            ? ResolveTypedAutoLogRange(logSourceMin, logSourceMax, pricePanel.HeightPx,
                isCompact && usesCloseRange ? layoutOptions.CompactVerticalPaddingPercent : null)
            : usesCloseRange
            ? AiChartPriceRange.ComputeSeriesRange(
                seriesValues,
                resolvedBaseline,
                isCompact,
                layoutOptions.CompactVerticalPaddingPercent,
                pricePanel.HeightPx,
                overlaySeries: layoutOptions.Normalization == ChartNormalizationMode.None ? overlayValueSeries : null,
                extraMin: hasExpandBounds && layoutOptions.Normalization == ChartNormalizationMode.None ? expandMin : null,
                extraMax: hasExpandBounds && layoutOptions.Normalization == ChartNormalizationMode.None ? expandMax : null)
            : AiChartPriceRange.Compute(
                candles,
                overlayValueSeries,
                pricePanel.HeightPx,
                extraMin: hasExpandBounds ? expandMin : null,
                extraMax: hasExpandBounds ? expandMax : null);

        if (request.TypedSeries?.Metadata is { EffectiveParameters.ChartType: ChartType.PointAndFigure, EffectiveSize: { } boxSize })
        {
            // A box occupies the whole interval from the snapped price to price + boxSize.
            // Reuse the GUI range calculator so correcting its center does not clip the top box.
            var pnfRange = new PnfPriceRangeCalculator(boxSize);
            for (int i = 0; i < candles.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CandleData c = candles[i];
                (decimal high, decimal low) = pnfRange.GetPriceRange(new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));
                priceMin = Math.Min(priceMin, low);
                priceMax = Math.Max(priceMax, high);
            }
        }
        if (request.TypedSeries?.XYBounds is { } xy && xy.MaxPrice > xy.MinPrice)
        {
            (priceMin, priceMax) = (xy.MinPrice, xy.MaxPrice);
            if (TryGetExpandRangeBounds(request.HorizontalLines, out decimal xyExpandMin, out decimal xyExpandMax)
                && (xyExpandMin < priceMin || xyExpandMax > priceMax))
            {
                (priceMin, priceMax) = AiChartPriceRange.ExpandRangeWithPadding(
                    Math.Min(priceMin, xyExpandMin),
                    Math.Max(priceMax, xyExpandMax),
                    pricePanel.HeightPx,
                    isCompact,
                    layoutOptions.CompactVerticalPaddingPercent);
            }
        }
        if (request.TypedSeries?.Comparison is { } comparison)
            (priceMin, priceMax) = AiChartPriceRange.ComputeOscillator(
                comparison.Series.Values.Select(x => (IReadOnlyList<decimal?>)x.Values).ToArray(),
                null, null, false, null);

        bool clipManualOhlcLog = false;
        if (presentation?.ExplicitPriceScale == PriceScaleType.Log)
        {
            presentation.ValidatePriceDomain([priceMin, priceMax]);
            bool canClip = presentation.Options.ManualBounds is not null
                && presentation.Chart is { ChartType: ChartType.OHLCBar, AxisKind: ChartRenderAxisKind.Time };
            // Keep every other path's existing restriction. Only the OHLCBar
            // manual geometry stage can represent the whole unclamped interval.
            bool requiresInRangeOhlc = presentation.Chart.ChartType is ChartType.Candlestick or ChartType.HeikinAshi or ChartType.OHLCBar or ChartType.Invisible;
            bool usesBars = requiresInRangeOhlc || presentation.Chart.ChartType == ChartType.Dot;
            int pointCount = usesBars ? candles.Count : seriesValues.Length;
            for (int i = 0; i < pointCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool outside = usesBars
                    ? requiresInRangeOhlc
                        ? IsOutside(candles[i].Open) || IsOutside(candles[i].High)
                            || IsOutside(candles[i].Low) || IsOutside(candles[i].Close)
                        : IsOutside(candles[i].Close)
                    : IsOutside(seriesValues[i]);
                if (outside)
                {
                    if (!canClip)
                        throw new NotSupportedException($"Clipping a logarithmic {presentation.Chart.ChartType} beyond its price bounds is not connected.");
                    clipManualOhlcLog = true;
                    break; // All consumed source prices were checked before resolving bounds.
                }
            }

            bool IsOutside(decimal value) => value < priceMin || value > priceMax;
            if (resolvedBaseline is { } baseline && (baseline < priceMin || baseline > priceMax))
                throw new NotSupportedException("Clipping a logarithmic Area baseline beyond its price bounds is not connected.");
        }

        var priceTransform = new AiChartPlotTransform(layout.PlotLeftPx, pricePanel.TopPx, layout.PlotWidthPx,
            pricePanel.HeightPx, priceMin, priceMax, candles.Count, presentation?.ExplicitPriceScale);
        bool rawPercent = presentation?.RawPercentReference is not null;
        Span<(int Row, decimal Value)> resolvedPriceTicks = stackalloc (int, decimal)[
            (presentation?.ExplicitPriceScale == PriceScaleType.Log || rawPercent) && layout.IncludePriceAxis
                ? AiChartImageStyle.PriceTickFractions.Count : 0];
        try
        {
            // Resolve the exact used main-axis labels before creating the raster.
            for (int i = 0; i < resolvedPriceTicks.Length; i++)
            {
                var (row, value) = ResolvePriceTick(pricePanel, priceTransform, i);
                resolvedPriceTicks[i] = (row, rawPercent ? presentation!.RawPercentAt(value) : value);
            }
        }
        catch (OverflowException) when (rawPercent)
        {
            throw new AiChartRenderException(AiChartRenderException.InvalidBaseValueCode,
                "A raw Percent axis label is outside the Decimal range for the first displayed close.");
        }
        catch (OverflowException error)
        {
            throw new ArgumentException("The logarithmic price bounds cannot be converted for the price labels.", nameof(presentation), error);
        }

        if (nativeVolume.HasValue && request.VolumeLines is { Count: > 0 })
        {
            throw new ArgumentException("VolumeLines cannot be combined with native volume geometry.", nameof(request));
        }

        AiChartPanelRect? volumePanel = request.IncludeVolume ? layout.Panels[1] : null;
        (decimal volumeMin, decimal volumeMax) = nativeVolume is { } configuredVolume
            ? (configuredVolume.Min, configuredVolume.Max)
            : AiChartPriceRange.ComputeVolume(candles);
        AiChartPlotTransform? volumeTransform = volumePanel is { } vp
            ? new AiChartPlotTransform(layout.PlotLeftPx, vp.TopPx, layout.PlotWidthPx, vp.HeightPx, volumeMin, volumeMax, candles.Count)
            : null;
        IReadOnlyList<AiChartStyledLine> volumeLines = ResolveVolumeLines(profile.SeriesAssigner, request.VolumeLines);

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
            : Positions(candles, priceTransform, clipManualOhlcLog);
        if (request.TypedSeries is { } mapped)
        {
            for (int i = 0; i < bars.Count; i++)
            {
                double x = mapped.HorizontalValues is { } xyValues
                    ? TypedPrimarySeriesRenderer.ProjectVolume(xyValues[i], mapped, priceTransform)
                    : TypedPrimarySeriesRenderer.ProjectIndex(i, mapped, priceTransform);
                bars[i] = bars[i] with { XPx = AiChartPlotTransform.Snap(x) };
            }
        }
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
            if (nativeVolume is { } native)
                NativeIndicatorGeometryRenderer.DrawVolume(canvas, candles, volumeTransform, volume, native, cancellationToken);
            else
            {
                DrawVolume(canvas, fill, palette, candles, volumeTransform, volume, bars, bodyWidth);
                DrawVolumeLines(canvas, volume, volumeTransform, volumeMax, volumeLines, bars, useSubpixel);
            }
        }

        for (int i = 0; i < overlays.Count; i++)
        {
            if (overlays[i].Cloud is { } cloud)
            {
                DrawCloud(canvas, palette, pricePanel, priceTransform, cloud, bars, useSubpixel);
            }
        }

        ChartType? typedType = request.TypedSeries?.Metadata.EffectiveParameters.ChartType;
        IPrimarySeriesRenderer primaryRenderer = typedType is null or ChartType.Candlestick or ChartType.HeikinAshi or ChartType.Line or ChartType.Area
            ? SelectPrimaryRenderer(layoutOptions.SeriesType, resolvedBaseline)
            : TypedPrimarySeriesRenderer.Instance;
        var primaryContext = new PrimarySeriesRenderContext
        {
            Candles = candles,
            SeriesValues = seriesValues,
            Bars = clipManualOhlcLog ? new ManualLogOhlcPaintBars(bars, candles, pricePanel, priceMin, priceMax) : bars,
            Panel = pricePanel,
            Transform = priceTransform,
            Palette = palette,
            FillPaint = fill,
            BodyWidthPx = bodyWidth,
            SeriesType = layoutOptions.SeriesType,
            UseSubpixelX = useSubpixel,
            ExplicitInvertedCandlestick = typedType == ChartType.Candlestick && presentation?.ExplicitPriceScale == PriceScaleType.Inverted,
            ResolvedBaseline = resolvedBaseline,
            BaselineOptions = layoutOptions.Baseline,
            TypedSeries = request.TypedSeries,
            CancellationToken = cancellationToken,
        };
        if (presentation?.Options.ManualBounds is not null)
        {
            canvas.Save();
            try
            {
                canvas.ClipRect(new SKRect(layout.PlotLeftPx, pricePanel.TopPx, layout.PlotRightPx, pricePanel.BottomPx));
                primaryRenderer.Draw(canvas, primaryContext);
            }
            finally
            {
                canvas.Restore();
            }
        }
        else
        {
            primaryRenderer.Draw(canvas, primaryContext);
        }
        cancellationToken.ThrowIfCancellationRequested();

        DrawLines(canvas, pricePanel, priceTransform, overlayLines, bars, useSubpixel);
        if (nativeBlockPrice is { } block)
            NativeIndicatorGeometryRenderer.DrawBlockPriceOverlay(canvas, priceTransform, pricePanel, block, cancellationToken);
        IReadOnlyList<AiChartDrawingPlacement> placements;
        if (savedObjects is null)
        {
            placements = DrawGroupedSaved(
                canvas,
                pricePanel,
                priceTransform,
                drawings,
                palette.SavedDrawing.ToSKColor(),
                cancellationToken, candles, request.PriceScale);
        }
        else
        {
            savedObjects.Report = AiChartSavedDrawingRenderer.DrawSavedStyles(
                canvas, pricePanel, priceTransform, savedObjects.Request, cancellationToken);
            placements = Array.Empty<AiChartDrawingPlacement>();
        }
        IReadOnlyList<AiChartHorizontalLinePlacement>? horizontalLinePlacements = DrawHorizontalLines(
            canvas,
            palette,
            profile.TextPolicy,
            layout,
            pricePanel,
            priceTransform,
            priceMin,
            priceMax,
            presentation?.ExplicitPriceScale ?? PriceScaleType.Linear,
            request.HorizontalLines,
            cancellationToken);
        DrawMarkers(canvas, palette, pricePanel, bars, markers);

        for (int i = 0; i < oscillatorPanels.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            OscillatorPanel panel = oscillatorPanels[i];
            if (nativeGranville is not null)
            {
                NativeIndicatorGeometryRenderer.DrawGranville(canvas, panel.Transform, panel.Rect, nativeGranville, cancellationToken);
                continue;
            }
            if (panel.Oscillator.HistogramValues is { } histogram)
            {
                DrawHistogram(canvas, fill, palette, panel, histogram, bars, bodyWidth);
            }

            DrawLines(canvas, panel.Rect, panel.Transform, panel.Lines, bars, useSubpixel);
        }

        List<AiChartLegendEntry> legend = BuildLegendEntries(overlayLines, oscillatorPanels, volumeLines);
        int legendDrawn = layout.IncludeLegend
            ? DrawLegend(canvas, palette, profile.TextPolicy, layout, legend)
            : 0;

        if (layout.IncludePriceAxis || layout.IncludeTimeAxis)
        {
            DrawAxisLabels(canvas, palette, profile.TextPolicy, layout, priceTransform, volumePanel, volumeMax,
                oscillatorPanels, bars, dateIndices, standaloneKind: null, resolvedPriceTicks, rawPercent,
                nativeVolumeTransform: nativeVolume.HasValue ? volumeTransform : null);
        }

        if (clipManualOhlcLog || savedObjects is not null || nativeVolume.HasValue || nativeGranville is not null || nativeBlockPrice is not null)
            cancellationToken.ThrowIfCancellationRequested();
        byte[] png = encoder is null ? EncodeSurfaceToPng(surface) : encoder(surface);
        if (clipManualOhlcLog || nativeVolume.HasValue || nativeGranville is not null || nativeBlockPrice is not null)
            cancellationToken.ThrowIfCancellationRequested();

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

        ChartImageSeriesMetadata? typedMetadata = request.TypedSeries?.Metadata;
        if (typedMetadata is not null)
        {
            var mapping = new ChartImageElementSource[bars.Count];
            for (int i = 0; i < mapping.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                mapping[i] = typedMetadata.Sources[i] with { XPx = bars[i].XPx, YPx = bars[i].CloseYPx };
            }
            typedMetadata = typedMetadata with { Sources = Array.AsReadOnly(mapping) };
        }

        var axes = new AiChartAxes(
            priceMin,
            priceMax,
            layout.PlotLeftPx,
            layout.PlotRightPx,
            pricePanel.TopPx,
            pricePanel.BottomPx,
            typedMetadata?.HasUniformX == false ? 0 : AiChartPlotTransform.Snap(priceTransform.BarSpacingPx),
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
            resolvedBaseline,
            typedMetadata,
            HorizontalLines: horizontalLinePlacements);
    }

    private static (decimal Min, decimal Max) ValidateLogCloseValues(
        ChartPresentationContract presentation, ReadOnlySpan<decimal> seriesValues, CancellationToken cancellationToken)
    {
        decimal min = decimal.MaxValue;
        decimal max = decimal.MinValue;
        decimal?[] scratch = ArrayPool<decimal?>.Shared.Rent(seriesValues.Length);
        try
        {
            for (int i = 0; i < seriesValues.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                decimal value = seriesValues[i];
                scratch[i] = value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
            presentation.ValidatePriceDomain(scratch.AsSpan(0, seriesValues.Length));
        }
        finally
        {
            ArrayPool<decimal?>.Shared.Return(scratch);
        }

        return (min, max);
    }

    private static (decimal Min, decimal Max) ResolveTypedAutoLogRange(
        decimal sourceMin, decimal sourceMax, int heightPx, decimal? compactPaddingPercent)
    {
        double logMin = Math.Log((double)sourceMin);
        double logMax = Math.Log((double)sourceMax);
        if (!(logMax > logMin))
        {
            throw new ArgumentException("The automatic logarithmic price bounds must be positive, finite and ordered.");
        }

        // The compact edge fraction is measured against the final padded extent;
        // retain its existing fraction of the unpadded span, not a new margin.
        decimal paddingPx = AiChartImageStyle.PricePaddingPx;
        if (compactPaddingPercent is { } percent)
        {
            decimal ratio = percent / 100m;
            paddingPx = Math.Max(1, heightPx) * ratio / (1m - 2m * ratio);
        }

        (double minLog, double maxLog) = ApplyLogSpacePadding(
            logMin, logMax, logMax - logMin, heightPx, paddingPx, paddingPx);
        decimal? min = paddingPx == 0m ? sourceMin : IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(minLog));
        decimal? max = paddingPx == 0m ? sourceMax : IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(maxLog));
        if (min is not > 0m || max is not > 0m || max <= min)
        {
            throw new ArgumentException("The automatic logarithmic price bounds must be positive, finite and ordered.");
        }

        return (min.Value, max.Value);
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
        CancellationToken cancellationToken,
        Func<SKSurface, byte[]>? encoder)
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

        byte[] png = encoder is null ? EncodeSurfaceToPng(surface) : encoder(surface);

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
        return ChartImageEncodingService.TryEncode(image, ImageExportFormat.Png, AiChartImageStyle.PngQuality)
            ?? throw new InvalidOperationException("SkiaSharp could not encode the rendered image as PNG.");
    }

    private static List<AiChartLegendEntry> BuildLegendEntries(
        IReadOnlyList<AiChartStyledLine> overlayLines,
        IReadOnlyList<OscillatorPanel> oscillatorPanels,
        IReadOnlyList<AiChartStyledLine>? volumeLines = null)
    {
        int volumeLegendCount = volumeLines?.Count ?? 0;
        int totalLegendCount = overlayLines.Count + volumeLegendCount;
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

        if (volumeLines is not null)
        {
            for (int i = 0; i < volumeLines.Count; i++)
            {
                AiChartStyledLine line = volumeLines[i];
                legend.Add(new AiChartLegendEntry(line.Label, line.ColorHex, line.LineStyle, line.WidthPx, line.Shape));
            }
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

        if (request.VolumeLines is { Count: > 0 }
            && !AiChartVolumeLinePolicy.TryValidateRendererCompatibility(
                layoutOptions?.SeriesType ?? AiChartPrimarySeriesType.Candlestick,
                layoutOptions?.Preset,
                request.TypedSeries?.Metadata.EffectiveParameters.ChartType,
                hasNativeVolume: false,
                out string? volumeLineModeError))
        {
            throw new ArgumentException(volumeLineModeError, nameof(request));
        }

        AiChartVolumeLinePolicy.ValidateVolumeLines(request.VolumeLines, request.IncludeVolume, oscillators.Count, barCount);

        ValidateHorizontalLines(
            request.HorizontalLines,
            layoutOptions?.SeriesType ?? AiChartPrimarySeriesType.Candlestick,
            layoutOptions?.Normalization ?? ChartNormalizationMode.None,
            request.TypedSeries?.Metadata.EffectiveParameters.ChartType,
            request.PriceScale,
            hasRawPercent: false,
            hasManualBounds: false);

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
            if (drawing.Kind == AiChartDrawingKind.Declaration)
            {
                if (drawing.Declaration is not { } d || drawing.Points.Count != d.Controls.Count ||
                    d.Path is { } path && !StockAnalyzer.Core.Drawing.VectorPathValidator.Validate(path,request.PriceScale).IsValid)
                    throw new ArgumentException("Invalid declared drawing or price-scale transform.",nameof(request));
            }
            else if (drawing.Declaration is not null)
                throw new ArgumentException("Drawing kind and declaration differ.",nameof(request));
            int needed = drawing.Kind switch
            {
                AiChartDrawingKind.HorizontalLine or AiChartDrawingKind.VerticalLine => 1,
                AiChartDrawingKind.TrendLine or AiChartDrawingKind.Ray => 2,
                AiChartDrawingKind.ParallelChannel => 3,
                AiChartDrawingKind.Declaration => drawing.Declaration!.Controls.Count,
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

    private static List<AiChartBarPosition> Positions(
        IReadOnlyList<CandleData> candles, AiChartPlotTransform transform, bool unclampedLog = false)
    {
        var bars = new List<AiChartBarPosition>(candles.Count);
        for (int i = 0; i < candles.Count; i++)
        {
            CandleData c = candles[i];
            bars.Add(new AiChartBarPosition(
                i, c.Timestamp, AiChartPlotTransform.Snap(transform.CenterXPx(i)),
                Project(c.Open), Project(c.High), Project(c.Low), Project(c.Close)));
        }

        return bars;

        double Project(decimal price) => AiChartPlotTransform.Snap(unclampedLog ? transform.UnclampedLogYPx(price) : transform.YPx(price));
    }

    /// <summary>Paint-only OHLC endpoints. The existing renderer reads one bar per position; this view retains no copies.</summary>
    private sealed class ManualLogOhlcPaintBars(IReadOnlyList<AiChartBarPosition> raw, IReadOnlyList<CandleData> candles,
        AiChartPanelRect panel, decimal min, decimal max) : IReadOnlyList<AiChartBarPosition>
    {
        // At least two pixels outside the hard clip, even for a one-pixel panel.
        // This leaves no antialias footprint from the existing one-pixel stroke.
        private readonly double _above = panel.TopPx - 2d * panel.HeightPx;
        private readonly double _below = panel.BottomPx + 2d * panel.HeightPx;

        public int Count => raw.Count;

        public AiChartBarPosition this[int index]
        {
            get
            {
                var bar = raw[index];
                var c = candles[index];
                if (Inside(c.Open) && Inside(c.High) && Inside(c.Low) && Inside(c.Close))
                    return bar;

                double high, low;
                if (c.High > max && c.Low > max)
                    high = low = _above; // No intersection, including the stroke.
                else if (c.High < min && c.Low < min)
                    high = low = _below;
                else
                {
                    high = StemEndpoint(c.High, bar.HighYPx);
                    low = StemEndpoint(c.Low, bar.LowYPx);
                }

                return bar with
                {
                    OpenYPx = Tick(c.Open, bar.OpenYPx),
                    HighYPx = high,
                    LowYPx = low,
                    CloseYPx = Tick(c.Close, bar.CloseYPx),
                };
            }
        }

        private bool Inside(decimal price) => price >= min && price <= max;
        private double Tick(decimal price, double y) => price > max ? _above : price < min ? _below : y;
        private double StemEndpoint(decimal price, double y) => price > max ? panel.TopPx : price < min ? panel.BottomPx : y;

        public IEnumerator<AiChartBarPosition> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
                yield return this[i];
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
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
        IReadOnlyList<int> dateIndices,
        AiChartPlotTransform? comparisonDateTransform = null)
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
            double timeX = comparisonDateTransform is null
                ? bars[index].XPx : AiChartPlotTransform.Snap(comparisonDateTransform.CenterXPx(index));
            FillRect(canvas, fill, AiChartPlotTransform.PixelOf(timeX), top, AiChartImageStyle.GridWidthPx, bottom - top, grid);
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
            DrawUnclippedLineCore(canvas, transform, strokePaint, dotPaint, path, lines[l], bars, useSubpixel);
        }

        canvas.Restore();
    }

    private static void DrawUnclippedLineCore(
        SKCanvas canvas,
        AiChartPlotTransform transform,
        SKPaint strokePaint,
        SKPaint dotPaint,
        SKPath path,
        AiChartStyledLine line,
        IReadOnlyList<AiChartBarPosition> bars,
        bool useSubpixel)
    {
        SKColor lineColor = AiChartImageStyle.Color(line.ColorHex);
        if (line.Shape == AiChartLineShape.Dots)
        {
            DrawDots(canvas, dotPaint, transform, line, lineColor, bars, useSubpixel);
            return;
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

    private static IReadOnlyList<AiChartStyledLine> ResolveVolumeLines(
        ISeriesStyleAssigner assigner,
        IReadOnlyList<AiChartOscillator>? volumeLines)
    {
        if (volumeLines is null || volumeLines.Count == 0)
        {
            return Array.Empty<AiChartStyledLine>();
        }

        if (assigner is AiRecognitionSeriesStyleAssigner aiAssigner)
        {
            return aiAssigner.AssignVolumeLines(volumeLines);
        }

        if (assigner is UserSettingsSeriesStyleAssigner userAssigner)
        {
            return userAssigner.AssignVolumeLines(volumeLines);
        }

        var lines = new List<AiChartStyledLine>(volumeLines.Count);
        for (int i = 0; i < volumeLines.Count; i++)
        {
            IReadOnlyList<AiChartStyledLine> single = assigner.AssignOscillator(volumeLines[i]);
            AiChartLineStyle pattern = AiChartImageStyle.LinePatterns[i % AiChartImageStyle.LinePatterns.Count];
            for (int s = 0; s < single.Count; s++)
            {
                lines.Add(single[s] with { LineStyle = pattern });
            }
        }

        return lines;
    }

    private static void DrawVolumeLines(
        SKCanvas canvas,
        AiChartPanelRect panel,
        AiChartPlotTransform transform,
        decimal volumeMax,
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

        try
        {
            for (int l = 0; l < lines.Count; l++)
            {
                AiChartStyledLine line = lines[l];
                bool hasAbove = false;
                for (int i = 0; i < line.Values.Count; i++)
                {
                    if (line.Values[i] is { } v && v > volumeMax)
                    {
                        hasAbove = true;
                        break;
                    }
                }

                if (!hasAbove)
                {
                    DrawUnclippedLineCore(canvas, transform, strokePaint, dotPaint, path, line, bars, useSubpixel);
                    continue;
                }

                DrawClippedVolumeLineCore(canvas, transform, volumeMax, strokePaint, dotPaint, path, line, bars, useSubpixel);
            }
        }
        finally
        {
            canvas.Restore();
        }
    }

    /// <summary>
    /// Volume-only clipping helper that discards geometry strictly above <paramref name="volumeMax"/> before projecting
    /// coordinates and retains the inside portion of crossing segments to the exact value-axis intersection.
    /// </summary>
    private static void DrawClippedVolumeLineCore(
        SKCanvas canvas,
        AiChartPlotTransform transform,
        decimal volumeMax,
        SKPaint strokePaint,
        SKPaint dotPaint,
        SKPath path,
        AiChartStyledLine line,
        IReadOnlyList<AiChartBarPosition> bars,
        bool useSubpixel)
    {
        static float PointX(int index, AiChartPlotTransform transform, IReadOnlyList<AiChartBarPosition> bars, bool useSubpixel)
            => useSubpixel
                ? transform.SubpixelXPx(index)
                : AiChartPlotTransform.PixelOf(bars[index].XPx) + AiChartImageStyle.PixelCentreOffsetPx;

        static float PointY(decimal value, AiChartPlotTransform transform, bool useSubpixel)
            => useSubpixel
                ? transform.SubpixelYPx(value)
                : AiChartPlotTransform.PixelOf(AiChartPlotTransform.Snap(transform.YPx(value))) + AiChartImageStyle.PixelCentreOffsetPx;

        float yAxisMax = PointY(volumeMax, transform, useSubpixel);
        SKColor lineColor = AiChartImageStyle.Color(line.ColorHex);
        strokePaint.Color = lineColor;
        strokePaint.StrokeWidth = line.WidthPx;
        strokePaint.StrokeCap = line.LineStyle == AiChartLineStyle.Solid ? SKStrokeCap.Round : SKStrokeCap.Butt;
        dotPaint.Color = lineColor;

        path.Rewind();
        using SKPathEffect? effect = DashEffect(line.LineStyle);
        strokePaint.PathEffect = effect;

        try
        {
            bool pathHasGeometry = false;
            IReadOnlyList<decimal?> values = line.Values;
            int idx = 0;
            while (idx < values.Count)
            {
                while (idx < values.Count && values[idx] is null)
                {
                    idx++;
                }

                if (idx >= values.Count)
                {
                    break;
                }

                int runStart = idx;
                while (idx < values.Count && values[idx] is not null)
                {
                    idx++;
                }

                int runEnd = idx;
                if (runEnd - runStart == 1)
                {
                    decimal v = values[runStart]!.Value;
                    if (v <= volumeMax)
                    {
                        canvas.DrawCircle(
                            new SKPoint(PointX(runStart, transform, bars, useSubpixel), PointY(v, transform, useSubpixel)),
                            line.WidthPx / 2f,
                            dotPaint);
                    }

                    continue;
                }

                bool runOpen = false;
                bool prevConnected = false;
                for (int i = runStart; i < runEnd - 1; i++)
                {
                    decimal v0 = values[i]!.Value;
                    decimal v1 = values[i + 1]!.Value;
                    bool in0 = v0 <= volumeMax;
                    bool in1 = v1 <= volumeMax;

                    if (!in0 && !in1)
                    {
                        runOpen = false;
                        prevConnected = false;
                        continue;
                    }

                    if (in0 && in1)
                    {
                        var p0 = new SKPoint(PointX(i, transform, bars, useSubpixel), PointY(v0, transform, useSubpixel));
                        var p1 = new SKPoint(PointX(i + 1, transform, bars, useSubpixel), PointY(v1, transform, useSubpixel));
                        if (!runOpen)
                        {
                            path.MoveTo(p0);
                            runOpen = true;
                        }

                        path.LineTo(p1);
                        pathHasGeometry = true;
                        prevConnected = true;
                        continue;
                    }

                    if (in0)
                    {
                        if (v0 == volumeMax)
                        {
                            if (!prevConnected)
                            {
                                canvas.DrawCircle(
                                    new SKPoint(PointX(i, transform, bars, useSubpixel), yAxisMax),
                                    line.WidthPx / 2f,
                                    dotPaint);
                            }

                            runOpen = false;
                            prevConnected = false;
                            continue;
                        }

                        if (BaselineCrossingMath.TryComputeCrossingT(v0, v1, volumeMax, out decimal tOut))
                        {
                            float x0 = PointX(i, transform, bars, useSubpixel);
                            float x1 = PointX(i + 1, transform, bars, useSubpixel);
                            float xc = x0 + ((x1 - x0) * (float)tOut);
                            if (!runOpen)
                            {
                                path.MoveTo(new SKPoint(x0, PointY(v0, transform, useSubpixel)));
                            }

                            path.LineTo(new SKPoint(xc, yAxisMax));
                            pathHasGeometry = true;
                        }

                        runOpen = false;
                        prevConnected = false;
                        continue;
                    }

                    if (v1 == volumeMax)
                    {
                        runOpen = false;
                        prevConnected = false;
                        continue;
                    }

                    if (BaselineCrossingMath.TryComputeCrossingT(v0, v1, volumeMax, out decimal tIn))
                    {
                        float x0 = PointX(i, transform, bars, useSubpixel);
                        float x1 = PointX(i + 1, transform, bars, useSubpixel);
                        float xc = x0 + ((x1 - x0) * (float)tIn);
                        path.MoveTo(new SKPoint(xc, yAxisMax));
                        path.LineTo(new SKPoint(x1, PointY(v1, transform, useSubpixel)));
                        pathHasGeometry = true;
                        runOpen = true;
                        prevConnected = true;
                    }
                    else
                    {
                        runOpen = false;
                        prevConnected = false;
                    }
                }

                decimal lastVal = values[runEnd - 1]!.Value;
                if (lastVal == volumeMax && !prevConnected)
                {
                    canvas.DrawCircle(
                        new SKPoint(PointX(runEnd - 1, transform, bars, useSubpixel), yAxisMax),
                        line.WidthPx / 2f,
                        dotPaint);
                }
            }

            if (pathHasGeometry)
            {
                canvas.DrawPath(path, strokePaint);
            }
        }
        finally
        {
            strokePaint.PathEffect = null;
        }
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
    private static void ValidateHorizontalLines(
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines,
        AiChartPrimarySeriesType seriesType,
        ChartNormalizationMode normalization,
        ChartType? chartType,
        PriceScaleType priceScale,
        bool hasRawPercent,
        bool hasManualBounds)
    {
        if (!AiChartHorizontalLineValidator.ValidateAll(
                horizontalLines,
                hasComparisonSeries: false,
                seriesType,
                normalization,
                chartType,
                priceScale,
                hasRawPercent,
                hasManualBounds,
                out string? errorMessage))
        {
            throw new ArgumentException(errorMessage);
        }
    }

    private static bool TryGetExpandRangeBounds(
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines,
        out decimal minPrice,
        out decimal maxPrice)
    {
        minPrice = 0m;
        maxPrice = 0m;
        if (horizontalLines is null || horizontalLines.Count == 0)
        {
            return false;
        }

        bool found = false;
        for (int i = 0; i < horizontalLines.Count; i++)
        {
            AiChartHorizontalLine line = horizontalLines[i];
            if (line.OutOfRange != AiChartHorizontalLineOutOfRangeMode.ExpandRange)
            {
                continue;
            }

            if (!found)
            {
                minPrice = line.Price;
                maxPrice = line.Price;
                found = true;
            }
            else
            {
                if (line.Price < minPrice) minPrice = line.Price;
                if (line.Price > maxPrice) maxPrice = line.Price;
            }
        }

        return found;
    }

    private static IReadOnlyList<AiChartHorizontalLinePlacement>? DrawHorizontalLines(
        SKCanvas canvas,
        ChartRenderPalette palette,
        IChartTextPolicy textPolicy,
        AiChartLayout layout,
        AiChartPanelRect pricePanel,
        AiChartPlotTransform priceTransform,
        decimal priceMin,
        decimal priceMax,
        PriceScaleType priceScale,
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines,
        CancellationToken cancellationToken)
    {
        if (horizontalLines is null || horizontalLines.Count == 0)
        {
            return null;
        }

        var placements = new AiChartHorizontalLinePlacement[horizontalLines.Count];
        bool isInverted = priceScale == PriceScaleType.Inverted;
        SKColor defaultLineColor = palette.Signal.ToSKColor();
        SKColor labelBg = palette.LegendFill.ToSKColor();
        SKColor labelTextColor = palette.Text.ToSKColor();

        using var linePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = AiChartImageStyle.HorizontalLineWidthPx,
            IsAntialias = false
        };
        using var pillPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = labelBg,
            IsAntialias = false
        };
        using SKPathEffect? dashedEffect = DashEffect(AiChartLineStyle.Dash);
        using SKPathEffect? dottedEffect = DashEffect(AiChartLineStyle.Dot);

        canvas.Save();
        canvas.ClipRect(new SKRect(layout.PlotLeftPx, pricePanel.TopPx, layout.PlotRightPx, pricePanel.BottomPx));
        try
        {
            for (int i = 0; i < horizontalLines.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AiChartHorizontalLine line = horizontalLines[i];
                bool inRange = line.Price >= priceMin && line.Price <= priceMax;
                int row;
                double yPx;
                bool isVisible;
                string? clipReason;

                if (inRange)
                {
                    double snapped = AiChartPlotTransform.Snap(priceTransform.YPx(line.Price));
                    row = Math.Clamp(AiChartPlotTransform.PixelOf(snapped), pricePanel.TopPx, Math.Max(pricePanel.TopPx, pricePanel.BottomPx - 1));
                    yPx = snapped;
                    isVisible = true;
                    clipReason = null;
                }
                else if (line.OutOfRange == AiChartHorizontalLineOutOfRangeMode.Hide)
                {
                    yPx = AiChartPlotTransform.Snap(priceTransform.YPx(line.Price));
                    isVisible = false;
                    clipReason = line.Price > priceMax ? "AboveMax" : "BelowMin";
                    placements[i] = new AiChartHorizontalLinePlacement(i, line.Price, yPx, isVisible, clipReason);
                    continue;
                }
                else
                {
                    bool pinToTop = isInverted ? (line.Price < priceMin) : (line.Price > priceMax);
                    int rawRow = pinToTop ? pricePanel.TopPx + 1 : pricePanel.BottomPx - 2;
                    row = Math.Clamp(rawRow, pricePanel.TopPx, Math.Max(pricePanel.TopPx, pricePanel.BottomPx - 1));
                    yPx = AiChartPlotTransform.Snap(row);
                    isVisible = true;
                    clipReason = pinToTop ? "PinnedTop" : "PinnedBottom";
                }

                placements[i] = new AiChartHorizontalLinePlacement(i, line.Price, yPx, isVisible, clipReason);

                if (!string.IsNullOrWhiteSpace(line.ColorHex)
                    && HexColorParser.TryParse(line.ColorHex, out IndicatorColor parsed, out _))
                {
                    linePaint.Color = new SKColor(parsed.R, parsed.G, parsed.B, parsed.A);
                }
                else
                {
                    linePaint.Color = defaultLineColor;
                }

                linePaint.PathEffect = line.LineStyle switch
                {
                    AiChartHorizontalLineStyle.Solid => null,
                    AiChartHorizontalLineStyle.Dashed => dashedEffect,
                    AiChartHorizontalLineStyle.Dotted => dottedEffect,
                    _ => dashedEffect
                };

                float strokeY = row + AiChartImageStyle.PixelCentreOffsetPx;
                canvas.DrawLine(layout.PlotLeftPx, strokeY, layout.PlotRightPx, strokeY, linePaint);

                if (layout.PlotWidthPx >= 24 && pricePanel.HeightPx >= 12)
                {
                    string formattedPrice = FormatPrice(line.Price);
                    string sanitizedLabel = string.IsNullOrEmpty(line.Label)
                        ? string.Empty
                        : textPolicy.Sanitize(line.Label);
                    string coreText = string.IsNullOrEmpty(sanitizedLabel)
                        ? formattedPrice
                        : $"{sanitizedLabel} ({formattedPrice})";
                    string fullText = clipReason switch
                    {
                        "PinnedTop" => "^ " + coreText,
                        "PinnedBottom" => "v " + coreText,
                        _ => coreText
                    };

                    const float padX = 4f;
                    const float padY = 2f;
                    float fontSize = AiChartImageStyle.FontSizePx;
                    float maxBoxWidth = Math.Max(8f, layout.PlotWidthPx - 8f);
                    float maxTextWidth = Math.Max(1f, maxBoxWidth - (padX * 2f));
                    string displayText = textPolicy.MeasureText(fullText, fontSize) <= maxTextWidth
                        ? fullText
                        : textPolicy.TruncateWithEllipsis(fullText, fontSize, maxTextWidth);

                    if (!string.IsNullOrEmpty(displayText))
                    {
                        float measuredWidth = textPolicy.MeasureText(displayText, fontSize);
                        float boxWidth = Math.Min(maxBoxWidth, measuredWidth + (padX * 2f));
                        float boxHeight = fontSize + (padY * 2f);
                        float boxLeft = Math.Max(layout.PlotLeftPx + 2f, layout.PlotRightPx - boxWidth - 4f);
                        float boxTop = row - boxHeight - 2f >= pricePanel.TopPx
                            ? row - boxHeight - 2f
                            : Math.Min(pricePanel.BottomPx - boxHeight - 1f, row + 3f);
                        boxTop = Math.Clamp(boxTop, pricePanel.TopPx, Math.Max(pricePanel.TopPx, pricePanel.BottomPx - boxHeight));
                        canvas.DrawRect(boxLeft, boxTop, boxWidth, boxHeight, pillPaint);
                        float baselineY = boxTop + padY + (fontSize * 0.85f);
                        textPolicy.DrawText(canvas, displayText, boxLeft + padX, baselineY, fontSize, labelTextColor);
                    }
                }
            }
        }
        finally
        {
            linePaint.PathEffect = null;
            canvas.Restore();
        }

        return placements;
    }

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

    private static int DrawLegend(SKCanvas canvas, ChartRenderPalette palette, IChartTextPolicy textPolicy, AiChartLayout layout, IReadOnlyList<AiChartLegendEntry> legend, int memberLegendCount = 0)
    {
        if (legend.Count == 0)
        {
            return 0;
        }

        int count = Math.Min(legend.Count, Math.Max(AiChartImageStyle.MaxLegendEntries, memberLegendCount));
        AiChartPanelRect panel = layout.PrimaryPanel;
        int pad = AiChartImageStyle.LegendPaddingPx;
        int rowHeight = AiChartImageStyle.LegendRowHeightPx;
        bool fitComparisonPanel = memberLegendCount > 0;
        if (fitComparisonPanel)
        {
            count = Math.Min(count, Math.Max(0, (panel.HeightPx - 2 * pad) / rowHeight));
        }

        float labelWidth = 0;
        var labels = new string[count];
        for (int i = 0; i < count; i++)
        {
            labels[i] = textPolicy.Sanitize(legend[i].Label);
            float width = textPolicy.MeasureText(labels[i], AiChartImageStyle.FontSizePx);
            if (fitComparisonPanel && width + AiChartImageStyle.LegendSwatchWidthPx + 4 * pad > layout.PlotWidthPx)
            {
                count = i; // Keep the ordered prefix; the full legend remains in the result.
                break;
            }

            labelWidth = Math.Max(labelWidth, width);
        }

        if (count == 0) return 0;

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
        AiChartPanelKind? standaloneKind,
        scoped ReadOnlySpan<(int Row, decimal Value)> resolvedPriceTicks = default,
        bool rawPercent = false,
        AiChartPlotTransform? nativeVolumeTransform = null,
        IReadOnlyList<DateOnly>? comparisonSessions = null)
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
                    var (row, value) = resolvedPriceTicks.IsEmpty
                        ? ResolvePriceTick(layout.PricePanel, primaryTransform, i)
                        : resolvedPriceTicks[i];
                    textPolicy.DrawText(
                        canvas,
                        rawPercent ? value.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "%" : FormatPrice(value),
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
                            FormatVolume(nativeVolumeTransform?.ValueAt(row + AiChartImageStyle.PixelCentreOffsetPx)
                                ?? volumeMax * fraction),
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
                string text = comparisonSessions is null
                    ? bars[index].Date.ToString(AiChartImageStyle.DateFormat, CultureInfo.InvariantCulture)
                    : comparisonSessions[index].ToString(AiChartImageStyle.DateFormat, CultureInfo.InvariantCulture);
                float width = textPolicy.MeasureText(text, AiChartImageStyle.FontSizePx);
                float minX = AiChartImageStyle.DateLabelEdgePx;
                float maxX = layout.WidthPx - width - AiChartImageStyle.DateLabelEdgePx;
                float x = maxX < minX
                    ? minX
                    : Math.Clamp((float)(comparisonSessions is null ? bars[index].XPx
                        : AiChartPlotTransform.Snap(primaryTransform.CenterXPx(index))) - (width / 2f), minX, maxX);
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

    private static (int Row, decimal Value) ResolvePriceTick(AiChartPanelRect panel, AiChartPlotTransform transform, int index)
    {
        int row = TickRow(panel, AiChartImageStyle.PriceTickFractions[index]);
        return (row, transform.ValueAt(row + AiChartImageStyle.PixelCentreOffsetPx));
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
