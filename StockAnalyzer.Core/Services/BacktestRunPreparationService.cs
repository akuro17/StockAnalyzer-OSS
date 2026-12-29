using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Evaluation;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Core.Services;

public sealed record BacktestRunSnapshot(
    string Symbol,
    TimeFrame Frame,
    DateTime EvaluationStartUtc,
    DateTime EvaluationEndUtc,
    BacktestConfiguration Configuration,
    ImmutableArray<BacktestConditionEntry> Conditions,
    BacktestRiskManagementSettings? RiskManagement,
    ImmutableArray<StrategyIndicatorRequest> SelectedIndicators,
    BacktestReportDefaults ReportDefaults,
    int BootstrapSeed,
    int BootstrapIterations,
    BacktestConditionTree? ConditionTree = null,
    bool ComputeAdjustedSortinoBootstrap = true,
    bool CaptureArithmeticFailures = false);

public sealed record PreparedBacktestRun(
    BacktestInput Input,
    BacktestConfiguration Configuration,
    IBacktestStrategy Strategy,
    BacktestReportOptions ReportOptions,
    int EvaluationStartIndex,
    BacktestStrategySpecification StrategySpecification);

public interface IBacktestRunPreparationService
{
    Task<PreparedBacktestRun> PrepareAsync(BacktestRunSnapshot snapshot, CancellationToken cancellationToken);

    /// <summary>
    /// <see cref="PrepareAsync(BacktestRunSnapshot, CancellationToken)"/> reading the bar series through <paramref name="sharedBars"/>, so the
    /// runs of one batch load each series once. The result equals the one of the other overload; a service that cannot share ignores the cache.
    /// </summary>
    Task<PreparedBacktestRun> PrepareAsync(BacktestRunSnapshot snapshot, BacktestBarCache sharedBars, CancellationToken cancellationToken)
        => PrepareAsync(snapshot, cancellationToken);
}

public sealed class StrictEvidenceAdapterUnavailableException : NotSupportedException
{
    public StrictEvidenceAdapterUnavailableException()
        : base("The current OHLC market-data source does not provide a conforming StrictEvidence adapter.")
    {
    }
}

public sealed class YFinanceApproximateSourceUnavailableException : NotSupportedException
{
    public YFinanceApproximateSourceUnavailableException()
        : base("YFinanceApproximate requires only D1 data from the configured Data/Daily source.")
    {
    }
}

/// <summary>A comparison symbol named by a two-symbol indicator has no stored daily bar at all, so the indicator could never have a value.</summary>
public sealed class ComparisonDataUnavailableException : InvalidOperationException
{
    public ComparisonDataUnavailableException(IReadOnlyList<string> symbols)
        : base($"No stored daily bars for comparison symbol(s): {string.Join(", ", symbols)}.")
    {
        Symbols = symbols;
    }

    /// <summary>The symbols without stored daily bars, in the spelling the strategy uses.</summary>
    public IReadOnlyList<string> Symbols { get; }
}

/// <summary>Loads and validates every bar series using one owned button-time snapshot.</summary>
public sealed class BacktestRunPreparationService : IBacktestRunPreparationService
{
    private readonly IDataService _dataService;
    private readonly MarketDataSettings _marketDataSettings;
    private readonly int _comparisonMaxGapBars;
    private readonly IOhlcQuarantineStore? _quarantineStore;

    public BacktestRunPreparationService(
        IDataService dataService,
        IOptions<MarketDataSettings>? marketDataSettings = null,
        IOptions<CrossTickerAlignmentSettings>? crossTickerSettings = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _dataService = dataService ?? throw new ArgumentNullException(nameof(dataService));
        _marketDataSettings = marketDataSettings?.Value ?? new MarketDataSettings();
        _comparisonMaxGapBars = CrossTickerAlignmentSettings.Resolve(crossTickerSettings);
        _quarantineStore = quarantineStore;
    }

    public Task<PreparedBacktestRun> PrepareAsync(BacktestRunSnapshot snapshot, CancellationToken cancellationToken)
        => PrepareCoreAsync(snapshot, LoadStoredBarsAsync, cancellationToken);

    public Task<PreparedBacktestRun> PrepareAsync(BacktestRunSnapshot snapshot, BacktestBarCache sharedBars, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sharedBars);
        return PrepareCoreAsync(snapshot, (symbol, frame) => sharedBars.GetOrLoadAsync(symbol, frame, () => LoadStoredBarsAsync(symbol, frame)), cancellationToken, sharedBars);
    }

    private Task<IReadOnlyList<CandleData>> LoadStoredBarsAsync(string symbol, TimeFrame frame)
        => _dataService.LoadCandlesAsync(symbol, frame, count: 0);

    private async Task<PreparedBacktestRun> PrepareCoreAsync(
        BacktestRunSnapshot snapshot,
        Func<string, TimeFrame, Task<IReadOnlyList<CandleData>>> loadBars,
        CancellationToken cancellationToken,
        BacktestBarCache? sharedBars = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Configuration.ExecutionModel == ExecutionModel.StrictEvidence)
        {
            throw new StrictEvidenceAdapterUnavailableException();
        }
        if (snapshot.Configuration.ExecutionModel == ExecutionModel.YFinanceApproximate)
        {
            EnsureYFinanceDailySource(snapshot.Frame);
        }
        if (snapshot.EvaluationStartUtc > snapshot.EvaluationEndUtc)
        {
            throw new ArgumentException("EvaluationStartUtc must be less than or equal to EvaluationEndUtc.", nameof(snapshot));
        }

        cancellationToken.ThrowIfCancellationRequested();
        IBacktestStrategy strategy;
        BacktestStrategySpecification strategySpecification;
        IReadOnlyList<StrategyIndicatorRequest> activeRequests;
        if (snapshot.ConditionTree is { HasAnyLeaf: true } conditionTree)
        {
            strategy = ConditionBasedBacktestStrategy.FromTree(conditionTree, snapshot.RiskManagement);
            strategySpecification = BacktestStrategySpecification.ConditionTree(conditionTree, snapshot.RiskManagement);
            activeRequests = strategy.GetRequiredIndicators();
        }
        else if (snapshot.Conditions.Length > 0)
        {
            strategy = new ConditionBasedBacktestStrategy(snapshot.Conditions, snapshot.RiskManagement);
            strategySpecification = BacktestStrategySpecification.ConditionBased(snapshot.Conditions, snapshot.RiskManagement);
            activeRequests = strategy.GetRequiredIndicators();
        }
        else
        {
            var ownedRequests = snapshot.SelectedIndicators
                .Select(request => request with { Parameters = request.Parameters?.Clone() })
                .ToImmutableArray();
            strategy = new NoOpBacktestStrategy(ownedRequests);
            strategySpecification = BacktestStrategySpecification.NoOp(ownedRequests);
            activeRequests = ownedRequests;
        }

        IReadOnlyList<BacktestComparisonInstrument> comparisonInstruments =
            BacktestComparisonRequests.Validate(activeRequests, snapshot.Frame);

        if (_quarantineStore is not null)
        {
            await _quarantineStore.ThrowIfQuarantinedAsync(snapshot.Symbol, cancellationToken).ConfigureAwait(false);
            foreach (BacktestComparisonInstrument comp in comparisonInstruments)
            {
                await _quarantineStore.ThrowIfQuarantinedAsync(comp.Symbol, cancellationToken).ConfigureAwait(false);
            }
        }

        HashSet<TimeFrame> foreignFrames = activeRequests
            .Where(request => request.Frame is { } frame && frame != snapshot.Frame)
            .Select(request => request.Frame!.Value)
            .ToHashSet();

        bool rejectsForeignFrame = snapshot.Configuration.ExecutionModel == ExecutionModel.YFinanceApproximate && foreignFrames.Count > 0;
        if (rejectsForeignFrame && activeRequests.Any(request => ScreenerIndicatorEligibility.IsTwoTickerType(request.Type)))
        {
            throw new YFinanceApproximateSourceUnavailableException();
        }

        IReadOnlyList<CandleData> raw = await loadBars(snapshot.Symbol, snapshot.Frame).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        ImmutableArray<CandleData> rawBars = ImmutableArray.CreateRange(raw);
        _ = new BacktestInput(
            rawBars,
            snapshot.Symbol,
            snapshot.Frame,
            BacktestInput.CurrentDataVersion,
            snapshot.EvaluationStartUtc,
            snapshot.EvaluationEndUtc,
            0,
            0);

        (ImmutableArray<CandleData> bars, int evaluationStartIndex) = BuildEvaluationWindow(
            rawBars,
            snapshot.EvaluationStartUtc,
            snapshot.EvaluationEndUtc);

        // A single-symbol run keeps its existing primary validation before refusing foreign data.
        if (rejectsForeignFrame)
        {
            throw new YFinanceApproximateSourceUnavailableException();
        }

        Dictionary<TimeFrame, ImmutableArray<CandleData>>? additionalBars = null;
        if (foreignFrames.Count > 0)
        {
            additionalBars = new Dictionary<TimeFrame, ImmutableArray<CandleData>>(foreignFrames.Count);
            foreach (TimeFrame frame in foreignFrames.OrderBy(value => value))
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<CandleData> foreign = await loadBars(snapshot.Symbol, frame).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                additionalBars.Add(frame, ImmutableArray.CreateRange(foreign));
            }
        }

        BacktestComparisonData? comparisonData = await LoadComparisonDataAsync(
            comparisonInstruments,
            snapshot.EvaluationEndUtc,
            loadBars,
            cancellationToken).ConfigureAwait(false);

        if (sharedBars is not null && comparisonData is not null && activeRequests.Any(BacktestComparisonRequests.IsNamedPeriod))
            comparisonData = sharedBars.ShareComparisonPeriods(comparisonData, snapshot.EvaluationEndUtc);

        var input = new BacktestInput(
            bars,
            snapshot.Symbol,
            snapshot.Frame,
            BacktestInput.CurrentDataVersion,
            snapshot.EvaluationStartUtc,
            snapshot.EvaluationEndUtc,
            evaluationStartIndex,
            evaluationStartIndex,
            additionalBars,
            comparisonData)
        { CanonicalDailyPrepared = snapshot.Frame == TimeFrame.D1 };

        int? builtInPeriods = BacktestReportDefaults.BuiltIn.AnnualPeriodsByFrame.TryGetValue(snapshot.Frame, out int builtInValue)
            ? builtInValue
            : null;
        int annualPeriods = snapshot.ReportDefaults.AnnualPeriodsByFrame.TryGetValue(snapshot.Frame, out int configuredValue)
            ? configuredValue
            : builtInPeriods ?? throw new InvalidOperationException($"No AnnualPeriods default is registered for Frame '{snapshot.Frame}'.");

        var reportOptions = new BacktestReportOptions(
            snapshot.Frame,
            evaluationStartIndex,
            snapshot.EvaluationStartUtc,
            snapshot.EvaluationEndUtc)
        {
            AnnualPeriods = annualPeriods,
            AnnualRiskFreeRate = snapshot.ReportDefaults.AnnualRiskFreeRate,
            AnnualMAR = snapshot.ReportDefaults.AnnualMAR,
            BootstrapSeed = snapshot.BootstrapSeed,
            BootstrapIterations = snapshot.BootstrapIterations,
            ComputeAdjustedSortinoBootstrap = snapshot.ComputeAdjustedSortinoBootstrap,
            RunFingerprintBuilder = BacktestRunFingerprintBuilder.Freeze(input, snapshot.Configuration, strategy),
        };

        cancellationToken.ThrowIfCancellationRequested();
        return new PreparedBacktestRun(input, snapshot.Configuration, strategy, reportOptions, evaluationStartIndex, strategySpecification);
    }

    // The daily bars of every comparison symbol up to the end of the evaluation period. A symbol without any stored bar is an error; a symbol whose
    // bars all lie after the period is not: the run reports on how many bars the comparison was missing.
    private Task<BacktestComparisonData?> LoadComparisonDataAsync(
        IReadOnlyList<BacktestComparisonInstrument> instruments,
        DateTime evaluationEndUtc,
        Func<string, TimeFrame, Task<IReadOnlyList<CandleData>>> loadBars,
        CancellationToken cancellationToken)
        => BacktestComparisonRequests.LoadDataAsync(
            instruments,
            async symbol =>
            {
                IReadOnlyList<CandleData> stored = await loadBars(symbol, TimeFrame.D1).ConfigureAwait(false);
                if (stored.Count == 0) return null;

                ImmutableArray<CandleData> all = ImmutableArray.CreateRange(stored);
                return all[..UpperBound(all, evaluationEndUtc)];
            },
            _comparisonMaxGapBars,
            cancellationToken);

    private void EnsureYFinanceDailySource(TimeFrame frame)
    {
        if (frame != TimeFrame.D1)
        {
            throw new YFinanceApproximateSourceUnavailableException();
        }

        string? configuredPath = _marketDataSettings.DailyDataPath;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!Path.IsPathRooted(configuredPath) &&
            !string.Equals(configuredPath?.Replace('\\', '/').TrimEnd('/'),
                MarketDataSettings.DefaultDailyDataPath, comparison))
        {
            throw new YFinanceApproximateSourceUnavailableException();
        }

        string expected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
            PathDiscovery.ResolveDataPathWithoutCreating(null, MarketDataSettings.DefaultDailyDataPath, "*.parquet")));
        string configured = Path.IsPathRooted(configuredPath)
            ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredPath!))
            : expected;
        if (!string.Equals(expected, configured, comparison))
        {
            throw new YFinanceApproximateSourceUnavailableException();
        }
    }

    public static (ImmutableArray<CandleData> Bars, int EvaluationStartIndex) BuildEvaluationWindow(
        ImmutableArray<CandleData> allBars,
        DateTime evaluationStartUtc,
        DateTime evaluationEndUtc)
    {
        int endExclusive = UpperBound(allBars, evaluationEndUtc);
        ImmutableArray<CandleData> trimmed = allBars[..endExclusive];
        return (trimmed, LowerBound(trimmed, evaluationStartUtc));
    }

    internal static int LowerBound(IReadOnlyList<CandleData> bars, DateTime threshold)
    {
        int lo = 0;
        int hi = bars.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (bars[mid].Timestamp < threshold) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    internal static int UpperBound(IReadOnlyList<CandleData> bars, DateTime threshold)
    {
        int lo = 0;
        int hi = bars.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) / 2);
            if (bars[mid].Timestamp <= threshold) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }
}
