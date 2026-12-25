using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Backtest.Engine;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Backtest.Optimization;
using StockAnalyzer.Core.Services.Backtest.Reporting;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>
/// sa_run_walk_forward_analysis: for each window the grid of sa_optimize_backtest is run on the in-sample part, the best combination is run on the
/// out-of-sample part, and the per-window and aggregate results are returned. Windows come from a generator (lengths in bars of the time frame) or from an
/// explicit list of dates. Nothing is defined here that the backtest report does not already define, except the ratio of two means of its BarSharpe.
/// </summary>
internal sealed class RunWalkForwardTool : IMcpTool
{
    private const string SymbolArgument = "symbol";
    private const string TimeFrameArgument = "timeFrame";
    private const string StartArgument = "startDate";
    private const string EndArgument = "endDate";
    private const string ConditionsArgument = BacktestSweep.ConditionsArgument;
    private const string ObjectiveArgument = BacktestSweep.ObjectiveArgument;
    private const string DirectionArgument = BacktestSweep.DirectionArgument;
    private const string WindowsArgument = "windows";
    private const string GeneratorKey = "generator";
    private const string ListKey = "list";
    private const string MinTradesArgument = "minInSampleTrades";

    private const string Maximize = BacktestSweep.Maximize;
    private const string Minimize = BacktestSweep.Minimize;

    /// <summary>No upper bound beyond what an int holds for minInSampleTrades (the schema only has a minimum; a count above any trade count simply makes every combination ineligible).</summary>
    private const int NoUpperBound = BacktestSweep.NoUpperBound;

    private const string ModeList = "List";
    private const string StatusNoBars = nameof(WalkForwardWindowStatus.NoInSampleBars);
    private const string StatusNoValidObjective = nameof(WalkForwardWindowStatus.NoValidInSampleObjective);
    private const string StatusNoTrades = nameof(WalkForwardWindowStatus.NoInSampleTrades);
    private const string StatusNoOutOfSampleBars = nameof(WalkForwardWindowStatus.NoOutOfSampleBars);

    private readonly BacktestSweep _sweep;
    private readonly McpLimits _limits;
    private readonly bool _compactDefaults;

    public RunWalkForwardTool(IReadOnlyStockAnalyzerGateway gateway, SymbolResolver symbols, BacktestConditionBinder conditions, McpLimits limits, bool compactDefaults = false)
    {
        _sweep = new BacktestSweep(gateway, symbols, conditions, limits);
        _limits = limits;
        _compactDefaults = compactDefaults;
    }

    public string Name => "sa_run_walk_forward_analysis";

    public string Description =>
        $"Walk-forward backtest optimization over up to {_limits.MaxWalkForwardWindows} windows (Rolling/Anchored generator or explicit date list), evaluating the best valid in-sample combination (with >= minInSampleTrades) out-of-sample. " +
        $"Supports {BacktestReportJson.CompactReportArgument}. Read-only; never mutates Data. " +
        BacktestComparisonSupport.TimingNote + " " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => true;

    public IReadOnlyDictionary<string, string>? MisnamedArgumentHints => DateArgumentHints.ForStartAndEndDate;

    public string? CompactUsageHint => "Pass compactReport: true or fewer windows.";

    public string? ExampleArgumentsJson =>
        "{\"symbol\":\"7203-T\",\"timeFrame\":\"D1\",\"conditions\":{\"entryLong\":{\"left\":{\"price\":\"Close\"},\"comparison\":\"GreaterThan\",\"right\":{\"indicator\":\"SMA\",\"parameters\":{\"Period\":{\"$param\":\"period\"}}}}," +
        "\"exitLong\":{\"left\":{\"price\":\"Close\"},\"comparison\":\"LessThan\",\"right\":{\"indicator\":\"SMA\",\"parameters\":{\"Period\":{\"$param\":\"period\"}}}}}," +
        "\"parameterRanges\":[{\"name\":\"period\",\"start\":10,\"end\":60,\"step\":10}],\"objective\":\"annualizedSharpe\"," +
        "\"windows\":{\"generator\":{\"mode\":\"Rolling\",\"inSampleBars\":500,\"outOfSampleBars\":125,\"stepBars\":125}}}";

    public string InputSchemaJson => BacktestSweep.WithRangesAndObjective(ToolSchema.Object()
        .String(SymbolArgument, "Symbol to test (from sa_list_tickers).", required: true)
        .FreeObject(ConditionsArgument, "sa_run_backtest conditions with {\"$param\": name} placeholders.", required: true))
        .NestedObject(
            WindowsArgument,
            $"Exactly one of {GeneratorKey} or {ListKey}.",
            ToolSchema.Object()
                .NestedObject(
                    GeneratorKey,
                    "Bar-count window generator.",
                    ToolSchema.Object()
                        .String("mode", "Rolling (fixed window) or Anchored (expanding start).", required: true, allowedValues: Enum.GetNames<WalkForwardMode>())
                        .Integer("inSampleBars", "In-sample bar count.", required: true, minimum: 1)
                        .Integer("outOfSampleBars", "Out-of-sample bar count.", required: true, minimum: 1)
                        .Integer("stepBars", "Step/growth bar count per window.", required: true, minimum: 1))
                .ObjectArray(
                    ListKey,
                    "Explicit inclusive date windows.",
                    ToolSchema.Object()
                        .String("inSampleStart", "yyyy-MM-dd", required: true)
                        .String("inSampleEnd", "yyyy-MM-dd; < outOfSampleStart.", required: true)
                        .String("outOfSampleStart", "yyyy-MM-dd", required: true)
                        .String("outOfSampleEnd", "yyyy-MM-dd", required: true),
                    minItems: 1),
            required: true)
        .Integer(MinTradesArgument, $"Min in-sample trades for eligibility. Default {_limits.DefaultMinInSampleTrades}; 0 allows zero-trade.", defaultValue: _limits.DefaultMinInSampleTrades, minimum: 0)
        .String(StartArgument, "Generator start date (yyyy-MM-dd). Default: history start.")
        .String(EndArgument, "Generator end date (yyyy-MM-dd). Default: latest bar.")
        .String(TimeFrameArgument, $"Bar timeframe ({string.Join(", ", ReadOnlyGatewayContract.SupportedBacktestTimeFrames)}). Default {ReadOnlyGatewayContract.BacktestTimeFrame}.", allowedValues: ReadOnlyGatewayContract.SupportedBacktestTimeFrames.Select(t => t.ToString()).ToArray())
        .FreeObject(BacktestSettingsBinder.AccountArgument, "Account settings (sa_run_backtest syntax; placeholders allowed).")
        .FreeObject(BacktestSettingsBinder.RiskArgument, "{stopLossRatio, takeProfitRatio, dynamicExits} (placeholders allowed).")
        .FreeObject(BacktestSettingsBinder.ReportArgument, "Report settings (sa_run_backtest syntax; placeholders allowed).")
        .Boolean(SymbolResolver.AllowUnregisteredArgument, "Allow unregistered symbol with stored bars. Default false.")
        .Boolean(BacktestReportJson.CompactReportArgument, $"Emit bare window metrics (null if non-Valid) + unavailableMetrics [{{name, status}}]. Default {(_compactDefaults ? "true" : "false")}.")
        .Build();

    /// <summary>One window as the run plans it: its mode label and the first and last day of both parts.</summary>
    private readonly record struct PlannedWindow(int Index, DateOnly InSampleStart, DateOnly InSampleEnd, DateOnly OutOfSampleStart, DateOnly OutOfSampleEnd);

    /// <summary>The result of one window; <see cref="Best"/> is the grid index of the best in-sample combination, or -1.</summary>
    private sealed record WindowResult(PlannedWindow Window, string Status, int Best, SweepRun? InSample, SweepRun? OutOfSample, decimal? InSampleObjective, decimal? OutOfSampleObjective, int PositiveInfinityCount);

    public async Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        // Everything the client sent is checked before any data is read.
        TimeFrame timeFrame = RunBacktestTool.ResolveTimeFrame(arguments);
        DateOnly? requestedStart = ToolArgs.Date(arguments, StartArgument);
        DateOnly? requestedEnd = ToolArgs.Date(arguments, EndArgument);
        if (requestedStart is { } start && requestedEnd is { } end && start > end)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{StartArgument} must not be after {EndArgument}.", StartArgument);
        }

        ObjectiveMetric objective = OptimizationObjectives.Resolve(ToolArgs.String(arguments, ObjectiveArgument)!, ObjectiveArgument);
        bool minimize = string.Equals(ToolArgs.String(arguments, DirectionArgument), Minimize, StringComparison.Ordinal);
        int minInSampleTrades = ToolArgs.NonNegativeWithin(arguments, MinTradesArgument, _limits.DefaultMinInSampleTrades, NoUpperBound);
        bool compactReport = ToolArgs.Boolean(arguments, BacktestReportJson.CompactReportArgument) ?? _compactDefaults;
        JsonElement windowsElement = arguments.GetProperty(WindowsArgument);
        bool hasGenerator = windowsElement.TryGetProperty(GeneratorKey, out JsonElement generator);
        bool hasList = windowsElement.TryGetProperty(ListKey, out JsonElement list);
        if (hasGenerator == hasList)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"Give exactly one of {GeneratorKey} and {ListKey}.", WindowsArgument, "A generator cuts the period into windows by bar counts; a list gives the dates yourself.");
        }

        IReadOnlyList<PlannedWindow>? listed = null;
        if (hasList)
        {
            if (requestedStart is not null || requestedEnd is not null)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"{StartArgument} and {EndArgument} apply to a generator only; the list gives its own dates.", requestedStart is not null ? StartArgument : EndArgument);
            }

            listed = ReadList(list);
        }

        WalkForwardMode mode = WalkForwardMode.Rolling;
        int inSampleBars = 0, outOfSampleBars = 0, stepBars = 0;
        if (hasGenerator)
        {
            mode = Enum.Parse<WalkForwardMode>(generator.GetProperty("mode").GetString()!);
            inSampleBars = ReadBars(generator, "inSampleBars");
            outOfSampleBars = ReadBars(generator, "outOfSampleBars");
            stepBars = ReadBars(generator, "stepBars");
        }

        BacktestParameterGrid grid = _sweep.ReadGrid(arguments.GetProperty(BacktestParameterGrid.RangesArgument));
        BoundCombinations bound = _sweep.Bind(arguments, grid, timeFrame);
        SweepSymbol resolved = await _sweep.ResolveSymbolAsync(arguments, SymbolArgument, timeFrame, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> comparisonWarnings = await _sweep.ResolveComparisonSymbolsAsync(arguments, bound, cancellationToken).ConfigureAwait(false);

        DateOnly? firstDay = null, lastDay = null;
        int barCount = 0;
        IReadOnlyList<PlannedWindow> planned;
        if (listed is not null)
        {
            planned = listed;
        }
        else
        {
            firstDay = requestedStart ?? DateOnly.FromDateTime(resolved.StoredBars[0].Timestamp);
            lastDay = requestedEnd ?? DateOnly.FromDateTime(resolved.StoredBars[^1].Timestamp);
            if (firstDay > lastDay)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, $"{StartArgument} must not be after {EndArgument}.", StartArgument);
            }

            planned = PlanGenerated(resolved.StoredBars, firstDay.Value, lastDay.Value, mode, inSampleBars, outOfSampleBars, stepBars, out barCount);
        }

        var windowRanges = new List<(DateOnly Start, DateOnly End)>(planned.Count * 2);
        DateOnly earliestWindowStart = planned[0].InSampleStart;
        foreach (PlannedWindow window in planned)
        {
            windowRanges.Add((window.InSampleStart, window.InSampleEnd));
            windowRanges.Add((window.OutOfSampleStart, window.OutOfSampleEnd));
            if (window.InSampleStart < earliestWindowStart)
            {
                earliestWindowStart = window.InSampleStart;
            }
        }

        IReadOnlyList<CandleData> coverageBars = await _sweep.ResolveCoverageWindowAsync(
            resolved.Symbol, timeFrame, resolved.StoredBars, earliestWindowStart, cancellationToken).ConfigureAwait(false);
        if (!ReferenceEquals(coverageBars, resolved.StoredBars))
        {
            BacktestBarIntegrityValidator.ThrowIfInvalid(coverageBars, resolved.Symbol, timeFrame, SymbolArgument);
        }

        var inSampleItems = new List<SweepItem>(planned.Count * grid.CombinationCount);
        foreach (PlannedWindow window in planned)
        {
            for (int combination = 0; combination < grid.CombinationCount; combination++)
            {
                inSampleItems.Add(new SweepItem(combination, window.InSampleStart, window.InSampleEnd));
            }
        }

        // The items are window-major: item i is combination (i % combinations) of window (i / combinations).
        string DescribeInSample(int item) => $"window {planned[item / grid.CombinationCount].Index} in-sample part ({Date(planned[item / grid.CombinationCount].InSampleStart)} to {Date(planned[item / grid.CombinationCount].InSampleEnd)}), {BacktestSweep.DescribeCombination(grid, item % grid.CombinationCount)}";
        SweepRun[] inSampleRuns = await _sweep.RunAsync(resolved.Symbol, timeFrame, bound, inSampleItems, objective, DescribeInSample, cancellationToken).ConfigureAwait(false);

        var selections = new WalkForwardWindowSelection[planned.Count];
        var infiniteCounts = new int[planned.Count];
        for (int w = 0; w < planned.Count; w++)
        {
            SweepRun[] windowRuns = inSampleRuns.Skip(w * grid.CombinationCount).Take(grid.CombinationCount).ToArray();
            InSampleOutcome[] outcomes = windowRuns
                .Select(run => new InSampleOutcome(run.NoEvaluatedBars, run.Report?.TotalTrades, BacktestSweep.ValidValue(run.Report, objective)))
                .ToArray();
            selections[w] = WalkForwardWindowSelector.Select(outcomes, minimize, minInSampleTrades);
            infiniteCounts[w] = windowRuns.Count(run => BacktestSweep.IsPositiveInfinity(run.Report, objective));
        }

        var outOfSampleItems = new List<SweepItem>();
        var outOfSampleWindows = new List<int>();
        for (int w = 0; w < planned.Count; w++)
        {
            if (selections[w].BestIndex >= 0)
            {
                outOfSampleItems.Add(new SweepItem(selections[w].BestIndex, planned[w].OutOfSampleStart, planned[w].OutOfSampleEnd));
                outOfSampleWindows.Add(w);
            }
        }

        string DescribeOutOfSample(int item) => $"window {planned[outOfSampleWindows[item]].Index} out-of-sample part ({Date(planned[outOfSampleWindows[item]].OutOfSampleStart)} to {Date(planned[outOfSampleWindows[item]].OutOfSampleEnd)}), {BacktestSweep.DescribeCombination(grid, outOfSampleItems[item].Combination)}";
        SweepRun[] outOfSampleRuns = outOfSampleItems.Count > 0
            ? await _sweep.RunAsync(resolved.Symbol, timeFrame, bound, outOfSampleItems, objective, DescribeOutOfSample, cancellationToken).ConfigureAwait(false)
            : Array.Empty<SweepRun>();

        var results = new List<WindowResult>(planned.Count);
        int next = 0;
        for (int w = 0; w < planned.Count; w++)
        {
            WalkForwardWindowSelection selection = selections[w];
            if (selection.BestIndex < 0)
            {
                results.Add(new WindowResult(planned[w], selection.Status.ToString(), -1, null, null, null, null, infiniteCounts[w]));
                continue;
            }

            SweepRun inSampleRun = inSampleRuns[(w * grid.CombinationCount) + selection.BestIndex];
            SweepRun? outOfSampleRun = outOfSampleRuns[next++] is { NoEvaluatedBars: false } run ? run : null;
            string status = (outOfSampleRun is null ? WalkForwardWindowStatus.NoOutOfSampleBars : WalkForwardWindowStatus.Evaluated).ToString();
            results.Add(new WindowResult(planned[w], status, selection.BestIndex, inSampleRun, outOfSampleRun, selection.BestObjective, BacktestSweep.ValidValue(outOfSampleRun?.Report, objective), infiniteCounts[w]));
        }

        var warnings = new List<string>(resolved.Warnings);
        warnings.AddRange(comparisonWarnings);
        warnings.AddRange(bound.Warnings);
        warnings.AddRange(BacktestComparisonSupport.SentencesAcross(
            WindowComparisonCoverage(planned.Count, grid.CombinationCount, inSampleRuns, outOfSampleRuns, outOfSampleWindows), "windows"));
        int evaluated = results.Count(result => result.Best >= 0);
        if (evaluated == 0)
        {
            warnings.Add("No window could be evaluated, so there is no aggregate; check the objective, the ranges and the dates.");
        }

        if (BacktestSweep.PositiveInfinityWarning(infiniteCounts.Sum(), objective, "in-sample run(s) over all windows") is { } infiniteWarning)
        {
            warnings.Add(infiniteWarning);
        }

        if (FirstOutOfSampleOverlap(planned) is { } overlap)
        {
            warnings.Add($"The out-of-sample ranges of window {overlap.First} and window {overlap.Second} overlap, so the same bars count more than once in the aggregate; the windows are still evaluated as given.");
        }

        decimal? highestClose = BacktestAdvisory.HighestCloseInRanges(coverageBars, windowRanges);
        bool anyTrade = inSampleRuns.Any(r => r.Report is { TotalTrades: >= 1 }) || outOfSampleRuns.Any(r => r.Report is { TotalTrades: >= 1 });
        if (BacktestAdvisory.ForSweepSizing(
                bound.Settings,
                highestClose,
                anyTrade,
                BacktestAdvisory.HasExplicitSizingParameter(arguments),
                _limits) is { } sizingWarning)
        {
            warnings.Add(sizingWarning);
        }

        var evaluatedWindowSamples = results
            .Where(r => r.Best >= 0)
            .Select(r => (
                r.Window.Index,
                InSampleCount: r.InSample is { NoEvaluatedBars: false } ins ? ins.SampleCount : (int?)null,
                OutOfSampleCount: r.OutOfSample is { NoEvaluatedBars: false } oos ? oos.SampleCount : (int?)null))
            .ToList();
        if (BacktestAdvisory.ForWalkForwardSampleSize(evaluatedWindowSamples, _limits) is { } sampleWarning)
        {
            warnings.Add(sampleWarning);
        }

        // The subject of both advisories is the out-of-sample part of the evaluated windows, taken together: one message each, not one per window.
        SweepRun[] windowOutOfSampleRuns = results.Where(r => r.Best >= 0 && r.OutOfSample is { NoEvaluatedBars: false }).Select(r => r.OutOfSample!).ToArray();
        if (BacktestAdvisory.ForWalkForwardTradeCount(windowOutOfSampleRuns.Select(run => run.Report?.TotalTrades ?? 0).ToArray(), _limits) is { } tradeCountWarning)
        {
            warnings.Add(tradeCountWarning);
        }

        if (BacktestAdvisory.ForSweepOpenPositionAtEnd(windowOutOfSampleRuns.Count(run => run.OpenPositionAtEnd), windowOutOfSampleRuns.Length, "out-of-sample window(s)") is { } openPositionWarning)
        {
            warnings.Add(openPositionWarning);
        }

        BacktestAdvisory.AppendSweepAdvisories(warnings, bound.Settings);

        var periodRows = BacktestComparisonSupport.SumPeriodUnits(inSampleRuns.Chunk(grid.CombinationCount).Select(BacktestComparisonSupport.SweepUnit)
            .Concat(outOfSampleRuns.Select(r => BacktestComparisonSupport.SweepUnit(new[] { r }))));
        warnings.AddRange(BacktestComparisonSupport.PeriodWarnings(periodRows));
        return ToolJson.Build(writer => Write(
            writer, resolved.Symbol, timeFrame, objective, minimize, hasList ? ModeList : mode.ToString(), grid, results, firstDay, lastDay, hasGenerator ? barCount : null, minInSampleTrades, warnings, compactReport, periodRows));
    }

    /// <summary>
    /// The comparison counts of every window that evaluated an in-sample bar: the in-sample part plus the out-of-sample part where one was run.
    /// It reads the runs themselves, because a window without a best combination keeps no in-sample run in the results although its missing
    /// comparison bars may be the reason it has none.
    /// </summary>
    private static IEnumerable<ImmutableArray<BacktestComparisonCoverage>> WindowComparisonCoverage(
        int windowCount, int combinationCount, SweepRun[] inSampleRuns, SweepRun[] outOfSampleRuns, List<int> outOfSampleWindows)
    {
        for (int w = 0; w < windowCount; w++)
        {
            ImmutableArray<BacktestComparisonCoverage> inSample = BacktestComparisonSupport.FirstEvaluated(
                inSampleRuns.Skip(w * combinationCount).Take(combinationCount));
            if (inSample.IsEmpty)
            {
                continue;
            }

            int position = outOfSampleWindows.IndexOf(w);
            ImmutableArray<BacktestComparisonCoverage> outOfSample = position >= 0 ? outOfSampleRuns[position].ComparisonCoverage : default;
            yield return BacktestComparisonSupport.Sum(inSample, outOfSample);
        }
    }

    // ---- windows -----------------------------------------------------------------------------------------------------------------------

    /// <summary>The first pair of windows (by index) whose out-of-sample date ranges share a day, or null. Only the out-of-sample parts matter: a later in-sample part containing an earlier out-of-sample part is normal walk-forward.</summary>
    private static (int First, int Second)? FirstOutOfSampleOverlap(IReadOnlyList<PlannedWindow> windows)
    {
        for (int a = 0; a < windows.Count; a++)
        {
            for (int b = a + 1; b < windows.Count; b++)
            {
                if (windows[a].OutOfSampleStart <= windows[b].OutOfSampleEnd && windows[b].OutOfSampleStart <= windows[a].OutOfSampleEnd)
                {
                    return (windows[a].Index, windows[b].Index);
                }
            }
        }

        return null;
    }

    private static int ReadBars(JsonElement generator, string key)
    {
        long value = generator.GetProperty(key).GetInt64();
        if (value < 1 || value > int.MaxValue)
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument, $"{key} must be a whole number from 1 to {int.MaxValue}.", $"{WindowsArgument}.{GeneratorKey}.{key}");
        }

        return (int)value;
    }

    private IReadOnlyList<PlannedWindow> ReadList(JsonElement list)
    {
        CheckWindowCount(list.GetArrayLength(), $"{WindowsArgument}.{ListKey}");
        var windows = new List<PlannedWindow>();
        int index = 0;
        foreach (JsonElement item in list.EnumerateArray())
        {
            string path = $"{WindowsArgument}.{ListKey}[{index}]";
            DateOnly isStart = ReadDate(item, "inSampleStart", path);
            DateOnly isEnd = ReadDate(item, "inSampleEnd", path);
            DateOnly oosStart = ReadDate(item, "outOfSampleStart", path);
            DateOnly oosEnd = ReadDate(item, "outOfSampleEnd", path);
            if (isStart > isEnd)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "inSampleStart must not be after inSampleEnd.", $"{path}.inSampleStart");
            }

            if (isEnd >= oosStart)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "inSampleEnd must be before outOfSampleStart: the out-of-sample part has to come after the in-sample part.", $"{path}.outOfSampleStart");
            }

            if (oosStart > oosEnd)
            {
                throw new ToolException(ToolErrorCodes.InvalidArgument, "outOfSampleStart must not be after outOfSampleEnd.", $"{path}.outOfSampleStart");
            }

            windows.Add(new PlannedWindow(index, isStart, isEnd, oosStart, oosEnd));
            index++;
        }

        return windows;
    }

    private static DateOnly ReadDate(JsonElement owner, string key, string path)
        => DateOnly.TryParseExact(owner.GetProperty(key).GetString(), ToolJson.DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date
            : throw new ToolException(ToolErrorCodes.InvalidArgument, $"'{key}' must be a date in the form {ToolJson.DateFormat}.", $"{path}.{key}");

    private void CheckWindowCount(int count, string path)
    {
        if (count > _limits.MaxWalkForwardWindows)
        {
            throw new ToolException(
                ToolErrorCodes.LimitExceeded,
                $"The request gives {count} windows; the limit is {_limits.MaxWalkForwardWindows}.",
                path,
                "Use longer windows or a longer step. The windows are never cut.");
        }
    }

    /// <summary>Cuts the stored bars of the period into windows with the Core planner and names each part by the dates of its first and last bar.</summary>
    private IReadOnlyList<PlannedWindow> PlanGenerated(
        IReadOnlyList<CandleData> stored, DateOnly first, DateOnly last, WalkForwardMode mode, int inSampleBars, int outOfSampleBars, int stepBars, out int barCount)
    {
        DateOnly[] days = stored.Select(bar => DateOnly.FromDateTime(bar.Timestamp)).Where(day => day >= first && day <= last).ToArray();
        barCount = days.Length;
        IReadOnlyList<WalkForwardWindow> windows = WalkForwardWindowPlanner.Plan(days.Length, mode, inSampleBars, outOfSampleBars, stepBars);
        if (windows.Count == 0)
        {
            throw new ToolException(
                ToolErrorCodes.InvalidArgument,
                $"The period {first:yyyy-MM-dd} to {last:yyyy-MM-dd} has {days.Length} stored bars; one window needs {(long)inSampleBars + outOfSampleBars}.",
                $"{WindowsArgument}.{GeneratorKey}",
                "Use shorter windows or a longer period.");
        }

        CheckWindowCount(windows.Count, $"{WindowsArgument}.{GeneratorKey}");
        return windows
            .Select(window => new PlannedWindow(window.Index, days[window.InSampleStart], days[window.InSampleEnd], days[window.OutOfSampleStart], days[window.OutOfSampleEnd]))
            .ToArray();
    }

    // ---- output ------------------------------------------------------------------------------------------------------------------------

    private static string Date(DateOnly day) => day.ToString(ToolJson.DateFormat, CultureInfo.InvariantCulture);

    private void Write(
        Utf8JsonWriter writer,
        string symbol,
        TimeFrame timeFrame,
        ObjectiveMetric objective,
        bool minimize,
        string mode,
        BacktestParameterGrid grid,
        IReadOnlyList<WindowResult> results,
        DateOnly? firstDay,
        DateOnly? lastDay,
        int? barCount,
        int minInSampleTrades,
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
        writer.WriteString("windowMode", mode);
        writer.WriteNumber("minInSampleTrades", minInSampleTrades);
        if (firstDay is { } first && lastDay is { } last)
        {
            writer.WriteStartObject("period");
            writer.WriteString("startDate", Date(first));
            writer.WriteString("endDate", Date(last));
            writer.WriteNumber("barCount", barCount ?? 0);
            writer.WriteEndObject();
        }

        writer.WriteNumber("combinationCount", grid.CombinationCount);
        writer.WriteNumber("windowCount", results.Count);
        writer.WriteNumber("evaluatedWindowCount", results.Count(result => result.Best >= 0));

        writer.WriteStartArray("windows");
        foreach (WindowResult result in results)
        {
            WriteWindow(writer, objective, grid, result, compactReport);
        }

        writer.WriteEndArray();
        WriteAggregate(writer, results);

        BacktestSweep.WriteWarnings(writer, warnings);
        writer.WriteEndObject();
    }

    private static void WriteWindow(Utf8JsonWriter writer, ObjectiveMetric objective, BacktestParameterGrid grid, WindowResult result, bool compactReport)
    {
        PlannedWindow window = result.Window;
        writer.WriteStartObject();
        writer.WriteNumber("index", window.Index);
        writer.WriteStartObject("inSample");
        writer.WriteString("start", Date(window.InSampleStart));
        writer.WriteString("end", Date(window.InSampleEnd));
        writer.WriteEndObject();
        writer.WriteStartObject("outOfSample");
        writer.WriteString("start", Date(window.OutOfSampleStart));
        writer.WriteString("end", Date(window.OutOfSampleEnd));
        writer.WriteEndObject();
        writer.WriteString("status", result.Status);
        writer.WriteBoolean("isInsufficientData", result.Best < 0);
        writer.WriteNumber("positiveInfinityCombinationCount", result.PositiveInfinityCount);

        if (result.Best >= 0)
        {
            writer.WriteStartObject("bestParameters");
            foreach (KeyValuePair<string, decimal> pair in grid.ValuesAt(result.Best))
            {
                writer.WriteNumber(pair.Key, pair.Value);
            }

            writer.WriteEndObject();
            writer.WriteNumber("bestCombinationIndex", result.Best);
        }
        else
        {
            writer.WriteNull("bestParameters");
        }

        List<(string Name, MetricStatus Status)>? unavailable = compactReport && result.Best >= 0 ? new List<(string, MetricStatus)>() : null;
        WritePart(writer, "is", objective, result.InSample?.Report, compactReport, unavailable);
        WritePart(writer, "oos", objective, result.OutOfSample?.Report, compactReport, unavailable);
        if (unavailable is not null)
        {
            BacktestSweep.WriteUnavailableMetrics(writer, unavailable);
        }

        writer.WriteEndObject();
    }

    /// <summary>The objective, BarSharpe, TotalReturn, MaxDrawdown and trade count of one part of a window, each null when the part has no report.</summary>
    private static void WritePart(
        Utf8JsonWriter writer,
        string prefix,
        ObjectiveMetric objective,
        BacktestReport? report,
        bool compactReport,
        List<(string Name, MetricStatus Status)>? unavailable)
    {
        WriteMetric(writer, prefix + "Objective", report is null ? null : objective.Read(report), compactReport, unavailable);
        WriteMetric(writer, prefix + "BarSharpe", BacktestSweep.Metric(report, nameof(BacktestReport.BarSharpe)), compactReport, unavailable);
        WriteMetric(writer, prefix + "TotalReturn", BacktestSweep.Metric(report, nameof(BacktestReport.TotalReturn)), compactReport, unavailable);
        WriteMetric(writer, prefix + "MaxDrawdown", BacktestSweep.Metric(report, nameof(BacktestReport.MaxDrawdown)), compactReport, unavailable);
        ToolJson.WriteNullableNumber(writer, prefix + "TotalTrades", (long?)report?.TotalTrades);
    }

    private static void WriteMetric(
        Utf8JsonWriter writer,
        string name,
        MetricValue? metric,
        bool compactReport,
        List<(string Name, MetricStatus Status)>? unavailable)
    {
        if (compactReport)
        {
            BacktestSweep.WriteCompactMetric(writer, name, metric, unavailable);
        }
        else
        {
            BacktestSweep.WriteMetric(writer, name, metric);
        }
    }

    private static void WriteAggregate(Utf8JsonWriter writer, IReadOnlyList<WindowResult> results)
    {
        WindowResult[] evaluated = results.Where(result => result.Best >= 0).ToArray();
        if (evaluated.Length == 0)
        {
            writer.WriteNull("aggregate");
            return;
        }

        decimal[] isObjectives = evaluated.Where(r => r.InSampleObjective is not null).Select(r => r.InSampleObjective!.Value).ToArray();
        decimal[] oosObjectives = evaluated.Where(r => r.OutOfSampleObjective is not null).Select(r => r.OutOfSampleObjective!.Value).ToArray();
        WalkForwardEfficiencyResult efficiency = WalkForwardEfficiency.Compute(evaluated.Select(r => (
            BacktestSweep.ValidValue(BacktestSweep.Metric(r.InSample?.Report, nameof(BacktestReport.BarSharpe))),
            BacktestSweep.ValidValue(BacktestSweep.Metric(r.OutOfSample?.Report, nameof(BacktestReport.BarSharpe))))));

        writer.WriteStartObject("aggregate");
        writer.WriteNumber("evaluatedWindowCount", evaluated.Length);
        ToolJson.WriteNullableNumber(writer, "meanIsObjective", OptimizationRanking.Mean(isObjectives));
        ToolJson.WriteNullableNumber(writer, "meanOosObjective", OptimizationRanking.Mean(oosObjectives));
        writer.WriteNumber("isObjectiveWindowCount", isObjectives.Length);
        writer.WriteNumber("oosObjectiveWindowCount", oosObjectives.Length);
        ToolJson.WriteNullableNumber(writer, "meanIsBarSharpe", efficiency.MeanInSampleBarSharpe);
        ToolJson.WriteNullableNumber(writer, "meanOosBarSharpe", efficiency.MeanOutOfSampleBarSharpe);
        writer.WriteNumber("barSharpeWindowCount", efficiency.WindowCount);
        ToolJson.WriteNullableNumber(writer, "barSharpeEfficiency", efficiency.Value);
        if (efficiency.Reason is { } reason)
        {
            writer.WriteString("barSharpeEfficiencyReason", reason);
        }
        else
        {
            writer.WriteNull("barSharpeEfficiencyReason");
        }

        writer.WriteEndObject();
    }
}
