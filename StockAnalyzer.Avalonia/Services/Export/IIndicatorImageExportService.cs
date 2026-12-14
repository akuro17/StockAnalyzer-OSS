using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Views.Chart;
using StockAnalyzer.Avalonia.Views.Chart.Renderers;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Avalonia.Services.Export;

/// <summary>
/// Outcome of exporting a single standalone indicator image.
/// </summary>
public sealed record IndicatorExportItemResult(
    string IndicatorId,
    string IndicatorName,
    bool Succeeded,
    string? FilePath,
    string? SkipReason);

/// <summary>
/// Aggregated outcome of exporting one or more standalone indicator images to a directory.
/// </summary>
public sealed record IndicatorBatchExportResult(
    int TotalRequested,
    int SucceededCount,
    int SkippedCount,
    IReadOnlyList<IndicatorExportItemResult> Items);

/// <summary>
/// Service interface for rendering and exporting individual technical indicators as standalone images.
/// </summary>
public interface IIndicatorImageExportService
{
    /// <summary>
    /// Renders a single technical indicator into an encoded image byte array.
    /// Returns an empty array when the indicator has no renderable values in the visible window.
    /// </summary>
    Task<byte[]> RenderSingleIndicatorImageAsync(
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
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Exports each specified indicator to an individual image file in <paramref name="outputDirectory"/>,
    /// reusing a single rendering pipeline and Skia surface across the batch and writing each file atomically.
    /// </summary>
    Task<IndicatorBatchExportResult> ExportIndicatorsToDirectoryAsync(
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
        CancellationToken cancellationToken = default);
}
