using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class RsiFailureSwingMath
{
    private enum Phase : byte { Idle, A, B, C }

    // Independent machines share only the clock. The lower side uses the exact
    // mirrored RSI, so threshold, equality, expiry and restart rules stay identical.
    internal struct State
    {
        private TopState _top, _bottom;

        internal (bool Bullish, bool Bearish) Advance(decimal? rsi, int t)
        {
            if (!rsi.HasValue)
            {
                this = default;
                return (false, false);
            }

            bool bearish = _top.Advance(rsi.Value, t);
            bool bullish = _bottom.Advance(CoreRsiFailureSwingParameter.RsiMaximum - rsi.Value, t);
            return (bullish, bearish);
        }
    }

    private struct TopState
    {
        private Phase _phase;
        private int _start;
        private decimal _a, _b, _c;

        internal bool Advance(decimal r, int t)
        {
            const decimal threshold = CoreRsiFailureSwingParameter.UpperThreshold;
            if (_phase != Phase.Idle && t - _start > CoreRsiFailureSwingParameter.MaxAge)
                this = default;

            // A return to 70 or higher invalidates the B/C candidate before
            // processing any other guard. At exactly 70 the idle test won't arm.
            if ((_phase is Phase.B or Phase.C) && r >= threshold)
                this = default;

            switch (_phase)
            {
                case Phase.Idle:
                    if (r > threshold) Arm(r, t);
                    break;
                case Phase.A:
                    if (r > _a) Arm(r, t);
                    else if (r < _a) { _b = r; _phase = Phase.B; }
                    break;
                case Phase.B:
                    if (r < _b) _b = r;
                    else if (r > _b) { _c = r; _phase = Phase.C; }
                    break;
                case Phase.C:
                    if (r < _b) { this = default; return true; }
                    if (r > _c) _c = r;
                    break;
            }

            return false;
        }

        private void Arm(decimal r, int t)
        {
            _phase = Phase.A;
            _a = r;
            _start = t;
        }
    }
}
