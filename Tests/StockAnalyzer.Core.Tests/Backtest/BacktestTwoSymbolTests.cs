using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Configuration;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Configuration;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.Core.Services.Screener;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Backtest;

/// <summary>
/// The indicators that compare two symbols as backtest conditions: which are accepted, what a run must be given, how their values are calculated
/// when the two calendars differ, and what the run reports about missing comparison bars.
/// </summary>
[Trait("Category", "BacktestVerification")]
public sealed class BacktestTwoSymbolTests
{
    private const string Primary = "TEST";
    private const string Other = "OTHER";

    private static readonly IndicatorType[] TwoSymbolTypes =
    {
        IndicatorType.Correlation, IndicatorType.CrossCorrelation, IndicatorType.RankCorrelation,
        IndicatorType.PairRatio, IndicatorType.PairSpread, IndicatorType.Ratiocator, IndicatorType.MansfieldRS,
        IndicatorType.RollingBeta, IndicatorType.RollingAlpha, IndicatorType.RollingRSquared, IndicatorType.RollingCovariance,
        IndicatorType.TreynorRatio, IndicatorType.InformationRatio, IndicatorType.TrackingError,
        IndicatorType.CointegrationSpread, IndicatorType.JohansenCointegration, IndicatorType.GrangerCausality, IndicatorType.CrossTickerDtw,
    };

    private static readonly IndicatorType[] BlankSymbolAllowed =
    {
        IndicatorType.Correlation, IndicatorType.CrossCorrelation, IndicatorType.RankCorrelation,
    };

    public static IEnumerable<object[]> AllTwoSymbolTypes() => TwoSymbolTypes.Select(type => new object[] { type });

    public static IEnumerable<object[]> TypesNeedingASymbol() => TwoSymbolTypes.Except(BlankSymbolAllowed).Select(type => new object[] { type });

    public static IEnumerable<object[]> TypesAllowingABlankSymbol() => BlankSymbolAllowed.Select(type => new object[] { type });

    // ---- helpers ----

    private static CoreIndicatorParameterBase Parameters(IndicatorType type, string symbol = Other)
    {
        var parameters = (CoreIndicatorParameterBase)IndicatorFactory.CreateStatic(type)!.GetDefaultSettings().ParameterObject!;
        CoreIndicatorParameterBase owned = parameters.Clone();
        ((ICrossTickerParameter)owned).ComparisonSymbol = symbol;
        return owned;
    }

    private static StrategyIndicatorRequest PairRatioRequest(string symbol = Other, string key = "k", TimeFrame? frame = null)
        => new(key, IndicatorType.PairRatio, new CorePairRatioParameter { ComparisonSymbol = symbol }, frame);

    private static BacktestComparisonData Data(ImmutableArray<CandleData> bars, int maxGapBars = CrossTickerAlignmentSettings.DefaultMaxGapBars, string symbol = Other)
        => new(new Dictionary<string, ImmutableArray<CandleData>> { [symbol] = bars }, maxGapBars);

    private static CandleData Flat(int day, decimal close) => SyntheticBars.Bar(day, close, close, close, close);

    private static BacktestInput Input(ImmutableArray<CandleData> bars, BacktestComparisonData? comparisonData, int tradingStartIndex = 0)
        => new(bars, Primary, TimeFrame.D1, BacktestInput.CurrentDataVersion,
            SyntheticBars.Start, SyntheticBars.Start.AddDays(2000), 0, tradingStartIndex, null, comparisonData);

    private static BacktestConditionEntry Condition(
        BacktestConditionSide left,
        ComparisonOperator comparison = ComparisonOperator.GreaterThan,
        decimal right = 0m,
        BacktestConditionRole role = BacktestConditionRole.EntryOnly) => new()
    {
        Left = left,
        Operator = comparison,
        TargetMode = RightHandTargetMode.NumericValue,
        RightNumericValue = right,
        Role = role,
    };

    private static BacktestConditionSide Side(IndicatorType type, CoreIndicatorParameterBase? parameters = null, TimeFrame? frame = null)
        => new() { IndicatorType = type, Parameters = parameters, Frame = frame };

    private static ImmutableArray<decimal?> Series(
        ImmutableArray<CandleData> bars, StrategyIndicatorRequest request, BacktestComparisonData? comparisonData)
    {
        IndicatorSeriesSet set = ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default, bars, TimeFrame.D1, new[] { request }, comparisonData: comparisonData);
        return Enumerable.Range(0, bars.Length).Select(i => set.ValueAt(request.Key, i)).ToImmutableArray();
    }

    private sealed class RequestingStrategy : IBacktestStrategy
    {
        private readonly IReadOnlyList<StrategyIndicatorRequest> _requests;
        public RequestingStrategy(params StrategyIndicatorRequest[] requests) => _requests = requests;
        public string Name => "TwoSymbolRequesting";
        public IReadOnlyList<StrategyIndicatorRequest> GetRequiredIndicators() => _requests;
        public StrategyOrderRequest? Evaluate(StrategyContext context) => null;
    }

    private static BacktestRunSnapshot Snapshot(
        IEnumerable<BacktestConditionEntry> conditions, int firstDay = 0, int lastDay = 2000, TimeFrame frame = TimeFrame.D1) => new(
        Primary,
        frame,
        SyntheticBars.Start.AddDays(firstDay),
        SyntheticBars.Start.AddDays(lastDay),
        VerificationHarness.MakeConfig(),
        conditions.ToImmutableArray(),
        null,
        ImmutableArray<StrategyIndicatorRequest>.Empty,
        BacktestReportDefaults.BuiltIn,
        BacktestDefaults.BootstrapSeed,
        BacktestDefaults.BootstrapIterations);

    private static FakeDataService Store(params (string Symbol, ImmutableArray<CandleData> Bars)[] series)
        => new(series.ToDictionary(s => s.Symbol, s => (IReadOnlyList<CandleData>)s.Bars.ToList()));

    // ---- which indicators ----

    [Fact]
    public void TheBacktestRuleAddsExactlyTheEighteenTwoSymbolIndicators()
    {
        foreach (IndicatorType type in new IndicatorFactory().GetRegisteredTypes())
        {
            bool twoSymbol = TwoSymbolTypes.Contains(type);
            Assert.Equal(twoSymbol, ScreenerIndicatorEligibility.IsTwoTickerType(type));
            Assert.Equal(twoSymbol || BacktestIndicatorEligibility.IsAllowed(type), BacktestRunIndicatorEligibility.IsAllowed(type));
            Assert.Equal(!BacktestRunIndicatorEligibility.IsAllowed(type), BacktestRunIndicatorEligibility.IsTypeBlocked(type));
        }

        Assert.False(BacktestRunIndicatorEligibility.IsAllowed(IndicatorType.MarketBreadth));
        Assert.False(BacktestRunIndicatorEligibility.IsAllowed(IndicatorType.McClellanOscillator));
    }

    [Theory]
    [MemberData(nameof(AllTwoSymbolTypes))]
    public void TrainingExportAndPrediction_StillRefuseTwoSymbolIndicators(IndicatorType type)
        => Assert.Throws<InvalidOperationException>(() => BacktestIndicatorEligibility.ThrowIfRefused(type));

    // ---- condition validation ----

    [Theory]
    [MemberData(nameof(TypesNeedingASymbol))]
    public void Condition_WithoutARequiredComparisonSymbol_IsRefused(IndicatorType type)
    {
        foreach (CoreIndicatorParameterBase? parameters in new[] { null, Parameters(type, "  ") })
        {
            var ex = Assert.Throws<ArgumentException>(() => new ConditionBasedBacktestStrategy(new[] { Condition(Side(type, parameters)) }));
            Assert.Contains($"ConditionEntries[0].Left: '{type}' needs a ComparisonSymbol.", ex.Message);
        }
    }

    [Theory]
    [MemberData(nameof(TypesAllowingABlankSymbol))]
    public void Condition_WithABlankSymbol_ComparesPriceWithVolume(IndicatorType type)
    {
        var strategy = new ConditionBasedBacktestStrategy(new[] { Condition(Side(type)) });

        BacktestResult result = VerificationHarness.Run(
            VerificationHarness.MakeInput(SyntheticBars.SeededRandomWalk(7, 200, 100m)), VerificationHarness.MakeConfig(), strategy);

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Empty(result.ComparisonCoverage);
        Assert.DoesNotContain(result.Warnings, w => w.Code == WarningCode.ComparisonBarsMissing);
    }

    [Theory]
    [InlineData(TimeFrame.W1)]
    [InlineData(TimeFrame.MN1)]
    public void Condition_OnAHigherTimeframe_IsRefused(TimeFrame frame)
    {
        var side = Side(IndicatorType.PairRatio, Parameters(IndicatorType.PairRatio), frame);

        var ex = Assert.Throws<ArgumentException>(() => new ConditionBasedBacktestStrategy(new[] { Condition(side) }));

        Assert.Contains($"'PairRatio' compares two symbols and runs on daily bars only; Frame '{frame}' is not allowed.", ex.Message);
    }

    [Fact]
    public void Condition_MayCombineADailyTwoSymbolSideWithAWeeklySingleSymbolSide()
    {
        var entry = new BacktestConditionEntry
        {
            Left = Side(IndicatorType.PairRatio, Parameters(IndicatorType.PairRatio), TimeFrame.D1),
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.Indicator,
            Right = Side(IndicatorType.SMA, new CoreSmaParameter { Period = 3 }, TimeFrame.W1),
            Role = BacktestConditionRole.EntryOnly,
        };

        _ = new ConditionBasedBacktestStrategy(new[] { entry });
    }

    // ---- what a run must be given ----

    [Fact]
    public void Run_ThatIsNotDaily_IsRefused_AlsoWithABlankSymbol()
    {
        var request = new StrategyIndicatorRequest("k", IndicatorType.Correlation, null);

        var ex = Assert.Throws<BacktestComparisonRuleException>(() => ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default, SyntheticBars.Ramp(30, 100m, 1m), TimeFrame.W1, new[] { request }));

        Assert.Equal("'Correlation' compares two symbols and needs a daily (D1) backtest.", ex.Message);
        Assert.Equal(BacktestComparisonRule.DailyRunRequired, ex.Rule);
        Assert.Equal(IndicatorType.Correlation, ex.IndicatorType);
    }

    [Fact]
    public void Request_OnAHigherTimeframe_IsRefused_InsteadOfHavingNoValue()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => BacktestComparisonRequests.Validate(
            new[] { PairRatioRequest(frame: TimeFrame.W1) }, TimeFrame.D1));

        Assert.Contains("daily bars only", ex.Message);
    }

    [Theory]
    [MemberData(nameof(TypesNeedingASymbol))]
    public void Request_WithoutARequiredSymbol_IsRefused_InsteadOfHavingNoValue(IndicatorType type)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => VerificationHarness.Run(
            VerificationHarness.MakeInput(SyntheticBars.Ramp(30, 100m, 1m)),
            VerificationHarness.MakeConfig(),
            new RequestingStrategy(new StrategyIndicatorRequest("k", type, null))));

        Assert.Contains($"'{type}' needs a ComparisonSymbol.", ex.Message);
    }

    [Fact]
    public void Run_WithoutTheNamedSymbolsBars_IsRefused_InsteadOfHavingNoValue()
    {
        ImmutableArray<CandleData> bars = SyntheticBars.Ramp(30, 100m, 1m);
        var strategy = new RequestingStrategy(PairRatioRequest());

        foreach (BacktestComparisonData? data in new[] { null, Data(bars, symbol: "ELSE") })
        {
            var ex = Assert.Throws<InvalidOperationException>(() => VerificationHarness.Run(Input(bars, data), VerificationHarness.MakeConfig(), strategy));
            Assert.Contains($"'{Other}', but its daily bars were not supplied", ex.Message);
        }
    }

    [Fact]
    public void Run_CountsSpellingsOfOneSymbolOnce_AndRefusesMoreThanTheLimit()
    {
        int limit = StockAnalyzer.Core.Models.Watchlist.WatchlistConstants.MaxRelativePerformanceTargets;
        List<StrategyIndicatorRequest> requests = Enumerable.Range(0, limit - 1)
            .Select(i => PairRatioRequest($"SYM{i}", $"k{i}"))
            .Append(PairRatioRequest("BRK.B", "a"))
            .Append(PairRatioRequest("brk-b", "b"))
            .ToList();

        IReadOnlyList<BacktestComparisonInstrument> instruments = BacktestComparisonRequests.Validate(requests, TimeFrame.D1);

        Assert.Equal(limit, instruments.Count);
        Assert.Equal(new[] { "BRK.B", "BRK-B" }, instruments[^1].Spellings);

        requests.Add(PairRatioRequest("ONEMORE", "c"));
        var ex = Assert.Throws<BacktestComparisonRuleException>(() => BacktestComparisonRequests.Validate(requests, TimeFrame.D1));
        Assert.Contains($"at most {limit} symbols", ex.Message);
        Assert.Equal(BacktestComparisonRule.TooManySymbols, ex.Rule);
        Assert.Equal(limit + 1, ex.SymbolCount);
    }

    [Fact]
    public void ComparisonData_AllowsEqualTimestamps_ButNotUnorderedOrNonUtcOnes()
    {
        _ = Data(ImmutableArray.Create(Flat(0, 1m), Flat(0, 2m), Flat(1, 3m)));

        Assert.Throws<ArgumentException>(() => Data(ImmutableArray.Create(Flat(1, 1m), Flat(0, 2m))));
        var local = new CandleData(DateTime.SpecifyKind(SyntheticBars.Start, DateTimeKind.Unspecified), 1m, 1m, 1m, 1m, 1);
        Assert.Throws<ArgumentException>(() => Data(ImmutableArray.Create(local)));
    }

    // ---- preparation ----

    [Fact]
    public async Task Preparation_LoadsTheComparisonBarsUpToTheEvaluationEnd_WithTheConfiguredGapLimit()
    {
        ImmutableArray<CandleData> bars = SyntheticBars.Ramp(20, 100m, 1m);
        var service = new BacktestRunPreparationService(
            Store((Primary, bars), (Other, SyntheticBars.Ramp(20, 50m, 1m))),
            crossTickerSettings: Options.Create(new CrossTickerAlignmentSettings { MaxGapBars = 5 }));

        PreparedBacktestRun prepared = await service.PrepareAsync(
            Snapshot(new[] { Condition(Side(IndicatorType.PairRatio, Parameters(IndicatorType.PairRatio))) }, lastDay: 9), CancellationToken.None);

        BacktestComparisonData data = Assert.IsType<BacktestComparisonData>(prepared.Input.ComparisonData);
        Assert.Equal(5, data.MaxGapBars);
        Assert.Equal(10, data.BarsBySymbol[Other].Length);
        Assert.Equal(data.BarsBySymbol[Other], data.BarsBySymbol["other"]);
    }

    [Fact]
    public async Task Preparation_WithoutATwoSymbolCondition_HasNoComparisonData()
    {
        var service = new BacktestRunPreparationService(Store((Primary, SyntheticBars.Ramp(20, 100m, 1m))));

        PreparedBacktestRun prepared = await service.PrepareAsync(
            Snapshot(new[] { VerificationHarness.LongEntryCloseAbove(1m) }), CancellationToken.None);

        Assert.Null(prepared.Input.ComparisonData);
    }

    [Fact]
    public async Task Preparation_NamesEveryComparisonSymbolWithoutStoredBars()
    {
        var service = new BacktestRunPreparationService(Store((Primary, SyntheticBars.Ramp(20, 100m, 1m))));
        var conditions = new[]
        {
            Condition(Side(IndicatorType.PairRatio, Parameters(IndicatorType.PairRatio, "NONE1"))),
            Condition(Side(IndicatorType.RollingBeta, Parameters(IndicatorType.RollingBeta, "NONE2"))),
        };

        var ex = await Assert.ThrowsAsync<ComparisonDataUnavailableException>(
            () => service.PrepareAsync(Snapshot(conditions), CancellationToken.None));

        Assert.Equal(new[] { "NONE1", "NONE2" }, ex.Symbols);
        Assert.Equal("No stored daily bars for comparison symbol(s): NONE1, NONE2.", ex.Message);
    }

    [Fact]
    public async Task Preparation_OfAWeeklyRunWithATwoSymbolCondition_IsRefused()
    {
        var service = new BacktestRunPreparationService(Store((Primary, SyntheticBars.Ramp(20, 100m, 1m))));

        var ex = await Assert.ThrowsAsync<BacktestComparisonRuleException>(() => service.PrepareAsync(
            Snapshot(new[] { Condition(Side(IndicatorType.Correlation)) }, frame: TimeFrame.W1), CancellationToken.None));

        Assert.Contains("needs a daily (D1) backtest", ex.Message);
    }

    [Fact]
    public async Task ComparisonBarsThatNeverOverlapThePeriod_RunAndReportEveryBarAsMissing()
    {
        ImmutableArray<CandleData> bars = SyntheticBars.Ramp(10, 100m, 1m);
        ImmutableArray<CandleData> later = Enumerable.Range(100, 5).Select(day => Flat(day, 50m)).ToImmutableArray();
        var service = new BacktestRunPreparationService(Store((Primary, bars), (Other, later)));

        PreparedBacktestRun prepared = await service.PrepareAsync(
            Snapshot(new[] { Condition(Side(IndicatorType.PairRatio, Parameters(IndicatorType.PairRatio))) }, lastDay: 9), CancellationToken.None);
        BacktestResult result = VerificationHarness.Run(prepared.Input, prepared.Configuration, prepared.Strategy);

        Assert.Equal(new BacktestComparisonCoverage(Other, 10, 10), Assert.Single(result.ComparisonCoverage));
        Assert.Empty(result.Signals);
    }

    // ---- values and warnings ----

    private static ImmutableArray<CandleData> FivePrimaryBars()
        => ImmutableArray.Create(Flat(0, 10m), Flat(1, 11m), Flat(2, 12m), Flat(3, 13m), Flat(4, 15m));

    private static ImmutableArray<CandleData> ComparisonWithoutTheThirdDay()
        => ImmutableArray.Create(Flat(0, 20m), Flat(1, 22m), Flat(3, 26m), Flat(4, 30m));

    [Fact]
    public void MissingComparisonBar_HasNoValue_AndIsReportedWithItsCounts()
    {
        BacktestInput input = Input(FivePrimaryBars(), Data(ComparisonWithoutTheThirdDay()));

        BacktestResult result = VerificationHarness.Run(input, VerificationHarness.MakeConfig(), new RequestingStrategy(PairRatioRequest()));

        Assert.Equal(new decimal?[] { 0.5m, 0.5m, null, 0.5m, 0.5m }, Series(input.Bars, PairRatioRequest(), input.ComparisonData));
        BacktestWarning warning = Assert.Single(result.Warnings, w => w.Code == WarningCode.ComparisonBarsMissing);
        Assert.Equal(2, warning.BarIndex);
        Assert.Equal(input.Bars[2].Timestamp, warning.Timestamp);
        Assert.Equal(
            "Comparison data missing: OTHER has no daily bar on 1 of 5 evaluation bars; PairRatio.Main has no value on 1 of 5 evaluation bars (warm-up included).",
            warning.Message);
        Assert.Equal(new BacktestComparisonCoverage(Other, 1, 5), Assert.Single(result.ComparisonCoverage));
    }

    [Fact]
    public void MissingBarBeforeTheEvaluationPeriod_IsNotCounted_ButTheSymbolIsStillListed()
    {
        BacktestInput input = Input(FivePrimaryBars(), Data(ComparisonWithoutTheThirdDay()), tradingStartIndex: 3);

        BacktestResult result = VerificationHarness.Run(input, VerificationHarness.MakeConfig(), new RequestingStrategy(PairRatioRequest()));

        Assert.DoesNotContain(result.Warnings, w => w.Code == WarningCode.ComparisonBarsMissing);
        Assert.Equal(new BacktestComparisonCoverage(Other, 0, 2), Assert.Single(result.ComparisonCoverage));
    }

    [Fact]
    public void TwoIndicatorsOnOneSymbol_GiveTwoWarnings_AndOneCoverageEntry()
    {
        BacktestInput input = Input(FivePrimaryBars(), Data(ComparisonWithoutTheThirdDay()));
        var spread = new StrategyIndicatorRequest("spread", IndicatorType.PairSpread, Parameters(IndicatorType.PairSpread, "other"));

        BacktestResult result = VerificationHarness.Run(input, VerificationHarness.MakeConfig(), new RequestingStrategy(PairRatioRequest(), spread));

        Assert.Equal(2, result.Warnings.Count(w => w.Code == WarningCode.ComparisonBarsMissing));
        Assert.Single(result.ComparisonCoverage);
    }

    [Fact]
    public void ExitConditionWithoutAValue_KeepsThePosition_WhileTheStopLossStillCloses()
    {
        ImmutableArray<CandleData> bars = ImmutableArray.Create(Flat(0, 100m), Flat(1, 100m), Flat(2, 100m), Flat(3, 100m), Flat(4, 80m), Flat(5, 80m));
        BacktestComparisonData noComparisonBar = Data(ImmutableArray<CandleData>.Empty);
        var entries = new[]
        {
            Condition(Side(IndicatorType.Price), right: 90m),
            Condition(
                Side(IndicatorType.PairRatio, Parameters(IndicatorType.PairRatio)),
                ComparisonOperator.LessThan, 1_000_000m, BacktestConditionRole.ExitOnly),
        };

        BacktestResult held = VerificationHarness.Run(
            Input(bars, noComparisonBar), VerificationHarness.MakeConfig(), new ConditionBasedBacktestStrategy(entries));
        BacktestResult stopped = VerificationHarness.Run(
            Input(bars, noComparisonBar), VerificationHarness.MakeConfig(),
            new ConditionBasedBacktestStrategy(entries, new BacktestRiskManagementSettings { StopLossPercent = 0.10m }));
        BacktestResult exited = VerificationHarness.Run(
            Input(bars, Data(bars)), VerificationHarness.MakeConfig(), new ConditionBasedBacktestStrategy(entries));

        Assert.NotEmpty(held.Fills);
        Assert.Empty(held.Trades);
        Assert.Single(stopped.Trades);
        Assert.NotEmpty(exited.Trades);
    }

    [Fact]
    public void ComparisonSeriesWithADuplicatedDate_UsesTheFirstBar_LikeTheScreener()
    {
        ImmutableArray<CandleData> bars = FivePrimaryBars();
        ImmutableArray<CandleData> duplicated = ImmutableArray.Create(Flat(0, 20m), Flat(1, 22m), Flat(1, 999m), Flat(2, 24m), Flat(3, 26m), Flat(4, 30m));

        ImmutableArray<decimal?> values = Series(bars, PairRatioRequest(), Data(duplicated));
        BacktestResult result = VerificationHarness.Run(Input(bars, Data(duplicated)), VerificationHarness.MakeConfig(), new RequestingStrategy(PairRatioRequest()));

        Assert.Equal(RunStatus.Completed, result.Status);
        Assert.Equal(0.5m, values[1]);
        var screenerSide = ScreenerSide(IndicatorType.PairRatio, period: null);
        Assert.Equal(values[1], new ScreenerValueExtractor().ExtractValueNullable(screenerSide, bars.Take(2).ToList(), default, ScreenerBars(duplicated)));
    }

    private static ScreenerIndicatorSideConfig ScreenerSide(IndicatorType type, int? period)
    {
        var parameters = new Dictionary<string, object> { ["ComparisonSymbol"] = Other };
        if (period is { } value) parameters["Period"] = value;
        return new ScreenerIndicatorSideConfig { IndicatorType = type, OutputName = "Main", Parameters = parameters };
    }

    private static ScreenerSecondaryCandles ScreenerBars(ImmutableArray<CandleData> bars, int maxGapBars = CrossTickerAlignmentSettings.DefaultMaxGapBars)
        => new(
            new Dictionary<string, IReadOnlyList<CoreCandleData?>>(StringComparer.OrdinalIgnoreCase)
            {
                [Other] = bars.Select(b => (CoreCandleData?)new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToList(),
            },
            maxGapBars);

    [Theory]
    [InlineData(IndicatorType.PairRatio)]
    [InlineData(IndicatorType.Correlation)]
    [InlineData(IndicatorType.RollingBeta)]
    public void Value_OnEveryDate_EqualsTheScreeners_WhenTheCalendarsDiffer(IndicatorType type)
    {
        const int period = 8;
        const int maxGapBars = 3;
        ImmutableArray<CandleData> all = SyntheticBars.SeededRandomWalk(11, 90, 100m);
        ImmutableArray<CandleData> primary = all.Where((_, day) => day % 11 != 3).ToImmutableArray();
        // Days 40..46 are missing on top of the regular holidays: longer than the gap limit, so the calculation restarts after it.
        ImmutableArray<CandleData> comparison = SyntheticBars.SeededRandomWalk(23, 90, 60m)
            .Where((_, day) => day % 7 != 5 && (day < 40 || day > 46))
            .ToImmutableArray();
        CoreIndicatorParameterBase parameters = Parameters(type);
        int? screenerPeriod = null;
        if (parameters is CoreCorrelationParameter correlation) { correlation.Period = period; screenerPeriod = period; }
        if (parameters is CoreRollingBetaParameter beta) { beta.Period = period; screenerPeriod = period; }
        var request = new StrategyIndicatorRequest("k", type, parameters);
        ScreenerIndicatorSideConfig side = ScreenerSide(type, screenerPeriod);
        ScreenerSecondaryCandles secondary = ScreenerBars(comparison, maxGapBars);
        var extractor = new ScreenerValueExtractor();

        ImmutableArray<decimal?> values = Series(primary, request, Data(comparison, maxGapBars));

        Assert.Contains(values, v => v.HasValue);
        for (int i = 0; i < primary.Length; i++)
        {
            Assert.Equal(extractor.ExtractValueNullable(side, primary.Take(i + 1).ToList(), default, secondary), values[i]);
        }
    }

    [Theory]
    [MemberData(nameof(AllTwoSymbolTypes))]
    public void Value_DoesNotDependOnLaterBarsOfEitherSymbol(IndicatorType type)
    {
        const int count = 400;
        const int changedFrom = 300;
        ImmutableArray<CandleData> primary = SyntheticBars.SeededRandomWalk(31, count, 100m);
        ImmutableArray<CandleData> comparison = SyntheticBars.SeededRandomWalk(47, count, 80m);

        ImmutableArray<CandleData> OwnCalendar(ImmutableArray<CandleData> bars) => bars.Where((_, day) => day % 13 != 4).ToImmutableArray();
        ImmutableArray<CandleData> OtherCalendar(ImmutableArray<CandleData> bars) => bars.Where((_, day) => day % 9 != 7).ToImmutableArray();

        var request = new StrategyIndicatorRequest("k", type, Parameters(type));
        ImmutableArray<CandleData> primaryBars = OwnCalendar(primary);
        ImmutableArray<decimal?> before = Series(primaryBars, request, Data(OtherCalendar(comparison)));
        ImmutableArray<decimal?> after = Series(
            OwnCalendar(SyntheticBars.Poison(primary, changedFrom, 1.5m, 0.7m)),
            request,
            Data(OtherCalendar(SyntheticBars.Poison(comparison, changedFrom, 0.6m, 1.4m))));

        DateTime firstChanged = primary[changedFrom].Timestamp;
        int unchanged = primaryBars.Count(bar => bar.Timestamp < firstChanged);
        Assert.Contains(before.Take(unchanged), v => v.HasValue);
        Assert.Equal(before.Take(unchanged), after.Take(unchanged));
    }

    // ---- save, load, run ----

    [Theory]
    [MemberData(nameof(AllTwoSymbolTypes))]
    public async Task SavedCondition_LoadsAndRunsWithAFingerprint(IndicatorType type)
    {
        // A leaf of a tree carries no Role: its place in the tree is its role.
        var leaf = new BacktestConditionEntry
        {
            Left = Side(type, Parameters(type)),
            Operator = ComparisonOperator.GreaterThan,
            TargetMode = RightHandTargetMode.NumericValue,
        };
        var tree = ConditionTreeTestKit.Tree(entryLong: ConditionTreeTestKit.And(new BacktestConditionLeaf(leaf)));
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver(),
            IncludeFields = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };
        string json = JsonSerializer.Serialize(BacktestConditionTreeDtoMapper.ToDto(tree), options);

        BacktestConditionTree loaded = BacktestConditionTreeDtoMapper.ToTree(JsonSerializer.Deserialize<BacktestConditionTreeDto>(json, options)!);

        BacktestConditionSide side = ((BacktestConditionLeaf)loaded.EntryLong.Children[0]).Comparison.Left;
        Assert.IsType(Parameters(type).GetType(), side.Parameters);
        Assert.Equal(Other, ((ICrossTickerParameter)side.Parameters!).ComparisonSymbol);

        var service = new BacktestRunPreparationService(
            Store((Primary, SyntheticBars.SeededRandomWalk(31, 400, 100m)), (Other, SyntheticBars.SeededRandomWalk(47, 400, 80m))));
        PreparedBacktestRun prepared = await service.PrepareAsync(
            Snapshot(Array.Empty<BacktestConditionEntry>()) with { ConditionTree = loaded }, CancellationToken.None);
        BacktestResult result = VerificationHarness.Run(prepared.Input, prepared.Configuration, prepared.Strategy);

        Assert.Equal(RunStatus.Completed, result.Status);
        BacktestRunFingerprint fingerprint = prepared.ReportOptions.RunFingerprintBuilder!.Seal(result);
        Assert.True(fingerprint.IsAvailable, fingerprint.UnavailableReason);
    }

    // ---- fingerprint and bookkeeping ----

    private static byte[] Preimage(BacktestInput input)
    {
        var strategy = new ConditionBasedBacktestStrategy(new[] { VerificationHarness.LongEntryCloseAbove(1m) });
        BacktestConfiguration configuration = VerificationHarness.MakeConfig();
        BacktestRunFingerprintBuilder builder = BacktestRunFingerprintBuilder.Freeze(input, configuration, strategy);
        // The same result is sealed every time, so a difference comes from the frozen input only.
        BacktestResult result = VerificationHarness.Run(Input(FivePrimaryBars(), null), configuration, strategy);
        BacktestRunFingerprint fingerprint = builder.Seal(result);
        Assert.True(fingerprint.IsAvailable, fingerprint.UnavailableReason);
        return fingerprint.GetHash();
    }

    [Fact]
    public void Fingerprint_ChangesWithAComparisonBarAndWithTheGapLimit()
    {
        ImmutableArray<CandleData> bars = FivePrimaryBars();
        ImmutableArray<CandleData> comparison = ComparisonWithoutTheThirdDay();
        byte[] without = Preimage(Input(bars, null));
        byte[] with = Preimage(Input(bars, Data(comparison)));

        Assert.NotEqual(without, with);
        Assert.Equal(with, Preimage(Input(bars, Data(comparison))));
        Assert.NotEqual(with, Preimage(Input(bars, Data(comparison.SetItem(3, Flat(4, 31m))))));
        Assert.NotEqual(with, Preimage(Input(bars, Data(comparison, maxGapBars: 31))));
    }

    [Fact]
    public void AdjustedBars_KeepTheComparisonData()
    {
        BacktestInput input = Input(FivePrimaryBars(), Data(ComparisonWithoutTheThirdDay()));

        Assert.Same(input.ComparisonData, input.WithBars(input.Bars).ComparisonData);
    }

    [Fact]
    public void WorkingMemoryEstimate_CountsEachComparisonSeriesOnce()
    {
        ImmutableArray<CandleData> comparison = ComparisonWithoutTheThirdDay();
        var twoSpellings = new BacktestComparisonData(
            new Dictionary<string, ImmutableArray<CandleData>> { ["BRK.B"] = comparison, ["BRK-B"] = comparison }, 30);
        var requests = Array.Empty<StrategyIndicatorRequest>();

        long without = BacktestEngine.EstimateWorkingMemoryBytes(Input(FivePrimaryBars(), null), requests);
        long with = BacktestEngine.EstimateWorkingMemoryBytes(Input(FivePrimaryBars(), twoSpellings), requests);

        Assert.Equal(comparison.Length * 64L, with - without);
    }
}
