using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Utilities;
using Xunit;
using static StockAnalyzer.Core.Tests.BlockChart.BlockChartTestData;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// The reversal threshold of <see cref="StandardThreeLineBreakStrategy.ShouldReverse"/> is computed by the one definition shared with the Data tab and the chart
/// (<c>ThreeLineBreakLevels</c>). The converter and the overlay engine depend on that rule, so its behaviour must not change by a single bit: the implementation as it was
/// before the threshold was shared is written out below as the oracle, and every result (the answer AND the threshold) has to equal it, with closes exactly at, just inside and
/// just outside the strict tolerance boundary.
/// </summary>
public class ThreeLineBreakReversalRuleParityTests
{
    private const decimal Tolerance = ChartConstants.ThreeLineBreakTrendThreshold;
    private const int BarCount = 260;
    private const decimal StartPrice = 100m;
    private const decimal Volatility = 2m;
    private const decimal FarAway = 1000m;

    /// <summary>The implementation of ShouldReverse before the threshold was shared (copied; do not edit).</summary>
    private static bool Oracle(decimal currentClose, IList<ThreeLineBreakBlock> blocks, bool currentTrendIsUp, int lineCount, decimal tolerance, out decimal threshold)
    {
        int count = blocks.Count;
        int lookBack = Math.Min(count, lineCount);

        threshold = 0;
        if (count == 0) return false;

        if (currentTrendIsUp)
        {
            decimal minLow = decimal.MaxValue;
            for (int i = 0; i < lookBack; i++)
            {
                var block = blocks[count - 1 - i];
                if (block.Low < minLow) minLow = block.Low;
            }
            threshold = minLow;
            return currentClose < (threshold - tolerance);
        }
        else
        {
            decimal maxHigh = decimal.MinValue;
            for (int i = 0; i < lookBack; i++)
            {
                var block = blocks[count - 1 - i];
                if (block.High > maxHigh) maxHigh = block.High;
            }
            threshold = maxHigh;
            return currentClose > (threshold + tolerance);
        }
    }

    private static IEnumerable<decimal> ClosesAround(decimal threshold, IList<ThreeLineBreakBlock> blocks)
    {
        yield return threshold;
        yield return threshold - Tolerance;
        yield return threshold + Tolerance;
        yield return threshold - Tolerance / 2m;
        yield return threshold + Tolerance / 2m;
        yield return threshold - Tolerance * 2m;
        yield return threshold + Tolerance * 2m;
        yield return 0m;
        yield return FarAway;
        if (blocks.Count > 0)
        {
            yield return blocks[^1].ClosePrice;
            yield return blocks[^1].OpenPrice;
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 4)]
    [InlineData(5, 2)]
    public void ShouldReverse_EqualsTheImplementationBeforeTheThresholdWasShared_AtTheToleranceBoundary(int seed, int blockLineCount)
    {
        var bars = RandomWalk(seed, BarCount, StartPrice, Volatility);
        var allBlocks = ThreeLineBreakConverter.Convert(bars, blockLineCount, Tolerance, 0m).ToList();
        Assert.True(allBlocks.Count > 20, "The series has to produce blocks.");
        var strategy = new StandardThreeLineBreakStrategy();
        int[] lineCounts = { -1, 0, 1, 2, 3, 5, 10 };
        int compared = 0;

        for (int prefix = 0; prefix <= allBlocks.Count; prefix++)
        {
            var blocks = allBlocks.Take(prefix).ToList();
            foreach (int lineCount in lineCounts)
            {
                foreach (bool up in new[] { true, false })
                {
                    Oracle(0m, blocks, up, lineCount, Tolerance, out decimal expectedThreshold);
                    foreach (decimal close in ClosesAround(expectedThreshold, blocks))
                    {
                        bool expected = Oracle(close, blocks, up, lineCount, Tolerance, out decimal oracleThreshold);
                        bool actual = strategy.ShouldReverse(close, blocks, up, lineCount, Tolerance, out decimal threshold);

                        Assert.True(expected == actual, $"answer differs: prefix {prefix}, lineCount {lineCount}, up {up}, close {close}");
                        Assert.True(oracleThreshold == threshold, $"threshold differs: prefix {prefix}, lineCount {lineCount}, up {up}: {oracleThreshold} vs {threshold}");
                        compared++;
                    }
                }
            }
        }

        Assert.True(compared > 1000);
    }
}
