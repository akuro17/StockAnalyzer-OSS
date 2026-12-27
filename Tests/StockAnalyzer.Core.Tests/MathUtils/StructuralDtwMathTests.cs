using System;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.MarketStructure;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils;

/// <summary>
/// Golden values below come from the former Python handler's algorithm (numpy/scipy) run on the same closed-form series with the same volatility
/// vector; only the volatility model (native EGARCH instead of arch) was changed by the port, and it is an input here.
/// </summary>
public class StructuralDtwMathTests
{
    private const int Length = 300;

    private static double[] Closes() => Enumerable.Range(0, Length)
        .Select(i => 100 + 5 * Math.Sin(2 * Math.PI * i / 24) + 0.02 * i + 1.5 * Math.Sin(2 * Math.PI * i / 7.3)).ToArray();

    private static double[] Volatility() => Enumerable.Range(0, Length).Select(i => 1.5 + 0.5 * Math.Sin(i / 9.0)).ToArray();

    private static double[] MidPrices(double[] closes) => closes.ToArray(); // (close + 0.5 + close - 0.5) / 2

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void Calculate_ReproducesTheReferenceImplementation(int warpingRadius)
    {
        var closes = Closes();

        var result = StructuralDtwMath.Calculate(closes, MidPrices(closes), Volatility(), topK: 5, threshold: 0.3, futureSteps: 20, warpingRadius);

        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.Equal(22, result.DominantPeriod);
        Assert.Equal(22, result.DtwWindow);
        Assert.Equal(1.7296, result.QueryVolatility);
        Assert.Equal(new[] { 110, 15, 230, 205, 135 }, result.Matches.Select(m => m.StartIndex));
        Assert.Equal(new[] { 131, 36, 251, 226, 156 }, result.Matches.Select(m => m.EndIndex));
        Assert.Equal(new[] { 0.0266, 0.2062, 0.2281, 0.2333, 0.2402 }, result.Matches.Select(m => m.Distance));
        Assert.Equal(new[] { 0.9737, 0.8137, 0.7961, 0.7919, 0.7865 }, result.Matches.Select(m => m.Probability));
        Assert.All(result.Matches, m => Assert.Equal(20, m.FuturePath.Count));
        Assert.Equal(new[] { -0.0263, -0.5512, -1.9818 }, result.Matches[0].FuturePath.Take(3));
        Assert.Equal(new[] { -2.301, -4.4767, -5.7567 }, result.Matches[2].FuturePath.Take(3));
    }

    [Fact]
    public void Calculate_TopKAndThreshold_LimitTheMatches()
    {
        var closes = Closes();

        var top2 = StructuralDtwMath.Calculate(closes, MidPrices(closes), Volatility(), 2, 0.3, 20, 3);
        var strict = StructuralDtwMath.Calculate(closes, MidPrices(closes), Volatility(), 5, 0.99, 20, 3);
        var none = StructuralDtwMath.Calculate(closes, MidPrices(closes), Volatility(), 0, 0.3, 20, 3);

        Assert.Equal(new[] { 110, 15 }, top2.Matches.Select(m => m.StartIndex));
        Assert.Empty(strict.Matches);
        Assert.Empty(none.Matches);
    }

    [Fact]
    public void Calculate_MatchesAreSortedAndStayBeforeTheQueryWithRoomForTheFuture()
    {
        var closes = Closes();

        var result = StructuralDtwMath.Calculate(closes, MidPrices(closes), Volatility(), 50, 0.0, 20, 3);

        Assert.True(result.Matches.Count > 5);
        Assert.Equal(result.Matches.Select(m => m.Distance).OrderBy(d => d), result.Matches.Select(m => m.Distance));
        int queryStart = Length - result.DtwWindow;
        Assert.All(result.Matches, m => Assert.True(m.EndIndex + 20 < queryStart));
        Assert.All(result.Matches, m => Assert.InRange(m.Probability, 0.0, 1.0));
    }

    [Fact]
    public void Calculate_FlatHistory_ReturnsNoMatchesWithoutFailing()
    {
        var flat = Enumerable.Repeat(100.0, Length).ToArray();

        var result = StructuralDtwMath.Calculate(flat, flat, Volatility(), 5, 0.3, 20, 3);

        Assert.True(result.IsSuccessful);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void Calculate_ShortHistoryOrMismatchedSeries_Fail()
    {
        var closes = Closes();

        var tooShort = StructuralDtwMath.Calculate(closes.AsSpan(0, 59), closes.AsSpan(0, 59), Volatility().AsSpan(0, 59), 5, 0.3, 20, 3);
        var mismatched = StructuralDtwMath.Calculate(closes, closes, Volatility().AsSpan(0, 100), 5, 0.3, 20, 3);

        Assert.False(tooShort.IsSuccessful);
        Assert.Contains("Insufficient data", tooShort.ErrorMessage);
        Assert.False(mismatched.IsSuccessful);
    }

    [Fact]
    public void EstimateDominantPeriod_ReproducesTheReferenceImplementation()
    {
        var sine = Enumerable.Range(0, Length).Select(i => 100 + 5 * Math.Sin(2 * Math.PI * i / 24)).ToArray();

        Assert.Equal(19, StructuralDtwMath.EstimateDominantPeriod(sine));
        Assert.Equal(22, StructuralDtwMath.EstimateDominantPeriod(Closes()));
    }

    [Fact]
    public void EstimateDominantPeriod_IsClampedToTheAllowedRange()
    {
        var fastAlternation = Enumerable.Range(0, Length).Select(i => i % 2 == 0 ? 101.0 : 99.0).ToArray();

        int period = StructuralDtwMath.EstimateDominantPeriod(fastAlternation);

        Assert.InRange(period, IndicatorDefaultConstants.StructuralDtwMinDominantPeriod, Length / IndicatorDefaultConstants.StructuralDtwMaxDominantPeriodDivisor);
    }

    [Fact]
    public void EstimateDominantPeriod_TooFewPrices_Throws()
    {
        Assert.Throws<ArgumentException>(() => StructuralDtwMath.EstimateDominantPeriod(new double[10]));
    }

    [Fact]
    public void RollingStdVolatility_ReproducesTheReferenceFallback()
    {
        var volatility = StructuralDtwMath.RollingStdVolatility(Closes());

        Assert.Equal(Length, volatility.Length);
        Assert.Equal(0.0, volatility[0]);
        Assert.Equal(volatility[0], volatility[1]);
        Assert.Equal(1.2354175093937505, volatility[50], 9);
        Assert.Equal(1.1883289232432706, volatility[299], 9);
    }

    private static void AssertSameResult(StructuralDtwResult expected, StructuralDtwResult actual)
    {
        Assert.Equal(expected.IsSuccessful, actual.IsSuccessful);
        Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
        Assert.Equal(expected.DominantPeriod, actual.DominantPeriod);
        Assert.Equal(expected.DtwWindow, actual.DtwWindow);
        Assert.Equal(expected.QueryVolatility, actual.QueryVolatility);
        Assert.Equal(expected.Matches.Count, actual.Matches.Count);
        for (int i = 0; i < expected.Matches.Count; i++)
        {
            var a = expected.Matches[i];
            var b = actual.Matches[i];
            Assert.Equal(a.StartIndex, b.StartIndex);
            Assert.Equal(a.EndIndex, b.EndIndex);
            Assert.Equal(a.Distance, b.Distance);
            Assert.Equal(a.Probability, b.Probability);
            Assert.Equal(a.FuturePath, b.FuturePath);
        }
    }

    [Theory]
    [InlineData(300, -1)]
    [InlineData(300, 0)]
    [InlineData(300, 3)]
    [InlineData(1501, -1)]
    [InlineData(1501, 0)]
    [InlineData(1501, 3)]
    public void CalculateBoundedUsesActualPerCandidateWindowNotHistorySquare(int count, int radius)
    {
        var closes = Enumerable.Range(0, count)
            .Select(i => 100 + 5 * Math.Sin(2 * Math.PI * i / 24) + 0.02 * i + 1.5 * Math.Sin(2 * Math.PI * i / 7.3)).ToArray();
        var mid = MidPrices(closes);
        var volatility = Enumerable.Range(0, count).Select(i => 1.5 + .5 * Math.Sin(i / 9d)).ToArray();
        var original = closes.ToArray();
        var old = StructuralDtwMath.Calculate(closes, mid, volatility, 5, .3, 20, radius);
        var bounded = StructuralDtwMath.CalculateBounded(closes, mid, volatility, 5, .3, 20, radius, default);
        Assert.True(old.IsSuccessful);
        Assert.NotEmpty(old.Matches);
        Assert.True((long)old.DtwWindow * old.DtwWindow <= MathBufferLimits.DtwMaxMatrixCells);
        if (count > 1000) Assert.True((long)count * count > MathBufferLimits.DtwMaxMatrixCells);
        AssertSameResult(old, bounded);
        Assert.Equal(original, closes);
    }

    [Fact]
    public void CalculateBoundedPreservesShapeFailuresAndLegacyNegativeRadius()
    {
        var closes = Closes();
        var vol = Volatility();
        AssertSameResult(StructuralDtwMath.Calculate(closes[..59], closes[..59], vol[..59], 5, .3, 20, -2),
            StructuralDtwMath.CalculateBounded(closes[..59], closes[..59], vol[..59], 5, .3, 20, -2, default));
        AssertSameResult(StructuralDtwMath.Calculate(closes, closes[..1], vol, 5, .3, 20, 3),
            StructuralDtwMath.CalculateBounded(closes, closes[..1], vol, 5, .3, 20, 3, default));
        AssertSameResult(StructuralDtwMath.Calculate(default, default, default, 5, .3, 20, 3),
            StructuralDtwMath.CalculateBounded(default, default, default, 5, .3, 20, 3, default));
        Assert.Throws<ArgumentException>(() => StructuralDtwMath.CalculateBounded(closes, closes, vol, 5, .3, 20, -2, default));
        AssertSameResult(StructuralDtwMath.Calculate(closes, closes, vol, 5, .3, 20, -1),
            StructuralDtwMath.Calculate(closes, closes, vol, 5, .3, 20, -2));
        var flat = Enumerable.Repeat(100d, Length).ToArray();
        AssertSameResult(StructuralDtwMath.Calculate(flat, flat, vol, 5, .3, 20, 3),
            StructuralDtwMath.CalculateBounded(flat, flat, vol, 5, .3, 20, 3, default));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void CalculateBoundedPreservesStructuralNaNClassificationOnEveryInput(double invalid)
    {
        var closes = Closes();
        var mid = MidPrices(closes);
        var vol = Volatility();
        // In each case the invalid coordinate becomes missing on the same timeline, not a truncated history.
        foreach (int index in new[] { 8, 132, 299 })
        {
            var nanCloses = closes.ToArray(); nanCloses[index] = double.NaN;
            var nanMid = mid.ToArray(); nanMid[index] = double.NaN;
            var nanVol = vol.ToArray(); nanVol[index] = double.NaN;
            var badCloses = closes.ToArray(); badCloses[index] = invalid;
            var badMid = mid.ToArray(); badMid[index] = invalid;
            var badVol = vol.ToArray(); badVol[index] = invalid;

            AssertSameResult(StructuralDtwMath.Calculate(nanCloses, mid, vol, 50, 0, 20, 3),
                StructuralDtwMath.CalculateBounded(badCloses, mid, vol, 50, 0, 20, 3, default));
            AssertSameResult(StructuralDtwMath.Calculate(closes, nanMid, vol, 50, 0, 20, 3),
                StructuralDtwMath.CalculateBounded(closes, badMid, vol, 50, 0, 20, 3, default));
            AssertSameResult(StructuralDtwMath.Calculate(closes, mid, nanVol, 50, 0, 20, 3),
                StructuralDtwMath.CalculateBounded(closes, mid, badVol, 50, 0, 20, 3, default));
            Assert.Equal(invalid, badCloses[index]);
            Assert.Equal(invalid, badMid[index]);
            Assert.Equal(invalid, badVol[index]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CalculateBoundedPropagatesCancellationOnSearchRequest(bool infinityInput)
    {
        using var cts = new CancellationTokenSource();
        var closes = Closes();
        var vol = Volatility();
        Assert.ThrowsAny<OperationCanceledException>(() => StructuralDtwMath.CalculateBounded(closes, closes, vol, 5, .3, 20, 3, new CancellationToken(true)));

        var longCloses = Enumerable.Range(0, 200_000)
            .Select(i => 100 + 5 * Math.Sin(2 * Math.PI * i / 24)).ToArray();
        var longVol = Enumerable.Repeat(2d, longCloses.Length).ToArray();
        if (infinityInput)
        {
            longCloses[0] = double.PositiveInfinity;
            longVol[0] = double.NegativeInfinity;
        }
        using var ready = new ManualResetEventSlim();
        var pending = Task.Run(() =>
        {
            ready.Set();
            return StructuralDtwMath.CalculateBounded(longCloses, longCloses, longVol, 100, 0, 20, -1, cts.Token);
        });
        Assert.True(ready.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(pending.IsCompleted);
        cts.Cancel();
        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(cts.Token, ex.CancellationToken);
        AssertSameResult(StructuralDtwMath.Calculate(closes, closes, vol, 5, .3, 20, 3),
            StructuralDtwMath.CalculateBounded(closes, closes, vol, 5, .3, 20, 3, default));
    }

    [Theory]
    [InlineData(16384, true)]
    [InlineData(200003, false)]
    public void CalculateBoundedInfinityClassificationDoesNotAllocateHistoryScratch(int count, bool visitCandidates)
    {
        var closes = Enumerable.Range(0, count)
            .Select(i => visitCandidates ? 100 + 5 * Math.Sin(.13 * i) : 100d).ToArray();
        var mid = Enumerable.Repeat(100d, count).ToArray();
        var vol = Enumerable.Repeat(2d, count).ToArray();
        var nanCloses = closes.ToArray(); nanCloses[0] = double.NaN;
        var nanVol = vol.ToArray(); nanVol[0] = double.NaN;
        var infCloses = closes.ToArray(); infCloses[0] = double.PositiveInfinity;
        var infVol = vol.ToArray(); infVol[0] = double.NegativeInfinity;
        int futureSteps = visitCandidates ? 20 : count;

        // A threshold above one guarantees no result-path allocation while the first fixture still visits
        // candidates. The second fixture performs no candidate matrix work, isolating history scratch.
        const double noMatchesThreshold = 2;
        StructuralDtwResult Run(double[] c, double[] v) =>
            StructuralDtwMath.CalculateBounded(c, mid, v, 5, noMatchesThreshold, futureSteps, 3, default);

        var expected = StructuralDtwMath.Calculate(nanCloses, mid, nanVol, 5, noMatchesThreshold, futureSteps, 3);
        Assert.True(expected.IsSuccessful);
        Assert.Empty(expected.Matches);
        Assert.Equal(102, expected.DtwWindow);
        AssertSameResult(expected, Run(closes, vol));
        AssertSameResult(expected, Run(nanCloses, nanVol));
        AssertSameResult(expected, Run(infCloses, infVol));

        // Measure repeated calls on this thread after warming; minimum excludes one-time JIT/event startup.
        long Measure(double[] c, double[] v)
        {
            long minimum = long.MaxValue;
            for (int repeat = 0; repeat < 3; repeat++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                var result = Run(c, v);
                minimum = Math.Min(minimum, GC.GetAllocatedBytesForCurrentThread() - before);
                AssertSameResult(expected, result);
            }
            return minimum;
        }

        using var watched = new HistoryRentWatcher(count);
        long finiteBytes = Measure(closes, vol);
        long missingBytes = Measure(nanCloses, nanVol);
        long infinityBytes = Measure(infCloses, infVol);
        Assert.Equal(finiteBytes, missingBytes);
        Assert.True(missingBytes == infinityBytes,
            $"N={count}, finite={finiteBytes} B, NaN={missingBytes} B, infinity={infinityBytes} B.");
        Assert.Equal(0, watched.HistoryRents);
        Assert.ThrowsAny<OperationCanceledException>(() => StructuralDtwMath.CalculateBounded(
            infCloses, mid, infVol, 5, noMatchesThreshold, futureSteps, 3, new CancellationToken(true)));
        Assert.Equal(0, watched.HistoryRents);
        AssertSameResult(expected, Run(infCloses, infVol));
        Assert.Equal(double.PositiveInfinity, infCloses[0]);
        Assert.Equal(double.NegativeInfinity, infVol[0]);
    }

    private sealed class HistoryRentWatcher : EventListener
    {
        private readonly int _thread;
        private readonly int _historyLength;
        public int HistoryRents { get; private set; }

        public HistoryRentWatcher(int historyLength)
        {
            _thread = Environment.CurrentManagedThreadId;
            _historyLength = historyLength;
        }

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == "System.Buffers.ArrayPoolEventSource") EnableEvents(eventSource, EventLevel.Verbose);
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (_historyLength > 0 && Environment.CurrentManagedThreadId == _thread && e.EventName == "BufferRented"
                && e.Payload is { Count: >= 2 } && e.Payload[1] is int size && size >= _historyLength)
            {
                HistoryRents++;
            }
        }
    }



}
