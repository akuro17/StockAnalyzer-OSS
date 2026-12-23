using System.Text.Json.Serialization;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Export;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.Export;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>One ordered member of the opt-in same-axis multi-symbol comparison.</summary>
public sealed record ComparisonSeriesSettingItem(string Symbol, ChartType ChartType = ChartType.Line, string? Color = null, bool Visible = true);

/// <summary>
/// Represents global chart configuration settings.
/// GS-1-1: This is an application-wide setting record.
/// </summary>
public sealed record GlobalChartSettings
{
    /// <summary>
    /// GS-3-1: Default stroke thickness for drawing objects (DIP).
    /// Range: 0.1 to 10.0, Default: 1.0.
    /// </summary>
    public double DefaultStrokeThickness { get; init; } = 1.0;

    // --- Drawing Tool Settings ---
    public string DrawingDefaultColor { get; init; } = ChartSettingsConstants.DefaultDrawingColor;
    public string DrawingHandleColor { get; init; } = ChartSettingsConstants.DefaultDrawingHandleColor;

    /// <summary>
    /// Highlight color for a drawing object's reference/anchor control point
    /// (the pivot used for future rotation and extension-line operations).
    /// </summary>
    public string AnchorPointColor { get; init; } = ChartSettingsConstants.DefaultAnchorPointColor;
    public float DrawingFontSize { get; init; } = ChartSettingsConstants.DefaultDrawingFontSize;
    public float DrawingIconFontSize { get; init; } = ChartSettingsConstants.DefaultDrawingIconFontSize;
    public bool SmartGuidesEnabled { get; init; } = ChartSettingsConstants.DefaultSmartGuidesEnabled;
    public double SmartGuideSnapDistance { get; init; } = ChartSettingsConstants.DefaultSmartGuideSnapDistance;

    /// <summary>
    /// How long a selected drawing object's control point handles stay visible with no pointer
    /// activity before auto-deselecting. Range: 1 to 60 seconds, Default: 5.
    /// </summary>
    public int ControlPointHideTimeoutSeconds { get; init; } = ChartSettingsConstants.DefaultControlPointHideTimeoutSeconds;

    /// <summary>
    /// Whether a fixed-point drawing tool (e.g. TrendLine, Rectangle) reverts to Pointer or stays
    /// active for continuous drawing once a shape finishes placing its last point.
    /// </summary>
    public Models.DrawingToolContinuationMode DrawingToolContinuationMode { get; init; } = Models.DrawingToolContinuationMode.ReturnToPointer;

    /// <summary>
    /// Whether linking drawings from the Layers Panel snaps the children's anchor points to the parent's
    /// anchor point or keeps their current relative position.
    /// </summary>
    public Models.DrawingLinkMode DrawingLinkMode { get; init; } = Models.DrawingLinkMode.SnapToParentAnchorPoint;

    /// <summary>
    /// GS-5: Whether crosshair axis labels are visible.
    /// </summary>
    public bool CrosshairLabelVisible { get; init; } = true;

    public float GhostProjectionFontSize { get; init; } = 12.0f;
    public bool ShowGhostLabelsOnHoverOnly { get; init; } = true;
    public List<string> ComparisonTargets { get; init; } = new();
    public List<RelativePerformancePreset> RelativePerformancePresets { get; init; } = new();
    public bool ShowFloatingTooltip { get; init; } = false;
    public ComparisonMode RelativePerformanceMode { get; init; } = ComparisonMode.Performance;
    public int ComparisonZScorePeriod { get; init; } = ComparisonSeriesDefaults.DefaultZScorePeriod;
    public bool ShowTickerInsteadOfValue { get; init; } = false;
    public bool UseSameAxisComparison { get; init; } = false;
    public List<ComparisonSeriesSettingItem> ComparisonSeries { get; init; } = new();
    public ChartNormalizationMode ComparisonNormalization { get; init; } = ChartNormalizationMode.Index100;

    // --- Layout & Visuals ---
    public float TopMargin { get; init; } = ChartConstants.MarginTop;
    public float BottomMargin { get; init; } = ChartConstants.MarginBottom;
    public float RightMargin { get; init; } = ChartConstants.MarginRight;
    public float LeftMargin { get; init; } = ChartConstants.MarginLeft;
    public bool IsSubWindowVisible { get; init; } = true;

    // --- Chart Image Export Dialog Preferences ---
    public string? ExportImageDirectory { get; init; } = null;
    public ImageExportFormat ExportImageFormat { get; init; } = ImageExportFormat.Png;
    public ChartExportSizeMode ExportImageSizeMode { get; init; } = ChartExportSizeMode.CurrentWindow;
    public int? ExportImageCustomWidth { get; init; } = null;
    public int? ExportImageCustomHeight { get; init; } = null;
    public bool ExportImageLockAspectRatio { get; init; } = true;
    public ChartExportCustomSizingMode? ExportImageCustomSizingMode { get; init; } = null;
    public ChartExportRatioBaseAxis ExportImageRatioBaseAxis { get; init; } = ChartExportRatioBaseAxis.Width;
    public decimal ExportImageAspectRatioPercent { get; init; } = ChartImageExportLimits.DefaultAspectRatioPercent;
    public int ExportImageQuality { get; init; } = ChartImageExportLimits.DefaultQuality;
    public string? ExportImageThemeName { get; init; } = null;

    /// <summary>
    /// Optional default preferences for extended chart image export options (transparency, indicator export, normalization, baseline).
    /// </summary>
    public ChartExportExtensionSettings? ExportExtension { get; init; } = null;
    public bool ExportImageIncludeVisualHeader { get; init; } = true;
    public bool ExportImageIncludeSymbol { get; init; } = true;
    public bool ExportImageIncludeCompanyName { get; init; } = true;
    public bool ExportImageIncludeTimeframe { get; init; } = true;
    public bool ExportImageIncludeDateRange { get; init; } = true;
    public bool ExportImageIncludeIndicators { get; init; } = true;
    public bool ExportImageIncludeBrand { get; init; } = true;
    public bool ExportImageEmbedFileMetadata { get; init; } = true;
    public bool ExportImageIncludeCrosshair { get; init; } = false;

    /// <summary>
    /// When enabled, indicator calculation fetches extra out-of-display-range historical bars
    /// (sized to the largest active single-Period indicator) so long-period indicators do not
    /// show a leading gap within the currently displayed candle range. Default disabled.
    /// </summary>
    public bool EnableExtendedLookbackForIndicators { get; init; } = false;

    // --- Candlestick / OHLC / Heikin Ashi ---
    public string CandlestickBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string CandlestickBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public string CandlestickNeutralColor { get; init; } = ChartSettingsConstants.DefaultNeutralColor;
    public string OhlcBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string OhlcBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public string HeikinBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string HeikinBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;

    // --- Line / Area ---
    public string LineColor { get; init; } = ChartSettingsConstants.DefaultLineColor;
    public string AreaBaseColor { get; init; } = ChartSettingsConstants.DefaultAreaColor;
    public bool ShowLineMarkers { get; init; } = false;
    public bool ShowAreaMarkers { get; init; } = false;

    // --- Dot ---
    public string DotUpColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string DotDownColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public string DotNaturalColor { get; init; } = ChartSettingsConstants.DefaultNeutralColor;
    public double DotBaseRadius { get; init; } = ChartSettingsConstants.DefaultDotBaseRadius;
    public Models.DotShapeType DotShape { get; init; } = Models.DotShapeType.Circle;
    public Models.PriceType DotPriceType { get; init; } = Models.PriceType.Close;

    // --- Renko ---
    public Models.ChartSizingMode RenkoSizingMode { get; init; } = Models.ChartSizingMode.AutoAtr;
    public decimal RenkoBrickSize { get; init; } = 1.0m;
    public decimal RenkoBrickPercent { get; init; } = 1.0m;
    public int RenkoAtrPeriod { get; init; } = 14;
    public decimal RenkoAtrMultiplier { get; init; } = 1.0m;
    public string RenkoBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string RenkoBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public bool RenkoShowMultiWavePatterns { get; init; } = false;
    public int RenkoMultiWaveMaxLines { get; init; } = 5;
    public string RenkoMultiWaveBullishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBullishColor;
    public string RenkoMultiWaveBearishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBearishColor;
    public bool RenkoShowGhostProjections { get; init; } = false;
    public Models.ChartRoundingMode RenkoRoundingMode { get; init; } = Models.ChartRoundingMode.None;
    public Models.AutoFallbackMode RenkoFallbackMode { get; init; } = Models.AutoFallbackMode.Percentage;
    public int RenkoReversal { get; init; } = ChartConstants.DefaultRenkoReversalBricks;
    public float RenkoGhostProjectionFontSize { get; init; } = 11.0f;
    public bool RenkoShowGhostLabelsOnHoverOnly { get; init; } = true;

    // --- Kagi ---
    public Models.ChartSizingMode KagiReversalMode { get; init; } = Models.ChartSizingMode.AutoAtr;
    public decimal KagiReversalAmount { get; init; } = 1.0m;
    public decimal KagiReversalPercent { get; init; } = 1.0m;
    public int KagiAtrPeriod { get; init; } = 14;
    public decimal KagiAtrMultiplier { get; init; } = 1.0m;
    public string KagiBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string KagiBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public Models.ChartRoundingMode KagiRoundingMode { get; init; } = Models.ChartRoundingMode.None;
    public Models.AutoFallbackMode KagiFallbackMode { get; init; } = Models.AutoFallbackMode.Percentage;
    public float KagiLineThickness { get; init; } = 1.0f;
    public int KagiInitialColumn { get; init; } = 0;
    public bool KagiShowMultiWavePatterns { get; init; } = false;
    public int KagiMultiWaveMaxLines { get; init; } = 5;
    public string KagiMultiWaveBullishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBullishColor;
    public string KagiMultiWaveBearishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBearishColor;
    public bool KagiShowGhostProjections { get; init; } = false;
    public float KagiGhostProjectionFontSize { get; init; } = 11.0f;
    public bool KagiShowGhostLabelsOnHoverOnly { get; init; } = true;

    // --- Point & Figure ---
    public Models.ChartSizingMode PnfSizingMode { get; init; } = Models.ChartSizingMode.AutoAtr;
    public decimal PnfBoxSize { get; init; } = 1.0m;
    public int PnfAtrPeriod { get; init; } = 14;
    public decimal PnfAtrMultiplier { get; init; } = 1.0m;
    public int PnfReversal { get; init; } = 3;
    public string PnfBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string PnfBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public bool PnfShowDoubleBreakout { get; init; } = false;
    public bool PnfShowTripleBreakout { get; init; } = false;
    public bool PnfShowTrendlineBreakout { get; init; } = false;
    public bool PnfShowTriangleBreakout { get; init; } = false;
    public bool PnfShowCatapultBreakout { get; init; } = false;
    public string PnfBreakoutBullishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBullishColor;
    public string PnfBreakoutBearishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBearishColor;
    public decimal PnfBoxPercent { get; init; } = 1.0m;
    public Models.ChartRoundingMode PnfRoundingMode { get; init; } = Models.ChartRoundingMode.None;
    public Models.AutoFallbackMode PnfFallbackMode { get; init; } = Models.AutoFallbackMode.Percentage;
    public bool PnfShowMultiWavePatterns { get; init; } = false;
    public int PnfMultiWaveMaxLines { get; init; } = 5;
    public bool PnfShowGhostProjections { get; init; } = false;
    public float PnfGhostProjectionFontSize { get; init; } = 11.0f;
    public bool PnfShowGhostLabelsOnHoverOnly { get; init; } = true;

    // --- Three Line Break ---
    public string ThreeLineBreakBullishColor { get; init; } = ChartSettingsConstants.DefaultBullishColor;
    public string ThreeLineBreakBearishColor { get; init; } = ChartSettingsConstants.DefaultBearishColor;
    public bool ThreeLineBreakShowMultiWavePatterns { get; init; } = false;
    public int ThreeLineBreakMultiWaveMaxLines { get; init; } = 5;
    public string ThreeLineBreakMultiWaveBullishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBullishColor;
    public string ThreeLineBreakMultiWaveBearishColor { get; init; } = ChartSettingsConstants.DefaultBreakoutBearishColor;
    public bool ThreeLineBreakShowGhostProjections { get; init; } = false;
    public float ThreeLineBreakGhostProjectionFontSize { get; init; } = 11.0f;
    public bool ThreeLineBreakShowGhostLabelsOnHoverOnly { get; init; } = true;

    // --- Reverse Watch ---
    public string ReverseWatchPhase1Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase1;
    public string ReverseWatchPhase2Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase2;
    public string ReverseWatchPhase3Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase3;
    public string ReverseWatchPhase4Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase4;
    public string ReverseWatchPhase5Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase5;
    public string ReverseWatchPhase6Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase6;
    public string ReverseWatchPhase7Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase7;
    public string ReverseWatchPhase8Color { get; init; } = ChartSettingsConstants.DefaultReverseWatchPhase8;
    public bool ShowReverseWatchGrid { get; init; } = true;
    public bool ReverseWatchIsMaBased { get; init; } = true;
    public bool ReverseWatchIsLogScaleVolume { get; init; } = false;
    public int ReverseWatchPeriod { get; init; } = StockAnalyzer.Core.ChartConstants.DefaultReverseWatchPeriod;
    public int ReverseWatchDataCount { get; init; } = 100;
    public float ReverseWatchLineThickness { get; init; } = 1.0f;

    // --- Seasonality Chart ---
    /// <summary>Starting month (1..12) for the seasonality 1-year cycle (default: 1 = January, 4 = April).</summary>
    public uint SeasonalityStartMonth { get; init; } = ChartSettingsConstants.DefaultSeasonalityStartMonth;

    /// <summary>Radius (DIP) for the newest-year endpoint marker in Polar Clock mode (default: 4.5).</summary>
    public float SeasonalityEndpointMarkerRadius { get; init; } = ChartSettingsConstants.DefaultSeasonalityEndpointMarkerRadius;

    /// <summary>Matrix orientation for the monthly returns table (Mode "Monthly"). Default: MonthsAsRows.</summary>
    public StockAnalyzer.Core.Analysis.SeasonalityMonthlyTableOrientation SeasonalityMonthlyTableOrientation { get; init; } =
        ChartSettingsConstants.DefaultSeasonalityMonthlyTableOrientation;

    /// <summary>
    /// Number of most-recent calendar years overlaid on the seasonality chart. The persistent single
    /// source of truth: the chart tab's own "Years to overlay" input syncs to this value.
    /// Range: <see cref="SeasonalityChartConstants.MinYearsToOverlay"/> ..
    /// <see cref="SeasonalityChartConstants.MaxYearsToOverlay"/>, Default: 10.
    /// </summary>
    public uint SeasonalityYearsToOverlay { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearsToOverlay;

    /// <summary>
    /// Common stroke width (DIP) applied to every per-year trace on the seasonality overlay plots
    /// (polar clock and linear year overlay). The chart tab's per-year rows can override this for a
    /// single calendar year for the session; only this common value persists. Range:
    /// <see cref="ChartSettingsConstants.MinSeasonalityLineThickness"/> ..
    /// <see cref="ChartSettingsConstants.MaxSeasonalityLineThickness"/>, Default: 1.0.
    /// </summary>
    public float SeasonalityLineThickness { get; init; } = ChartSettingsConstants.DefaultSeasonalityLineThickness;

    /// <summary>Font size (DIP) for the seasonality plot legend rows (year + annual change).</summary>
    public float SeasonalityLegendFontSize { get; init; } = ChartSettingsConstants.DefaultSeasonalityFontSize;

    /// <summary>Font size (DIP) for the seasonality plot month labels and rho grid labels.</summary>
    public float SeasonalityAxisFontSize { get; init; } = ChartSettingsConstants.DefaultSeasonalityFontSize;

    /// <summary>Font size (DIP) for the seasonality monthly-returns table cells and headers.</summary>
    public float SeasonalityMonthlyTableFontSize { get; init; } = ChartSettingsConstants.DefaultSeasonalityFontSize;

    /// <summary>Positive-cell (up) color for the seasonality monthly-returns table.</summary>
    public string SeasonalityMonthlyUpColor { get; init; } = ChartSettingsConstants.DefaultSeasonalityMonthlyUpColor;

    /// <summary>Negative-cell (down) color for the seasonality monthly-returns table.</summary>
    public string SeasonalityMonthlyDownColor { get; init; } = ChartSettingsConstants.DefaultSeasonalityMonthlyDownColor;

    /// <summary>Neutral-cell (no change / zero) color for the seasonality monthly-returns table.</summary>
    public string SeasonalityMonthlyNeutralColor { get; init; } = ChartSettingsConstants.DefaultSeasonalityMonthlyNeutralColor;

    /// <summary>Per-year overlay palette by recency slot (1 = newest year .. 10, then wraps).</summary>
    public string SeasonalityYearColor1 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor1;
    public string SeasonalityYearColor2 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor2;
    public string SeasonalityYearColor3 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor3;
    public string SeasonalityYearColor4 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor4;
    public string SeasonalityYearColor5 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor5;
    public string SeasonalityYearColor6 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor6;
    public string SeasonalityYearColor7 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor7;
    public string SeasonalityYearColor8 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor8;
    public string SeasonalityYearColor9 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor9;
    public string SeasonalityYearColor10 { get; init; } = ChartSettingsConstants.DefaultSeasonalityYearColor10;

    // --- Backtest Results equity curve ---
    /// <summary>What switches the equity curve color (persisted as a number; see <see cref="BacktestEquityColorMode"/>).</summary>
    public BacktestEquityColorMode BacktestEquityColorMode { get; init; } = ChartSettingsConstants.DefaultBacktestEquityColorMode;

    /// <summary>Equity curve color of the Single mode and of the one-point dot in every mode.</summary>
    public string BacktestEquityLineColor { get; init; } = ChartSettingsConstants.DefaultBacktestEquityLineColor;

    /// <summary>Up segment (PreviousBar) / at-a-high segment (Drawdown) color.</summary>
    public string BacktestEquityUpColor { get; init; } = ChartSettingsConstants.DefaultBacktestEquityUpColor;

    /// <summary>Down segment (PreviousBar) / drawdown segment (Drawdown) color.</summary>
    public string BacktestEquityDownColor { get; init; } = ChartSettingsConstants.DefaultBacktestEquityDownColor;

    // --- Scatter Analysis Heatmap ---
    public string ScatterHeatmapUpColor { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapUpColor;
    public string ScatterHeatmapNeutralColor { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapNeutralColor;
    public string ScatterHeatmapDownColor { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapDownColor;
    public double ScatterHeatmapThresholdPercent { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapThresholdPercent;
    public double ScatterHeatmapMultiplier { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapMultiplier;
    public uint ScatterHeatmapStepCount { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapStepCount;
    public double ScatterHeatmapFontSize { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapFontSize;
    public string ScatterHeatmapTextColor { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapTextColor;
    public StockAnalyzer.Core.Models.Analysis.HeatmapTextAlignment ScatterHeatmapTextAlignment { get; init; } = ChartSettingsConstants.DefaultScatterHeatmapTextAlignment;

    /// <summary>
    /// GS-14-1: Schema version for future migration support.
    /// </summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>
    /// GS-3-2: Validates and recovers numeric constraints for settings.
    /// </summary>
    public GlobalChartSettings Validate()
    {
        double thickness = DefaultStrokeThickness;
        if (double.IsNaN(thickness) || double.IsInfinity(thickness) || thickness < 0.1 || thickness > 10.0)
        {
            thickness = 1.0; // Fallback recovered value
        }

        // GS-3-2: Migration/Auto-Heal: Detect old rainbow defaults for Reverse Watch and replace with semantic ones
        bool IsOld(string? val, string target)
        {
            if (string.IsNullOrEmpty(val)) return false;
            string t6 = target.ToUpperInvariant();
            string t8 = "#FF" + t6.TrimStart('#');
            string v = val.ToUpperInvariant();
            return v == t6 || v == t8;
        }

        bool isOldRainbow =
            IsOld(ReverseWatchPhase1Color, "#FF0000") &&
            IsOld(ReverseWatchPhase2Color, "#FFA500") &&
            IsOld(ReverseWatchPhase3Color, "#FFFF00") &&
            IsOld(ReverseWatchPhase4Color, "#008000") &&
            IsOld(ReverseWatchPhase5Color, "#0000FF") &&
            IsOld(ReverseWatchPhase6Color, "#4B0082") &&
            IsOld(ReverseWatchPhase7Color, "#EE82EE") &&
            IsOld(ReverseWatchPhase8Color, "#808080");

        // Migration of the Scatter Heatmap palette: two former default palettes (the original green/red one and the
        // short-lived blue/red one, see the Legacy* constants) are replaced by the current defaults.
        // Boundary: the palette is replaced only when ALL THREE colours equal one former default palette; a palette that
        // differs in even one colour is kept as the user saved it. A user who deliberately picks a former default palette
        // is replaced on the next load. Revisit if a persisted schema marker (SchemaVersion, currently unused) is
        // introduced for another reason.
        bool isOldHeatmapPalette =
            (IsOld(ScatterHeatmapUpColor, ChartSettingsConstants.LegacyScatterHeatmapGreenRedUpColor) &&
             IsOld(ScatterHeatmapNeutralColor, ChartSettingsConstants.LegacyScatterHeatmapGreenRedNeutralColor) &&
             IsOld(ScatterHeatmapDownColor, ChartSettingsConstants.LegacyScatterHeatmapGreenRedDownColor)) ||
            (IsOld(ScatterHeatmapUpColor, ChartSettingsConstants.LegacyScatterHeatmapBlueRedUpColor) &&
             IsOld(ScatterHeatmapNeutralColor, ChartSettingsConstants.LegacyScatterHeatmapBlueRedNeutralColor) &&
             IsOld(ScatterHeatmapDownColor, ChartSettingsConstants.LegacyScatterHeatmapBlueRedDownColor));

        static bool IsValidHexColor(string? color)
        {
            if (string.IsNullOrWhiteSpace(color)) return false;
            string c = color.Trim();
            if (!c.StartsWith('#')) return false;
            if (c.Length != 7 && c.Length != 9) return false;
            for (int i = 1; i < c.Length; i++)
            {
                char ch = c[i];
                if (!((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'F') || (ch >= 'a' && ch <= 'f')))
                    return false;
            }
            return true;
        }

        static float SanitizeMargin(float value, float fallback)
        {
            if (!float.IsFinite(value)) return fallback;
            return Math.Clamp(value, ChartConstants.MinChartMargin, ChartConstants.MaxChartMargin);
        }

        static float SanitizeFinitePositiveFloat(float value, float min, float max, float fallback)
        {
            if (!float.IsFinite(value) || value <= 0f) return fallback;
            return Math.Clamp(value, min, max);
        }

        double snapDistance = SmartGuideSnapDistance;
        if (double.IsNaN(snapDistance) || double.IsInfinity(snapDistance) ||
            snapDistance <= 0.0 ||
            snapDistance < ChartSettingsConstants.MinSmartGuideSnapDistance ||
            snapDistance > ChartSettingsConstants.MaxSmartGuideSnapDistance)
        {
            snapDistance = ChartSettingsConstants.DefaultSmartGuideSnapDistance;
        }

        var resolvedCustomSizingMode = ResolveEffectiveExportCustomSizingMode(
            ExportImageCustomSizingMode,
            ExportImageLockAspectRatio);

        var result = this with
        {
            DefaultStrokeThickness = thickness,
            DrawingFontSize = SanitizeFinitePositiveFloat(DrawingFontSize, ChartSettingsConstants.MinDrawingFontSize, ChartSettingsConstants.MaxDrawingFontSize, ChartSettingsConstants.DefaultDrawingFontSize),
            DrawingIconFontSize = SanitizeFinitePositiveFloat(DrawingIconFontSize, ChartSettingsConstants.MinDrawingIconFontSize, ChartSettingsConstants.MaxDrawingIconFontSize, ChartSettingsConstants.DefaultDrawingIconFontSize),
            DrawingDefaultColor = IsValidHexColor(DrawingDefaultColor) ? DrawingDefaultColor : ChartSettingsConstants.DefaultDrawingColor,
            DrawingHandleColor = IsValidHexColor(DrawingHandleColor) ? DrawingHandleColor : ChartSettingsConstants.DefaultDrawingHandleColor,
            AnchorPointColor = IsValidHexColor(AnchorPointColor) ? AnchorPointColor : ChartSettingsConstants.DefaultAnchorPointColor,
            SmartGuidesEnabled = SmartGuidesEnabled,
            SmartGuideSnapDistance = snapDistance,
            DrawingLinkMode = Enum.IsDefined(DrawingLinkMode) ? DrawingLinkMode : DrawingLinkMode.SnapToParentAnchorPoint,
            ControlPointHideTimeoutSeconds = Math.Clamp(ControlPointHideTimeoutSeconds, ChartSettingsConstants.MinControlPointHideTimeoutSeconds, ChartSettingsConstants.MaxControlPointHideTimeoutSeconds),
            GhostProjectionFontSize = SanitizeFinitePositiveFloat(GhostProjectionFontSize, ChartSettingsConstants.MinGhostProjectionFontSize, ChartSettingsConstants.MaxGhostProjectionFontSize, ChartSettingsConstants.DefaultDrawingFontSize),
            DotBaseRadius = double.IsNaN(DotBaseRadius) || double.IsInfinity(DotBaseRadius) || DotBaseRadius <= 0.0
                ? ChartSettingsConstants.DefaultDotBaseRadius
                : Math.Clamp(DotBaseRadius, ChartSettingsConstants.MinDotBaseRadius, ChartSettingsConstants.MaxDotBaseRadius),
            DotUpColor = IsValidHexColor(DotUpColor) ? DotUpColor : ChartSettingsConstants.DefaultBullishColor,
            DotDownColor = IsValidHexColor(DotDownColor) ? DotDownColor : ChartSettingsConstants.DefaultBearishColor,
            DotNaturalColor = IsValidHexColor(DotNaturalColor) ? DotNaturalColor : ChartSettingsConstants.DefaultNeutralColor,
            DotShape = Enum.IsDefined(DotShape) ? DotShape : DotShapeType.Circle,
            DotPriceType = Enum.IsDefined(DotPriceType) ? DotPriceType : PriceType.Close,
            RenkoAtrPeriod = Math.Clamp(RenkoAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMinAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMaxAtrPeriod),
            KagiAtrPeriod = Math.Clamp(KagiAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMinAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMaxAtrPeriod),
            KagiLineThickness = SanitizeFinitePositiveFloat(KagiLineThickness, ChartSettingsConstants.MinBlockChartLineThickness, ChartSettingsConstants.MaxBlockChartLineThickness, ChartSettingsConstants.DefaultBlockChartLineThickness),
            PnfAtrPeriod = Math.Clamp(PnfAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMinAtrPeriod, IndicatorDefaultConstants.BlockChartOverlayMaxAtrPeriod),
            PnfReversal = Math.Clamp(PnfReversal, ChartSettingsConstants.MinPnfReversal, ChartSettingsConstants.MaxPnfReversal),
            PnfBoxPercent = Math.Clamp(PnfBoxPercent, ChartSettingsConstants.MinBlockChartPercentage, ChartSettingsConstants.MaxBlockChartPercentage),
            ComparisonZScorePeriod = Math.Clamp(ComparisonZScorePeriod, 1, ComparisonSeriesDefaults.MaxZScorePeriod),
            ComparisonNormalization = ComparisonNormalization is ChartNormalizationMode.Index100 or ChartNormalizationMode.PercentChange
                ? ComparisonNormalization
                : ChartNormalizationMode.Index100,
            ComparisonSeries = SanitizeComparisonSeries(ComparisonSeries),
            ReverseWatchPeriod = Math.Clamp(ReverseWatchPeriod, ChartSettingsConstants.MinReverseWatchPeriod, ChartSettingsConstants.MaxReverseWatchPeriod),
            ReverseWatchDataCount = Math.Clamp(ReverseWatchDataCount, ChartSettingsConstants.MinReverseWatchDataCount, ChartSettingsConstants.MaxReverseWatchDataCount),
            ReverseWatchLineThickness = SanitizeFinitePositiveFloat(ReverseWatchLineThickness, ChartSettingsConstants.MinReverseWatchLineThickness, ChartSettingsConstants.MaxReverseWatchLineThickness, ChartSettingsConstants.DefaultReverseWatchLineThickness),
            SeasonalityStartMonth = Math.Clamp(
                SeasonalityStartMonth,
                ChartSettingsConstants.MinSeasonalityStartMonth,
                ChartSettingsConstants.MaxSeasonalityStartMonth),
            SeasonalityEndpointMarkerRadius = SanitizeFinitePositiveFloat(
                SeasonalityEndpointMarkerRadius,
                ChartSettingsConstants.MinSeasonalityEndpointMarkerRadius,
                ChartSettingsConstants.MaxSeasonalityEndpointMarkerRadius,
                ChartSettingsConstants.DefaultSeasonalityEndpointMarkerRadius),
            SeasonalityMonthlyTableOrientation = Enum.IsDefined(SeasonalityMonthlyTableOrientation)
                ? SeasonalityMonthlyTableOrientation
                : ChartSettingsConstants.DefaultSeasonalityMonthlyTableOrientation,
            SeasonalityYearsToOverlay = Math.Clamp(
                SeasonalityYearsToOverlay,
                SeasonalityChartConstants.MinYearsToOverlay,
                SeasonalityChartConstants.MaxYearsToOverlay),
            SeasonalityLineThickness = SanitizeFinitePositiveFloat(
                SeasonalityLineThickness,
                ChartSettingsConstants.MinSeasonalityLineThickness,
                ChartSettingsConstants.MaxSeasonalityLineThickness,
                ChartSettingsConstants.DefaultSeasonalityLineThickness),
            SeasonalityLegendFontSize = SanitizeFinitePositiveFloat(SeasonalityLegendFontSize, ChartSettingsConstants.MinDrawingFontSize, ChartSettingsConstants.MaxDrawingFontSize, ChartSettingsConstants.DefaultSeasonalityFontSize),
            SeasonalityAxisFontSize = SanitizeFinitePositiveFloat(SeasonalityAxisFontSize, ChartSettingsConstants.MinDrawingFontSize, ChartSettingsConstants.MaxDrawingFontSize, ChartSettingsConstants.DefaultSeasonalityFontSize),
            SeasonalityMonthlyTableFontSize = SanitizeFinitePositiveFloat(SeasonalityMonthlyTableFontSize, ChartSettingsConstants.MinDrawingFontSize, ChartSettingsConstants.MaxDrawingFontSize, ChartSettingsConstants.DefaultSeasonalityFontSize),
            SeasonalityMonthlyUpColor = IsValidHexColor(SeasonalityMonthlyUpColor) ? SeasonalityMonthlyUpColor : ChartSettingsConstants.DefaultSeasonalityMonthlyUpColor,
            SeasonalityMonthlyDownColor = IsValidHexColor(SeasonalityMonthlyDownColor) ? SeasonalityMonthlyDownColor : ChartSettingsConstants.DefaultSeasonalityMonthlyDownColor,
            SeasonalityMonthlyNeutralColor = IsValidHexColor(SeasonalityMonthlyNeutralColor) ? SeasonalityMonthlyNeutralColor : ChartSettingsConstants.DefaultSeasonalityMonthlyNeutralColor,
            SeasonalityYearColor1 = IsValidHexColor(SeasonalityYearColor1) ? SeasonalityYearColor1 : ChartSettingsConstants.DefaultSeasonalityYearColor1,
            SeasonalityYearColor2 = IsValidHexColor(SeasonalityYearColor2) ? SeasonalityYearColor2 : ChartSettingsConstants.DefaultSeasonalityYearColor2,
            SeasonalityYearColor3 = IsValidHexColor(SeasonalityYearColor3) ? SeasonalityYearColor3 : ChartSettingsConstants.DefaultSeasonalityYearColor3,
            SeasonalityYearColor4 = IsValidHexColor(SeasonalityYearColor4) ? SeasonalityYearColor4 : ChartSettingsConstants.DefaultSeasonalityYearColor4,
            SeasonalityYearColor5 = IsValidHexColor(SeasonalityYearColor5) ? SeasonalityYearColor5 : ChartSettingsConstants.DefaultSeasonalityYearColor5,
            SeasonalityYearColor6 = IsValidHexColor(SeasonalityYearColor6) ? SeasonalityYearColor6 : ChartSettingsConstants.DefaultSeasonalityYearColor6,
            SeasonalityYearColor7 = IsValidHexColor(SeasonalityYearColor7) ? SeasonalityYearColor7 : ChartSettingsConstants.DefaultSeasonalityYearColor7,
            SeasonalityYearColor8 = IsValidHexColor(SeasonalityYearColor8) ? SeasonalityYearColor8 : ChartSettingsConstants.DefaultSeasonalityYearColor8,
            SeasonalityYearColor9 = IsValidHexColor(SeasonalityYearColor9) ? SeasonalityYearColor9 : ChartSettingsConstants.DefaultSeasonalityYearColor9,
            SeasonalityYearColor10 = IsValidHexColor(SeasonalityYearColor10) ? SeasonalityYearColor10 : ChartSettingsConstants.DefaultSeasonalityYearColor10,
            BacktestEquityColorMode = Enum.IsDefined(BacktestEquityColorMode) ? BacktestEquityColorMode : ChartSettingsConstants.DefaultBacktestEquityColorMode,
            BacktestEquityLineColor = IsValidHexColor(BacktestEquityLineColor) ? BacktestEquityLineColor : ChartSettingsConstants.DefaultBacktestEquityLineColor,
            BacktestEquityUpColor = IsValidHexColor(BacktestEquityUpColor) ? BacktestEquityUpColor : ChartSettingsConstants.DefaultBacktestEquityUpColor,
            BacktestEquityDownColor = IsValidHexColor(BacktestEquityDownColor) ? BacktestEquityDownColor : ChartSettingsConstants.DefaultBacktestEquityDownColor,
            ScatterHeatmapUpColor = IsValidHexColor(ScatterHeatmapUpColor) ? ScatterHeatmapUpColor : ChartSettingsConstants.DefaultScatterHeatmapUpColor,
            ScatterHeatmapNeutralColor = IsValidHexColor(ScatterHeatmapNeutralColor) ? ScatterHeatmapNeutralColor : ChartSettingsConstants.DefaultScatterHeatmapNeutralColor,
            ScatterHeatmapDownColor = IsValidHexColor(ScatterHeatmapDownColor) ? ScatterHeatmapDownColor : ChartSettingsConstants.DefaultScatterHeatmapDownColor,
            ScatterHeatmapThresholdPercent = double.IsNaN(ScatterHeatmapThresholdPercent) || double.IsInfinity(ScatterHeatmapThresholdPercent)
                ? ChartSettingsConstants.DefaultScatterHeatmapThresholdPercent
                : Math.Clamp(ScatterHeatmapThresholdPercent, ChartSettingsConstants.MinScatterHeatmapThresholdPercent, ChartSettingsConstants.MaxScatterHeatmapThresholdPercent),
            ScatterHeatmapMultiplier = double.IsNaN(ScatterHeatmapMultiplier) || double.IsInfinity(ScatterHeatmapMultiplier)
                ? ChartSettingsConstants.DefaultScatterHeatmapMultiplier
                : Math.Clamp(ScatterHeatmapMultiplier, ChartSettingsConstants.MinScatterHeatmapMultiplier, ChartSettingsConstants.MaxScatterHeatmapMultiplier),
            ScatterHeatmapStepCount = Math.Clamp(ScatterHeatmapStepCount, ChartSettingsConstants.MinScatterHeatmapStepCount, ChartSettingsConstants.MaxScatterHeatmapStepCount),
            ScatterHeatmapFontSize = double.IsNaN(ScatterHeatmapFontSize) || double.IsInfinity(ScatterHeatmapFontSize)
                ? ChartSettingsConstants.DefaultScatterHeatmapFontSize
                : Math.Clamp(ScatterHeatmapFontSize, ChartSettingsConstants.MinScatterHeatmapFontSize, ChartSettingsConstants.MaxScatterHeatmapFontSize),
            ScatterHeatmapTextColor = IsValidHexColor(ScatterHeatmapTextColor) ? ScatterHeatmapTextColor : ChartSettingsConstants.DefaultScatterHeatmapTextColor,
            ScatterHeatmapTextAlignment = Enum.IsDefined(ScatterHeatmapTextAlignment) ? ScatterHeatmapTextAlignment : ChartSettingsConstants.DefaultScatterHeatmapTextAlignment,
            TopMargin = SanitizeMargin(TopMargin, ChartConstants.MarginTop),
            BottomMargin = SanitizeMargin(BottomMargin, ChartConstants.MarginBottom),
            RightMargin = SanitizeMargin(RightMargin, ChartConstants.MarginRight),
            LeftMargin = SanitizeMargin(LeftMargin, ChartConstants.MarginLeft),
            ExportImageDirectory = string.IsNullOrWhiteSpace(ExportImageDirectory) ? null : ExportImageDirectory.Trim(),
            ExportImageFormat = Enum.IsDefined(ExportImageFormat) ? ExportImageFormat : ImageExportFormat.Png,
            ExportImageSizeMode = Enum.IsDefined(ExportImageSizeMode) ? ExportImageSizeMode : ChartExportSizeMode.CurrentWindow,
            ExportImageCustomWidth = ExportImageCustomWidth.HasValue ? Math.Clamp(ExportImageCustomWidth.Value, ChartImageExportLimits.MinCustomDimension, ChartImageExportLimits.MaxDimensionLimit) : null,
            ExportImageCustomHeight = ExportImageCustomHeight.HasValue ? Math.Clamp(ExportImageCustomHeight.Value, ChartImageExportLimits.MinCustomDimension, ChartImageExportLimits.MaxDimensionLimit) : null,
            ExportImageLockAspectRatio = resolvedCustomSizingMode == ChartExportCustomSizingMode.WindowAspectRatio,
            ExportImageCustomSizingMode = resolvedCustomSizingMode,
            ExportImageRatioBaseAxis = Enum.IsDefined(ExportImageRatioBaseAxis) ? ExportImageRatioBaseAxis : ChartExportRatioBaseAxis.Width,
            ExportImageAspectRatioPercent = ChartExportAspectRatioCalculator.SanitizeRatioPercent(ExportImageAspectRatioPercent),
            ExportImageQuality = Math.Clamp(ExportImageQuality, ChartImageExportLimits.MinQuality, ChartImageExportLimits.MaxQuality),
            ExportImageThemeName = string.IsNullOrWhiteSpace(ExportImageThemeName) ? null : ExportImageThemeName.Trim(),
            ExportExtension = ExportExtension?.Validate()
        };

        if (isOldRainbow)
        {
            result = result with
            {
                ReverseWatchPhase1Color = ChartSettingsConstants.DefaultReverseWatchPhase1,
                ReverseWatchPhase2Color = ChartSettingsConstants.DefaultReverseWatchPhase2,
                ReverseWatchPhase3Color = ChartSettingsConstants.DefaultReverseWatchPhase3,
                ReverseWatchPhase4Color = ChartSettingsConstants.DefaultReverseWatchPhase4,
                ReverseWatchPhase5Color = ChartSettingsConstants.DefaultReverseWatchPhase5,
                ReverseWatchPhase6Color = ChartSettingsConstants.DefaultReverseWatchPhase6,
                ReverseWatchPhase7Color = ChartSettingsConstants.DefaultReverseWatchPhase7,
                ReverseWatchPhase8Color = ChartSettingsConstants.DefaultReverseWatchPhase8
            };
        }

        if (isOldHeatmapPalette)
        {
            result = result with
            {
                ScatterHeatmapUpColor = ChartSettingsConstants.DefaultScatterHeatmapUpColor,
                ScatterHeatmapNeutralColor = ChartSettingsConstants.DefaultScatterHeatmapNeutralColor,
                ScatterHeatmapDownColor = ChartSettingsConstants.DefaultScatterHeatmapDownColor
            };
        }

        return result;
    }

    /// <summary>
    /// Resolves the effective <see cref="ChartExportCustomSizingMode"/> from an explicit nullable setting or
    /// migrates legacy settings via <see cref="ExportImageLockAspectRatio"/>.
    /// </summary>
    public static ChartExportCustomSizingMode ResolveEffectiveExportCustomSizingMode(
        ChartExportCustomSizingMode? explicitMode,
        bool legacyLockAspectRatio)
    {
        if (explicitMode is { } defined && Enum.IsDefined(defined))
        {
            return defined;
        }

        return legacyLockAspectRatio
            ? ChartExportCustomSizingMode.WindowAspectRatio
            : ChartExportCustomSizingMode.Free;
    }

    private static List<ComparisonSeriesSettingItem> SanitizeComparisonSeries(List<ComparisonSeriesSettingItem>? raw)
    {
        if (raw is null || raw.Count == 0)
        {
            return new List<ComparisonSeriesSettingItem>();
        }

        int maxMembers = 1 + WatchlistConstants.MaxRelativePerformanceTargets;
        var result = new List<ComparisonSeriesSettingItem>(Math.Min(raw.Count, maxMembers));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < raw.Count && result.Count < maxMembers; i++)
        {
            ComparisonSeriesSettingItem? item = raw[i];
            if (item is null || string.IsNullOrWhiteSpace(item.Symbol))
            {
                continue;
            }

            string normalizedSymbol = SymbolHelper.NormalizeSymbol(item.Symbol);
            if (string.IsNullOrWhiteSpace(normalizedSymbol) || !seen.Add(normalizedSymbol))
            {
                continue;
            }

            ChartType chartType = item.ChartType is ChartType.Candlestick or ChartType.OHLCBar or ChartType.HeikinAshi
                or ChartType.Line or ChartType.Area or ChartType.Dot or ChartType.Invisible
                ? item.ChartType
                : ChartType.Line;

            string? color = item.Color is not null && StockAnalyzer.Core.Rendering.ChartBackgroundSpec.TryParse(item.Color, out var spec) && spec.IsCustomOpaqueHex ? spec.UppercaseHex : null;
            result.Add(new ComparisonSeriesSettingItem(normalizedSymbol, chartType, color, item.Visible));
        }

        return result;
    }
}

/// <summary>
/// GS-7-1: AOT-compatible JSON serialization context for settings.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GlobalChartSettings))]
[JsonSerializable(typeof(ChartExportExtensionSettings))]
[JsonSerializable(typeof(ComparisonSeriesSettingItem))]
[JsonSerializable(typeof(List<ComparisonSeriesSettingItem>))]
[JsonSerializable(typeof(ChartNormalizationMode))]
internal partial class GlobalChartSettingsJsonContext : JsonSerializerContext
{
}
