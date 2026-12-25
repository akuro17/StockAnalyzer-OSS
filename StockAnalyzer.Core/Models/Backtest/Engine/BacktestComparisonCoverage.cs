using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

namespace StockAnalyzer.Core.Models.Backtest.Engine;

/// <summary>How completely one comparison symbol covers a run's evaluation bars.</summary>
/// <param name="Symbol">The comparison symbol, upper case, in the first spelling the strategy uses.</param>
/// <param name="MissingBars">Evaluation bars on whose date the comparison symbol has no daily bar.</param>
/// <param name="EvaluationBars">Bars of the run's own symbol in the evaluation period (the warm-up bars before it are not counted).</param>
public sealed record BacktestComparisonCoverage(string Symbol, int MissingBars, int EvaluationBars);

/// <summary>Distinct referenced primary periods in one evaluated interval, or counts summed across independent intervals.</summary>
public sealed record BacktestPeriodComparisonCoverage(string Symbol, TimeFrame Frame, long MissingPeriods, long EvaluationPeriods);

/// <summary>Only selected period keys survive a run (not its aligned per-bar series). The value means missing.</summary>
internal sealed record PeriodComparisonEvidence(string Symbol, TimeFrame Frame, ImmutableDictionary<int, bool> Keys)
{
    internal BacktestPeriodComparisonCoverage Counts => new(Symbol, Frame, Keys.Values.LongCount(missing => missing), Keys.Count);

    internal static ImmutableArray<PeriodComparisonEvidence> Union(IEnumerable<PeriodComparisonEvidence> evidence)
    {
        var groups = new Dictionary<(string Symbol, TimeFrame Frame), ImmutableDictionary<int, bool>.Builder>();
        foreach (var entry in evidence)
        {
            if (!groups.TryGetValue((entry.Symbol, entry.Frame), out var keys))
                groups.Add((entry.Symbol, entry.Frame), keys = ImmutableDictionary.CreateBuilder<int, bool>());
            foreach (var (key, missing) in entry.Keys)
            {
                if (keys.TryGetValue(key, out bool known) && known != missing)
                    throw new InvalidOperationException("Inconsistent comparison evidence for the same period in one sample.");
                keys[key] = missing;
            }
        }
        return groups.OrderBy(g => g.Key.Symbol, StringComparer.Ordinal).ThenBy(g => g.Key.Frame)
            .Select(g => new PeriodComparisonEvidence(g.Key.Symbol, g.Key.Frame, g.Value.ToImmutable())).ToImmutableArray();
    }
}
