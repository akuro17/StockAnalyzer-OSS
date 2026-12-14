using StockAnalyzer.Core.Theme;

namespace StockAnalyzer.Core.Models.Export;

/// <summary>
/// Target scope for chart image export.
/// </summary>
public enum ChartExportTargetMode
{
    /// <summary>Export the full chart including main price pane and active panes.</summary>
    FullChart = 0,

    /// <summary>Export a single selected indicator pane or overlay series.</summary>
    SelectedIndicator = 1,

    /// <summary>Export each active indicator individually.</summary>
    AllActiveIndicators = 2
}

/// <summary>
/// Options configuring chart image generation and export.
/// </summary>
public record ChartImageExportOptions
{
    /// <summary>
    /// Target image format (PNG, JPEG, WebP).
    /// </summary>
    public ImageExportFormat Format { get; init; } = ImageExportFormat.Png;

    /// <summary>
    /// Resolution scale factor (1.0 = 100% standard, 2.0 = 200% high-DPI, 3.0 = 300%, 4.0 = 400% ultra-HD).
    /// </summary>
    public float Scale { get; init; } = 1.0f;

    /// <summary>
    /// Sizing mode preset or custom.
    /// </summary>
    public ChartExportSizeMode SizeMode { get; init; } = ChartExportSizeMode.CurrentWindow;

    /// <summary>
    /// Compression quality (1-100) for JPEG and WebP formats.
    /// </summary>
    public int Quality { get; init; } = ChartImageExportLimits.DefaultQuality;

    /// <summary>
    /// Theme mode applied during export (Current, Dark, Light).
    /// </summary>
    public ChartImageExportThemeMode ThemeMode { get; init; } = ChartImageExportThemeMode.Dark;

    /// <summary>
    /// Optional explicit ThemeColors override to support custom themes from ITemplateService.
    /// </summary>
    public ThemeColors? OverrideThemeColors { get; init; } = null;

    /// <summary>
    /// Whether to render a visual metadata banner/header at the top of the chart image.
    /// </summary>
    public bool IncludeVisualHeader { get; init; } = true;

    /// <summary>
    /// Whether to include the Symbol/Ticker in the header banner.
    /// </summary>
    public bool IncludeSymbol { get; init; } = true;

    /// <summary>
    /// Whether to include the Company Name in the header banner.
    /// </summary>
    public bool IncludeCompanyName { get; init; } = true;

    /// <summary>
    /// Whether to include the Timeframe in the header banner.
    /// </summary>
    public bool IncludeTimeframe { get; init; } = true;

    /// <summary>
    /// Whether to include the Date Range in the header banner.
    /// </summary>
    public bool IncludeDateRange { get; init; } = true;

    /// <summary>
    /// Whether to include the active Indicators summary in the header banner.
    /// </summary>
    public bool IncludeIndicators { get; init; } = true;

    /// <summary>
    /// Whether to include the application brand/watermark and timestamp in the header banner.
    /// </summary>
    public bool IncludeBrand { get; init; } = true;

    /// <summary>
    /// Whether to embed metadata into the image file itself (e.g. PNG iTXt/tEXt chunks, EXIF comments).
    /// </summary>
    public bool EmbedFileMetadata { get; init; } = true;

    /// <summary>
    /// Whether to include the crosshair cursor and price labels in the exported image. Default is false (OFF).
    /// </summary>
    public bool IncludeCrosshair { get; init; } = false;

    /// <summary>
    /// Optional custom width in pixels (if specified, overrides layout width).
    /// </summary>
    public int? CustomWidth { get; init; } = null;

    /// <summary>
    /// Optional custom height in pixels (if specified, overrides layout height).
    /// </summary>
    public int? CustomHeight { get; init; } = null;

    /// <summary>
    /// Optional crosshair anchor in data and normalized coordinates for accurate projection at any export size.
    /// </summary>
    public ExportCrosshairAnchor? CrosshairAnchor { get; init; } = null;

    /// <summary>
    /// Whether to render the exported image with a transparent background (applicable to alpha-capable formats).
    /// </summary>
    public bool UseTransparentBackground { get; init; } = false;

    /// <summary>
    /// Export target mode controlling whether the full chart or individual indicators are exported.
    /// </summary>
    public ChartExportTargetMode TargetMode { get; init; } = ChartExportTargetMode.FullChart;

    /// <summary>
    /// Optional identifier of the specific indicator to export when <see cref="TargetMode"/> is <see cref="ChartExportTargetMode.SelectedIndicator"/>.
    /// </summary>
    public string? TargetIndicatorId { get; init; } = null;

    /// <summary>
    /// Optional Y-axis scale mode override for standalone indicator export ("IndicatorAuto" or "PriceRange").
    /// </summary>
    public string? IndicatorYAxisScaleMode { get; init; } = null;
}
