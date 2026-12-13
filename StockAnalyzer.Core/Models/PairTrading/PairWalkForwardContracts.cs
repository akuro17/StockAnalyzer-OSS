#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Walk-forward formation window advancement scheme for pair trading.
/// </summary>
public enum PairWalkForwardWindowMode
{
    Rolling = 0,
    Expanding = 1,
}

/// <summary>
/// Open-position handling policy across consecutive walk-forward window boundaries.
/// </summary>
public enum WalkForwardBoundaryPolicyType
{
    ForceCloseAtWindowEnd = 0,
    CarryOverWithOldHedge = 1,
}

/// <summary>
/// Ex-post sub-period regime attribution mode.
/// </summary>
public enum RegimeSplitMode
{
    None = 0,
    RealizedVolatilityTertiles = 1,
}

/// <summary>
/// Request contract for multi-window causal walk-forward validation, DSR, and placebo testing.
/// </summary>
public sealed record PairWalkForwardRequest
{
    public required string SymbolY { get; init; }

    public required string SymbolX { get; init; }

    public DateOnly? StartDate { get; init; }

    public DateOnly? EndDate { get; init; }

    public int FormationLookbackDays { get; init; } = PairTradingDefaults.DefaultFormationLookbackDays;

    public int TradingPeriodDays { get; init; } = PairTradingDefaults.DefaultTradingPeriodDays;

    public int? StepDays { get; init; }

    public PairWalkForwardWindowMode WindowMode { get; init; } = PairWalkForwardWindowMode.Rolling;

    public int? MaxWindows { get; init; }

    public WalkForwardBoundaryPolicyType BoundaryPolicy { get; init; } =
        WalkForwardBoundaryPolicyType.ForceCloseAtWindowEnd;

    public int ZScoreWindow { get; init; } = PairTradingDefaults.DefaultZScoreWindow;

    public double EntryZ { get; init; } = PairTradingDefaults.DefaultEntryZ;

    public double ExitZ { get; init; } = PairTradingDefaults.DefaultExitZ;

    public double StopZ { get; init; } = PairTradingDefaults.DefaultStopZ;

    public double BiasZ { get; init; } = PairTradingDefaults.DefaultBiasZ;

    public int CooldownTradingDays { get; init; } = PairTradingDefaults.DefaultCooldownTradingDays;

    public int MaxHoldingTradingDays { get; init; } = PairTradingDefaults.DefaultMaxHoldingTradingDays;

    public decimal AllocatedGrossCapital { get; init; } = PairTradingDefaults.DefaultAllocatedGrossCapital;

    public PairCapitalBaseMode CapitalBaseMode { get; init; } = PairCapitalBaseMode.GrossNotional;

    public double RiskFreeRateAnnualPercent { get; init; }

    public double? OneWayCostBps { get; init; }

    public double? AnnualBorrowRatePercent { get; init; }

    public int? LotSizeYOverride { get; init; }

    public int? LotSizeXOverride { get; init; }

    public string? MarketProfileId { get; init; }

    public bool StrictPriceBasis { get; init; }

    public HedgeModelOptions? HedgeModel { get; init; }

    public SpreadModelOptions? SpreadModel { get; init; }

    public RegimeMonitorOptions? RegimeMonitor { get; init; }

    public MarketConventionsOptions? MarketConventions { get; init; }

    public OptimalThresholdOptions? OptimalThreshold { get; init; }

    public EgResidualDirectionPolicy EgResidualDirectionPolicy { get; init; } =
        EgResidualDirectionPolicy.ForceYOnX;

    public int? DsrTrialCount { get; init; }

    public double? TrialSharpeVariance { get; init; }

    public ImmutableArray<string> PlaceboPoolSymbols { get; init; } = ImmutableArray<string>.Empty;

    public int? PlaceboIterations { get; init; }

    public ulong? PlaceboSeed { get; init; }

    public RegimeSplitMode RegimeSplitMode { get; init; } = RegimeSplitMode.None;

    public bool IncludeCostSensitivityGrid { get; init; }

    public bool IncludeBreakEvenCost { get; init; }
}

/// <summary>
/// Out-of-sample performance summary for a single walk-forward window.
/// </summary>
public sealed record PairWalkForwardWindowResult(
    int WindowIndex,
    DateOnly FormationStartDate,
    DateOnly FormationEndDate,
    DateOnly TradingStartDate,
    DateOnly TradingEndDate,
    int TotalTrades,
    HonestValue<decimal?> NetTotalPnl,
    HonestValue<double?> NetReturnRatio,
    HonestValue<double?> NetSharpeRatio,
    HonestValue<double?> MaxDrawdownRatio,
    bool WasCarryOverActive,
    bool WasFormationBrokenOnEntry,
    PairBacktestExtendedMetrics? ExtendedMetrics,
    ImmutableArray<string> Warnings);

/// <summary>
/// Deflated Sharpe Ratio (Bailey and Lopez de Prado, 2014) overfitting diagnostic.
/// </summary>
public sealed record DsrResult(
    HonestValue<double?> ObservedDailySharpe,
    HonestValue<double?> BenchmarkSharpeThreshold,
    HonestValue<double?> DeflatedSharpeRatio,
    HonestValue<double?> SampleSkewness,
    HonestValue<double?> SampleExcessKurtosis,
    HonestValue<int?> TrialCount,
    HonestValue<double?> TrialSharpeVariance,
    int ObservationCount);

/// <summary>
/// Deterministic peer-universe placebo control test summary.
/// </summary>
public sealed record PlaceboTestResult(
    HonestValue<double?> ObservedSharpe,
    HonestValue<double?> EmpiricalPValue,
    int RequestedIterations,
    int ValidIterations,
    int UniversePairCount,
    HonestValue<double?> PlaceboMeanSharpe,
    HonestValue<double?> PlaceboStdDevSharpe,
    ulong SeedUsed);

/// <summary>
/// Performance attribution bucket for a single ex-post volatility regime.
/// </summary>
public sealed record VolatilityRegimeBucket(
    string Label,
    int ObservationCount,
    int TradeCount,
    HonestValue<decimal?> NetTotalPnl,
    HonestValue<double?> NetReturnRatio,
    HonestValue<double?> NetSharpeRatio);

/// <summary>
/// Ex-post sub-period volatility regime attribution summary (never used for trading decisions).
/// </summary>
public sealed record VolatilityRegimeDiagnostics(
    RegimeSplitMode Mode,
    HonestValue<double?> LowerTertileThreshold,
    HonestValue<double?> UpperTertileThreshold,
    ImmutableArray<VolatilityRegimeBucket> Buckets,
    HonestValue<string?> StatusReason)
{
    public bool IsExPostOnly => true;
}

/// <summary>
/// Response contract for multi-window causal walk-forward evaluation and overfitting diagnostics.
/// </summary>
public sealed record PairWalkForwardResponse(
    PairCanonicalKey Pair,
    string SymbolY,
    string SymbolX,
    PairWalkForwardWindowMode WindowMode,
    WalkForwardBoundaryPolicyType BoundaryPolicy,
    int WindowCount,
    int TotalTrades,
    HonestValue<decimal?> AggregateGrossTotalPnl,
    HonestValue<decimal?> AggregateNetTotalPnl,
    HonestValue<double?> AggregateNetReturnRatio,
    HonestValue<double?> AggregateNetSharpeRatio,
    HonestValue<double?> AggregateMaxDrawdownRatio,
    HonestValue<double?> WalkForwardEfficiencyRatio,
    PairBacktestExtendedMetrics? ExtendedMetrics,
    HonestValue<decimal?>? BreakEvenOneWayCostBps,
    DsrResult? Dsr,
    PlaceboTestResult? Placebo,
    VolatilityRegimeDiagnostics? VolatilityRegimes,
    ImmutableArray<PairWalkForwardWindowResult> Windows,
    ImmutableArray<string> Warnings);
