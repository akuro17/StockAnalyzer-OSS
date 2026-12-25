using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class ResidualChannelMath
{
    internal static decimal Denominator(int n, decimal xx, decimal x) => n * xx - x * x;

    internal static (decimal Slope, decimal Intercept) Solve(int n, decimal x, decimal y, decimal xy, decimal denominator)
    {
        decimal slope = (n * xy - x * y) / denominator;
        return (slope, (y - slope * x) / n);
    }

    internal static decimal At(decimal slope, decimal x, decimal intercept) => slope * x + intercept;

    // Drawing compatibility: square in decimal, then left-fold the squares in double.
    internal static double ResidualSquare(decimal y, decimal slope, int x, decimal intercept)
    {
        decimal error = y - At(slope, x, intercept);
        return (double)(error * error);
    }

    internal static void Fill(IReadOnlyList<CandleData> bars, int count, int period, decimal multiplier,
        Span<decimal?> fit, Span<decimal?> upper, Span<decimal?> lower, CancellationToken token)
    {
        int valid = 0;
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            fit[i] = upper[i] = lower[i] = null;
            CandleData bar = bars[i];
            if (!bar.IsValid() || bar.Low <= 0m) { valid = 0; continue; }
            if (++valid < period) continue;

            try
            {
                checked
                {
                    int start = i - period + 1;
                    decimal sx = 0m, sy = 0m, sxy = 0m, sxx = 0m;
                    for (int j = 0; j < period; j++)
                    {
                        decimal x = j, y = bars[start + j].Close;
                        sx += x;
                        sy += y;
                        sxy += x * y;
                        sxx += x * x;
                    }
                    var (slope, intercept) = Solve(period, sx, sy, sxy, Denominator(period, sxx, sx));
                    decimal center = At(slope, period - 1, intercept);
                    double sse = 0;
                    for (int j = 0; j < period; j++)
                        sse += ResidualSquare(bars[start + j].Close, slope, j, intercept);

                    decimal? sigma = IndicatorCalculationHelper.ToDecimalOrNull(Math.Sqrt(sse / period));
                    if (!sigma.HasValue) { valid = 0; continue; }
                    decimal width = sigma.Value * multiplier;
                    decimal hi = center + width, lo = center - width;
                    fit[i] = center;
                    upper[i] = hi;
                    lower[i] = lo;
                }
            }
            catch (OverflowException)
            {
                valid = 0;
            }
        }
    }
}
