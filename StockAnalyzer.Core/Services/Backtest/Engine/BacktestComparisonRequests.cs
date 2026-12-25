using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

/// <summary>One comparison instrument of a run, with every spelling the run's indicators use for it (upper case).</summary>
/// <param name="Symbol">The first spelling, used to load the bars and to name the instrument in messages.</param>
/// <param name="Spellings">All distinct spellings, <paramref name="Symbol"/> first.</param>
public sealed record BacktestComparisonInstrument(string Symbol, ImmutableArray<string> Spellings);

/// <summary>The rules the two-symbol indicators of a backtest run must meet.</summary>
public enum BacktestComparisonRule
{
    /// <summary>The run's own bars must be daily.</summary>
    DailyRunRequired,

    /// <summary>A side or request must not name a weekly or monthly frame.</summary>
    DailyFrameOnly,

    /// <summary>The indicator needs a comparison symbol.</summary>
    SymbolRequired,

    /// <summary>The run names more comparison instruments than allowed.</summary>
    TooManySymbols,
}

/// <summary>A run that breaks one of these rules as a whole; it carries what a caller needs to word the refusal in the user's language.</summary>
public sealed class BacktestComparisonRuleException : InvalidOperationException
{
    public BacktestComparisonRuleException(BacktestComparisonRule rule, string message, IndicatorType? indicatorType = null, int symbolCount = 0)
        : base(message)
    {
        Rule = rule;
        IndicatorType = indicatorType;
        SymbolCount = symbolCount;
    }

    public BacktestComparisonRule Rule { get; }

    /// <summary>The indicator that needs a daily run (<see cref="BacktestComparisonRule.DailyRunRequired"/>), otherwise null.</summary>
    public IndicatorType? IndicatorType { get; }

    /// <summary>The number of comparison instruments the run names (<see cref="BacktestComparisonRule.TooManySymbols"/>), otherwise 0.</summary>
    public int SymbolCount { get; }
}

/// <summary>
/// The rules the two-symbol indicators of a backtest run must meet, and the comparison symbols they name. Used by the condition validation, the run
/// preparation, the series calculation and the engine, so that all of them read a request the same way.
/// </summary>
public static class BacktestComparisonRequests
{
    /// <summary>The comparison symbol <paramref name="request"/> names (trimmed, upper case), or null when it compares with no other symbol.</summary>
    public static string? SymbolOf(StrategyIndicatorRequest request)
        => ScreenerIndicatorEligibility.IsTwoTickerType(request.Type)
            ? NamedSymbol(request.Parameters)
            : null;

    /// <summary>The comparison symbol named by <paramref name="parameters"/> (trimmed, upper case), or null.</summary>
    public static string? NamedSymbol(CoreIndicatorParameterBase? parameters)
        => parameters is ICrossTickerParameter { ComparisonSymbol: { } symbol } && !string.IsNullOrWhiteSpace(symbol)
            ? symbol.Trim().ToUpperInvariant()
            : null;

    /// <summary>The refusal of a two-symbol indicator that needs a comparison symbol and names none.</summary>
    public static string SymbolRequiredMessage(IndicatorType type) => $"'{type}' needs a ComparisonSymbol.";

    /// <summary>The refusal of a two-symbol indicator on a time frame other than daily.</summary>
    public static string DailyFrameOnlyMessage(IndicatorType type, TimeFrame frame)
        => $"'{type}' compares two symbols and runs on daily bars only; Frame '{frame}' is not allowed.";

    /// <summary>Native D1 backtests support daily, weekly or monthly sides; the legacy bridge has a stricter contract.</summary>
    public static string UnsupportedSideFrameMessage(IndicatorType type, TimeFrame frame)
        => $"'{type}' compares two symbols in a daily backtest; side Frame '{frame}' is unsupported. Use D1, W1 or MN1.";

    /// <summary>The refusal of a two-symbol indicator in a run whose own bars are not daily.</summary>
    public static string DailyRunRequiredMessage(IndicatorType type) => $"'{type}' compares two symbols and needs a daily (D1) backtest.";

    /// <summary>
    /// The rule one side (or request) breaks whatever the run's time frame is: <see cref="BacktestComparisonRule.DailyFrameOnly"/>,
    /// <see cref="BacktestComparisonRule.SymbolRequired"/>, or null. An indicator that does not compare two symbols breaks none.
    /// </summary>
    public static BacktestComparisonRule? FirstSideViolation(IndicatorType type, CoreIndicatorParameterBase? parameters, TimeFrame? frame)
    {
        if (!ScreenerIndicatorEligibility.IsTwoTickerType(type)) return null;
        if (frame is { } named && named is not (TimeFrame.D1 or TimeFrame.W1 or TimeFrame.MN1)) return BacktestComparisonRule.DailyFrameOnly;

        return NamedSymbol(parameters) is null && !ScreenerComparisonSymbols.IsComparisonSymbolOptional(type)
            ? BacktestComparisonRule.SymbolRequired
            : null;
    }

    /// <summary>
    /// Checks every two-symbol request of a run and returns the comparison instruments they name, in first-use order. A request without a two-symbol
    /// indicator is not looked at.
    /// </summary>
    /// <exception cref="BacktestComparisonRuleException">The run's bars are not daily, or the run names too many instruments.</exception>
    /// <exception cref="InvalidOperationException">A two-symbol request is not daily, or a required comparison symbol is blank.</exception>
    public static IReadOnlyList<BacktestComparisonInstrument> Validate(IReadOnlyList<StrategyIndicatorRequest> requests, TimeFrame primaryFrame)
    {
        ArgumentNullException.ThrowIfNull(requests);

        var instruments = new List<List<string>>();
        foreach (StrategyIndicatorRequest request in requests)
        {
            if (!ScreenerIndicatorEligibility.IsTwoTickerType(request.Type)) continue;

            if (primaryFrame != TimeFrame.D1)
            {
                throw new BacktestComparisonRuleException(
                    BacktestComparisonRule.DailyRunRequired, DailyRunRequiredMessage(request.Type), request.Type);
            }
            switch (FirstSideViolation(request.Type, request.Parameters, request.Frame))
            {
                case BacktestComparisonRule.DailyFrameOnly:
                    throw new InvalidOperationException($"StrategyIndicatorRequest '{request.Key}': {UnsupportedSideFrameMessage(request.Type, request.Frame!.Value)}");
                case BacktestComparisonRule.SymbolRequired:
                    throw new InvalidOperationException($"StrategyIndicatorRequest '{request.Key}': {SymbolRequiredMessage(request.Type)}");
            }

            string? symbol = NamedSymbol(request.Parameters);
            if (symbol is null) continue;

            List<string>? spellings = instruments.Find(known => SymbolHelper.IsSameSymbol(known[0], symbol));
            if (spellings is null)
            {
                instruments.Add(new List<string> { symbol });
            }
            else if (!spellings.Contains(symbol))
            {
                spellings.Add(symbol);
            }
        }

        if (instruments.Count > WatchlistConstants.MaxRelativePerformanceTargets)
        {
            throw new BacktestComparisonRuleException(
                BacktestComparisonRule.TooManySymbols,
                string.Format(
                    CultureInfo.InvariantCulture,
                    "A backtest can compare with at most {0} symbols; this run names {1}.",
                    WatchlistConstants.MaxRelativePerformanceTargets,
                    instruments.Count),
                symbolCount: instruments.Count);
        }

        var result = new BacktestComparisonInstrument[instruments.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = new BacktestComparisonInstrument(instruments[i][0], instruments[i].ToImmutableArray());
        }

        return result;
    }

    /// <summary>
    /// Reads the daily bars of every instrument once and registers them under each of its spellings; null when there is no instrument.
    /// </summary>
    /// <param name="loadBars">The daily bars of a symbol up to the end of the period, or null when the symbol has no stored daily bar at all
    /// (bars that all lie after the period are an empty array: the indicator then has no value, which is reported rather than refused).</param>
    /// <exception cref="ComparisonDataUnavailableException">A symbol has no stored daily bar; every such symbol is named.</exception>
    public static async Task<BacktestComparisonData?> LoadDataAsync(
        IReadOnlyList<BacktestComparisonInstrument> instruments,
        Func<string, Task<ImmutableArray<CandleData>?>> loadBars,
        int maxGapBars,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        ArgumentNullException.ThrowIfNull(loadBars);
        if (instruments.Count == 0) return null;

        var barsBySymbol = new Dictionary<string, ImmutableArray<CandleData>>(StringComparer.OrdinalIgnoreCase);
        var unavailable = new List<string>();
        foreach (BacktestComparisonInstrument instrument in instruments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImmutableArray<CandleData>? loaded = await loadBars(instrument.Symbol).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (loaded is not { } bars)
            {
                unavailable.Add(instrument.Symbol);
                continue;
            }

            foreach (string spelling in instrument.Spellings)
            {
                barsBySymbol[spelling] = bars;
            }
        }

        if (unavailable.Count > 0)
        {
            throw new ComparisonDataUnavailableException(unavailable);
        }

        return new BacktestComparisonData(barsBySymbol, maxGapBars);
    }

    /// <summary>
    /// For every instrument among <paramref name="symbols"/> with supplied bars, in first-use order: the bars of <paramref name="primary"/> from
    /// <paramref name="startIndex"/> on that it has no daily bar for, and the index of the first of them.
    /// </summary>
    public static IReadOnlyList<(BacktestComparisonCoverage Coverage, int FirstMissingBar)> MeasureCoverage(
        IReadOnlyList<CandleData> primary, BacktestComparisonData comparisonData, IEnumerable<string> symbols, int startIndex)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(comparisonData);
        ArgumentNullException.ThrowIfNull(symbols);

        CoreCandleData[] primaryCandles = ConditionSeriesEvaluator.ToCoreCandles(primary);
        var measured = new List<(BacktestComparisonCoverage Coverage, int FirstMissingBar)>();
        foreach (string symbol in symbols)
        {
            if (measured.Exists(known => SymbolHelper.IsSameSymbol(known.Coverage.Symbol, symbol))) continue;
            if (!TryGetBars(comparisonData, symbol, out ImmutableArray<CandleData> bars)) continue;

            int missing = CrossTickerCommonDateCalculator.CountUnmatched(
                primaryCandles, ConditionSeriesEvaluator.ToCoreCandles(bars), TimeFrame.D1, startIndex, out int firstMissing);
            measured.Add((new BacktestComparisonCoverage(symbol, missing, primary.Count - startIndex), firstMissing));
        }

        return measured;
    }

    internal static bool IsNamedPeriod(StrategyIndicatorRequest request)
        => request.Frame is TimeFrame.W1 or TimeFrame.MN1 && SymbolOf(request) is not null;

    public static string DescribeMissingPeriods(BacktestPeriodComparisonCoverage row)
        => string.Create(CultureInfo.InvariantCulture, $"Comparison data missing: {row.Symbol} ({row.Frame}) has no comparison bar in {row.MissingPeriods} of {row.EvaluationPeriods} evaluated periods.");

    /// <summary>How every warning about missing comparison bars begins; the caller appends the counts.</summary>
    public static string MissingBarsPrefix(string symbol) => $"Comparison data missing: {symbol} has no daily bar on ";

    /// <summary>The statement of one instrument's missing bars, without the final period so that a caller can add to it.</summary>
    public static string DescribeMissingBars(BacktestComparisonCoverage coverage)
        => string.Create(CultureInfo.InvariantCulture, $"{MissingBarsPrefix(coverage.Symbol)}{coverage.MissingBars} of {coverage.EvaluationBars} evaluation bars");

    /// <summary>The supplied daily bars of <paramref name="symbol"/>, matched by instrument rather than by exact spelling.</summary>
    public static bool TryGetBars(BacktestComparisonData? comparisonData, string symbol, out ImmutableArray<CandleData> bars)
        => AnalysisPipelineService.TryResolveBySymbol(comparisonData?.BarsBySymbol, symbol, out bars);
}
