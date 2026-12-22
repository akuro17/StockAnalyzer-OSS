#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Execution modes supported by Phase 2B multivariate statistical arbitrage and post-hoc portfolio netting.
/// </summary>
public enum MultivariateStatArbMode
{
    Johansen,
    PcaEigenportfolio,
    FactorResidualRegression,
    PortfolioNetting,
}

/// <summary>
/// Input matrix construction mode for PCA eigenportfolio decomposition.
/// </summary>
public enum PcaMatrixMode
{
    Correlation,
    Covariance,
}

/// <summary>
/// Pair leg specification used as input to post-hoc multi-pair portfolio netting diagnostics.
/// </summary>
public sealed record NettingPairLegSpec(
    string SymbolY,
    string SymbolX,
    decimal AllocatedGrossCapital);

/// <summary>
/// Immutable request contract for Phase 2B multivariate statistical arbitrage analysis.
/// </summary>
public sealed record MultivariateStatArbRequest
{
    public required MultivariateStatArbMode Mode { get; init; }

    public ImmutableArray<string> Symbols { get; init; } = ImmutableArray<string>.Empty;

    public ImmutableArray<string> FactorSymbols { get; init; } = ImmutableArray<string>.Empty;

    public ImmutableArray<NettingPairLegSpec> NettingPairs { get; init; } = ImmutableArray<NettingPairLegSpec>.Empty;

    public DateOnly? StartDate { get; init; }

    public DateOnly? EndDate { get; init; }

    public int LookbackDays { get; init; } = PairTradingDefaults.DefaultFormationLookbackDays;

    public int JohansenDetOrder { get; init; } = PairTradingDefaults.JohansenDeterministicOrder;

    public int JohansenArDiffLags { get; init; } = PairTradingDefaults.DefaultJohansenArDiffLags;

    public PcaMatrixMode PcaMode { get; init; } = PcaMatrixMode.Correlation;

    public int? PcaTopComponents { get; init; }

    public int? MaxPcaAssetsOverride { get; init; }

    public int? MaxJohansenAssetsOverride { get; init; }

    public double MarginRateRatio { get; init; } = 0.30;

    public double? AnnualBorrowRatePercent { get; init; }

    public string? MarketProfileId { get; init; }

    public bool StrictPriceBasis { get; init; }

    public double EntryZ { get; init; } = PairTradingDefaults.DefaultEntryZ;

    public double ExitZ { get; init; } = PairTradingDefaults.DefaultExitZ;

    public double StopZ { get; init; } = PairTradingDefaults.DefaultStopZ;

    public double BiasZ { get; init; } = PairTradingDefaults.DefaultBiasZ;

    public int ZScoreWindow { get; init; } = PairTradingDefaults.DefaultZScoreWindow;

    public int CooldownTradingDays { get; init; } = PairTradingDefaults.DefaultCooldownTradingDays;

    public int MaxHoldingTradingDays { get; init; } = PairTradingDefaults.DefaultMaxHoldingTradingDays;

    public double? OneWayCostBps { get; init; }

    public HedgeModelOptions? HedgeModel { get; init; }

    public SpreadModelOptions? SpreadModel { get; init; }

    public MarketConventionsOptions? MarketConventions { get; init; }
}

/// <summary>
/// Per-rank hypothesis row returned by multivariate Johansen cointegration analysis.
/// </summary>
public sealed record MultivariateJohansenEigenResult(
    int RankHypothesis,
    HonestValue<double?> Eigenvalue,
    HonestValue<double?> TraceStatistic,
    double TraceCriticalValue90,
    double TraceCriticalValue95,
    double TraceCriticalValue99,
    HonestValue<double?> MaxEigenStatistic,
    double MaxEigenCriticalValue90,
    double MaxEigenCriticalValue95,
    double MaxEigenCriticalValue99,
    ImmutableArray<double> CointegratingVectorL1,
    ImmutableArray<double> AdjustmentSpeeds);

/// <summary>
/// Result of multivariate Johansen VECM cointegration testing for 2 to 10 assets.
/// </summary>
public sealed record MultivariateJohansenResult(
    ImmutableArray<string> Symbols,
    int AssetCount,
    int TotalObservations,
    int EffectiveSampleSize,
    int DetOrder,
    int ArDiffLags,
    int MinRequiredObservations,
    HonestValue<int?> TraceRank95,
    HonestValue<int?> MaxEigenRank95,
    HonestValue<int?> ConsensusRank95,
    ImmutableArray<MultivariateJohansenEigenResult> EigenResults,
    ImmutableArray<string> Warnings);

/// <summary>
/// Single principal component eigenportfolio entry. <see cref="RawEigenvectorL2"/> is sign-canonicalized
/// so its largest-magnitude element is strictly positive; <see cref="PortfolioWeightsL1"/> is L1-normalized
/// while preserving the exact sign orientation of <see cref="RawEigenvectorL2"/> (for both
/// <see cref="PcaMatrixMode.Correlation"/> where weights are scaled by <c>1 / sigma</c> and
/// <see cref="PcaMatrixMode.Covariance"/>).
/// </summary>
public sealed record PcaComponentResult(
    int ComponentIndex,
    double Eigenvalue,
    double ExplainedVarianceRatio,
    ImmutableArray<double> RawEigenvectorL2,
    ImmutableArray<double> PortfolioWeightsL1);

/// <summary>
/// Result of PCA eigenportfolio decomposition over a multi-asset return panel.
/// </summary>
public sealed record PcaEigenportfolioResult(
    ImmutableArray<string> Symbols,
    int AssetCount,
    int ReturnObservationCount,
    PcaMatrixMode Mode,
    int TopComponents,
    HonestValue<double?> TotalVariance,
    ImmutableArray<double> AssetStdDevs,
    ImmutableArray<double> AllEigenvalues,
    ImmutableArray<double> AllExplainedVarianceRatios,
    ImmutableArray<PcaComponentResult> Components,
    bool HasNearDegenerateEigenvalue,
    ImmutableArray<int> NearDegeneratePairIndices,
    ImmutableArray<string> Warnings);

/// <summary>
/// Per-asset result of ETF factor residual regression and cumulative-residual OU s-score estimation.
/// </summary>
public sealed record FactorResidualAssetResult(
    string Symbol,
    int ReturnObservationCount,
    int FactorCount,
    HonestValue<double?> ConditionNumber,
    HonestValue<double?> Alpha,
    ImmutableArray<double> FactorBetas,
    HonestValue<double?> ResidualStdDev,
    HonestValue<double?> LastCumulativeSpread,
    OuHalfLifeResult? OuDiagnostics,
    ImmutableArray<double> CumulativeSpreadSeries);

/// <summary>
/// Result of multi-asset ETF factor residual regression with explicit factor tickers (1 &lt;= K &lt;= 5).
/// </summary>
public sealed record FactorResidualRegressionResult(
    ImmutableArray<string> Symbols,
    ImmutableArray<string> FactorSymbols,
    int ReturnObservationCount,
    ImmutableArray<FactorResidualAssetResult> AssetResults,
    ImmutableArray<string> Warnings);

/// <summary>
/// Per-pair standalone summary contributing to post-hoc multi-pair portfolio netting diagnostics.
/// </summary>
public sealed record NettingPairContribution(
    PairCanonicalKey Pair,
    string SymbolY,
    string SymbolX,
    int TradeCount,
    HonestValue<decimal?> AverageGrossNotional,
    HonestValue<decimal?> StandaloneBorrowCost);

/// <summary>
/// Post-hoc multi-pair netting and borrow/margin compression diagnostics.
/// Always carries <see cref="IsPostHocEstimateOnly"/> = <c>true</c>.
/// </summary>
public sealed record PortfolioNettingResult(
    int PairCount,
    int UnionTradingDays,
    HonestValue<decimal?> AverageGrossNotional,
    HonestValue<decimal?> AverageNetNotional,
    HonestValue<double?> GrossToNetCompressionRatio,
    HonestValue<double?> Margin30PercentCompressionRatio,
    HonestValue<decimal?> StandaloneTotalBorrowCost,
    HonestValue<decimal?> NettedTotalBorrowCost,
    HonestValue<decimal?> EstimatedBorrowCostSavings,
    ImmutableArray<NettingPairContribution> PairContributions,
    ImmutableArray<string> Warnings)
{
    public bool IsPostHocEstimateOnly { get; init; } = true;
}

/// <summary>
/// Top-level immutable response contract for Phase 2B multivariate statistical arbitrage analysis.
/// </summary>
public sealed record MultivariateStatArbResponse(
    MultivariateStatArbMode Mode,
    DateOnly? AsOfDate,
    string? Currency,
    int CommonObservationCount,
    MultivariateJohansenResult? Johansen,
    PcaEigenportfolioResult? Pca,
    FactorResidualRegressionResult? FactorResidual,
    PortfolioNettingResult? PortfolioNetting,
    ImmutableArray<string> Warnings);
