using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;

namespace StockAnalyzer.Core.Services.Fundamentals;

public sealed record FiledMetricDefinition(
    string Key,
    bool AllowedInFinancialServices);

/// <summary>
/// Pure <see langword="decimal"/>-only derived metrics calculator for point-in-time fundamentals (Spec Section 6 &amp; 7).
/// Implements U-4 (Financial Services restriction), U-11=B (shareholder yield without debt flows),
/// U-13 (consecutive dividend years), U-24 (zero substitution), and explicit missing/error reasons.
/// </summary>
public static class FiledMetricsCalculator
{
    public const string FinancialServicesSector = "Financial Services";
    public const int MaxPriceStalenessCalendarDays = 10;
    public const int MaxFiscalOffset = 100;

    private static readonly HashSet<string> FinancialServicesAllowedMetrics = new(StringComparer.Ordinal)
    {
        "FiledMarketCap",
        "FiledPriceToBook",
        "FiledPe3yAvg",
        "FiledEpsGrowth10y",
        "FiledConsecutiveProfitYears",
        "FiledConsecutiveDividendYears"
    };

    private static readonly IReadOnlyList<FiledMetricDefinition> Definitions = Array.AsReadOnly(
    [
        new FiledMetricDefinition("FiledMarketCap", AllowedInFinancialServices: true),
        new FiledMetricDefinition("FiledEnterpriseValue", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledWorkingCapital", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledCurrentRatio", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledLongTermDebtTotal", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledNcav", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledMarketCapToNcav", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledGrossProfitability", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledReturnOnCapital", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledEarningsYieldEv", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledAcquirersMultiple", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledRoce", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledInterestCoverage", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledInterestBurden", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledFreeCashFlow", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledOwnerEarnings", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledShareholderYield", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledPriceToBook", AllowedInFinancialServices: true),
        new FiledMetricDefinition("FiledPe3yAvg", AllowedInFinancialServices: true),
        new FiledMetricDefinition("FiledEpsGrowth10y", AllowedInFinancialServices: true),
        new FiledMetricDefinition("FiledConsecutiveProfitYears", AllowedInFinancialServices: true),
        new FiledMetricDefinition("FiledConsecutiveDividendYears", AllowedInFinancialServices: true),
        new FiledMetricDefinition("FiledFScore", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledFScoreSignals", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledAltmanZ", AllowedInFinancialServices: false),
        new FiledMetricDefinition("FiledBeneishM", AllowedInFinancialServices: false)
    ]);

    private static readonly IReadOnlyDictionary<string, FiledMetricDefinition> ByKey = BuildByKey();

    public static IReadOnlyList<FiledMetricDefinition> AllDefinitions => Definitions;

    public static bool IsDerivedMetric(string? key)
        => !string.IsNullOrEmpty(key) && ByKey.ContainsKey(key);

    public static bool IsFinancialServices(TickerMetadata? metadata)
        => metadata is { } m && string.Equals(m.Sector?.Trim(), FinancialServicesSector, StringComparison.OrdinalIgnoreCase);

    public static bool IsAllowedInSector(string metricKey, TickerMetadata? metadata)
        => !IsFinancialServices(metadata) || FinancialServicesAllowedMetrics.Contains(metricKey);

    public static FiledValue EvaluateMetric(
        IReadOnlyList<FiledFact> facts,
        DateOnly asOfDate,
        string metricKey,
        int fiscalOffset = 0,
        SplitDividendHistory? splitDividendHistory = null,
        TickerMetadata? metadata = null,
        int staleDays = PointInTimeResolver.DefaultStaleDays,
        bool hasStore = true)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentException.ThrowIfNullOrWhiteSpace(metricKey);
        ArgumentOutOfRangeException.ThrowIfNegative(fiscalOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fiscalOffset, MaxFiscalOffset);
        ArgumentOutOfRangeException.ThrowIfNegative(staleDays);

        var context = PointInTimeResolver.Prepare(facts, asOfDate, staleDays, hasStore);
        return EvaluateMetric(context, metricKey, fiscalOffset, splitDividendHistory, metadata);
    }

    public static FiledValue EvaluateMetric(
        PointInTimeContext context,
        string metricKey,
        int fiscalOffset = 0,
        SplitDividendHistory? splitDividendHistory = null,
        TickerMetadata? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(metricKey);
        ArgumentOutOfRangeException.ThrowIfNegative(fiscalOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fiscalOffset, MaxFiscalOffset);

        if (!ByKey.ContainsKey(metricKey))
        {
            throw new ArgumentException($"Unknown derived fundamental metric '{metricKey}'.", nameof(metricKey));
        }

        if (!IsAllowedInSector(metricKey, metadata))
        {
            return FiledValue.Missing(FiledReason.NotApplicableSector);
        }

        SplitDividendHistory history = splitDividendHistory ?? SplitDividendHistory.Missing;

        try
        {
            return metricKey switch
            {
                "FiledMarketCap" => ComputeMarketCap(context, fiscalOffset, history, metadata),
                "FiledEnterpriseValue" => ComputeEnterpriseValue(context, fiscalOffset, history, metadata),
                "FiledWorkingCapital" => ComputeWorkingCapital(context, fiscalOffset),
                "FiledCurrentRatio" => ComputeCurrentRatio(context, fiscalOffset),
                "FiledLongTermDebtTotal" => ComputeLongTermDebtTotal(context, fiscalOffset),
                "FiledNcav" => ComputeNcav(context, fiscalOffset),
                "FiledMarketCapToNcav" => ComputeMarketCapToNcav(context, fiscalOffset, history, metadata),
                "FiledGrossProfitability" => ComputeGrossProfitability(context, fiscalOffset),
                "FiledReturnOnCapital" => ComputeReturnOnCapital(context, fiscalOffset),
                "FiledEarningsYieldEv" => ComputeEarningsYieldEv(context, fiscalOffset, history, metadata),
                "FiledAcquirersMultiple" => ComputeAcquirersMultiple(context, fiscalOffset, history, metadata),
                "FiledRoce" => ComputeRoce(context, fiscalOffset),
                "FiledInterestCoverage" => ComputeInterestCoverage(context, fiscalOffset),
                "FiledInterestBurden" => ComputeInterestBurden(context, fiscalOffset),
                "FiledFreeCashFlow" => ComputeFreeCashFlow(context, fiscalOffset),
                "FiledOwnerEarnings" => ComputeOwnerEarnings(context, fiscalOffset),
                "FiledShareholderYield" => ComputeShareholderYield(context, fiscalOffset, history, metadata),
                "FiledPriceToBook" => ComputePriceToBook(context, fiscalOffset, history, metadata),
                "FiledPe3yAvg" => ComputePe3yAvg(context, fiscalOffset, history, metadata),
                "FiledEpsGrowth10y" => ComputeEpsGrowth10y(context, fiscalOffset, history),
                "FiledConsecutiveProfitYears" => ComputeConsecutiveProfitYears(context, fiscalOffset),
                "FiledConsecutiveDividendYears" => ComputeConsecutiveDividendYears(history, context.AsOfDate),
                "FiledFScore" => ComputeFScore(context, fiscalOffset, history, returnSignalsCount: false),
                "FiledFScoreSignals" => ComputeFScore(context, fiscalOffset, history, returnSignalsCount: true),
                "FiledAltmanZ" => ComputeAltmanZ(context, fiscalOffset, history, metadata),
                "FiledBeneishM" => ComputeBeneishM(context, fiscalOffset),
                _ => throw new ArgumentException($"Unknown derived fundamental metric '{metricKey}'.", nameof(metricKey))
            };
        }
        catch (OverflowException)
        {
            return FiledValue.Missing(FiledReason.Overflow);
        }
    }

    public static FiledValue ComputeSplitFactorAfter(SplitDividendHistory history, DateOnly basisDate)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!history.Exists || !history.IsReadable || history.Rows.Count == 0)
        {
            return FiledValue.Missing(FiledReason.SplitHistoryIncomplete);
        }

        IReadOnlyList<SplitDividendRow> rows = history.Rows;
        if (rows[0].Date > basisDate)
        {
            return FiledValue.Missing(FiledReason.SplitHistoryIncomplete);
        }

        int lo = 0;
        int hi = rows.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (rows[mid].Date <= basisDate)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        decimal factor = 1m;
        try
        {
            for (int i = lo; i < rows.Count; i++)
            {
                SplitDividendRow row = rows[i];
                if (!row.StockSplits.HasValue)
                {
                    return FiledValue.Missing(FiledReason.SplitHistoryIncomplete);
                }

                if (row.StockSplits.Value > 0m)
                {
                    factor *= row.StockSplits.Value;
                }
            }

            return FiledValue.Of(factor);
        }
        catch (OverflowException)
        {
            return FiledValue.Missing(FiledReason.Overflow);
        }
    }

    public static FiledValue ComputeCloseAsOf(SplitDividendHistory history, DateOnly asOfDate)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!history.Exists || !history.IsReadable || history.Rows.Count == 0)
        {
            return FiledValue.Missing(FiledReason.NoPriceAsOf);
        }

        IReadOnlyList<SplitDividendRow> rows = history.Rows;
        int lo = 0;
        int hi = rows.Count;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            if (rows[mid].Date <= asOfDate)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        for (int i = lo - 1; i >= 0; i--)
        {
            SplitDividendRow row = rows[i];
            if (asOfDate.DayNumber - row.Date.DayNumber > MaxPriceStalenessCalendarDays)
            {
                return FiledValue.Missing(FiledReason.NoPriceAsOf);
            }

            if (!row.Close.HasValue)
            {
                continue;
            }

            return FiledValue.Of(row.Close.Value);
        }

        return FiledValue.Missing(FiledReason.NoPriceAsOf);
    }

    public static FiledValue ComputeConsecutiveDividendYears(SplitDividendHistory history, DateOnly asOfDate)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (!history.Exists || !history.IsReadable || history.Rows.Count == 0)
        {
            return FiledValue.Missing(FiledReason.NoPriceAsOf);
        }

        IReadOnlyList<SplitDividendRow> rows = history.Rows;
        DateOnly firstStoredDate = rows[0].Date;

        var rowsByYear = new Dictionary<int, (bool HasNullDividend, decimal Sum)>();
        try
        {
            for (int i = 0; i < rows.Count; i++)
            {
                SplitDividendRow row = rows[i];
                int y = row.Date.Year;
                rowsByYear.TryGetValue(y, out var state);
                if (!row.Dividends.HasValue)
                {
                    state.HasNullDividend = true;
                }
                else
                {
                    state.Sum += row.Dividends.Value;
                }

                rowsByYear[y] = state;
            }
        }
        catch (OverflowException)
        {
            return FiledValue.Missing(FiledReason.Overflow);
        }

        int count = 0;
        for (int year = asOfDate.Year - 1; year >= 1; year--)
        {
            var jan10 = new DateOnly(year, 1, 10);
            if (firstStoredDate > jan10 || !rowsByYear.TryGetValue(year, out var yearState))
            {
                return count == 0
                    ? FiledValue.Missing(FiledReason.DividendHistoryIncomplete)
                    : FiledValue.Of(count, isLowerBound: true);
            }

            if (yearState.HasNullDividend)
            {
                return FiledValue.Missing(FiledReason.DividendHistoryIncomplete);
            }

            if (yearState.Sum > 0m)
            {
                count++;
                continue;
            }

            return FiledValue.Of(count);
        }

        return FiledValue.Of(count);
    }

    private static FiledValue ComputeMarketCap(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledFactResolution assets = context.Resolve(PointInTimeResolver.TotalAssetsItemKey, k);
        if (assets.Value.Reason != FiledReason.None)
        {
            return assets.Value;
        }

        if (!HasMetadataCurrency(metadata))
        {
            return FiledValue.Missing(FiledReason.MissingMetadataCurrency);
        }

        if (!MatchesMetadataCurrency(assets.Fact!.Value.Unit, metadata!.Value))
        {
            return FiledValue.Missing(FiledReason.CurrencyMismatch);
        }

        FiledValue shares = ComputeSharesOutstanding(context, k, history);
        if (shares.Reason != FiledReason.None)
        {
            return shares;
        }

        FiledValue close = ComputeCloseAsOf(history, context.AsOfDate);
        if (close.Reason != FiledReason.None)
        {
            return close;
        }

        decimal? mcap = FundamentalsCalculator.TryMultiply(close.Value!.Value, shares.Value!.Value);
        return mcap.HasValue
            ? FiledValue.Of(mcap.Value, shares.AssumedZero)
            : FiledValue.Missing(FiledReason.Overflow);
    }

    private static FiledValue ComputeEnterpriseValue(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue mcap = ComputeMarketCap(context, k, history, metadata);
        if (mcap.Reason != FiledReason.None) return mcap;

        string? currency = null;
        FiledValue totalDebt = ComputeTotalDebt(context, k, metadata, ref currency);
        if (totalDebt.Reason != FiledReason.None) return totalDebt;

        FiledValue nci = ResolveLiabilityZeroSubstituted(context, "NoncontrollingInterests", k, metadata, ref currency);
        if (nci.Reason != FiledReason.None) return nci;

        FiledValue cash = ResolveMoneyWithOptionalCurrencyCheck(context, "CashAndEquivalents", k, metadata);
        if (cash.Reason != FiledReason.None) return cash;

        decimal ev = mcap.Value!.Value + totalDebt.Value!.Value + nci.Value!.Value - cash.Value!.Value;
        return FiledValue.Of(ev, mcap.AssumedZero || totalDebt.AssumedZero || nci.AssumedZero);
    }

    private static FiledValue ComputeWorkingCapital(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ca = ResolveMonetaryFact(context, "CurrentAssets", k, ref currency);
        if (ca.Reason != FiledReason.None) return ca;

        FiledValue cl = ResolveMonetaryFact(context, "CurrentLiabilities", k, ref currency);
        if (cl.Reason != FiledReason.None) return cl;

        return FiledValue.Of(ca.Value!.Value - cl.Value!.Value);
    }

    private static FiledValue ComputeCurrentRatio(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ca = ResolveMonetaryFact(context, "CurrentAssets", k, ref currency);
        if (ca.Reason != FiledReason.None) return ca;

        FiledValue cl = ResolveMonetaryFact(context, "CurrentLiabilities", k, ref currency);
        if (cl.Reason != FiledReason.None) return cl;

        return DividePositive(ca.Value!.Value, cl.Value!.Value);
    }

    private static FiledValue ComputeLongTermDebtTotal(PointInTimeContext context, int k)
    {
        string? currency = null;
        return ComputeLongTermDebt(context, k, metadata: null, ref currency);
    }

    private static FiledValue ComputeNcav(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ca = ResolveMonetaryFact(context, "CurrentAssets", k, ref currency);
        if (ca.Reason != FiledReason.None) return ca;

        FiledValue tl = ResolveMonetaryFact(context, "TotalLiabilities", k, ref currency);
        if (tl.Reason != FiledReason.None) return tl;

        return FiledValue.Of(ca.Value!.Value - tl.Value!.Value);
    }

    private static FiledValue ComputeMarketCapToNcav(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue mcap = ComputeMarketCap(context, k, history, metadata);
        if (mcap.Reason != FiledReason.None) return mcap;

        FiledValue ca = ResolveMoneyWithOptionalCurrencyCheck(context, "CurrentAssets", k, metadata);
        if (ca.Reason != FiledReason.None) return ca;

        FiledValue tl = ResolveMoneyWithOptionalCurrencyCheck(context, "TotalLiabilities", k, metadata);
        if (tl.Reason != FiledReason.None) return tl;

        decimal ncav = ca.Value!.Value - tl.Value!.Value;
        return DividePositive(mcap.Value!.Value, ncav, mcap.AssumedZero);
    }

    private static FiledValue ComputeGrossProfitability(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue gp = ResolveMonetaryFact(context, "GrossProfit", k, ref currency);
        if (gp.Reason != FiledReason.None) return gp;

        FiledValue ta = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, k, ref currency);
        if (ta.Reason != FiledReason.None) return ta;

        return DividePercentPositive(gp.Value!.Value, ta.Value!.Value);
    }

    private static FiledValue ComputeReturnOnCapital(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ebit = ResolveMonetaryFact(context, "OperatingIncome", k, ref currency);
        if (ebit.Reason != FiledReason.None) return ebit;

        FiledValue ca = ResolveMonetaryFact(context, "CurrentAssets", k, ref currency);
        if (ca.Reason != FiledReason.None) return ca;

        FiledValue cash = ResolveMonetaryFact(context, "CashAndEquivalents", k, ref currency);
        if (cash.Reason != FiledReason.None) return cash;

        FiledValue cl = ResolveMonetaryFact(context, "CurrentLiabilities", k, ref currency);
        if (cl.Reason != FiledReason.None) return cl;

        FiledValue std = ResolveLiabilityZeroSubstituted(context, "ShortTermDebt", k, metadata: null, ref currency);
        if (std.Reason != FiledReason.None) return std;

        FiledValue cpltd = ResolveLiabilityZeroSubstituted(context, "CurrentPortionLongTermDebt", k, metadata: null, ref currency);
        if (cpltd.Reason != FiledReason.None) return cpltd;

        FiledValue ppe = ResolveMonetaryFact(context, "PropertyPlantEquipmentNet", k, ref currency);
        if (ppe.Reason != FiledReason.None) return ppe;

        decimal nwcRaw = (ca.Value!.Value - cash.Value!.Value) - (cl.Value!.Value - std.Value!.Value - cpltd.Value!.Value);
        decimal nwc = Math.Max(0m, nwcRaw);
        decimal capital = nwc + ppe.Value!.Value;
        return DividePercentPositive(ebit.Value!.Value, capital, std.AssumedZero || cpltd.AssumedZero);
    }

    private static FiledValue ComputeEarningsYieldEv(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue ebit = ResolveMoneyWithOptionalCurrencyCheck(context, "OperatingIncome", k, metadata);
        if (ebit.Reason != FiledReason.None) return ebit;

        FiledValue ev = ComputeEnterpriseValue(context, k, history, metadata);
        if (ev.Reason != FiledReason.None) return ev;

        return DividePercentPositive(ebit.Value!.Value, ev.Value!.Value, ev.AssumedZero);
    }

    private static FiledValue ComputeAcquirersMultiple(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue ev = ComputeEnterpriseValue(context, k, history, metadata);
        if (ev.Reason != FiledReason.None) return ev;

        FiledValue ebit = ResolveMoneyWithOptionalCurrencyCheck(context, "OperatingIncome", k, metadata);
        if (ebit.Reason != FiledReason.None) return ebit;

        return DividePositive(ev.Value!.Value, ebit.Value!.Value, ev.AssumedZero);
    }

    private static FiledValue ComputeRoce(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ebit = ResolveMonetaryFact(context, "OperatingIncome", k, ref currency);
        if (ebit.Reason != FiledReason.None) return ebit;

        FiledValue ta = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, k, ref currency);
        if (ta.Reason != FiledReason.None) return ta;

        FiledValue cl = ResolveMonetaryFact(context, "CurrentLiabilities", k, ref currency);
        if (cl.Reason != FiledReason.None) return cl;

        return DividePercentPositive(ebit.Value!.Value, ta.Value!.Value - cl.Value!.Value);
    }

    private static FiledValue ComputeInterestCoverage(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ebit = ResolveMonetaryFact(context, "OperatingIncome", k, ref currency);
        if (ebit.Reason != FiledReason.None) return ebit;

        FiledValue interest = ResolveMonetaryFact(context, "InterestExpense", k, ref currency);
        if (interest.Reason != FiledReason.None) return interest;

        return DividePositive(ebit.Value!.Value, interest.Value!.Value);
    }

    private static FiledValue ComputeInterestBurden(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue interest = ResolveMonetaryFact(context, "InterestExpense", k, ref currency);
        if (interest.Reason != FiledReason.None) return interest;

        FiledValue ebit = ResolveMonetaryFact(context, "OperatingIncome", k, ref currency);
        if (ebit.Reason != FiledReason.None) return ebit;

        if (ebit.Value!.Value <= 0m)
        {
            if (interest.Value!.Value == 0m)
            {
                FiledValue debt = ComputeTotalDebt(context, k, metadata: null, ref currency);
                if (debt.Reason == FiledReason.None && debt.Value!.Value == 0m)
                {
                    return FiledValue.Of(0m, debt.AssumedZero);
                }
            }

            return FiledValue.Missing(FiledReason.NonPositiveDenominator);
        }

        return DividePositive(interest.Value!.Value, ebit.Value!.Value);
    }

    private static FiledValue ComputeFreeCashFlow(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ocf = ResolveMonetaryFact(context, "OperatingCashFlow", k, ref currency);
        if (ocf.Reason != FiledReason.None) return ocf;

        FiledValue capex = ResolveMonetaryFact(context, "CapitalExpenditure", k, ref currency);
        if (capex.Reason != FiledReason.None) return capex;

        return FiledValue.Of(ocf.Value!.Value - capex.Value!.Value);
    }

    private static FiledValue ComputeOwnerEarnings(PointInTimeContext context, int k)
    {
        string? currency = null;
        FiledValue ni = ResolveMonetaryFact(context, "NetIncomeParent", k, ref currency);
        if (ni.Reason != FiledReason.None) return ni;

        FiledValue dep = ResolveMonetaryFact(context, "DepreciationAmortization", k, ref currency);
        if (dep.Reason != FiledReason.None) return dep;

        FiledValue capex = ResolveMonetaryFact(context, "CapitalExpenditure", k, ref currency);
        if (capex.Reason != FiledReason.None) return capex;

        return FiledValue.Of(ni.Value!.Value + dep.Value!.Value - capex.Value!.Value);
    }

    private static FiledValue ComputeShareholderYield(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue div = ResolveFinancingZeroSubstituted(context, "DividendsPaid", k, metadata);
        if (div.Reason != FiledReason.None) return div;

        FiledValue buyback = ResolveFinancingZeroSubstituted(context, "TreasuryStockPurchase", k, metadata);
        if (buyback.Reason != FiledReason.None) return buyback;

        FiledValue issuance = ResolveFinancingZeroSubstituted(context, "StockIssuanceProceeds", k, metadata);
        if (issuance.Reason != FiledReason.None) return issuance;

        FiledValue mcap = ComputeMarketCap(context, k, history, metadata);
        if (mcap.Reason != FiledReason.None) return mcap;

        decimal payout = div.Value!.Value + buyback.Value!.Value - issuance.Value!.Value;
        return DividePercentPositive(
            payout,
            mcap.Value!.Value,
            div.AssumedZero || buyback.AssumedZero || issuance.AssumedZero || mcap.AssumedZero);
    }

    private static FiledValue ComputePriceToBook(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue mcap = ComputeMarketCap(context, k, history, metadata);
        if (mcap.Reason != FiledReason.None) return mcap;

        FiledValue equity = ResolveMoneyWithOptionalCurrencyCheck(context, "ShareholdersEquity", k, metadata);
        if (equity.Reason != FiledReason.None) return equity;

        return DividePositive(mcap.Value!.Value, equity.Value!.Value, mcap.AssumedZero);
    }

    private static FiledValue ComputePe3yAvg(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        if (!context.TryGetFiscalPeriodEnd(k, out _, out FiledReason fyReason))
        {
            return FiledValue.Missing(fyReason);
        }

        FiledValue close = ComputeCloseAsOf(history, context.AsOfDate);
        if (close.Reason != FiledReason.None) return close;

        var eps0 = ResolveEpsAdjusted(context, k, history, metadata, expectedCurrency: null, requireMetadataCurrency: true);
        if (eps0.Value.Reason != FiledReason.None) return eps0.Value;

        var eps1 = ResolveEpsAdjusted(context, k + 1, history, metadata, expectedCurrency: eps0.Currency, requireMetadataCurrency: true);
        if (eps1.Value.Reason != FiledReason.None) return eps1.Value;

        var eps2 = ResolveEpsAdjusted(context, k + 2, history, metadata, expectedCurrency: eps0.Currency, requireMetadataCurrency: true);
        if (eps2.Value.Reason != FiledReason.None) return eps2.Value;

        decimal meanEps = (eps0.Value.Value!.Value + eps1.Value.Value!.Value + eps2.Value.Value!.Value) / 3m;
        return DividePositive(close.Value!.Value, meanEps);
    }

    private static FiledValue ComputeEpsGrowth10y(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history)
    {
        var eps0 = ResolveEpsAdjusted(context, k, history, metadata: null, expectedCurrency: null, requireMetadataCurrency: false);
        if (eps0.Value.Reason != FiledReason.None) return eps0.Value;

        var eps1 = ResolveEpsAdjusted(context, k + 1, history, metadata: null, expectedCurrency: eps0.Currency, requireMetadataCurrency: false);
        if (eps1.Value.Reason != FiledReason.None) return eps1.Value;

        var eps2 = ResolveEpsAdjusted(context, k + 2, history, metadata: null, expectedCurrency: eps0.Currency, requireMetadataCurrency: false);
        if (eps2.Value.Reason != FiledReason.None) return eps2.Value;

        var eps7 = ResolveEpsAdjusted(context, k + 7, history, metadata: null, expectedCurrency: eps0.Currency, requireMetadataCurrency: false);
        if (eps7.Value.Reason != FiledReason.None) return eps7.Value;

        var eps8 = ResolveEpsAdjusted(context, k + 8, history, metadata: null, expectedCurrency: eps0.Currency, requireMetadataCurrency: false);
        if (eps8.Value.Reason != FiledReason.None) return eps8.Value;

        var eps9 = ResolveEpsAdjusted(context, k + 9, history, metadata: null, expectedCurrency: eps0.Currency, requireMetadataCurrency: false);
        if (eps9.Value.Reason != FiledReason.None) return eps9.Value;

        decimal recentMean = (eps0.Value.Value!.Value + eps1.Value.Value!.Value + eps2.Value.Value!.Value) / 3m;
        decimal priorMean = (eps7.Value.Value!.Value + eps8.Value.Value!.Value + eps9.Value.Value!.Value) / 3m;

        if (priorMean <= 0m)
        {
            return FiledValue.Missing(FiledReason.NonPositiveDenominator);
        }

        decimal? ratio = FundamentalsCalculator.TryDivide(recentMean, priorMean);
        if (!ratio.HasValue)
        {
            return FiledValue.Missing(FiledReason.Overflow);
        }

        return FiledValue.Of((ratio.Value - 1m) * 100m);
    }

    private static FiledValue ComputeConsecutiveProfitYears(PointInTimeContext context, int k)
    {
        FiledValue first = context.Resolve("NetIncomeParent", k).Value;
        if (first.Reason != FiledReason.None)
        {
            return first;
        }

        if (first.Value!.Value <= 0m)
        {
            return FiledValue.Of(0m);
        }

        int count = 1;
        for (int j = 1; ; j++)
        {
            FiledValue prior = context.Resolve("NetIncomeParent", k + j).Value;
            if (prior.Reason != FiledReason.None)
            {
                return FiledValue.Of(count, isLowerBound: true);
            }

            if (prior.Value!.Value <= 0m)
            {
                return FiledValue.Of(count);
            }

            count++;
        }
    }

    private static FiledValue ComputeFScore(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        bool returnSignalsCount)
    {
        if (!context.TryGetFiscalPeriodEnd(k, out _, out FiledReason baseReason))
        {
            return FiledValue.Missing(baseReason);
        }

        int t = k;
        int t1 = k + 1;
        int t2 = k + 2;
        string? currency = null;

        FiledValue s1 = ComputeFScoreS1(context, t, t1, ref currency);
        FiledValue s2 = ComputeFScoreS2(context, t, t1, ref currency);
        FiledValue s3 = ComputeFScoreS3(context, t, t1, t2, ref currency);
        FiledValue s4 = ComputeFScoreS4(context, t, ref currency);
        FiledValue s5 = ComputeFScoreS5(context, t, t1, t2, ref currency);
        FiledValue s6 = ComputeFScoreS6(context, t, t1, ref currency);
        FiledValue s7 = ComputeFScoreS7(context, t, t1, history);
        FiledValue s8 = ComputeFScoreS8(context, t, t1, ref currency);
        FiledValue s9 = ComputeFScoreS9(context, t, t1, t2, ref currency);

        FiledValue[] signals = [s1, s2, s3, s4, s5, s6, s7, s8, s9];

        if (returnSignalsCount)
        {
            int computable = 0;
            bool assumedZeroCounted = false;
            for (int i = 0; i < signals.Length; i++)
            {
                if (signals[i].Reason == FiledReason.None)
                {
                    computable++;
                    assumedZeroCounted |= signals[i].AssumedZero;
                }
            }

            return FiledValue.Of(computable, assumedZeroCounted);
        }

        decimal score = 0m;
        bool assumedZero = false;
        for (int i = 0; i < signals.Length; i++)
        {
            if (signals[i].Reason != FiledReason.None)
            {
                return FiledValue.Missing(signals[i].Reason);
            }

            score += signals[i].Value!.Value;
            assumedZero |= signals[i].AssumedZero;
        }

        return FiledValue.Of(score, assumedZero);
    }

    private static FiledValue ComputeFScoreS1(PointInTimeContext context, int t, int t1, ref string? currency)
    {
        FiledValue roaT = ComputeRoa(context, t, t1, ref currency);
        if (roaT.Reason != FiledReason.None) return roaT;
        return FiledValue.Of(roaT.Value!.Value > 0m ? 1m : 0m);
    }

    private static FiledValue ComputeFScoreS2(PointInTimeContext context, int t, int t1, ref string? currency)
    {
        FiledValue ocf = ResolveMonetaryFact(context, "OperatingCashFlow", t, ref currency);
        if (ocf.Reason != FiledReason.None) return ocf;

        FiledValue ta1 = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t1, ref currency);
        if (ta1.Reason != FiledReason.None) return ta1;

        FiledValue ratio = DividePositive(ocf.Value!.Value, ta1.Value!.Value);
        return ratio.Reason != FiledReason.None ? ratio : FiledValue.Of(ratio.Value!.Value > 0m ? 1m : 0m);
    }

    private static FiledValue ComputeFScoreS3(PointInTimeContext context, int t, int t1, int t2, ref string? currency)
    {
        FiledValue roaT = ComputeRoa(context, t, t1, ref currency);
        if (roaT.Reason != FiledReason.None) return roaT;

        FiledValue roaT1 = ComputeRoa(context, t1, t2, ref currency);
        if (roaT1.Reason != FiledReason.None) return roaT1;

        return FiledValue.Of(roaT.Value!.Value > roaT1.Value!.Value ? 1m : 0m);
    }

    private static FiledValue ComputeFScoreS4(PointInTimeContext context, int t, ref string? currency)
    {
        FiledValue ocf = ResolveMonetaryFact(context, "OperatingCashFlow", t, ref currency);
        if (ocf.Reason != FiledReason.None) return ocf;

        FiledValue ni = ResolveMonetaryFact(context, "NetIncomeParent", t, ref currency);
        if (ni.Reason != FiledReason.None) return ni;

        return FiledValue.Of(ocf.Value!.Value > ni.Value!.Value ? 1m : 0m);
    }

    private static FiledValue ComputeFScoreS5(PointInTimeContext context, int t, int t1, int t2, ref string? currency)
    {
        FiledValue ltDebtT = ComputeLongTermDebt(context, t, metadata: null, ref currency);
        if (ltDebtT.Reason != FiledReason.None) return ltDebtT;

        FiledValue taT = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t, ref currency);
        if (taT.Reason != FiledReason.None) return taT;

        FiledValue taT1 = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t1, ref currency);
        if (taT1.Reason != FiledReason.None) return taT1;

        FiledValue ltDebtT1 = ComputeLongTermDebt(context, t1, metadata: null, ref currency);
        if (ltDebtT1.Reason != FiledReason.None) return ltDebtT1;

        FiledValue taT2 = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t2, ref currency);
        if (taT2.Reason != FiledReason.None) return taT2;

        decimal avgT = (taT.Value!.Value + taT1.Value!.Value) / 2m;
        if (avgT <= 0m) return FiledValue.Missing(FiledReason.NonPositiveDenominator);

        decimal avgT1 = (taT1.Value!.Value + taT2.Value!.Value) / 2m;
        if (avgT1 <= 0m) return FiledValue.Missing(FiledReason.NonPositiveDenominator);

        bool assumedZero = ltDebtT.AssumedZero || ltDebtT1.AssumedZero;
        if (ltDebtT.Value!.Value == 0m && ltDebtT1.Value!.Value == 0m)
        {
            return FiledValue.Of(0m, assumedZero);
        }

        FiledValue levT = DividePositive(ltDebtT.Value!.Value, avgT);
        if (levT.Reason != FiledReason.None) return levT;

        FiledValue levT1 = DividePositive(ltDebtT1.Value!.Value, avgT1);
        if (levT1.Reason != FiledReason.None) return levT1;

        return FiledValue.Of(levT.Value!.Value < levT1.Value!.Value ? 1m : 0m, assumedZero);
    }

    private static FiledValue ComputeFScoreS6(PointInTimeContext context, int t, int t1, ref string? currency)
    {
        FiledValue caT = ResolveMonetaryFact(context, "CurrentAssets", t, ref currency);
        if (caT.Reason != FiledReason.None) return caT;

        FiledValue clT = ResolveMonetaryFact(context, "CurrentLiabilities", t, ref currency);
        if (clT.Reason != FiledReason.None) return clT;

        FiledValue crT = DivideNonZero(caT.Value!.Value, clT.Value!.Value);
        if (crT.Reason != FiledReason.None) return crT;

        FiledValue caT1 = ResolveMonetaryFact(context, "CurrentAssets", t1, ref currency);
        if (caT1.Reason != FiledReason.None) return caT1;

        FiledValue clT1 = ResolveMonetaryFact(context, "CurrentLiabilities", t1, ref currency);
        if (clT1.Reason != FiledReason.None) return clT1;

        FiledValue crT1 = DivideNonZero(caT1.Value!.Value, clT1.Value!.Value);
        if (crT1.Reason != FiledReason.None) return crT1;

        return FiledValue.Of(crT.Value!.Value > crT1.Value!.Value ? 1m : 0m);
    }

    private static FiledValue ComputeFScoreS7(PointInTimeContext context, int t, int t1, SplitDividendHistory history)
    {
        FiledValue sharesT = ComputeSharesOutstanding(context, t, history);
        if (sharesT.Reason != FiledReason.None) return sharesT;

        FiledValue sharesT1 = ComputeSharesOutstanding(context, t1, history);
        if (sharesT1.Reason != FiledReason.None) return sharesT1;

        return FiledValue.Of(
            sharesT.Value!.Value <= sharesT1.Value!.Value ? 1m : 0m,
            sharesT.AssumedZero || sharesT1.AssumedZero);
    }

    private static FiledValue ComputeFScoreS8(PointInTimeContext context, int t, int t1, ref string? currency)
    {
        FiledValue gpT = ResolveMonetaryFact(context, "GrossProfit", t, ref currency);
        if (gpT.Reason != FiledReason.None) return gpT;

        FiledValue revT = ResolveMonetaryFact(context, "Revenue", t, ref currency);
        if (revT.Reason != FiledReason.None) return revT;

        FiledValue gmT = DivideNonZero(gpT.Value!.Value, revT.Value!.Value);
        if (gmT.Reason != FiledReason.None) return gmT;

        FiledValue gpT1 = ResolveMonetaryFact(context, "GrossProfit", t1, ref currency);
        if (gpT1.Reason != FiledReason.None) return gpT1;

        FiledValue revT1 = ResolveMonetaryFact(context, "Revenue", t1, ref currency);
        if (revT1.Reason != FiledReason.None) return revT1;

        FiledValue gmT1 = DivideNonZero(gpT1.Value!.Value, revT1.Value!.Value);
        if (gmT1.Reason != FiledReason.None) return gmT1;

        return FiledValue.Of(gmT.Value!.Value > gmT1.Value!.Value ? 1m : 0m);
    }

    private static FiledValue ComputeFScoreS9(PointInTimeContext context, int t, int t1, int t2, ref string? currency)
    {
        FiledValue revT = ResolveMonetaryFact(context, "Revenue", t, ref currency);
        if (revT.Reason != FiledReason.None) return revT;

        FiledValue taT1 = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t1, ref currency);
        if (taT1.Reason != FiledReason.None) return taT1;

        FiledValue turnT = DividePositive(revT.Value!.Value, taT1.Value!.Value);
        if (turnT.Reason != FiledReason.None) return turnT;

        FiledValue revT1 = ResolveMonetaryFact(context, "Revenue", t1, ref currency);
        if (revT1.Reason != FiledReason.None) return revT1;

        FiledValue taT2 = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t2, ref currency);
        if (taT2.Reason != FiledReason.None) return taT2;

        FiledValue turnT1 = DividePositive(revT1.Value!.Value, taT2.Value!.Value);
        if (turnT1.Reason != FiledReason.None) return turnT1;

        return FiledValue.Of(turnT.Value!.Value > turnT1.Value!.Value ? 1m : 0m);
    }

    private static FiledValue ComputeRoa(PointInTimeContext context, int numOffset, int assetOffset, ref string? currency)
    {
        FiledValue ni = ResolveMonetaryFact(context, "NetIncomeParent", numOffset, ref currency);
        if (ni.Reason != FiledReason.None) return ni;

        FiledValue ta = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, assetOffset, ref currency);
        if (ta.Reason != FiledReason.None) return ta;

        return DividePositive(ni.Value!.Value, ta.Value!.Value);
    }

    private static FiledValue ComputeAltmanZ(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata)
    {
        FiledValue ca = ResolveMoneyWithOptionalCurrencyCheck(context, "CurrentAssets", k, metadata);
        if (ca.Reason != FiledReason.None) return ca;

        FiledValue cl = ResolveMoneyWithOptionalCurrencyCheck(context, "CurrentLiabilities", k, metadata);
        if (cl.Reason != FiledReason.None) return cl;

        FiledValue ta = ResolveMoneyWithOptionalCurrencyCheck(context, PointInTimeResolver.TotalAssetsItemKey, k, metadata);
        if (ta.Reason != FiledReason.None) return ta;
        if (ta.Value!.Value <= 0m) return FiledValue.Missing(FiledReason.NonPositiveDenominator);

        FiledValue re = ResolveMoneyWithOptionalCurrencyCheck(context, "RetainedEarnings", k, metadata);
        if (re.Reason != FiledReason.None) return re;

        FiledValue ebit = ResolveMoneyWithOptionalCurrencyCheck(context, "OperatingIncome", k, metadata);
        if (ebit.Reason != FiledReason.None) return ebit;

        FiledValue mcap = ComputeMarketCap(context, k, history, metadata);
        if (mcap.Reason != FiledReason.None) return mcap;

        FiledValue tl = ResolveMoneyWithOptionalCurrencyCheck(context, "TotalLiabilities", k, metadata);
        if (tl.Reason != FiledReason.None) return tl;
        if (tl.Value!.Value <= 0m) return FiledValue.Missing(FiledReason.NonPositiveDenominator);

        FiledValue rev = ResolveMoneyWithOptionalCurrencyCheck(context, "Revenue", k, metadata);
        if (rev.Reason != FiledReason.None) return rev;

        decimal taVal = ta.Value.Value;
        decimal tlVal = tl.Value.Value;
        decimal z =
            1.2m * ((ca.Value!.Value - cl.Value!.Value) / taVal)
            + 1.4m * (re.Value!.Value / taVal)
            + 3.3m * (ebit.Value!.Value / taVal)
            + 0.6m * (mcap.Value!.Value / tlVal)
            + 1.0m * (rev.Value!.Value / taVal);

        return FiledValue.Of(z, mcap.AssumedZero);
    }

    private static FiledValue ComputeBeneishM(PointInTimeContext context, int k)
    {
        int t = k;
        int t1 = k + 1;
        string? currency = null;

        // DSRI = (AR_t/Rev_t) / (AR_t1/Rev_t1)
        FiledValue arT = ResolveMonetaryFact(context, "AccountsReceivable", t, ref currency);
        if (arT.Reason != FiledReason.None) return arT;
        FiledValue revT = ResolveMonetaryFact(context, "Revenue", t, ref currency);
        if (revT.Reason != FiledReason.None) return revT;
        FiledValue arRevT = DivideNonZero(arT.Value!.Value, revT.Value!.Value);
        if (arRevT.Reason != FiledReason.None) return arRevT;

        FiledValue arT1 = ResolveMonetaryFact(context, "AccountsReceivable", t1, ref currency);
        if (arT1.Reason != FiledReason.None) return arT1;
        FiledValue revT1 = ResolveMonetaryFact(context, "Revenue", t1, ref currency);
        if (revT1.Reason != FiledReason.None) return revT1;
        FiledValue arRevT1 = DivideNonZero(arT1.Value!.Value, revT1.Value!.Value);
        if (arRevT1.Reason != FiledReason.None) return arRevT1;

        FiledValue dsri = DivideNonZero(arRevT.Value!.Value, arRevT1.Value!.Value);
        if (dsri.Reason != FiledReason.None) return dsri;

        // GMI = (GP_t1/Rev_t1) / (GP_t/Rev_t)
        FiledValue gpT1 = ResolveMonetaryFact(context, "GrossProfit", t1, ref currency);
        if (gpT1.Reason != FiledReason.None) return gpT1;
        FiledValue gmT1 = DivideNonZero(gpT1.Value!.Value, revT1.Value!.Value);
        if (gmT1.Reason != FiledReason.None) return gmT1;

        FiledValue gpT = ResolveMonetaryFact(context, "GrossProfit", t, ref currency);
        if (gpT.Reason != FiledReason.None) return gpT;
        FiledValue gmT = DivideNonZero(gpT.Value!.Value, revT.Value!.Value);
        if (gmT.Reason != FiledReason.None) return gmT;

        FiledValue gmi = DivideNonZero(gmT1.Value!.Value, gmT.Value!.Value);
        if (gmi.Reason != FiledReason.None) return gmi;

        // AQI = (1 - (CA_t+PPE_t)/TA_t) / (1 - (CA_t1+PPE_t1)/TA_t1)
        FiledValue caT = ResolveMonetaryFact(context, "CurrentAssets", t, ref currency);
        if (caT.Reason != FiledReason.None) return caT;
        FiledValue ppeT = ResolveMonetaryFact(context, "PropertyPlantEquipmentNet", t, ref currency);
        if (ppeT.Reason != FiledReason.None) return ppeT;
        FiledValue taT = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t, ref currency);
        if (taT.Reason != FiledReason.None) return taT;
        FiledValue hardRatioT = DivideNonZero(caT.Value!.Value + ppeT.Value!.Value, taT.Value!.Value);
        if (hardRatioT.Reason != FiledReason.None) return hardRatioT;

        FiledValue caT1 = ResolveMonetaryFact(context, "CurrentAssets", t1, ref currency);
        if (caT1.Reason != FiledReason.None) return caT1;
        FiledValue ppeT1 = ResolveMonetaryFact(context, "PropertyPlantEquipmentNet", t1, ref currency);
        if (ppeT1.Reason != FiledReason.None) return ppeT1;
        FiledValue taT1 = ResolveMonetaryFact(context, PointInTimeResolver.TotalAssetsItemKey, t1, ref currency);
        if (taT1.Reason != FiledReason.None) return taT1;
        FiledValue hardRatioT1 = DivideNonZero(caT1.Value!.Value + ppeT1.Value!.Value, taT1.Value!.Value);
        if (hardRatioT1.Reason != FiledReason.None) return hardRatioT1;

        decimal aqT = 1m - hardRatioT.Value!.Value;
        decimal aqT1 = 1m - hardRatioT1.Value!.Value;
        FiledValue aqi = DivideNonZero(aqT, aqT1);
        if (aqi.Reason != FiledReason.None) return aqi;

        // SGI = Rev_t / Rev_t1
        FiledValue sgi = DivideNonZero(revT.Value!.Value, revT1.Value!.Value);
        if (sgi.Reason != FiledReason.None) return sgi;

        // DEPI = (Dep_t1/(Dep_t1+PPE_t1)) / (Dep_t/(Dep_t+PPE_t))
        FiledValue depT1 = ResolveMonetaryFact(context, "DepreciationAmortization", t1, ref currency);
        if (depT1.Reason != FiledReason.None) return depT1;
        FiledValue depRateT1 = DivideNonZero(depT1.Value!.Value, depT1.Value!.Value + ppeT1.Value!.Value);
        if (depRateT1.Reason != FiledReason.None) return depRateT1;

        FiledValue depT = ResolveMonetaryFact(context, "DepreciationAmortization", t, ref currency);
        if (depT.Reason != FiledReason.None) return depT;
        FiledValue depRateT = DivideNonZero(depT.Value!.Value, depT.Value!.Value + ppeT.Value!.Value);
        if (depRateT.Reason != FiledReason.None) return depRateT;

        FiledValue depi = DivideNonZero(depRateT1.Value!.Value, depRateT.Value!.Value);
        if (depi.Reason != FiledReason.None) return depi;

        // SGAI = (SGA_t/Rev_t) / (SGA_t1/Rev_t1)
        FiledValue sgaT = ResolveMonetaryFact(context, "SellingGeneralAdmin", t, ref currency);
        if (sgaT.Reason != FiledReason.None) return sgaT;
        FiledValue sgaRevT = DivideNonZero(sgaT.Value!.Value, revT.Value!.Value);
        if (sgaRevT.Reason != FiledReason.None) return sgaRevT;

        FiledValue sgaT1 = ResolveMonetaryFact(context, "SellingGeneralAdmin", t1, ref currency);
        if (sgaT1.Reason != FiledReason.None) return sgaT1;
        FiledValue sgaRevT1 = DivideNonZero(sgaT1.Value!.Value, revT1.Value!.Value);
        if (sgaRevT1.Reason != FiledReason.None) return sgaRevT1;

        FiledValue sgai = DivideNonZero(sgaRevT.Value!.Value, sgaRevT1.Value!.Value);
        if (sgai.Reason != FiledReason.None) return sgai;

        // TATA = (NetIncomeParent_t - OperatingCashFlow_t) / TA_t
        FiledValue niT = ResolveMonetaryFact(context, "NetIncomeParent", t, ref currency);
        if (niT.Reason != FiledReason.None) return niT;
        FiledValue ocfT = ResolveMonetaryFact(context, "OperatingCashFlow", t, ref currency);
        if (ocfT.Reason != FiledReason.None) return ocfT;
        FiledValue tata = DivideNonZero(niT.Value!.Value - ocfT.Value!.Value, taT.Value!.Value);
        if (tata.Reason != FiledReason.None) return tata;

        // LVGI = ((LtDebt_t+CL_t)/TA_t) / ((LtDebt_t1+CL_t1)/TA_t1)
        FiledValue ltDebtT = ComputeLongTermDebt(context, t, metadata: null, ref currency);
        if (ltDebtT.Reason != FiledReason.None) return ltDebtT;
        FiledValue clT = ResolveMonetaryFact(context, "CurrentLiabilities", t, ref currency);
        if (clT.Reason != FiledReason.None) return clT;
        FiledValue levT = DivideNonZero(ltDebtT.Value!.Value + clT.Value!.Value, taT.Value!.Value);
        if (levT.Reason != FiledReason.None) return levT;

        FiledValue ltDebtT1 = ComputeLongTermDebt(context, t1, metadata: null, ref currency);
        if (ltDebtT1.Reason != FiledReason.None) return ltDebtT1;
        FiledValue clT1 = ResolveMonetaryFact(context, "CurrentLiabilities", t1, ref currency);
        if (clT1.Reason != FiledReason.None) return clT1;
        FiledValue levT1 = DivideNonZero(ltDebtT1.Value!.Value + clT1.Value!.Value, taT1.Value!.Value);
        if (levT1.Reason != FiledReason.None) return levT1;

        FiledValue lvgi = DivideNonZero(levT.Value!.Value, levT1.Value!.Value);
        if (lvgi.Reason != FiledReason.None) return lvgi;

        decimal m = -4.84m
            + 0.920m * dsri.Value!.Value
            + 0.528m * gmi.Value!.Value
            + 0.404m * aqi.Value!.Value
            + 0.892m * sgi.Value!.Value
            + 0.115m * depi.Value!.Value
            - 0.172m * sgai.Value!.Value
            + 4.679m * tata.Value!.Value
            - 0.327m * lvgi.Value!.Value;

        return FiledValue.Of(m, ltDebtT.AssumedZero || ltDebtT1.AssumedZero);
    }

    private static FiledValue ComputeSharesOutstanding(PointInTimeContext context, int k, SplitDividendHistory history)
    {
        FiledFactResolution issuedRes = context.Resolve("SharesIssued", k);
        if (issuedRes.Value.Reason != FiledReason.None)
        {
            return issuedRes.Value;
        }

        FiledValue issuedFactor = ComputeSplitFactorAfter(history, issuedRes.Fact!.Value.SplitBasisDate);
        if (issuedFactor.Reason != FiledReason.None)
        {
            return issuedFactor;
        }

        decimal? issuedAdj = FundamentalsCalculator.TryMultiply(issuedRes.Value.Value!.Value, issuedFactor.Value!.Value);
        if (!issuedAdj.HasValue)
        {
            return FiledValue.Missing(FiledReason.Overflow);
        }

        FiledFactResolution treasuryRes = context.Resolve("TreasuryShares", k);
        if (treasuryRes.Value.Reason == FiledReason.NotReported)
        {
            return FiledValue.Of(issuedAdj.Value, assumedZero: true);
        }

        if (treasuryRes.Value.Reason != FiledReason.None)
        {
            return treasuryRes.Value;
        }

        FiledValue treasuryFactor = ComputeSplitFactorAfter(history, treasuryRes.Fact!.Value.SplitBasisDate);
        if (treasuryFactor.Reason != FiledReason.None)
        {
            return treasuryFactor;
        }

        decimal? treasuryAdj = FundamentalsCalculator.TryMultiply(treasuryRes.Value.Value!.Value, treasuryFactor.Value!.Value);
        if (!treasuryAdj.HasValue)
        {
            return FiledValue.Missing(FiledReason.Overflow);
        }

        return FiledValue.Of(issuedAdj.Value - treasuryAdj.Value, assumedZero: false);
    }

    private static (FiledValue Value, string Currency) ResolveEpsAdjusted(
        PointInTimeContext context,
        int k,
        SplitDividendHistory history,
        TickerMetadata? metadata,
        string? expectedCurrency,
        bool requireMetadataCurrency = false)
    {
        FiledFactResolution epsRes = context.Resolve("EpsBasic", k);
        if (epsRes.Value.Reason != FiledReason.None)
        {
            return (epsRes.Value, string.Empty);
        }

        string unitCurrency = ExtractCurrencyFromPerShareUnit(epsRes.Fact!.Value.Unit);
        if (requireMetadataCurrency && !HasMetadataCurrency(metadata))
        {
            return (FiledValue.Missing(FiledReason.MissingMetadataCurrency), string.Empty);
        }

        if (HasMetadataCurrency(metadata) && !MatchesMetadataCurrency(unitCurrency, metadata!.Value))
        {
            return (FiledValue.Missing(FiledReason.CurrencyMismatch), string.Empty);
        }

        if (expectedCurrency is not null && !string.Equals(unitCurrency, expectedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            return (FiledValue.Missing(FiledReason.CurrencyMismatch), string.Empty);
        }

        FiledValue factor = ComputeSplitFactorAfter(history, epsRes.Fact!.Value.FiledDate);
        if (factor.Reason != FiledReason.None)
        {
            return (factor, string.Empty);
        }

        decimal? adj = FundamentalsCalculator.TryDivide(epsRes.Value.Value!.Value, factor.Value!.Value);
        if (!adj.HasValue)
        {
            return (FiledValue.Missing(FiledReason.Overflow), string.Empty);
        }

        return (FiledValue.Of(adj.Value), unitCurrency);
    }

    private static FiledValue ResolveMonetaryFact(PointInTimeContext context, string item, int k, ref string? expectedCurrency)
    {
        FiledFactResolution res = context.Resolve(item, k);
        if (res.Value.Reason != FiledReason.None)
        {
            return res.Value;
        }

        string unit = res.Fact!.Value.Unit?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(unit))
        {
            if (string.IsNullOrEmpty(expectedCurrency))
            {
                expectedCurrency = unit;
            }
            else if (!string.Equals(unit, expectedCurrency, StringComparison.OrdinalIgnoreCase))
            {
                return FiledValue.Missing(FiledReason.CurrencyMismatch);
            }
        }

        return res.Value;
    }

    private static FiledValue ComputeTotalDebt(PointInTimeContext context, int k, TickerMetadata? metadata)
    {
        string? currency = null;
        return ComputeTotalDebt(context, k, metadata, ref currency);
    }

    private static FiledValue ComputeTotalDebt(PointInTimeContext context, int k, TickerMetadata? metadata, ref string? expectedCurrency)
    {
        FiledValue std = ResolveLiabilityZeroSubstituted(context, "ShortTermDebt", k, metadata, ref expectedCurrency);
        if (std.Reason != FiledReason.None) return std;

        FiledValue cpltd = ResolveLiabilityZeroSubstituted(context, "CurrentPortionLongTermDebt", k, metadata, ref expectedCurrency);
        if (cpltd.Reason != FiledReason.None) return cpltd;

        FiledValue ltDebt = ComputeLongTermDebt(context, k, metadata, ref expectedCurrency);
        if (ltDebt.Reason != FiledReason.None) return ltDebt;

        return FiledValue.Of(
            std.Value!.Value + cpltd.Value!.Value + ltDebt.Value!.Value,
            std.AssumedZero || cpltd.AssumedZero || ltDebt.AssumedZero);
    }

    private static FiledValue ComputeLongTermDebt(PointInTimeContext context, int k, TickerMetadata? metadata)
    {
        string? currency = null;
        return ComputeLongTermDebt(context, k, metadata, ref currency);
    }

    private static FiledValue ComputeLongTermDebt(PointInTimeContext context, int k, TickerMetadata? metadata, ref string? expectedCurrency)
    {
        FiledValue ltd = ResolveLiabilityZeroSubstituted(context, "LongTermDebt", k, metadata, ref expectedCurrency);
        if (ltd.Reason != FiledReason.None) return ltd;

        FiledValue bonds = ResolveLiabilityZeroSubstituted(context, "BondsPayable", k, metadata, ref expectedCurrency);
        if (bonds.Reason != FiledReason.None) return bonds;

        return FiledValue.Of(
            ltd.Value!.Value + bonds.Value!.Value,
            ltd.AssumedZero || bonds.AssumedZero);
    }

    private static FiledValue ResolveLiabilityZeroSubstituted(
        PointInTimeContext context,
        string item,
        int k,
        TickerMetadata? metadata,
        ref string? expectedCurrency)
        => ResolveZeroSubstituted(context, item, anchorItem: "TotalLiabilities", k, metadata, ref expectedCurrency);

    private static FiledValue ResolveFinancingZeroSubstituted(
        PointInTimeContext context,
        string item,
        int k,
        TickerMetadata? metadata = null)
    {
        string? currency = null;
        return ResolveZeroSubstituted(context, item, anchorItem: "OperatingCashFlow", k, metadata, ref currency);
    }

    private static FiledValue ResolveZeroSubstituted(
        PointInTimeContext context,
        string item,
        string anchorItem,
        int k,
        TickerMetadata? metadata,
        ref string? expectedCurrency)
    {
        FiledFactResolution resolved = context.Resolve(item, k);
        if (resolved.Value.Reason == FiledReason.None)
        {
            if (HasMetadataCurrency(metadata) && !MatchesMetadataCurrency(resolved.Fact!.Value.Unit, metadata!.Value))
            {
                return FiledValue.Missing(FiledReason.CurrencyMismatch);
            }

            string unit = resolved.Fact!.Value.Unit?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(unit))
            {
                if (string.IsNullOrEmpty(expectedCurrency))
                {
                    expectedCurrency = unit;
                }
                else if (!string.Equals(unit, expectedCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    return FiledValue.Missing(FiledReason.CurrencyMismatch);
                }
            }

            return resolved.Value;
        }

        if (resolved.Value.Reason != FiledReason.NotReported)
        {
            return resolved.Value;
        }

        FiledFactResolution anchor = context.Resolve(anchorItem, k);
        if (anchor.Value.Reason == FiledReason.None)
        {
            if (HasMetadataCurrency(metadata) && !MatchesMetadataCurrency(anchor.Fact!.Value.Unit, metadata!.Value))
            {
                return FiledValue.Missing(FiledReason.CurrencyMismatch);
            }

            string anchorUnit = anchor.Fact!.Value.Unit?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(anchorUnit))
            {
                if (string.IsNullOrEmpty(expectedCurrency))
                {
                    expectedCurrency = anchorUnit;
                }
                else if (!string.Equals(anchorUnit, expectedCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    return FiledValue.Missing(FiledReason.CurrencyMismatch);
                }
            }

            return FiledValue.AssumedZeroValue();
        }

        return resolved.Value;
    }

    private static FiledValue ResolveMoneyWithOptionalCurrencyCheck(
        PointInTimeContext context,
        string item,
        int k,
        TickerMetadata? metadata)
    {
        FiledFactResolution res = context.Resolve(item, k);
        if (res.Value.Reason != FiledReason.None)
        {
            return res.Value;
        }

        if (HasMetadataCurrency(metadata) && !MatchesMetadataCurrency(res.Fact!.Value.Unit, metadata!.Value))
        {
            return FiledValue.Missing(FiledReason.CurrencyMismatch);
        }

        return res.Value;
    }

    private static bool HasMetadataCurrency(TickerMetadata? metadata)
        => metadata is { } meta && !string.IsNullOrWhiteSpace(meta.Currency);

    private static bool MatchesMetadataCurrency(string factCurrency, TickerMetadata metadata)
        => !string.IsNullOrWhiteSpace(metadata.Currency)
            && string.Equals(factCurrency.Trim(), metadata.Currency.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string ExtractCurrencyFromPerShareUnit(string unit)
    {
        int slashIdx = unit.IndexOf('/');
        return slashIdx > 0 ? unit[..slashIdx] : unit;
    }

    private static FiledValue DividePositive(decimal numerator, decimal denominator, bool assumedZero = false)
    {
        if (denominator <= 0m)
        {
            return FiledValue.Missing(FiledReason.NonPositiveDenominator);
        }

        decimal? q = FundamentalsCalculator.TryDivide(numerator, denominator);
        return q.HasValue
            ? FiledValue.Of(q.Value, assumedZero)
            : FiledValue.Missing(FiledReason.Overflow);
    }

    private static FiledValue DividePercentPositive(decimal numerator, decimal denominator, bool assumedZero = false)
    {
        if (denominator <= 0m)
        {
            return FiledValue.Missing(FiledReason.NonPositiveDenominator);
        }

        decimal? q = FundamentalsCalculator.TryDividePercent(numerator, denominator);
        return q.HasValue
            ? FiledValue.Of(q.Value, assumedZero)
            : FiledValue.Missing(FiledReason.Overflow);
    }

    private static FiledValue DivideNonZero(decimal numerator, decimal denominator, bool assumedZero = false)
    {
        if (denominator == 0m)
        {
            return FiledValue.Missing(FiledReason.ZeroDivisor);
        }

        decimal? q = FundamentalsCalculator.TryDivide(numerator, denominator);
        return q.HasValue
            ? FiledValue.Of(q.Value, assumedZero)
            : FiledValue.Missing(FiledReason.Overflow);
    }

    private static IReadOnlyDictionary<string, FiledMetricDefinition> BuildByKey()
    {
        var dict = new Dictionary<string, FiledMetricDefinition>(Definitions.Count, StringComparer.Ordinal);
        foreach (var def in Definitions)
        {
            dict.Add(def.Key, def);
        }

        return new ReadOnlyDictionary<string, FiledMetricDefinition>(dict);
    }
}
