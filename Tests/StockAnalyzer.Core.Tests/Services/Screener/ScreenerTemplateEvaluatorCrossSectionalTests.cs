using System;
using System.Collections.Generic;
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
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

/// <summary>
/// A template with several entries that read relative columns scores them ONCE for the whole template (like RS Rating), not once per entry; the answer is unchanged.
/// </summary>
public sealed class ScreenerTemplateEvaluatorCrossSectionalTests
{
    private static readonly List<string> Universe = new() { "AAA", "BBB", "CCC", "DDD" };

    private static ScreenerIndicatorEntry Compare(string column, ComparisonOperator op, decimal value, LogicalOperator logical = LogicalOperator.And)
        => new()
        {
            LeftHand = new ScreenerIndicatorSideConfig { CategoryType = ScreenerItemCategoryType.Column, OutputName = column },
            Operator = op,
            TargetMode = RightHandTargetMode.NumericValue,
            RightNumericValue = value,
            IsEnabled = true,
            LogicalOperator = logical,
        };

    private static ScreenerIndicatorTemplate Template(params ScreenerIndicatorEntry[] entries)
    {
        var template = new ScreenerIndicatorTemplate { Name = "Relative" };
        template.SetEntries(entries);
        return template;
    }

    private static (ScreenerTemplateEvaluator Evaluator, FakeMarketDataProvider Provider) Create(IRsRatingClosesProvider? serviceRsProvider = null, IRsRatingClosesProvider? evaluatorRsProvider = null)
    {
        // percentiles of the trailing P/E: 0, 33.3, 66.7, 100 -> quartiles 1, 2, 3, 4
        var metadata = new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 10m },
            ["BBB"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 25m },
            ["CCC"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 40m },
            ["DDD"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 60m },
        };
        List<CandleData> bars = Enumerable.Range(0, 5).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i), 10m, 11m, 9m, 10m, 100L)).ToList();
        var data = metadata.Keys.ToDictionary(symbol => symbol, _ => (IReadOnlyList<CandleData>)bars, StringComparer.OrdinalIgnoreCase);
        var provider = new FakeMarketDataProvider(data, metadata);
        var dataService = new Mock<IDataService>();
        dataService
            .Setup(d => d.LoadCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>()))
            .ReturnsAsync((string symbol, TimeFrame _, int count) => data.TryGetValue(symbol, out var list) ? list.TakeLast(count).ToList() : (IReadOnlyList<CandleData>)Array.Empty<CandleData>());
        var service = new ScreenerService(dataService.Object, new PythonIpcTestSettingsBase(), new IMarketDataProvider[] { provider }, rsRatingClosesProvider: serviceRsProvider);
        return (new ScreenerTemplateEvaluator(service, evaluatorRsProvider), provider);
    }

    private static ScreenerIndicatorTemplate ThreeRelativeEntries() => Template(
        Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 50),
        Compare("Trailing P/E Quartile", ComparisonOperator.GreaterThanOrEqual, 3),
        Compare("Trailing P/E Sector Z", ComparisonOperator.GreaterThan, -100));

    [Fact]
    public async Task EvaluateAsync_ScoresTheRelativeColumnsOnceForTheWholeTemplate()
    {
        (ScreenerTemplateEvaluator evaluator, FakeMarketDataProvider provider) = Create();

        HashSet<string> matched = await evaluator.EvaluateAsync(Universe, ThreeRelativeEntries(), TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        Assert.Equal(new[] { "CCC", "DDD" }, matched.OrderBy(s => s, StringComparer.Ordinal));
        // one scoring pass (4 reads) + the evaluation of each of the 3 entries (4 reads each); scoring per entry would be 24
        Assert.Equal(4 + (3 * 4), provider.MetadataRequests);
    }

    [Fact]
    public async Task EvaluateWithSideFramesReportAsync_ScoresTheRelativeColumnsOnceForTheWholeTemplate()
    {
        (ScreenerTemplateEvaluator evaluator, FakeMarketDataProvider provider) = Create();

        ScreenerSideFramesResult result = await evaluator.EvaluateWithSideFramesReportAsync(
            Universe, ThreeRelativeEntries(), new ScreenerBarSelection(null, ScreenerBarSelection.DefaultCompleteBarsOnly), new Progress<int>(), CancellationToken.None);

        Assert.Equal(new[] { "CCC", "DDD" }, result.Matched.OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal(4 + (3 * 4), provider.MetadataRequests);
    }

    [Fact]
    public async Task EvaluateAsync_WithAnAsOfContext_ScoresNothing_AndTheColumnsAreMissing()
    {
        (ScreenerTemplateEvaluator evaluator, _) = Create();
        IScreenerEvaluationContext asOf = ScreenerEvaluationContext.ForAsOfDate(new DateOnly(2024, 1, 5));

        HashSet<string> matched = await evaluator.EvaluateAsync(Universe, ThreeRelativeEntries(), TimeFrame.D1, secondary: null, asOf, new Progress<int>(), CancellationToken.None);

        Assert.Empty(matched);
    }

    // ---- RS Rating and the relative columns in one template ------------------------------------------------------------

    /// <summary>RS Rating closes for the four symbols: the ratings come out as AAA 1, DDD 34, BBB 66, CCC 99.</summary>
    private sealed class FixedRsRatingClosesProvider : IRsRatingClosesProvider
    {
        private static readonly Dictionary<string, RsRatingCloses> Closes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = new(100m, 100m, 100m, 100m, 100m),
            ["BBB"] = new(110m, 100m, 100m, 100m, 100m),
            ["CCC"] = new(130m, 100m, 100m, 100m, 100m),
            ["DDD"] = new(105m, 100m, 100m, 100m, 100m),
        };

        public int CallCount { get; private set; }

        public Task<IReadOnlyDictionary<string, RsRatingCloses>> GetRsRatingClosesAsync(IReadOnlyList<string> symbols, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult<IReadOnlyDictionary<string, RsRatingCloses>>(symbols.Where(Closes.ContainsKey).ToDictionary(s => s, s => Closes[s], StringComparer.OrdinalIgnoreCase));
        }
    }

    private static (ScreenerTemplateEvaluator Evaluator, FixedRsRatingClosesProvider RsProvider) CreateWithRsRating(bool evaluatorKnowsTheProvider)
    {
        var rs = new FixedRsRatingClosesProvider();
        (ScreenerTemplateEvaluator evaluator, _) = Create(serviceRsProvider: rs, evaluatorRsProvider: evaluatorKnowsTheProvider ? rs : null);
        return (evaluator, rs);
    }

    private static ScreenerIndicatorTemplate RsRatingAndRelativeColumn() => Template(
        Compare("RS Rating", ComparisonOperator.GreaterThanOrEqual, 50),
        Compare("Trailing P/E Percentile", ComparisonOperator.GreaterThan, 50));

    [Fact]
    public async Task EvaluateAsync_RsRatingAndARelativeColumnInOneTemplate_BothWork()
    {
        (ScreenerTemplateEvaluator evaluator, FixedRsRatingClosesProvider rs) = CreateWithRsRating(evaluatorKnowsTheProvider: true);

        HashSet<string> matched = await evaluator.EvaluateAsync(Universe, RsRatingAndRelativeColumn(), TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        // RS Rating >= 50: BBB, CCC; percentile > 50: CCC, DDD -> CCC
        Assert.Equal(new[] { "CCC" }, matched);
        Assert.Equal(1, rs.CallCount);
    }

    [Fact]
    public async Task EvaluateAsync_RsRatingUsedButTheEvaluatorHasNoProvider_TheServiceStillComputesRsRating()
    {
        // The service holds the provider, the evaluator does not: a relative-only context made by the evaluator would hide RS Rating from the scans (it would read as missing).
        (ScreenerTemplateEvaluator evaluator, FixedRsRatingClosesProvider rs) = CreateWithRsRating(evaluatorKnowsTheProvider: false);

        HashSet<string> matched = await evaluator.EvaluateAsync(Universe, RsRatingAndRelativeColumn(), TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        Assert.Equal(new[] { "CCC" }, matched);
        Assert.True(rs.CallCount >= 1);
    }

    [Fact]
    public async Task EvaluateAsync_AMetricTheCallerAlreadyScored_IsNotScoredAgain()
    {
        (ScreenerTemplateEvaluator evaluator, FakeMarketDataProvider provider) = Create();
        IScreenerEvaluationContext scored = await ScreenerCrossSectionalInspector.ComputeContextAsync(
            Universe,
            new[] { "TrailingPE" },
            symbol => Task.FromResult(TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = symbol switch { "AAA" => 10m, "BBB" => 25m, "CCC" => 40m, _ => 60m } }),
            inner: null);

        HashSet<string> matched = await evaluator.EvaluateAsync(Universe, ThreeRelativeEntries(), TimeFrame.D1, secondary: null, scored, new Progress<int>(), CancellationToken.None);

        Assert.Equal(new[] { "CCC", "DDD" }, matched.OrderBy(s => s, StringComparer.Ordinal));
        Assert.Equal(3 * 4, provider.MetadataRequests);   // the evaluation of the entries only
    }
}
