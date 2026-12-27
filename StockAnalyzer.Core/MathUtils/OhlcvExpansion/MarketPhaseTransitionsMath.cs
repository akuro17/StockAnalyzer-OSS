using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class MarketPhaseTransitionsMath
{
    internal static void Fill(ReadOnlySpan<CandleData> bars, Span<decimal?> changed,
        Span<decimal?> fromPhase, Span<decimal?> toPhase, Span<decimal?> priorBars, CancellationToken token)
    {
        // Reuse the destination buffers. Each source row is consumed before it is replaced.
        MarketPhasesMath.Fill(bars, toPhase, priorBars, token);
        Project(changed, fromPhase, toPhase, priorBars, token);
    }

    internal static void Project(Span<decimal?> changed, Span<decimal?> fromPhase,
        Span<decimal?> phases, Span<decimal?> durations, CancellationToken token)
    {
        decimal? previous = null, previousDuration = null;
        token.ThrowIfCancellationRequested();
        for (int t = 0; t < phases.Length; t++)
        {
            token.ThrowIfCancellationRequested();
            decimal? current = phases[t], duration = durations[t];
            bool comparable = previous.HasValue && current.HasValue;
            bool transition = comparable && previous != current;
            changed[t] = comparable ? (transition ? 1m : 0m) : null;
            fromPhase[t] = transition ? previous : null;
            phases[t] = transition ? current : null;
            durations[t] = transition ? previousDuration : null;
            previous = current;
            previousDuration = duration;
        }
    }
}
