#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// Catalogue-driven proofs of the bridge: a row is admissible only if it equals a direct engine call, is causal, does not depend on the
/// synthetic time axis or on the arrays it does not declare, and its <c>fill</c> never enters the calculation.
/// </summary>
public sealed class CalculatorIndicatorBridgeTests
{
    private const int PoisonStartIndex = 150;

    public static IEnumerable<object[]> RowOutputs() => CalculatorIndicatorTestSupport.RowOutputs();

    public static IEnumerable<object[]> RowIds() => CalculatorIndicatorTestSupport.RowIds();

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void BridgeEqualsADirectEngineCallOnRealCandlesWithDefaultsAndWithOverrides(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        CoreCandleData[] real = CalculatorIndicatorTestSupport.RealCandles(bars, CalculatorIndicatorTestSupport.StandardTimestamp);

        // Defaults: no parameter supplied.
        IReadOnlyList<decimal?> expectedDefault = CalculatorIndicatorTestSupport.DirectSeries(row, outputIndex, Array.Empty<decimal>(), real);
        decimal[] actualDefault = CalculatorIndicatorTestSupport.RunBridge(row, bars, Array.Empty<decimal>(), outputIndex, DistinctiveFill);
        CalculatorIndicatorTestSupport.AssertEqualWithFill(expectedDefault, actualDefault, DistinctiveFill, bars.Count, $"{row.FunctionName}[{outputIndex}] defaults");

        // Overrides: every declared parameter supplied. Real Open/High/Low/Volume are used by the direct call, so equality also proves the
        // row reads only the arrays it declares (flat candles for a Series row, open = close for a high/low/close row).
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);
        IReadOnlyList<decimal?> expected = CalculatorIndicatorTestSupport.DirectSeries(row, outputIndex, overrides, real);
        decimal[] actual = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, DistinctiveFill);
        CalculatorIndicatorTestSupport.AssertEqualWithFill(expected, actual, DistinctiveFill, bars.Count, $"{row.FunctionName}[{outputIndex}] overrides");
        Assert.Contains(expected, value => value is not null);
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void FillOnlyReplacesNullBarsAndNeverEntersTheCalculation(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);
        IReadOnlyList<decimal?> engine = CalculatorIndicatorTestSupport.DirectSeries(
            row,
            outputIndex,
            overrides,
            CalculatorIndicatorTestSupport.RealCandles(bars, CalculatorIndicatorTestSupport.StandardTimestamp));

        decimal[] withZero = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 0m);
        decimal[] withOne = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 1m);
        for (int i = 0; i < bars.Count; i++)
        {
            if (engine[i] is null)
            {
                Assert.Equal(0m, withZero[i]);
                Assert.Equal(1m, withOne[i]);
            }
            else
            {
                Assert.Equal(withZero[i], withOne[i]);
                Assert.Equal(engine[i]!.Value, withZero[i]);
            }
        }

        // The official validity-mask idiom: (fill 0) - (fill 1) is -1 at null bars and exactly 0 elsewhere.
        for (int i = 0; i < bars.Count; i++)
        {
            Assert.Equal(engine[i] is null ? -1m : 0m, withZero[i] - withOne[i]);
        }
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void OutputAtOrBeforeBarTNeverDependsOnLaterBars(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);

        decimal[] full = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, DistinctiveFill);
        decimal[] poisoned = CalculatorIndicatorTestSupport.RunBridge(row, CalculatorIndicatorTestSupport.Poison(bars, PoisonStartIndex), overrides, outputIndex, DistinctiveFill);
        decimal[] prefixOnly = CalculatorIndicatorTestSupport.RunBridge(row, CalculatorIndicatorTestSupport.Prefix(bars, PoisonStartIndex), overrides, outputIndex, DistinctiveFill);

        Assert.Contains(full.Take(PoisonStartIndex), value => value != DistinctiveFill);
        for (int i = 0; i < PoisonStartIndex; i++)
        {
            Assert.True(full[i] == poisoned[i], $"{row.FunctionName}[{outputIndex}] bar {i} changed after the later bars were replaced.");
            Assert.True(full[i] == prefixOnly[i], $"{row.FunctionName}[{outputIndex}] bar {i} differs between the full run and the prefix-only run.");
        }
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void OutputDoesNotDependOnTheSyntheticTimeAxis(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);

        decimal[] bridge = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, DistinctiveFill);
        IReadOnlyList<decimal?> otherAxis = CalculatorIndicatorTestSupport.DirectSeries(
            row,
            outputIndex,
            overrides,
            CalculatorIndicatorTestSupport.RealCandles(bars, CalculatorIndicatorTestSupport.IrregularTimestamp));
        CalculatorIndicatorTestSupport.AssertEqualWithFill(otherAxis, bridge, DistinctiveFill, bars.Count, $"{row.FunctionName}[{outputIndex}] irregular axis");
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void RunningTwiceGivesBitIdenticalOutput(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);
        Assert.Equal(
            CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 0m),
            CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 0m));
    }

    [Theory]
    [MemberData(nameof(RowIds))]
    public void ParameterValidationAcceptsTheBoundsAndRejectsEverythingOutside(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
        Assert.True(DslIndicatorBridge.TryValidateParameterValues(row, ReadOnlySpan<decimal>.Empty));
        for (int i = 0; i < row.Parameters.Count; i++)
        {
            decimal[] valid = CalculatorIndicatorTestSupport.OverridesOf(row);
            Assert.True(DslIndicatorBridge.TryValidateParameterValues(row, valid));

            if (compiled.Minimums[i] is { } minimum)
            {
                decimal[] below = (decimal[])valid.Clone();
                below[i] = minimum - (row.Parameters[i].Kind == DslIndicatorParameterKind.Int ? 1m : 0.0001m);
                Assert.False(DslIndicatorBridge.TryValidateParameterValues(row, below), $"{row.FunctionName}.{row.Parameters[i].PropertyName} below minimum accepted.");
            }

            if (compiled.Maximums[i] is { } maximum)
            {
                decimal[] above = (decimal[])valid.Clone();
                above[i] = maximum + (row.Parameters[i].Kind == DslIndicatorParameterKind.Int ? 1m : 0.0001m);
                Assert.False(DslIndicatorBridge.TryValidateParameterValues(row, above), $"{row.FunctionName}.{row.Parameters[i].PropertyName} above maximum accepted.");
            }

            if (row.Parameters[i].Kind == DslIndicatorParameterKind.Int)
            {
                decimal[] fractional = (decimal[])valid.Clone();
                fractional[i] = valid[i] + 0.5m;
                Assert.False(DslIndicatorBridge.TryValidateParameterValues(row, fractional));
            }
        }

        Assert.False(DslIndicatorBridge.TryValidateParameterValues(row, new decimal[row.Parameters.Count + 1]));
    }

    [Fact]
    public void VolumesMustBeNonNegativeIntegersInsideLongRange()
    {
        Assert.True(DslIndicatorBridge.AreValidVolumes(new[] { 0m, 1m, 123456789m, (decimal)long.MaxValue }));
        Assert.False(DslIndicatorBridge.AreValidVolumes(new[] { 1m, -1m }));
        Assert.False(DslIndicatorBridge.AreValidVolumes(new[] { 1.5m }));
        Assert.False(DslIndicatorBridge.AreValidVolumes(new[] { (decimal)long.MaxValue + 1m }));
        Assert.True(DslIndicatorBridge.AreValidVolumes(ReadOnlySpan<decimal>.Empty));
    }

    [Fact]
    public void ParallelCallsWithDifferentParametersDoNotContaminateEachOther()
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row("sma");
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] shortExpected = CalculatorIndicatorTestSupport.RunBridge(row, bars, new[] { 5m }, 0, 0m);
        decimal[] longExpected = CalculatorIndicatorTestSupport.RunBridge(row, bars, new[] { 50m }, 0, 0m);
        Assert.NotEqual(shortExpected, longExpected);

        const int Iterations = 400;
        using var barrier = new Barrier(2);
        Task<bool> Worker(decimal period, decimal[] expected) => Task.Run(() =>
        {
            barrier.SignalAndWait();
            for (int i = 0; i < Iterations; i++)
            {
                decimal[] actual = CalculatorIndicatorTestSupport.RunBridge(row, bars, new[] { period }, 0, 0m);
                if (!actual.AsSpan().SequenceEqual(expected))
                {
                    return false;
                }
            }

            return true;
        });

        Task<bool>[] workers = { Worker(5m, shortExpected), Worker(50m, longExpected) };
        Task.WaitAll(workers);
        Assert.All(workers, worker => Assert.True(worker.Result));
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void ErrorMessagesAndResultsDoNotDependOnTheCulture(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(60);
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);
        decimal[] baseline = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 0m);

        CultureInfoScope.Run("ja-JP", () => Assert.Equal(baseline, CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 0m)));
        CultureInfoScope.Run("de-DE", () => Assert.Equal(baseline, CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, outputIndex, 0m)));
    }

    private static class CultureInfoScope
    {
        internal static void Run(string cultureName, Action action)
        {
            System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
            try
            {
                System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo(cultureName);
                action();
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = previous;
            }
        }
    }
}

/// <summary>
/// Changes the process-wide <see cref="PriceDataHelper.DefaultPriceType"/> and therefore runs alone (serial collection), never beside another test.
/// </summary>
[CollectionDefinition("DslIndicatorBridgeGlobalPriceSource", DisableParallelization = true)]
public sealed class DslIndicatorBridgeGlobalPriceSourceCollection
{
}

[Collection("DslIndicatorBridgeGlobalPriceSource")]
public sealed class CalculatorIndicatorBridgePriceSourceTests
{
    [Theory]
    [MemberData(nameof(RowIds))]
    public void TheBridgeSetsThePriceSourceExplicitlyAndIgnoresTheGlobalDefault(string id)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate();
        decimal[] overrides = CalculatorIndicatorTestSupport.OverridesOf(row);
        decimal[] baseline = CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, 0, 0m);

        PriceType previous = PriceDataHelper.DefaultPriceType;
        try
        {
            PriceDataHelper.DefaultPriceType = PriceType.Open;
            Assert.Equal(baseline, CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, 0, 0m));
            PriceDataHelper.DefaultPriceType = PriceType.Typical;
            Assert.Equal(baseline, CalculatorIndicatorTestSupport.RunBridge(row, bars, overrides, 0, 0m));
        }
        finally
        {
            PriceDataHelper.DefaultPriceType = previous;
        }
    }

    public static IEnumerable<object[]> RowIds() => CalculatorIndicatorTestSupport.RowIds();
}
