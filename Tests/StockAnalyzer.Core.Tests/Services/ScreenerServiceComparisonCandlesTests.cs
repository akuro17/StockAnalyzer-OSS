using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;
using static StockAnalyzer.Core.Tests.TestHelpers.ScreenerSideFrameFixtures;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// <see cref="IScreenerService.LoadComparisonCandlesAsync"/> and <see cref="ScreenerSecondaryCandles.LoadForSpellingsAsync"/>: the comparison symbols' bars are read once per
/// instrument from the screener's own data service with the history the condition needs, every spelling of an instrument finds the same bars, an instrument without bars is absent.
/// </summary>
public sealed class ScreenerServiceComparisonCandlesTests
{
    private const int Days = 300;

    public static IEnumerable<object[]> PairFrames()
    {
        foreach (var type in Enum.GetValues<IndicatorType>().Distinct().Where(ScreenerIndicatorEligibility.IsTwoTickerType))
        {
            if (!IndicatorFactory.Default.IsRegistered(type) || ScreenerIndicatorEligibility.IsTypeBlocked(type)) continue;
            yield return new object[] { type, TimeFrame.W1 };
            yield return new object[] { type, TimeFrame.MN1 };
        }
    }

    [Theory]
    [MemberData(nameof(PairFrames))]
    public async Task GUI_matches_whole_frame_oracle_and_projects_exact_value(IndicatorType type, TimeFrame frame)
    {
        // Different first trading days, identical period keys. Each period contains one actual observation.
        List<CandleData> Series(int seed, int shift)
        {
            var random = new Random(seed);
            decimal price = 100m;
            return Enumerable.Range(0, Days).Select(i =>
            {
                var date = frame == TimeFrame.W1 ? FirstDay.AddDays(7 * i) : FirstDay.AddMonths(i);
                price += random.Next(-100, 120) / 100m;
                return new CandleData(date.AddDays(shift), price, price + 1, price - 1, price, 1000 + i);
            }).ToList();
        }

        var a = Series(1, 0);
        var b = Series(2, 1);
        var data = new RecordingDataService(new Dictionary<string, List<CandleData>> { ["AAA"] = a, ["SPY"] = b });
        var service = new ScreenerService(data, new PythonIpcTestSettingsBase(), Array.Empty<IMarketDataProvider>());
        var side = new ScreenerIndicatorSideConfig
        {
            IndicatorType = type, TimeFrame = frame,
            OutputName = new ScreenerCatalogProvider().GetOutputSeriesNames(type, IndicatorFactory.Default).FirstOrDefault() ?? IndicatorResult.MainSeriesName,
            Parameters = new Dictionary<string, object> { ["ComparisonSymbol"] = "SPY" },
        };
        var condition = Tree(side);
        int limit = ScreenerHistoryRequirements.GetRequiredCandleCount(condition);
        var target = TimeFrameAggregator.AggregateToPeriodStart(a, frame);
        if (limit > 0) target = target.TakeLast(limit).ToArray();
        var comparison = TimeFrameAggregator.AggregateToPeriodStart(b, frame)
            .Select(c => (CoreCandleData?)new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        var oracle = new ScreenerSecondaryCandles(new Dictionary<string, IReadOnlyList<CoreCandleData?>> { ["SPY"] = comparison });
        decimal? expected = ScreenerValueExtractor.Default.ExtractValueNullable(side.WithTimeFrame(TimeFrame.D1), target, default, oracle);
        Assert.NotNull(expected);
        var equal = Versus(side, ComparisonOperator.Equal, expected.Value);
        var result = await service.ScreenWithComparisonFramesAsync(new() { "AAA" }, new ScreenerConditionTreeCondition(
            Group(LogicalOperator.And, Leaf(equal))), false, null, new Progress<int>(), CancellationToken.None);

        Assert.Equal("AAA", Assert.Single(result.Report.Matched));
        Assert.Equal(expected, result.Values["AAA"][side]);
        Assert.Equal(2, data.Requests.Count);
        Assert.All(data.Requests, r => Assert.Equal((TimeFrame.D1, 0), (r.TimeFrame, r.Count)));
    }

    [Fact]
    public async Task Mixed_frames_aliases_and_offsets_share_one_read_per_instrument()
    {
        var (service, data) = CreateService(("AAA", 900), ("7203.T", 900));
        var daily = Correlation("7203.T");
        var weekly = Correlation("7203-T").WithTimeFrame(TimeFrame.W1);
        weekly.Offset = 1;
        var monthly = Correlation("7203.T").WithTimeFrame(TimeFrame.MN1);
        var condition = new ScreenerConditionTreeCondition(Group(LogicalOperator.And,
            Leaf(Versus(daily, ComparisonOperator.GreaterThan, 0m)),
            Leaf(Versus(weekly, ComparisonOperator.Equal, monthly))));
        var result = await service.ScreenWithComparisonFramesAsync(new() { "AAA" }, condition, true,
            ScreenerEvaluationContext.Empty, new Progress<int>(), CancellationToken.None);
        Assert.Equal("AAA", Assert.Single(result.Report.Matched));
        Assert.Equal(3, result.Values["AAA"].Count);
        Assert.Single(data.Requests.Where(r => r.Symbol != "AAA"));
    }

    [Fact]
    public async Task Different_comparison_symbols_on_opposite_sides_do_not_share_the_last_period()
    {
        var (service, data) = CreateService(("AAA", 900), ("SPY", 900), ("QQQ", 1));
        var weekly = Correlation("SPY").WithTimeFrame(TimeFrame.W1);
        var monthly = Correlation("QQQ").WithTimeFrame(TimeFrame.MN1);
        var ignored = Correlation("MISSING").WithTimeFrame(TimeFrame.W1);
        var condition = new ScreenerConditionTreeCondition(Group(LogicalOperator.Or,
            Leaf(Versus(weekly, ComparisonOperator.NotEqual, monthly)),
            Leaf(Versus(weekly, ComparisonOperator.GreaterThan, 0.8m)),
            Leaf(Versus(ignored, ComparisonOperator.GreaterThan, 0m, enabled: false))));
        var result = await service.ScreenWithComparisonFramesAsync(new() { "AAA" }, condition, true,
            null, new Progress<int>(), CancellationToken.None);
        Assert.Equal(1m, result.Values["AAA"][weekly]);
        Assert.Null(result.Values["AAA"][monthly]);
        Assert.Equal(3, data.Requests.Count);
        Assert.DoesNotContain(data.Requests, r => r.Symbol == "MISSING");
        Assert.Empty((await service.ScreenWithComparisonFramesAsync(new() { "AAA" },
            Versus(weekly, ComparisonOperator.NotEqual, monthly), true, null, new Progress<int>(), CancellationToken.None)).Report.Matched);
    }

    [Fact]
    public async Task Independent_partial_periods_missing_history_and_cancel_do_not_leak()
    {
        var (service, data) = CreateService(("AAA", 281), ("SPY", 278));
        var condition = Tree(Correlation("SPY").WithTimeFrame(TimeFrame.W1));
        Task<ScreenerComparisonFrameResult> Scan(bool complete, CancellationToken ct) =>
            service.ScreenWithComparisonFramesAsync(new() { "AAA" }, condition, complete, null, new Progress<int>(), ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Scan(true, new CancellationToken(true)));
        Assert.Empty(data.Requests);
        var complete = await Scan(true, CancellationToken.None);
        Assert.Empty(complete.Report.Matched);
        Assert.Equal(1, Assert.Single(complete.Report.Frames).SkippedPartialBarCount);
        var missing = await Assert.ThrowsAsync<MissingScreenerComparisonsException>(() =>
            service.ScreenWithComparisonFramesAsync(new() { "AAA" }, Tree(Correlation("NONE").WithTimeFrame(TimeFrame.MN1)),
                true, null, new Progress<int>(), CancellationToken.None));
        Assert.Equal("NONE", Assert.Single(missing.Symbols));
        var previous = Correlation("SPY").WithTimeFrame(TimeFrame.W1);
        previous.Offset = 1;
        var retry = await service.ScreenWithComparisonFramesAsync(new() { "AAA" }, Tree(previous), false, null, new Progress<int>(), CancellationToken.None);
        Assert.Single(retry.Report.Matched);
    }

    private static ScreenerIndicatorSideConfig Correlation(string symbol) => new()
    {
        IndicatorType = IndicatorType.Correlation,
        OutputName = IndicatorResult.MainSeriesName,
        Parameters = new Dictionary<string, object> { ["Period"] = 20, ["ComparisonSymbol"] = symbol },
    };

    private static ScreenerConditionTreeCondition Tree(params ScreenerIndicatorSideConfig[] sides)
        => new(Group(LogicalOperator.And, sides.Select(side => (IScreenerConditionNode)Leaf(Versus(side, ComparisonOperator.GreaterThan, 0m))).ToArray()));

    private static (ScreenerService Service, RecordingDataService Data) Service(params string[] symbols)
        => CreateService(symbols.Select(symbol => (symbol, Days)).ToArray());

    [Fact]
    public async Task TwoStoredSymbolsAreBothFound()
    {
        (ScreenerService service, _) = Service("SPY", "QQQ");

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(new[] { "SPY", "QQQ" }, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        Assert.Equal(Days, secondary.Get("SPY")!.Count);
        Assert.Equal(Days, secondary.Get("QQQ")!.Count);
    }

    [Fact]
    public async Task ASymbolWithoutBarsIsAbsent()
    {
        (ScreenerService service, _) = Service("SPY");

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(new[] { "SPY", "ZZZZ" }, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        Assert.NotNull(secondary.Get("SPY"));
        Assert.Null(secondary.Get("ZZZZ"));
    }

    [Fact]
    public async Task TheWholeHistoryIsReadInTheGivenTimeFrame_NotOnlyAsManyBarsAsTheConditionNeeds()
    {
        (ScreenerService service, RecordingDataService data) = Service("SPY");
        ScreenerConditionTreeCondition condition = Tree(Correlation("SPY"));

        await service.LoadComparisonCandlesAsync(new[] { "SPY" }, TimeFrame.D1, condition, CancellationToken.None);

        (string symbol, TimeFrame frame, int count) = Assert.Single(data.Requests);
        Assert.Equal("SPY", symbol);
        Assert.Equal(TimeFrame.D1, frame);
        // A comparison symbol that trades on more days than a screened symbol needs more bars to cover the same dates.
        Assert.True(ScreenerHistoryRequirements.GetRequiredCandleCount(condition) > 0);
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task ZeroMeansTheWholeHistoryWhenTheConditionNeedsIt()
    {
        (ScreenerService service, RecordingDataService data) = Service("SPY");
        var obv = new ScreenerIndicatorSideConfig { IndicatorType = IndicatorType.OBV, OutputName = IndicatorResult.MainSeriesName };
        ScreenerConditionTreeCondition condition = Tree(obv, Correlation("SPY"));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(condition));

        await service.LoadComparisonCandlesAsync(new[] { "SPY" }, TimeFrame.D1, condition, CancellationToken.None);

        Assert.Equal(0, Assert.Single(data.Requests).Count);
    }

    [Fact]
    public async Task ALookupIgnoresCase()
    {
        (ScreenerService service, _) = Service("SPY");

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(new[] { "SPY" }, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        Assert.Same(secondary.Get("SPY"), secondary.Get("spy"));
    }

    [Fact]
    public void AServiceThatDoesNotImplementItRefusesInsteadOfAnsweringWithNothing()
    {
        IScreenerService refusing = new RefusingScreener();

        Task Call() => refusing.LoadComparisonCandlesAsync(new[] { "SPY" }, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        // The default member throws when it is called (it does not hand back a faulted task), so a caller cannot mistake it for an empty answer.
        Assert.Throws<NotSupportedException>((Action)(() => _ = Call()));
    }

    [Fact]
    public async Task NullSpellingsAreRefused()
    {
        (ScreenerService service, _) = Service("SPY");

        await Assert.ThrowsAsync<ArgumentNullException>(() => service.LoadComparisonCandlesAsync(null!, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None));
    }

    [Fact]
    public async Task NoSpellingsGiveAnEmptySetAndReadNothing()
    {
        (ScreenerService service, RecordingDataService data) = Service("SPY");

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(Array.Empty<string>(), TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        Assert.Null(secondary.Get("SPY"));
        Assert.Empty(data.Requests);
    }

    // ---- LoadForSpellingsAsync: every spelling of one instrument is one read and one list --------------------------------------------

    [Theory]
    [InlineData("7203.T", "7203-T")]
    [InlineData("^N225", "N225")]
    public async Task TwoSpellingsOfOneInstrumentAreReadOnceAndFindTheSameBars(string first, string second)
    {
        (ScreenerService service, RecordingDataService data) = Service(first);

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(new[] { first, second }, TimeFrame.D1, Tree(Correlation(first)), CancellationToken.None);

        Assert.Equal(first, Assert.Single(data.Requests).Symbol);
        Assert.NotNull(secondary.Get(first));
        Assert.Same(secondary.Get(first), secondary.Get(second));
    }

    [Fact]
    public async Task AnInstrumentWithoutBarsRegistersNoSpelling()
    {
        (ScreenerService service, _) = Service("SPY");

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(new[] { "7203.T", "7203-T", "SPY" }, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        Assert.Null(secondary.Get("7203.T"));
        Assert.Null(secondary.Get("7203-T"));
        Assert.NotNull(secondary.Get("SPY"));
    }

    [Fact]
    public async Task DifferentInstrumentsAreReadSeparatelyAndBlankSpellingsAreIgnored()
    {
        (ScreenerService service, RecordingDataService data) = Service("SPY", "QQQ");

        IScreenerSecondaryCandles secondary = await service.LoadComparisonCandlesAsync(new[] { "SPY", " ", "", "QQQ", "spy" }, TimeFrame.D1, Tree(Correlation("SPY")), CancellationToken.None);

        Assert.Equal(new[] { "QQQ", "SPY" }, data.Requests.Select(request => request.Symbol).OrderBy(symbol => symbol, StringComparer.Ordinal).ToArray());
        Assert.NotNull(secondary.Get("SPY"));
        Assert.NotNull(secondary.Get("QQQ"));
        Assert.NotSame(secondary.Get("SPY"), secondary.Get("QQQ"));
    }

    [Fact]
    public async Task TheSpellingLoaderCanBeCalledWithoutAServiceAndChecksItsArguments()
    {
        (_, RecordingDataService data) = Service("SPY");

        ScreenerSecondaryCandles secondary = await ScreenerSecondaryCandles.LoadForSpellingsAsync(data, new[] { "SPY" }, TimeFrame.D1, 50, CancellationToken.None);

        Assert.Equal(50, Assert.Single(data.Requests).Count);
        Assert.NotNull(secondary.Get("SPY"));
        await Assert.ThrowsAsync<ArgumentNullException>(() => ScreenerSecondaryCandles.LoadForSpellingsAsync(null!, new[] { "SPY" }, TimeFrame.D1, 50, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentNullException>(() => ScreenerSecondaryCandles.LoadForSpellingsAsync(data, null!, TimeFrame.D1, 50, CancellationToken.None));
    }

    [Fact]
    public async Task ACancelledTokenStopsTheRead()
    {
        (ScreenerService service, _) = Service("SPY");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LoadComparisonCandlesAsync(new[] { "SPY" }, TimeFrame.D1, Tree(Correlation("SPY")), cts.Token));
    }
}
