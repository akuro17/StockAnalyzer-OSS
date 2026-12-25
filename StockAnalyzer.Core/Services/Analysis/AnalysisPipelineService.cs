using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Analysis;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Utilities;

namespace StockAnalyzer.Core.Services.Analysis;

/// <summary>
/// Runtime telemetry and aggregated non-blocking advisory warnings produced by an indicator pipeline run.
/// </summary>
public sealed record IndicatorPipelineDiagnostics(
    IReadOnlyList<string> Warnings,
    long EstimatedWorkloadOps,
    long ElapsedMilliseconds);

/// <summary>
/// Full result of a diagnostic indicator pipeline run bundling calculated series and aggregated warnings.
/// </summary>
public sealed record IndicatorPipelineRunResult(
    Dictionary<string, IIndicatorResult> Results,
    IndicatorPipelineDiagnostics Diagnostics);

/// <summary>
/// Default implementation of the Analysis Pipeline Service with DAG dependency resolution
/// for Indicator-on-Indicator chaining and dynamic adaptive modulation.
/// </summary>
public class AnalysisPipelineService : IAnalysisPipelineService, ICancellableIndicatorCalculation, ITimeFrameAwareIndicatorCalculation, ICrossTickerTimeFrameCalculation
{
    private readonly IReverseWatchAnalysisService _reverseWatchService;
    private readonly IPythonService? _pythonService;
    private readonly IIndicatorFactory _indicatorFactory;
    private readonly ISourceIndicatorService? _sourceIndicatorService;
    private readonly IDynamicPeriodDriverService? _dynamicPeriodDriverService;
    private readonly IMarketBreadthSeriesProvider? _marketBreadthProvider;
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly IResourceBudgetCoordinator? _resourceBudgetCoordinator;
    private readonly ILogger<AnalysisPipelineService> _logger;
    private readonly int _crossTickerMaxGapBars;

    public AnalysisPipelineService(
        IPythonService? pythonService = null,
        IIndicatorFactory? indicatorFactory = null,
        ISourceIndicatorService? sourceIndicatorService = null,
        ILogger<AnalysisPipelineService>? logger = null,
        IDynamicPeriodDriverService? dynamicPeriodDriverService = null,
        IMarketBreadthSeriesProvider? marketBreadthProvider = null,
        IPerformanceProfileService? performanceProfileService = null,
        IResourceBudgetCoordinator? resourceBudgetCoordinator = null,
        IOptions<CrossTickerAlignmentSettings>? crossTickerAlignment = null)
    {
        _crossTickerMaxGapBars = CrossTickerAlignmentSettings.Resolve(crossTickerAlignment, logger);
        _reverseWatchService = new ReverseWatchAnalysisService();
        _pythonService = pythonService;
        _indicatorFactory = indicatorFactory ?? IndicatorFactory.Default;
        _sourceIndicatorService = sourceIndicatorService;
        _dynamicPeriodDriverService = dynamicPeriodDriverService;
        _marketBreadthProvider = marketBreadthProvider;
        _performanceProfileService = performanceProfileService;
        _resourceBudgetCoordinator = resourceBudgetCoordinator;
        _logger = logger ?? NullLogger<AnalysisPipelineService>.Instance;
    }

    /// <summary>
    /// Flexible constructor for DI if needed later.
    /// </summary>
    public AnalysisPipelineService(
        IPythonService pythonService,
        IReverseWatchAnalysisService reverseWatchService,
        IIndicatorFactory? indicatorFactory = null,
        ISourceIndicatorService? sourceIndicatorService = null,
        ILogger<AnalysisPipelineService>? logger = null,
        IDynamicPeriodDriverService? dynamicPeriodDriverService = null,
        IMarketBreadthSeriesProvider? marketBreadthProvider = null,
        IPerformanceProfileService? performanceProfileService = null,
        IResourceBudgetCoordinator? resourceBudgetCoordinator = null,
        IOptions<CrossTickerAlignmentSettings>? crossTickerAlignment = null)
    {
        _crossTickerMaxGapBars = CrossTickerAlignmentSettings.Resolve(crossTickerAlignment, logger);
        _pythonService = pythonService;
        _reverseWatchService = reverseWatchService;
        _indicatorFactory = indicatorFactory ?? IndicatorFactory.Default;
        _sourceIndicatorService = sourceIndicatorService;
        _dynamicPeriodDriverService = dynamicPeriodDriverService;
        _marketBreadthProvider = marketBreadthProvider;
        _performanceProfileService = performanceProfileService;
        _resourceBudgetCoordinator = resourceBudgetCoordinator;
        _logger = logger ?? NullLogger<AnalysisPipelineService>.Instance;
    }

    /// <summary>
    /// Topologically sorts indicator settings according to their SourceIndicatorId and DynamicPeriodIndicatorId dependencies.
    /// Safely handles circular dependencies without infinite loops or dropping items.
    /// </summary>
    public static List<CoreIndicatorSettings> SortSettingsByDependency(
        IEnumerable<CoreIndicatorSettings> settings,
        ILogger? logger = null)
    {
        var settingsList = settings.ToList();
        if (settingsList.Count <= 1) return settingsList;

        var settingsMap = new Dictionary<string, CoreIndicatorSettings>();
        foreach (var s in settingsList)
        {
            if (!string.IsNullOrEmpty(s.Id))
            {
                settingsMap[s.Id] = s;
            }
        }

        var adj = new Dictionary<string, List<string>>();
        var inDegree = new Dictionary<string, int>();

        foreach (var s in settingsList)
        {
            adj[s.Id] = new List<string>();
            inDegree[s.Id] = 0;
        }

        foreach (var s in settingsList)
        {
            var deps = new HashSet<string>();
            if (!string.IsNullOrEmpty(s.SourceIndicatorId) && settingsMap.ContainsKey(s.SourceIndicatorId) && s.SourceIndicatorId != s.Id)
            {
                deps.Add(s.SourceIndicatorId);
            }
            if (!string.IsNullOrEmpty(s.DynamicPeriodIndicatorId) && settingsMap.ContainsKey(s.DynamicPeriodIndicatorId) && s.DynamicPeriodIndicatorId != s.Id)
            {
                deps.Add(s.DynamicPeriodIndicatorId);
            }

            foreach (var depId in deps)
            {
                adj[depId].Add(s.Id);
                inDegree[s.Id]++;
            }
        }

        var queue = new Queue<string>();
        foreach (var kvp in inDegree)
        {
            if (kvp.Value == 0)
            {
                queue.Enqueue(kvp.Key);
            }
        }

        var sorted = new List<CoreIndicatorSettings>();
        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            if (settingsMap.TryGetValue(currentId, out var setting))
            {
                sorted.Add(setting);
            }

            foreach (var neighbor in adj[currentId])
            {
                inDegree[neighbor]--;
                if (inDegree[neighbor] == 0)
                {
                    queue.Enqueue(neighbor);
                }
            }
        }

        // Circular dependency fallback: Append any unprocessed settings
        if (sorted.Count < settingsList.Count)
        {
            logger?.LogWarning("[AnalysisPipelineService] Circular dependency detected in indicator settings. Appending remaining indicators.");
            foreach (var s in settingsList)
            {
                if (!sorted.Contains(s))
                {
                    sorted.Add(s);
                }
            }
        }

        return sorted;
    }

    internal List<CoreIndicatorSettings> ResolveAllSettings(IEnumerable<CoreIndicatorSettings> settings)
    {
        var list = settings?.ToList() ?? new List<CoreIndicatorSettings>();
        if ((_sourceIndicatorService == null && _dynamicPeriodDriverService == null) || list.Count == 0)
        {
            return list;
        }

        var expanded = new List<CoreIndicatorSettings>(list);
        var visitedIds = new HashSet<string>(list.Where(s => !string.IsNullOrEmpty(s.Id)).Select(s => s.Id!));
        var queue = new Queue<CoreIndicatorSettings>(list);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            CheckAndEnqueue(current.SourceIndicatorId, isSource: true);
            CheckAndEnqueue(current.DynamicPeriodIndicatorId, isSource: false);
        }

        void CheckAndEnqueue(string? refId, bool isSource)
        {
            if (!string.IsNullOrEmpty(refId) && visitedIds.Add(refId))
            {
                CoreIndicatorSettings? setting = null;
                if (isSource)
                {
                    setting = _sourceIndicatorService?.GetSourceIndicator(refId)
                        ?? _dynamicPeriodDriverService?.GetDynamicPeriodDriver(refId);
                }
                else
                {
                    setting = _dynamicPeriodDriverService?.GetDynamicPeriodDriver(refId)
                        ?? _sourceIndicatorService?.GetSourceIndicator(refId);
                }

                if (setting != null)
                {
                    expanded.Add(setting);
                    queue.Enqueue(setting);
                }
            }
        }

        return expanded;
    }

    /// <summary>
    /// Resolves the input series and (optional) dynamic periods for a chained indicator (one whose
    /// SourceIndicatorId and/or DynamicPeriodIndicatorId is set), falling back to the raw Price series
    /// / static Period when a referenced indicator cannot be resolved or produced no data. Any fallback
    /// is surfaced via the returned ChainWarnings so the caller can populate setting.ErrorMessage.
    /// </summary>
    private (IReadOnlyList<decimal?> InputSeries, IReadOnlyList<decimal?>? DynamicPeriods, List<string>? ChainWarnings, string? SourceSeries) ResolveChainedInputs(
        CoreIndicatorSettings setting,
        Dictionary<string, IIndicatorResult> result,
        Dictionary<string, CoreIndicatorSettings> settingsById,
        IReadOnlyList<CoreCandleData> candles)
    {
        List<string>? chainWarnings = null;

        string? actualSeries = null;
        IReadOnlyList<decimal?> inputSeries;
        if (!string.IsNullOrEmpty(setting.SourceIndicatorId))
        {
            if (result.TryGetValue(setting.SourceIndicatorId, out var sourceResult) && sourceResult.IsSuccessful)
            {
                string? targetSeriesName = !string.IsNullOrEmpty(setting.SourceOutputSeriesName)
                    ? setting.SourceOutputSeriesName
                    : (settingsById.TryGetValue(setting.SourceIndicatorId, out var srcSetting)
                        ? srcSetting.OutputSeriesName
                        : null);

                IReadOnlyList<decimal?> series = !string.IsNullOrEmpty(targetSeriesName)
                    ? sourceResult.GetSeries(targetSeriesName)
                    : sourceResult.MainValues;

                if (series.Count == 0 && !string.IsNullOrEmpty(targetSeriesName) && targetSeriesName != IndicatorResult.MainSeriesName)
                {
                    series = sourceResult.MainValues;
                    targetSeriesName = IndicatorResult.MainSeriesName;
                }

                if (series.Count > 0)
                {
                    inputSeries = series;
                    actualSeries = string.IsNullOrEmpty(targetSeriesName) ? IndicatorResult.MainSeriesName : targetSeriesName;
                }
                else
                {
                    inputSeries = PriceDataHelper.ExtractPriceSeries(candles, setting.PriceSource);
                    (chainWarnings ??= new List<string>()).Add("Base Indicator reference produced no data; using Price Source instead.");
                }
            }
            else
            {
                inputSeries = PriceDataHelper.ExtractPriceSeries(candles, setting.PriceSource);
                (chainWarnings ??= new List<string>()).Add("Base Indicator reference not found (it may have been deleted); using Price Source instead.");
            }
        }
        else
        {
            inputSeries = PriceDataHelper.ExtractPriceSeries(candles, setting.PriceSource);
        }

        IReadOnlyList<decimal?>? dynamicPeriods = null;
        if (!string.IsNullOrEmpty(setting.DynamicPeriodIndicatorId))
        {
            if (result.TryGetValue(setting.DynamicPeriodIndicatorId, out var dynResult) && dynResult.IsSuccessful)
            {
                string? dynSeriesName = !string.IsNullOrEmpty(setting.DynamicPeriodOutputSeriesName)
                    ? setting.DynamicPeriodOutputSeriesName
                    : (settingsById.TryGetValue(setting.DynamicPeriodIndicatorId, out var dynSetting)
                        ? dynSetting.OutputSeriesName
                        : null);

                IReadOnlyList<decimal?> driverVals = !string.IsNullOrEmpty(dynSeriesName)
                    ? dynResult.GetSeries(dynSeriesName)
                    : dynResult.MainValues;

                if (driverVals.Count == 0 && !string.IsNullOrEmpty(dynSeriesName) && dynSeriesName != IndicatorResult.MainSeriesName)
                {
                    driverVals = dynResult.MainValues;
                }

                IndicatorType? driverType = settingsById.TryGetValue(setting.DynamicPeriodIndicatorId, out var driverSetting)
                    ? driverSetting.TypeEnum
                    : null;

                // When Autocorrelation is used as a period-native driver and no specific series was chosen (or Main was chosen),
                // automatically resolve to the "Period" / "DominantPeriod" series (bar count) instead of the main oscillator correlation (-1..+1).
                if (driverType == IndicatorType.Autocorrelation && (string.IsNullOrEmpty(dynSeriesName) || dynSeriesName == IndicatorResult.MainSeriesName))
                {
                    var periodSeries = dynResult.GetSeries("Period");
                    if (periodSeries.Count == 0)
                    {
                        periodSeries = dynResult.GetSeries("DominantPeriod");
                    }
                    if (periodSeries.Count > 0)
                    {
                        driverVals = periodSeries;
                    }
                }

                if (driverVals.Count > 0)
                {

                    // Causality guard: Ichimoku ChikouSpan contains future price data (Close of t+Displacement placed at t).
                    // Using it directly as a dynamic period driver introduces lookahead bias and leaves the most recent Displacement bars uncalculated (null).
                    // Fallback safely to current bar Close price. (The series name is the indicator's own constant: the former literal "Chikou" never matched "ChikouSpan".)
                    if (driverType is { } causalityCheckedDriver && StockAnalyzer.Core.Services.Backtest.Engine.BacktestIndicatorEligibility.IsNonCausalSeries(causalityCheckedDriver, dynSeriesName))
                    {
                        driverVals = PriceDataHelper.ExtractPriceSeries(candles, PriceType.Close);
                    }

                    IReadOnlyList<decimal?> rawDriver = AdaptiveSmoothingHelper.SmoothDriverSeries(driverVals);

                    // Period-native drivers (Hilbert Transform, FFT Cycle) already output bar counts and are used as-is.
                    // Other drivers (e.g. a price-scale SMA/EMA) must be normalized into a period range first, otherwise
                    // their raw values saturate at the clamp bound and the "dynamic" period becomes effectively constant.
                    dynamicPeriods = AdaptiveSmoothingHelper.IsPeriodNativeDriverType(driverType)
                        ? rawDriver
                        : AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(rawDriver);
                }
                else
                {
                    (chainWarnings ??= new List<string>()).Add("Adaptive Period reference produced no data; using static Period instead.");
                }
            }
            else
            {
                (chainWarnings ??= new List<string>()).Add("Adaptive Period reference not found (it may have been deleted); using static Period instead.");
            }
        }

        return (inputSeries, dynamicPeriods, chainWarnings, actualSeries);
    }

    public Dictionary<string, IIndicatorResult> CalculateIndicators(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null)

    {
        var result = new Dictionary<string, IIndicatorResult>();
        if (candles == null || settings == null || candles.Count == 0) return result;

        var allSettings = ResolveAllSettings(settings);
        var orderedSettings = SortSettingsByDependency(allSettings, _logger);
        var settingsById = new Dictionary<string, CoreIndicatorSettings>();
        foreach (var s in orderedSettings)
        {
            settingsById[s.Id] = s;
        }

        TimeFrame resolvedTimeFrame = InferTimeFrame(candles);
        Dictionary<UniverseBreadthKey, MarketBreadthResult?>? breadthCache = null;
        // Per call, created only when an indicator actually needs a plan / higher-frame bars (an all-Same call allocates neither).
        HashSet<string>? chainParticipants = null;
        IndicatorTimeframeFrameCache? frameCache = null;

        HashSet<string>? refusedDaily = null;
        Dictionary<string, string>? refusedFull = null;
        foreach (var setting in orderedSettings)
        {
            if (!setting.TypeEnum.HasValue) continue;
            string? inheritedReason = null;
            if (ScreenerHistoryRequirements.NeedsVerifiedHistory(setting.TypeEnum) || (refusedFull is not null
                && (refusedFull.TryGetValue(setting.SourceIndicatorId ?? string.Empty, out inheritedReason)
                    || refusedFull.TryGetValue(setting.DynamicPeriodIndicatorId ?? string.Empty, out inheritedReason))))
            {
                setting.ErrorMessage = inheritedReason ?? FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(setting.TypeEnum);
                (refusedFull ??= new(StringComparer.Ordinal))[setting.Id] = setting.ErrorMessage;
                result[setting.Id] = IndicatorResult.Failure(setting.ErrorMessage);
                continue;
            }
            if (IndicatorTimeframePolicy.RequiresCanonicalDaily(setting.TypeEnum.Value)
                || (refusedDaily is not null && (refusedDaily.Contains(setting.SourceIndicatorId ?? string.Empty) || refusedDaily.Contains(setting.DynamicPeriodIndicatorId ?? string.Empty))))
            {
                (refusedDaily ??= new(StringComparer.Ordinal)).Add(setting.Id);
                setting.ErrorMessage = IndicatorTimeframePolicy.CanonicalDailyRequired;
                result[setting.Id] = IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);
                continue;
            }

            ICoreIndicator? indicator = null;
            try
            {
                indicator = CreateIndicatorForSetting(setting);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[AnalysisPipelineService] IndicatorFactory.Create Failed for {IndicatorType}", setting.TypeEnum);
                result[setting.Id] = IndicatorResult.Failure($"Init Error: {ex.Message}");
                continue;
            }

            if (indicator != null)
            {
                try
                {
                    if (indicator is CoreIndicatorBase baseInd)
                    {
                        SyncPriceSource(setting, baseInd);
                    }

                    if (indicator is ICrossTickerIndicator crossInd && !string.IsNullOrWhiteSpace(crossInd.ComparisonSymbol))
                    {
                        var secCandles = ResolveSecondaryCandles(secondaryCandlesBySymbol, crossInd.ComparisonSymbol);
                        crossInd.SetSecondaryCandles(secCandles);
                    }

                    if (indicator is IUniverseBreadthIndicator breadthInd)
                    {
                        breadthCache ??= new Dictionary<UniverseBreadthKey, MarketBreadthResult?>();
                        Task.Run(async () => await InjectUniverseBreadthAsync(breadthInd, resolvedTimeFrame, endDate: null, breadthCache, CancellationToken.None).ConfigureAwait(false))
                            .GetAwaiter().GetResult();
                    }



                    IIndicatorResult indicatorResult;


                    bool hasChaining = IndicatorTimeframePolicy.HasOwnChainInput(setting);
                    List<string>? chainWarnings = null;

                    if (hasChaining)
                    {
                        indicatorResult = CalculateChainedIndicator(
                            indicator,
                            setting,
                            result,
                            settingsById,
                            candles,
                            out chainWarnings,
                            CancellationToken.None);
                    }
                    else
                    {
                        IExecutionContext context = new CoreExecutionContext(_pythonService);
                        var timeframePlan = PlanTimeframe(setting, resolvedTimeFrame, allSettings, ref chainParticipants);
                        if (timeframePlan.IsRefused)
                        {
                            indicatorResult = IndicatorResult.Failure(timeframePlan.RefusalMessage(resolvedTimeFrame));
                        }
                        else if (timeframePlan.Mode == IndicatorTimeframeMode.Aligned)
                        {
                            frameCache ??= new IndicatorTimeframeFrameCache(candles);
                            indicatorResult = Task.Run(() => CalculateAlignedAsync(
                                indicator,
                                context,
                                frameCache,
                                candles[^1].Timestamp,
                                candles.Count,
                                timeframePlan.EffectiveFrame,
                                setting.DisplayName,
                                rawSecondaryCandlesBySymbol: null,
                                CancellationToken.None)).GetAwaiter().GetResult();
                        }
                        else if (indicator is ICrossTickerIndicator { ComparisonSymbol: var comparisonSymbol } && !string.IsNullOrWhiteSpace(comparisonSymbol))
                        {
                            indicatorResult = CalculateOnCommonDates(indicator, candles, secondaryCandlesBySymbol, comparisonSymbol, resolvedTimeFrame);
                        }
                        else
                        {
                            if (indicator is IProfileAwareIndicator profileAware && _performanceProfileService is not null)
                            {
                                indicatorResult = CalculateProfileAware(profileAware, candles, setting.DisplayName, CancellationToken.None);
                            }
                            else
                            {
                                indicatorResult = Task.Run(async () =>
                                {
                                    return await indicator.CalculateAsync(candles, context).ConfigureAwait(false);
                                }).GetAwaiter().GetResult();
                            }
                        }
                    }

                    result[setting.Id] = indicatorResult;

                    if (!indicatorResult.IsSuccessful)
                    {
                        _logger.LogWarning("[AnalysisPipelineService] Indicator {DisplayName} failed: {ErrorMessage}", setting.DisplayName, indicatorResult.ErrorMessage);
                        setting.ErrorMessage = indicatorResult.ErrorMessage;
                    }
                    else if (chainWarnings != null)
                    {
                        string warningText = string.Join(" ", chainWarnings);
                        _logger.LogWarning("[AnalysisPipelineService] Indicator {DisplayName} using fallback input: {Warning}", setting.DisplayName, warningText);
                        setting.ErrorMessage = warningText;
                    }
                    else
                    {
                        setting.ErrorMessage = null;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[AnalysisPipelineService] Indicator {DisplayName} CRASHED", setting.DisplayName);
                    setting.ErrorMessage = $"Crash: {ex.Message}";
                    result[setting.Id] = IndicatorResult.Failure($"Crash: {ex.Message}");
                }
            }
        }

        return result;
    }

    public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null)
        => CalculateIndicatorsAsync(candles, settings, secondaryCandlesBySymbol, CancellationToken.None);

    /// <inheritdoc />
    public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        CancellationToken cancellationToken)
        => CalculateIndicatorsCoreAsync(candles, settings, secondaryCandlesBySymbol, rawSecondaryCandlesBySymbol: null, candles != null && candles.Count > 1 ? InferTimeFrame(candles) : TimeFrame.D1, endDate: null, collectedWarnings: null, cancellationToken, explicitFrame: false);

    /// <inheritdoc />
    public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        TimeFrame timeFrame,
        CancellationToken cancellationToken = default)
        => CalculateIndicatorsCoreAsync(candles, settings, secondaryCandlesBySymbol, rawSecondaryCandlesBySymbol: null, timeFrame, endDate: null, collectedWarnings: null, cancellationToken);

    /// <inheritdoc />
    public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        TimeFrame timeFrame,
        DateOnly? endDate,
        CancellationToken cancellationToken = default)
        => CalculateIndicatorsCoreAsync(candles, settings, secondaryCandlesBySymbol, rawSecondaryCandlesBySymbol: null, timeFrame, endDate, collectedWarnings: null, cancellationToken);

    /// <inheritdoc />
    public Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        TimeFrame timeFrame,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
        => CalculateIndicatorsCoreAsync(candles, settings, secondaryCandlesBySymbol, rawSecondaryCandlesBySymbol, timeFrame, endDate, collectedWarnings: null, cancellationToken);

    /// <summary>
    /// Executes the async indicator pipeline and captures aggregated profile soft warnings,
    /// estimated workload ops, and runtime slow-execution notices (&gt;= 500 ms).
    /// </summary>
    public Task<IndicatorPipelineRunResult> CalculateIndicatorsWithDiagnosticsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol = null,
        TimeFrame? timeFrame = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
        => CalculateIndicatorsWithDiagnosticsCoreAsync(
            candles,
            settings,
            secondaryCandlesBySymbol,
            rawSecondaryCandlesBySymbol: null,
            timeFrame,
            endDate,
            cancellationToken);

    /// <summary>
    /// Executes the async indicator pipeline with optional un-forward-filled raw daily comparison candles
    /// for higher-timeframe cross-ticker indicators and captures aggregated diagnostics.
    /// </summary>
    public Task<IndicatorPipelineRunResult> CalculateIndicatorsWithDiagnosticsAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        TimeFrame? timeFrame = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
        => CalculateIndicatorsWithDiagnosticsCoreAsync(
            candles,
            settings,
            secondaryCandlesBySymbol,
            rawSecondaryCandlesBySymbol,
            timeFrame,
            endDate,
            cancellationToken);

    // The desktop's display projection is opt-in; analytical and published tool callers keep their old path.
    internal Task<IndicatorPipelineRunResult> CalculateChartIndicatorsWithDiagnosticsAsync(
        IReadOnlyList<CoreCandleData> candles, IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        TimeFrame? timeFrame, DateOnly? endDate, CancellationToken cancellationToken)
        => CalculateIndicatorsWithDiagnosticsCoreAsync(candles, settings, secondaryCandlesBySymbol,
            rawSecondaryCandlesBySymbol, timeFrame, endDate, cancellationToken, captureExtremes: true);

    private async Task<IndicatorPipelineRunResult> CalculateIndicatorsWithDiagnosticsCoreAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        TimeFrame? timeFrame,
        DateOnly? endDate,
        CancellationToken cancellationToken, bool captureExtremes = false)
    {
        TimeFrame effectiveFrame = timeFrame
            ?? (candles != null && candles.Count > 1 ? InferTimeFrame(candles) : TimeFrame.D1);
        long estimatedOps = candles is not null
            ? IndicatorWorkloadEstimator.EstimateTotalWorkloadOps(candles.Count, settings)
            : 0L;
        var collectedWarnings = new List<string>();
        long startTs = Stopwatch.GetTimestamp();

        var results = await CalculateIndicatorsCoreAsync(
            candles!,
            settings,
            secondaryCandlesBySymbol,
            rawSecondaryCandlesBySymbol,
            effectiveFrame,
            endDate,
            collectedWarnings,
            cancellationToken, captureExtremes, explicitFrame: timeFrame.HasValue).ConfigureAwait(false);

        long totalElapsedMs = (long)Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;
        var uniqueWarnings = collectedWarnings.Distinct(StringComparer.Ordinal).ToList();
        return new IndicatorPipelineRunResult(
            results,
            new IndicatorPipelineDiagnostics(uniqueWarnings, estimatedOps, totalElapsedMs));
    }

    private async Task<Dictionary<string, IIndicatorResult>> CalculateIndicatorsCoreAsync(
        IReadOnlyList<CoreCandleData> candles,
        IEnumerable<CoreIndicatorSettings> settings,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        TimeFrame timeFrame,
        DateOnly? endDate,
        List<string>? collectedWarnings,
        CancellationToken cancellationToken, bool captureExtremes = false, bool explicitFrame = true)
    {
        // A cancelled call throws also when there is nothing to calculate; the same check guards every indicator below.
        cancellationToken.ThrowIfCancellationRequested();

        var result = new Dictionary<string, IIndicatorResult>();
        if (candles == null || settings == null || candles.Count == 0) return result;
        var fullInput = explicitFrame ? candles as FullHistoryIndicatorInput<CoreCandleData> : null;
        candles = FullHistoryIndicatorInput<CoreCandleData>.Original(candles);
        var dailyInput = explicitFrame ? candles as CanonicalDailyIndicatorInput<CoreCandleData> : null;
        candles = CanonicalDailyIndicatorInput<CoreCandleData>.Original(candles);

        var allSettings = ResolveAllSettings(settings);
        var orderedSettings = SortSettingsByDependency(allSettings, _logger);
        var settingsById = new Dictionary<string, CoreIndicatorSettings>();
        foreach (var s in orderedSettings)
        {
            settingsById[s.Id] = s;
        }

        Dictionary<UniverseBreadthKey, MarketBreadthResult?>? breadthCache = null;
        // Per call, created only when an indicator actually needs a plan / higher-frame bars (an all-Same call allocates neither).
        HashSet<string>? chainParticipants = null;
        IndicatorTimeframeFrameCache? frameCache = null;
        Dictionary<string, string?>? sourceSelections = captureExtremes ? new(StringComparer.Ordinal) : null;
        HashSet<string>? refusedDaily = null;
        Dictionary<string, string>? refusedFull = null;

        foreach (var setting in orderedSettings)
        {
            // Before an indicator is started, and outside both try blocks below: a cancellation must leave the call, not become a failed result of this indicator.
            // An indicator that is already running is not interrupted.
            cancellationToken.ThrowIfCancellationRequested();

            if (!setting.TypeEnum.HasValue) continue;
            bool dailyOnly = IndicatorTimeframePolicy.RequiresCanonicalDaily(setting.TypeEnum.Value);
            string? inheritedReason = null;
            bool fullHistory = ScreenerHistoryRequirements.NeedsVerifiedHistory(setting.TypeEnum);
            if ((fullHistory && (fullInput is null || !fullInput.Matches(timeFrame, endDate)
                || IndicatorTimeframePolicy.HasOwnChainInput(setting))) || (refusedFull is not null
                && (refusedFull.TryGetValue(setting.SourceIndicatorId ?? string.Empty, out inheritedReason)
                    || refusedFull.TryGetValue(setting.DynamicPeriodIndicatorId ?? string.Empty, out inheritedReason))))
            {
                setting.ErrorMessage = inheritedReason ?? FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(setting.TypeEnum);
                (refusedFull ??= new(StringComparer.Ordinal))[setting.Id] = setting.ErrorMessage;
                result[setting.Id] = IndicatorResult.Failure(setting.ErrorMessage);
                continue;
            }
            if ((dailyOnly && (!IndicatorTimeframePolicy.CanCalculateCanonicalDaily(setting.TypeEnum.Value, dailyInput is not null, timeFrame, setting.Timeframe)
                || IndicatorTimeframePolicy.HasOwnChainInput(setting))) || (refusedDaily is not null
                && (refusedDaily.Contains(setting.SourceIndicatorId ?? string.Empty) || refusedDaily.Contains(setting.DynamicPeriodIndicatorId ?? string.Empty))))
            {
                (refusedDaily ??= new(StringComparer.Ordinal)).Add(setting.Id);
                setting.ErrorMessage = IndicatorTimeframePolicy.CanonicalDailyRequired;
                result[setting.Id] = IndicatorResult.Failure(IndicatorTimeframePolicy.CanonicalDailyRequired);
                continue;
            }

            ICoreIndicator? indicator = null;
            try
            {
                indicator = CreateIndicatorForSetting(setting);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[AnalysisPipelineService] IndicatorFactory.Create Failed for {IndicatorType}", setting.TypeEnum);
                result[setting.Id] = IndicatorResult.Failure($"Init Error: {ex.Message}");
                continue;
            }

            if (indicator != null)
            {
                try
                {
                    if (indicator is CoreIndicatorBase baseInd)
                    {
                        SyncPriceSource(setting, baseInd);
                    }

                    if (indicator is ICrossTickerIndicator crossInd && !string.IsNullOrWhiteSpace(crossInd.ComparisonSymbol))
                    {
                        var secCandles = ResolveSecondaryCandles(secondaryCandlesBySymbol, crossInd.ComparisonSymbol);
                        crossInd.SetSecondaryCandles(secCandles);
                    }

                    if (indicator is IUniverseBreadthIndicator breadthInd)
                    {
                        breadthCache ??= new Dictionary<UniverseBreadthKey, MarketBreadthResult?>();
                        await InjectUniverseBreadthAsync(breadthInd, timeFrame, endDate, breadthCache, cancellationToken).ConfigureAwait(false);
                    }



                    IIndicatorResult indicatorResult;


                    bool hasChaining = IndicatorTimeframePolicy.HasOwnChainInput(setting);
                    List<string>? chainWarnings = null;
                    ExtremeWinnerCapture? capture = null;
                    if (captureExtremes && indicator is ICaptureExtremeWinners collector)
                        collector.Capture = capture = new ExtremeWinnerCapture();
                    List<string>? indicatorWarnings = collectedWarnings is not null ? new List<string>() : null;
                    long indicatorStartTs = Stopwatch.GetTimestamp();

                    if (dailyOnly)
                    {
                        indicatorResult = await indicator.CalculateAsync(dailyInput!, new CoreExecutionContext(_pythonService, cancellationToken)).ConfigureAwait(false);
                    }
                    else if (fullHistory)
                    {
                        var plan = PlanTimeframe(setting, timeFrame, allSettings, ref chainParticipants);
                        var context = new CoreExecutionContext(_pythonService, cancellationToken);
                        if (plan.IsRefused)
                            indicatorResult = IndicatorResult.Failure(plan.RefusalMessage(timeFrame));
                        else if (plan.Mode == IndicatorTimeframeMode.Aligned)
                        {
                            var fullFrameCache = new IndicatorTimeframeFrameCache(fullInput!.History);
                            indicatorResult = fullInput.SliceResult(await CalculateAlignedAsync(indicator, context,
                                fullFrameCache, fullInput.History[^1].Timestamp, fullInput.History.Count,
                                plan.EffectiveFrame, setting.DisplayName, rawSecondaryCandlesBySymbol, cancellationToken).ConfigureAwait(false), setting.TypeEnum.Value);
                        }
                        else if (setting.TypeEnum == IndicatorType.ResidualChannel)
                            indicatorResult = await indicator.CalculateAsync(fullInput!, context).ConfigureAwait(false);
                        else
                            indicatorResult = fullInput!.SliceResult(await indicator.CalculateAsync(fullInput.History, context).ConfigureAwait(false), setting.TypeEnum.Value);
                    }
                    else if (hasChaining)
                    {
                        var chainedOutcome = await CalculateChainedIndicatorAsync(
                            indicator,
                            setting,
                            result,
                            settingsById,
                            candles,
                            cancellationToken,
                            indicatorWarnings).ConfigureAwait(false);
                        if (sourceSelections != null) sourceSelections[setting.Id] = chainedOutcome.SourceSeries;
                        indicatorResult = chainedOutcome.Result;
                        chainWarnings = chainedOutcome.ChainWarnings;
                    }
                    else
                    {
                        IExecutionContext context = new CoreExecutionContext(_pythonService, cancellationToken);
                        var timeframePlan = PlanTimeframe(setting, timeFrame, allSettings, ref chainParticipants);
                        if (timeframePlan.IsRefused)
                        {
                            indicatorResult = IndicatorResult.Failure(timeframePlan.RefusalMessage(timeFrame));
                        }
                        else if (timeframePlan.Mode == IndicatorTimeframeMode.Aligned)
                        {
                            frameCache ??= new IndicatorTimeframeFrameCache(candles);
                            indicatorResult = await CalculateAlignedAsync(
                                indicator,
                                context,
                                frameCache,
                                candles[^1].Timestamp,
                                candles.Count,
                                timeframePlan.EffectiveFrame,
                                setting.DisplayName,
                                rawSecondaryCandlesBySymbol,
                                cancellationToken,
                                indicatorWarnings).ConfigureAwait(false);
                        }
                        else if (indicator is ICrossTickerIndicator { ComparisonSymbol: var comparisonSymbol } && !string.IsNullOrWhiteSpace(comparisonSymbol))
                        {
                            indicatorResult = CalculateOnCommonDates(indicator, candles, secondaryCandlesBySymbol, comparisonSymbol, timeFrame);
                        }
                        else
                        {
                            if (indicator is IProfileAwareIndicator profileAware && _performanceProfileService is not null)
                            {
                                indicatorResult = await CalculateProfileAwareAsync(
                                    profileAware,
                                    candles,
                                    setting.DisplayName,
                                    cancellationToken,
                                    indicatorWarnings).ConfigureAwait(false);
                            }
                            else
                            {
                                indicatorResult = await indicator.CalculateAsync(candles, context).ConfigureAwait(false);
                            }
                        }
                    }

                    // Aligned results are attached on their own frame, before daily alignment.
                    if (capture != null && indicatorResult is IndicatorResult)
                        capture.Bind(indicatorResult, candles, ExtremeSourceIsPriceLevel(setting, settingsById, sourceSelections!));

                    if (collectedWarnings is not null)
                    {
                        if (indicatorWarnings is { Count: > 0 })
                        {
                            collectedWarnings.AddRange(indicatorWarnings);
                        }

                        double indicatorElapsedMs = Stopwatch.GetElapsedTime(indicatorStartTs).TotalMilliseconds;
                        if (indicatorElapsedMs >= IndicatorWorkloadEstimator.SlowIndicatorWarningElapsedMs
                            && (indicatorWarnings is null || !indicatorWarnings.Any(w => w.Contains("execution time", StringComparison.OrdinalIgnoreCase))))
                        {
                            collectedWarnings.Add(
                                $"{setting.DisplayName} execution time ({indicatorElapsedMs:F0} ms) exceeded {IndicatorWorkloadEstimator.SlowIndicatorWarningElapsedMs} ms.");
                        }
                    }

                    result[setting.Id] = indicatorResult;
                    if (dailyOnly && !indicatorResult.IsSuccessful)
                        (refusedDaily ??= new(StringComparer.Ordinal)).Add(setting.Id);
                    if (fullHistory && !indicatorResult.IsSuccessful)
                        (refusedFull ??= new(StringComparer.Ordinal))[setting.Id] = FullHistoryIndicatorInput<CoreCandleData>.RequiredFor(setting.TypeEnum);

                    if (!indicatorResult.IsSuccessful)
                    {
                        _logger.LogWarning("[AnalysisPipelineService] Indicator {DisplayName} failed: {ErrorMessage}", setting.DisplayName, indicatorResult.ErrorMessage);
                        setting.ErrorMessage = indicatorResult.ErrorMessage;
                    }
                    else if (chainWarnings != null)
                    {
                        string warningText = string.Join(" ", chainWarnings);
                        _logger.LogWarning("[AnalysisPipelineService] Indicator {DisplayName} using fallback input: {Warning}", setting.DisplayName, warningText);
                        setting.ErrorMessage = warningText;
                    }
                    else
                    {
                        setting.ErrorMessage = null;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[AnalysisPipelineService] Indicator {DisplayName} CRASHED", setting.DisplayName);
                    setting.ErrorMessage = $"Crash: {ex.Message}";
                    result[setting.Id] = IndicatorResult.Failure($"Crash: {ex.Message}");
                }
            }
        }

        return result;
    }

    /// <summary>An indicator that names a comparison symbol is calculated on the dates both symbols have (<see cref="CrossTickerCommonDateCalculator"/>).</summary>
    private IIndicatorResult CalculateOnCommonDates(
        ICoreIndicator indicator,
        IReadOnlyList<CoreCandleData> candles,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol,
        string comparisonSymbol,
        TimeFrame timeFrame)
        => CrossTickerCommonDateCalculator.Calculate(
            indicator, candles, ResolveSecondaryCandles(secondaryCandlesBySymbol, comparisonSymbol), timeFrame, _crossTickerMaxGapBars);

    /// <summary>
    /// The settings-level time-frame decision of one non-chained indicator. Cheap for the common case: Same as Chart without a self-owned frame returns
    /// <see cref="IndicatorTimeframeMode.None"/> without looking at the chain. Chain participants are worked out once per call over the complete (resolved) list.
    /// </summary>
    private static IndicatorTimeframePlan PlanTimeframe(CoreIndicatorSettings setting, TimeFrame chartFrame, List<CoreIndicatorSettings> allSettings, ref HashSet<string>? chainParticipants)
    {
        if (!IndicatorTimeframePlan.NeedsPlan(setting))
        {
            return new IndicatorTimeframePlan(IndicatorTimeframeMode.None, chartFrame);
        }

        chainParticipants ??= IndicatorTimeframePlan.CollectChainParticipants(allSettings);
        return IndicatorTimeframePlan.Classify(setting, chartFrame, chainParticipants);
    }

    public ReverseWatchCurveData? CalculateReverseWatch(
        IReadOnlyList<CoreCandleData> candles,
        int period,
        string symbol,
        bool isMaBased = true,
        bool isLogScaleVolume = false,
        int dataCount = 0)
    {
        if (candles == null) return null;

        var candleList = new List<CandleData>(candles.Count);
        for (int i = 0; i < candles.Count; i++)
        {
            var c = candles[i];
            candleList.Add(new CandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));
        }

        if (candleList.Count == 0) return null;

        try
        {
            return _reverseWatchService.Calculate(candleList, period, symbol, isMaBased, isLogScaleVolume, dataCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[AnalysisPipelineService] ReverseWatch Calc Error");
            return null;
        }
    }

    public decimal CalculateAtr(IReadOnlyList<CoreCandleData> candles, int period)
    {
        if (candles == null) return 0m;

        var candleList = candles.Select(c => new CandleData(
             c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume));

        return AtrCalculator.Calculate(candleList, period);
    }

    internal static IReadOnlyList<CoreCandleData?>? ResolveSecondaryCandles(IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData?>>? secondaryCandlesBySymbol, string symbol)
        => TryResolveBySymbol(secondaryCandlesBySymbol, symbol, out var secCandles) ? secCandles : null;

    internal static bool TryResolveBySymbol<T>(
        IReadOnlyDictionary<string, T>? map,
        string symbol,
        out T value)
    {
        if (map == null || string.IsNullOrWhiteSpace(symbol))
        {
            value = default!;
            return false;
        }

        var key = symbol.Trim();
        if (map.TryGetValue(key, out value!))
        {
            return true;
        }

        var normKey = SymbolHelper.NormalizeSymbol(key);
        foreach (var kvp in map)
        {
            if (string.Equals(SymbolHelper.NormalizeSymbol(kvp.Key), normKey, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = default!;
        return false;
    }

    private static void SyncPriceSource(CoreIndicatorSettings setting, CoreIndicatorBase baseInd)
    {
        if (setting.ParameterObject != null)
        {
            var paramPriceProp = setting.ParameterObject.GetType().GetProperty("PriceSource");
            if (paramPriceProp != null && paramPriceProp.PropertyType == typeof(PriceType))
            {
                setting.PriceSource = (PriceType)paramPriceProp.GetValue(setting.ParameterObject)!;
            }
        }
        baseInd.PriceSource = setting.PriceSource;
    }

    private async Task InjectUniverseBreadthAsync(
        IUniverseBreadthIndicator breadthIndicator,
        TimeFrame timeFrame,
        DateOnly? endDate,
        Dictionary<UniverseBreadthKey, MarketBreadthResult?> callCache,
        CancellationToken cancellationToken)
    {
        if (_marketBreadthProvider == null
            || string.IsNullOrWhiteSpace(breadthIndicator.UniverseGroupId)
            || !Guid.TryParse(breadthIndicator.UniverseGroupId.Trim(), out Guid groupId)
            || groupId == Guid.Empty)
        {
            breadthIndicator.SetUniverseBreadth(null, timeFrame);
            return;
        }

        MarketBreadthParameters baseParams = breadthIndicator.BreadthParameters;
        MarketBreadthParameters breadthParams = endDate.HasValue
            ? new MarketBreadthParameters
            {
                AdRatioBars = baseParams.AdRatioBars,
                McClellanFast = baseParams.McClellanFast,
                McClellanSlow = baseParams.McClellanSlow,
                MaBars = baseParams.MaBars,
                HighLowBars = baseParams.HighLowBars,
                OutputTailCount = baseParams.OutputTailCount,
                IncludeSeries = baseParams.IncludeSeries,
                TimeFrame = timeFrame,
                EndDate = endDate
            }
            : baseParams;
        UniverseBreadthKey key = UniverseBreadthKey.From(groupId, timeFrame, breadthParams, endDate);
        if (!callCache.TryGetValue(key, out MarketBreadthResult? breadthResult))
        {
            breadthResult = await _marketBreadthProvider.GetAsync(groupId, timeFrame, breadthParams, cancellationToken).ConfigureAwait(false);
            callCache[key] = breadthResult;
        }

        breadthIndicator.SetUniverseBreadth(breadthResult, timeFrame);
    }

    /// <summary>
    /// Infers D1, W1, or MN1 from consecutive bar date spacing when the pipeline is invoked
    /// through an interface overload that does not pass an explicit <see cref="TimeFrame"/>.
    /// </summary>
    internal static TimeFrame InferTimeFrame(IReadOnlyList<CoreCandleData>? candles)
    {
        if (candles == null || candles.Count < 2)
        {
            return TimeFrame.D1;
        }

        const int MaxSamples = 24;
        int start = Math.Max(1, candles.Count - MaxSamples);
        var gaps = new List<int>(candles.Count - start);
        for (int i = start; i < candles.Count; i++)
        {
            int days = (candles[i].Timestamp.Date - candles[i - 1].Timestamp.Date).Days;
            if (days > 0)
            {
                gaps.Add(days);
            }
        }

        if (gaps.Count == 0)
        {
            return TimeFrame.D1;
        }

        gaps.Sort();
        int medianDays = gaps[gaps.Count / 2];
        if (medianDays >= 25)
        {
            return TimeFrame.MN1;
        }

        return medianDays >= 5 ? TimeFrame.W1 : TimeFrame.D1;
    }

    private ICoreIndicator? CreateIndicatorForSetting(CoreIndicatorSettings setting)
    {
        try
        {
            return _indicatorFactory.Create(setting.TypeEnum!.Value, setting.ParameterObject);
        }
        catch (ArgumentOutOfRangeException) when (_performanceProfileService is not null &&
                                                 setting.ParameterObject is not null)
        {
            var instance = _indicatorFactory.Create(setting.TypeEnum!.Value, parameters: null);
            if (instance is IProfileAwareIndicator profileAware)
            {
                profileAware.ConfigureUnchecked(setting.ParameterObject);
                return profileAware;
            }

            throw;
        }
    }

    // Only intrinsic registered settings, never the panel chosen in a workspace.
    private static readonly Lazy<Dictionary<IndicatorType, bool>> IntrinsicOverlay = new(() =>
        DefaultCoreIndicatorSettings.GetDefault().Where(s => s.TypeEnum.HasValue)
            .GroupBy(s => s.TypeEnum!.Value).Where(g => g.All(s => s.IsOverlay == g.First().IsOverlay))
            .ToDictionary(g => g.Key, g => g.First().IsOverlay));

    private bool ExtremeSourceIsPriceLevel(CoreIndicatorSettings setting, Dictionary<string, CoreIndicatorSettings> settings,
        Dictionary<string, string?> selections)
    {
        if (string.IsNullOrEmpty(setting.SourceIndicatorId)) return true;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var path = new Stack<(IndicatorType Type, string Series, bool Overlay)>();
        // Follow the actual (including Main fallback) series selected in this calculation.
        while (!string.IsNullOrEmpty(setting.SourceIndicatorId))
        {
            if (!visited.Add(setting.Id) || !selections.TryGetValue(setting.Id, out var series) || series == null
                || !settings.TryGetValue(setting.SourceIndicatorId, out var source) || source.TypeEnum is not { } type
                || !IntrinsicOverlay.Value.TryGetValue(type, out bool overlay)) return false;
            path.Push((type, series, overlay));
            setting = source;
        }
        var kind = ComparisonIndicatorTransformKind.PriceLevel;
        while (path.TryPop(out var s))
        {
            kind = IndicatorOutputUnitCatalog.ClassifyForComparison(s.Type, s.Series, s.Overlay, kind, _indicatorFactory);
            if (kind == ComparisonIndicatorTransformKind.Unknown) return false;
        }
        return kind == ComparisonIndicatorTransformKind.PriceLevel;
    }

    private readonly record struct ChainedIndicatorOutcome(IIndicatorResult Result, List<string>? ChainWarnings, string? SourceSeries);

    private IIndicatorResult CalculateChainedIndicator(
        ICoreIndicator indicator,
        CoreIndicatorSettings setting,
        Dictionary<string, IIndicatorResult> priorResults,
        Dictionary<string, CoreIndicatorSettings> settingsById,
        IReadOnlyList<CoreCandleData> candles,
        out List<string>? chainWarnings,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings = null)
    {
        var chained = ResolveChainedInputs(setting, priorResults, settingsById, candles);
        chainWarnings = chained.ChainWarnings;

        IIndicatorResult indicatorResult;
        if (indicator is IProfileAwareIndicator profileAware && _performanceProfileService is not null)
        {
            using var budgetLease = AcquireIndicatorBudgetLease(profileAware, chained.InputSeries.Count, cancellationToken);
            indicatorResult = ExecuteChainedProfileAware(profileAware, chained.InputSeries, chained.DynamicPeriods, setting.DisplayName, cancellationToken, diagnosticWarnings);
        }
        else
        {
            indicatorResult = indicator.CalculateSeries(chained.InputSeries, chained.DynamicPeriods);
        }

        return ApplyChainedDynamicPeriods(chained.DynamicPeriods, indicatorResult);
    }

    private async Task<ChainedIndicatorOutcome> CalculateChainedIndicatorAsync(
        ICoreIndicator indicator,
        CoreIndicatorSettings setting,
        Dictionary<string, IIndicatorResult> priorResults,
        Dictionary<string, CoreIndicatorSettings> settingsById,
        IReadOnlyList<CoreCandleData> candles,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings = null)
    {
        var chained = ResolveChainedInputs(setting, priorResults, settingsById, candles);

        IIndicatorResult indicatorResult;
        if (indicator is IProfileAwareIndicator profileAware && _performanceProfileService is not null)
        {
            using var budgetLease = await AcquireIndicatorBudgetLeaseAsync(profileAware, chained.InputSeries.Count, cancellationToken).ConfigureAwait(false);
            indicatorResult = await Task.Run(
                () => ExecuteChainedProfileAware(profileAware, chained.InputSeries, chained.DynamicPeriods, setting.DisplayName, cancellationToken, diagnosticWarnings),
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            indicatorResult = indicator.CalculateSeries(chained.InputSeries, chained.DynamicPeriods);
        }

        return new ChainedIndicatorOutcome(ApplyChainedDynamicPeriods(chained.DynamicPeriods, indicatorResult), chained.ChainWarnings, chained.SourceSeries);
    }

    private IIndicatorResult ExecuteChainedProfileAware(
        IProfileAwareIndicator profileAware,
        IReadOnlyList<decimal?> inputSeries,
        IReadOnlyList<decimal?>? dynamicPeriods,
        string displayName,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings)
    {
        var resolved = _performanceProfileService!.ResolveEffectiveResources();
        var profileWarnings = new List<string>();
        var indicatorResult = profileAware.CalculateSeriesWithProfile(
            inputSeries,
            resolved,
            dynamicPeriods,
            profileWarnings,
            cancellationToken);
        RecordProfileWarnings(diagnosticWarnings, profileWarnings, displayName);
        return indicatorResult;
    }

    private static IIndicatorResult ApplyChainedDynamicPeriods(IReadOnlyList<decimal?>? dynamicPeriods, IIndicatorResult indicatorResult)
    {
        if (dynamicPeriods != null && indicatorResult is IndicatorResult concreteResult)
        {
            concreteResult.SetEffectiveDynamicPeriods(dynamicPeriods);
        }

        return indicatorResult;
    }

    private void RecordProfileWarnings(ICollection<string>? diagnosticWarnings, List<string> profileWarnings, string displayName)
    {
        if (profileWarnings.Count == 0)
        {
            return;
        }

        if (diagnosticWarnings is not null)
        {
            foreach (var w in profileWarnings) diagnosticWarnings.Add(w);
        }

        _logger.LogWarning(
            "[AnalysisPipelineService] Indicator {DisplayName} advisory warning(s): {Warnings}",
            displayName,
            string.Join(" ", profileWarnings));
    }

    private async Task<IIndicatorResult> CalculateAlignedAsync(
        ICoreIndicator indicator,
        IExecutionContext context,
        IndicatorTimeframeFrameCache frameCache,
        DateTime primaryEndDate,
        int sourceCandleCount,
        TimeFrame effectiveFrame,
        string displayName,
        IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? rawSecondaryCandlesBySymbol,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings = null)
    {
        IReadOnlyList<CoreCandleData>? secondaryHigherFrameCandles = null;
        if (indicator is ICrossTickerIndicator crossInd && !string.IsNullOrWhiteSpace(crossInd.ComparisonSymbol))
        {
            if (!TryResolveBySymbol(rawSecondaryCandlesBySymbol, crossInd.ComparisonSymbol, out var rawSecondary)
                || rawSecondary is null)
            {
                return IndicatorResult.Failure(IndicatorTimeframeMessages.MissingRawSecondaryCandles);
            }

            secondaryHigherFrameCandles = rawSecondary.Count == 0
                ? Array.Empty<CoreCandleData>()
                : frameCache.GetSecondary(crossInd.ComparisonSymbol, effectiveFrame, rawSecondary, primaryEndDate)
                  ?? Array.Empty<CoreCandleData>();
        }

        List<string>? profileWarnings = null;
        var profileResources = indicator is IProfileAwareIndicator && _performanceProfileService is not null
            ? _performanceProfileService.ResolveEffectiveResources()
            : null;
        if (profileResources is not null)
        {
            profileWarnings = new List<string>();
        }

        using IDisposable? budgetLease = indicator is IProfileAwareIndicator profileAware
            ? await AcquireIndicatorBudgetLeaseAsync(profileAware, sourceCandleCount, cancellationToken).ConfigureAwait(false)
            : null;

        IIndicatorResult calculated = await IndicatorTimeframeCalculator.CalculateAsync(
            indicator,
            context,
            frameCache,
            effectiveFrame,
            secondaryHigherFrameCandles,
            profileResources,
            profileWarnings,
            cancellationToken,
            _crossTickerMaxGapBars).ConfigureAwait(false);

        if (profileWarnings is { Count: > 0 })
        {
            RecordProfileWarnings(diagnosticWarnings, profileWarnings, displayName);
        }

        return calculated;
    }

    private async Task<IIndicatorResult> CalculateProfileAwareAsync(
        IProfileAwareIndicator profileAware,
        IReadOnlyList<CoreCandleData> candles,
        string displayName,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings = null)
    {
        using var budgetLease = await AcquireIndicatorBudgetLeaseAsync(profileAware, candles.Count, cancellationToken).ConfigureAwait(false);
        return await Task.Run(
            () => ExecuteProfileAware(profileAware, candles, displayName, cancellationToken, diagnosticWarnings),
            cancellationToken).ConfigureAwait(false);
    }

    private IIndicatorResult CalculateProfileAware(
        IProfileAwareIndicator profileAware,
        IReadOnlyList<CoreCandleData> candles,
        string displayName,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings = null)
    {
        using var budgetLease = AcquireIndicatorBudgetLease(profileAware, candles.Count, cancellationToken);
        return ExecuteProfileAware(profileAware, candles, displayName, cancellationToken, diagnosticWarnings);
    }

    private IIndicatorResult ExecuteProfileAware(
        IProfileAwareIndicator profileAware,
        IReadOnlyList<CoreCandleData> candles,
        string displayName,
        CancellationToken cancellationToken,
        ICollection<string>? diagnosticWarnings)
    {
        var resolved = _performanceProfileService!.ResolveEffectiveResources();
        var warnings = new List<string>();
        var result = profileAware.CalculateWithProfile(candles, resolved, warnings, cancellationToken);
        RecordProfileWarnings(diagnosticWarnings, warnings, displayName);
        return result;
    }

    private ValueTask<IDisposable?> AcquireIndicatorBudgetLeaseAsync(
        IProfileAwareIndicator profileAware,
        int elementCount,
        CancellationToken cancellationToken)
    {
        if (_resourceBudgetCoordinator is null || elementCount <= 0)
        {
            return ValueTask.FromResult<IDisposable?>(null);
        }

        long estimatedBytes = EstimateProfileAwareBytes(profileAware, elementCount);
        if (estimatedBytes <= 0)
        {
            return ValueTask.FromResult<IDisposable?>(null);
        }

        var leaseTask = _resourceBudgetCoordinator.AcquireAsync(estimatedBytes, cancellationToken);
        if (leaseTask.IsCompletedSuccessfully)
        {
            return ValueTask.FromResult<IDisposable?>(leaseTask.Result);
        }

        return AwaitLeaseAsync(leaseTask);

        static async ValueTask<IDisposable?> AwaitLeaseAsync(ValueTask<IDisposable> pending)
            => await pending.ConfigureAwait(false);
    }

    private IDisposable? AcquireIndicatorBudgetLease(
        IProfileAwareIndicator profileAware,
        int elementCount,
        CancellationToken cancellationToken)
        => AcquireIndicatorBudgetLeaseAsync(profileAware, elementCount, cancellationToken).AsTask().GetAwaiter().GetResult();

    private static long EstimateProfileAwareBytes(IProfileAwareIndicator profileAware, int elementCount)
        => elementCount <= 0 ? 0L : (long)elementCount * Math.Max(1, profileAware.ResourceMetadata.BytesPerElement);
}

