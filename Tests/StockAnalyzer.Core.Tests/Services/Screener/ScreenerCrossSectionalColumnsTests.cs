using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Watchlist;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

/// <summary>
/// The relative (cross-sectional) Screener columns: the single definition table, the way the extractor reads them from the scan's evaluation context, the context chain,
/// and their place in the Screener catalog only.
/// </summary>
public sealed class ScreenerCrossSectionalColumnsTests
{
    private const string Symbol = "AAPL";

    private static readonly CrossSectionalScore Score = new(RankDescending: 3, Percentile: 66.5m, Quartile: 3, SectorMedian: 20m, SectorRobustZ: -1.25m);

    private static IScreenerEvaluationContext ContextWith(string metric, string symbol, CrossSectionalScore score, IScreenerEvaluationContext? inner = null)
        => ScreenerEvaluationContext.WithCrossSectional(
            inner,
            new Dictionary<string, IReadOnlyDictionary<string, CrossSectionalScore>>(StringComparer.Ordinal)
            {
                [metric] = new Dictionary<string, CrossSectionalScore>(StringComparer.OrdinalIgnoreCase) { [symbol] = score },
            });

    private static ScreenerIndicatorSideConfig Side(string name, int offset = 0)
        => new() { CategoryType = ScreenerItemCategoryType.Column, OutputName = name, Offset = offset };

    private static List<CandleData> Bars(int count = 3)
        => Enumerable.Range(0, count).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 100L)).ToList();

    // ---- the definition table -------------------------------------------------------------------------------------

    [Fact]
    public void TheTable_IsTenMetricsTimesThreeKinds_WithUniqueNamesAndKeys()
    {
        Assert.Equal(10, ScreenerCrossSectionalColumns.MetricMembers.Count);
        Assert.Equal(30, ScreenerCrossSectionalColumns.All.Count);
        Assert.Equal(30, ScreenerCrossSectionalColumns.All.Select(d => d.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(30, ScreenerCrossSectionalColumns.All.Select(d => d.MemberName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(ScreenerCrossSectionalColumns.MetricMembers, metric =>
            Assert.Equal(
                new[] { CrossSectionalColumnKind.Percentile, CrossSectionalColumnKind.Quartile, CrossSectionalColumnKind.SectorZ },
                ScreenerCrossSectionalColumns.All.Where(d => d.MetricMember == metric).Select(d => d.Kind).ToArray()));
    }

    [Fact]
    public void FiledRelative_IsTheApprovedThirteenTimesThreeAndOnlyInTheExplicitFiledCatalog()
    {
        string[] expected = ["FiledCurrentRatio", "FiledMarketCapToNcav", "FiledGrossProfitability", "FiledReturnOnCapital",
            "FiledEarningsYieldEv", "FiledAcquirersMultiple", "FiledRoce", "FiledInterestCoverage", "FiledInterestBurden",
            "FiledShareholderYield", "FiledPriceToBook", "FiledPe3yAvg", "FiledEpsGrowth10y"];
        Assert.Equal(66, ScreenerFiledColumns.All.Count);
        Assert.Equal(30, ScreenerCrossSectionalColumns.All.Count);
        Assert.Equal(39, ScreenerCrossSectionalColumns.Filed.Count);
        Assert.Equal(expected.OrderBy(x => x), ScreenerCrossSectionalColumns.Filed.Select(c => c.MetricMember).Distinct().OrderBy(x => x));
        Assert.Equal(39, ScreenerCrossSectionalColumns.Filed.Select(c => c.MemberName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var provider = new ScreenerCatalogProvider();
        var original = provider.GetCatalogItemsForScreener(IndicatorFactory.Default);
        var explicitCatalog = provider.GetCatalogItemsForScreener(IndicatorFactory.Default, includeFiledColumns: true);
        Assert.Equal(original.Count + 105, explicitCatalog.Count);
        foreach (var c in ScreenerCrossSectionalColumns.Filed)
        {
            Assert.DoesNotContain(original, i => i.ColumnMemberName == c.MemberName);
            Assert.DoesNotContain(WatchlistColumnRegistry.AllColumns, i => i.MemberName == c.MemberName);
            Assert.Contains(explicitCatalog, i => i.ColumnMemberName == c.MemberName && i.GroupName == c.FiledMetric!.GroupName);
            Assert.False(ScreenerValueExtractor.IsCandleValueColumn(Side(c.MemberName)));
        }
    }

    [Fact]
    public void EveryMetric_IsACanonicalRegistryMember_AndADecimalPropertyOfTickerMetadata()
    {
        foreach (string metric in ScreenerCrossSectionalColumns.MetricMembers)
        {
            Assert.Single(WatchlistColumnRegistry.AllColumns, column => column.MemberName == metric);
            PropertyInfo? property = typeof(TickerMetadata).GetProperty(metric);
            Assert.NotNull(property);
            Assert.Equal(typeof(decimal?), property!.PropertyType);
        }
    }

    [Fact]
    public void TheNames_AreTheRegistryShortNamePlusTheKindLabel_AndTheKeysAreNoPropertyOfARow()
    {
        string[] labels = { "Percentile", "Quartile", "Sector Z" };
        foreach (CrossSectionalColumnDefinition definition in ScreenerCrossSectionalColumns.All)
        {
            WatchlistColumnMetadata metric = WatchlistColumnRegistry.AllColumns.Single(c => c.MemberName == definition.MetricMember);
            Assert.Equal(metric.DisplayName, definition.MetricName);
            Assert.Equal($"{metric.DisplayName} {labels[(int)definition.Kind]}", definition.Name);
            Assert.DoesNotContain(WatchlistColumnRegistry.AllColumns, c => c.MemberName == definition.MemberName);
            Assert.Null(typeof(TickerRow).GetProperty(definition.MemberName));
            Assert.Null(typeof(TickerMetadata).GetProperty(definition.MemberName));
        }
    }

    [Fact]
    public void EveryMetric_IsReadFromItsOwnMetadataProperty_ThroughThePlainColumnRead()
    {
        TickerMetadata metadata = TickerMetadata.Unknown with
        {
            TrailingPE = 101m, ForwardPE = 102m, PriceToBook = 103m, EnterpriseToEbitda = 104m, ReturnOnEquity = 105m,
            OperatingMargins = 106m, RevenueGrowth = 107m, EarningsGrowth = 108m, DividendYield = 109m, MarketCap = 110m,
        };
        var expected = new Dictionary<string, decimal>
        {
            ["TrailingPE"] = 101m, ["ForwardPE"] = 102m, ["PriceToBook"] = 103m, ["EnterpriseToEbitda"] = 104m, ["ReturnOnEquity"] = 105m,
            ["OperatingMargins"] = 106m, ["RevenueGrowth"] = 107m, ["EarningsGrowth"] = 108m, ["DividendYield"] = 109m, ["MarketCap"] = 110m,
        };

        Assert.Equal(expected.Keys.OrderBy(k => k, StringComparer.Ordinal), ScreenerCrossSectionalColumns.MetricMembers.OrderBy(k => k, StringComparer.Ordinal));
        foreach ((string metric, decimal value) in expected)
        {
            Assert.Equal(value, ScreenerValueExtractor.Default.ExtractMetadataColumnValue(metadata, metric));
            // the same number a plain Column condition of that metric reads
            Assert.Equal(value, ScreenerValueExtractor.Default.ExtractValueNullable(Side(metric), Bars(), metadata));
        }
    }

    [Fact]
    public void ANullMetric_ReadsAsNull_NotAsZero()
    {
        Assert.Null(ScreenerValueExtractor.Default.ExtractMetadataColumnValue(TickerMetadata.Unknown, "TrailingPE"));
    }

    [Fact]
    public void TryResolve_FindsByCatalogNameAndKey_IgnoringCaseAndSpaces_InAnyOfTheThreeNames()
    {
        CrossSectionalColumnDefinition expected = ScreenerCrossSectionalColumns.All.Single(d => d.Name == "Trailing P/E Percentile");

        foreach (ScreenerIndicatorSideConfig side in new[]
        {
            Side("Trailing P/E Percentile"),
            Side("trailing p/e percentile"),
            Side("TrailingPEPercentile"),
            Side(" TrailingPEPercentile "),
            new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, CustomDisplayName = "Trailing P/E Percentile" },
            new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, CustomDisplayName = "some description", OutputName = "TrailingPEPercentile" },
        })
        {
            Assert.True(ScreenerCrossSectionalColumns.TryResolve(side, out CrossSectionalColumnDefinition found));
            Assert.Same(expected, found);
        }
    }

    [Fact]
    public void TryResolve_RejectsOtherSides()
    {
        Assert.False(ScreenerCrossSectionalColumns.TryResolve(null, out _));
        Assert.False(ScreenerCrossSectionalColumns.TryResolve(Side("Trailing P/E"), out _));        // the metric column itself
        Assert.False(ScreenerCrossSectionalColumns.TryResolve(Side("RS Rating"), out _));
        Assert.False(ScreenerCrossSectionalColumns.TryResolve(Side(""), out _));
        Assert.False(ScreenerCrossSectionalColumns.TryResolve(
            new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Indicator, OutputName = "Trailing P/E Percentile" }, out _));
        Assert.False(ScreenerCrossSectionalColumns.TryFind(null, out _));
        Assert.False(ScreenerCrossSectionalColumns.TryFind("  ", out _));
    }

    [Fact]
    public void NoRelativeColumn_IsReadFromTheBars()
    {
        Assert.All(ScreenerCrossSectionalColumns.All, d => Assert.False(ScreenerValueExtractor.IsCandleValueColumn(Side(d.Name)), d.Name));
        Assert.All(ScreenerCrossSectionalColumns.All, d => Assert.False(ScreenerValueExtractor.IsCandleValueColumn(Side(d.MemberName)), d.MemberName));
    }

    // ---- the extractor -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Percentile", 66.5)]
    [InlineData("Quartile", 3)]
    [InlineData("Sector Z", -1.25)]
    public void TheExtractor_ReadsTheFigureOfItsKind_FromTheScansContext(string label, double expected)
    {
        IScreenerEvaluationContext context = ContextWith("TrailingPE", Symbol, Score);

        decimal? bars = ScreenerValueExtractor.Default.ExtractValueNullable(Side($"Trailing P/E {label}"), Bars(), default(TickerMetadata), null, Symbol, context);
        decimal? core = ScreenerValueExtractor.Default.ExtractValueNullable(
            Side($"Trailing P/E {label}"), Bars().Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList(), default(TickerMetadata), null, Symbol, context);
        decimal? sideFrame = ScreenerValueExtractor.Default.ExtractValueNullableOnSideFrame(
            Side($"Trailing P/E {label}"), Bars().Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToList(), default(TickerMetadata), null, Symbol, context);

        Assert.Equal((decimal)expected, bars);
        Assert.Equal(bars, core);
        Assert.Equal(bars, sideFrame);
    }

    [Fact]
    public void TheExtractor_GivesNull_AtAnOffsetAboveZero_WithoutAContext_ForAnotherSymbolOrMetric_AndForAnUndefinedZ()
    {
        IScreenerEvaluationContext context = ContextWith("TrailingPE", Symbol, Score);
        TickerMetadata none = default;

        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(Side("Trailing P/E Percentile", offset: 1), Bars(), none, null, Symbol, context));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(Side("Trailing P/E Percentile"), Bars(), none, null, Symbol, null));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(Side("Trailing P/E Percentile"), Bars(), none));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(Side("Trailing P/E Percentile"), Bars(), none, null, "MSFT", context));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(Side("Trailing P/E Percentile"), Bars(), none, null, null, context));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(Side("Forward P/E Percentile"), Bars(), none, null, Symbol, context));
        Assert.Null(ScreenerValueExtractor.Default.ExtractValueNullable(
            Side("Trailing P/E Sector Z"), Bars(), none, null, Symbol, ContextWith("TrailingPE", Symbol, Score with { SectorRobustZ = null })));
    }

    [Fact]
    public void TheMetricColumnItself_StillReadsItsMetadata_AndIgnoresTheContext()
    {
        TickerMetadata metadata = TickerMetadata.Unknown with { TrailingPE = 25m };
        IScreenerEvaluationContext context = ContextWith("TrailingPE", Symbol, Score);

        Assert.Equal(25m, ScreenerValueExtractor.Default.ExtractValueNullable(Side("Trailing P/E"), Bars(), metadata, null, Symbol, context));
    }

    // ---- the context chain --------------------------------------------------------------------------------------------

    [Fact]
    public void TheContext_AnswersItsScores_AndDelegatesEverythingElseToTheInnerContext()
    {
        var inner = new ScreenerEvaluationContext(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [Symbol] = 82 });

        IScreenerEvaluationContext context = ContextWith("TrailingPE", Symbol, Score, inner);

        Assert.Equal(Score, context.GetCrossSectionalScore("aapl", "TrailingPE"));
        Assert.Equal(82, context.GetRsRating(Symbol));
        Assert.Null(context.GetCrossSectionalScore("MSFT", "TrailingPE"));
        Assert.Null(context.GetCrossSectionalScore(Symbol, "ForwardPE"));
        Assert.Null(context.GetCrossSectionalScore(" ", "TrailingPE"));
        Assert.Null(context.GetCrossSectionalScore(null, "TrailingPE"));
    }

    [Fact]
    public void AContextBuiltBeforeTheScoresWereChained_StillAnswersThemThroughMerge()
    {
        IScreenerEvaluationContext chained = ContextWith("TrailingPE", Symbol, Score);

        IScreenerEvaluationContext merged = ScreenerEvaluationContext.Merge(chained, universeBreadths: null, scanTimeFrame: TimeFrame.D1);

        Assert.Equal(Score, merged.GetCrossSectionalScore(Symbol, "TrailingPE"));
        Assert.Equal(TimeFrame.D1, merged.ScanTimeFrame);
    }

    [Fact]
    public void AnAsOfDate_BlocksTheScores_WhicheverContextOfTheChainCarriesIt()
    {
        var asOf = new DateOnly(2024, 6, 3);
        IScreenerEvaluationContext scores = ContextWith("TrailingPE", Symbol, Score);

        IScreenerEvaluationContext asOfOverScores = ScreenerEvaluationContext.ForAsOfDate(asOf, scores);
        IScreenerEvaluationContext scoresOverAsOf = ContextWith("TrailingPE", Symbol, Score, ScreenerEvaluationContext.ForAsOfDate(asOf));
        IScreenerEvaluationContext mergedAsOf = ScreenerEvaluationContext.Merge(scores, null, null, asOf);

        Assert.Null(asOfOverScores.GetCrossSectionalScore(Symbol, "TrailingPE"));
        Assert.Null(scoresOverAsOf.GetCrossSectionalScore(Symbol, "TrailingPE"));
        Assert.Null(mergedAsOf.GetCrossSectionalScore(Symbol, "TrailingPE"));
        Assert.Null(ScreenerEvaluationContext.Empty.GetCrossSectionalScore(Symbol, "TrailingPE"));
    }

    [Fact]
    public void AContextThatPredatesTheMember_AnswersNull()
    {
        IScreenerEvaluationContext legacy = new LegacyContext();

        Assert.Null(legacy.GetCrossSectionalScore(Symbol, "TrailingPE"));
        Assert.Null(ContextWith("TrailingPE", Symbol, Score, legacy).GetCrossSectionalScore("MSFT", "TrailingPE"));
    }

    // ---- the catalog --------------------------------------------------------------------------------------------------

    [Fact]
    public void OnlyTheScreenerCatalog_OffersTheRelativeColumns_InTheGroupOfTheirMetric()
    {
        var provider = new ScreenerCatalogProvider();
        IReadOnlyList<ScreenerCatalogItem> forScreener = provider.GetCatalogItemsForScreener(IndicatorFactory.Default);
        IReadOnlyList<ScreenerCatalogItem> plain = provider.GetCatalogItems(IndicatorFactory.Default);

        foreach (CrossSectionalColumnDefinition definition in ScreenerCrossSectionalColumns.All)
        {
            ScreenerCatalogItem item = Assert.Single(forScreener, i => i.CategoryType == ScreenerItemCategoryType.Column && i.ShortName == definition.Name);
            ScreenerCatalogItem metric = Assert.Single(forScreener, i => i.CategoryType == ScreenerItemCategoryType.Column && i.ColumnMemberName == definition.MetricMember);
            Assert.Equal(definition.MemberName, item.ColumnMemberName);
            Assert.Equal(metric.GroupName, item.GroupName);
            Assert.Equal(definition.Description, item.DisplayName);
            Assert.DoesNotContain(plain, i => i.ShortName == definition.Name || i.ColumnMemberName == definition.MemberName);
        }

        Assert.Equal(plain.Count + 30 + ScreenerOnlyIndicatorCount(plain, forScreener), forScreener.Count);
    }

    private static int ScreenerOnlyIndicatorCount(IReadOnlyList<ScreenerCatalogItem> plain, IReadOnlyList<ScreenerCatalogItem> forScreener)
        => forScreener.Count(i => i.CategoryType == ScreenerItemCategoryType.Indicator) - plain.Count(i => i.CategoryType == ScreenerItemCategoryType.Indicator);

    private sealed class LegacyContext : IScreenerEvaluationContext
    {
        public int? GetRsRating(string? symbol) => null;
    }
}
