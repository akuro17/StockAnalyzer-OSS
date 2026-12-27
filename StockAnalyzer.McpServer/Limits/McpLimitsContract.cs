using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Watchlist;

namespace StockAnalyzer.McpServer.Limits;

/// <summary>A configured limit is outside its hard band or breaks a relation between limits; names the configuration key.</summary>
public sealed class McpLimitsException : Exception
{
    public McpLimitsException(string key, string message) : base($"{McpLimits.SectionName}:{key} {message}")
    {
        Key = key;
    }

    public string Key { get; }
}

/// <summary>
/// The hard bands of <see cref="McpLimits"/>: safety bounds that configuration cannot widen. The bands marked
/// "proposed" in the plan are owner-adjustable here; configuration only moves values inside them.
/// </summary>
public static class McpLimitsContract
{
    /// <summary>
    /// Exactly one heavy or execution tool call executes at a time, and then no other call takes the turn (a calculation that is already running cannot be interrupted); not configurable.
    /// Light read-only calls and note writes may share the turn up to <see cref="McpLimits.MaxConcurrentReadOnlyCalls"/>.
    /// </summary>
    public const int MaxConcurrentToolCalls = 1;

    /// <summary>Hard maximum of <see cref="McpLimits.MaxConcurrentReadOnlyCalls"/>.</summary>
    private const int MaxConcurrentReadOnlyCallsBandMaximum = 16;

    /// <summary>Grace period in seconds for a single abandoned exclusive call (1-slot lock) before entering <c>DegradedDraining</c>.</summary>
    internal const double ExclusiveAbandonedGraceSeconds = 30.0;

    /// <summary>Maximum nesting depth when traversing the group tree (All Tickers / category roots are depth 0); deeper subtrees are truncated.</summary>
    public const int MaxGroupTreeDepth = 16;

    /// <summary>Hard maximum of <see cref="McpLimits.MaxCandlesPerRequest"/>; also the ceiling of every default that is a window length within it.</summary>
    private const int MaxCandlesPerRequestBandMaximum = 50000;

    /// <summary>
    /// How many bars of a comparison symbol an indicator that compares two symbols reads: its whole history in practice. It is not
    /// <see cref="McpLimits.MaxCandlesPerRequest"/>, because a symbol that trades on more days than the evaluated one needs more bars to cover the
    /// same dates, and the bars of the comparison symbol are never returned to the client.
    /// </summary>
    public const int ComparisonHistoryBars = MaxCandlesPerRequestBandMaximum;

    /// <summary>Hard lower end of <see cref="McpLimits.MaxChartImageWidth"/>: narrower than this, the plot area (after the fixed margins) is too small to hold any bar.</summary>
    private const int MinChartImageWidthBand = 320;

    /// <summary>Hard lower end of <see cref="McpLimits.MaxChartImageHeight"/>: lower, the volume-only layout does not fit.</summary>
    private const int MinChartImageHeightBand = 240;

    /// <summary>Hard upper end of an image side: 4096 x 4096 x 4 bytes = 64 MiB of native memory for one image.</summary>
    private const int MaxChartImageSideBand = 4096;

    /// <summary>Maximum allowed character length for <see cref="McpLimits.ChartImageFontFamily"/>.</summary>
    public const int ChartImageFontFamilyMaxLength = 128;

    /// <summary>Hard upper end of <see cref="McpLimits.MaxChartImageBars"/> and of the listed bars.</summary>
    private const int MaxChartImageBarsBandMaximum = 5000;

    private const int Kibibyte = McpResponseTokenLimits.Kibibyte;
    private const int Mebibyte = McpResponseTokenLimits.Mebibyte;
    private const int MinResponseTokensBand = McpResponseTokenLimits.Minimum;
    private const int MaxResponseTokensBand = McpResponseTokenLimits.Maximum;

    /// <summary>
    /// Safe upper estimate of the JSON bytes of one sa_run_backtest equity-curve point (date, a decimal equity of up to 28 digits, a decimal drawdown
    /// ratio, field names and separators), so that a full curve still fits <see cref="McpLimits.MaxResponseBytes"/>.
    /// </summary>
    private const int EquityCurvePointMaxBytes = 160;

    public static void Validate(McpLimits limits) => Validate(limits, null);

    internal static IReadOnlyList<McpLimitBand> DescribeValidated(McpLimits limits)
    {
        var bands = new List<McpLimitBand>();
        Validate(limits, bands);
        return bands;
    }

    private static void Validate(McpLimits limits, List<McpLimitBand>? bands)
    {
        Band(nameof(McpLimits.MaxCandlesPerRequest), limits.MaxCandlesPerRequest, 1, MaxCandlesPerRequestBandMaximum, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultCandleCount), limits.DefaultCandleCount, 1,
            nameof(McpLimits.MaxCandlesPerRequest), limits.MaxCandlesPerRequest, bands);
        Band(nameof(McpLimits.MaxIndicatorsPerCall), limits.MaxIndicatorsPerCall, 1, 64, bands);
        Band(nameof(McpLimits.MaxDerivedSeriesPerCall), limits.MaxDerivedSeriesPerCall, 1, 64, bands);
        Band(nameof(McpLimits.DefaultSummaryTrendBars), limits.DefaultSummaryTrendBars, SeriesSummaryStatistics.MinTrendBars, MaxCandlesPerRequestBandMaximum, bands);
        Band(nameof(McpLimits.MaxLookbackOffsets), limits.MaxLookbackOffsets, 1, 1000, bands);
        Band(nameof(McpLimits.MaxSymbolsPerMetadataCall), limits.MaxSymbolsPerMetadataCall, 1, 500, bands);
        Band(nameof(McpLimits.MaxReturnedTrades), limits.MaxReturnedTrades, 0, 1000, bands);
        Band(nameof(McpLimits.MaxReturnedEvents), limits.MaxReturnedEvents, 1, 2000, bands);
        Band(nameof(McpLimits.MaxForwardBars), limits.MaxForwardBars, 1, 500, bands);
        Band(nameof(McpLimits.MaxForwardBarsList), limits.MaxForwardBarsList, 1, 32, bands);
        Band(nameof(McpLimits.MaxReturnedWarnings), limits.MaxReturnedWarnings, 0, 200, bands);
        BandAtMostPeer(nameof(McpLimits.MaxOutputTailBars), limits.MaxOutputTailBars, 1,
            nameof(McpLimits.MaxCandlesPerRequest), limits.MaxCandlesPerRequest, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultOutputTailBars), limits.DefaultOutputTailBars, 1,
            nameof(McpLimits.MaxOutputTailBars), limits.MaxOutputTailBars, bands);
        Band(nameof(McpLimits.ToolTimeoutSeconds), limits.ToolTimeoutSeconds, 1, 900, bands);
        BandAtLeastPeer(nameof(McpLimits.HeavyToolTimeoutSeconds), limits.HeavyToolTimeoutSeconds, 1800,
            nameof(McpLimits.ToolTimeoutSeconds), limits.ToolTimeoutSeconds, bands);
        Band(nameof(McpLimits.QueueWaitSeconds), limits.QueueWaitSeconds, 0, 600, bands);
        Band(nameof(McpLimits.MaxConcurrentReadOnlyCalls), limits.MaxConcurrentReadOnlyCalls, 1, MaxConcurrentReadOnlyCallsBandMaximum, bands);
        Band(nameof(McpLimits.MaxResponseBytes), limits.MaxResponseBytes, 64 * Kibibyte, 8 * Mebibyte, bands);
        Band(nameof(McpLimits.MaxResponseTokens), limits.MaxResponseTokens, MinResponseTokensBand, MaxResponseTokensBand, bands);
        Band(nameof(McpLimits.MaxRequestBytes), limits.MaxRequestBytes, 4 * Kibibyte, 8 * Mebibyte, bands);
        Band(nameof(McpLimits.MaxScreenerSymbols), limits.MaxScreenerSymbols, 1, 5000, bands);
        Band(nameof(McpLimits.MaxReturnedMatches), limits.MaxReturnedMatches, 1, 1000, bands);
        Band(nameof(McpLimits.MaxSecondarySymbolsPerCall), limits.MaxSecondarySymbolsPerCall, 1, 8, bands);
        Band(nameof(McpLimits.MaxCrossAssetSymbols), limits.MaxCrossAssetSymbols, 2, 500, bands);
        Band(nameof(McpLimits.MaxBreadthSymbols), limits.MaxBreadthSymbols, 1, 5000, bands);
        Band(nameof(McpLimits.MaxPortfolioBacktestSymbols), limits.MaxPortfolioBacktestSymbols, 1, 500, bands);
        Band(nameof(McpLimits.MaxRebalanceUniverseSymbols), limits.MaxRebalanceUniverseSymbols, 1, 5000, bands);
        Band(nameof(McpLimits.MaxRebalanceHoldings), limits.MaxRebalanceHoldings, 1, 500, bands);
        Band(nameof(McpLimits.MaxRebalanceDates), limits.MaxRebalanceDates, 1, 600, bands);
        Band(nameof(McpLimits.MaxBatchIndicatorSymbols), limits.MaxBatchIndicatorSymbols, 1, 200, bands);
        Band(nameof(McpLimits.MaxBatchIndicatorTailBars), limits.MaxBatchIndicatorTailBars, 1, 50, bands);
        Band(nameof(McpLimits.MaxReturnedNotes), limits.MaxReturnedNotes, 1, 500, bands);
        Band(nameof(McpLimits.MaxBulkNoteItems), limits.MaxBulkNoteItems, 1, 500, bands);
        Band(nameof(McpLimits.MaxReturnedClosedPositions), limits.MaxReturnedClosedPositions, 1, 1000, bands);
        Band(nameof(McpLimits.MaxReturnedTransactions), limits.MaxReturnedTransactions, 1, 1000, bands);
        Band(nameof(McpLimits.MaxCalculatorExpressions), limits.MaxCalculatorExpressions, 1, 100, bands);
        Band(nameof(McpLimits.MaxCalculatorVariables), limits.MaxCalculatorVariables, 1, CalculatorLimits.MaxAllowedInputVariables, bands);
        Band(nameof(McpLimits.MaxCatalystHorizonDays), limits.MaxCatalystHorizonDays, 1, 3650, bands);
        Band(nameof(McpLimits.MaxPivotStrength), limits.MaxPivotStrength, 1, 500, bands);
        Band(nameof(McpLimits.MaxComparisonTargets), limits.MaxComparisonTargets, 1, WatchlistConstants.MaxRelativePerformanceTargets, bands);
        Band(nameof(McpLimits.MaxTickersPerPage), limits.MaxTickersPerPage, 1, 5000, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultTickerPageSize), limits.DefaultTickerPageSize, 1,
            nameof(McpLimits.MaxTickersPerPage), limits.MaxTickersPerPage, bands);
        Band(nameof(McpLimits.MaxGroupNodes), limits.MaxGroupNodes, 1, 5000, bands);
        Band(nameof(McpLimits.MaxFilterEvaluationSymbols), limits.MaxFilterEvaluationSymbols, 1, 10000, bands);
        Band(nameof(McpLimits.MaxInlineFilterRules), limits.MaxInlineFilterRules, 1, 128, bands);
        Band(nameof(McpLimits.MaxEquityCurvePoints), limits.MaxEquityCurvePoints, 1, 50000, bands);
        Band(nameof(McpLimits.MaxDrawdownEpisodes), limits.MaxDrawdownEpisodes, 1, 50, bands);
        Band(nameof(McpLimits.MaxOptimizationCombinations), limits.MaxOptimizationCombinations, 1, 20000, bands);
        Band(nameof(McpLimits.MaxOptimizationTopK), limits.MaxOptimizationTopK, 1, 100, bands);
        Band(nameof(McpLimits.MaxOptimizationParameters), limits.MaxOptimizationParameters, 1, 8, bands);
        Band(nameof(McpLimits.OptimizationDegreeOfParallelism), limits.OptimizationDegreeOfParallelism, 1, 64, bands);
        Band(nameof(McpLimits.MaxWalkForwardWindows), limits.MaxWalkForwardWindows, 1, 60, bands);
        Band(nameof(McpLimits.DefaultMinInSampleTrades), limits.DefaultMinInSampleTrades, 0, 1000, bands);
        Band(nameof(McpLimits.MaxVolumeProfileBins), limits.MaxVolumeProfileBins, 2, 500, bands);
        Band(nameof(McpLimits.MaxSupportResistanceLevels), limits.MaxSupportResistanceLevels, 1, 100, bands);
        Band(nameof(McpLimits.MaxDrawingEvaluationDates), limits.MaxDrawingEvaluationDates, 1, 500, bands);
        Band(nameof(McpLimits.MaxCycleBins), limits.MaxCycleBins, 1, 500, bands);
        Band(nameof(McpLimits.MaxReturnedPatterns), limits.MaxReturnedPatterns, 1, 1000, bands);
        Band(nameof(McpLimits.MaxProjectionBars), limits.MaxProjectionBars, 1, 100, bands);
        Band(nameof(McpLimits.MaxSeasonalityYears), limits.MaxSeasonalityYears, (int)SeasonalityChartConstants.MinYearsToOverlay, (int)SeasonalityChartConstants.MaxYearsToOverlay, bands);
        Band(nameof(McpLimits.MaxListedModels), limits.MaxListedModels, 1, 1000, bands);
        Band(nameof(McpLimits.MaxChartImageWidth), limits.MaxChartImageWidth, MinChartImageWidthBand, MaxChartImageSideBand, bands);
        Band(nameof(McpLimits.MaxChartImageHeight), limits.MaxChartImageHeight, MinChartImageHeightBand, MaxChartImageSideBand, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultChartImageWidth), limits.DefaultChartImageWidth, MinChartImageWidthBand,
            nameof(McpLimits.MaxChartImageWidth), limits.MaxChartImageWidth, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultChartImageHeight), limits.DefaultChartImageHeight, MinChartImageHeightBand,
            nameof(McpLimits.MaxChartImageHeight), limits.MaxChartImageHeight, bands);
        Band(nameof(McpLimits.MaxChartImageBars), limits.MaxChartImageBars, 1, MaxChartImageBarsBandMaximum, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultChartImageBars), limits.DefaultChartImageBars, 1,
            nameof(McpLimits.MaxChartImageBars), limits.MaxChartImageBars, bands);
        Band(nameof(McpLimits.MaxImageOverlays), limits.MaxImageOverlays, 1, 16, bands);
        Band(nameof(McpLimits.MaxImageMarkers), limits.MaxImageMarkers, 0, 500, bands);
        Band(nameof(McpLimits.MaxImageSavedDrawings), limits.MaxImageSavedDrawings, 1, 500, bands);
        Band(nameof(McpLimits.MaxImageHorizontalLines), limits.MaxImageHorizontalLines, 1, 100, bands);
        Band(nameof(McpLimits.MaxImageBarsListed), limits.MaxImageBarsListed, 0, MaxChartImageBarsBandMaximum, bands);
        Band(nameof(McpLimits.MaxDrawingFileBytes), limits.MaxDrawingFileBytes, 64 * Kibibyte, 64 * Mebibyte, bands);
        ValidateChartImageFontFamily(limits.ChartImageFontFamily);
        Band(nameof(McpLimits.MaxChartExportSymbols), limits.MaxChartExportSymbols, 1, 200, bands);
        Band(nameof(McpLimits.MaxChartExportImages), limits.MaxChartExportImages, 1, 200, bands);
        Band(nameof(McpLimits.BacktestMinBarsForRatioMetrics), limits.BacktestMinBarsForRatioMetrics, 2, 1000, bands);
        Band(nameof(McpLimits.BacktestSizingWarnRatio), limits.BacktestSizingWarnRatio, 0.0m, 1.0m, bands);
        Band(nameof(McpLimits.BacktestMinTradesForConfidence), limits.BacktestMinTradesForConfidence, 1, 100000, bands);
        Band(
            nameof(McpLimits.HostMemoryShareRatio),
            limits.HostMemoryShareRatio,
            DynamicResourceBoundsCalculator.MinHostMemoryShareRatio,
            DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio, bands);
        Band(nameof(McpLimits.MaxPairScreenSymbols), limits.MaxPairScreenSymbols, 2, 200, bands);
        Band(nameof(McpLimits.MaxPairScreenPairs), limits.MaxPairScreenPairs, 1, FrozenByScreenOptions.MaximumFamilyCapacity, bands);
        Band(nameof(McpLimits.MaxPairScreenReturnedCandidates), limits.MaxPairScreenReturnedCandidates, 1, 100, bands);
        Band(nameof(McpLimits.MaxPairBacktestTrades), limits.MaxPairBacktestTrades, 0, 1000, bands);
        Band(nameof(McpLimits.MaxPairSpreadSeriesBars), limits.MaxPairSpreadSeriesBars, 1, 5000, bands);
        BandAtMostPeer(nameof(McpLimits.DefaultPairSpreadSeriesBars), limits.DefaultPairSpreadSeriesBars, 1,
            nameof(McpLimits.MaxPairSpreadSeriesBars), limits.MaxPairSpreadSeriesBars, bands);
        Band(nameof(McpLimits.MaxPairMultivariateAssets), limits.MaxPairMultivariateAssets, 2, 10, bands);
        Band(nameof(McpLimits.MaxPairNettingPairs), limits.MaxPairNettingPairs, 2, 50, bands);
        BandAtMostPeer(nameof(McpLimits.MinCompactImageWidthPx), limits.MinCompactImageWidthPx, 32,
            nameof(McpLimits.MaxChartImageWidth), limits.MaxChartImageWidth, bands, hardMaximum: 320);
        BandAtMostPeer(nameof(McpLimits.MinCompactImageHeightPx), limits.MinCompactImageHeightPx, 16,
            nameof(McpLimits.MaxChartImageHeight), limits.MaxChartImageHeight, bands, hardMaximum: 240);
        Band(nameof(McpLimits.CompactChartMaxPixels), limits.CompactChartMaxPixels, 1_024, 262_144, bands);
        Band(nameof(McpLimits.MaxCompactChartExportImages), limits.MaxCompactChartExportImages, 1, 5_000, bands);
        Band(nameof(McpLimits.MaxChartExportGroupMembers), limits.MaxChartExportGroupMembers, 1, 5_000, bands);
        Band(nameof(McpLimits.MaxBatchTotalPixels), limits.MaxBatchTotalPixels, 1_000_000L, 1_000_000_000L, bands);
        Band(nameof(McpLimits.MaxChartExportParallelism), limits.MaxChartExportParallelism, 1, 16, bands);
        Band(nameof(McpLimits.MaxManifestBytes), limits.MaxManifestBytes, 1 * Mebibyte, 32 * Mebibyte, bands);
        Band(nameof(McpLimits.MinLineBarSpacingPx), limits.MinLineBarSpacingPx, 0.25m, 4.0m, bands);
        Band(nameof(McpLimits.CompactVerticalPaddingPercent), limits.CompactVerticalPaddingPercent, 0.0m, 20.0m, bands);
        Band(nameof(McpLimits.MinBarsToRenderNormalized), limits.MinBarsToRenderNormalized, 2, 60, bands);
        Band(nameof(McpLimits.DefaultNormalizationBars), limits.DefaultNormalizationBars, 2, 5000, bands);
        if (limits.MinBarsToRenderNormalized > limits.DefaultNormalizationBars)
        {
            throw new McpLimitsException(
                nameof(McpLimits.MinBarsToRenderNormalized),
                $"= {limits.MinBarsToRenderNormalized} must not exceed {nameof(McpLimits.DefaultNormalizationBars)} ({limits.DefaultNormalizationBars}).");
        }

        TightenReportedBound(bands, nameof(McpLimits.MinBarsToRenderNormalized), maximum: limits.DefaultNormalizationBars);
        TightenReportedBound(bands, nameof(McpLimits.DefaultNormalizationBars), minimum: limits.MinBarsToRenderNormalized);

        ValidateHexColor(nameof(McpLimits.DefaultBaselineAboveColor), limits.DefaultBaselineAboveColor);
        ValidateHexColor(nameof(McpLimits.DefaultBaselineBelowColor), limits.DefaultBaselineBelowColor);
        ValidateHexColor(nameof(McpLimits.DefaultBaselineLineColor), limits.DefaultBaselineLineColor);
        Band(nameof(McpLimits.MaxAbandonedCalls), limits.MaxAbandonedCalls, 1, 16, bands);
        Band(nameof(McpLimits.MaxAbandonedAgeSeconds), limits.MaxAbandonedAgeSeconds, 30, 3600, bands);
    }

    /// <summary>Bar ceiling only for an explicitly bounded SSA request.</summary>
    public static int EffectiveMaxSsaRequestBars(McpLimits limits) => Math.Min(limits.MaxCandlesPerRequest, MathBufferLimits.SsaMaxRequestBars);
    public static bool IsHeavySsaRequest(int embedding, int lookback)
        => embedding > MathBufferLimits.SsaHeavyEmbeddingThreshold || lookback > MathBufferLimits.SsaHeavyBarsThreshold;

    /// <summary>
    /// The bar limit of an image in force: <see cref="McpLimits.MaxChartImageBars"/>, but never more than a request can read (<see cref="McpLimits.MaxCandlesPerRequest"/>).
    /// Applied at run time and not as a start-up refusal, because a request limit below the image limit is a valid configuration that must keep starting.
    /// </summary>
    public static int EffectiveMaxChartImageBars(McpLimits limits) => Math.Min(limits.MaxChartImageBars, limits.MaxCandlesPerRequest);

    /// <summary>The bar count of an image in force when a call names none: <see cref="McpLimits.DefaultChartImageBars"/> within <see cref="EffectiveMaxChartImageBars"/>.</summary>
    public static int EffectiveDefaultChartImageBars(McpLimits limits) => Math.Min(limits.DefaultChartImageBars, EffectiveMaxChartImageBars(limits));

    /// <summary>The default bar count for sparkline and normalized charts within <see cref="EffectiveMaxChartImageBars"/>.</summary>
    public static int EffectiveDefaultNormalizationBars(McpLimits limits) => Math.Min(limits.DefaultNormalizationBars, EffectiveMaxChartImageBars(limits));

    /// <summary>
    /// The equity-curve point limit in force: <see cref="McpLimits.MaxEquityCurvePoints"/>, but never more than a full curve of
    /// <see cref="EquityCurvePointMaxBytes"/> per point can carry in <see cref="McpLimits.MaxResponseBytes"/>. It is applied at run time and not as a start-up
    /// refusal, because a response limit at its band minimum is a valid configuration that must keep starting.
    /// </summary>
    public static int EffectiveMaxEquityCurvePoints(McpLimits limits) => Math.Min(limits.MaxEquityCurvePoints, limits.MaxResponseBytes / EquityCurvePointMaxBytes);

    /// <summary>
    /// The largest <c>trendBars</c> a call may name: the calculation window (<see cref="McpLimits.MaxCandlesPerRequest"/>), but never below <see cref="SeriesSummaryStatistics.MinTrendBars"/>
    /// (the Core definition of the smallest trend window). Applied at run time, not as a start-up refusal, because a request limit below two bars is a valid configuration that must keep starting.
    /// </summary>
    public static int EffectiveMaxTrendBars(McpLimits limits) => Math.Max(SeriesSummaryStatistics.MinTrendBars, limits.MaxCandlesPerRequest);

    /// <summary>
    /// The largest <c>summaryBars</c> a call may name: the same bound as <see cref="EffectiveMaxTrendBars"/> (one definition, so the two windows cannot drift apart).
    /// A value above the number of calculated bars is not an error; it is clamped to that number when the summary is written.
    /// </summary>
    public static int EffectiveMaxSummaryBars(McpLimits limits) => EffectiveMaxTrendBars(limits);

    /// <summary>The trend window in force when a call names none: <see cref="McpLimits.DefaultSummaryTrendBars"/> within <see cref="EffectiveMaxTrendBars"/>.</summary>
    public static int EffectiveDefaultTrendBars(McpLimits limits) => Math.Min(limits.DefaultSummaryTrendBars, EffectiveMaxTrendBars(limits));

    // A validated lowerKey <= upperKey relation restricts both published single-key intervals.
    // The original validation still runs on the same key, with the same range and error order.
    private static void BandAtMostPeer(
        string key, int value, int minimum, string peerKey, int peer, List<McpLimitBand>? bands, int? hardMaximum = null)
    {
        Band(key, value, minimum, Math.Min(peer, hardMaximum ?? peer), bands);
        TightenReportedBound(bands, peerKey, minimum: value);
    }

    private static void BandAtLeastPeer(
        string key, int value, int maximum, string peerKey, int peer, List<McpLimitBand>? bands)
    {
        Band(key, value, peer, maximum, bands);
        TightenReportedBound(bands, peerKey, maximum: value);
    }

    private static void TightenReportedBound(List<McpLimitBand>? bands, string key, int? minimum = null, int? maximum = null)
    {
        if (bands is null)
        {
            return;
        }

        int index = bands.FindIndex(band => band.Key == key);
        McpLimitBand current = bands[index];
        bands[index] = current with
        {
            Minimum = minimum is int lo ? Math.Max((int)current.Minimum, lo) : current.Minimum,
            Maximum = maximum is int hi ? Math.Min((int)current.Maximum, hi) : current.Maximum,
        };
    }

    private static void Band(string key, int value, int minimum, int maximum, List<McpLimitBand>? bands)
    {
        if (value < minimum || value > maximum)
        {
            throw new McpLimitsException(key, $"= {value} is outside {minimum}..{maximum}.");
        }

        bands?.Add(new McpLimitBand(key, value, minimum, maximum));
    }

    private static void Band(string key, long value, long minimum, long maximum, List<McpLimitBand>? bands)
    {
        if (value < minimum || value > maximum)
        {
            throw new McpLimitsException(key, FormattableString.Invariant($"= {value} is outside {minimum}..{maximum}."));
        }

        bands?.Add(new McpLimitBand(key, value, minimum, maximum));
    }

    private static void Band(string key, decimal value, decimal minimum, decimal maximum, List<McpLimitBand>? bands)
    {
        if (value < minimum || value > maximum)
        {
            throw new McpLimitsException(key, FormattableString.Invariant($"= {value} is outside {minimum}..{maximum}."));
        }

        bands?.Add(new McpLimitBand(key, value, minimum, maximum));
    }

    private static void Band(string key, double value, double minimum, double maximum, List<McpLimitBand>? bands)
    {
        if (!double.IsFinite(value) || value < minimum || value > maximum)
        {
            throw new McpLimitsException(key, FormattableString.Invariant($"= {value} is outside {minimum}..{maximum}."));
        }

        bands?.Add(new McpLimitBand(key, value, minimum, maximum));
    }

    private static void ValidateChartImageFontFamily(string? value)
    {
        if (value is null)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new McpLimitsException(nameof(McpLimits.ChartImageFontFamily), "must not be empty or whitespace when specified.");
        }

        if (value.Length > ChartImageFontFamilyMaxLength)
        {
            throw new McpLimitsException(
                nameof(McpLimits.ChartImageFontFamily),
                FormattableString.Invariant($"exceeds maximum length of {ChartImageFontFamilyMaxLength} characters."));
        }

        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (char.IsControl(ch) || ch == '\u2028' || ch == '\u2029')
            {
                throw new McpLimitsException(nameof(McpLimits.ChartImageFontFamily), "must not contain control characters.");
            }
        }
    }

    private static void ValidateHexColor(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new McpLimitsException(key, "must be a non-empty hex color (#RRGGBB or #AARRGGBB).");
        }

        if (!HexColorParser.TryParse(value, out IndicatorColor color, out string errorReason) || color.A == 0)
        {
            throw new McpLimitsException(key, $"is not a valid non-transparent hex color: {errorReason}");
        }
    }
}
