using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Utilities;

/// <summary>
/// Interface for Three Line Break rules.
/// </summary>
public interface IThreeLineBreakStrategy
{
    bool TryDetermineInitialTrend(IReadOnlyList<CoreCandleData> candles, out int startIndex, out bool isUp);
    bool ShouldContinue(decimal currentClose, ThreeLineBreakBlock lastBlock, decimal tolerance);
    bool ShouldReverse(decimal currentClose, IList<ThreeLineBreakBlock> blocks, bool currentTrendIsUp, int lineCount, decimal tolerance, out decimal threshold);
}

/// <summary>
/// Standard Nison Three Line Break Strategy.
/// </summary>
public class StandardThreeLineBreakStrategy : IThreeLineBreakStrategy
{
    public bool TryDetermineInitialTrend(IReadOnlyList<CoreCandleData> candles, out int startIndex, out bool isUp)
    {
        startIndex = -1;
        isUp = false;

        if (candles.Count < 2) return false;

        decimal firstPrice = candles[0].Close;
        decimal tolerance = 0.0001m;

        for (int i = 1; i < candles.Count; i++)
        {
            decimal diff = candles[i].Close - firstPrice;
            if (System.Math.Abs(diff) > tolerance)
            {
                startIndex = i;
                isUp = diff > 0;
                return true;
            }
        }

        return false;
    }

    public bool ShouldContinue(decimal currentClose, ThreeLineBreakBlock lastBlock, decimal tolerance)
    {
        if (lastBlock.IsUp)
            return currentClose > (lastBlock.ClosePrice + tolerance);
        else
            return currentClose < (lastBlock.ClosePrice - tolerance);
    }

    public bool ShouldReverse(decimal currentClose, IList<ThreeLineBreakBlock> blocks, bool currentTrendIsUp, int lineCount, decimal tolerance, out decimal threshold)
    {
        int count = blocks.Count;

        threshold = 0;
        if (count == 0) return false;

        // The window and the extreme are the one definition shared with the Data tab and the chart (ThreeLineBreakLevels); the strict comparison below is the rule of this class.
        if (!ThreeLineBreakLevels.TryGetThreshold(blocks, count - 1, currentTrendIsUp, lineCount, out threshold))
        {
            // A line count below 1 looks at no block: the extreme of an empty window, as before the definition was shared.
            threshold = currentTrendIsUp ? decimal.MaxValue : decimal.MinValue;
        }

        return currentTrendIsUp
            ? currentClose < (threshold - tolerance)
            : currentClose > (threshold + tolerance);
    }
}
