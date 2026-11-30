using System.Text;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Calculator;

/// <summary>The array an <c>ind_*</c> function reads at one argument position.</summary>
internal enum DslIndicatorInputRole
{
    /// <summary>One price series; the engine reads only its price source (Close), so it is mapped to a flat candle.</summary>
    Series,

    High,

    Low,

    Close,

    /// <summary>Non-negative integer volumes (<see cref="CoreCandleData.Volume"/> is a <see cref="long"/>).</summary>
    Volume,
}

/// <summary>The numeric kind of one DSL parameter of an <c>ind_*</c> function.</summary>
internal enum DslIndicatorParameterKind
{
    /// <summary>The scalar must be integral and fit <see cref="int"/>; the parameter property is an <see cref="int"/>.</summary>
    Int,

    /// <summary>The parameter property is a <see cref="decimal"/>.</summary>
    Decimal,
}

/// <summary>Unit of one output series, defined for the DSL documentation only (the MCP catalogue keeps reporting no unit).</summary>
internal enum DslIndicatorUnit
{
    /// <summary>The unit of the input array the function was given.</summary>
    SameAsInput,

    /// <summary>Oscillator bounded to 0..100 (percent points).</summary>
    Percent0To100,

    /// <summary>Price units of the symbol (a price distance such as ATR).</summary>
    PriceNative,

    /// <summary>A volume count (shares or contracts).</summary>
    VolumeCount,
}

/// <summary>Execution-budget class of a row. The ops per bar of each class are owned by <see cref="DslIndicatorCostClasses"/>.</summary>
internal enum DslIndicatorCostClass
{
    /// <summary>One pass over the bars.</summary>
    Light,

    /// <summary>A window scan per bar.</summary>
    Medium,
}

/// <summary>The one definition of the ops-per-bar of each <see cref="DslIndicatorCostClass"/>.</summary>
internal static class DslIndicatorCostClasses
{
    internal const int LightOpsPerBar = 8;
    internal const int MediumOpsPerBar = 64;

    internal static int OpsPerBar(DslIndicatorCostClass costClass) => costClass switch
    {
        DslIndicatorCostClass.Light => LightOpsPerBar,
        DslIndicatorCostClass.Medium => MediumOpsPerBar,
        _ => throw new ArgumentOutOfRangeException(nameof(costClass), costClass, "Unknown cost class."),
    };
}

/// <summary>A parameter property of the indicator's parameter object that the DSL exposes (positional, optional trailing).</summary>
internal readonly record struct DslIndicatorParameter(string PropertyName, DslIndicatorParameterKind Kind);

/// <summary>
/// An ordering rule between two parameters of a row, as data: the value at <see cref="LessIndex"/> must be strictly smaller than the
/// value at <see cref="GreaterIndex"/> (indices into <see cref="DslIndicatorBinding.Parameters"/>). It is evaluated on the parameter
/// values AFTER the defaults have completed the omitted trailing parameters.
/// </summary>
internal readonly record struct DslIndicatorParameterOrder(int LessIndex, int GreaterIndex);

/// <summary>One selectable output series of a row: the engine series name and its unit.</summary>
internal readonly record struct DslIndicatorOutput(string SeriesName, DslIndicatorUnit Unit);

/// <summary>
/// One row of the DSL indicator binding catalogue: everything the bridge needs to expose an indicator engine as the built-in
/// function <c>ind_&lt;Id&gt;(inputs, fill[, parameters[, out]])</c>. Data only; the behaviour lives in <see cref="DslIndicatorBridge"/>.
/// </summary>
internal sealed record DslIndicatorBinding(
    string Id,
    IndicatorType Type,
    IReadOnlyList<DslIndicatorInputRole> Inputs,
    IReadOnlyList<DslIndicatorParameter> Parameters,
    IReadOnlyList<DslIndicatorOutput> Outputs,
    DslIndicatorCostClass Cost)
{
    /// <summary>Prefix of every indicator-bridge function name.</summary>
    internal const string FunctionPrefix = "ind_";

    /// <summary>Name of the required warm-up substitute argument that directly follows the input arrays.</summary>
    internal const string FillArgumentName = "fill";

    /// <summary>Name of the optional output selector argument of a row with two or more outputs.</summary>
    internal const string OutputArgumentName = "out";

    /// <summary>An optional strict ordering between two parameters (MACD: short period below long period); null when the row has none.</summary>
    public DslIndicatorParameterOrder? OrderConstraint { get; init; }

    public string FunctionName => FunctionPrefix + Id;

    /// <summary>True when the row reads one price series (each bar becomes a flat candle).</summary>
    public bool HasSeriesInput { get; } = Inputs.Contains(DslIndicatorInputRole.Series);

    /// <summary>True when the row reads the volume array.</summary>
    public bool HasVolumeInput { get; } = Inputs.Contains(DslIndicatorInputRole.Volume);

    /// <summary>True when the row reads High, Low and Close: every bar must then satisfy <c>High &gt;= Low</c> and <c>Low &lt;= Close &lt;= High</c>.</summary>
    public bool HasHighLowCloseInputs { get; } =
        Inputs.Contains(DslIndicatorInputRole.High) && Inputs.Contains(DslIndicatorInputRole.Low) && Inputs.Contains(DslIndicatorInputRole.Close);

    /// <summary>True when the row has two or more outputs and therefore accepts the trailing <c>out</c> selector.</summary>
    public bool HasOutputSelector => Outputs.Count >= 2;

    /// <summary>Inputs plus <c>fill</c>.</summary>
    public int MinArguments => Inputs.Count + 1;

    /// <summary>Inputs, <c>fill</c>, every parameter and, for a row with 2+ outputs, <c>out</c>.</summary>
    public int MaxArguments => Inputs.Count + 1 + Parameters.Count + (HasOutputSelector ? 1 : 0);

    /// <summary>
    /// The one producer of the signature text used by <see cref="CalculatorFunctionInfo.Signature"/> and the documentation:
    /// <c>ind_x(inputs, fill[, p1, p2[, out]])</c>. <c>out</c> may only be passed together with every parameter.
    /// </summary>
    public string FormatSignature()
    {
        var text = new StringBuilder(FunctionName).Append('(');
        for (int i = 0; i < Inputs.Count; i++)
        {
            text.Append(InputArgumentName(Inputs[i])).Append(", ");
        }

        text.Append(FillArgumentName);
        if (Parameters.Count > 0)
        {
            text.Append("[, ");
            for (int i = 0; i < Parameters.Count; i++)
            {
                if (i > 0)
                {
                    text.Append(", ");
                }

                text.Append(ParameterArgumentName(Parameters[i].PropertyName));
            }

            if (HasOutputSelector)
            {
                text.Append("[, ").Append(OutputArgumentName).Append(']');
            }

            text.Append(']');
        }
        else if (HasOutputSelector)
        {
            text.Append("[, ").Append(OutputArgumentName).Append(']');
        }

        return text.Append(')').ToString();
    }

    internal static string InputArgumentName(DslIndicatorInputRole role) => role switch
    {
        DslIndicatorInputRole.Series => "series",
        DslIndicatorInputRole.High => "high",
        DslIndicatorInputRole.Low => "low",
        DslIndicatorInputRole.Close => "close",
        DslIndicatorInputRole.Volume => "volume",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown input role."),
    };

    /// <summary>The documented argument name of a parameter property: the property name with a lower-case first letter.</summary>
    internal static string ParameterArgumentName(string propertyName)
        => propertyName.Length == 0 ? propertyName : char.ToLowerInvariant(propertyName[0]) + propertyName[1..];
}
