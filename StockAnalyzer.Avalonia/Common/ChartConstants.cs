namespace StockAnalyzer.Avalonia.Common;

/// <summary>
/// Static class containing default values for chart rendering constants.
/// These values serve as fallbacks when DI configuration is unavailable.
/// </summary>
public static class ChartConstants
{
    /// <summary>
    /// Half the width of one slot of the logical index axis of the charts that are not time series: a column drawn around the centre of slot k covers
    /// [k - this, k + this), and the visible range of the axis is padded by it on both sides.
    /// </summary>
    public const double IndexSlotHalfWidth = 0.5;

    #region Chart Margins

    /// <summary>
    /// Default horizontal margin for chart drawing area (pixels).
    /// </summary>
    public const float DefaultChartMarginHorizontal = 20f;

    /// <summary>
    /// Default top margin for chart drawing area (pixels).
    /// </summary>
    public const float DefaultChartMarginTop = 35f;

    /// <summary>
    /// Default bottom margin for chart drawing area (pixels).
    /// </summary>
    public const float DefaultChartMarginBottom = 30f;

    #endregion

    #region Crosshair

    /// <summary>
    /// Default padding around crosshair labels (pixels).
    /// </summary>
    public const float DefaultLabelPadding = 4f;

    /// <summary>
    /// Default height of crosshair labels (pixels).
    /// </summary>
    public const float DefaultLabelHeight = 18f;

    #endregion

    #region ReverseWatch Renderer

    /// <summary>
    /// Default margin for ReverseWatch renderer (pixels).
    /// </summary>
    public const float DefaultReverseWatchMargin = 10f;

    /// <summary>
    /// Default point radius for data points (pixels).
    /// </summary>
    public const float DefaultPointRadius = 4f;

    /// <summary>
    /// Default radius for hovered points (pixels).
    /// </summary>
    public const float DefaultHoverPointRadius = 6f;

    /// <summary>
    /// Default distance threshold for hover detection (pixels).
    /// </summary>
    public const float DefaultHoverThresholdDistance = 15f;

    #endregion

    #region ReverseWatch Curve Window

    /// <summary>
    /// Default margin for ReverseWatch Curve Window (pixels).
    /// </summary>
    public const float DefaultCurveWindowMargin = 60f;

    /// <summary>
    /// Default height of time axis (pixels).
    /// </summary>
    public const float DefaultTimeAxisHeight = 25f;

    #endregion

    #region Drawing Constants

    /// <summary>
    /// Default padding around text boxes and callouts (pixels).
    /// </summary>
    public const float DefaultTextBackgroundPadding = 8f;

    /// <summary>
    /// Default padding around price labels (pixels).
    /// </summary>
    public const float DefaultPriceLabelPadding = 4f;

    /// <summary>
    /// Default normal-direction offset for LineText/CurveLineText top/bottom path-following text (pixels).
    /// </summary>
    public const float DefaultLineTextOffsetPx = 10f;

    /// <summary>
    /// Default corner radius for drawing object text backgrounds (pixels).
    /// </summary>
    public const float DefaultDrawingCornerRadius = 4f;

    /// <summary>
    /// Default hit test distance tolerance (pixels).
    /// </summary>
    public const double DefaultHitTestTolerance = 5.0;

    /// <summary>
    /// Default radius for drawing object handles (pixels).
    /// </summary>
    public const float DefaultHandleRadius = 4f;

    /// <summary>
    /// Default radius for selected drawing object handles (pixels).
    /// </summary>
    public const float SelectedHandleRadius = 5f;

    /// <summary>
    /// Angle Object: Default length of the horizontal reference line (pixels).
    /// </summary>
    public const float AngleHorizontalRefLength = 50f;

    /// <summary>
    /// Angle Object: Default offset for angle text (pixels).
    /// </summary>
    public const float AngleTextOffset = 10f;

    /// <summary>
    /// Angle Object: Default radius for the angle arc (pixels).
    /// </summary>
    public const float AngleArcRadius = 40f;

    /// <summary>
    /// Triangle Object: Distance from each vertex toward the centroid for interior-angle labels (pixels).
    /// </summary>
    public const float TriangleAngleLabelOffset = 18f;

    /// <summary>
    /// Triangle Object: Dash and gap length for the reflected triangle (pixels).
    /// </summary>
    public const float TriangleReflectionDashInterval = 6f;

    /// <summary>
    /// Triangle Object: Dash and gap length for center construction lines (pixels).
    /// </summary>
    public const float TriangleCenterConstructionDashInterval = 6f;

    /// <summary>
    /// Triangle Object: Radius of centroid/circumcenter/incenter/orthocenter/excenter markers (pixels).
    /// </summary>
    public const float TriangleCenterMarkerRadius = 3f;

    /// <summary>
    /// Triangle Object: Circumcenter bisectors span one radius beyond both sides of the circumcircle.
    /// </summary>
    public const double TriangleCircumBisectorRadiusMultiplier = 2.0;

    /// <summary>
    /// Triangle Object: Minimum absolute doubled screen-space area accepted by center geometry.
    /// </summary>
    public const double TriangleMinimumTwiceArea = 0.001;

    /// <summary>
    /// Triangle Object: Minimum positive denominator accepted by center geometry formulas.
    /// </summary>
    public const double TriangleMinimumCenterDenominator = 0.001;

    /// <summary>
    /// Triangle Object: Minimum squared screen-space edge length accepted by geometry helpers.
    /// </summary>
    public const double TriangleMinimumSquaredEdgeLength = 0.000001;

    /// <summary>
    /// Fibonacci Objects: Default horizontal offset for text labels (pixels).
    /// </summary>
    public const float FibonacciTextOffsetX = 5f;

    /// <summary>
    /// Fibonacci Objects: Default vertical offset for percentage text (pixels).
    /// </summary>
    public const float FibonacciTextOffsetYPercent = -3f;

    /// <summary>
    /// Fibonacci Objects: Default vertical offset for value text (pixels).
    /// </summary>
    public const float FibonacciTextOffsetYValue = 10f;

    /// <summary>
    /// Fibonacci/Channel Objects: Default artificial extreme coordinate for infinite extension (pixels).
    /// </summary>
    public const float FibonacciInfiniteExtensionExtremes = -1000f;

    /// <summary>
    /// Polyline Object: Default vertical offset for evenly indexed labels (pixels).
    /// </summary>
    public const float PolylineLabelOffsetYEven = -10f;

    /// <summary>
    /// Polyline Object: Default vertical offset for oddly indexed labels (pixels).
    /// </summary>
    public const float PolylineLabelOffsetYOdd = 20f;

    /// <summary>
    /// Manual Elliott Wave Object: Vertical offset above/below vertex for wave count labels (pixels).
    /// </summary>
    public const float ElliottWaveLabelOffsetY = 12f;

    /// <summary>
    /// Pitchfork Object: Default padding to calculate safe clipping bounds (pixels).
    /// </summary>
    public const float PitchforkBoundsPadding = 50f;

    /// <summary>
    /// Pitchfork Object: Radius of the Schiff/Modified Schiff anchor highlight ring (pixels).
    /// </summary>
    public const float PitchforkAnchorHighlightRadius = 4f;

    /// <summary>
    /// Pitchfork Object: Stroke width of the Schiff/Modified Schiff anchor highlight ring (pixels).
    /// </summary>
    public const float PitchforkAnchorHighlightStrokeWidth = 2f;

    /// <summary>
    /// Arrow Object: Default size of the arrowhead (pixels).
    /// </summary>
    public const float ArrowHeadSize = 15f;

    /// <summary>
    /// Bar Pattern Object: Default visual body width for ghost candles (pixels).
    /// </summary>
    public const float BarPatternBodyWidth = 8f;

    /// <summary>
    /// Bar Pattern Object: Default hit test width (slightly wider than body for easier clicking) (pixels).
    /// </summary>
    public const float BarPatternHitTestWidth = 10f;

    /// <summary>
    /// Long/Short Position Object: Default visual width of the position box (pixels).
    /// </summary>
    public const float LongShortBoxWidth = 200f;

    /// <summary>
    /// Long/Short Position Object: Minimum visual width of the position box (pixels),
    /// enforced when the user resizes it by dragging the Stop/Target handle.
    /// </summary>
    public const float LongShortMinBoxWidth = 20f;

    /// <summary>
    /// Long/Short Position Object: Minimum price separation enforced between Entry/Stop/Target
    /// when clamping drag values to prevent them from crossing/inverting.
    /// </summary>
    public const decimal LongShortPriceClampEpsilon = 0.0001m;

    /// <summary>
    /// Long/Short Position Object: Horizontal offset for R/R text label (pixels).
    /// </summary>
    public const float LongShortTextOffsetX = 5f;

    /// <summary>
    /// Long/Short Position Object: Vertical offset for R/R text label (pixels).
    /// </summary>
    public const float LongShortTextOffsetY = 4f;

    /// <summary>
    /// Long/Short Position Object: Text size for R/R label (pixels).
    /// </summary>
    public const float LongShortTextSize = 12f;

    /// <summary>
    /// Long/Short Position tool: initial Stop/Target offset from Entry as a fraction of Entry
    /// price, applied symmetrically (+/-) when the tool is first placed. Large enough that the
    /// box is comfortably draggable immediately after placement.
    /// </summary>
    public const decimal LongShortInitialOffsetPercent = 0.10m;

    /// <summary>
    /// Default proximity distance for simple point-based hit testing (pixels).
    /// Used by GhostFeed, LongShortPosition, HarmonicPattern, etc.
    /// </summary>
    public const float DefaultHitProximity = 20f;

    /// <summary>
    /// Screen-space distance (pixels, per axis) within which a pointer click is
    /// considered to have hit a drawing object's selection handle, for starting a
    /// handle drag/resize operation. Used by ChartInteractionController.
    /// </summary>
    public const double HandleClickToleranceScreenPx = 10.0;

    /// <summary>
    /// Ghost Feed Object: Minimum candle spacing fallback (pixels).
    /// </summary>
    public const float GhostFeedMinSpacing = 4f;

    /// <summary>
    /// Harmonic Pattern Object: Dash interval for dashed lines (pixels).
    /// </summary>
    public const float HarmonicDashInterval = 4f;

    /// <summary>
    /// Harmonic Pattern Object: Vertical offset for point labels (pixels).
    /// </summary>
    public const float HarmonicLabelOffsetY = -5f;

    /// <summary>
    /// Harmonic Pattern Object: Proximity distance for point-based hit testing (pixels).
    /// </summary>
    public const float HarmonicHitProximity = 10f;

    /// <summary>
    /// Target Price Projection Object: Text size for target price label (pixels).
    /// </summary>
    public const float ProjectionTextSize = 11f;

    /// <summary>
    /// Target Price Projection Object: Horizontal offset for text label from projection line start (pixels).
    /// </summary>
    public const float ProjectionTextOffsetX = 10f;

    /// <summary>
    /// Target Price Projection Object: Vertical offset for text label above projection line (pixels).
    /// </summary>
    public const float ProjectionTextOffsetY = -5f;

    /// <summary>
    /// Target Price Projection Object: Dash interval for projected target lines (pixels).
    /// </summary>
    public const float ProjectionDashInterval = 6f;

    /// <summary>
    /// Target Price Projection Object: Padding for target price label background (pixels).
    /// </summary>
    public const float ProjectionLabelPadding = 3f;

    /// <summary>
    /// Target Price Projection Object: Extension length of the projection line beyond P3 (pixels).
    /// </summary>
    public const float ProjectionLineExtension = 200f;

    /// <summary>
    /// TrendLine Projection: Default alpha for the projection line (0-255).
    /// </summary>
    public const byte DefaultTrendProjectionAlpha = 160;

    /// <summary>
    /// TrendLine Projection: Default dash interval for the projection line (pixels).
    /// </summary>
    public const float DefaultTrendProjectionDashInterval = 4f;

    /// <summary>
    /// Extended line: two anchors closer than this many screen pixels have no direction, so the line is not extended.
    /// </summary>
    public const double ExtendedLineMinSpanPixels = 0.5;

    /// <summary>Channel tools (Parallel / Disjoint): alpha (0-255) of the translucent fill.</summary>
    public const byte ChannelFillAlpha = 30;

    /// <summary>Default alpha (0-255) for translucent drawing shape fills.</summary>
    public const byte DefaultShapeFillAlpha = 30;

    /// <summary>Channel tools (Parallel / Disjoint): stroke width (pixels) of the dashed center line.</summary>
    public const float ChannelCenterLineStrokeWidth = 1f;

    /// <summary>Channel tools (Parallel / Disjoint): on and off length (pixels) of the dashed center line.</summary>
    public const float ChannelCenterLineDashInterval = 5f;

    #endregion

    #region Relative Performance Chart

    /// <summary>
    /// Default format string for relative performance percentage labels.
    /// </summary>
    public const string DefaultRelativePerformanceFormat = "+0.000;-0.000;0.000";

    /// <summary>
    /// Default suffix for relative performance percentage labels.
    /// </summary>
    public const string DefaultRelativePerformanceSuffix = "%";

    /// <summary>
    /// Default format string for Ratio mode labels.
    /// </summary>
    public const string DefaultRatioFormat = "F4";

    /// <summary>
    /// Default format string for Z-Score mode labels.
    /// </summary>
    public const string DefaultZScoreFormat = "+0.00;-0.00;0.00";

    /// <summary>
    /// Prefix for Z-Score mode labels.
    /// </summary>
    public const string ZScorePrefix = "Z:";

    /// <summary>
    /// Suffix for the primary benchmark symbol in the legend and tooltips.
    /// </summary>
    public const string BaseLabelSuffix = " (Base)";

    /// <summary>
    /// Alpha value (0-255) for the primary benchmark symbol in the legend to signify it's a reference.
    /// </summary>
    public const byte BaseAlpha = 180;

    /// <summary>
    /// Default format string for Spread mode labels (signed price difference).
    /// Positive: +#,##0.00, Negative: -#,##0.00, Zero: 0.00
    /// </summary>
    public const string DefaultSpreadFormat = "+#,##0.00;-#,##0.00;0.00";

    /// <summary>Statistical boundary beyond which Z-score values are clipped to prevent axis compression.</summary>
    public const decimal ZScoreClippingLimit = 3.5m;

    /// <summary>Maximum iterations allowed for axis rendering to prevent hangs.</summary>
    public const int MaxRenderIterationLimit = 500;

    #endregion

    #region Data Tab Text Formats (used only through DisplayFormat)

    /// <summary>Open, High, Low, Close, indicator values and the reversal / update prices of the Data tab.</summary>
    public const string DataPriceFormat = "0.000";

    /// <summary>Volume of the Data tab (thousands separators, no decimals).</summary>
    public const string DataVolumeFormat = "N0";

    /// <summary>Date of a daily (or longer) element of the Data tab.</summary>
    public const string DataDateFormat = IsoDatePickerFormat.Format;

    /// <summary>Date and time of an intraday element of the Data tab.</summary>
    public const string DataDateTimeFormat = IsoDatePickerFormat.Format + " HH:mm";

    /// <summary>Percent change against the previous close in the Data tab (the percent sign is added by the caller).</summary>
    public const string DataChangeRatioFormat = "0.00";

    /// <summary>Absolute close of a comparison symbol in the Data tab tooltip.</summary>
    public const string DataComparisonPriceFormat = "N3";

    /// <summary>Fixed two decimals: the comparison value of an unknown mode in the Data tab.</summary>
    public const string DataFixedTwoDecimalsFormat = "F2";

    /// <summary>Sign shown in front of a positive change in the Data tab.</summary>
    public const string DataPositiveSign = "+";

    /// <summary>Suffix of the percent change in the Data tab.</summary>
    public const string DataPercentSuffix = "%";

    #endregion

    #region Interaction & UX

    /// <summary>Debounce delay for indicator recalculation pipeline (milliseconds).</summary>
    public const int IndicatorCalculationDebounceDelay = 150;

    /// <summary>Debounce delay for heavy data loading operations (milliseconds).</summary>
    public const int DataLoadDebounceDelay = 150;

    /// <summary>Debounce delay for ML-based DTW pattern search (milliseconds).</summary>
    public const int DtwSearchDebounceDelay = 250;

    /// <summary>Maximum display length for symbol name in tab headers.</summary>
    public const int TabHeaderMaxSymbolLength = 12;

    /// <summary>Standard snap targets for viewport candle count calculation.</summary>
    public static readonly int[] ViewportSnapTargets = { 20, 60, 120, 240, 480, 960, 1920, 3840, 7680, 15360, 30720, 61440, 122880, 200000 };

    #endregion

    #region Axis Drag Scaling & Auto Fit

    /// <summary>Minimum pointer displacement in screen pixels before an axis press becomes a drag scale operation.</summary>
    public const double AxisDragDeadzonePx = 3.0;

    /// <summary>Exponential scaling sensitivity per screen pixel for Y-axis drag scaling.</summary>
    public const double YAxisDragSensitivity = 0.005;

    /// <summary>Exponential scaling sensitivity per screen pixel for X-axis drag scaling.</summary>
    public const double XAxisDragSensitivity = 0.005;

    /// <summary>Absolute minimum allowed price span (MaxPrice - MinPrice) during manual Y-axis scaling.</summary>
    public const decimal MinManualPriceSpanAbs = 0.000001m;

    /// <summary>Relative minimum allowed price span (as a fraction of midpoint magnitude) during manual Y-axis scaling.</summary>
    public const decimal MinManualPriceSpanRel = 0.000001m;

    /// <summary>Maximum allowed price span during manual Y-axis scaling to prevent decimal/double overflow.</summary>
    public const decimal MaxManualPriceSpan = 1_000_000_000_000m;

    /// <summary>Minimum positive price permitted under logarithmic Y-axis scaling.</summary>
    public const decimal MinLogScalePrice = 0.0001m;

    /// <summary>Minimum half-span in natural log units permitted under logarithmic Y-axis scaling.</summary>
    public const double MinLogHalfSpan = 1e-5;

    /// <summary>Maximum half-span in natural log units permitted under logarithmic Y-axis scaling.</summary>
    public const double MaxLogHalfSpan = 15.0;

    /// <summary>Alpha (0-255) for subtle axis strip hover highlight.</summary>
    public const byte AxisHoverHighlightAlpha = 0x18;

    /// <summary>Button size (width and height in DIPs) for bottom-right chart axis overlay buttons.</summary>
    public const double BottomRightOverlayButtonSize = 26.0;

    /// <summary>Horizontal spacing between bottom-right chart axis overlay buttons.</summary>
    public const double BottomRightOverlaySpacing = 2.0;

    #endregion
}
