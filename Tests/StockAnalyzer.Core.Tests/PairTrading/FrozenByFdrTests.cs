#nullable enable

using System;
using System.Threading;
using StockAnalyzer.Core.MathUtils.PairTrading;
using StockAnalyzer.Core.Models.PairTrading;
using Xunit;

namespace StockAnalyzer.Core.Tests.PairTrading;

public sealed class FrozenByFdrTests
{
    [Fact]
    public void UsesFrozenFamilyNotValidSubsetAndDoesNotFillMissingHypotheses()
    {
        var a = PairCanonicalKey.Create("AAA", "BBB");
        var b = PairCanonicalKey.Create("AAA", "CCC");
        BhFdrInput[] input = [new(b, 0.02), new(a, 0.01)];
        BhFdrResultItem[] by = FrozenByFdrKernel.Apply(3, input, 0.05);
        BhFdrResultItem[] bh = BhFdrKernel.Apply(input, 0.05);
        // Exact rational oracle: H3 = 11/6, min(3 H3 * .01, 3 H3 * .02/2) = 0.055.
        Assert.Equal(11.0 / 6.0, FrozenByFdrKernel.HarmonicFactor(3), 14);
        Assert.Equal(2, by.Length);
        Assert.Equal(a, by[0].Pair);
        Assert.Equal(b, by[1].Pair);
        Assert.Equal(0.055, by[0].AdjustedQValue, 14);
        Assert.Equal(0.055, by[1].AdjustedQValue, 14);
        Assert.False(by[0].IsSignificant);
        Assert.True(bh[0].IsSignificant);
        Assert.Equal(0.02, bh[0].AdjustedQValue, 14);
    }

    [Fact]
    public void AppliesInclusiveBoundaryAndSortsExactTiesByCanonicalId()
    {
        var a = PairCanonicalKey.Create("AAA", "BBB");
        var b = PairCanonicalKey.Create("AAA", "CCC");
        // H2 = 1.5. Rank 2 after the suffix minimum gives q = 3*p/2 = 0.375.
        BhFdrInput[] values = [new(b, 0.25), new(a, 0.25)];
        BhFdrResultItem[] by = FrozenByFdrKernel.Apply(2, values, 0.375);
        Assert.Equal(a, by[0].Pair);
        Assert.Equal(b, by[1].Pair);
        Assert.Equal(1, by[0].Rank);
        Assert.Equal(2, by[1].Rank);
        Assert.Equal(0.375, by[0].AdjustedQValue);
        Assert.All(by, item => Assert.True(item.IsSignificant));
        Assert.All(FrozenByFdrKernel.Apply(2, values, Math.BitDecrement(0.375)), item => Assert.False(item.IsSignificant));
        Assert.Equal(by, FrozenByFdrKernel.Apply(2, [values[1], values[0]], 0.375));
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void UsesExactBinaryInputsAtTheInclusiveByBoundary(int pUlpOffset, bool expected)
    {
        // H7 = 363/140. For rank 1 the exact factor is 363/20, and both inputs are binary-exact.
        const double cutoff = 20.0 / 8192.0;
        const double alpha = 363.0 / 8192.0;
        double p = pUlpOffset < 0 ? Math.BitDecrement(cutoff)
            : pUlpOffset > 0 ? Math.BitIncrement(cutoff) : cutoff;
        var pair = PairCanonicalKey.Create("AAA", "BBB");

        BhFdrResultItem item = Assert.Single(FrozenByFdrKernel.Apply(7, [new(pair, p)], alpha));

        Assert.Equal(expected, item.IsSignificant);
        if (pUlpOffset == 0)
        {
            Assert.Equal(alpha, item.AdjustedQValue);
        }
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public void TheLastQualifyingRankControlsTheEntireSuffixMinimum(int secondUlpOffset, bool expected)
    {
        // Rank 1 exceeds alpha on its own. The exact inclusive rank 2 cutoff is 40/8192.
        const double cutoff = 40.0 / 8192.0;
        const double alpha = 363.0 / 8192.0;
        double p2 = secondUlpOffset < 0 ? Math.BitDecrement(cutoff)
            : secondUlpOffset > 0 ? Math.BitIncrement(cutoff) : cutoff;
        var a = PairCanonicalKey.Create("AAA", "BBB");
        var b = PairCanonicalKey.Create("AAA", "CCC");

        BhFdrResultItem[] by = FrozenByFdrKernel.Apply(7, [new(b, p2), new(a, 30.0 / 8192.0)], alpha);

        Assert.Equal(a, by[0].Pair);
        Assert.Equal(b, by[1].Pair);
        Assert.Equal(by[0].AdjustedQValue, by[1].AdjustedQValue);
        Assert.All(by, item => Assert.Equal(expected, item.IsSignificant));
        if (secondUlpOffset == 0)
        {
            Assert.Equal(alpha, by[0].AdjustedQValue);
        }
    }

    [Fact]
    public void AcceptsExactSubnormalEqualityButNotAnUnrepresentablySmallCutoff()
    {
        var pair = PairCanonicalKey.Create("AAA", "BBB");
        Assert.True(Assert.Single(FrozenByFdrKernel.Apply(1, [new(pair, double.Epsilon)], double.Epsilon)).IsSignificant);
        Assert.False(Assert.Single(FrozenByFdrKernel.Apply(2, [new(pair, double.Epsilon)], double.Epsilon)).IsSignificant);
        Assert.True(Assert.Single(FrozenByFdrKernel.Apply(2, [new(pair, 0.0)], double.Epsilon)).IsSignificant);
    }

    [Fact]
    public void HandlesEmptyFamiliesValidEndpointsAndFamilySizeOracle()
    {
        var a = PairCanonicalKey.Create("AAA", "BBB");
        var b = PairCanonicalKey.Create("AAA", "CCC");
        Assert.Empty(FrozenByFdrKernel.Apply(0, [], 0.05));
        Assert.Empty(FrozenByFdrKernel.Apply(3, [], 0.05));
        Assert.Equal(0.0, FrozenByFdrKernel.HarmonicFactor(0));
        Assert.Equal(7.688319895613253, FrozenByFdrKernel.HarmonicFactor(1225), 14);
        BhFdrResultItem[] endpoints = FrozenByFdrKernel.Apply(3, [new(a, 0.0), new(b, 1.0)], 0.05);
        Assert.Equal(0.0, endpoints[0].AdjustedQValue);
        Assert.Equal(1.0, endpoints[1].AdjustedQValue);
        Assert.Throws<ArgumentOutOfRangeException>(() => FrozenByFdrKernel.Apply(0, [new(a, 0.1)], 0.05));
        Assert.Throws<ArgumentException>(() => FrozenByFdrKernel.Apply(2, [new(a, 0.1), new(a, 0.2)], 0.05));
    }

    [Fact]
    public void CancelledFinalizationDoesNotProduceAReportOrScores()
    {
        using var source = new CancellationTokenSource();
        source.Cancel();
        var pair = PairCanonicalKey.Create("AAA", "BBB");

        Assert.Throws<OperationCanceledException>(
            () => FrozenByFdrKernel.Apply(7, [new(pair, 20.0 / 8192.0)], 363.0 / 8192.0, source.Token));
        Assert.Throws<OperationCanceledException>(() => FrozenByFdrKernel.Apply(7, [], 0.05, source.Token));
        Assert.Throws<OperationCanceledException>(() => FrozenByFdrKernel.HarmonicFactor(7, source.Token));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-0.01)]
    [InlineData(1.01)]
    public void NeverRanksInvalidPValues(double invalid)
    {
        var pair = PairCanonicalKey.Create("AAA", "BBB");
        Assert.Throws<ArgumentException>(() => FrozenByFdrKernel.Apply(2, [new(pair, invalid)], 0.05));
    }
}
