using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Backtest.Reporting;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

public enum RebalanceFrequency
{
    Monthly = 0,
    Quarterly = 1,
    Annual = 2
}

public enum RebalanceSortDirection
{
    Ascending = 0,
    Descending = 1
}

public enum RebalanceRankMode
{
    CompetitionRank = 0,
    MidrankPercentile = 1
}

public readonly record struct RebalanceRankPopulation(int KeyIndex, RebalanceSortDirection Direction, int ValidCount);
public readonly record struct RebalanceRankContribution(int KeyIndex, decimal Value, decimal Points, int CompetitionRank, decimal? RawPercentile);
public sealed record RebalanceRankExplanation(string Symbol, int OrdinalRank, decimal SelectionScore, IReadOnlyList<RebalanceRankContribution> Keys);
public sealed record RebalanceRankDetails(RebalanceRankMode Mode, int CandidateCount, int AllKeysValidCount,
    IReadOnlyList<RebalanceRankPopulation> Keys, IReadOnlyList<RebalanceRankExplanation> Selected);

public enum RebalanceShortfallMode { KeepCash, RedistributeSelected }
public readonly record struct RebalancePolicy(RebalanceShortfallMode ShortfallMode, int BufferRanks);
public enum RebalanceSelectionReason { RankSelected, RetainedWithinBuffer, NoRecentBar, FilteredOut, MissingRankValue, OutsideSelection }
public enum RebalanceQuantityReason { NotSelected, NonPositiveReference, BudgetAtOrBelowFee, WholeSharesZero, WholeShares }
public enum RebalanceOrderSide { Sell, Buy, None }
public enum RebalanceExecutionStatus { Filled, PartialCash, StaleLiquidation, DeferredNoBar, DeferredNonPositivePrice,
    DroppedNoBar, DroppedNonPositivePrice, SkippedCash, RoundedToZero, NoChange }

public sealed record RebalanceHeldPosition(string Symbol, decimal Quantity, DateOnly CloseDate, decimal Close, decimal MarketValue);
public sealed record RebalanceBefore(decimal Cash, decimal MarketValue, decimal Equity, IReadOnlyList<RebalanceHeldPosition> Positions);
public sealed record RebalanceTarget(string Symbol, RebalanceSelectionReason SelectionReason, int? OrdinalRank, decimal TargetWeight,
    DateOnly? ReferenceDate, decimal? ReferenceClose, decimal TargetQuantity, decimal HeldQuantity, RebalanceQuantityReason QuantityReason);
public sealed record RebalanceExecution(DateOnly EvaluationId, string Symbol, RebalanceOrderSide Side, RebalanceExecutionStatus Status,
    decimal RequestedQuantity, decimal FilledQuantity, DateOnly? FillDate, DateOnly? ReferenceDate, decimal? ReferencePrice,
    decimal? FillPrice, decimal FixedFee, decimal PerUnitRate, decimal UnitFee, decimal Commission, decimal SlippageImpact, decimal CashDelta);
public sealed record RebalanceCosts(decimal FixedFees, decimal UnitFees, decimal Commissions, decimal SlippageImpact);
public sealed record RebalanceValuedPosition(string Symbol, decimal Quantity, DateOnly CloseDate, decimal Close, decimal MarketValue, decimal? Weight);
public sealed record RebalanceReconciled(DateOnly Date, decimal Cash, decimal MarketValue, decimal Equity, decimal? CashWeight,
    string? RatioReason, IReadOnlyList<RebalanceValuedPosition> Positions);
public sealed record RebalancePolicyDetails(DateOnly EvaluationId, string WeightMode, RebalanceShortfallMode ShortfallMode, int BufferRanks,
    int RequestedCount, int SelectedCount, decimal TargetCashWeight, RebalanceBefore Before, IReadOnlyList<RebalanceTarget> Targets,
    IReadOnlyList<RebalanceExecution> Executions, RebalanceCosts Costs, RebalanceReconciled Reconciled);

public enum RebalanceEquityCurveGranularity
{
    None = 0,
    Weekly = 1,
    Monthly = 2
}

public static class RebalanceBacktestWarnings
{
    public const string SurvivorshipBias = "SURVIVORSHIP_BIAS";
    public const string DividendsExcluded = "DIVIDENDS_EXCLUDED";
    public const string DelistedOrStale = "DELISTED_OR_STALE";
}

public sealed record RebalanceRankKey(
    ScreenerIndicatorSideConfig Side,
    RebalanceSortDirection Direction);

public sealed record RebalanceAccountSettings(
    decimal InitialCapital,
    decimal CommissionFlat = 0m,
    decimal CommissionPerUnit = 0m,
    decimal SlippageRatio = 0m);

public sealed record RebalanceBacktestRequest(
    IReadOnlyList<string> Symbols,
    IScreeningCondition? Filter,
    IReadOnlyList<RebalanceRankKey> RankBy,
    int Holdings,
    RebalanceFrequency Frequency,
    int Month,
    DateOnly StartDate,
    DateOnly EndDate,
    RebalanceAccountSettings Account,
    RebalanceEquityCurveGranularity EquityCurveGranularity = RebalanceEquityCurveGranularity.None,
    int MaxReturnedRebalances = int.MaxValue,
    int MaxEvaluationDates = int.MaxValue)
{
    public RebalanceRankMode RankMode { get; init; }
    public bool IncludeRankDetails { get; init; }
    public RebalancePolicy Policy { get; init; }
    public bool IncludePolicyDetails { get; init; }
    // An adapter can impose a provable capacity for optional evidence; it never truncates a successful row.
    public int MaxReturnedPolicyEntries { get; init; } = int.MaxValue;
}

public readonly record struct RebalanceDroppedCounts(
    int NoRecentBarCount,
    int FilteredOutCount,
    int MissingRankValueCount,
    int NoExecutionBarSellDeferredCount,
    int NoExecutionBarBuyDroppedCount,
    int InsufficientCashBuySkippedCount,
    int DelistedLiquidatedCount);

public sealed record RebalanceSelectedEntry(
    string Symbol,
    decimal Score,
    decimal TargetQuantity)
{
    public decimal? SelectionScore { get; init; }
}

public sealed record RebalanceEventSummary(
    DateOnly EvaluationDate,
    IReadOnlyList<RebalanceSelectedEntry> Selected,
    RebalanceDroppedCounts DroppedCounts,
    decimal Turnover,
    IReadOnlyList<string> DelistedSymbols)
{
    public RebalanceRankDetails? RankDetails { get; init; }
    public RebalancePolicyDetails? PolicyDetails { get; init; }
}

public sealed record RebalanceBacktestResult(
    DateOnly StartDate,
    DateOnly EndDate,
    int UniverseCount,
    int EvaluationDatesCount,
    int TotalRebalanceRows,
    bool RebalanceRowsTruncated,
    IReadOnlyList<RebalanceEventSummary> Rebalances,
    decimal InitialCapital,
    decimal FinalEquity,
    MetricValue TotalReturn,
    MetricValue Cagr,
    MetricValue MaxDrawdown,
    MetricValue AnnualizedSharpe,
    ImmutableArray<PeriodicReturn> YearlyReturns,
    ImmutableArray<EquityCurvePoint> EquityCurve,
    IReadOnlyList<string> Warnings);

/// <summary>An already held symbol has no usable terminal close for its required liquidation.</summary>
public sealed class RebalanceDelistingDataException : InvalidOperationException
{
    internal const string Missing = "MISSING_DELISTING_CLOSE";
    internal const string Invalid = "INVALID_DELISTING_CLOSE";

    internal RebalanceDelistingDataException(string reason, string symbol, DateOnly evaluationDate, DateOnly? lastStoredDate)
        : base(reason)
    {
        Reason = reason;
        Symbol = symbol;
        EvaluationDate = evaluationDate;
        LastStoredDate = lastStoredDate;
    }

    public string Reason { get; }
    public string Symbol { get; }
    public DateOnly EvaluationDate { get; }
    public DateOnly? LastStoredDate { get; }
}

public sealed class RebalancePolicyEvidenceLimitException : InvalidOperationException
{
    public RebalancePolicyEvidenceLimitException() : base("Complete policy evidence exceeds the output budget.") { }
}

/// <summary>
/// Thrown when the rebalance universe mixes multiple metadata currencies.
/// </summary>
public sealed class RebalanceCurrencyMismatchException : ArgumentException
{
    public IReadOnlyList<string> Currencies { get; }

    public RebalanceCurrencyMismatchException(IReadOnlyList<string> currencies, string? paramName = null)
        : base($"Universe symbols mix metadata currencies: {string.Join(", ", currencies)}.", paramName)
    {
        Currencies = currencies;
    }
}

/// <summary>
/// Thrown when the trading calendar in <c>[startDate, endDate]</c> contains no eligible rebalance evaluation date.
/// </summary>
public sealed class RebalanceInsufficientDataException : InvalidOperationException
{
    public RebalanceInsufficientDataException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Thrown when the number of evaluation dates in <c>[startDate, endDate]</c> exceeds <see cref="RebalanceBacktestRequest.MaxEvaluationDates"/>.
/// </summary>
public sealed class RebalanceEvaluationDatesExceededException : InvalidOperationException
{
    public int ActualCount { get; }
    public int MaxCount { get; }

    public RebalanceEvaluationDatesExceededException(int actualCount, int maxCount)
        : base($"Evaluation date count {actualCount} exceeds the configured maximum of {maxCount}.")
    {
        ActualCount = actualCount;
        MaxCount = maxCount;
    }
}
