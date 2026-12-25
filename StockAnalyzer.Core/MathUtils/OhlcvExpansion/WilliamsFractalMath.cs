using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class WilliamsFractalMath
{
    // Evaluate a strict, complete five-bar window. Only the confirming bar receives the result.
    internal static (bool High, bool Low) StrictAt(IReadOnlyList<CandleData> bars, int t)
    {
        int center = t - CoreWilliamsFractalParameter.SideBars;
        CandleData pivot = bars[center];
        bool high = true, low = true;
        for (int i = t - (CoreWilliamsFractalParameter.WindowBars - 1); i <= t; i++)
        {
            if (i == center) continue;
            CandleData other = bars[i];
            high &= pivot.High > other.High;
            low &= pivot.Low < other.Low;
        }
        return (high, low);
    }
}
