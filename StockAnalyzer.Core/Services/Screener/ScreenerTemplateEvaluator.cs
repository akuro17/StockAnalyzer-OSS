using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Models.Templates;
using StockAnalyzer.Core.Services.Analysis;

namespace StockAnalyzer.Core.Services.Screener;

public sealed class ScreenerTemplateUnavailableException(ScreenerScanViolation violation)
    : InvalidOperationException($"Template cannot run in side-frame mode: {violation.Reason}.")
{
    public ScreenerScanViolation Violation { get; } = violation;
}

/// <summary>
/// New, standalone evaluator (not a modification of <see cref="IScreenerService"/> or the Screener
/// tab's own <c>ScreenerViewModel.ScanAsync</c>): reuses the same entry-combination convention those
/// already establish - evaluate each enabled entry via <see cref="IScreenerService.ScreenAsync"/> in
/// order, then union or intersect it into the running result according to the PRECEDING entry's
/// <see cref="LogicalOperator"/> (Or unions, And/anything else intersects) - without changing either
/// existing implementation's behavior.
/// </summary>
public sealed class ScreenerTemplateEvaluator : IScreenerTemplateEvaluator
{
    private readonly IScreenerService _screenerService;
    private readonly IRsRatingClosesProvider? _rsRatingClosesProvider;
    private readonly IMarketBreadthSeriesProvider? _marketBreadthProvider;

    public ScreenerTemplateEvaluator(
        IScreenerService screenerService,
        IRsRatingClosesProvider? rsRatingClosesProvider = null,
        IMarketBreadthSeriesProvider? marketBreadthProvider = null)
    {
        _screenerService = screenerService;
        _rsRatingClosesProvider = rsRatingClosesProvider;
        _marketBreadthProvider = marketBreadthProvider;
    }

    public Task<HashSet<string>> EvaluateAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IProgress<int>? progress,
        CancellationToken ct)
        => EvaluateAsync(symbols, template, timeFrame, secondary: null, evaluationContext: null, progress, ct);

    public Task<HashSet<string>> EvaluateAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IScreenerSecondaryCandles? secondary,
        IProgress<int>? progress,
        CancellationToken ct)
        => EvaluateAsync(symbols, template, timeFrame, secondary, evaluationContext: null, progress, ct);

    public async Task<HashSet<string>> EvaluateAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        TimeFrame timeFrame,
        IScreenerSecondaryCandles? secondary,
        IScreenerEvaluationContext? evaluationContext,
        IProgress<int>? progress,
        CancellationToken ct)
    {
        var entries = template.Entries.Where(e => e.IsEnabled).ToList();
        if (entries.Count == 0 || symbols.Count == 0)
        {
            return new HashSet<string>();
        }

        IScreenerEvaluationContext? sharedContext = evaluationContext;
        DateOnly? asOfDate = sharedContext?.AsOfDate;
        if (sharedContext == null && _rsRatingClosesProvider != null && ScreenerRsRatingInspector.UsesRsRating(entries))
        {
            sharedContext = await ScreenerRsRatingInspector
                .ComputeContextAsync(_rsRatingClosesProvider, symbols, asOfDate: null, ct)
                .ConfigureAwait(false);
        }

        if (_marketBreadthProvider != null)
        {
            var breadthKeys = ScreenerUniverseBreadthInspector.Inspect(entries, timeFrame, sideFramesMode: false, asOfDate);
            if (breadthKeys.Count > 0)
            {
                sharedContext = await ScreenerUniverseBreadthInspector
                    .ComputeContextAsync(_marketBreadthProvider, breadthKeys, sharedContext, timeFrame, ct)
                    .ConfigureAwait(false);
            }
        }

        sharedContext = await ScoreCrossSectionalColumnsOnceAsync(symbols, entries, sharedContext, asOfDate, ct).ConfigureAwait(false);
        sharedContext = await ComputeFiledColumnsOnceAsync(symbols, entries, sharedContext, asOfDate, ct).ConfigureAwait(false);

        HashSet<string>? combined = null;
        var symbolList = symbols.ToList();

        for (int i = 0; i < entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            var entry = entries[i];
            // Without comparison-symbol bars or cross-sectional context the original overload runs.
            var hits = (secondary == null && sharedContext == null)
                ? await _screenerService.ScreenAsync(symbolList, entry, timeFrame, progress!, ct)
                : await _screenerService.ScreenAsync(symbolList, entry, timeFrame, secondary, sharedContext, progress!, ct);
            var hitSet = new HashSet<string>(hits);

            if (combined == null)
            {
                combined = hitSet;
            }
            else if (entries[i - 1].LogicalOperator == LogicalOperator.Or)
            {
                combined.UnionWith(hitSet);
            }
            else
            {
                combined.IntersectWith(hitSet);
            }
        }

        return combined ?? new HashSet<string>();
    }

    public async Task<HashSet<string>> EvaluateWithSideFramesAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        ScreenerBarSelection selection,
        IProgress<int>? progress,
        CancellationToken ct)
        => (await EvaluateWithSideFramesReportAsync(symbols, template, selection, progress, ct).ConfigureAwait(false)).Matched.ToHashSet();

    public Task<ScreenerSideFramesResult> EvaluateWithSideFramesReportAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        ScreenerBarSelection selection,
        IProgress<int>? progress,
        CancellationToken ct)
        => EvaluateWithSideFramesReportAsync(symbols, template, selection, evaluationContext: null, progress, ct);

    public async Task<ScreenerSideFramesResult> EvaluateWithSideFramesReportAsync(
        IReadOnlyList<string> symbols,
        ScreenerIndicatorTemplate template,
        ScreenerBarSelection selection,
        IScreenerEvaluationContext? evaluationContext,
        IProgress<int>? progress,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(selection);
        ct.ThrowIfCancellationRequested();
        if (ScreenerScanRules.SideFrameTemplateViolation(template) is { } refusal)
            throw new ScreenerTemplateUnavailableException(refusal);

        var entries = template.Entries.Where(e => e.IsEnabled).ToList();
        if (entries.Count == 0 || symbols.Count == 0)
        {
            return new ScreenerSideFramesResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<ScreenerFrameReport>());
        }

        DateOnly? asOfDate = selection.AsOfDate ?? evaluationContext?.AsOfDate;
        IScreenerEvaluationContext? sharedContext = selection.AsOfDate is { } asOf
            ? ScreenerEvaluationContext.ForAsOfDate(asOf, evaluationContext)
            : evaluationContext;
        if (sharedContext == null && _rsRatingClosesProvider != null && ScreenerRsRatingInspector.UsesRsRating(entries))
        {
            sharedContext = await ScreenerRsRatingInspector
                .ComputeContextAsync(_rsRatingClosesProvider, symbols, asOfDate: null, ct)
                .ConfigureAwait(false);
        }

        if (_marketBreadthProvider != null)
        {
            var breadthKeys = ScreenerUniverseBreadthInspector.Inspect(entries, TimeFrame.D1, sideFramesMode: true, asOfDate);
            if (breadthKeys.Count > 0)
            {
                sharedContext = await ScreenerUniverseBreadthInspector
                    .ComputeContextAsync(_marketBreadthProvider, breadthKeys, sharedContext, scanTimeFrame: null, ct)
                    .ConfigureAwait(false);
            }
        }

        sharedContext = await ScoreCrossSectionalColumnsOnceAsync(symbols, entries, sharedContext, asOfDate, ct).ConfigureAwait(false);
        sharedContext = await ComputeFiledColumnsOnceAsync(symbols, entries, sharedContext, asOfDate, ct).ConfigureAwait(false);

        // The same fold as EvaluateAsync (the preceding entry's LogicalOperator: Or unions, anything else intersects); only the scan of one entry differs.
        HashSet<string>? combined = null;
        var scans = new List<ScreenerSideFramesResult>(entries.Count);
        var symbolList = symbols.ToList();

        for (int i = 0; i < entries.Count; i++)
        {
            ct.ThrowIfCancellationRequested();

            ScreenerSideFramesResult scan = sharedContext == null
                ? await _screenerService.ScreenWithSideFramesAsync(symbolList, entries[i], selection, progress!, ct)
                : await _screenerService.ScreenWithSideFramesAsync(symbolList, entries[i], selection, sharedContext, progress!, ct);
            scans.Add(scan);
            var hitSet = new HashSet<string>(scan.Matched);

            if (combined == null)
            {
                combined = hitSet;
            }
            else if (entries[i - 1].LogicalOperator == LogicalOperator.Or)
            {
                combined.UnionWith(hitSet);
            }
            else
            {
                combined.IntersectWith(hitSet);
            }
        }

        return Merge(combined ?? new HashSet<string>(), scans);
    }

    /// <summary>
    /// Scores the relative columns (percentile, quartile, sector Z) the enabled <paramref name="entries"/> read ONCE for the whole template, so that the scan of each entry finds them in
    /// the shared context instead of scoring them again (as RS Rating and the universe breadth are computed once). Today's snapshot: with an as-of date nothing is scored.
    /// </summary>
    private async Task<IScreenerEvaluationContext?> ScoreCrossSectionalColumnsOnceAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyList<ScreenerIndicatorEntry> entries,
        IScreenerEvaluationContext? sharedContext,
        DateOnly? asOfDate,
        CancellationToken ct)
    {
        if (asOfDate is not null)
        {
            return sharedContext;
        }

        // RS Rating is used but this evaluator has no provider to compute it: the service computes it itself, but only for a scan that is given no context. A context made
        // here would suppress that, so the scans keep scoring the relative columns themselves (the answer is the same, the metadata is read once more per entry).
        if (sharedContext == null && ScreenerRsRatingInspector.UsesRsRating(entries))
        {
            return sharedContext;
        }

        List<string> metrics = ScreenerCrossSectionalInspector.ReferencedMetrics(entries)
            .Where(metric => !(sharedContext?.HasCrossSectionalMetric(metric) ?? false))
            .ToList();
        return metrics.Count == 0
            ? sharedContext
            : await _screenerService.ScoreCrossSectionalColumnsAsync(symbols, metrics, sharedContext, ct).ConfigureAwait(false);
    }

    private async Task<IScreenerEvaluationContext?> ComputeFiledColumnsOnceAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyList<ScreenerIndicatorEntry> entries,
        IScreenerEvaluationContext? sharedContext,
        DateOnly? asOfDate,
        CancellationToken ct)
    {
        // Preserve the existing RS Rating ownership rule when this evaluator has no provider to precompute RS Rating.
        if (sharedContext == null && ScreenerRsRatingInspector.UsesRsRating(entries))
        {
            return sharedContext;
        }

        List<FiledLookupKey> columns = ScreenerFiledInspector.ReferencedColumns(entries, extraSide: null, includeRelative: asOfDate is null)
            .Where(col => !(sharedContext?.HasFiled(col.Member, col.FiscalOffset) ?? false))
            .ToList();
        if (columns.Count > 0)
        {
            sharedContext = await _screenerService.EvaluateFiledColumnsAsync(symbols, columns, asOfDate, sharedContext, ct).ConfigureAwait(false);
        }

        return asOfDate.HasValue ? sharedContext : await _screenerService.ScoreFiledCrossSectionalColumnsAsync(
            symbols, ScreenerCrossSectionalInspector.ReferencedFiledMetrics(entries), sharedContext, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The matched symbols with the reports of the entry scans merged. Every entry scans the same symbols over the same selection, so the symbols without bars and the partial
    /// periods of a frame are the same for each entry that reads it (united here), and so is the number of skipped partial bars (the largest is kept).
    /// </summary>
    private static ScreenerSideFramesResult Merge(HashSet<string> matched, IReadOnlyList<ScreenerSideFramesResult> scans)
    {
        var withoutDaily = new SortedSet<string>(StringComparer.Ordinal);
        var frames = new Dictionary<TimeFrame, (SortedSet<string> Without, SortedSet<DateOnly> Starts, int Skipped)>();
        foreach (ScreenerSideFramesResult scan in scans)
        {
            withoutDaily.UnionWith(scan.SymbolsWithoutDailyBars);
            foreach (ScreenerFrameReport report in scan.Frames)
            {
                if (!frames.TryGetValue(report.Frame, out var merged))
                {
                    merged = (new SortedSet<string>(StringComparer.Ordinal), new SortedSet<DateOnly>(), 0);
                }

                merged.Without.UnionWith(report.SymbolsWithoutBars);
                merged.Starts.UnionWith(report.PartialLastBarPeriodStarts);
                frames[report.Frame] = (merged.Without, merged.Starts, Math.Max(merged.Skipped, report.SkippedPartialBarCount));
            }
        }

        List<TimeFrame> order = DataServiceTimeFrames.Supported.ToList();
        var reports = frames
            .OrderBy(pair => order.IndexOf(pair.Key))
            .Select(pair => new ScreenerFrameReport(pair.Key, pair.Value.Without.ToList(), pair.Value.Starts.ToList(), pair.Value.Skipped))
            .ToList();
        return new ScreenerSideFramesResult(matched.ToList(), withoutDaily.ToList(), reports);
    }
}
