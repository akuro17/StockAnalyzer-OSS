using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Calculation constants owned strictly by synthetic OHLCV series evaluation (decoupled from rendering crossing math).
/// </summary>
public static class SyntheticCalculationPolicy
{
    /// <summary>Maximum absolute pre-rounding intermediate magnitude permitted for synthetic multiplication (10^15).</summary>
    public const decimal MaxMultiplicationMagnitude = 1_000_000_000_000_000m;

    /// <summary>
    /// Returns true when <paramref name="value"/> lies within [-MaxMultiplicationMagnitude, +MaxMultiplicationMagnitude]
    /// using direct comparison to avoid <see cref="Math.Abs(decimal)"/> overflow at <see cref="decimal.MinValue"/>.
    /// </summary>
    public static bool IsWithinMultiplicationCap(decimal value)
        => value >= -MaxMultiplicationMagnitude && value <= MaxMultiplicationMagnitude;
}

/// <summary>
/// Outcome status reported by <see cref="SyntheticSymbolDataService.LoadCandlesWithDiagnosticsAsync"/> and
/// <see cref="SyntheticCandleCalculator.ComputeCandlesWithDiagnostics"/>.
/// </summary>
public enum SyntheticCandleStatus
{
    Succeeded = 0,
    ConstituentUnreadable = 1,
    ConstituentMissing = 2,
    QualityThresholdRejected = 3,
    StrictAlignmentEmpty = 4,
    AsOfNoBars = 5,
    UnsupportedOperator = 6,
}

/// <summary>
/// Structured computation outcome for a synthetic binary expression, capturing the computed candles along with
/// causal timeline, exclusion counters, and leg availability facts without fabricating or inferring missing reasons.
/// </summary>
public readonly record struct SyntheticCandleComputationResult(
    IReadOnlyList<CandleData> Candles,
    SyntheticCandleStatus Status,
    int AdoptedTimelineLength,
    int ValidBarCount,
    int DateGapCount,
    int InvalidValueCount,
    int ValueLimitExcludedCount,
    string? AdoptedTimelineSymbol,
    DateOnly? LeftLatestDate,
    DateOnly? RightLatestDate)
{
    /// <summary>Maps the non-success status to the canonical wire token used by rendering evidence.</summary>
    public string? ToMissingReasonCode() => Status switch
    {
        SyntheticCandleStatus.ConstituentUnreadable => "constituent_unreadable",
        SyntheticCandleStatus.ConstituentMissing => "constituent_missing",
        SyntheticCandleStatus.QualityThresholdRejected => "quality_threshold_rejected",
        SyntheticCandleStatus.StrictAlignmentEmpty => "strict_alignment_empty",
        SyntheticCandleStatus.AsOfNoBars => "as_of_no_bars",
        _ => null,
    };
}
