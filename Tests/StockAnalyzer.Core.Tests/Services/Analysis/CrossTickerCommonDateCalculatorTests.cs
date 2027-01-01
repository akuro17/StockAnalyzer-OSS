using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Tests.Backtest.Verification;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Analysis;

/// <summary>
/// <see cref="CrossTickerCommonDateCalculator"/>: two-symbol indicators read only the dates both symbols have. Every two-symbol indicator the factory
/// registers is covered (no fixed list).
/// </summary>
public sealed class CrossTickerCommonDateCalculatorTests
{
    private const string ComparisonSymbol = "BENCH";
    private const int DefaultGap = CrossTickerAlignmentSettings.DefaultMaxGapBars;

    private static readonly DateTime Day1 = new(2025, 3, 3, 0, 0, 0, DateTimeKind.Utc);

    public static IEnumerable<object[]> TwoTickerTypes()
        => IndicatorFactory.Default.GetRegisteredTypes()
            .Where(type => IndicatorFactory.Default.Create(type) is ICrossTickerIndicator)
            .OrderBy(type => type.ToString(), StringComparer.Ordinal)
            .Select(type => new object[] { type });

    [Fact]
    public void AllEighteenTwoSymbolIndicatorsAreCovered() => Assert.Equal(18, TwoTickerTypes().Count());

    // ---- the confirmed examples ------------------------------------------------------------------------------------------------------

    // These examples are also published in API_SPECIFICATION.md (aligned cross-ticker periods).
    [Theory]
    [InlineData(TimeFrame.W1, new[] { 108, 112 }, new[] { 109, 112 }, new[] { 108 }, new[] { 108 }, "1")]
    [InlineData(TimeFrame.W1, new[] { 131, 202 }, new[] { 201 }, new[] { 129 }, new[] { 129 }, "1")]
    [InlineData(TimeFrame.W1, new[] { 202, 209, 216 }, new[] { 202, 216 }, new[] { 129, 205, 212 }, new[] { 129, 212 }, "101")]
    [InlineData(TimeFrame.MN1, new[] { 131, 202 }, new[] { 201 }, new[] { 201 }, new[] { 201 }, "1")]
    public void PeriodStartExamplesSeparateKeysMembershipAndIndicatorValues(
        TimeFrame frame, int[] aDates, int[] bDates, int[] aKeys, int[] bKeys, string mask)
    {
        static DateTime Date(int mmdd) => new(2024, mmdd / 100, mmdd % 100, 0, 0, 0, DateTimeKind.Utc);
        var a = aDates.Prepend(102).Select(d => At(Date(d), 100m + d)).ToArray();
        var b = bDates.Prepend(102).Select(d => At(Date(d), 200m + d)).ToArray();
        var cache = new IndicatorTimeframeFrameCache(a);
        var primary = cache.Get(frame)!.Candles;
        var secondary = cache.GetSecondary(ComparisonSymbol, frame, b, a[^1].Timestamp)!;

        Assert.Equal(aKeys.Prepend(101).Select(Date), TimeFrameAggregator.AggregateToPeriodStart(a, frame).Select(c => c.Timestamp));
        Assert.Equal(bKeys.Prepend(101).Select(Date), TimeFrameAggregator.AggregateToPeriodStart(b, frame).Select(c => c.Timestamp));
        Assert.Equal(aKeys.Select(Date), primary.Select(c => c.Timestamp));
        Assert.Equal(bKeys.Select(Date), secondary.Select(c => c.Timestamp));
        // Membership is independent of both the indicator warm-up and the tool's return-sample count.
        Assert.Equal(mask, string.Concat(primary.Select(c =>
            CrossTickerCommonDateCalculator.CountUnmatched(new[] { c }, secondary, frame, 0) == 0 ? "1" : "0")));
        var spread = CrossTickerCommonDateCalculator.Calculate(Create(IndicatorType.PairSpread), primary, secondary, frame, DefaultGap);
        Assert.True(spread.IsSuccessful, spread.ErrorMessage);
        Assert.Equal(primary.Select((c, i) => mask[i] == '0' ? (decimal?)null
            : c.Close - secondary.Single(s => s.Timestamp == c.Timestamp).Close), spread.MainValues);
        var correlation = CrossTickerCommonDateCalculator.Calculate(
            Create(IndicatorType.Correlation, p => ((CoreCorrelationParameter)p).Period = 3), primary, secondary, frame, DefaultGap);
        Assert.True(correlation.IsSuccessful, correlation.ErrorMessage);
        Assert.All(correlation.MainValues, v => Assert.Null(v));
    }

    [Theory]
    [InlineData(0)] // Empty raw input.
    [InlineData(1)] // Only the leading comparison period.
    [InlineData(2)] // No comparison period at or before the cutoff.
    public void NoComparisonPeriodAfterDroppingTheSeedMeansNullAtTheHelperAndZeroAtTheJoin(int input)
    {
        var seed = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var a = new[] { At(seed, 10m), At(seed.AddDays(7), 11m) };
        var cache = new IndicatorTimeframeFrameCache(a);
        var raw = input switch { 0 => Array.Empty<CoreCandleData>(), 1 => new[] { a[0] }, _ => new[] { At(seed.AddDays(14), 99m) } };
        var secondary = cache.GetSecondary(ComparisonSymbol, TimeFrame.W1, raw, a[^1].Timestamp);
        Assert.Null(secondary);
        var primary = cache.Get(TimeFrame.W1)!.Candles;
        Assert.Single(primary);
        Assert.Equal(primary.Length, CrossTickerCommonDateCalculator.CountUnmatched(primary, secondary, TimeFrame.W1, 0));
        Assert.Throws<ArgumentNullException>(() => cache.GetSecondary(ComparisonSymbol, TimeFrame.W1, null!, a[^1].Timestamp));
    }

    [Fact]
    public void AComparisonBarAfterTheInclusiveCutoffCannotChangeEvenTheSameWeeksClose()
    {
        var first = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        var cutoff = first.AddDays(7);
        var a = new[] { At(first, 10m), At(cutoff, 11m) };
        var b = new[] { At(first, 20m), At(cutoff, 21m), At(cutoff.AddDays(1), 999m), At(cutoff.AddDays(7), 1000m) };
        var only = Assert.Single(new IndicatorTimeframeFrameCache(a).GetSecondary(ComparisonSymbol, TimeFrame.W1, b, cutoff)!);
        Assert.Equal(new DateTime(2024, 1, 8), only.Timestamp);
        Assert.Equal(21m, only.Close);
        Assert.Equal(1000, only.Volume);
    }

    [Fact]
    public void OnlySharedDatesEnterTheCalculation_AndAnUnsharedDateHasNoValue()
    {
        CoreCandleData[] primary = Series(10m, 11m, 12m, 13m, 15m);
        CoreCandleData?[] comparison = Without(Series(20m, 22m, 0m, 26m, 30m), 2);

        IReadOnlyList<decimal?> spread = Calculate(Create(IndicatorType.PairSpread), primary, comparison).MainValues;
        IReadOnlyList<decimal?> correlation = Calculate(Create(IndicatorType.Correlation, p => ((CoreCorrelationParameter)p).Period = 3), primary, comparison).MainValues;

        Assert.Equal(new decimal?[] { -10m, -11m, null, -13m, -15m }, spread);
        Assert.Equal(new decimal?[] { null, null, null, 1m, 1m }, correlation.Select(v => v.HasValue ? Math.Round(v.Value, 8) : (decimal?)null));
    }

    [Theory]
    [InlineData(4, 35)] // 30 primary-only bars (5..34): one segment, the first bar after the gap already has a full window
    [InlineData(3, 37)] // 31 primary-only bars (4..34): the calculation restarts and needs three new bars
    public void MoreThanTheGapLimitRestartsTheCalculation(int lastSharedBeforeTheGap, int firstValueAfterTheGap)
    {
        CoreCandleData[] primary = Series(Enumerable.Range(0, 40).Select(i => 100m + i * i % 13 + i).ToArray());
        CoreCandleData?[] comparison = primary
            .Select((bar, i) => (Bar: bar, Index: i))
            .Where(x => x.Index <= lastSharedBeforeTheGap || x.Index >= 35)
            .Select(x => (CoreCandleData?)(x.Bar with { Close = 300m - x.Bar.Close }))
            .ToArray();

        IReadOnlyList<decimal?> values = Calculate(Create(IndicatorType.Correlation, p => ((CoreCorrelationParameter)p).Period = 3), primary, comparison).MainValues;

        Assert.Equal(40, values.Count);
        for (int i = 35; i < 40; i++)
        {
            Assert.Equal(i >= firstValueAfterTheGap, values[i].HasValue);
        }
    }

    [Fact]
    public void AReturnBasedIndicatorNeedsOneMoreSharedBarThanItsPeriod()
    {
        CoreCandleData[] primary = Series(100m, 101m, 103m, 102m, 106m, 105m, 109m, 111m);
        CoreCandleData?[] comparison = Without(Series(50m, 51m, 51.5m, 51m, 53m, 52m, 54m, 56m), 1);

        IReadOnlyList<decimal?> beta = Calculate(Create(IndicatorType.RollingBeta, p => ((CoreRollingBetaParameter)p).Period = 3), primary, comparison).MainValues;

        // Shared bars are 0, 2, 3, 4, ...: the fourth one is bar 4.
        Assert.All(beta.Take(4), v => Assert.Null(v));
        Assert.NotNull(beta[4]);
    }

    // ---- equal calendars: the indicator's own result ---------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(TwoTickerTypes))]
    public void WithEqualCalendarsTheResultIsTheIndicatorsOwn(IndicatorType type)
    {
        (CoreCandleData[] primary, CoreCandleData?[] comparison) = RandomWalks();
        ICoreIndicator direct = Create(type);
        ((ICrossTickerIndicator)direct).SetSecondaryCandles(comparison);

        IIndicatorResult expected = direct.Calculate(primary);
        IIndicatorResult actual = Calculate(Create(type), primary, comparison);

        AssertSameSeries(expected, actual);
        Assert.Contains(actual.MainValues, v => v.HasValue);
        Assert.Null(actual.CustomData);
        Assert.Null(actual.SignalProvider);
    }

    // ---- different calendars -----------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(TwoTickerTypes))]
    public void WithDifferentCalendarsTheResultIsTheOwnCalculationOnTheSharedBars_PutBackOnTheirDates(IndicatorType type)
    {
        (CoreCandleData[] allPrimary, CoreCandleData?[] allComparison) = RandomWalks();
        // Each side has holidays of its own.
        CoreCandleData[] primary = allPrimary.Where((_, i) => i % 29 != 7).ToArray();
        CoreCandleData?[] comparison = allComparison.Where((_, i) => i % 23 != 11).ToArray();

        var comparisonByDate = comparison.ToDictionary(c => c!.Timestamp);
        int[] shared = Enumerable.Range(0, primary.Length).Where(i => comparisonByDate.ContainsKey(primary[i].Timestamp)).ToArray();
        ICoreIndicator direct = Create(type);
        ((ICrossTickerIndicator)direct).SetSecondaryCandles(shared.Select(i => comparisonByDate[primary[i].Timestamp]).ToArray());
        IIndicatorResult onShared = direct.Calculate(shared.Select(i => primary[i]).ToArray());

        IIndicatorResult actual = Calculate(Create(type), primary, comparison);

        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        Assert.Equal(onShared.SeriesNamesList, actual.SeriesNamesList);
        foreach (string name in onShared.SeriesNamesList)
        {
            var expected = new decimal?[primary.Length];
            IReadOnlyList<decimal?> series = onShared.GetSeries(name);
            for (int k = 0; k < shared.Length && k < series.Count; k++)
            {
                expected[shared[k]] = series[k];
            }

            Assert.Equal(expected, actual.GetSeries(name));
        }

        Assert.Contains(actual.MainValues, v => v.HasValue);
    }

    [Theory]
    [MemberData(nameof(TwoTickerTypes))]
    public void ASegmentOfOneBarKeepsEverySeries_AndTheNextSegmentIsCalculatedOnItsOwn(IndicatorType type)
    {
        (CoreCandleData[] primary, CoreCandleData?[] all) = RandomWalks();
        const int SecondSegmentStart = 60;
        CoreCandleData?[] comparison = all.Where((_, i) => i == 0 || i >= SecondSegmentStart).ToArray();
        ICoreIndicator direct = Create(type);
        ((ICrossTickerIndicator)direct).SetSecondaryCandles(all.Skip(SecondSegmentStart).ToArray());
        IIndicatorResult own = direct.Calculate(primary.Skip(SecondSegmentStart).ToArray());

        IIndicatorResult actual = Calculate(Create(type), primary, comparison);

        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        Assert.Equal(own.SeriesNamesList, actual.SeriesNamesList);
        foreach (string name in own.SeriesNamesList)
        {
            Assert.Equal(primary.Length, actual.GetSeries(name).Count);
            Assert.Equal(own.GetSeries(name), actual.GetSeries(name).Skip(SecondSegmentStart));
            Assert.All(actual.GetSeries(name).Skip(1).Take(SecondSegmentStart - 1), v => Assert.Null(v));
        }
    }

    [Theory]
    [MemberData(nameof(TwoTickerTypes))]
    public void CalculatingTwiceOnOneInstanceGivesTheSameResult(IndicatorType type)
    {
        (CoreCandleData[] primary, CoreCandleData?[] all) = RandomWalks();
        CoreCandleData?[] comparison = all.Where((_, i) => i % 23 != 11 && (i < 80 || i > 120)).ToArray();
        ICoreIndicator indicator = Create(type);

        IIndicatorResult first = Calculate(indicator, primary, comparison);
        Dictionary<string, decimal?[]> snapshot = first.SeriesNamesList.ToDictionary(n => n, n => first.GetSeries(n).ToArray());
        IIndicatorResult second = Calculate(indicator, primary, comparison);

        Assert.Equal(snapshot.Keys, second.SeriesNamesList);
        foreach ((string name, decimal?[] values) in snapshot)
        {
            Assert.Equal(values, second.GetSeries(name));
        }
    }

    [Theory]
    [MemberData(nameof(TwoTickerTypes))]
    public void AValueNeverDependsOnALaterBarOfEitherSymbol(IndicatorType type)
    {
        const int Split = VerificationParameters.IndicatorPoisonStartIndex;
        ImmutableArray<CandleData> a = Walk(VerificationParameters.PrimarySeed);
        ImmutableArray<CandleData> b = Walk(VerificationParameters.SecondarySeed);
        CoreCandleData?[] Comparison(ImmutableArray<CandleData> bars)
            => ToCore(bars).Where((_, i) => i % 23 != 11 && (i < 80 || i > 120)).Select(c => (CoreCandleData?)c).ToArray();
        CoreCandleData[] primary = ToCore(a).Where((_, i) => i % 29 != 7).ToArray();
        int firstPoisonedPrimary = Array.FindIndex(primary, bar => bar.Timestamp >= a[Split].Timestamp);

        IIndicatorResult baseline = Calculate(Create(type), primary, Comparison(b));
        CoreCandleData[] poisonedPrimary = ToCore(SyntheticBars.Poison(a, Split, VerificationParameters.IndicatorPoisonUpFactor, VerificationParameters.IndicatorPoisonDownFactor))
            .Where((_, i) => i % 29 != 7).ToArray();
        IIndicatorResult primaryPoisoned = Calculate(Create(type), poisonedPrimary, Comparison(b));
        IIndicatorResult comparisonPoisoned = Calculate(
            Create(type), primary, Comparison(SyntheticBars.Poison(b, Split, VerificationParameters.IndicatorPoisonUpFactor, VerificationParameters.IndicatorPoisonDownFactor)));

        foreach (string name in baseline.SeriesNamesList)
        {
            decimal?[] prefix = baseline.GetSeries(name).Take(firstPoisonedPrimary).ToArray();
            Assert.Equal(prefix, primaryPoisoned.GetSeries(name).Take(firstPoisonedPrimary));
            Assert.Equal(prefix, comparisonPoisoned.GetSeries(name).Take(firstPoisonedPrimary));
        }

        Assert.Contains(baseline.MainValues.Take(firstPoisonedPrimary), v => v.HasValue);
    }

    [Theory]
    [MemberData(nameof(TwoTickerTypes))]
    public void ANamedSymbolWithoutASharedBarGivesNoValueOnEveryBar(IndicatorType type)
    {
        (CoreCandleData[] primary, CoreCandleData?[] comparison) = RandomWalks();
        CoreCandleData?[] otherYears = comparison.Select(c => (CoreCandleData?)(c! with { Timestamp = c.Timestamp.AddYears(20) })).ToArray();

        foreach (CoreCandleData?[]? none in new[] { null, Array.Empty<CoreCandleData?>(), otherYears, new CoreCandleData?[] { null, null } })
        {
            IIndicatorResult result = Calculate(Create(type), primary, none);

            Assert.True(result.IsSuccessful, result.ErrorMessage);
            Assert.NotEmpty(result.SeriesNamesList);
            foreach (string name in result.SeriesNamesList)
            {
                Assert.Equal(primary.Length, result.GetSeries(name).Count);
                Assert.All(result.GetSeries(name), v => Assert.Null(v));
            }
        }
    }

    // ---- previous-bar price types and re-basing follow the shared bars ----------------------------------------------------------------

    [Fact]
    public void APreviousBarPriceTypeReadsThePreviousSharedBar()
    {
        CoreCandleData[] primary = new[] { Bar(0, 100m), Bar(2, 100m) };
        // The comparison symbol traded on day 1 too (close 500), which the evaluated symbol did not.
        CoreCandleData?[] comparison = new CoreCandleData?[] { Bar(0, 40m), Bar(1, 500m), Bar(2, 30m) };

        IReadOnlyList<decimal?> spread = Calculate(
            Create(IndicatorType.PairSpread, p => ((CorePairParameterBase)p).ComparisonPriceSource = PriceType.TrueHigh), primary, comparison).MainValues;

        // True High of day 2 = max(High 30, previous SHARED close 40) = 40, not 500.
        Assert.Equal(60m, spread[1]);
    }

    [Fact]
    public void RatiocatorsNormalizedRatioStartsAt100AgainAfterARestart()
    {
        CoreCandleData[] primary = Series(10m, 12m, 14m, 16m, 18m, 20m);
        CoreCandleData?[] comparison = Without(Series(10m, 10m, 10m, 10m, 10m, 10m), 2, 3);
        ICoreIndicator indicator = Create(IndicatorType.Ratiocator, p => ((CoreRatiocatorParameter)p).CalculationMode = RatiocatorCalculationMode.NormalizedRatio);

        IReadOnlyList<decimal?> values = CrossTickerCommonDateCalculator.Calculate(indicator, primary, comparison, TimeFrame.D1, maxGapBars: 1).MainValues;

        Assert.Equal(new decimal?[] { 100m, 120m, null, null, 100m }, values.Take(5));
    }

    // ---- boundaries ---------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EmptyAndSingleBarInputs()
    {
        IIndicatorResult empty = Calculate(Create(IndicatorType.PairSpread), Array.Empty<CoreCandleData>(), Series(1m).Cast<CoreCandleData?>().ToArray());
        IIndicatorResult one = Calculate(Create(IndicatorType.PairSpread), Series(10m), new CoreCandleData?[] { Bar(0, 4m) });

        Assert.True(empty.IsSuccessful);
        Assert.Empty(empty.MainValues);
        Assert.Equal(new decimal?[] { 6m }, one.MainValues);
    }

    [Fact]
    public void ANullElementIsSkipped_AndTheFirstBarOfADuplicatedDateIsUsed()
    {
        CoreCandleData[] primary = Series(10m, 11m);
        CoreCandleData?[] comparison = { null, Bar(0, 1m), Bar(0, 2m), null, Bar(1, 3m) };

        Assert.Equal(new decimal?[] { 9m, 8m }, Calculate(Create(IndicatorType.PairSpread), primary, comparison).MainValues);
    }

    [Fact]
    public void ComparisonBarsOutsideThePrimarysPeriodChangeNothing_AndTheFirstAndLastDayStillMatch()
    {
        CoreCandleData[] primary = Series(10m, 11m, 12m);
        CoreCandleData?[] within = { Bar(0, 1m), Bar(1, 2m), Bar(2, 3m) };
        CoreCandleData?[] longer = new CoreCandleData?[] { Bar(-400, 100m), Bar(-1, 100m) }
            .Concat(within)
            .Concat(new CoreCandleData?[] { Bar(3, 100m), Bar(400, 100m) })
            .ToArray();

        Assert.Equal(new decimal?[] { 9m, 9m, 9m }, Calculate(Create(IndicatorType.PairSpread), primary, longer).MainValues);
        Assert.Equal(0, CrossTickerCommonDateCalculator.CountUnmatched(primary, longer, TimeFrame.D1, 0));
    }

    [Theory]
    [InlineData(IndicatorType.Correlation)]
    [InlineData(IndicatorType.CrossCorrelation)]
    public void ABlankSymbolStaysPriceAgainstVolume(IndicatorType type)
    {
        (CoreCandleData[] primary, CoreCandleData?[] comparison) = RandomWalks();
        ICoreIndicator Blank()
        {
            ICoreIndicator indicator = IndicatorFactory.Default.Create(type)!;
            indicator.Configure(indicator.GetDefaultSettings().ParameterObject!);
            return indicator;
        }

        AssertSameSeries(Blank().Calculate(primary), Calculate(Blank(), primary, comparison.Take(3).ToArray()));
    }

    [Theory]
    [InlineData(TimeFrame.W1, "2025-03-03", "2025-03-05")] // Monday and Wednesday of one ISO week
    [InlineData(TimeFrame.MN1, "2025-03-01", "2025-03-03")]
    public void WeeklyAndMonthlyBarsAreMatchedByPeriod(TimeFrame frame, string primaryDate, string comparisonDate)
    {
        CoreCandleData[] primary = { At(DateTime.Parse(primaryDate), 10m) };
        CoreCandleData?[] comparison = { At(DateTime.Parse(comparisonDate), 4m) };

        Assert.Equal(new decimal?[] { 6m }, CrossTickerCommonDateCalculator.Calculate(Create(IndicatorType.PairSpread), primary, comparison, frame, DefaultGap).MainValues);
        Assert.Equal(new decimal?[] { null }, CrossTickerCommonDateCalculator.Calculate(Create(IndicatorType.PairSpread), primary, comparison, TimeFrame.D1, DefaultGap).MainValues);
    }

    [Fact]
    public void IntradayBarsMatchByTimestamp_AndADailySeriesMatchesByDate()
    {
        CoreCandleData[] primary = { At(Day1.AddHours(9), 10m), At(Day1.AddHours(10), 11m) };
        CoreCandleData?[] intraday = { At(Day1.AddHours(10), 4m) };
        CoreCandleData?[] daily = { At(Day1, 4m) };

        Assert.Equal(new decimal?[] { null, 7m }, Calculate(Create(IndicatorType.PairSpread), primary, intraday).MainValues);
        Assert.Equal(new decimal?[] { 6m, 7m }, Calculate(Create(IndicatorType.PairSpread), primary, daily).MainValues);
    }

    [Fact]
    public void BadArgumentsAreRejected()
    {
        ICoreIndicator sma = IndicatorFactory.Default.Create(IndicatorType.SMA)!;

        Assert.Throws<ArgumentException>(() => Calculate(sma, Series(1m), null));
        Assert.Throws<ArgumentOutOfRangeException>(() => CrossTickerCommonDateCalculator.Calculate(Create(IndicatorType.PairSpread), Series(1m), null, TimeFrame.D1, 0));
    }

    [Fact]
    public void CountUnmatchedCountsFromTheStartIndex()
    {
        CoreCandleData[] primary = Series(1m, 2m, 3m, 4m, 5m);
        CoreCandleData?[] comparison = Without(Series(1m, 2m, 3m, 4m, 5m), 1, 3);

        Assert.Equal(2, CrossTickerCommonDateCalculator.CountUnmatched(primary, comparison, TimeFrame.D1, 0));
        Assert.Equal(1, CrossTickerCommonDateCalculator.CountUnmatched(primary, comparison, TimeFrame.D1, 2));
        Assert.Equal(5, CrossTickerCommonDateCalculator.CountUnmatched(primary, null, TimeFrame.D1, 0));
        Assert.Equal(0, CrossTickerCommonDateCalculator.CountUnmatched(primary, comparison, TimeFrame.D1, 5));
    }

    // ---- settings ------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1, 1)]
    [InlineData(10000, 10000)]
    [InlineData(0, 30)]
    [InlineData(-5, 30)]
    [InlineData(10001, 30)]
    [InlineData(int.MinValue, 30)]
    [InlineData(-1, 30)]
    [InlineData(30, 30)]
    [InlineData(int.MaxValue, 30)]
    public void AnOutOfRangeGapLimitFallsBackToTheStandardValue(int configured, int expected)
        => Assert.Equal(expected, CrossTickerAlignmentSettings.Resolve(configured));

    [Fact]
    public void AnOutOfRangeGapLimitIsLoggedOnce()
    {
        IOptions<CrossTickerAlignmentSettings> options = Options.Create(new CrossTickerAlignmentSettings { MaxGapBars = 0 });
        var logger = new CountingLogger();

        Assert.Equal(DefaultGap, CrossTickerAlignmentSettings.Resolve(options));
        Assert.Equal(DefaultGap, CrossTickerAlignmentSettings.Resolve(options, logger));
        var secondConsumerLogger = new CountingLogger();
        Assert.Equal(DefaultGap, CrossTickerAlignmentSettings.Resolve(options, secondConsumerLogger));

        Assert.Equal(1, logger.Warnings);
        Assert.Equal(0, secondConsumerLogger.Warnings);
        Assert.Equal(DefaultGap, CrossTickerAlignmentSettings.Resolve((IOptions<CrossTickerAlignmentSettings>?)null));
    }

    private sealed class CountingLogger : ILogger
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------------------

    private static ICoreIndicator Create(IndicatorType type, Action<CoreIndicatorParameterBase>? change = null)
    {
        ICoreIndicator indicator = IndicatorFactory.Default.Create(type)!;
        CoreIndicatorParameterBase parameters = indicator.GetDefaultSettings().ParameterObject!;
        ((ICrossTickerParameter)parameters).ComparisonSymbol = ComparisonSymbol;
        change?.Invoke(parameters);
        indicator.Configure(parameters);
        return indicator;
    }

    private static IIndicatorResult Calculate(ICoreIndicator indicator, IReadOnlyList<CoreCandleData> primary, IReadOnlyList<CoreCandleData?>? comparison)
        => CrossTickerCommonDateCalculator.Calculate(indicator, primary, comparison, TimeFrame.D1, DefaultGap);

    private static CoreCandleData At(DateTime timestamp, decimal close) => new(timestamp, close, close, close, close, 1000);

    private static CoreCandleData Bar(int day, decimal close) => At(Day1.AddDays(day), close);

    private static CoreCandleData[] Series(params decimal[] closes) => closes.Select((close, i) => Bar(i, close)).ToArray();

    private static CoreCandleData?[] Without(CoreCandleData[] bars, params int[] indices)
        => bars.Where((_, i) => !indices.Contains(i)).Select(b => (CoreCandleData?)b).ToArray();

    private static ImmutableArray<CandleData> Walk(int seed)
        => SyntheticBars.SeededRandomWalk(seed, VerificationParameters.IndicatorBarCount, VerificationParameters.FuzzStartPrice);

    private static CoreCandleData[] ToCore(ImmutableArray<CandleData> bars)
        => bars.Select((b, i) => new CoreCandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume + i)).ToArray();

    private static (CoreCandleData[] Primary, CoreCandleData?[] Comparison) RandomWalks()
        => (ToCore(Walk(VerificationParameters.PrimarySeed)), ToCore(Walk(VerificationParameters.SecondarySeed)).Select(c => (CoreCandleData?)c).ToArray());

    private static void AssertSameSeries(IIndicatorResult expected, IIndicatorResult actual)
    {
        Assert.True(expected.IsSuccessful, expected.ErrorMessage);
        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        Assert.Equal(expected.SeriesNamesList, actual.SeriesNamesList);
        foreach (string name in expected.SeriesNamesList)
        {
            Assert.Equal(expected.GetSeries(name), actual.GetSeries(name));
        }
    }
}
