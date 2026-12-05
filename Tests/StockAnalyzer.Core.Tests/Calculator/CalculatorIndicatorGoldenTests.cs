#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using StockAnalyzer.Core.Calculator;
using static StockAnalyzer.Core.Tests.Calculator.CalculatorIndicatorTestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// The cataloged <c>ind_*</c> rows against an independent reference: <c>Assets/IndicatorGolden/compute_indicator_golden.py</c> (Python,
/// standard library only, written from the documented formulas, no StockAnalyzer code). The JSON is committed; regenerate it with the
/// script. A difference beyond the tolerances is a finding to report, never a reason to widen a tolerance silently.
/// </summary>
public sealed class CalculatorIndicatorGoldenTests
{
    /// <summary>Absolute tolerance of every pure-decimal series (all rows, and the Bollinger Bands middle band).</summary>
    private const decimal PureDecimalAbsoluteTolerance = 1e-18m;

    /// <summary>
    /// Relative tolerance of rows whose engine narrows a binary64 transcendental or reciprocal kernel via
    /// <c>ToDecimalOrNull</c> / <c>NarrowDouble</c>, keeping ~15 significant digits.
    /// </summary>
    private const decimal Binary64RelativeTolerance = 1e-12m;

    /// <summary>
    /// Tier 2 tolerance (Q-C8) for Nelder-Mead QMLE engines (<c>garch11</c> and converged <c>egarch</c>) where
    /// <c>FunctionTolerance=1e-10</c> / <c>ParameterTolerance=1e-8</c> limit cross-runtime exactness below 1e-12.
    /// </summary>
    private const decimal Tier2ConvergedQmleTolerance = 1e-6m;

    /// <summary>
    /// Tier 2 scale bounds (Q-C8) for unconverged 5D Nelder-Mead QMLE (<c>egarch</c> <c>MaxIterations=1000</c> default)
    /// where 1-2 ULP CRT differences diverge simplex paths: exact initial warm-up fill masks, positivity, and same-scale
    /// volatility [0.2x, 5.0x] vs Python reference (bit-exact bridge vs engine parity is verified in <see cref="CalculatorIndicatorBindingCatalogTests"/>).
    /// </summary>
    private const decimal Tier2UnconvergedMinScale = 0.2m;
    private const decimal Tier2UnconvergedMaxScale = 5.0m;

    /// <summary>Number of last bars the generator uses for the "after convergence" statistic of the convention record.</summary>
    private const int GoldenTailWindow = 100;

    private const string BollingerRowId = "bb";
    private const string GoldenFileName = "indicator_golden_cases.json";

    private static readonly Lazy<GoldenDocument> Document = new(LoadDocument);

    public static IEnumerable<object[]> CaseOutputs()
    {
        foreach (GoldenCase golden in Document.Value.Cases)
        {
            for (int output = 0; output < golden.Outputs.Length; output++)
            {
                yield return new object[] { golden.Row, golden.Label, golden.BarCount, output };
            }
        }
    }

    [Theory]
    [MemberData(nameof(CaseOutputs))]
    public void TheBridgeMatchesTheIndependentReference(string rowId, string label, int barCount, int outputIndex)
    {
        GoldenDocument document = Document.Value;
        GoldenCase golden = document.Cases.Single(c => c.Row == rowId && c.Label == label && c.BarCount == barCount);
        GoldenInputs inputs = document.Datasets[barCount];
        DslIndicatorBinding row = CalculatorIndicatorTestSupport.Row(rowId);
        var bars = new IndicatorTestBars(inputs.Open, inputs.High, inputs.Low, inputs.Close, inputs.Volume);

        decimal[] actual = CalculatorIndicatorTestSupport.RunBridge(row, bars, golden.Parameters, outputIndex, DistinctiveFill);

        string?[] expected = golden.Outputs[outputIndex];
        Assert.Equal(barCount, actual.Length);
        Assert.Equal(barCount, expected.Length);
        bool relative = (rowId == BollingerRowId && outputIndex > 0)
            || rowId is "geometric_ma" or "harmonic_ma" or "fdi" or "band_width" or "bollinger_bands_ratio"
                or "bipower_variation" or "biweight_ma" or "historical_volatility" or "huber_ma"
                or "ulcer_index" or "vama" or "variance_ratio" or "zscore"
                or "mesa" or "polar_cycle_angular_frequency" or "polar_phase" or "rvi_volatility"
                or "choppiness_index" or "fisher_transform" or "frama" or "polar_amplitude_ratio"
                or "garman_klass_volatility" or "rogers_satchell_volatility" or "yang_zhang_volatility"
                or "alma" or "bsma" or "clothoid_moving_average" or "clothoid_oscillator"
                or "jma" or "kurtosis" or "skewness" or "skewness_kurtosis" or "standard_deviation"
                or "cornish_fisher_var" or "downside_deviation" or "parkinson_volatility" or "rolling_sharpe"
                or "hilbert_sine" or "hilbert_transform" or "hilbert_trendline"
                or "fft_cycle" or "fft_trend_filter" or "fourier_transform"
                or "ifft_band_pass_filter" or "ifft_instantaneous_amplitude" or "ifft_instantaneous_phase"
                or "ssa" or "ssa_cycle" or "ssa_entropy" or "ssa_residual_band" or "ssa_snr"
                or "adaptive_rsi" or "autocorrelation" or "hilbert_trend_mode" or "pacf"
                or "ssa_anomaly" or "ssa_squeeze"
                or "adf_stationarity" or "entropy" or "hurst_exponent"
                or "jarque_bera" or "kpss_stationarity" or "ljung_box_q"
                or "kl_divergence" or "ks_two_sample_test" or "mann_whitney_u_test"
                or "one_sample_t_test" or "two_sample_t_test" or "frechet_oscillator" or "structural_dtw"
                or "arima" or "bocpd" or "har_rv" or "hidden_markov_model"
                or "nonlinear_regression" or "polynomial_regression";
        bool tier2ConvergedQmle = rowId == "garch11" || (rowId == "egarch" && label == "non-default");
        bool tier2EgarchDefault = rowId == "egarch" && label == "default";
        int egarchDefaultPostWarmupValid = 0;
        int egarchDefaultNullMismatch = 0;
        for (int i = 0; i < barCount; i++)
        {
            if (tier2EgarchDefault)
            {
                if (i <= 250)
                {
                    Assert.True(actual[i] == DistinctiveFill, $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected warm-up (fill) but was {actual[i]}.");
                    continue;
                }

                if (expected[i] is null && actual[i] == DistinctiveFill)
                {
                    continue;
                }

                if (expected[i] is null || actual[i] == DistinctiveFill)
                {
                    egarchDefaultNullMismatch++;
                    Assert.True(
                        egarchDefaultNullMismatch <= 2,
                        $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: post-warmup null/value mismatch exceeded bound ({egarchDefaultNullMismatch}).");
                    continue;
                }

                egarchDefaultPostWarmupValid++;
                decimal wantEgarch = decimal.Parse(expected[i]!, NumberStyles.Float, CultureInfo.InvariantCulture);
                Assert.True(actual[i] > 0m && wantEgarch > 0m, $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: volatility must be positive.");
                decimal scale = actual[i] / wantEgarch;
                Assert.True(
                    scale >= Tier2UnconvergedMinScale && scale <= Tier2UnconvergedMaxScale,
                    $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected {wantEgarch} within [{Tier2UnconvergedMinScale}x, {Tier2UnconvergedMaxScale}x] but was {actual[i]} (ratio {scale}).");
                continue;
            }

            if (expected[i] is null)
            {
                Assert.True(actual[i] == DistinctiveFill, $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected warm-up (fill) but was {actual[i]}.");
                continue;
            }

            decimal want = decimal.Parse(expected[i]!, NumberStyles.Float, CultureInfo.InvariantCulture);
            if (tier2ConvergedQmle)
            {
                Assert.True(actual[i] != DistinctiveFill, $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected value ({want}) but got fill.");
                decimal convergedAllowed = Tier2ConvergedQmleTolerance * Math.Max(1m, Math.Abs(want));
                decimal convergedDiff = Math.Abs(actual[i] - want);
                Assert.True(
                    convergedDiff <= convergedAllowed,
                    $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected {want} but was {actual[i]} (difference {convergedDiff}, allowed {convergedAllowed}).");
                continue;
            }

            decimal allowed = relative ? Binary64RelativeTolerance * Math.Max(1m, Math.Abs(want)) : PureDecimalAbsoluteTolerance;
            decimal difference = Math.Abs(actual[i] - want);
            Assert.True(
                difference <= allowed,
                $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected {want} but was {actual[i]} (difference {difference}, allowed {allowed}).");
        }

        if (tier2EgarchDefault && barCount > 251)
        {
            Assert.True(
                egarchDefaultPostWarmupValid >= barCount - 253,
                $"{rowId}[{outputIndex}] {label} n={barCount}: expected at least {barCount - 253} valid post-warmup values, got {egarchDefaultPostWarmupValid}.");
        }
    }

    [Fact]
    public void EveryRowAndOutputOfTheCatalogueHasGoldenCases()
    {
        foreach (DslIndicatorBinding row in DslIndicatorBindingCatalog.Rows)
        {
            GoldenCase[] cases = Document.Value.Cases.Where(c => c.Row == row.Id).ToArray();
            Assert.True(cases.Any(c => c.Label == "default"), $"{row.FunctionName} has no default-parameter golden case.");
            Assert.True(row.Parameters.Count == 0 || cases.Any(c => c.Label == "non-default"), $"{row.FunctionName} has no non-default golden case.");
            Assert.All(cases, c => Assert.Equal(row.Outputs.Count, c.Outputs.Length));
        }
    }

    [Fact]
    public void TheConventionRecordIsPresentForTheRowsWithADocumentedConventionDifference()
    {
        GoldenDocument document = Document.Value;
        Assert.Equal(GoldenTailWindow, document.TailWindow);
        foreach (string output in new[] { "Main", "PlusDI", "MinusDI" })
        {
            Assert.Contains(document.ConventionRecord, entry => entry.Row == "adx" && entry.Output == output && entry.Kind == "converging");
        }

        Assert.Contains(document.ConventionRecord, entry => entry.Row == "atr" && entry.Kind == "converging");
        Assert.Contains(document.ConventionRecord, entry => entry.Row == "natr" && entry.Kind == "converging");
        Assert.Contains(document.ConventionRecord, entry => entry.Row == "obv" && entry.Kind == "constant-offset");
    }

    private static GoldenDocument LoadDocument()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Assets", "IndicatorGolden", GoldenFileName);
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = json.RootElement;

        var datasets = new Dictionary<int, GoldenInputs>();
        foreach (JsonProperty dataset in root.GetProperty("datasets").EnumerateObject())
        {
            datasets[int.Parse(dataset.Name, CultureInfo.InvariantCulture)] = new GoldenInputs(
                Decimals(dataset.Value.GetProperty("open")),
                Decimals(dataset.Value.GetProperty("close")),
                Decimals(dataset.Value.GetProperty("high")),
                Decimals(dataset.Value.GetProperty("low")),
                Decimals(dataset.Value.GetProperty("volume")));
        }

        var cases = new List<GoldenCase>();
        foreach (JsonElement item in root.GetProperty("cases").EnumerateArray())
        {
            cases.Add(new GoldenCase(
                item.GetProperty("row").GetString()!,
                item.GetProperty("label").GetString()!,
                item.GetProperty("barCount").GetInt32(),
                Decimals(item.GetProperty("parameters")),
                item.GetProperty("outputs").EnumerateArray()
                    .Select(series => series.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? null : v.GetString()).ToArray())
                    .ToArray()));
        }

        var record = root.GetProperty("conventionRecord").EnumerateArray()
            .Select(e => new ConventionEntry(e.GetProperty("row").GetString()!, e.GetProperty("output").GetString()!, e.GetProperty("kind").GetString()!))
            .ToArray();
        return new GoldenDocument(root.GetProperty("tailWindow").GetInt32(), datasets, cases.ToArray(), record);
    }

    private static decimal[] Decimals(JsonElement array)
        => array.EnumerateArray().Select(v => decimal.Parse(v.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();

    private sealed record GoldenInputs(decimal[] Open, decimal[] Close, decimal[] High, decimal[] Low, decimal[] Volume);

    private sealed record GoldenCase(string Row, string Label, int BarCount, decimal[] Parameters, string?[][] Outputs);

    private sealed record ConventionEntry(string Row, string Output, string Kind);

    private sealed record GoldenDocument(
        int TailWindow,
        Dictionary<int, GoldenInputs> Datasets,
        GoldenCase[] Cases,
        ConventionEntry[] ConventionRecord);
}
