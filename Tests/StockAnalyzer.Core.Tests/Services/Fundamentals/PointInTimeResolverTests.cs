using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Services.Fundamentals;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Fundamentals;

public sealed class PointInTimeResolverTests
{
    private static FiledFact Fact(
        string item,
        decimal value,
        DateOnly periodEnd,
        DateOnly filedDate,
        DateOnly? periodStart = null,
        string consolidation = "Consolidated",
        string docId = "DOC1",
        int mappingVersion = 1,
        DateOnly? splitBasisDate = null,
        string unit = "JPY",
        DateTime? ingestedAt = null)
        => new(
            SchemaVersion: 1,
            MappingVersion: mappingVersion,
            Symbol: "7203-T",
            Item: item,
            PeriodStart: periodStart,
            PeriodEnd: periodEnd,
            SplitBasisDate: splitBasisDate ?? periodEnd,
            Value: value,
            Unit: unit,
            Consolidation: consolidation,
            Standard: "IFRS",
            Source: "EDINET",
            DocId: docId,
            Form: "120",
            Element: "test:" + item,
            FiledDate: filedDate,
            IngestedAt: ingestedAt ?? new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));

    [Fact]
    public void Resolve_NullFacts_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            PointInTimeResolver.Resolve(null!, new DateOnly(2026, 7, 1), "Revenue"));
    }

    [Fact]
    public void Resolve_NoStoreAndEmptyFacts_ReturnExpectedReasons()
    {
        var empty = Array.Empty<FiledFact>();

        var noStore = PointInTimeResolver.Resolve(empty, new DateOnly(2026, 7, 1), "TotalAssets", hasStore: false);
        Assert.Null(noStore.Value.Value);
        Assert.Equal(FiledReason.NoStore, noStore.Value.Reason);

        var noFiling = PointInTimeResolver.Resolve(empty, new DateOnly(2026, 7, 1), "TotalAssets", hasStore: true);
        Assert.Null(noFiling.Value.Value);
        Assert.Equal(FiledReason.NoFilingAsOf, noFiling.Value.Reason);
    }

    [Fact]
    public void Resolve_FiledOnDPlusOneInvisible_FiledOnDVisible()
    {
        var fy26 = new DateOnly(2026, 3, 31);
        var filed = new DateOnly(2026, 6, 25);
        var facts = new[]
        {
            Fact("TotalAssets", 1000m, fy26, filed),
            Fact("Revenue", 500m, fy26, filed, periodStart: new DateOnly(2025, 4, 1))
        };

        var before = PointInTimeResolver.Resolve(facts, filed.AddDays(-1), "Revenue");
        Assert.Null(before.Value.Value);
        Assert.Equal(FiledReason.NoFilingAsOf, before.Value.Reason);

        var onDate = PointInTimeResolver.Resolve(facts, filed, "Revenue");
        Assert.Equal(500m, onDate.Value.Value);
        Assert.Equal(FiledReason.None, onDate.Value.Reason);
    }

    [Fact]
    public void Resolve_RestatementAndTieBreakers_PreferLaterFiledThenDocIdThenIngestedAt()
    {
        var fy26 = new DateOnly(2026, 3, 31);
        var start = new DateOnly(2025, 4, 1);
        var filed1 = new DateOnly(2026, 6, 25);
        var filed2 = new DateOnly(2026, 7, 10);

        var facts = new[]
        {
            Fact("TotalAssets", 1000m, fy26, filed1, docId: "S100A"),
            Fact("Revenue", 500m, fy26, filed1, periodStart: start, docId: "S100A"),
            Fact("Revenue", 550m, fy26, filed2, periodStart: start, docId: "S100B"),
            Fact("NetIncomeParent", 40m, fy26, filed1, periodStart: start, docId: "S100A"),
            Fact("NetIncomeParent", 45m, fy26, filed1, periodStart: start, docId: "S100Z"),
        };

        // Before restatement is filed, original value is visible.
        Assert.Equal(500m, PointInTimeResolver.Resolve(facts, new DateOnly(2026, 7, 9), "Revenue").Value.Value);
        // On restatement filing date, later filed_date wins.
        Assert.Equal(550m, PointInTimeResolver.Resolve(facts, filed2, "Revenue").Value.Value);
        // Same filed_date: ordinal max doc_id wins.
        Assert.Equal(45m, PointInTimeResolver.Resolve(facts, filed2, "NetIncomeParent").Value.Value);
    }

    [Fact]
    public void Resolve_MappingVersion_KeepsHighestVersionPerDocIdOnly()
    {
        var fy26 = new DateOnly(2026, 3, 31);
        var start = new DateOnly(2025, 4, 1);
        var filed = new DateOnly(2026, 6, 25);

        var facts = new[]
        {
            Fact("TotalAssets", 1000m, fy26, filed, docId: "DOC1", mappingVersion: 1),
            Fact("Revenue", 500m, fy26, filed, periodStart: start, docId: "DOC1", mappingVersion: 1),
            Fact("CostOfRevenue", 300m, fy26, filed, periodStart: start, docId: "DOC1", mappingVersion: 1),
            // Mapping v2 updates Revenue and omits CostOfRevenue for DOC1; CostOfRevenue in v1 is hidden.
            Fact("TotalAssets", 1000m, fy26, filed, docId: "DOC1", mappingVersion: 2),
            Fact("Revenue", 520m, fy26, filed, periodStart: start, docId: "DOC1", mappingVersion: 2),
        };

        Assert.Equal(520m, PointInTimeResolver.Resolve(facts, filed, "Revenue").Value.Value);
        var hiddenCost = PointInTimeResolver.Resolve(facts, filed, "CostOfRevenue");
        Assert.Null(hiddenCost.Value.Value);
        Assert.Equal(FiledReason.NotReported, hiddenCost.Value.Reason);
    }

    [Fact]
    public void Resolve_StalenessBoundary_Allows550DaysAndRejects551()
    {
        var fy = new DateOnly(2025, 3, 31);
        var filed = new DateOnly(2025, 6, 25);
        var facts = new[] { Fact("TotalAssets", 1000m, fy, filed) };

        var at550 = PointInTimeResolver.Resolve(facts, fy.AddDays(550), "TotalAssets");
        Assert.Equal(1000m, at550.Value.Value);

        var at551 = PointInTimeResolver.Resolve(facts, fy.AddDays(551), "TotalAssets");
        Assert.Null(at551.Value.Value);
        Assert.Equal(FiledReason.Stale, at551.Value.Reason);
    }

    [Fact]
    public void Resolve_AdjacencyGap_Requires350To380DaysBetweenFiscalYears()
    {
        var fy0 = new DateOnly(2026, 3, 31);
        var fy1 = new DateOnly(2025, 3, 31); // 365 days gap
        var fy2GapTooShort = new DateOnly(2024, 5, 1); // 334 days gap from fy1

        var facts = new[]
        {
            Fact("TotalAssets", 1200m, fy0, new DateOnly(2026, 6, 20), docId: "D0"),
            Fact("TotalAssets", 1100m, fy1, new DateOnly(2025, 6, 20), docId: "D1"),
            Fact("TotalAssets", 1000m, fy2GapTooShort, new DateOnly(2024, 7, 20), docId: "D2"),
        };

        var asOf = new DateOnly(2026, 7, 1);
        Assert.Equal(1200m, PointInTimeResolver.Resolve(facts, asOf, "TotalAssets", 0).Value.Value);
        Assert.Equal(1100m, PointInTimeResolver.Resolve(facts, asOf, "TotalAssets", 1).Value.Value);

        var gapResult = PointInTimeResolver.Resolve(facts, asOf, "TotalAssets", 2);
        Assert.Null(gapResult.Value.Value);
        Assert.Equal(FiledReason.MissingPriorYear, gapResult.Value.Reason);
    }

    [Fact]
    public void Resolve_BasisSelectionAndNonAnnualPeriod_RespectsContract()
    {
        var fy = new DateOnly(2026, 3, 31);
        var filed = new DateOnly(2026, 6, 25);

        var facts = new[]
        {
            Fact("TotalAssets", 1000m, fy, filed, consolidation: "Consolidated"),
            Fact("TotalAssets", 800m, fy, filed, consolidation: "NonConsolidated"),
            Fact("CashAndEquivalents", 200m, fy, filed, consolidation: "NonConsolidated"), // must NOT mix when Consolidated exists
            Fact("SharesIssued", 500m, fy, filed, consolidation: "Entity"),
            // Non-annual duration (300 days)
            Fact("Revenue", 400m, fy, filed, periodStart: fy.AddDays(-299), consolidation: "Consolidated"),
        };

        Assert.Equal(1000m, PointInTimeResolver.Resolve(facts, filed, "TotalAssets").Value.Value);
        Assert.Equal(FiledReason.NotReported, PointInTimeResolver.Resolve(facts, filed, "CashAndEquivalents").Value.Reason);
        Assert.Equal(500m, PointInTimeResolver.Resolve(facts, filed, "SharesIssued").Value.Value);
        Assert.Equal(FiledReason.NonAnnualPeriod, PointInTimeResolver.Resolve(facts, filed, "Revenue").Value.Reason);
    }

    [Fact]
    public void ResolveAsOfDate_UsesInjectedTimeProviderLocalDate()
    {
        var fakeTime = new FixedTimeProvider(new DateTimeOffset(2026, 8, 15, 10, 0, 0, TimeSpan.FromHours(9)));
        Assert.Equal(new DateOnly(2026, 8, 15), PointInTimeResolver.ResolveAsOfDate(null, fakeTime));
        Assert.Equal(new DateOnly(2025, 1, 2), PointInTimeResolver.ResolveAsOfDate(new DateOnly(2025, 1, 2), fakeTime));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.CreateCustomTimeZone("Test", now.Offset, "Test", "Test");
    }
}
