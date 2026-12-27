using System.Buffers;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Analysis.PatternEngines;

namespace StockAnalyzer.Core.MathUtils.OhlcvExpansion;

internal static class ReversalContextMath
{
    internal static void Fill(
        PatternSeriesContext ctx,
        Span<decimal?> setups,
        Span<decimal?> reversals,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = ctx.Count;
        if (setups.Length < count || reversals.Length < count)
        {
            throw new ArgumentException("Destination spans must be at least as long as ctx.Count.");
        }

        if (count == 0)
        {
            return;
        }

        decimal?[] scratch = ArrayPool<decimal?>.Shared.Rent(count * 3);
        try
        {
            Span<decimal?> lower = scratch.AsSpan(0, count);
            Span<decimal?> upper = scratch.AsSpan(count, count);
            Span<decimal?> body = scratch.AsSpan(count * 2, count);
            ReversalEvidenceMath.Fill(ctx, lower, upper, body, reversals, token);
            Project(ctx, setups, reversals, token);
        }
        finally
        {
            ArrayPool<decimal?>.Shared.Return(scratch);
        }
    }

    internal static void Project(
        PatternSeriesContext ctx,
        Span<decimal?> setups,
        Span<decimal?> reversals,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int count = ctx.Count;
        if (setups.Length < count || reversals.Length < count)
        {
            throw new ArgumentException("Destination spans must be at least as long as ctx.Count.");
        }

        const int window = CoreReversalEvidenceParameter.Window;
        const int runLength = CoreReversalEvidenceParameter.RunLength;

        for (int t = 0; t < count; t++)
        {
            token.ThrowIfCancellationRequested();
            if (!reversals[t].HasValue)
            {
                setups[t] = null;
                continue;
            }

            if (t < window || !ctx.IsValid(t))
            {
                setups[t] = reversals[t] = null;
                continue;
            }

            var bar = ctx[t];
            if (bar.Volume <= 0 || !PatternMath.TryAverageVolume(ctx, t - 1, window, out decimal meanVolume) || meanVolume <= 0m)
            {
                setups[t] = reversals[t] = null;
                continue;
            }

            var prev = ctx[t - 1];
            try
            {
                if (prev.Volume < checked(CoreReversalEvidenceParameter.VolumeMultiple * meanVolume))
                {
                    setups[t] = 0m;
                    continue;
                }
            }
            catch (OverflowException)
            {
                setups[t] = reversals[t] = null;
                continue;
            }

            bool allRed = true;
            bool allGreen = true;
            for (int j = t - runLength; j < t; j++)
            {
                var r = ctx[j];
                if (r.Close >= r.Open) allRed = false;
                if (r.Close <= r.Open) allGreen = false;
            }

            if (!allRed && !allGreen)
            {
                setups[t] = 0m;
                continue;
            }

            try
            {
                decimal sum = 0m;
                for (int j = t - window; j < t; j++)
                {
                    sum = checked(sum + ctx[j].Close);
                }

                decimal mean = sum / window;
                decimal setup = allRed
                    ? (prev.Close <= checked(CoreReversalEvidenceParameter.LowerFactor * mean) ? 1m : 0m)
                    : (prev.Close >= checked(CoreReversalEvidenceParameter.UpperFactor * mean) ? -1m : 0m);
                setups[t] = setup;
            }
            catch (OverflowException)
            {
                setups[t] = reversals[t] = null;
            }
        }
    }
}
