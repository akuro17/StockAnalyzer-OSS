#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

public enum PairRegimeObservationStatus
{
    Disabled = 0,
    InputUnavailable,
    WarmingUp,
    StatisticUnavailable,
    Evaluated,
}

public readonly record struct PairRegimeSignalObservation(
    PairRegimeObservationStatus Status,
    bool HasTriggered,
    int ConsecutiveBreaches);

/// <summary>One close-time snapshot. It is never a trading instruction.</summary>
public readonly record struct PairBacktestRegimeObservation(
    DateOnly Date,
    PairRegimeSignalObservation BetaDrift,
    PairRegimeSignalObservation RollingEngleGranger,
    PairRegimeSignalObservation RollingOu);

public sealed record PairBacktestBenchmarkDiagnostic(
    string? Symbol,
    DateOnly? FormationCutoff,
    bool RequiredForNewExposure,
    bool AllowsNewExposure,
    HonestValue<double?> BetaY,
    HonestValue<double?> BetaX,
    string? Reason);

/// <summary>Separate explicit Core result; the existing public backtest response is unchanged.</summary>
public sealed record PairBacktestCausalDiagnosticsResult(
    PairBacktestResponse Backtest,
    PairBacktestBenchmarkDiagnostic Benchmark,
    ImmutableArray<PairBacktestRegimeObservation> Observations);
