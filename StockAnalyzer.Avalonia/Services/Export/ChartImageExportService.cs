using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Export;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Services.Export;

/// <summary>
/// High-performance SkiaSharp-based chart image export service.
/// </summary>
public sealed class ChartImageExportService : IChartImageExportService, ILayeredChartImageExportService, IIndicatorImageExportService
{
    private readonly ILogger<ChartImageExportService> _logger;

    public ChartImageExportService(ILogger<ChartImageExportService>? logger = null)
    {
        _logger = logger ?? NullLogger<ChartImageExportService>.Instance;
    }

    /// <summary>Explicit typed PNG export for a captured chart generation, independent of viewport reflow.</summary>
    public StockAnalyzer.Core.Rendering.AiChartImageResult RenderTypedChartImage(
        ChartDataSnapshot snapshot, int sourceStart, int sourceCount,
        StockAnalyzer.Core.Rendering.AiChartImageRequest request,
        StockAnalyzer.Core.Rendering.ChartRenderProfile profile,
        StockAnalyzer.Core.Services.IResourceBudgetCoordinator budget,
        CancellationToken cancellationToken = default,
        bool useSnapshotViewport = false)
    {
        StockAnalyzer.Core.Rendering.ChartElementWindow? window = useSnapshotViewport
            ? new(snapshot.StartIndex, snapshot.Candles.Count, snapshot.AllCandles?.Count ?? snapshot.Candles.Count)
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        // RGBA surface + snapshot/encoded staging, matching the existing 10-byte/pixel
        // export-worker estimate. Hold this separately from the converted-data reservation.
        long estimatedImageBytes = Math.Max(1L, checked((long)request.WidthPx * request.HeightPx * 10L));
        if (!budget.TryAcquire(estimatedImageBytes, out var imageReservation) || imageReservation is null)
            throw new StockAnalyzer.Core.Rendering.AiChartRenderException(
                StockAnalyzer.Core.Rendering.ChartTypeSeriesBuilder.LimitExceededCode,
                "Shared working-memory budget refused the typed chart image.");
        using var reservedImage = imageReservation;
        using var series = ChartExportTransformHelper.CreateTypedExportSeries(snapshot, sourceStart, sourceCount, budget, cancellationToken, window);
        return StockAnalyzer.Core.Rendering.AiChartImageRenderer.Render(request with { Candles = series.Candles, TypedSeries = series }, profile, cancellationToken);
    }

    public Task<byte[]> RenderChartImageAsync(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        ChartObjectManager objectManager,
        IChartRenderer mainRenderer,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        RulerRenderer rulerRenderer,
        ChartImageMetadata metadata)
        => RenderImageCore(
            snapshot, layout, transform, options, themeManager,
            objectManager, mainRenderer, renderConfig, chartType, rulerRenderer, metadata, null, null);

    public Task<byte[]> RenderLayeredChartImageAsync(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        ChartObjectManager objectManager,
        IChartRenderer mainRenderer,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        RulerRenderer rulerRenderer,
        ChartImageMetadata metadata,
        LayeredDrawingScene? layeredScene)
        => RenderImageCore(
            snapshot, layout, transform, options, themeManager,
            objectManager, mainRenderer, renderConfig, chartType, rulerRenderer, metadata, layeredScene, null);

    private Task<byte[]> RenderImageCore(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        ChartObjectManager objectManager,
        IChartRenderer mainRenderer,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        RulerRenderer rulerRenderer,
        ChartImageMetadata metadata,
        LayeredDrawingScene? layeredScene,
        int? previewMaxWidth)
    {
        return Task.Run(() =>
        {
            bool isPreview = previewMaxWidth.HasValue;
            var effectiveThemeManager = ResolveThemeManager(options, themeManager);
            var theme = effectiveThemeManager.CurrentTheme;

            var geometry = ChartImageExportGeometry.Compute(
                layout.TotalBounds.Width,
                layout.TotalBounds.Height,
                options,
                previewMaxWidth);

            ChartLayoutContext effectiveLayout = layout;
            ICoordinateTransform effectiveTransform = transform;
            if (geometry.NeedsLayoutReflow)
            {
                double chartLogicalH = Math.Max(1.0, geometry.LogicalHeight - geometry.HeaderHeight);
                var targetBounds = new global::Avalonia.Rect(0, 0, geometry.LogicalWidth, chartLogicalH);
                effectiveLayout = ChartLayoutService.CreateLayout(
                    targetBounds,
                    chartType,
                    snapshot.IndicatorSettings,
                    renderConfig.IsSubWindowVisible,
                    transform.Metadata.IsMainWindowVisible,
                    layout.MarginTop,
                    layout.MarginBottom,
                    layout.MarginRight,
                    layout.MarginLeft);

                var rwData = renderConfig is IReverseWatchRenderConfig rwCfg ? rwCfg.ReverseWatchData : null;
                effectiveTransform = ChartExportTransformHelper.CreateExportTransform(
                    effectiveLayout,
                    snapshot,
                    chartType,
                    snapshot.AllCandles,
                    renderConfig.IsSubWindowVisible,
                    transform.Metadata.IsMainWindowVisible,
                    snapshot.PriceScale,
                    rwData);
            }

            var exportMousePoint = ResolveExportCrosshairPoint(
                options,
                effectiveLayout,
                effectiveTransform,
                snapshot,
                chartType,
                out bool effectiveIncludeCrosshair);

            var effectiveConfig = new ExportChartRenderConfigProxy(
                renderConfig,
                effectiveThemeManager,
                geometry.NeedsLayoutReflow ? effectiveTransform : null,
                effectiveIncludeCrosshair ? new StockAnalyzer.Core.Models.Point(exportMousePoint.X, exportMousePoint.Y) : null);

            SKSurface? surface = null;
            try
            {
                surface = SKSurface.Create(new SKImageInfo(geometry.PixelWidth, geometry.PixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception creating SKSurface for dimensions {Width}x{Height}", geometry.PixelWidth, geometry.PixelHeight);
                return Array.Empty<byte>();
            }

            using (surface)
            {
                if (surface == null)
                {
                    _logger.LogError("Failed to create SKSurface for dimensions {Width}x{Height}", geometry.PixelWidth, geometry.PixelHeight);
                    return Array.Empty<byte>();
                }

                bool effectiveTransparent = IsEffectiveTransparentBackground(options);
                var canvas = surface.Canvas;
                canvas.Clear(effectiveTransparent ? SKColors.Transparent : ToSKColor(theme.ChartBackground));
                canvas.Scale(geometry.RenderScale);

                if (options.IncludeVisualHeader)
                {
                    DrawVisualHeader(canvas, (float)geometry.LogicalWidth, geometry.HeaderHeight, theme, metadata, options, effectiveTransparent);
                    canvas.Save();
                    canvas.Translate(0, geometry.HeaderHeight);
                }

                // One frame in flight: entered before the pipeline reads the scene arrays, left in the compiler's finally (using); a drawing object the
                // manager removes meanwhile is disposed after this render, not under it.
                using (objectManager.BeginRenderScope())
                using (var pipeline = new ChartRenderPipeline())
                {
                    pipeline.Execute(
                        canvas,
                        effectiveLayout,
                        snapshot,
                        mainRenderer,
                        effectiveConfig,
                        chartType,
                        effectiveTransform,
                        objectManager,
                        rulerRenderer,
                        exportMousePoint,
                        effectiveIncludeCrosshair,
                        new global::Avalonia.Rect(0, 0, effectiveLayout.TotalBounds.Width, effectiveLayout.TotalBounds.Height),
                        null,
                        null,
                        layeredScene,
                        skipBackground: effectiveTransparent);
                }

                if (options.IncludeVisualHeader)
                {
                    canvas.Restore();
                }

                using var image = surface.Snapshot();
                var skFormat = options.Format switch
                {
                    ImageExportFormat.Jpeg => SKEncodedImageFormat.Jpeg,
                    ImageExportFormat.Webp => SKEncodedImageFormat.Webp,
                    _ => SKEncodedImageFormat.Png
                };

                int encodeQuality = isPreview ? 75 : Math.Clamp(options.Quality, 1, 100);
                using var data = image.Encode(skFormat, encodeQuality);
                if (data == null)
                {
                    _logger.LogError("Failed to encode image to format {Format}", options.Format);
                    return Array.Empty<byte>();
                }

                var rawBytes = data.ToArray();

                if (!isPreview && options.EmbedFileMetadata)
                {
                    if (options.Format == ImageExportFormat.Png)
                    {
                        rawBytes = PngMetadataEncoder.InjectMetadata(rawBytes, metadata);
                    }
                    else if (options.Format == ImageExportFormat.Jpeg)
                    {
                        rawBytes = JpegMetadataEncoder.InjectMetadata(rawBytes, metadata);
                    }
                }

                return rawBytes;
            }
        });
    }

    public Task<byte[]> RenderChartPreviewAsync(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        ChartObjectManager objectManager,
        IChartRenderer mainRenderer,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        RulerRenderer rulerRenderer,
        ChartImageMetadata metadata,
        int previewMaxWidth = 480)
        => RenderImageCore(
            snapshot, layout, transform, options, themeManager,
            objectManager, mainRenderer, renderConfig, chartType, rulerRenderer, metadata, null, previewMaxWidth);

    public Task<byte[]> RenderLayeredChartPreviewAsync(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        ChartObjectManager objectManager,
        IChartRenderer mainRenderer,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        RulerRenderer rulerRenderer,
        ChartImageMetadata metadata,
        LayeredDrawingScene? layeredScene,
        int previewMaxWidth = 480)
        => RenderImageCore(
            snapshot, layout, transform, options, themeManager,
            objectManager, mainRenderer, renderConfig, chartType, rulerRenderer, metadata, layeredScene, previewMaxWidth);

    private static global::Avalonia.Point ResolveExportCrosshairPoint(
        ChartImageExportOptions options,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        ChartDataSnapshot snapshot,
        ChartType chartType,
        out bool effectiveIncludeCrosshair)
    {
        if (!options.IncludeCrosshair
            || snapshot.Candles.Count == 0
            || layout.ChartArea.Width <= 0
            || layout.ChartArea.Height <= 0)
        {
            effectiveIncludeCrosshair = false;
            return new global::Avalonia.Point(0, 0);
        }

        effectiveIncludeCrosshair = true;
        var area = layout.ChartArea;

        if (options.CrosshairAnchor is { } anchor)
        {
            if (chartType != ChartType.ReverseWatch && anchor.Timestamp.HasValue)
            {
                var localPt = transform.ChartToScreen(new ChartPoint(anchor.Timestamp.Value, anchor.Price));
                double ctrlX = area.X + localPt.X;
                double ctrlY = area.Y + localPt.Y;
                if (double.IsFinite(ctrlX) && double.IsFinite(ctrlY)
                    && ctrlX >= area.Left && ctrlX <= area.Right
                    && ctrlY >= area.Top && ctrlY <= area.Bottom)
                {
                    return new global::Avalonia.Point(ctrlX, ctrlY);
                }
            }

            double nx = double.IsFinite(anchor.NormalizedX) ? Math.Clamp(anchor.NormalizedX, 0.0, 1.0) : 0.5;
            double ny = double.IsFinite(anchor.NormalizedY) ? Math.Clamp(anchor.NormalizedY, 0.0, 1.0) : 0.5;
            return new global::Avalonia.Point(area.X + nx * area.Width, area.Y + ny * area.Height);
        }

        if (chartType != ChartType.ReverseWatch)
        {
            var lastCandle = snapshot.Candles[^1];
            var localPt = transform.ChartToScreen(new ChartPoint(lastCandle.Timestamp, lastCandle.Close));
            double ctrlX = area.X + localPt.X;
            double ctrlY = area.Y + localPt.Y;
            if (double.IsFinite(ctrlX) && double.IsFinite(ctrlY))
            {
                return new global::Avalonia.Point(
                    Math.Clamp(ctrlX, area.Left, area.Right),
                    Math.Clamp(ctrlY, area.Top, area.Bottom));
            }
        }

        return new global::Avalonia.Point(area.X + area.Width * 0.5, area.Y + area.Height * 0.5);
    }

    public async Task<bool> ExportToFileAsync(string filePath, byte[] imageBytes)
    {
        if (string.IsNullOrWhiteSpace(filePath) || imageBytes == null || imageBytes.Length == 0)
        {
            return false;
        }

        try
        {
            // The writer creates a missing directory itself.
            await StockAnalyzer.Core.Common.AtomicFileWriter.WriteAllBytesAsync(filePath, imageBytes).ConfigureAwait(false);
            _logger.LogInformation("Successfully saved exported chart image to {FilePath} ({Length} bytes)", filePath, imageBytes.Length);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save exported chart image to {FilePath}", filePath);
            return false;
        }
    }

    public async Task<bool> CopyToClipboardAsync(byte[] imageBytes, ImageExportFormat format)
    {
        if (imageBytes == null || imageBytes.Length == 0)
        {
            return false;
        }

        try
        {
            if (global::Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                desktop.MainWindow?.Clipboard != null)
            {
                var clipboard = desktop.MainWindow.Clipboard;
                string mimeType = format switch
                {
                    ImageExportFormat.Jpeg => "image/jpeg",
                    ImageExportFormat.Webp => "image/webp",
                    _ => "image/png"
                };

                var dataObject = new DataObject();
                dataObject.Set(mimeType, imageBytes);
                await clipboard.SetDataObjectAsync(dataObject).ConfigureAwait(false);
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to copy image to clipboard.");
        }

        return false;
    }

    private static IThemeManager ResolveThemeManager(ChartImageExportOptions options, IThemeManager fallback)
    {
        if (options.OverrideThemeColors != null)
        {
            return new ExportThemeManager(options.OverrideThemeColors, options.ThemeMode == ChartImageExportThemeMode.Light ? AppThemeMode.Light : AppThemeMode.Dark);
        }

        return options.ThemeMode switch
        {
            ChartImageExportThemeMode.Dark => new ExportThemeManager(ThemeColors.Dark, AppThemeMode.Dark),
            ChartImageExportThemeMode.Light => new ExportThemeManager(ThemeColors.Light, AppThemeMode.Light),
            _ => fallback
        };
    }

    private static SKColor ToSKColor(IndicatorColor c) => new SKColor(c.R, c.G, c.B, c.A);
    private static SKColor ToSKColor(IndicatorColor c, byte alpha) => new SKColor(c.R, c.G, c.B, alpha);

    private static void DrawVisualHeader(
        SKCanvas canvas,
        float width,
        float height,
        ThemeColors theme,
        ChartImageMetadata metadata,
        ChartImageExportOptions options,
        bool transparentBackground = false)
    {
        using var paint = new SKPaint { IsAntialias = true };

        // 1. Background Bar (skipped when transparent background is active)
        if (!transparentBackground)
        {
            paint.Style = SKPaintStyle.Fill;
            paint.Color = ToSKColor(theme.ChartBackground);
            canvas.DrawRect(0, 0, width, height, paint);
        }

        // 2. Bottom Border
        paint.Style = SKPaintStyle.Stroke;
        paint.Color = ToSKColor(theme.GridLine, 120);
        paint.StrokeWidth = 1f;
        canvas.DrawLine(0, height, width, height, paint);

        // Reset style for text rendering
        paint.Style = SKPaintStyle.Fill;
        paint.StrokeWidth = 0;

        // 3. Left Text Elements
        // Row 1: Symbol (Bold) + CompanyName + Timeframe
        float currentX = 14f;
        var symbolText = ChartImageMetadataFormatter.TrimOrEmpty(metadata.Symbol);
        var companyText = ChartImageMetadataFormatter.TrimOrEmpty(metadata.CompanyName);
        var timeframeText = ChartImageMetadataFormatter.TrimOrEmpty(metadata.Timeframe);
        var indicatorsText = ChartImageMetadataFormatter.TrimOrEmpty(metadata.IndicatorsSummary);
        var appNameText = ChartImageMetadataFormatter.TrimOrEmpty(metadata.ApplicationName);

        if (options.IncludeSymbol && !string.IsNullOrEmpty(symbolText))
        {
            using var boldTypeface = SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
            paint.Color = ToSKColor(theme.SemanticPlus);
            paint.TextSize = 15f;
            paint.Typeface = boldTypeface;
            paint.TextAlign = SKTextAlign.Left;
            canvas.DrawText(symbolText, currentX, 21f, paint);
            currentX += paint.MeasureText(symbolText) + 8f;
            paint.Typeface = null;
        }

        if (options.IncludeCompanyName && !string.IsNullOrEmpty(companyText))
        {
            paint.Color = ToSKColor(theme.AxisText);
            paint.TextSize = 13f;
            paint.TextAlign = SKTextAlign.Left;
            canvas.DrawText(companyText, currentX, 21f, paint);
            currentX += paint.MeasureText(companyText) + 8f;
        }

        if (options.IncludeTimeframe && !string.IsNullOrEmpty(timeframeText))
        {
            paint.Color = ToSKColor(theme.AxisText, 180);
            paint.TextSize = 11f;
            paint.TextAlign = SKTextAlign.Left;
            canvas.DrawText($"[{timeframeText}]", currentX, 20f, paint);
        }

        // Row 2: Date Range
        if (options.IncludeDateRange && metadata.StartDate.HasValue && metadata.EndDate.HasValue)
        {
            paint.Color = ToSKColor(theme.AxisText, 190);
            paint.TextSize = 11f;
            paint.TextAlign = SKTextAlign.Left;
            var dateText = ChartImageMetadataFormatter.FormatDateRange(metadata.StartDate.Value, metadata.EndDate.Value);
            canvas.DrawText(dateText, 14f, 40f, paint);
        }

        // 4. Right Text Elements
        // Row 1: Indicators Summary
        if (options.IncludeIndicators && !string.IsNullOrEmpty(indicatorsText))
        {
            paint.Color = ToSKColor(theme.AxisText, 210);
            paint.TextSize = 11f;
            paint.TextAlign = SKTextAlign.Right;
            canvas.DrawText(indicatorsText, width - 14f, 21f, paint);
        }

        // Row 2: App Watermark & Timestamp
        if (options.IncludeBrand)
        {
            paint.Color = ToSKColor(theme.AxisText, 140);
            paint.TextSize = 10f;
            paint.TextAlign = SKTextAlign.Right;
            TimeSpan utcOffset = metadata.GeneratedAt.Kind == DateTimeKind.Utc
                ? TimeSpan.Zero
                : TimeZoneInfo.Local.GetUtcOffset(metadata.GeneratedAt);
            string sign = utcOffset < TimeSpan.Zero ? "-" : "+";
            TimeSpan absOffset = utcOffset.Duration();
            var brandText = string.Create(
                CultureInfo.InvariantCulture,
                $"{appNameText} • {metadata.GeneratedAt:yyyy-MM-dd HH:mm} ({sign}{absOffset.Hours:D2}:{absOffset.Minutes:D2})");
            canvas.DrawText(brandText, width - 14f, 40f, paint);
        }
    }

    private static bool IsEffectiveTransparentBackground(ChartImageExportOptions options)
        => options.UseTransparentBackground && options.Format != ImageExportFormat.Jpeg;

    public Task<byte[]> RenderSingleIndicatorImageAsync(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        CoreIndicatorSettings targetIndicator,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        ChartImageMetadata metadata,
        int? previewMaxWidth = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(targetIndicator);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(themeManager);
        ArgumentNullException.ThrowIfNull(renderConfig);
        ArgumentNullException.ThrowIfNull(metadata);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!HasRenderableIndicatorData(snapshot, targetIndicator))
            {
                return Array.Empty<byte>();
            }

            bool isPreview = previewMaxWidth.HasValue;
            bool effectiveTransparent = IsEffectiveTransparentBackground(options);
            var effectiveThemeManager = ResolveThemeManager(options, themeManager);
            var theme = effectiveThemeManager.CurrentTheme;

            var geometry = ChartImageExportGeometry.Compute(
                layout.TotalBounds.Width,
                layout.TotalBounds.Height,
                options,
                previewMaxWidth);

            SKSurface? surface = null;
            try
            {
                surface = SKSurface.Create(new SKImageInfo(geometry.PixelWidth, geometry.PixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Exception creating SKSurface for single indicator {IndicatorId} ({Width}x{Height})", targetIndicator.Id, geometry.PixelWidth, geometry.PixelHeight);
                return Array.Empty<byte>();
            }

            using (surface)
            {
                if (surface == null)
                {
                    _logger.LogError("Failed to create SKSurface for single indicator {IndicatorId} ({Width}x{Height})", targetIndicator.Id, geometry.PixelWidth, geometry.PixelHeight);
                    return Array.Empty<byte>();
                }

                using var pipeline = new ChartRenderPipeline();
                return RenderSingleIndicatorToBytes(
                    surface,
                    pipeline,
                    geometry,
                    layout,
                    snapshot,
                    targetIndicator,
                    options,
                    effectiveThemeManager,
                    theme,
                    renderConfig,
                    chartType,
                    metadata,
                    effectiveTransparent,
                    isPreview,
                    cancellationToken);
            }
        }, cancellationToken);
    }

    public Task<IndicatorBatchExportResult> ExportIndicatorsToDirectoryAsync(
        ChartDataSnapshot snapshot,
        ChartLayoutContext layout,
        ICoordinateTransform transform,
        IReadOnlyList<CoreIndicatorSettings> targetIndicators,
        string outputDirectory,
        ChartImageExportOptions options,
        IThemeManager themeManager,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        ChartImageMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(transform);
        ArgumentNullException.ThrowIfNull(targetIndicators);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(themeManager);
        ArgumentNullException.ThrowIfNull(renderConfig);
        ArgumentNullException.ThrowIfNull(metadata);

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Output directory must not be empty.", nameof(outputDirectory));
        }

        if (targetIndicators.Count == 0)
        {
            return Task.FromResult(new IndicatorBatchExportResult(0, 0, 0, Array.Empty<IndicatorExportItemResult>()));
        }

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool effectiveTransparent = IsEffectiveTransparentBackground(options);
            var effectiveThemeManager = ResolveThemeManager(options, themeManager);
            var theme = effectiveThemeManager.CurrentTheme;

            var geometry = ChartImageExportGeometry.Compute(
                layout.TotalBounds.Width,
                layout.TotalBounds.Height,
                options,
                previewMaxWidth: null);

            var plannedNames = new string[targetIndicators.Count];
            var displayNames = new string[targetIndicators.Count];
            for (int i = 0; i < targetIndicators.Count; i++)
            {
                var ind = targetIndicators[i];
                string indName = ResolveIndicatorDisplayName(ind);
                displayNames[i] = indName;
                plannedNames[i] = ChartExportFileNameGenerator.GenerateStandaloneIndicatorFileName(
                    metadata.Symbol,
                    metadata.CompanyName,
                    indName,
                    metadata.GeneratedAt,
                    options.Format);
            }

            IReadOnlyList<string> uniqueFileNames = ChartExportFileNameGenerator.ResolveGuiUniqueFileNames(plannedNames);

            using var surface = SKSurface.Create(new SKImageInfo(geometry.PixelWidth, geometry.PixelHeight, SKColorType.Rgba8888, SKAlphaType.Premul));
            if (surface == null)
            {
                throw new InvalidOperationException($"Failed to allocate SKSurface ({geometry.PixelWidth}x{geometry.PixelHeight}) for batch indicator export.");
            }

            using var pipeline = new ChartRenderPipeline();
            var singleIndicatorBuffer = new CoreIndicatorSettings[1];
            var items = new List<IndicatorExportItemResult>(targetIndicators.Count);
            int succeeded = 0;
            int skipped = 0;

            for (int i = 0; i < targetIndicators.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var indicator = targetIndicators[i];
                string indName = displayNames[i];

                if (!HasRenderableIndicatorData(snapshot, indicator))
                {
                    skipped++;
                    items.Add(new IndicatorExportItemResult(indicator.Id, indName, false, null, "INDICATOR_ALL_NULL"));
                    continue;
                }

                try
                {
                    var itemMetadata = metadata with { IndicatorsSummary = indName };
                    byte[] rawBytes = RenderSingleIndicatorToBytes(
                        surface,
                        pipeline,
                        geometry,
                        layout,
                        snapshot,
                        indicator,
                        options,
                        effectiveThemeManager,
                        theme,
                        renderConfig,
                        chartType,
                        itemMetadata,
                        effectiveTransparent,
                        isPreview: false,
                        cancellationToken,
                        singleIndicatorBuffer);

                    if (rawBytes.Length == 0)
                    {
                        skipped++;
                        items.Add(new IndicatorExportItemResult(indicator.Id, indName, false, null, "ENCODE_FAILED"));
                        continue;
                    }

                    string fullPath = Path.Combine(outputDirectory, uniqueFileNames[i]);
                    await AtomicFileWriter.WriteAllBytesAsync(fullPath, rawBytes, cancellationToken).ConfigureAwait(false);
                    succeeded++;
                    items.Add(new IndicatorExportItemResult(indicator.Id, indName, true, fullPath, null));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to export standalone indicator {IndicatorId} ({IndicatorName}).", indicator.Id, indName);
                    skipped++;
                    items.Add(new IndicatorExportItemResult(indicator.Id, indName, false, null, ex.Message));
                }
            }

            return new IndicatorBatchExportResult(targetIndicators.Count, succeeded, skipped, items);
        }, cancellationToken);
    }

    private byte[] RenderSingleIndicatorToBytes(
        SKSurface surface,
        ChartRenderPipeline pipeline,
        ExportSurfaceGeometry geometry,
        ChartLayoutContext baseLayout,
        ChartDataSnapshot snapshot,
        CoreIndicatorSettings indicator,
        ChartImageExportOptions options,
        IThemeManager effectiveThemeManager,
        ThemeColors theme,
        IChartRenderConfig renderConfig,
        ChartType chartType,
        ChartImageMetadata metadata,
        bool effectiveTransparent,
        bool isPreview,
        CancellationToken cancellationToken,
        CoreIndicatorSettings[]? singleIndicatorBuffer = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        double chartLogicalH = Math.Max(1.0, geometry.LogicalHeight - geometry.HeaderHeight);
        var targetBounds = new global::Avalonia.Rect(0, 0, geometry.LogicalWidth, chartLogicalH);
        bool isSubPanel = IndicatorPlacementResolver.IsSubWindowCategory(indicator);
        IReadOnlyList<CoreIndicatorSettings> layoutIndicators;
        if (isSubPanel)
        {
            singleIndicatorBuffer ??= new CoreIndicatorSettings[1];
            singleIndicatorBuffer[0] = indicator;
            layoutIndicators = singleIndicatorBuffer;
        }
        else
        {
            layoutIndicators = Array.Empty<CoreIndicatorSettings>();
        }

        ChartLayoutContext indLayout = ChartLayoutService.CreateLayout(
            targetBounds,
            chartType,
            layoutIndicators,
            isSubPanel,
            !isSubPanel,
            baseLayout.MarginTop,
            baseLayout.MarginBottom,
            baseLayout.MarginRight,
            baseLayout.MarginLeft);

        if (isSubPanel && indLayout.PanelAreas.Count == 0)
        {
            return Array.Empty<byte>();
        }

        var rwData = renderConfig is IReverseWatchRenderConfig rwCfg ? rwCfg.ReverseWatchData : null;
        var indTransform = ChartExportTransformHelper.CreateExportTransform(
            indLayout,
            snapshot,
            chartType,
            snapshot.AllCandles,
            isSubPanel,
            !isSubPanel,
            snapshot.PriceScale,
            rwData);

        var indConfig = new ExportChartRenderConfigProxy(
            renderConfig,
            effectiveThemeManager,
            indTransform,
            null);

        var canvas = surface.Canvas;
        canvas.Save();
        try
        {
            canvas.ResetMatrix();
            canvas.Clear(effectiveTransparent ? SKColors.Transparent : ToSKColor(theme.ChartBackground));
            canvas.Scale(geometry.RenderScale);

            if (options.IncludeVisualHeader)
            {
                DrawVisualHeader(canvas, (float)geometry.LogicalWidth, geometry.HeaderHeight, theme, metadata, options, effectiveTransparent);
                canvas.Translate(0, geometry.HeaderHeight);
            }

            pipeline.ExecuteSingleIndicator(
                canvas,
                indLayout,
                snapshot,
                indicator,
                indConfig,
                skipBackground: effectiveTransparent,
                overlayYAxisScaleMode: options.IndicatorYAxisScaleMode);
        }
        finally
        {
            canvas.Restore();
        }

        using var image = surface.Snapshot();
        var skFormat = options.Format switch
        {
            ImageExportFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageExportFormat.Webp => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png
        };

        int encodeQuality = isPreview ? 75 : Math.Clamp(options.Quality, 1, 100);
        using var data = image.Encode(skFormat, encodeQuality);
        if (data == null)
        {
            _logger.LogError("Failed to encode standalone indicator image for {IndicatorId} to format {Format}", indicator.Id, options.Format);
            return Array.Empty<byte>();
        }

        byte[] rawBytes = data.ToArray();

        if (!isPreview && options.EmbedFileMetadata)
        {
            if (options.Format == ImageExportFormat.Png)
            {
                rawBytes = PngMetadataEncoder.InjectMetadata(rawBytes, metadata);
            }
            else if (options.Format == ImageExportFormat.Jpeg)
            {
                rawBytes = JpegMetadataEncoder.InjectMetadata(rawBytes, metadata);
            }
        }

        return rawBytes;
    }

    private static bool HasRenderableIndicatorData(ChartDataSnapshot snapshot, CoreIndicatorSettings indicator)
    {
        if (snapshot.Candles.Count == 0
            || snapshot.IndicatorResults == null
            || !snapshot.IndicatorResults.TryGetValue(indicator.Id, out var result)
            || !result.IsSuccessful)
        {
            return false;
        }

        int visibleCount = snapshot.Candles.Count;
        int offset = indicator.Offset;

        foreach (var seriesName in result.SeriesNames)
        {
            var series = result.GetSeries(seriesName);
            if (series == null || series.Count == 0)
            {
                continue;
            }

            int limit = Math.Min(series.Count, visibleCount);
            for (int i = 0; i < limit; i++)
            {
                int valIdx = i - offset;
                if (valIdx >= 0 && valIdx < series.Count && series[valIdx].HasValue)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string ResolveIndicatorDisplayName(CoreIndicatorSettings indicator)
    {
        if (!string.IsNullOrWhiteSpace(indicator.DisplayName))
        {
            return indicator.DisplayName;
        }

        if (indicator.TypeEnum.HasValue)
        {
            return indicator.TypeEnum.Value.ToString();
        }

        return string.IsNullOrWhiteSpace(indicator.Id) ? "indicator" : indicator.Id;
    }
}
