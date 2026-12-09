using System.Collections.Concurrent;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services.Backtest.Engine;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>
/// The rules for "may this indicator output be evaluated" outside the Backtest. Both start from <see cref="BacktestIndicatorEligibility"/> and lift a type-level refusal;
/// look-ahead types and series and the remaining Python/placeholder types stay refused everywhere. The Screener (<see cref="Check"/>) lifts "synchronously unsupported" and
/// "cross-ticker" for an indicator that compares two symbols (<see cref="ICrossTickerIndicator"/>) or reads precomputed universe breadth (<see cref="IUniverseBreadthIndicator"/>):
/// it can hand both to the calculation, which the L2 causality test (default parameters, no comparison symbol or universe group) cannot.
/// The Scatter registration (<see cref="CheckForScatter"/>) lifts "cross-ticker" only.
/// The Backtest, the training export and the prediction validation keep using <see cref="BacktestIndicatorEligibility"/> and are untouched.
/// No type names are listed here: the capability is read from the indicator itself or from the Backtest rule.
/// </summary>
public static class ScreenerIndicatorEligibility
{
    // Asked only when the Backtest rule says "synchronously unsupported", so an allowed type never reaches it and the hot path allocates nothing.
    private static readonly ConcurrentDictionary<IndicatorType, bool> TwoTickerTypes = new();
    private static readonly ConcurrentDictionary<IndicatorType, bool> UniverseBreadthTypes = new();

    /// <inheritdoc cref="BacktestIndicatorEligibility.Check(IndicatorType, string?)"/>
    public static BacktestIndicatorViolationReason Check(IndicatorType type, string? outputName)
    {
        BacktestIndicatorViolationReason reason = BacktestIndicatorEligibility.Check(type, outputName);
        return reason is BacktestIndicatorViolationReason.SynchronousCalculationUnsupported or BacktestIndicatorViolationReason.CrossTickerUnsupported
               && IsScreenerPrecomputedExternalType(type)
            ? SeriesRuleOnly(type, outputName)
            : reason;
    }

    /// <inheritdoc cref="BacktestIndicatorEligibility.IsAllowed(IndicatorType, string?)"/>
    public static bool IsAllowed(IndicatorType type, string? outputName = null)
        => Check(type, outputName) == BacktestIndicatorViolationReason.None;

    /// <summary>True when the whole indicator is refused in the Screener (series-level blocks only hide that series).</summary>
    public static bool IsTypeBlocked(IndicatorType type)
        => Check(type, null) != BacktestIndicatorViolationReason.None;

    /// <summary>
    /// The rule of the Scatter registration: the Backtest rule, except that the two-symbol types with an optional comparison symbol
    /// (<see cref="BacktestIndicatorEligibility.CrossTickerUnsupportedTypes"/>) are allowed. The Backtest, the training export and the prediction validation still refuse them.
    /// </summary>
    public static BacktestIndicatorViolationReason CheckForScatter(IndicatorType type, string? outputName)
    {
        BacktestIndicatorViolationReason reason = BacktestIndicatorEligibility.Check(type, outputName);
        return reason == BacktestIndicatorViolationReason.CrossTickerUnsupported
            ? SeriesRuleOnly(type, outputName)
            : reason;
    }

    /// <summary>True when the whole indicator is left out of the catalog of the Scatter registration.</summary>
    public static bool IsTypeBlockedForScatter(IndicatorType type)
        => CheckForScatter(type, null) != BacktestIndicatorViolationReason.None;

    /// <summary>
    /// True when <paramref name="type"/> is an indicator that compares two symbols (<see cref="ICrossTickerIndicator"/>). The one definition of "two-symbol type" of the Screener, the Scatter
    /// rules and the registration windows; worked out once per type.
    /// </summary>
    public static bool IsTwoTickerType(IndicatorType type)
        => TwoTickerTypes.GetOrAdd(type, static t => IndicatorFactory.CreateStatic(t) is ICrossTickerIndicator);

    /// <summary>
    /// True when <paramref name="type"/> is an indicator that consumes precomputed universe breadth (<see cref="IUniverseBreadthIndicator"/>); evaluated once per type.
    /// </summary>
    public static bool IsUniverseBreadthType(IndicatorType type)
        => UniverseBreadthTypes.GetOrAdd(type, static t => IndicatorFactory.CreateStatic(t) is IUniverseBreadthIndicator);

    // What is left once a type-level refusal is lifted: the series-level (look-ahead) rule.
    private static BacktestIndicatorViolationReason SeriesRuleOnly(IndicatorType type, string? outputName)
        => BacktestIndicatorEligibility.IsNonCausalSeries(type, outputName)
            ? BacktestIndicatorViolationReason.NonCausal
            : BacktestIndicatorViolationReason.None;

    private static bool IsScreenerPrecomputedExternalType(IndicatorType type)
        => IsTwoTickerType(type) || IsUniverseBreadthType(type);
}
