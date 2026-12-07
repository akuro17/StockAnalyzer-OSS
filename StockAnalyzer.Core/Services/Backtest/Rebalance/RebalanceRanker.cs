using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

internal readonly record struct RebalanceRankSelection(
    IReadOnlyList<RebalanceSelectedEntry> Selected,
    int MissingRankValueCount);

/// <summary>
/// Pure multi-key competition ranker (<c>1, 2, 2, 4</c>) across filtered candidates on a single evaluation date.
/// Candidates missing any rank-key value are dropped and counted; ties break by symbol ordinal ascending.
/// </summary>
internal static class RebalanceRanker
{
    public static RebalanceRankSelection RankAndSelect(
        IReadOnlyList<string> candidates,
        IReadOnlyList<RebalanceRankKey> rankKeys,
        int holdings,
        Func<string, ScreenerIndicatorSideConfig, decimal?> evaluateSide,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0)
        {
            return new RebalanceRankSelection(Array.Empty<RebalanceSelectedEntry>(), MissingRankValueCount: 0);
        }

        int candidateCount = candidates.Count;
        int keyCount = rankKeys.Count;
        var hasAnyNull = new bool[candidateCount];
        var scoreSums = new decimal[candidateCount];

        var keyValues = new List<(int CandidateIndex, decimal Value)>(candidateCount);
        for (int k = 0; k < keyCount; k++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RebalanceRankKey key = rankKeys[k];
            keyValues.Clear();

            for (int c = 0; c < candidateCount; c++)
            {
                decimal? val = evaluateSide(candidates[c], key.Side);
                if (val is { } present)
                {
                    keyValues.Add((c, present));
                }
                else
                {
                    hasAnyNull[c] = true;
                }
            }

            if (keyValues.Count == 0)
            {
                continue;
            }

            bool descending = key.Direction == RebalanceSortDirection.Descending;
            keyValues.Sort((a, b) => descending ? b.Value.CompareTo(a.Value) : a.Value.CompareTo(b.Value));

            int currentRank = 1;
            scoreSums[keyValues[0].CandidateIndex] += currentRank;
            for (int i = 1; i < keyValues.Count; i++)
            {
                if (keyValues[i].Value != keyValues[i - 1].Value)
                {
                    currentRank = i + 1;
                }

                scoreSums[keyValues[i].CandidateIndex] += currentRank;
            }
        }

        int missingCount = 0;
        var eligible = new List<(string Symbol, decimal Score)>(candidateCount);
        for (int c = 0; c < candidateCount; c++)
        {
            if (hasAnyNull[c])
            {
                missingCount++;
                continue;
            }

            eligible.Add((candidates[c], scoreSums[c]));
        }

        if (eligible.Count == 0)
        {
            return new RebalanceRankSelection(Array.Empty<RebalanceSelectedEntry>(), missingCount);
        }

        eligible.Sort(static (a, b) =>
        {
            int scoreCmp = a.Score.CompareTo(b.Score);
            return scoreCmp != 0 ? scoreCmp : StringComparer.Ordinal.Compare(a.Symbol, b.Symbol);
        });

        int take = Math.Min(holdings, eligible.Count);
        var selected = new List<RebalanceSelectedEntry>(take);
        for (int i = 0; i < take; i++)
        {
            selected.Add(new RebalanceSelectedEntry(eligible[i].Symbol, eligible[i].Score, TargetQuantity: 0m));
        }

        return new RebalanceRankSelection(selected, missingCount);
    }
}
