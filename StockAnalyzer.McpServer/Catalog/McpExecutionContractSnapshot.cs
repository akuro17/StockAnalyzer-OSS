using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Catalog;

/// <summary>Read-only observations of the evaluator contract and the host's existing resource services, not admission.</summary>
internal sealed class McpExecutionContractSnapshot(
    McpLimits limits,
    Func<IPerformanceProfileService> profileService,
    Func<IResourceBudgetCoordinator> coordinator,
    Func<ResourceBudgetObservation?> tryObserve)
{
    // Direct discovery omits descriptions by its existing policy. Full schema/doc descriptions retain the exact contract;
    // this follows the existing optional limits FreeObject convention without growing unrelated discovery metadata.
    internal const string SchemaDescription =
        "Opt-in object, all described children required and non-null. schemaVersion: integer 1. " +
        "dsl: object with tool: string sa_evaluate_expressions; mode: string StandardContract; " +
        "profileExpandedSupported: boolean false; profileSettingsApplied: boolean false (this evaluator only); " +
        "arithmetic: string describing System.Decimal and existing IEEE-754 binary64 functions narrowed via ToDecimalOrNull. " +
        "dsl.limits: object of integers: maxExpressionsPerCall (expressions/call), maxCombinedInputVariables (scalar+array variable count/call), " +
        "maxInputElementsPerArray (elements/input array), maxTotalInputArrayElements (elements across input arrays/call), " +
        "maxExpressionChars (characters/expression), maxTokens (tokens/expression), maxNestingDepth (nesting levels/expression), " +
        "maxIntegerExponent (absolute integer exponent bound for ^ and threshold for the exact decimal pow path only, not the entire pow domain), " +
        "maxFunctionArguments (regular variadic argument count only), maxStatisticalFunctionArguments (statistical variadic argument count only); " +
        "fixed/nonvariadic arity is function-specific. maxVariadicFunctionArguments (declared argument count setting, not an enforced arity in this evaluator), " +
        "maxArrayLiteralElements (elements/array literal), maxArrayLength (elements/array), maxArenaElements (arena elements/batch), " +
        "maxExecutionOps (budget operations/expression), maxStandardMatrixDimension (standard linear-algebra matrix dimension, not every matrix/optimization API), " +
        "maxStandardMonteCarloSamples (samples/standard Monte Carlo call). " +
        "readOnlyHost: object with appliesTo: string profileAwareReadOnlyCoreOperationsExcludingMcpExpressionEvaluator; " +
        "profileResourceSettingsApplied: boolean true (supplied registered host service, not GUI state); " +
        "workingMemoryBudgetBytes: integer host-resolved bytes after share scaling/floor/alignment; " +
        "reservationCeilingBytes: integer bytes from the current coordinator getter; effectiveParallelism: integer concurrent-worker count; " +
        "hostMemoryShareRatio: number validated configured ratio (0.1..1.0); reservationScope: string processLocalEstimatedWorkingMemory; " +
        "availabilityGuaranteed: boolean false. The snapshot directly resolves resources once and then reads the ceiling separately; the ceiling getter can independently resolve resources again. Both values may change before another call. " +
        "No reservation, free-memory measurement, active-reservation detail, machine/profile identity, path or file content.";

    internal const string IncludeArgument = "includeExecutionContracts";
    internal const string VersionArgument = "executionContractsSchemaVersion";
    internal const string V2Property = "executionContractsV2";
    internal const int LegacyVersion = 1;
    internal const int TypedVersion = 2;
    private const string EvaluatorTool = "sa_evaluate_expressions";
    private const string HostAppliesTo = "profileAwareReadOnlyCoreOperationsExcludingMcpExpressionEvaluator";
    private const string ReservationScope = "processLocalEstimatedWorkingMemory";

    private static readonly string ObservationPrefix = "obs-" + RandomNumberGenerator.GetHexString(12, lowercase: true) + "-";
    private static long _observationSequence;

    private sealed record DslLimit(string Name, string Unit, Func<McpLimits, CalculatorLimits, int> Read);

    // One ordered field list supplies both versions and the typed schema.
    private static readonly DslLimit[] DslLimits =
    [
        new(EvaluateExpressionsTool.MaxExpressionsPerCallKey, "Expressions per call.", static (limits, standard) => limits.MaxCalculatorExpressions),
        new(EvaluateExpressionsTool.MaxCombinedInputVariablesKey, "Scalar and array variable count per call.", static (limits, standard) => limits.MaxCalculatorVariables),
        new(EvaluateExpressionsTool.MaxInputElementsPerArrayKey, "Elements per input array.", static (limits, standard) => DslArrayArena.MaxArrayLength),
        new(EvaluateExpressionsTool.MaxTotalInputArrayElementsKey, "Elements across input arrays per call.", static (limits, standard) => EvaluateExpressionsTool.TotalInputArrayElementsLimit),
        new(EvaluateExpressionsTool.MaxExpressionCharsKey, "Characters per expression.", static (limits, standard) => standard.MaxExpressionChars),
        new("maxTokens", "Tokens per expression.", static (limits, standard) => standard.MaxTokens),
        new("maxNestingDepth", "Nesting levels per expression.", static (limits, standard) => standard.MaxNestingDepth),
        new("maxIntegerExponent", "Absolute integer exponent bound for ^ and threshold for exact decimal pow only.", static (limits, standard) => standard.MaxIntegerExponent),
        new("maxFunctionArguments", "Regular variadic arguments; fixed arity is function-specific.", static (limits, standard) => standard.MaxFunctionArguments),
        new("maxStatisticalFunctionArguments", "Statistical variadic arguments.", static (limits, standard) => standard.MaxStatisticalFunctionArguments),
        new("maxVariadicFunctionArguments", "Declared argument count; not an enforced arity here.", static (limits, standard) => standard.MaxVariadicFunctionArguments),
        new("maxArrayLiteralElements", "Elements per array literal.", static (limits, standard) => standard.MaxArrayLiteralElements),
        new("maxArrayLength", "Elements per array.", static (limits, standard) => standard.MaxArrayLength),
        new("maxArenaElements", "Arena elements per batch.", static (limits, standard) => standard.MaxArenaElements),
        new("maxExecutionOps", "Budget operations per expression.", static (limits, standard) => standard.MaxExecutionOps),
        new("maxStandardMatrixDimension", "Standard linear algebra matrix dimension; not every matrix API.", static (limits, standard) => DslLinearAlgebraMath.MaxMatrixDim),
        new("maxStandardMonteCarloSamples", "Samples per Standard Monte Carlo call.", static (limits, standard) => DslMonteCarloMath.MaxSamples),
    ];

    internal McpExecutionContractSnapshot(McpLimits limits, IPerformanceProfileService profileService, IResourceBudgetCoordinator coordinator)
        : this(limits, () => profileService, () => coordinator, () => ObserveHost(profileService, coordinator))
    {
    }

    internal static ResourceBudgetObservation? ObserveHost(IPerformanceProfileService? profiles, IResourceBudgetCoordinator? budgets)
        => profiles is ReadOnlyPerformanceProfileService host
           && budgets is IResourceBudgetObservationSource source
           && source.TryObserve(host, out var observation)
            ? observation : null;

    internal static int? SelectVersion(JsonElement arguments)
    {
        bool include = ToolArgs.Boolean(arguments, IncludeArgument) ?? false;
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(VersionArgument, out var raw))
            return include ? LegacyVersion : null;

        if (!include || raw.ValueKind != JsonValueKind.Number || !raw.TryGetInt32(out int version)
            || version is not (LegacyVersion or TypedVersion))
        {
            throw new ToolException(ToolErrorCodes.InvalidArgument,
                $"'{VersionArgument}' requires '{IncludeArgument}' true and integer version 1 or 2.", VersionArgument);
        }

        return version;
    }

    internal static Action<Utf8JsonWriter>? PrepareWriter(
        int? version, Func<McpExecutionContractSnapshot>? source)
    {
        if (version is null)
            return null;

        if (version == LegacyVersion)
            return writer => (source?.Invoke() ?? throw Unavailable()).WriteLegacyJson(writer);

        var snapshot = source?.Invoke() ?? throw Unavailable();
        var observed = snapshot.ObserveValidatedHost();
        string id = NextObservationId();
        return writer => snapshot.WriteJson(writer, V2Property, TypedVersion, observed, id);
    }

    private ResourceBudgetObservation ObserveValidatedHost()
    {
        if (tryObserve() is not { } observed
            || observed.WorkingMemoryBudgetBytes < DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes
            || observed.ReservationCeilingBytes <= 0 || observed.EffectiveParallelism <= 0
            || !double.IsFinite(observed.HostMemoryShareRatio)
            || observed.HostMemoryShareRatio < DynamicResourceBoundsCalculator.MinHostMemoryShareRatio
            || observed.HostMemoryShareRatio > DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio)
        {
            throw Unavailable();
        }
        return observed;
    }

    private static ToolException Unavailable() => new(ToolErrorCodes.DataUnavailable,
        "The host did not supply execution-contract disclosure.", IncludeArgument);

    private static string NextObservationId()
        => ObservationPrefix + AdvanceObservationSequence(ref _observationSequence).ToString(CultureInfo.InvariantCulture);

    internal static long AdvanceObservationSequence(ref long sequence)
    {
        long previous;
        do
        {
            previous = Volatile.Read(ref sequence);
            if (previous == long.MaxValue)
                throw Unavailable();
        } while (Interlocked.CompareExchange(ref sequence, previous + 1, previous) != previous);

        return previous + 1;
    }

    internal static ToolSchema BuildTypedSchema()
    {
        var bounds = ToolSchema.Object();
        foreach (var limit in DslLimits)
            bounds.Integer(limit.Name, limit.Unit, required: true, minimum: 1);

        var dsl = ToolSchema.Object()
            .String("tool", "Standard evaluator.", required: true, allowedValues: [EvaluatorTool])
            .String("mode", "Calculator expansion mode.", required: true,
                allowedValues: [CalculatorLimits.Default.ExpansionMode.ToString()])
            .Boolean("profileExpandedSupported", "Always false for this evaluator.", required: true)
            .Boolean("profileSettingsApplied", "Always false for this evaluator.", required: true)
            .String("arithmetic", "Arithmetic representation and conversion rules.", required: true)
            .NestedObject("limits", "Standard evaluator bounds.", bounds, required: true);
        var host = ToolSchema.Object()
            .String("appliesTo", "Host observation scope.", required: true, allowedValues: [HostAppliesTo])
            .Boolean("profileResourceSettingsApplied", "Always true for the observed read-only host.", required: true)
            .Integer("workingMemoryBudgetBytes", "Host-resolved bytes after share scaling, floor and alignment.",
                required: true, minimum: DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes)
            .Integer("reservationCeilingBytes", "Coordinator's adopted ceiling in bytes.", required: true, minimum: 1)
            .Integer("effectiveParallelism", "Concurrent worker count.", required: true, minimum: 1)
            .Number("hostMemoryShareRatio", "Read-only host share ratio.", required: true,
                minimum: (decimal)DynamicResourceBoundsCalculator.MinHostMemoryShareRatio,
                maximum: (decimal)DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio)
            .String("reservationScope", "Ceiling scope.", required: true, allowedValues: [ReservationScope])
            .Boolean("availabilityGuaranteed", "Always false; not an admission result.", required: true);
        return ToolSchema.Object()
            .Integer("schemaVersion", "Typed observation version.", required: true, minimum: TypedVersion, maximum: TypedVersion)
            .String("observationId", "Opaque process-local observation identifier. Equality only.", required: true)
            .NestedObject("dsl", "Standard evaluator contract.", dsl, required: true)
            .NestedObject("readOnlyHost", "One read-only host resource observation.", host, required: true);
    }

    private void WriteLegacyJson(Utf8JsonWriter writer)
    {
        var resources = profileService().ResolveEffectiveResources();
        long ceiling = coordinator().EffectiveCeilingBytes;
        WriteJson(writer, "executionContracts", LegacyVersion,
            new(resources.MaxWorkingMemoryBudgetBytes.Value, ceiling, resources.EffectiveParallelism.Value, limits.HostMemoryShareRatio));
    }

    private void WriteJson(Utf8JsonWriter writer, string property, int version,
        ResourceBudgetObservation observation, string? observationId = null)
    {
        CalculatorLimits standard = CalculatorLimits.Default;
        writer.WriteStartObject(property);
        writer.WriteNumber("schemaVersion", version);
        if (observationId is not null)
            writer.WriteString("observationId", observationId);
        writer.WriteStartObject("dsl");
        writer.WriteString("tool", EvaluatorTool);
        writer.WriteString("mode", standard.ExpansionMode.ToString());
        writer.WriteBoolean("profileExpandedSupported", false);
        writer.WriteBoolean("profileSettingsApplied", false);
        writer.WriteString("arithmetic", EvaluateExpressionsTool.ArithmeticContract);
        writer.WriteStartObject("limits");
        foreach (var limit in DslLimits)
            writer.WriteNumber(limit.Name, limit.Read(limits, standard));
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteStartObject("readOnlyHost");
        writer.WriteString("appliesTo", HostAppliesTo);
        writer.WriteBoolean("profileResourceSettingsApplied", true);
        writer.WriteNumber("workingMemoryBudgetBytes", observation.WorkingMemoryBudgetBytes);
        writer.WriteNumber("reservationCeilingBytes", observation.ReservationCeilingBytes);
        writer.WriteNumber("effectiveParallelism", observation.EffectiveParallelism);
        writer.WriteNumber("hostMemoryShareRatio", observation.HostMemoryShareRatio);
        writer.WriteString("reservationScope", ReservationScope);
        writer.WriteBoolean("availabilityGuaranteed", false);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}
