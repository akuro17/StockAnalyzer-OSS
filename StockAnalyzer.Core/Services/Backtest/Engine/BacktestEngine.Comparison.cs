using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Analysis;
using StockAnalyzer.Core.Models.Backtest.Engine;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

public sealed partial class BacktestEngine
{
    // Count causal source-period keys, never null indicator values, repeated D1 rows, or post-offset signal reads.
    internal static ImmutableArray<PeriodComparisonEvidence> MeasurePeriods(
        IReadOnlyList<CandleData> bars, int start, Func<TimeFrame, IReadOnlyList<CandleData>> foreignBars,
        BacktestComparisonData? comparison, IReadOnlyList<StrategyIndicatorRequest> requests,
        IndicatorSeriesSet values, List<BacktestWarning>? warnings = null)
    {
        if (start >= bars.Count || comparison is null || !requests.Any(BacktestComparisonRequests.IsNamedPeriod))
            return ImmutableArray<PeriodComparisonEvidence>.Empty;

        var primary = bars.ToImmutableArray();
        var frames = new Dictionary<TimeFrame, (ImmutableArray<CandleData> Bars, ImmutableArray<decimal?> Indices)>();
        var projections = new Dictionary<(TimeFrame, HigherTimeframeClosureRule, int), List<(int Source, int FirstBase)>>();
        var measured = new Dictionary<(string, TimeFrame, HigherTimeframeClosureRule, int), (PeriodComparisonEvidence Evidence, int FirstMissing)>();
        foreach (var request in requests)
        {
            if (!BacktestComparisonRequests.IsNamedPeriod(request)) continue;
            var symbol = SymbolHelper.NormalizeSymbol(BacktestComparisonRequests.SymbolOf(request)!);
            var frame = request.Frame!.Value;
            var key = (symbol, frame, request.ClosureRule, request.ForeignPeriodOffset);
            if (!measured.TryGetValue(key, out var result))
            {
                if (!frames.TryGetValue(frame, out var source))
                {
                    var foreign = foreignBars(frame).ToImmutableArray();
                    source = (foreign, Enumerable.Range(0, foreign.Length).Select(i => (decimal?)i).ToImmutableArray());
                    frames.Add(frame, source);
                }
                var projection = (frame, request.ClosureRule, request.ForeignPeriodOffset);
                if (!projections.TryGetValue(projection, out var selected))
                {
                    selected = new List<(int, int)>(source.Bars.Length);
                    var aligned = ConditionSeriesEvaluator.AlignRequest(primary, source.Bars, source.Indices, TimeFrame.D1, frame, request);
                    int? previous = null;
                    for (int i = start; i < aligned.Length; i++)
                    {
                        if (aligned[i] is not decimal index) continue;
                        int period = TimeFrameAggregator.GetPeriodKey(source.Bars[(int)index].Timestamp, frame);
                        if (period == previous) continue;
                        selected.Add(((int)index, i));
                        previous = period;
                    }
                    projections.Add(projection, selected);
                }
                var chosen = ConditionSeriesEvaluator.ToCoreCandles(selected.Select(s => source.Bars[s.Source]).ToArray());
                var missing = new bool[chosen.Length];
                CrossTickerCommonDateCalculator.CountUnmatched(chosen, comparison.PeriodBars(symbol, frame, request.Key), frame, 0, out int first, missing);
                var keys = ImmutableDictionary.CreateBuilder<int, bool>();
                for (int j = 0; j < chosen.Length; j++) keys.Add(TimeFrameAggregator.GetPeriodKey(chosen[j].Timestamp, frame), missing[j]);
                result = (new PeriodComparisonEvidence(symbol, frame, keys.ToImmutable()), first < 0 ? -1 : selected[first].FirstBase);
                measured.Add(key, result);
            }
            if (warnings is null || result.FirstMissing < 0) continue;
            int nullBars = 0;
            for (int i = start; i < primary.Length; i++) if (values.ValueAt(request.Key, i) is null) nullBars++;
            string detail = string.Create(CultureInfo.InvariantCulture,
                $" {request.Key} ({request.Type}.{request.OutputName}) has no value on {nullBars} of {primary.Length - start} evaluation bars (warm-up included).");
            warnings.Add(new BacktestWarning(WarningCode.ComparisonBarsMissing, result.FirstMissing, primary[result.FirstMissing].Timestamp,
                BacktestComparisonRequests.DescribeMissingPeriods(result.Evidence.Counts) + detail));
        }
        return PeriodComparisonEvidence.Union(measured.Values.Select(x => x.Evidence));
    }

    /// <summary>
    /// Counts, per comparison symbol, the evaluation bars it has no daily bar for, and appends one <see cref="WarningCode.ComparisonBarsMissing"/> warning
    /// for every two-symbol indicator this affects. Reporting only: it reads the prepared series and changes no signal, fill or fingerprint.
    /// </summary>
    private static ImmutableArray<BacktestComparisonCoverage> MeasureComparisonCoverage(
        BacktestInput input,
        IReadOnlyList<StrategyIndicatorRequest> requests,
        IndicatorSeriesSet series,
        ref ImmutableArray<BacktestWarning> warnings)
    {
        if (input.ComparisonData is not { } comparisonData) return ImmutableArray<BacktestComparisonCoverage>.Empty;

        int start = input.TradingStartIndex;
        int evaluationBars = input.Bars.Length - start;
        IReadOnlyList<(BacktestComparisonCoverage Coverage, int FirstMissingBar)> measured = BacktestComparisonRequests.MeasureCoverage(
            input.Bars, comparisonData, requests.Where(r => !BacktestComparisonRequests.IsNamedPeriod(r)).Select(BacktestComparisonRequests.SymbolOf).OfType<string>(), start);

        foreach (StrategyIndicatorRequest request in requests)
        {
            string? symbol = BacktestComparisonRequests.SymbolOf(request);
            if (symbol is null || BacktestComparisonRequests.IsNamedPeriod(request)) continue;

            (BacktestComparisonCoverage? counts, int firstMissingBar) = measured.FirstOrDefault(known => SymbolHelper.IsSameSymbol(known.Coverage.Symbol, symbol));
            if (counts is null || counts.MissingBars == 0) continue;

            int withoutValue = 0;
            for (int i = start; i < input.Bars.Length; i++)
            {
                if (series.ValueAt(request.Key, i) is null) withoutValue++;
            }

            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"{BacktestComparisonRequests.DescribeMissingBars(counts with { Symbol = symbol })}; {request.Type}.{request.OutputName} has no value on {withoutValue} of {evaluationBars} evaluation bars (warm-up included).");
            warnings = warnings.Add(new BacktestWarning(WarningCode.ComparisonBarsMissing, firstMissingBar, input.Bars[firstMissingBar].Timestamp, message));
        }

        return measured.Select(known => known.Coverage).ToImmutableArray();
    }
}
