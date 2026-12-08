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

        DateOnly historyStart = new(2023, 1, 1);
        var rows = new List<SplitDividendRow>();
        for (DateOnly d = historyStart; d <= asOfDate; d = d.AddDays(1))
        {
            decimal splitVal = splitMap.TryGetValue(d, out decimal ratio) ? ratio : 0m;
            rows.Add(new SplitDividendRow(d, 0m, splitVal, closeAsOf));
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
}
