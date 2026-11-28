using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Utilities;
using Xunit;
using static StockAnalyzer.Core.Tests.BlockChart.BlockChartTestData;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// The one definition of the Three Line Break "Reversal" price (owner decision 2026-11-29): block k reverses at the extreme of the blocks max(0, k - lineCount + 1) .. k, block k included.
/// </summary>
public class ThreeLineBreakLevelsTests
{
    private const decimal Tolerance = ChartConstants.ThreeLineBreakTrendThreshold;
    private const int LineCount = 3;
    private const int BarCount = 260;
    private const decimal StartPrice = 100m;
    private const decimal Volatility = 2m;

    private static ImmutableArray<ThreeLineBreakBlock> Blocks(params decimal[] closes) => ThreeLineBreakConverter.Convert(FromCloses(closes), LineCount, Tolerance, 0m);

    private static List<CoreCandleData> AsChartCandles(ImmutableArray<ThreeLineBreakBlock> blocks)
        => blocks.Select(b => new CoreCandleData(b.EndDate, b.OpenPrice, b.High, b.Low, b.ClosePrice, 0)).ToList();

    /// <summary>The definition written out by hand, independent of the class under test.</summary>
    private static decimal Expected(ImmutableArray<ThreeLineBreakBlock> blocks, int k, int lineCount, out int origin)
    {
        bool up = blocks[k].IsUp;
        decimal best = up ? decimal.MaxValue : decimal.MinValue;
        origin = -1;
        for (int i = Math.Max(0, k - lineCount + 1); i <= k; i++)
        {
            decimal value = up ? blocks[i].Low : blocks[i].High;
            if (up ? value <= best : value >= best)
            {
                best = value;
                origin = i;
            }
        }

        return best;
    }

    [Theory]
    [InlineData(0, 10)]   // the first block: its own low
    [InlineData(1, 10)]   // fewer blocks than lineCount: blocks 0..1
    [InlineData(2, 10)]   // blocks 0..2
    [InlineData(3, 11)]   // blocks 1..3 (low 10 dropped out): the level the next close has to break
    public void Describe_UpBlocks_UsesTheWindowEndingAtTheBlock_TheBlockIncluded(int k, int expected)
    {
        var blocks = Blocks(10m, 11m, 12m, 13m, 14m);   // four up blocks with lows 10, 11, 12, 13
        Assert.Equal(4, blocks.Length);

        Assert.True(ThreeLineBreakLevels.TryDescribe(blocks, k, LineCount, out decimal price, out _));

        Assert.Equal(expected, price);
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(2, 20)]
    [InlineData(3, 19)]
    public void Describe_DownBlocks_UsesTheHighestHighOfTheWindow(int k, int expected)
    {
        var blocks = Blocks(20m, 19m, 18m, 17m, 16m);   // four down blocks with highs 20, 19, 18, 17

        Assert.True(ThreeLineBreakLevels.TryDescribe(blocks, k, LineCount, out decimal price, out _));

        Assert.Equal(expected, price);
    }

    [Fact]
    public void Describe_ReportsTheBlockThatHoldsTheLevel()
    {
        var blocks = Blocks(10m, 11m, 12m, 13m, 14m);

        ThreeLineBreakLevels.TryDescribe(blocks, 3, LineCount, out _, out int origin);

        Assert.Equal(1, origin);
    }

    [Fact]
    public void Describe_WithEqualLevels_TheOriginIsTheBlockNearestToTheBlock()
    {
        var start = new DateTime(2026, 1, 1);
        var blocks = ImmutableArray.Create(
            new ThreeLineBreakBlock(start, start.AddDays(1), 10m, 12m, true),               // low 10
            new ThreeLineBreakBlock(start.AddDays(1), start.AddDays(2), 12m, 10m, false),   // low 10
            new ThreeLineBreakBlock(start.AddDays(2), start.AddDays(3), 10m, 13m, true));   // low 10

        ThreeLineBreakLevels.TryDescribe(blocks, 2, LineCount, out decimal price, out int origin);

        Assert.Equal(10m, price);
        Assert.Equal(2, origin);
    }

    [Theory]
    [InlineData(0, 0)]    // no line count
    [InlineData(-1, 0)]
    [InlineData(LineCount, -1)]   // index below the blocks
    [InlineData(LineCount, 4)]    // index past the blocks
    public void Describe_IsNotDefinedForAnInvalidInput(int lineCount, int index)
    {
        var blocks = Blocks(10m, 11m, 12m, 13m, 14m);

        Assert.False(ThreeLineBreakLevels.TryDescribe(blocks, index, lineCount, out decimal price, out int origin));

        Assert.Equal(0m, price);
        Assert.Equal(-1, origin);
    }

    [Fact]
    public void Describe_IsNotDefinedWithoutBlocks()
    {
        Assert.False(ThreeLineBreakLevels.TryDescribe(ImmutableArray<ThreeLineBreakBlock>.Empty, 0, LineCount, out _, out int origin));
        Assert.False(ThreeLineBreakLevels.TryDescribe(default(ImmutableArray<ThreeLineBreakBlock>), 0, LineCount, out _, out _));
        Assert.False(ThreeLineBreakLevels.TryDescribe(new List<CoreCandleData>(), 0, LineCount, out _, out _));
        Assert.Equal(-1, origin);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 3)]
    [InlineData(4, 5)]
    public void Describe_EqualsTheDefinitionWrittenOutByHand_ForEveryBlock_OnTheBlocksAndOnTheChartCandles(int seed, int lineCount)
    {
        var blocks = ThreeLineBreakConverter.Convert(RandomWalk(seed, BarCount, StartPrice, Volatility), lineCount, Tolerance, 0m);
        Assert.True(blocks.Length > 20);
        var chartBlocks = AsChartCandles(blocks);

        for (int k = 0; k < blocks.Length; k++)
        {
            decimal expected = Expected(blocks, k, lineCount, out int expectedOrigin);

            Assert.True(ThreeLineBreakLevels.TryDescribe(blocks, k, lineCount, out decimal onBlocks, out int originOnBlocks));
            Assert.True(ThreeLineBreakLevels.TryDescribe(chartBlocks, k, lineCount, out decimal onCandles, out int originOnCandles));

            Assert.Equal(expected, onBlocks);
            Assert.Equal(expected, onCandles);
            Assert.Equal(expectedOrigin, originOnBlocks);
            Assert.Equal(expectedOrigin, originOnCandles);
        }
    }

    [Theory]
    [InlineData(1, 3, 0)]
    [InlineData(2, 2, 0)]
    [InlineData(3, 5, 0)]
    [InlineData(4, 3, 1)]
    public void TheChartSeriesService_ReportsTheLevelOfTheDefinition_ForEveryBlock_TheMinimumMoveWidensIt(int seed, int lineCount, int minimumMove)
    {
        var candles = RandomWalk(seed, BarCount, StartPrice, Volatility);
        var request = new StockAnalyzer.Core.Models.Analysis.ChartSeriesRequest(ChartType.ThreeLineBreak, LineCount: lineCount, MinimumMove: minimumMove);
        var blocks = ThreeLineBreakConverter.Convert(candles, lineCount, request.Tolerance, request.MinimumMove);

        var elements = new StockAnalyzer.Core.Services.Analysis.ChartSeriesCalculationService().Calculate(candles, request).Elements;

        Assert.Equal(blocks.Length, elements.Count);
        for (int i = 0; i < blocks.Length; i++)
        {
            Assert.True(ThreeLineBreakLevels.TryDescribe(blocks, i, lineCount, out decimal level, out _));
            decimal expected = blocks[i].IsUp
                ? (minimumMove > 0 ? Math.Min(level, blocks[i].ClosePrice - minimumMove) : level)
                : (minimumMove > 0 ? Math.Max(level, blocks[i].ClosePrice + minimumMove) : level);

            Assert.Equal(expected, elements[i].ReversalPrice);
        }
    }

    [Fact]
    public void TheThresholdOfTheLastBlock_IsTheValueTheConverterRuleSees()
    {
        var blocks = ThreeLineBreakConverter.Convert(RandomWalk(7, BarCount, StartPrice, Volatility), LineCount, Tolerance, 0m);
        var list = blocks.ToList();
        var last = blocks[^1];

        new StandardThreeLineBreakStrategy().ShouldReverse(last.ClosePrice, list, last.IsUp, LineCount, Tolerance, out decimal rule);
        ThreeLineBreakLevels.TryDescribe(blocks, blocks.Length - 1, LineCount, out decimal described, out _);

        Assert.Equal(rule, described);
    }
}
