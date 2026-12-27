using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Export;

namespace StockAnalyzer.McpServer.Limits;

/// <summary>
/// Tunable limits, bound from the <c>AiIntegration</c> configuration section. The property initialisers are the standard
/// values; the hard bands they must stay inside live in <see cref="McpLimitsContract"/> and are checked at start-up.
/// Values marked "provisional" in the decision register are confirmed by measurement in later Runs.
/// </summary>
public sealed class McpLimits
{
    public const string SectionName = "AiIntegration";
    public const int DefaultMaxCandlesPerRequest = 10000;

    public int MaxCandlesPerRequest { get; set; } = DefaultMaxCandlesPerRequest;

    public int DefaultCandleCount { get; set; } = 200;

    public int MaxIndicatorsPerCall { get; set; } = 16;

    /// <summary>Most derived series (binary operations on indicator series) one sa_calculate_indicators call may define; more is LIMIT_EXCEEDED (the list is never cut).</summary>
    public int MaxDerivedSeriesPerCall { get; set; } = 16;

    /// <summary>
    /// The trend window, in bars, of the series summary of sa_calculate_indicators (summary true) when the call does not say (trendBars). Where the calculation window is
    /// shorter than this, the whole window is used. The window in force never exceeds the largest <c>trendBars</c> a call may name (<see cref="McpLimitsContract.EffectiveMaxTrendBars"/>).
    /// </summary>
    public int DefaultSummaryTrendBars { get; set; } = 20;

    /// <summary>Most entries one sa_calculate_indicators lookbackOffsets list may hold; more is LIMIT_EXCEEDED (the list is never cut).</summary>
    public int MaxLookbackOffsets { get; set; } = 32;

    public int MaxSymbolsPerMetadataCall { get; set; } = 100;

    public int MaxReturnedTrades { get; set; } = 200;

    /// <summary>Most signal events (condition matched bars) sa_extract_signal_events returns.</summary>
    public int MaxReturnedEvents { get; set; } = 200;

    /// <summary>The maximum horizon in bars for any forward return calculation in sa_extract_signal_events.</summary>
    public int MaxForwardBars { get; set; } = 60;

    /// <summary>Most entries sa_extract_signal_events forwardBars list may hold; more is LIMIT_EXCEEDED.</summary>
    public int MaxForwardBarsList { get; set; } = 8;

    /// <summary>Most engine warnings (one per affected bar, so there can be thousands) that sa_run_backtest lists; the counts by code are always complete.</summary>
    public int MaxReturnedWarnings { get; set; } = 20;

    public int MaxOutputTailBars { get; set; } = 5000;

    /// <summary>How many trailing bars of each indicator series a result carries when the client does not say.</summary>
    public int DefaultOutputTailBars { get; set; } = 200;

    public int ToolTimeoutSeconds { get; set; } = 60;

    public int HeavyToolTimeoutSeconds { get; set; } = 180;

    public int QueueWaitSeconds { get; set; } = 60;

    /// <summary>
    /// How many light tool calls (not heavy, not execution) may run at the same time: the read-only tools and the note write tools. A heavy or execution tool waits until none runs and then runs alone.
    /// SQLite lets one note write commit at a time, in no fixed order; conflicting changes are caught by <c>expectedRevision</c>.
    /// 1 makes every call strictly one at a time (the behaviour before this limit existed). Standard value: 2 (owner decision U-01, 2026-11-16).
    /// </summary>
    public int MaxConcurrentReadOnlyCalls { get; set; } = 2;

    public int MaxResponseBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// Estimated maximum tokens (4 UTF-8 bytes per token, rounded up) of the JSON text part of one tool response.
    /// Default equals <see cref="MaxResponseBytes"/> / 4 so existing responses are unaffected; lower in configuration to enforce a strict token budget.
    /// </summary>
    public int MaxResponseTokens { get; set; } = McpResponseTokenLimits.Default;

    public int MaxRequestBytes { get; set; } = 1024 * 1024;

    public int MaxScreenerSymbols { get; set; } = 500;

    public int MaxReturnedMatches { get; set; } = 200;

    public int MaxSecondarySymbolsPerCall { get; set; } = 4;

    /// <summary>
    /// Most symbols one sa_calculate_cross_asset_stats call may analyze; more is LIMIT_EXCEEDED (the list is never cut).
    /// Standard value: 50.
    /// </summary>
    public int MaxCrossAssetSymbols { get; set; } = 50;

    /// <summary>
    /// Most symbols one sa_calculate_market_breadth call may analyze; more is LIMIT_EXCEEDED (the list is never cut).
    /// Standard value: 500.
    /// </summary>
    public int MaxBreadthSymbols { get; set; } = 500;

    /// <summary>
    /// Most symbols one sa_run_portfolio_backtest call may analyze; more is LIMIT_EXCEEDED (the list is never cut).
    /// Standard value: 50.
    /// </summary>
    public int MaxPortfolioBacktestSymbols { get; set; } = 50;

    /// <summary>
    /// Most universe symbols one sa_run_rebalance_backtest call may evaluate; more is LIMIT_EXCEEDED (the list is never cut).
    /// Standard value: 500.
    /// </summary>
    public int MaxRebalanceUniverseSymbols { get; set; } = 500;

    /// <summary>
    /// Maximum target holdings N one sa_run_rebalance_backtest call may hold at a time; more is LIMIT_EXCEEDED.
    /// Standard value: 50.
    /// </summary>
    public int MaxRebalanceHoldings { get; set; } = 50;

    /// <summary>
    /// Maximum rebalance evaluation dates one sa_run_rebalance_backtest call may step over; more is LIMIT_EXCEEDED.
    /// Standard value: 120.
    /// </summary>
    public int MaxRebalanceDates { get; set; } = 120;

    /// <summary>
    /// Most symbols one sa_calculate_indicators_batch call may evaluate; more is LIMIT_EXCEEDED (the list is never cut).
    /// Standard value: 50 (owner decision U-05, 2026-11-16).
    /// </summary>
    public int MaxBatchIndicatorSymbols { get; set; } = 50;

    /// <summary>
    /// Most trailing bars per series one sa_calculate_indicators_batch call may return (outputTailCount); more is LIMIT_EXCEEDED. Small on purpose: every symbol repeats the series.
    /// Standard value: 5 (owner decision U-05, 2026-11-16).
    /// </summary>
    public int MaxBatchIndicatorTailBars { get; set; } = 5;

    /// <summary>Most notes (and catalysts) sa_search_notes and sa_list_upcoming_catalysts return; the answer says when more matched (truncated). Standard value: 100 (owner decision U-08).</summary>
    public int MaxReturnedNotes { get; set; } = 100;

    /// <summary>Most items one sa_upsert_notes_bulk call may carry; more is LIMIT_EXCEEDED. Origin: mirrors MaxReturnedNotes default (100) and band (1..500) [U-12]; 500 items produce ~125 KB JSON, well within MaxResponseBytes (4 MiB). Standard value: 100.</summary>
    public int MaxBulkNoteItems { get; set; } = 100;

    /// <summary>Most closed positions sa_get_portfolio_summary lists (includeClosedPositions); the answer carries totalCount and truncated. Standard value: 200.</summary>
    public int MaxReturnedClosedPositions { get; set; } = 200;

    /// <summary>Most transactions sa_get_portfolio_summary lists (includeTransactions); the answer carries totalCount and truncated. Standard value: 200.</summary>
    public int MaxReturnedTransactions { get; set; } = 200;

    /// <summary>Most expressions one sa_evaluate_expressions call may carry; more is LIMIT_EXCEEDED. Standard value: 20.</summary>
    public int MaxCalculatorExpressions { get; set; } = 20;

    /// <summary>Most variables one sa_evaluate_expressions call may carry; more is LIMIT_EXCEEDED. Standard value: 50.</summary>
    public int MaxCalculatorVariables { get; set; } = CalculatorLimits.DefaultMaxInputVariables;

    /// <summary>Most days ahead of fromDate sa_list_upcoming_catalysts looks (horizonDays); more is LIMIT_EXCEEDED. Standard value: 365 (owner decision U-09).</summary>
    public int MaxCatalystHorizonDays { get; set; } = 365;

    /// <summary>Largest pivotLeftStrength and pivotRightStrength of anchorMode AutoPivots in sa_calculate_drawing_values (bars each side a swing must dominate); more is LIMIT_EXCEEDED. Standard value: 50 (owner decision U-12).</summary>
    public int MaxPivotStrength { get; set; } = 50;

    /// <summary>Most different comparison symbols (the primary symbol not counted) one relative-performance call aligns; more is LIMIT_EXCEEDED (never cut). Standard value = the chart's limit (the aligner's default, WatchlistConstants.MaxRelativePerformanceTargets).</summary>
    public int MaxComparisonTargets { get; set; } = WatchlistConstants.MaxRelativePerformanceTargets;

    public int DefaultTickerPageSize { get; set; } = 100;

    public int MaxTickersPerPage { get; set; } = 1000;

    /// <summary>Most nodes sa_list_ticker_groups lists; more is LIMIT_EXCEEDED (the tree is never cut).</summary>
    public int MaxGroupNodes { get; set; } = 500;

    /// <summary>Most symbols a Tickers-tab filter is evaluated on; more is LIMIT_EXCEEDED (the list is never cut).</summary>
    public int MaxFilterEvaluationSymbols { get; set; } = 5000;

    /// <summary>Most rules one sa_filter_tickers call evaluates; more is LIMIT_EXCEEDED (the list is never cut).</summary>
    public int MaxInlineFilterRules { get; set; } = 32;

    /// <summary>Most points one sa_run_backtest equity curve lists; more is LIMIT_EXCEEDED (the curve is never cut).</summary>
    public int MaxEquityCurvePoints { get; set; } = 5000;

    /// <summary>Most drawdown episodes one sa_run_backtest call may ask for (includeDrawdownEpisodes); more is LIMIT_EXCEEDED.</summary>
    public int MaxDrawdownEpisodes { get; set; } = 5;

    /// <summary>
    /// Most parameter combinations one sa_optimize_backtest call runs (the product of the value counts of its parameterRanges); more is LIMIT_EXCEEDED
    /// (the grid is never thinned). Standard value: a full-history daily run costs about 0.15 s (measured 2026-10-30), so 500 runs take about 75 s on one
    /// thread and about 25 s with <see cref="OptimizationDegreeOfParallelism"/> runs at a time, inside half of <see cref="HeavyToolTimeoutSeconds"/>.
    /// </summary>
    public int MaxOptimizationCombinations { get; set; } = 500;

    /// <summary>Most ranked combinations one sa_optimize_backtest call returns (topK); more is LIMIT_EXCEEDED.</summary>
    public int MaxOptimizationTopK { get; set; } = 10;

    /// <summary>Most parameters (entries of parameterRanges) one sa_optimize_backtest call varies; more is LIMIT_EXCEEDED.</summary>
    public int MaxOptimizationParameters { get; set; } = 4;

    /// <summary>How many backtests of one optimisation run at the same time. The result never depends on it (measured: 4 threads about 2.9x, 8 threads about 4.6x faster than 1).</summary>
    public int OptimizationDegreeOfParallelism { get; set; } = 4;

    /// <summary>
    /// Most windows one sa_run_walk_forward_analysis call runs; more is LIMIT_EXCEEDED (the windows are never cut). Every window runs the whole grid on its
    /// in-sample part, so a call costs at most this many times <see cref="MaxOptimizationCombinations"/> backtests, each about 0.07 ms per in-sample bar.
    /// Standard value, measured 2026-10-30 on 7203-T with 500 combinations and 4 threads: 12 windows of 1000 in-sample bars took 102 s (more than half of
    /// <see cref="HeavyToolTimeoutSeconds"/>), 12 windows of 500 bars 58 s; 8 windows of 1000 bars (about 68 s) stay inside half of it.
    /// </summary>
    public int MaxWalkForwardWindows { get; set; } = 8;

    /// <summary>
    /// The fewest trades a combination needs to be the best one of a walk-forward window (minInSampleTrades) or to be ranked by sa_optimize_backtest (minTrades)
    /// when the call does not say. 1: a combination that never traded has an objective such as totalReturn 0 that says nothing about the strategy
    /// (owner decisions 2026-10-30 and D-5 = A, 2026-11-04).
    /// </summary>
    public int DefaultMinInSampleTrades { get; set; } = 1;

    /// <summary>
    /// Most vertical price bins one sa_calculate_volume_profile call may divide the price range into (binCount).
    /// Standard value: 200 (the maximum row count of CoreVolumeProfileParameter).
    /// </summary>
    public int MaxVolumeProfileBins { get; set; } = 200;

    /// <summary>
    /// Most support and resistance levels one sa_find_support_resistance call may return (maxLevels).
    /// Standard value: 20.
    /// </summary>
    public int MaxSupportResistanceLevels { get; set; } = 20;

    /// <summary>
    /// Most evaluation dates one sa_calculate_drawing_values call may calculate (evaluationDates).
    /// Standard value: 20.
    /// </summary>
    public int MaxDrawingEvaluationDates { get; set; } = 20;

    /// <summary>
    /// Most dominant frequency bins one sa_analyze_cycles call may return (topBins).
    /// Standard value: 50.
    /// </summary>
    public int MaxCycleBins { get; set; } = 50;

    /// <summary>
    /// Most chart patterns one sa_detect_chart_patterns call may return (maxPatterns).
    /// Standard value: 100.
    /// </summary>
    public int MaxReturnedPatterns { get; set; } = 100;

    /// <summary>
    /// Most future projection bars one sa_project_price_path call may request (horizonBars).
    /// Standard value: 100.
    /// </summary>
    public int MaxProjectionBars { get; set; } = 100;

    /// <summary>
    /// Most historical calendar years one sa_get_seasonality call may overlay (years).
    /// Standard value: 50.
    /// </summary>
    public int MaxSeasonalityYears { get; set; } = 50;

    /// <summary>
    /// Most model generations sa_list_models returns (limit).
    /// Standard value: 100.
    /// </summary>
    public int MaxListedModels { get; set; } = 100;

    /// <summary>
    /// Widest image one sa_render_chart_image call may ask for (width, pixels); more is LIMIT_EXCEEDED. The native image buffer is width x height x 4 bytes
    /// (at most 4096 x 4096 x 4 = 64 MiB inside the bands). Standard value: 1920.
    /// </summary>
    public int MaxChartImageWidth { get; set; } = 1920;

    /// <summary>Tallest image one sa_render_chart_image call may ask for (height, pixels); more is LIMIT_EXCEEDED. Standard value: 1200.</summary>
    public int MaxChartImageHeight { get; set; } = 1200;

    /// <summary>The image width in pixels when sa_render_chart_image is called without width. Standard value: 1200.</summary>
    public int DefaultChartImageWidth { get; set; } = 1200;

    /// <summary>The image height in pixels when sa_render_chart_image is called without height. Standard value: 800.</summary>
    public int DefaultChartImageHeight { get; set; } = 800;

    /// <summary>
    /// Most bars one sa_render_chart_image image may draw (barCount); more is LIMIT_EXCEEDED. The limit in force never exceeds
    /// <see cref="MaxCandlesPerRequest"/> (<see cref="McpLimitsContract.EffectiveMaxChartImageBars"/>). Standard value: 500.
    /// </summary>
    public int MaxChartImageBars { get; set; } = 500;

    /// <summary>The number of bars sa_render_chart_image draws when the call does not say (barCount). Standard value: 200 (as <see cref="DefaultCandleCount"/>).</summary>
    public int DefaultChartImageBars { get; set; } = 200;

    /// <summary>Most overlay indicators (drawn on the price panel) one sa_render_chart_image call may name; more is LIMIT_EXCEEDED. Standard value: 5.</summary>
    public int MaxImageOverlays { get; set; } = 5;

    /// <summary>Most buy/sell markers one sa_render_chart_image call may name; more is LIMIT_EXCEEDED. Standard value: 50.</summary>
    public int MaxImageMarkers { get; set; } = 50;

    /// <summary>Most saved drawings one sa_render_chart_image call draws with includeSavedDrawings (the first in the saved order; the rest are named in warnings, nothing is refused). Standard value: 50 (owner decision U-14).</summary>
    public int MaxImageSavedDrawings { get; set; } = 50;

    public int MaxImageHorizontalLines { get; set; } = 20;

    /// <summary>Largest saved drawing file (bytes) the server reads into memory for sa_get_chart_drawings and includeSavedDrawings; a larger file is DATA_UNAVAILABLE. Standard value: 1 MiB (1048576; the largest file measured in the application's data was about 17 KB).</summary>
    public int MaxDrawingFileBytes { get; set; } = FileReadOnlyDrawingDocumentSource.DefaultMaxFileBytes;

    /// <summary>
    /// Most bars the structured result of sa_render_chart_image lists (the pixel positions of the drawn bars); the bars left out are counted
    /// (barsOmittedCount) and never silently dropped. Standard value: 200.
    /// </summary>
    public int MaxImageBarsListed { get; set; } = 200;

    /// <summary>
    /// Optional preferred font family name used when rendering user-styled chart images (for example CJK-capable system fonts).
    /// When null, the platform default font fallback is used. Maximum 128 characters; must not be whitespace-only or contain control characters. Standard value: null.
    /// </summary>
    public string? ChartImageFontFamily { get; set; }

    /// <summary>
    /// Maximum number of symbols processed in a single batch chart export request (more raises LIMIT_EXCEEDED). Standard value: 50.
    /// </summary>
    public int MaxChartExportSymbols { get; set; } = 50;

    /// <summary>
    /// Maximum number of images produced by a single batch chart export request (symbols x timeFrames; more raises LIMIT_EXCEEDED). Standard value: 50.
    /// </summary>
    public int MaxChartExportImages { get; set; } = 50;

    /// <summary>
    /// Minimum evaluated return samples (<c>m = SampleCount = evaluatedBarCount = Equity.Length - 1</c>)
    /// before ratio metrics omit <c>SAMPLE_TOO_SMALL</c> advisory warnings.
    /// Defaults to <see cref="BacktestReportGenerator.MinReturnSamplesForRatioMetrics"/>. Standard value: 20.
    /// </summary>
    public int BacktestMinBarsForRatioMetrics { get; set; } = BacktestReportGenerator.MinReturnSamplesForRatioMetrics;

    /// <summary>
    /// Minimum fraction of initial capital that a FixedQuantity backtest position's largest notional
    /// (<c>sizingParameter * highestClose</c>) must reach before <c>SIZING_NOTIONAL_SMALL</c> warns.
    /// Standard value: 0.01 (1%).
    /// </summary>
    public decimal BacktestSizingWarnRatio { get; set; } = 0.01m;

    /// <summary>
    /// Closed-trade count below which a backtest result is called statistically unreliable (<c>LOW_TRADE_COUNT</c> advisory, for 1 up to this value minus 1 trades).
    /// Defaults to <see cref="BacktestReport.SqnWarningMinTrades"/>, the rule the report's own SQN warning uses. Standard value: 30.
    /// </summary>
    public int BacktestMinTradesForConfidence { get; set; } = BacktestReport.SqnWarningMinTrades;

    /// <summary>
    /// Share of the active performance profile's working-memory budget and parallelism allocated to the read-only / MCP host
    /// when co-hosted with the GUI (<c>0.5</c> by default; validated strictly within <c>[0.1, 1.0]</c>). Set to <c>1.0</c> in
    /// admin <c>appsettings.json</c> for standalone MCP-only deployments. Blocked from <c>user_mcpserver_settings.json</c>.
    /// </summary>
    public double HostMemoryShareRatio { get; set; } = DynamicResourceBoundsCalculator.DefaultReadOnlyHostMemoryShareRatio;

    /// <summary>Maximum number of distinct symbols accepted by sa_screen_pairs; more is LIMIT_EXCEEDED. Standard value: 50.</summary>
    public int MaxPairScreenSymbols { get; set; } = 50;

    /// <summary>Maximum number of unordered candidate pairs evaluated in a single sa_screen_pairs call; more is LIMIT_EXCEEDED. Standard value: 1225.</summary>
    public int MaxPairScreenPairs { get; set; } = 1225;

    /// <summary>Standard retained/paging candidate limit for pair screens.</summary>
    public const int DefaultMaxPairScreenReturnedCandidates = 20;

    /// <summary>Maximum ranked rows returned by one pair screen or retained-result page.</summary>
    public int MaxPairScreenReturnedCandidates { get; set; } = DefaultMaxPairScreenReturnedCandidates;

    /// <summary>Maximum number of closed pair trades returned inline by sa_run_pair_backtest. Standard value: 200.</summary>
    public int MaxPairBacktestTrades { get; set; } = 200;

    /// <summary>Maximum number of trailing spread-series bars returned by pair-trading tools. Standard value: 252.</summary>
    public int MaxPairSpreadSeriesBars { get; set; } = 252;

    /// <summary>Default number of trailing spread-series bars returned when the caller omits the count. Standard value: 60.</summary>
    public int DefaultPairSpreadSeriesBars { get; set; } = 60;

    /// <summary>Maximum number of assets evaluated in one Johansen multivariate stat-arb call. Standard value: 5.</summary>
    public int MaxPairMultivariateAssets { get; set; } = PairTradingDefaults.DefaultMaxJohansenAssets;

    /// <summary>Maximum number of pairs evaluated in one post-hoc portfolio netting call. Standard value: 20.</summary>
    public int MaxPairNettingPairs { get; set; } = PairTradingDefaults.DefaultMaxPortfolioNettingPairs;

    /// <summary>Minimum allowed image width in pixels for compact charts (such as sparklines). Standard value: 64.</summary>
    public int MinCompactImageWidthPx { get; set; } = 64;

    /// <summary>Minimum allowed image height in pixels for compact charts (such as sparklines). Standard value: 20.</summary>
    public int MinCompactImageHeightPx { get; set; } = 20;

    /// <summary>Maximum pixel area (width x height) that automatically qualifies as compact mode when preset is omitted. Standard value: 32768.</summary>
    public int CompactChartMaxPixels { get; set; } = 32_768;

    /// <summary>Maximum total PNG images produced by a single compact batch chart export request. Standard value: 1500.</summary>
    public int MaxCompactChartExportImages { get; set; } = 1_500;

    /// <summary>Maximum number of ticker group members expanded for a batch chart export groupId request. Standard value: 2000.</summary>
    public int MaxChartExportGroupMembers { get; set; } = 2_000;

    /// <summary>Maximum cumulative pixel count across all images generated in a single batch chart export request. Standard value: 115200000.</summary>
    public long MaxBatchTotalPixels { get; set; } = 115_200_000L;

    /// <summary>Maximum worker parallelism for batch chart image export (clamped by processor count and memory budget). Standard value: 4.</summary>
    public int MaxChartExportParallelism { get; set; } = 4;

    /// <summary>Maximum allowed size in bytes for reading or writing a chart export manifest file. Standard value: 4194304 (4 MiB).</summary>
    public int MaxManifestBytes { get; set; } = FileChartExportWriteGateway.MaxManifestBytes;

    /// <summary>Minimum horizontal spacing in pixels per bar for line, area, and standalone indicator charts. Standard value: 0.5.</summary>
    public decimal MinLineBarSpacingPx { get; set; } = 0.5m;

    /// <summary>Vertical padding percentage applied above and below non-flat compact chart series ranges (0 to 20). Standard value: 5.0.</summary>
    public decimal CompactVerticalPaddingPercent { get; set; } = 5.0m;

    /// <summary>Minimum number of bars required to render a normalized chart series. Standard value: 2.</summary>
    public int MinBarsToRenderNormalized { get; set; } = 2;

    /// <summary>Default bar count for sparkline preset and normalized chart rendering when barCount and startDate are omitted. Standard value: 60.</summary>
    public int DefaultNormalizationBars { get; set; } = 60;

    /// <summary>Default hex color for series segments at or above the horizontal baseline. Standard value: #2E7D32.</summary>
    public string DefaultBaselineAboveColor { get; set; } = "#2E7D32";

    /// <summary>Default hex color for series segments below the horizontal baseline. Standard value: #C62828.</summary>
    public string DefaultBaselineBelowColor { get; set; } = "#C62828";

    /// <summary>Default hex color for the horizontal baseline guide line. Standard value: #757575.</summary>
    public string DefaultBaselineLineColor { get; set; } = "#757575";

    /// <summary>
    /// Maximum active detached non-cooperative timed-out/cancelled tool calls allowed before the server enters <c>DegradedDraining</c> and exits for restart.
    /// Independently of this count, full slot exhaustion (an exclusive call or <see cref="MaxConcurrentReadOnlyCalls"/> read-only calls) triggers after up to 30 s grace. Standard value: 2.
    /// </summary>
    public int MaxAbandonedCalls { get; set; } = 2;

    /// <summary>
    /// Maximum age in seconds (measured from the abandonment timestamp) any detached non-cooperative tool call may remain stuck before the server enters <c>DegradedDraining</c>.
    /// Standard value: 300.
    /// </summary>
    public int MaxAbandonedAgeSeconds { get; set; } = 300;
}
