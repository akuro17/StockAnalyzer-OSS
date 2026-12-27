using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class DowConfirmationMath
{
    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> trends, Span<decimal?> confirmations, CancellationToken token)
    {
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        CausalZigZag.State zigzag = default;
        decimal? high = null, previousHigh = null, low = null, previousLow = null;
        int segmentStart = 0;
        token.ThrowIfCancellationRequested();
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = ctx[t];
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    if (zigzag.Advance(ctx, options, threshold, t) is { } pivot)
                    {
                        if (pivot.IsHigh) (previousHigh, high) = (high, pivot.Price);
                        else (previousLow, low) = (low, pivot.Price);
                    }
                    decimal? trend = previousHigh is null || previousLow is null ? null :
                        high > previousHigh && low > previousLow ? 1m :
                        high < previousHigh && low < previousLow ? -1m : 0m;
                    decimal? confirmed = null;
                    if (trend.HasValue && bar.Volume > 0 && t - segmentStart >= CoreDowConfirmationParameter.VolumePeriod)
                    {
                        decimal sum = 0m;
                        for (int j = t - CoreDowConfirmationParameter.VolumePeriod; j < t; j++)
                            sum = checked(sum + ctx[j].Volume);
                        decimal mean = sum / CoreDowConfirmationParameter.VolumePeriod;
                        if (mean > 0m)
                            confirmed = trend != 0m && bar.Volume > mean && Math.Sign(checked(bar.Close - ctx[t - 1].Close)) == trend ? 1m : 0m;
                    }
                    trends[t] = trend;
                    confirmations[t] = confirmed;
                    continue;
                }
                catch (OverflowException) { /* An unrepresentable reversal restarts this symbol's segment. */ }
            }
            trends[t] = confirmations[t] = null;
            zigzag = default;
            previousHigh = high = previousLow = low = null;
            segmentStart = t + 1;
        }
    }
}
