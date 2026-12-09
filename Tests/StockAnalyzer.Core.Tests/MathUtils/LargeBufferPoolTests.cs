using System;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils;

public sealed class LargeBufferPoolTests
{
    [Fact]
    public void RentAndReturn_RoutesByThresholdAndUpdatesTelemetry()
    {
        var before = LargeBufferPool<decimal>.GetSnapshot();

        decimal[] small = LargeBufferPool<decimal>.Rent(4_096);
        decimal[] large = LargeBufferPool<decimal>.Rent(LargeBufferPool.LargeBufferThresholdElements + 1);

        var mid = LargeBufferPool<decimal>.GetSnapshot();
        Assert.True(mid.SharedRents >= before.SharedRents + 1);
        Assert.True(mid.LargeRents >= before.LargeRents + 1);
        Assert.True(mid.ActiveLargeLeases >= before.ActiveLargeLeases + 1);

        LargeBufferPool<decimal>.Return(small, clearArray: true);
        LargeBufferPool<decimal>.Return(large, clearArray: true);

        var after = LargeBufferPool<decimal>.GetSnapshot();
        Assert.True(after.SharedReturns >= before.SharedReturns + 1);
        Assert.True(after.LargeReturns >= before.LargeReturns + 1);
        Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
    }

    [Fact]
    public void DslArrayArena_ProfileExpandedAbove65536_RoutesThroughLargeBufferPoolAndReleasesOnDispose()
    {
        var before = LargeBufferPool<decimal>.GetSnapshot();

        using (var arena = new DslArrayArena(
            maxElements: 100_000,
            maxArrayLength: 100_000,
            expansionMode: DslExpansionMode.ProfileExpanded))
        {
            Assert.True(arena.TryAllocate(70_000, out _, out Span<decimal> slice));
            slice[0] = 42m;
            var active = LargeBufferPool<decimal>.GetSnapshot();
            Assert.True(active.LargeRents >= before.LargeRents + 1);
            Assert.True(active.ActiveLargeLeases >= before.ActiveLargeLeases + 1);
        }

        var after = LargeBufferPool<decimal>.GetSnapshot();
        Assert.True(after.LargeReturns >= before.LargeReturns + 1);
        Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
    }

    [Theory]
    [InlineData(1, 65_536)]   // byte: 85000/1 = 85000 -> capped power-of-2 65536
    [InlineData(4, 16_384)]   // int/float: 85000/4 = 21250 -> power-of-2 16384 (< 85KB LOH)
    [InlineData(8, 8_192)]    // double/long: 85000/8 = 10625 -> power-of-2 8192 (< 85KB LOH)
    [InlineData(16, 4_096)]   // decimal: 85000/16 = 5312 -> power-of-2 4096 (< 85KB LOH)
    public void GetThresholdElements_TracksLohByteThresholdAsExactPowerOfTwo(int elementBytes, int expectedThreshold)
    {
        Assert.Equal(expectedThreshold, LargeBufferPool.GetThresholdElements(elementBytes));
    }

    [Fact]
    public void RentAndReturn_SymmetricAtDecimalEffectiveThreshold_EvenWithBucketRounding()
    {
        int threshold = LargeBufferPool<decimal>.EffectiveThresholdElements;
        Assert.Equal(4_096, threshold);

        var before = LargeBufferPool<decimal>.GetSnapshot();

        decimal[] atThreshold = LargeBufferPool<decimal>.Rent(threshold);
        decimal[] aboveThreshold = LargeBufferPool<decimal>.Rent(threshold + 1);

        var mid = LargeBufferPool<decimal>.GetSnapshot();
        Assert.True(mid.SharedRents >= before.SharedRents + 1);
        Assert.True(mid.LargeRents >= before.LargeRents + 1);
        Assert.True(atThreshold.Length <= threshold);
        Assert.True(aboveThreshold.Length > threshold);

        LargeBufferPool<decimal>.Return(atThreshold, clearArray: false);
        LargeBufferPool<decimal>.Return(aboveThreshold, clearArray: false);

        var after = LargeBufferPool<decimal>.GetSnapshot();
        Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
    }
}
