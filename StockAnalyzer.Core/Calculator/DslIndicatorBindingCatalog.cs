using System.Collections.Frozen;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Models.Indicators.Trend;
using StockAnalyzer.Core.Models.Indicators.Volatility;
using StockAnalyzer.Core.Models.Parameters;

namespace StockAnalyzer.Core.Calculator;

/// <summary>
/// The rows of the DSL indicator bridge (data only) and their lookups. A row is admitted only when the contract tests prove it causal,
/// timestamp independent and identical to a direct engine call. This type must not read <see cref="ExpressionCalculator.Functions"/>:
/// that list is built from <see cref="FunctionInfos"/> (static-initialisation order).
/// </summary>
internal static class DslIndicatorBindingCatalog
{
    private static readonly DslIndicatorInputRole[] SeriesInput = { DslIndicatorInputRole.Series };

    private static readonly DslIndicatorInputRole[] HighLowCloseInput =
    {
        DslIndicatorInputRole.High,
        DslIndicatorInputRole.Low,
        DslIndicatorInputRole.Close,
    };

    private static readonly DslIndicatorInputRole[] SeriesVolumeInput =
    {
        DslIndicatorInputRole.Series,
        DslIndicatorInputRole.Volume,
    };

    private static readonly DslIndicatorOutput[] MainSameAsInput =
    {
        new(IndicatorResult.MainSeriesName, DslIndicatorUnit.SameAsInput),
    };

    /// <summary>The rows in function-registration order (appended after the frozen v1..v10 functions).</summary>
    internal static IReadOnlyList<DslIndicatorBinding> Rows { get; } = new DslIndicatorBinding[]
    {
        new(
            "sma",
            IndicatorType.SMA,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreSmaParameter.Period), DslIndicatorParameterKind.Int) },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "ema",
            IndicatorType.EMA,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreEmaParameter.Period), DslIndicatorParameterKind.Int) },
            MainSameAsInput,
            DslIndicatorCostClass.Light),
        new(
            "rsi",
            IndicatorType.RSI,
            SeriesInput,
            new DslIndicatorParameter[] { new(nameof(CoreRsiParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100) },
            DslIndicatorCostClass.Light),
        new(
            "macd",
            IndicatorType.MACD,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreMacdParameter.ShortPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreMacdParameter.LongPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreMacdParameter.SignalPeriod), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(CoreMacdIndicator.MacdSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreMacdIndicator.SignalSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreMacdIndicator.HistogramSeriesName, DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Light)
        {
            OrderConstraint = new DslIndicatorParameterOrder(LessIndex: 0, GreaterIndex: 1),
        },
        new(
            "bb",
            IndicatorType.BB,
            SeriesInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreBollingerBandsParameter.Period), DslIndicatorParameterKind.Int),
                new(nameof(CoreBollingerBandsParameter.StdDevMultiplier), DslIndicatorParameterKind.Decimal),
            },
            new DslIndicatorOutput[]
            {
                new(CoreBollingerBandsIndicator.MiddleSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreBollingerBandsIndicator.UpperSeriesName, DslIndicatorUnit.SameAsInput),
                new(CoreBollingerBandsIndicator.LowerSeriesName, DslIndicatorUnit.SameAsInput),
            },
            DslIndicatorCostClass.Medium),
        new(
            "atr",
            IndicatorType.ATR,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreAtrParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.PriceNative) },
            DslIndicatorCostClass.Light),
        new(
            "adx",
            IndicatorType.ADX,
            HighLowCloseInput,
            new DslIndicatorParameter[] { new(nameof(CoreAdxParameter.Period), DslIndicatorParameterKind.Int) },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(nameof(CoreAdxIndicator.PlusDI), DslIndicatorUnit.Percent0To100),
                new(nameof(CoreAdxIndicator.MinusDI), DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Light),
        new(
            "stoch",
            IndicatorType.Stoch,
            HighLowCloseInput,
            new DslIndicatorParameter[]
            {
                new(nameof(CoreStochasticParameter.KPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochasticParameter.DPeriod), DslIndicatorParameterKind.Int),
                new(nameof(CoreStochasticParameter.Smooth), DslIndicatorParameterKind.Int),
            },
            new DslIndicatorOutput[]
            {
                new(IndicatorResult.MainSeriesName, DslIndicatorUnit.Percent0To100),
                new(CoreStochasticIndicator.SlowDSeriesName, DslIndicatorUnit.Percent0To100),
            },
            DslIndicatorCostClass.Medium),
        new(
            "obv",
            IndicatorType.OBV,
            SeriesVolumeInput,
            Array.Empty<DslIndicatorParameter>(),
            new DslIndicatorOutput[] { new(IndicatorResult.MainSeriesName, DslIndicatorUnit.VolumeCount) },
            DslIndicatorCostClass.Light),
    };

    private static readonly FrozenDictionary<string, DslIndicatorBinding> ByFunctionName =
        Rows.ToFrozenDictionary(static row => row.FunctionName, StringComparer.Ordinal);

    /// <summary>The <see cref="CalculatorFunctionInfo"/> of every row, in row order, with the signature produced by <see cref="DslIndicatorBinding.FormatSignature"/>.</summary>
    internal static IReadOnlyList<CalculatorFunctionInfo> FunctionInfos { get; } = Rows
        .Select(static row => new CalculatorFunctionInfo(row.FunctionName, row.MinArguments, row.MaxArguments, row.FormatSignature()))
        .ToArray();

    /// <summary>True (and the row) when <paramref name="functionName"/> is an <c>ind_*</c> bridge function.</summary>
    internal static bool TryGet(string functionName, out DslIndicatorBinding row)
    {
        if (ByFunctionName.TryGetValue(functionName, out DslIndicatorBinding? found))
        {
            row = found;
            return true;
        }

        row = null!;
        return false;
    }

    /// <summary>True when <paramref name="functionName"/> names a bridge function (the array-return decision of <c>CalculatorArrayFunctions.ReturnsArray</c>).</summary>
    internal static bool IsIndicatorFunction(string functionName) => ByFunctionName.ContainsKey(functionName);
}
