using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;
using StockAnalyzer.Core.Services.Analysis.PatternEngines.Smc;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class LiquidityMapMath
{
    internal static void Fill(IReadOnlyList<CandleData> bars, int count, Span<decimal?> buys, Span<decimal?> sells,
        Span<decimal?> equalHighs, Span<decimal?> equalLows, Span<decimal?> illiquidity, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var parameters = new CoreSmcLiquiditySweepParameter();
        var context = new PatternSeriesContext(bars, Math.Max(parameters.AtrPeriod, PatternSpecConstants.AtrPeriod), parameters.RightBars);
        using var observer = new SmcAnalysisEngine.LiquidityObserver(context, parameters, count);
        Run(bars, count, context, observer, buys, sells, equalHighs, equalLows, illiquidity, token);
    }

    internal static void Run(IReadOnlyList<CandleData> bars, int count, PatternSeriesContext context,
        SmcAnalysisEngine.LiquidityObserver observer, Span<decimal?> buys, Span<decimal?> sells, Span<decimal?> equalHighs,
        Span<decimal?> equalLows, Span<decimal?> illiquidity, CancellationToken token)
    {
        decimal? previous = null;
        context.ResetValidSegment(0);
        observer.Reset();
        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            var bar = bars[t];
            if (PatternMath.IsOhlcConsistent(in bar))
            {
                try
                {
                    context.AppendValidBar();
                    var snapshot = observer.Advance(context.Count - 1);
                    decimal? value = null;
                    if (previous is decimal cp && bar.Volume > 0)
                    {
                        decimal change = checked((bar.Close - cp) / cp);
                        decimal turnover = checked(bar.Close * (decimal)bar.Volume);
                        value = Math.Abs(change) / turnover;
                    }
                    (buys[t], sells[t], equalHighs[t], equalLows[t], illiquidity[t]) =
                        (snapshot.BuyLevel, snapshot.SellLevel, snapshot.EqualHigh ? 1m : 0m, snapshot.EqualLow ? 1m : 0m, value);
                    previous = bar.Close;
                    continue;
                }
                catch (OverflowException) { /* G07: discard this bar, including any pool or structure mutation. */ }
            }
            buys[t] = sells[t] = equalHighs[t] = equalLows[t] = illiquidity[t] = null;
            previous = null;
            context.ResetValidSegment(t + 1);
            observer.Reset();
        }
    }
}
