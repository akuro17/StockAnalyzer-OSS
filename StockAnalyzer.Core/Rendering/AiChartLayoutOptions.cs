namespace StockAnalyzer.Core.Rendering;

/// <summary>Primary price series visualization mode for headless chart rendering.</summary>
public enum AiChartPrimarySeriesType
{
    /// <summary>Standard OHLC candlestick chart.</summary>
    Candlestick = 0,

    /// <summary>Close-price line chart.</summary>
    CloseLine = 1,

    /// <summary>Close-price area chart with translucent fill.</summary>
    CloseArea = 2,

    /// <summary>No primary price series (used for standalone indicator export).</summary>
    None = 3,
}

/// <summary>Named layout preset for headless chart rendering.</summary>
public enum AiChartPreset
{
    /// <summary>Compact sparkline preset (160x40 default, CloseLine, Index100, Auto baseline, minimal chrome).</summary>
    Sparkline = 0,
}

/// <summary>Y-axis scaling strategy for standalone indicator export.</summary>
public enum AiChartYAxisScaleMode
{
    /// <summary>Scale Y-axis automatically from the indicator's own drawn values (or fixed indicator bounds).</summary>
    IndicatorAuto = 0,

    /// <summary>Scale Y-axis from the drawn candle price range combined with the overlay indicator values.</summary>
    PriceRange = 1,
}

/// <summary>Horizontal baseline mode for close-series split rendering.</summary>
public enum AiChartBaselineMode
{
    /// <summary>No baseline splitting or guide line.</summary>
    Off = 0,

    /// <summary>Automatic baseline (100 for Index100, 0 for PercentChange, Off for None).</summary>
    Auto = 1,

    /// <summary>Anchor baseline at the first drawn close (100 for Index100, 0 for PercentChange, BaseClose for None).</summary>
    FirstClose = 2,

    /// <summary>Use an explicit caller-supplied baseline value.</summary>
    Value = 3,
}

/// <summary>Stroke dash pattern for the horizontal baseline guide line.</summary>
public enum AiChartBaselineLineStyle
{
    Solid = 0,
    Dashed = 1,
    Dotted = 2,
}

/// <summary>Configuration for baseline split coloring, optional area fill, and horizontal baseline guide line.</summary>
public sealed record AiChartBaselineOptions(
    AiChartBaselineMode Mode = AiChartBaselineMode.Off,
    decimal? Value = null,
    string? AboveColorHex = null,
    string? BelowColorHex = null,
    string? LineColorHex = null,
    AiChartBaselineLineStyle LineStyle = AiChartBaselineLineStyle.Dashed,
    byte FillAlpha = AiChartBaselineOptions.DefaultFillAlpha,
    bool ShowLine = true)
{
    /// <summary>Default fill alpha (0..255) for CloseArea fills.</summary>
    public const byte DefaultFillAlpha = 64;

    /// <summary>Default above-baseline hex color.</summary>
    public const string DefaultAboveColorHex = "#2E7D32";

    /// <summary>Default below-baseline hex color.</summary>
    public const string DefaultBelowColorHex = "#C62828";

    /// <summary>Default horizontal baseline guide color.</summary>
    public const string DefaultLineColorHex = "#757575";
}

/// <summary>Chrome visibility and outer padding options for compact or minimal chart images.</summary>
public sealed record AiChartMinimalOptions(
    bool IncludePriceAxis = true,
    bool IncludeTimeAxis = true,
    bool IncludeLegend = true,
    bool IncludeGrid = true,
    int PaddingPx = 0)
{
    /// <summary>Maximum permitted outer padding in pixels.</summary>
    public const int MaxPaddingPx = 128;

    /// <summary>Cached default full-chrome options for standard charts.</summary>
    public static AiChartMinimalOptions StandardDefault { get; } = new();

    /// <summary>Default minimal chrome for the Sparkline preset.</summary>
    public static AiChartMinimalOptions SparklineDefault { get; } = new(
        IncludePriceAxis: false,
        IncludeTimeAxis: false,
        IncludeLegend: false,
        IncludeGrid: false,
        PaddingPx: 2);
}

/// <summary>
/// Extended layout, series, normalization, baseline, and compact-mode options for <see cref="AiChartImageRenderer"/>.
/// When omitted (<c>null</c>) on <see cref="AiChartImageRequest"/>, the renderer executes the legacy standard candlestick path verbatim.
/// </summary>
public sealed record AiChartLayoutOptions(
    AiChartPreset? Preset = null,
    AiChartPrimarySeriesType SeriesType = AiChartPrimarySeriesType.Candlestick,
    ChartNormalizationMode Normalization = ChartNormalizationMode.None,
    int MinBarsToRender = AiChartLayoutOptions.DefaultMinBarsToRender,
    int? RequestedBarCount = null,
    AiChartBaselineOptions? Baseline = null,
    AiChartMinimalOptions? Minimal = null,
    AiChartYAxisScaleMode? YAxisScaleMode = null,
    decimal CompactVerticalPaddingPercent = AiChartLayoutOptions.DefaultCompactVerticalPaddingPercent,
    decimal MinLineBarSpacingPx = AiChartLayoutOptions.DefaultMinLineBarSpacingPx,
    int MinCompactImageWidthPx = AiChartLayoutOptions.DefaultMinCompactImageWidthPx,
    int MinCompactImageHeightPx = AiChartLayoutOptions.DefaultMinCompactImageHeightPx,
    int CompactChartMaxPixels = AiChartLayoutOptions.DefaultCompactChartMaxPixels,
    bool IncludeHeader = true)
{
    public const int DefaultMinBarsToRender = 2;
    public const decimal DefaultCompactVerticalPaddingPercent = 5.0m;
    public const decimal DefaultMinLineBarSpacingPx = 0.5m;
    public const int DefaultMinCompactImageWidthPx = 64;
    public const int DefaultMinCompactImageHeightPx = 20;
    public const int DefaultCompactChartMaxPixels = 32_768;

    /// <summary>Determines whether the requested image dimensions qualify for compact rendering mode.</summary>
    public bool IsCompact(int widthPx, int heightPx)
        => Preset == AiChartPreset.Sparkline
           || (Preset is null && widthPx > 0 && heightPx > 0 && (long)widthPx * heightPx <= CompactChartMaxPixels);

    /// <summary>Determines whether X coordinates should use subpixel positioning instead of integer pixel-column snapping.</summary>
    public bool UsesSubpixelX(int widthPx, int heightPx)
        => SeriesType != AiChartPrimarySeriesType.Candlestick || IsCompact(widthPx, heightPx);

    /// <summary>Effective minimum horizontal pixels per bar for the selected primary series type.</summary>
    public decimal EffectiveMinBarSpacingPx
        => SeriesType == AiChartPrimarySeriesType.Candlestick
            ? (decimal)AiChartImageStyle.MinBarSpacingPx
            : MinLineBarSpacingPx;

    /// <summary>Resolves the effective minimal chrome options, applying <see cref="AiChartMinimalOptions.SparklineDefault"/> when the Sparkline preset is active.</summary>
    public AiChartMinimalOptions ResolveMinimalOptions()
        => Minimal ?? (Preset == AiChartPreset.Sparkline ? AiChartMinimalOptions.SparklineDefault : AiChartMinimalOptions.StandardDefault);

    /// <summary>Creates a Sparkline preset configuration with optional overrides.</summary>
    public static AiChartLayoutOptions CreateSparkline(
        int? requestedBarCount = 60,
        AiChartBaselineOptions? baseline = null,
        AiChartPrimarySeriesType seriesType = AiChartPrimarySeriesType.CloseLine,
        ChartNormalizationMode normalization = ChartNormalizationMode.Index100,
        AiChartMinimalOptions? minimal = null)
    {
        return new AiChartLayoutOptions(
            Preset: AiChartPreset.Sparkline,
            SeriesType: seriesType,
            Normalization: normalization,
            MinBarsToRender: 2,
            RequestedBarCount: requestedBarCount,
            Baseline: baseline ?? new AiChartBaselineOptions(Mode: AiChartBaselineMode.Auto),
            Minimal: minimal ?? AiChartMinimalOptions.SparklineDefault,
            IncludeHeader: false);
    }

    /// <summary>
    /// Shared builder for <see cref="AiChartLayoutOptions"/> across Core batch export and MCP single/batch renderers.
    /// Returns <see langword="null"/> when legacy standard candlestick rendering applies.
    /// </summary>
    public static AiChartLayoutOptions? BuildResolved(
        AiChartPreset? preset,
        AiChartPrimarySeriesType baseSeriesType,
        ChartNormalizationMode normalization,
        int minBarsToRender,
        AiChartBaselineOptions? baseline,
        bool explicitBaseline,
        AiChartMinimalOptions? minimal,
        AiChartYAxisScaleMode? yAxisScaleMode,
        decimal? compactVerticalPaddingPercent,
        bool hasNonLegacyExtension,
        bool isUserSettings,
        bool isCompact,
        Models.Settings.ChartExportExtensionSettings? userExt,
        string defaultBaselineAboveColor,
        string defaultBaselineBelowColor,
        string defaultBaselineLineColor,
        decimal defaultCompactVerticalPaddingPercent,
        decimal minLineBarSpacingPx,
        int minCompactImageWidthPx,
        int minCompactImageHeightPx,
        int compactChartMaxPixels,
        int? requestedBarCount,
        bool effectiveIncludeHeader,
        AiChartPrimarySeriesType? seriesTypeOverride = null,
        AiChartYAxisScaleMode? yAxisScaleModeOverride = null)
    {
        AiChartPrimarySeriesType effectiveSeriesType = seriesTypeOverride ?? baseSeriesType;
        bool useExtended = isCompact
            || hasNonLegacyExtension
            || effectiveSeriesType != AiChartPrimarySeriesType.Candlestick
            || yAxisScaleModeOverride.HasValue;

        if (!useExtended)
        {
            return null;
        }

        AiChartBaselineOptions? resolvedBaseline = null;
        if (effectiveSeriesType != AiChartPrimarySeriesType.None && baseline is { } b && b.Mode != AiChartBaselineMode.Off)
        {
            string aboveColor = b.AboveColorHex ?? userExt?.BaselineAboveColor ?? defaultBaselineAboveColor;
            string belowColor = b.BelowColorHex ?? userExt?.BaselineBelowColor ?? defaultBaselineBelowColor;
            string lineColor = b.LineColorHex ?? userExt?.BaselineLineColor ?? defaultBaselineLineColor;

            AiChartBaselineLineStyle lineStyle = b.LineStyle;
            if (!explicitBaseline && userExt?.BaselineLineStyle is { } savedStyle && Enum.TryParse(savedStyle, ignoreCase: true, out AiChartBaselineLineStyle parsedStyle))
            {
                lineStyle = parsedStyle;
            }

            resolvedBaseline = b with
            {
                AboveColorHex = aboveColor,
                BelowColorHex = belowColor,
                LineColorHex = lineColor,
                LineStyle = lineStyle,
            };
        }

        AiChartYAxisScaleMode? effectiveYAxis = yAxisScaleModeOverride ?? yAxisScaleMode;
        if (effectiveSeriesType == AiChartPrimarySeriesType.None && effectiveYAxis is null)
        {
            effectiveYAxis = userExt?.IndicatorYAxisScaleMode is { } savedMode
                && Enum.TryParse(savedMode, ignoreCase: true, out AiChartYAxisScaleMode parsedMode)
                ? parsedMode
                : AiChartYAxisScaleMode.IndicatorAuto;
        }

        return new AiChartLayoutOptions(
            Preset: effectiveSeriesType == AiChartPrimarySeriesType.None ? null : preset,
            SeriesType: effectiveSeriesType,
            Normalization: effectiveSeriesType == AiChartPrimarySeriesType.None ? ChartNormalizationMode.None : normalization,
            MinBarsToRender: minBarsToRender,
            RequestedBarCount: requestedBarCount,
            Baseline: resolvedBaseline,
            Minimal: minimal,
            YAxisScaleMode: effectiveYAxis,
            CompactVerticalPaddingPercent: compactVerticalPaddingPercent ?? defaultCompactVerticalPaddingPercent,
            MinLineBarSpacingPx: minLineBarSpacingPx,
            MinCompactImageWidthPx: minCompactImageWidthPx,
            MinCompactImageHeightPx: minCompactImageHeightPx,
            CompactChartMaxPixels: compactChartMaxPixels,
            IncludeHeader: effectiveIncludeHeader);
    }
}
