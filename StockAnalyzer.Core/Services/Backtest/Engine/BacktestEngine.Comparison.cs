using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Backtest.Engine;

namespace StockAnalyzer.Core.Services.Backtest.Engine;

public sealed partial class BacktestEngine
{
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
            input.Bars, comparisonData, requests.Select(BacktestComparisonRequests.SymbolOf).OfType<string>(), start);

        foreach (StrategyIndicatorRequest request in requests)
        {
            string? symbol = BacktestComparisonRequests.SymbolOf(request);
            if (symbol is null) continue;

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
