using System;

namespace StockAnalyzer.Core.Models.Backtest.Engine;

/// <summary>
/// Warning code for backtest simulation diagnostic alerts.
/// </summary>
public enum WarningCode
{
    None = 0,
    PotentialUnadjustedSplit = 1,

    /// <summary>A bar whose outcome depends on the unknown intra-bar arrival order of two prices (see API_SPECIFICATION "Order-dependent bars"). Append-only.</summary>
    AmbiguousIntrabarOrder = 2,

    /// <summary>
    /// An <see cref="AmbiguousIntrabarOrder"/> bar whose result was decided by the configured convention (the other convention would have produced a different result).
    /// One warning per bar carries either this code or <see cref="AmbiguousIntrabarOrder"/>, never both. Append-only.
    /// </summary>
    AmbiguousIntrabarOrderAffectsOutcome = 3,

    /// <summary>
    /// Emitted when an ATR-based dynamic exit was configured but ATR was unavailable at the signal bar (e.g. insufficient warmup or non-positive).
    /// Append-only.
    /// </summary>
    DynamicExitAtrUnavailable = 4,

    /// <summary>
    /// Emitted when an ATR stop or ATR target was configured and the ATR was available (positive), but the resulting price level at the entry is not above zero
    /// (for example a long stop of entry - multiple x ATR below zero), so that exit is switched off for the whole trade. One warning per entry bar. Append-only.
    /// </summary>
    DynamicExitLevelNonPositive = 5,

    /// <summary>
    /// Auxiliary WarnOnly-only alert emitted when price jump magnitude matches a target split ratio within +/-1% tolerance without a confirmed volume surge (currBar.Volume &gt; 0 required).
    /// Informational only: never triggers AbortOnDetection or AutoAdjustHistorical/AdjustSplits. Append-only.
    /// </summary>
    PotentialUnadjustedSplitLowConfidence = 6,

    /// <summary>
    /// A stale Stop / Limit breach order of <c>ConditionBasedBacktestStrategy</c> was cancelled because the first eligible bar did not reach its price (API_SPECIFICATION "Stale breach order").
    /// One warning per cancelled order, at the bar whose close names the cancellation (breach bar + 1). Diagnostic count only: it never changes a fill, a trade or a fingerprint. Append-only.
    /// </summary>
    StaleBreachOrderCancelled = 7,

    /// <summary>
    /// A comparison symbol of a two-symbol indicator has no daily bar on some evaluation bars, where the indicator therefore has no value (the condition using it is false there).
    /// One warning per affected indicator request, at the first such bar. It never changes a fingerprint. Append-only.
    /// </summary>
    ComparisonBarsMissing = 8,
}

/// <summary>
/// Structured warning emitted during backtesting (e.g. unadjusted corporate actions, split anomalies).
/// Non-destructive alert that does not abort simulation execution.
/// </summary>
public readonly record struct BacktestWarning(
    WarningCode Code,
    int BarIndex,
    DateTime Timestamp,
    string Message);
