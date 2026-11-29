using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Moq;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services.Screener;

/// <summary>
/// The two passes of the relative Screener columns: <see cref="ScreenerCrossSectionalInspector"/> (which metrics a condition reads, one scoring per scan) and
/// <see cref="ScreenerService"/> (the scan itself, chained onto any other context, never with an as-of date).
/// </summary>
public sealed class ScreenerCrossSectionalScanTests
{
    private readonly ITestOutputHelper _output;

    public ScreenerCrossSectionalScanTests(ITestOutputHelper output) => _output = output;

    private static ScreenerIndicatorSideConfig Column(string name, int offset = 0)
        => new() { CategoryType = ScreenerItemCategoryType.Column, OutputName = name, Offset = offset };

    private static ScreenerIndicatorEntry Compare(string column, ComparisonOperator op, decimal value, bool enabled = true, int offset = 0)
        => new()
        {
            LeftHand = Column(column, offset),
            Operator = op,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = value,
            IsEnabled = enabled,
        };

    private static ScreenerConditionTreeCondition Tree(LogicalOperator op, params ScreenerIndicatorEntry[] entries)
        => new(new ScreenerConditionGroup(op, entries.Select(e => (IScreenerConditionNode)new ScreenerConditionLeaf(e)).ToImmutableArray()));

    private static TickerMetadata Meta(string sector, decimal? pe = null, decimal? forwardPe = null)
        => TickerMetadata.Unknown with { ShortName = "x", Sector = sector, TrailingPE = pe, ForwardPE = forwardPe };

    // ---- the inspector ------------------------------------------------------------------------------------------------

    [Fact]
    public void ReferencedMetrics_ListsTheDistinctMetricsOfEnabledSides_InOrderOfFirstUse()
    {
        ScreenerConditionTreeCondition tree = Tree(
            LogicalOperator.And,
            Compare("Forward P/E Quartile", ComparisonOperator.GreaterThan, 1),
            Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 1),
            Compare("Forward P/E Percentile", ComparisonOperator.GreaterThan, 1),
            Compare("Market Cap Percentile", ComparisonOperator.GreaterThan, 1, enabled: false),
            Compare("Trailing P/E", ComparisonOperator.GreaterThan, 1),
            Compare("Close", ComparisonOperator.GreaterThan, 1));

        Assert.Equal(new[] { "ForwardPE", "TrailingPE" }, ScreenerCrossSectionalInspector.ReferencedMetrics(tree));
        Assert.True(ScreenerCrossSectionalInspector.UsesCrossSectional(tree));
    }

    [Fact]
    public void ReferencedMetrics_SeesTheRightHandSide_ASingleEntry_AndNestedGroups()
    {
        var rightHand = new ScreenerIndicatorEntry
        {
            LeftHand = Column("Close"),
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.Indicator,
            RightHand = Column("ROE Percentile"),
            IsEnabled = true,
        };
        var nested = new ScreenerConditionTreeCondition(new ScreenerConditionGroup(
            LogicalOperator.Or,
            ImmutableArray.Create<IScreenerConditionNode>(
                new ScreenerConditionLeaf(Compare("Close", ComparisonOperator.GreaterThan, 1)),
                new ScreenerConditionGroup(LogicalOperator.And, ImmutableArray.Create<IScreenerConditionNode>(new ScreenerConditionLeaf(Compare("EV/EBITDA Sector Z", ComparisonOperator.LessThan, 1)))))));

        Assert.Equal(new[] { "ReturnOnEquity" }, ScreenerCrossSectionalInspector.ReferencedMetrics(rightHand));
        Assert.Equal(new[] { "EnterpriseToEbitda" }, ScreenerCrossSectionalInspector.ReferencedMetrics(nested));
    }

    [Fact]
    public void ReferencedMetrics_OfTheComparisons_EqualsThatOfTheCondition()
    {
        ScreenerIndicatorEntry[] entries =
        {
            Compare("Market Cap Quartile", ComparisonOperator.GreaterThan, 1),
            Compare("Close", ComparisonOperator.GreaterThan, 1),
            Compare("Dividend Yield Percentile", ComparisonOperator.GreaterThan, 1, enabled: false),
            Compare("Market Cap Sector Z", ComparisonOperator.GreaterThan, 1),
        };

        Assert.Equal(new[] { "MarketCap" }, ScreenerCrossSectionalInspector.ReferencedMetrics((IEnumerable<ScreenerIndicatorEntry>)entries));
        Assert.Equal(ScreenerCrossSectionalInspector.ReferencedMetrics(Tree(LogicalOperator.And, entries)), ScreenerCrossSectionalInspector.ReferencedMetrics((IEnumerable<ScreenerIndicatorEntry>)entries));
        Assert.Empty(ScreenerCrossSectionalInspector.ReferencedMetrics((IEnumerable<ScreenerIndicatorEntry>?)null));
    }

    [Fact]
    public void ReferencedMetrics_IsEmpty_ForNoRelativeColumn()
    {
        Assert.Empty(ScreenerCrossSectionalInspector.ReferencedMetrics((IScreeningCondition?)null));
        Assert.Empty(ScreenerCrossSectionalInspector.ReferencedMetrics(Tree(LogicalOperator.And, Compare("Close", ComparisonOperator.GreaterThan, 1))));
        Assert.False(ScreenerCrossSectionalInspector.UsesCrossSectional(Tree(LogicalOperator.And, Compare("RS Rating", ComparisonOperator.GreaterThan, 1))));
    }

    [Fact]
    public async Task ComputeContext_ReadsEachDistinctSymbolOnce_AndScoresOnlyTheListedMetrics()
    {
        var metadata = new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = Meta("Tech", pe: 10m, forwardPe: 1m),
            ["B"] = Meta("Tech", pe: 20m, forwardPe: 2m),
            ["C"] = Meta("Tech", pe: 30m, forwardPe: 3m),
            ["D"] = Meta("Energy", pe: 40m, forwardPe: 4m),
        };
        int reads = 0;

        IScreenerEvaluationContext context = await ScreenerCrossSectionalInspector.ComputeContextAsync(
            new[] { "A", "B", "C", "D", "a", " ", "B" },
            new[] { "TrailingPE" },
            symbol => { Interlocked.Increment(ref reads); return Task.FromResult(metadata[symbol]); },
            inner: null);

        Assert.Equal(4, reads);   // once per distinct symbol, not per metric and not per duplicate
        Assert.Equal(0m, context.GetCrossSectionalScore("A", "TrailingPE")!.Value.Percentile);
        Assert.Equal(100m, context.GetCrossSectionalScore("D", "TrailingPE")!.Value.Percentile);
        Assert.Equal(1, context.GetCrossSectionalScore("D", "TrailingPE")!.Value.RankDescending);
        Assert.Equal(20m, context.GetCrossSectionalScore("B", "TrailingPE")!.Value.SectorMedian);
        Assert.Null(context.GetCrossSectionalScore("B", "ForwardPE"));   // not listed: not computed
    }

    [Fact]
    public async Task ComputeContext_LeavesNullValuesOutOfThePopulation_AndTakesTheSectorFromTheMetadata_WithoutASignFilter()
    {
        var metadata = new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["A"] = Meta("Tech", pe: -5m),   // a negative P/E is a value like any other
            ["B"] = Meta("Tech", pe: 10m),
            ["C"] = Meta("Tech", pe: 20m),
            ["D"] = Meta("Tech", pe: null),  // no value: not in the population
        };

        IScreenerEvaluationContext context = await ScreenerCrossSectionalInspector.ComputeContextAsync(
            new[] { "A", "B", "C", "D" }, new[] { "TrailingPE" }, symbol => Task.FromResult(metadata[symbol]), null);

        Assert.Equal(0m, context.GetCrossSectionalScore("A", "TrailingPE")!.Value.Percentile);
        Assert.Equal(50m, context.GetCrossSectionalScore("B", "TrailingPE")!.Value.Percentile);
        Assert.Equal(100m, context.GetCrossSectionalScore("C", "TrailingPE")!.Value.Percentile);
        Assert.Null(context.GetCrossSectionalScore("D", "TrailingPE"));
        Assert.Equal(10m, context.GetCrossSectionalScore("A", "TrailingPE")!.Value.SectorMedian);
        Assert.NotNull(context.GetCrossSectionalScore("C", "TrailingPE")!.Value.SectorRobustZ);   // three valued members in the sector
    }

    [Fact]
    public async Task ComputeContext_KeepsTheInnerContext_AndReadsNothingWithoutMetricsOrSymbols()
    {
        var inner = new ScreenerEvaluationContext(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["A"] = 77 });
        int reads = 0;
        Task<TickerMetadata> Load(string symbol) { reads++; return Task.FromResult(Meta("Tech", 1m)); }

        IScreenerEvaluationContext chained = await ScreenerCrossSectionalInspector.ComputeContextAsync(new[] { "A" }, new[] { "TrailingPE" }, Load, inner);
        IScreenerEvaluationContext noMetrics = await ScreenerCrossSectionalInspector.ComputeContextAsync(new[] { "A" }, Array.Empty<string>(), Load, inner);
        IScreenerEvaluationContext noSymbols = await ScreenerCrossSectionalInspector.ComputeContextAsync(Array.Empty<string>(), new[] { "TrailingPE" }, Load, inner);
        IScreenerEvaluationContext nothingAtAll = await ScreenerCrossSectionalInspector.ComputeContextAsync(null, null, Load, null);

        Assert.Equal(77, chained.GetRsRating("A"));
        Assert.NotNull(chained.GetCrossSectionalScore("A", "TrailingPE"));
        Assert.Same(inner, noMetrics);
        Assert.Same(inner, noSymbols);
        Assert.Same(ScreenerEvaluationContext.Empty, nothingAtAll);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task ComputeContext_StopsOnCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ScreenerCrossSectionalInspector.ComputeContextAsync(
            new[] { "A", "B" }, new[] { "TrailingPE" }, _ => Task.FromResult(Meta("Tech", 1m)), null, cts.Token));
    }

    // ---- the scan ------------------------------------------------------------------------------------------------------

    private static (ScreenerService Service, FakeMarketDataProvider Provider) CreateService(IReadOnlyDictionary<string, TickerMetadata> metadata)
    {
        List<CandleData> bars = Enumerable.Range(0, 5).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 100L)).ToList();
        var data = metadata.Keys.ToDictionary(symbol => symbol, _ => (IReadOnlyList<CandleData>)bars, StringComparer.OrdinalIgnoreCase);
        var provider = new FakeMarketDataProvider(data, metadata);
        var dataService = new Mock<IDataService>();
        dataService
            .Setup(d => d.LoadCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>()))
            .ReturnsAsync((string symbol, TimeFrame _, int count) => data.TryGetValue(symbol, out var list) ? list.TakeLast(count).ToList() : (IReadOnlyList<CandleData>)Array.Empty<CandleData>());
        return (new ScreenerService(dataService.Object, new PythonIpcTestSettingsBase(), new IMarketDataProvider[] { provider }), provider);
    }

    private static Dictionary<string, TickerMetadata> FourSymbols() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["AAA"] = Meta("Tech", pe: 10m),
        ["BBB"] = Meta("Tech", pe: 25m),
        ["CCC"] = Meta("Tech", pe: 40m),
        ["DDD"] = Meta("Tech", pe: 60m),
    };

    private static readonly List<string> Universe = new() { "AAA", "BBB", "CCC", "DDD" };

    private static Task<List<string>> ScanAsync(ScreenerService service, IScreeningCondition condition, IScreenerEvaluationContext? context = null)
        => service.ScreenAsync(Universe, condition, TimeFrame.D1, secondary: null, context, new Progress<int>(), CancellationToken.None);

    [Fact]
    public async Task TheScan_FiltersByPercentile_Quartile_AndSectorZ_OverTheScannedSymbols()
    {
        (ScreenerService service, _) = CreateService(FourSymbols());

        // percentiles 0, 33.3.., 66.6.., 100; quartiles 1, 2, 3, 4; sector median 32.5 and MAD 15 -> sigma 22.239
        List<string> percentile = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 50)));
        List<string> quartile = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Quartile", ComparisonOperator.Equal, 3)));
        List<string> sectorZ = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Sector Z", ComparisonOperator.GreaterThan, 1)));

        Assert.Equal(new[] { "CCC", "DDD" }, percentile.OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal(new[] { "CCC" }, quartile);
        Assert.Equal(new[] { "DDD" }, sectorZ);   // (60 - 32.5) / 22.24 = 1.24; (40 - 32.5) / 22.24 = 0.34
    }

    [Fact]
    public async Task TheScan_ReadsEachSymbolsMetadataOnceMoreOnlyWhenARelativeColumnIsUsed()
    {
        (ScreenerService withoutRelative, FakeMarketDataProvider plain) = CreateService(FourSymbols());
        (ScreenerService withRelative, FakeMarketDataProvider relative) = CreateService(FourSymbols());
        (ScreenerService twoRelative, FakeMarketDataProvider two) = CreateService(FourSymbols());

        await ScanAsync(withoutRelative, Tree(LogicalOperator.And, Compare("Trailing P/E", ComparisonOperator.GreaterThan, 0)));
        await ScanAsync(withRelative, Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 0)));
        await ScanAsync(twoRelative, Tree(
            LogicalOperator.And,
            Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 0),
            Compare("Trailing P/E Quartile", ComparisonOperator.GreaterThan, 0),
            Compare("Trailing P/E Sector Z", ComparisonOperator.GreaterThan, -100)));

        Assert.Equal(4, plain.MetadataRequests);       // pass 2 only: nothing is precomputed for a plain scan
        Assert.Equal(8, relative.MetadataRequests);    // pass 1 (one read per symbol) + pass 2
        Assert.Equal(8, two.MetadataRequests);         // three relative columns of one metric: still one scoring pass
    }

    [Fact]
    public async Task TheScan_DoesNotScoreAMetricTheCallerAlreadyScored()
    {
        (ScreenerService service, FakeMarketDataProvider provider) = CreateService(FourSymbols());
        IScreenerEvaluationContext scored = await ScreenerCrossSectionalInspector.ComputeContextAsync(
            Universe, new[] { "TrailingPE" }, symbol => Task.FromResult(FourSymbols()[symbol]), inner: null);

        List<string> matched = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 50)), scored);

        Assert.Equal(new[] { "CCC", "DDD" }, matched.OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal(4, provider.MetadataRequests);   // the evaluation of the symbols only: the scan scored nothing again
    }

    [Fact]
    public async Task TheScan_ScoresOnlyTheMetricsTheCallerDidNotScore()
    {
        (ScreenerService service, FakeMarketDataProvider provider) = CreateService(FourSymbols());
        IScreenerEvaluationContext scored = await ScreenerCrossSectionalInspector.ComputeContextAsync(
            Universe, new[] { "TrailingPE" }, symbol => Task.FromResult(FourSymbols()[symbol]), inner: null);

        List<string> matched = await ScanAsync(
            service,
            Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 50), Compare("Forward P/E Percentile", ComparisonOperator.GreaterThanOrEqual, 0)),
            scored);

        Assert.Empty(matched);                        // nobody has a forward P/E in this fixture: no value, no match
        Assert.Equal(8, provider.MetadataRequests);   // the second metric was scored by the scan (one read per symbol) on top of the evaluation
    }

    [Fact]
    public void HasCrossSectionalMetric_FollowsTheChain_AndIsFalseForAnAsOfDate()
    {
        IScreenerEvaluationContext chained = ScreenerEvaluationContext.WithCrossSectional(
            ScreenerEvaluationContext.WithCrossSectional(
                null,
                new Dictionary<string, IReadOnlyDictionary<string, CrossSectionalScore>> { ["ForwardPE"] = new Dictionary<string, CrossSectionalScore>() }),
            new Dictionary<string, IReadOnlyDictionary<string, CrossSectionalScore>> { ["TrailingPE"] = new Dictionary<string, CrossSectionalScore>() });

        Assert.True(chained.HasCrossSectionalMetric("TrailingPE"));
        Assert.True(chained.HasCrossSectionalMetric("ForwardPE"));
        Assert.False(chained.HasCrossSectionalMetric("MarketCap"));
        Assert.False(ScreenerEvaluationContext.ForAsOfDate(new DateOnly(2024, 1, 3), chained).HasCrossSectionalMetric("TrailingPE"));
        Assert.False(ScreenerEvaluationContext.Empty.HasCrossSectionalMetric("TrailingPE"));
        Assert.False(((IScreenerEvaluationContext)new LegacyContextForChain()).HasCrossSectionalMetric("TrailingPE"));
    }

    [Fact]
    public async Task AGatewayThatDoesNotOverrideTheScoring_ReturnsTheBaseContext()
    {
        var gateway = new Mock<StockAnalyzer.Core.ReadOnly.IReadOnlyStockAnalyzerGateway> { CallBase = true };
        IScreenerEvaluationContext baseContext = ScreenerEvaluationContext.Empty;

        IScreenerEvaluationContext? result = await gateway.Object.EvaluateCrossSectionalContextAsync(Universe, new[] { "TrailingPE" }, baseContext);

        Assert.Same(baseContext, result);
    }

    private sealed class LegacyContextForChain : IScreenerEvaluationContext
    {
        public int? GetRsRating(string? symbol) => null;
    }

    [Fact]
    public async Task TheScan_AtAnOffsetAboveZero_FindsNoValue()
    {
        (ScreenerService service, _) = CreateService(FourSymbols());

        List<string> matched = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThanOrEqual, 0, offset: 1)));

        Assert.Empty(matched);
    }

    [Fact]
    public async Task TheScan_WithAnAsOfDate_NeverUsesTheRelativeColumns_AndDoesNotScoreThem()
    {
        (ScreenerService service, FakeMarketDataProvider provider) = CreateService(FourSymbols());
        IScreenerEvaluationContext asOf = ScreenerEvaluationContext.ForAsOfDate(new DateOnly(2024, 1, 3));

        List<string> matched = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThanOrEqual, 0)), asOf);

        Assert.Empty(matched);
        Assert.Equal(4, provider.MetadataRequests);   // no scoring pass
    }

    [Fact]
    public async Task TheScan_ChainsTheScoresOntoAProvidedContext_SoRsRatingKeepsWorking()
    {
        (ScreenerService service, _) = CreateService(FourSymbols());
        var rs = new ScreenerEvaluationContext(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["AAA"] = 90, ["BBB"] = 90, ["CCC"] = 90, ["DDD"] = 10 });

        List<string> matched = await ScanAsync(
            service,
            Tree(LogicalOperator.And, Compare("RS Rating", ComparisonOperator.GreaterThan, 50), Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 50)),
            rs);

        Assert.Equal(new[] { "CCC" }, matched);   // RS 90 for AAA/BBB/CCC; percentile above 50 for CCC/DDD
    }

    [Fact]
    public async Task TheScan_AMetricWithoutValues_MatchesNothing_AndASymbolWithoutOneIsNotRanked()
    {
        var metadata = FourSymbols();
        metadata["DDD"] = Meta("Tech", pe: null);
        (ScreenerService service, _) = CreateService(metadata);

        List<string> matched = await ScanAsync(service, Tree(LogicalOperator.And, Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThanOrEqual, 0)));

        Assert.Equal(new[] { "AAA", "BBB", "CCC" }, matched.OrderBy(s => s, StringComparer.Ordinal));   // DDD has no value: false, as every comparison on a missing value
    }

    // ---- measurement (no claim: the numbers go into the completion report) ----------------------------------------

    [Theory]
    [InlineData(1000)]
    [InlineData(5000)]
    public async Task Measurement_OfTheFirstPass_ForAUniverseOfThatSize(int symbolCount)
    {
        var random = new Random(2026);
        string[] sectors = { "Tech", "Energy", "Health", "Finance", "Utilities", "Industrials", "Materials", "Staples" };
        var symbols = Enumerable.Range(0, symbolCount).Select(i => $"S{i:D5}").ToArray();
        var metadata = symbols.ToDictionary(
            s => s,
            s => TickerMetadata.Unknown with
            {
                Sector = sectors[random.Next(sectors.Length)],
                TrailingPE = random.Next(5, 80),
                ForwardPE = random.Next(5, 80),
                MarketCap = random.Next(1_000, 2_000_000),
            },
            StringComparer.Ordinal);
        var metrics = new[] { "TrailingPE", "ForwardPE", "MarketCap" };
        Task<TickerMetadata> Load(string symbol) => Task.FromResult(metadata[symbol]);

        // one warm-up run (JIT), then the measured run
        await ScreenerCrossSectionalInspector.ComputeContextAsync(symbols, metrics, Load, null);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long gen0 = GC.CollectionCount(0);
        var watch = Stopwatch.StartNew();
        IScreenerEvaluationContext context = await ScreenerCrossSectionalInspector.ComputeContextAsync(symbols, metrics, Load, null);
        watch.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        _output.WriteLine($"MEASURED symbols={symbolCount} metrics={metrics.Length} elapsedMs={watch.Elapsed.TotalMilliseconds:F2} allocatedBytes={allocated} ({allocated / (double)(symbolCount * metrics.Length):F0} B per symbol-metric) gen0Collections={GC.CollectionCount(0) - gen0}");

        Assert.NotNull(context.GetCrossSectionalScore(symbols[0], "TrailingPE"));
        Assert.NotNull(context.GetCrossSectionalScore(symbols[^1], "MarketCap"));
    }
}
