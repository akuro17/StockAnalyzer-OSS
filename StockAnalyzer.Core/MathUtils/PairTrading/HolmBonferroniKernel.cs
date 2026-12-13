#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Input pair and raw p-value for Holm-Bonferroni family-wise error rate adjustment.
/// </summary>
internal readonly record struct HolmBonferroniInput(PairCanonicalKey Pair, double RawPValue);

/// <summary>
/// Single pair result from Holm-Bonferroni step-down multiple-testing adjustment.
/// </summary>
internal readonly record struct HolmBonferroniResultItem(
    PairCanonicalKey Pair,
    int Rank,
    double RawPValue,
    double AdjustedPValue,
    bool IsSignificant);

/// <summary>
/// Single indexed result from Holm-Bonferroni step-down multiple-testing adjustment.
/// </summary>
internal readonly record struct HolmBonferroniIndexedResultItem(
    int OriginalIndex,
    int Rank,
    double RawPValue,
    double AdjustedPValue,
    bool IsSignificant);

/// <summary>
/// Pure Holm-Bonferroni (1979) step-down family-wise error rate (FWER) multiple-testing
/// adjustment kernel operating in double precision with deterministic tie-breaking.
/// Computes adjusted p-values p_tilde_(k) = min(1.0, max_{1 &lt;= j &lt;= k} [(M - j + 1) * p_(j)]).
/// </summary>
internal static class HolmBonferroniKernel
{
    /// <summary>
    /// Applies Holm-Bonferroni step-down FWER adjustment to <paramref name="inputs"/>
    /// at significance level <paramref name="alpha"/>.
    /// Results are ordered by ascending <c>RawPValue</c> with ties broken by
    /// <see cref="PairCanonicalKey.PairId"/> using <see cref="StringComparer.Ordinal"/>.
    /// </summary>
    internal static HolmBonferroniResultItem[] Apply(
        ReadOnlySpan<HolmBonferroniInput> inputs,
        double alpha = PairTradingDefaults.DefaultBhFdrAlpha)
    {
        PairTradingDefaults.ValidateBhFdrAlpha(alpha);

        int count = inputs.Length;
        if (count == 0)
        {
            return Array.Empty<HolmBonferroniResultItem>();
        }

        HolmBonferroniInput[]? pooledBuffer = null;
        try
        {
            pooledBuffer = ArrayPool<HolmBonferroniInput>.Shared.Rent(count);
            Span<HolmBonferroniInput> sorted = pooledBuffer.AsSpan(0, count);
            var seenPairIds = new HashSet<string>(count, StringComparer.Ordinal);

            for (int i = 0; i < count; i++)
            {
                HolmBonferroniInput item = inputs[i];
                if (item.Pair is null)
                {
                    throw new ArgumentException(
                        FormattableString.Invariant($"Holm-Bonferroni input at index {i} has a null pair key."),
                        nameof(inputs));
                }

                if (!seenPairIds.Add(item.Pair.PairId))
                {
                    throw new ArgumentException(
                        $"Duplicate pair key '{item.Pair.PairId}' detected in Holm-Bonferroni inputs.",
                        nameof(inputs));
                }

                if (!double.IsFinite(item.RawPValue) || item.RawPValue < 0.0 || item.RawPValue > 1.0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(inputs),
                        item.RawPValue,
                        FormattableString.Invariant($"Holm-Bonferroni raw p-value at index {i} must be finite and within [0.0, 1.0]."));
                }

                sorted[i] = item;
            }

            sorted.Sort(
                static (left, right) =>
                {
                    int cmp = left.RawPValue.CompareTo(right.RawPValue);
                    if (cmp != 0)
                    {
                        return cmp;
                    }

                    return StringComparer.Ordinal.Compare(left.Pair.PairId, right.Pair.PairId);
                });

            var results = new HolmBonferroniResultItem[count];
            double runningMax = 0.0;

            for (int i = 0; i < count; i++)
            {
                int rank = i + 1;
                int multiplier = count - i;
                double scaled = multiplier * sorted[i].RawPValue;
                if (scaled > runningMax)
                {
                    runningMax = scaled;
                }

                double adjustedPValue = Math.Clamp(runningMax, 0.0, 1.0);
                results[i] = new HolmBonferroniResultItem(
                    Pair: sorted[i].Pair,
                    Rank: rank,
                    RawPValue: sorted[i].RawPValue,
                    AdjustedPValue: adjustedPValue,
                    IsSignificant: adjustedPValue <= alpha);
            }

            return results;
        }
        finally
        {
            if (pooledBuffer is not null)
            {
                ArrayPool<HolmBonferroniInput>.Shared.Return(pooledBuffer, clearArray: true);
            }
        }
    }

    /// <summary>
    /// Applies Holm-Bonferroni step-down FWER adjustment to an indexed sequence of raw p-values
    /// at significance level <paramref name="alpha"/>.
    /// Results are ordered by ascending raw p-value with ties broken deterministically
    /// by ascending original index.
    /// </summary>
    internal static HolmBonferroniIndexedResultItem[] ApplyIndexed(
        ReadOnlySpan<double> rawPValues,
        double alpha = PairTradingDefaults.DefaultBhFdrAlpha)
    {
        PairTradingDefaults.ValidateBhFdrAlpha(alpha);

        int count = rawPValues.Length;
        if (count == 0)
        {
            return Array.Empty<HolmBonferroniIndexedResultItem>();
        }

        IndexedPValue[]? pooledBuffer = null;
        try
        {
            pooledBuffer = ArrayPool<IndexedPValue>.Shared.Rent(count);
            Span<IndexedPValue> sorted = pooledBuffer.AsSpan(0, count);

            for (int i = 0; i < count; i++)
            {
                double pValue = rawPValues[i];
                if (!double.IsFinite(pValue) || pValue < 0.0 || pValue > 1.0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(rawPValues),
                        pValue,
                        FormattableString.Invariant($"Holm-Bonferroni raw p-value at index {i} must be finite and within [0.0, 1.0]."));
                }

                sorted[i] = new IndexedPValue(i, pValue);
            }

            sorted.Sort(
                static (left, right) =>
                {
                    int cmp = left.RawPValue.CompareTo(right.RawPValue);
                    if (cmp != 0)
                    {
                        return cmp;
                    }

                    return left.OriginalIndex.CompareTo(right.OriginalIndex);
                });

            var results = new HolmBonferroniIndexedResultItem[count];
            double runningMax = 0.0;

            for (int i = 0; i < count; i++)
            {
                int rank = i + 1;
                int multiplier = count - i;
                double scaled = multiplier * sorted[i].RawPValue;
                if (scaled > runningMax)
                {
                    runningMax = scaled;
                }

                double adjustedPValue = Math.Clamp(runningMax, 0.0, 1.0);
                results[i] = new HolmBonferroniIndexedResultItem(
                    OriginalIndex: sorted[i].OriginalIndex,
                    Rank: rank,
                    RawPValue: sorted[i].RawPValue,
                    AdjustedPValue: adjustedPValue,
                    IsSignificant: adjustedPValue <= alpha);
            }

            return results;
        }
        finally
        {
            if (pooledBuffer is not null)
            {
                ArrayPool<IndexedPValue>.Shared.Return(pooledBuffer, clearArray: false);
            }
        }
    }

    /// <summary>
    /// Applies Holm-Bonferroni step-down adjustment and returns adjusted p-values aligned
    /// to the original input positions.
    /// </summary>
    internal static double[] AdjustInOriginalOrder(ReadOnlySpan<double> rawPValues)
    {
        int count = rawPValues.Length;
        if (count == 0)
        {
            return Array.Empty<double>();
        }

        HolmBonferroniIndexedResultItem[] sorted = ApplyIndexed(
            rawPValues,
            PairTradingDefaults.DefaultBhFdrAlpha);
        var adjusted = new double[count];
        for (int i = 0; i < count; i++)
        {
            adjusted[sorted[i].OriginalIndex] = sorted[i].AdjustedPValue;
        }

        return adjusted;
    }

    private readonly record struct IndexedPValue(int OriginalIndex, double RawPValue);
}
