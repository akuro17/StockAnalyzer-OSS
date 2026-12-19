#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests;

/// <summary>
/// Independent, test-only interpretation of Hilbert compatibility reference v1,
/// docs/SKILL/formula_code_reference_policy.md resources 104-106 (IR01).
/// Expected values never call the production Hilbert engine, indicator, or a wrapper.
/// Literal constants and separate state are intentional: sharing production recurrence
/// code or mutable defaults would defeat this specification-parity check.
/// </summary>
public sealed class CoreHilbertTransformSpecificationParityTests
{
    private const int Warmup = 50;
    private const decimal Epsilon = 0.0000000001m;
    private const string ReferenceVersion = "Hilbert-Main-IQ-v1";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private readonly ITestOutputHelper _output;

    public CoreHilbertTransformSpecificationParityTests(ITestOutputHelper output) => _output = output;

    // Frozen decimal samples, not runtime sin() results or output copied from the product.
    private static readonly decimal[] Cycle20 = Parse(
        "0 3.09016994374947 5.87785252292473 8.09016994374947 9.51056516295154 10 " +
        "9.51056516295154 8.09016994374947 5.87785252292473 3.09016994374947 " +
        "0 -3.09016994374947 -5.87785252292473 -8.09016994374947 -9.51056516295154 -10 " +
        "-9.51056516295154 -8.09016994374947 -5.87785252292473 -3.09016994374947");
    private static readonly decimal[] Cycle12 = Parse("0 5 8.66025403784439 10 8.66025403784439 5 0 -5 -8.66025403784439 -10 -8.66025403784439 -5");

    private sealed record Settings(int Seed = 14, int Min = 6, int Max = 50,
        decimal Beta = 0.1m, decimal Delta = 3.0m,
        HilbertDetrendMode Mode = HilbertDetrendMode.FirDetrender);

    // A fresh frame belongs to one segment, not to the production scratch-buffer layout.
    private sealed record Frame(decimal Smooth, decimal Detrender, decimal Delayed,
        decimal QuadratureFir, decimal I, decimal Q, decimal Re, decimal Im,
        decimal SmoothedRe, decimal SmoothedIm, decimal Raw, decimal Period, decimal Main);

    private sealed record Reference(decimal?[] Main, decimal?[] I, decimal?[] Q, Frame?[] Trace);

    public static IEnumerable<object[]> FixtureCases()
    {
        string[] names = { "empty", "one", "49", "50", "51", "constant", "zero", "cycle20",
            "cycle12", "offset", "scaled", "trend", "gap49", "gap50", "gap75", "all-null",
            "lower-bound", "upper-bound", "seed-low", "seed-high", "delta-zero", "delta-negative",
            "beta-one", "beta-small", "minimum-cutoff" };
        foreach (var mode in Enum.GetValues<HilbertDetrendMode>())
        foreach (var name in names)
            yield return new object[] { name, mode };
    }

    [Theory]
    [MemberData(nameof(FixtureCases))]
    public void FrozenFixtures_MatchIndependentReferenceExactly(string name, HilbertDetrendMode mode)
    {
        var (prices, settings) = Fixture(name, mode);
        Reference expected = EvaluateReference(prices, settings);
        CoreHilbertTransformIndicator actual = CreateActual(settings);
        IIndicatorResult result = actual.CalculateSeries(prices);
        Assert.True(result.IsSuccessful, result.ErrorMessage);
        AssertShape(result, prices.Length);
        Compare(name, prices, settings, expected, result);

        if (name is "lower-bound" or "upper-bound")
        {
            decimal bound = name == "lower-bound" ? settings.Min : settings.Max;
            Assert.Contains(expected.Trace, f => f is not null && f.Raw == bound);
        }
    }

    [Theory]
    [InlineData(PriceType.Close)]
    [InlineData(PriceType.Typical)]
    public void CandlePriceSource_UsesSelectedInput_NotHardcodedTypical(PriceType source)
    {
        var (prices, settings) = Fixture("cycle20", HilbertDetrendMode.FirDetrender);
        var candles = prices.Select((p, i) => new CoreCandleData(new DateTime(2024, 1, 1).AddDays(i),
            p!.Value - 1m, p.Value + 1m + i % 5, p.Value - 2m - i % 3, p.Value, 1000L)).ToArray();
        decimal?[] selected = candles.Select(c => (decimal?)(source == PriceType.Close
            ? c.Close : (c.High + c.Low + c.Close) / 3m)).ToArray();
        CoreHilbertTransformIndicator actual = CreateActual(settings);
        actual.PriceSource = source;
        Compare($"candles-{source}", selected, settings, EvaluateReference(selected, settings), actual.Calculate(candles));
    }

    [Theory]
    [InlineData(HilbertDetrendMode.FirDetrender)]
    [InlineData(HilbertDetrendMode.Wma4)]
    [InlineData(HilbertDetrendMode.HighPass)]
    public void DynamicPeriodsIgnored_AndReusedInstanceResetsForNewNonemptyInput(HilbertDetrendMode mode)
    {
        var (prices, settings) = Fixture("gap75", mode);
        var actual = CreateActual(settings);
        actual.CalculateSeries(Fixture("scaled", mode).Prices);
        decimal?[] ignored = prices.Select((_, i) => i % 2 == 0 ? (decimal?)null : 99m).ToArray();
        Compare("ignored-dynamic-and-reuse", prices, settings, EvaluateReference(prices, settings),
            actual.CalculateSeries(prices, ignored));
    }

    [Fact]
    public void PublicEmptyAndNull_ReturnShapesWithoutEngineValidation()
    {
        var actual = CreateActual(new Settings(Min: 50, Max: 6));
        var empty = actual.CalculateSeries(Array.Empty<decimal?>());
        Assert.True(empty.IsSuccessful);
        AssertShape(empty, 0);
        var missing = actual.CalculateSeries(null!);
        Assert.False(missing.IsSuccessful);
        Assert.Equal("Series data is null.", missing.ErrorMessage);
        Assert.Empty(missing.SeriesNamesList);
    }

    [Theory]
    [InlineData(1, 50, "0.1")]
    [InlineData(6, 6, "0.1")]
    [InlineData(50, 6, "0.1")]
    [InlineData(6, 50, "0")]
    [InlineData(6, 50, "1.01")]
    public void InvalidNonemptyFacade_ReturnsFailureWithoutNumericFallback(int min, int max, string beta)
    {
        var actual = CreateActual(new Settings(Min: min, Max: max, Beta: decimal.Parse(beta, Invariant)));
        var result = actual.CalculateSeries(new decimal?[] { 100m });
        Assert.False(result.IsSuccessful);
        Assert.StartsWith("Series calculation error:", result.ErrorMessage);
        Assert.Empty(result.MainValues);
        Assert.Empty(result.SeriesNamesList);
    }

    [Fact]
    public void AllNullInput_DoesNotRunEngineValidation_ButInvalidClampStillFails()
    {
        var result = CreateActual(new Settings(Beta: 0m)).CalculateSeries(new decimal?[] { null, null });
        Assert.True(result.IsSuccessful);
        AssertShape(result, 2);
        Assert.All(result.SeriesNamesList, s => Assert.All(result.GetSeries(s), Assert.Null));
        Assert.False(CreateActual(new Settings(Min: 50, Max: 6))
            .CalculateSeries(new decimal?[] { null }).IsSuccessful);
    }

    [Fact]
    public void ExactComparison_RejectsAChangedValueAndNullMask()
    {
        // Negative control stays inside the test: no production mutation or stale DLL.
        var (prices, settings) = Fixture("cycle20", HilbertDetrendMode.FirDetrender);
        Reference expected = EvaluateReference(prices, settings);
        var changed = (decimal?[])expected.Main.Clone();
        changed[Warmup] += 0.00000000000000000001m;
        Difference numeric = Measure(expected.Main, changed);
        Assert.Equal(Warmup, numeric.FirstMismatch);
        Assert.True(numeric.MaxAbsolute > 0m);
        Assert.Equal(0, numeric.NullDifferences);
        changed = (decimal?[])expected.Main.Clone();
        changed[Warmup] = null;
        Difference mask = Measure(expected.Main, changed);
        Assert.Equal(Warmup, mask.FirstMismatch);
        Assert.Equal(1, mask.NullDifferences);
    }

    private void Compare(string name, decimal?[] prices, Settings settings, Reference expected, IIndicatorResult actual)
    {
        Assert.True(actual.IsSuccessful, actual.ErrorMessage);
        var outputs = new[] { ("Main", expected.Main), ("InPhase", expected.I), ("Quadrature", expected.Q) };
        _output.WriteLine($"REFERENCE={ReferenceVersion}; fixture={name}; inputSHA256={InputHash(prices)}; count={prices.Length}; settings={settings}; runtime={Environment.Version}; priceSource=direct-selected-series");
        foreach (var (series, values) in outputs)
        {
            IReadOnlyList<decimal?> observed = actual.GetSeries(series);
            Difference diff = Measure(values, observed);
            string first = diff.FirstMismatch < 0 ? "none" : diff.FirstMismatch.ToString(Invariant);
            int sample = Array.FindIndex(values, v => v.HasValue);
            _output.WriteLine($"series={series}; compared={values.Length}; nonnull={values.Count(v => v.HasValue)}; firstMismatch={first}; maxAbsoluteDifference={diff.MaxAbsolute.ToString(Invariant)}; nullMaskDifferences={diff.NullDifferences}; sampleBar={sample}; expected={(sample < 0 ? "null" : Format(values[sample]))}; actual={(sample < 0 ? "null" : Format(observed[sample]))}");
            Assert.True(diff.FirstMismatch < 0,
                $"{name}/{settings.Mode}/{series}: first mismatch at bar {first}; maxAbs={diff.MaxAbsolute}; nullMask={diff.NullDifferences}; " +
                (diff.FirstMismatch < 0 ? string.Empty : $"expected={Format(values[diff.FirstMismatch])}; actual={Format(observed[diff.FirstMismatch])}; reference recurrence={expected.Trace[diff.FirstMismatch]}"));
        }
    }

    private sealed record Difference(int FirstMismatch, decimal MaxAbsolute, int NullDifferences);

    private static Difference Measure(IReadOnlyList<decimal?> expected, IReadOnlyList<decimal?> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        int first = -1, nulls = 0;
        decimal max = 0m;
        for (int i = 0; i < expected.Count; i++)
        {
            if (expected[i].HasValue != actual[i].HasValue) nulls++;
            if (expected[i].HasValue && actual[i].HasValue)
                max = Math.Max(max, Math.Abs(expected[i]!.Value - actual[i]!.Value));
            if (first < 0 && expected[i] != actual[i]) first = i;
        }
        return new Difference(first, max, nulls);
    }

    private static void AssertShape(IIndicatorResult result, int count)
    {
        Assert.Equal(count, result.MainValues.Count);
        if (count == 0)
        {
            Assert.Empty(result.SeriesNamesList);
            Assert.False(result.HasSeries("Main"));
            return;
        }
        Assert.Equal(new[] { "Main", "InPhase", "Quadrature" }, result.SeriesNamesList);
        foreach (string series in result.SeriesNamesList) Assert.Equal(count, result.GetSeries(series).Count);
    }

    private static CoreHilbertTransformIndicator CreateActual(Settings s) => new()
    {
        DefaultPeriod = s.Seed, MinPeriod = s.Min, MaxPeriod = s.Max,
        SmoothBeta = s.Beta, DeltaLimit = s.Delta, DetrendMode = s.Mode
    };

    private static (decimal?[] Prices, Settings Settings) Fixture(string name, HilbertDetrendMode mode)
    {
        Settings s = new(Mode: mode);
        int length = name switch { "empty" => 0, "one" => 1, "49" => 49, "50" => 50, "51" => 51, _ => 240 };
        decimal[] cycle = name == "cycle12" ? Cycle12 : Cycle20;
        decimal?[] p = Enumerable.Range(0, length).Select(i => (decimal?)(100m + cycle[i % cycle.Length])).ToArray();
        switch (name)
        {
            case "constant": Array.Fill(p, 100m); break;
            case "zero": Array.Fill(p, 0m); break;
            case "all-null": Array.Fill(p, null); break;
            case "offset": p = p.Select(v => v + 4900m).ToArray(); break;
            case "scaled": p = p.Select(v => v * 10m).ToArray(); break;
            case "trend": p = p.Select((v, i) => v + 0.125m * i).ToArray(); break;
            case "gap49": p[49] = null; break;
            case "gap50": p[50] = null; p[^1] = null; break;
            case "gap75": p[0] = null; p[75] = null; p[76] = null; break;
            case "lower-bound": s = s with { Seed = 30, Min = 25, Max = 40, Beta = 1m }; break;
            case "upper-bound": s = s with { Seed = 7, Min = 6, Max = 10, Beta = 1m }; break;
            case "seed-low": s = s with { Seed = -10 }; break;
            case "seed-high": s = s with { Seed = 100 }; break;
            case "delta-zero": s = s with { Delta = 0m }; break;
            case "delta-negative": s = s with { Delta = -5m }; break;
            case "beta-one": s = s with { Beta = 1m }; break;
            case "beta-small": s = s with { Beta = 0.01m }; break;
            case "minimum-cutoff": s = s with { Seed = 2, Min = 2, Max = 10 }; break;
        }
        return (p, s);
    }

    private static decimal[] Parse(string text) => text.Split(' ').Select(v => decimal.Parse(v, Invariant)).ToArray();
    private static string Format(decimal? value) => value?.ToString("G29", Invariant) ?? "null";
    private static string InputHash(IEnumerable<decimal?> prices) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", prices.Select(Format)))));

    private static Reference EvaluateReference(decimal?[] input, Settings s)
    {
        var result = new Reference(new decimal?[input.Length], new decimal?[input.Length],
            new decimal?[input.Length], new Frame?[input.Length]);
        var history = new List<Frame>();
        var segmentPrices = new List<decimal>();
        decimal seed = Math.Clamp(s.Seed, s.Min, s.Max);
        var hp = HighPassCoefficients((int)seed);
        for (int global = 0; global < input.Length; global++)
        {
            if (!input[global].HasValue)
            {
                history.Clear();
                segmentPrices.Clear();
                continue;
            }
            segmentPrices.Add(input[global]!.Value);
            int t = history.Count;
            Frame? previous = t == 0 ? null : history[^1];
            decimal oldPeriod = previous?.Period ?? seed;
            decimal oldMain = previous?.Main ?? seed;
            decimal correction = 0.075m * oldPeriod + 0.54m;
            decimal smooth = t < 3 ? segmentPrices[t] :
                (4m * segmentPrices[t] + 3m * segmentPrices[t - 1] + 2m * segmentPrices[t - 2] + segmentPrices[t - 3]) / 10m;
            decimal d = s.Mode switch
            {
                HilbertDetrendMode.Wma4 => t < 3 ? 0m : segmentPrices[t] - smooth,
                HilbertDetrendMode.HighPass => t < 2 ? 0m :
                    hp.C0 * (segmentPrices[t] - 2m * segmentPrices[t - 1] + segmentPrices[t - 2]) +
                    hp.C1 * history[t - 1].Detrender - hp.C2 * history[t - 2].Detrender,
                _ => Tap(smooth, history, t, f => f.Smooth) * correction
            };
            decimal delayed = t < 3 ? 0m : history[t - 3].Detrender;
            decimal q1 = Tap(d, history, t, f => f.Detrender) * correction;
            decimal ji = Tap(delayed, history, t, f => f.Delayed) * correction;
            decimal jq = Tap(q1, history, t, f => f.QuadratureFir) * correction;
            decimal oldI = previous?.I ?? 0m, oldQ = previous?.Q ?? 0m;
            decimal i = 0.2m * (delayed - jq) + 0.8m * oldI;
            decimal q = 0.2m * (q1 + ji) + 0.8m * oldQ;
            decimal re = i * oldI + q * oldQ;
            decimal im = i * oldQ - q * oldI;
            decimal sr = 0.2m * re + 0.8m * (previous?.SmoothedRe ?? 0m);
            decimal si = 0.2m * im + 0.8m * (previous?.SmoothedIm ?? 0m);
            decimal raw = oldPeriod;
            double magnitudeSquared = (double)(sr * sr + si * si);
            if (magnitudeSquared > (double)Epsilon)
            {
                double angle = Math.Atan2((double)si, (double)sr);
                if (angle > 0.001)
                {
                    double candidate = (2.0 * Math.PI) / angle;
                    if (double.IsFinite(candidate))
                    {
                        // Positive angle > .001 bounds this period below 6284; the common
                        // narrowing helper is numerically identical to the legacy cast here.
                        raw = IndicatorCalculationHelper.ToDecimalOrNull(candidate)
                            ?? throw new OverflowException("Reference period narrowing failed.");
                    }
                }
            }
            if (raw > 1.5m * oldPeriod) raw = 1.5m * oldPeriod;
            if (raw < 0.67m * oldPeriod) raw = 0.67m * oldPeriod;
            decimal delta = Math.Max(s.Delta, Epsilon);
            raw = Math.Clamp(raw, oldPeriod - delta, oldPeriod + delta);
            raw = Math.Clamp(raw, (decimal)s.Min, (decimal)s.Max);
            decimal period = s.Beta * raw + (1m - s.Beta) * oldPeriod;
            decimal smoothed = 0.33m * period + 0.67m * oldMain;
            var frame = new Frame(smooth, d, delayed, q1, i, q, re, im, sr, si, raw, period, smoothed);
            history.Add(frame);
            result.Trace[global] = frame;
            if (t >= Warmup)
            {
                result.Main[global] = Math.Clamp(smoothed, (decimal)s.Min, (decimal)s.Max);
                result.I[global] = i;
                result.Q[global] = q;
            }
        }
        return result;
    }

    private static decimal Tap(decimal current, IReadOnlyList<Frame> history, int t, Func<Frame, decimal> select)
        => t < 6 ? 0m : 0.0962m * current + 0.5769m * select(history[t - 2])
            - 0.5769m * select(history[t - 4]) - 0.0962m * select(history[t - 6]);

    private static (decimal C0, decimal C1, decimal C2) HighPassCoefficients(int seed)
    {
        double cutoff = Math.Max(4, seed);
        double theta = 0.707 * (2.0 * Math.PI) / cutoff;
        double cosine = Math.Cos(theta);
        decimal alpha = Math.Abs(cosine) < 1e-9 ? 0.07m :
            IndicatorCalculationHelper.ToDecimalOrNull((cosine + Math.Sin(theta) - 1.0) / cosine) ?? 0.07m;
        decimal half = 1m - alpha / 2m;
        decimal oneMinus = 1m - alpha;
        return (half * half, 2m * oneMinus, oneMinus * oneMinus);
    }
}
