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
/// The nine <c>ind_*</c> rows against an independent reference: <c>Assets/IndicatorGolden/compute_indicator_golden.py</c> (Python,
/// standard library only, written from the documented formulas, no StockAnalyzer code). The JSON is committed; regenerate it with the
/// script. A difference beyond the tolerances is a finding to report, never a reason to widen a tolerance silently.
/// </summary>
public sealed class CalculatorIndicatorGoldenTests
{
    /// <summary>Absolute tolerance of every pure-decimal series (all rows, and the Bollinger Bands middle band).</summary>
    private const decimal PureDecimalAbsoluteTolerance = 1e-18m;

    /// <summary>
    /// Relative tolerance of the Bollinger upper/lower bands: the engine takes the square root through <c>double</c> and a raw
    /// <c>(decimal)</c> cast, which keeps about 15 significant digits.
    /// </summary>
    private const decimal BollingerBandsRelativeTolerance = 1e-12m;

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
        var bars = new IndicatorTestBars(inputs.Close, inputs.High, inputs.Low, inputs.Close, inputs.Volume);

        decimal[] actual = CalculatorIndicatorTestSupport.RunBridge(row, bars, golden.Parameters, outputIndex, DistinctiveFill);

        string?[] expected = golden.Outputs[outputIndex];
        Assert.Equal(barCount, actual.Length);
        Assert.Equal(barCount, expected.Length);
        bool relative = rowId == BollingerRowId && outputIndex > 0;
        for (int i = 0; i < barCount; i++)
        {
            if (expected[i] is null)
            {
                Assert.True(actual[i] == DistinctiveFill, $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected warm-up (fill) but was {actual[i]}.");
                continue;
            }

            decimal want = decimal.Parse(expected[i]!, NumberStyles.Float, CultureInfo.InvariantCulture);
            decimal allowed = relative ? BollingerBandsRelativeTolerance * Math.Max(1m, Math.Abs(want)) : PureDecimalAbsoluteTolerance;
            decimal difference = Math.Abs(actual[i] - want);
            Assert.True(
                difference <= allowed,
                $"{rowId}[{outputIndex}] {label} n={barCount} bar {i}: expected {want} but was {actual[i]} (difference {difference}, allowed {allowed}).");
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

    private sealed record GoldenInputs(decimal[] Close, decimal[] High, decimal[] Low, decimal[] Volume);

    private sealed record GoldenCase(string Row, string Label, int BarCount, decimal[] Parameters, string?[][] Outputs);

    private sealed record ConventionEntry(string Row, string Output, string Kind);

    private sealed record GoldenDocument(
        int TailWindow,
        Dictionary<int, GoldenInputs> Datasets,
        GoldenCase[] Cases,
        ConventionEntry[] ConventionRecord);
}
