using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Analysis;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>
/// The result of one signal condition for one symbol. <paramref name="Unavailable"/> null: the condition was evaluated and <paramref name="IsHit"/> is its answer.
/// Otherwise it could not be evaluated, <paramref name="IsHit"/> is false and <paramref name="Argument"/> fills the placeholder of the reason's message.
/// </summary>
public sealed record SignalOutcome(bool IsHit, ScreenerUnavailableReason? Unavailable = null, string? Argument = null)
{
    public static SignalOutcome NotEvaluated(ScreenerUnavailableReason reason, string? argument = null) => new(false, reason, argument);
}

/// <summary>Evaluates the saved signal conditions of one symbol the way the Screener evaluates a condition.</summary>
public interface ISignalBundleEvaluator
{
    /// <summary>One outcome per condition, in the same order. An empty list reads nothing.</summary>
    Task<IReadOnlyList<SignalOutcome>> EvaluateAsync(string symbol, IReadOnlyList<IScreeningCondition> conditions, CancellationToken ct);
}

/// <summary>The screening condition of a saved signal bundle.</summary>
public static class SignalBundleConditions
{
    /// <summary>
    /// The bundle's AND/OR tree (<see cref="SignalBundleStructure.ToTree"/>) as a Screener condition over copies of its entries (a later edit of the bundle does not
    /// change a running evaluation). A disabled entry is absent, and a bundle without an enabled entry is never met. A bundle whose saved structure is invalid gives a
    /// condition that the evaluator reports as <see cref="ScreenerUnavailableReason.ConditionLimit"/>.
    /// </summary>
    public static IScreeningCondition From(BundledSignalCondition bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        return SignalBundleStructure.ToTree(bundle) is { } tree ? new ScreenerConditionTreeCondition(tree) : InvalidSignalStructure.Instance;
    }

    /// <summary>Stands for a saved structure that cannot be read as a tree; it is never met.</summary>
    internal sealed class InvalidSignalStructure : IScreeningCondition
    {
        public static InvalidSignalStructure Instance { get; } = new();

        public bool IsMet(IReadOnlyList<CandleData> candles) => false;
    }
}

/// <summary>
/// <see cref="ISignalBundleEvaluator"/> over <see cref="IScreenerService"/>: each condition is one scan of one symbol, with the comparison bars, the side time frames and
/// the evaluation context the Screener uses. A ranked value (RS Rating, a relative column) is ranked among all tickers of the market-data provider plus the symbol, never
/// among the one evaluated symbol; when that universe cannot be built the condition is <see cref="ScreenerUnavailableReason.UniverseUnavailable"/>.
/// Universe breadth and filed fundamentals do not depend on the scanned symbols and are prepared by the service itself.
/// </summary>
public sealed class SignalBundleEvaluator : ISignalBundleEvaluator
{
    private readonly IScreenerService _screener;
    private readonly IMarketDataProvider _marketData;
    private readonly IStockAnalyzerSettings _settings;
    private readonly IRsRatingClosesProvider? _rsRatingClosesProvider;
    private readonly ILogger<SignalBundleEvaluator> _logger;

    public SignalBundleEvaluator(
        IScreenerService screener,
        IMarketDataProvider marketData,
        IStockAnalyzerSettings settings,
        IRsRatingClosesProvider? rsRatingClosesProvider = null,
        ILogger<SignalBundleEvaluator>? logger = null)
    {
        _screener = screener ?? throw new ArgumentNullException(nameof(screener));
        _marketData = marketData ?? throw new ArgumentNullException(nameof(marketData));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _rsRatingClosesProvider = rsRatingClosesProvider;
        _logger = logger ?? NullLogger<SignalBundleEvaluator>.Instance;
    }

    public async Task<IReadOnlyList<SignalOutcome>> EvaluateAsync(string symbol, IReadOnlyList<IScreeningCondition> conditions, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        ct.ThrowIfCancellationRequested();
        if (conditions.Count == 0)
        {
            return Array.Empty<SignalOutcome>();
        }

        var outcomes = new SignalOutcome?[conditions.Count];
        var requirements = new ScreenerComparisonRequirement?[conditions.Count];

        SignalOutcome? noData = await CheckDailyBarsAsync(symbol, ct).ConfigureAwait(false);
        for (int i = 0; i < conditions.Count; i++)
        {
            outcomes[i] = noData ?? CheckBeforeReading(conditions[i], out requirements[i]);
        }

        (string evaluatedSymbol, IScreenerEvaluationContext? context) = await PrepareRankedValuesAsync(symbol, conditions, outcomes, ct).ConfigureAwait(false);

        for (int i = 0; i < conditions.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            outcomes[i] ??= await ScanAsync(evaluatedSymbol, conditions[i], requirements[i]!, context, ct).ConfigureAwait(false);
        }

        return outcomes.Select(outcome => outcome!).ToArray();
    }

    private async Task<SignalOutcome?> CheckDailyBarsAsync(string symbol, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.NoDailyBars, symbol);
        }

        try
        {
            var selection = new ScreenerBarSelection(null, ScreenerBarSelection.DefaultCompleteBarsOnly);
            IReadOnlyList<CandleData> last = await _screener.LoadScreenerBarsAsync(symbol, TimeFrame.D1, selection, 1, ct).ConfigureAwait(false);
            return last.Count == 0 ? SignalOutcome.NotEvaluated(ScreenerUnavailableReason.NoDailyBars, symbol) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to read the daily bars of '{Symbol}' for its signal conditions", symbol);
            return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.EvaluationFailed);
        }
    }

    /// <summary>The limits the scan itself enforces and the two-symbol rules of the Screener tab; null when the condition may be evaluated.</summary>
    private SignalOutcome? CheckBeforeReading(IScreeningCondition condition, out ScreenerComparisonRequirement? requirement)
    {
        requirement = null;
        if (condition is SignalBundleConditions.InvalidSignalStructure)
        {
            return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ConditionLimit);
        }

        try
        {
            if (ScreenerHistoryRequirements.GetMaxConditionOffset(condition) > _settings.ScreenerMaxConditionOffset)
            {
                return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ConditionLimit);
            }

            if (condition is ScreenerConditionTreeCondition tree)
            {
                try
                {
                    ScreenerConditionTreeValidator.Validate(
                        tree.Root, _settings.ScreenerMaxConditionOffset, _settings.ScreenerMaxFilterTreeDepth, _settings.ScreenerMaxFilterTreeNodes);
                }
                catch (ArgumentException ex)
                {
                    _logger.LogWarning(ex, "A signal condition is outside the Screener limits");
                    return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ConditionLimit);
                }
            }

            requirement = ScreenerComparisonSymbols.Inspect(condition);
            return ScreenerScanRules.FirstViolation(condition, requirement) is { } violation
                ? SignalOutcome.NotEvaluated(violation.Reason, violation.Argument)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to inspect a signal condition");
            return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.EvaluationFailed);
        }
    }

    /// <summary>
    /// Builds the evaluation context of the still open conditions that read RS Rating or a relative column, and marks those whose values cannot be ranked. Returns the
    /// spelling of <paramref name="symbol"/> to scan: the one of the ticker list when it names the same instrument, so the ranked value is found under it.
    /// </summary>
    private async Task<(string Symbol, IScreenerEvaluationContext? Context)> PrepareRankedValuesAsync(
        string symbol,
        IReadOnlyList<IScreeningCondition> conditions,
        SignalOutcome?[] outcomes,
        CancellationToken ct)
    {
        // Filed relative values require an explicit scan universe; a signal view must not rank its one symbol.
        for (int i = 0; i < conditions.Count; i++)
        {
            if (outcomes[i] is null && ScreenerCrossSectionalInspector.UsesFiledRelative(conditions[i]))
            {
                outcomes[i] = SignalOutcome.NotEvaluated(ScreenerUnavailableReason.UniverseUnavailable);
            }
        }

        List<int> open = Enumerable.Range(0, conditions.Count).Where(i => outcomes[i] is null).ToList();
        List<int> usingRs = open.Where(i => ScreenerRsRatingInspector.UsesRsRating(conditions[i])).ToList();
        List<string> metrics = open.SelectMany(i => ScreenerCrossSectionalInspector.ReferencedMetrics(conditions[i])).Distinct(StringComparer.Ordinal).ToList();
        if (usingRs.Count == 0 && metrics.Count == 0)
        {
            return (symbol, null);
        }

        bool IsRanked(int i) => usingRs.Contains(i) || ScreenerCrossSectionalInspector.ReferencedMetrics(conditions[i]).Count > 0;
        void MarkUnranked(IEnumerable<int> indexes)
        {
            foreach (int i in indexes)
            {
                outcomes[i] = SignalOutcome.NotEvaluated(ScreenerUnavailableReason.UniverseUnavailable);
            }
        }

        List<string> universe;
        string evaluated;
        try
        {
            IReadOnlyList<string> listed = await _marketData.GetAvailableTickersAsync().ConfigureAwait(false);
            if (listed is null || listed.Count == 0)
            {
                // A universe of the evaluated symbol alone would give a plausible but meaningless rank.
                MarkUnranked(open.Where(IsRanked));
                return (symbol, null);
            }

            string? same = listed.FirstOrDefault(t => string.Equals(t, symbol, StringComparison.OrdinalIgnoreCase))
                ?? listed.FirstOrDefault(t => SymbolHelper.IsSameSymbol(t, symbol));
            evaluated = same ?? symbol;
            universe = same is null ? listed.Append(symbol).ToList() : listed.ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to read the ticker list for ranked signal values");
            MarkUnranked(open.Where(IsRanked));
            return (symbol, null);
        }

        IScreenerEvaluationContext? context = null;
        if (usingRs.Count > 0)
        {
            if (_rsRatingClosesProvider is null)
            {
                MarkUnranked(usingRs);
            }
            else
            {
                try
                {
                    context = await ScreenerRsRatingInspector.ComputeContextAsync(_rsRatingClosesProvider, universe, asOfDate: null, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to compute RS Rating for signal conditions");
                    MarkUnranked(usingRs);
                }
            }
        }

        if (metrics.Count > 0)
        {
            context = await _screener.ScoreCrossSectionalColumnsAsync(universe, metrics, context, ct).ConfigureAwait(false);
            // The service answers a failed scoring with the context unchanged; the scan would then rank the one scanned symbol.
            MarkUnranked(open.Where(i => outcomes[i] is null
                && ScreenerCrossSectionalInspector.ReferencedMetrics(conditions[i]).Any(m => !(context?.HasCrossSectionalMetric(m) ?? false))));
        }

        return (evaluated, context);
    }

    private async Task<SignalOutcome> ScanAsync(
        string symbol,
        IScreeningCondition condition,
        ScreenerComparisonRequirement requirement,
        IScreenerEvaluationContext? context,
        CancellationToken ct)
    {
        try
        {
            var symbols = new List<string> { symbol };
            var progress = new Progress<int>();
            // A scan counts a symbol that threw as not met; here that must read as "could not be evaluated".
            bool faulted = false;
            IScreenerService screener = _screener.ReportingSymbolFaults((_, _) => faulted = true);
            SignalOutcome Answer(bool isHit)
                => faulted ? SignalOutcome.NotEvaluated(ScreenerUnavailableReason.EvaluationFailed) : new SignalOutcome(isHit);

            if (ScreenerSideFrames.UsesNonDailyBars(condition))
            {
                var selection = new ScreenerBarSelection(null, ScreenerBarSelection.DefaultCompleteBarsOnly);
                ScreenerSideFramesResult result = context is null
                    ? await screener.ScreenWithSideFramesAsync(symbols, condition, selection, progress, ct).ConfigureAwait(false)
                    : await screener.ScreenWithSideFramesAsync(symbols, condition, selection, context, progress, ct).ConfigureAwait(false);
                return Answer(result.Matched.Count > 0);
            }

            IScreenerSecondaryCandles? secondary = null;
            if (requirement.Symbols.Count > 0)
            {
                secondary = await _screener.LoadComparisonCandlesAsync(requirement.Spellings, TimeFrame.D1, condition, ct).ConfigureAwait(false);
                List<string> missing = requirement.Symbols.Where(s => secondary.Get(s) is null).ToList();
                if (missing.Count > 0)
                {
                    return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ComparisonSymbolMissing, string.Join(", ", missing));
                }
            }

            // The same choice of overload as the Screener tab's scan.
            List<string> hits = context is not null
                ? await screener.ScreenAsync(symbols, condition, TimeFrame.D1, secondary, context, progress, ct).ConfigureAwait(false)
                : secondary is null
                    ? await screener.ScreenAsync(symbols, condition, TimeFrame.D1, progress, ct).ConfigureAwait(false)
                    : await screener.ScreenAsync(symbols, condition, TimeFrame.D1, secondary, progress, ct).ConfigureAwait(false);
            return Answer(hits.Count > 0);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to evaluate a signal condition of '{Symbol}'", symbol);
            return SignalOutcome.NotEvaluated(ScreenerUnavailableReason.EvaluationFailed);
        }
    }
}
