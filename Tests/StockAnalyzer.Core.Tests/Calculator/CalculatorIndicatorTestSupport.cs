#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>Deterministic OHLCV arrays (decimal, valid bars) used by the indicator-bridge tests.</summary>
internal sealed record IndicatorTestBars(decimal[] Open, decimal[] High, decimal[] Low, decimal[] Close, decimal[] Volume)
{
    internal int Count => Close.Length;
}

/// <summary>Shared helpers of the indicator-bridge tests. Real <see cref="CoreCandleData"/> and real indicators only (no mocks).</summary>
internal static class CalculatorIndicatorTestSupport
{
    internal const int DefaultBarCount = 200;
    internal const int DefaultSeed = 20261129;

    /// <summary>A fill that no indicator value of the test data can equal.</summary>
    internal const decimal DistinctiveFill = -4242.25m;

    /// <summary>The empty scalar-variable map of the calculator batch calls.</summary>
    internal static readonly IReadOnlyDictionary<string, decimal> NoScalars = new Dictionary<string, decimal>(StringComparer.Ordinal);

    /// <summary>Parameter values used by the parity tests, by property name (a row property missing here fails the test on purpose).</summary>
    internal static readonly IReadOnlyDictionary<string, decimal> OverrideValues = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["Period"] = 7m,
        ["ShortPeriod"] = 5m,
        ["LongPeriod"] = 13m,
        ["SignalPeriod"] = 4m,
        ["StdDevMultiplier"] = 1.5m,
        ["KPeriod"] = 9m,
        ["DPeriod"] = 4m,
        ["Smooth"] = 2m,
    };

    internal static IEnumerable<object[]> RowOutputs()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            for (int output = 0; output < row.Outputs.Count; output++)
            {
                yield return new object[] { row.Id, output };
            }
        }
    }

    internal static IEnumerable<object[]> RowIds()
        => DslIndicatorBindingCatalog.Rows.Select(row => new object[] { row.Id });

    internal static DslIndicatorBinding Row(string id)
        => DslIndicatorBindingCatalog.Rows.Single(row => row.Id == id);

    internal static IndicatorTestBars Generate(int bars = DefaultBarCount, int seed = DefaultSeed)
    {
        var random = new Random(seed);
        var open = new decimal[bars];
        var high = new decimal[bars];
        var low = new decimal[bars];
        var close = new decimal[bars];
        var volume = new decimal[bars];
        decimal previous = 100m;
        for (int i = 0; i < bars; i++)
        {
            decimal c = Math.Max(5m, previous + (random.Next(-300, 301) / 100m));
            decimal o = previous;
            open[i] = o;
            close[i] = c;
            high[i] = Math.Max(o, c) + (random.Next(0, 100) / 100m);
            low[i] = Math.Max(0.5m, Math.Min(o, c) - (random.Next(0, 100) / 100m));
            volume[i] = random.Next(1000, 100000);
            previous = c;
        }

        return new IndicatorTestBars(open, high, low, close, volume);
    }

    /// <summary>The bars with every bar from <paramref name="startIndex"/> on replaced by absurd but valid values.</summary>
    internal static IndicatorTestBars Poison(IndicatorTestBars bars, int startIndex)
    {
        decimal[] open = (decimal[])bars.Open.Clone();
        decimal[] high = (decimal[])bars.High.Clone();
        decimal[] low = (decimal[])bars.Low.Clone();
        decimal[] close = (decimal[])bars.Close.Clone();
        decimal[] volume = (decimal[])bars.Volume.Clone();
        for (int i = startIndex; i < bars.Count; i++)
        {
            decimal level = (i % 2 == 0) ? 900m : 3m;
            open[i] = level;
            close[i] = level + 1m;
            high[i] = level + 5m;
            low[i] = level - 2m;
            volume[i] = (i % 2 == 0) ? 7_000_000m : 11m;
        }

        return new IndicatorTestBars(open, high, low, close, volume);
    }

    internal static IndicatorTestBars Prefix(IndicatorTestBars bars, int count) => new(
        bars.Open[..count], bars.High[..count], bars.Low[..count], bars.Close[..count], bars.Volume[..count]);

    /// <summary>Runs one row through the bridge: the array of each declared role is taken from <paramref name="bars"/> (a Series role reads Close).</summary>
    internal static decimal[] RunBridge(
        DslIndicatorBinding row,
        IndicatorTestBars bars,
        decimal[] parameterValues,
        int outputIndex,
        decimal fill)
    {
        bool hasSeries = row.Inputs.Contains(DslIndicatorInputRole.Series);
        bool hasVolume = row.Inputs.Contains(DslIndicatorInputRole.Volume);
        var inputs = new DslIndicatorInputs(
            hasSeries ? bars.Close : ReadOnlySpan<decimal>.Empty,
            !hasSeries ? bars.High : ReadOnlySpan<decimal>.Empty,
            !hasSeries ? bars.Low : ReadOnlySpan<decimal>.Empty,
            !hasSeries ? bars.Close : ReadOnlySpan<decimal>.Empty,
            hasVolume ? bars.Volume : ReadOnlySpan<decimal>.Empty);
        var output = new decimal[bars.Count];
        MathErrorCode error = DslIndicatorBridge.Run(row, in inputs, parameterValues, outputIndex, fill, output);
        Assert.Equal(MathErrorCode.None, error);
        return output;
    }

    internal static decimal[] OverridesOf(DslIndicatorBinding row)
        => row.Parameters.Select(parameter =>
        {
            Assert.True(OverrideValues.TryGetValue(parameter.PropertyName, out decimal value), $"No override value for {parameter.PropertyName}.");
            return value;
        }).ToArray();

    /// <summary>A fresh default parameter object (the Screener's default settings) with the given leading parameter values applied.</summary>
    internal static CoreIndicatorParameterBase? DirectParameters(DslIndicatorBinding row, decimal[] values)
    {
        CoreIndicatorSettings? settings = new ScreenerCatalogProvider().GetDefaultSettings(row.Type, IndicatorFactory.Default);
        CoreIndicatorParameterBase? parameters = settings?.ParameterObject;
        for (int i = 0; i < values.Length; i++)
        {
            System.Reflection.PropertyInfo property = parameters!.GetType().GetProperty(row.Parameters[i].PropertyName)!;
            property.SetValue(parameters, row.Parameters[i].Kind == DslIndicatorParameterKind.Int ? (object)(int)values[i] : (object)values[i]);
        }

        return parameters;
    }

    /// <summary>Candles for a direct engine call: real Open/High/Low/Volume of <paramref name="bars"/> and the given timestamps.</summary>
    internal static CoreCandleData[] RealCandles(IndicatorTestBars bars, Func<int, DateTime> timestamp)
    {
        var candles = new CoreCandleData[bars.Count];
        for (int i = 0; i < bars.Count; i++)
        {
            candles[i] = new CoreCandleData(timestamp(i), bars.Open[i], bars.High[i], bars.Low[i], bars.Close[i], (long)bars.Volume[i]);
        }

        return candles;
    }

    internal static DateTime StandardTimestamp(int index) => DslIndicatorBridge.SyntheticTimestampOrigin.AddDays(index);

    /// <summary>Another time axis: a different origin and irregular gaps of 1..5 days.</summary>
    internal static DateTime IrregularTimestamp(int index)
    {
        DateTime time = new DateTime(2011, 9, 28, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < index; i++)
        {
            time = time.AddDays(1 + ((i * 7) % 5));
        }

        return time;
    }

    /// <summary>Direct engine call on the Screener default parameters (plus the given overrides); the requested series with nulls kept.</summary>
    internal static IReadOnlyList<decimal?> DirectSeries(DslIndicatorBinding row, int outputIndex, decimal[] parameterValues, CoreCandleData[] candles)
    {
        CoreIndicatorParameterBase? parameters = DirectParameters(row, parameterValues);
        ICoreIndicator indicator = IndicatorFactory.Default.Create(row.Type, parameters)!;
        IIndicatorResult result = indicator.Calculate(candles);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.True(
            IndicatorOutputSeriesResolver.TryResolveSeries(result, row.Type, row.Outputs[outputIndex].SeriesName, PriceType.Close, out IReadOnlyList<decimal?> series),
            $"{row.FunctionName} output '{row.Outputs[outputIndex].SeriesName}' is missing.");
        return series;
    }

    internal static void AssertEqualWithFill(IReadOnlyList<decimal?> expected, decimal[] actual, decimal fill, int count, string context)
    {
        Assert.True(expected.Count >= count, $"{context}: engine returned {expected.Count} values.");
        for (int i = 0; i < count; i++)
        {
            decimal want = expected[i] ?? fill;
            if (want != actual[i])
            {
                Assert.Fail($"{context}: bar {i} expected {want} but was {actual[i]}.");
            }
        }
    }
}
