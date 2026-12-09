using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Watchlist;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Screener;

/// <summary>
/// The signal conditions of the Ticker Dashboard are evaluated like Screener conditions: comparison bars, side time frames, ranked values over the whole ticker list and
/// universe breadth; a condition that cannot be evaluated says why instead of reading as "not met".
/// </summary>
public sealed class SignalBundleEvaluatorTests
{
    private const string Symbol = "AAA";
    private static readonly string[] Listed = { "AAA", "BBB", "CCC", "SPY" };

    /// <summary>Twenty-two trading days from Monday 2024-01-01: four full weeks (closes 100..119) and an unfinished fifth (120, 121).</summary>
    private static List<CandleData> Bars()
    {
        var bars = new List<CandleData>();
        for (DateTime day = new(2024, 1, 1); bars.Count < 22; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            decimal close = 100m + bars.Count;
            bars.Add(new CandleData(day, close, close + 1m, close - 1m, close, 1000L));
        }

        return bars;
    }

    private sealed class RsCloses : IRsRatingClosesProvider
    {
        public bool Throws { get; init; }
        public IReadOnlyList<string> LastUniverse { get; private set; } = Array.Empty<string>();

        public Task<IReadOnlyDictionary<string, RsRatingCloses>> GetRsRatingClosesAsync(IReadOnlyList<string> tickers, CancellationToken cancellationToken = default)
        {
            if (Throws) throw new InvalidOperationException("closes are not readable");
            LastUniverse = tickers.ToList();
            // AAA is the strongest of the list, CCC the weakest.
            decimal Latest(string ticker) => ticker switch { "AAA" => 200m, "BBB" => 150m, "CCC" => 90m, _ => 120m };
            return Task.FromResult<IReadOnlyDictionary<string, RsRatingCloses>>(
                tickers.ToDictionary(t => t, t => new RsRatingCloses(Latest(t), 100m, 100m, 100m, 100m), StringComparer.OrdinalIgnoreCase));
        }
    }

    private sealed class Breadth : IMarketBreadthSeriesProvider
    {
        public Task<MarketBreadthResult?> GetAsync(Guid groupId, TimeFrame timeFrame, MarketBreadthParameters parameters, CancellationToken ct = default)
            => Task.FromResult<MarketBreadthResult?>(MarketBreadthCalculator.Calculate(
                new Dictionary<string, IReadOnlyList<CandleData>> { ["U1"] = Bars(), ["U2"] = Bars() },
                new MarketBreadthParameters { MaBars = parameters.MaBars, TimeFrame = timeFrame }));

        public void ClearCache()
        {
        }
    }

    private sealed class Rig
    {
        public required SignalBundleEvaluator Evaluator { get; init; }
        public required ScreenerService Screener { get; init; }
        public required RsCloses Rs { get; init; }
    }

    private static Rig Create(IReadOnlyList<string>? listed = null, bool withRsProvider = true, bool rsThrows = false, bool noTickerList = false, Func<string, Task>? beforeLoad = null)
    {
        List<CandleData> bars = Bars();
        var candles = Listed.ToDictionary(s => s, _ => (IReadOnlyList<CandleData>)bars, StringComparer.OrdinalIgnoreCase);
        var metadata = new Dictionary<string, TickerMetadata>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAA"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 40m },
            ["BBB"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 25m },
            ["CCC"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 60m },
            ["SPY"] = TickerMetadata.Unknown with { Sector = "Tech", TrailingPE = 10m },
        };
        var market = new FakeMarketDataProvider(candles, metadata, noTickerList ? null : listed ?? Listed);
        var rs = new RsCloses { Throws = rsThrows };
        var settings = new PythonIpcTestSettingsBase();
        var screener = new ScreenerService(
            new FakeDataService(candles, beforeLoad: beforeLoad), settings, new IMarketDataProvider[] { market },
            rsRatingClosesProvider: withRsProvider ? rs : null, marketBreadthProvider: new Breadth());
        return new Rig
        {
            Screener = screener,
            Rs = rs,
            Evaluator = new SignalBundleEvaluator(screener, market, settings, withRsProvider ? rs : null),
        };
    }

    private static ScreenerIndicatorSideConfig Close(TimeFrame frame = TimeFrame.D1, int offset = 0)
        => new() { IndicatorType = IndicatorType.Price, OutputName = "Close", TimeFrame = frame, Offset = offset };

    private static ScreenerIndicatorSideConfig Indicator(IndicatorType type, string? comparisonSymbol = null, TimeFrame frame = TimeFrame.D1)
    {
        var side = new ScreenerIndicatorSideConfig { IndicatorType = type, TimeFrame = frame, Parameters = new Dictionary<string, object> { ["Period"] = 10 } };
        if (comparisonSymbol is not null) side.Parameters["ComparisonSymbol"] = comparisonSymbol;
        return side;
    }

    private static ScreenerIndicatorSideConfig Column(string name) => new() { CategoryType = ScreenerItemCategoryType.Column, OutputName = name };

    private static ScreenerIndicatorEntry Entry(ScreenerIndicatorSideConfig left, ComparisonOperator op, decimal value, bool enabled = true)
        => new() { LeftHand = left, Operator = op, TargetMode = RightHandTargetMode.NumericValue, RightNumericValue = value, IsEnabled = enabled };

    private static IScreeningCondition Bundle(params ScreenerIndicatorEntry[] entries)
        => SignalBundleConditions.From(new BundledSignalCondition("b", SignalTargetType.Long, entries));

    private static async Task<SignalOutcome> OneAsync(Rig rig, IScreeningCondition condition, string symbol = Symbol)
        => Assert.Single(await rig.Evaluator.EvaluateAsync(symbol, new[] { condition }, CancellationToken.None));

    // ---- the bundle rule ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ABundle_IsTheAndOfItsEnabledEntries()
    {
        Rig rig = Create();
        var met = Entry(Close(), ComparisonOperator.GreaterThan, 110m);
        var notMet = Entry(Close(), ComparisonOperator.LessThan, 110m);
        var disabled = Entry(Close(), ComparisonOperator.LessThan, 110m, enabled: false);

        IReadOnlyList<SignalOutcome> outcomes = await rig.Evaluator.EvaluateAsync(
            Symbol, new[] { Bundle(met, disabled), Bundle(met, notMet), Bundle(disabled), Bundle() }, CancellationToken.None);

        Assert.Equal(new[] { true, false, false, false }, outcomes.Select(o => o.IsHit));
        Assert.All(outcomes, o => Assert.Null(o.Unavailable));
    }

    [Fact]
    public async Task ALaterEditOfTheBundle_DoesNotChangeTheBuiltCondition()
    {
        Rig rig = Create();
        var entry = Entry(Close(), ComparisonOperator.GreaterThan, 110m);
        IScreeningCondition condition = Bundle(entry);

        entry.RightNumericValue = 1000m;

        Assert.True((await OneAsync(rig, condition)).IsHit);
    }

    [Theory]
    [InlineData(110, 130, 120, true)]   // (true OR false) AND true
    [InlineData(130, 110, 120, true)]   // (false OR true) AND true
    [InlineData(130, 130, 120, false)]  // (false OR false) AND true: the AND of the entries would also be false
    [InlineData(110, 110, 130, false)]  // (true OR true) AND false
    public async Task ANestedBundle_IsEvaluatedLikeTheSameTreeInTheScreener(int first, int second, int third, bool expected)
    {
        Rig rig = Create();
        ScreenerConditionLeaf Above(int value) => new(Entry(Close(), ComparisonOperator.GreaterThan, value));
        var tree = new ScreenerConditionGroup(LogicalOperator.And, ImmutableArray.Create<IScreenerConditionNode>(
            new ScreenerConditionGroup(LogicalOperator.Or, ImmutableArray.Create<IScreenerConditionNode>(Above(first), Above(second))),
            Above(third)));
        var bundle = new BundledSignalCondition("b", SignalTargetType.Long);
        SignalBundleStructure.Store(bundle, tree);

        SignalOutcome outcome = await OneAsync(rig, SignalBundleConditions.From(bundle));
        List<string> screened = await rig.Screener.ScreenAsync(
            new List<string> { Symbol }, new ScreenerConditionTreeCondition(tree), TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        Assert.Equal(new SignalOutcome(expected), outcome);
        Assert.Equal(expected, screened.Count > 0);
    }

    [Fact]
    public async Task AnUnreadableStructure_IsNotEvaluated_AndTheOtherBundlesStillAre()
    {
        Rig rig = Create();
        ScreenerIndicatorEntry met = Entry(Close(), ComparisonOperator.GreaterThan, 110m);
        var broken = new BundledSignalCondition("b", SignalTargetType.Long, new[] { met })
        {
            Structure = new SignalConditionNode { Children = new List<SignalConditionNode>() },
        };

        IReadOnlyList<SignalOutcome> outcomes = await rig.Evaluator.EvaluateAsync(
            Symbol, new[] { SignalBundleConditions.From(broken), Bundle(met) }, CancellationToken.None);

        Assert.Equal(SignalOutcome.NotEvaluated(ScreenerUnavailableReason.ConditionLimit), outcomes[0]);
        Assert.Equal(new SignalOutcome(true), outcomes[1]);
    }

    // ---- what only the Screener could evaluate before ----------------------------------------------------------------------------

    [Theory]
    [InlineData(IndicatorType.Correlation, 0.9)]
    [InlineData(IndicatorType.RollingBeta, 0.5)]
    public async Task ATwoSymbolCondition_ReadsTheComparisonBars(IndicatorType type, double threshold)
    {
        Rig rig = Create();

        SignalOutcome above = await OneAsync(rig, Bundle(Entry(Indicator(type, "SPY"), ComparisonOperator.GreaterThan, (decimal)threshold)));
        SignalOutcome below = await OneAsync(rig, Bundle(Entry(Indicator(type, "SPY"), ComparisonOperator.LessThan, 0m)));

        Assert.Equal(new SignalOutcome(true), above);
        Assert.Equal(new SignalOutcome(false), below);
    }

    [Fact]
    public async Task AWeeklySide_ReadsTheCompletedWeeklyBars()
    {
        Rig rig = Create();

        // The unfinished fifth week is left out: the weekly close is the 119 of the fourth week, the daily close 121.
        Assert.True((await OneAsync(rig, Bundle(Entry(Close(TimeFrame.W1), ComparisonOperator.Equal, 119m)))).IsHit);
        Assert.True((await OneAsync(rig, Bundle(Entry(Close(), ComparisonOperator.Equal, 121m)))).IsHit);
    }

    [Fact]
    public async Task RsRating_IsRankedAmongTheWholeTickerList()
    {
        Rig rig = Create();
        IScreeningCondition above50 = Bundle(Entry(Column(ScreenerRsRatingInspector.ColumnMemberName), ComparisonOperator.GreaterThan, 50m));

        Assert.True((await OneAsync(rig, above50, "AAA")).IsHit);
        Assert.False((await OneAsync(rig, above50, "CCC")).IsHit);
        Assert.Equal(Listed.OrderBy(s => s), rig.Rs.LastUniverse.OrderBy(s => s));
    }

    [Fact]
    public async Task ASymbolOutsideTheTickerList_IsAddedToTheUniverse()
    {
        Rig rig = Create(listed: new[] { "BBB", "CCC" });

        SignalOutcome outcome = await OneAsync(rig, Bundle(Entry(Column(ScreenerRsRatingInspector.ColumnMemberName), ComparisonOperator.GreaterThan, 50m)));

        Assert.True(outcome.IsHit);
        Assert.Contains("AAA", rig.Rs.LastUniverse);
    }

    [Theory]
    [InlineData("CCC", true)]
    [InlineData("BBB", false)]
    public async Task ARelativeColumn_IsRankedAmongTheWholeTickerList(string symbol, bool expected)
    {
        Rig rig = Create();

        SignalOutcome outcome = await OneAsync(rig, Bundle(Entry(Column("Trailing P/E Percentile"), ComparisonOperator.GreaterThan, 50m)), symbol);

        Assert.Equal(new SignalOutcome(expected), outcome);
    }

    [Fact]
    public async Task UniverseBreadth_IsReadFromTheBreadthProvider()
    {
        Rig rig = Create();
        var side = new ScreenerIndicatorSideConfig
        {
            IndicatorType = IndicatorType.MarketBreadth,
            Parameters = new Dictionary<string, object>
            {
                ["UniverseGroupId"] = Guid.NewGuid().ToString("D"),
                ["MetricMode"] = MarketBreadthMetricMode.PctAboveMa.ToString(),
                ["MaBars"] = 10
            }
        };

        Assert.Equal(new SignalOutcome(true), await OneAsync(rig, Bundle(Entry(side, ComparisonOperator.GreaterThan, 50m))));
    }

    [Fact]
    public async Task TheAnswer_IsTheOneOfTheScreenerForTheSameCondition()
    {
        Rig rig = Create();
        IScreeningCondition condition = Bundle(Entry(Indicator(IndicatorType.RSI), ComparisonOperator.GreaterThan, 70m));

        List<string> scanned = await rig.Screener.ScreenAsync(new List<string> { Symbol }, condition, TimeFrame.D1, new Progress<int>(), CancellationToken.None);

        Assert.Equal(scanned.Count > 0, (await OneAsync(rig, condition)).IsHit);
    }

    // ---- conditions that cannot be evaluated say why -----------------------------------------------------------------------------

    private static void AssertUnavailable(SignalOutcome outcome, ScreenerUnavailableReason reason)
    {
        Assert.Equal(reason, outcome.Unavailable);
        Assert.False(outcome.IsHit);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NOFILE")]
    public async Task ASymbolWithoutDailyBars_IsReported(string symbol)
    {
        AssertUnavailable(await OneAsync(Create(), Bundle(Entry(Close(), ComparisonOperator.GreaterThan, 0m)), symbol), ScreenerUnavailableReason.NoDailyBars);
    }

    [Fact]
    public async Task AnOffsetAboveTheLimit_IsReported()
    {
        int tooFar = ((IStockAnalyzerSettings)new PythonIpcTestSettingsBase()).ScreenerMaxConditionOffset + 1;

        AssertUnavailable(await OneAsync(Create(), Bundle(Entry(Close(offset: tooFar), ComparisonOperator.GreaterThan, 0m))), ScreenerUnavailableReason.ConditionLimit);
    }

    [Fact]
    public async Task TheTwoSymbolRules_AreReportedAsInTheScreenerTab()
    {
        Rig rig = Create();
        var weeklyPrice = Entry(Close(TimeFrame.W1), ComparisonOperator.GreaterThan, 0m);

        IReadOnlyList<SignalOutcome> outcomes = await rig.Evaluator.EvaluateAsync(Symbol, new[]
        {
            Bundle(Entry(Indicator(IndicatorType.RollingBeta, "SPY", TimeFrame.W1), ComparisonOperator.GreaterThan, 0m)),
            Bundle(Entry(Indicator(IndicatorType.RollingBeta), ComparisonOperator.GreaterThan, 0m)),
            Bundle(Entry(Indicator(IndicatorType.Correlation, "SPY"), ComparisonOperator.GreaterThan, 0m), weeklyPrice),
            Bundle(Enumerable.Range(0, WatchlistConstants.MaxRelativePerformanceTargets + 1)
                .Select(i => Entry(Indicator(IndicatorType.Correlation, $"S{i}"), ComparisonOperator.GreaterThan, 0m)).ToArray()),
            Bundle(Entry(Indicator(IndicatorType.Correlation, "GONE"), ComparisonOperator.GreaterThan, 0m)),
        }, CancellationToken.None);

        Assert.Equal(new ScreenerUnavailableReason?[]
        {
            ScreenerUnavailableReason.TwoTickerOffDaily,
            ScreenerUnavailableReason.ComparisonSymbolRequired,
            ScreenerUnavailableReason.ComparisonWithOtherFrames,
            ScreenerUnavailableReason.TooManyComparisonSymbols,
            ScreenerUnavailableReason.ComparisonSymbolMissing,
        }, outcomes.Select(o => o.Unavailable));
        Assert.All(outcomes, o => Assert.False(o.IsHit));
        Assert.Equal("GONE", outcomes[^1].Argument);
    }

    [Theory]
    [InlineData(false, false, false)] // no RS provider
    [InlineData(true, true, false)]   // the provider fails
    [InlineData(true, false, true)]   // the ticker list cannot be read
    public async Task ARankedValue_IsNeverRankedOverTheEvaluatedSymbolAlone(bool withRsProvider, bool rsThrows, bool noTickerList)
    {
        Rig rig = Create(withRsProvider: withRsProvider, rsThrows: rsThrows, noTickerList: noTickerList);

        IReadOnlyList<SignalOutcome> outcomes = await rig.Evaluator.EvaluateAsync(Symbol, new[]
        {
            Bundle(Entry(Column(ScreenerRsRatingInspector.ColumnMemberName), ComparisonOperator.GreaterThan, 0m)),
            Bundle(Entry(Close(), ComparisonOperator.GreaterThan, 0m)),
        }, CancellationToken.None);

        AssertUnavailable(outcomes[0], ScreenerUnavailableReason.UniverseUnavailable);
        Assert.Equal(new SignalOutcome(true), outcomes[1]);
    }

    [Fact]
    public async Task AnEmptyTickerList_LeavesARelativeColumnUnavailable()
    {
        Rig rig = Create(listed: Array.Empty<string>());

        AssertUnavailable(
            await OneAsync(rig, Bundle(Entry(Column("Trailing P/E Percentile"), ComparisonOperator.GreaterThan, 0m))),
            ScreenerUnavailableReason.UniverseUnavailable);
    }

    [Theory]
    [InlineData(TimeFrame.D1)]
    [InlineData(TimeFrame.W1)] // the side-frame scan
    public async Task AScanThatThrows_IsNotEvaluated_InsteadOfReadingAsNotMet(TimeFrame frame)
    {
        // The first read is the check for daily bars; every later read (the scan's own) fails.
        int reads = 0;
        Rig rig = Create(beforeLoad: _ => Interlocked.Increment(ref reads) > 1 ? throw new InvalidOperationException("unreadable") : Task.CompletedTask);

        AssertUnavailable(
            await OneAsync(rig, Bundle(Entry(Close(frame), ComparisonOperator.GreaterThan, 0m))),
            ScreenerUnavailableReason.EvaluationFailed);
    }

    [Fact]
    public async Task NoCondition_ReadsNothingAndGivesNoOutcome()
        => Assert.Empty(await Create(noTickerList: true).Evaluator.EvaluateAsync(Symbol, Array.Empty<IScreeningCondition>(), CancellationToken.None));

    [Fact]
    public async Task Cancellation_IsNotReportedAsAFailure()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Create().Evaluator.EvaluateAsync(Symbol, new[] { Bundle() }, cts.Token));
    }
}
