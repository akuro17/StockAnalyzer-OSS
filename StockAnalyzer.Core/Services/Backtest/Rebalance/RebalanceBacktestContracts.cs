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
    int MaxEvaluationDates = int.MaxValue);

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
    decimal TargetQuantity);

public sealed record RebalanceEventSummary(
    DateOnly EvaluationDate,
    IReadOnlyList<RebalanceSelectedEntry> Selected,
    RebalanceDroppedCounts DroppedCounts,
    decimal Turnover,
    IReadOnlyList<string> DelistedSymbols);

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
