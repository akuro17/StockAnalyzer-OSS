using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services.Fundamentals;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Fundamentals;

/// <summary>
/// Independent Python stdlib (28-digit Decimal) reference cross-check for <see cref="FiledMetricsCalculator"/>:
/// guards Piotroski F-Score, Altman Z-Score, Beneish M-Score, ROCE, Shareholder Yield (U-11=B),
/// MarketCap, EnterpriseValue, PriceToBook, Pe3yAvg, U-24 zero-substitution, split adjustment, and U-4 Financial Services exclusions.
/// </summary>
public sealed class FiledMetricsGoldenTests
{
    private const decimal RelativeTolerance = 1e-12m;

    private static readonly string GoldenPath =
        Path.Combine(AppContext.BaseDirectory, "Assets", "FundamentalsGolden", "filed_metrics_golden_cases.json");

    public static IEnumerable<object[]> CaseNames()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(GoldenPath));
        return doc.RootElement
            .GetProperty("cases")
            .EnumerateArray()
            .Select(c => new object[] { c.GetProperty("name").GetString()! })
            .ToList();
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void FiledDerivedMetrics_MatchIndependentPythonDecimalReference(string caseName)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(GoldenPath));
        JsonElement c = doc.RootElement
            .GetProperty("cases")
            .EnumerateArray()
            .Single(x => x.GetProperty("name").GetString() == caseName);

        string symbol = c.GetProperty("symbol").GetString()!;
        string currency = c.GetProperty("currency").GetString()!;
        string sector = c.GetProperty("sector").GetString()!;
        DateOnly asOfDate = DateOnly.Parse(c.GetProperty("asOfDate").GetString()!, CultureInfo.InvariantCulture);
        decimal closeAsOf = decimal.Parse(c.GetProperty("closeAsOf").GetString()!, CultureInfo.InvariantCulture);

        var metadata = new TickerMetadata(symbol, symbol, "US", sector, "General", currency);

        var facts = new List<FiledFact>();
        foreach (JsonElement year in c.GetProperty("years").EnumerateArray())
        {
            DateOnly periodEnd = DateOnly.Parse(year.GetProperty("periodEnd").GetString()!, CultureInfo.InvariantCulture);
            DateOnly filedDate = DateOnly.Parse(year.GetProperty("filedDate").GetString()!, CultureInfo.InvariantCulture);

            foreach (JsonProperty prop in year.GetProperty("facts").EnumerateObject())
            {
                string item = prop.Name;
                decimal value = decimal.Parse(prop.Value.GetString()!, CultureInfo.InvariantCulture);
                Assert.True(FundamentalItemsCatalog.TryGet(item, out FundamentalItemDefinition def), $"Unknown item '{item}'.");
                bool isDuration = def.Kind == FundamentalItemKind.Duration;
                bool isShareItem = def.UnitKind == FundamentalUnitKind.Shares;
                bool isPerShare = def.UnitKind == FundamentalUnitKind.PerShare;
                string unit = isPerShare
                    ? $"{currency}/shares"
                    : isShareItem
                        ? "shares"
                        : currency;
                DateOnly splitBasisDate = isPerShare ? filedDate : periodEnd;

                facts.Add(new FiledFact(
                    SchemaVersion: FundamentalItemsCatalog.ExpectedSchemaVersion,
                    MappingVersion: 1,
                    Symbol: symbol,
                    Item: item,
                    PeriodStart: isDuration ? periodEnd.AddDays(-364) : null,
                    PeriodEnd: periodEnd,
                    SplitBasisDate: splitBasisDate,
                    Value: value,
                    Unit: unit,
                    Consolidation: isShareItem ? "Entity" : "Consolidated",
                    Standard: "USGAAP",
                    Source: "TEST",
                    DocId: $"DOC-{periodEnd:yyyyMMdd}",
                    Form: "10-K",
                    Element: $"test:{item}",
                    FiledDate: filedDate,
                    IngestedAt: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)));
            }
        }

        var splitMap = new Dictionary<DateOnly, decimal>();
        foreach (JsonElement s in c.GetProperty("splits").EnumerateArray())
        {
            DateOnly d = DateOnly.Parse(s.GetProperty("date").GetString()!, CultureInfo.InvariantCulture);
            decimal ratio = decimal.Parse(s.GetProperty("split").GetString()!, CultureInfo.InvariantCulture);
            splitMap[d] = ratio;
        }

        var divMap = new Dictionary<DateOnly, decimal>();
        if (c.TryGetProperty("dividends", out JsonElement divsEl))
        {
            foreach (JsonElement dEl in divsEl.EnumerateArray())
            {
                DateOnly d = DateOnly.Parse(dEl.GetProperty("date").GetString()!, CultureInfo.InvariantCulture);
                decimal amount = decimal.Parse(dEl.GetProperty("dividend").GetString()!, CultureInfo.InvariantCulture);
                divMap[d] = amount;
            }
        }

        DateOnly historyStart = c.TryGetProperty("historyStart", out JsonElement hsEl)
            ? DateOnly.Parse(hsEl.GetString()!, CultureInfo.InvariantCulture)
            : new DateOnly(2023, 1, 1);
        var rows = new List<SplitDividendRow>();
        for (DateOnly d = historyStart; d <= asOfDate; d = d.AddDays(1))
        {
            decimal divVal = divMap.TryGetValue(d, out decimal divAmount) ? divAmount : 0m;
            decimal splitVal = splitMap.TryGetValue(d, out decimal ratio) ? ratio : 0m;
            rows.Add(new SplitDividendRow(d, divVal, splitVal, closeAsOf));
        }

        var history = new SplitDividendHistory(Exists: true, IsReadable: true, Rows: rows);
        PointInTimeContext ctx = PointInTimeResolver.Prepare(facts, asOfDate);

        foreach (JsonProperty expectedProp in c.GetProperty("expected").EnumerateObject())
        {
            string metricKey = expectedProp.Name;
            JsonElement exp = expectedProp.Value;
            FiledValue actual = FiledMetricsCalculator.EvaluateMetric(ctx, metricKey, fiscalOffset: 0, history, metadata);

            bool expectedAssumedZero = exp.GetProperty("assumedZero").GetBoolean();
            JsonElement expValEl = exp.GetProperty("value");

            if (expValEl.ValueKind == JsonValueKind.Null)
            {
                string expectedReason = exp.GetProperty("reason").GetString()!;
                Assert.Null(actual.Value);
                Assert.Equal(Enum.Parse<FiledReason>(expectedReason), actual.Reason);
                Assert.False(actual.AssumedZero);
            }
            else
            {
                decimal expectedValue = decimal.Parse(expValEl.GetString()!, CultureInfo.InvariantCulture);
                Assert.Equal(FiledReason.None, actual.Reason);
                Assert.True(actual.Value.HasValue, $"{caseName}.{metricKey}: expected non-null value.");
                Assert.Equal(expectedAssumedZero, actual.AssumedZero);

                decimal allowed = RelativeTolerance * Math.Max(1m, Math.Abs(expectedValue));
                decimal diff = Math.Abs(actual.Value.Value - expectedValue);
                Assert.True(
                    diff <= allowed,
                    $"{caseName}.{metricKey}: expected {expectedValue} vs actual {actual.Value.Value} (diff={diff}, allowed={allowed})");
            }
        }
    }

    [Fact]
    public void GoldenFixture_CoversAllFiveTargetMetricsAndU4ExclusionCase()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(GoldenPath));
        JsonElement[] cases = doc.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        Assert.Equal(4, cases.Length);

        string[] requiredMetrics =
        {
            "FiledFScore",
            "FiledFScoreSignals",
            "FiledAltmanZ",
            "FiledBeneishM",
            "FiledRoce",
            "FiledShareholderYield"
        };

        foreach (JsonElement c in cases)
        {
            JsonElement expected = c.GetProperty("expected");
            foreach (string key in requiredMetrics)
            {
                Assert.True(expected.TryGetProperty(key, out _), $"Case '{c.GetProperty("name").GetString()}' missing '{key}'.");
            }
        }

        JsonElement fin = cases.Single(c => c.GetProperty("name").GetString() == "financial_services_sector_u4").GetProperty("expected");
        Assert.Equal("NotApplicableSector", fin.GetProperty("FiledFScore").GetProperty("reason").GetString());
        Assert.Equal("NotApplicableSector", fin.GetProperty("FiledAltmanZ").GetProperty("reason").GetString());
        Assert.Equal("NotApplicableSector", fin.GetProperty("FiledBeneishM").GetProperty("reason").GetString());
        Assert.Equal("NotApplicableSector", fin.GetProperty("FiledRoce").GetProperty("reason").GetString());
        Assert.Equal("NotApplicableSector", fin.GetProperty("FiledShareholderYield").GetProperty("reason").GetString());
    }

    [Fact]
    public void ConsecutiveDividendAndProfitGoldenBoundaries_ZeroTruncationMissingVsLowerBoundVsExactBreak()
    {
        var asOf = new DateOnly(2026, 6, 15);
        static SplitDividendHistory MakeDivHistory(DateOnly start, DateOnly end, params (DateOnly Date, decimal Div)[] divs)
        {
            var map = divs.ToDictionary(x => x.Date, x => x.Div);
            var rows = new List<SplitDividendRow>();
            for (DateOnly d = start; d <= end; d = d.AddDays(1))
            {
                rows.Add(new SplitDividendRow(d, map.TryGetValue(d, out decimal v) ? v : 0m, 0m, 50m));
            }
            return new SplitDividendHistory(true, true, rows);
        }

        // Case 1: Recent IPO with < 1 covered complete calendar year -> count == 0 at truncation -> DividendHistoryIncomplete
        var zeroTruncatedHistory = MakeDivHistory(new DateOnly(2025, 4, 1), asOf, (new DateOnly(2025, 9, 1), 1.5m));
        FiledValue zeroDiv = FiledMetricsCalculator.EvaluateMetric(Array.Empty<FiledFact>(), asOf, "FiledConsecutiveDividendYears", 0, zeroTruncatedHistory);
        Assert.Null(zeroDiv.Value);
        Assert.Equal(FiledReason.DividendHistoryIncomplete, zeroDiv.Reason);
        Assert.False(zeroDiv.IsLowerBound);

        // Case 2: 2 covered complete calendar years (2025, 2024), both paid dividends, history truncates before 2023 -> 2m with IsLowerBound = true
        var lowerBoundDivHistory = MakeDivHistory(
            new DateOnly(2023, 7, 1),
            asOf,
            (new DateOnly(2025, 6, 1), 1.5m),
            (new DateOnly(2024, 6, 1), 1.5m));
        FiledValue lowerBoundDiv = FiledMetricsCalculator.EvaluateMetric(Array.Empty<FiledFact>(), asOf, "FiledConsecutiveDividendYears", 0, lowerBoundDivHistory);
        Assert.Equal(FiledReason.None, lowerBoundDiv.Reason);
        Assert.Equal(2m, lowerBoundDiv.Value);
        Assert.True(lowerBoundDiv.IsLowerBound);

        // Case 3: 3 covered complete calendar years (2025, 2024, 2023), 2023 has 0m dividend -> exact 2m with IsLowerBound = false
        var exactDivHistory = MakeDivHistory(
            new DateOnly(2023, 1, 1),
            asOf,
            (new DateOnly(2025, 6, 1), 1.5m),
            (new DateOnly(2024, 6, 1), 1.5m));
        FiledValue exactDiv = FiledMetricsCalculator.EvaluateMetric(Array.Empty<FiledFact>(), asOf, "FiledConsecutiveDividendYears", 0, exactDivHistory);
        Assert.Equal(FiledReason.None, exactDiv.Reason);
        Assert.Equal(2m, exactDiv.Value);
        Assert.False(exactDiv.IsLowerBound);

        // Case 4: ConsecutiveProfitYears mirrors lower-bound vs exact break semantics
        var factsTruncated = new[]
        {
            MakeFact("TEST", "TotalAssets", new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 15), 1000m),
            MakeFact("TEST", "NetIncomeParent", new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 15), 100m),
            MakeFact("TEST", "TotalAssets", new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15), 900m),
            MakeFact("TEST", "NetIncomeParent", new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15), 80m),
        };
        FiledValue profitTruncated = FiledMetricsCalculator.EvaluateMetric(factsTruncated, asOf, "FiledConsecutiveProfitYears", 0, exactDivHistory);
        Assert.Equal(2m, profitTruncated.Value);
        Assert.True(profitTruncated.IsLowerBound);

        var factsExact = new[]
        {
            MakeFact("TEST", "TotalAssets", new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 15), 1000m),
            MakeFact("TEST", "NetIncomeParent", new DateOnly(2025, 12, 31), new DateOnly(2026, 2, 15), 100m),
            MakeFact("TEST", "TotalAssets", new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15), 900m),
            MakeFact("TEST", "NetIncomeParent", new DateOnly(2024, 12, 31), new DateOnly(2025, 2, 15), 80m),
            MakeFact("TEST", "TotalAssets", new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15), 800m),
            MakeFact("TEST", "NetIncomeParent", new DateOnly(2023, 12, 31), new DateOnly(2024, 2, 15), -10m),
        };
        FiledValue profitExact = FiledMetricsCalculator.EvaluateMetric(factsExact, asOf, "FiledConsecutiveProfitYears", 0, exactDivHistory);
        Assert.Equal(2m, profitExact.Value);
        Assert.False(profitExact.IsLowerBound);
    }

    private static FiledFact MakeFact(string symbol, string item, DateOnly periodEnd, DateOnly filedDate, decimal value)
        => new(
            SchemaVersion: FundamentalItemsCatalog.ExpectedSchemaVersion,
            MappingVersion: 1,
            Symbol: symbol,
            Item: item,
            PeriodStart: periodEnd.AddDays(-364),
            PeriodEnd: periodEnd,
            SplitBasisDate: periodEnd,
            Value: value,
            Unit: "USD",
            Consolidation: "Consolidated",
            Standard: "USGAAP",
            Source: "TEST",
            DocId: $"DOC-{periodEnd:yyyyMMdd}",
            Form: "10-K",
            Element: $"test:{item}",
            FiledDate: filedDate,
            IngestedAt: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));
}
