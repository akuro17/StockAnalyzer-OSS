using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core;

public static class ChartConstants
{
    #region Layout Margins

    /// <summary>Left margin for chart area.</summary>
    public const float MarginLeft = 10f;

    /// <summary>Right margin for chart area (wide enough for Y-axis price labels).</summary>
    public const float MarginRight = 65f;

    /// <summary>Top margin for chart area.</summary>
    public const float MarginTop = 0f;

    /// <summary>Bottom margin for chart area.</summary>
    public const float MarginBottom = 30f;

    /// <summary>Minimum allowed user-configured chart margin (pixels).</summary>
    public const float MinChartMargin = 0f;

    /// <summary>Maximum allowed user-configured chart margin (pixels).</summary>
    public const float MaxChartMargin = 200f;

    /// <summary>Intrinsic horizontal padding inside the chart area (pixels).</summary>
    public const double AxisPaddingX = 8.0;

    /// <summary>Intrinsic vertical padding inside the chart area (pixels).</summary>
    public const double AxisPaddingY = 5.0;

    #endregion

    // RSI Defaults
    public const int DefaultRsiPeriod = 14;
    public const decimal DefaultRsiOversoldThreshold = 30m;
    public const decimal RsiNeutralValue = 50m;
    public const decimal RsiMaxValue = 100m;

    // Percentages
    public const decimal PercentageDivisor = 100m;
    /// <summary>Scale from a ratio to a percentage (0.05 -> 5); <see cref="PercentageDivisor"/> is the opposite direction.</summary>
    public const decimal PercentageMultiplier = 100m;
    public const decimal DefaultFallbackPercentage = 0.01m; // 1%

    // P&F / Renko Defaults
    public const decimal DefaultBoxSize = 1.0m;
    public const int DefaultReversalAmount = 3;
    /// <summary>The fewest boxes of a Point and Figure reversal; the calculator treats a smaller number as this one and the Data tab shows no reversal price below it.</summary>
    public const int MinPnfReversalAmount = 1;
    /// <summary>The fewest bricks of a Renko reversal; <c>RenkoCalculator</c> treats a smaller number as this one (its literal 1), the block chart overlays use this name.</summary>
    public const int MinRenkoReversalBricks = 1;
    /// <summary>
    /// The most bricks one time bar adds by repeated addition in the Renko overlay engine, exactly as <c>RenkoCalculator</c> accumulates them (decimal addition of a non-terminating size rounds at the
    /// 28th digit, so only the same additions give the same digits). A bar that adds more bricks than this is resolved in closed form (count x size), which keeps an absurd gap O(1) and allocation free;
    /// its price may then differ from the calculator's accumulation in the last digits. Same value as the loop guard of <c>RenkoConverter</c>.
    /// </summary>
    public const int MaxIteratedRenkoBricksPerBar = 1000;

    // General Defaults
    public const decimal DefaultAtrMultiplier = 1.0m;
    /// <summary>Initial chart symbol. Empty = no symbol until the user enters one.</summary>
    public const string DefaultSymbol = "";
    public const int DefaultVisibleCandleCount = 100;
    public const int DefaultAtrPeriod = 14;

    // Specific Chart Defaults
    public const int DefaultReverseWatchPeriod = 25;
    public const int DefaultReverseWatchDataCount = 100;
    public const decimal DefaultKagiReversalAmount = 1m;
    public const decimal DefaultKagiReversalPercent = 1.0m;
    public const decimal DefaultRenkoBrickSize = 10m;
    public const decimal DefaultRenkoBrickPercent = 1.0m;
    public const decimal DefaultPnfBoxSize = 10m;
    public const int DefaultThreeLineBreakLineCount = 3;
    /// <summary>The Renko reversal of the chart type (bricks beyond the edge of the last brick); the value of <c>GlobalChartSettings.RenkoReversal</c>.</summary>
    public const int DefaultRenkoReversalBricks = 2;
    /// <summary>No small-move filter: the value of <c>ChartViewModel.ThreeLineBreakMinMove</c>.</summary>
    public const decimal DefaultThreeLineBreakMinMove = 0m;

    // Volume Analysis
    public const int DefaultVolumeProfileRowSize = 24;
    public const decimal MinBinSize = 0.01m;
    public const double DefaultValueAreaPercent = 0.70;

    // EMA / Recursive Indicator Convergence
    // History budget multiplier of the screener (bars loaded = Period * EmaConvergenceMultiplier + offset + margin, with a floor). It does not change an
    // indicator value; the seed weight left after Period * 5 bars is 4.5e-5 for an EMA(14) and 5.6e-3 for a Wilder average(14).
    // See IndicatorDefaultConstants.EmaConvergenceMultiplier.
    public const int EmaConvergenceMultiplier = IndicatorDefaultConstants.EmaConvergenceMultiplier;

    // Rendering Parameters - Bounds Calculation
    /// <summary>
    /// Padding percentage applied to bounds to prevent data points from touching edges (5%).
    /// </summary>
    public const decimal BoundsPaddingPercent = 0.05m;

    /// <summary>
    /// Shrink factor applied to minimum value when range is zero (0.99 = -1%).
    /// </summary>
    public const decimal MinRangeShrinkFactor = 0.99m;

    /// <summary>
    /// Expand factor applied to maximum value when range is zero (1.01 = +1%).
    /// </summary>
    public const decimal MinRangeExpandFactor = 1.01m;

    // Geometric Pattern Detection (Prompt 33-7)
    /// <summary>Default ZigZag threshold percentage for geometric pattern pivot extraction.</summary>
    public const decimal DefaultGeometricZigZagThreshold = 2.0m; // 2% minimum swing for high resolution

    /// <summary>Multi-scale thresholds to capture nested geometric structures (micro, medium, macro).</summary>
    public static readonly decimal[] GeometricMultiScaleThresholds = { 2.0m, 5.0m, 8.0m };

    /// <summary>ATR multiplier for breakout tolerance to allow wicks outside pattern bounds depending on volatility.</summary>
    public const double GeometricAtrBreakoutMultiplier = 0.5; // e.g. 0.5 ATR

    /// <summary>
    /// The maximum percentage variance allowed for a pivot to be considered a valid "touch" on a pattern's regression bounds.
    /// Used to enforce strict structure where patterns must connect at least 2 highs and 2 lows accurately.
    /// </summary>
    public const double GeometricTouchTolerance = 0.05; // 5% touch tolerance
    /// <summary>
    /// Maximum ratio between slopes for two lines to be considered parallel.
    /// If |slopeA - slopeB| / max(|slopeA|, |slopeB|) &lt; this value, lines are parallel.
    /// </summary>
    public const double GeometricParallelSlopeRatio = 0.15;

    /// <summary>Minimum number of pivot points required to perform geometric analysis.</summary>
    public const int GeometricMinPivotCount = 4;

    /// <summary>
    /// Maximum number of candles to look back when checking for a pole
    /// preceding a flag or pennant formation.
    /// </summary>
    public const int GeometricPoleLookbackBars = 10;

    /// <summary>
    /// Minimum percentage move required for a "pole" (sharp directional move)
    /// that precedes a Flag or Pennant formation.
    /// </summary>
    public const decimal GeometricPoleMinPercent = 5.0m;

    /// <summary>
    /// Minimum R-squared (coefficient of determination) for a trendline to be considered valid.
    /// Increased to 0.75 for stricter geometric classification.
    /// </summary>
    public const double GeometricMinRSquared = 0.75;

    /// <summary>
    /// Maximum allowed deviation (breakout) from the drawn pattern lines by candle prices.
    /// If prices pierce the trendlines by more than this percentage (0.005 = 0.5%), the pattern is invalidated.
    /// </summary>
    public const decimal GeometricBreakoutTolerance = 0.005m;

    /// <summary>
    /// Maximum slope magnitude for a trendline to be considered "flat" (horizontal).
    /// Used for ascending/descending triangle and formation classification in geometric pattern detection.
    /// </summary>
    public const double GeometricFlatSlopeThreshold = 0.10;

    // Harmonic Pattern Detection (Prompt 33-9)
    /// <summary>Default ZigZag threshold percentage for harmonic pattern pivot extraction.</summary>
    public const decimal DefaultHarmonicZigZagThreshold = 3.0m;

    /// <summary>Default minimum price swing percentage per leg for harmonic pattern detection (D4-const).</summary>
    public const decimal DefaultHarmonicMinLegSwingPercent = 2.0m;

    /// <summary>Multi-scale thresholds to capture harmonic patterns at different scales (legacy ZigZag).</summary>
    public static readonly decimal[] HarmonicMultiScaleThresholds = { 2.0m, 3.0m, 5.0m, 8.0m };

    /// <summary>Multi-scale local extrema sliding window sizes for harmonic pattern pivot extraction (D4 = C').</summary>
    public static readonly int[] HarmonicLocalExtremaWindows = { 2, 3, 5, 8 };

    /// <summary>Minimum number of pivot points required to form the 5-point XABCD pattern.</summary>
    public const int HarmonicMinPivotCount = 5;

    /// <summary>
    /// Default tolerance for Fibonacci ratio matching.
    /// Relaxed to ±15% to allow for real-market noise.
    /// </summary>
    public const double HarmonicDefaultTolerance = 0.15;

    /// <summary>
    /// Tolerance for ratios defined as ranges (used additively on both bounds).
    /// Relaxed to ±10%.
    /// </summary>
    public const double HarmonicRangeTolerance = 0.10;

    /// <summary>Minimum confidence score for a harmonic pattern to be considered valid.</summary>
    public const double HarmonicMinConfidence = 0.40;

    /// <summary>
    /// Multiscale bonus weight: log2(span) is multiplied by this factor
    /// and added to the raw confidence score to prefer larger patterns.
    /// </summary>
    public const double HarmonicMultiscaleWeight = 0.02;

    /// <summary>PRZ (Potential Reversal Zone) expansion factor applied symmetrically around the ideal D price.</summary>
    public const decimal HarmonicPrzExpansionPercent = 2.0m;

    /// <summary>
    /// Navarro 200 time-zone constraint: minimum allowed ratio of Duration(C-D) / Duration(X-A).
    /// Based on the Fibonacci sequence lower bound.
    /// </summary>
    public const double Navarro200TimeRatioMin = 0.382;

    /// <summary>
    /// Navarro 200 time-zone constraint: maximum allowed ratio of Duration(C-D) / Duration(X-A).
    /// Based on the Fibonacci sequence upper bound.
    /// </summary>
    public const double Navarro200TimeRatioMax = 2.618;

    // Elliott Wave Detection (Prompt 33-13)
    /// <summary>Default ZigZag threshold percentage for Elliott Wave pivot extraction.</summary>
    public const decimal DefaultElliottZigZagThreshold = 5.0m;

    /// <summary>Multi-scale thresholds for capturing Elliott Wave patterns at different zoom levels.</summary>
    public static readonly decimal[] ElliottMultiScaleThresholds = { 3.0m, 5.0m, 8.0m };

    /// <summary>Minimum number of candles required to attempt Elliott Wave detection.</summary>
    public const int ElliottMinCandleCount = 20;

    /// <summary>Minimum number of pivot points required for an impulse wave (5 waves = 6 pivots).</summary>
    public const int ElliottMinPivotCountImpulse = 6;

    /// <summary>Minimum number of pivot points required for a corrective wave (3 waves = 4 pivots).</summary>
    public const int ElliottMinPivotCountCorrective = 4;

    /// <summary>
    /// Tolerance for Fibonacci ratio matching in Elliott Wave scoring.
    /// Relaxed to ±20% to allow for real-market noise in wave proportions.
    /// </summary>
    public const double ElliottFibonacciTolerance = 0.20;

    /// <summary>Minimum confidence score for an Elliott Wave pattern to be considered valid.</summary>
    public const double ElliottMinConfidence = 0.30;

    /// <summary>
    /// Multiscale bonus weight: log2(span) is multiplied by this factor
    /// and added to the raw confidence score to prefer larger, more significant wave structures.
    /// </summary>
    public const double ElliottMultiscaleWeight = 0.02;

    /// <summary>
    /// Tolerance for Wave 4 / Wave 1 overlap check.
    /// Allows minor wick violations up to this fraction of Wave 1 range.
    /// 0.05 = 5% of Wave 1 range allowed as noise.
    /// </summary>
    public const decimal ElliottOverlapTolerance = 0.05m;

    /// <summary>Number of candles to look back for momentum calculation at wave endpoints.</summary>
    public const int ElliottMomentumLookback = 5;

    // Pattern Formation Process Validation (Prompt 60-7)
    /// <summary>Minimum bars (span) for a Harmonic XABCD pattern to be considered valid.</summary>
    public const int FormationMinBarsHarmonic = 8; // Reduced from 15 to allow smaller UI settings to work

    /// <summary>Minimum bars (span) for an Elliott Wave pattern to be considered valid.</summary>
    public const int FormationMinBarsElliott = 13; // Reduced from 20

    /// <summary>Minimum bars (span) for a Geometric Formation to be considered valid.</summary>
    public const int FormationMinBarsGeometric = 10; // Reduced from 15

    /// <summary>
    /// ATR multiplier for per-leg volatility validation.
    /// Each pattern leg must move at least ATR * this value to be considered significant.
    /// </summary>
    public const double FormationVolatilityAtrMultiplier = 0.3; // Reduced from 0.5 to be less aggressive

    /// <summary>
    /// Maximum allowed ratio between the longest and shortest leg durations.
    /// Prevents patterns with extremely asymmetric timing (e.g., one leg = 1 bar, another = 50 bars).
    /// </summary>
    public const double FormationMaxTimeRatio = 8.0; // Increased from 5.0 to allow sharp 1-bar spikes with normal legs

    /// <summary>
    /// Minimum number of bars between anchor points in target price projections.
    /// Projections with closer anchors are suppressed to avoid noise.
    /// </summary>
    public const int TargetProjectionMinAnchorBars = 5;

    // Candle Pattern ATR-Based Thresholds (Prompt 60-7 Step 4)

    /// <summary>Lookback period for ATR calculation in candle pattern detection.</summary>
    public const int CandlePatternAtrPeriod = 14;

    /// <summary>Body/ATR ratio below which a candle is classified as Doji.</summary>
    /// <remarks>Unused in current detector; see decision D9.</remarks>
    public const decimal CandlePatternDojiAtrRatio = 0.05m;

    /// <summary>Body/ATR ratio above which a candle body is classified as Large.</summary>
    public const decimal CandlePatternLargeBodyAtrRatio = 0.50m;

    /// <summary>Body/ATR ratio below which a candle body is classified as Small.</summary>
    public const decimal CandlePatternSmallBodyAtrRatio = 0.25m;

    /// <summary>
    /// Minimum candle body size relative to ATR for classical candlestick patterns.
    /// Bodies smaller than ATR * this ratio are considered noise.
    /// </summary>
    /// <remarks>Unused in current detector; see decision D9.</remarks>
    public const double CandlePatternAtrMinBodyRatio = 0.3;

    /// <summary>
    /// Maximum wick size relative to ATR for noise wick filtering in candlestick patterns.
    /// Wicks smaller than ATR * this ratio are ignored as noise.
    /// </summary>
    /// <remarks>Unused in current detector; see decision D9.</remarks>
    public const double CandlePatternAtrMaxWickRatio = 0.1;

    /// <summary>Ratio of body to candle range below which a candle is classified as Doji (5%).</summary>
    public const decimal CandlePatternDojiBodyRangeRatio = 0.05m;

    /// <summary>Tolerance ratio of range used to check zero/near-zero wick visibility (5%).</summary>
    public const decimal CandlePatternWickToleranceRangeRatio = 0.05m;

    /// <summary>Fallback minimum body-to-range ratio for large body classification when history is short (80%).</summary>
    public const decimal CandlePatternFallbackLargeBodyRangeRatio = 0.8m;

    /// <summary>Fallback maximum body-to-range ratio for small body classification when history is short (40%).</summary>
    public const decimal CandlePatternFallbackSmallBodyRangeRatio = 0.4m;

    /// <summary>Lookback period in bars used to establish prior trend for reversal candlestick patterns.</summary>
    public const int CandlePatternPriorTrendLookbackBars = 10;

    /// <summary>Deadband ratio multiplied by ATR to filter out sideways/noise trends in prior trend determination (0.5 ATR).</summary>
    public const decimal CandlePatternPriorTrendAtrDeadbandRatio = 0.5m;

    /// <summary>Default maximum number of bars elapsed since pattern confirmation for screener detection recency filtering.</summary>
    public const int DefaultPatternMaxBarsSinceConfirmation = 5;

    /// <summary>
    /// Bars of the window that ends at the evaluated bar and is handed to the chart-pattern detectors (candlestick context, formations, harmonic, Elliott, market structure).
    /// An algorithm constant of the detectors (unit: bars), not a user tunable: the Screener Criteria, the chart-pattern flag indicators and the Screener history sizing all read this one value.
    /// </summary>
    public const int PatternDetectionWindowBars = 100;

    /// <summary>Default minimum window length (bars) of DTW chart-pattern detection (fallback of the PatternRecognition:MinWindow setting).</summary>
    public const int PatternRecognitionDefaultMinWindow = 20;

    /// <summary>Default maximum window length (bars) of DTW chart-pattern detection (fallback of the PatternRecognition:MaxWindow setting).</summary>
    public const int PatternRecognitionDefaultMaxWindow = 60;

    /// <summary>Default sliding-window step (bars) of DTW chart-pattern detection (fallback of the PatternRecognition:WindowStep setting).</summary>
    public const int PatternRecognitionDefaultWindowStep = 5;

    /// <summary>Default minimum similarity score of DTW chart-pattern detection (fallback of the PatternRecognition:DefaultThreshold setting).</summary>
    public const double PatternRecognitionDefaultThreshold = 0.5;

    /// <summary>
    /// Default warping radius for DTW Sakoe-Chiba constraint.
    /// Limits time stretching to prevent matching short patterns to long trends.
    /// </summary>
    public const int DtwDefaultWarpingRadius = IndicatorDefaultConstants.DtwDefaultWarpingRadius;

    /// <summary>
    /// Alpha parameter for the short span penalty in pattern detection.
    /// Determines the exponential curve of the span constraint.
    /// </summary>
    public const double DtwShortSpanPenaltyAlpha = 0.5;

    /// <summary>
    /// Default rolling window size (candles) for FFT Cycle dominant-cycle detection.
    /// Must be a power of two per the Hanning-window/FFT spectral analysis spec.
    /// </summary>
    public const int FftCycleDefaultWindowSize = IndicatorDefaultConstants.FftCycleDefaultWindowSize;

    /// <summary>
    /// Default target period (candles) for the Goertzel-based Fourier Transform
    /// cycle-strength indicator.
    /// </summary>
    public const int FourierTransformDefaultTargetPeriod = IndicatorDefaultConstants.FourierTransformDefaultTargetPeriod;

    /// <summary>
    /// Default rolling window size (candles) for the FFT Trend Filter low-pass reconstruction.
    /// </summary>
    public const int FftTrendFilterDefaultWindowSize = IndicatorDefaultConstants.FftTrendFilterDefaultWindowSize;

    /// <summary>
    /// Default number of low-frequency FFT bins (including DC) kept by the FFT Trend Filter;
    /// higher bins are zeroed out before the inverse transform.
    /// </summary>
    public const int FftTrendFilterDefaultNumHarmonics = IndicatorDefaultConstants.FftTrendFilterDefaultNumHarmonics;

    /// <summary>Default rolling window size (candles) for Singular Spectrum Analysis (SSA).</summary>
    public const int SsaDefaultWindowSize = IndicatorDefaultConstants.SsaDefaultWindowSize;

    /// <summary>Default embedding dimension (lag window length L) for Singular Spectrum Analysis (SSA).</summary>
    public const int SsaDefaultEmbeddingDimension = IndicatorDefaultConstants.SsaDefaultEmbeddingDimension;

    /// <summary>Default number of principal reconstructed components (r) for Singular Spectrum Analysis (SSA).</summary>
    public const int SsaDefaultNumComponents = IndicatorDefaultConstants.SsaDefaultNumComponents;

    // Logic Thresholds
    /// <summary>Extra bars reserved to the right of an indicator's future projection tip (e.g. the Ichimoku Kumo), on top of <c>GetFutureProjectionBars()</c>.</summary>
    public const int FutureProjectionBuffer = 5;

    /// <summary>Default trend change threshold for Three Line Break conversion.</summary>
    public const decimal ThreeLineBreakTrendThreshold = 0.0001m;

    #region Continuation Candle Pattern Thresholds (Prompt 70-1 Strict)

    /// <summary>Multiple of the average body size that makes a long bullish / bearish candle (1.5x).</summary>
    public const decimal CandlePatternLargeBodyRatio = 1.5m;

    /// <summary>Minimum share of the range that the body takes for a long candle (60%).</summary>
    public const decimal CandlePatternLargeRangeRatio = 0.60m;

    /// <summary>Maximum multiple of the average body size for a small candle (80%).</summary>
    public const decimal CandlePatternSmallBodyRatio = 0.80m;

    /// <summary>Maximum share of the range that the body takes for a small candle (50%).</summary>
    public const decimal CandlePatternSmallRangeRatio = 0.50m;

    /// <summary>Minimum multiple of the average body size for a breakout candle (the fifth candle etc., 1.0x).</summary>
    public const decimal CandlePatternBreakoutBodyMinRatio = 1.0m;

    /// <summary>Three-line strike: minimum share of the three preceding bodies that the strike candle body has to cover (85%).</summary>
    public const decimal CandlePatternStrikeBodyDominanceRatio = 0.85m;

    /// <summary>Three-line strike: tolerance buffer for the open of the strike candle (10% of the average body).</summary>
    public const decimal CandlePatternStrikeOpenToleranceRatio = 0.10m;

    /// <summary>Three white soldiers / three black crows: minimum body of each candle, excluding noise (50% of the average body).</summary>
    public const decimal CandlePatternNoiseBodyMinRatio = 0.50m;

    /// <summary>Minimum size of a clear gap (10% of the average body).</summary>
    public const decimal CandlePatternGapMinRatio = 0.10m;

    /// <summary>Side-by-side white lines: allowed body size deviation of the two bullish candles (within 30%).</summary>
    public const decimal CandlePatternSimilarBodyToleranceRatio = 0.30m;

    /// <summary>Side-by-side white lines: allowed deviation of the two opens (within 30%).</summary>
    public const decimal CandlePatternSimilarOpenToleranceRatio = 0.30m;

    #endregion

    #region Advanced Reversal Candle Pattern Thresholds (Prompt 70-2 Strict)

    /// <summary>Advance Block: minimum upper shadow relative to the body (50%).</summary>
    public const decimal CandlePatternAdvanceBlockShadowRatio = 0.50m;

    /// <summary>Advance Block: maximum cumulative shrink of the third body relative to the first (at most 85%, i.e. a shrink of 15% or more).</summary>
    public const decimal CandlePatternAdvanceBlockBodyReductionRatio = 0.85m;

    /// <summary>Deliberation: minimum size of the first and second bullish candles relative to the average body (70%).</summary>
    public const decimal CandlePatternDeliberationMainBodyRatio = 0.70m;

    /// <summary>Deliberation: maximum size of the third (star) candle relative to the second body (40%).</summary>
    public const decimal CandlePatternDeliberationStarBodyRatio = 0.40m;

    /// <summary>Deliberation: tolerance buffer for the open of the third candle (15% of the average body).</summary>
    public const decimal CandlePatternDeliberationOpenBufferRatio = 0.15m;

    /// <summary>Stick Sandwich: tolerance buffer for the open of the third candle (10% of the average body).</summary>
    public const decimal CandlePatternStickSandwichOpenBufferRatio = 0.10m;

    /// <summary>Stick Sandwich: allowed deviation of the closes of the two bearish candles (5% of the average body).</summary>
    public const decimal CandlePatternPriceEqualityToleranceRatio = 0.05m;

    /// <summary>Stick Sandwich: relative price tolerance (0.2% of the close).</summary>
    public const decimal CandlePatternPriceEqualityAbsoluteMinRatio = 0.002m;

    /// <summary>Ladder Bottom: minimum shadow / body ratio of the fourth candle (1.0x).</summary>
    public const decimal CandlePatternLadderShadowRatio = 1.0m;

    #endregion

    #region Gap Candle Pattern Thresholds (Prompt 70-3 Strict)

    /// <summary>Tasuki Gap: tolerance buffer for the open of the third candle (20% of the average body).</summary>
    public const decimal CandlePatternTasukiOpenToleranceRatio = 0.20m;

    /// <summary>Breakaway: minimum body of the fifth (rebound) candle (1.2x the average body).</summary>
    public const decimal CandlePatternBreakawayBodyRatio = 1.2m;

    #endregion

    #region Exotic & Minor Candle Pattern Thresholds (Prompt 70-4 Strict v3)

    /// <summary>Marubozu: maximum shadow relative to the range (5% or less).</summary>
    public const decimal CandlePatternMarubozuShadowMaxRatio = 0.05m;

    /// <summary>Kicking: minimum gap as a multiple of the ATR (50% of the ATR).</summary>
    public const decimal CandlePatternKickingGapAtrRatio = 0.50m;

    /// <summary>Kicking: minimum gap as a multiple of the average body (20% of the average body).</summary>
    public const decimal CandlePatternKickingGapBodyRatio = 0.20m;

    /// <summary>Concealing Baby Swallow, third candle: minimum upper shadow relative to the body (80% or more).</summary>
    public const decimal CandlePatternConcealSwallowShadowRatio = 0.80m;

    /// <summary>Identical Three Crows: tolerance for treating an open as equal to the previous close (5% of the average body).</summary>
    public const decimal CandlePatternIdenticalCrowsOpenToleranceRatio = 0.05m;

    /// <summary>Identical Three Crows: maximum lower shadow of each bearish candle (15% of the body or less).</summary>
    public const decimal CandlePatternIdenticalCrowsShadowMaxRatio = 0.15m;

    #endregion
}

