using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Fundamentals;

namespace StockAnalyzer.Core.Services.Screener;

/// <summary>
/// Single place that finds the point-in-time filed fundamental columns (<see cref="ScreenerFiledColumns"/>)
/// referenced by a Screener condition or sort side and evaluates them once per scan into an
/// <see cref="IScreenerEvaluationContext"/>.
/// </summary>
public static class ScreenerFiledInspector
{
    public static IReadOnlyList<FiledLookupKey> ReferencedColumns(IScreeningCondition? condition)
        => ReferencedColumns(condition, includeRelative: false);

    public static IReadOnlyList<FiledLookupKey> ReferencedColumns(IScreeningCondition? condition, bool includeRelative)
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

        return ColumnsOf(sides, includeRelative);
    }

    public static IReadOnlyList<FiledLookupKey> ReferencedColumns(IEnumerable<ScreenerIndicatorEntry>? entries)
        => ReferencedColumns(entries, extraSide: null);

    public static IReadOnlyList<FiledLookupKey> ReferencedColumns(
        IEnumerable<ScreenerIndicatorEntry>? entries,
        ScreenerIndicatorSideConfig? extraSide)
        => ReferencedColumns(entries, extraSide, includeRelative: false);

    public static IReadOnlyList<FiledLookupKey> ReferencedColumns(
        IEnumerable<ScreenerIndicatorEntry>? entries,
        ScreenerIndicatorSideConfig? extraSide,
        bool includeRelative)
    {
        var sides = new List<ScreenerIndicatorSideConfig?>();
        if (entries is not null)
        {
            foreach (ScreenerIndicatorEntry entry in entries)
            {
                GatherEntry(entry, sides);
            }
        }

        if (extraSide is not null)
        {
            sides.Add(extraSide);
        }

        return ColumnsOf(sides, includeRelative);
    }

    public static bool UsesFiledColumns(IScreeningCondition? condition) => ReferencedColumns(condition).Count > 0;

    public static async Task<IScreenerEvaluationContext> ComputeContextAsync(
        IReadOnlyList<string>? universeSymbols,
        IReadOnlyCollection<FiledLookupKey>? columns,
        IReadOnlyFundamentalsSource? fundamentalsSource,
        ISplitDividendSource? splitDividendSource,
        Func<string, Task<TickerMetadata>> loadMetadata,
        DateOnly? asOfDate,
        IScreenerEvaluationContext? inner,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(loadMetadata);
        if (columns is null || columns.Count == 0 || universeSymbols is null || universeSymbols.Count == 0 || fundamentalsSource is null)
        {
            return inner ?? ScreenerEvaluationContext.Empty;
        }

        var resolvedDefs = new List<(FiledLookupKey Key, ScreenerFiledColumnDefinition Def)>(columns.Count);
        bool needsDerivedMetadata = false;
        bool needsSplitDividend = false;

        foreach (FiledLookupKey key in columns)
        {
            if (!ScreenerFiledColumns.TryFind(key.Member, out ScreenerFiledColumnDefinition def))
            {
                continue;
            }

            resolvedDefs.Add((new FiledLookupKey(def.MemberName, key.FiscalOffset), def));
            if (def.IsDerived)
            {
                needsDerivedMetadata = true;
                if (RequiresSplitDividend(def.MemberName))
                {
                    needsSplitDividend = true;
                }
            }
        }

        if (resolvedDefs.Count == 0)
        {
            return inner ?? ScreenerEvaluationContext.Empty;
        }

        DateOnly effectiveAsOfDate = PointInTimeResolver.ResolveAsOfDate(asOfDate ?? inner?.AsOfDate, timeProvider);
        var valuesByColumn = new Dictionary<FiledLookupKey, Dictionary<string, FiledValue>>(resolvedDefs.Count, FiledLookupKeyComparer.Instance);
        foreach ((FiledLookupKey key, _) in resolvedDefs)
        {
            valuesByColumn[key] = new Dictionary<string, FiledValue>(StringComparer.OrdinalIgnoreCase);
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string symbol in universeSymbols)
        {
            if (string.IsNullOrWhiteSpace(symbol) || !seen.Add(symbol))
            {
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();

            FundamentalsReadResult factsResult = await fundamentalsSource.LoadFactsAsync(symbol, cancellationToken).ConfigureAwait(false);
            bool hasStore = factsResult.Status == FundamentalsReadStatus.Read;
            PointInTimeContext pitContext = PointInTimeResolver.Prepare(factsResult.Facts, effectiveAsOfDate, hasStore: hasStore);

            SplitDividendHistory? splitHistory = needsSplitDividend && splitDividendSource is not null
                ? await splitDividendSource.LoadHistoryAsync(symbol, cancellationToken).ConfigureAwait(false)
                : null;
            TickerMetadata? metadata = needsDerivedMetadata
                ? await loadMetadata(symbol).ConfigureAwait(false)
                : null;

            foreach ((FiledLookupKey key, ScreenerFiledColumnDefinition def) in resolvedDefs)
            {
                FiledValue evaluated = def.IsDerived
                    ? FiledMetricsCalculator.EvaluateMetric(pitContext, def.MemberName, key.FiscalOffset, splitHistory, metadata)
                    : pitContext.Resolve(def.SourceKey, key.FiscalOffset).Value;

                valuesByColumn[key][symbol] = evaluated;
            }
        }

        var readOnlyMap = new Dictionary<FiledLookupKey, IReadOnlyDictionary<string, FiledValue>>(valuesByColumn.Count, FiledLookupKeyComparer.Instance);
        foreach (KeyValuePair<FiledLookupKey, Dictionary<string, FiledValue>> kvp in valuesByColumn)
        {
            readOnlyMap[kvp.Key] = kvp.Value;
        }

        return ScreenerEvaluationContext.WithFiled(inner, readOnlyMap);
    }

    public static bool RequiresSplitDividend(string memberName) => memberName switch
    {
        "FiledMarketCap"
            or "FiledEnterpriseValue"
            or "FiledMarketCapToNcav"
            or "FiledEarningsYieldEv"
            or "FiledAcquirersMultiple"
            or "FiledShareholderYield"
            or "FiledPriceToBook"
            or "FiledPe3yAvg"
            or "FiledEpsGrowth10y"
            or "FiledConsecutiveDividendYears"
            or "FiledFScore"
            or "FiledFScoreSignals"
            or "FiledAltmanZ" => true,
        _ => false
    };

    private static IReadOnlyList<FiledLookupKey> ColumnsOf(List<ScreenerIndicatorSideConfig?> sides, bool includeRelative)
    {
        var keys = new List<FiledLookupKey>();
        var seen = new HashSet<FiledLookupKey>(FiledLookupKeyComparer.Instance);

        foreach (ScreenerIndicatorSideConfig? side in sides)
        {
            if (ScreenerFiledColumns.TryResolve(side, out ScreenerFiledColumnDefinition def))
            {
                var key = new FiledLookupKey(def.MemberName, side!.FiscalOffset);
                if (seen.Add(key))
                {
                    keys.Add(key);
                }
            }
            else if (includeRelative && ScreenerCrossSectionalColumns.TryGetFiledKey(side, out var relativeKey) && seen.Add(relativeKey))
            {
                keys.Add(relativeKey);
            }
        }

        return keys;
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
