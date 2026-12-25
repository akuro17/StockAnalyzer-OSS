using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class ConfirmedLegsMath
{
    internal readonly record struct BarResult(decimal? PivotPrice, decimal? PivotSide, decimal? PriceRatio,
        decimal? TimeRatio, decimal? Symmetric, decimal? Depth, decimal? RecoveryBars);

    // Consumes a pivot only at its confirmation. Replaying the pre-confirmation
    // close window once per eligible low uses disjoint legs, not per-bar rescans.
    internal struct LegState
    {
        private int _pivotCount;
        private ConfirmedPivot _a, _b, _c;
        private bool _recoveryPending;
        private int _recoveryStart;
        private decimal _recoveryPrice;

        internal BarResult Advance(PatternSeriesContext ctx, int t, ConfirmedPivot? pivot, CancellationToken token)
        {
            decimal? recovery = null;
            if (_recoveryPending)
            {
                int age = t - _recoveryStart;
                if (age > CoreConfirmedLegsParameter.MaxRecoveryAge)
                    _recoveryPending = false;
                else if (ctx[t].Close >= _recoveryPrice)
                {
                    recovery = age;
                    _recoveryPending = false;
                }
            }

            if (pivot is not { } d)
                return new(null, null, null, null, null, null, recovery);

            decimal? priceRatio = null, timeRatio = null, symmetric = null, depth = null;
            if (_pivotCount >= 3)
            {
                decimal denominator = Math.Abs(_b.Price - _a.Price);
                int bars = _b.Index - _a.Index;
                if (denominator != 0m)
                    priceRatio = Math.Abs(d.Price - _c.Price) / denominator;
                if (bars != 0)
                    timeRatio = (decimal)(d.Index - _c.Index) / bars;
                if (priceRatio.HasValue && timeRatio.HasValue)
                    symmetric = priceRatio is >= CoreConfirmedLegsParameter.SymmetryMinimum and <= CoreConfirmedLegsParameter.SymmetryMaximum
                        && timeRatio is >= CoreConfirmedLegsParameter.SymmetryMinimum and <= CoreConfirmedLegsParameter.SymmetryMaximum ? 1m : 0m;
            }

            if (d.IsHigh)
                _recoveryPending = false; // Test this confirmation bar first.
            else if (_pivotCount >= 2 && !_b.IsHigh && _c.IsHigh && _b.Price < d.Price && d.Price < _c.Price)
            {
                depth = (_c.Price - d.Price) / (_c.Price - _b.Price);
                int age = t - d.Index;
                if (age <= CoreConfirmedLegsParameter.MaxRecoveryAge)
                {
                    _recoveryStart = d.Index;
                    _recoveryPrice = _c.Price;
                    _recoveryPending = true;
                    for (int j = d.Index + 1; j <= t; j++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (ctx[j].Close < _recoveryPrice) continue;
                        recovery = j - d.Index;
                        _recoveryPending = false;
                        break;
                    }
                }
                else
                    _recoveryPending = false;
            }

            _a = _b;
            _b = _c;
            _c = d;
            if (_pivotCount < 3) _pivotCount++;
            return new(d.Price, d.IsHigh ? 1m : -1m, priceRatio, timeRatio, symmetric, depth, recovery);
        }
    }

    internal static void Fill(PatternSeriesContext ctx, Span<decimal?> price, Span<decimal?> side, Span<decimal?> priceRatio,
        Span<decimal?> timeRatio, Span<decimal?> symmetric, Span<decimal?> depth, Span<decimal?> recoveryBars,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var options = new CausalZigZagOptions(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        decimal threshold = options.ThresholdPercent / 100m;
        var zigzag = new CausalZigZag.State();
        var legs = new LegState();
        for (int t = 0; t < ctx.Count; t++)
        {
            token.ThrowIfCancellationRequested();
            CandleData bar = ctx[t];
            BarResult result = default;
            if (!bar.IsValid() || bar.Open <= 0m || bar.High <= 0m || bar.Low <= 0m || bar.Close <= 0m)
            {
                zigzag = default;
                legs = default;
            }
            else
            {
                try
                {
                    var pivot = zigzag.Advance(ctx, options, threshold, t);
                    result = legs.Advance(ctx, t, pivot, token);
                }
                catch (OverflowException)
                {
                    // Publish nothing on this bar. Both machines start afresh
                    // at the next valid bar; the preceding output is immutable.
                    zigzag = default;
                    legs = default;
                }
            }

            price[t] = result.PivotPrice;
            side[t] = result.PivotSide;
            priceRatio[t] = result.PriceRatio;
            timeRatio[t] = result.TimeRatio;
            symmetric[t] = result.Symmetric;
            depth[t] = result.Depth;
            recoveryBars[t] = result.RecoveryBars;
        }
    }
}
