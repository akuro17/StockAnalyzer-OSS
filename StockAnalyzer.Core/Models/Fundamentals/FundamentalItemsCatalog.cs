using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace StockAnalyzer.Core.Models.Fundamentals;

public enum FundamentalItemKind
{
    Instant,
    Duration
}

public enum FundamentalUnitKind
{
    Money,
    Shares,
    PerShare
}

public sealed record FundamentalItemDefinition(
    string Key,
    FundamentalItemKind Kind,
    FundamentalUnitKind UnitKind,
    bool NonNegative,
    bool OutflowPositive);

/// <summary>
/// Canonical point-in-time fundamental item definitions mirrored 1:1 from <c>StockAnalyzer.Python/fundamentals_items.json</c>.
/// </summary>
public static class FundamentalItemsCatalog
{
    public const int ExpectedSchemaVersion = 1;

    private static readonly IReadOnlyList<FundamentalItemDefinition> Items = Array.AsReadOnly(
    [
        new FundamentalItemDefinition("Revenue", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("CostOfRevenue", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("GrossProfit", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("SellingGeneralAdmin", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("OperatingIncome", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("InterestExpense", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("PretaxIncome", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("IncomeTaxExpense", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("NetIncomeParent", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("EpsBasic", FundamentalItemKind.Duration, FundamentalUnitKind.PerShare, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("CashAndEquivalents", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("AccountsReceivable", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("Inventories", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("CurrentAssets", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("PropertyPlantEquipmentNet", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("TotalAssets", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("AccountsPayable", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("ShortTermDebt", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("CurrentPortionLongTermDebt", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("CurrentLiabilities", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("BondsPayable", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("LongTermDebt", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("TotalLiabilities", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("RetainedEarnings", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("NoncontrollingInterests", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("ShareholdersEquity", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("TotalEquity", FundamentalItemKind.Instant, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("SharesIssued", FundamentalItemKind.Instant, FundamentalUnitKind.Shares, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("TreasuryShares", FundamentalItemKind.Instant, FundamentalUnitKind.Shares, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("OperatingCashFlow", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("DepreciationAmortization", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("CapitalExpenditure", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: true),
        new FundamentalItemDefinition("ShortTermDebtNetChange", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: false, OutflowPositive: false),
        new FundamentalItemDefinition("LongTermDebtProceeds", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("LongTermDebtRepayments", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: true),
        new FundamentalItemDefinition("BondProceeds", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false),
        new FundamentalItemDefinition("BondRepayments", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: true),
        new FundamentalItemDefinition("DividendsPaid", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: true),
        new FundamentalItemDefinition("TreasuryStockPurchase", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: true),
        new FundamentalItemDefinition("StockIssuanceProceeds", FundamentalItemKind.Duration, FundamentalUnitKind.Money, NonNegative: true, OutflowPositive: false)
    ]);

    private static readonly IReadOnlyDictionary<string, FundamentalItemDefinition> ByKey = BuildByKey();

    public static IReadOnlyList<FundamentalItemDefinition> All => Items;

    public static bool TryGet(string? key, out FundamentalItemDefinition definition)
    {
        if (string.IsNullOrEmpty(key))
        {
            definition = null!;
            return false;
        }

        return ByKey.TryGetValue(key, out definition!);
    }

    public static bool IsDuration(string key)
        => TryGet(key, out var def) && def.Kind == FundamentalItemKind.Duration;

    private static IReadOnlyDictionary<string, FundamentalItemDefinition> BuildByKey()
    {
        var dict = new Dictionary<string, FundamentalItemDefinition>(Items.Count, StringComparer.Ordinal);
        foreach (var item in Items)
        {
            dict.Add(item.Key, item);
        }

        return new ReadOnlyDictionary<string, FundamentalItemDefinition>(dict);
    }
}
