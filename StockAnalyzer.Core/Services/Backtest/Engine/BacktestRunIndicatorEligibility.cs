using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

/// <summary>
/// Which indicator outputs a condition-based backtest run accepts: the rule of <see cref="BacktestIndicatorEligibility"/>, except that an indicator which
/// compares two symbols is allowed, because a run can be given the comparison symbol's daily bars (<c>BacktestInput.ComparisonData</c>).
/// <para>
/// Only the backtest uses this rule. The training export, the prediction validation, divergence detection and every other consumer without comparison bars
/// keep <see cref="BacktestIndicatorEligibility"/>.
/// </para>
/// </summary>
public static class BacktestRunIndicatorEligibility
{
    /// <inheritdoc cref="BacktestIndicatorEligibility.Check(IndicatorType, string?)"/>
    public static BacktestIndicatorViolationReason Check(IndicatorType type, string? outputName)
    {
        BacktestIndicatorViolationReason reason = BacktestIndicatorEligibility.Check(type, outputName);
        bool refusedForLackOfSecondSymbol = reason is BacktestIndicatorViolationReason.SynchronousCalculationUnsupported
            or BacktestIndicatorViolationReason.CrossTickerUnsupported;
        if (refusedForLackOfSecondSymbol && ScreenerIndicatorEligibility.IsTwoTickerType(type))
        {
            return BacktestIndicatorEligibility.IsNonCausalSeries(type, outputName)
                ? BacktestIndicatorViolationReason.NonCausal
                : BacktestIndicatorViolationReason.None;
        }

        return reason;
    }

    /// <summary>True when the output may be used as a backtest condition.</summary>
    public static bool IsAllowed(IndicatorType type, string? outputName = null)
        => Check(type, outputName) == BacktestIndicatorViolationReason.None;

    /// <summary>True when the whole indicator is refused (used by catalogs; series-level blocks only hide that series).</summary>
    public static bool IsTypeBlocked(IndicatorType type) => !IsAllowed(type);
}
