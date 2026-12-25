using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Fundamentals;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

public sealed class ScreenerFiledColumnsTests
{
    private static readonly ScreenerCatalogProvider Provider = new();
    private static readonly IIndicatorFactory Factory = IndicatorFactory.Default;

    [Fact]
    public void All_CoversAll40RawItemsAnd26DerivedMetrics_WithZeroRegistryOrRelativeCollisions()
    {
        Assert.Equal(40 + 26, ScreenerFiledColumns.All.Count);
        Assert.Equal(FundamentalItemsCatalog.All.Count, ScreenerFiledColumns.All.Count(c => !c.IsDerived));
        Assert.Equal(FiledMetricsCalculator.AllDefinitions.Count, ScreenerFiledColumns.All.Count(c => c.IsDerived));

        var filedNames = ScreenerFiledColumns.All.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var filedMembers = ScreenerFiledColumns.All.Select(c => c.MemberName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(ScreenerFiledColumns.All.Count, filedNames.Count);
        Assert.Equal(ScreenerFiledColumns.All.Count, filedMembers.Count);

        foreach (WatchlistColumnMetadata col in WatchlistColumnRegistry.AllColumns)
        {
            Assert.DoesNotContain(col.MemberName, filedNames);
            Assert.DoesNotContain(col.MemberName, filedMembers);
            if (!string.IsNullOrWhiteSpace(col.DisplayName))
            {
                Assert.DoesNotContain(col.DisplayName, filedNames);
                Assert.DoesNotContain(col.DisplayName, filedMembers);
            }
            if (!string.IsNullOrWhiteSpace(col.Description))
            {
                Assert.DoesNotContain(col.Description, filedNames);
                Assert.DoesNotContain(col.Description, filedMembers);
            }
        }

        foreach (CrossSectionalColumnDefinition rel in ScreenerCrossSectionalColumns.All)
        {
            Assert.DoesNotContain(rel.Name, filedNames);
            Assert.DoesNotContain(rel.MemberName, filedNames);
            Assert.DoesNotContain(rel.Name, filedMembers);
            Assert.DoesNotContain(rel.MemberName, filedMembers);
        }

        // Spec-mandated disclosures on specific derived columns
        Assert.True(ScreenerFiledColumns.TryFind("FiledConsecutiveDividendYears", out var divYears));
        Assert.Contains("NOT a count of dividend increases", divYears.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(ScreenerFiledColumns.TryFind("FiledAltmanZ", out var altman));
        Assert.Contains("1968 manufacturing formula", altman.Description, StringComparison.OrdinalIgnoreCase);

        Assert.True(ScreenerFiledColumns.TryFind("FiledOwnerEarnings", out var owner));
        Assert.Contains("ALL capital expenditure", owner.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScreenerCatalogProvider_ExcludesFiledColumnsByDefault_IncludesWhenRequested()
    {
        IReadOnlyList<ScreenerCatalogItem> plain = Provider.GetCatalogItems(Factory);
        IReadOnlyList<ScreenerCatalogItem> guiScreener = Provider.GetCatalogItemsForScreener(Factory);
        IReadOnlyList<ScreenerCatalogItem> mcpScreener = Provider.GetCatalogItemsForScreener(Factory, includeFiledColumns: true);

        Assert.DoesNotContain(plain, i => ScreenerFiledColumns.TryFind(i.ShortName, out _));
        Assert.DoesNotContain(guiScreener, i => ScreenerFiledColumns.TryFind(i.ShortName, out _));

        var mcpFiled = mcpScreener.Where(i => i.CategoryType == ScreenerItemCategoryType.Column && ScreenerFiledColumns.TryFind(i.ShortName, out _)).ToList();
        Assert.Equal(ScreenerFiledColumns.All.Count, mcpFiled.Count);
        Assert.Equal(guiScreener.Count + ScreenerFiledColumns.All.Count + ScreenerCrossSectionalColumns.Filed.Count, mcpScreener.Count);
    }

    [Fact]
    public void ScreenerIndicatorSideConfig_FiscalOffset_ClonesPersistsAndFormatsHeaderTitle()
    {
        var side = new ScreenerIndicatorSideConfig
        {
            CategoryType = ScreenerItemCategoryType.Column,
            OutputName = "Filed Revenue",
            CustomDisplayName = "Filed Revenue",
            FiscalOffset = 3,
        };

        Assert.Equal("Filed Revenue [FY-3]", side.GetColumnHeaderTitle());
        var zeroSide = side.Clone();
        zeroSide.FiscalOffset = 0;
        Assert.Equal("Filed Revenue", zeroSide.GetColumnHeaderTitle());

        ScreenerIndicatorSideConfig cloned = side.Clone();
        Assert.Equal(3, cloned.FiscalOffset);

        string json = JsonSerializer.Serialize(side);
        var roundTripped = JsonSerializer.Deserialize<ScreenerIndicatorSideConfig>(json);
        Assert.NotNull(roundTripped);
        Assert.Equal(3, roundTripped!.FiscalOffset);
    }

    [Fact]
    public void ScreenerEvaluationContext_WrappersForwardFiledValues_AndAsOfDateDoesNotBlockThem()
    {
        var filedMap = new Dictionary<FiledLookupKey, IReadOnlyDictionary<string, FiledValue>>(FiledLookupKeyComparer.Instance)
        {
            [new FiledLookupKey("FiledRevenue", 1)] = new Dictionary<string, FiledValue>(StringComparer.OrdinalIgnoreCase)
            {
                ["MSFT"] = FiledValue.Of(250_000m)
            }
        };

        IScreenerEvaluationContext baseFiled = ScreenerEvaluationContext.WithFiled(null, filedMap);
        IScreenerEvaluationContext wrappedAsOf = ScreenerEvaluationContext.ForAsOfDate(new DateOnly(2025, 6, 1), baseFiled);
        IScreenerEvaluationContext wrappedCross = ScreenerEvaluationContext.WithCrossSectional(
            wrappedAsOf,
            new Dictionary<string, IReadOnlyDictionary<string, StockAnalyzer.Core.Analysis.CrossSectionalScore>>(StringComparer.Ordinal));
        IScreenerEvaluationContext wrappedMerge = ScreenerEvaluationContext.Merge(
            wrappedCross,
            universeBreadths: null,
            scanTimeFrame: TimeFrame.W1,
            asOfDate: new DateOnly(2025, 6, 1));

        foreach (IScreenerEvaluationContext ctx in new[] { baseFiled, wrappedAsOf, wrappedCross, wrappedMerge })
        {
            Assert.True(ctx.HasFiled("FiledRevenue", 1));
            Assert.False(ctx.HasFiled("FiledRevenue", 0));
            Assert.Equal(250_000m, ctx.GetFiled("MSFT", "FiledRevenue", 1)?.Value);
        }
    }
}
