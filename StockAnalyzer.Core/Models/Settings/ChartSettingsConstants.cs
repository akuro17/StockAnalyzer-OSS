namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Centralized constants for default chart settings and visual parameters.
/// Rule #37: No magic strings for global defaults.
/// Renamed to ChartSettingsConstants to avoid collision with Avalonia.Models.SettingsConstants.
/// </summary>
public static class ChartSettingsConstants
{
    // --- Standard Colors ---
    public const string DefaultBullishColor = "#00B050";
    public const string DefaultBearishColor = "#FF0000";
    public const string DefaultNeutralColor = "#808080";
    public const string DefaultLineColor = "#2196F3";
    public const string DefaultAreaColor = "#2196F3";

    // --- Dot Chart ---
    public const double DefaultDotBaseRadius = 3.0;
    public const double MinDotBaseRadius = 0.5;
    public const double MaxDotBaseRadius = 20.0;
    public const double DotBaseRadiusStep = 0.5;

    // --- Heikin Ashi Specialized ---
    public const string DefaultHeikinBullishColor = "#26A69A";
    public const string DefaultHeikinBearishColor = "#EF5350";

    // --- Reverse Watch Semantic Phases ---
    public const string DefaultReverseWatchPhase1 = "#00AA00"; // Green
    public const string DefaultReverseWatchPhase2 = "#005500"; // Dark Green
    public const string DefaultReverseWatchPhase3 = "#E6B800"; // Yellow
    public const string DefaultReverseWatchPhase4 = "#E65C5C"; // Salmon
    public const string DefaultReverseWatchPhase5 = "#EE0000"; // Red
    public const string DefaultReverseWatchPhase6 = "#8B0000"; // Dark Red
    public const string DefaultReverseWatchPhase7 = "#607D8B"; // Blue Gray
    public const string DefaultReverseWatchPhase8 = "#88CC00"; // Lime Green

    // --- Seasonality Chart ---
    /// <summary>Default starting month for the seasonality 1-year cycle (1 = January, 4 = April for Japanese fiscal year).</summary>
    public const uint DefaultSeasonalityStartMonth = 1;

    /// <summary>Minimum selectable seasonality starting month (January).</summary>
    public const uint MinSeasonalityStartMonth = 1;

    /// <summary>Maximum selectable seasonality starting month (December).</summary>
    public const uint MaxSeasonalityStartMonth = 12;

    /// <summary>Default radius (DIP) for the in-progress newest-year endpoint marker in Polar Clock mode.</summary>
    public const float DefaultSeasonalityEndpointMarkerRadius = 4.5f;

    /// <summary>Minimum selectable endpoint marker radius (DIP).</summary>
    public const float MinSeasonalityEndpointMarkerRadius = 1.0f;

    /// <summary>Maximum selectable endpoint marker radius (DIP).</summary>
    public const float MaxSeasonalityEndpointMarkerRadius = 15.0f;

    /// <summary>Spinner step for endpoint marker radius (DIP).</summary>
    public const float SeasonalityEndpointMarkerRadiusStep = 0.5f;

    /// <summary>Default matrix orientation for the monthly returns table (MonthsAsRows = classic).</summary>
    public const StockAnalyzer.Core.Analysis.SeasonalityMonthlyTableOrientation DefaultSeasonalityMonthlyTableOrientation =
        StockAnalyzer.Core.Analysis.SeasonalityMonthlyTableOrientation.MonthsAsRows;

    /// <summary>Default font size (DIP) for the seasonality chart legend / axis labels / monthly table.</summary>
    public const float DefaultSeasonalityFontSize = 14.0f;

    /// <summary>Default number of most-recent calendar years overlaid on the seasonality chart.</summary>
    public const uint DefaultSeasonalityYearsToOverlay = 10;

    /// <summary>
    /// Default stroke width (DIP) for every per-year trace on the seasonality overlay plots (polar
    /// clock and linear year overlay). A chart-tab per-year row may override this for one calendar
    /// year for the session; only this common value persists.
    /// </summary>
    public const float DefaultSeasonalityLineThickness = 1.0f;

    /// <summary>Minimum selectable seasonality per-year trace stroke width (DIP).</summary>
    public const float MinSeasonalityLineThickness = 0.5f;

    /// <summary>Maximum selectable seasonality per-year trace stroke width (DIP).</summary>
    public const float MaxSeasonalityLineThickness = 5.0f;

    /// <summary>Spinner step for the seasonality per-year trace stroke width (DIP).</summary>
    public const float SeasonalityLineThicknessStep = 0.5f;

    // Monthly-returns table up/down/neutral cell colors. Defaults carry over the base theme's
    // Color.Semantic.Success / Color.Semantic.Error (the brushes the table used before this setting);
    // neutral mirrors ThemeColors.SemanticNeutral's base default (the flat/zero-change grey).
    public const string DefaultSeasonalityMonthlyUpColor = "#FF4CAF50";
    public const string DefaultSeasonalityMonthlyDownColor = "#FFF44336";
    public const string DefaultSeasonalityMonthlyNeutralColor = "#FF787B86";

    // Per-year overlay trace / legend palette (recency slot 1..10), filling to
    // SeasonalityChartConstants.SeasonalityBasePaletteSize (10). Defined independently of the
    // reverse-watch phase palette: the ten hues are arranged so that no two colours of the same
    // family (green / red / blue) land on adjacent recency slots, INCLUDING the wrap from slot 10
    // back to slot 1 (ResolveYearColor keys the slot by recencyIndex % SeasonalityBasePaletteSize).
    // Greens sit on slots 1 / 4 / 7, reds on 2 / 9, blues on 8 / 10; gold, pink and purple are
    // singletons. Slot 1 keeps the historical bright green so the most-recent year's colour is
    // unchanged.
    public const string DefaultSeasonalityYearColor1 = "#00AA00";  // Bright green
    public const string DefaultSeasonalityYearColor2 = "#EE0000";  // Red
    public const string DefaultSeasonalityYearColor3 = "#B366FF";  // Light purple
    public const string DefaultSeasonalityYearColor4 = "#005500";  // Dark green
    public const string DefaultSeasonalityYearColor5 = "#E6B800";  // Gold
    public const string DefaultSeasonalityYearColor6 = "#FF3399";  // Pink
    public const string DefaultSeasonalityYearColor7 = "#88CC00";  // Lime green
    public const string DefaultSeasonalityYearColor8 = "#607D8B";  // Blue gray
    public const string DefaultSeasonalityYearColor9 = "#E65C5C";  // Salmon
    public const string DefaultSeasonalityYearColor10 = "#00BFFF"; // Deep sky blue

    // --- Backtest Results equity curve colors ---
    // The line color is used by the Single mode and by the one-point dot of every mode. Up/Down mean
    // "up segment"/"down segment" (PreviousBar) or "at a high"/"in drawdown" (Drawdown).
    public const StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode DefaultBacktestEquityColorMode =
        StockAnalyzer.Core.Models.Backtest.Configuration.BacktestEquityColorMode.Drawdown;
    public const string DefaultBacktestEquityLineColor = "#FF2962FF";
    public const string DefaultBacktestEquityUpColor = "#FF4CAF50";
    public const string DefaultBacktestEquityDownColor = "#FFF44336";

    // --- Breakout / Multi-Wave Pattern Line (P&F/Renko/Kagi/ThreeLineBreak) ---
    public const string DefaultBreakoutBullishColor = "#00ACC1"; // Cyan
    public const string DefaultBreakoutBearishColor = "#D81B60"; // Magenta

    // --- Drawing Tool Defaults ---
    public const string DefaultDrawingColor = "#00B050";
    public const string DefaultDrawingHandleColor = "#FF0000";
    public const string DefaultDtwUnmatchedColor = "#FF0000";
    public const string DefaultAnchorPointColor = "#00FFFF";
    public const float DefaultDrawingFontSize = 12.0f;
    public const float MinDrawingFontSize = 8.0f;
    public const float MaxDrawingFontSize = 48.0f;
    public const float MinGhostProjectionFontSize = 6.0f;
    public const float MaxGhostProjectionFontSize = MaxDrawingFontSize;
    public const float DefaultDrawingIconFontSize = 32.0f;
    public const float MinDrawingIconFontSize = 8.0f;
    public const float MaxDrawingIconFontSize = 128.0f;

    // --- Unified Stroke & Line Thickness SSoT ---
    public const double DefaultStrokeThicknessValue = 1.0;
    public const double MinDefaultStrokeThickness = 0.1;
    public const double MaxDefaultStrokeThickness = 10.0;
    public const double MinIndicatorThickness = 0.5;
    public const double MaxIndicatorThickness = 20.0;
    public const double IndicatorThicknessStep = 0.5;
    public const float DefaultBlockChartLineThickness = 1.5f;
    public const float MinBlockChartLineThickness = 0.5f;
    public const float MaxBlockChartLineThickness = 10.0f;
    public const float DefaultReverseWatchLineThickness = 1.5f;
    public const float MinReverseWatchLineThickness = 0.5f;
    public const float MaxReverseWatchLineThickness = 10.0f;

    // --- Block Chart & Reverse Watch Unified Bounds ---
    public const decimal MinBlockChartPercentage = 0.01m;
    public const decimal MaxBlockChartPercentage = 100m;
    public const decimal MinBlockChartSize = 0.0001m;
    public const decimal MinAtrMultiplier = 0.1m;
    public const decimal MaxAtrMultiplier = 10.0m;
    public const int MinPnfReversal = 1;
    public const int MaxPnfReversal = 10;
    public const int MinMultiWaveMaxLines = 1;
    public const int MaxMultiWaveMaxLines = 20;
    public const int MinReverseWatchPeriod = 1;
    public const int MaxReverseWatchPeriod = 50_000;
    public const int MinReverseWatchDataCount = 10;
    public const int MaxReverseWatchDataCount = 1_000_000;

    // --- Drawing Dialog Unified Spin Bounds (decimal mirrors for NumericUpDown x:Static) ---
    public const decimal MinDrawingObjectThicknessDecimal = 1m;
    public const decimal MaxDrawingObjectThicknessDecimal = 100m;
    public const decimal MinDrawingRangeBarsDecimal = 1m;
    public const decimal MaxDrawingRangeBarsDecimal = 1_000_000m;
    public const decimal SsaMinEmbeddingDimensionDecimal = 2m;
    public const decimal SsaMaxEmbeddingDimensionDecimal = 500m;
    public const decimal SsaMinNumComponentsDecimal = 1m;
    public const decimal SsaMaxNumComponentsDecimal = 50m;
    public const decimal MinDefaultStrokeThicknessDecimal = (decimal)MinDefaultStrokeThickness;
    public const decimal MaxDefaultStrokeThicknessDecimal = (decimal)MaxDefaultStrokeThickness;
    public const decimal MinDrawingFontSizeDecimal = (decimal)MinDrawingFontSize;
    public const decimal MaxDrawingFontSizeDecimal = (decimal)MaxDrawingFontSize;
    public const decimal MinDrawingIconFontSizeDecimal = (decimal)MinDrawingIconFontSize;
    public const decimal MaxDrawingIconFontSizeDecimal = (decimal)MaxDrawingIconFontSize;
    public const decimal MinGhostProjectionFontSizeDecimal = (decimal)MinGhostProjectionFontSize;
    public const decimal MaxGhostProjectionFontSizeDecimal = (decimal)MaxGhostProjectionFontSize;
    public const decimal MinBlockChartLineThicknessDecimal = (decimal)MinBlockChartLineThickness;
    public const decimal MaxBlockChartLineThicknessDecimal = (decimal)MaxBlockChartLineThickness;
    public const decimal MinReverseWatchLineThicknessDecimal = (decimal)MinReverseWatchLineThickness;
    public const decimal MaxReverseWatchLineThicknessDecimal = (decimal)MaxReverseWatchLineThickness;
    public const decimal MinMultiWaveMaxLinesDecimal = MinMultiWaveMaxLines;
    public const decimal MaxMultiWaveMaxLinesDecimal = MaxMultiWaveMaxLines;
    public const decimal MinPnfReversalDecimal = MinPnfReversal;
    public const decimal MaxPnfReversalDecimal = MaxPnfReversal;
    public const decimal MinBlockChartAtrPeriodDecimal = StockAnalyzer.Core.Models.IndicatorDefaultConstants.BlockChartOverlayMinAtrPeriod;
    public const decimal MaxBlockChartAtrPeriodDecimal = StockAnalyzer.Core.Models.IndicatorDefaultConstants.BlockChartOverlayMaxAtrPeriod;

    // --- Smart Guide & Snapping Defaults ---
    public const bool DefaultSmartGuidesEnabled = true;
    public const double DefaultSmartGuideSnapDistance = 5.0;
    public const double MinSmartGuideSnapDistance = 1.0;
    public const double MaxSmartGuideSnapDistance = 50.0;
    public const decimal MinSmartGuideSnapDistanceDecimal = 1.0m;
    public const decimal MaxSmartGuideSnapDistanceDecimal = 50.0m;

    // --- Control Point Auto-Hide Defaults ---
    public const int DefaultControlPointHideTimeoutSeconds = 5;
    public const int MinControlPointHideTimeoutSeconds = 1;
    public const int MaxControlPointHideTimeoutSeconds = 60;
    public const decimal MinControlPointHideTimeoutSecondsDecimal = 1m;
    public const decimal MaxControlPointHideTimeoutSecondsDecimal = 60m;

    // --- Scatter Analysis Heatmap ---
    public const string DefaultScatterHeatmapUpColor = "#FF00704A";
    public const string DefaultScatterHeatmapNeutralColor = "#FF2B2F3A";
    public const string DefaultScatterHeatmapDownColor = "#FFB23510";
    public const double DefaultScatterHeatmapThresholdPercent = 5.0;
    public const double MinScatterHeatmapThresholdPercent = 0.1;
    public const double MaxScatterHeatmapThresholdPercent = 100.0;
    public const double ScatterHeatmapThresholdPercentStep = 0.5;
    public const double DefaultScatterHeatmapMultiplier = 1.0;
    public const double MinScatterHeatmapMultiplier = 0.1;
    public const double MaxScatterHeatmapMultiplier = 10.0;
    public const double ScatterHeatmapMultiplierStep = 0.1;
    public const uint DefaultScatterHeatmapStepCount = 10;
    public const uint MinScatterHeatmapStepCount = 0;
    public const uint MaxScatterHeatmapStepCount = 50;

    // --- Scatter Analysis Heatmap Text & Font ---
    public const double DefaultScatterHeatmapFontSize = 16.0;
    public const double MinScatterHeatmapFontSize = 8.0;
    public const double MaxScatterHeatmapFontSize = 32.0;
    public const double ScatterHeatmapFontSizeStep = 1.0;
    public const string DefaultScatterHeatmapTextColor = "#FFE0E0E0";
    public const StockAnalyzer.Core.Models.Analysis.HeatmapTextAlignment DefaultScatterHeatmapTextAlignment =
        StockAnalyzer.Core.Models.Analysis.HeatmapTextAlignment.Center;

    // FROZEN former Scatter Heatmap default palettes. They are used ONLY by GlobalChartSettings.Validate() to recognise a
    // palette saved by an older build and migrate it to the current DefaultScatterHeatmap* values. Do NOT reuse, replace
    // or merge them with the current DefaultScatterHeatmap* constants even when a value is equal, and do NOT change them
    // when the current default changes. Each former palette owns its own Neutral so that the two stay self-contained.
    public const string LegacyScatterHeatmapGreenRedUpColor = "#00C853";
    public const string LegacyScatterHeatmapGreenRedNeutralColor = "#2B2F3A";
    public const string LegacyScatterHeatmapGreenRedDownColor = "#D50000";
    public const string LegacyScatterHeatmapBlueRedUpColor = "#0062A8";
    public const string LegacyScatterHeatmapBlueRedNeutralColor = "#2B2F3A";
    public const string LegacyScatterHeatmapBlueRedDownColor = "#B23510";
}

