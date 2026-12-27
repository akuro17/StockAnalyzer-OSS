using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class StructureConfluenceMath
{
    internal readonly record struct Row(int? Structure, int? Liquidity, int? Imbalance, int? Agreement);

    internal static Row Combine(int? bos, int? choch, int? liquidity, int? fvg, int? ob)
    {
        int? s = bos + choch is int sum ? Math.Sign(sum) : null;
        int? i = fvg + ob is int zones ? Math.Sign(zones) : null;
        int? a = s is null || liquidity is null || i is null ? null : s == liquidity && s == i ? s : 0;
        return new(s, liquidity, i, a);
    }

    internal sealed class Calculation
    {
        private readonly SmcAnalysisEngine.ConfluenceDirections _smc;
        private readonly StructureShiftEngine.DirectionCursor _bos, _choch;
        internal Calculation(IReadOnlyList<CandleData> bars, int count)
        {
            _smc = new(bars, count);
            _bos = new(_smc.Context, IndicatorType.MarketStructureBos, StructureShiftKind.Bos, count);
            _choch = new(_smc.Context, IndicatorType.MarketStructureChoch, StructureShiftKind.Choch, count);
        }
        internal void Reset(int start) { _smc.Reset(start); _bos.Reset(); _choch.Reset(); }
        internal Row Advance()
        {
            _smc.Context.AppendValidBar();
            int t = _smc.Context.Count - 1;
            int? b = _bos.Advance(t), c = _choch.Advance(t);
            _smc.Advance(t, out int? l, out int? f, out int? o);
            return Combine(b, c, l, f, o);
        }
    }

    internal static void Fill(IReadOnlyList<CandleData> bars, int count, Calculation calc, Span<decimal?> structure,
        Span<decimal?> liquidity, Span<decimal?> imbalance, Span<decimal?> agreement, CancellationToken token)
    {
        calc.Reset(0);
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = bars[t];
            if (PatternMath.IsOhlcConsistent(in bar))
            {
                try
                {
                    var row = calc.Advance();
                    (structure[t], liquidity[t], imbalance[t], agreement[t]) = (row.Structure, row.Liquidity, row.Imbalance, row.Agreement);
                    continue;
                }
                catch (OverflowException) { /* G07: roll back every owner, never a prior published row. */ }
            }
            structure[t] = liquidity[t] = imbalance[t] = agreement[t] = null;
            calc.Reset(t + 1);
        }
    }
}
