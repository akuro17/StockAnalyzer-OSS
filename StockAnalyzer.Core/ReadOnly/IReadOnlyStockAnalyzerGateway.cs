using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.PairTrading;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Services.Search;
using StockAnalyzer.Core.Services.Backtest.Evaluation;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// The complete surface a read-only host (the MCP server) may use. Every member reads; none writes, deletes,
/// starts a process or contacts an external service. Symbols are validated with <see cref="TickerSymbol.IsWellFormed"/>
/// and canonicalised with <see cref="TickerSymbol.Canonicalize"/>.
/// </summary>
public interface IReadOnlyStockAnalyzerGateway
{
    /// <summary>Canonical symbols of all available tickers.</summary>
    Task<IReadOnlyList<string>> GetAvailableTickersAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Latest <paramref name="count"/> bars of <paramref name="symbol"/> in chronological order.
    /// Uses a new cache per call, so a call never sees data cached by an earlier call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="symbol"/> is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    /// <exception cref="NotSupportedException"><paramref name="timeFrame"/> is not in <see cref="ReadOnlyGatewayContract.SupportedTimeFrames"/>.</exception>
    Task<IReadOnlyList<CandleData>> GetCandlesAsync(string symbol, TimeFrame timeFrame, int count, CancellationToken cancellationToken = default);

    /// <summary>
    /// The latest <paramref name="count"/> bars of <paramref name="symbol"/> whose timestamp date is on or before <paramref name="endDate"/>, in chronological
    /// order (fewer when fewer are stored; empty when none is). The whole stored daily history is read for the call and cut at the date, so the date may be older
    /// than the newest <paramref name="count"/> bars, which <see cref="GetCandlesAsync"/> cannot reach. A weekly or monthly bar is aggregated from the days up to
    /// <paramref name="endDate"/> only (it is dated by its first day and its high, low, close and volume never include a later day). Uses a new cache per call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="symbol"/> is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    /// <exception cref="NotSupportedException"><paramref name="timeFrame"/> is not in <see cref="ReadOnlyGatewayContract.SupportedTimeFrames"/>.</exception>
    Task<IReadOnlyList<CandleData>> GetCandlesUpToAsync(string symbol, TimeFrame timeFrame, DateOnly endDate, int count, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads up to <paramref name="lookbackBars"/> aggregated bars of <paramref name="symbol"/> dated on or before
    /// <paramref name="endDate"/> in chronological order, along with a flag indicating whether older bars exist
    /// before the returned lookback window.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="symbol"/> is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="startDate"/> is after <paramref name="endDate"/>, or <paramref name="lookbackBars"/> is not positive.</exception>
    /// <exception cref="NotSupportedException"><paramref name="timeFrame"/> is not in <see cref="ReadOnlyGatewayContract.SupportedTimeFrames"/>.</exception>
    async Task<CandleRangeLoadResult> GetCandlesInRangeAsync(
        string symbol,
        TimeFrame timeFrame,
        DateOnly startDate,
        DateOnly endDate,
        int lookbackBars,
        CancellationToken cancellationToken = default)
    {
        if (startDate > endDate)
        {
            throw new ArgumentOutOfRangeException(nameof(startDate), startDate, "Start date must be on or before end date.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(lookbackBars);

        int probeCount = lookbackBars < int.MaxValue ? lookbackBars + 1 : int.MaxValue;
        IReadOnlyList<CandleData> probed = await GetCandlesUpToAsync(symbol, timeFrame, endDate, probeCount, cancellationToken).ConfigureAwait(false);
        if (probed.Count > lookbackBars)
        {
            var trimmed = new CandleData[lookbackBars];
            int startIndex = probed.Count - lookbackBars;
            for (int i = 0; i < lookbackBars; i++)
            {
                trimmed[i] = probed[startIndex + i];
            }

            return new CandleRangeLoadResult(trimmed, HasOlderBarsBeforeLookback: true);
        }

        return new CandleRangeLoadResult(probed, HasOlderBarsBeforeLookback: false);
    }

    /// <summary>Stored metadata for <paramref name="symbol"/>, or null when none is stored. Never fetches from an external source.</summary>
    /// <exception cref="DataUnavailableException">The stored file exists but could not be read.</exception>
    Task<TickerMetadata?> GetStoredTickerMetadataAsync(string symbol, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates synthetic alignment and quality diagnostics for binary custom formula symbols,
    /// returning <see langword="null"/> for physical literal tickers.
    /// </summary>
    Task<SyntheticCandleComputationResult?> GetSyntheticDiagnosticsAsync(
        string symbol,
        TimeFrame timeFrame,
        int count,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<SyntheticCandleComputationResult?>(null);

    /// <summary>
    /// Immutable metadata search snapshot covering all stored metadata files (lightweight fields, tag indices,
    /// and optionally resident long-text fields). Never fetches from external sources or modifies disk.
    /// </summary>
    Task<MetadataSearchSnapshot> GetMetadataSearchSnapshotAsync(CancellationToken cancellationToken = default);

    /// <summary>Latest stored bar timestamp (e.g. DuckDB <c>MAX(date)</c>) of <paramref name="symbol"/>, or null when nothing is stored.</summary>
    Task<DateTimeOffset?> GetTimeSeriesLastUpdatedAsync(string symbol, CancellationToken cancellationToken = default);

    /// <summary>Stored history coverage summary (available bar counts and earliest/latest dates across supported timeframes) for <paramref name="symbol"/>.</summary>
    Task<SymbolCoverage> GetCoverageAsync(string symbol, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calculates the indicators on a thread-pool thread. The returned task is the underlying calculation itself:
    /// the pipeline has no cancellation token, so a caller that stops waiting (timeout, cancellation) leaves the
    /// calculation running and owns the decision about when its resources are released.
    /// </summary>
    Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null);

    /// <summary>
    /// The Reverse Watch curve of <paramref name="candles"/> with the application's own service (the chart's calculation), or null when it cannot be
    /// calculated (for example fewer bars than <paramref name="period"/>). The phase of every point is relative to the last <paramref name="dataCount"/> points.
    /// </summary>
    ReverseWatchCurveData? CalculateReverseWatch(
        IReadOnlyList<CoreCandleData> candles,
        int period,
        string symbol,
        bool isMaBased = true,
        bool isLogScaleVolume = false,
        int dataCount = 0);

    /// <summary>
    /// Calculates the series, effective sizing, DataWindow metrics and optional pattern analysis for <paramref name="request"/>
    /// over <paramref name="candles"/> (HeikinAshi, Renko, Kagi, PointAndFigure, ThreeLineBreak).
    /// </summary>
    ChartSeriesCalculationResult CalculateChartSeries(
        IReadOnlyList<CoreCandleData> candles,
        ChartSeriesRequest request,
        CancellationToken cancellationToken = default)
        => new StockAnalyzer.Core.Services.Analysis.ChartSeriesCalculationService().Calculate(candles, request, cancellationToken);

    /// <summary>
    /// Evaluates <paramref name="condition"/> on the stored bars of every symbol in <paramref name="symbols"/> with the Screener's own service and returns the
    /// symbols that meet it, in the order of <paramref name="symbols"/>. Metadata is read from the stored files only. Cancellation stops the scan.
    /// </summary>
    /// <exception cref="ArgumentException">A symbol is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The condition uses an Offset above the configured maximum.</exception>
    Task<IReadOnlyList<string>> RunScreenerAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="RunScreenerAsync(IReadOnlyList{string}, IScreeningCondition, TimeFrame, CancellationToken)"/> for a condition whose indicators compare
    /// two tickers: the stored bars of <paramref name="comparisonSymbols"/> are read once, with the history the condition needs, and shared by the
    /// evaluation of every symbol. A symbol of the list that is also evaluated is compared with itself. An empty list is the overload above.
    /// </summary>
    /// <exception cref="ArgumentException">A symbol is not well formed.</exception>
    Task<IReadOnlyList<string>> RunScreenerAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        CancellationToken cancellationToken = default)
        => comparisonSymbols.Count == 0
            ? RunScreenerAsync(symbols, condition, timeFrame, cancellationToken)
            : throw new NotSupportedException($"{GetType().Name} does not evaluate indicators that compare two tickers.");

    /// <summary>
    /// Computes the cross-sectional evaluation context (such as RS Rating) across <paramref name="symbols"/> once for a scan.
    /// Returns an empty context when <paramref name="asOfDate"/> is specified or when cross-sectional data is unavailable.
    /// </summary>
    Task<IScreenerEvaluationContext?> EvaluateScreenerContextAsync(
        IReadOnlyList<string> symbols,
        DateOnly? asOfDate = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IScreenerEvaluationContext?>(asOfDate.HasValue ? ScreenerEvaluationContext.Empty : null);

    /// <summary>
    /// Scores the relative Screener columns (percentile, quartile, sector Z; <see cref="ScreenerCrossSectionalColumns"/>) of <paramref name="metrics"/> over <paramref name="symbols"/>
    /// once before scanning and chains them onto <paramref name="baseContext"/>, so that the values of the matches can be shown. Returns <paramref name="baseContext"/>
    /// unchanged for no metric, no symbol or a context of an as-of date; a gateway that does not override it leaves the scan to score them itself (the values then read null).
    /// </summary>
    Task<IScreenerEvaluationContext?> EvaluateCrossSectionalContextAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<string> metrics,
        IScreenerEvaluationContext? baseContext,
        CancellationToken cancellationToken = default)
        => Task.FromResult(baseContext);

    /// <summary>
    /// Pre-fetches unique universe-breadth requests once before scanning/sorting and merges them into <paramref name="baseContext"/>.
    /// </summary>
    Task<IScreenerEvaluationContext?> EvaluateUniverseBreadthContextAsync(
        IReadOnlyList<UniverseBreadthKey> keys,
        IScreenerEvaluationContext? baseContext,
        TimeFrame? scanTimeFrame = null,
        CancellationToken cancellationToken = default)
        => Task.FromResult(baseContext);

    /// <summary>
    /// Precomputes point-in-time filed fundamental columns (<see cref="ScreenerFiledColumns"/>) across <paramref name="symbols"/>
    /// (both with and without <paramref name="asOfDate"/>) and chains them onto <paramref name="baseContext"/>.
    /// </summary>
    Task<IScreenerEvaluationContext?> EvaluateFiledContextAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<FiledLookupKey> columns,
        DateOnly? asOfDate,
        IScreenerEvaluationContext? baseContext,
        CancellationToken cancellationToken = default)
        => Task.FromResult(baseContext);

    Task<IReadOnlyList<string>> RunScreenerAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        IScreenerEvaluationContext? evaluationContext,
        CancellationToken cancellationToken = default)
        => RunScreenerAsync(symbols, condition, timeFrame, comparisonSymbols, cancellationToken);

    /// <summary>
    /// The scan of <see cref="RunScreenerAsync(IReadOnlyList{string}, IScreeningCondition, TimeFrame, IReadOnlyList{string}, CancellationToken)"/> over the bars of
    /// <paramref name="selection"/>: with an as-of date each symbol is evaluated on its last bar dated on or before it (a weekly or monthly bar is built from the days up
    /// to the date), the comparison symbols too; a weekly or monthly frame is built from the stored daily bars; <see cref="ScreenerBarSelection.CompleteBarsOnly"/> leaves out
    /// a last period that has not ended. A symbol with no bar to evaluate is returned in <see cref="ScreenerBarsResult.SymbolsWithoutBars"/>. Metadata is the stored snapshot.
    /// </summary>
    /// <exception cref="ArgumentException">A symbol is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The condition uses an Offset above the configured maximum.</exception>
    /// <exception cref="NotSupportedException">The host cannot rebuild its screener over another data source.</exception>
    Task<ScreenerBarsResult> RunScreenerOnBarsAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        ScreenerBarSelection selection,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not run a scan on a selection of bars.");

    Task<ScreenerBarsResult> RunScreenerOnBarsAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext,
        CancellationToken cancellationToken = default)
        => RunScreenerOnBarsAsync(symbols, condition, timeFrame, comparisonSymbols, selection, cancellationToken);

    /// <summary>
    /// The latest <paramref name="count"/> bars of <paramref name="symbol"/> that a scan over <paramref name="selection"/> evaluates (the same cut, aggregation and partial-period
    /// rule), in chronological order; empty when there is none. Used to show the values a scan read. Uses a new cache per call.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="symbol"/> is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    /// <exception cref="NotSupportedException"><paramref name="timeFrame"/> is not in <see cref="ReadOnlyGatewayContract.SupportedTimeFrames"/>.</exception>
    Task<IReadOnlyList<CandleData>> GetScreenerBarsAsync(
        string symbol,
        TimeFrame timeFrame,
        ScreenerBarSelection selection,
        int count,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not read a selection of bars.");

    /// <summary>The saved Screener templates (favourites first, then by name). Reads the template files only: nothing is created, migrated or written.</summary>
    Task<ScreenerTemplateListing> ListScreenerTemplatesAsync(CancellationToken cancellationToken = default);

    /// <summary>The saved Screener template with <paramref name="id"/>, or null when there is none or its file cannot be read.</summary>
    Task<ScreenerIndicatorTemplate?> GetScreenerTemplateAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The saved backtest-condition templates (favourites first, then by name). Reads the template files only: nothing is created, migrated or written.</summary>
    Task<BacktestConditionTemplateListing> ListBacktestConditionTemplatesAsync(CancellationToken cancellationToken = default);

    /// <summary>The saved backtest-condition template with <paramref name="id"/>, or null when there is none or its file cannot be read.</summary>
    Task<BacktestConditionTemplate?> GetBacktestConditionTemplateAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates the enabled entries of <paramref name="template"/> with the Screener's own template evaluator (entries are combined by the
    /// And/Or of the preceding entry, as the Screener tab does) and returns the symbols that meet it, in no particular order.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An entry uses an Offset above the configured maximum.</exception>
    Task<IReadOnlyList<string>> RunScreenerTemplateAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// <see cref="RunScreenerTemplateAsync(IReadOnlyList{string}, ScreenerIndicatorTemplate, TimeFrame, CancellationToken)"/> for a template whose
    /// indicators compare two tickers; <paramref name="comparisonSymbols"/> are read once as in the Screener overload. An empty list is the overload above.
    /// </summary>
    Task<IReadOnlyList<string>> RunScreenerTemplateAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        CancellationToken cancellationToken = default)
        => comparisonSymbols.Count == 0
            ? RunScreenerTemplateAsync(symbols, template, timeFrame, cancellationToken)
            : throw new NotSupportedException($"{GetType().Name} does not evaluate indicators that compare two tickers.");

    /// <summary>
    /// <see cref="RunScreenerOnBarsAsync"/> for a saved template: the enabled entries are combined as in
    /// <see cref="RunScreenerTemplateAsync(IReadOnlyList{string}, ScreenerIndicatorTemplate, TimeFrame, IReadOnlyList{string}, CancellationToken)"/>, over the bars of <paramref name="selection"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An entry uses an Offset above the configured maximum.</exception>
    /// <exception cref="NotSupportedException">The host cannot rebuild its screener over another data source.</exception>
    Task<ScreenerBarsResult> RunScreenerTemplateOnBarsAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        ScreenerBarSelection selection,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not run a scan on a selection of bars.");

    Task<ScreenerBarsResult> RunScreenerTemplateOnBarsAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext,
        CancellationToken cancellationToken = default)
        => RunScreenerTemplateOnBarsAsync(symbols, template, timeFrame, comparisonSymbols, selection, cancellationToken);

    /// <summary>
    /// The scan in which every side of <paramref name="condition"/> reads the bars of its OWN time frame (<see cref="IScreenerService.ScreenWithSideFramesAsync"/>), built from the
    /// stored daily bars: with an as-of date each frame is built from the days up to it, <see cref="ScreenerBarSelection.CompleteBarsOnly"/> leaves out a last weekly or monthly period that
    /// has not ended. Matched symbols are in the order of <paramref name="symbols"/>. Indicators that compare two tickers are not evaluated (no comparison symbols are read).
    /// </summary>
    /// <exception cref="ArgumentException">A symbol is not well formed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The condition uses an Offset above the configured maximum.</exception>
    /// <exception cref="NotSupportedException">A side reads a time frame outside <see cref="ReadOnlyGatewayContract.SupportedTimeFrames"/>, or the host does not scan sides on their own time frames.</exception>
    Task<ScreenerSideFramesResult> RunScreenerWithSideFramesAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        ScreenerBarSelection selection,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not scan sides on their own time frames.");

    Task<ScreenerSideFramesResult> RunScreenerWithSideFramesAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext,
        CancellationToken cancellationToken = default)
        => RunScreenerWithSideFramesAsync(symbols, condition, selection, cancellationToken);

    /// <summary>
    /// <see cref="RunScreenerWithSideFramesAsync"/> for a saved template: the enabled entries are combined as in
    /// <see cref="RunScreenerTemplateAsync(IReadOnlyList{string}, ScreenerIndicatorTemplate, TimeFrame, CancellationToken)"/>, each side reading its own stored time frame; the
    /// reports of the entries are merged. Matched symbols are in no particular order.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An entry uses an Offset above the configured maximum.</exception>
    /// <exception cref="NotSupportedException">A side reads a time frame outside <see cref="ReadOnlyGatewayContract.SupportedTimeFrames"/>, or the host does not scan sides on their own time frames.</exception>
    Task<ScreenerSideFramesResult> RunScreenerTemplateWithSideFramesAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        ScreenerBarSelection selection,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not scan sides on their own time frames.");

    Task<ScreenerSideFramesResult> RunScreenerTemplateWithSideFramesAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext,
        CancellationToken cancellationToken = default)
        => RunScreenerTemplateWithSideFramesAsync(symbols, template, selection, cancellationToken);

    Task<IReadOnlyList<string>> RunScreenerTemplateAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IReadOnlyList<string> comparisonSymbols,
        IScreenerEvaluationContext? evaluationContext,
        CancellationToken cancellationToken = default)
        => RunScreenerTemplateAsync(symbols, template, timeFrame, comparisonSymbols, cancellationToken);

    /// <summary>
    /// Runs one backtest in memory with the application's own preparation service and evaluation service (the Backtest window's path):
    /// the stored bars are read, the engine simulates, the report and the run fingerprint are built. Nothing is saved or exported.
    /// Cancellation stops the simulation at the next bar.
    /// </summary>
    /// <exception cref="ArgumentException">The snapshot symbol is not well formed or the snapshot is rejected by the engine's validation.</exception>
    /// <exception cref="NotSupportedException">The execution model or the time frame is not supported by the read-only host.</exception>
    Task<BacktestEvaluationArtifact> RunBacktestAsync(BacktestRunSnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs many backtests using the gateway's active profile parallelism (falling back to legacy default),
    /// returning artifacts in the order of <paramref name="snapshots"/>.
    /// </summary>
    Task<IReadOnlyList<BacktestEvaluationArtifact>> RunBacktestBatchAsync(
        IReadOnlyList<BacktestRunSnapshot> snapshots,
        CancellationToken cancellationToken = default)
        => RunBacktestBatchAsync(snapshots, Math.Max(1, Environment.ProcessorCount), artifact => artifact, cancellationToken);

    /// <summary>
    /// Runs many backtests with <see cref="RunBacktestAsync"/>'s own path and returns the artifacts in the order of <paramref name="snapshots"/>;
    /// each artifact equals the one a single <see cref="RunBacktestAsync"/> call would return (down to the run fingerprint). The stored bars of a
    /// (symbol, time frame) are read once for the whole batch. At most <paramref name="degreeOfParallelism"/> runs execute at the same time; the
    /// result does not depend on that number. The first failure in input order is rethrown with its original type (runs after it may be skipped),
    /// and cancellation stops the batch without a partial result. The default implementation runs the snapshots one after another.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="degreeOfParallelism"/> is below 1.</exception>
    /// <exception cref="ArgumentException">A snapshot symbol is not well formed or a snapshot is rejected by the engine's validation.</exception>
    /// <exception cref="NotSupportedException">A snapshot uses an execution model or time frame the read-only host does not support.</exception>
    Task<IReadOnlyList<BacktestEvaluationArtifact>> RunBacktestBatchAsync(
        IReadOnlyList<BacktestRunSnapshot> snapshots,
        int degreeOfParallelism,
        CancellationToken cancellationToken = default)
        => RunBacktestBatchAsync(snapshots, degreeOfParallelism, artifact => artifact, cancellationToken);

    /// <summary>
    /// <see cref="RunBacktestBatchAsync(IReadOnlyList{BacktestRunSnapshot}, int, CancellationToken)"/> that hands each artifact to
    /// <paramref name="project"/> as soon as its run ends and keeps only the projection, so a large batch does not hold every equity curve and trade list
    /// at once. <paramref name="project"/> may run on several threads at the same time and must not modify the artifact; an exception it throws is a
    /// failure of that snapshot (the first failure in input order is rethrown).
    /// </summary>
    async Task<IReadOnlyList<TResult>> RunBacktestBatchAsync<TResult>(
        IReadOnlyList<BacktestRunSnapshot> snapshots,
        int degreeOfParallelism,
        Func<BacktestEvaluationArtifact, TResult> project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        ArgumentNullException.ThrowIfNull(project);
        var results = new List<TResult>(snapshots.Count);
        foreach (BacktestRunSnapshot snapshot in snapshots)
        {
            results.Add(project(await RunBacktestAsync(snapshot, cancellationToken).ConfigureAwait(false)));
        }

        return results;
    }

    /// <summary>
    /// Screens unordered candidate pairs among the requested symbols with BH-FDR control.
    /// </summary>
    Task<PairScreenResponse> RunPairScreeningAsync(
        PairScreenRequest request,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not support pair-trading operations.");

    /// <summary>
    /// Runs single-pair statistical diagnostics, cointegration gating, lot sizing, and FSM evaluation.
    /// </summary>
    Task<PairSpreadAnalysisResponse> CalculatePairSpreadAnalysisAsync(
        PairSpreadAnalysisRequest request,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not support pair-trading operations.");

    /// <summary>
    /// Runs a strictly causal two-leg pair-trading backtest with cost sensitivity analysis.
    /// </summary>
    Task<PairBacktestResponse> RunPairBacktestAsync(
        PairBacktestRequest request,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not support pair-trading operations.");

    /// <summary>
    /// Evaluates pair risk metrics including market-beta neutrality, lot rounding, and unacquired risk disclosures.
    /// </summary>
    Task<PairRiskEvaluationResponse> EvaluatePairRisksAsync(
        PairRiskEvaluationRequest request,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not support pair-trading operations.");

    /// <summary>
    /// Runs Phase 2B multivariate statistical arbitrage diagnostics (Johansen, PCA eigenportfolios,
    /// factor residual regression) or post-hoc multi-pair portfolio netting diagnostics.
    /// </summary>
    Task<MultivariateStatArbResponse> RunMultivariateStatArbAsync(
        MultivariateStatArbRequest request,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not support multivariate stat-arb operations.");
}

/// <summary>Internal invocation-scoped budget capability for canonical D1-only screening.
/// It deliberately does not add a public gateway or wire contract.</summary>
internal interface ICanonicalDailyScreenerGateway
{
    Task<(ScreenerBarsResult Screened, ScreenerSideFramesResult? Frames)> RunCanonicalDailyScreenerAsync(
        IReadOnlyList<string> symbols, IScreeningCondition condition, ScreenerIndicatorTemplate? template,
        TimeFrame frame, IReadOnlyList<string> comparisonSymbols, ScreenerBarSelection? selection,
        bool sideFrames, IScreenerEvaluationContext? context, int maxBars, CancellationToken token);
}
