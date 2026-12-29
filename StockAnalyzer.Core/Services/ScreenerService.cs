using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Optimization;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace StockAnalyzer.Core.Services;

public class ScreenerService : IScreenerService, IScreenerServiceFactory
{
    private readonly IDataService _dataService;
    private readonly IStockAnalyzerSettings _settings;
    private readonly IEnumerable<IMarketDataProvider> _marketDataProviders;
    private readonly ILogger<ScreenerService> _logger;
    private readonly IRsRatingClosesProvider? _rsRatingClosesProvider;
    private readonly IMarketBreadthSeriesProvider? _marketBreadthProvider;
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly IResourceBudgetCoordinator? _resourceBudgetCoordinator;
    private readonly IReadOnlyFundamentalsSource? _fundamentalsSource;
    private readonly ISplitDividendSource? _splitDividendSource;
    private readonly TimeProvider? _timeProvider;
    private readonly IOptions<CrossTickerAlignmentSettings>? _crossTickerAlignment;
    private readonly int _crossTickerMaxGapBars;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private Action<string, Exception>? _onSymbolFault; // set only on the copy ReportingSymbolFaults returns

    public ScreenerService(
        IDataService dataService,
        IStockAnalyzerSettings settings,
        IEnumerable<IMarketDataProvider> marketDataProviders,
        ILogger<ScreenerService>? logger = null,
        IRsRatingClosesProvider? rsRatingClosesProvider = null,
        IMarketBreadthSeriesProvider? marketBreadthProvider = null,
        IPerformanceProfileService? performanceProfileService = null,
        IResourceBudgetCoordinator? resourceBudgetCoordinator = null,
        IReadOnlyFundamentalsSource? fundamentalsSource = null,
        ISplitDividendSource? splitDividendSource = null,
        TimeProvider? timeProvider = null,
        IOptions<CrossTickerAlignmentSettings>? crossTickerAlignment = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _crossTickerAlignment = crossTickerAlignment;
        _crossTickerMaxGapBars = CrossTickerAlignmentSettings.Resolve(crossTickerAlignment, logger);
        _dataService = dataService;
        _settings = settings;
        _marketDataProviders = marketDataProviders;
        _logger = logger ?? NullLogger<ScreenerService>.Instance;
        _rsRatingClosesProvider = rsRatingClosesProvider;
        _marketBreadthProvider = marketBreadthProvider;
        _performanceProfileService = performanceProfileService;
        _resourceBudgetCoordinator = resourceBudgetCoordinator;
        _fundamentalsSource = fundamentalsSource;
        _splitDividendSource = splitDividendSource;
        _timeProvider = timeProvider;
        _quarantineStore = quarantineStore;
    }

    public IScreenerService CreateScreener(IDataService dataService)
        => CopyOver(dataService ?? throw new ArgumentNullException(nameof(dataService)));

    public IScreenerService ReportingSymbolFaults(Action<string, Exception> onSymbolFault)
    {
        ArgumentNullException.ThrowIfNull(onSymbolFault);
        ScreenerService copy = CopyOver(_dataService);
        copy._onSymbolFault = onSymbolFault;
        return copy;
    }

    private ScreenerService CopyOver(IDataService dataService)
        => new ScreenerService(
            dataService,
            _settings,
            _marketDataProviders,
            _logger,
            _rsRatingClosesProvider,
            _marketBreadthProvider,
            _performanceProfileService,
            _resourceBudgetCoordinator,
            _fundamentalsSource,
            _splitDividendSource,
            _timeProvider,
            _crossTickerAlignment,
            _quarantineStore)
        {
            _onSymbolFault = _onSymbolFault,
        };

    internal IScreenerService CreateRebalanceScreener(
        IDataService dataService,
        IReadOnlyFundamentalsSource? fundamentalsSource,
        ISplitDividendSource? splitDividendSource,
        IMarketDataProvider? metadataProvider)
        => new ScreenerService(
            dataService ?? throw new ArgumentNullException(nameof(dataService)),
            _settings,
            metadataProvider is not null ? new[] { metadataProvider } : _marketDataProviders,
            _logger,
            _rsRatingClosesProvider,
            _marketBreadthProvider,
            _performanceProfileService,
            _resourceBudgetCoordinator,
            fundamentalsSource ?? _fundamentalsSource,
            splitDividendSource ?? _splitDividendSource,
            _timeProvider,
            _crossTickerAlignment,
            _quarantineStore);

    public async Task<ScreenerBarsResult> ScreenOnBarsAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        ScreenerBarSelection selection,
        IProgress<int> progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(selection);
        RequireSupportedTimeFrame(timeFrame);
        var bars = new ScreenerBarsDataService(_dataService, selection);
        IScreenerEvaluationContext? context = selection.AsOfDate is { } asOf
            ? ScreenerEvaluationContext.ForAsOfDate(asOf)
            : null;
        List<string> matched = await CreateScreener(bars)
            .ScreenAsync(symbols, condition, timeFrame, secondary: null, context, progress, ct)
            .ConfigureAwait(false);
        return bars.ToResult(matched, symbols);
    }

    /// <summary>A scan over the bars of a selection builds them from the daily history, so only the frames the data layer defines can be asked for (the single definition is <see cref="DataServiceTimeFrames"/>).</summary>
    private static void RequireSupportedTimeFrame(TimeFrame timeFrame)
    {
        if (!DataServiceTimeFrames.Supported.Contains(timeFrame))
        {
            throw new ArgumentOutOfRangeException(nameof(timeFrame), timeFrame, "Only the time frames of DataServiceTimeFrames.Supported can be scanned over the bars of a selection.");
        }
    }

    public Task<IReadOnlyList<CandleData>> LoadScreenerBarsAsync(
        string symbol,
        TimeFrame timeFrame,
        ScreenerBarSelection selection,
        int count,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        RequireSupportedTimeFrame(timeFrame);
        ct.ThrowIfCancellationRequested();
        return new ScreenerBarsDataService(_dataService, selection).LoadCandlesAsync(symbol, timeFrame, count);
    }

    /// <summary>
    /// The Offset contract is enforced here, once, for every caller (the Screener tab and the Tickers-tab template filter) and every scan form: a condition beyond the
    /// configured maximum is never evaluated and never sizes a history request; a condition tree is validated against the configured depth and size limits.
    /// </summary>
    private void EnforceConditionContract(IScreeningCondition condition)
    {
        int maxOffset = ScreenerHistoryRequirements.GetMaxConditionOffset(condition);
        int allowedOffset = _settings.ScreenerMaxConditionOffset;
        if (maxOffset > allowedOffset)
        {
            throw new ArgumentOutOfRangeException(nameof(condition), maxOffset,
                $"The condition uses an Offset of {maxOffset} bars, above the configured Screener:MaxConditionOffset of {allowedOffset}.");
        }

        if (condition is ScreenerConditionTreeCondition treeCondition)
        {
            ScreenerConditionTreeValidator.Validate(
                treeCondition.Root,
                allowedOffset,
                _settings.ScreenerMaxFilterTreeDepth,
                _settings.ScreenerMaxFilterTreeNodes);
        }
    }

    public Task<ScreenerSideFramesResult> ScreenWithSideFramesAsync(
        List<string> symbols,
        IScreeningCondition condition,
        ScreenerBarSelection selection,
        IProgress<int> progress,
        CancellationToken ct)
        => ScreenWithSideFramesAsync(symbols, condition, selection, evaluationContext: null, progress, ct);

    public async Task<ScreenerComparisonFrameResult> ScreenWithComparisonFramesAsync(
        List<string> symbols, IScreeningCondition condition, bool completeBarsOnly,
        IScreenerEvaluationContext? evaluationContext, IProgress<int> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(condition);
        ct.ThrowIfCancellationRequested();
        EnforceConditionContract(condition);
        var sides = ScreenerComparisonSymbols.ActiveSides(condition);
        var requirement = ScreenerComparisonSymbols.Inspect(sides);
        if (ScreenerScanRules.GuiComparisonViolation(requirement) is { } violation)
            throw new ArgumentException(violation.Reason.ToString(), nameof(condition));

        if (_quarantineStore is not null)
        {
            foreach (string comp in requirement.Symbols)
            {
                await _quarantineStore.ThrowIfQuarantinedAsync(comp, ct).ConfigureAwait(false);
            }
        }

        var frames = ScreenerSideFrames.Collect(condition);
        foreach (TimeFrame frame in frames) RequireSupportedTimeFrame(frame);
        if (frames.Count == 1 || evaluationContext?.AsOfDate is not null)
            throw new ArgumentException("A current, mixed-frame GUI condition is required.", nameof(condition));

        var selection = new ScreenerBarSelection(null, completeBarsOnly);
        var displaySides = sides.OfType<ScreenerIndicatorSideConfig>().Where(ScreenerSideFrames.ReadsBars).ToArray();
        var comparisons = await ScreenerComparisonFrames.LoadAsync(
            _dataService, selection, displaySides, requirement, _crossTickerMaxGapBars, ct).ConfigureAwait(false);
        var projections = new ConcurrentDictionary<string, IReadOnlyDictionary<ScreenerIndicatorSideConfig, decimal?>>(StringComparer.OrdinalIgnoreCase);

        async Task<bool> EvaluateAsync(string symbol, IScreenerBarSet bars, TickerMetadata metadata, IScreenerEvaluationContext? context)
        {
            var target = new ScreenerComparisonFrames.Target(comparisons);
            if (!await condition.IsMetOnBarsAsync(bars, metadata, target, symbol, context).ConfigureAwait(false)) return false;
            foreach (var side in displaySides)
                target.Read(side, bars, metadata, symbol, context);
            projections[symbol] = target.Values;
            return true;
        }

        var report = await ScanSideFramesAsync(symbols, condition, selection, evaluationContext, progress, ct, EvaluateAsync).ConfigureAwait(false);
        return new ScreenerComparisonFrameResult(report, projections);
    }

    public Task<ScreenerSideFramesResult> ScreenWithSideFramesAsync(
        List<string> symbols,
        IScreeningCondition condition,
        ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext,
        IProgress<int> progress,
        CancellationToken ct)
        => ScanSideFramesAsync(symbols, condition, selection, evaluationContext, progress, ct);

    private async Task<ScreenerSideFramesResult> ScanSideFramesAsync(
        List<string> symbols, IScreeningCondition condition, ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext, IProgress<int> progress, CancellationToken ct,
        Func<string, IScreenerBarSet, TickerMetadata, IScreenerEvaluationContext?, Task<bool>>? evaluate = null)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(selection);
        ct.ThrowIfCancellationRequested();

        if (evaluate is null) EnforceConditionContract(condition);

        var noMatch = new ScreenerSideFramesResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<ScreenerFrameReport>());
        if (condition is ScreenerConditionTreeCondition tree && !ScreenerConditionTreeEvaluator.HasActiveLeaf(tree.Root))
        {
            progress?.Report(100);
            return noMatch;
        }

        if (symbols.Count == 0)
        {
            progress?.Report(100);
            return noMatch;
        }

        // A frame the data layer does not define is refused before anything is read.
        IReadOnlyList<TimeFrame> frames = ScreenerSideFrames.Collect(condition);
        TimeFrame? unsupported = frames.Where(frame => !DataServiceTimeFrames.Supported.Contains(frame)).Cast<TimeFrame?>().FirstOrDefault();
        if (unsupported is { } refused)
        {
            throw new ArgumentOutOfRangeException(nameof(condition), refused, "Only the time frames of DataServiceTimeFrames.Supported can be read by a side.");
        }

        // Daily sides over the stored history: the plain scan, unchanged.
        if (frames.Count == 1 && selection.AsOfDate is null)
        {
            List<string> plain = await ScreenAsync(symbols, condition, TimeFrame.D1, secondary: null, evaluationContext, progress, ct).ConfigureAwait(false);
            return noMatch with { Matched = plain };
        }

        if (_quarantineStore is not null)
        {
            var requirement = ScreenerComparisonSymbols.Inspect(condition);
            foreach (string comp in requirement.Symbols)
            {
                await _quarantineStore.ThrowIfQuarantinedAsync(comp, ct).ConfigureAwait(false);
            }
        }

        IScreenerEvaluationContext? context = await ResolveEvaluationContextAsync(
            symbols,
            condition,
            TimeFrame.D1,
            sideFramesMode: true,
            evaluationContext,
            selection.AsOfDate,
            ct).ConfigureAwait(false);
        var bars = new ScreenerBarsDataService(_dataService, selection);
        bool dailyOnly = ScreenerHistoryRequirements.HasCanonicalDailyIndicator(condition);
        int requiredCandleCount = dailyOnly ? ScreenerHistoryRequirements.GetLegacyWindowCount(condition) : ScreenerHistoryRequirements.GetRequiredCandleCount(condition);

        List<string> matched = await ScanSymbolsAsync(symbols, progress, ct, async symbol =>
        {
            IScreenerBarSet barSet = await bars.LoadBarSetAsync(symbol, frames, requiredCandleCount, dailyOnly).ConfigureAwait(false);
            TickerMetadata metadata = await LoadMetadataAsync(symbol).ConfigureAwait(false);
            if (evaluate != null) return await evaluate(symbol, barSet, metadata, context).ConfigureAwait(false);
            return await (context == null
                ? condition.IsMetOnBarsAsync(barSet, metadata)
                : condition.IsMetOnBarsAsync(barSet, metadata, secondary: null, symbol, context)).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return bars.ToSideFramesResult(matched, symbols, frames);
    }

    public async Task<List<string>> ScreenAsync(
        ScreeningCriteria criteria,
        IProgress<int> progress,
        CancellationToken ct)
    {
        progress?.Report(0);

        // Try to find if we have a provider that can handle optimized screening
        var provider = _marketDataProviders.OfType<ParquetMarketDataProvider>().FirstOrDefault();
        if (provider != null)
        {
            var result = await provider.ScreenAsync(criteria);
            progress?.Report(100);
            return result.ToList();
        }

        // Fallback or multiple condition screening would go here
        // For now, if no parquet provider, we might need to fallback to something else
        // or just return empty if this specific "Fast" path is requested.

        return new List<string>();
    }

    public Task<List<string>> ScreenAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IProgress<int> progress,
        CancellationToken ct)
        => ScreenAsync(symbols, condition, timeFrame, null, progress, ct);

    public Task<List<string>> ScreenAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IScreenerSecondaryCandles? secondary,
        IProgress<int> progress,
        CancellationToken ct)
        => ScreenAsync(symbols, condition, timeFrame, secondary, evaluationContext: null, progress, ct);

    public async Task<List<string>> ScreenAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IScreenerSecondaryCandles? secondary,
        IScreenerEvaluationContext? evaluationContext,
        IProgress<int> progress,
        CancellationToken ct)
    {
        EnforceConditionContract(condition);

        if (condition is ScreenerConditionTreeCondition treeCondition && !ScreenerConditionTreeEvaluator.HasActiveLeaf(treeCondition.Root))
        {
            progress?.Report(100);
            return new List<string>();
        }

        if (symbols == null || !symbols.Any())
        {
            progress?.Report(100);
            return new List<string>();
        }

        if (_quarantineStore is not null)
        {
            var requirement = ScreenerComparisonSymbols.Inspect(condition);
            foreach (string comp in requirement.Symbols)
            {
                await _quarantineStore.ThrowIfQuarantinedAsync(comp, ct).ConfigureAwait(false);
            }
        }

        IScreenerEvaluationContext? context = await ResolveEvaluationContextAsync(
            symbols,
            condition,
            timeFrame,
            sideFramesMode: false,
            evaluationContext,
            asOfDate: evaluationContext?.AsOfDate,
            ct).ConfigureAwait(false);
        var dataService = _dataService;
        bool dailyOnly = ScreenerHistoryRequirements.HasCanonicalDailyIndicator(condition);
        int requiredCandleCount = dailyOnly ? ScreenerHistoryRequirements.GetLegacyWindowCount(condition) : ScreenerHistoryRequirements.GetRequiredCandleCount(condition);
        int effectiveParallelism = ResolveEffectiveParallelism();
        long estimatedScanBytes = (long)effectiveParallelism
            * Math.Max(1, requiredCandleCount)
            * System.Runtime.CompilerServices.Unsafe.SizeOf<CandleData>();
        using var budgetLease = _resourceBudgetCoordinator is not null && estimatedScanBytes > 0
            ? await _resourceBudgetCoordinator.AcquireAsync(estimatedScanBytes, ct).ConfigureAwait(false)
            : null;

        return await ScanSymbolsAsync(symbols, progress, ct, async symbol =>
        {
            var candles = await dataService.LoadCandlesAsync(symbol, timeFrame, requiredCandleCount);
            if (dailyOnly && timeFrame == TimeFrame.D1 && candles is not null)
            {
                IReadOnlyList<CandleData> full = requiredCandleCount == 0 ? candles
                    : dataService is ScreenerBarsDataService selected ? await selected.LoadCanonicalDailyHistoryAsync(symbol).ConfigureAwait(false)
                    : await dataService.LoadCandlesAsync(symbol, timeFrame, 0).ConfigureAwait(false);
                if (dataService is ScreenerBarsDataService bounded) bounded.VerifyDailyHistoryLimit(symbol, full.Count);
                candles = CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(candles, full, timeFrame);
                if (dataService is ScreenerBarsDataService proofSource) proofSource.VerifyDailyHistoryProof(symbol, candles);
            }
            TickerMetadata metadata = await LoadMetadataAsync(symbol);

            // Without comparison-symbol bars or cross-sectional context the original two-argument form runs.
            return candles != null && await ((secondary == null && context == null)
                ? condition.IsMetAsync(candles, metadata)
                : condition.IsMetAsync(candles, metadata, secondary, symbol, context));
        });
    }

    private async Task<IScreenerEvaluationContext?> ResolveEvaluationContextAsync(
        IReadOnlyList<string> symbols,
        IScreeningCondition condition,
        TimeFrame defaultTimeFrame,
        bool sideFramesMode,
        IScreenerEvaluationContext? provided,
        DateOnly? asOfDate,
        CancellationToken ct)
    {
        DateOnly? effectiveAsOfDate = asOfDate ?? provided?.AsOfDate;
        IScreenerEvaluationContext? context = provided;

        // A null context means "nothing was computed for this scan": only then is the RS Rating context built here. A caller that hands over a context therefore owns every
        // snapshot it did not leave out, so a caller that can score the relative columns but cannot compute RS Rating itself must pass no context at all (see
        // ScreenerTemplateEvaluator.ScoreCrossSectionalColumnsOnceAsync and ScreenerViewModel); otherwise RS Rating would read as missing.
        if (context == null)
        {
            if (effectiveAsOfDate is { } asOf)
            {
                context = ScreenerEvaluationContext.ForAsOfDate(asOf);
            }
            else if (ScreenerRsRatingInspector.UsesRsRating(condition))
            {
                try
                {
                    context = await ScreenerRsRatingInspector.ComputeContextAsync(_rsRatingClosesProvider, symbols, asOfDate: null, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "[ScreenerService] Failed to precompute RS Rating context; falling back to null.");
                    context = ScreenerEvaluationContext.Empty;
                }
            }
        }

        // Cross-sectional (relative) columns: scored once over the scanned symbols and chained onto whatever context exists (a provided or RS Rating one).
        // They are today's snapshot, so a scan with an as-of date never computes them (the as-of context answers null).
        if (effectiveAsOfDate is null)
        {
            // A metric the caller scored before the scan (to show the values) is not scored again.
            List<string> crossSectionalMetrics = ScreenerCrossSectionalInspector.ReferencedMetrics(condition)
                .Where(metric => !(context?.HasCrossSectionalMetric(metric) ?? false))
                .ToList();
            if (crossSectionalMetrics.Count > 0)
            {
                context = await ScoreCrossSectionalColumnsAsync(symbols, crossSectionalMetrics, context, ct).ConfigureAwait(false);
            }
        }

        if (_marketBreadthProvider != null)
        {
            var breadthKeys = ScreenerUniverseBreadthInspector.Inspect(condition, defaultTimeFrame, sideFramesMode, effectiveAsOfDate);
            if (breadthKeys.Count > 0)
            {
                context = await ScreenerUniverseBreadthInspector
                    .ComputeContextAsync(_marketBreadthProvider, breadthKeys, context, sideFramesMode ? null : defaultTimeFrame, ct)
                    .ConfigureAwait(false);
            }
        }

        // Point-in-time filed columns: evaluated both with and without an as-of date, skipping columns already present in context.
        List<FiledLookupKey> filedColumns = ScreenerFiledInspector.ReferencedColumns(condition, includeRelative: effectiveAsOfDate is null)
            .Where(col => !(context?.HasFiled(col.Member, col.FiscalOffset) ?? false))
            .ToList();
        if (filedColumns.Count > 0)
        {
            context = await EvaluateFiledColumnsAsync(symbols, filedColumns, effectiveAsOfDate, context, ct).ConfigureAwait(false);
        }

        if (effectiveAsOfDate is null)
        {
            context = await ScoreFiledCrossSectionalColumnsAsync(
                symbols, ScreenerCrossSectionalInspector.ReferencedFiledMetrics(condition), context, ct).ConfigureAwait(false);
        }

        return context;
    }

    public async Task<IScreenerSecondaryCandles> LoadComparisonCandlesAsync(
        IReadOnlyList<string> spellings,
        TimeFrame timeFrame,
        IScreeningCondition condition,
        CancellationToken ct)
        // The whole history (count 0), whatever the condition needs of the screened symbol: a comparison symbol that trades on more days needs more
        // bars to cover the same dates.
        => await ScreenerSecondaryCandles.LoadForSpellingsAsync(
            _dataService, spellings, timeFrame, 0, ct, _crossTickerMaxGapBars).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<IScreenerEvaluationContext?> ScoreCrossSectionalColumnsAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<string> metrics,
        IScreenerEvaluationContext? baseContext,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(metrics);

        // Today's snapshot: a context of an as-of date never gets scores (the as-of context answers null for them).
        if (metrics.Count == 0 || baseContext?.AsOfDate is not null)
        {
            return baseContext;
        }

        try
        {
            return await ScreenerCrossSectionalInspector
                .ComputeContextAsync(symbols, metrics, LoadMetadataAsync, baseContext, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[ScreenerService] Failed to precompute the cross-sectional columns; they read as missing.");
            return baseContext;
        }
    }

    /// <inheritdoc />
    public async Task<IScreenerEvaluationContext?> ScoreFiledCrossSectionalColumnsAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<FiledLookupKey> metrics,
        IScreenerEvaluationContext? baseContext,
        CancellationToken ct)
    {
        try
        {
            return await ScreenerCrossSectionalInspector
                .ComputeFiledContextAsync(symbols, metrics, async symbol => await LoadMetadataAsync(symbol).ConfigureAwait(false), baseContext, ct)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[ScreenerService] Failed to precompute the Filed relative columns; they read as missing.");
            return baseContext;
        }
    }

    /// <inheritdoc />
    public async Task<IScreenerEvaluationContext?> EvaluateFiledColumnsAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<FiledLookupKey> columns,
        DateOnly? asOfDate,
        IScreenerEvaluationContext? baseContext,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(columns);

        if (columns.Count == 0 || symbols.Count == 0)
        {
            return baseContext;
        }

        try
        {
            return await ScreenerFiledInspector
                .ComputeContextAsync(symbols, columns, _fundamentalsSource, _splitDividendSource, LoadMetadataAsync, asOfDate, baseContext, _timeProvider, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[ScreenerService] Failed to precompute point-in-time filed columns; they read as missing.");
            return baseContext;
        }
    }

    /// <summary>The stored metadata of <paramref name="symbol"/> from the first market-data provider; best effort: no provider or a failing read gives the empty metadata.</summary>
    private async Task<TickerMetadata> LoadMetadataAsync(string symbol)
    {
        TickerMetadata metadata = default;
        if (_marketDataProviders != null)
        {
            var provider = _marketDataProviders.FirstOrDefault();
            if (provider != null)
            {
                try
                {
                    metadata = await provider.GetMetadataAsync(symbol);
                }
                catch
                {
                    // Best-effort metadata retrieval
                }
            }
        }

        return metadata;
    }

    /// <summary>
    /// The one scan loop of every scan form: <paramref name="isMetAsync"/> (load the symbol's bars and metadata, evaluate the condition) runs for each symbol in parallel
    /// (<c>Screener:MaxParallelism</c>); a symbol whose evaluation throws is logged, reported to <see cref="ReportingSymbolFaults"/>'s callback and counted as not met; progress is reported as symbols finish; a cancellation resets the fault
    /// snapshot and is rethrown; otherwise the evaluation faults are logged and 100 % is reported. The matches are returned in the order of <paramref name="symbols"/>.
    /// </summary>
    private async Task<List<string>> ScanSymbolsAsync(List<string> symbols, IProgress<int> progress, CancellationToken ct, Func<string, Task<bool>> isMetAsync)
    {
        // Each hit keeps the position of its symbol in the input, so the result order does not depend on thread scheduling.
        var matchedSymbols = new ConcurrentBag<(int Index, string Symbol)>();
        int processedCount = 0;

        int effectiveParallelism = ResolveEffectiveParallelism();

        var parallelOptions = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = effectiveParallelism
        };

        try
        {
            await Parallel.ForEachAsync(symbols.Select((symbol, index) => (Symbol: symbol, Index: index)), parallelOptions, async (item, cancellationToken) =>
            {
                var (symbol, index) = (item.Symbol, item.Index);
                // Inner cancellation check is good practice
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (_quarantineStore is not null)
                    {
                        await _quarantineStore.ThrowIfQuarantinedAsync(symbol, cancellationToken).ConfigureAwait(false);
                    }

                    if (await isMetAsync(symbol))
                    {
                        matchedSymbols.Add((index, symbol));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not CanonicalDailyHistoryLimitException && ex is not CanonicalDailyHistoryProofException && ex is not QuarantineManifestCorruptException && ex is not OhlcQuarantinedSymbolException)
                {
                    // Log and continue is a key requirement
                    _logger.LogError(ex, "[ScreenerService] Error processing symbol '{Symbol}'", symbol);
                    _onSymbolFault?.Invoke(symbol, ex);
                }
                finally
                {
                    // Thread-safe progress update
                    int currentCount = Interlocked.Increment(ref processedCount);
                    progress?.Report((int)((double)currentCount / symbols.Count * 100));
                }
            });
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("[ScreenerService] Screening operation was canceled by the user.");
            ScreenerValueExtractor.Default.Faults.TakeSnapshotAndReset();
            throw; // Re-throw to signal cancellation to the caller
        }

        // Ensure 100% is reported upon successful completion,
        // as the last report from the parallel loop might be delayed.
        if (!ct.IsCancellationRequested)
        {
            var faults = ScreenerValueExtractor.Default.Faults.TakeSnapshotAndReset();
            foreach (var fault in faults)
            {
                if (fault.Count > 0)
                {
                    _logger.LogWarning("[ScreenerService] {Count} evaluation fault(s) at {Site}; first: {FirstError}", fault.Count, fault.Site, fault.FirstError);
                }
            }

            progress?.Report(100);
        }

        return matchedSymbols.OrderBy(hit => hit.Index).Select(hit => hit.Symbol).ToList();
    }

    private int ResolveEffectiveParallelism()
    {
        if (_performanceProfileService is not null)
        {
            var resolved = _performanceProfileService.ResolveEffectiveResources();
            if (resolved.EffectiveParallelism.Source != EffectiveResourceSource.LegacyFallback)
            {
                return Math.Max(1, resolved.EffectiveParallelism.Value);
            }
        }

        return HardwareConcurrencyPolicy.ResolveEffectiveParallelism(
            _settings.ScreenerMaxParallelism,
            _settings.AutoScaleScreenerParallelism,
            min: 1,
            max: _settings.AutoScaleScreenerParallelism
                ? HardwareConcurrencyPolicy.DefaultScreenerAutoMaxParallelism
                : int.MaxValue);
    }
}
