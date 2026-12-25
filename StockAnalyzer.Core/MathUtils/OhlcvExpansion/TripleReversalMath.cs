using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class TripleReversalMath
{
    // Evaluate against previously confirmed pivots, before advancing the owner on this bar.
    internal struct State
    {
        private static readonly CausalZigZagOptions Options = new(CoreConfirmedLegsParameter.ThresholdPercent,
            CoreConfirmedLegsParameter.MinAtrMultiplier, CoreConfirmedLegsParameter.FractalBars);
        private CausalZigZag.State _zigzag;
        private ConfirmedPivot _a, _b, _c, _d, _e;
        private int _pivots, _bars;
        private decimal _previousClose;
        private bool _consumed;

        internal int? Step(PatternSeriesContext context, int t, int minTopBars, int minBottomBars)
        {
            if (!context.IsValid(t)) { this = default; return null; }
            try
            {
                if (_bars < CoreTripleReversalParameter.MinBars) _bars++;
                decimal close = context[t].Close;
                int? outcome = null;
                if (_bars >= CoreTripleReversalParameter.MinBars && _pivots == CoreTripleReversalParameter.RequiredPivotCount)
                {
                    outcome = 0;
                    if (!_consumed && t - _a.Index <= CoreTripleReversalParameter.MaxAge)
                    {
                        decimal min = Math.Min(_a.Price, Math.Min(_c.Price, _e.Price));
                        decimal max = Math.Max(_a.Price, Math.Max(_c.Price, _e.Price));
                        decimal lower = Math.Min(_b.Price, _d.Price);
                        decimal upper = Math.Max(_b.Price, _d.Price);
                        if (max - min <= CoreTripleReversalParameter.LevelSpread * min)
                        {
                            if (_e.IsHigh && upper <= CoreTripleReversalParameter.TopDepth * min &&
                                _previousClose >= lower && close < lower) outcome = -1;
                            else if (!_e.IsHigh && lower >= CoreTripleReversalParameter.BottomHeight * max &&
                                _previousClose <= upper && close > upper) outcome = 1;
                        }
                        // Apply only after the price checks so a short formation cannot mask arithmetic overflow.
                        if (_e.Index - _a.Index + 1 < (_e.IsHigh ? minTopBars : minBottomBars)) outcome = 0;
                        _consumed = outcome != 0;
                    }
                }
                if (_zigzag.Advance(context, Options, Options.ThresholdPercent / 100m, t) is { } pivot)
                {
                    (_a, _b, _c, _d, _e) = (_b, _c, _d, _e, pivot);
                    if (_pivots < CoreTripleReversalParameter.RequiredPivotCount) _pivots++;
                    _consumed = false;
                }
                _previousClose = close;
                return outcome;
            }
            catch (OverflowException)
            {
                this = default;
                return null;
            }
        }
    }
}
