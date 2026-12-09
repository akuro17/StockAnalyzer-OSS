using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Trend;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

public enum BacktestIndicatorViolationReason
{
    None,

    /// <summary>The series value at bar t depends on bars after t (future data, whole-range statistics, or repainting).</summary>
    NonCausal,

    /// <summary>The indicator only works through <c>CalculateAsync</c>; the synchronous <c>Calculate</c> the engine uses returns an unsuccessful result.</summary>
    SynchronousCalculationUnsupported,

    /// <summary>The indicator compares two symbols (with blank-symbol chart fallback) and cannot represent cross-ticker backtest causality.</summary>
    CrossTickerUnsupported,
}

/// <summary>
/// Single source of truth for which indicator outputs the backtest must refuse.
///
/// Rule: an output series may be used in a backtest only if its value at bar t depends solely on bars &lt;= t. The PLOT position is irrelevant -
/// what matters is when the information could be known. Consequences: Ichimoku's Senkou spans are stored at their plot position
/// (<c>SenkouSpanA[t]</c> == the cloud currently drawn at t) and are allowed, while <c>ChikouSpan[t]</c> carries a FUTURE close and is refused
/// (use the Price indicator with an Offset instead, e.g. Close &gt; Close[Offset N]).
///
/// Consumed by the engine (<c>BacktestEngine.PrepareIndicators</c>), saved-configuration validation, the backtest indicator selection UI and the
/// L2 causality test - no other list of these indicators may exist.
/// </summary>
public static class BacktestIndicatorEligibility
{
    /// <summary>Whole indicators that are non-causal (every series): whole-range distributions and repainting pivots.</summary>
    public static IReadOnlyCollection<IndicatorType> NonCausalIndicatorTypes { get; } = new[]
    {
        IndicatorType.MarketStructureShift, // repainting pivot: shift lines are painted back to a pivot confirmed by later bars
        IndicatorType.TimeAtPrice,
        IndicatorType.VolumeProfile,
        IndicatorType.ZigZag,
    }.ToFrozenSet();

    /// <summary>Single output series that are non-causal while the rest of the indicator is causal.</summary>
    public static IReadOnlyCollection<(IndicatorType Type, string OutputName)> NonCausalSeries { get; } = ImmutableArray.Create(
        (IndicatorType.Ichimoku, CoreIchimokuIndicator.ChikouSpanSeriesName));

    /// <summary>
    /// Indicators without a usable synchronous calculation result on default parameters: today only the two-symbol indicators, which have no value
    /// without a comparison symbol and are therefore not evaluable by the L2 causality test. (Python/async-only or placeholder-only indicators belong
    /// here too; the former placeholders Garch11, HurstExponent and Entropy are implemented and no longer listed.)
    /// </summary>
    public static IReadOnlyCollection<IndicatorType> SynchronousCalculationUnsupportedTypes { get; } = new[]
    {
        IndicatorType.CointegrationSpread,
        IndicatorType.CrossTickerDtw,
        IndicatorType.GrangerCausality,
        IndicatorType.JohansenCointegration,
        IndicatorType.MansfieldRS,
        IndicatorType.MarketBreadth,
        IndicatorType.McClellanOscillator,
        IndicatorType.PairRatio,
        IndicatorType.PairSpread,
        IndicatorType.Ratiocator,
        IndicatorType.RollingAlpha,
        IndicatorType.RollingBeta,
        // DSL expansion run I-2: the two-symbol statistics of returns have no value without a comparison symbol either.
        IndicatorType.TreynorRatio,
        IndicatorType.InformationRatio,
        IndicatorType.TrackingError,
        IndicatorType.RollingCovariance,
        IndicatorType.RollingRSquared,
    }.ToFrozenSet();

    /// <summary>
    /// Two-symbol indicators with an optional comparison symbol (which compute Price vs Volume synchronously when blank,
    /// so <c>L2_IndicatorCausalityTests</c> still checks them, while backtest and ML training/prediction refuse them).
    /// </summary>
    public static IReadOnlyCollection<IndicatorType> CrossTickerUnsupportedTypes { get; } = new[]
    {
        IndicatorType.Correlation,
        IndicatorType.CrossCorrelation,
        IndicatorType.RankCorrelation,
    }.ToFrozenSet();

    /// <summary>Type-level checks first, then series-level. <paramref name="outputName"/> may be null/blank (= the indicator's main series, never blocked at series level).</summary>
    public static BacktestIndicatorViolationReason Check(IndicatorType type, string? outputName)
    {
        if (NonCausalIndicatorTypes.Contains(type)) return BacktestIndicatorViolationReason.NonCausal;
        if (SynchronousCalculationUnsupportedTypes.Contains(type)) return BacktestIndicatorViolationReason.SynchronousCalculationUnsupported;
        if (CrossTickerUnsupportedTypes.Contains(type)) return BacktestIndicatorViolationReason.CrossTickerUnsupported;
        if (IsNonCausalSeries(type, outputName)) return BacktestIndicatorViolationReason.NonCausal;
        return BacktestIndicatorViolationReason.None;
    }

    /// <summary>
    /// True when this single output series carries future data although the rest of the indicator is causal (e.g. Ichimoku's ChikouSpan). Series-level rule only:
    /// it is also the rule other consumers of a causal series must follow (e.g. the analysis pipeline's dynamic-period driver), so it is defined once, here.
    /// A null/blank <paramref name="outputName"/> (= the main series) is never blocked at series level.
    /// </summary>
    public static bool IsNonCausalSeries(IndicatorType type, string? outputName)
        => !string.IsNullOrWhiteSpace(outputName)
           && NonCausalSeries.Any(s => s.Type == type && string.Equals(s.OutputName, outputName, StringComparison.OrdinalIgnoreCase));

    public static bool IsAllowed(IndicatorType type, string? outputName = null) => Check(type, outputName) == BacktestIndicatorViolationReason.None;

    /// <summary>True when the whole indicator is refused (used by the UI catalog; series-level blocks only hide that series).</summary>
    public static bool IsTypeBlocked(IndicatorType type)
        => NonCausalIndicatorTypes.Contains(type)
           || SynchronousCalculationUnsupportedTypes.Contains(type)
           || CrossTickerUnsupportedTypes.Contains(type);

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> carrying <see cref="Describe"/> when the whole indicator is refused (main series, no output name).
    /// The one refusal used by the training export and by the prediction feature-spec validation, so both fail with the same message.
    /// </summary>
    public static void ThrowIfRefused(IndicatorType type)
    {
        var violation = Check(type, null);
        if (violation != BacktestIndicatorViolationReason.None)
            throw new InvalidOperationException(Describe(type, null, violation));
    }

    /// <summary>
    /// English diagnostic used by exceptions and configuration-load errors. The wording names no consumer because the one rule serves the Backtest,
    /// the Screener, the training export and the prediction validation; the caller's message already says which of them refused.
    /// </summary>
    public static string Describe(IndicatorType type, string? outputName, BacktestIndicatorViolationReason reason)
    {
        string target = string.IsNullOrWhiteSpace(outputName) ? type.ToString() : $"{type}.{outputName}";
        return reason switch
        {
            BacktestIndicatorViolationReason.NonCausal =>
                $"'{target}' cannot be used here: its value at a bar depends on later bars (look-ahead).",
            BacktestIndicatorViolationReason.SynchronousCalculationUnsupported =>
                $"'{target}' cannot be used here: it has no usable synchronous calculation output.",
            BacktestIndicatorViolationReason.CrossTickerUnsupported =>
                $"'{target}' cannot be used here: it is a cross-ticker indicator, which this evaluation does not support.",
            _ => $"'{target}' is allowed.",
        };
    }
}
