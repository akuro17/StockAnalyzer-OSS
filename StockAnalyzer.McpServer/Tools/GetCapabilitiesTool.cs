using System.Text.Json;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ReinforcementLearning;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.McpServer.Catalog;
using StockAnalyzer.McpServer.Limits;

namespace StockAnalyzer.McpServer.Tools;

/// <summary>sa_get_capabilities: the indicator catalogue (types, parameters, output series, flags) and the supported time frames.</summary>
internal sealed class GetCapabilitiesTool : IMcpTool
{
    private const string CategoryArgument = "category";
    private const string FilterArgument = "indicatorTypeFilter";
    private const string DetailsArgument = "includeDetails";
    private const string ScreenerCatalogArgument = "includeScreenerCatalog";
    private const string RegisteredOnlyArgument = "registeredOnly";
    private const string IndicatorsArgument = "includeIndicators";
    private const string LimitsArgument = "includeLimits";

    /// <summary>The unit of every period parameter and result length the tools use, whatever the time frame.</summary>
    public const string PeriodUnit = "bars";

    private readonly IndicatorCatalog _catalog;
    private readonly ScreenerCatalog _screenerCatalog;
    private readonly SandboxedExecutionSettings? _execution;
    private readonly bool _compactDefaults;
    private readonly McpLimitsSnapshot? _limitSnapshot;
    private readonly IOptions<CrossTickerAlignmentSettings>? _crossTickerAlignment;
    private readonly Func<McpExecutionContractSnapshot>? _executionContractSource;

    /// <param name="execution">The settings of the execution tools when <c>--enable-execution</c> is given; null when they are not offered.</param>
    /// <param name="compactDefaults">True when the server was started with <c>--compact-defaults</c>.</param>
    public GetCapabilitiesTool(IndicatorCatalog catalog, ScreenerCatalog screenerCatalog, SandboxedExecutionSettings? execution = null, bool compactDefaults = false)
        : this(catalog, screenerCatalog, execution, compactDefaults, null)
    {
    }

    internal GetCapabilitiesTool(IndicatorCatalog catalog, ScreenerCatalog screenerCatalog, SandboxedExecutionSettings? execution, bool compactDefaults, McpLimitsSnapshot? limitSnapshot)
        : this(catalog, screenerCatalog, execution, compactDefaults, limitSnapshot, null)
    {
    }

    internal GetCapabilitiesTool(IndicatorCatalog catalog, ScreenerCatalog screenerCatalog, SandboxedExecutionSettings? execution, bool compactDefaults, McpLimitsSnapshot? limitSnapshot, Func<McpExecutionContractSnapshot>? executionContractSource)
        : this(catalog, screenerCatalog, execution, compactDefaults, limitSnapshot, executionContractSource, null)
    {
    }

    internal GetCapabilitiesTool(IndicatorCatalog catalog, ScreenerCatalog screenerCatalog, SandboxedExecutionSettings? execution, bool compactDefaults,
        McpLimitsSnapshot? limitSnapshot, Func<McpExecutionContractSnapshot>? executionContractSource, IOptions<CrossTickerAlignmentSettings>? crossTickerAlignment)
    {
        _crossTickerAlignment = crossTickerAlignment;
        _catalog = catalog;
        _screenerCatalog = screenerCatalog;
        _execution = execution;
        _compactDefaults = compactDefaults;
        _limitSnapshot = limitSnapshot;
        _executionContractSource = executionContractSource;
    }

    public string Name => "sa_get_capabilities";

    public string Description =>
        $"Returns indicators, parameters, eligibility, time frames ({PeriodUnit}), screener/backtest optimization, and training capabilities. " +
        "Call before sa_calculate_indicators or sa_run_screener. " +
        ToolJson.DocLink(Name);

    public bool IsHeavy => false;

    public string? CompactUsageHint => "Pass includeIndicators: false, includeDetails: false, or indicatorTypeFilter.";

    public string? ExampleArgumentsJson => "{\"category\":\"Oscillator\",\"includeDetails\":true}";

    public string InputSchemaJson => ToolSchema.Object()
        .String(CategoryArgument, "Only indicators of this category.", allowedValues: Enum.GetNames<CoreIndicatorCategory>())
        .StringArray(FilterArgument, "Filter types (case-insensitive e.g. RSI); enables details unless includeDetails:false.", minItems: 1)
        .Boolean(DetailsArgument, "Add indicator parameters, series, flags. Default true with indicatorTypeFilter, false otherwise.")
        .Boolean(ScreenerCatalogArgument, "Add the screener catalogue (columns, criteria, price sources, operators). Default false.")
        .Boolean(RegisteredOnlyArgument, "Only return indicators that are registered for calculation (isRegistered true). Default false.")
        .Boolean(IndicatorsArgument, "Include indicators/unitUndefined (false emits []). Default true.")
        .Boolean(LimitsArgument, "Include validated numeric limits and their logical configuration source. Default false.")
        .Boolean(McpExecutionContractSnapshot.IncludeArgument, "Execution contracts; default false.")
        .Integer(McpExecutionContractSnapshot.VersionArgument,
            "Execution contracts version; defaults to 1 when opted in. Explicit only with includeExecutionContracts:true.",
            minimum: McpExecutionContractSnapshot.LegacyVersion, maximum: McpExecutionContractSnapshot.TypedVersion)
        .Build();

    public string? OutputSchemaJson => OutputSchema;

    private static readonly string OutputSchema = BuildOutputSchema();

    private static string BuildOutputSchema()
    {
        var paramItem = ToolSchema.OpenObject()
            .String("name", "Parameter name.", required: true)
            .String("displayName", "Parameter display name.", required: true)
            .String("type", "Type name of the parameter.", required: true);

        var indicatorItem = ToolSchema.Object()
            .String("type", "Indicator type name.", required: true)
            .Boolean("isRegistered", "True when indicator is registered for calculation.", required: true)
            .String("displayName", "Display name.", required: true)
            .String("category", "Indicator category.")
            .String("backtestEligibility", "Backtest eligibility.")
            .String("screenerEligibility", "Screener eligibility (details only): Allowed, NonCausal, or SynchronousCalculationUnsupported.")
            .String("defaultPriceSource", "Default price source (details only).")
            .NullableString("unit", "Unit of measurement (\"mixed\" when output series use different units).")
            .FreeObject("seriesUnits", "Output unit per series name (details only; never \"mixed\" or null).")
            .Boolean("isCrossTicker", "True when indicator compares two symbols.")
            .StringArray("outputSeriesNames", "Output series names.")
            .StringArray("nonCausalSeries", "Series that look ahead.")
            .ObjectArray("parameters", "Parameters list.", paramItem);

        var optItem = ToolSchema.Object()
            .String("name", "Metric name.", required: true)
            .String("reason", "Reason excluded.", required: true);

        var backtestOptSchema = ToolSchema.Object()
            .StringArray("objectives", "Available optimization objective names.", required: true)
            .ObjectArray("excludedObjectives", "Excluded optimization objectives.", optItem, required: true);

        return ToolSchema.OpenObject()
            .Boolean("compactDefaults", "True when server started with --compact-defaults.", required: true)
            .Integer("indicatorCount", "Number of indicators matching the filter.", required: true)
            .String("periodUnit", "Unit of period parameters.", required: true)
            .StringArray("supportedTimeFrames", "Supported bar time frames.", required: true)
            .StringArray("supportedChartSeriesTypes", "Supported chart series types.", required: true)
            .ObjectArray("indicators", "Available indicators.", indicatorItem, required: true)
            .StringArray("unitUndefined", "Indicators with undefined output unit.", required: true)
            .NestedObject("backtestOptimization", "Backtest optimization settings.", backtestOptSchema, required: true)
            .FreeObject("limits", "Opt-in numeric configuration limits keyed by setting name.")
            .NestedObject("crossTickerAlignment", "Alignment in this host.", ToolSchema.Object()
                .Integer("maxGapBars", "Maximum consecutive unmatched primary bars.", required: true,
                    minimum: CrossTickerAlignmentSettings.MinMaxGapBars, maximum: CrossTickerAlignmentSettings.MaxMaxGapBars))
            .FreeObject("executionContracts", McpExecutionContractSnapshot.SchemaDescription)
            .NestedObject(McpExecutionContractSnapshot.V2Property, "Opt-in typed execution contracts.",
                McpExecutionContractSnapshot.BuildTypedSchema())
            .Build();
    }

    public Task<string> InvokeAsync(JsonElement arguments, CancellationToken cancellationToken)
    {
        string? category = ToolArgs.String(arguments, CategoryArgument);
        IReadOnlyList<string>? filter = ToolArgs.StringArray(arguments, FilterArgument);
        bool? explicitDetails = ToolArgs.Boolean(arguments, DetailsArgument);
        bool details = explicitDetails ?? filter is not null;
        bool screener = ToolArgs.Boolean(arguments, ScreenerCatalogArgument) ?? false;
        bool registeredOnly = ToolArgs.Boolean(arguments, RegisteredOnlyArgument) ?? false;
        bool includeIndicators = ToolArgs.Boolean(arguments, IndicatorsArgument) ?? true;
        bool includeLimits = ToolArgs.Boolean(arguments, LimitsArgument) ?? false;
        int? executionContractVersion = McpExecutionContractSnapshot.SelectVersion(arguments);

        if (!includeIndicators)
        {
            if (category is not null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{CategoryArgument}' filters indicators and cannot be combined with '{IndicatorsArgument}' false.",
                    CategoryArgument,
                    $"Set {IndicatorsArgument} to true, or omit {CategoryArgument}.");
            }

            if (filter is not null)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{FilterArgument}' selects indicators and cannot be combined with '{IndicatorsArgument}' false.",
                    FilterArgument,
                    $"Set {IndicatorsArgument} to true, or omit {FilterArgument}.");
            }

            if (explicitDetails == true)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{DetailsArgument}' true requires '{IndicatorsArgument}' true.",
                    DetailsArgument,
                    $"Set {IndicatorsArgument} to true, or omit {DetailsArgument}.");
            }

            if (registeredOnly)
            {
                throw new ToolException(
                    ToolErrorCodes.InvalidArgument,
                    $"'{RegisteredOnlyArgument}' true requires '{IndicatorsArgument}' true.",
                    RegisteredOnlyArgument,
                    $"Set {IndicatorsArgument} to true, or omit {RegisteredOnlyArgument}.");
            }

            return Task.FromResult(BuildJson(new List<IndicatorCatalogEntry>(), details: false, screener, includeExecution: true, includeLimits: includeLimits, executionContractVersion: executionContractVersion));
        }

        IEnumerable<IndicatorCatalogEntry> selected = _catalog.Entries;
        if (filter is not null)
        {
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < filter.Count; index++)
            {
                wanted.Add(ResolveTypeName(filter[index], $"{FilterArgument}[{index}]"));
            }

            selected = selected.Where(entry => wanted.Contains(entry.Type));
        }

        if (category is not null)
        {
            selected = selected.Where(entry => string.Equals(entry.Category, category, StringComparison.Ordinal));
        }

        if (registeredOnly)
        {
            selected = selected.Where(entry => entry.IsRegistered);
        }

        return Task.FromResult(BuildJson(selected.ToList(), details, screener, includeExecution: true, includeLimits: includeLimits, executionContractVersion: executionContractVersion));
    }

    /// <summary>The whole indicator catalogue with details (the content of the indicator catalogue resource).</summary>
    public string IndicatorCatalogJson() => BuildJson(_catalog.Entries.ToList(), details: true, screener: false);

    /// <summary>The screener catalogue alone (the content of the screener catalogue resource).</summary>
    public string ScreenerCatalogJson() => ToolJson.Build(writer =>
    {
        writer.WriteStartObject();
        WriteScreenerCatalogProperties(writer);
        writer.WriteEndObject();
    });

    private string BuildJson(List<IndicatorCatalogEntry> entries, bool details, bool screener, bool includeExecution = false, bool includeLimits = false, int? executionContractVersion = null)
    {
        var writeExecutionContracts = McpExecutionContractSnapshot.PrepareWriter(executionContractVersion, _executionContractSource);
        return ToolJson.Build(writer =>
        {
            writer.WriteStartObject();
            writer.WriteBoolean("compactDefaults", _compactDefaults);
            writer.WriteNumber("indicatorCount", entries.Count);
            writer.WriteString("periodUnit", PeriodUnit);
            writer.WriteStartArray("supportedTimeFrames");
            foreach (TimeFrame timeFrame in ReadOnlyGatewayContract.SupportedTimeFrames)
            {
                writer.WriteStringValue(timeFrame.ToString());
            }

            writer.WriteEndArray();
            writer.WriteStartArray("supportedChartSeriesTypes");
            writer.WriteStringValue(nameof(ChartType.HeikinAshi));
            writer.WriteStringValue(nameof(ChartType.Renko));
            writer.WriteStringValue(nameof(ChartType.Kagi));
            writer.WriteStringValue(nameof(ChartType.PointAndFigure));
            writer.WriteStringValue(nameof(ChartType.ThreeLineBreak));
            writer.WriteEndArray();
            writer.WriteStartArray("indicators");
            foreach (IndicatorCatalogEntry entry in entries)
            {
                WriteEntry(writer, entry, details);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("unitUndefined");
            foreach (IndicatorCatalogEntry entry in entries.Where(e => e.IsRegistered && e.Unit is null))
            {
                writer.WriteStringValue(entry.Type);
            }

            writer.WriteEndArray();
            if (screener)
            {
                writer.WriteStartObject("screener");
                WriteScreenerCatalogProperties(writer);
                writer.WriteEndObject();
            }

            WriteBacktestOptimization(writer);
            if (includeLimits)
            {
                (_limitSnapshot ?? throw new InvalidOperationException("The host did not supply validated limits.")).WriteJson(writer);
                writer.WriteStartObject("crossTickerAlignment");
                writer.WriteNumber("maxGapBars", CrossTickerAlignmentSettings.Resolve(_crossTickerAlignment));
                writer.WriteEndObject();
            }
            if (includeExecution)
            {
                WriteExecution(writer);
            }

            writeExecutionContracts?.Invoke(writer);

            writer.WriteEndObject();
        });
    }

    // The report metrics sa_optimize_backtest can rank by: every metric of the existing backtest report, minus the ones the production path never reports as Valid.
    private static void WriteBacktestOptimization(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("backtestOptimization");
        WriteStrings(writer, "objectives", OptimizationObjectives.Names);
        writer.WriteStartArray("excludedObjectives");
        foreach (KeyValuePair<string, string> excluded in OptimizationObjectives.Excluded)
        {
            writer.WriteStartObject();
            writer.WriteString("name", BacktestReportJson.JsonName(excluded.Key));
            writer.WriteString("reason", excluded.Value);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    // The block lists what the execution tools accept, drawn from the application's own tables, so a new hyperparameter or architecture appears here by itself.
    private void WriteExecution(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("execution");
        writer.WriteBoolean("enabled", _execution is not null);
        if (_execution is { } settings)
        {
            TrainingFramework[] frameworks = Enum.GetValues<TrainingFramework>();
            WriteStrings(writer, "frameworks", frameworks.Select(f => f.ToString()));
            writer.WriteStartObject("architectures");
            foreach (TrainingFramework framework in frameworks)
            {
                WriteStrings(writer, framework.ToString(), TrainingArchitectureCatalog.For(framework));
            }

            writer.WriteEndObject();
            writer.WriteStartObject("defaultArchitectures");
            foreach (TrainingFramework framework in frameworks)
            {
                writer.WriteString(framework.ToString(), TrainingArchitectureCatalog.DefaultFor(framework));
            }

            writer.WriteEndObject();
            writer.WriteStartArray("hyperparameters");
            foreach (TrainingHyperparameterDefinition definition in TrainingHyperparameterCatalog.All)
            {
                WriteHyperparameter(writer, definition);
            }

            writer.WriteEndArray();
            WriteFixedValues(writer, EphemeralFixedValues.Current);
            WriteReinforcementLearning(writer);
            WriteIsolationDisclosure(writer);
            WriteExecutionLimits(writer, settings);
        }

        writer.WriteEndObject();
    }

    private static void WriteIsolationDisclosure(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("isolation");
        writer.WriteString("kind", "os-temp-folder");
        writer.WriteBoolean("osSandboxed", false);
        writer.WriteBoolean("networkIsolated", false);
        writer.WriteBoolean("mutatesDataTree", false);
        writer.WriteString("disclosure", "Artifacts are isolated to an OS temporary folder under current user privileges without OS or network sandboxing.");
        writer.WriteEndObject();
    }

    private static void WriteHyperparameter(Utf8JsonWriter writer, TrainingHyperparameterDefinition definition)
    {
        writer.WriteStartObject();
        writer.WriteString("key", definition.Key);
        writer.WriteString("default", definition.DefaultValue);
        WriteStrings(writer, "frameworks", definition.Frameworks.Select(f => f.ToString()));
        if (definition.Architecture is not null)
        {
            writer.WriteString("architecture", definition.Architecture);
        }

        if (definition.Domain is { } domain)
        {
            writer.WriteString("kind", domain.Kind.ToString());
            if (domain.Minimum is { } minimum)
            {
                writer.WriteNumber("minimum", minimum);
                writer.WriteBoolean("minimumInclusive", domain.MinimumInclusive);
            }

            if (domain.Maximum is { } maximum)
            {
                writer.WriteNumber("maximum", maximum);
                writer.WriteBoolean("maximumInclusive", domain.MaximumInclusive);
            }
        }

        writer.WriteEndObject();
    }

    private static void WriteFixedValues(Utf8JsonWriter writer, EphemeralFixedValues fixedValues)
    {
        writer.WriteStartObject("fixed");
        writer.WriteString("timeframe", fixedValues.Timeframe.ToString());
        writer.WriteString("featureMode", fixedValues.FeatureMode.ToString());
        writer.WriteString("initializationMode", fixedValues.InitializationMode.ToString());
        writer.WriteString("ensembleMethod", fixedValues.EnsembleMethod.ToString());
        writer.WriteBoolean("fixedZScore", fixedValues.FixedZScore);
        writer.WriteBoolean("calibration", fixedValues.Calibration);
        writer.WriteBoolean("cpcv", fixedValues.Cpcv);
        writer.WriteEndObject();
    }

    // What sa_start_rl_training does, drawn from the RL contract: the numbers of the smoke run (a full run is not offered).
    private static void WriteReinforcementLearning(Utf8JsonWriter writer)
    {
        writer.WriteStartObject("reinforcementLearning");
        writer.WriteString("tool", "sa_start_rl_training");
        writer.WriteBoolean("smokeOnly", true);
        writer.WriteNumber("trainingTransitions", RlContract.SmokeTrainingTransitions);
        writer.WriteNumber("candidateSeeds", 1);
        writer.WriteNumber("deadlineMinutes", RlContract.JobDeadlineMinutes);
        writer.WriteString("costs", "factory defaults of the Backtest window");
        writer.WriteString("environment", "the application's managed training Python environment (not the embedded Python)");
        writer.WriteEndObject();
    }

    private static void WriteExecutionLimits(Utf8JsonWriter writer, SandboxedExecutionSettings settings)
    {
        writer.WriteStartObject("limits");
        writer.WriteNumber("keepLatestRuns", settings.KeepLatestRuns);
        writer.WriteNumber("orphanSessionMaxAgeHours", settings.OrphanSessionMaxAgeHours);
        writer.WriteNumber("maxConcurrentJobs", settings.MaxConcurrentJobs);
        writer.WriteNumber("statusTailMessages", settings.StatusTailMessages);
        writer.WriteNumber("maxPredictionBars", settings.MaxPredictionBars);
        writer.WriteNumber("cancelGraceSeconds", ExecutionLimits.CancelGraceSeconds);
        writer.WriteNumber("maxTrackedJobs", ExecutionLimits.MaxTrackedJobs);
        writer.WriteNumber("maxStatusMessageChars", ExecutionLimits.MaxStatusMessageChars);
        writer.WriteNumber("maxStageChars", ExecutionLimits.MaxStageChars);
        writer.WriteEndObject();
    }

    private void WriteScreenerCatalogProperties(Utf8JsonWriter writer)
    {
        writer.WriteString("timeFrame", RunScreenerTool.ScreenerTimeFrame.ToString());
        WriteStrings(writer, "sideTimeFrames", ReadOnlyGatewayContract.SupportedTimeFrames.Select(frame => frame.ToString()).ToList());
        WriteStrings(writer, "comparisons", ScreenerConditionBinder.ComparisonNames);
        WriteStrings(writer, "expandedComparisons", ConditionOperatorExpander.ExpandedComparisonNames);
        WriteStrings(writer, "groupOperators", ScreenerConditionBinder.LogicalOperatorNames);
        WriteNames(writer, "columns", _screenerCatalog.Columns);
        WriteStrings(writer, "unavailableColumns", _screenerCatalog.UnavailableColumns);
        WriteNames(writer, "criteria", _screenerCatalog.Criteria);
        WriteNames(writer, "prices", _screenerCatalog.Prices);
    }

    private static void WriteNames(Utf8JsonWriter writer, string name, IReadOnlyList<ScreenerCatalogName> items)
    {
        writer.WriteStartArray(name);
        foreach (ScreenerCatalogName item in items)
        {
            writer.WriteStartObject();
            writer.WriteString("name", item.Name);
            writer.WriteString("group", item.Group);
            writer.WriteString("description", item.Description);
            if (item.IsText)
            {
                writer.WriteBoolean("isText", true);
            }

            if (item.SuggestedIndicator is not null)
            {
                writer.WriteString("suggestedIndicator", item.SuggestedIndicator);
            }

            if (item.TemporalCapability is { } temporal)
            {
                writer.WriteString("temporalKind", temporal.TemporalKind);
                writer.WriteBoolean("supportsAsOfDate", temporal.SupportsAsOfDate);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private string ResolveTypeName(string name, string parameter)
    {
        return _catalog.Find(name)?.Type ?? throw new ToolException(
            ToolErrorCodes.UnknownIndicator,
            $"Unknown indicator type '{name}'.",
            parameter,
            "Call sa_get_capabilities without indicatorTypeFilter to list the type names.");
    }

    private static void WriteEntry(Utf8JsonWriter writer, IndicatorCatalogEntry entry, bool details)
    {
        writer.WriteStartObject();
        writer.WriteString("type", entry.Type);
        writer.WriteBoolean("isRegistered", entry.IsRegistered);
        writer.WriteString("displayName", entry.DisplayName);
        if (entry.Category is not null)
        {
            writer.WriteString("category", entry.Category);
        }

        if (entry.BacktestEligibility is not null)
        {
            writer.WriteString("backtestEligibility", entry.BacktestEligibility);
        }

        if (details && entry.IsRegistered)
        {
            if (entry.ScreenerEligibility is not null)
            {
                writer.WriteString("screenerEligibility", entry.ScreenerEligibility);
            }

            if (entry.DefaultPriceSource is not null)
            {
                writer.WriteString("defaultPriceSource", entry.DefaultPriceSource);
            }

            writer.WriteBoolean("isCrossTicker", entry.IsCrossTicker);
            WriteStrings(writer, "outputSeriesNames", entry.OutputSeriesNames);
            WriteStrings(writer, "nonCausalSeries", entry.NonCausalSeries);
            if (entry.Unit is not null)
            {
                writer.WriteString("unit", entry.Unit);
            }
            else
            {
                writer.WriteNull("unit");
            }

            if (entry.SeriesUnits is not null)
            {
                writer.WriteStartObject("seriesUnits");
                foreach (string seriesName in entry.OutputSeriesNames)
                {
                    if (entry.SeriesUnits.TryGetValue(seriesName, out string? seriesUnit))
                    {
                        writer.WriteString(seriesName, seriesUnit);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteStartArray("parameters");
            foreach (IndicatorParameterDescriptor parameter in entry.Parameters)
            {
                WriteParameter(writer, parameter);
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteParameter(Utf8JsonWriter writer, IndicatorParameterDescriptor parameter)
    {
        writer.WriteStartObject();
        writer.WriteString("name", parameter.Name);
        writer.WriteString("displayName", parameter.DisplayName);
        if (parameter.Description is not null)
        {
            writer.WriteString("description", parameter.Description);
        }

        writer.WriteString("type", parameter.Type);
        WriteValue(writer, "default", parameter.Default);
        WriteBound(writer, "min", parameter.Min);
        WriteBound(writer, "max", parameter.Max);
        WriteBound(writer, "guiMin", parameter.GuiMin);
        WriteBound(writer, "guiMax", parameter.GuiMax);
        if (parameter.AllowedValues is not null)
        {
            WriteStrings(writer, "allowedValues", parameter.AllowedValues);
        }

        writer.WriteEndObject();
    }

    private static void WriteBound(Utf8JsonWriter writer, string name, decimal? bound)
    {
        if (bound is { } value)
        {
            writer.WriteNumber(name, value);
        }
    }

    private static void WriteValue(Utf8JsonWriter writer, string name, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNull(name);
                break;
            case string text:
                writer.WriteString(name, text);
                break;
            case bool flag:
                writer.WriteBoolean(name, flag);
                break;
            case decimal number:
                writer.WriteNumber(name, number);
                break;
            case double number:
                writer.WriteNumber(name, number);
                break;
            case int number:
                writer.WriteNumber(name, number);
                break;
            case long number:
                writer.WriteNumber(name, number);
                break;
            case short number:
                writer.WriteNumber(name, number);
                break;
            case byte number:
                writer.WriteNumber(name, number);
                break;
            default:
                throw new NotSupportedException($"Parameter default of type {value.GetType().Name} cannot be written.");
        }
    }

    private static void WriteStrings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (string value in values)
        {
            writer.WriteStringValue(value);
        }

        writer.WriteEndArray();
    }
}
