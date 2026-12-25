using System.Collections.Immutable;
using System.Globalization;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// What the backtest tools share about indicators that compare two symbols: the note in their descriptions, the error for a comparison symbol without
/// stored bars, and the one warning per comparison symbol that the tools running several backtests write (a single backtest reports through its engine warnings).
/// </summary>
internal static class BacktestComparisonSupport
{
    internal static ImmutableArray<BacktestPeriodComparisonCoverage> SumPeriodUnits(IEnumerable<IEnumerable<BacktestPeriodComparisonCoverage>> units)
    {
        var totals = new Dictionary<(string, StockAnalyzer.Core.Models.TimeFrame), BacktestPeriodComparisonCoverage>();
        foreach (var unit in units)
        foreach (var row in unit)
        {
            if (row.MissingPeriods < 0 || row.MissingPeriods > row.EvaluationPeriods)
                throw new InvalidOperationException("Invalid period coverage.");
            var key = (row.Symbol, row.Frame);
            totals[key] = !totals.TryGetValue(key, out var old) ? row : old with
            {
                EvaluationPeriods = checked(old.EvaluationPeriods + row.EvaluationPeriods),
                MissingPeriods = checked(old.MissingPeriods + row.MissingPeriods),
            };
        }
        return totals.Values.OrderBy(r => r.Symbol, StringComparer.Ordinal).ThenBy(r => r.Frame).ToImmutableArray();
    }

    internal static IEnumerable<BacktestPeriodComparisonCoverage> SweepUnit(IEnumerable<SweepRun> variants)
        => PeriodComparisonEvidence.Union(variants.Where(r => !r.NoEvaluatedBars && !r.PeriodEvidence.IsDefaultOrEmpty)
            .SelectMany(r => r.PeriodEvidence)).Select(e => e.Counts);

    internal static IEnumerable<string> PeriodWarnings(IEnumerable<BacktestPeriodComparisonCoverage> rows)
        => rows.Where(r => r.MissingPeriods > 0).Select(BacktestComparisonRequests.DescribeMissingPeriods);

    internal static void WritePeriods(System.Text.Json.Utf8JsonWriter writer, ImmutableArray<BacktestPeriodComparisonCoverage> rows)
    {
        if (rows.IsDefaultOrEmpty) return;
        writer.WriteStartArray("periodComparisonCoverage");
        foreach (var row in rows)
        {
            writer.WriteStartObject();
            writer.WriteString("symbol", row.Symbol);
            writer.WriteString("frame", row.Frame.ToString());
            writer.WriteNumber("missingPeriods", row.MissingPeriods);
            writer.WriteNumber("evaluationPeriods", row.EvaluationPeriods);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public const string TimingNote =
        "Two-symbol indicators compare same-date bars: a comparison market closing after this market's next open adds look-ahead.";

    public static ToolException MissingData(ComparisonDataUnavailableException error, string argument)
        => new(ToolErrorCodes.InsufficientMarketData, error.Message, argument, "Use a ComparisonSymbol that has stored daily bars.");

    /// <summary>The counts of the first run that evaluated a bar. Runs of one period share them: they do not depend on the strategy's parameters.</summary>
    public static ImmutableArray<BacktestComparisonCoverage> FirstEvaluated(IEnumerable<SweepRun> runs)
    {
        foreach (SweepRun run in runs)
        {
            if (!run.ComparisonCoverage.IsDefaultOrEmpty && run.ComparisonCoverage[0].EvaluationBars > 0)
            {
                return run.ComparisonCoverage;
            }
        }

        return ImmutableArray<BacktestComparisonCoverage>.Empty;
    }

    /// <summary>The counts of periods that share no bar, added per symbol.</summary>
    public static ImmutableArray<BacktestComparisonCoverage> Sum(params ImmutableArray<BacktestComparisonCoverage>[] parts)
    {
        var totals = new List<BacktestComparisonCoverage>();
        foreach (BacktestComparisonCoverage entry in parts.Where(part => !part.IsDefaultOrEmpty).SelectMany(part => part))
        {
            int index = totals.FindIndex(total => string.Equals(total.Symbol, entry.Symbol, StringComparison.Ordinal));
            if (index < 0)
            {
                totals.Add(entry);
            }
            else
            {
                totals[index] = totals[index] with
                {
                    MissingBars = totals[index].MissingBars + entry.MissingBars,
                    EvaluationBars = totals[index].EvaluationBars + entry.EvaluationBars,
                };
            }
        }

        return totals.ToImmutableArray();
    }

    /// <summary>One sentence per comparison symbol with a missing bar, for the counts of one evaluated symbol.</summary>
    public static IEnumerable<string> Sentences(ImmutableArray<BacktestComparisonCoverage> coverage)
        => coverage
            .Where(entry => entry.MissingBars > 0)
            .Select(entry => $"{BacktestComparisonRequests.DescribeMissingBars(entry)}.");

    /// <summary>
    /// One sentence per comparison symbol with a missing bar over several runs (the symbols of a portfolio, the windows of a walk-forward): how many of
    /// the runs that evaluated a bar miss one, and the counts of the worst run (most missing bars; on a tie the one with fewer evaluation bars).
    /// </summary>
    public static IEnumerable<string> SentencesAcross(IEnumerable<ImmutableArray<BacktestComparisonCoverage>> runs, string runsName)
    {
        List<BacktestComparisonCoverage> evaluated = runs
            .Where(run => !run.IsDefaultOrEmpty)
            .SelectMany(run => run)
            .Where(entry => entry.EvaluationBars > 0)
            .ToList();
        foreach (IGrouping<string, BacktestComparisonCoverage> symbol in evaluated.GroupBy(entry => entry.Symbol, StringComparer.Ordinal))
        {
            List<BacktestComparisonCoverage> affected = symbol.Where(entry => entry.MissingBars > 0).ToList();
            if (affected.Count == 0)
            {
                continue;
            }

            BacktestComparisonCoverage worst = affected.OrderByDescending(entry => entry.MissingBars).ThenBy(entry => entry.EvaluationBars).First();
            yield return string.Create(
                CultureInfo.InvariantCulture,
                $"{BacktestComparisonRequests.MissingBarsPrefix(symbol.Key)}some evaluation bars of {affected.Count} of {symbol.Count()} {runsName} (max {worst.MissingBars} of {worst.EvaluationBars} bars).");
        }
    }
}
