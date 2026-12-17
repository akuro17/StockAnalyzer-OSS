#nullable enable

using System;
using System.Collections.Immutable;

namespace StockAnalyzer.Core.Models.PairTrading;

/// <summary>
/// Canonical, order-independent identifier for an unordered pair of distinct ticker symbols.
/// </summary>
public sealed record PairCanonicalKey
{
    private PairCanonicalKey(string symbolA, string symbolB)
    {
        SymbolA = symbolA;
        SymbolB = symbolB;
        PairId = $"{symbolA}__{symbolB}";
    }

    public string SymbolA { get; }

    public string SymbolB { get; }

    public string PairId { get; }

    public static PairCanonicalKey Create(string symbol1, string symbol2)
    {
        if (string.IsNullOrWhiteSpace(symbol1))
        {
            throw new ArgumentException("First symbol must not be null or whitespace.", nameof(symbol1));
        }

        if (string.IsNullOrWhiteSpace(symbol2))
        {
            throw new ArgumentException("Second symbol must not be null or whitespace.", nameof(symbol2));
        }

        EnsureNoControlCharacters(symbol1, nameof(symbol1));
        EnsureNoControlCharacters(symbol2, nameof(symbol2));

        string normalized1 = symbol1.Trim().ToUpperInvariant();
        string normalized2 = symbol2.Trim().ToUpperInvariant();

        ValidateNormalizedSymbol(normalized1, nameof(symbol1));
        ValidateNormalizedSymbol(normalized2, nameof(symbol2));

        if (string.Equals(normalized1, normalized2, StringComparison.Ordinal))
        {
            throw new ArgumentException("Pair symbols must be distinct after normalization.", nameof(symbol2));
        }

        return StringComparer.Ordinal.Compare(normalized1, normalized2) < 0
            ? new PairCanonicalKey(normalized1, normalized2)
            : new PairCanonicalKey(normalized2, normalized1);
    }

    private static void EnsureNoControlCharacters(string raw, string paramName)
    {
        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsControl(raw[i]))
            {
                throw new ArgumentException(
                    "Symbol must not contain control characters.",
                    paramName);
            }
        }
    }

    private static void ValidateNormalizedSymbol(string normalized, string paramName)
    {
        if (normalized.Contains("__", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Symbol must not contain the canonical pair delimiter '__'.",
                paramName);
        }

        for (int i = 0; i < normalized.Length; i++)
        {
            if (char.IsWhiteSpace(normalized[i]))
            {
                throw new ArgumentException(
                    "Symbol must not contain internal whitespace.",
                    paramName);
            }
        }
    }
}

/// <summary>
/// Five-way residual stationarity and cointegration gate classification combining ADF and KPSS.
/// </summary>
public enum CointegrationGateClassification
{
    CointegratedStationary = 0,
    TrendStationary = 1,
    NearUnitRootInconclusive = 2,
    NonStationarySpurious = 3,
    InsufficientData = 4,
}

/// <summary>
/// Regression orientation for bidirectional Engle-Granger cointegration testing.
/// </summary>
public enum EngleGrangerDirection
{
    YOnX = 0,
    XOnY = 1,
}

/// <summary>
/// Active spread position orientation in a two-leg pair trade.
/// </summary>
public enum PairPositionSide
{
    Flat = 0,
    LongYShortX = 1,
    ShortYLongX = 2,
}

/// <summary>
/// Capital denominator basis for pair-trading return and turnover ratios.
/// </summary>
public enum PairCapitalBaseMode
{
    GrossNotional = 0,
    SingleLeg = 1,
    Margin30Percent = 2,
}

/// <summary>
/// Raw daily bar record loaded from local storage prior to dual price reconstruction.
/// </summary>
public readonly record struct PairRawBar(
    DateOnly TradingDate,
    decimal? RawOpen,
    decimal RawHigh,
    decimal RawLow,
    decimal RawClose,
    long Volume,
    decimal? SplitFactor,
    decimal? RawDividend);

/// <summary>
/// Reconstructed daily bar carrying both forward-adjusted signal price and unadjusted accounting prices.
/// </summary>
public readonly record struct DualPriceBar(
    DateOnly TradingDate,
    double ForwardAdjustedClose,
    decimal? RawOpen,
    decimal RawClose,
    decimal RawDividend,
    bool IsObserved)
{
    public decimal SplitFactor { get; init; } = 1m;
}

/// <summary>
/// Two-stage aligned pair dataset separating strict inner-join statistical series from union backtest series.
/// </summary>
public sealed record AlignedPairData(
    PairCanonicalKey Pair,
    string SymbolY,
    string SymbolX,
    ImmutableArray<DualPriceBar> StatisticalBarsY,
    ImmutableArray<DualPriceBar> StatisticalBarsX,
    ImmutableArray<DualPriceBar> BacktestBarsY,
    ImmutableArray<DualPriceBar> BacktestBarsX,
    int InnerJoinCount,
    int UnionCount,
    double MissingRatio,
    int MaxConsecutiveMissingDays);

/// <summary>
/// Pre-cointegration I(1) unit-root check result for a single asset series.
/// </summary>
public sealed record UnitRootPrecheckResult(
    string Symbol,
    bool IsIntegratedOrderOne,
    HonestValue<double?> LevelAdfStatistic,
    HonestValue<double?> LevelAdfPValue,
    HonestValue<double?> DiffAdfStatistic,
    HonestValue<double?> DiffAdfPValue,
    int SelectedLagLevel,
    int SelectedLagDiff,
    int SampleSize);

/// <summary>
/// Single-direction Engle-Granger two-step residual ADF test result.
/// </summary>
public sealed record EngleGrangerDirectionResult(
    EngleGrangerDirection Direction,
    HonestValue<double?> Intercept,
    HonestValue<double?> HedgeRatio,
    HonestValue<double?> AdfStatistic,
    HonestValue<double?> RawPValue,
    HonestValue<double?> CriticalValue5Percent,
    int SelectedLag,
    int SampleSize);

/// <summary>
/// Bidirectional Engle-Granger cointegration test result with Bonferroni correction.
/// </summary>
public sealed record EngleGrangerResult(
    EngleGrangerDirection SelectedDirection,
    EngleGrangerDirectionResult YOnX,
    EngleGrangerDirectionResult XOnY,
    HonestValue<double?> BonferroniPValue,
    bool PassesAtAlpha5Percent);

/// <summary>
/// KPSS stationarity test result using Newey-West long-run variance estimation.
/// </summary>
public sealed record KpssResult(
    HonestValue<double?> Statistic,
    HonestValue<double?> PValue,
    bool IsPValueTruncated,
    int Bandwidth,
    bool RejectsStationarityAt5Percent);

/// <summary>
/// Symmetric 2x2 Total Least Squares (SVD) regression result.
/// </summary>
public sealed record TlsRegressionResult(
    HonestValue<double?> HedgeRatio,
    HonestValue<double?> Intercept,
    HonestValue<double?> ResidualVariance,
    int SampleSize);

/// <summary>
/// Bivariate Johansen VECM cointegration test result.
/// </summary>
public sealed record JohansenResult(
    int ArDiffLags,
    int DeterministicOrder,
    int CointegrationRank95,
    HonestValue<double?> TraceStatRank0,
    HonestValue<double?> TraceCritical95Rank0,
    HonestValue<double?> MaxEigenStatRank0,
    HonestValue<double?> MaxEigenCritical95Rank0,
    HonestValue<double?> Rank1TraceStatistic,
    HonestValue<double?> Rank1MaxEigenStatistic,
    double Rank1TraceCritical95,
    double Rank1MaxEigenCritical95,
    HonestValue<double?> NormalizedHedgeRatio,
    int SampleSize);

/// <summary>
/// Exact Ornstein-Uhlenbeck AR(1) mean-reversion half-life estimation result.
/// </summary>
public sealed record OuHalfLifeResult(
    HonestValue<double?> Phi,
    HonestValue<double?> HalfLifeTradingDays,
    bool IsMeanReverting,
    int SampleSize)
{
    public HonestValue<double?>? Theta { get; init; }

    public HonestValue<double?>? MuOu { get; init; }

    public HonestValue<double?>? SigmaEq { get; init; }

    public HonestValue<double?>? OuSScore { get; init; }
}

/// <summary>
/// Strictly lagged rolling Z-score snapshot evaluated at bar t using only bars [t-W .. t-1].
/// </summary>
public sealed record LaggedZScoreSnapshot(
    DateOnly TradingDate,
    int Window,
    HonestValue<double?> SpreadValue,
    HonestValue<double?> LaggedMean,
    HonestValue<double?> LaggedStdDev,
    HonestValue<double?> ZScore);

/// <summary>
/// OLS-CUSUM structural stability test result on spread residuals.
/// </summary>
public sealed record OlsCusumResult(
    HonestValue<double?> MaxStatistic,
    HonestValue<double?> CriticalValue5Percent,
    HonestValue<double?> PValue,
    bool IsRegimeBroken,
    int SampleSize);

/// <summary>
/// Benjamini-Hochberg FDR multiple-testing adjustment output for one screened pair.
/// </summary>
public sealed record BhFdrResultItem(
    PairCanonicalKey Pair,
    int Rank,
    double RawPValue,
    double AdjustedQValue,
    bool IsSignificant);

/// <summary>
/// Lot-rounded two-leg position sizing calculation in accounting decimal precision.
/// </summary>
public sealed record LotSizingResult(
    int LotSizeY,
    int LotSizeX,
    int SharesY,
    int SharesX,
    decimal AllocatedGrossCapital,
    HonestValue<decimal?> NotionalY,
    HonestValue<decimal?> NotionalX,
    HonestValue<decimal?> NetNotional,
    HonestValue<double?> RoundingTrackingErrorRatio,
    int StepDownCount,
    bool PassedRoundingCheck);

/// <summary>
/// Closed two-leg pair trade record produced by the causal pair backtest engine.
/// </summary>
public sealed record PairTradeRecord(
    int TradeNumber,
    PairPositionSide Side,
    DateOnly EntryDate,
    DateOnly ExitDate,
    int HoldingTradingDays,
    int SharesY,
    int SharesX,
    decimal EntryPriceY,
    decimal EntryPriceX,
    decimal ExitPriceY,
    decimal ExitPriceX,
    decimal GrossPnl,
    decimal TransactionCosts,
    decimal BorrowCosts,
    decimal NetDividends,
    decimal NetPnl,
    string ExitReason)
{
    public int RebalanceCount { get; init; }
}

/// <summary>
/// Single cell of the 3x3 transaction-cost and borrow-rate sensitivity grid.
/// </summary>
public sealed record PairCostSensitivityCell(
    double OneWayCostBps,
    double AnnualBorrowRatePercent,
    HonestValue<decimal?> NetTotalPnl,
    HonestValue<double?> NetReturnRatio,
    HonestValue<double?> NetSharpeRatio);

/// <summary>
/// Request contract for multi-symbol cointegrated pair screening with BH-FDR control.
/// </summary>
public sealed record PairScreenRequest(
    ImmutableArray<string> Symbols,
    DateOnly? AsOfDate,
    int FormationLookbackDays = PairTradingDefaults.DefaultFormationLookbackDays,
    double BhFdrAlpha = PairTradingDefaults.DefaultBhFdrAlpha,
    bool RequireSameSector = true,
    bool StrictPriceBasis = false,
    string? MarketProfileId = null,
    int? MaxReturnedPairs = null)
{
    public MarketConventionsOptions? MarketConventions { get; init; }

    public bool RequireI1Precheck { get; init; }

    public EgResidualDirectionPolicy EgResidualDirectionPolicy { get; init; } =
        EgResidualDirectionPolicy.ForceYOnX;

    public bool IncludeHolmBonferroni { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FrozenByScreenOptions? FrozenByDiagnostics { get; init; }
}

/// <summary>
/// Screened candidate pair summary row.
/// </summary>
public sealed record PairScreenCandidate(
    PairCanonicalKey Pair,
    CointegrationGateClassification GateClassification,
    HonestValue<double?> RawPValue,
    HonestValue<double?> AdjustedQValue,
    HonestValue<double?> HedgeRatioOls,
    HonestValue<double?> HedgeRatioTls,
    HonestValue<double?> OuHalfLifeDays,
    HonestValue<double?> LatestZScore,
    HonestValue<string?> PriceBasisStatus)
{
    public HonestValue<double?>? HolmAdjustedPValue { get; init; }
}

/// <summary>
/// Response contract for cointegrated pair screening.
/// </summary>
public sealed record PairScreenResponse(
    DateOnly AsOfDate,
    int EvaluatedSymbolCount,
    int PreFilterPairCount,
    int EvaluatedPairCount,
    int SignificantPairCount,
    ImmutableArray<PairScreenCandidate> Candidates,
    bool IsTruncated,
    string? ResultHandleId,
    ImmutableDictionary<string, int> ExcludedReasonCounts,
    ImmutableArray<string> Warnings)
{
    public bool IsStoredResultCapped { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FrozenByScreenReport? FrozenBy { get; init; }
}

/// <summary>
/// Request contract for detailed two-symbol pair spread and FSM diagnostics.
/// </summary>
public sealed record PairSpreadAnalysisRequest(
    string SymbolY,
    string SymbolX,
    DateOnly? AsOfDate,
    int FormationLookbackDays = PairTradingDefaults.DefaultFormationLookbackDays,
    int ZScoreWindow = PairTradingDefaults.DefaultZScoreWindow,
    double EntryZ = PairTradingDefaults.DefaultEntryZ,
    double ExitZ = PairTradingDefaults.DefaultExitZ,
    double StopZ = PairTradingDefaults.DefaultStopZ,
    double BiasZ = PairTradingDefaults.DefaultBiasZ,
    decimal AllocatedGrossCapital = PairTradingDefaults.DefaultAllocatedGrossCapital,
    string? MarketProfileId = null,
    int? LotSizeYOverride = null,
    int? LotSizeXOverride = null,
    bool StrictPriceBasis = false)
{
    public HedgeModelOptions? HedgeModel { get; init; }

    public SpreadModelOptions? SpreadModel { get; init; }

    public OptimalThresholdOptions? OptimalThreshold { get; init; }

    public AuxiliaryTestsOptions? AuxiliaryTests { get; init; }

    public EgResidualDirectionPolicy EgResidualDirectionPolicy { get; init; } =
        EgResidualDirectionPolicy.ForceYOnX;

    public int? SpreadSeriesBars { get; init; }
}

/// <summary>
/// Response contract for detailed pair spread diagnostics, FSM status, and sizing estimate.
/// </summary>
public sealed record PairSpreadAnalysisResponse(
    PairCanonicalKey Pair,
    string SymbolY,
    string SymbolX,
    DateOnly AsOfDate,
    HonestValue<string?> Currency,
    HonestValue<string?> SignalPriceBasis,
    HonestValue<string?> AccountingPriceBasis,
    CointegrationGateClassification GateClassification,
    UnitRootPrecheckResult PrecheckY,
    UnitRootPrecheckResult PrecheckX,
    EngleGrangerResult EngleGranger,
    KpssResult Kpss,
    TlsRegressionResult Tls,
    JohansenResult Johansen,
    OuHalfLifeResult OuHalfLife,
    LaggedZScoreSnapshot LatestZScore,
    OlsCusumResult Cusum,
    LotSizingResult PositionSizing,
    PairFsmTransition FsmTransition,
    ImmutableArray<string> Warnings)
{
    public PairAuxiliaryTestsResult? AuxiliaryTests { get; init; }

    public BertramThresholdResult? OptimalThreshold { get; init; }

    public ImmutableArray<PairSpreadSeriesBar> SpreadSeries { get; init; } =
        ImmutableArray<PairSpreadSeriesBar>.Empty;
}

/// <summary>
/// Request contract for causal two-leg pair strategy backtesting.
/// </summary>
public sealed record PairBacktestRequest(
    string SymbolY,
    string SymbolX,
    DateOnly? StartDate,
    DateOnly? EndDate,
    int FormationLookbackDays = PairTradingDefaults.DefaultFormationLookbackDays,
    int TradingPeriodDays = PairTradingDefaults.DefaultTradingPeriodDays,
    int ZScoreWindow = PairTradingDefaults.DefaultZScoreWindow,
    double EntryZ = PairTradingDefaults.DefaultEntryZ,
    double ExitZ = PairTradingDefaults.DefaultExitZ,
    double StopZ = PairTradingDefaults.DefaultStopZ,
    double BiasZ = PairTradingDefaults.DefaultBiasZ,
    int CooldownTradingDays = PairTradingDefaults.DefaultCooldownTradingDays,
    int MaxHoldingTradingDays = PairTradingDefaults.DefaultMaxHoldingTradingDays,
    decimal AllocatedGrossCapital = PairTradingDefaults.DefaultAllocatedGrossCapital,
    PairCapitalBaseMode CapitalBaseMode = PairCapitalBaseMode.GrossNotional,
    double RiskFreeRateAnnualPercent = 0.0,
    double? OneWayCostBps = null,
    double? AnnualBorrowRatePercent = null,
    int? LotSizeYOverride = null,
    int? LotSizeXOverride = null,
    bool IncludeDelayedCloseRobustnessTest = false,
    string? MarketProfileId = null,
    bool StrictPriceBasis = false)
{
    public HedgeModelOptions? HedgeModel { get; init; }

    public SpreadModelOptions? SpreadModel { get; init; }

    public RegimeMonitorOptions? RegimeMonitor { get; init; }

    public MarketConventionsOptions? MarketConventions { get; init; }

    public OptimalThresholdOptions? OptimalThreshold { get; init; }

    public EgResidualDirectionPolicy EgResidualDirectionPolicy { get; init; } =
        EgResidualDirectionPolicy.ForceYOnX;

    public bool IncludeExtendedMetrics { get; init; }

    public bool IncludeBreakEvenCost { get; init; }
}

/// <summary>
/// Response contract for causal two-leg pair strategy backtesting with gross/net separation and cost sensitivity.
/// </summary>
public sealed record PairBacktestResponse(
    PairCanonicalKey Pair,
    string SymbolY,
    string SymbolX,
    DateOnly FormationStartDate,
    DateOnly FormationEndDate,
    DateOnly TradingStartDate,
    DateOnly TradingEndDate,
    decimal AllocatedGrossCapital,
    PairCapitalBaseMode CapitalBaseMode,
    int TotalTrades,
    HonestValue<double?> WinRate,
    HonestValue<decimal?> GrossTotalPnl,
    HonestValue<decimal?> NetTotalPnl,
    HonestValue<double?> GrossReturnRatio,
    HonestValue<double?> NetReturnRatio,
    HonestValue<double?> GrossSharpeRatio,
    HonestValue<double?> NetSharpeRatio,
    HonestValue<double?> GrossSortinoRatio,
    HonestValue<double?> NetSortinoRatio,
    HonestValue<double?> MaxDrawdownRatio,
    HonestValue<double?> ProfitFactor,
    HonestValue<double?> AnnualizedTurnover,
    HonestValue<double?> DelayedCloseNetReturnRatio,
    ImmutableArray<PairTradeRecord> Trades,
    ImmutableArray<PairCostSensitivityCell> CostSensitivityGrid,
    ImmutableArray<string> Warnings)
{
    public PairBacktestExtendedMetrics? ExtendedMetrics { get; init; }

    public HonestValue<decimal?>? BreakEvenOneWayCostBps { get; init; }

    public BertramThresholdResult? OptimalThreshold { get; init; }

    public ImmutableArray<string> RegimeBreakTriggers { get; init; } =
        ImmutableArray<string>.Empty;
}

/// <summary>
/// Request contract for pair risk, market-beta exposure, lot rounding, and unassessed-risk audit.
/// </summary>
public sealed record PairRiskEvaluationRequest(
    string SymbolY,
    string SymbolX,
    string? BenchmarkSymbol,
    DateOnly? AsOfDate,
    int LookbackDays = PairTradingDefaults.DefaultFormationLookbackDays,
    decimal AllocatedGrossCapital = PairTradingDefaults.DefaultAllocatedGrossCapital,
    string? MarketProfileId = null,
    int? LotSizeYOverride = null,
    int? LotSizeXOverride = null,
    bool StrictPriceBasis = false)
{
    public MarketConventionsOptions? MarketConventions { get; init; }

    public double? AnnualBorrowRatePercent { get; init; }

    public int? HoldingDaysAssumption { get; init; }
}

/// <summary>
/// Response contract for pair risk audit including market-beta neutrality and Data Honesty missing-risk disclosures.
/// </summary>
public sealed record PairRiskEvaluationResponse(
    PairCanonicalKey Pair,
    string SymbolY,
    string SymbolX,
    DateOnly AsOfDate,
    HonestValue<string?> BenchmarkSymbol,
    HonestValue<double?> BetaY,
    HonestValue<double?> BetaX,
    HonestValue<double?> NetMarketBetaExposure,
    LotSizingResult LotSizing,
    HonestValue<decimal?> ShortBorrowFeeEstimate,
    HonestValue<string?> EarningsCalendarRisk,
    HonestValue<string?> ShortSaleRestrictionRisk,
    HonestValue<string?> OrderBookLiquidityRisk,
    ImmutableArray<string> Warnings);
