using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Utilities;

/// <summary>
/// The single definition of the "Reversal" and "Update" price of a Point and Figure column, shown by the Data tab. All values are prices (decimal); nothing here allocates
/// or throws: <c>false</c> means that the value is not defined for the given input (the Data tab then shows nothing).
/// <list type="bullet">
/// <item>An X (up) column is stored with Open = bottom and Close = top, an O (down) column with Open = top and Close = bottom (see <c>PointAndFigureCalculator</c>).</item>
/// <item>X column: Reversal = top - R x box, Update = top + box. O column: Reversal = bottom + R x box, Update = bottom - box. R is the number of boxes of a reversal.</item>
/// <item>Reversal is the boundary of the reversal condition of the calculator (X: <c>low &lt;= top - box x R</c>, O: <c>high &gt;= bottom + box x R</c>, both inclusive). Update is the
/// nominal price of the next box, whatever the rounding mode of the chart is.</item>
/// </list>
/// </summary>
public static class PointAndFigureLevels
{
    /// <summary>
    /// Describes the column at <paramref name="index"/>. The four spans are the columns of one chart and must have the same length. Returns false when a span differs in
    /// length, the index is outside them, <paramref name="boxSize"/> is not positive or <paramref name="reversalAmount"/> is below the fewest boxes of a reversal.
    /// </summary>
    public static bool TryDescribe(
        ReadOnlySpan<decimal> opens, ReadOnlySpan<decimal> highs,
        ReadOnlySpan<decimal> lows, ReadOnlySpan<decimal> closes,
        int index, decimal boxSize, int reversalAmount,
        out decimal reversalPrice, out decimal updatePrice)
    {
        reversalPrice = 0m;
        updatePrice = 0m;

        int count = opens.Length;
        if (highs.Length != count || lows.Length != count || closes.Length != count) return false;
        if (index < 0 || index >= count) return false;
        if (boxSize <= 0m || reversalAmount < ChartConstants.MinPnfReversalAmount) return false;

        bool isUp = IsUpColumn(opens, closes, index);
        return TryDescribeColumn(isUp, isUp ? highs[index] : lows[index], boxSize, reversalAmount, out reversalPrice, out updatePrice);
    }

    /// <summary>
    /// The same two prices from the direction and the END of a column (the top of an X column, the bottom of an O column): the form the incremental overlay engine has, which knows its
    /// direction exactly. <see cref="TryDescribe"/> delegates here, so there is one formula. False (both 0) for a non-positive box size or fewer boxes than
    /// <see cref="ChartConstants.MinPnfReversalAmount"/>.
    /// </summary>
    public static bool TryDescribeColumn(bool isUp, decimal columnEnd, decimal boxSize, int reversalAmount, out decimal reversalPrice, out decimal updatePrice)
    {
        reversalPrice = 0m;
        updatePrice = 0m;
        if (boxSize <= 0m || reversalAmount < ChartConstants.MinPnfReversalAmount) return false;

        decimal reversalDistance = boxSize * reversalAmount;
        if (isUp)
        {
            reversalPrice = columnEnd - reversalDistance;
            updatePrice = columnEnd + boxSize;
        }
        else
        {
            reversalPrice = columnEnd + reversalDistance;
            updatePrice = columnEnd - boxSize;
        }

        return true;
    }

    /// <summary>
    /// The direction of a column: Close above Open is an X column, Close below Open an O column. A column of one box has Open == Close; the calculator makes X and O columns
    /// strictly alternate, so it goes the way of the nearest column before it that has a direction, flipped once for every column between them. When no column up to
    /// <paramref name="index"/> has a direction, the column is an X column.
    /// </summary>
    private static bool IsUpColumn(ReadOnlySpan<decimal> opens, ReadOnlySpan<decimal> closes, int index)
    {
        for (int k = index; k >= 0; k--)
        {
            if (closes[k] == opens[k]) continue;

            bool directionOfK = closes[k] > opens[k];
            bool sameParity = ((index - k) & 1) == 0;
            return sameParity ? directionOfK : !directionOfK;
        }

        return true;
    }
}

/// <summary>
/// The single definition of the "Reversal" price of a Kagi column, shown by the Data tab (the column is <see cref="KagiColumns"/>). The value is the price a close has to reach
/// to reverse the column: an up column reverses at its high minus the reversal amount, a down column at its low plus the reversal amount (the boundary of the reversal condition
/// of the calculator, which is inclusive and uses closes only). Nothing here allocates or throws.
/// </summary>
public static class KagiLevels
{
    /// <summary>
    /// Describes the column that contains the segment at <paramref name="index"/>. Returns false when the segments are missing, the index is outside them, the threshold is not
    /// positive or the column is the flat first segment (the anchor), which has no direction.
    /// </summary>
    public static bool TryGetReversalPrice(IReadOnlyList<CoreCandleData>? segments, int index, decimal threshold, out decimal reversalPrice)
    {
        reversalPrice = 0m;
        if (segments == null || index < 0 || index >= segments.Count || threshold <= 0m) return false;

        var (_, columnEnd) = KagiColumns.ColumnBounds(segments, index);
        var last = segments[columnEnd];
        if (last.Open == last.Close) return false;

        reversalPrice = ReversalPrice(last.IsBullish, last.Close, threshold);
        return true;
    }

    /// <summary>The reversal price from the direction and the end price of the current column: an up column reverses at its end minus the threshold, a down column at its end plus it. The single formula of the Data tab and of the Kagi overlay engine.</summary>
    public static decimal ReversalPrice(bool isUp, decimal columnEnd, decimal threshold) => isUp ? columnEnd - threshold : columnEnd + threshold;
}

/// <summary>
/// The single definition of the "Reversal" and "Update" price of a Renko brick. Before the block chart overlays the same two formulas existed only inline in the Data tab view model;
/// the overlays (<c>RenkoBarEngine</c>) use this class, and the Data tab keeps its own inline copy until it is switched over in a separate task (a parity test pins both to the same numbers).
/// <list type="bullet">
/// <item>Up brick: Reversal = brick bottom - R x size, Update = brick top + size. Down brick: Reversal = brick top + R x size, Update = brick bottom - size.</item>
/// <item>R (<paramref name="reversalBricks"/>) is measured from the brick EDGE nearest to the reversal (the bottom of an up brick, the top of a down brick), as the calculator does
/// (<c>close &lt;= bottom - R x size</c> reverses an up trend, both boundaries inclusive).</item>
/// </list>
/// Nothing here allocates or throws: false means the value is not defined for the input.
/// </summary>
public static class RenkoLevels
{
    public static bool TryDescribe(bool isUp, decimal brickHigh, decimal brickLow, decimal size, int reversalBricks, out decimal reversalPrice, out decimal updatePrice)
    {
        reversalPrice = 0m;
        updatePrice = 0m;
        if (size <= 0m || reversalBricks < ChartConstants.MinRenkoReversalBricks) return false;

        decimal reversalDistance = size * reversalBricks;
        if (isUp)
        {
            reversalPrice = brickLow - reversalDistance;
            updatePrice = brickHigh + size;
        }
        else
        {
            reversalPrice = brickHigh + reversalDistance;
            updatePrice = brickLow - size;
        }

        return true;
    }
}

/// <summary>
/// The single definition of the "Reversal" price of a Three Line Break block: the price the next close has to break (strictly, by more than the tolerance) for the trend to reverse.
/// It is the rule of the converter (<c>StandardThreeLineBreakStrategy.ShouldReverse</c>, which calls this class for its threshold), the overlay engine, the Data tab and the chart (the dashed line and the axis label).
/// <list type="bullet">
/// <item>The window of block k (0-based) is the blocks <c>max(0, k - lineCount + 1) .. k</c>, block k itself included: <c>min(k + 1, lineCount)</c> blocks.</item>
/// <item>An up block (Close at or above Open) reverses below the lowest Low of the window, a down block above the highest High of the window.</item>
/// <item>The origin block is the block of the window that holds that level; with equal levels it is the one with the largest index (the nearest to k).</item>
/// </list>
/// All values are prices (decimal). Nothing here allocates or throws: false means the value is not defined (lineCount below 1, index outside the blocks); the price is then 0 and the origin -1.
/// </summary>
public static class ThreeLineBreakLevels
{
    /// <summary>The prices of a series of blocks by index; implemented by small structs so that the generic search is specialised and allocates nothing.</summary>
    private interface IBlockSource
    {
        int Count { get; }

        decimal LowAt(int index);

        decimal HighAt(int index);

        bool IsUpAt(int index);
    }

    private readonly struct ImmutableBlocks(ImmutableArray<ThreeLineBreakBlock> blocks) : IBlockSource
    {
        public int Count => blocks.IsDefault ? 0 : blocks.Length;

        public decimal LowAt(int index) => blocks[index].Low;

        public decimal HighAt(int index) => blocks[index].High;

        public bool IsUpAt(int index) => blocks[index].IsUp;
    }

    private readonly struct ListBlocks(IList<ThreeLineBreakBlock> blocks) : IBlockSource
    {
        public int Count => blocks.Count;

        public decimal LowAt(int index) => blocks[index].Low;

        public decimal HighAt(int index) => blocks[index].High;

        public bool IsUpAt(int index) => blocks[index].IsUp;
    }

    /// <summary>The blocks as the chart holds them: Open and Close are the block prices, High and Low their extremes (see <c>ThreeLineBreakConverter.ConvertToCoreCandleData</c>).</summary>
    private readonly struct CandleBlocks(IReadOnlyList<CoreCandleData> blocks) : IBlockSource
    {
        public int Count => blocks.Count;

        public decimal LowAt(int index) => blocks[index].Low;

        public decimal HighAt(int index) => blocks[index].High;

        public bool IsUpAt(int index) => blocks[index].Close >= blocks[index].Open;
    }

    /// <summary>The Reversal price of block <paramref name="index"/> of the converted blocks and the index of the block that holds it.</summary>
    public static bool TryDescribe(ImmutableArray<ThreeLineBreakBlock> blocks, int index, int lineCount, out decimal reversalPrice, out int originIndex)
        => TryDescribeBlock(new ImmutableBlocks(blocks), index, lineCount, out reversalPrice, out originIndex);

    /// <summary>The same for the blocks as the chart holds them (CoreCandleData with Open and Close as the block prices).</summary>
    public static bool TryDescribe(IReadOnlyList<CoreCandleData> blocks, int index, int lineCount, out decimal reversalPrice, out int originIndex)
        => TryDescribeBlock(new CandleBlocks(blocks), index, lineCount, out reversalPrice, out originIndex);

    /// <summary>
    /// The level of the window that ends at <paramref name="endIndex"/> for the given direction, for a caller that knows the direction of the trend (the strategy of the converter: the direction of the last
    /// block). The threshold of <c>ShouldReverse</c> is exactly this value with <paramref name="endIndex"/> = the index of the last block.
    /// </summary>
    public static bool TryGetThreshold(IList<ThreeLineBreakBlock> blocks, int endIndex, bool isUp, int lineCount, out decimal threshold)
        => TryGetLevel(new ListBlocks(blocks), endIndex, isUp, lineCount, out threshold, out _);

    private static bool TryDescribeBlock<TSource>(in TSource source, int index, int lineCount, out decimal reversalPrice, out int originIndex)
        where TSource : struct, IBlockSource
    {
        if (index < 0 || index >= source.Count)
        {
            reversalPrice = 0m;
            originIndex = -1;
            return false;
        }

        return TryGetLevel(in source, index, source.IsUpAt(index), lineCount, out reversalPrice, out originIndex);
    }

    private static bool TryGetLevel<TSource>(in TSource source, int endIndex, bool isUp, int lineCount, out decimal level, out int originIndex)
        where TSource : struct, IBlockSource
    {
        level = 0m;
        originIndex = -1;
        if (lineCount < 1 || endIndex < 0 || endIndex >= source.Count) return false;

        int first = Math.Max(0, endIndex - lineCount + 1);
        decimal best = isUp ? decimal.MaxValue : decimal.MinValue;
        int origin = -1;
        for (int i = first; i <= endIndex; i++)
        {
            if (isUp)
            {
                decimal low = source.LowAt(i);
                if (low <= best)
                {
                    best = low;
                    origin = i;
                }
            }
            else
            {
                decimal high = source.HighAt(i);
                if (high >= best)
                {
                    best = high;
                    origin = i;
                }
            }
        }

        level = best;
        originIndex = origin;
        return true;
    }
}
