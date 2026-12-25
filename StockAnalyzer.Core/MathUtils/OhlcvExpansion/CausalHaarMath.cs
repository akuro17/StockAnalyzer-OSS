using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class CausalHaarMath
{
    // Each stage stores the last h inputs from this segment in h reusable slots.
    // Only initialized history is read; prices never wrap across a series or segment boundary.
    internal static void FillChunk(IReadOnlyList<CandleData> bars, int count, int level,
        Span<decimal> history, ref int age, Span<decimal?> approximation, Span<decimal?> detail,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            approximation[i] = detail[i] = null;
            var bar = bars[i];
            if (!bar.IsValid() || bar.Low <= 0m) { age = 0; continue; }
            decimal value = bar.Close;
            try
            {
                for (int j = 1, h = 1; j <= level; j++, h <<= 1)
                {
                    int slot = h - 1 + (age & (h - 1));
                    if (age < 2 * h - 1)
                    {
                        history[slot] = value;
                        break;
                    }
                    decimal older = history[slot];
                    history[slot] = value;
                    decimal next = checked(value + older) / 2m;
                    if (j == level)
                    {
                        decimal difference = checked(value - older) / 2m;
                        approximation[i] = next;
                        detail[i] = difference;
                    }
                    value = next;
                }
                age++;
            }
            catch (OverflowException) { age = 0; }
        }
    }
}
