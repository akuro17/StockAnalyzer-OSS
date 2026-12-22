using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Services.Fundamentals;

namespace StockAnalyzer.Core.Models.Screener;

/// <summary>
/// One point-in-time filed fundamental column exposed to the Screener catalog:
/// either a raw canonical item from <see cref="FundamentalItemsCatalog"/> or a derived metric from <see cref="FiledMetricsCalculator"/>.
/// </summary>
public sealed record ScreenerFiledColumnDefinition(
    string Name,
    string MemberName,
    string SourceKey,
    bool IsDerived,
    string GroupName,
    string Description)
{
    public bool SupportsCrossSectional { get; init; }
}

/// <summary>
/// Single definition table of the 66 point-in-time filed Screener columns (40 raw items + 26 derived metrics).
/// </summary>
public static class ScreenerFiledColumns
{
    public static IReadOnlyList<ScreenerFiledColumnDefinition> All { get; } = Build();

    private static readonly Dictionary<string, ScreenerFiledColumnDefinition> ByName = BuildLookup();

    public static bool TryResolve(ScreenerIndicatorSideConfig? side, out ScreenerFiledColumnDefinition definition)
    {
        definition = null!;
        if (side is not { CategoryType: ScreenerItemCategoryType.Column })
        {
            return false;
        }

        return TryFind(side.CustomDisplayName, out definition)
            || TryFind(side.OutputName, out definition)
            || TryFind(side.DisplayName, out definition);
    }

    public static bool TryFind(string? name, out ScreenerFiledColumnDefinition definition)
    {
        definition = null!;
        return !string.IsNullOrWhiteSpace(name) && ByName.TryGetValue(name.Trim(), out definition!);
    }

    private static IReadOnlyList<ScreenerFiledColumnDefinition> Build()
    {
        var list = new List<ScreenerFiledColumnDefinition>(FundamentalItemsCatalog.All.Count + FiledMetricsCalculator.AllDefinitions.Count);

        foreach (FundamentalItemDefinition item in FundamentalItemsCatalog.All)
        {
            (string displayName, string groupName, string desc) = DescribeRawItem(item);
            list.Add(new ScreenerFiledColumnDefinition(
                Name: displayName,
                MemberName: "Filed" + item.Key,
                SourceKey: item.Key,
                IsDerived: false,
                GroupName: groupName,
                Description: desc));
        }

        foreach (FiledMetricDefinition metric in FiledMetricsCalculator.AllDefinitions)
        {
            (string displayName, string groupName, string desc, bool relative) = DescribeDerivedMetric(metric.Key);
            list.Add(new ScreenerFiledColumnDefinition(
                Name: displayName,
                MemberName: metric.Key,
                SourceKey: metric.Key,
                IsDerived: true,
                GroupName: groupName,
                Description: desc) { SupportsCrossSectional = relative });
        }

        return list.AsReadOnly();
    }

    private static (string Name, string Group, string Description) DescribeRawItem(FundamentalItemDefinition item) => item.Key switch
    {
        "Revenue" => ("Filed Revenue", ScreenerGroupNames.Profitability, "Point-in-time filed revenue (annual duration, no zero substitution)."),
        "CostOfRevenue" => ("Filed Cost of Revenue", ScreenerGroupNames.Profitability, "Point-in-time filed cost of revenue (stored positive)."),
        "GrossProfit" => ("Filed Gross Profit", ScreenerGroupNames.Profitability, "Point-in-time filed gross profit."),
        "SellingGeneralAdmin" => ("Filed Selling General Admin", ScreenerGroupNames.Profitability, "Point-in-time filed selling, general, and administrative expenses (stored positive)."),
        "OperatingIncome" => ("Filed Operating Income", ScreenerGroupNames.Profitability, "Point-in-time filed operating income (EBIT)."),
        "InterestExpense" => ("Filed Interest Expense", ScreenerGroupNames.FinancialHealth, "Point-in-time filed interest expense (stored positive)."),
        "PretaxIncome" => ("Filed Pretax Income", ScreenerGroupNames.Profitability, "Point-in-time filed income before income taxes."),
        "IncomeTaxExpense" => ("Filed Income Tax Expense", ScreenerGroupNames.Profitability, "Point-in-time filed income tax expense."),
        "NetIncomeParent" => ("Filed Net Income Parent", ScreenerGroupNames.Profitability, "Point-in-time filed net income attributable to parent."),
        "EpsBasic" => ("Filed EPS Basic", ScreenerGroupNames.Valuation, "Point-in-time filed basic EPS (raw, unadjusted for subsequent splits)."),
        "CashAndEquivalents" => ("Filed Cash and Equivalents", ScreenerGroupNames.FinancialHealth, "Point-in-time filed cash and cash equivalents."),
        "AccountsReceivable" => ("Filed Accounts Receivable", ScreenerGroupNames.FinancialHealth, "Point-in-time filed accounts receivable."),
        "Inventories" => ("Filed Inventories", ScreenerGroupNames.FinancialHealth, "Point-in-time filed inventories."),
        "CurrentAssets" => ("Filed Current Assets", ScreenerGroupNames.FinancialHealth, "Point-in-time filed total current assets."),
        "PropertyPlantEquipmentNet" => ("Filed Property Plant Equipment Net", ScreenerGroupNames.FinancialHealth, "Point-in-time filed net property, plant, and equipment."),
        "TotalAssets" => ("Filed Total Assets", ScreenerGroupNames.FinancialHealth, "Point-in-time filed total assets (fiscal-year anchor)."),
        "AccountsPayable" => ("Filed Accounts Payable", ScreenerGroupNames.FinancialHealth, "Point-in-time filed accounts payable."),
        "ShortTermDebt" => ("Filed Short-Term Debt", ScreenerGroupNames.FinancialHealth, "Point-in-time filed short-term debt (raw value without zero substitution)."),
        "CurrentPortionLongTermDebt" => ("Filed Current Portion Long-Term Debt", ScreenerGroupNames.FinancialHealth, "Point-in-time filed current portion of long-term debt (raw value without zero substitution)."),
        "CurrentLiabilities" => ("Filed Current Liabilities", ScreenerGroupNames.FinancialHealth, "Point-in-time filed total current liabilities."),
        "BondsPayable" => ("Filed Bonds Payable", ScreenerGroupNames.FinancialHealth, "Point-in-time filed bonds payable (raw value without zero substitution)."),
        "LongTermDebt" => ("Filed Long-Term Debt", ScreenerGroupNames.FinancialHealth, "Point-in-time filed long-term debt (raw value without zero substitution)."),
        "TotalLiabilities" => ("Filed Total Liabilities", ScreenerGroupNames.FinancialHealth, "Point-in-time filed total liabilities."),
        "RetainedEarnings" => ("Filed Retained Earnings", ScreenerGroupNames.FinancialHealth, "Point-in-time filed retained earnings."),
        "NoncontrollingInterests" => ("Filed Noncontrolling Interests", ScreenerGroupNames.FinancialHealth, "Point-in-time filed noncontrolling interests (raw value without zero substitution)."),
        "ShareholdersEquity" => ("Filed Shareholders Equity", ScreenerGroupNames.FinancialHealth, "Point-in-time filed parent shareholders' equity."),
        "TotalEquity" => ("Filed Total Equity", ScreenerGroupNames.FinancialHealth, "Point-in-time filed total equity including noncontrolling interests."),
        "SharesIssued" => ("Filed Shares Issued", ScreenerGroupNames.Basic, "Point-in-time filed issued shares (raw, unadjusted for subsequent splits)."),
        "TreasuryShares" => ("Filed Treasury Shares", ScreenerGroupNames.Basic, "Point-in-time filed treasury shares (raw value without zero substitution)."),
        "OperatingCashFlow" => ("Filed Operating Cash Flow", ScreenerGroupNames.Profitability, "Point-in-time filed operating cash flow."),
        "DepreciationAmortization" => ("Filed Depreciation Amortization", ScreenerGroupNames.Profitability, "Point-in-time filed depreciation and amortization (stored positive)."),
        "CapitalExpenditure" => ("Filed Capital Expenditure", ScreenerGroupNames.Profitability, "Point-in-time filed capital expenditure (stored positive outflow)."),
        "ShortTermDebtNetChange" => ("Filed Short-Term Debt Net Change", ScreenerGroupNames.FinancialHealth, "Point-in-time filed net change in short-term debt."),
        "LongTermDebtProceeds" => ("Filed Long-Term Debt Proceeds", ScreenerGroupNames.FinancialHealth, "Point-in-time filed proceeds from long-term debt."),
        "LongTermDebtRepayments" => ("Filed Long-Term Debt Repayments", ScreenerGroupNames.FinancialHealth, "Point-in-time filed repayments of long-term debt (stored positive outflow)."),
        "BondProceeds" => ("Filed Bond Proceeds", ScreenerGroupNames.FinancialHealth, "Point-in-time filed proceeds from bond issuance."),
        "BondRepayments" => ("Filed Bond Repayments", ScreenerGroupNames.FinancialHealth, "Point-in-time filed bond repayments (stored positive outflow)."),
        "DividendsPaid" => ("Filed Dividends Paid", ScreenerGroupNames.Valuation, "Point-in-time filed cash dividends paid (stored positive outflow, raw without zero substitution)."),
        "TreasuryStockPurchase" => ("Filed Treasury Stock Purchase", ScreenerGroupNames.Valuation, "Point-in-time filed treasury stock purchases (stored positive outflow, raw without zero substitution)."),
        "StockIssuanceProceeds" => ("Filed Stock Issuance Proceeds", ScreenerGroupNames.Valuation, "Point-in-time filed proceeds from stock issuance (raw without zero substitution)."),
        _ => throw new InvalidOperationException($"Unhandled fundamental item key '{item.Key}'.")
    };

    private static (string Name, string Group, string Description, bool Relative) DescribeDerivedMetric(string key) => key switch
    {
        "FiledMarketCap" => ("Filed Market Cap", ScreenerGroupNames.Valuation, "Point-in-time market cap: Close(asOf) * split-adjusted SharesOutstanding.", false),
        "FiledEnterpriseValue" => ("Filed Enterprise Value", ScreenerGroupNames.Valuation, "Point-in-time enterprise value: MarketCap + TotalDebt + NCI - Cash. NotApplicableSector for Financial Services.", false),
        "FiledWorkingCapital" => ("Filed Working Capital", ScreenerGroupNames.FinancialHealth, "Point-in-time working capital: CurrentAssets - CurrentLiabilities. NotApplicableSector for Financial Services.", false),
        "FiledCurrentRatio" => ("Filed Current Ratio", ScreenerGroupNames.FinancialHealth, "Point-in-time current ratio: CurrentAssets / CurrentLiabilities (>0). NotApplicableSector for Financial Services.", true),
        "FiledLongTermDebtTotal" => ("Filed Long-Term Debt Total", ScreenerGroupNames.FinancialHealth, "Point-in-time long-term debt total: LongTermDebt + BondsPayable. NotApplicableSector for Financial Services.", false),
        "FiledNcav" => ("Filed NCAV", ScreenerGroupNames.Valuation, "Point-in-time net current asset value: CurrentAssets - TotalLiabilities. NotApplicableSector for Financial Services.", false),
        "FiledMarketCapToNcav" => ("Filed Market Cap / NCAV", ScreenerGroupNames.Valuation, "Point-in-time MarketCap / NCAV (NCAV > 0). NotApplicableSector for Financial Services.", true),
        "FiledGrossProfitability" => ("Filed Gross Profitability", ScreenerGroupNames.Profitability, "Point-in-time Novy-Marx gross profitability (%): GrossProfit / TotalAssets (>0) * 100. NotApplicableSector for Financial Services.", true),
        "FiledReturnOnCapital" => ("Filed Return on Capital", ScreenerGroupNames.Profitability, "Point-in-time Greenblatt ROC (%): EBIT / (max(0, NWC) + PPE) (>0) * 100. NotApplicableSector for Financial Services.", true),
        "FiledEarningsYieldEv" => ("Filed Earnings Yield (EV)", ScreenerGroupNames.Valuation, "Point-in-time Greenblatt earnings yield (%): EBIT / EV (>0) * 100. NotApplicableSector for Financial Services.", true),
        "FiledAcquirersMultiple" => ("Filed Acquirer's Multiple", ScreenerGroupNames.Valuation, "Point-in-time Acquirer's Multiple: EV / EBIT (>0). NotApplicableSector for Financial Services.", true),
        "FiledRoce" => ("Filed ROCE", ScreenerGroupNames.Profitability, "Point-in-time ROCE (%): EBIT / (TotalAssets - CurrentLiabilities) (>0) * 100. NotApplicableSector for Financial Services.", true),
        "FiledInterestCoverage" => ("Filed Interest Coverage", ScreenerGroupNames.FinancialHealth, "Point-in-time interest coverage: EBIT / InterestExpense (>0). NotApplicableSector for Financial Services.", true),
        "FiledInterestBurden" => ("Filed Interest Burden", ScreenerGroupNames.FinancialHealth, "Point-in-time interest burden: InterestExpense / EBIT (>0), or 0 when debt-free with reported zero interest. NotApplicableSector for Financial Services.", true),
        "FiledFreeCashFlow" => ("Filed Free Cash Flow", ScreenerGroupNames.Profitability, "Point-in-time free cash flow: OperatingCashFlow - CapitalExpenditure. NotApplicableSector for Financial Services.", false),
        "FiledOwnerEarnings" => ("Filed Owner Earnings", ScreenerGroupNames.Profitability, "Point-in-time owner earnings: NetIncomeParent + DepreciationAmortization - CapitalExpenditure. Deducts ALL capital expenditure as a proxy for maintenance capital expenditure. NotApplicableSector for Financial Services.", false),
        "FiledShareholderYield" => ("Filed Shareholder Yield", ScreenerGroupNames.Valuation, "Point-in-time shareholder yield (%): (DividendsPaid + TreasuryStockPurchase - StockIssuanceProceeds) / MarketCap (>0) * 100. NotApplicableSector for Financial Services.", true),
        "FiledPriceToBook" => ("Filed Price / Book", ScreenerGroupNames.Valuation, "Point-in-time price-to-book: MarketCap / ShareholdersEquity (>0).", true),
        "FiledPe3yAvg" => ("Filed P/E (3Y Avg)", ScreenerGroupNames.Valuation, "Point-in-time 3-year average P/E: Close(asOf) / mean(split-adjusted EPS t..t+2) (>0).", true),
        "FiledEpsGrowth10y" => ("Filed EPS Growth (10Y)", ScreenerGroupNames.ManagementGrowth, "Point-in-time 10-year EPS growth (%): (mean(EPS k..k+2) / mean(EPS k+7..k+9) (>0) - 1) * 100.", true),
        "FiledConsecutiveProfitYears" => ("Filed Consecutive Profit Years", ScreenerGroupNames.ManagementGrowth, "Point-in-time consecutive profitable fiscal years starting from offset k while NetIncomeParent > 0.", false),
        "FiledConsecutiveDividendYears" => ("Filed Consecutive Dividend Years", ScreenerGroupNames.ManagementGrowth, "Consecutive completed calendar years with ANY dividend paid (dividends > 0); NOT a count of dividend increases. Ignores fiscalOffset.", false),
        "FiledFScore" => ("Filed F-Score", ScreenerGroupNames.FinancialHealth, "Point-in-time Piotroski F-Score (0..9); null if any of the 9 signals is not computable. NotApplicableSector for Financial Services.", false),
        "FiledFScoreSignals" => ("Filed F-Score Signals", ScreenerGroupNames.FinancialHealth, "Count of computable Piotroski F-Score signals (0..9). NotApplicableSector for Financial Services.", false),
        "FiledAltmanZ" => ("Filed Altman Z", ScreenerGroupNames.FinancialHealth, "Point-in-time Altman Z-Score (1968 manufacturing formula; tends to read low for asset-light or low-turnover non-manufacturers). NotApplicableSector for Financial Services.", false),
        "FiledBeneishM" => ("Filed Beneish M", ScreenerGroupNames.FinancialHealth, "Point-in-time Beneish M-Score earnings manipulation indicator. NotApplicableSector for Financial Services.", false),
        _ => throw new InvalidOperationException($"Unhandled derived metric key '{key}'.")
    };

    private static Dictionary<string, ScreenerFiledColumnDefinition> BuildLookup()
    {
        var lookup = new Dictionary<string, ScreenerFiledColumnDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (ScreenerFiledColumnDefinition def in All)
        {
            lookup.Add(def.Name, def);
            lookup.Add(def.MemberName, def);
        }

        return lookup;
    }
}
