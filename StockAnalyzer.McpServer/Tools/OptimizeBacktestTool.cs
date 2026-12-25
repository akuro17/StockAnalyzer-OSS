using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;
using StockAnalyzer.Core.Services.Backtest.Optimization;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_optimize_backtest: a grid search over the numbers of one backtest. The conditions (and the account, risk and report settings) carry placeholders
/// {"$param": name}; every combination of the parameter ranges is bound with the same binders as sa_run_backtest, run by the gateway's batch path (the
/// engine and the report are the application's own, nothing is redefined here) and ranked by one metric of the existing report.
/// </summary>
internal sealed class OptimizeBacktestTool : IMcpTool
{
    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string StartArgument = "startDate";
    private const string EndArgument = "endDate";
    private const string ConditionsArgument = BacktestSweep.ConditionsArgument;
    private const string ObjectiveArgument = BacktestSweep.ObjectiveArgument;
    private const string DirectionArgument = BacktestSweep.DirectionArgument;
    private const string TopKArgument = "topK";
    private const string OutOfSampleArgument = "outOfSampleStartDate";
    private const string MinTradesArgument = "minTrades";

    private const string Maximize = BacktestSweep.Maximize;
    private const string Minimize = BacktestSweep.Minimize;

    /// <summary>The status written for an out-of-sample run that produced no report.</summary>
    private const string StatusNoReport = "NoReport";

    /// <summary>The report metrics every ranked combination lists besides its objective (names of <see cref="BacktestReport"/> properties).</summary>
    private static readonly string[] SummaryMetrics =
    {
        nameof(BacktestReport.TotalPnL), nameof(BacktestReport.TotalReturn), nameof(BacktestReport.MaxDrawdown), nameof(BacktestReport.WinRate),
        nameof(BacktestReport.ProfitFactor), nameof(BacktestReport.AnnualizedSharpe),
    };

    private readonly BacktestSweep _sweep;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public OptimizeBacktestTool(IReadOnlyStockAnalyzerGateway gateway, SymbolResolver symbols, BacktestConditionBinder conditions, McpLimits limits, bool compactDefaults = false)
    {
        _sweep = new BacktestSweep(gateway, symbols, conditions, limits);
        _limits = limits;
        _compactDefaults = compactDefaults;
    }

    public string Name => "sa_optimize_backtest";

    public string Description =>
        $"Grid search over sa_run_backtest parameters using {{\"$param\": \"name\"}} placeholders and parameterRanges (at most {_limits.MaxOptimizationParameters} ranges, {_limits.MaxOptimizationCombinations} combinations), ranked by objective (call sa_get_capabilities for metrics). " +
        $"Supports minTrades (default {_limits.DefaultMinInSampleTrades}), outOfSampleStartDate, and {BacktestReportJson.CompactReportArgument}. Read-only; never mutates Data. " +
        BacktestComparisonSupport.TimingNote + " " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => true;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDate;

    public string? CompactUsageHint => "Pass compactReport: true or a smaller topK.";

    public string? ExampleArgumentsJson =>
        "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\",\"conditions\":{\"entryLong\":{\"left\":{\"indicator\":\"RSI\",\"parameters\":{\"Period\":{\"$param\":\"period\"}}},\"comparison\":\"LessThan\",\"right\":30}," +
        "\"exitLong\":{\"left\":{\"indicator\":\"RSI\",\"parameters\":{\"Period\":{\"$param\":\"period\"}}},\"comparison\":\"GreaterThan\",\"right\":70}}," +
        "\"parameterRanges\":[{\"name\":\"period\",\"start\":5,\"end\":21,\"step\":2}],\"objective\":\"annualizedSharpe\",\"topK\":5}";

    public string InputSchemaJson => BacktestSweep.WithRangesAndObjective(ToolSchema.Object()
        .String(SymbolArgument, "Test ticker (sa_list_tickers).", required: true)
        .FreeObject(ConditionsArgument, "Conditions of sa_run_backtest with {\"$param\": name} placeholders where numbers go.", required: true))
        .Integer(TopKArgument, $"How many ranked combinations to return.", defaultValue: _limits.MaxOptimizationTopK, minimum: 1, maximum: _limits.MaxOptimizationTopK)
        .Integer(MinTradesArgument, $"Min trades in ranked period for eligibility. Default {_limits.DefaultMinInSampleTrades}; 0 also ranks a combination that never traded.", defaultValue: _limits.DefaultMinInSampleTrades, minimum: 0)
        .String(StartArgument, "First evaluated day, yyyy-MM-dd. Default: the start of the stored history.")
        .String(EndArgument, "Last evaluated day, yyyy-MM-dd. Default: the latest stored bar.")
        .String(OutOfSampleArgument, "Yyyy-MM-dd: rank on the days before it and also run the returned combinations from it to the end.")
        .String(TimeFrameArgument, $"Time frame of the bars ({string.Join(", ", ReadOnlyGatewayContract.SupportedBacktestTimeFrames)}). Default {ReadOnlyGatewayContract.BacktestTimeFrame}.", allowedValues: ReadOnlyGatewayContract.SupportedBacktestTimeFrames.Select(t => t.ToString()).ToArray())
        .FreeObject(BacktestSettingsBinder.AccountArgument, "Capital, cost, sizing and margin settings, as for sa_run_backtest; numbers may be placeholders.")
        .FreeObject(BacktestSettingsBinder.RiskArgument, "{stopLossRatio, takeProfitRatio, dynamicExits}, as for sa_run_backtest; numbers may be placeholders.")
        .FreeObject(BacktestSettingsBinder.ReportArgument, "Report settings, as for sa_run_backtest; numbers may be placeholders.")
        .Boolean(SymbolResolver.AllowUnregisteredArgument, SymbolResolver.AllowUnregisteredStoredBarsDescription)
        .Boolean(BacktestReportJson.CompactReportArgument, $"ranking[].metrics: bare numbers, null if non-Valid; non-Valid entries only in unavailableMetrics [{{name,status}}]. Default {(_compactDefaults ? "true" : "false")}.")
        .Build();

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        // Everything the client sent is checked before any data is read.
        TimeFrame timeFrame = RunBacktestTool.ResolveTimeFrame(arguments);
        DateOnly? requestedStart = ToolArgs.Date(arguments, StartArgument);
        DateOnly? requestedEnd = ToolArgs.Date(arguments, EndArgument);
        DateOnly? outOfSampleStart = ToolArgs.Date(arguments, OutOfSampleArgument);
        if (requestedStart is { } start && requestedEnd is { } end && start > end)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{StartArgument} must not be after {EndArgument}.", StartArgument);
        }

        ObjectiveMetric objective = OptimizationObjectives.Resolve(ToolArgs.String(arguments, ObjectiveArgument)!, ObjectiveArgument);
        bool minimize = string.Equals(ToolArgs.String(arguments, DirectionArgument), Minimize, StringComparison.Ordinal);
        int topK = ToolArgs.PositiveWithin(arguments, TopKArgument, _limits.MaxOptimizationTopK, _limits.MaxOptimizationTopK);
        int minTrades = ToolArgs.NonNegativeWithin(arguments, MinTradesArgument, _limits.DefaultMinInSampleTrades, BacktestSweep.NoUpperBound);
        bool compactReport = ToolArgs.Boolean(arguments, BacktestReportJson.CompactReportArgument) ?? _compactDefaults;
        CheckOutOfSampleAgainstRequested(outOfSampleStart, requestedStart, requestedEnd);

        BacktestParameterGrid grid = _sweep.ReadGrid(arguments.GetProperty(BacktestParameterGrid.RangesArgument));
        BoundCombinations bound = _sweep.Bind(arguments, grid, timeFrame);

        SweepSymbol resolved = await _sweep.ResolveSymbolAsync(arguments, SymbolArgument, timeFrame, cancellationToken).ConfigureAwait(false);
        string symbol = resolved.Symbol;
        IReadOnlyList<string> symbolWarnings = resolved.Warnings;
        IReadOnlyList<CandleData> stored = resolved.StoredBars;
        IReadOnlyList<string> comparisonWarnings = await _sweep.ResolveComparisonSymbolsAsync(arguments, bound, cancellationToken).ConfigureAwait(false);

        DateOnly effectiveStart = requestedStart ?? DateOnly.FromDateTime(stored[0].Timestamp);
        DateOnly effectiveEnd = requestedEnd ?? DateOnly.FromDateTime(stored[^1].Timestamp);
        if (effectiveStart > effectiveEnd)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{StartArgument} must not be after {EndArgument}.", StartArgument);
        }

        if (outOfSampleStart is { } split && (split <= effectiveStart || split > effectiveEnd))
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"{OutOfSampleArgument} must be after the first evaluated day ({effectiveStart:yyyy-MM-dd}) and not after the last ({effectiveEnd:yyyy-MM-dd}).",
                OutOfSampleArgument);
        }

        DateOnly inSampleEnd = outOfSampleStart is { } cut ? cut.AddDays(-1) : effectiveEnd;
        IReadOnlyList<CandleData> coverageBars = await _sweep.ResolveCoverageWindowAsync(
            symbol, timeFrame, stored, effectiveStart, cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(coverageBars, stored))
        {
            BacktestBarIntegrityValidator.ThrowIfInvalid(coverageBars, symbol, timeFrame, SymbolArgument);
        }

        SweepRun[] inSample = await _sweep.RunAsync(
            symbol, timeFrame, bound, Enumerable.Range(0, grid.CombinationCount).Select(index => new SweepItem(index, effectiveStart, inSampleEnd)).ToList(), objective,
            index => BacktestSweep.DescribeCombination(grid, index), cancellationToken).ConfigureAwait(false);

        // A combination with fewer trades than minTrades is not eligible: its objective (for example totalReturn 0 without a trade) says nothing.
        bool[] belowMinimum = inSample.Select(run => run.Report is { } report && report.TotalTrades < minTrades).ToArray();
        decimal?[] objectiveValues = inSample.Select((run, index) => belowMinimum[index] ? null : BacktestSweep.ValidValue(run.Report, objective)).ToArray();
        int belowMinimumCount = belowMinimum.Count(below => below);
        int[] ranked = OptimizationRanking.Rank(objectiveValues, minimize).Take(topK).ToArray();

        SweepRun[] outOfSample = outOfSampleStart is { } oosStart && ranked.Length > 0
            ? await _sweep.RunAsync(symbol, timeFrame, bound, ranked.Select(index => new SweepItem(index, oosStart, effectiveEnd)).ToList(), objective,
                position => $"{BacktestSweep.DescribeCombination(grid, ranked[position])} in the out-of-sample part", cancellationToken).ConfigureAwait(false)
            : Array.Empty<SweepRun>();

        int valid = objectiveValues.Count(value => value is not null);
        int infinite = inSample.Count(run => BacktestSweep.IsPositiveInfinity(run.Report, objective));
        var warnings = new List<string>(symbolWarnings);
        warnings.AddRange(comparisonWarnings);
        warnings.AddRange(bound.Warnings);
        // One run of each part states the counts; the in-sample and out-of-sample parts share no bar.
        warnings.AddRange(BacktestComparisonSupport.Sentences(BacktestComparisonSupport.Sum(
            BacktestComparisonSupport.FirstEvaluated(inSample), BacktestComparisonSupport.FirstEvaluated(outOfSample))));
        if (valid == 0)
        {
            string cause = belowMinimumCount > 0 ? $" ({belowMinimumCount} combination(s) made fewer than minTrades = {minTrades} trades)" : string.Empty;
            warnings.Add($"No combination has a Valid {objective.Name}{cause}, so the ranking is empty; try another objective, other ranges or a lower minTrades.");
        }
        else if (belowMinimumCount > 0)
        {
            warnings.Add($"{belowMinimumCount} combination(s) made fewer than minTrades = {minTrades} trades and are not ranked (belowMinTradesCombinationCount); minTrades 0 ranks them.");
        }

        if (BacktestSweep.PositiveInfinityWarning(infinite, objective, "combination(s)") is { } infiniteWarning)
        {
            warnings.Add(infiniteWarning);
        }

        decimal? highestClose = BacktestAdvisory.HighestCloseInRange(coverageBars, effectiveStart, effectiveEnd);
        bool anyTrade = inSample.Any(r => r.Report is { TotalTrades: >= 1 }) || outOfSample.Any(r => r.Report is { TotalTrades: >= 1 });
        if (BacktestAdvisory.ForSweepSizing(
                bound.Settings,
                highestClose,
                anyTrade,
                BacktestAdvisory.HasExplicitSizingParameter(arguments),
                _limits) is { } sizingWarning)
        {
            warnings.Add(sizingWarning);
        }

        if (BacktestAdvisory.ForOptimizeSampleSize(inSample, outOfSample, _limits) is { } sampleWarning)
        {
            warnings.Add(sampleWarning);
        }

        // The subject of the trade-count and open-position advisories is the best (rank 1) combination, so they are one message each however large the grid is.
        if (ranked.Length > 0 && inSample[ranked[0]].Report is { } bestReport)
        {
            // An out-of-sample part without a stored bar evaluated nothing: it is neither a run to count nor a trade count of 0.
            SweepRun? bestOutOfSample = outOfSample.Length > 0 && !outOfSample[0].NoEvaluatedBars ? outOfSample[0] : null;
            if (BacktestAdvisory.ForOptimizeTradeCount(bestReport.TotalTrades, bestOutOfSample?.Report?.TotalTrades, _limits) is { } tradeCountWarning)
            {
                warnings.Add(tradeCountWarning);
            }

            int openRuns = (inSample[ranked[0]].OpenPositionAtEnd ? 1 : 0) + (bestOutOfSample is { OpenPositionAtEnd: true } ? 1 : 0);
            int bestRuns = bestOutOfSample is null ? 1 : 2;
            if (BacktestAdvisory.ForSweepOpenPositionAtEnd(openRuns, bestRuns, "run(s) of the best combination") is { } openPositionWarning)
            {
                warnings.Add(openPositionWarning);
            }
        }

        BacktestAdvisory.AppendSweepAdvisories(warnings, bound.Settings);

        var periodRows = BacktestComparisonSupport.SumPeriodUnits(new[] { BacktestComparisonSupport.SweepUnit(inSample), BacktestComparisonSupport.SweepUnit(outOfSample) });
        warnings.AddRange(BacktestComparisonSupport.PeriodWarnings(periodRows));
        return ToolJson.Build(writer => Write(
            writer, symbol, timeFrame, objective, minimize, grid, inSample, objectiveValues, ranked, outOfSample, effectiveStart, effectiveEnd, inSampleEnd,
            outOfSampleStart, requestedStart is null || requestedEnd is null, valid, infinite, minTrades, belowMinimumCount, warnings, compactReport, periodRows));
    }

    // ---- reading and checking the request ----------------------------------------------------------------------------------------------

    private void CheckOutOfSampleAgainstRequested(DateOnly? outOfSampleStart, DateOnly? requestedStart, DateOnly? requestedEnd)
    {
        if (outOfSampleStart is not { } split)
        {
            return;
        }

        if (requestedStart is { } start && split <= start)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OutOfSampleArgument} must be after {StartArgument}.", OutOfSampleArgument);
        }

        if (requestedEnd is { } end && split > end)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{OutOfSampleArgument} must not be after {EndArgument}.", OutOfSampleArgument);
        }
    }

    // ---- output ------------------------------------------------------------------------------------------------------------------------

    private void Write(
        Utf8JsonWriter writer,
        string symbol,
        TimeFrame timeFrame,
        ObjectiveMetric objective,
        bool minimize,
        BacktestParameterGrid grid,
        SweepRun[] inSample,
        decimal?[] objectiveValues,
        int[] ranked,
        SweepRun[] outOfSample,
        DateOnly start,
        DateOnly end,
        DateOnly inSampleEnd,
        DateOnly? outOfSampleStart,
        bool datesDefaulted,
        int valid,
        int infinite,
        int minTrades,
        int belowMinimumCount,
        IReadOnlyList<string> warnings,
        bool compactReport,
        System.Collections.Immutable.ImmutableArray<BacktestPeriodComparisonCoverage> periodRows)
    {
        writer.WriteStartObject();
        BacktestComparisonSupport.WritePeriods(writer, periodRows);
        writer.WriteString("symbol", symbol);
        writer.WriteString("timeFrame", timeFrame.ToString());
        writer.WriteString("objective", objective.Name);
        writer.WriteString("objectiveDirection", minimize ? Minimize : Maximize);

        writer.WriteStartObject("period");
        writer.WriteString("startDate", FormatDate(start));
        writer.WriteString("endDate", FormatDate(end));
        writer.WriteBoolean("datesFromStoredHistory", datesDefaulted);
        if (outOfSampleStart is { } split)
        {
            writer.WriteString("inSampleEndDate", FormatDate(inSampleEnd));
            writer.WriteString("outOfSampleStartDate", FormatDate(split));
        }

        writer.WriteEndObject();

        writer.WriteNumber("combinationCount", grid.CombinationCount);
        writer.WriteNumber("validCombinationCount", valid);
        writer.WriteNumber("invalidCombinationCount", grid.CombinationCount - valid);
        writer.WriteNumber("positiveInfinityCombinationCount", infinite);
        writer.WriteNumber("minTrades", minTrades);
        writer.WriteNumber("belowMinTradesCombinationCount", belowMinimumCount);

        writer.WriteStartArray("ranking");
        for (int position = 0; position < ranked.Length; position++)
        {
            int index = ranked[position];
            BacktestReport report = inSample[index].Report!;
            writer.WriteStartObject();
            writer.WriteNumber("rank", position + 1);
            writer.WriteNumber("combinationIndex", index);
            writer.WriteStartObject("parameters");
            foreach (KeyValuePair<string, decimal> pair in grid.ValuesAt(index))
            {
                writer.WriteNumber(pair.Key, pair.Value);
            }

            writer.WriteEndObject();
            writer.WriteNumber("objectiveValue", objectiveValues[index]!.Value);
            WriteMetrics(writer, report, compactReport);
            writer.WriteNumber("totalTrades", report.TotalTrades);
            WriteSensitivity(writer, grid, objectiveValues, index);
            if (outOfSampleStart is not null)
            {
                WriteOutOfSample(writer, objective, outOfSample[position].Report);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        BacktestSweep.WriteWarnings(writer, warnings);
        writer.WriteEndObject();
    }

    private static string FormatDate(DateOnly date) => date.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture);

    private static void WriteMetrics(Utf8JsonWriter writer, BacktestReport report, bool compactReport)
    {
        writer.WriteStartObject("metrics");
        List<(string Name, MetricStatus Status)>? unavailable = compactReport ? new List<(string, MetricStatus)>() : null;
        foreach (string name in SummaryMetrics)
        {
            string jsonName = BacktestReportJson.JsonName(name);
            MetricValue? metric = BacktestSweep.Metric(report, name);
            if (compactReport)
            {
                BacktestSweep.WriteCompactMetric(writer, jsonName, metric, unavailable);
            }
            else
            {
                BacktestSweep.WriteMetric(writer, jsonName, metric);
            }
        }

        if (unavailable is not null)
        {
            BacktestSweep.WriteUnavailableMetrics(writer, unavailable);
        }

        writer.WriteEndObject();
    }

    private static void WriteSensitivity(Utf8JsonWriter writer, BacktestParameterGrid grid, decimal?[] objectiveValues, int index)
    {
        decimal[] neighbors = grid.Neighbors(index).Select(neighbor => objectiveValues[neighbor]).Where(value => value is not null).Select(value => value!.Value).ToArray();
        if (neighbors.Length == 0)
        {
            writer.WriteNull("sensitivity");
            return;
        }

        writer.WriteStartObject("sensitivity");
        writer.WriteNumber("neighborMean", OptimizationRanking.Mean(neighbors)!.Value);
        writer.WriteNumber("neighborMin", neighbors.Min());
        writer.WriteNumber("neighborMax", neighbors.Max());
        writer.WriteNumber("neighborCount", neighbors.Length);
        writer.WriteEndObject();
    }

    private static void WriteOutOfSample(Utf8JsonWriter writer, ObjectiveMetric objective, BacktestReport? report)
    {
        writer.WriteStartObject("outOfSample");
        MetricValue? metric = report is null ? null : objective.Read(report);
        decimal? value = metric is { Status: MetricStatus.Valid } valid ? valid.Value : null;
        ToolJson.WriteNullableNumber(writer, "objectiveValue", value);
        writer.WriteString("status", metric?.Status.ToString() ?? StatusNoReport);
        writer.WriteEndObject();
    }
}
