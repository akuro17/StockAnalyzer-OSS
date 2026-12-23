using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

internal readonly record struct RebalanceRankSelection(IReadOnlyList<RebalanceSelectedEntry> Selected, int MissingRankValueCount)
{
    public RebalanceRankDetails? Details { get; init; }
}

internal static class RebalanceRanker
{
    internal readonly record struct Ranked(string Symbol, int CandidateIndex, decimal CompetitionSum, decimal SelectionScore);

    // Valid for one evaluation only. Membership decides which rows to disclose, not the denominator of any key.
    internal sealed class Ranking(List<Ranked> eligible, int count, RebalanceRankMode mode,
        RebalanceRankPopulation[]? populations, RebalanceRankContribution[,]? contributions)
    {
        internal IReadOnlyList<Ranked> Eligible => eligible;

        internal RebalanceRankSelection SelectTop(int holdings)
            => Select(holdings, 0, null);

        internal RebalanceRankSelection Select(int holdings, int buffer, IReadOnlyDictionary<string, decimal>? actual)
        {
            int take = Math.Min(holdings, eligible.Count);
            int[]? indexes = null;
            if (buffer > 0 && actual is { Count: > 0 } && take > 0)
            {
                int end = (int)Math.Min(eligible.Count, (long)holdings + buffer);
                indexes = new int[take];
                var kept = new HashSet<int>();
                int n = 0;
                for (int i = 0; i < end && n < take; i++)
                    if (actual.TryGetValue(eligible[i].Symbol, out decimal qty) && qty > 0m)
                    {
                        indexes[n++] = i;
                        kept.Add(i);
                    }
                for (int i = 0; n < take; i++)
                    if (!kept.Contains(i)) indexes[n++] = i;
                Array.Sort(indexes);
            }
            var entries = new RebalanceSelectedEntry[take];
            var explanations = populations is not null ? new RebalanceRankExplanation[take] : null;
            for (int i = 0; i < take; i++)
            {
                int ordinalIndex = indexes?[i] ?? i;
                Ranked row = eligible[ordinalIndex];
                entries[i] = new RebalanceSelectedEntry(row.Symbol, row.CompetitionSum, 0m)
                {
                    SelectionScore = mode == RebalanceRankMode.MidrankPercentile ? row.SelectionScore : null
                };
                if (explanations is not null) explanations[i] = Explain(ordinalIndex);
            }
            return new RebalanceRankSelection(entries, count - eligible.Count)
            {
                Details = explanations is null ? null : new(mode, count, eligible.Count, populations!, explanations)
            };
        }

        // Index into the same sorted eligible collection; no new market read or re-ranking.
        internal RebalanceRankExplanation Explain(int ordinalIndex)
        {
            if (contributions is null || populations is null) throw new InvalidOperationException("Details were not requested.");
            Ranked row = eligible[ordinalIndex];
            var keys = new RebalanceRankContribution[populations.Length];
            for (int k = 0; k < keys.Length; k++) keys[k] = contributions[k, row.CandidateIndex];
            return new(row.Symbol, ordinalIndex + 1, row.SelectionScore, keys);
        }
    }

    public static RebalanceRankSelection RankAndSelect(
        IReadOnlyList<string> candidates, IReadOnlyList<RebalanceRankKey> rankKeys, int holdings,
        Func<string, ScreenerIndicatorSideConfig, decimal?> evaluateSide, CancellationToken cancellationToken)
        => Rank(candidates, rankKeys, RebalanceRankMode.CompetitionRank, false, evaluateSide, cancellationToken).SelectTop(holdings);

    internal static Ranking Rank(IReadOnlyList<string> candidates, IReadOnlyList<RebalanceRankKey> rankKeys,
        RebalanceRankMode mode, bool details, Func<string, ScreenerIndicatorSideConfig, decimal?> evaluateSide,
        CancellationToken cancellationToken)
    {
        int count = candidates.Count;
        var missing = new bool[count];
        var ranks = new decimal[count];
        var points = mode == RebalanceRankMode.MidrankPercentile ? new decimal[count] : null;
        var observations = points is not null ? new List<CrossSectionalObservation>(count) : null;
        var populations = details ? new RebalanceRankPopulation[rankKeys.Count] : null;
        var contributions = details ? new RebalanceRankContribution[rankKeys.Count, count] : null;
        var values = new List<(int Index, decimal Value)>(count);
        for (int k = 0; k < rankKeys.Count; k++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RebalanceRankKey key = rankKeys[k];
            values.Clear();
            observations?.Clear();
            for (int i = 0; i < count; i++)
            {
                if (evaluateSide(candidates[i], key.Side) is { } value)
                {
                    values.Add((i, value));
                    observations?.Add(new(candidates[i], null, value));
                }
                else missing[i] = true;
            }
            if (populations is not null) populations[k] = new(k, key.Direction, values.Count);
            var percentiles = observations is null ? null : CrossSectionalMetricCalculator.Calculate(observations);
            bool descending = key.Direction == RebalanceSortDirection.Descending;
            values.Sort((a,b) => descending ? b.Value.CompareTo(a.Value) : a.Value.CompareTo(b.Value));
            int rank = 1;
            for (int n = 0; n < values.Count; n++)
            {
                var (index, value) = values[n];
                if (n != 0 && value != values[n - 1].Value) rank = n + 1;
                ranks[index] = checked(ranks[index] + rank);
                decimal q = rank;
                decimal? raw = null;
                if (points is not null)
                {
                    decimal percentile = percentiles![candidates[index]].Percentile;
                    raw = percentile;
                    q = descending ? 100m - percentile : percentile;
                    // The order and intermediate decimal rounding are part of the selection contract.
                    points[index] = checked(points[index] + q);
                }
                if (contributions is not null) contributions[k,index] = new(k, value, q, rank, raw);
            }
        }
        var eligible = new List<Ranked>(count);
        for (int i = 0; i < count; i++)
        {
            if (!missing[i]) eligible.Add(new(candidates[i], i, ranks[i], points?[i] ?? ranks[i]));
        }
        eligible.Sort(static (a,b) =>
        {
            int cmp = a.SelectionScore.CompareTo(b.SelectionScore);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Symbol,b.Symbol);
        });
        return new Ranking(eligible, count, mode, populations, contributions);
    }
}
