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
        ["Displacement"] = 3m,
        ["Fast"] = 3m,
        ["Slow"] = 20m,
        ["Q"] = 0.05m,
        ["R"] = 0.25m,
        ["Constant"] = 0.3m,
        ["VolumeFactor"] = 0.5m,
        ["Alpha"] = 0.2m,
        ["SmoothPeriod"] = 7m,
        ["CmoPeriod"] = 7m,
        ["TimeFrameMultiplier"] = 3m,
        ["Lag"] = 2m,
        ["RsiPeriod"] = 5m,
        ["StreakPeriod"] = 3m,
        ["PercentRankPeriod"] = 20m,
        ["LongRocPeriod"] = 10m,
        ["ShortRocPeriod"] = 7m,
        ["WmaPeriod"] = 6m,
        ["SmoothingPeriod"] = 4m,
        ["FastPeriod"] = 4m,
        ["SlowPeriod"] = 13m,
        ["CyclePeriod"] = 6m,
        ["Deviation"] = 0.05m,
        ["EmaPeriod"] = 9m,
        ["MacdFastPeriod"] = 5m,
        ["MacdSlowPeriod"] = 13m,
        ["MacdSignalPeriod"] = 4m,
        ["StochPeriod"] = 9m,
        ["TuningC"] = 3.5m,
        ["TuningK"] = 1.5m,
        ["AggregationHorizon"] = 3m,
        ["FastLimit"] = 0.4m,
        ["SlowLimit"] = 0.08m,
        ["DefaultPeriod"] = 16m,
        ["MinPeriod"] = 8m,
        ["MaxPeriod"] = 40m,
        ["SmoothBeta"] = 0.2m,
        ["DeltaLimit"] = 4.0m,
        ["RocPeriod"] = 5m,
        ["Period1"] = 4m,
        ["Period2"] = 8m,
        ["Period3"] = 16m,
        ["AdxrPeriod"] = 7m,
        ["HighPeriod"] = 7m,
        ["ConfirmationPeriod"] = 2m,
        ["Multiplier"] = 2.0m,
        ["AtrPeriod"] = 7m,
        ["Smooth1"] = 4m,
        ["Smooth2"] = 2m,
        ["TenkanSample"] = 5m,
        ["KijunSample"] = 13m,
        ["SenkouBSample"] = 26m,
        ["AccelerationStart"] = 0.03m,
        ["AccelerationStep"] = 0.03m,
        ["AccelerationMax"] = 0.3m,
        ["ScaleMultiplier"] = 5.0m,
        ["ConsecutiveExtremaPeriods"] = 3m,
        ["LookbackPeriod"] = 7m,
        ["Tolerance"] = 0.5m,
        ["Annualize"] = 1m,
        ["PeriodsPerYear"] = 52m,
        ["Offset"] = 0.5m,
        ["Sigma"] = 4.0m,
        ["Degree"] = 2m,
        ["DecayAlpha"] = 0.8m,
        ["Phase"] = 50m,
        ["MaType"] = 2m,
        ["UseLogReturn"] = 0m,
        ["IsPopulation"] = 0m,
        ["ConfidenceLevel"] = 0.90m,
        ["TargetReturn"] = 0.001m,
        ["AsPercent"] = 0m,
        ["AnnualRiskFreeRate"] = 0.03m,
        ["DetrendMode"] = 0m,
        ["UpperQuantile"] = 0.80m,
        ["LowerQuantile"] = 0.20m,
        ["AnchorIndex"] = 10m,
        ["PivotType"] = 3m,
        ["SizingMode"] = 0m,
        ["ManualSize"] = 2.0m,
        ["ReversalBoxes"] = 2m,
        ["ReversalBricks"] = 3m,
        ["NumberOfLines"] = 2m,
        ["MinimumMove"] = 0.5m,
        ["WindowSize"] = 20m,
        ["NumHarmonics"] = 3m,
        ["TargetPeriod"] = 10m,
        ["BandWidthBins"] = 1m,
        ["LeadSineShiftDegrees"] = 90m,
        ["EmbeddingDimension"] = 8m,
        ["NumComponents"] = 3m,
        ["AutoRank"] = 1m,
        ["RankMethod"] = 0m,
        ["DeltaPair"] = 0.35m,
        ["SigmaMode"] = 1m,
        ["ThresholdHigh"] = 15m,
        ["ThresholdLow"] = 5m,
        ["MinLag"] = 4m,
        ["MaxLag"] = 15m,
        ["CalculationMode"] = 1m,
        ["StabilityWindow"] = 12m,
        ["StabilityThreshold"] = 20.0m,
        ["DetrendMethod"] = 1m,
        ["LagOrder"] = 2m,
        ["UseLogPrice"] = 0m,
        ["BinCount"] = 8m,
        ["SampleEntropyDimension"] = 1m,
        ["ToleranceMultiplier"] = 0.25m,
        ["NeweyWestLag"] = 4m,
        ["VarianceRatioLag"] = 4m,
        ["UseReturns"] = 1m,
        ["BaselinePeriod"] = 15m,
        ["NullMean"] = 0.01m,
        ["WarpingRadius"] = 2m,
        ["P"] = 2m,
        ["D"] = 0m,
        ["AutoOrderSelection"] = 0m,
        ["OrderRefitInterval"] = 10m,
        ["HazardLambda"] = 50m,
        ["MaxRunLength"] = 40m,
        ["WarmupPeriod"] = 25m,
        ["CusumDrift"] = 0.4m,
        ["CusumThreshold"] = 3.0m,
        ["RefitInterval"] = 10m,
        ["MaxIterations"] = 200m,
        ["MaxSigmaRatio"] = 25m,
        ["EnableGjrLeverage"] = 1m,
        ["EstimationWindow"] = 20m,
        ["BaseEstimator"] = 1m,
        ["States"] = 3m,
        ["ModelType"] = 1m,
        ["ForecastHorizon"] = 2m,
        ["BandMultiplier"] = 1.5m,
        ["UseSiegelMedian"] = 1m,
        ["Roc1"] = 5m,
        ["Roc2"] = 7m,
        ["Roc3"] = 9m,
        ["Roc4"] = 11m,
        ["MaPeriod"] = 15m,
        ["SlopePeriod"] = 3m,
        ["DeviationThreshold"] = 5.0m,
        ["RowCount"] = 20m,
        ["ZigZagThresholdPercent"] = 2.0m,
        ["MinSwingAtrMultiplier"] = 0.5m,
        ["MinStepUpPercent"] = 0.2m,
        ["MinPoleMovePercent"] = 4.0m,
        ["MinLegSwingPercent"] = 1.5m,
        ["MinLegAtrMultiplier"] = 0.25m,
        ["DisplacementAtrMultiplier"] = 1.20m,
        ["MaxSweepLookbackBars"] = 3m,
        ["ObSignalMode"] = 1m,
        ["BreakerSignalMode"] = 1m,
        ["FvgMinAtrMultiplier"] = 0.50m,
        ["FvgSignalMode"] = 1m,
        ["IfvgSignalMode"] = 1m,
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
            decimal level = (i % 2 == 0) ? 300m : 100m;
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
        bool hasSeries = row.HasSeriesInput;
        bool hasHighLowClose = row.HasHighLowCloseInputs;
        bool hasClose = row.Inputs.Contains(DslIndicatorInputRole.Close);
        bool hasOpen = row.HasOpenInput;
        bool hasVolume = row.HasVolumeInput;
        var inputs = new DslIndicatorInputs(
            hasSeries ? bars.Close : ReadOnlySpan<decimal>.Empty,
            hasHighLowClose ? bars.High : ReadOnlySpan<decimal>.Empty,
            hasHighLowClose ? bars.Low : ReadOnlySpan<decimal>.Empty,
            hasClose ? bars.Close : ReadOnlySpan<decimal>.Empty,
            hasVolume ? bars.Volume : ReadOnlySpan<decimal>.Empty,
            hasOpen ? bars.Open : ReadOnlySpan<decimal>.Empty);
        var output = new decimal[bars.Count];
        MathErrorCode error = DslIndicatorBridge.Run(row, in inputs, parameterValues, outputIndex, fill, output);
        Assert.Equal(MathErrorCode.None, error);
        return output;
    }

    internal static decimal[] OverridesOf(DslIndicatorBinding row)
    {
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
        var values = new decimal[row.Parameters.Count];
        for (int i = 0; i < row.Parameters.Count; i++)
        {
            string propertyName = row.Parameters[i].PropertyName;
            Assert.True(OverrideValues.TryGetValue(propertyName, out decimal value), $"No override value for {propertyName}.");
            if (compiled.Minimums[i] is decimal min && value < min)
            {
                value = min;
            }
            if (compiled.Maximums[i] is decimal max && value > max)
            {
                value = max;
            }
            values[i] = value;
        }

        if (row.Id == "entropy")
        {
            // PermutationEntropy (d=4, 4!=24) requires Period >= 27; keep Period < BoundaryBarCount (60) and distinct from default (30, 3).
            values[0] = 28m;
            values[2] = 4m;
        }
        else if (row.Id == "arima")
        {
            // OverrideValues["Q"] is 0.05m for KalmanFilter; use valid integer ARIMA(2,0,1) with Period=16 (>= P+D+Q+2 even at P=5, D=2, or Q=5).
            return new decimal[] { 2m, 0m, 1m, 16m, 0m, 10m };
        }
        else if (row.Id == "egarch")
        {
            // Keep Q=2 distinct from default Q=1 (OverrideValues["Q"] is 0.05m for KalmanFilter).
            values[3] = 2m;
        }

        return values;
    }

    /// <summary>A fresh default parameter object (the Screener's default settings) with the given leading parameter values applied.</summary>
    internal static CoreIndicatorParameterBase? DirectParameters(DslIndicatorBinding row, decimal[] values)
    {
        CoreIndicatorSettings? settings = new ScreenerCatalogProvider().GetDefaultSettings(row.Type, IndicatorFactory.Default);
        CoreIndicatorParameterBase? parameters = settings?.ParameterObject;
        for (int i = 0; i < values.Length; i++)
        {
            System.Reflection.PropertyInfo property = parameters!.GetType().GetProperty(row.Parameters[i].PropertyName)!;
            object boxed = row.Parameters[i].Kind switch
            {
                DslIndicatorParameterKind.Int => (int)values[i],
                DslIndicatorParameterKind.Decimal => values[i],
                DslIndicatorParameterKind.Bool => values[i] != 0m,
                DslIndicatorParameterKind.Double => (double)values[i],
                DslIndicatorParameterKind.Enum => Enum.ToObject(property.PropertyType, (int)values[i]),
                _ => throw new ArgumentOutOfRangeException(nameof(row), row.Parameters[i].Kind, "Unknown parameter kind."),
            };
            property.SetValue(parameters, boxed);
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

    private static readonly HashSet<string> FixedMedianSeriesRows = new(StringComparer.Ordinal)
    {
        "mesa",
        "fft_cycle",
        "fft_trend_filter",
        "fourier_transform",
        "adaptive_rsi",
    };

    /// <summary>Direct engine call on the Screener default parameters (plus the given overrides); the requested series with nulls kept.</summary>
    internal static IReadOnlyList<decimal?> DirectSeries(DslIndicatorBinding row, int outputIndex, decimal[] parameterValues, CoreCandleData[] candles)
    {
        CoreCandleData[] effectiveCandles = FixedMedianSeriesRows.Contains(row.Id)
            ? candles.Select(static c => new CoreCandleData(c.Timestamp, c.Close, c.Close, c.Close, c.Close, c.Volume)).ToArray()
            : candles;

        CoreIndicatorParameterBase? parameters = DirectParameters(row, parameterValues);
        ICoreIndicator indicator = IndicatorFactory.Default.Create(row.Type, parameters)!;
        PriceType resolvedPriceSource = DslIndicatorBridge.BridgePriceSource;
        if (indicator is CoreIndicatorBase engine)
        {
            if (row.PriceSourceMode == DslIndicatorPriceSourceMode.ForceClose)
            {
                engine.PriceSource = DslIndicatorBridge.BridgePriceSource;
            }
            else
            {
                resolvedPriceSource = engine.PriceSource;
            }
        }

        IIndicatorResult result = indicator.Calculate(effectiveCandles);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        Assert.True(
            IndicatorOutputSeriesResolver.TryResolveSeries(result, row.Type, row.Outputs[outputIndex].SeriesName, resolvedPriceSource, out IReadOnlyList<decimal?> series),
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
