using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Models.Settings;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// Indicator Timeframe, Sprint 7 / M4: the values of an indicator with its own Weekly / Monthly frame against an oracle built WITHOUT the production aggregation and alignment:
/// the higher-frame bars are grouped here (ISO week / calendar month), the first group is dropped, the SAME indicator is run on them as an ordinary chart of that frame, and the value
/// at a daily bar is read by hand from the previous closed group. Also: inputs are never changed, every registered type is classified consistently with the policy, and the
/// order of <see cref="TimeFrame"/> that the plan's comparisons rely on is pinned. Real pipeline, indicators and candles only; no mocks.
/// </summary>
public sealed class IndicatorTimeframeDifferentialTests
{
    private readonly ITestOutputHelper _output;
    public IndicatorTimeframeDifferentialTests(ITestOutputHelper output) => _output = output;

    private const int DailyCount = 398; // 79 complete ISO weeks and a running week of three days, about 18 calendar months
    private static readonly DateTime FirstMonday = new(2023, 1, 2);
    private static readonly AnalysisPipelineService Service = new(pythonService: null, indicatorFactory: IndicatorFactory.Default);

    private static List<CoreCandleData> DailyCandles(int count = DailyCount)
    {
        var list = new List<CoreCandleData>(count);
        var date = FirstMonday;
        for (int i = 0; i < count; i++)
        {
            while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                date = date.AddDays(1);
            }

            // Distinct, non-monotonic prices with a daily range and a varying volume, so that no indicator is degenerate.
            decimal close = 100m + (i * 7 % 23) + (i * 0.1m) + ((i % 5) * 0.37m);
            list.Add(new CoreCandleData(date, close - 0.5m, close + 1m + (i % 3), close - 1m - (i % 4), close, 1000 + (i * 13 % 97)));
            date = date.AddDays(1);
        }

        return list;
    }

    private static CoreIndicatorSettings FromDefault(string id, IndicatorType type, IndicatorTimeframe timeframe = IndicatorTimeframe.SameAsChart)
    {
        var setting = IndicatorFactory.CreateStatic(type)!.GetDefaultSettings();
        setting.Id = id;
        setting.TypeEnum = type;
        setting.IsEnabled = true;
        setting.Timeframe = timeframe;
        return setting;
    }

    private static CoreIndicatorSettings WithPeriod(string id, IndicatorType type, int period, IndicatorTimeframe timeframe = IndicatorTimeframe.SameAsChart)
    {
        var setting = new CoreIndicatorSettings { Id = id, TypeEnum = type, IsEnabled = true };
        setting.ParameterObject = type == IndicatorType.SMA ? new CoreSmaParameter { Period = period } : new CoreEmaParameter { Period = period };
        setting.Timeframe = timeframe;
        return setting;
    }

    private static Task<Dictionary<string, IIndicatorResult>> RunAsync(IReadOnlyList<CoreCandleData> candles, TimeFrame chartFrame, CoreIndicatorSettings settings)
        => Service.CalculateIndicatorsAsync(candles, new[] { settings }, null, chartFrame, CancellationToken.None);

    // ---- the oracle (independent of TimeFrameAggregator and TimeframeAlignment) -------------------------------------------------------

    /// <summary>The group index of every daily bar (0 = the first period of the data) and the aggregated bars of every group.</summary>
    private static (int[] GroupOfBar, List<CoreCandleData> Groups) Group(IReadOnlyList<CoreCandleData> daily, bool weekly)
    {
        static (int, int) KeyOf(DateTime d, bool weekly) => weekly ? (ISOWeek.GetYear(d), ISOWeek.GetWeekOfYear(d)) : (d.Year, d.Month);

        var groupOfBar = new int[daily.Count];
        var groups = new List<CoreCandleData>();
        (int, int)? current = null;
        for (int i = 0; i < daily.Count; i++)
        {
            var key = KeyOf(daily[i].Timestamp, weekly);
            var c = daily[i];
            if (current != key)
            {
                groups.Add(c);
                current = key;
            }
            else
            {
                var g = groups[^1];
                groups[^1] = g with { High = Math.Max(g.High, c.High), Low = Math.Min(g.Low, c.Low), Close = c.Close, Volume = g.Volume + c.Volume };
            }

            groupOfBar[i] = groups.Count - 1;
        }

        return (groupOfBar, groups);
    }

    /// <summary>The expected series on the daily bars: at a bar of group g the value of the higher-frame series at the bar of group g-1, whose index is g-2 once group 0 is dropped.</summary>
    private static async Task<Dictionary<string, decimal?[]>> OracleAsync(IReadOnlyList<CoreCandleData> daily, bool weekly, Func<CoreIndicatorSettings> make)
    {
        var (groupOfBar, groups) = Group(daily, weekly);
        var closed = groups.Skip(1).ToList(); // the leading period may be incomplete: it is never used
        var reference = (await RunAsync(closed, weekly ? TimeFrame.W1 : TimeFrame.MN1, make()))["x"];
        Assert.True(reference.IsSuccessful, reference.ErrorMessage);

        var expected = new Dictionary<string, decimal?[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in reference.SeriesNamesList)
        {
            var series = reference.GetSeries(name);
            var values = new decimal?[daily.Count];
            for (int i = 0; i < daily.Count; i++)
            {
                int k = groupOfBar[i] - 2;
                values[i] = k >= 0 && k < closed.Count && k < series.Count ? series[k] : null;
            }

            expected[name] = values;
        }

        return expected;
    }

    private static void AssertEqualsOracle(IIndicatorResult actual, Dictionary<string, decimal?[]> expected)
    {
        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        Assert.Equal(expected.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray(), actual.SeriesNamesList.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray());
        foreach (var (name, values) in expected)
        {
            var series = actual.GetSeries(name);
            Assert.Equal(values.Length, series.Count);
            for (int i = 0; i < values.Length; i++)
            {
                Assert.True(values[i] == series[i], $"{name}[{i}]: expected {values[i]} but was {series[i]}");
            }

            Assert.Contains(values, v => v.HasValue); // not vacuous: the oracle carries values
        }
    }

    // ---- values ---------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(IndicatorType.EMA)]
    [InlineData(IndicatorType.RSI)]
    [InlineData(IndicatorType.MACD)]
    [InlineData(IndicatorType.BB)]
    [InlineData(IndicatorType.Ichimoku)]
    [InlineData(IndicatorType.SMA)]
    public async Task WeeklyIndicator_EqualsTheHandBuiltOracle_ForEveryNamedSeries(IndicatorType type)
    {
        var daily = DailyCandles();
        var expected = await OracleAsync(daily, weekly: true, () => FromDefault("x", type));

        var result = (await RunAsync(daily, TimeFrame.D1, FromDefault("x", type, IndicatorTimeframe.Weekly)))["x"];

        AssertEqualsOracle(result, expected);
    }

    [Theory]
    [InlineData(IndicatorType.SMA, 3)]
    [InlineData(IndicatorType.EMA, 3)]
    public async Task MonthlyIndicator_EqualsTheHandBuiltOracle_OnCalendarMonths(IndicatorType type, int period)
    {
        var daily = DailyCandles();
        var expected = await OracleAsync(daily, weekly: false, () => WithPeriod("x", type, period));

        var result = (await RunAsync(daily, TimeFrame.D1, WithPeriod("x", type, period, IndicatorTimeframe.Monthly)))["x"];

        AssertEqualsOracle(result, expected);
    }

    [Fact]
    public async Task MonthlySma3_AtAnExactBar_IsTheMeanOfTheThreePreviousClosedCalendarMonthCloses()
    {
        var daily = DailyCandles();
        var (groupOfBar, groups) = Group(daily, weekly: false);
        var result = (await RunAsync(daily, TimeFrame.D1, WithPeriod("x", IndicatorType.SMA, 3, IndicatorTimeframe.Monthly)))["x"].MainValues;

        // The bar index of the first day of the 7th month (group 6): the previous closed months are groups 3, 4, 5 (group 0 is dropped, so groups 1.. are the usable ones).
        int bar = Array.IndexOf(groupOfBar, 6);
        decimal expected = (groups[3].Close + groups[4].Close + groups[5].Close) / 3m;

        Assert.Equal(expected, result[bar]);
        Assert.Null(result[Array.IndexOf(groupOfBar, 3)]); // three closed usable months do not exist yet
        Assert.Equal(DateTime.Parse("2023-07-03", CultureInfo.InvariantCulture), daily[bar].Timestamp); // the pinned calendar: group 6 starts on the first trading day of July 2023
    }

    // ---- inputs, classification, order ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task EveryRegisteredType_WithAWeeklyTimeframe_NeverChangesItsInput_AndNeverThrows()
    {
        var daily = DailyCandles();
        var snapshot = daily.ToArray();
        int calculated = 0;
        int total = 0;
        var offenders = new List<string>();

        foreach (var type in IndicatorFactory.Default.GetRegisteredTypes().Distinct().OrderBy(t => t.ToString(), StringComparer.Ordinal))
        {
            var indicator = IndicatorFactory.CreateStatic(type);
            if (indicator is null)
            {
                continue;
            }

            total++;
            var setting = FromDefault("x", type, IndicatorTimeframe.Weekly);
            try
            {
                var result = (await RunAsync(daily, TimeFrame.D1, setting))["x"];
                if (result.IsSuccessful)
                {
                    calculated++;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                offenders.Add($"{type}: {ex.GetType().Name}: {ex.Message}");
            }

            if (!daily.SequenceEqual(snapshot))
            {
                offenders.Add($"{type}: the input candles were changed");
                daily = snapshot.ToList();
            }
        }

        Assert.Empty(offenders);
        // Most types must calculate on this data, or "no exception, input unchanged" would be checked on failures only (the share, not a count, so a new type needs no edit here).
        Assert.True(calculated * 2 >= total, $"only {calculated} of {total} types calculated: the check would be mostly vacuous");
    }

    [Fact]
    public void EveryRegisteredType_IsClassifiedConsistentlyWithThePolicy()
    {
        var none = new HashSet<string>();
        int supported = 0, notApplicable = 0, selfHandled = 0, total = 0;

        foreach (var type in IndicatorFactory.Default.GetRegisteredTypes().Distinct())
        {
            total++;
            var setting = FromDefault("x", type, IndicatorTimeframe.Weekly);
            var plan = IndicatorTimeframePlan.Classify(setting, TimeFrame.D1, none);

            switch (IndicatorTimeframePolicy.Resolve(type, setting.ParameterObject))
            {
                case IndicatorTimeframeSupport.Supported:
                    supported++;
                    Assert.True(plan.Mode == IndicatorTimeframeMode.Aligned && plan.EffectiveFrame == TimeFrame.W1, $"{type}: {plan.Mode}");
                    break;
                case IndicatorTimeframeSupport.NotApplicable:
                    notApplicable++;
                    Assert.True(plan.Mode == IndicatorTimeframeMode.NotApplicable, $"{type}: {plan.Mode}");
                    break;
                case IndicatorTimeframeSupport.SelfHandled:
                    selfHandled++;
                    Assert.True(plan.Mode == IndicatorTimeframeMode.None, $"{type}: {plan.Mode}"); // a Pivot on a daily chart with its default source period
                    break;
            }

            // Same as Chart is never planned as anything but the chart's own calculation (a Pivot may still refuse its own finer source period, which is not a Timeframe setting).
            var same = FromDefault("x", type);
            Assert.False(IndicatorTimeframePlan.NeedsPlan(same) && IndicatorTimeframePlan.Classify(same, TimeFrame.D1, none).Mode == IndicatorTimeframeMode.Aligned, $"{type}");
        }

        Assert.Equal(total, supported + notApplicable + selfHandled); // every registered type fell into exactly one class
        Assert.True(supported > 0 && notApplicable > 0, $"supported {supported}, not applicable {notApplicable}: both classes must be exercised");
        Assert.Equal(2, selfHandled); // the two Pivot Points
    }

    [Fact]
    public void TimeFrame_OrderAndValuesAreFixed_BecauseThePlanComparesFramesWithLessThan()
    {
        TimeFrame[] ascending = { TimeFrame.M1, TimeFrame.M5, TimeFrame.M15, TimeFrame.M30, TimeFrame.H1, TimeFrame.H4, TimeFrame.D1, TimeFrame.W1, TimeFrame.MN1 };

        Assert.Equal(ascending, ascending.OrderBy(f => (int)f).ToArray());
        Assert.Equal(Enumerable.Range(0, 9), ascending.Select(f => (int)f));
        Assert.True(TimeFrame.D1 < TimeFrame.W1 && TimeFrame.W1 < TimeFrame.MN1);
        Assert.Equal(ascending, Enum.GetValues<TimeFrame>());
    }

    // ---- cross-ticker oracle ---------------------------------------------------------------------------------------

    private static List<CoreCandleData> SecondaryDailyCandles(int count = DailyCount)
    {
        var list = new List<CoreCandleData>(count);
        var date = FirstMonday;
        for (int i = 0; i < count; i++)
        {
            while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                date = date.AddDays(1);
            }

            decimal close = 80m + (i * 11 % 19) + (i * 0.17m) + ((i % 4) * 0.29m);
            list.Add(new CoreCandleData(date, close - 0.4m, close + 1.1m + (i % 2), close - 0.9m - (i % 3), close, 1500 + (i * 17 % 89)));
            date = date.AddDays(1);
        }

        return list;
    }

    private static (int[] GroupOfBar, List<CoreCandleData> PeriodStartGroups) GroupWithPeriodStart(IReadOnlyList<CoreCandleData> daily, bool weekly)
    {
        static (int, int) KeyOf(DateTime d, bool weekly) => weekly ? (ISOWeek.GetYear(d), ISOWeek.GetWeekOfYear(d)) : (d.Year, d.Month);
        static DateTime PeriodStartOf(DateTime d, bool weekly)
        {
            if (weekly)
            {
                int diff = ((int)d.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
                return d.Date.AddDays(-diff);
            }

            return new DateTime(d.Year, d.Month, 1, 0, 0, 0, d.Kind);
        }

        var groupOfBar = new int[daily.Count];
        var groups = new List<CoreCandleData>();
        (int, int)? current = null;
        for (int i = 0; i < daily.Count; i++)
        {
            var c = daily[i];
            var key = KeyOf(c.Timestamp, weekly);
            if (current != key)
            {
                groups.Add(c with { Timestamp = PeriodStartOf(c.Timestamp, weekly) });
                current = key;
            }
            else
            {
                var g = groups[^1];
                groups[^1] = g with { High = Math.Max(g.High, c.High), Low = Math.Min(g.Low, c.Low), Close = c.Close, Volume = g.Volume + c.Volume };
            }

            groupOfBar[i] = groups.Count - 1;
        }

        return (groupOfBar, groups);
    }

    private static CoreIndicatorSettings CrossTickerSetting(IndicatorType type, int period, string comparisonSymbol, IndicatorTimeframe timeframe)
    {
        CoreIndicatorParameterBase parameter = type switch
        {
            IndicatorType.Correlation => new CoreCorrelationParameter { Period = period, ComparisonSymbol = comparisonSymbol },
            IndicatorType.RollingBeta => new CoreRollingBetaParameter { Period = period, ComparisonSymbol = comparisonSymbol },
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };

        var setting = new CoreIndicatorSettings
        {
            Id = "x",
            TypeEnum = type,
            IsEnabled = true,
            ParameterObject = parameter
        };
        setting.Timeframe = timeframe;
        return setting;
    }

    // Do not call the pipeline, TimeFrameAggregator, TimeframeAlignment or the common-date join here.
    // Only the indicator's own mathematics is shared: give it same-calendar paired periods per independent segment.
    private static Dictionary<string, decimal?[]> CrossTickerOracle(
        IReadOnlyList<CoreCandleData> primary, IReadOnlyList<CoreCandleData> secondary, bool weekly, CoreIndicatorSettings setting)
    {
        var (dailyPeriod, a) = GroupWithPeriodStart(primary, weekly);
        var (_, b) = GroupWithPeriodStart(secondary.Where(x => x.Timestamp.Date <= primary[^1].Timestamp.Date).ToArray(), weekly);
        var comparison = b.Skip(1).ToDictionary(c => c.Timestamp);
        var onPeriods = new Dictionary<string, decimal?[]>(StringComparer.Ordinal);
        // Both leading groups are unconditionally excluded, even if one starts on a complete Monday/month.
        var shared = Enumerable.Range(1, a.Count - 1).Where(i => comparison.ContainsKey(a[i].Timestamp)).ToArray();
        int segment = 0;
        var segments = shared.Select((index, j) => (Index: index, Segment:
            j > 0 && index - shared[j - 1] - 1 > CrossTickerAlignmentSettings.DefaultMaxGapBars ? ++segment : segment));
        foreach (var block in segments.GroupBy(x => x.Segment))
        {
            var indices = block.Select(x => x.Index).ToArray();
            var bars = indices.Select(i => a[i]).ToArray();
            var indicator = IndicatorFactory.CreateStatic(setting.TypeEnum!.Value)!;
            indicator.Configure(setting.ParameterObject!);
            ((ICrossTickerIndicator)indicator).SetSecondaryCandles(bars.Select(x => (CoreCandleData?)comparison[x.Timestamp]).ToArray());
            var raw = indicator.Calculate(bars);
            Assert.True(raw.IsSuccessful, $"{setting.TypeEnum}: {raw.ErrorMessage}");
            Assert.NotEmpty(raw.SeriesNamesList);
            if (onPeriods.Count > 0)
                Assert.Equal(onPeriods.Keys.Order(StringComparer.Ordinal), raw.SeriesNamesList.Order(StringComparer.Ordinal));
            foreach (string name in raw.SeriesNamesList)
            {
                if (!onPeriods.TryGetValue(name, out var values)) onPeriods.Add(name, values = new decimal?[a.Count]);
                var source = raw.GetSeries(name);
                Assert.Equal(indices.Length, source.Count);
                for (int k = 0; k < indices.Length; k++) values[indices[k]] = source[k];
            }
        }
        Assert.NotEmpty(onPeriods);
        return onPeriods.ToDictionary(p => p.Key, p => dailyPeriod.Select(g => g == 0 ? null : p.Value[g - 1]).ToArray(), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(IndicatorType.Correlation, IndicatorTimeframe.Weekly, true)]
    [InlineData(IndicatorType.Correlation, IndicatorTimeframe.Monthly, false)]
    [InlineData(IndicatorType.RollingBeta, IndicatorTimeframe.Weekly, true)]
    [InlineData(IndicatorType.RollingBeta, IndicatorTimeframe.Monthly, false)]
    public async Task CrossTickerHigherFrame_EqualsTheHandBuiltOracle_ForEveryNamedSeries(
        IndicatorType type,
        IndicatorTimeframe timeframe,
        bool weekly)
    {
        var dailyPrimary = DailyCandles();
        var dailySecondary = SecondaryDailyCandles();
        var expected = CrossTickerOracle(
            dailyPrimary,
            dailySecondary,
            weekly,
            CrossTickerSetting(type, period: 5, "BENCH", IndicatorTimeframe.SameAsChart));

        var rawMap = new Dictionary<string, IReadOnlyList<CoreCandleData>>(StringComparer.OrdinalIgnoreCase)
        {
            ["BENCH"] = dailySecondary
        };

        var result = (await Service.CalculateIndicatorsAsync(
            dailyPrimary,
            new[] { CrossTickerSetting(type, period: 5, "BENCH", timeframe) },
            secondaryCandlesBySymbol: null,
            rawSecondaryCandlesBySymbol: rawMap,
            TimeFrame.D1,
            endDate: null,
            CancellationToken.None))["x"];

        AssertEqualsOracle(result, expected);
    }

    private const string Benchmark = "BENCH";
    private const int ShortGapStart = 137; // includes two 60-bar windows for CointegrationSpread's rolling-spread ADF / half-life
    private static int LongGapStart => ShortGapStart + CrossTickerAlignmentSettings.DefaultMaxGapBars + 8;

    public static IEnumerable<object[]> RegisteredCrossTickerFrames()
    {
        foreach (var type in IndicatorFactory.Default.GetRegisteredTypes().Distinct().OrderBy(t => t.ToString(), StringComparer.Ordinal))
        {
            if (IndicatorFactory.CreateStatic(type) is not ICrossTickerIndicator cross) continue;
            var parameters = ((ICoreIndicator)cross).GetDefaultSettings().ParameterObject;
            if (!IndicatorTimeframePolicy.SupportsIndicatorTimeframe(type, parameters)) continue;
            yield return new object[] { type, IndicatorTimeframe.Weekly };
            yield return new object[] { type, IndicatorTimeframe.Monthly };
        }
    }

    private static CoreIndicatorSettings NamedSetting(IndicatorType type, IndicatorTimeframe frame)
    {
        var setting = FromDefault("x", type, frame);
        Assert.True(setting.ParameterObject is ICrossTickerParameter, $"{type}: no comparison-symbol parameter for the own-frame fixture");
        ((ICrossTickerParameter)setting.ParameterObject!).ComparisonSymbol = Benchmark;
        return setting;
    }

    private static (CoreCandleData[] A, CoreCandleData[] B, int PrefixLength) CrossFixture(bool weekly)
    {
        int gap = CrossTickerAlignmentSettings.DefaultMaxGapBars;
        int periods = LongGapStart + gap + 16;
        DateTime cutoff = weekly ? FirstMonday.AddDays(7 * periods + 2) : new DateTime(FirstMonday.Year, FirstMonday.Month, 15).AddMonths(periods);
        while (cutoff.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) cutoff = cutoff.AddDays(1);
        DateTime end = cutoff.AddDays(37);
        int maxDays = (end - FirstMonday).Days + 1;
        // A slowly changing, bounded residual creates positive mean-reverting AR(1) coefficients on both
        // calendar samplings. With only high-frequency noise the valid HalfLife domain (-1 < ADF rho < 0)
        // need not be reached, particularly at the weekly closes. All indicator parameters remain at defaults.
        static int Triangle(int i, int half) => half - Math.Abs(i % (2 * half) - half);
        var allA = DailyCandles(maxDays).TakeWhile(x => x.Timestamp <= end).Select((c, i) =>
        {
            decimal shift = 1.1m * Triangle(i, 42) + 0.46m * Triangle(i, 157);
            return c with { Open = c.Open + shift, High = c.High + shift, Low = c.Low + shift, Close = c.Close + shift };
        }).ToArray();
        var (groups, _) = GroupWithPeriodStart(allA, weekly);
        // A starts mid-period. B starts in the *following* period, skips individual trading days,
        // exactly MaxGapBars entire groups (bridge), then MaxGapBars + 1 (restart).
        var a = allA.Skip(2).ToArray();
        var b = SecondaryDailyCandles(allA.Length).Where((_, i) =>
            groups[i] >= 1 && i % 37 != 9 &&
            (groups[i] < ShortGapStart || groups[i] >= ShortGapStart + gap) &&
            (groups[i] < LongGapStart || groups[i] > LongGapStart + gap)).ToArray();
        return (a, b, a.Count(x => x.Timestamp <= cutoff));
    }

    private static async Task<IIndicatorResult> RawCalculation(IReadOnlyList<CoreCandleData> primary,
        CoreIndicatorSettings setting, IReadOnlyDictionary<string, IReadOnlyList<CoreCandleData>>? raw)
        => (await Service.CalculateIndicatorsAsync(primary, new[] { setting }, secondaryCandlesBySymbol: null,
            rawSecondaryCandlesBySymbol: raw, TimeFrame.D1, DateOnly.FromDateTime(primary[^1].Timestamp), CancellationToken.None))["x"];

    [Theory]
    [MemberData(nameof(RegisteredCrossTickerFrames))]
    public async Task RegisteredCrossTicker_OwnFrame_AllDailySlotsAndMasksMatchIndependentOracle(IndicatorType type, IndicatorTimeframe frame)
    {
        bool weekly = frame == IndicatorTimeframe.Weekly;
        var (fullA, fullB, length) = CrossFixture(weekly);
        var a = fullA[..length];
        var cutoff = a[^1].Timestamp;
        var b = fullB.Where(x => x.Timestamp <= cutoff).ToArray();
        var oracle = CrossTickerOracle(a, b, weekly, NamedSetting(type, IndicatorTimeframe.SameAsChart));
        // Intentionally case-sensitive maps: the requested uppercase symbol must still resolve.
        static Dictionary<string, IReadOnlyList<CoreCandleData>> Map(CoreCandleData[] bars) => new(StringComparer.Ordinal) { ["bench"] = bars };
        var result = await RawCalculation(a, NamedSetting(type, frame), Map(b));
        var withFutureB = await RawCalculation(a, NamedSetting(type, frame), Map(fullB));
        var withBothTails = await RawCalculation(fullA, NamedSetting(type, frame), Map(fullB));
        var names = oracle.Keys.Order(StringComparer.Ordinal).ToArray();
        foreach (var (variant, count) in new[] { (result, a.Length), (withFutureB, a.Length), (withBothTails, fullA.Length) })
        {
            Assert.True(variant.IsSuccessful, $"{type}/{frame}: {variant.ErrorMessage}");
            Assert.Equal(names, variant.SeriesNamesList.Order(StringComparer.Ordinal).ToArray());
            foreach (string name in names)
            {
                var actual = variant.GetSeries(name);
                Assert.Equal(count, actual.Count);
                var expected = oracle[name];
                int first = Array.FindIndex(expected, v => v.HasValue);
                Assert.True(first >= 0, $"{type}/{frame}/{name}: no defined value in the compared prefix; verify the indicator contract and fixture");
                for (int i = 0; i < length; i++)
                    if (expected[i] != actual[i])
                        Assert.Fail($"{type}/{frame}/{name} at {a[i].Timestamp:yyyy-MM-dd} (slot {i}, input {count}): expected {expected[i]}, actual {actual[i]}");
            }
        }
        bool dump = Environment.GetEnvironmentVariable("SA_TEST_DUMP_SERIES") == "1";
        if (dump && type == IndicatorType.PairRatio)
            foreach (var (market, daily) in new[] { ("A", a), ("B", b) })
            {
                foreach (var (level, candles) in new[] { ("D1", daily), ("Own", GroupWithPeriodStart(daily, weekly).PeriodStartGroups.ToArray()) })
                    _output.WriteLine($"{market}/{level}=" + string.Join(";", candles.Select(c =>
                        FormattableString.Invariant($"{c.Timestamp:yyyy-MM-dd},{c.Open},{c.High},{c.Low},{c.Close},{c.Volume}"))));
            }
        foreach (string name in names)
        {
            var expected = oracle[name];
            var actual = result.GetSeries(name);
            int first = Array.FindIndex(expected, v => v.HasValue);
            _output.WriteLine(FormattableString.Invariant($"{name}: slots={length} nulls={expected.Count(v => !v.HasValue)} first={first} expected={expected[first]} actual={actual[first]} exact; prefix matches with future secondary and both future tails."));
            if (dump)
            {
                static string Changes(IReadOnlyList<decimal?> values) => string.Join(";", Enumerable.Range(0, values.Count)
                    .Where(i => i == 0 || values[i] != values[i - 1])
                    .Select(i => $"{i}:{values[i]?.ToString(CultureInfo.InvariantCulture) ?? "null"}"));
                _output.WriteLine($"{name}/expected=" + Changes(expected));
                _output.WriteLine($"{name}/actual=" + Changes(actual));
            }
        }
        // A map of already-aligned candles does not give the synchronous entry raw D1 candles.
        var aligned = new Dictionary<string, IReadOnlyList<CoreCandleData?>> { [Benchmark] = a.Cast<CoreCandleData?>().ToArray() };
        var sync = Service.CalculateIndicators(a, new[] { NamedSetting(type, frame) }, aligned)["x"];
        Assert.False(sync.IsSuccessful);
        Assert.Equal(IndicatorTimeframeMessages.MissingRawSecondaryCandles, sync.ErrorMessage);
    }

    [Theory]
    [InlineData(IndicatorTimeframe.Weekly)]
    [InlineData(IndicatorTimeframe.Monthly)]
    public async Task OwnFrame_DropsPrimaryLeadingPeriod_EvenWhenSecondaryAlreadyHasMatchingBars(IndicatorTimeframe frame)
    {
        // 2026-06-01 is both a Monday and the first of the month. A's first period starts
        // exactly at the boundary; B has already finished its own (excluded) leading period.
        var start = new DateTime(2026, 6, 1);
        DateTime Period(int n) => frame == IndicatorTimeframe.Weekly ? start.AddDays(7 * n) : start.AddMonths(n);
        static CoreCandleData Bar(DateTime d, decimal c) => new(d, c, c + 1m, c - 1m, c, 1000);
        var primary = new List<CoreCandleData>();
        var secondary = new List<CoreCandleData> { Bar(start.AddDays(-3), 2m) }; // Friday 2026-05-29, previous week/month
        for (DateTime d = start; d <= Period(2).AddDays(3); d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            primary.Add(Bar(d, d < Period(1) ? 12m : d < Period(2) ? 21m : 39m));
            secondary.Add(Bar(d, 3m));
        }

        var actual = await RawCalculation(primary, NamedSetting(IndicatorType.PairRatio, frame),
            new Dictionary<string, IReadOnlyList<CoreCandleData>> { [Benchmark] = secondary });
        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        Assert.Equal(primary.Count, actual.MainValues.Count);
        // Without A's independent unconditional drop, group 1 would wrongly expose 12/3=4.
        // Group 2 legitimately sees group 1's 21/3=7, not group 2's running 39/3=13.
        var expected = primary.Select(c => c.Timestamp < Period(2) ? (decimal?)null : 7m).ToArray();
        Assert.Equal(expected, actual.MainValues);
        int next = primary.FindIndex(c => c.Timestamp >= Period(1));
        int following = primary.FindIndex(c => c.Timestamp >= Period(2));
        _output.WriteLine(FormattableString.Invariant($"{frame}: B starts 2026-05-29; A starts 2026-06-01. {primary[next].Timestamp:yyyy-MM-dd} expected=null actual={actual.MainValues[next]?.ToString(CultureInfo.InvariantCulture) ?? "null"}; {primary[following].Timestamp:yyyy-MM-dd} expected=7 actual={actual.MainValues[following]}. All {primary.Count} slots equal."));
    }

    [Theory]
    [InlineData(IndicatorTimeframe.Weekly)]
    [InlineData(IndicatorTimeframe.Monthly)]
    public async Task OwnFrame_RawMapBoundary_AndEqualFrameNeverShifts(IndicatorTimeframe frame)
    {
        var a = DailyCandles();
        CoreIndicatorSettings Make(IndicatorTimeframe f) => NamedSetting(IndicatorType.PairRatio, f);
        foreach (var raw in new Dictionary<string, IReadOnlyList<CoreCandleData>>?[] { null, new() { ["OTHER"] = a }, new() { [Benchmark] = null! } })
        {
            var missing = await RawCalculation(a, Make(frame), raw);
            Assert.False(missing.IsSuccessful);
            Assert.Equal(IndicatorTimeframeMessages.MissingRawSecondaryCandles, missing.ErrorMessage);
        }
        var empty = await RawCalculation(a, Make(frame), new Dictionary<string, IReadOnlyList<CoreCandleData>> { [Benchmark] = Array.Empty<CoreCandleData>() });
        Assert.True(empty.IsSuccessful, empty.ErrorMessage);
        Assert.Equal(a.Count, empty.MainValues.Count);
        Assert.All(empty.MainValues, v => Assert.Null(v));

        bool weekly = frame == IndicatorTimeframe.Weekly;
        var (_, ownA) = GroupWithPeriodStart(a, weekly);
        var (_, ownB) = GroupWithPeriodStart(SecondaryDailyCandles(), weekly);
        var aligned = new Dictionary<string, IReadOnlyList<CoreCandleData?>> { [Benchmark] = ownB.Cast<CoreCandleData?>().ToArray() };
        // One ratio per chart bar, including bar zero; neither an equal frame nor an omitted one shifts.
        var omitted = IndicatorFactory.CreateStatic(IndicatorType.PairRatio)!.GetDefaultSettings();
        omitted.TypeEnum = IndicatorType.PairRatio;
        omitted.Id = "x";
        omitted.IsEnabled = true;
        ((ICrossTickerParameter)omitted.ParameterObject!).ComparisonSymbol = Benchmark;
        foreach (var setting in new[] { omitted, Make(frame) })
        {
            var result = (await Service.CalculateIndicatorsAsync(ownA, new[] { setting }, aligned, rawSecondaryCandlesBySymbol: null,
                weekly ? TimeFrame.W1 : TimeFrame.MN1, endDate: null, CancellationToken.None))["x"];
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            Assert.Equal(ownA.Select((bar, i) => (decimal?)(bar.Close / ownB[i].Close)), result.MainValues);
        }
    }

}
