using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services.Screener;

namespace StockAnalyzer.Core.Services;

public interface IScreenerService
{
    /// <summary>GUI mixed-frame comparison scan with values from the same target and comparison windows.</summary>
    Task<ScreenerComparisonFrameResult> ScreenWithComparisonFramesAsync(
        List<string> symbols, IScreeningCondition condition, bool completeBarsOnly,
        Models.Screener.IScreenerEvaluationContext? evaluationContext, IProgress<int> progress, CancellationToken ct)
        => throw new NotSupportedException($"{GetType().Name} cannot supply comparison data on side frames.");

    Task<List<string>> ScreenAsync(
        ScreeningCriteria criteria,
        IProgress<int> progress,
        CancellationToken ct);

    Task<List<string>> ScreenAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        IProgress<int> progress,
        CancellationToken ct);

    /// <summary>
    /// The scan of the overload above with the bars of the comparison symbols, which the indicators that compare two tickers read. They are loaded once by
    /// the caller and shared by the evaluation of every symbol. A service that does not read them refuses them instead of ignoring them silently;
    /// null is the overload above.
    /// </summary>
    Task<List<string>> ScreenAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        Models.Screener.IScreenerSecondaryCandles? secondary,
        IProgress<int> progress,
        CancellationToken ct)
    {
        if (secondary != null)
        {
            throw new NotSupportedException($"{GetType().Name} does not evaluate indicators that compare two tickers.");
        }

        return ScreenAsync(symbols, condition, timeFrame, progress, ct);
    }

    /// <summary>
    /// The scan of the overload above with a precomputed cross-sectional evaluation context (such as RS Rating across the screened universe).
    /// When <paramref name="evaluationContext"/> is null, an implementation that supports on-demand cross-sectional calculation resolves it when needed.
    /// </summary>
    Task<List<string>> ScreenAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        Models.Screener.IScreenerSecondaryCandles? secondary,
        Models.Screener.IScreenerEvaluationContext? evaluationContext,
        IProgress<int> progress,
        CancellationToken ct)
    {
        if (evaluationContext != null)
        {
            throw new NotSupportedException($"{GetType().Name} does not evaluate cross-sectional screener contexts.");
        }

        return ScreenAsync(symbols, condition, timeFrame, secondary, progress, ct);
    }

    /// <summary>
    /// Scores the relative Screener columns (<see cref="Models.Screener.ScreenerCrossSectionalColumns"/>) of <paramref name="metrics"/> over <paramref name="symbols"/> once and chains
    /// them onto <paramref name="baseContext"/>, so that a caller that runs several scans over the same symbols (one per entry of a template) does not score them for every scan
    /// (the scan skips a metric the context already holds). Returns <paramref name="baseContext"/> unchanged for no metric, no symbol or a context of an as-of date; a service that
    /// does not read metadata leaves the scoring to its own scans.
    /// </summary>
    Task<Models.Screener.IScreenerEvaluationContext?> ScoreCrossSectionalColumnsAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<string> metrics,
        Models.Screener.IScreenerEvaluationContext? baseContext,
        CancellationToken ct)
        => Task.FromResult(baseContext);

    /// <summary>Scores the computed Filed values across the full scan, independently for each fiscal year.</summary>
    Task<Models.Screener.IScreenerEvaluationContext?> ScoreFiledCrossSectionalColumnsAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<Models.Screener.FiledLookupKey> metrics,
        Models.Screener.IScreenerEvaluationContext? baseContext,
        CancellationToken ct) => Task.FromResult(baseContext);

    /// <summary>
    /// Precomputes point-in-time filed fundamental columns (<see cref="Models.Screener.ScreenerFiledColumns"/>) across <paramref name="symbols"/>
    /// (both with and without <paramref name="asOfDate"/>) and chains them onto <paramref name="baseContext"/>.
    /// </summary>
    Task<Models.Screener.IScreenerEvaluationContext?> EvaluateFiledColumnsAsync(
        IReadOnlyList<string> symbols,
        IReadOnlyCollection<Models.Screener.FiledLookupKey> columns,
        DateOnly? asOfDate,
        Models.Screener.IScreenerEvaluationContext? baseContext,
        CancellationToken ct)
        => Task.FromResult(baseContext);

    /// <summary>
    /// Reads the bars of the comparison symbols a condition names (<see cref="Models.Screener.ScreenerComparisonRequirement.Spellings"/>), once, for the scan of the overload above.
    /// The bars come from the same data service and are the whole stored history of each instrument, not as many as the screened symbols have: a comparison symbol
    /// that trades on more days needs more bars to cover the same dates, so <paramref name="condition"/> does not size this read.
    /// Every spelling of one instrument (<c>7203.T</c> / <c>7203-T</c>) is registered, so each lookup is an exact hit, and an instrument without bars is absent
    /// (<c>Get</c> returns null for it). A service that does not read them refuses instead of answering with nothing.
    /// </summary>
    Task<Models.Screener.IScreenerSecondaryCandles> LoadComparisonCandlesAsync(
        IReadOnlyList<string> spellings,
        TimeFrame timeFrame,
        IScreeningCondition condition,
        CancellationToken ct)
        => throw new NotSupportedException($"{GetType().Name} does not load the bars of comparison symbols.");

    /// <summary>
    /// The scan of the overload above over the bars of a <see cref="ScreenerBarSelection"/>: the daily history is aggregated to the weekly or monthly frame the way the chart does
    /// (not read from stored weekly/monthly files), and a last period that has not ended is left out when <see cref="ScreenerBarSelection.CompleteBarsOnly"/>. The answer also names
    /// the symbols without a bar and the partial periods. A service that cannot do this refuses instead of scanning other bars.
    /// </summary>
    Task<ScreenerBarsResult> ScreenOnBarsAsync(
        List<string> symbols,
        IScreeningCondition condition,
        TimeFrame timeFrame,
        ScreenerBarSelection selection,
        IProgress<int> progress,
        CancellationToken ct)
        => throw new NotSupportedException($"{GetType().Name} does not scan the bars of a selection.");

    /// <summary>
    /// A scan in which each side of <paramref name="condition"/> reads the bars of its OWN time frame (<c>ScreenerIndicatorSideConfig.TimeFrame</c>), built from the daily history
    /// the way <see cref="ScreenOnBarsAsync"/> builds them. A condition whose sides all read D1 (and no as-of date) is the plain daily scan. The answer names, per weekly or
    /// monthly frame the condition reads, the symbols without a bar and the partial periods. A service that cannot do this refuses instead of scanning other bars.
    /// </summary>
    Task<ScreenerSideFramesResult> ScreenWithSideFramesAsync(
        List<string> symbols,
        IScreeningCondition condition,
        ScreenerBarSelection selection,
        IProgress<int> progress,
        CancellationToken ct)
        => throw new NotSupportedException($"{GetType().Name} does not scan sides on their own time frames.");

    /// <summary>
    /// <see cref="ScreenWithSideFramesAsync(List{string}, IScreeningCondition, ScreenerBarSelection, IProgress{int}, CancellationToken)"/> with a precomputed
    /// cross-sectional evaluation context.
    /// </summary>
    Task<ScreenerSideFramesResult> ScreenWithSideFramesAsync(
        List<string> symbols,
        IScreeningCondition condition,
        ScreenerBarSelection selection,
        Models.Screener.IScreenerEvaluationContext? evaluationContext,
        IProgress<int> progress,
        CancellationToken ct)
    {
        if (evaluationContext != null)
        {
            throw new NotSupportedException($"{GetType().Name} does not evaluate cross-sectional screener contexts on side frames.");
        }

        return ScreenWithSideFramesAsync(symbols, condition, selection, progress, ct);
    }

    /// <summary>
    /// The latest <paramref name="count"/> bars (0 = all) of one symbol that <see cref="ScreenOnBarsAsync"/> evaluates for the same <paramref name="selection"/>: the same daily-aggregated
    /// frame, date cut and partial-period rule. The Screener tab reads the values of its result columns from them. An empty list means the symbol has no bar in the selection.
    /// </summary>
    Task<IReadOnlyList<CandleData>> LoadScreenerBarsAsync(
        string symbol,
        TimeFrame timeFrame,
        ScreenerBarSelection selection,
        int count,
        CancellationToken ct)
        => throw new NotSupportedException($"{GetType().Name} does not read the bars of a selection.");

    /// <summary>
    /// A screener whose scans also tell <paramref name="onSymbolFault"/> about each symbol whose evaluation threw. A scan counts such a symbol as not met, so a caller that
    /// must tell "not met" from "could not be evaluated" scans through the returned screener. The callback can run on a scan thread. A service that cannot report them
    /// refuses instead of letting a fault read as "not met".
    /// </summary>
    IScreenerService ReportingSymbolFaults(Action<string, Exception> onSymbolFault)
        => throw new NotSupportedException($"{GetType().Name} does not report the symbols whose evaluation failed.");
}
