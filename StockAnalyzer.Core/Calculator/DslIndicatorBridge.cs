using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Calculator;

/// <summary>The array arguments of one <c>ind_*</c> call, by role. A role the row does not declare is the empty span.</summary>
internal readonly ref struct DslIndicatorInputs
{
    internal DslIndicatorInputs(
        ReadOnlySpan<decimal> series,
        ReadOnlySpan<decimal> high,
        ReadOnlySpan<decimal> low,
        ReadOnlySpan<decimal> close,
        ReadOnlySpan<decimal> volume,
        ReadOnlySpan<decimal> open = default)
    {
        Series = series;
        High = high;
        Low = low;
        Close = close;
        Volume = volume;
        Open = open;
    }

    internal ReadOnlySpan<decimal> Series { get; }

    internal ReadOnlySpan<decimal> High { get; }

    internal ReadOnlySpan<decimal> Low { get; }

    internal ReadOnlySpan<decimal> Close { get; }

    internal ReadOnlySpan<decimal> Volume { get; }

    internal ReadOnlySpan<decimal> Open { get; }
}

/// <summary>
/// Pure bridge between the calculator's decimal arrays and an <see cref="ICoreIndicator"/>: decodes the parameters, builds candles on a
/// synthetic daily time axis, runs a NEW engine instance, and writes the requested output series into the caller's span (null becomes the
/// caller's <c>fill</c>). It knows no evaluator type except <see cref="MathErrorCode"/>. Never throws for a recoverable failure.
/// </summary>
internal static class DslIndicatorBridge
{
    /// <summary>First synthetic bar time (a Monday, UTC); bar <c>i</c> is <c>origin + i days</c>. Calculator arrays carry no dates.</summary>
    internal static readonly DateTime SyntheticTimestampOrigin = new(2000, 1, 3, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The price source the bridge always uses (set explicitly: <see cref="PriceDataHelper.DefaultPriceType"/> is global mutable state).</summary>
    internal const PriceType BridgePriceSource = PriceType.Close;

    /// <summary>
    /// The one definition of the default parameters: the Screener's (and the MCP binder's) default settings. It reads
    /// <see cref="DefaultCoreIndicatorSettings.GetDefault"/> first and falls back to the engine's own default settings for a type without
    /// a static entry (for example ADX); the DSL re-implements neither rule.
    /// </summary>
    private static readonly ScreenerCatalogProvider DefaultsProvider = new();

    private static readonly FrozenDictionary<string, Lazy<CompiledBinding>> CompiledByFunctionName = DslIndicatorBindingCatalog.Rows
        .ToFrozenDictionary(
            static row => row.FunctionName,
            static row => new Lazy<CompiledBinding>(() => Compile(row), LazyThreadSafetyMode.ExecutionAndPublication),
            StringComparer.Ordinal);

    /// <summary>Everything resolved once per row: the default parameter prototype and the cached reflection handles.</summary>
    internal sealed class CompiledBinding
    {
        internal CoreIndicatorParameterBase? Prototype { get; init; }

        internal PropertyInfo[] ParameterProperties { get; init; } = Array.Empty<PropertyInfo>();

        internal decimal?[] Minimums { get; init; } = Array.Empty<decimal?>();

        internal decimal?[] Maximums { get; init; } = Array.Empty<decimal?>();

        /// <summary>The default value of every parameter, read once from <see cref="Prototype"/>; completes the omitted trailing parameters.</summary>
        internal decimal[] DefaultParameterValues { get; init; } = Array.Empty<decimal>();

        /// <summary>The settable <see cref="PriceType"/> property named <c>PriceSource</c> of the parameter type, when it has one.</summary>
        internal PropertyInfo? PriceSourceProperty { get; init; }

        /// <summary>A configuration defect of the row (the catalogue tests require null); the function then answers DOMAIN_ERROR.</summary>
        internal string? Error { get; init; }
    }

    /// <summary>The compiled handles of a row (created at first use, thread safe).</summary>
    internal static CompiledBinding GetCompiled(DslIndicatorBinding row)
        => CompiledByFunctionName.TryGetValue(row.FunctionName, out Lazy<CompiledBinding>? compiled)
            ? compiled.Value
            : new CompiledBinding { Error = $"Row '{row.FunctionName}' is not in the catalogue." };

    private static CompiledBinding Compile(DslIndicatorBinding row)
    {
        try
        {
            CoreIndicatorParameterBase? prototype = DefaultsProvider.GetDefaultSettings(row.Type, IndicatorFactory.Default)?.ParameterObject;
            if (row.Parameters.Count > 0 && prototype is null)
            {
                return new CompiledBinding { Error = $"No default parameter object exists for {row.Type}." };
            }

            Type? parameterType = prototype?.GetType();
            var properties = new PropertyInfo[row.Parameters.Count];
            var minimums = new decimal?[row.Parameters.Count];
            var maximums = new decimal?[row.Parameters.Count];
            var defaults = new decimal[row.Parameters.Count];
            for (int i = 0; i < row.Parameters.Count; i++)
            {
                DslIndicatorParameter parameter = row.Parameters[i];
                PropertyInfo? property = parameterType!.GetProperty(parameter.PropertyName, BindingFlags.Public | BindingFlags.Instance);
                bool typeMatches = property is not null && parameter.Kind switch
                {
                    DslIndicatorParameterKind.Int => property.PropertyType == typeof(int),
                    DslIndicatorParameterKind.Decimal => property.PropertyType == typeof(decimal),
                    DslIndicatorParameterKind.Bool => property.PropertyType == typeof(bool),
                    DslIndicatorParameterKind.Double => property.PropertyType == typeof(double),
                    DslIndicatorParameterKind.Enum => property.PropertyType.IsEnum && Enum.GetUnderlyingType(property.PropertyType) == typeof(int),
                    _ => false,
                };
                if (property is null || !property.CanWrite || !typeMatches)
                {
                    return new CompiledBinding { Error = $"{parameterType.Name}.{parameter.PropertyName} is missing, read-only or incompatible with {parameter.Kind}." };
                }

                properties[i] = property;
                object? rawDefault = property.GetValue(prototype);
                defaults[i] = parameter.Kind switch
                {
                    DslIndicatorParameterKind.Bool => (bool)rawDefault! ? 1m : 0m,
                    DslIndicatorParameterKind.Enum => Convert.ToDecimal((int)rawDefault!, CultureInfo.InvariantCulture),
                    _ => Convert.ToDecimal(rawDefault, CultureInfo.InvariantCulture),
                };
                if (property.GetCustomAttribute<CoreParameterRangeAttribute>() is { } range)
                {
                    minimums[i] = Convert.ToDecimal(range.Minimum, CultureInfo.InvariantCulture);
                    maximums[i] = Convert.ToDecimal(range.Maximum, CultureInfo.InvariantCulture);
                }

                if (parameter.MinOverride is { } minOverride)
                {
                    minimums[i] = minimums[i] is { } existingMin ? Math.Max(existingMin, minOverride) : minOverride;
                }

                if (parameter.MaxOverride is { } maxOverride)
                {
                    maximums[i] = maximums[i] is { } existingMax ? Math.Min(existingMax, maxOverride) : maxOverride;
                }
            }

            if (row.OrderConstraint is { } order
                && (order.LessIndex == order.GreaterIndex
                    || (uint)order.LessIndex >= (uint)row.Parameters.Count
                    || (uint)order.GreaterIndex >= (uint)row.Parameters.Count))
            {
                return new CompiledBinding { Error = $"{row.FunctionName} declares an order constraint with an invalid parameter index." };
            }

            PropertyInfo? priceSource = parameterType?.GetProperty("PriceSource", BindingFlags.Public | BindingFlags.Instance);
            if (priceSource is not null && (!priceSource.CanWrite || priceSource.PropertyType != typeof(PriceType)))
            {
                priceSource = null;
            }

            return new CompiledBinding
            {
                Prototype = prototype,
                ParameterProperties = properties,
                Minimums = minimums,
                Maximums = maximums,
                DefaultParameterValues = defaults,
                PriceSourceProperty = priceSource,
            };
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            return new CompiledBinding { Error = error.Message };
        }
    }

    /// <summary>
    /// Allocation-free check of the supplied parameter scalars: finite by construction, integral for <see cref="DslIndicatorParameterKind.Int"/>
    /// (and inside <see cref="int"/>), and inside the property's <see cref="CoreParameterRangeAttribute"/>. The parameter object's own
    /// <c>Validate</c> runs later, inside <see cref="Run"/>.
    /// </summary>
    internal static bool TryValidateParameterValues(DslIndicatorBinding row, ReadOnlySpan<decimal> values)
    {
        CompiledBinding compiled = GetCompiled(row);
        if (compiled.Error is not null || values.Length > row.Parameters.Count)
        {
            return false;
        }

        for (int i = 0; i < values.Length; i++)
        {
            decimal value = values[i];
            bool validKind = row.Parameters[i].Kind switch
            {
                DslIndicatorParameterKind.Int => DslMathValidation.TryReadInt32InRange(value, int.MinValue, int.MaxValue, out _),
                DslIndicatorParameterKind.Decimal => true,
                DslIndicatorParameterKind.Bool => DslMathValidation.TryReadStrictBool(value, out _),
                DslIndicatorParameterKind.Enum => DslMathValidation.TryReadEnumInt(value, compiled.ParameterProperties[i].PropertyType, out _),
                DslIndicatorParameterKind.Double => DslMathValidation.TryReadFiniteDoubleInRange(value, double.NegativeInfinity, double.PositiveInfinity, out _),
                _ => false,
            };
            if (!validKind)
            {
                return false;
            }

            if ((compiled.Minimums[i] is { } minimum && value < minimum) || (compiled.Maximums[i] is { } maximum && value > maximum))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The row's <see cref="DslIndicatorBinding.OrderConstraint"/> on the COMPLETED parameter values: a parameter the caller omitted
    /// (only trailing ones can be) takes its default, so <c>ind_macd(c, 0, 26)</c> is judged as (26, default long, default signal).
    /// Allocation-free. A row without a constraint is always valid; a row with a configuration defect is not.
    /// </summary>
    internal static bool TryValidateParameterOrder(DslIndicatorBinding row, ReadOnlySpan<decimal> suppliedValues)
    {
        if (row.OrderConstraint is not { } order)
        {
            return true;
        }

        CompiledBinding compiled = GetCompiled(row);
        if (compiled.Error is not null)
        {
            return false;
        }

        decimal less = order.LessIndex < suppliedValues.Length ? suppliedValues[order.LessIndex] : compiled.DefaultParameterValues[order.LessIndex];
        decimal greater = order.GreaterIndex < suppliedValues.Length ? suppliedValues[order.GreaterIndex] : compiled.DefaultParameterValues[order.GreaterIndex];
        return order.AllowEqual ? less <= greater : less < greater;
    }

    /// <summary>
    /// True when every bar <c>(open = close, high, low, close, volume = 0)</c> passes <see cref="CandleData.IsValid"/>, which for such a bar
    /// means <c>high &gt;= low</c> and <c>low &lt;= close &lt;= high</c>. The shared definition is reused (a struct, no allocation); a
    /// non-positive price is NOT rejected, so spreads and other signed series are valid input.
    /// </summary>
    internal static bool AreValidHighLowClose(ReadOnlySpan<decimal> high, ReadOnlySpan<decimal> low, ReadOnlySpan<decimal> close)
    {
        for (int i = 0; i < close.Length; i++)
        {
            if (!new CandleData(SyntheticTimestampOrigin, close[i], high[i], low[i], close[i], 0L).IsValid())
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// True when every bar <c>(open, high, low, close, volume = 0)</c> passes <see cref="CandleData.IsValid"/>, which means
    /// <c>high &gt;= low</c>, <c>low &lt;= open &lt;= high</c>, and <c>low &lt;= close &lt;= high</c>.
    /// </summary>
    internal static bool AreValidOpenHighLowClose(
        ReadOnlySpan<decimal> open,
        ReadOnlySpan<decimal> high,
        ReadOnlySpan<decimal> low,
        ReadOnlySpan<decimal> close)
    {
        for (int i = 0; i < close.Length; i++)
        {
            if (!new CandleData(SyntheticTimestampOrigin, open[i], high[i], low[i], close[i], 0L).IsValid())
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>True when every volume is an integer in <c>[0, long.MaxValue]</c> (the range of <see cref="CoreCandleData.Volume"/>).</summary>
    internal static bool AreValidVolumes(ReadOnlySpan<decimal> volumes)
    {
        foreach (decimal volume in volumes)
        {
            if (volume < 0m || volume > long.MaxValue || volume != decimal.Truncate(volume))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Runs one row. <paramref name="parameterValues"/> are the leading parameters the caller supplied (the rest keep the default
    /// parameter object's values). <paramref name="output"/> has the input length; null engine values become <paramref name="fill"/>.
    /// Preconditions (guaranteed by the evaluator's pre-budget checks, not repeated here): every input span the row reads has the
    /// length of <paramref name="output"/>, volumes pass <see cref="AreValidVolumes"/> (the <see cref="long"/> cast is unchecked), and a
    /// High/Low/Close row passes <see cref="AreValidHighLowClose"/>.
    /// </summary>
    internal static MathErrorCode Run(
        DslIndicatorBinding row,
        in DslIndicatorInputs inputs,
        ReadOnlySpan<decimal> parameterValues,
        int outputIndex,
        decimal fill,
        Span<decimal> output)
    {
        CompiledBinding compiled = GetCompiled(row);
        if (compiled.Error is not null || outputIndex < 0 || outputIndex >= row.Outputs.Count)
        {
            return MathErrorCode.DomainError;
        }

        int n = output.Length;
        CoreCandleData[] candles = BuildCandles(row, in inputs, n);

        IIndicatorResult result;
        PriceType resolvedPriceSource = BridgePriceSource;
        try
        {
            CoreIndicatorParameterBase? parameters = BuildParameters(row, compiled, parameterValues);
            ICoreIndicator? indicator = IndicatorFactory.Default.Create(row.Type, parameters);
            if (indicator is null)
            {
                return MathErrorCode.DomainError;
            }

            if (indicator is CoreIndicatorBase engine)
            {
                if (row.PriceSourceMode == DslIndicatorPriceSourceMode.ForceClose)
                {
                    engine.PriceSource = BridgePriceSource;
                }
                else
                {
                    resolvedPriceSource = engine.PriceSource;
                }
            }

            result = indicator.Calculate(candles);
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            return MathErrorCode.DomainError;
        }

        if (!result.IsSuccessful
            || !IndicatorOutputSeriesResolver.TryResolveSeries(result, row.Type, row.Outputs[outputIndex].SeriesName, resolvedPriceSource, out IReadOnlyList<decimal?> series))
        {
            return MathErrorCode.DomainError;
        }

        SeriesLengthResolution resolution = ClassifySeriesLength(series.Count, n, row.AllowProjectedFutureTail);
        if (resolution == SeriesLengthResolution.Mismatch)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (resolution == SeriesLengthResolution.PadWithFill)
        {
            output[0] = DslElementaryMath.NormalizeZero(fill);
            return MathErrorCode.None;
        }

        for (int i = 0; i < n; i++)
        {
            output[i] = DslElementaryMath.NormalizeZero(series[i] ?? fill);
        }

        return MathErrorCode.None;
    }

    /// <summary>How a resolved engine series of <c>seriesCount</c> values relates to the <c>barCount</c> input bars.</summary>
    internal enum SeriesLengthResolution
    {
        /// <summary>One value per bar (or a forward-plotted causal cloud truncated to input length): used as is.</summary>
        Exact,

        /// <summary>One input bar and an empty series (engines return an empty series below 2 bars): the single output is the fill.</summary>
        PadWithFill,

        /// <summary>Any other length: the engine broke the one-value-per-bar contract.</summary>
        Mismatch,
    }

    /// <summary>The length rule of <see cref="Run"/>: the empty series of a 1-bar input is absorbed, and only explicitly marked projected spans may exceed <c>barCount</c>.</summary>
    internal static SeriesLengthResolution ClassifySeriesLength(int seriesCount, int barCount, bool allowProjectedFutureTail = false)
    {
        if (seriesCount == barCount || (allowProjectedFutureTail && seriesCount > barCount))
        {
            return SeriesLengthResolution.Exact;
        }

        return seriesCount == 0 && barCount == 1 ? SeriesLengthResolution.PadWithFill : SeriesLengthResolution.Mismatch;
    }

    private static CoreIndicatorParameterBase? BuildParameters(DslIndicatorBinding row, CompiledBinding compiled, ReadOnlySpan<decimal> parameterValues)
    {
        if (compiled.Prototype is null)
        {
            return null;
        }

        CoreIndicatorParameterBase parameters = compiled.Prototype.Clone();
        for (int i = 0; i < parameterValues.Length; i++)
        {
            // Each branch is boxed on its own so value types are not implicitly promoted.
            object boxed = row.Parameters[i].Kind switch
            {
                DslIndicatorParameterKind.Int => (int)parameterValues[i],
                DslIndicatorParameterKind.Decimal => parameterValues[i],
                DslIndicatorParameterKind.Bool => parameterValues[i] != 0m,
                DslIndicatorParameterKind.Double => (double)parameterValues[i],
                DslIndicatorParameterKind.Enum => Enum.ToObject(compiled.ParameterProperties[i].PropertyType, (int)parameterValues[i]),
                _ => throw new ArgumentOutOfRangeException(nameof(row), row.Parameters[i].Kind, "Unknown parameter kind."),
            };
            compiled.ParameterProperties[i].SetValue(parameters, boxed);
        }

        if (row.PriceSourceMode == DslIndicatorPriceSourceMode.ForceClose)
        {
            compiled.PriceSourceProperty?.SetValue(parameters, BridgePriceSource);
        }

        parameters.Validate();
        return parameters;
    }

    /// <summary>
    /// Candle mapping: a <see cref="DslIndicatorInputRole.Series"/> row gets flat candles (open = high = low = close = value); an OHLC/HLC
    /// row gets <c>open</c> from <see cref="DslIndicatorInputs.Open"/> when declared (otherwise <c>close</c>); volume is the volume array or 0.
    /// Bar <c>i</c> is stamped <c>SyntheticTimestampOrigin + i days</c>.
    /// </summary>
    private static CoreCandleData[] BuildCandles(DslIndicatorBinding row, in DslIndicatorInputs inputs, int n)
    {
        bool hasSeries = row.HasSeriesInput;
        bool hasOpen = row.HasOpenInput;
        bool hasVolume = row.HasVolumeInput;
        var candles = new CoreCandleData[n];
        for (int i = 0; i < n; i++)
        {
            decimal close = hasSeries ? inputs.Series[i] : (inputs.Close.IsEmpty ? 0m : inputs.Close[i]);
            decimal open = hasSeries ? close : (hasOpen ? inputs.Open[i] : close);
            decimal high = hasSeries || inputs.High.IsEmpty ? close : inputs.High[i];
            decimal low = hasSeries || inputs.Low.IsEmpty ? close : inputs.Low[i];
            long volume = hasVolume ? (long)inputs.Volume[i] : 0L;
            candles[i] = new CoreCandleData(SyntheticTimestampOrigin.AddDays(i), open, high, low, close, volume);
        }

        return candles;
    }

    /// <summary>The failures the bridge converts to DOMAIN_ERROR; cancellation and out-of-memory are never swallowed.</summary>
    private static bool IsRecoverable(Exception error) => error is not (OperationCanceledException or OutOfMemoryException);
}
