using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils.OhlcvExpansion;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Ohlcv;
using StockAnalyzer.Core.Models.Parameters;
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

public sealed class DailyAmdRangeTests(ITestOutputHelper log)
{
    private const IndicatorType Type = IndicatorType.DailyAmdRange;
    private static readonly string[] Keys = ["RangeHigh", "RangeLow", "PhaseAge"];
    private static readonly DateTime Start = new(2024, 1, 1);

    private static CoreCandleData Bar(int t, decimal low = 100, decimal high = 105, decimal close = 102) =>
        new(Start.AddDays(t), close, high, low, close, 0);

    private static CoreCandleData[] Range(int n, decimal low = 100, decimal high = 105, decimal close = 102) =>
        Enumerable.Range(0, n).Select(i => Bar(i, low, high, close)).ToArray();

    private static CoreDailyAmdRangeIndicator Create() =>
        Assert.IsType<CoreDailyAmdRangeIndicator>(IndicatorFactory.CreateStatic(Type));

    private static CoreDailyAmdIndicator CreateParent() =>
        Assert.IsType<CoreDailyAmdIndicator>(IndicatorFactory.CreateStatic(IndicatorType.DailyAmd));

    private static IReadOnlyList<CoreCandleData> Proven(CoreCandleData[] x, int start = 0) =>
        CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(start == 0 ? x : x[start..], x, TimeFrame.D1);

    private static IIndicatorResult Run(CoreCandleData[] x)
    {
        var r = Create().Calculate(Proven(x));
        Assert.True(r.IsSuccessful, r.ErrorMessage);
        Assert.Equal(new[] { "Main", "RangeHigh", "RangeLow", "PhaseAge" }, r.SeriesNamesList);
        Assert.Same(r.MainValues, r.GetSeries("RangeHigh"));
        return r;
    }

    private static void AssertPrefixes(CoreCandleData[] x, IIndicatorResult r)
    {
        for (int i = 1; i <= x.Length; i++)
        {
            var prefix = Run(x[..i]);
            foreach (string key in r.SeriesNamesList)
            {
                Assert.Equal(r.GetSeries(key).Take(i), prefix.GetSeries(key));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FrozenRangeHoldsAcrossPhasesAndResetsAgeOnPhaseChangeWithVisibleSliceSupport(bool mirror)
    {
        // Frozen [100, 105] at t=9, low=99 high=104 close=100 -> Phase 2 age 1,
        // then close=106 low=101 high=106 -> Phase 3 age 1, then idle all null.
        var x = Range(14);
        x[10] = Bar(10, 99, 104, 100);
        x[11] = Bar(11, 101, 106, 106);
        if (mirror)
        {
            x = x.Select(b => b with
            {
                Open = 205m - b.Open,
                High = 205m - b.Low,
                Low = 205m - b.High,
                Close = 205m - b.Close,
            }).ToArray();
        }

        var r = Run(x);
        var parent = CreateParent().Calculate(Proven(x));
        Assert.True(parent.IsSuccessful, parent.ErrorMessage);
        Assert.Equal(new decimal?[] { 1m, 2m, 3m, 0m, 0m }, parent.MainValues.Skip(9));

        Assert.All(r.GetSeries("RangeHigh").Take(9), Assert.Null);
        Assert.All(r.GetSeries("RangeLow").Take(9), Assert.Null);
        Assert.All(r.GetSeries("PhaseAge").Take(9), Assert.Null);

        Assert.Equal(new decimal?[] { 105m, 105m, 105m, null, null }, r.GetSeries("RangeHigh").Skip(9));
        Assert.Equal(new decimal?[] { 100m, 100m, 100m, null, null }, r.GetSeries("RangeLow").Skip(9));
        Assert.Equal(new decimal?[] { 1m, 1m, 1m, null, null }, r.GetSeries("PhaseAge").Skip(9));

        // Visible slices starting in Phase 2 (start=10) and Phase 3 (start=11) must succeed and match full output.
        foreach (int start in new[] { 10, 11 })
        {
            var sliced = Create().Calculate(Proven(x, start));
            Assert.True(sliced.IsSuccessful, sliced.ErrorMessage);
            foreach (string key in r.SeriesNamesList)
            {
                Assert.Equal(r.GetSeries(key).Skip(start), sliced.GetSeries(key));
            }
        }

        AssertPrefixes(x, r);
    }

    [Theory]
    [InlineData(false, 99, 106, 105, false)]
    [InlineData(false, 99, 106, 101, false)]
    [InlineData(false, 99, 104, 100, false)]
    [InlineData(false, 100, 106, 104, false)]
    [InlineData(false, 100, 104, 104, true)]
    [InlineData(false, 100, 104, 100, true)]
    [InlineData(false, 100, 106, 105, true)]
    [InlineData(true, 99, 106, 105, false)]
    [InlineData(true, 99, 106, 101, false)]
    [InlineData(true, 99, 104, 100, false)]
    [InlineData(true, 100, 106, 104, false)]
    [InlineData(true, 100, 104, 104, true)]
    [InlineData(true, 100, 104, 100, true)]
    [InlineData(true, 100, 106, 105, true)]
    public void DualBreachAndWickResetFollowOwnerFixturesInBothDirections(bool mirror, int low, int high, int close, bool expectedActive)
    {
        // Mirrors DailyAmdTests.DualBreachPrecedesDistributionAndWickWithoutClosingBreakResets on [100, 104].
        var x = Range(12, low: 100, high: 104, close: 102);
        x[10] = Bar(10, 99, 104, 100);
        x[11] = Bar(11, low, high, close);
        if (mirror)
        {
            x = x.Select(b => b with
            {
                Open = 204m - b.Open,
                High = 204m - b.Low,
                Low = 204m - b.High,
                Close = 204m - b.Close,
            }).ToArray();
        }

        var r = Run(x);
        Assert.Equal(104m, r.GetSeries("RangeHigh")[10]);
        Assert.Equal(100m, r.GetSeries("RangeLow")[10]);
        Assert.Equal(1m, r.GetSeries("PhaseAge")[10]);

        if (expectedActive)
        {
            Assert.Equal(104m, r.GetSeries("RangeHigh")[11]);
            Assert.Equal(100m, r.GetSeries("RangeLow")[11]);
            bool enteredDistribution = close == 105;
            Assert.Equal(enteredDistribution ? 1m : 2m, r.GetSeries("PhaseAge")[11]);
        }
        else
        {
            Assert.Null(r.GetSeries("RangeHigh")[11]);
            Assert.Null(r.GetSeries("RangeLow")[11]);
            Assert.Null(r.GetSeries("PhaseAge")[11]);
        }
    }

    [Theory]
    [InlineData(false, 10, true, 1)]
    [InlineData(false, 11, false, 0)]
    [InlineData(true, 10, true, 1)]
    [InlineData(true, 11, false, 0)]
    public void ElapsedTenIsEligibleWithInclusiveAgeElevenAndElapsedElevenExpires(bool inSecond, int elapsed, bool active, int expectedTransitionAge)
    {
        // Mirrors DailyAmdTests.AgeIsSinceTheCurrentPhaseEntryAndTenIsInclusive on [100, 104]:
        // at elapsed=10 (inclusive age 11) the phase is still eligible to transition (age resets to 1);
        // without a trigger bar, elapsed=10 holds inclusive age 11, and elapsed=11 expires to idle (null).
        int end = (inSecond ? 10 : 9) + elapsed;
        var held = Range(end + 1, low: 100, high: 104, close: 102);
        if (inSecond)
        {
            held[10] = Bar(10, 99, 103, 101);
        }

        var heldResult = Run(held);
        if (elapsed == 10)
        {
            Assert.Equal(104m, heldResult.GetSeries("RangeHigh")[^1]);
            Assert.Equal(100m, heldResult.GetSeries("RangeLow")[^1]);
            Assert.Equal(11m, heldResult.GetSeries("PhaseAge")[^1]);
        }
        else
        {
            Assert.Null(heldResult.GetSeries("RangeHigh")[^1]);
            Assert.Null(heldResult.GetSeries("RangeLow")[^1]);
            Assert.Null(heldResult.GetSeries("PhaseAge")[^1]);
        }

        var x = held.ToArray();
        x[end] = inSecond ? Bar(end, 101, 106, 105) : Bar(end, 99, 103, 101);
        var r = Run(x);

        Assert.Equal(104m, r.GetSeries("RangeHigh")[end - 1]);
        Assert.Equal(100m, r.GetSeries("RangeLow")[end - 1]);
        Assert.Equal(elapsed == 10 ? 10m : 11m, r.GetSeries("PhaseAge")[end - 1]);

        if (active)
        {
            Assert.Equal(104m, r.GetSeries("RangeHigh")[^1]);
            Assert.Equal(100m, r.GetSeries("RangeLow")[^1]);
            Assert.Equal(expectedTransitionAge, r.GetSeries("PhaseAge")[^1]);
        }
        else
        {
            Assert.Null(r.GetSeries("RangeHigh")[^1]);
            Assert.Null(r.GetSeries("RangeLow")[^1]);
            Assert.Null(r.GetSeries("PhaseAge")[^1]);
        }

        AssertPrefixes(x, r);
    }

    [Fact]
    public void FirstEligibleEntryWithoutPriorIdleAndInclusiveEdgesAndInvalidResetsWork()
    {
        // First 10 valid bars directly enter Phase 1 without prior Phase 0.
        var x = Range(12, low: 100, high: 105, close: 105);
        x[10] = Bar(10, 100, 105, 105);
        var r = Run(x);
        Assert.Equal(105m, r.GetSeries("RangeHigh")[9]);
        Assert.Equal(100m, r.GetSeries("RangeLow")[9]);
        Assert.Equal(1m, r.GetSeries("PhaseAge")[9]);
        Assert.Equal(2m, r.GetSeries("PhaseAge")[10]);

        // Invalid bar resets from any phase (here Phase 2) and restarts 10-bar readiness.
        var reset = Range(24, low: 100, high: 104, close: 102);
        reset[10] = Bar(10, 99, 103, 101);
        foreach (var bad in new[]
        {
            Bar(11, 0, 104, 102),
            Bar(11, -1, 104, 102),
            Bar(11, 105, 104, 102),
            Bar(11, 100, 104, 102) with { Volume = -1 },
        })
        {
            reset[11] = bad;
            var res = Run(reset);
            Assert.Equal(104m, res.GetSeries("RangeHigh")[10]);
            foreach (string k in Keys)
            {
                Assert.All(res.GetSeries(k).Skip(11).Take(10), Assert.Null);
            }

            Assert.Equal(104m, res.GetSeries("RangeHigh")[21]);
            Assert.Equal(100m, res.GetSeries("RangeLow")[21]);
            Assert.Equal(1m, res.GetSeries("PhaseAge")[21]);
            AssertPrefixes(reset, res);
        }
    }

    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(0, 1, true)]
    [InlineData(0, 2, false)]
    [InlineData(0, 3, false)]
    [InlineData(1, 0, true)]
    [InlineData(1, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(1, 3, false)]
    [InlineData(2, 0, true)]
    [InlineData(2, 1, false)]
    [InlineData(2, 2, true)]
    [InlineData(2, 3, true)]
    [InlineData(3, 0, true)]
    [InlineData(3, 1, false)]
    [InlineData(3, 2, false)]
    [InlineData(3, 3, false)]
    public void ProjectValidatesAllSixteenNumericTransitionPairs(int prev, int next, bool allowed)
    {
        // Build valid 13-bar history reaching `prev` at t=11 (or directly at t=9 when prev==0/1).
        var bars = Enumerable.Range(0, 13).Select(i => new CandleData(Start.AddDays(i), 102, 105, 100, 102, 0)).ToArray();
        decimal?[] prefix = prev switch
        {
            0 => [null, null, null, null, null, null, null, null, null, 0m, 0m, 0m],
            1 => [null, null, null, null, null, null, null, null, null, 1m, 1m, 1m],
            2 => [null, null, null, null, null, null, null, null, null, 1m, 2m, 2m],
            3 => [null, null, null, null, null, null, null, null, null, 1m, 2m, 3m],
            _ => throw new ArgumentOutOfRangeException(nameof(prev)),
        };

        var phases = prefix.Append((decimal?)next).ToArray();
        var high = Enumerable.Repeat<decimal?>(999m, bars.Length).ToArray();
        var low = Enumerable.Repeat<decimal?>(999m, bars.Length).ToArray();
        var age = Enumerable.Repeat<decimal?>(999m, bars.Length).ToArray();

        bool ok = DailyAmdRangeMath.Project(bars, phases, 0, high, low, age, default);
        Assert.Equal(allowed, ok);
        if (!allowed)
        {
            Assert.All(high, Assert.Null);
            Assert.All(low, Assert.Null);
            Assert.All(age, Assert.Null);
        }
        else if (next == 0)
        {
            Assert.Null(high[^1]);
            Assert.Null(low[^1]);
            Assert.Null(age[^1]);
        }
        else
        {
            Assert.Equal(105m, high[^1]);
            Assert.Equal(100m, low[^1]);
            int expectedAge = prev == next ? (prev == 1 ? 4 : 3) : 1;
            Assert.Equal(expectedAge, age[^1]);
        }
    }

    [Fact]
    public void ProjectRejectsStartForbiddenCodesPrematureActiveUnexpectedNullAndUnknownCodes()
    {
        var bars = Enumerable.Range(0, 11).Select(i => new CandleData(Start.AddDays(i), 102, 105, 100, 102, 0)).ToArray();

        static void AssertFails(CandleData[] b, decimal?[] p)
        {
            var h = Enumerable.Repeat<decimal?>(1m, b.Length).ToArray();
            var l = Enumerable.Repeat<decimal?>(1m, b.Length).ToArray();
            var a = Enumerable.Repeat<decimal?>(1m, b.Length).ToArray();
            Assert.False(DailyAmdRangeMath.Project(b, p, 0, h, l, a, default));
            Assert.All(h, Assert.Null);
            Assert.All(l, Assert.Null);
            Assert.All(a, Assert.Null);
        }

        // Start/N -> 2 or 3 forbidden.
        AssertFails(bars, [null, null, null, null, null, null, null, null, null, 2m, 2m]);
        AssertFails(bars, [null, null, null, null, null, null, null, null, null, 3m, 0m]);
        // Premature active row before 10 valid bars.
        AssertFails(bars, [null, null, null, null, null, null, null, null, 1m, 1m, 1m]);
        // Unexpected null on ready valid row.
        AssertFails(bars, [null, null, null, null, null, null, null, null, null, 1m, null]);
        // Unknown codes.
        AssertFails(bars, [null, null, null, null, null, null, null, null, null, 4m, 0m]);
        AssertFails(bars, [null, null, null, null, null, null, null, null, null, -1m, 0m]);
        AssertFails(bars, [null, null, null, null, null, null, null, null, null, 1.5m, 0m]);
        // Non-null phase on invalid bar.
        var badBars = bars.ToArray();
        badBars[5] = new CandleData(Start.AddDays(5), 102, 105, 0, 102, 0);
        AssertFails(badBars, [null, null, null, null, null, 0m, null, null, null, null, null]);
    }

    [Fact]
    public async Task DailyGateRejectsUnprovenNonDailyAndSupportsScreenerAndBacktest()
    {
        var x = Range(14);
        x[10] = Bar(10, 99, 104, 100);
        x[11] = Bar(11, 101, 106, 106);

        var ind = Create();
        Assert.False(ind.Calculate(x).IsSuccessful);
        Assert.Empty(ind.RangeLow);
        Assert.Empty(ind.PhaseAge);
        Assert.False(ind.CalculateSeries([1m, 2m]).IsSuccessful);
        Assert.False(ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(x, x, TimeFrame.W1)).IsSuccessful);
        Assert.False(ind.Calculate(CanonicalDailyIndicatorInput<CoreCandleData>.FromLoadedHistory(x, x, TimeFrame.MN1)).IsSuccessful);

        var pipeline = new AnalysisPipelineService(indicatorFactory: new IndicatorFactory());
        var setting = ind.GetDefaultSettings();
        setting.IsEnabled = true;
        var d1Res = await pipeline.CalculateIndicatorsAsync(Proven(x), [setting], null, TimeFrame.D1);
        Assert.True(d1Res[setting.Id].IsSuccessful, d1Res[setting.Id].ErrorMessage);
        Assert.Equal(105m, d1Res[setting.Id].GetSeries("RangeHigh")[11]);

        foreach (var frame in new[] { TimeFrame.W1, TimeFrame.MN1, TimeFrame.M5 })
        {
            var badFrame = await pipeline.CalculateIndicatorsAsync(Proven(x), [setting], null, frame);
            Assert.False(badFrame[setting.Id].IsSuccessful);
        }

        // Backtest D-gate.
        var raw = x.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var requests = new[]
        {
            new StrategyIndicatorRequest("high", Type, null, OutputName: "RangeHigh", StrictOutputName: true),
            new StrategyIndicatorRequest("low", Type, null, OutputName: "RangeLow", StrictOutputName: true),
            new StrategyIndicatorRequest("age", Type, null, OutputName: "PhaseAge", StrictOutputName: true),
        };
        Assert.Throws<InvalidOperationException>(() =>
            ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, raw, TimeFrame.D1, requests));
        var dailyProof = CanonicalDailyIndicatorInput<CandleData>.FromLoadedHistory(raw[10..], raw, TimeFrame.D1);
        var set = ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, dailyProof, TimeFrame.D1, requests);
        Assert.Equal(105m, set.ValueAt("high", 0));
        Assert.Equal(100m, set.ValueAt("low", 0));
        Assert.Equal(1m, set.ValueAt("age", 0));
        Assert.Equal(105m, set.ValueAt("high", 1));
        Assert.Equal(1m, set.ValueAt("age", 1));
        Assert.Null(set.ValueAt("age", 2));
        Assert.Throws<InvalidOperationException>(() =>
            ConditionSeriesEvaluator.PrepareIndicators(IndicatorFactory.Default, dailyProof, TimeFrame.W1, requests));

        // Screener D-gate.
        var side = new ScreenerIndicatorSideConfig { IndicatorType = Type, OutputName = "PhaseAge" };
        var cond = new ScreenerIndicatorEntry { LeftHand = side };
        Assert.True(ScreenerHistoryRequirements.HasCanonicalDailyIndicator(cond));
        Assert.True(ScreenerHistoryRequirements.RequiresFullHistory(cond));
        Assert.Equal(0, ScreenerHistoryRequirements.GetRequiredCandleCount(cond));
        var extractor = new ScreenerValueExtractor();
        Assert.Null(extractor.ExtractValueNullable(side, x));
        Assert.Null(extractor.ExtractValueNullable(side, Proven(x)));
        side.Offset = 2;
        Assert.Equal(1m, extractor.ExtractValueNullable(side, Proven(x)));
        side.TimeFrame = TimeFrame.W1;
        Assert.Null(extractor.ExtractValueNullable(side, Proven(x)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsUnitsSuppressionNormalizationAndAutoHealMatchContract(bool onlyOrphans)
    {
        var settings = Create().GetDefaultSettings();
        Assert.Equal(Type, settings.TypeEnum);
        Assert.Equal(CoreIndicatorCategory.Trend, settings.Category);
        Assert.False(settings.IsEnabled);
        Assert.True(settings.IsOverlay);
        Assert.IsType<CoreDailyAmdRangeParameter>(settings.ParameterObject);
        Assert.Equal(10, settings.ParameterObject!.GetRequiredWarmupBars());
        Assert.True(IndicatorTimeframePolicy.RequiresCanonicalDaily(Type));
        Assert.Equal((int)IndicatorType.SwingRetestLevels + 1, (int)Type);

        Assert.Equal(new[] { "RangeHigh", "RangeLow" }, settings.SeriesColors.Select(s => s.Name));
        Assert.Equal(IndicatorDefaultConstants.Blue, settings.SeriesColors[0].Color);
        Assert.Equal(IndicatorDefaultConstants.Cyan, settings.SeriesColors[1].Color);

        Assert.Equal(ChannelNormalization.WindowMinMax, FeatureChannelNormalizationDefaults.ForIndicator(Type));
        var units = IndicatorOutputUnitCatalog.GetSeriesUnits(Type)!;
        Assert.Equal(new[] { "RangeHigh", "RangeLow", "PhaseAge" }, units.Keys);
        Assert.Equal("price", units["RangeHigh"]);
        Assert.Equal("price", units["RangeLow"]);
        Assert.Equal("bars", units["PhaseAge"]);
        Assert.Equal(IndicatorResult.MainSeriesName, IndicatorOutputSeriesResolver.Normalize(Type, "RangeHigh"));
        Assert.Equal(ComparisonIndicatorTransformKind.PriceLevel, IndicatorOutputUnitCatalog.ClassifyForComparison(Type, "Main", isOverlay: true));

        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.True(IndicatorChartSuppression.IsSuppressed(Type, "PhaseAge"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "RangeHigh"));
        Assert.False(IndicatorChartSuppression.IsSuppressed(Type, "RangeLow"));
        Assert.True(IndicatorChartSuppression.IsDataWindowSuppressed(Type, IndicatorResult.MainSeriesName));
        Assert.All(Keys, k => Assert.False(IndicatorChartSuppression.IsDataWindowSuppressed(Type, k)));

        var options = new JsonSerializerOptions { TypeInfoResolver = WorkspacePolymorphicResolver.CreateResolver() };
        if (!onlyOrphans)
        {
            settings.SeriesColors[0].Color = IndicatorColor.FromRgb(12, 34, 56);
            settings.SeriesColors[0].IsVisible = false;
        }
        string expected = JsonSerializer.Serialize(settings.SeriesColors, options);
        if (onlyOrphans) settings.SeriesColors.Clear();
        foreach (string key in new[] { "Main", "mAiN", "PhaseAge", "pHaSeAgE" })
            settings.SeriesColors.Add(new SeriesColorConfig { Name = key, TargetSeries = [key] });

        var loaded = JsonSerializer.Deserialize<CoreIndicatorSettings>(JsonSerializer.Serialize(settings, options), options)!;
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        DefaultCoreIndicatorSettings.AutoHeal(loaded);
        Assert.Equal(expected, JsonSerializer.Serialize(loaded.SeriesColors, options));
        Assert.IsType<CoreDailyAmdRangeParameter>(loaded.ParameterObject);
    }

    [Fact]
    public void MalformedInputsZeroAllocationAndPoolReturnOnCancellation()
    {
        var x = Range(13);
        x[10] = Bar(10, 99, 104, 100);
        x[11] = Bar(11, 101, 106, 106);

        var ind = Create();
        Assert.False(ind.Calculate((IReadOnlyList<CoreCandleData>)null!).IsSuccessful);
        Assert.Empty(ind.Calculate(Array.Empty<CoreCandleData>()).MainValues);
        foreach (var bad in new[] { x[0], x[0] with { Timestamp = Start.AddTicks(-1) }, null })
        {
            var res = ind.Calculate(Proven([x[0], bad!]));
            Assert.False(res.IsSuccessful);
            Assert.Contains("index 1", res.ErrorMessage);
            Assert.Empty(ind.RangeLow);
            Assert.Empty(ind.PhaseAge);
        }

        var bars = x.Select(b => new CandleData(b.Timestamp, b.Open, b.High, b.Low, b.Close, b.Volume)).ToArray();
        var high = new decimal?[x.Length];
        var low = new decimal?[x.Length];
        var age = new decimal?[x.Length];
        bool Fill() => DailyAmdRangeMath.Fill(bars, 0, high, low, age, default);
        for (int i = 0; i < 64; i++) Assert.True(Fill());
        long bytes = AllocationProbe.Minimum(() => { for (int i = 0; i < 1000; i++) Fill(); });
        Assert.Equal(0L, bytes);
        Assert.Equal(105m, high[11]);
        Assert.Equal(100m, low[11]);
        Assert.Equal(1m, age[11]);

        using var cancel = new CancellationTokenSource();
        using var obs = new PoolWatch(cancel) { Thread = Environment.CurrentManagedThreadId };
        var ex = Assert.ThrowsAny<OperationCanceledException>(() =>
            Create().CalculateAsync(Proven(x), new CoreExecutionContext(null, cancel.Token)).GetAwaiter().GetResult());
        obs.Thread = 0;
        Assert.Equal(cancel.Token, ex.CancellationToken);
        Assert.Single(obs.Rented);
        Assert.Equal(obs.Rented, obs.Returned);
        log.WriteLine($"1000 Fill calls={bytes} B; rent={obs.Rented.Count}, return={obs.Returned.Count}");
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
