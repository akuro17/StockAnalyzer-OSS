using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class SwingChannelMath
{
    // Confirmations belong to the next output bar. A new pair invalidates the
    // previous width even when it fails the lower-envelope test.
    internal struct Channel
    {
        private ConfirmedPivot? _a, _b;
        private decimal _width;
        private bool _pending;

        internal void Accept(ConfirmedPivot low)
        {
            _a = _b;
            _b = low;
            _pending = true;
            _width = 0m;
        }

        internal (decimal? Support, decimal? Upper, decimal? Break) Evaluate(
            PatternSeriesContext ctx, int t, CancellationToken token)
        {
            if (_a is not { } a || _b is not { } b || b.Index <= a.Index ||
                b.ConfirmedAtIndex >= t || t - a.Index > CoreSwingChannelParameter.MaxAnchorAge)
                return default;

            checked
            {
                if (_pending)
                {
                    _pending = false;
                    decimal width = 0m;
                    for (int i = a.Index; i <= b.Index; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        decimal y = Line(a, b, i);
                        var candle = ctx[i];
                        if (candle.Low < y) return default;
                        width = Math.Max(width, candle.High - y);
                    }
                    _width = width;
                }
                if (_width <= 0m) return default;
                decimal support = Line(a, b, t), previous = Line(a, b, t - 1);
                decimal upper = support + _width, previousUpper = previous + _width;
                decimal close = ctx[t].Close, previousClose = ctx[t - 1].Close;
                return (support, upper, previousClose <= previousUpper && close > upper ? 1m :
                    previousClose >= previous && close < support ? -1m : 0m);
            }
        }

        private static decimal Line(ConfirmedPivot a, ConfirmedPivot b, int index) =>
            checked(a.Price + (b.Price - a.Price) * (index - a.Index) / (b.Index - a.Index));
    }

    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> support, Span<decimal?> upper,
        Span<decimal?> breaks, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        var zigzag = new CausalZigZag.State();
        var channel = new Channel();
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = ctx[t];
            (decimal? Support, decimal? Upper, decimal? Break) result = default;
            if (bar.IsValid() && bar.Low > 0m)
            {
                try
                {
                    var pivot = zigzag.Advance(ctx, options, threshold, t);
                    result = channel.Evaluate(ctx, t, token);
                    if (pivot is { IsHigh: false } low) channel.Accept(low);
                }
                catch (OverflowException)
                {
                    zigzag = default;
                    channel = default;
                }
            }
            else
            {
                zigzag = default;
                channel = default;
            }
            (support[t], upper[t], breaks[t]) = result;
        }
    }
}
