using System.Text;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Calculator;

/// <summary>The array an <c>ind_*</c> function reads at one argument position.</summary>
internal enum DslIndicatorInputRole
{
    /// <summary>One price series; the engine reads only its price source (Close), so it is mapped to a flat candle.</summary>
    Series,

    Open,

    High,

    Low,

    Close,

    /// <summary>Non-negative integer volumes (<see cref="CoreCandleData.Volume"/> is a <see cref="long"/>).</summary>
    Volume,
}

/// <summary>How the bridge configures <see cref="Models.Indicators.CoreIndicatorBase.PriceSource"/> and any <c>PriceSource</c> parameter property.</summary>
internal enum DslIndicatorPriceSourceMode
{
    /// <summary>Forces <see cref="DslIndicatorBridge.BridgePriceSource"/> (<see cref="PriceType.Close"/>), overriding global defaults.</summary>
    ForceClose,

    /// <summary>Preserves the engine/prototype default <see cref="PriceType"/> (for example <see cref="PriceType.Typical"/> on RollingVWAP/VWAP).</summary>
    PreserveEngineDefault,
}

/// <summary>The numeric kind of one DSL parameter of an <c>ind_*</c> function.</summary>
internal enum DslIndicatorParameterKind
{
    /// <summary>The scalar must be integral and fit <see cref="int"/>; the parameter property is an <see cref="int"/>.</summary>
    Int,

    /// <summary>The parameter property is a <see cref="decimal"/>.</summary>
    Decimal,

    /// <summary>The scalar must be strictly <c>0</c> or <c>1</c>; the parameter property is a <see cref="bool"/>.</summary>
    Bool,

    /// <summary>The scalar must be integral and defined in the property's enum type; the parameter property is that enum.</summary>
    Enum,

    /// <summary>The scalar must convert to a finite <see cref="double"/>; the parameter property is a <see cref="double"/>.</summary>
    Double,
}

/// <summary>Canonical unit of one indicator output series (SSoT shared with MCP capabilities).</summary>
public enum DslIndicatorUnit
{
    /// <summary>The unit of the input array the function was given.</summary>
    SameAsInput,

    /// <summary>Oscillator bounded to 0..100 (percent points).</summary>
    Percent0To100,

    /// <summary>Price units of the symbol (a price distance such as ATR).</summary>
    PriceNative,

    /// <summary>A volume count (shares or contracts).</summary>
    VolumeCount,

    /// <summary>Unbounded percentage points (for example Rate of Change or Normalized ATR).</summary>
    Percent,

    /// <summary>Oscillator bounded to -100..0 (percent points, such as Williams %R).</summary>
    PercentMinus100To0,

    /// <summary>Unbounded oscillator index points (for example Commodity Channel Index).</summary>
    IndexPoints,

    /// <summary>Binary pattern/condition flag (<c>0</c> or <c>1</c>).</summary>
    BooleanFlag,

    /// <summary>Signed directional signal flag (<c>-1</c>, <c>0</c>, or <c>+1</c>).</summary>
    SignalFlag,

    /// <summary>Ratio, proportion, correlation coefficient, probability, or rate-of-return fraction.</summary>
    Ratio,

    /// <summary>Period, lag, half-life, or effective sample size counted in bars.</summary>
    PeriodCount,

    /// <summary>Phase or angular frequency measured in radians (or rad/bar).</summary>
    Radians,

    /// <summary>Phase or geometric trend angle measured in degrees.</summary>
    Degrees,

    /// <summary>Dimensionless statistic, Z-score, dB SNR, divergence, or standardized index.</summary>
    Dimensionless,

    /// <summary>Absolute return per unit of traded value (close × volume).</summary>
    InverseTradedValue,
}

/// <summary>Execution-budget class of a row. The ops per bar of each class are owned by <see cref="DslIndicatorCostClasses"/>.</summary>
internal enum DslIndicatorCostClass
{
    /// <summary>One pass over the bars.</summary>
    Light,

    /// <summary>A window scan per bar.</summary>
    Medium,

    /// <summary>Heavy rolling spectral, SSA, or statistical pass per bar (256 ops/bar; at N=512 consumes 4,096 of 10,000 units).</summary>
    Heavy = 256,

    /// <summary>Very heavy iterative/MLE pass per bar (512 ops/bar; at N=512 consumes 8,192 of 10,000 units).</summary>
    VeryHeavy = 512,
}

/// <summary>The one definition of the ops-per-bar of each <see cref="DslIndicatorCostClass"/>.</summary>
internal static class DslIndicatorCostClasses
{
    internal const int LightOpsPerBar = 8;
    internal const int MediumOpsPerBar = 64;
    internal const int HeavyOpsPerBar = 256;
    internal const int VeryHeavyOpsPerBar = 512;

    internal static int OpsPerBar(DslIndicatorCostClass costClass) => costClass switch
    {
        DslIndicatorCostClass.Light => LightOpsPerBar,
        DslIndicatorCostClass.Medium => MediumOpsPerBar,
        DslIndicatorCostClass.Heavy => HeavyOpsPerBar,
        DslIndicatorCostClass.VeryHeavy => VeryHeavyOpsPerBar,
        _ => throw new ArgumentOutOfRangeException(nameof(costClass), costClass, "Unknown cost class."),
    };
}

/// <summary>A parameter property of the indicator's parameter object that the DSL exposes (positional, optional trailing).</summary>
internal readonly record struct DslIndicatorParameter(
    string PropertyName,
    DslIndicatorParameterKind Kind,
    decimal? MinOverride = null,
    decimal? MaxOverride = null);

/// <summary>
/// An ordering rule between two parameters of a row, as data: the value at <see cref="LessIndex"/> must be smaller than (or equal to, when
/// <see cref="AllowEqual"/> is true) the value at <see cref="GreaterIndex"/> (indices into <see cref="DslIndicatorBinding.Parameters"/>).
/// It is evaluated on the parameter values AFTER the defaults have completed the omitted trailing parameters.
/// </summary>
internal readonly record struct DslIndicatorParameterOrder(int LessIndex, int GreaterIndex, bool AllowEqual = false);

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

    /// <summary>An optional ordering constraint between two parameters (for example MACD short &lt; long); null when the row has none.</summary>
    public DslIndicatorParameterOrder? OrderConstraint { get; init; }

    /// <summary>How the bridge sets <c>PriceSource</c>; defaults to <see cref="DslIndicatorPriceSourceMode.ForceClose"/>.</summary>
    public DslIndicatorPriceSourceMode PriceSourceMode { get; init; } = DslIndicatorPriceSourceMode.ForceClose;

    /// <summary>True when causal leading spans (such as Ichimoku SenkouSpanA/B) extend past the last bar; the bridge reads only <c>[0..n-1]</c>.</summary>
    public bool AllowProjectedFutureTail { get; init; }

    public string FunctionName => FunctionPrefix + Id;

    /// <summary>True when the row reads one price series (each bar becomes a flat candle).</summary>
    public bool HasSeriesInput { get; } = Inputs.Contains(DslIndicatorInputRole.Series);

    /// <summary>True when the row reads the open price array.</summary>
    public bool HasOpenInput { get; } = Inputs.Contains(DslIndicatorInputRole.Open);

    /// <summary>True when the row reads the volume array.</summary>
    public bool HasVolumeInput { get; } = Inputs.Contains(DslIndicatorInputRole.Volume);

    /// <summary>True when the row reads High, Low and Close: every bar must then satisfy <c>High &gt;= Low</c> and <c>Low &lt;= Close &lt;= High</c>.</summary>
    public bool HasHighLowCloseInputs { get; } =
        Inputs.Contains(DslIndicatorInputRole.High) && Inputs.Contains(DslIndicatorInputRole.Low) && Inputs.Contains(DslIndicatorInputRole.Close);

    /// <summary>True when the row reads Open, High, Low and Close: every bar must satisfy <see cref="CandleData.IsValid"/>.</summary>
    public bool HasOpenHighLowCloseInputs { get; } =
        Inputs.Contains(DslIndicatorInputRole.Open)
        && Inputs.Contains(DslIndicatorInputRole.High)
        && Inputs.Contains(DslIndicatorInputRole.Low)
        && Inputs.Contains(DslIndicatorInputRole.Close);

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
        DslIndicatorInputRole.Open => "open",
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
