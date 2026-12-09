using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services.Fundamentals;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Fundamentals;

public sealed class FiledMetricsCalculatorTests
{
    private static readonly DateOnly AsOf = new(2026, 7, 1);
    private static readonly TickerMetadata NonFinancialUsd = new("TEST", "Test Corp", "US", "Technology", "Software", "USD");
    private static readonly TickerMetadata FinancialUsd = new("BANK", "Bank Corp", "US", "Financial Services", "Banks", "USD");

    private static FiledFact Fact(
        string item,
        decimal value,
        DateOnly periodEnd,
        DateOnly? filedDate = null,
        DateOnly? periodStart = null,
        DateOnly? splitBasisDate = null,
        string unit = "USD",
        string consolidation = "Consolidated")
        => new(
            SchemaVersion: 1,
            MappingVersion: 1,
            Symbol: "TEST",
            Item: item,
            PeriodStart: periodStart ?? (FundamentalItemsCatalog.IsDuration(item) ? periodEnd.AddDays(-364) : null),
            PeriodEnd: periodEnd,
            SplitBasisDate: splitBasisDate ?? (item == "EpsBasic" ? filedDate ?? periodEnd.AddDays(60) : periodEnd),
            Value: value,
            Unit: unit,
            Consolidation: consolidation,
            Standard: "USGAAP",
            Source: "EDGAR",
            DocId: $"DOC-{periodEnd:yyyyMMdd}",
            Form: "10-K",
            Element: "us-gaap:" + item,
            FiledDate: filedDate ?? periodEnd.AddDays(60),
            IngestedAt: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));

    private static void AddFullYearFacts(
        List<FiledFact> list,
        DateOnly periodEnd,
        decimal revenue,
        decimal grossProfit,
        decimal sga,
        decimal operatingIncome,
        decimal interestExpense,
        decimal netIncome,
        decimal eps,
        decimal cash,
        decimal ar,
        decimal ca,
        decimal ppe,
        decimal ta,
        decimal std,
        decimal cpltd,
        decimal cl,
        decimal bonds,
        decimal ltd,
        decimal tl,
        decimal retained,
        decimal nci,
        decimal equity,
        decimal sharesIssued,
        decimal treasuryShares,
        decimal ocf,
        decimal dep,
        decimal capex,
        decimal divPaid,
        decimal buyback,
        decimal stockIssue,
        DateOnly? filedDate = null)
    {
        DateOnly fd = filedDate ?? periodEnd.AddDays(60);
        string epsUnit = "USD/shares";
        list.Add(Fact("Revenue", revenue, periodEnd, fd));
        list.Add(Fact("GrossProfit", grossProfit, periodEnd, fd));
        list.Add(Fact("SellingGeneralAdmin", sga, periodEnd, fd));
        list.Add(Fact("OperatingIncome", operatingIncome, periodEnd, fd));
        list.Add(Fact("InterestExpense", interestExpense, periodEnd, fd));
        list.Add(Fact("NetIncomeParent", netIncome, periodEnd, fd));
        list.Add(Fact("EpsBasic", eps, periodEnd, fd, splitBasisDate: fd, unit: epsUnit));
        list.Add(Fact("CashAndEquivalents", cash, periodEnd, fd));
        list.Add(Fact("AccountsReceivable", ar, periodEnd, fd));
        list.Add(Fact("CurrentAssets", ca, periodEnd, fd));
        list.Add(Fact("PropertyPlantEquipmentNet", ppe, periodEnd, fd));
        list.Add(Fact("TotalAssets", ta, periodEnd, fd));
        list.Add(Fact("ShortTermDebt", std, periodEnd, fd));
        list.Add(Fact("CurrentPortionLongTermDebt", cpltd, periodEnd, fd));
        list.Add(Fact("CurrentLiabilities", cl, periodEnd, fd));
        list.Add(Fact("BondsPayable", bonds, periodEnd, fd));
        list.Add(Fact("LongTermDebt", ltd, periodEnd, fd));
        list.Add(Fact("TotalLiabilities", tl, periodEnd, fd));
        list.Add(Fact("RetainedEarnings", retained, periodEnd, fd));
        list.Add(Fact("NoncontrollingInterests", nci, periodEnd, fd));
        list.Add(Fact("ShareholdersEquity", equity, periodEnd, fd));
        list.Add(Fact("SharesIssued", sharesIssued, periodEnd, fd, consolidation: "Entity", unit: "shares"));
        list.Add(Fact("TreasuryShares", treasuryShares, periodEnd, fd, consolidation: "Entity", unit: "shares"));
        list.Add(Fact("OperatingCashFlow", ocf, periodEnd, fd));
        list.Add(Fact("DepreciationAmortization", dep, periodEnd, fd));
        list.Add(Fact("CapitalExpenditure", capex, periodEnd, fd));
        list.Add(Fact("DividendsPaid", divPaid, periodEnd, fd));
        list.Add(Fact("TreasuryStockPurchase", buyback, periodEnd, fd));
        list.Add(Fact("StockIssuanceProceeds", stockIssue, periodEnd, fd));
    }

    private static SplitDividendHistory CreateDailyHistory(
        DateOnly start,
        DateOnly end,
        decimal closePrice,
        params (DateOnly Date, decimal? Dividends, decimal? Splits, decimal? Close)[] overrides)
    {
        var map = new Dictionary<DateOnly, (decimal? Dividends, decimal? Splits, decimal? Close)>();
        foreach (var o in overrides)
        {
            map[o.Date] = (o.Dividends, o.Splits, o.Close);
        }

        var rows = new List<SplitDividendRow>();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (map.TryGetValue(d, out var ov))
            {
                rows.Add(new SplitDividendRow(d, ov.Dividends, ov.Splits, ov.Close ?? closePrice));
            }
            else
            {
                rows.Add(new SplitDividendRow(d, 0m, 0m, closePrice));
            }
        }

        return new SplitDividendHistory(Exists: true, IsReadable: true, Rows: rows);
    }

    [Fact]
    public void EvaluateAllStandardDerivedMetrics_MatchHandCalculatedValues()
    {
        var fy0 = new DateOnly(2025, 12, 31);
        var fy1 = new DateOnly(2024, 12, 31);
        var fy2 = new DateOnly(2023, 12, 31);
        var facts = new List<FiledFact>();

        AddFullYearFacts(facts, fy0,
            revenue: 1000m, grossProfit: 400m, sga: 150m, operatingIncome: 200m, interestExpense: 20m,
            netIncome: 120m, eps: 12m, cash: 100m, ar: 120m, ca: 500m, ppe: 300m, ta: 1000m,
            std: 30m, cpltd: 20m, cl: 200m, bonds: 50m, ltd: 100m, tl: 450m, retained: 300m, nci: 10m, equity: 540m,
            sharesIssued: 120m, treasuryShares: 20m, ocf: 150m, dep: 50m, capex: 60m,
            divPaid: 40m, buyback: 20m, stockIssue: 10m);

        AddFullYearFacts(facts, fy1,
            revenue: 800m, grossProfit: 300m, sga: 120m, operatingIncome: 150m, interestExpense: 15m,
            netIncome: 80m, eps: 8m, cash: 80m, ar: 100m, ca: 400m, ppe: 280m, ta: 900m,
            std: 20m, cpltd: 20m, cl: 180m, bonds: 60m, ltd: 120m, tl: 440m, retained: 220m, nci: 10m, equity: 450m,
            sharesIssued: 130m, treasuryShares: 20m, ocf: 110m, dep: 40m, capex: 50m,
            divPaid: 30m, buyback: 10m, stockIssue: 5m);

        AddFullYearFacts(facts, fy2,
            revenue: 700m, grossProfit: 250m, sga: 110m, operatingIncome: 120m, interestExpense: 15m,
            netIncome: 60m, eps: 6m, cash: 70m, ar: 90m, ca: 350m, ppe: 260m, ta: 800m,
            std: 20m, cpltd: 20m, cl: 160m, bonds: 60m, ltd: 120m, tl: 420m, retained: 160m, nci: 10m, equity: 370m,
            sharesIssued: 130m, treasuryShares: 20m, ocf: 90m, dep: 35m, capex: 40m,
            divPaid: 25m, buyback: 5m, stockIssue: 5m);

        // Close = 25, SharesOutstanding = 120 - 20 = 100 => MarketCap = 2500
        var history = CreateDailyHistory(
            new DateOnly(2022, 1, 1),
            new DateOnly(2026, 7, 1),
            closePrice: 25m,
            (new DateOnly(2025, 6, 1), 1m, 0m, 25m),
            (new DateOnly(2024, 6, 1), 1m, 0m, 25m),
            (new DateOnly(2023, 6, 1), 1m, 0m, 25m),
            (new DateOnly(2022, 6, 1), 1m, 0m, 25m));

        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        // MarketCap = 25 * 100 = 2500
        Assert.Equal(2500m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCap", 0, history, NonFinancialUsd).Value);
        // TotalDebt = 30 + 20 + 100 + 50 = 200; EV = 2500 + 200 + 10 - 100 = 2610
        Assert.Equal(2610m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledEnterpriseValue", 0, history, NonFinancialUsd).Value);
        // WorkingCapital = 500 - 200 = 300
        Assert.Equal(300m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledWorkingCapital", 0, history, NonFinancialUsd).Value);
        // CurrentRatio = 500 / 200 = 2.5
        Assert.Equal(2.5m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledCurrentRatio", 0, history, NonFinancialUsd).Value);
        // LtDebt = 100 + 50 = 150
        Assert.Equal(150m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledLongTermDebtTotal", 0, history, NonFinancialUsd).Value);
        // NCAV = 500 - 450 = 50
        Assert.Equal(50m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledNcav", 0, history, NonFinancialUsd).Value);
        // MarketCapToNcav = 2500 / 50 = 50
        Assert.Equal(50m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCapToNcav", 0, history, NonFinancialUsd).Value);
        // GrossProfitability = 400 / 1000 * 100 = 40
        Assert.Equal(40m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledGrossProfitability", 0, history, NonFinancialUsd).Value);
        // NWC = max(0, (500 - 100) - (200 - 30 - 20)) = 400 - 150 = 250; ROC = 200 / (250 + 300) * 100 = 200 / 550 * 100
        Assert.Equal((200m / 550m) * 100m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledReturnOnCapital", 0, history, NonFinancialUsd).Value);
        // EarningsYieldEv = 200 / 2610 * 100
        Assert.Equal((200m / 2610m) * 100m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledEarningsYieldEv", 0, history, NonFinancialUsd).Value);
        // AcquirersMultiple = 2610 / 200 = 13.05
        Assert.Equal(13.05m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledAcquirersMultiple", 0, history, NonFinancialUsd).Value);
        // Roce = 200 / (1000 - 200) * 100 = 25
        Assert.Equal(25m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledRoce", 0, history, NonFinancialUsd).Value);
        // InterestCoverage = 200 / 20 = 10
        Assert.Equal(10m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledInterestCoverage", 0, history, NonFinancialUsd).Value);
        // InterestBurden = 20 / 200 = 0.1
        Assert.Equal(0.1m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledInterestBurden", 0, history, NonFinancialUsd).Value);
        // FreeCashFlow = 150 - 60 = 90
        Assert.Equal(90m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledFreeCashFlow", 0, history, NonFinancialUsd).Value);
        // OwnerEarnings = 120 + 50 - 60 = 110
        Assert.Equal(110m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledOwnerEarnings", 0, history, NonFinancialUsd).Value);
        // ShareholderYield (U-11=B) = (40 + 20 - 10) / 2500 * 100 = 50 / 2500 * 100 = 2
        Assert.Equal(2m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledShareholderYield", 0, history, NonFinancialUsd).Value);
        // PriceToBook = 2500 / 540
        Assert.Equal(2500m / 540m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledPriceToBook", 0, history, NonFinancialUsd).Value);
        // Pe3yAvg = 25 / ((12 + 8 + 6) / 3) = 75 / 26
        Assert.Equal(25m / ((12m + 8m + 6m) / 3m), FiledMetricsCalculator.EvaluateMetric(ctx, "FiledPe3yAvg", 0, history, NonFinancialUsd).Value);
        // ConsecutiveProfitYears = 3 (lower bound: only 3 years of history exist)
        var profitYears = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledConsecutiveProfitYears", 0, history, NonFinancialUsd);
        Assert.Equal(3m, profitYears.Value);
        Assert.True(profitYears.IsLowerBound);
        // ConsecutiveDividendYears = 4 (lower bound: history starts at 2022)
        var divYears = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledConsecutiveDividendYears", 0, history, NonFinancialUsd);
        Assert.Equal(4m, divYears.Value);
        Assert.True(divYears.IsLowerBound);
        // FScore:
        // s1: 120/900 > 0 => 1
        // s2: 150/900 > 0 => 1
        // s3: 120/900 (0.1333) > 80/800 (0.10) => 1
        // s4: 150 > 120 => 1
        // s5: 150/950 (0.15789) < 180/850 (0.21176) => 1
        // s6: 500/200 (2.5) > 400/180 (2.222) => 1
        // s7: 100 <= 110 => 1
        // s8: 400/1000 (0.4) > 300/800 (0.375) => 1
        // s9: 1000/900 (1.111) > 800/800 (1.0) => 1
        Assert.Equal(9m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledFScore", 0, history, NonFinancialUsd).Value);
        Assert.Equal(9m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledFScoreSignals", 0, history, NonFinancialUsd).Value);

        // Altman Z = 1.2*(300/1000) + 1.4*(300/1000) + 3.3*(200/1000) + 0.6*(2500/450) + 1.0*(1000/1000)
        decimal expectedZ = 1.2m * 0.3m + 1.4m * 0.3m + 3.3m * 0.2m + 0.6m * (2500m / 450m) + 1.0m * 1.0m;
        Assert.Equal(expectedZ, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledAltmanZ", 0, history, NonFinancialUsd).Value);

        // Beneish M:
        decimal dsri = (120m / 1000m) / (100m / 800m); // 0.12 / 0.125 = 0.96
        decimal gmi = (300m / 800m) / (400m / 1000m); // 0.375 / 0.4 = 0.9375
        decimal aqi = (1m - (500m + 300m) / 1000m) / (1m - (400m + 280m) / 900m); // 0.2 / (220/900)
        decimal sgi = 1000m / 800m; // 1.25
        decimal depi = (40m / (40m + 280m)) / (50m / (50m + 300m)); // (40/320)/(50/350) = 0.125 / (1/7) = 0.875
        decimal sgai = (150m / 1000m) / (120m / 800m); // 0.15 / 0.15 = 1
        decimal tata = (120m - 150m) / 1000m; // -0.03
        decimal lvgi = ((150m + 200m) / 1000m) / ((180m + 180m) / 900m); // 0.35 / 0.4 = 0.875
        decimal expectedM = -4.84m + 0.920m * dsri + 0.528m * gmi + 0.404m * aqi + 0.892m * sgi
            + 0.115m * depi - 0.172m * sgai + 4.679m * tata - 0.327m * lvgi;
        Assert.Equal(expectedM, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledBeneishM", 0, history, NonFinancialUsd).Value);
    }

    [Fact]
    public void FinancialServicesSector_ComputesOnlySixAllowedMetrics()
    {
        var fy0 = new DateOnly(2025, 12, 31);
        var fy1 = new DateOnly(2024, 12, 31);
        var fy2 = new DateOnly(2023, 12, 31);
        var facts = new List<FiledFact>();

        AddFullYearFacts(facts, fy0, 100m, 50m, 20m, 30m, 5m, 20m, 2m, 50m, 10m, 80m, 20m, 500m, 10m, 10m, 40m, 20m, 50m, 400m, 50m, 0m, 100m, 10m, 0m, 30m, 5m, 5m, 5m, 0m, 0m);
        AddFullYearFacts(facts, fy1, 90m, 45m, 18m, 25m, 5m, 15m, 1.5m, 40m, 10m, 70m, 20m, 450m, 10m, 10m, 35m, 20m, 50m, 370m, 40m, 0m, 80m, 10m, 0m, 25m, 5m, 5m, 5m, 0m, 0m);
        AddFullYearFacts(facts, fy2, 80m, 40m, 15m, 20m, 5m, 10m, 1m, 35m, 10m, 65m, 20m, 400m, 10m, 10m, 30m, 20m, 50m, 330m, 30m, 0m, 70m, 10m, 0m, 20m, 5m, 5m, 5m, 0m, 0m);

        var history = CreateDailyHistory(new DateOnly(2024, 1, 1), AsOf, closePrice: 20m);
        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "FiledMarketCap",
            "FiledPriceToBook",
            "FiledPe3yAvg",
            "FiledEpsGrowth10y",
            "FiledConsecutiveProfitYears",
            "FiledConsecutiveDividendYears"
        };

        foreach (var def in FiledMetricsCalculator.AllDefinitions)
        {
            var res = FiledMetricsCalculator.EvaluateMetric(ctx, def.Key, 0, history, FinancialUsd);
            if (!allowed.Contains(def.Key))
            {
                Assert.Null(res.Value);
                Assert.Equal(FiledReason.NotApplicableSector, res.Reason);
            }
            else if (def.Key != "FiledEpsGrowth10y")
            {
                Assert.NotEqual(FiledReason.NotApplicableSector, res.Reason);
            }
        }
    }

    [Fact]
    public void SplitAdjustment_AndCloseStaleness_AndCurrencyMismatch_HandledPerContract()
    {
        var fy0 = new DateOnly(2025, 12, 31);
        var filed0 = new DateOnly(2026, 2, 28);
        var fy1 = new DateOnly(2024, 12, 31);
        var filed1 = new DateOnly(2025, 2, 28);
        var fy2 = new DateOnly(2023, 12, 31);
        var filed2 = new DateOnly(2024, 2, 29);

        var facts = new[]
        {
            Fact("TotalAssets", 1000m, fy0, filed0, unit: "USD"),
            Fact("SharesIssued", 100m, fy0, filed0, consolidation: "Entity", unit: "shares", splitBasisDate: fy0),
            Fact("EpsBasic", 10m, fy0, filed0, unit: "USD/shares", splitBasisDate: filed0),
            Fact("TotalAssets", 900m, fy1, filed1, unit: "USD"),
            Fact("EpsBasic", 8m, fy1, filed1, unit: "USD/shares", splitBasisDate: filed1),
            Fact("TotalAssets", 800m, fy2, filed2, unit: "USD"),
            Fact("EpsBasic", 6m, fy2, filed2, unit: "USD/shares", splitBasisDate: filed2),
        };

        // 2-for-1 split on 2026-04-01 (after fy0 and all filed dates)
        var history = CreateDailyHistory(
            new DateOnly(2023, 12, 1),
            AsOf,
            closePrice: 10m,
            (new DateOnly(2026, 4, 1), 0m, 2m, 10m));

        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        // SharesIssued = 100 * 2 = 200; Treasury absent => AssumedZero; Close = 10 => MarketCap = 2000
        var mcap = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCap", 0, history, NonFinancialUsd);
        Assert.Equal(2000m, mcap.Value);
        Assert.True(mcap.AssumedZero);

        // EpsAdj = (10/2 + 8/2 + 6/2) / 3 = (5 + 4 + 3) / 3 = 4; PE = 10 / 4 = 2.5
        var pe = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledPe3yAvg", 0, history, NonFinancialUsd);
        Assert.Equal(2.5m, pe.Value);

        // Currency mismatch
        var jpyMeta = NonFinancialUsd with { Currency = "JPY" };
        Assert.Equal(FiledReason.CurrencyMismatch, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCap", 0, history, jpyMeta).Reason);

        // Null stock_splits after basis date => SplitHistoryIncomplete
        var brokenSplits = CreateDailyHistory(
            new DateOnly(2023, 12, 1),
            AsOf,
            closePrice: 10m,
            (new DateOnly(2026, 4, 1), 0m, null, 10m));
        Assert.Equal(FiledReason.SplitHistoryIncomplete, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCap", 0, brokenSplits, NonFinancialUsd).Reason);

        // Close older than 10 days => NoPriceAsOf (while 10 days prior succeeds)
        var stalePriceHistory = CreateDailyHistory(new DateOnly(2023, 12, 1), AsOf.AddDays(-11), closePrice: 10m);
        Assert.Equal(FiledReason.NoPriceAsOf, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCap", 0, stalePriceHistory, NonFinancialUsd).Reason);

        var edgePriceHistory = CreateDailyHistory(new DateOnly(2023, 12, 1), AsOf.AddDays(-10), closePrice: 10m);
        // Need split coverage up to AsOf? No, rows end at AsOf-10, all rows > fy0 have non-null stock_splits!
        Assert.Equal(1000m, FiledMetricsCalculator.EvaluateMetric(ctx, "FiledMarketCap", 0, edgePriceHistory, NonFinancialUsd).Value);
    }

    [Fact]
    public void ZeroSubstitutionU24_AndU11BShareholderYield_AndDebtFreeInterestBurden()
    {
        var fy0 = new DateOnly(2025, 12, 31);
        var fd0 = new DateOnly(2026, 2, 28);
        var facts = new[]
        {
            Fact("TotalAssets", 1000m, fy0, fd0),
            Fact("TotalLiabilities", 200m, fy0, fd0),
            Fact("OperatingIncome", -10m, fy0, fd0),
            Fact("InterestExpense", 0m, fy0, fd0),
            Fact("OperatingCashFlow", 100m, fy0, fd0),
            Fact("DividendsPaid", 20m, fy0, fd0),
            // TreasuryStockPurchase and StockIssuanceProceeds omitted => U-24 substitutes 0 when OCF exists
            // ShortTermDebt, CurrentPortionLongTermDebt, BondsPayable, LongTermDebt omitted => U-24 substitutes 0 when TotalLiabilities exists
            Fact("SharesIssued", 100m, fy0, fd0, consolidation: "Entity", unit: "shares"),
        };

        var history = CreateDailyHistory(new DateOnly(2025, 12, 1), AsOf, closePrice: 10m);
        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        // ShareholderYield = (20 + 0 - 0) / 1000 * 100 = 2%, AssumedZero = true
        var sy = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledShareholderYield", 0, history, NonFinancialUsd);
        Assert.Equal(2m, sy.Value);
        Assert.True(sy.AssumedZero);

        // Debt-free company with reported zero interest and non-positive EBIT => 0
        var burden = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledInterestBurden", 0, history, NonFinancialUsd);
        Assert.Equal(0m, burden.Value);
        Assert.True(burden.AssumedZero);
    }

    [Fact]
    public void ConsecutiveDividendYears_EnforcesOrder1Then2Then3()
    {
        var asOf = new DateOnly(2026, 6, 1);

        // History starts 2023-02-01 (> 2023-01-10) and has a null dividend in 2023:
        // Step (1) stops at 2023 with n=2 (2025, 2024) BEFORE reaching step (2)'s null check in 2023!
        var historyStartsLate = new SplitDividendHistory(true, true, new[]
        {
            new SplitDividendRow(new DateOnly(2023, 2, 1), null, 0m, 10m),
            new SplitDividendRow(new DateOnly(2024, 6, 1), 1m, 0m, 10m),
            new SplitDividendRow(new DateOnly(2025, 6, 1), 1m, 0m, 10m),
            new SplitDividendRow(new DateOnly(2026, 5, 1), null, 0m, 10m), // year Y ignored
        });
        var historyStartsLateResult = FiledMetricsCalculator.ComputeConsecutiveDividendYears(historyStartsLate, asOf);
        Assert.Equal(2m, historyStartsLateResult.Value);
        Assert.True(historyStartsLateResult.IsLowerBound);

        // Zero covered complete years (< 1 full calendar year): count == 0 at truncation -> DividendHistoryIncomplete (missing, not lower-bound 0).
        var historyLessThanOneFullYear = new SplitDividendHistory(true, true, new[]
        {
            new SplitDividendRow(new DateOnly(2025, 3, 1), 1m, 0m, 10m),
            new SplitDividendRow(new DateOnly(2026, 5, 1), 1m, 0m, 10m),
        });
        var zeroTruncated = FiledMetricsCalculator.ComputeConsecutiveDividendYears(historyLessThanOneFullYear, asOf);
        Assert.Null(zeroTruncated.Value);
        Assert.Equal(FiledReason.DividendHistoryIncomplete, zeroTruncated.Reason);
        Assert.False(zeroTruncated.IsLowerBound);

        // Covered earlier year explicitly has 0 dividend -> exact count (IsLowerBound == false).
        var historyWithZeroBreak = CreateDailyHistory(
            new DateOnly(2023, 1, 1),
            asOf,
            closePrice: 10m,
            (new DateOnly(2025, 6, 1), 1m, 0m, 10m),
            (new DateOnly(2024, 6, 1), 1m, 0m, 10m));
        var exactDiv = FiledMetricsCalculator.ComputeConsecutiveDividendYears(historyWithZeroBreak, asOf);
        Assert.Equal(2m, exactDiv.Value);
        Assert.False(exactDiv.IsLowerBound);

        // History starts 2023-01-10 (<= 2023-01-10) and has a null dividend in 2023 => DividendHistoryIncomplete!
        var historyWithNullInCoveredYear = new SplitDividendHistory(true, true, new[]
        {
            new SplitDividendRow(new DateOnly(2023, 1, 10), null, 0m, 10m),
            new SplitDividendRow(new DateOnly(2024, 6, 1), 1m, 0m, 10m),
            new SplitDividendRow(new DateOnly(2025, 6, 1), 1m, 0m, 10m),
        });
        var incomplete = FiledMetricsCalculator.ComputeConsecutiveDividendYears(historyWithNullInCoveredYear, asOf);
        Assert.Null(incomplete.Value);
        Assert.Equal(FiledReason.DividendHistoryIncomplete, incomplete.Reason);

        // No daily file => NoPriceAsOf
        Assert.Equal(FiledReason.NoPriceAsOf, FiledMetricsCalculator.ComputeConsecutiveDividendYears(SplitDividendHistory.Missing, asOf).Reason);
    }

    [Fact]
    public void EpsGrowth10y_AndFScoreSignalsPartial_AndOverflow_HandledCorrectly()
    {
        var facts = new List<FiledFact>();
        for (int i = 0; i < 10; i++)
        {
            var fy = new DateOnly(2025 - i, 12, 31);
            var fd = fy.AddDays(60);
            decimal eps = i <= 2 ? 20m : 10m; // recent mean 20, prior mean 10 => +100%
            facts.Add(Fact("TotalAssets", 1000m, fy, fd));
            facts.Add(Fact("EpsBasic", eps, fy, fd, unit: "USD/shares", splitBasisDate: fd));
        }

        var history = CreateDailyHistory(new DateOnly(2016, 1, 1), AsOf, closePrice: 100m);
        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        var growth = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledEpsGrowth10y", 0, history, NonFinancialUsd);
        Assert.Equal(100m, growth.Value);

        // FScore missing OperatingCashFlow => FiledFScore null (NotReported), FiledFScoreSignals reports computable subset (s1, s3, s5, s6, s7, s8, s9 -> only s7 computable here since only TotalAssets + EpsBasic!)
        var fScore = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledFScore", 0, history, NonFinancialUsd);
        Assert.Null(fScore.Value);
        Assert.Equal(FiledReason.NotReported, fScore.Reason);

        var signals = FiledMetricsCalculator.EvaluateMetric(ctx, "FiledFScoreSignals", 0, history, NonFinancialUsd);
        Assert.Equal(0m, signals.Value);
        Assert.Equal(FiledReason.None, signals.Reason);

        // Overflow guard: huge SharesIssued * Close
        var overflowFacts = new[]
        {
            Fact("TotalAssets", 1000m, new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 28)),
            Fact("SharesIssued", 1_000_000_000_000_000_000_000m, new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 28), consolidation: "Entity", unit: "shares"),
        };
        var hugeHistory = CreateDailyHistory(new DateOnly(2025, 12, 1), AsOf, closePrice: 1_000_000_000_000m);
        var overflowRes = FiledMetricsCalculator.EvaluateMetric(overflowFacts, AsOf, "FiledMarketCap", 0, hugeHistory, NonFinancialUsd);
        Assert.Null(overflowRes.Value);
        Assert.Equal(FiledReason.Overflow, overflowRes.Reason);
    }

    [Fact]
    public void Jp10YearHybrid_Profile1MinimumVsProfile2FullFScore_AndSourceFiledDateSplitInvariance()
    {
        var jpyMeta = new TickerMetadata("7203-T", "Toyota", "JP", "Consumer Cyclical", "Auto Manufacturers", "JPY");
        var splitHistory = CreateDailyHistory(
            new DateOnly(2016, 1, 1),
            AsOf,
            closePrice: 3000m,
            (new DateOnly(2024, 10, 1), null, 5m, 3000m));

        // Profile 1: 8 historical Path A years (TotalAssets, Revenue, NetIncomeParent, EpsBasic only; source filedDate pre-2024 split uses raw EPS * 5)
        // + 2 recent Path B years (post-split 2025/2026, full BS/PL/CF facts).
        var profile1Facts = new List<FiledFact>();
        for (int year = 2017; year <= 2024; year++)
        {
            var fy = new DateOnly(year, 3, 31);
            var fd = new DateOnly(year, 6, 25); // pre-2024-10-01 split except FY2024-06-25 also before 2024-10-01
            decimal unadjEps = (year <= 2019 ? 50m : 100m) * 5m; // pre-split raw EPS divides by 5 exactly once via SplitFactorAfter(fd)
            profile1Facts.Add(new FiledFact(1, 1, "7203-T", "TotalAssets", null, fy, fy, 1000m, "JPY", "Consolidated", "IFRS", "EDINET", $"H{year}", "120", "summary:TA", fd, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
            profile1Facts.Add(new FiledFact(1, 1, "7203-T", "Revenue", null, fy, fy, 800m, "JPY", "Consolidated", "IFRS", "EDINET", $"H{year}", "120", "summary:Rev", fd, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
            profile1Facts.Add(new FiledFact(1, 1, "7203-T", "NetIncomeParent", null, fy, fy, 100m, "JPY", "Consolidated", "IFRS", "EDINET", $"H{year}", "120", "summary:NI", fd, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
            profile1Facts.Add(new FiledFact(1, 1, "7203-T", "EpsBasic", null, fy, fd, unadjEps, "JPY/shares", "Consolidated", "IFRS", "EDINET", $"H{year}", "120", "summary:EPS", fd, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
        }

        // Add full BS/PL/CF for t1 (2025-03-31) and t0 (2026-03-31), both filed after the 2024-10-01 split (SplitFactorAfter == 1)
        void AddFullJpyYear(List<FiledFact> target, DateOnly fy, DateOnly fd, decimal rev, decimal gp, decimal ni, decimal eps, decimal ta, decimal ca, decimal cl, decimal ltd, decimal ocf, decimal shares)
        {
            foreach (var (item, val, unit, consol) in new[]
            {
                ("Revenue", rev, "JPY", "Consolidated"),
                ("GrossProfit", gp, "JPY", "Consolidated"),
                ("NetIncomeParent", ni, "JPY", "Consolidated"),
                ("EpsBasic", eps, "JPY/shares", "Consolidated"),
                ("TotalAssets", ta, "JPY", "Consolidated"),
                ("CurrentAssets", ca, "JPY", "Consolidated"),
                ("CurrentLiabilities", cl, "JPY", "Consolidated"),
                ("LongTermDebt", ltd, "JPY", "Consolidated"),
                ("BondsPayable", 0m, "JPY", "Consolidated"),
                ("TotalLiabilities", cl + ltd, "JPY", "Consolidated"),
                ("OperatingCashFlow", ocf, "JPY", "Consolidated"),
                ("SharesIssued", shares, "shares", "Entity"),
            })
            {
                target.Add(new FiledFact(1, 2, "7203-T", item, null, fy, item == "EpsBasic" ? fd : fy, val, unit, consol, "IFRS", "EDINET", $"B{fy.Year}", "120", "jpigp:" + item, fd, new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
            }
        }

        AddFullJpyYear(profile1Facts, new DateOnly(2025, 3, 31), new DateOnly(2025, 6, 20), 900m, 250m, 110m, 100m, 1100m, 500m, 300m, 200m, 130m, 1000m);
        AddFullJpyYear(profile1Facts, new DateOnly(2026, 3, 31), new DateOnly(2026, 6, 10), 1100m, 330m, 150m, 100m, 1200m, 650m, 300m, 150m, 180m, 1000m);

        // Profile 1 (Minimal 10Y Path A TotalAssets+PL/EPS for t9..t2 + 2Y Path B full BS/PL/CF for t1..t0):
        // Because FiledFScore only needs TotalAssets at t2 (plus t1..t0 BS/PL/CF from a single Path B filing),
        // BOTH FiledEpsGrowth10y AND all 9 signals of FiledFScore succeed!
        var ctx1 = PointInTimeResolver.Prepare(profile1Facts, AsOf);
        var epsGrowth1 = FiledMetricsCalculator.EvaluateMetric(ctx1, "FiledEpsGrowth10y", 0, splitHistory, jpyMeta);
        Assert.Equal(100m, epsGrowth1.Value); // recent 3yr mean (100,100,100) vs prior 3yr mean (50,50,50) => +100%

        var profitStreak1 = FiledMetricsCalculator.EvaluateMetric(ctx1, "FiledConsecutiveProfitYears", 0, splitHistory, jpyMeta);
        Assert.Equal(10m, profitStreak1.Value);

        var fScore1 = FiledMetricsCalculator.EvaluateMetric(ctx1, "FiledFScore", 0, splitHistory, jpyMeta);
        Assert.Equal(FiledReason.None, fScore1.Reason);
        Assert.NotNull(fScore1.Value);
        Assert.Equal(9m, FiledMetricsCalculator.EvaluateMetric(ctx1, "FiledFScoreSignals", 0, splitHistory, jpyMeta).Value);

        // Negative verification: if t2 lacked TotalAssets anchor (legacy 5-item summary without TotalAssets) OR t1 lacked GrossProfit,
        // FiledFScore fails deterministically while FiledMarketCap / t0 metrics remain valid.
        var withoutT2Assets = new List<FiledFact>(profile1Facts);
        withoutT2Assets.RemoveAll(f => f.PeriodEnd == new DateOnly(2024, 3, 31) && f.Item == "TotalAssets");
        var ctxNoT2 = PointInTimeResolver.Prepare(withoutT2Assets, AsOf);
        var fScoreNoT2 = FiledMetricsCalculator.EvaluateMetric(ctxNoT2, "FiledFScore", 0, splitHistory, jpyMeta);
        Assert.Null(fScoreNoT2.Value);
        Assert.Equal(FiledReason.MissingPriorYear, fScoreNoT2.Reason);

        var withoutT1GrossProfit = new List<FiledFact>(profile1Facts);
        withoutT1GrossProfit.RemoveAll(f => f.PeriodEnd == new DateOnly(2025, 3, 31) && f.Item == "GrossProfit");
        var ctxNoT1Gp = PointInTimeResolver.Prepare(withoutT1GrossProfit, AsOf);
        var fScoreNoT1Gp = FiledMetricsCalculator.EvaluateMetric(ctxNoT1Gp, "FiledFScore", 0, splitHistory, jpyMeta);
        Assert.Null(fScoreNoT1Gp.Value);
        Assert.Equal(FiledReason.NotReported, fScoreNoT1Gp.Reason);
    }

    [Fact]
    public void MissingOrBlankMetadataCurrency_FailsClosedOn9PriceMetrics_Preserves17PureFinancialMetrics()
    {
        var facts = new List<FiledFact>();
        for (int i = 0; i < 10; i++)
        {
            var fy = new DateOnly(2025 - i, 12, 31);
            AddFullYearFacts(facts, fy,
                revenue: 1000m, grossProfit: 400m, sga: 150m, operatingIncome: 200m, interestExpense: 20m,
                netIncome: 120m, eps: i <= 2 ? 12m : 6m, cash: 100m, ar: 120m, ca: 500m, ppe: 300m, ta: 1000m,
                std: 30m, cpltd: 20m, cl: 200m, bonds: 50m, ltd: 100m, tl: 450m, retained: 300m, nci: 10m, equity: 540m,
                sharesIssued: 120m, treasuryShares: 20m, ocf: 150m, dep: 50m, capex: 60m,
                divPaid: 40m, buyback: 20m, stockIssue: 10m);
        }

        var history = CreateDailyHistory(
            new DateOnly(2016, 1, 1),
            AsOf,
            closePrice: 25m,
            (new DateOnly(2025, 6, 1), 1m, 0m, 25m),
            (new DateOnly(2024, 6, 1), 1m, 0m, 25m),
            (new DateOnly(2023, 6, 1), 1m, 0m, 25m));
        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        string[] priceBasedMetrics =
        [
            "FiledMarketCap",
            "FiledEnterpriseValue",
            "FiledMarketCapToNcav",
            "FiledEarningsYieldEv",
            "FiledAcquirersMultiple",
            "FiledShareholderYield",
            "FiledPriceToBook",
            "FiledPe3yAvg",
            "FiledAltmanZ"
        ];

        string[] pureFinancialMetrics =
        [
            "FiledWorkingCapital",
            "FiledCurrentRatio",
            "FiledLongTermDebtTotal",
            "FiledNcav",
            "FiledGrossProfitability",
            "FiledReturnOnCapital",
            "FiledRoce",
            "FiledInterestCoverage",
            "FiledInterestBurden",
            "FiledFreeCashFlow",
            "FiledOwnerEarnings",
            "FiledEpsGrowth10y",
            "FiledConsecutiveProfitYears",
            "FiledConsecutiveDividendYears",
            "FiledFScore",
            "FiledFScoreSignals",
            "FiledBeneishM"
        ];

        Assert.Equal(FiledMetricsCalculator.AllDefinitions.Count, priceBasedMetrics.Length + pureFinancialMetrics.Length);

        TickerMetadata?[] missingCurrencyCases =
        [
            null,
            TickerMetadata.Unknown,
            NonFinancialUsd with { Currency = "   " }
        ];

        foreach (TickerMetadata? meta in missingCurrencyCases)
        {
            foreach (string key in priceBasedMetrics)
            {
                FiledValue res = FiledMetricsCalculator.EvaluateMetric(ctx, key, 0, history, meta);
                Assert.Null(res.Value);
                Assert.Equal(FiledReason.MissingMetadataCurrency, res.Reason);
            }

            foreach (string key in pureFinancialMetrics)
            {
                FiledValue res = FiledMetricsCalculator.EvaluateMetric(ctx, key, 0, history, meta);
                Assert.Equal(FiledReason.None, res.Reason);
                Assert.NotNull(res.Value);
            }
        }

        // Mismatched non-empty currency still reports CurrencyMismatch.
        TickerMetadata jpyMeta = NonFinancialUsd with { Currency = "JPY" };
        foreach (string key in priceBasedMetrics)
        {
            FiledValue res = FiledMetricsCalculator.EvaluateMetric(ctx, key, 0, history, jpyMeta);
            Assert.Null(res.Value);
            Assert.Equal(FiledReason.CurrencyMismatch, res.Reason);
        }
    }

    [Fact]
    public void InterFactCurrencyMismatch_FailsClosedWithNullMetadata_WhileUniformNonMetadataCurrencySucceeds()
    {
        var fy0 = new DateOnly(2025, 12, 31);
        var fy1 = new DateOnly(2024, 12, 31);
        var fy2 = new DateOnly(2023, 12, 31);
        var facts = new List<FiledFact>();

        AddFullYearFacts(facts, fy0, 1000m, 400m, 150m, 200m, 20m, 120m, 12m, 100m, 120m, 500m, 300m, 1000m, 30m, 20m, 200m, 50m, 100m, 450m, 300m, 10m, 540m, 120m, 20m, 150m, 50m, 60m, 40m, 20m, 10m);
        AddFullYearFacts(facts, fy1, 800m, 300m, 120m, 150m, 15m, 80m, 8m, 80m, 100m, 400m, 280m, 900m, 20m, 20m, 180m, 60m, 120m, 440m, 220m, 10m, 450m, 130m, 20m, 110m, 40m, 50m, 30m, 10m, 5m);
        AddFullYearFacts(facts, fy2, 700m, 250m, 110m, 120m, 15m, 60m, 6m, 70m, 90m, 350m, 260m, 800m, 20m, 20m, 160m, 60m, 120m, 420m, 160m, 10m, 370m, 130m, 20m, 90m, 35m, 40m, 25m, 5m, 5m);

        // Corrupt CurrentLiabilities at fy0 from USD to JPY -> pure ratio/difference metrics mixing CurrentAssets(USD) & CurrentLiabilities(JPY) must report CurrencyMismatch even with metadata: null!
        for (int i = 0; i < facts.Count; i++)
        {
            if (facts[i].PeriodEnd == fy0 && facts[i].Item == "CurrentLiabilities")
            {
                facts[i] = facts[i] with { Unit = "JPY" };
            }
        }

        var history = CreateDailyHistory(new DateOnly(2023, 1, 1), AsOf, closePrice: 25m);
        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        foreach (string affected in new[] { "FiledWorkingCapital", "FiledCurrentRatio", "FiledReturnOnCapital", "FiledRoce", "FiledFScore", "FiledBeneishM" })
        {
            FiledValue res = FiledMetricsCalculator.EvaluateMetric(ctx, affected, 0, history, metadata: null);
            Assert.Null(res.Value);
            Assert.Equal(FiledReason.CurrencyMismatch, res.Reason);
        }

        // Profit streak with a zero/loss break is exact (IsLowerBound == false).
        var lossFacts = new List<FiledFact>(facts);
        lossFacts.RemoveAll(f => f.PeriodEnd == fy1 && f.Item == "NetIncomeParent");
        lossFacts.Add(Fact("NetIncomeParent", -5m, fy1, fy1.AddDays(60)));
        var lossCtx = PointInTimeResolver.Prepare(lossFacts, AsOf);
        FiledValue exactProfitStreak = FiledMetricsCalculator.EvaluateMetric(lossCtx, "FiledConsecutiveProfitYears", 0, history, metadata: null);
        Assert.Equal(1m, exactProfitStreak.Value);
        Assert.False(exactProfitStreak.IsLowerBound);
    }

    [Fact]
    public void EvaluateMetric_FiscalOffsetExceedingMaxFiscalOffset_ThrowsArgumentOutOfRangeException()
    {
        var facts = new[] { Fact("TotalAssets", 100m, new DateOnly(2025, 12, 31)) };
        var ctx = PointInTimeResolver.Prepare(facts, AsOf);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FiledMetricsCalculator.EvaluateMetric(ctx, "FiledRevenue", fiscalOffset: FiledMetricsCalculator.MaxFiscalOffset + 1, SplitDividendHistory.Missing, NonFinancialUsd));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FiledMetricsCalculator.EvaluateMetric(facts, AsOf, "FiledRevenue", fiscalOffset: FiledMetricsCalculator.MaxFiscalOffset + 1, SplitDividendHistory.Missing, NonFinancialUsd));
    }

    [Fact]
    public void ComputeSplitFactorAfterAndCloseAsOf_BinarySearchBoundaryCases_MatchContract()
    {
        var start = new DateOnly(2024, 1, 1);
        var end = new DateOnly(2024, 12, 31);
        var rows = new List<SplitDividendRow>();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            decimal? split = d == new DateOnly(2024, 6, 1) ? 2m : 0m;
            decimal? close = d >= new DateOnly(2024, 12, 29) ? null : 50m;
            rows.Add(new SplitDividendRow(d, 0m, split, close));
        }
        var history = new SplitDividendHistory(Exists: true, IsReadable: true, Rows: rows);

        // Basis date on split date does not multiply that split; day before multiplies 2m; after split gives 1m.
        Assert.Equal(1m, FiledMetricsCalculator.ComputeSplitFactorAfter(history, new DateOnly(2024, 6, 1)).Value);
        Assert.Equal(2m, FiledMetricsCalculator.ComputeSplitFactorAfter(history, new DateOnly(2024, 5, 31)).Value);
        Assert.Equal(1m, FiledMetricsCalculator.ComputeSplitFactorAfter(history, new DateOnly(2025, 1, 15)).Value);
        Assert.Equal(FiledReason.SplitHistoryIncomplete, FiledMetricsCalculator.ComputeSplitFactorAfter(history, new DateOnly(2023, 12, 31)).Reason);

        // AsOf skips null close inside 10-day window and resolves 2024-12-28 close = 50m; rejects dates before history or > 10 days past last close.
        Assert.Equal(50m, FiledMetricsCalculator.ComputeCloseAsOf(history, new DateOnly(2024, 12, 31)).Value);
        Assert.Equal(FiledReason.NoPriceAsOf, FiledMetricsCalculator.ComputeCloseAsOf(history, new DateOnly(2023, 12, 31)).Reason);
        Assert.Equal(FiledReason.NoPriceAsOf, FiledMetricsCalculator.ComputeCloseAsOf(history, new DateOnly(2025, 1, 8)).Reason);
    }
}
