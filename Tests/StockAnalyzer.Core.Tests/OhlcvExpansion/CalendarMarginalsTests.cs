using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Rendering;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Serialization;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Tests.Common;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.OhlcvExpansion;

public sealed class CalendarMarginalsTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.CalendarMarginals;
    private static readonly string[] Keys =
        ["MonthSamples", "MonthMean", "MonthWinRate", "WeekdaySamples", "WeekdayMean", "WeekdayWinRate"];

    private static CoreCandleData Bar(DateTime ts, decimal close, long volume = 1) =>
        new(ts, close, close, close, close, volume);

    private static CoreCandleData DayBar(int i, decimal close, long volume = 1) =>
        Bar(new DateTime(2024, 1, 1).AddDays(i), close, volume);

    private static CandleData Raw(CoreCandleData c) =>
        new(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume);

    private static CoreCalendarMarginalsIndicator Create() =>
        Assert.IsType<CoreCalendarMarginalsIndicator>(IndicatorFactory.CreateStatic(Type));

    private static IReadOnlyList<CoreCandleData> Proven(IReadOnlyList<CoreCandleData> bars, int start = 0) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(start == 0 ? bars : bars.Skip(start).ToArray(), bars, TimeFrame.D1);

    [Fact]
    public void AcceptanceWitnessAndZeroReturnNonWinAcrossGapAndYearBoundary()
    {
        // 2024-01-01 (Mon), 02 (Tue), 03 (Wed), 04 (Thu), 2024-02-06 (Tue), 2025-01-06 (Mon)
        var bars = new[]
        {
            Bar(new DateTime(2024, 1, 1), 100m),
            Bar(new DateTime(2024, 1, 2), 110m),  // +0.1
            Bar(new DateTime(2024, 1, 3), 110m),  // 0 (non-win)
            Bar(new DateTime(2024, 1, 4), 121m),  // +0.1
            Bar(new DateTime(2024, 2, 6), 99m),   // (99/121 - 1) after Jan4, or test exact witness 100/110/110/99 first
        };

        var witness = new[]
        {
            Bar(new DateTime(2024, 1, 1), 100m),
            Bar(new DateTime(2024, 1, 2), 110m),
            Bar(new DateTime(2024, 1, 3), 110m),
            Bar(new DateTime(2024, 2, 6), 99m),
            Bar(new DateTime(2024, 2, 7), 99m),
            Bar(new DateTime(2025, 1, 6), 198m),
        };

        var ind = Create();
        var r = ind.Calculate(Proven(witness));
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "MonthSamples", "MonthMean", "MonthWinRate", "WeekdaySamples", "WeekdayMean", "WeekdayWinRate" },
            r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("MonthSamples"));

        // Jan 1 (Mon): seeds prev=100; publishes 0,null,null,0,null,null
        Assert.Equal(0m, r.GetSeries("MonthSamples")[0]);
        Assert.Null(r.GetSeries("MonthMean")[0]);
        Assert.Null(r.GetSeries("MonthWinRate")[0]);
        Assert.Equal(0m, r.GetSeries("WeekdaySamples")[0]);
        Assert.Null(r.GetSeries("WeekdayMean")[0]);
        Assert.Null(r.GetSeries("WeekdayWinRate")[0]);

        // Jan 3 (Wed): prior Jan has 1 sample (+0.1, winRate 1); Wed has 0. Adds 0 return (non-win) to Jan and Wed.
        Assert.Equal(1m, r.GetSeries("MonthSamples")[2]);
        Assert.Equal(0.1m, r.GetSeries("MonthMean")[2]);
        Assert.Equal(1m, r.GetSeries("MonthWinRate")[2]);
        Assert.Equal(0m, r.GetSeries("WeekdaySamples")[2]);
        Assert.Null(r.GetSeries("WeekdayMean")[2]);
        Assert.Null(r.GetSeries("WeekdayWinRate")[2]);

        // Feb 6 (Tue): Feb count 0; Tue count 1 (+0.1, winRate 1).
        Assert.Equal(0m, r.GetSeries("MonthSamples")[3]);
        Assert.Null(r.GetSeries("MonthMean")[3]);
        Assert.Null(r.GetSeries("MonthWinRate")[3]);
        Assert.Equal(1m, r.GetSeries("WeekdaySamples")[3]);
        Assert.Equal(0.1m, r.GetSeries("WeekdayMean")[3]);
        Assert.Equal(1m, r.GetSeries("WeekdayWinRate")[3]);

        // Feb 7 (Wed): Feb count 1 (-0.1, winRate 0); Wed count 1 (0, winRate 0 -> zero return is non-win!).
        Assert.Equal(1m, r.GetSeries("MonthSamples")[4]);
        Assert.Equal(-0.1m, r.GetSeries("MonthMean")[4]);
        Assert.Equal(0m, r.GetSeries("MonthWinRate")[4]);
        Assert.Equal(1m, r.GetSeries("WeekdaySamples")[4]);
        Assert.Equal(0m, r.GetSeries("WeekdayMean")[4]);
        Assert.Equal(0m, r.GetSeries("WeekdayWinRate")[4]);

        // 2025-01-06 (Mon): year boundary & non-trading gaps do not reset; Jan has 2 samples (+0.1, 0), Mon has 0.
        Assert.Equal(2m, r.GetSeries("MonthSamples")[5]);
        Assert.Equal(0.05m, r.GetSeries("MonthMean")[5]);
        Assert.Equal(0.5m, r.GetSeries("MonthWinRate")[5]);
        Assert.Equal(0m, r.GetSeries("WeekdaySamples")[5]);

        var sliced = ind.Calculate(Proven(witness, 2));
        Assert.True(sliced.IsSuccessful, sliced.ErrorMessage);
        foreach (string key in r.SeriesNamesList)
            Assert.Equal(r.GetSeries(key).Skip(2), sliced.GetSeries(key));
    }

    [Fact]
    public void IndependentMarginalGroupingAndPrefixParityMatchDirectObservationSums()
    {
        var bars = Enumerable.Range(0, 103).Select(i => DayBar(i, 75 + (7 * i * i + 3 * i) % 23)).ToArray();
        var ind = Create();
        var full = ind.Calculate(Proven(bars));
        Assert.True(full.IsSuccessful, full.ErrorMessage);

        for (int t = 0; t < bars.Length; t++)
        {
            var date = bars[t].Timestamp;
            var monthObs = Enumerable.Range(1, Math.Max(0, t - 1))
                .Where(i => bars[i].Timestamp.Month == date.Month)
                .Select(i => bars[i].Close / bars[i - 1].Close - 1m).ToArray();
            var weekdayObs = Enumerable.Range(1, Math.Max(0, t - 1))
                .Where(i => bars[i].Timestamp.DayOfWeek == date.DayOfWeek)
                .Select(i => bars[i].Close / bars[i - 1].Close - 1m).ToArray();

            Assert.Equal((decimal)monthObs.Length, full.GetSeries("MonthSamples")[t]);
            Assert.Equal(monthObs.Length == 0 ? null : monthObs.Sum() / monthObs.Length, full.GetSeries("MonthMean")[t]);
            Assert.Equal(monthObs.Length == 0 ? null : (decimal)monthObs.Count(v => v > 0m) / monthObs.Length, full.GetSeries("MonthWinRate")[t]);

            Assert.Equal((decimal)weekdayObs.Length, full.GetSeries("WeekdaySamples")[t]);
            Assert.Equal(weekdayObs.Length == 0 ? null : weekdayObs.Sum() / weekdayObs.Length, full.GetSeries("WeekdayMean")[t]);
            Assert.Equal(weekdayObs.Length == 0 ? null : (decimal)weekdayObs.Count(v => v > 0m) / weekdayObs.Length, full.GetSeries("WeekdayWinRate")[t]);

            var prefix = ind.Calculate(Proven(bars[..(t + 1)]));
            foreach (string name in full.SeriesNamesList)
                Assert.Equal(full.GetSeries(name).Take(t + 1), prefix.GetSeries(name));
        }
    }

    [Fact]
    public void BadBarAndBothDirectionsOfPartialOverflowResetAll19BucketsAtomically()
    {
        var ind = Create();

        // 1. Parent witness (CalendarReturnsTests.BadBarOrOverflowInvalidatesWholeBarAndAllBuckets) + invalid bars.
        foreach (var bad in new[] { DayBar(28, 0), DayBar(28, -1), DayBar(28, 2) with { Low = 3 }, DayBar(28, 2, -1), DayBar(28, decimal.MaxValue) })
        {
            var bars = Enumerable.Range(0, 35).Select(i => DayBar(i, i == 27 ? 1e-28m : 1m)).ToArray();
            bars[28] = bad;
            var r = ind.Calculate(Proven(bars));
            Assert.True(r.IsSuccessful, r.ErrorMessage);
            Assert.True(r.GetSeries("MonthSamples")[27] > 0m);
            Assert.True(r.GetSeries("WeekdaySamples")[27] > 0m);
            foreach (string name in r.SeriesNamesList) Assert.Null(r.GetSeries(name)[28]);
            Assert.Equal(0m, r.GetSeries("MonthSamples")[29]);
            Assert.Null(r.GetSeries("MonthMean")[29]);
            Assert.Null(r.GetSeries("MonthWinRate")[29]);
            Assert.Equal(0m, r.GetSeries("WeekdaySamples")[29]);
            Assert.Null(r.GetSeries("WeekdayMean")[29]);
            Assert.Null(r.GetSeries("WeekdayWinRate")[29]);
            // Revisit multiple previously populated weekdays and month (Jan) after reset.
            for (int k = 30; k < 35; k++)
            {
                Assert.Equal(0m, r.GetSeries("WeekdaySamples")[k]);
                Assert.Null(r.GetSeries("WeekdayMean")[k]);
            }
        }

        // 2. Direction A: Month update succeeds (Feb), second update (Weekday=Tue) overflows.
        var dirA = new[]
        {
            Bar(new DateTime(2024, 1, 1), 1m),                  // Mon: seed
            Bar(new DateTime(2024, 1, 2), decimal.MaxValue),    // Tue: Jan Sum=Max-1, Tue Sum=Max-1
            Bar(new DateTime(2024, 2, 5), 1m),                  // Mon: Feb Sum=-1+eps, Mon Sum=-1+eps
            Bar(new DateTime(2024, 2, 6), 3m),                  // Tue: r=2 -> Feb succeeds (~+1), Tue overflows!
            Bar(new DateTime(2024, 2, 7), 10m),                 // Wed: first post-fault bar (0,null,null,0,null,null), seeds prev=10
            Bar(new DateTime(2024, 2, 12), 11m),                // Mon: revisit Feb & Mon -> must be 0,null,null!
            Bar(new DateTime(2024, 2, 13), 12m),                // Tue: revisit Tue -> must be 0,null,null!
            Bar(new DateTime(2025, 1, 6), 12m),                 // Mon: revisit Jan -> must be 0,null,null!
        };
        var resA = ind.Calculate(Proven(dirA));
        Assert.True(resA.IsSuccessful, resA.ErrorMessage);
        foreach (string name in resA.SeriesNamesList) Assert.Null(resA.GetSeries(name)[3]);
        Assert.Equal(0m, resA.GetSeries("MonthSamples")[4]);
        Assert.Equal(0m, resA.GetSeries("WeekdaySamples")[4]);
        Assert.Equal(0m, resA.GetSeries("MonthSamples")[5]);
        Assert.Equal(0m, resA.GetSeries("WeekdaySamples")[5]);
        Assert.Equal(0m, resA.GetSeries("WeekdaySamples")[6]);
        Assert.Equal(0m, resA.GetSeries("MonthSamples")[7]);

        // 3. Direction B: Month update (Jan) overflows, Weekday (Thu) would have succeeded.
        var dirB = new[]
        {
            Bar(new DateTime(2024, 1, 1), 1m),                  // Mon: seed
            Bar(new DateTime(2024, 1, 2), decimal.MaxValue),    // Tue: Jan Sum=Max-1, Tue Sum=Max-1
            Bar(new DateTime(2024, 1, 3), 1m),                  // Wed: r=-1+eps -> Jan Sum=Max-2+eps, Wed=-1+eps
            Bar(new DateTime(2024, 1, 4), 5m),                  // Thu: r=4 -> Jan overflows (Max+2), Thu would succeed!
            Bar(new DateTime(2024, 2, 5), 10m),                 // Mon: post-fault row (0,null,null,0,null,null), seeds prev=10
            Bar(new DateTime(2024, 2, 7), 11m),                 // Wed: revisit Wed -> must be 0,null,null!
            Bar(new DateTime(2024, 2, 8), 12m),                 // Thu: revisit Thu -> must be 0,null,null!
            Bar(new DateTime(2024, 2, 13), 13m),                // Tue: revisit Tue -> must be 0,null,null!
            Bar(new DateTime(2025, 1, 6), 13m),                 // Mon: revisit Jan -> must be 0,null,null!
        };
        var resB = ind.Calculate(Proven(dirB));
        Assert.True(resB.IsSuccessful, resB.ErrorMessage);
        foreach (string name in resB.SeriesNamesList) Assert.Null(resB.GetSeries(name)[3]);
        Assert.Equal(0m, resB.GetSeries("MonthSamples")[4]);
        Assert.Equal(0m, resB.GetSeries("WeekdaySamples")[4]);
        Assert.Equal(0m, resB.GetSeries("WeekdaySamples")[5]);
        Assert.Equal(0m, resB.GetSeries("WeekdaySamples")[6]);
        Assert.Equal(0m, resB.GetSeries("WeekdaySamples")[7]);
        Assert.Equal(0m, resB.GetSeries("MonthSamples")[8]);

        // 4. Parent 24-bar same-bucket overflow fixture on CalendarMarginals.
        var o = Enumerable.Range(0, 24).Select(i => DayBar(i, (i == 7 || i == 14) ? decimal.MaxValue : 1m)).ToArray();
        var sum = ind.Calculate(Proven(o));
        Assert.Equal(6m, sum.GetSeries("MonthSamples")[7]);
        Assert.Equal(0m, sum.GetSeries("WeekdaySamples")[7]);
        foreach (string name in sum.SeriesNamesList) Assert.Null(sum.GetSeries(name)[14]);
        Assert.Equal(0m, sum.GetSeries("MonthSamples")[15]);
        Assert.Equal(0m, sum.GetSeries("WeekdaySamples")[15]);
    }

    [Fact]
    public async Task DailyGateRejectsUnprovenNonDailyAndConsumersSuppressMeansAndWinRates()
    {
        var bars = new[]
        {
            Bar(new DateTime(2024, 1, 1), 100m),
            Bar(new DateTime(2024, 1, 2), 110m),
            Bar(new DateTime(2024, 1, 3), 110m),
            Bar(new DateTime(2024, 2, 6), 99m),
        };

        var ind = Create();
        Assert.False(ind.Calculate(bars).IsSuccessful);
        Assert.Empty(ind.MonthMean);
        Assert.Empty(ind.WeekdaySamples);
        Assert.False(ind.CalculateSeries([1m, 2m]).IsSuccessful);
        Assert.False(ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars, bars, TimeFrame.W1)).IsSuccessful);
        Assert.False(ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(bars, bars, TimeFrame.MN1)).IsSuccessful);

        // Chart/style settings & consumer suppression checks.
        var settings = ind.GetDefaultSettings();
        Assert.Equal(Type, settings.TypeEnum);
        Assert.Equal(CoreIndicatorCategory.Math, settings.Category);
        Assert.False(settings.IsEnabled);
        Assert.False(settings.IsOverlay);
        Assert.Null(settings.MinValue);
        Assert.Null(settings.MaxValue);
        Assert.IsType<CoreCalendarMarginalsParameter>(settings.ParameterObject);
        Assert.Equal(1, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.True(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        Assert.Equal((int)IndicatorType.DailyAmdRange + 1, (int)Type);

        Assert.Equal(new[] { "MonthSamples", "WeekdaySamples" }, settings.SeriesColors.Select(s => s.Name));
        Assert.Equal(IndicatorDefaultConstants.Blue, settings.SeriesColors[0].Color);
        Assert.Equal(IndicatorDefaultConstants.Cyan, settings.SeriesColors[1].Color);

        Assert.DoesNotContain(DslIndicatorBindingCatalog.Rows, r => r.Type == Type);
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        foreach (string plotted in new[] { "MonthSamples", "WeekdaySamples" })
        {
            Assert.False(IndicatorChartSuppression.IsSuppressed(Type, plotted));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, plotted));
            Assert.False(SeriesRenderStyleCatalog.ShouldExcludeFromYRange(settings, plotted));
        }
        foreach (string unplotted in new[] { "MonthMean", "MonthWinRate", "WeekdayMean", "WeekdayWinRate" })
        {
            Assert.True(IndicatorChartSuppression.IsSuppressed(Type, unplotted));
            Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, unplotted));
            Assert.True(SeriesRenderStyleCatalog.ShouldExcludeFromYRange(settings, unplotted));
        }

        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(Keys, units.Keys);
        Assert.Equal("bars", units["MonthSamples"]);
        Assert.Equal("ratio", units["MonthMean"]);
        Assert.Equal("ratio", units["MonthWinRate"]);
        Assert.Equal("bars", units["WeekdaySamples"]);
        Assert.Equal("ratio", units["WeekdayMean"]);
        Assert.Equal("ratio", units["WeekdayWinRate"]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "MonthSamples"));

        // AutoHeal drops suppressed orphan rows and restores sample-count lines if only orphans remain.
        var jsonOpts = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        foreach (bool onlyOrphans in new[] { false, true })
        {
            var s = ind.GetDefaultSettings();
            if (!onlyOrphans) { s.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56); s.SeriesColors[0].IsVisible = false; }
            string expected = JsonSerializer.Serialize(s.SeriesColors, jsonOpts);
            if (onlyOrphans) s.SeriesColors.Clear();
            foreach (string key in new[] { "Main", "mAiN", "MonthMean", "MonthWinRate", "WeekdayMean", "WeekdayWinRate" })
                s.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });
            var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(s, jsonOpts), jsonOpts)!;
            DefaultCoreIndicatorSettings.AutoHeal(loaded);
            Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, jsonOpts));
            Assert.IsType<CoreCalendarMarginalsParameter>(loaded.ParameterObject);
        }

        // Pipeline, Screener, Backtest D-gate checks.
        var pipeline = new AnalysisPipelineService(indicatorFactory: new IndicatorFactory());
        settings.IsEnabled = true;
        Assert.True((await pipeline.CalculateIndicatorsAsync(Proven(bars), [settings], null, TimeFrame.D1))[settings.Id].IsSuccessful);
        foreach (var f in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
            Assert.False((await pipeline.CalculateIndicatorsAsync(Proven(bars), [settings], null, f))[settings.Id].IsSuccessful);

        var raw = bars.Select(Raw).ToArray();
        var reqs = Keys.Select(k => new StrategyIndicatorRequest(k, Type, null, OutputName: k, StrictOutputName: true)).ToArray();
        Assert.Throws<InvalidOperationException>(() =>
            ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, raw, TimeFrame.D1, reqs));
        var set = ConditionSeriesEvaluator.PrepareIndicators(
            IndicatorFactory.Default,
            CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw[3..], raw, TimeFrame.D1),
            TimeFrame.D1,
            reqs);
        Assert.Equal(0m, set.ValueAt("MonthSamples", 0));
        Assert.Null(set.ValueAt("MonthMean", 0));
        Assert.Equal(1m, set.ValueAt("WeekdaySamples", 0));
        Assert.Equal(0.1m, set.ValueAt("WeekdayMean", 0));
        Assert.Equal(1m, set.ValueAt("WeekdayWinRate", 0));

        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "WeekdayMean" };
        var cond = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.HasCanonicalDailyIndicator(cond));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(cond));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(cond));
        var extractor = new ScreenerValueExtractor();
        Assert.Null(extractor.ExtractValueNullable(side, bars));
        Assert.Equal(0.1m, extractor.ExtractValueNullable(side, Proven(bars)));
        side.TimeFrame = TimeFrame.W1;
        Assert.Null(extractor.ExtractValueNullable(side, Proven(bars)));
    }

    [Fact]
    public void MalformedInputsZeroAllocationAndPoolReturnOnCancellation()
    {
        var ind = Create();
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new CoreCandleData?[] { null, DayBar(0, 1), DayBar(-1, 1) })
        {
            var r = ind.Calculate(Proven([DayBar(0, 1), bad!]));
            Assert.False(r.IsSuccessful);
            Assert.Empty(ind.MonthMean);
            Assert.Empty(ind.WeekdaySamples);
        }

        var bars = Enumerable.Range(0, 100).Select(i => Raw(DayBar(i, i + 1))).ToArray();
        var ms = new decimal?[100]; var mm = new decimal?[100]; var mw = new decimal?[100];
        var ws = new decimal?[100]; var wm = new decimal?[100]; var ww = new decimal?[100];
        ms[^1] = mm[^1] = mw[^1] = ws[^1] = wm[^1] = ww[^1] = -99m;
        long bytes = AllocationProbe.Minimum(() =>
        {
            for (int k = 0; k < 100; k++)
                CalendarMarginalsMath.Fill(bars, 99, 0, ms, mm, mw, ws, wm, ww, default);
        });
        Assert.Equal(0L, bytes);
        Assert.NotNull(ms[98]);
        Assert.Equal(-99m, ms[^1]);
        Assert.Equal(-99m, ww[^1]);

        var coreBars = Enumerable.Range(0, 42).Select(i => DayBar(i, 100)).ToArray();
        using var cancel = new CancellationTokenSource();
        using var obs = new PoolWatch(cancel) { Thread = Environment.CurrentManagedThreadId };
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            Create().CalculateAsync(Proven(coreBars), new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Single(obs.Rented);
        Assert.Equal(obs.Rented, obs.Returned);
        log.WriteLine($"P17 marginals warmed={bytes} B; rent={obs.Rented.Count}, return={obs.Returned.Count}");
    }

    private sealed class PoolWatch(CancellationTokenSource cancel) : EventListener
    {
        internal int Thread;
        internal readonly List<int> Rented = new(), Returned = new();
        private readonly int _pool = ArrayPool<CandleData>.Shared.GetHashCode();

        protected override void OnEventSourceCreated(EventSource src)
        {
            if (src.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(src, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (Thread == 0 || Thread != Environment.CurrentManagedThreadId ||
                e.Payload is not { Count: >= 3 } p || p[2] is not int id || id != _pool || p[0] is not int buffer)
                return;
            if (e.EventName == "BufferRented") { Rented.Add(buffer); cancel.Cancel(); }
            if (e.EventName == "BufferReturned") Returned.Add(buffer);
        }
    }
}
