#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// Boundary behaviour of the <c>ind_*</c> rows with real engines: declared parameter bounds, constant series, decimal-range
/// inputs and the largest volumes. The bridge converts every engine failure into <see cref="MathErrorCode.DomainError"/>.
/// </summary>
public sealed class CalculatorIndicatorBoundaryTests
{
    private const int BoundaryBarCount = 60;
    private const int ConstantBarCount = 200;
    private const decimal ConstantPrice = 50m;
    private const decimal ConstantVolume = 1000m;

    /// <summary>A value that cannot be added to itself inside <see cref="decimal"/> (2 x this exceeds <see cref="decimal.MaxValue"/>).</summary>
    private const decimal AboveHalfOfDecimalMaximum = 5e28m;

    /// <summary>
    /// Bound cases that contradict <c>ShortPeriod &lt; LongPeriod</c>, which every meaningful MACD call needs; they are not boundary
    /// cases of one parameter but an invalid pair.
    /// </summary>
    private static readonly HashSet<(string Row, string Property, bool Maximum)> ContradictoryBounds = new()
    {
        ("macd", "ShortPeriod", true),
        ("macd", "LongPeriod", false),
        ("schaff_trend_cycle", "ShortPeriod", true),
        ("schaff_trend_cycle", "LongPeriod", false),
        ("mesa", "FastLimit", false),
        ("mesa", "SlowLimit", true),
        ("polar_cycle_angular_frequency", "DefaultPeriod", false),
        ("polar_cycle_angular_frequency", "DefaultPeriod", true),
        ("polar_cycle_angular_frequency", "MinPeriod", true),
        ("polar_cycle_angular_frequency", "MaxPeriod", false),
        ("polar_phase", "DefaultPeriod", false),
        ("polar_phase", "DefaultPeriod", true),
        ("polar_phase", "MinPeriod", true),
        ("polar_phase", "MaxPeriod", false),
        ("polar_amplitude_ratio", "DefaultPeriod", false),
        ("polar_amplitude_ratio", "DefaultPeriod", true),
        ("polar_amplitude_ratio", "MinPeriod", true),
        ("polar_amplitude_ratio", "MaxPeriod", false),
        ("parabolic_sar", "AccelerationStart", true),
        ("parabolic_sar", "AccelerationMax", false),
        ("hilbert_sine", "DefaultPeriod", false),
        ("hilbert_sine", "DefaultPeriod", true),
        ("hilbert_sine", "MinPeriod", true),
        ("hilbert_sine", "MaxPeriod", false),
        ("hilbert_transform", "DefaultPeriod", false),
        ("hilbert_transform", "DefaultPeriod", true),
        ("hilbert_transform", "MinPeriod", true),
        ("hilbert_transform", "MaxPeriod", false),
        ("hilbert_trendline", "DefaultPeriod", false),
        ("hilbert_trendline", "DefaultPeriod", true),
        ("hilbert_trendline", "MinPeriod", true),
        ("hilbert_trendline", "MaxPeriod", false),
        ("ssa", "WindowSize", false),
        ("ssa", "EmbeddingDimension", true),
        ("ssa", "NumComponents", true),
        ("ssa_cycle", "WindowSize", false),
        ("ssa_cycle", "EmbeddingDimension", true),
        ("ssa_entropy", "WindowSize", false),
        ("ssa_entropy", "EmbeddingDimension", true),
        ("ssa_residual_band", "WindowSize", false),
        ("ssa_residual_band", "EmbeddingDimension", true),
        ("ssa_residual_band", "NumComponents", true),
        ("ssa_snr", "WindowSize", false),
        ("ssa_snr", "EmbeddingDimension", true),
        ("ssa_snr", "NumComponents", true),
        ("ssa_snr", "ThresholdHigh", false),
        ("ssa_snr", "ThresholdLow", true),
        ("adaptive_rsi", "MinPeriod", true),
        ("autocorrelation", "MinLag", true),
        ("hilbert_trend_mode", "DefaultPeriod", false),
        ("hilbert_trend_mode", "DefaultPeriod", true),
        ("hilbert_trend_mode", "MinPeriod", true),
        ("hilbert_trend_mode", "MaxPeriod", false),
        ("ssa_anomaly", "WindowSize", false),
        ("ssa_anomaly", "EmbeddingDimension", true),
        ("ssa_anomaly", "NumComponents", true),
        ("ssa_squeeze", "WindowSize", false),
        ("ssa_squeeze", "EmbeddingDimension", true),
        ("ssa_squeeze", "NumComponents", true),
    };

    public static IEnumerable<object[]> RowOutputs() => CalculatorIndicatorTestSupport.RowOutputs();

    public static IEnumerable<object[]> RowIds() => CalculatorIndicatorTestSupport.RowIds();

    public static IEnumerable<object[]> ParameterBounds()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
            for (int i = 0; i < row.Parameters.Count; i++)
            {
                if (compiled.Minimums[i] is not null)
                {
                    yield return new object[] { row.Id, i, false };
                }

                if (compiled.Maximums[i] is not null)
                {
                    yield return new object[] { row.Id, i, true };
                }
            }
        }
    }

    private static IndicatorTestBars Constant(int count)
    {
        decimal[] Filled(decimal value) => Enumerable.Repeat(value, count).ToArray();
        return new IndicatorTestBars(Filled(ConstantPrice), Filled(ConstantPrice), Filled(ConstantPrice), Filled(ConstantPrice), Filled(ConstantVolume));
    }

    /// <summary>Calls the bridge directly so that the error code can be asserted (the shared helper requires success).</summary>
    private static MathErrorCode RunRaw(DslIndicatorBinding row, IndicatorTestBars bars, decimal[] parameterValues, int outputIndex, decimal fill, out decimal[] output)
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
        output = new decimal[bars.Count];
        return DslIndicatorBridge.Run(row, in inputs, parameterValues, outputIndex, fill, output);
    }

    [Theory]
    [MemberData(nameof(ParameterBounds))]
    public void EveryParameterRunsAtItsDeclaredMinimumAndMaximum(string id, int parameterIndex, bool maximum)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        DslIndicatorBridge.CompiledBinding compiled = DslIndicatorBridge.GetCompiled(row);
        string property = row.Parameters[parameterIndex].PropertyName;
        if (ContradictoryBounds.Contains((id, property, maximum)))
        {
            return;
        }

        decimal bound = (maximum ? compiled.Maximums[parameterIndex] : compiled.Minimums[parameterIndex])!.Value;
        decimal[] values = CalculatorIndicatorTestSupport.OverridesOf(row)[..(parameterIndex + 1)];
        values[parameterIndex] = bound;
        Assert.True(DslIndicatorBridge.TryValidateParameterValues(row, values), $"{row.FunctionName}.{property}={bound} is declared but rejected.");

        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(BoundaryBarCount);
        for (int output = 0; output < row.Outputs.Count; output++)
        {
            MathErrorCode error = RunRaw(row, bars, values, output, DistinctiveFill, out decimal[] result);
            Assert.True(error == MathErrorCode.None, $"{row.FunctionName}.{property}={bound} output {output}: {error}.");
            Assert.Equal(BoundaryBarCount, result.Length);
        }
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void ConstantInputGivesNoErrorAndOnlyFillOrFiniteValues(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);

        MathErrorCode error = RunRaw(row, Constant(ConstantBarCount), Array.Empty<decimal>(), outputIndex, DistinctiveFill, out decimal[] result);

        Assert.Equal(MathErrorCode.None, error);
        Assert.Equal(ConstantBarCount, result.Length);
    }

    /// <summary>Last-bar value of every output on a constant input whose defined value follows from the formula (null = no fixed claim).</summary>
    public static IEnumerable<object[]> ConstantInputExpectations()
    {
        yield return new object[] { "sma", 0, ConstantPrice };
        yield return new object[] { "ema", 0, ConstantPrice };
        yield return new object[] { "rsi", 0, 50m };
        yield return new object[] { "macd", 0, 0m };
        yield return new object[] { "macd", 1, 0m };
        yield return new object[] { "macd", 2, 0m };
        yield return new object[] { "bb", 0, ConstantPrice };
        yield return new object[] { "bb", 1, ConstantPrice };
        yield return new object[] { "bb", 2, ConstantPrice };
        yield return new object[] { "atr", 0, 0m };
        yield return new object[] { "stoch", 0, 50m };
        yield return new object[] { "stoch", 1, 50m };
        yield return new object[] { "wma", 0, ConstantPrice };
        yield return new object[] { "dema", 0, ConstantPrice };
        yield return new object[] { "tema", 0, ConstantPrice };
        yield return new object[] { "roc", 0, 0m };
        yield return new object[] { "mom", 0, 0m };
        yield return new object[] { "cci", 0, 0m };
        yield return new object[] { "willr", 0, -50m };
        yield return new object[] { "natr", 0, 0m };
    }

    [Theory]
    [MemberData(nameof(ConstantInputExpectations))]
    public void AConstantSeriesReachesTheValueTheFormulaDefines(string id, int outputIndex, decimal expected)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);

        MathErrorCode error = RunRaw(row, Constant(ConstantBarCount), Array.Empty<decimal>(), outputIndex, DistinctiveFill, out decimal[] result);

        Assert.Equal(MathErrorCode.None, error);
        Assert.Equal(expected, result[^1]);
    }

    [Theory]
    [MemberData(nameof(RowOutputs))]
    public void DecimalRangeInputsEndInAValueOrADomainErrorNeverAnException(string id, int outputIndex)
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(id);
        decimal[] Alternating(decimal high, decimal low) => Enumerable.Range(0, BoundaryBarCount).Select(i => i % 2 == 0 ? high : low).ToArray();
        decimal[] close = Alternating(AboveHalfOfDecimalMaximum, 0.01m);
        decimal[] volume = Enumerable.Repeat(ConstantVolume, BoundaryBarCount).ToArray();
        var bars = new IndicatorTestBars(close, close, close, close, volume);

        MathErrorCode error = RunRaw(row, bars, Array.Empty<decimal>(), outputIndex, DistinctiveFill, out decimal[] result);

        Assert.True(error is MathErrorCode.None or MathErrorCode.DomainError, $"{row.FunctionName} output {outputIndex}: {error}.");
        Assert.Equal(BoundaryBarCount, result.Length);
    }

    [Fact]
    public void ASumThatLeavesTheDecimalRangeIsADomainErrorThroughTheDsl()
    {
        decimal[] huge = Enumerable.Repeat(AboveHalfOfDecimalMaximum, BoundaryBarCount).ToArray();
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["c"] = huge };
        var items = new[] { new ExpressionCalculator.CalculatorBatchItem("r", "ind_sma(c, 0, 14)") };

        ExpressionCalculator.CalculatorBatchResult result = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default)[0];

        Assert.False(result.IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, result.Error!.Code);
        Assert.Equal("ind_sma", result.Error.Token);
    }

    [Fact]
    public void ObvAccumulatesTheLargestVolumeExactlyInDecimal()
    {
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row("obv");
        decimal[] close = { 10m, 11m, 12m, 11m, 11m };
        decimal volume = long.MaxValue;
        var bars = new IndicatorTestBars(close, close, close, close, Enumerable.Repeat(volume, close.Length).ToArray());

        MathErrorCode error = RunRaw(row, bars, Array.Empty<decimal>(), 0, DistinctiveFill, out decimal[] result);

        Assert.Equal(MathErrorCode.None, error);
        Assert.Equal(new[] { 0m, volume, 2m * volume, volume, volume }, result);
    }

    [Fact]
    public void Wave2APureSeriesBoundaryRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["rocSeries"] = new[] { 0m, 10m, 20m, 0m, 5m },
            ["one"] = new[] { 42.5m },
            ["short3"] = new[] { 10m, 20m, 30m },
            ["short4"] = new[] { 10m, 20m, 30m, 40m },
        };
        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("rocZeroBase", "ind_roc(rocSeries, -99, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("rocMaxOk", "ind_roc(short4, -1, 1000)"),
            new ExpressionCalculator.CalculatorBatchItem("rocMinBad", "ind_roc(short4, -1, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("rocMaxBad", "ind_roc(short4, -1, 1001)"),
            new ExpressionCalculator.CalculatorBatchItem("wmaOne", "ind_wma(one, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("demaOne", "ind_dema(one, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("temaOne", "ind_tema(one, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("temaBelowMin", "ind_tema(short3, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("temaAtMin", "ind_tema(short4, -1, 2)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        Assert.True(results[0].IsOk);
        Assert.Equal(new[] { -99m, 0m, 100m, -100m, 0m }, results[0].ArrayValues!.ToArray());

        Assert.True(results[1].IsOk);
        Assert.Equal(new[] { -1m, -1m, -1m, -1m }, results[1].ArrayValues!.ToArray());

        Assert.False(results[2].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[2].Error!.Code);
        Assert.Equal("ind_roc", results[2].Error.Token);

        Assert.False(results[3].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[3].Error!.Code);
        Assert.Equal("ind_roc", results[3].Error.Token);

        Assert.True(results[4].IsOk);
        Assert.Equal(new[] { 42.5m }, results[4].ArrayValues!.ToArray());
        Assert.True(results[5].IsOk);
        Assert.Equal(new[] { 42.5m }, results[5].ArrayValues!.ToArray());
        Assert.True(results[6].IsOk);
        Assert.Equal(new[] { 42.5m }, results[6].ArrayValues!.ToArray());

        // TEMA with P = 2 requires N >= 3 * 2 - 2 = 4 bars before index 3 becomes valid.
        Assert.True(results[7].IsOk);
        Assert.Equal(new[] { -1m, -1m, -1m }, results[7].ArrayValues!.ToArray());
        Assert.True(results[8].IsOk);
        Assert.Equal(-1m, results[8].ArrayValues![0]);
        Assert.Equal(-1m, results[8].ArrayValues![1]);
        Assert.Equal(-1m, results[8].ArrayValues![2]);
        Assert.NotEqual(-1m, results[8].ArrayValues![3]);
    }

    [Fact]
    public void Wave2BFlatOhlcAndNatrZeroCloseBoundariesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["fh"] = new[] { 50m, 50m, 50m, 50m, 50m },
            ["fl"] = new[] { 50m, 50m, 50m, 50m, 50m },
            ["fc"] = new[] { 50m, 50m, 50m, 50m, 50m },
            ["nh"] = new[] { 102m, 104m, 5m, 106m, 108m },
            ["nl"] = new[] { 98m, 99m, 0m, 101m, 102m },
            ["nc"] = new[] { 100m, 102m, 0m, 104m, 105m },
        };
        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("cciFlat", "ind_cci(fh, fl, fc, -99, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("willrFlat", "ind_willr(fh, fl, fc, -99, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("natrZeroClose", "ind_natr(nh, nl, nc, -77, 2)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        Assert.True(results[0].IsOk);
        Assert.Equal(new[] { -99m, -99m, 0m, 0m, 0m }, results[0].ArrayValues!.ToArray());

        Assert.True(results[1].IsOk);
        Assert.Equal(new[] { -99m, -99m, -50m, -50m, -50m }, results[1].ArrayValues!.ToArray());

        // NATR with P = 2 starts ATR at bar index i = P (2), and substitutes fill where Close == 0.
        Assert.True(results[2].IsOk);
        decimal[] natr = results[2].ArrayValues!.ToArray();
        Assert.Equal(-77m, natr[0]);
        Assert.Equal(-77m, natr[1]);
        Assert.Equal(-77m, natr[2]);
        Assert.True(natr[3] > 0m);
        Assert.True(natr[4] > 0m);
    }

    [Fact]
    public void Wave3SingleSeriesBoundaryAndCausalRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 42.5m },
            ["series"] = new[] { 10m, 12m, 14m, 16m, 18m, 20m },
            ["zeroInSeries"] = new[] { 10m, 0m, 14m, 16m, 18m },
            ["negInSeries"] = new[] { 10m, -5m, 14m, 16m, 18m },
            ["longSeries"] = Enumerable.Range(1, 70).Select(i => (decimal)(100 + i)).ToArray(),
        };
        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("dmaNegBad", "ind_dma(series, -1, 3, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("dmaZeroDisp", "ind_dma(series, -1, 3, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("sma3", "ind_sma(series, -1, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("geoZero", "ind_geometric_ma(zeroInSeries, -99, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("harmNeg", "ind_harmonic_ma(negInSeries, -99, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("mcginleyZero", "ind_mcginley_dynamic(zeroInSeries, -99, 2, 0.6)"),
            new ExpressionCalculator.CalculatorBatchItem("lrPeriod1", "ind_linear_regression(series, -77, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("slopePeriod1", "ind_regression_slope(series, -77, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("gmaOut0", "ind_gma(longSeries, -1, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("ema3", "ind_ema(longSeries, -1, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("gmaOut11", "ind_gma(longSeries, -1, 11)"),
            new ExpressionCalculator.CalculatorBatchItem("ema60", "ind_ema(longSeries, -1, 60)"),
            new ExpressionCalculator.CalculatorBatchItem("t3V0Short", "ind_t3(series, -1, 2, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("t3V0Long", "ind_t3(longSeries, -1, 2, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("t3VBad", "ind_t3(longSeries, -1, 2, 1.1)"),
            new ExpressionCalculator.CalculatorBatchItem("trimAlpha0", "ind_trimmed_ma(series, -1, 3, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("mtfLag0Bad", "ind_mtf_lagged_ema(series, -1, 2, 2, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("highOne", "ind_highest(one, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("lowOneP2", "ind_lowest(one, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("priceId", "ind_price(series, -1)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // ind_dma rejects negative look-ahead displacement; 0 displacement equals ind_sma.
        Assert.False(results[0].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[0].Error!.Code);
        Assert.Equal("ind_dma", results[0].Error!.Token);
        Assert.True(results[1].IsOk);
        Assert.Equal(results[2].ArrayValues!.ToArray(), results[1].ArrayValues!.ToArray());

        // Non-positive prices return fill on GeometricMA, HarmonicMA, and McGinleyDynamic.
        Assert.True(results[3].IsOk);
        Assert.Equal(-99m, results[3].ArrayValues![1]);
        Assert.Equal(-99m, results[3].ArrayValues![2]);
        Assert.True(results[4].IsOk);
        Assert.Equal(-99m, results[4].ArrayValues![1]);
        Assert.Equal(-99m, results[4].ArrayValues![2]);
        Assert.True(results[5].IsOk);
        Assert.Equal(-99m, results[5].ArrayValues![1]);

        // LinearRegression & RegressionSlope return fill for Period == 1.
        Assert.True(results[6].IsOk);
        Assert.All(results[6].ArrayValues!, v => Assert.Equal(-77m, v));
        Assert.True(results[7].IsOk);
        Assert.All(results[7].ArrayValues!, v => Assert.Equal(-77m, v));

        // GMA out=0 matches EMA(3) and out=11 matches EMA(60).
        Assert.True(results[8].IsOk);
        Assert.Equal(results[9].ArrayValues!.ToArray(), results[8].ArrayValues!.ToArray());
        Assert.True(results[10].IsOk);
        Assert.Equal(results[11].ArrayValues!.ToArray(), results[10].ArrayValues!.ToArray());

        // T3(v=0) has 6*(P-1) warmup (all fill on 6 bars), equals triple-EMA e3 from index 6 onward (lag 1.5 on unit ramp), and rejects v > 1; TrimmedMA(alpha=0) equals SMA; MTF Lag=0 rejected.
        Assert.True(results[12].IsOk);
        Assert.All(results[12].ArrayValues!, v => Assert.Equal(-1m, v));
        Assert.True(results[13].IsOk);
        Assert.Equal(-1m, results[13].ArrayValues![5]);
        Assert.Equal(105.5m, results[13].ArrayValues![6]);
        Assert.False(results[14].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[14].Error!.Code);
        Assert.True(results[15].IsOk);
        Assert.Equal(results[2].ArrayValues!.ToArray(), results[15].ArrayValues!.ToArray());
        Assert.False(results[16].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[16].Error!.Code);

        // Highest(1) on N=1, Lowest(2) on N=1, Price identity.
        Assert.True(results[17].IsOk);
        Assert.Equal(new[] { 42.5m }, results[17].ArrayValues!.ToArray());
        Assert.True(results[18].IsOk);
        Assert.Equal(new[] { -1m }, results[18].ArrayValues!.ToArray());
        Assert.True(results[19].IsOk);
        Assert.Equal(arrays["series"].ToArray(), results[19].ArrayValues!.ToArray());
    }

    [Fact]
    public void Wave3OscillatorAndMultiOutBoundaryRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>
        {
            ["one"] = new[] { 42.5m },
            ["zero"] = Enumerable.Repeat(0m, 10).ToArray(),
            ["flat"] = Enumerable.Repeat(100m, 10).ToArray(),
            ["ramp"] = Enumerable.Range(1, 20).Select(i => 100m + (decimal)(i * i)).ToArray(),
            ["down"] = Enumerable.Range(1, 20).Select(i => 3000m - (decimal)(i * i)).ToArray(),
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("cmoOne", "ind_cmo(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("crsiOne", "ind_connors_rsi(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("coppOne", "ind_coppock_curve(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("fdiOne", "ind_fdi(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("rciFlat", "ind_rci(flat, -1, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("envOne", "ind_envelope(one, -1, 1, 0.05, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("maCrossOne", "ind_moving_average_cross(one, -1, 1, 1, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("maCrossBadOut", "ind_moving_average_cross(ramp, -1, 3, 5, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("elderUp", "ind_elder_impulse(ramp, -99, 3, 3, 6, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("elderDown", "ind_elder_impulse(down, -99, 3, 3, 6, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("bwZero", "ind_band_width(zero, -1, 3, 2.0)"),
            new ExpressionCalculator.CalculatorBatchItem("bbrFlat", "ind_bollinger_bands_ratio(flat, -1, 3, 2.0)"),
            new ExpressionCalculator.CalculatorBatchItem("varOne", "ind_variance(one, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("stochRsiOne", "ind_stoch_rsi(one, -1)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N = 1 single-bar return fills for multi-bar warmup oscillators; Envelope(1) & MA Cross(1,1) emit exact single-bar values.
        Assert.Equal(new[] { -1m }, results[0].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[1].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[2].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[3].ArrayValues!.ToArray());
        Assert.Equal(0m, results[4].ArrayValues![4]);
        Assert.Equal(new[] { 42.5m }, results[5].ArrayValues!.ToArray());
        Assert.Equal(new[] { 42.5m }, results[6].ArrayValues!.ToArray());
        Assert.False(results[7].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[7].Error!.Code);

        // Elder Impulse +1 on monotonic rising EMA+histogram, -1 on monotonic falling EMA+histogram.
        Assert.True(results[8].IsOk);
        Assert.Equal(1m, results[8].ArrayValues![^1]);
        Assert.True(results[9].IsOk);
        Assert.Equal(-1m, results[9].ArrayValues![^1]);

        // BandWidth returns fill when SMA == 0; %B returns neutral 0.5 when Upper == Lower; Variance(1) = 0; StochRSI(N=1) = [fill].
        Assert.All(results[10].ArrayValues!, v => Assert.Equal(-1m, v));
        Assert.Equal(0.5m, results[11].ArrayValues![^1]);
        Assert.Equal(new[] { 0m }, results[12].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[13].ArrayValues!.ToArray());
    }

    [Fact]
    public void Wave3DoubleAndPolarBoundaryRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 42.5m },
            ["flat"] = Enumerable.Repeat(100m, 10).ToArray(),
            ["neg"] = new[] { 10m, -5m, 12m, 14m, 16m, 18m },
            ["series"] = new[] { 10m, 12m, 14m, 16m, 18m, 20m },
            ["vr"] = Enumerable.Range(1, 25).Select(i => 100m + (i % 5) * 2m + i * 0.5m).ToArray(),
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("bpvOne", "ind_bipower_variation(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("bpvRangeBad", "ind_bipower_variation(vr, -1, 4)"),
            new ExpressionCalculator.CalculatorBatchItem("hvPeriod1", "ind_historical_volatility(series, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("hvNeg", "ind_historical_volatility(neg, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("winsor0", "ind_winsorized_ma(series, -1, 3, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("sma3", "ind_sma(series, -1, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("zFlat", "ind_zscore(flat, -1, 4)"),
            new ExpressionCalculator.CalculatorBatchItem("hma1", "ind_hma(one, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("mesaOne", "ind_mesa(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("polarOne", "ind_polar_phase(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("rviOne", "ind_rvi_volatility(one, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("vrMain", "ind_variance_ratio(vr, -1, 20, 3, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("vrRw", "ind_variance_ratio(vr, -1, 20, 3, 1)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 returns fill for multi-bar warmup indicators; Period=4 rejected for bipower_variation (MinPeriod=5).
        Assert.Equal(new[] { -1m }, results[0].ArrayValues!.ToArray());
        Assert.False(results[1].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[1].Error!.Code);

        // HV(1) returns fill; HV with negative price in window returns fill on affected bars.
        Assert.All(results[2].ArrayValues!, v => Assert.Equal(-1m, v));
        Assert.Equal(-1m, results[3].ArrayValues![2]);
        Assert.True(results[3].ArrayValues![^1] > 0m);

        // WinsorizedMA(alpha=0) equals SMA; ZScore on flat window equals 0.
        Assert.Equal(results[5].ArrayValues!.ToArray(), results[4].ArrayValues!.ToArray());
        Assert.Equal(0m, results[6].ArrayValues![^1]);

        // HMA(Period=1) returns exact series value on N=1; MESA(N=1) echoes series price; PolarPhase(N=1) & RviVol(N=1) return fill.
        Assert.Equal(new[] { 42.5m }, results[7].ArrayValues!.ToArray());
        Assert.Equal(new[] { 42.5m }, results[8].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[9].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[10].ArrayValues!.ToArray());

        // VarianceRatio(20, 3): RandomWalkLine == 1m wherever Main != fill.
        Assert.True(results[11].IsOk);
        Assert.True(results[12].IsOk);
        Assert.True(results[11].ArrayValues![^1] != -1m);
        Assert.Equal(1m, results[12].ArrayValues![^1]);

        // Q-C3 chart parity for ind_mesa: passing (high + low) / 2 reproduces CoreMesaIndicator on full OHLC candles.
        IndicatorTestBars ohlcBars = CalculatorIndicatorTestSupport.Generate(60);
        decimal[] medians = ohlcBars.High.Zip(ohlcBars.Low, static (h, l) => (h + l) / 2m).ToArray();
        var mesaParity = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["hl2"] = medians },
            new[] { new ExpressionCalculator.CalculatorBatchItem("mama", "ind_mesa(hl2, -1)") },
            CalculatorLimits.Default);
        var directMesa = new StockAnalyzer.Core.Models.Indicators.Trend.CoreMesaIndicator();
        var directResult = directMesa.Calculate(CalculatorIndicatorTestSupport.RealCandles(ohlcBars, CalculatorIndicatorTestSupport.StandardTimestamp));
        Assert.True(mesaParity[0].IsOk);
        Assert.Equal(directResult.MainValues.Select(static v => v!.Value).ToArray(), mesaParity[0].ArrayValues!.ToArray());
    }

    [Fact]
    public void Wave4VolumeAndHlcvBoundaryRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 42.5m },
            ["oneVol"] = new[] { 1500m },
            ["hZero"] = new[] { 12m, 12m, 12m, 12m },
            ["lZero"] = new[] { 8m, 8m, 8m, 8m },
            ["cZero"] = new[] { 10m, 11m, 10m, 12m },
            ["vZero"] = new[] { 0m, 0m, 0m, 0m },
            ["badVol"] = new[] { 100m, 1.5m, 200m, 300m },
            ["negVol"] = new[] { 100m, -1m, 200m, 300m },
            ["zeroPrice"] = new[] { 0m, 10m, 0m, 12m },
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("volId", "ind_volume(oneVol, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("vmaOne", "ind_volume_ma(oneVol, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("vrocZero", "ind_volume_roc(vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("vmaFracBad", "ind_volume_ma(badVol, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("vmaNegBad", "ind_volume_ma(negVol, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("vwmaZeroVol", "ind_vwma(cZero, vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("cmfZeroVol", "ind_cmf(hZero, lZero, cZero, vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("mfiZeroVol", "ind_mfi(hZero, lZero, cZero, vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("rvwapZeroVol", "ind_rolling_vwap(hZero, lZero, cZero, vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("kylesZeroVol", "ind_kyles_lambda(cZero, vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("amihudZeroPx", "ind_amihud_illiquidity(zeroPrice, vZero, -1, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("forceOne", "ind_force_index(one, oneVol, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("efiOne", "ind_elder_force_index(one, oneVol, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("eomOne", "ind_eom(one, one, one, oneVol, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("rvwapTypical", "ind_rolling_vwap(hZero, lZero, cZero, badVol, -1, 2)"),
        };

        // Check valid and invalid cases (note rvwapTypical uses badVol -> DomainError; use valid vol for Typical test below).
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        Assert.Equal(new[] { 1500m }, results[0].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[1].ArrayValues!.ToArray());
        Assert.All(results[2].ArrayValues!, v => Assert.Equal(-1m, v));
        Assert.False(results[3].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[3].Error!.Code);
        Assert.False(results[4].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[4].Error!.Code);

        // Zero-volume & division-by-zero contracts: VWMA & RollingVWAP -> fill; CMF & Kyle's -> 0; MFI -> neutral 50; Amihud -> fill.
        Assert.All(results[5].ArrayValues!, v => Assert.Equal(-1m, v));
        Assert.Equal(0m, results[6].ArrayValues![^1]);
        Assert.Equal(50m, results[7].ArrayValues![^1]);
        Assert.All(results[8].ArrayValues!, v => Assert.Equal(-1m, v));
        Assert.Equal(0m, results[9].ArrayValues![^1]);
        Assert.All(results[10].ArrayValues!, v => Assert.Equal(-1m, v));

        // N = 1 boundary yields [fill] across ForceIndex, ElderForceIndex, EOM.
        Assert.Equal(new[] { -1m }, results[11].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[12].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[13].ArrayValues!.ToArray());
        Assert.False(results[14].IsOk);

        // PreserveEngineDefault on RollingVWAP: bar 2..3 typical = (12+8+10)/3=10 & (12+8+12)/3=32/3 with equal volumes = 31/3.
        var rvwapCheck = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["h"] = new[] { 12m, 12m },
                ["l"] = new[] { 8m, 8m },
                ["c"] = new[] { 9m, 12m },
                ["v"] = new[] { 100m, 100m },
            },
            new[] { new ExpressionCalculator.CalculatorBatchItem("rvwap", "ind_rolling_vwap(h, l, c, v, -1, 2)") },
            CalculatorLimits.Default);
        Assert.True(rvwapCheck[0].IsOk);
        decimal expectedRvwap = (((12m + 8m + 9m) / 3m) * 100m + ((12m + 8m + 12m) / 3m) * 100m) / 200m;
        Assert.Equal(expectedRvwap, rvwapCheck[0].ArrayValues![1]);
    }

    [Fact]
    public void Wave4HlcRangeAndSignalBoundaryRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["oneH"] = new[] { 45m },
            ["oneL"] = new[] { 40m },
            ["oneC"] = new[] { 43m },
            ["flatH"] = Enumerable.Repeat(100m, 12).ToArray(),
            ["flatL"] = Enumerable.Repeat(100m, 12).ToArray(),
            ["flatC"] = Enumerable.Repeat(100m, 12).ToArray(),
            ["upH"] = Enumerable.Range(1, 20).Select(i => 102m + i * 2m).ToArray(),
            ["upL"] = Enumerable.Range(1, 20).Select(i => 100m + i * 2m).ToArray(),
            ["upC"] = Enumerable.Range(1, 20).Select(i => 101m + i * 2m).ToArray(),
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("thOne", "ind_true_high(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("tlOne", "ind_true_low(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("trOne", "ind_true_range(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("demOne", "ind_de_marker(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("uoOne", "ind_ultimate_oscillator(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("chopFlat", "ind_choppiness_index(flatH, flatL, flatC, -1, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("demFlat", "ind_de_marker(flatH, flatL, flatC, -1, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("vortexUp", "ind_vortex_signal(upH, upL, upC, -99, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("framaOneBad", "ind_frama(oneH, oneL, oneC, -1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("smiBadOut", "ind_smi(upH, upL, upC, -1, 5, 3, 2, 2)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 TrueHigh, TrueLow, TrueRange exact bar-0 values; DeMarker & UltimateOscillator yield [fill].
        Assert.Equal(new[] { 45m }, results[0].ArrayValues!.ToArray());
        Assert.Equal(new[] { 40m }, results[1].ArrayValues!.ToArray());
        Assert.Equal(new[] { 5m }, results[2].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[3].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[4].ArrayValues!.ToArray());

        // Zero-range flat series: Choppiness = 100, DeMarker = 0.5; rising trend VortexSignal = +1; FRAMA(1) & SMI(out=2) rejected.
        Assert.Equal(100m, results[5].ArrayValues![^1]);
        Assert.Equal(0.5m, results[6].ArrayValues![^1]);
        Assert.Equal(1m, results[7].ArrayValues![^1]);
        Assert.False(results[8].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[8].Error!.Code);
        Assert.False(results[9].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[9].Error!.Code);
    }

    [Fact]
    public void Wave4ChannelsAndPsarBoundaryRulesAreEnforced()
    {
        IndicatorTestBars trendBars = CalculatorIndicatorTestSupport.Generate(80);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["oneH"] = new[] { 45m },
            ["oneL"] = new[] { 40m },
            ["oneC"] = new[] { 43m },
            ["flatH"] = Enumerable.Repeat(100m, 20).ToArray(),
            ["flatL"] = Enumerable.Repeat(100m, 20).ToArray(),
            ["flatC"] = Enumerable.Repeat(100m, 20).ToArray(),
            ["h"] = trendBars.High,
            ["l"] = trendBars.Low,
            ["c"] = trendBars.Close,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("aroonOne", "ind_aroon(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("chandelierOne", "ind_chandelier_exit(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("dmiOne", "ind_dmi(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("ichimokuSpanAOne", "ind_ichimoku(oneH, oneL, oneC, -1, 9, 26, 52, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("psarOne", "ind_parabolic_sar(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("pnoOne", "ind_prime_number_oscillator(oneH, oneL, oneC, -1)"),
            new ExpressionCalculator.CalculatorBatchItem("donchianPosFlat", "ind_donchian(flatH, flatL, flatC, -1, 5, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("murreyLevel1Flat", "ind_murrey_math(flatH, flatL, flatC, -1, 5, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("ichimokuSpanB", "ind_ichimoku(h, l, c, -1, 9, 26, 52, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("ichimokuBadOut", "ind_ichimoku(h, l, c, -1, 9, 26, 52, 4)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N = 1 warm-up substitution and exact single-bar PrimeNumberOscillator distance from primes 421/431 (43*10 = 430 -> +0.1).
        Assert.Equal(new[] { -1m }, results[0].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[1].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[2].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[3].ArrayValues!.ToArray());
        Assert.Equal(new[] { -1m }, results[4].ArrayValues!.ToArray());
        Assert.Equal(new[] { 0.1m }, results[5].ArrayValues!.ToArray());

        // Flat zero-range series: Donchian Position = 0.5, Murrey levels equal constant 100.
        Assert.Equal(0.5m, results[6].ArrayValues![^1]);
        Assert.Equal(100m, results[7].ArrayValues![^1]);

        // Ichimoku SenkouSpanB slices projected cloud tail cleanly to [0..n-1] (len 80, bar 77+ populated); out=4 (no ChikouSpan) is rejected.
        Assert.Equal(80, results[8].ArrayValues!.Count);
        Assert.Equal(-1m, results[8].ArrayValues![76]);
        Assert.NotEqual(-1m, results[8].ArrayValues![77]);
        Assert.False(results[9].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[9].Error!.Code);
    }

    [Fact]
    public void Wave5OhlcAndExtendedParamBoundaryRulesAreEnforced()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(80);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["oneO"] = new[] { 41m },
            ["oneH"] = new[] { 45m },
            ["oneL"] = new[] { 40m },
            ["oneC"] = new[] { 43m },
            ["flatO"] = Enumerable.Repeat(100m, 40).ToArray(),
            ["flatH"] = Enumerable.Repeat(100m, 40).ToArray(),
            ["flatL"] = Enumerable.Repeat(100m, 40).ToArray(),
            ["flatC"] = Enumerable.Repeat(100m, 40).ToArray(),
            ["zeroO"] = Enumerable.Repeat(0m, 10).ToArray(),
            ["zeroH"] = Enumerable.Repeat(0m, 10).ToArray(),
            ["zeroL"] = Enumerable.Repeat(0m, 10).ToArray(),
            ["zeroC"] = Enumerable.Repeat(0m, 10).ToArray(),
            ["o"] = bars.Open,
            ["h"] = bars.High,
            ["l"] = bars.Low,
            ["c"] = bars.Close,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("bopOne", "ind_bop(oneO, oneH, oneL, oneC, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("qstickOne", "ind_qstick(oneO, oneH, oneL, oneC, -99, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("rviOne", "ind_rvi(oneO, oneH, oneL, oneC, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("gkZero", "ind_garman_klass_volatility(zeroO, zeroH, zeroL, zeroC, -99, 5, 0, 252)"),
            new ExpressionCalculator.CalculatorBatchItem("rsZero", "ind_rogers_satchell_volatility(zeroO, zeroH, zeroL, zeroC, -99, 5, 0, 252)"),
            new ExpressionCalculator.CalculatorBatchItem("yzZero", "ind_yang_zhang_volatility(zeroO, zeroH, zeroL, zeroC, -99, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("bopFlat", "ind_bop(flatO, flatH, flatL, flatC, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("kurtFlat", "ind_kurtosis(flatC, -99, 10, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("skewFlat", "ind_skewness(flatC, -99, 10, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("stdOne", "ind_standard_deviation(oneC, -99, 1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("gkRaw", "ind_garman_klass_volatility(o, h, l, c, -99, 10, 0, 252)"),
            new ExpressionCalculator.CalculatorBatchItem("gkAnn", "ind_garman_klass_volatility(o, h, l, c, -99, 10, 1, 252)"),
            new ExpressionCalculator.CalculatorBatchItem("stdPop", "ind_standard_deviation(c, -99, 10, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("stdSample", "ind_standard_deviation(c, -99, 10, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("clothoidMaLag", "ind_clothoid_moving_average(c, -99, 10, 0.85, 6.0, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("clothoidMaBadOut", "ind_clothoid_moving_average(c, -99, 10, 0.85, 6.0, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("clothoidOscRaw", "ind_clothoid_oscillator(c, -99, 10, 1.5, 5, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("clothoidOscBadOut", "ind_clothoid_oscillator(c, -99, 10, 1.5, 5, 4)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 exact BOP (43-41)/(45-40)=0.4, QStick(1)=2, RVI=[fill], StdDev(1)=0.
        Assert.Equal(new[] { 0.4m }, results[0].ArrayValues!.ToArray());
        Assert.Equal(new[] { 2m }, results[1].ArrayValues!.ToArray());
        Assert.Equal(new[] { -99m }, results[2].ArrayValues!.ToArray());

        // Zero prices in volatility estimators return fill cleanly without throwing; flat BOP=0, flat moments=fill.
        Assert.All(results[3].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[4].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[5].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[6].ArrayValues!, v => Assert.Equal(0m, v));
        Assert.All(results[7].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[8].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.Equal(new[] { 0m }, results[9].ArrayValues!.ToArray());

        // Annualize=1 scales GK by sqrt(252); Sample StdDev > Pop StdDev; Clothoid diagnostic outputs valid and out-of-range out rejected.
        Assert.True(results[11].ArrayValues![^1] > results[10].ArrayValues![^1]);
        Assert.True(results[13].ArrayValues![^1] > results[12].ArrayValues![^1]);
        Assert.True(results[14].IsOk && results[14].ArrayValues![^1] > 0m);
        Assert.False(results[15].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[15].Error!.Code);
        Assert.True(results[16].IsOk && results[16].ArrayValues![^1] != -99m);
        Assert.False(results[17].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[17].Error!.Code);
    }

    [Fact]
    public void Wave5RiskAndHilbertBoundaryRulesAreEnforced()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(80);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["flat"] = Enumerable.Repeat(100m, 40).ToArray(),
            ["zero"] = Enumerable.Repeat(0m, 10).ToArray(),
            ["h"] = bars.High,
            ["l"] = bars.Low,
            ["c"] = bars.Close,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("cvarOne", "ind_cvar(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("varOne", "ind_var(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("cfOne", "ind_cornish_fisher_var(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ddOne", "ind_downside_deviation(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("mddOne", "ind_rolling_max_drawdown(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("sharpeOne", "ind_rolling_sharpe(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hilbertOne", "ind_hilbert_trendline(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("quantOne", "ind_quantile_bands(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("cfFlatMain", "ind_cornish_fisher_var(flat, -99, 10, 0.95, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("cfFlatGauss", "ind_cornish_fisher_var(flat, -99, 10, 0.95, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("sharpeFlat", "ind_rolling_sharpe(flat, -99, 10)"),
            new ExpressionCalculator.CalculatorBatchItem("mddZero", "ind_rolling_max_drawdown(zero, -99, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("mddPct", "ind_rolling_max_drawdown(c, -99, 20, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("mddRatio", "ind_rolling_max_drawdown(c, -99, 20, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("quantIqr", "ind_quantile_bands(c, -99, 20, 0.75, 0.25, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("quantBadOut", "ind_quantile_bands(c, -99, 20, 0.75, 0.25, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("hilbertSineBadOut", "ind_hilbert_sine(c, -99, 14, 6, 50, 0.1, 3.0, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("hilbertXformBadOut", "ind_hilbert_transform(c, -99, 14, 6, 50, 0.1, 3.0, 3)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 returns [fill] cleanly for all W5-3 / W5-4 rows.
        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(new[] { -99m }, results[i].ArrayValues!.ToArray());
        }

        // Flat series: CornishFisher Main=fill, GaussianVaR=0; RollingSharpe=fill; zero-price MaxDrawdown=fill.
        Assert.All(results[8].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.Equal(0m, results[9].ArrayValues![^1]);
        Assert.All(results[10].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[11].ArrayValues!, v => Assert.Equal(-99m, v));

        // AsPercent=1 equals 100 * AsPercent=0; QuantileBands IQR > 0; out-of-range out rejected.
        Assert.Equal(results[13].ArrayValues![^1] * 100m, results[12].ArrayValues![^1]);
        Assert.True(results[14].IsOk && results[14].ArrayValues![^1] >= 0m);
        Assert.False(results[15].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[15].Error!.Code);
        Assert.False(results[16].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[16].Error!.Code);
        Assert.False(results[17].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[17].Error!.Code);
    }

    [Fact]
    public void Wave6VwapPivotAndBlockChartBoundaryRulesAreEnforced()
    {
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["hOne"] = new[] { 102m },
            ["lOne"] = new[] { 98m },
            ["cOne"] = new[] { 100m },
            ["vOne"] = new[] { 1000m },
            ["vOneZero"] = new[] { 0m },
            ["h"] = new[] { 102m, 104m, 107m, 103m, 108m, 112m, 105m, 104m },
            ["l"] = new[] { 98m, 99m, 101m, 97m, 101m, 105m, 96m, 95m },
            ["c"] = new[] { 100m, 103m, 106m, 99m, 107m, 111m, 97m, 96m },
            ["v"] = new[] { 0m, 100m, 200m, 300m, 400m, 500m, 600m, 700m },
            ["hSkip"] = new[] { 102m, 0m, 107m, 112m },
            ["lSkip"] = new[] { 98m, 0m, 101m, 105m },
            ["cSkip"] = new[] { 100m, 0m, 106m, 111m },
            ["hValid"] = new[] { 102m, 107m, 112m },
            ["lValid"] = new[] { 98m, 101m, 105m },
            ["cValid"] = new[] { 100m, 106m, 111m },
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("vwap0", "ind_vwap(h, l, c, v, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("avwap0", "ind_anchored_vwap(h, l, c, v, -99, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("avwapLate", "ind_anchored_vwap(h, l, c, v, -99, 8)"),
            new ExpressionCalculator.CalculatorBatchItem("vwapZeroV", "ind_vwap(hOne, lOne, cOne, vOneZero, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("pivOne", "ind_classic_pivot_points(hOne, lOne, cOne, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("pivAdvOne", "ind_pivot_points_advanced(hOne, lOne, cOne, -99, 3, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("pivStdR3", "ind_pivot_points_advanced(h, l, c, -99, 0, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("pivCamS3", "ind_pivot_points_advanced(h, l, c, -99, 3, 6)"),
            new ExpressionCalculator.CalculatorBatchItem("pivFibR1", "ind_pivot_points_advanced(h, l, c, -99, 1, 1)"),
            new ExpressionCalculator.CalculatorBatchItem("pivWooP", "ind_pivot_points_advanced(h, l, c, -99, 2, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("kagiSkip", "ind_kagi(hSkip, lSkip, cSkip, -99, 0, 2.0, 14, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("kagiValid", "ind_kagi(hValid, lValid, cValid, -99, 0, 2.0, 14, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("pnfPct", "ind_point_and_figure(h, l, c, -99, 2, 1.0, 2, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("renkoOne", "ind_renko(hOne, lOne, cOne, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("tlbFiltered", "ind_three_line_break(h, l, c, -99, 3, 5.0, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("kagiBadOut", "ind_kagi(h, l, c, -99, 0, 2.0, 14, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("pnfBadOut", "ind_point_and_figure(h, l, c, -99, 0, 2.0, 2, 3)"),
            new ExpressionCalculator.CalculatorBatchItem("pivBadOut", "ind_pivot_points_advanced(h, l, c, -99, 0, 7)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // VWAP matches AnchoredVWAP(0), zero volume returns fill, and anchorIndex >= n returns all fill.
        Assert.Equal(-99m, results[0].ArrayValues![0]);
        Assert.Equal(results[0].ArrayValues!.ToArray(), results[1].ArrayValues!.ToArray());
        Assert.All(results[2].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.Equal(new[] { -99m }, results[3].ArrayValues!.ToArray());

        // Classic & Advanced Pivots N=1 return fill; Standard R3 vs Camarilla S3 differ; Fibonacci R1 & Woodie Pivot exact.
        Assert.Equal(new[] { -99m }, results[4].ArrayValues!.ToArray());
        Assert.Equal(new[] { -99m }, results[5].ArrayValues!.ToArray());
        Assert.Equal((2m * 100m - 98m) + 4m, results[6].ArrayValues![1]);
        Assert.Equal(100m - 4m * 1.1m / 4m, results[7].ArrayValues![1]);
        Assert.Equal(100m + 0.382m * 4m, results[8].ArrayValues![1]);
        Assert.Equal(100m, results[9].ArrayValues![1]);

        // Block chart invalid zero-price bar is skipped without affecting subsequent valid bars; P&F Percentage Update & TLB MinimumMove work.
        Assert.Equal(-99m, results[10].ArrayValues![1]);
        Assert.Equal(results[11].ArrayValues![^1], results[10].ArrayValues![^1]);
        Assert.True(results[12].IsOk && results[12].ArrayValues![^1] != -99m);
        Assert.Equal(new[] { -99m }, results[13].ArrayValues!.ToArray());
        Assert.True(results[14].IsOk);

        // Out-of-range out rejected (including Kagi=2 since Kagi has no Update series).
        Assert.False(results[15].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[15].Error!.Code);
        Assert.False(results[16].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[16].Error!.Code);
        Assert.False(results[17].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[17].Error!.Code);
    }

    [Fact]
    public void Wave6SpectralAndSsaBoundaryRulesAreEnforced()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(80);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["flat"] = Enumerable.Repeat(100m, 30).ToArray(),
            ["c"] = bars.Close,
            ["c512"] = CalculatorIndicatorTestSupport.Generate(512).Close,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("fftCycOne", "ind_fft_cycle(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("fftTrOne", "ind_fft_trend_filter(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ftOne", "ind_fourier_transform(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bpOne", "ind_ifft_band_pass_filter(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ampOne", "ind_ifft_instantaneous_amplitude(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("phOne", "ind_ifft_instantaneous_phase(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaOne", "ind_ssa(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaBadEmb", "ind_ssa(c, -99, 10, 6)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaBadComp", "ind_ssa(c, -99, 10, 4, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaCycFlat", "ind_ssa_cycle(flat, -99, 20, 8, 0.25, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaEntFlat", "ind_ssa_entropy(flat, -99, 20, 8, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaSnrFlat", "ind_ssa_snr(flat, -99, 20, 8, 2, 10, 3, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaMinPair", "ind_ssa(c, -99, 4, 2, 1, 0, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaFastSig", "ind_ssa_residual_band(c, -99, 20, 8, 2, 2.0, 1, 3)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 returns [fill] cleanly for all W6-3/W6-4 rows.
        for (int i = 0; i < 7; i++)
        {
            Assert.Equal(new[] { -99m }, results[i].ArrayValues!.ToArray());
        }

        // SSA validate constraints (L <= W/2, r <= min(L, K)) reject invalid pairs with DomainError.
        Assert.False(results[7].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[7].Error!.Code);
        Assert.False(results[8].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[8].Error!.Code);

        // Flat series contracts: SSACycle -> fill (no quadrature pair), SSAEntropy -> 0, SSASNR -> 0.
        Assert.All(results[9].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.Equal(0m, results[10].ArrayValues![^1]);
        Assert.Equal(0m, results[11].ArrayValues![^1]);

        // Minimum valid SSA(4,2,1) & FastEigenEnergy BandWidth work cleanly.
        Assert.True(results[12].IsOk && results[12].ArrayValues![^1] != -99m);
        Assert.True(results[13].IsOk && results[13].ArrayValues![^1] >= 0m);

        // Q-C7 Heavy (256 ops/bar) at N=512: 2 calls = 8,192 <= 10,000 OK; 3rd call = 12,288 > 10,000 -> BudgetExceeded.
        var heavyArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["c512"] = arrays["c512"] };
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> heavyTwo = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            heavyArrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("heavyTwoOk", "arr_zip_add(ind_ssa(c512, 0), ind_fft_trend_filter(c512, 0))") },
            CalculatorLimits.Default);
        Assert.True(heavyTwo[0].IsOk);

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> heavyThree = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            heavyArrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("heavyThreeOver", "arr_zip_add(arr_zip_add(ind_ssa(c512, 0), ind_fft_trend_filter(c512, 0)), ind_fft_cycle(c512, 0))") },
            CalculatorLimits.Default);
        Assert.False(heavyThree[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, heavyThree[0].Error!.Code);
    }

    [Fact]
    public void Wave6AdaptiveAndStatisticalBoundaryRulesAreEnforced()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(512);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["flat"] = Enumerable.Repeat(100m, 120).ToArray(),
            ["c"] = bars.Close[..150],
            ["h"] = bars.High[..150],
            ["l"] = bars.Low[..150],
            ["c512"] = bars.Close,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("arOne", "ind_adaptive_rsi(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("acfOne", "ind_autocorrelation(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("htmOne", "ind_hilbert_trend_mode(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("pacfOne", "ind_pacf(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaAnomOne", "ind_ssa_anomaly(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaSqOne", "ind_ssa_squeeze(one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("adfOne", "ind_adf_stationarity(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("entOne", "ind_entropy(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hurstOne", "ind_hurst_exponent(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("jbOne", "ind_jarque_bera(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("kpssOne", "ind_kpss_stationarity(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("lbqOne", "ind_ljung_box_q(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaAnomBadEmb", "ind_ssa_anomaly(c, -99, 10, 6)"),
            new ExpressionCalculator.CalculatorBatchItem("ssaSqBadComp", "ind_ssa_squeeze(h, l, c, -99, 10, 4, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("flatSsaAnom", "ind_ssa_anomaly(flat, -99, 20, 8, 2, 1, 0, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("flatAdf", "ind_adf_stationarity(flat, -99, 30, 1, 1, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("flatJb", "ind_jarque_bera(flat, -99, 20, 0.05, 1, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("flatKpss", "ind_kpss_stationarity(flat, -99, 20, 0, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("flatLbq", "ind_ljung_box_q(flat, -99, 20, 5, 0.05, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("flatEntMain", "ind_entropy(flat, -99, 20, 5, 3, 2, 0.2, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("flatEntSamp", "ind_entropy(flat, -99, 20, 5, 3, 2, 0.2, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("pacfTooShortLag", "ind_pacf(c, -99, 10, 15, 0, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("adfTooShortWin", "ind_adf_stationarity(c, -99, 20, 10, 1, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("lbqZeroEffLag", "ind_ljung_box_q(c, -99, 4, 1, 0.05, 0)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 returns [fill] cleanly for all W6-5/W6-6 rows.
        for (int i = 0; i < 12; i++)
        {
            Assert.Equal(new[] { -99m }, results[i].ArrayValues!.ToArray());
        }

        // SSA parameter validation rejects L > W/2 and r > min(L, K) with DomainError.
        Assert.False(results[12].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[12].Error!.Code);
        Assert.False(results[13].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[13].Error!.Code);

        // Flat series contracts: SSAAnomaly ZScore -> 0, stationarity/normality/LBQ tests -> fill, Shannon & Sample entropy -> 0.
        Assert.Equal(0m, results[14].ArrayValues![^1]);
        for (int i = 15; i <= 18; i++)
        {
            Assert.All(results[i].ArrayValues!, v => Assert.Equal(-99m, v));
        }
        Assert.Equal(0m, results[19].ArrayValues![^1]);
        Assert.Equal(0m, results[20].ArrayValues![^1]);

        // Undersized lag/window contracts return fill cleanly (no crash).
        Assert.All(results[21].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[22].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.False(results[23].IsOk); // LjungBoxQ MinPeriod = 20 rejects Period = 4 cleanly as DomainError.
        Assert.Equal(CalculatorErrorCode.DomainError, results[23].Error!.Code);

        // Q-C7 VeryHeavy (512 ops/bar) at N=512: 1 call = 8,192 <= 10,000 OK; 2nd call = 16,384 > 10,000 -> BudgetExceeded.
        var vhArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["c512"] = arrays["c512"] };
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> vhOne = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            vhArrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("vhOneOk", "ind_ssa_anomaly(c512, 0)") },
            CalculatorLimits.Default);
        Assert.True(vhOne[0].IsOk);

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> vhTwo = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            vhArrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("vhTwoOver", "arr_zip_add(ind_ssa_anomaly(c512, 0), ind_ssa_anomaly(c512, 0, 40, 15, 2, 0, 0))") },
            CalculatorLimits.Default);
        Assert.False(vhTwo[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, vhTwo[0].Error!.Code);
    }

    [Fact]
    public void Wave6HypothesisAndEconometricBoundaryRulesAreEnforced()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(512);
        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["flat"] = Enumerable.Repeat(100m, 120).ToArray(),
            ["o"] = bars.Open[..120],
            ["h"] = bars.High[..120],
            ["l"] = bars.Low[..120],
            ["c"] = bars.Close[..120],
            ["badO"] = new[] { 100m, 105m },
            ["badH"] = new[] { 102m, 104m },
            ["badL"] = new[] { 98m, 99m },
            ["badC"] = new[] { 101m, 101m },
            ["c512"] = bars.Close,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("klOne", "ind_kl_divergence(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ksOne", "ind_ks_two_sample_test(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("mwOne", "ind_mann_whitney_u_test(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("t1One", "ind_one_sample_t_test(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("t2One", "ind_two_sample_t_test(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("frechetOne", "ind_frechet_oscillator(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("dtwOne", "ind_structural_dtw(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("arimaOne", "ind_arima(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bocpdOne", "ind_bocpd(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("egarchOne", "ind_egarch(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("garchOne", "ind_garch11(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("harOne", "ind_har_rv(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hmmOne", "ind_hidden_markov_model(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("harBadOhlc", "ind_har_rv(badO, badH, badL, badC, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("flatKl", "ind_kl_divergence(flat, -99, 10, 20, 1, 8)"),
            new ExpressionCalculator.CalculatorBatchItem("flatFrechet", "ind_frechet_oscillator(flat, -99, 10, 5)"),
            new ExpressionCalculator.CalculatorBatchItem("flatDtw", "ind_structural_dtw(flat, -99, 10, 5, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("flatArima", "ind_arima(flat, -99, 1, 1, 1, 20, 0, 10)"),
            new ExpressionCalculator.CalculatorBatchItem("flatHmm", "ind_hidden_markov_model(flat, -99, 2, 20, 10, 1e-4)"),
            new ExpressionCalculator.CalculatorBatchItem("arimaAuto", "ind_arima(c, -99, 1, 1, 1, 20, 1, 10)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 returns [fill] cleanly for all 13 W6-7/W6-8 rows.
        for (int i = 0; i < 13; i++)
        {
            Assert.Equal(new[] { -99m }, results[i].ArrayValues!.ToArray());
        }

        // ind_har_rv rejects invalid Open > High OHLC bars before calculation.
        Assert.False(results[13].IsOk);
        Assert.Equal(CalculatorErrorCode.DomainError, results[13].Error!.Code);

        // Flat series contracts: KL -> fill (0-range bins undefined), Frechet/DTW -> 0, ARIMA -> constant 100, HMM -> 50 (equal state priors/emissions).
        Assert.All(results[14].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.Equal(0m, results[15].ArrayValues![^1]);
        Assert.Equal(0m, results[16].ArrayValues![^1]);
        Assert.Equal(100m, results[17].ArrayValues![^1]);
        Assert.Equal(50m, results[18].ArrayValues![^1]);

        // Tier 2 QMLE invariants (Q-C8): GARCH(1,1) / EGARCH deterministic across identical calls, strict positivity after warmup, and Annualize scaling.
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> qmleChecks = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            arrays,
            new[]
            {
                new ExpressionCalculator.CalculatorBatchItem("garchRaw1", "ind_garch11(c, -99, 50, 10, 200, 0, 0, 52)"),
                new ExpressionCalculator.CalculatorBatchItem("garchRaw2", "ind_garch11(c, -99, 50, 10, 200, 0, 0, 52)"),
                new ExpressionCalculator.CalculatorBatchItem("garchAnn", "ind_garch11(c, -99, 50, 10, 200, 0, 1, 52)"),
                new ExpressionCalculator.CalculatorBatchItem("egarchRun1", "ind_egarch(c, -99, 50, 10, 1, 1, 200, 50.0)"),
                new ExpressionCalculator.CalculatorBatchItem("egarchRun2", "ind_egarch(c, -99, 50, 10, 1, 1, 200, 50.0)"),
            },
            CalculatorLimits.Default);
        Assert.Equal(qmleChecks[0].ArrayValues!.ToArray(), qmleChecks[1].ArrayValues!.ToArray());
        Assert.Equal(qmleChecks[3].ArrayValues!.ToArray(), qmleChecks[4].ArrayValues!.ToArray());
        for (int b = 0; b < 50; b++)
        {
            Assert.Equal(-99m, qmleChecks[0].ArrayValues![b]);
        }
        Assert.True(qmleChecks[0].ArrayValues![^1] > 0m);
        double ratio = (double)(qmleChecks[2].ArrayValues![^1] / qmleChecks[0].ArrayValues![^1]);
        Assert.True(Math.Abs(ratio - Math.Sqrt(52.0)) < 1e-12);
        for (int b = 0; b < 51; b++)
        {
            Assert.Equal(-99m, qmleChecks[3].ArrayValues![b]);
        }
        Assert.True(qmleChecks[3].ArrayValues![^1] > 0m);

        // ARIMA AutoOrderSelection=1 matches CoreArimaIndicator directly through the bridge.
        DslIndicatorBinding arimaRow = CalculatorIndicatorTestSupport.Row("arima");
        var arimaBars = CalculatorIndicatorTestSupport.Prefix(bars, 120);
        StockAnalyzer.Core.Models.CoreCandleData[] arimaCandles = CalculatorIndicatorTestSupport.RealCandles(arimaBars, CalculatorIndicatorTestSupport.StandardTimestamp);
        IReadOnlyList<decimal?> directArimaAuto = CalculatorIndicatorTestSupport.DirectSeries(arimaRow, 0, new decimal[] { 1m, 1m, 1m, 20m, 1m, 10m }, arimaCandles);
        CalculatorIndicatorTestSupport.AssertEqualWithFill(directArimaAuto, results[19].ArrayValues!.ToArray(), -99m, 120, "arima AutoOrderSelection=1");

        // Q-C7 VeryHeavy (512 ops/bar) at N=512: 1 call = 8,192 <= 10,000 OK; 2nd call = 16,384 > 10,000 -> BudgetExceeded.
        var vhArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal) { ["c512"] = arrays["c512"] };
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> vhOne = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            vhArrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("vhGarchOk", "ind_garch11(c512, 0)") },
            CalculatorLimits.Default);
        Assert.True(vhOne[0].IsOk);

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> vhTwo = ExpressionCalculator.EvaluateBatch(
            NoScalars,
            vhArrays,
            new[] { new ExpressionCalculator.CalculatorBatchItem("vhGarchDtwOver", "arr_zip_add(ind_garch11(c512, 0), ind_structural_dtw(c512, 0))") },
            CalculatorLimits.Default);
        Assert.False(vhTwo[0].IsOk);
        Assert.Equal(CalculatorErrorCode.BudgetExceeded, vhTwo[0].Error!.Code);
    }

    [Fact]
    public void Wave6RegressionAndW7ACandleBoundaryRulesAreEnforced()
    {
        IndicatorTestBars bars = CalculatorIndicatorTestSupport.Generate(120);

        // Synthetic downtrend (bars 0..19) ending at bottom bar 20 (Bearish Marubozu with volume spike).
        var marubozuO = new decimal[25];
        var marubozuH = new decimal[25];
        var marubozuL = new decimal[25];
        var marubozuC = new decimal[25];
        var marubozuV = new decimal[25];
        var marubozuLowV = new decimal[25];
        for (int i = 0; i < 20; i++)
        {
            marubozuO[i] = 101m - i;
            marubozuC[i] = 100m - i;
            marubozuH[i] = marubozuO[i] + 0.5m;
            marubozuL[i] = marubozuC[i] - 0.5m;
            marubozuV[i] = 1000m;
            marubozuLowV[i] = 1000m;
        }
        for (int i = 20; i < 25; i++)
        {
            marubozuO[i] = 81m;
            marubozuC[i] = 75m;
            marubozuH[i] = 81m;
            marubozuL[i] = 75m;
            marubozuV[i] = i == 20 ? 3000m : 500m;
            marubozuLowV[i] = 500m;
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["flat"] = Enumerable.Repeat(100m, 40).ToArray(),
            ["v40"] = bars.Volume[..40],
            ["zero"] = Enumerable.Repeat(0m, 40).ToArray(),
            ["o"] = bars.Open,
            ["h"] = bars.High,
            ["l"] = bars.Low,
            ["c"] = bars.Close,
            ["v"] = bars.Volume,
            ["mO"] = marubozuO,
            ["mH"] = marubozuH,
            ["mL"] = marubozuL,
            ["mC"] = marubozuC,
            ["mV"] = marubozuV,
            ["mLV"] = marubozuLowV,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("nlOne", "ind_nonlinear_regression(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("polyOne", "ind_polynomial_regression(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("tsOne", "ind_theil_sen_regression(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("kstOne", "ind_kst(one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("granOne", "ind_granville_law(one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("vpOne", "ind_volume_profile_levels(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("c1One", "ind_candle_advance_block(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("c6One", "ind_candle_bearish_marubozu(one, one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("c11One", "ind_candle_bullish_breakaway(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("polyShort", "ind_polynomial_regression(c, -99, 5, 5, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("nlZeroExp", "ind_nonlinear_regression(zero, -99, 10, 0)"),
            new ExpressionCalculator.CalculatorBatchItem("vpFlat", "ind_volume_profile_levels(flat, flat, flat, v40, -99, 10, 20)"),
            new ExpressionCalculator.CalculatorBatchItem("nlLogistic", "ind_nonlinear_regression(c, -99, 20, 3, 2)"),
            new ExpressionCalculator.CalculatorBatchItem("maruSpike", "ind_candle_bearish_marubozu(mO, mH, mL, mC, mV, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("maruNoVol", "ind_candle_bearish_marubozu(mO, mH, mL, mC, mLV, -99)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        // N=1 returns [fill] cleanly for all W6-9 and W7A-1 families.
        for (int i = 0; i < 9; i++)
        {
            Assert.Equal(new[] { -99m }, results[i].ArrayValues!.ToArray());
        }

        // Polynomial Period < Degree+2, Nonlinear Exponential on 0-prices, VolumeProfileLevels on flat range -> all fill cleanly.
        Assert.All(results[9].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[10].ArrayValues!, v => Assert.Equal(-99m, v));
        Assert.All(results[11].ArrayValues!, v => Assert.Equal(-99m, v));

        // Nonlinear Logistic (ModelType=3, out=2 RSquared) matches DirectSeries cleanly.
        DslIndicatorBinding nlRow = CalculatorIndicatorTestSupport.Row("nonlinear_regression");
        var nlCandles = CalculatorIndicatorTestSupport.RealCandles(bars, CalculatorIndicatorTestSupport.StandardTimestamp);
        IReadOnlyList<decimal?> directNl = CalculatorIndicatorTestSupport.DirectSeries(nlRow, 2, new decimal[] { 20m, 3m }, nlCandles);
        CalculatorIndicatorTestSupport.AssertEqualWithFill(directNl, results[12].ArrayValues!.ToArray(), -99m, 120, "nonlinear logistic RSquared");

        // CandleBearishMarubozu honors Volume: fires (1) at bar 20 with volume spike 3000 >= 1.2*1000 and is suppressed (0) at low volume 500.
        Assert.Equal(-99m, results[13].ArrayValues![19]);
        Assert.Equal(1m, results[13].ArrayValues![20]);
        Assert.Equal(0m, results[13].ArrayValues![21]);
        Assert.Equal(0m, results[14].ArrayValues![20]);
    }

    [Fact]
    public void Wave7ACandleMidBatchBoundaryRulesAreEnforced()
    {
        var n = 25;
        var bullMaruO = new decimal[n];
        var bullMaruH = new decimal[n];
        var bullMaruL = new decimal[n];
        var bullMaruC = new decimal[n];
        var bullMaruVSpike = new decimal[n];
        var bullMaruVLow = new decimal[n];
        var hammerO = new decimal[n];
        var hammerH = new decimal[n];
        var hammerL = new decimal[n];
        var hammerC = new decimal[n];
        for (int i = 0; i < 20; i++)
        {
            bullMaruO[i] = 100m;
            bullMaruC[i] = 101m;
            bullMaruH[i] = 101.5m;
            bullMaruL[i] = 99.5m;
            bullMaruVSpike[i] = 1000m;
            bullMaruVLow[i] = 1000m;

            // Downtrend context for Hammer: ATR ~ 2.0, AvgBody ~ 1.0, EMA10 falling, lower zone at bar 20.
            hammerO[i] = 120m - i;
            hammerC[i] = 119m - i;
            hammerH[i] = hammerO[i] + 0.5m;
            hammerL[i] = hammerC[i] - 0.5m;
        }
        for (int i = 20; i < n; i++)
        {
            bullMaruO[i] = 100m;
            bullMaruC[i] = 106m;
            bullMaruH[i] = 106m;
            bullMaruL[i] = 100m;
            bullMaruVSpike[i] = i == 20 ? 3000m : 500m;
            bullMaruVLow[i] = 500m;

            // Bar 20: classic bottom hammer (range=4, body=0.4, upper=0, lower=3.6 >= 2*0.4).
            hammerO[i] = 98m;
            hammerC[i] = 98.4m;
            hammerH[i] = 98.4m;
            hammerL[i] = 94.4m;
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["zero"] = Enumerable.Repeat(0m, 25).ToArray(),
            ["bmO"] = bullMaruO,
            ["bmH"] = bullMaruH,
            ["bmL"] = bullMaruL,
            ["bmC"] = bullMaruC,
            ["bmV"] = bullMaruVSpike,
            ["bmLV"] = bullMaruVLow,
            ["hmO"] = hammerO,
            ["hmH"] = hammerH,
            ["hmL"] = hammerL,
            ["hmC"] = hammerC,
        };

        var items = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("gapOne", "ind_candle_bullish_gap_three_methods(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bmOne", "ind_candle_bullish_marubozu(one, one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("cdOne", "ind_candle_cross_doji(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hmOne", "ind_candle_hammer(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("msOne", "ind_candle_morning_star(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bmSpike", "ind_candle_bullish_marubozu(bmO, bmH, bmL, bmC, bmV, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bmLowVol", "ind_candle_bullish_marubozu(bmO, bmH, bmL, bmC, bmLV, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hmTrig", "ind_candle_hammer(hmO, hmH, hmL, hmC, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("cdZero", "ind_candle_cross_doji(zero, zero, zero, zero, -99)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> results = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, items, CalculatorLimits.Default);

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(new[] { -99m }, results[i].ArrayValues!.ToArray());
        }

        Assert.Equal(-99m, results[5].ArrayValues![19]);
        Assert.Equal(1m, results[5].ArrayValues![20]);
        Assert.Equal(0m, results[5].ArrayValues![21]);
        Assert.Equal(0m, results[6].ArrayValues![20]);

        Assert.Equal(-99m, results[7].ArrayValues![19]);
        Assert.Equal(1m, results[7].ArrayValues![20]);
        Assert.Equal(-99m, results[8].ArrayValues![19]);
        Assert.Equal(0m, results[8].ArrayValues![24]);
    }

    [Fact]
    public void Wave7A4AndWave7B1BoundaryAndPrefixCausalityRulesAreEnforced()
    {
        // Swing-heavy synthetic OHLC bars designed to trigger BOS, CHoCH, HH/HL, LL/LH, Granville Buy/Sell across bars [0..119].
        const int n = 120;
        var swO = new decimal[n];
        var swH = new decimal[n];
        var swL = new decimal[n];
        var swC = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            decimal anchor = i switch
            {
                < 10 => 100m - i * 1.5m,
                < 25 => 85m + (i - 10) * 2.0m,
                < 40 => 115m - (i - 25) * 1.2m,
                < 58 => 97m + (i - 40) * 2.2m,
                < 74 => 136.6m - (i - 58) * 3.0m,
                < 90 => 88.6m + (i - 74) * 1.2m,
                < 105 => 107.8m - (i - 90) * 2.5m,
                _ => 70.3m + (i - 105) * 2.0m,
            };
            decimal prev = i == 0 ? 100m : swC[i - 1];
            swO[i] = prev;
            swC[i] = anchor;
            swH[i] = Math.Max(prev, anchor) + 1.2m;
            swL[i] = Math.Max(1m, Math.Min(prev, anchor) - 1.2m);
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["o"] = swO,
            ["h"] = swH,
            ["l"] = swL,
            ["c"] = swC,
        };

        // 1) N=1 returns [fill] cleanly for W7A-4 and all 6 W7B-1 functions; CandleThreeWhiteSoldiers honors MinBars=63.
        var oneItems = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("pierceOne", "ind_candle_piercing_line(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("twsOne", "ind_candle_three_white_soldiers(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("rtmOne", "ind_candle_rising_three_methods(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("gbOne", "ind_granville_buy_signal(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("gsOne", "ind_granville_sell_signal(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bosOne", "ind_market_structure_bos(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("chochOne", "ind_market_structure_choch(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hhhlOne", "ind_market_structure_hh_hl(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("lllhOne", "ind_market_structure_ll_lh(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("twsFull", "ind_candle_three_white_soldiers(o, h, l, c, -99)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> oneRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, oneItems, CalculatorLimits.Default);
        for (int i = 0; i < 9; i++)
        {
            Assert.True(oneRes[i].IsOk, oneItems[i].Expression);
            Assert.Equal(new[] { -99m }, oneRes[i].ArrayValues!.ToArray());
        }

        Assert.Equal(-99m, oneRes[9].ArrayValues![61]);
        Assert.NotEqual(-99m, oneRes[9].ArrayValues![62]);

        // 2) Q-C9 dedicated DSL prefix-causality verification across all 6 W7B-1 algorithmic PatternFlags:
        // ind_*(bars[0..k]) == ind_*(bars[0..n])[0..k] for multiple prefix cuts k on swing-heavy synthetic data.
        var w7bExprs = new (string Name, string Expr, bool RequireNonZero)[]
        {
            ("gbMain", "ind_granville_buy_signal(o, h, l, c, -99, 10, 3, 0)", true),
            ("gbCode", "ind_granville_buy_signal(o, h, l, c, -99, 10, 3, 1)", true),
            ("gsCode", "ind_granville_sell_signal(o, h, l, c, -99, 10, 3, 1)", true),
            ("bosDir", "ind_market_structure_bos(o, h, l, c, -99, 3.0, 0.5, 1)", true),
            ("chochDir", "ind_market_structure_choch(o, h, l, c, -99, 3.0, 0.5, 1)", true),
            ("hhhlMain", "ind_market_structure_hh_hl(o, h, l, c, -99, 3.0, 0.5, 0.2)", true),
            ("lllhMain", "ind_market_structure_ll_lh(o, h, l, c, -99, 3.0, 0.5, 0.2)", true),
        };

        var fullItems = w7bExprs.Select(e => new ExpressionCalculator.CalculatorBatchItem(e.Name, e.Expr)).ToArray();
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> fullRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, fullItems, CalculatorLimits.Default);
        Assert.All(fullRes, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Code} {r.Error?.Message}"));

        for (int idx = 0; idx < w7bExprs.Length; idx++)
        {
            if (w7bExprs[idx].RequireNonZero)
            {
                Assert.Contains(fullRes[idx].ArrayValues!, v => v != -99m && v != 0m);
            }
        }

        foreach (int k in new[] { 45, 75, 100 })
        {
            var cutArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["o"] = swO[..k],
                ["h"] = swH[..k],
                ["l"] = swL[..k],
                ["c"] = swC[..k],
            };
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> cutRes = ExpressionCalculator.EvaluateBatch(NoScalars, cutArrays, fullItems, CalculatorLimits.Default);
            for (int idx = 0; idx < w7bExprs.Length; idx++)
            {
                Assert.True(cutRes[idx].IsOk, $"{w7bExprs[idx].Name} cut {k}");
                decimal[] expectedPrefix = fullRes[idx].ArrayValues!.Take(k).ToArray();
                Assert.Equal(expectedPrefix, cutRes[idx].ArrayValues!.ToArray());
            }
        }
    }

    [Fact]
    public void Wave7B2AndWave7B3BoundaryAndPrefixCausalityRulesAreEnforced()
    {
        const int n = 120;
        var swO = new decimal[n];
        var swH = new decimal[n];
        var swL = new decimal[n];
        var swC = new decimal[n];
        var swV = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            decimal anchor = i switch
            {
                < 10 => 100m - i * 1.5m,
                < 25 => 85m + (i - 10) * 2.0m,
                < 40 => 115m - (i - 25) * 1.2m,
                < 58 => 97m + (i - 40) * 2.2m,
                < 74 => 136.6m - (i - 58) * 3.0m,
                < 90 => 88.6m + (i - 74) * 1.2m,
                < 105 => 107.8m - (i - 90) * 2.5m,
                _ => 70.3m + (i - 105) * 2.0m,
            };
            decimal prev = i == 0 ? 100m : swC[i - 1];
            swO[i] = prev;
            swC[i] = anchor;
            decimal wickBoost = (i % 11 == 3) ? 2.5m : 0.35m;
            swH[i] = Math.Max(prev, anchor) + wickBoost;
            swL[i] = i == 74 ? 83.5m : Math.Max(1m, Math.Min(prev, anchor) - wickBoost);
            swV[i] = 1000m + ((i % 5 == 0) ? 900m : (i % 3) * 150m);
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["o"] = swO,
            ["h"] = swH,
            ["l"] = swL,
            ["c"] = swC,
            ["v"] = swV,
        };

        // 1) N=1 returns [fill] cleanly for all 10 W7B-2 & W7B-3 functions.
        var oneItems = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("dtbOne", "ind_pattern_double_top_bottom(one, one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("flagOne", "ind_pattern_flag(one, one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hsOne", "ind_pattern_head_and_shoulders(one, one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ewcOne", "ind_elliott_wave_corrective(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ewiOne", "ind_elliott_wave_impulse(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hbatOne", "ind_harmonic_bat(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hbutOne", "ind_harmonic_butterfly(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hgarOne", "ind_harmonic_gartley(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("mssOne", "ind_smc_market_structure_shift(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("swpOne", "ind_smc_liquidity_sweep(one, one, one, one, -99)"),
        };

        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> oneRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, oneItems, CalculatorLimits.Default);
        for (int i = 0; i < oneItems.Length; i++)
        {
            Assert.True(oneRes[i].IsOk, $"{oneItems[i].Name}: {oneRes[i].Error?.Code} {oneRes[i].Error?.Message}");
            Assert.Equal(new[] { -99m }, oneRes[i].ArrayValues!.ToArray());
        }

        // 2) Warmup MinBars transitions on full series (Formations=60, Flag=35, Elliott/Harmonic=40, SMC=21).
        var warmupItems = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("dtbFull", "ind_pattern_double_top_bottom(o, h, l, c, v, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("flagFull", "ind_pattern_flag(o, h, l, c, v, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hsFull", "ind_pattern_head_and_shoulders(o, h, l, c, v, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ewiFull", "ind_elliott_wave_impulse(o, h, l, c, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("hgarFull", "ind_harmonic_gartley(o, h, l, c, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("mssFull", "ind_smc_market_structure_shift(o, h, l, c, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("swpFull", "ind_smc_liquidity_sweep(o, h, l, c, -99)"),
        };
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> warmupRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, warmupItems, CalculatorLimits.Default);
        Assert.All(warmupRes, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Code} {r.Error?.Message}"));
        Assert.Equal(-99m, warmupRes[0].ArrayValues![58]); Assert.NotEqual(-99m, warmupRes[0].ArrayValues![59]);
        Assert.Equal(-99m, warmupRes[1].ArrayValues![33]); Assert.NotEqual(-99m, warmupRes[1].ArrayValues![34]);
        Assert.Equal(-99m, warmupRes[2].ArrayValues![58]); Assert.NotEqual(-99m, warmupRes[2].ArrayValues![59]);
        Assert.Equal(-99m, warmupRes[3].ArrayValues![38]); Assert.NotEqual(-99m, warmupRes[3].ArrayValues![39]);
        Assert.Equal(-99m, warmupRes[4].ArrayValues![38]); Assert.NotEqual(-99m, warmupRes[4].ArrayValues![39]);
        Assert.Equal(-99m, warmupRes[5].ArrayValues![19]); Assert.NotEqual(-99m, warmupRes[5].ArrayValues![20]);
        Assert.Equal(-99m, warmupRes[6].ArrayValues![19]); Assert.NotEqual(-99m, warmupRes[6].ArrayValues![20]);

        // 3) Volume validation for volume-reading formation rows (negative and fractional volume rejected before budget).
        var badVolArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["o"] = new[] { 10m },
            ["h"] = new[] { 12m },
            ["l"] = new[] { 9m },
            ["c"] = new[] { 11m },
            ["negV"] = new[] { -1m },
            ["fracV"] = new[] { 10.5m },
        };
        foreach (string fn in new[] { "ind_pattern_double_top_bottom", "ind_pattern_flag", "ind_pattern_head_and_shoulders" })
        {
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> badRes = ExpressionCalculator.EvaluateBatch(
                NoScalars,
                badVolArrays,
                new[]
                {
                    new ExpressionCalculator.CalculatorBatchItem("neg", $"{fn}(o, h, l, c, negV, -99)"),
                    new ExpressionCalculator.CalculatorBatchItem("frac", $"{fn}(o, h, l, c, fracV, -99)"),
                },
                CalculatorLimits.Default);
            Assert.Equal(CalculatorErrorCode.DomainError, badRes[0].Error!.Code);
            Assert.Equal(CalculatorErrorCode.DomainError, badRes[1].Error!.Code);
        }

        // 4) Q-C9 dedicated DSL prefix-causality verification across all 10 W7B-2 & W7B-3 functions:
        // ind_*(bars[0..k]) == ind_*(bars[0..n])[0..k] for multiple prefix cuts k (evaluated in two arena-safe groups).
        var groupA = new (string Name, string Expr, bool RequireNonZero)[]
        {
            ("dtbDir", "ind_pattern_double_top_bottom(o, h, l, c, v, -99, 2.0, 1)", false),
            ("flagDir", "ind_pattern_flag(o, h, l, c, v, -99, 4.0, 1)", false),
            ("hsDir", "ind_pattern_head_and_shoulders(o, h, l, c, v, -99, 2.0, 1)", false),
            ("ewcDir", "ind_elliott_wave_corrective(o, h, l, c, -99, 2.0, 0.5, 1)", false),
            ("ewiDir", "ind_elliott_wave_impulse(o, h, l, c, -99, 2.0, 0.5, 1)", false),
        };
        var groupB = new (string Name, string Expr, bool RequireNonZero)[]
        {
            ("hbatDir", "ind_harmonic_bat(o, h, l, c, -99, 1.5, 0.25, 1)", false),
            ("hbutDir", "ind_harmonic_butterfly(o, h, l, c, -99, 1.5, 0.25, 1)", false),
            ("hgarDir", "ind_harmonic_gartley(o, h, l, c, -99, 1.5, 0.25, 1)", false),
            ("mssDir", "ind_smc_market_structure_shift(o, h, l, c, -99, 2.0, 0.5, 1)", true),
            ("swpDir", "ind_smc_liquidity_sweep(o, h, l, c, -99, 2.0, 2, 1)", true),
        };

        foreach ((string Name, string Expr, bool RequireNonZero)[] group in new[] { groupA, groupB })
        {
            var fullItems = group.Select(e => new ExpressionCalculator.CalculatorBatchItem(e.Name, e.Expr)).ToArray();
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> fullRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, fullItems, CalculatorLimits.Default);
            Assert.All(fullRes, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Code} {r.Error?.Message}"));

            for (int idx = 0; idx < group.Length; idx++)
            {
                if (group[idx].RequireNonZero)
                {
                    Assert.True(fullRes[idx].ArrayValues!.Any(v => v != -99m && v != 0m), $"{group[idx].Name} yielded no non-zero signal.");
                }
            }

            foreach (int k in new[] { 45, 75, 100 })
            {
                var cutArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
                {
                    ["o"] = swO[..k],
                    ["h"] = swH[..k],
                    ["l"] = swL[..k],
                    ["c"] = swC[..k],
                    ["v"] = swV[..k],
                };
                IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> cutRes = ExpressionCalculator.EvaluateBatch(NoScalars, cutArrays, fullItems, CalculatorLimits.Default);
                for (int idx = 0; idx < group.Length; idx++)
                {
                    Assert.True(cutRes[idx].IsOk, $"{group[idx].Name} cut {k}");
                    decimal[] expectedPrefix = fullRes[idx].ArrayValues!.Take(k).ToArray();
                    Assert.Equal(expectedPrefix, cutRes[idx].ArrayValues!.ToArray());
                }
            }
        }
    }

    [Fact]
    public void Wave7B4BoundaryAndPrefixCausalityRulesAreEnforced()
    {
        const int n = 120;
        var swO = new decimal[n];
        var swH = new decimal[n];
        var swL = new decimal[n];
        var swC = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            decimal anchor = i switch
            {
                < 10 => 100m - i * 1.5m,
                < 25 => 85m + (i - 10) * 2.0m,
                < 33 => 115m - (i - 25) * 1.2m,
                33 => 110.0m,
                34 => 118.0m,
                35 => 121.0m,
                36 => 111.5m,
                37 => 104.0m,
                38 => 112.0m,
                39 => 103.0m,
                < 58 => 97m + (i - 40) * 2.2m,
                < 74 => 136.6m - (i - 58) * 3.0m,
                < 90 => 88.6m + (i - 74) * 1.2m,
                < 105 => 107.8m - (i - 90) * 2.5m,
                _ => 70.3m + (i - 105) * 2.0m,
            };
            decimal prev = i == 0 ? 100m : swC[i - 1];
            swO[i] = prev;
            swC[i] = anchor;
            decimal wickBoost = (i % 11 == 3) ? 2.5m : 0.35m;
            swH[i] = Math.Max(prev, anchor) + wickBoost;
            swL[i] = Math.Max(1m, Math.Min(prev, anchor) - wickBoost);

            // Inject a clean bullish 3-bar FVG at [33..35], partial touch at 36, inversion at 37, and IFVG retest at 38.
            if (i == 33)
            {
                swH[i] = 110.5m;
            }
            else if (i == 34)
            {
                swO[i] = 111.0m;
                swC[i] = 118.0m;
                swH[i] = 118.3m;
                swL[i] = 110.8m;
            }
            else if (i == 35)
            {
                swO[i] = 117.5m;
                swC[i] = 121.0m;
                swH[i] = 121.5m;
                swL[i] = 114.0m; // Gap between H[33]=110.5 and L[35]=114.0
            }
            else if (i == 36)
            {
                swO[i] = 119.0m;
                swC[i] = 115.0m;
                swH[i] = 119.5m;
                swL[i] = 112.0m; // Touches FVG
            }
            else if (i == 37)
            {
                swO[i] = 114.5m;
                swC[i] = 104.0m; // Closes below H[33]=110.5 -> triggers Bearish IFVG
                swH[i] = 115.0m;
                swL[i] = 103.5m;
            }
            else if (i == 38)
            {
                swO[i] = 105.0m;
                swC[i] = 108.0m; // Retests inverted zone [110.5, 114.0] while staying <= 114.0
                swH[i] = 112.5m;
                swL[i] = 104.5m;
            }
        }

        var arrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
        {
            ["one"] = new[] { 100m },
            ["o"] = swO,
            ["h"] = swH,
            ["l"] = swL,
            ["c"] = swC,
        };

        // 1) N=1 returns [fill] cleanly and N=120 enforces MinBars=21 across all 4 W7B-4 functions.
        var oneItems = new[]
        {
            new ExpressionCalculator.CalculatorBatchItem("obOne", "ind_smc_order_block(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("bbOne", "ind_smc_breaker_block(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("fvgOne", "ind_smc_fair_value_gap(one, one, one, one, -99)"),
            new ExpressionCalculator.CalculatorBatchItem("ifvgOne", "ind_smc_inversion_fvg(one, one, one, one, -99)"),
        };
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> oneRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, oneItems, CalculatorLimits.Default);
        for (int i = 0; i < oneItems.Length; i++)
        {
            Assert.True(oneRes[i].IsOk, $"{oneItems[i].Name}: {oneRes[i].Error?.Code} {oneRes[i].Error?.Message}");
            Assert.Equal(new[] { -99m }, oneRes[i].ArrayValues!.ToArray());
        }

        // 2) Q-C9 dedicated DSL prefix-causality verification across all 4 W7B-4 functions (both default and alternate signal modes).
        var w7b4Exprs = new (string Name, string Expr, bool RequireNonZero)[]
        {
            ("obCreate", "ind_smc_order_block(o, h, l, c, -99, 5.0, 1, 1)", true),
            ("obTouch", "ind_smc_order_block(o, h, l, c, -99, 5.0, 0, 1)", false),
            ("bbFlip", "ind_smc_breaker_block(o, h, l, c, -99, 5.0, 1, 1)", false),
            ("bbTouch", "ind_smc_breaker_block(o, h, l, c, -99, 5.0, 0, 1)", false),
            ("fvgCreate", "ind_smc_fair_value_gap(o, h, l, c, -99, 0.20, 0, 1)", true),
            ("fvgTouch", "ind_smc_fair_value_gap(o, h, l, c, -99, 0.20, 1, 1)", true),
            ("ifvgInvert", "ind_smc_inversion_fvg(o, h, l, c, -99, 0.20, 0, 1)", true),
            ("ifvgRetest", "ind_smc_inversion_fvg(o, h, l, c, -99, 0.20, 1, 1)", true),
        };

        var fullItems = w7b4Exprs.Select(e => new ExpressionCalculator.CalculatorBatchItem(e.Name, e.Expr)).ToArray();
        IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> fullRes = ExpressionCalculator.EvaluateBatch(NoScalars, arrays, fullItems, CalculatorLimits.Default);
        Assert.All(fullRes, r => Assert.True(r.IsOk, $"{r.Name}: {r.Error?.Code} {r.Error?.Message}"));

        for (int idx = 0; idx < w7b4Exprs.Length; idx++)
        {
            Assert.Equal(-99m, fullRes[idx].ArrayValues![19]);
            Assert.NotEqual(-99m, fullRes[idx].ArrayValues![20]);
            if (w7b4Exprs[idx].RequireNonZero)
            {
                Assert.True(fullRes[idx].ArrayValues!.Any(v => v != -99m && v != 0m), $"{w7b4Exprs[idx].Name} yielded no non-zero signal.");
            }
        }

        foreach (int k in new[] { 45, 75, 100 })
        {
            var cutArrays = new Dictionary<string, IReadOnlyList<decimal>>(StringComparer.Ordinal)
            {
                ["o"] = swO[..k],
                ["h"] = swH[..k],
                ["l"] = swL[..k],
                ["c"] = swC[..k],
            };
            IReadOnlyList<ExpressionCalculator.CalculatorBatchResult> cutRes = ExpressionCalculator.EvaluateBatch(NoScalars, cutArrays, fullItems, CalculatorLimits.Default);
            for (int idx = 0; idx < w7b4Exprs.Length; idx++)
            {
                Assert.True(cutRes[idx].IsOk, $"{w7b4Exprs[idx].Name} cut {k}");
                decimal[] expectedPrefix = fullRes[idx].ArrayValues!.Take(k).ToArray();
                Assert.Equal(expectedPrefix, cutRes[idx].ArrayValues!.ToArray());
            }
        }
    }
}
