#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.ReadOnly.SharedData;
using Xunit;

namespace StockAnalyzer.Core.Tests.ReadOnly;

public sealed class LocalMarketCapCalculatorTests
{
    [Fact]
    public void ExtractLatestConfirmedFyRows_Item4_SelectsLatestActualFyAndBlocksUnadjustedComparison()
    {
        var rawRows = new[]
        {
            // Forecast-only row (no ShOutFY and no DivAnn) must be ignored
            new JQuantsSummaryRawRow("7203", "2026-08-01", "2026-03-31", "FY", null, null, null, 200m, 2500m),
            // 1Q row must be ignored
            new JQuantsSummaryRawRow("7203", "2026-08-05", "2027-03-31", "1Q", 15794987460m, 2258123450m, 45m, 60m, 2600m),
            // Earlier FY actual
            new JQuantsSummaryRawRow("7203", "2026-05-10", "2026-03-31", "FY", 15794987460m, 2200000000m, 90m, 250m, 2400m),
            // Latest FY actual (must win)
            new JQuantsSummaryRawRow("72030", "2026-06-25", "2026-03-31", "FY", 15794987460m, 2258123450m, 95m, 255m, 2450m)
        };

        var extracted = JQuantsSummaryLatestFyExtractor.ExtractLatestConfirmedFyRows(rawRows);

        Assert.Single(extracted);
        Assert.Equal("7203-T", extracted[0].CanonicalSymbol);
        Assert.Equal("2026-06-25", extracted[0].DisclosedDate);
        Assert.Equal(2258123450m, extracted[0].TreasurySharesFy);
        Assert.False(extracted[0].SplitAdjusted);

        var guard = JQuantsSummaryLatestFyExtractor.EnsureSplitAdjustedForMultiYearComparison(extracted);
        Assert.False(guard.IsAllowed);
        Assert.Equal(JQuantsSummaryLatestFyExtractor.SplitUnadjustedErrorCode, guard.ErrorCode);
    }

    [Fact]
    public void CalculateBatch_Item5_FormulaVerificationExactDecimalMatch()
    {
        // Formula check (Verification 2):
        // net_shares = 15,794,987,460 - 2,258,123,450 = 13,536,864,010
        // market_cap = 2,850.5 * 13,536,864,010 = 38,586,830,860,505.0m (tolerance = 0m)
        var prices = new Dictionary<string, LocalPricePoint>(StringComparer.Ordinal)
        {
            ["7203-T"] = new LocalPricePoint("7203-T", 2850.5m, "2026-12-11")
        };
        var fy = new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal)
        {
            ["7203-T"] = new JQuantsLatestFyRecord("7203", "7203-T", "2026-03-31", "2026-06-25", 15794987460m, 2258123450m, 95m, 255m, 2450m, false)
        };

        var result = LocalMarketCapCalculator.CalculateBatch(new[] { "7203" }, prices, fy);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Items);
        Assert.Null(item.Reason);
        Assert.True(item.PriceDataAvailable);
        Assert.Equal(13536864010m, item.NetShares);
        Assert.Equal(38586830860505.0m, item.MarketCap);
    }

    [Fact]
    public void CalculateBatch_Item5_AllFiveBoundaryReasonsReturnNullNeverZero()
    {
        var prices = new Dictionary<string, LocalPricePoint>(StringComparer.Ordinal)
        {
            ["1001-T"] = new LocalPricePoint("1001-T", 0m, "2026-12-11"),
            ["1306-T"] = new LocalPricePoint("1306-T", 2700m, "2026-12-11"),
            ["2001-T"] = new LocalPricePoint("2001-T", 1000m, "2026-12-11"),
            ["3001-T"] = new LocalPricePoint("3001-T", 1000m, "2026-12-11"),
            ["4001-T"] = new LocalPricePoint("4001-T", decimal.MaxValue, "2026-12-11")
        };
        var fy = new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal)
        {
            ["1001-T"] = new JQuantsLatestFyRecord("1001", "1001-T", "2026-03-31", "2026-06-20", 1000m, 100m, null, null, null, false),
            ["1306-T"] = new JQuantsLatestFyRecord("1306", "1306-T", "2026-03-31", "2026-06-20", null, null, null, null, null, false),
            ["2001-T"] = new JQuantsLatestFyRecord("2001", "2001-T", "2026-03-31", "2026-06-20", 1000m, null, null, null, null, false),
            ["3001-T"] = new JQuantsLatestFyRecord("3001", "3001-T", "2026-03-31", "2026-06-20", 1000m, 1000m, null, null, null, false),
            ["4001-T"] = new JQuantsLatestFyRecord("4001", "4001-T", "2026-03-31", "2026-06-20", 10m, 0m, null, null, null, false)
        };

        var result = LocalMarketCapCalculator.CalculateBatch(
            new[] { "9999", "1001", "1306", "2001", "3001", "4001" },
            prices,
            fy);

        Assert.True(result.IsSuccess);
        Assert.Equal(6, result.Items.Count);
        Assert.All(result.Items, i => Assert.Null(i.MarketCap));

        Assert.Equal(MarketCapUnavailableReasons.PriceUnavailable, result.Items[0].Reason);
        Assert.False(result.Items[0].PriceDataAvailable);
        Assert.Equal(MarketCapUnavailableReasons.PriceUnavailable, result.Items[1].Reason);
        Assert.Equal(MarketCapUnavailableReasons.SharesUnavailable, result.Items[2].Reason);
        Assert.Equal(MarketCapUnavailableReasons.TreasurySharesUnavailable, result.Items[3].Reason);
        Assert.Equal(MarketCapUnavailableReasons.InvalidNetShares, result.Items[4].Reason);
        Assert.Equal(MarketCapUnavailableReasons.DecimalOverflow, result.Items[5].Reason);
    }

    [Fact]
    public void CalculateBatch_WhenSymbolCountExceeds200OrEmpty_ReturnsInvalidArgument()
    {
        var empty = LocalMarketCapCalculator.CalculateBatch(
            Array.Empty<string>(),
            new Dictionary<string, LocalPricePoint>(),
            new Dictionary<string, JQuantsLatestFyRecord>());
        Assert.False(empty.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, empty.ErrorCode);

        var tooMany = LocalMarketCapCalculator.CalculateBatch(
            Enumerable.Range(1, 201).Select(i => i.ToString()).ToArray(),
            new Dictionary<string, LocalPricePoint>(),
            new Dictionary<string, JQuantsLatestFyRecord>());
        Assert.False(tooMany.IsSuccess);
        Assert.Equal(SharedDataErrorCodes.InvalidArgument, tooMany.ErrorCode);
    }

    [Fact]
    public void CalculateBatch_WithSplitHistories_AdjustsPostFySplitsAndFailsClosedOnIncompleteHistory()
    {
        var prices = new Dictionary<string, LocalPricePoint>(StringComparer.Ordinal)
        {
            ["7203-T"] = new LocalPricePoint("7203-T", 1500m, "2026-12-11"),
            ["6758-T"] = new LocalPricePoint("6758-T", 3000m, "2026-12-11")
        };
        var fy = new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal)
        {
            ["7203-T"] = new JQuantsLatestFyRecord("7203", "7203-T", "2026-03-31", "2026-06-25", 1000m, 100m, null, null, null, false),
            ["6758-T"] = new JQuantsLatestFyRecord("6758", "6758-T", "2026-03-31", "2026-06-25", 1000m, 100m, null, null, null, false)
        };
        var histories = new Dictionary<string, SplitDividendHistory>(StringComparer.Ordinal)
        {
            // Covers FY end 2026-03-31 and records a 2:1 split on 2026-10-01 -> netShares = 900 * 2 = 1800 -> mcap = 1500 * 1800 = 2,700,000
            ["7203-T"] = new SplitDividendHistory(
                Exists: true,
                IsReadable: true,
                Rows: new[]
                {
                    new SplitDividendRow(new DateOnly(2026, 3, 31), 0m, 0m, 3000m),
                    new SplitDividendRow(new DateOnly(2026, 10, 1), 0m, 2m, 1500m),
                    new SplitDividendRow(new DateOnly(2026, 12, 11), 0m, 0m, 1500m)
                }),
            // Legacy 6-column file (null stock_splits) must fail closed with SPLIT_ADJUSTMENT_REQUIRED
            ["6758-T"] = new SplitDividendHistory(
                Exists: true,
                IsReadable: true,
                Rows: new[]
                {
                    new SplitDividendRow(new DateOnly(2026, 3, 31), null, null, 3000m),
                    new SplitDividendRow(new DateOnly(2026, 12, 11), null, null, 3000m)
                })
        };

        var result = LocalMarketCapCalculator.CalculateBatch(new[] { "7203", "6758" }, prices, fy, histories);

        Assert.True(result.IsSuccess);
        Assert.Equal(1800m, result.Items[0].NetShares);
        Assert.Equal(2700000m, result.Items[0].MarketCap);
        Assert.True(result.Items[0].SplitAdjusted);
        Assert.Null(result.Items[0].Reason);

        Assert.Null(result.Items[1].MarketCap);
        Assert.False(result.Items[1].SplitAdjusted);
        Assert.Equal(MarketCapUnavailableReasons.SplitAdjustmentRequired, result.Items[1].Reason);
    }

    [Fact]
    public void JQuantsSummarySource_ParsesLatestConfirmedFyAndSkipsMalformedLines()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "sa_jquants_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "03_jquants"));
            var jsonlPath = Path.Combine(tempRoot, "03_jquants", "jquants-summary-all.jsonl");
            var lines = new[]
            {
                "{\"Code\":\"72030\",\"DiscDate\":\"2026-05-10\",\"CurFYEn\":\"2026-03-31\",\"CurPerType\":\"FY\",\"ShOutFY\":\"15794987460\",\"TrShFY\":\"2200000000\",\"DivAnn\":90}",
                "{\"Code\":\"72030\",\"DiscDate\":\"2026-06-25\",\"CurFYEn\":\"2026-03-31\",\"CurPerType\":\"FY\",\"ShOutFY\":15794987460,\"TrShFY\":2258123450,\"DivAnn\":95}",
                "{\"Code\":\"72030\",\"DiscDate\":\"2026-08-05\",\"CurFYEn\":\"2027-03-31\",\"CurPerType\":\"1Q\",\"ShOutFY\":15794987460,\"TrShFY\":2258123450,\"DivAnn\":45}",
                "{broken json line"
            };
            File.WriteAllLines(jsonlPath, lines, new UTF8Encoding(false));

            var source = new JQuantsSummarySource(new SharedDataPathResolver(new SharedDataOptions { SharedDataRoot = tempRoot }));
            var lookup = source.GetLatestConfirmedFyByCanonical();

            Assert.True(lookup.IsSuccess);
            Assert.Equal(1, lookup.SkippedInvalidLines);
            Assert.True(lookup.LatestFyByCanonical.TryGetValue("7203-T", out var record));
            Assert.Equal("2026-06-25", record!.DisclosedDate);
            Assert.Equal(15794987460m, record.SharesOutstandingFy);
            Assert.Equal(2258123450m, record.TreasurySharesFy);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void CalculateBatch_WithNonNullSplitHistoryDictionary_FailsClosedWhenSymbolKeyMissing()
    {
        var prices = new Dictionary<string, LocalPricePoint>(StringComparer.Ordinal)
        {
            ["7203-T"] = new LocalPricePoint("7203-T", 1500m, "2026-12-11")
        };
        var fy = new Dictionary<string, JQuantsLatestFyRecord>(StringComparer.Ordinal)
        {
            ["7203-T"] = new JQuantsLatestFyRecord("7203", "7203-T", "2026-03-31", "2026-06-25", 1000m, 100m, null, null, null, false)
        };
        var emptyHistories = new Dictionary<string, SplitDividendHistory>(StringComparer.Ordinal);

        var result = LocalMarketCapCalculator.CalculateBatch(new[] { "7203" }, prices, fy, emptyHistories);

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Items);
        Assert.Null(item.MarketCap);
        Assert.False(item.SplitAdjusted);
        Assert.Equal(MarketCapUnavailableReasons.SplitAdjustmentRequired, item.Reason);
    }
}
