using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Drawing;

public sealed class SsaCalculatedValueRowsTests
{
    [Fact]
    public void GuardedRowsAndStatusPreserveKeysAndLegacyValidFormatting()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.Equal(SsaCalculatedValueRows.Separability(87.62), SsaCalculatedValueRows.GuardedSeparability(87.62));
            Assert.Equal(SsaCalculatedValueRows.Stability(0.5, true), SsaCalculatedValueRows.GuardedStability(0.5, true));
            foreach (double x in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            {
                foreach (var row in new[] { SsaCalculatedValueRows.GuardedSeparability(x), SsaCalculatedValueRows.GuardedStability(x, false) })
                {
                    Assert.Null(row.NumericValue);
                    Assert.Equal("-", row.FormattedText);
                    Assert.Equal(IndicatorColor.Gray, row.Color);
                }
            }
            Assert.Equal("Causal=N, Warmup=N, Valid=Y", HilbertPolarCalculatedValueRows.Status(false, false, true).FormattedText);
            Assert.Equal("Causal=Y, Warmup=Y, Valid=N", HilbertPolarCalculatedValueRows.Status(true, true, false).FormattedText);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void HilbertPairUsesOriginalIndexAndMatchesEveryPrefix()
    {
        decimal?[] input = Enumerable.Range(0, 120).Select(i => (decimal?)(100m + (decimal)Math.Sin(i * 0.3) * 6m)).ToArray();
        var factory = IndicatorFactory.Default;
        var indicator = factory.Create(IndicatorType.HilbertTransform)!;
        var result = indicator.CalculateSeries(input);
        var snapshot = Assert.IsType<HilbertPolarSnapshot>(result.CustomData);
        Assert.Equal(119, snapshot.FinalIndex);
        var h = HilbertDecompositionEngine.Decompose(input.Select(x => x!.Value).ToArray(),
            new HilbertDecompositionParameters());
        var p = PolarCoordinateDecompositionEngine.Decompose(h);
        for (int n = 51; n <= input.Length; n++)
        {
            var prefix = factory.Create(IndicatorType.HilbertTransform)!.CalculateSeries(input[..n]);
            var pair = Assert.IsType<HilbertPolarSnapshot>(prefix.CustomData);
            Assert.Equal(n - 1, pair.FinalIndex);
            Assert.Equal(h[n - 1], pair.Hilbert);
            Assert.Equal(p[n - 1], pair.Polar);
            foreach (var name in result.SeriesNamesList)
                Assert.Equal(result.GetSeries(name).Take(n), prefix.GetSeries(name));
        }
        Assert.Null(indicator.CalculateSeries(Array.Empty<decimal?>()).CustomData);
        Assert.Null(indicator.CalculateSeries(input[..50]).CustomData);
        input[^1] = null;
        Assert.Null(indicator.CalculateSeries(input).CustomData);
        input[^1] = 100m;
        input[^10] = null;
        Assert.Null(indicator.CalculateSeries(input).CustomData);
        Assert.Equal(119, snapshot.FinalIndex); // later calls cannot mutate the immutable pair
    }

    [Fact]
    public void HilbertRowValidityWarmupAndFormatting()
    {
        decimal[] series = Enumerable.Range(0, 110).Select(i => 100m + (decimal)Math.Sin(i * 0.3) * 6m).ToArray();
        var h = HilbertDecompositionEngine.Decompose(series, new HilbertDecompositionParameters());
        var p = PolarCoordinateDecompositionEngine.Decompose(h);
        var rows = new List<DrawingCalculatedValue>();
        HilbertPolarCalculatedValueRows.AppendSnapshot(h[109], p[109], rows);
        Assert.Equal(new[] { "Hilbert Period", "Hilbert Phase", "Hilbert Cycle Angular Frequency", "Status Flags" }, rows.Select(r => r.Key));
        Assert.Null(rows[^1].NumericValue);
        Assert.All(rows.Take(3), r => Assert.Equal(IndicatorColor.Gray, r.Color));
        rows.Clear();
        HilbertPolarCalculatedValueRows.AppendSnapshot(h[109] with { IsWarmup = true }, p[109], rows);
        Assert.All(rows.Take(3), r => { Assert.Null(r.NumericValue); Assert.Equal("-", r.FormattedText); });
        Assert.Equal("Causal=Y, Warmup=Y, Valid=N", rows[^1].FormattedText);
        rows.Clear();
        HilbertPolarCalculatedValueRows.AppendSnapshot(h[109] with { PhaseDeg = double.NaN, IsValid = true },
            p[109] with { InstantaneousPeriod = 0m, CycleAngularFrequency = double.PositiveInfinity, IsCycleFrequencyValid = true, IsPhaseValid = true }, rows);
        Assert.All(rows.Take(3), r => Assert.Null(r.NumericValue));
        Assert.Equal("Causal=Y, Warmup=N, Valid=N", rows[^1].FormattedText);
        Assert.Throws<ArgumentNullException>(() => HilbertPolarCalculatedValueRows.AppendSnapshot(h[109], p[109], null!));
    }

    private sealed class FixedSource(IReadOnlyList<CandleData> rows) : IDataService
    {
        public int Loads { get; private set; }
        public Task<IReadOnlyList<CandleData>> LoadCandlesAsync(string symbol, TimeFrame timeFrame, int count = 100)
        {
            Loads++;
            Assert.Equal(TimeFrame.D1, timeFrame);
            return Task.FromResult(rows);
        }
    }

    [Theory]
    [InlineData(TimeFrame.W1, 2024, 1, 5, true)]
    [InlineData(TimeFrame.W1, 2024, 1, 6, true)]
    [InlineData(TimeFrame.W1, 2024, 1, 7, false)]
    [InlineData(TimeFrame.MN1, 2024, 1, 30, true)]
    [InlineData(TimeFrame.MN1, 2024, 1, 31, false)]
    public async Task SourceCutoffIsFromSameAggregateOnColdWarmAndLegacyFirstLoads(TimeFrame frame, int y, int m, int d, bool partial)
    {
        DateTime cutoff = new(y, m, d);
        var daily = Enumerable.Range(0, 80).Select(i => new CandleData(cutoff.AddDays(i - 79), 100 + i, 101 + i, 99 + i, 100 + i, i)).ToArray();
        var expected = TimeFrameAggregator.AggregateToPeriodStart(daily, frame);
        foreach (var source in new[] { daily, daily.Reverse().ToArray() })
        {
            var loader = new FixedSource(source);
            var manager = new TimeFrameManager(loader);
            var legacy = await manager.GetCandlesAsync("TEST", frame, 0);
            Assert.Equal(expected, legacy);
            var batch = await manager.GetCandlesWithSourceCutoffAsync("TEST", frame, 1, CancellationToken.None);
            Assert.Equal(cutoff, batch.LastSourceDailyTimestamp);
            Assert.Equal(expected[^1], Assert.Single(batch.Candles));
            Assert.Equal(partial, TimeFrameAggregator.IsPartialPeriod(batch.Candles[^1].Timestamp, frame,
                TimeFrameAggregator.ReferenceDate(batch.LastSourceDailyTimestamp!.Value, null)));
            Assert.Equal(1, loader.Loads);
            manager.InvalidateCache("TEST");
            batch = await manager.GetCandlesWithSourceCutoffAsync("TEST", frame, 0, CancellationToken.None);
            Assert.Equal(expected, batch.Candles);
            Assert.Equal(cutoff, batch.LastSourceDailyTimestamp);
            Assert.Equal(2, loader.Loads);
        }
    }
}

[Collection("LargeBufferPoolSerial")]
public sealed class SsaResidualPoolTests
{
    [Theory]
    [InlineData(8192, false)]
    [InlineData(8193, true)]
    public void DetrendedResidualUsesMatchingPoolAndPreservesClassification(int n, bool large)
    {
        var samples = Enumerable.Range(0, n).Select(i => (double)(i % 17)).ToList();
        Check(true);
        samples[^1] = double.NaN;
        Check(false);
        samples = Enumerable.Repeat(0.0, n).ToList();
        Check(false);

        void Check(bool expected)
        {
            foreach (var mode in Enum.GetValues<SsaDetrendMode>())
            {
                var before = LargeBufferPool<double>.GetSnapshot();
                Assert.Equal(expected, SsaCalculatedValueRows.HasNondegenerateResidual(samples, mode));
                Assert.Equal(before with
                {
                    SharedRents = before.SharedRents + (large ? 0 : 1), SharedReturns = before.SharedReturns + (large ? 0 : 1),
                    LargeRents = before.LargeRents + (large ? 1 : 0), LargeReturns = before.LargeReturns + (large ? 1 : 0)
                }, LargeBufferPool<double>.GetSnapshot());
            }
        }
    }
}
