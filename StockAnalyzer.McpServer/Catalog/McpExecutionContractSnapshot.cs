using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Services;
using StockAnalyzer.McpServer.Limits;
using StockAnalyzer.McpServer.Tools;

namespace StockAnalyzer.McpServer.Catalog;

/// <summary>Read-only observations of the evaluator contract and the host's existing resource services, not admission.</summary>
internal sealed class McpExecutionContractSnapshot(
    McpLimits limits,
    IPerformanceProfileService profileService,
    IResourceBudgetCoordinator coordinator)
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

    internal void WriteJson(Utf8JsonWriter writer)
    {
        var resources = profileService.ResolveEffectiveResources();
        long ceiling = coordinator.EffectiveCeilingBytes;
        CalculatorLimits standard = CalculatorLimits.Default;
        writer.WriteStartObject("executionContracts");
        writer.WriteNumber("schemaVersion", 1);
        writer.WriteStartObject("dsl");
        writer.WriteString("tool", "sa_evaluate_expressions");
        writer.WriteString("mode", standard.ExpansionMode.ToString());
        writer.WriteBoolean("profileExpandedSupported", false);
        writer.WriteBoolean("profileSettingsApplied", false);
        writer.WriteString("arithmetic", EvaluateExpressionsTool.ArithmeticContract);
        writer.WriteStartObject("limits");
        writer.WriteNumber("maxExpressionsPerCall", limits.MaxCalculatorExpressions);
        writer.WriteNumber("maxCombinedInputVariables", limits.MaxCalculatorVariables);
        writer.WriteNumber("maxInputElementsPerArray", DslArrayArena.MaxArrayLength);
        writer.WriteNumber("maxTotalInputArrayElements", EvaluateExpressionsTool.TotalInputArrayElementsLimit);
        writer.WriteNumber("maxExpressionChars", standard.MaxExpressionChars);
        writer.WriteNumber("maxTokens", standard.MaxTokens);
        writer.WriteNumber("maxNestingDepth", standard.MaxNestingDepth);
        writer.WriteNumber("maxIntegerExponent", standard.MaxIntegerExponent);
        writer.WriteNumber("maxFunctionArguments", standard.MaxFunctionArguments);
        writer.WriteNumber("maxStatisticalFunctionArguments", standard.MaxStatisticalFunctionArguments);
        writer.WriteNumber("maxVariadicFunctionArguments", standard.MaxVariadicFunctionArguments);
        writer.WriteNumber("maxArrayLiteralElements", standard.MaxArrayLiteralElements);
        writer.WriteNumber("maxArrayLength", standard.MaxArrayLength);
        writer.WriteNumber("maxArenaElements", standard.MaxArenaElements);
        writer.WriteNumber("maxExecutionOps", standard.MaxExecutionOps);
        writer.WriteNumber("maxStandardMatrixDimension", DslLinearAlgebraMath.MaxMatrixDim);
        writer.WriteNumber("maxStandardMonteCarloSamples", DslMonteCarloMath.MaxSamples);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteStartObject("readOnlyHost");
        writer.WriteString("appliesTo", "profileAwareReadOnlyCoreOperationsExcludingMcpExpressionEvaluator");
        writer.WriteBoolean("profileResourceSettingsApplied", true);
        writer.WriteNumber("workingMemoryBudgetBytes", resources.MaxWorkingMemoryBudgetBytes.Value);
        writer.WriteNumber("reservationCeilingBytes", ceiling);
        writer.WriteNumber("effectiveParallelism", resources.EffectiveParallelism.Value);
        writer.WriteNumber("hostMemoryShareRatio", limits.HostMemoryShareRatio);
        writer.WriteString("reservationScope", "processLocalEstimatedWorkingMemory");
        writer.WriteBoolean("availabilityGuaranteed", false);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}
