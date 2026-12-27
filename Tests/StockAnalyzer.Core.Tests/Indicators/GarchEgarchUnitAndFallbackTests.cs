using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Indicators;

public class GarchEgarchUnitAndFallbackTests
{
    private static CandleData[] Bars(int count) => Enumerable.Range(0, count).Select(i =>
    {
        decimal c = 100m + i * 37 % 211 / 100m + i * 11 % 31 / 1000m;
        return new CandleData(new DateTime(2020, 1, 1).AddDays(i), c - .1m, c + .3m, c - .3m, c, 1000 + i);
    }).ToArray();

    private static CoreProfileAwareIndicatorBase Create(int mode, int period, int interval)
    {
        if (mode == 2)
        {
            var e = (CoreEgarchIndicator)IndicatorFactory.CreateStatic(IndicatorType.Egarch);
            e.Period = period; e.RefitInterval = interval; e.MaxIterations = 50;
            return e;
        }
        var g = (CoreGarch11Indicator)IndicatorFactory.CreateStatic(IndicatorType.Garch11);
        g.Period = period; g.RefitInterval = interval; g.MaxIterations = 50;
        g.EnableGjrLeverage = mode == 1;
        return g;
    }

    private static IIndicatorResult Run(CoreProfileAwareIndicatorBase indicator, IReadOnlyList<CandleData> bars, CancellationToken token = default)
        => indicator is CoreEgarchIndicator e ? e.CalculateBounded(bars, token) : ((CoreGarch11Indicator)indicator).CalculateBounded(bars, token);

    private static CoreCandleData[] Legacy(CandleData[] data) =>
        data.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void CountsFirstFitAndEnforcesBothBoundariesBeforeReadingBars(int mode)
    {
        int first = mode == 2 ? 251 : 250;
        var indicator = Create(mode, 250, 20);
        foreach (var (n, count) in new[] { (1, 0), (first, 0), (first + 1, 1), (2500, 113) })
        {
            var result = Run(indicator, Bars(n));
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            Assert.Equal(n, result.Count);
            Assert.All(result.Take(first), value => Assert.Null(value));
            if (n > first) Assert.NotNull(result[first]);
            if (mode == 2) CheckSummary(result, count);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(indicator, new ProbeBars(2501)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(indicator, new ProbeBars(int.MaxValue)));
        indicator = Create(mode, 250, 1);
        var boundary = Run(indicator, Bars(first + 128));
        Assert.True(boundary.IsSuccessful, boundary.ErrorMessage);
        if (mode == 2) CheckSummary(boundary, 128);
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(indicator, new ProbeBars(first + 129)));
        Assert.Empty(indicator.Values);
        if (indicator is CoreEgarchIndicator eg) Assert.Equal(0, eg.LastRefitCount);
        if (indicator is CoreGarch11Indicator gj) Assert.Empty(gj.GjrGamma);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BoundedMatchesUnrestrictedPriceSourceUnitsMissingDataAndNames(int mode)
    {
        var bars = Bars(181);
        bars[75] = bars[75] with { Open = 0m, High = 0m, Low = 0m, Close = 0m };
        var original = bars.ToArray();
        var legacyBars = Legacy(bars);
        var indicator = Create(mode, 50, 20);
        foreach (var price in Enum.GetValues<PriceType>().Distinct())
        {
            indicator.PriceSource = price;
            if (indicator is CoreGarch11Indicator g) { g.Annualize = true; g.PeriodsPerYear = 49; }
            var expected = indicator.Calculate(legacyBars);
            var old = expected.SeriesNames.ToDictionary(n => n, n => expected.GetSeries(n).ToArray());
            var bounded = Run(indicator, bars);
            Assert.True(bounded.IsSuccessful, bounded.ErrorMessage);
            Assert.Equal(old.Keys, bounded.SeriesNames);
            foreach (var (name, values) in old) Assert.Equal(values, bounded.GetSeries(name));
            Assert.Equal(original, bars);
        }
    }

    private static EgarchRunSummary CheckSummary(IIndicatorResult result, int k)
    {
        var summary = Assert.IsType<EgarchRunSummary>(result.CustomData);
        Assert.Equal(k, summary.RefitCount);
        Assert.InRange(summary.FailedRefitCount, 0, k);
        Assert.InRange(summary.NonConvergedRefitCount, 0, k - summary.FailedRefitCount);
        Assert.Equal(k == 0, summary.Warmup);
        Assert.Equal(k > summary.FailedRefitCount, summary.Valid);
        Assert.Equal(k > 0 && summary.FailedRefitCount == 0 && summary.NonConvergedRefitCount == 0, summary.Converged);
        Assert.False(summary.FallbackUsed);
        return summary;
    }

    [Fact]
    public void EgarchSummaryRealFailuresNonconvergenceAndConvergence()
    {
        var e = (CoreEgarchIndicator)Create(2, 50, 20);
        var bars = Bars(132);
        var flat = Enumerable.Repeat(bars[0], bars.Length).ToArray();
        Assert.Equal(5, CheckSummary(Run(e, flat), 5).FailedRefitCount);
        Array.Copy(flat, bars, 56);
        var mixed = CheckSummary(Run(e, bars), 5);
        Assert.InRange(mixed.FailedRefitCount, 1, 4);
        Assert.True(mixed.NonConvergedRefitCount > 0);
        Assert.True(mixed.Valid);
        e.MaxIterations = 20000;
        var success = CheckSummary(Run(e, Bars(52)), 1);
        Assert.True(success.Converged);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void NullEmptyBadParameterAndAbortNeverExposePartialOrOldState(int mode)
    {
        var indicator = Create(mode, 50, 20);
        var bars = Bars(90);
        var ok = Run(indicator, bars);
        Assert.True(ok.IsSuccessful);
        Assert.NotEmpty(indicator.Values);
        Assert.Equal("Candles data is null.", Run(indicator, null!).ErrorMessage);
        var empty = Run(indicator, Array.Empty<CandleData>());
        Assert.True(empty.IsSuccessful);
        Assert.Empty(empty.SeriesNames);
        if (mode == 2) CheckSummary(empty, 0);
        var invalid = Create(mode, 0, 0);
        Assert.Equal(invalid.Calculate(Legacy(bars)).ErrorMessage, Run(invalid, new ProbeBars(2501)).ErrorMessage);

        using var cts = new CancellationTokenSource();
        var duringInput = new ProbeBars(bars.Length, i => { if (i == 12) cts.Cancel(); return bars[i]; });
        Assert.True(Run(indicator, bars).IsSuccessful);
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => Run(indicator, duringInput, cts.Token));
        Assert.Equal(cts.Token, ex.CancellationToken);
        Assert.ThrowsAny<OperationCanceledException>(() => Run(indicator, new ProbeBars(1), cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => Run(indicator, Array.Empty<CandleData>(), cts.Token));
        Assert.Empty(indicator.Values);
        if (indicator is CoreGarch11Indicator g) Assert.Empty(g.GjrGamma);
        if (indicator is CoreEgarchIndicator e)
            Assert.Equal((0, 0, 0, 0), (e.LastRefitCount, e.LastFailedRefitCount, e.LastNonConvergedRefitCount, e.LastUnstableRefitCount));
    }

    [Fact]
    public void OptimizerCancellationInsideObjectiveStopsAtThatEvaluationWithoutPublishingPoint()
    {
        // 24 coordinates force the ArrayPool path. Cancel inside an actual evaluation, with no timers or sleeps.
        const int dimension = 24;
        var x = Enumerable.Repeat(1d, dimension).ToArray();
        using var cts = new CancellationTokenSource();
        int calls = 0;
        double Objective(ReadOnlySpan<double> point)
        {
            if (++calls == 27) cts.Cancel();
            double s = 0;
            foreach (double d in point) s += d * d;
            return s;
        }
        var ex = Assert.ThrowsAny<OperationCanceledException>(() => NelderMeadOptimizer.Minimize(Objective, x, null, cts.Token));
        Assert.Equal(27, calls);
        Assert.Equal(cts.Token, ex.CancellationToken);
        Assert.All(x, d => Assert.Equal(1d, d));
        var rerun = NelderMeadOptimizer.Minimize(p => 1d, x, NelderMeadOptions.Default, CancellationToken.None);
        Assert.True(rerun.Converged);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(5, false)]
    [InlineData(5, true)]
    public void EgarchFilterMarksOnlyUnwrittenLogicalSuffixAfterNonfiniteVariance(int n, bool firstStepGuarded)
    {
        double[] theta = { 0.0, 0.0, 0.1, -0.05, 0.5 };
        var init = new EgarchInitialization(LogBackcast: 0.0, LogMeanSquare: 0.0,
            MinVariance: firstStepGuarded ? 2.0 : 1e-12, MaxVariance: 1e12);
        var observed = new double[n];
        observed[0] = 2.0;
        observed[1] = -1.0;
        observed[2] = double.NaN;

        // The estimate at the missing return's own index is still defined: its information ends one return earlier.
        var expected = new double[3];
        EgarchMath.FilterOneStepAhead(observed.AsSpan(0, 2), theta, 1, 1, init, expected, 0, out int expectedGuard);
        Assert.Equal(firstStepGuarded ? 0 : -1, expectedGuard);
        Assert.All(expected, v => Assert.True(double.IsFinite(v) && v > 0));

        double[] reused = ArrayPool<double>.Shared.Rent(n + 4);
        try
        {
            foreach (double seed in new[] { 17.25, double.NaN, -42.5 })
            {
                reused.AsSpan(0, n + 1).Fill(seed);
                for (int i = n + 1; i < reused.Length; i++) reused[i] = 1000 + i;

                // Pass an oversized destination deliberately. Neither its extra slots nor the backing tail may change.
                EgarchMath.FilterOneStepAhead(observed, theta, 1, 1, init, reused.AsSpan(0, n + 3), 0, out int guard);
                Assert.Equal(expectedGuard, guard);
                for (int i = 0; i < expected.Length; i++)
                    Assert.Equal(BitConverter.DoubleToInt64Bits(expected[i]), BitConverter.DoubleToInt64Bits(reused[i]));
                for (int i = expected.Length; i <= n; i++) Assert.True(double.IsNaN(reused[i]));
                for (int i = n + 1; i < reused.Length; i++) Assert.Equal(1000d + i, reused[i]);
                Assert.Equal(double.NegativeInfinity, EgarchMath.LogLikelihood(observed, theta, 1, 1, init));
            }
        }
        finally
        {
            ArrayPool<double>.Shared.Return(reused);
        }
    }

    [Fact]
    public void EgarchFilterUndefinedFirstStepBlanksEntireLogicalDestinationWithoutNewGuard()
    {
        double[] theta = { 0.0, double.PositiveInfinity, 0.1, -0.05, 0.5 };
        double[] observed = { 2.0, -1.0 };
        var init = new EgarchInitialization(LogBackcast: 0.0, LogMeanSquare: 0.0, MinVariance: 1e-12, MaxVariance: 1e12);
        double[] sigma = { 23.0, 41.0, 65.0, 789.0 };
        EgarchMath.FilterOneStepAhead(observed, theta, 1, 1, init, sigma, 0, out int guard);
        Assert.Equal(-1, guard);
        Assert.All(sigma.Take(observed.Length + 1), value => Assert.True(double.IsNaN(value)));
        Assert.Equal(789.0, sigma[^1]);
        Assert.Equal(double.NegativeInfinity, EgarchMath.LogLikelihood(observed, theta, 1, 1, init));
    }

    private static ResolvedPerformanceResources EgarchProfile(int workers)
    {
        const EffectiveResourceSource source = EffectiveResourceSource.ExecutionOverride;
        return new ResolvedPerformanceResources("test:egarch", "EGARCH", new(workers, source),
            new(512L * 1024 * 1024, source), new(256L * 1024 * 1024, source), new(false, source),
            new(100_000, source), new(32, source), new(8192, source), new(512, source),
            new(3000, source), new(3000, source), new(1024, source));
    }

    [Fact]
    public void EgarchMissingFixtureIsDeterministicAcrossAllPathsAndSameOriginPrefixes()
    {
        const int missing = 75;
        var bars = Bars(181);
        bars[missing] = bars[missing] with { Open = 0m, High = 0m, Low = 0m, Close = 0m };
        var original = bars.ToArray();
        var legacy = Legacy(bars);
        var e = (CoreEgarchIndicator)Create(2, 50, 20);
        e.PriceSource = PriceType.Close;

        var first = e.Calculate(legacy);
        Assert.True(first.IsSuccessful, first.ErrorMessage);
        var expected = first.MainValues.ToArray();
        Assert.Equal(181, expected.Length);
        // The fixed pre-revision public estimates before the undefined suffix and at the first clean refit.
        Assert.Equal(0.953991858639558m, expected[75]);
        Assert.All(expected.Skip(76).Take(15), v => Assert.Null(v));
        Assert.All(expected.Skip(91).Take(40), v => Assert.Null(v));
        Assert.Equal(0.548986289155397m, expected[131]);

        void CheckFull(IIndicatorResult result)
        {
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            Assert.Equal(expected, result.MainValues);
            Assert.Equal((7, 2, 5, 2), (e.LastRefitCount, e.LastFailedRefitCount, e.LastNonConvergedRefitCount, e.LastUnstableRefitCount));
        }

        for (int run = 0; run < 5; run++)
        {
            CheckFull(e.Calculate(legacy));
            var bounded = e.CalculateBounded(bars, default);
            CheckFull(bounded);
            var summary = CheckSummary(bounded, 7);
            Assert.Equal((2, 5, 2), (summary.FailedRefitCount, summary.NonConvergedRefitCount, summary.UnstableRefitCount));
            CheckFull(e.CalculateWithProfile(legacy, EgarchProfile(run % 2 + 1)));
        }

        // Every same-origin prefix on each entry point: later prices, failed/refilled buffers and new refit windows
        // may not change any earlier published estimate, whether present or missing.
        var resources = EgarchProfile(2);
        for (int n = 1; n <= bars.Length; n++)
        {
            var partialBars = bars[..n];
            var partialLegacy = legacy[..n];
            var result = e.Calculate(partialLegacy);
            Assert.True(result.IsSuccessful, result.ErrorMessage);
            Assert.Equal(expected.Take(n), result.MainValues);
            var bounded = e.CalculateBounded(partialBars, default);
            Assert.True(bounded.IsSuccessful, bounded.ErrorMessage);
            Assert.Equal(expected.Take(n), bounded.MainValues);
            var profiled = e.CalculateWithProfile(partialLegacy, resources);
            Assert.True(profiled.IsSuccessful, profiled.ErrorMessage);
            Assert.Equal(expected.Take(n), profiled.MainValues);
        }
        Assert.Equal(original, bars);
    }


    [Theory]
    [InlineData("refits")]
    [InlineData("bars")]
    [InlineData("cancel-before")]
    [InlineData("cancel-during")]
    [InlineData("later-success")]
    [InlineData("legacy")]
    [InlineData("profile")]
    public void EgarchCompletedBoundedResultRetainsSeriesAndSummaryAfterLaterRequest(string next)
    {
        var e = (CoreEgarchIndicator)Create(2, 50, 20);
        var bars = Bars(181);
        bars[75] = bars[75] with { Open = 0m, High = 0m, Low = 0m, Close = 0m };
        var first = e.CalculateBounded(bars, default);
        Assert.True(first.IsSuccessful, first.ErrorMessage);
        var original = first.MainValues.ToArray();
        var summary = CheckSummary(first, 7);
        var names = first.SeriesNames.ToArray();
        Assert.Equal(181, original.Length);
        Assert.Equal(0.953991858639558m, original[75]);

        switch (next)
        {
            case "refits":
                e.RefitInterval = 1; // 130 scheduled fits (cap 128).
                Assert.Throws<ArgumentOutOfRangeException>(() => e.CalculateBounded(new ProbeBars(181), default));
                Assert.Empty(e.Values);
                break;
            case "bars":
                Assert.Throws<ArgumentOutOfRangeException>(() => e.CalculateBounded(new ProbeBars(2501), default));
                Assert.Empty(e.Values);
                break;
            case "cancel-before":
                Assert.ThrowsAny<OperationCanceledException>(() => e.CalculateBounded(bars, new CancellationToken(true)));
                Assert.Empty(e.Values);
                break;
            case "cancel-during":
                using (var cts = new CancellationTokenSource())
                {
                    var duringInput = new ProbeBars(bars.Length, i =>
                    {
                        if (i == 12) cts.Cancel();
                        return bars[i];
                    });
                    Assert.ThrowsAny<OperationCanceledException>(() => e.CalculateBounded(duringInput, cts.Token));
                    Assert.Empty(e.Values);
                }
                break;
            case "later-success":
                var second = e.CalculateBounded(bars[..53], default);
                Assert.True(second.IsSuccessful, second.ErrorMessage);
                Assert.Equal(53, second.Count);
                CheckSummary(second, 1);
                break;
            case "legacy":
                var legacy = e.Calculate(Legacy(bars[..53]));
                Assert.True(legacy.IsSuccessful, legacy.ErrorMessage);
                Assert.Equal(53, legacy.Count);
                Assert.Same(e.Values, legacy.MainValues);
                break;
            case "profile":
                var profile = e.CalculateWithProfile(Legacy(bars[..53]), EgarchProfile(2));
                Assert.True(profile.IsSuccessful, profile.ErrorMessage);
                Assert.Equal(53, profile.Count);
                Assert.Same(e.Values, profile.MainValues);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(next));
        }

        void AssertRetained()
        {
            Assert.Equal(181, first.Count);
            Assert.Equal(original, first.MainValues);
            Assert.Equal(names, first.SeriesNames);
            Assert.Equal(summary, Assert.IsType<EgarchRunSummary>(first.CustomData));
            Assert.NotSame(e.Values, first.MainValues);
        }

        AssertRetained();
        e.RefitInterval = 20;
        Assert.True(e.CalculateBounded(bars[..52], default).IsSuccessful);
        AssertRetained();
        Assert.True(e.Calculate(Legacy(bars[..54])).IsSuccessful);
        AssertRetained();
        if (first.MainValues is IList<decimal?> collection)
        {
            Assert.True(collection.IsReadOnly);
            Assert.Throws<NotSupportedException>(() => collection[75] = 0m);
        }
    }


    private sealed class ProbeBars(int count, Func<int, CandleData>? read = null) : IReadOnlyList<CandleData>
    {
        public int Count => count;
        public CandleData this[int index] => read is null ? throw new InvalidOperationException("Preflight read a bar.") : read(index);
        public IEnumerator<CandleData> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
