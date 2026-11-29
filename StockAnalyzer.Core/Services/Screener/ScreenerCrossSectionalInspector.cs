using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>
/// Single place that finds the cross-sectional (relative) columns a Screener condition reads (<see cref="ScreenerCrossSectionalColumns"/>) and computes them once per scan
/// over the scanned symbols, in two passes like RS Rating: pass 1 here (the metadata of every symbol, one calculator run per referenced metric), pass 2 the per-symbol
/// evaluation that looks the scores up in the <see cref="IScreenerEvaluationContext"/>.
/// </summary>
public static class ScreenerCrossSectionalInspector
{
    /// <summary>The distinct metric members (canonical registry names) behind the cross-sectional columns that enabled sides of <paramref name="condition"/> read, in order of first use.</summary>
    public static IReadOnlyList<string> ReferencedMetrics(IScreeningCondition? condition)
    {
        var sides = new List<ScreenerIndicatorSideConfig?>();
        switch (condition)
        {
            case ScreenerIndicatorEntry entry:
                GatherEntry(entry, sides);
                break;
            case ScreenerConditionTreeCondition tree:
                GatherNode(tree.Root, sides);
                break;
        }

        return MetricsOf(sides);
    }

    /// <summary>The distinct metric members read by the enabled <paramref name="entries"/>, in order of first use (for a caller that holds the comparisons, not the condition).</summary>
    public static IReadOnlyList<string> ReferencedMetrics(IEnumerable<ScreenerIndicatorEntry>? entries)
    {
        var sides = new List<ScreenerIndicatorSideConfig?>();
        if (entries is not null)
        {
            foreach (ScreenerIndicatorEntry entry in entries)
            {
                GatherEntry(entry, sides);
            }
        }

        return MetricsOf(sides);
    }

    private static IReadOnlyList<string> MetricsOf(List<ScreenerIndicatorSideConfig?> sides)
    {
        var metrics = new List<string>();
        foreach (ScreenerIndicatorSideConfig? side in sides)
        {
            if (ScreenerCrossSectionalColumns.TryResolve(side, out CrossSectionalColumnDefinition definition) && !metrics.Contains(definition.MetricMember))
            {
                metrics.Add(definition.MetricMember);
            }
        }

        return metrics;
    }

    /// <summary>True when an enabled side of <paramref name="condition"/> reads a cross-sectional column.</summary>
    public static bool UsesCrossSectional(IScreeningCondition? condition) => ReferencedMetrics(condition).Count > 0;

    /// <summary>
    /// Scores every symbol of <paramref name="universeSymbols"/> for each of <paramref name="metrics"/> (pass 1) and returns a context that answers
    /// <see cref="IScreenerEvaluationContext.GetCrossSectionalScore"/> and delegates everything else to <paramref name="inner"/>. The metadata of each distinct symbol is read once
    /// (<paramref name="loadMetadata"/>); a metric that is not listed is not computed. The null values of a metric are left out of its population (no filter on the sign).
    /// Returns <paramref name="inner"/> (or <see cref="ScreenerEvaluationContext.Empty"/>) without reading anything when there is no metric or no symbol.
    /// </summary>
    public static async Task<IScreenerEvaluationContext> ComputeContextAsync(
        IReadOnlyList<string>? universeSymbols,
        IReadOnlyCollection<string>? metrics,
        Func<string, Task<TickerMetadata>> loadMetadata,
        IScreenerEvaluationContext? inner,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loadMetadata);
        if (metrics is null || metrics.Count == 0 || universeSymbols is null || universeSymbols.Count == 0)
        {
            return inner ?? ScreenerEvaluationContext.Empty;
        }

        var observations = new Dictionary<string, List<CrossSectionalObservation>>(metrics.Count, StringComparer.Ordinal);
        foreach (string metric in metrics)
        {
            observations[metric] = new List<CrossSectionalObservation>(universeSymbols.Count);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string symbol in universeSymbols)
        {
            if (string.IsNullOrWhiteSpace(symbol) || !seen.Add(symbol))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            TickerMetadata metadata = await loadMetadata(symbol).ConfigureAwait(false);
            foreach (string metric in metrics)
            {
                // The same read a plain Column condition does, so the value is the one the user sees in the metric's own column.
                decimal? value = ScreenerValueExtractor.Default.ExtractMetadataColumnValue(metadata, metric);
                observations[metric].Add(new CrossSectionalObservation(symbol, metadata.Sector, value));
            }
        }

        var scores = new Dictionary<string, IReadOnlyDictionary<string, CrossSectionalScore>>(metrics.Count, StringComparer.Ordinal);
        foreach (string metric in metrics)
        {
            scores[metric] = CrossSectionalMetricCalculator.Calculate(observations[metric]);
        }

        return ScreenerEvaluationContext.WithCrossSectional(inner, scores);
    }

    private static void GatherNode(IScreenerConditionNode? node, List<ScreenerIndicatorSideConfig?> into)
    {
        switch (node)
        {
            case ScreenerConditionLeaf leaf:
                GatherEntry(leaf.Entry, into);
                break;
            case ScreenerConditionGroup group:
                for (int i = 0; i < group.Children.Length; i++)
                {
                    GatherNode(group.Children[i], into);
                }

                break;
        }
    }

    private static void GatherEntry(ScreenerIndicatorEntry entry, List<ScreenerIndicatorSideConfig?> into)
    {
        if (!entry.IsEnabled)
        {
            return;
        }

        into.Add(entry.LeftHand);
        if (entry.TargetMode == RightHandTargetMode.Indicator)
        {
            into.Add(entry.RightHand);
        }
    }
}
