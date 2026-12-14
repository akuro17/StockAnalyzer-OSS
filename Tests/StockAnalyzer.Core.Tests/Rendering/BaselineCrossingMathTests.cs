using StockAnalyzer.Core.Rendering;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public class BaselineCrossingMathTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(1_000_000_000_000_000, true)]
    [InlineData(-1_000_000_000_000_000, true)]
    [InlineData(1_000_000_000_000_001, false)]
    [InlineData(-1_000_000_000_000_001, false)]
    public void IsWithinBaselineRange_ChecksInclusiveBounds(decimal baseline, bool expected)
    {
        Assert.Equal(expected, BaselineCrossingMath.IsWithinBaselineRange(baseline));
    }

    [Theory]
    [InlineData(90, 110, 100, 0.5)]
    [InlineData(110, 90, 100, 0.5)]
    [InlineData(95, 115, 100, 0.25)]
    [InlineData(103, 99, 100, 0.75)]
    public void TryComputeCrossingT_StrictOppositeSides_ReturnsExactInterpolationFactor(
        decimal v0, decimal v1, decimal baseline, decimal expectedT)
    {
        bool crossed = BaselineCrossingMath.TryComputeCrossingT(v0, v1, baseline, out decimal t);

        Assert.True(crossed);
        Assert.Equal(expectedT, t);
    }

    [Theory]
    [InlineData(100, 110, 100)]
    [InlineData(110, 100, 100)]
    [InlineData(100, 100, 100)]
    [InlineData(105, 120, 100)]
    [InlineData(80, 95, 100)]
    public void TryComputeCrossingT_SameSideOrTouchingBaseline_ReturnsFalse(decimal v0, decimal v1, decimal baseline)
    {
        bool crossed = BaselineCrossingMath.TryComputeCrossingT(v0, v1, baseline, out decimal t);

        Assert.False(crossed);
        Assert.Equal(0m, t);
    }

    [Fact]
    public void TryComputeCrossingT_ExtremeMagnitudeOppositeSigns_ScalesWithoutOverflow()
    {
        bool maxToMin = BaselineCrossingMath.TryComputeCrossingT(decimal.MaxValue, decimal.MinValue, 0m, out decimal t1);
        Assert.True(maxToMin);
        Assert.Equal(0.5m, t1);

        bool minToMax = BaselineCrossingMath.TryComputeCrossingT(decimal.MinValue, decimal.MaxValue, 0m, out decimal t2);
        Assert.True(minToMax);
        Assert.Equal(0.5m, t2);
    }

    [Fact]
    public void TryComputeCrossingT_ExtremeMagnitudeRatios_ReturnsTrueWithinUnitInterval()
    {
        bool smallToLarge = BaselineCrossingMath.TryComputeCrossingT(1e-28m, -1_000_000m, 0m, out decimal t1);
        Assert.True(smallToLarge);
        Assert.InRange(t1, 0m, 1m);

        bool largeToSmall = BaselineCrossingMath.TryComputeCrossingT(1_000_000m, -1e-28m, 0m, out decimal t2);
        Assert.True(largeToSmall);
        Assert.InRange(t2, 0m, 1m);
    }
}
