using System;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Calculator;

/// <summary>Shape representability for general matrix operations, independent of work and execution budgets.</summary>
public readonly record struct GeneralMatrixShapeLimits(
    DslExpansionMode ExpansionMode, int EffectiveMaxArrayLength, int MaxAxisLength, int MaxSquareDimension);

/// <summary>
/// Structural and evaluation safety bounds for <see cref="ExpressionCalculator"/>.
/// Under <see cref="DslExpansionMode.StandardContract"/> (default &amp; MCP), enforces legacy fixed bounds (512 / 32,768).
/// Under opt-in <see cref="DslExpansionMode.ProfileExpanded"/>, scales dynamically from <see cref="ResolvedPerformanceResources"/>.
/// </summary>
public sealed record CalculatorLimits
{
    // Shared input-variable policy for opt-in external binding and the MCP numeric input configuration.
    // The standalone pure evaluator and legacy local requests do not acquire this admission cap.
    public const int DefaultMaxInputVariables = 50;
    public const int MaxAllowedInputVariables = 200;
    public const int MaxAllowedExpressionChars = 4096;
    public const int MaxAllowedTokens = 2048;
    public const int MaxAllowedNestingDepth = 64;
    public const int MaxAllowedIntegerExponent = 1024;
    public const int MaxAllowedFunctionArguments = 64;
    public const int MaxAllowedExecutionOps = 1_000_000;
    public const int MaxAllowedArrayLiteralElements = 512;
    public const int MinAllowedArenaElements = DslArrayArena.DefaultMaxArenaElements;
    public const int MaxAllowedArenaElements = DslArrayArena.MaxAllowedArenaElements;

    public static CalculatorLimits Default { get; } = new();

    public DslExpansionMode ExpansionMode { get; init; } = DslExpansionMode.StandardContract;

    public int MaxArrayLength { get; init; } = DslArrayArena.MaxArrayLength;

    public int MaxExpressionChars { get; init; } = 512;

    public int MaxTokens { get; init; } = 256;

    public int MaxNestingDepth { get; init; } = 16;

    public int MaxIntegerExponent { get; init; } = 64;

    public int MaxFunctionArguments { get; init; } = 8;

    public int MaxStatisticalFunctionArguments { get; init; } = 32;

    public int MaxVariadicFunctionArguments { get; init; } = 64;

    public int MaxArrayLiteralElements { get; init; } = 512;

    public int MaxExecutionOps { get; init; } = 10_000;

    public int MaxArenaElements { get; init; } = DslArrayArena.DefaultMaxArenaElements;

    /// <summary>
    /// Derives <see cref="CalculatorLimits"/> from <see cref="ResolvedPerformanceResources"/>, isolating
    /// <see cref="DslExpansionMode.StandardContract"/> whenever <c>ExpandedDslEnabled</c> is false.
    /// </summary>
    public static CalculatorLimits CreateFromResources(ResolvedPerformanceResources resources)
    {
        ArgumentNullException.ThrowIfNull(resources);

        if (!resources.ExpandedDslEnabled.Value)
        {
            return new CalculatorLimits
            {
                ExpansionMode = DslExpansionMode.StandardContract,
                MaxArrayLength = Math.Clamp(resources.DslMaxArrayLength.Value, 1, DslArrayArena.MaxArrayLength),
                MaxArrayLiteralElements = Math.Clamp(resources.DslMaxArrayLength.Value, 1, MaxAllowedArrayLiteralElements),
                MaxArenaElements = Math.Clamp(resources.DslMaxArenaElements.Value, MinAllowedArenaElements, MaxAllowedArenaElements),
                MaxExecutionOps = Math.Clamp(resources.DslMaxExecutionOps.Value, 1, MaxAllowedExecutionOps),
                MaxNestingDepth = Math.Clamp(resources.DslMaxNestingDepth.Value, 1, MaxAllowedNestingDepth)
            };
        }

        int expandedArena = Math.Max(MinAllowedArenaElements, resources.DslMaxArenaElements.Value);
        int expandedArrayLen = Math.Clamp(resources.DslMaxArrayLength.Value, 1, expandedArena);
        return new CalculatorLimits
        {
            ExpansionMode = DslExpansionMode.ProfileExpanded,
            MaxArrayLength = expandedArrayLen,
            MaxArrayLiteralElements = expandedArrayLen,
            MaxArenaElements = expandedArena,
            MaxExecutionOps = Math.Max(1, resources.DslMaxExecutionOps.Value),
            MaxNestingDepth = Math.Clamp(resources.DslMaxNestingDepth.Value, 1, DynamicResourceBoundsCalculator.MaxDslNestingDepthHardLimit),
            MaxExpressionChars = (int)Math.Clamp((long)expandedArrayLen * 8L, 16_384L, 1_048_576L),
            MaxTokens = (int)Math.Clamp((long)expandedArrayLen * 4L, 8_192L, 524_288L)
        };
    }

    /// <summary>
    /// Resolves the active per-evaluation execution operation budget from <paramref name="resources"/>,
    /// falling back to <see cref="Default"/> when no performance profile is supplied.
    /// </summary>
    public static int ResolveMaxExecutionOps(ResolvedPerformanceResources? resources)
        => resources is null ? Default.MaxExecutionOps : CreateFromResources(resources).MaxExecutionOps;

    /// <summary>Queries the general matrix shape contract without creating an arena or evaluating a function.</summary>
    public GeneralMatrixShapeLimits GetGeneralMatrixShapeLimits()
    {
        Validate();
        return GetGeneralMatrixShapeLimits(ExpansionMode, MaxArrayLength);
    }

    // The arena supplies the already resolved per-evaluation values on a cold failure path.
    internal static GeneralMatrixShapeLimits GetGeneralMatrixShapeLimits(DslExpansionMode mode, int length)
    {
        int axis = GetGeneralMatrixAxisGuard(mode, length);
        long root = (long)Math.Sqrt(length);
        // Check the integer boundary before applying the independent axis guard.
        if (root * root > length) root--;
        else if ((root + 1L) * (root + 1L) <= length) root++;
        return new(mode, length, axis, Math.Min(axis, (int)root));
    }

    internal static int GetGeneralMatrixAxisGuard(DslExpansionMode mode, int effectiveMaxArrayLength)
        => mode == DslExpansionMode.ProfileExpanded ? effectiveMaxArrayLength : DslLinearAlgebraMath.MaxMatrixDim;

    /// <summary>
    /// Validates that every configured limit is within its allowed range for the active <see cref="ExpansionMode"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when any limit falls outside its allowed range.</exception>
    public void Validate()
    {
        if (ExpansionMode == DslExpansionMode.ProfileExpanded)
        {
            ValidateRange(MaxExpressionChars, int.MaxValue, nameof(MaxExpressionChars));
            ValidateRange(MaxTokens, int.MaxValue, nameof(MaxTokens));
            ValidateRange(MaxNestingDepth, DynamicResourceBoundsCalculator.MaxDslNestingDepthHardLimit, nameof(MaxNestingDepth));
            ValidateRange(MaxIntegerExponent, MaxAllowedIntegerExponent, nameof(MaxIntegerExponent));
            ValidateRange(MaxFunctionArguments, MaxAllowedFunctionArguments, nameof(MaxFunctionArguments));
            ValidateRange(MaxStatisticalFunctionArguments, MaxAllowedFunctionArguments, nameof(MaxStatisticalFunctionArguments));
            ValidateRange(MaxVariadicFunctionArguments, MaxAllowedFunctionArguments, nameof(MaxVariadicFunctionArguments));
            ValidateRange(MaxExecutionOps, int.MaxValue, nameof(MaxExecutionOps));
            if (MaxArenaElements < MinAllowedArenaElements)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(MaxArenaElements),
                    MaxArenaElements,
                    $"{nameof(MaxArenaElements)} must be at least {MinAllowedArenaElements}.");
            }

            ValidateRange(MaxArrayLength, MaxArenaElements, nameof(MaxArrayLength));
            ValidateRange(MaxArrayLiteralElements, MaxArrayLength, nameof(MaxArrayLiteralElements));
            return;
        }

        ValidateRange(MaxExpressionChars, MaxAllowedExpressionChars, nameof(MaxExpressionChars));
        ValidateRange(MaxTokens, MaxAllowedTokens, nameof(MaxTokens));
        ValidateRange(MaxNestingDepth, MaxAllowedNestingDepth, nameof(MaxNestingDepth));
        ValidateRange(MaxIntegerExponent, MaxAllowedIntegerExponent, nameof(MaxIntegerExponent));
        ValidateRange(MaxFunctionArguments, MaxAllowedFunctionArguments, nameof(MaxFunctionArguments));
        ValidateRange(MaxStatisticalFunctionArguments, MaxAllowedFunctionArguments, nameof(MaxStatisticalFunctionArguments));
        ValidateRange(MaxVariadicFunctionArguments, MaxAllowedFunctionArguments, nameof(MaxVariadicFunctionArguments));
        ValidateRange(MaxArrayLength, MaxAllowedArrayLiteralElements, nameof(MaxArrayLength));
        ValidateRange(MaxArrayLiteralElements, MaxAllowedArrayLiteralElements, nameof(MaxArrayLiteralElements));
        ValidateRange(MaxExecutionOps, MaxAllowedExecutionOps, nameof(MaxExecutionOps));
        if (MaxArenaElements < MinAllowedArenaElements || MaxArenaElements > MaxAllowedArenaElements)
        {
            throw new ArgumentOutOfRangeException(
                nameof(MaxArenaElements),
                MaxArenaElements,
                $"{nameof(MaxArenaElements)} must be between {MinAllowedArenaElements} and {MaxAllowedArenaElements}.");
        }
    }

    private static void ValidateRange(int value, int maxAllowed, string paramName)
    {
        if (value < 1 || value > maxAllowed)
        {
            throw new ArgumentOutOfRangeException(paramName, value, $"{paramName} must be between 1 and {maxAllowed}.");
        }
    }
}
