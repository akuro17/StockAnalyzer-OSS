using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class OscillatorConfirmationMath
{
    internal struct PivotState
    {
        private (decimal Price, decimal? Rsi)? _high, _low;

        internal decimal? Advance(ConfirmedPivot pivot, decimal? rsiAtPivot)
        {
            var previous = pivot.IsHigh ? _high : _low;
            if (pivot.IsHigh) _high = (pivot.Price, rsiAtPivot);
            else _low = (pivot.Price, rsiAtPivot);
            if (previous is not { } p || !p.Rsi.HasValue || !rsiAtPivot.HasValue)
                return null;

            int sign = pivot.Price.CompareTo(p.Price);
            return sign != 0 && sign == rsiAtPivot.Value.CompareTo(p.Rsi.Value) ? 1m : 0m;
        }
    }

    internal static decimal? Reentry(decimal? previous, decimal? current)
    {
        if (!previous.HasValue || !current.HasValue) return null;
        if (previous <= CoreOscillatorConfirmationParameter.LowerThreshold && current > CoreOscillatorConfirmationParameter.LowerThreshold)
            return 1m;
        if (previous >= CoreOscillatorConfirmationParameter.UpperThreshold && current < CoreOscillatorConfirmationParameter.UpperThreshold)
            return -1m;
        return 0m;
    }

    internal static void Fill(PatternSeriesContext ctx, CoreRsiIndicator owner, Span<decimal?> rsi,
        Span<decimal?> converges, Span<decimal?> reentry, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // G02's causal Z contract is shared with ConfirmedLegs; no plotting
        // ZigZag, independent oscillator pivots, or hidden RSI calculation.
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        var zigzag = new CausalZigZag.State();
        var wilder = new CoreRsiIndicator.WilderState();
        var pivots = new PivotState();
        bool started = false;
        decimal previousClose = 0m;
        decimal? previousRsi = null;

        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            CandleData bar = ctx[t];
            decimal? current = null, agreement = null, crossing = null;
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    current = started ? owner.AdvanceWilder(ref wilder, bar.Close - previousClose) : null;
                    crossing = Reentry(previousRsi, current);
                    var pivot = zigzag.Advance(ctx, options, threshold, t);
                    if (pivot is { } p)
                        agreement = pivots.Advance(p, rsi[p.Index]); // original bar, never confirmation-bar RSI

                    rsi[t] = current;
                    converges[t] = agreement;
                    reentry[t] = crossing;
                    previousClose = bar.Close;
                    previousRsi = current;
                    started = true;
                    continue;
                }
                catch (OverflowException)
                {
                    // Both owners and all dependent state share the reset.
                    // No partial value from this bar is ever published.
                }
            }

            rsi[t] = null;
            converges[t] = null;
            reentry[t] = null;
            zigzag = default;
            wilder = default;
            pivots = default;
            started = false;
            previousClose = 0m;
            previousRsi = null;
        }
    }
}
