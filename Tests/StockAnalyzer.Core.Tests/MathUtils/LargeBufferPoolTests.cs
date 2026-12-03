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
}
