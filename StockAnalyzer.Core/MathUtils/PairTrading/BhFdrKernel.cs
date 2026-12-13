#nullable enable

using System;
using System.Buffers;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Input pair and raw p-value for Benjamini-Hochberg false discovery rate adjustment.
/// </summary>
internal readonly record struct BhFdrInput(PairCanonicalKey Pair, double RawPValue);

/// <summary>
/// Pure Benjamini-Hochberg (1995) step-up FDR multiple-testing adjustment kernel
/// supporting arbitrary hypothesis count M &gt;= 0 with deterministic tie-breaking.
/// </summary>
internal static class BhFdrKernel
{
    /// <summary>
    /// Applies Benjamini-Hochberg step-up q-value adjustment to <paramref name="inputs"/>
    /// at target false discovery rate <paramref name="alpha"/>.
    /// Results are ordered by ascending <c>RawPValue</c> with ties broken by
    /// <see cref="PairCanonicalKey.PairId"/> using <see cref="StringComparer.Ordinal"/>.
    /// </summary>
    internal static BhFdrResultItem[] Apply(
        ReadOnlySpan<BhFdrInput> inputs,
        double alpha = PairTradingDefaults.DefaultBhFdrAlpha)
    {
        PairTradingDefaults.ValidateBhFdrAlpha(alpha);

        int count = inputs.Length;
        if (count == 0)
        {
            return Array.Empty<BhFdrResultItem>();
        }

        BhFdrInput[] pooledBuffer = ArrayPool<BhFdrInput>.Shared.Rent(count);
        try
        {
            Span<BhFdrInput> sorted = pooledBuffer.AsSpan(0, count);
            var seenPairIds = new HashSet<string>(count, StringComparer.Ordinal);

            for (int i = 0; i < count; i++)
            {
                BhFdrInput item = inputs[i];
                if (item.Pair is null)
                {
                    throw new ArgumentException($"BH-FDR input at index {i} has a null pair key.", nameof(inputs));
                }

                if (!seenPairIds.Add(item.Pair.PairId))
                {
                    throw new ArgumentException(
                        $"Duplicate pair key '{item.Pair.PairId}' detected in BH-FDR inputs.",
                        nameof(inputs));
                }

                if (!double.IsFinite(item.RawPValue) || item.RawPValue < 0.0 || item.RawPValue > 1.0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(inputs),
                        item.RawPValue,
                        $"BH-FDR raw p-value at index {i} must be finite and within [0.0, 1.0].");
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

            var results = new BhFdrResultItem[count];
            double runningMin = 1.0;

            for (int i = count - 1; i >= 0; i--)
            {
                int rank = i + 1;
                double scaled = ((double)count / rank) * sorted[i].RawPValue;
                if (scaled < runningMin)
                {
                    runningMin = scaled;
                }

                double adjustedQValue = Math.Clamp(runningMin, 0.0, 1.0);
                results[i] = new BhFdrResultItem(
                    Pair: sorted[i].Pair,
                    Rank: rank,
                    RawPValue: sorted[i].RawPValue,
                    AdjustedQValue: adjustedQValue,
                    IsSignificant: adjustedQValue <= alpha);
            }

            return results;
        }
        finally
        {
            ArrayPool<BhFdrInput>.Shared.Return(pooledBuffer, clearArray: true);
        }
    }
}
