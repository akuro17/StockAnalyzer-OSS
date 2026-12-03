using System;
using System.Collections.Generic;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Drawing.Objects;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Drawing;

public sealed class SsaProjectionLargeWindowTests
{
    [Fact]
    public void SsaProjectionObject_LargeWindowAndHighComponentRank_CompletesWithoutStackOverflow()
    {
        int barCount = MathBufferLimits.StackAllocThreshold + 300; // 812 bars (> StackAllocThreshold 512)
        var candles = new List<CoreCandleData>(barCount);
        var start = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < barCount; i++)
        {
            decimal price = 100m + (decimal)(10.0 * Math.Sin(i * 0.1) + 0.05 * i);
            candles.Add(new CoreCandleData(
                start.AddDays(i),
                price,
                price + 1m,
                price - 1m,
                price,
                1000L));
        }

        var obj = new SsaProjectionObject
        {
            EmbeddingDimension = 40,
            NumComponents = 28 // r * r = 784 > StackAllocThreshold (512)
        };
        obj.Points.Add(new ChartPoint(candles[0].Timestamp, 100m));
        obj.Points.Add(new ChartPoint(candles[^1].Timestamp, 140m));

        obj.Recalculate(candles);

        Assert.NotNull(obj.ProjectedPath);
        Assert.NotEmpty(obj.ProjectedPath);
        Assert.True(double.IsFinite(obj.SeparabilityScore));
        Assert.Equal(barCount, obj.SampleCount);
    }
}
