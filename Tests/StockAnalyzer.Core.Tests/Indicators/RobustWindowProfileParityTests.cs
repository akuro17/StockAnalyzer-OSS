#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.MovingAverages;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Tests.Common;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Indicators;

[CollectionDefinition("RobustWindowParity", DisableParallelization = true)]
public sealed class RobustWindowParityCollection
{
}

/// <summary>
/// Same-runtime characterization of the original two bridges, not an independent mathematical oracle.
/// Optional evidence paths are explicitly supplied by the verification runner; no production data is used.
/// </summary>
[Collection("RobustWindowParity")]
public sealed class RobustWindowProfileParityTests
{
    private const string ExpectedBaselineSha256 = "B6F7BF586FB80B99EEAEAFDB63B286AE9FEC858B456A210FBCCD0404181A49D1";
    private readonly ITestOutputHelper _output;

    public RobustWindowProfileParityTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void EveryValueStatusAndRouteMatchesThePreRefactorBaseline()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            var observations = new List<Observation>();
            foreach (bool biweight in new[] { false, true })
            {
                decimal[] tunings = biweight ? [4.685m, 5.5m, 0.5m, 20m] : [1.345m, 2m, 0.1m, 10m];
                foreach (int period in new[] { 2, 20, 80, 500 })
                {
                    foreach (decimal tuning in tunings)
                    {
                        foreach (string shape in new[] { "constant", "outlier", "asymmetric", "tiny", "large", "missing" })
                        {
                            decimal?[] input = Sample(period + 4, shape);
                            foreach (string route in Routes)
                                observations.Add(Observe(biweight, period, tuning, shape, route, input));
                        }
                    }
                }

                foreach (int period in new[] { 1, 20, 501 })
                {
                    foreach (int count in new[] { 0, 1, 19 })
                    {
                        foreach (string route in Routes)
                            observations.Add(Observe(biweight, period, tunings[0], "length", route, Sample(count, "asymmetric")));
                    }
                }

                foreach (string route in Routes.Where(r => r.StartsWith("series", StringComparison.Ordinal)))
                    observations.Add(Observe(biweight, 2, tunings[0], "all-missing", route, new decimal?[6]));
            }

            Assert.Equal(observations.Count, observations.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count());
            string json = JsonSerializer.Serialize(observations);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
            _output.WriteLine($"matrix={observations.Count}; values={observations.Sum(x => x.Values.Length)}; sha256={hash}");

            string? output = Environment.GetEnvironmentVariable("SA_CPS05_EVIDENCE_FILE");
            if (!string.IsNullOrWhiteSpace(output))
            {
                using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(json);
            }

            string? baseline = Environment.GetEnvironmentVariable("SA_CPS05_BASELINE_FILE");
            if (!string.IsNullOrWhiteSpace(baseline))
            {
                Observation[] expected = JsonSerializer.Deserialize<Observation[]>(File.ReadAllText(baseline))!;
                Assert.Equal(expected.Length, observations.Count);
                for (int row = 0; row < expected.Length; row++)
                {
                    Assert.Equal(expected[row].Id, observations[row].Id);
                    Assert.Equal(expected[row].Successful, observations[row].Successful);
                    Assert.Equal(expected[row].Error, observations[row].Error);
                    Assert.Equal(expected[row].SeriesNames, observations[row].SeriesNames);
                    Assert.Equal(expected[row].Values.Length, observations[row].Values.Length);
                    Assert.Equal(expected[row].Values, observations[row].Values);
                    Assert.Equal(expected[row].Bits, observations[row].Bits);
                    Assert.Equal(expected[row].Warnings, observations[row].Warnings);
                }
            }

            Assert.Equal(ExpectedBaselineSha256, hash);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previousUi;
        }
    }

    private static readonly string[] Routes =
    [
        "static", "standard", "standard-low", "expanded", "expanded-low", "null-profile",
        "series", "series-standard-low", "series-expanded-low", "series-null-profile"
    ];

    private static Observation Observe(bool biweight, int period, decimal tuning, string shape, string route, decimal?[] input)
    {
        CoreWindowPriceAverageIndicatorBase indicator = Create(biweight, period, tuning);
        var warnings = new List<string> { "sentinel" };
        IProfileAwareIndicator profile = (IProfileAwareIndicator)indicator;
        ResolvedPerformanceResources? resources = route.Contains("null-profile", StringComparison.Ordinal)
            ? null : Resources(route.Contains("expanded", StringComparison.Ordinal), route.Contains("low", StringComparison.Ordinal) ? 1 : 200_000);
        IIndicatorResult result = route switch
        {
            "static" => indicator.Calculate(Candles(input)),
            "series" => indicator.CalculateSeries(input),
            _ when route.StartsWith("series", StringComparison.Ordinal) =>
                profile.CalculateSeriesWithProfile(input, resources!, warnings: warnings),
            _ => profile.CalculateWithProfile(Candles(input), resources!, warnings)
        };
        Assert.Equal(new[] { "sentinel" }, warnings);
        decimal?[] values = result.MainValues.ToArray();
        return new Observation(
            $"{biweight}/{period}/{tuning.ToString(CultureInfo.InvariantCulture)}/{shape}/{input.Length}/{route}",
            input, result.IsSuccessful, result.ErrorMessage, result.SeriesNames.ToArray(), values,
            values.Select(x => x.HasValue ? string.Join(",", decimal.GetBits(x.Value)) : "null").ToArray(),
            warnings.ToArray());
    }

    public sealed record Observation(
        string Id, decimal?[] Input, bool Successful, string? Error, string[] SeriesNames,
        decimal?[] Values, string[] Bits, string[] Warnings);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProtectedBridgeBoundariesAndBudgetFallbackMatchExistingKernel(bool biweight)
    {
        var h = new HuberProbe();
        var b = new BiweightProbe();
        foreach (int length in new[] { 0, 1, 20, MathBufferLimits.StackAllocThreshold - 1, MathBufferLimits.StackAllocThreshold, MathBufferLimits.StackAllocThreshold + 1 })
        {
            decimal[] input = Sample(length, "asymmetric").Select(x => x!.Value).ToArray();
            double[] values = input.Select(x => (double)x).ToArray();
            foreach (int ops in new[] { -1, 0, 1, CalculatorLimits.Default.MaxExecutionOps })
            {
                var budget = DslExecutionBudget.Create(ops > 0 ? ops : CalculatorLimits.Default.MaxExecutionOps);
                MathResult<double> reference = biweight
                    ? DslRobustStatisticsMath.BiweightLocation(values, ref budget, (double)b.TuningC)
                    : DslRobustStatisticsMath.HuberLocation(values, ref budget, (double)h.TuningK);
                LargeBufferPoolSnapshot before = LargeBufferPool<double>.GetSnapshot();
                decimal? actual = biweight ? b.Window(input, ops) : h.Window(input, ops);
                LargeBufferPoolSnapshot after = LargeBufferPool<double>.GetSnapshot();
                Assert.Equal(reference.IsOk ? IndicatorCalculationHelper.ToDecimalOrNull(reference.Value) : null, actual);
                Assert.Equal(after.SharedRents - before.SharedRents, after.SharedReturns - before.SharedReturns);
                Assert.Equal(after.LargeRents - before.LargeRents, after.LargeReturns - before.LargeReturns);
                Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
                if (length > MathBufferLimits.StackAllocThreshold)
                {
                    Assert.Equal(1, after.SharedRents - before.SharedRents);
                    Assert.Equal(MathErrorCode.DomainError, reference.Error);
                    Assert.Null(actual); // The kernel's default maxLength is still 512, not an expanded profile bound.
                }

                _output.WriteLine($"biweight={biweight}; length={length}; ops={ops}; status={reference.Error}; expected={reference.Value:R}; actual={actual}; rents={after.SharedRents - before.SharedRents}; returns={after.SharedReturns - before.SharedReturns}");
            }
        }
    }

    private static readonly string[] ExpectedProtectedBridge =
    [
        "Huber/20/1/BudgetExceeded/null",
        "Huber/20/10000/None/104.294875922036#185073268,24283,0,786432",
        "Huber/511/1/BudgetExceeded/null",
        "Huber/511/10000/None/104.077360507327#1712990655,24232,0,786432",
        "Huber/512/1/BudgetExceeded/null",
        "Huber/512/10000/None/104.068946963251#1889381171,24230,0,786432",
        "Huber/513/1/DomainError/null",
        "Huber/513/10000/DomainError/null",
        "Biweight/20/1/BudgetExceeded/null",
        "Biweight/20/10000/None/103.810849543487#1489999167,24170,0,786432",
        "Biweight/511/1/BudgetExceeded/null",
        "Biweight/511/10000/None/103.669725822541#2100198989,24137,0,786432",
        "Biweight/512/1/BudgetExceeded/null",
        "Biweight/512/10000/None/103.662263941784#-1066714472,24135,0,786432",
        "Biweight/513/1/DomainError/null",
        "Biweight/513/10000/DomainError/null",
    ];

    [Fact]
    public void FrozenProtectedBridgeCharacterization()
    {
        var h = new HuberProbe();
        var b = new BiweightProbe();
        var actual = new List<string>();
        foreach (bool biweight in new[] { false, true })
        {
            string indicator = biweight ? "Biweight" : "Huber";
            foreach (int length in new[] { 20, MathBufferLimits.StackAllocThreshold - 1, MathBufferLimits.StackAllocThreshold, MathBufferLimits.StackAllocThreshold + 1 })
            {
                decimal[] input = Sample(length, "asymmetric").Select(x => x!.Value).ToArray();
                double[] referenceInput = input.Select(x => (double)x).ToArray();
                foreach (int ops in new[] { 1, CalculatorLimits.Default.MaxExecutionOps })
                {
                    var budget = DslExecutionBudget.Create(ops);
                    MathResult<double> reference = biweight
                        ? DslRobustStatisticsMath.BiweightLocation(referenceInput, ref budget, (double)b.TuningC)
                        : DslRobustStatisticsMath.HuberLocation(referenceInput, ref budget, (double)h.TuningK);
                    decimal? actualValue = biweight ? b.Window(input, ops) : h.Window(input, ops);
                    actual.Add(FormattableString.Invariant($"{indicator}/{length}/{ops}/{reference.Error}/{CharacterizationSupport.Format(actualValue)}"));
                }
            }
        }

        CharacterizationSupport.AssertMatches(ExpectedProtectedBridge, actual, _output);
        _output.WriteLine($"coreMvid={typeof(CoreHuberMaIndicator).Module.ModuleVersionId}; frozenLines={actual.Count}");
        foreach (string line in actual)
            _output.WriteLine(line);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OverThresholdBridgeOverwritesEveryUsedSlotOfAnUnclearedPooledBuffer(bool biweight)
    {
        int length = MathBufferLimits.StackAllocThreshold + 1;
        decimal[] input = Sample(length, "asymmetric").Select(x => x!.Value).ToArray();
        var h = new HuberProbe();
        var b = new BiweightProbe();
        double[] poisoned = LargeBufferPool<double>.Rent(length);
        Array.Fill(poisoned, double.NaN);
        LargeBufferPool<double>.Return(poisoned, clearArray: false);

        decimal? actual = biweight ? b.Window(input, CalculatorLimits.Default.MaxExecutionOps)
            : h.Window(input, CalculatorLimits.Default.MaxExecutionOps);
        double[] observed = LargeBufferPool<double>.Rent(length);
        try
        {
            // Check the precise buffer handed through the bridge, not the kernel's inevitable length rejection.
            Assert.Same(poisoned, observed);
            Assert.Null(actual);
            for (int i = 0; i < length; i++)
                Assert.Equal((double)input[i], observed[i]);
            for (int i = length; i < observed.Length; i++)
                Assert.True(double.IsNaN(observed[i]));
            _output.WriteLine($"biweight={biweight}; sameBuffer=true; written={length}; untouched={observed.Length - length}; output=null");
        }
        finally
        {
            LargeBufferPool<double>.Return(observed, clearArray: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExistingKernelCanReadItsPooledSlicesWithALargerTestOnlyLengthBound(bool biweight)
    {
        int length = MathBufferLimits.StackAllocThreshold + 1;
        double[] input = new double[length];
        Array.Fill(input, 100.0);
        input[^1] = 1000.0;
        int scratchLength = length * 2;
        var budget = DslExecutionBudget.CreateDefault();
        double[] poisoned = LargeBufferPool<double>.Rent(scratchLength);
        Array.Fill(poisoned, double.NaN);
        LargeBufferPool<double>.Return(poisoned, clearArray: false);

        // The underlying kernel already accepts maxLength explicitly; the indicator must not widen its default.
        MathResult<double> result = biweight
            ? DslRobustStatisticsMath.BiweightLocation(input, ref budget, maxLength: length)
            : DslRobustStatisticsMath.HuberLocation(input, ref budget, maxLength: length);
        double[] observed = LargeBufferPool<double>.Rent(scratchLength);
        try
        {
            Assert.Same(poisoned, observed);
            Assert.True(result.IsOk);
            Assert.Equal(100.0, result.Value);
            Assert.Contains(1000.0, observed.AsSpan(0, length).ToArray());
            Assert.Contains(900.0, observed.AsSpan(length, length).ToArray());
            for (int i = 0; i < scratchLength; i++)
                Assert.False(double.IsNaN(observed[i]));
            for (int i = scratchLength; i < observed.Length; i++)
                Assert.True(double.IsNaN(observed[i]));
            _output.WriteLine($"biweight={biweight}; sameBuffer=true; written={scratchLength}; untouched={observed.Length - scratchLength}; kernel={result.Value:R}");
        }
        finally
        {
            LargeBufferPool<double>.Return(observed, clearArray: true);
        }
    }


    [Fact]
    public void PooledBridgeReturnsScratchWhenDispatchThrows()
    {
        decimal[] input = new decimal[MathBufferLimits.StackAllocThreshold + 1];
        LargeBufferPoolSnapshot before = LargeBufferPool<double>.GetSnapshot();
        Assert.Throws<ArgumentOutOfRangeException>(() => RobustLocationWindowCalculator.Calculate(
            input, CalculatorLimits.Default.MaxExecutionOps, 1.345m, (RobustLocationWindowCalculator.Kernel)int.MaxValue));
        LargeBufferPoolSnapshot after = LargeBufferPool<double>.GetSnapshot();
        Assert.Equal(1, after.SharedRents - before.SharedRents);
        Assert.Equal(1, after.SharedReturns - before.SharedReturns);
        Assert.Equal(before.ActiveLargeLeases, after.ActiveLargeLeases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidationWarningsAndDefaultSeriesRouteRemainUnchanged(bool biweight)
    {
        foreach (int period in new[] { 1, 501 })
        {
            CoreWindowPriceAverageIndicatorBase indicator = Create(biweight, 20, biweight ? 4.685m : 1.345m);
            CoreWindowAverageParameterBase parameters = biweight
                ? new CoreBiweightMaParameter { Period = period } : new CoreHuberMaParameter { Period = period };
            Assert.Throws<ArgumentOutOfRangeException>(() => indicator.Configure(parameters));
            ((IProfileAwareIndicator)indicator).ConfigureUnchecked(parameters);
            Assert.False(((IProfileAwareIndicator)indicator).CalculateWithProfile(Candles(Sample(22, "asymmetric")), Resources(true, 200_000)).IsSuccessful);
        }

        decimal?[] input = Sample(24, "asymmetric");
        var target = Create(biweight, 20, biweight ? 4.685m : 1.345m);
        var profile = (IProfileAwareIndicator)target;
        Assert.Contains(profile.CalculateWithProfile(Candles(input), Resources(true, 1)).MainValues.Skip(19), x => x is null);
        decimal?[] staticValues = target.CalculateSeries(input).MainValues.ToArray();
        Assert.Contains(staticValues.Skip(19), x => x.HasValue);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        decimal?[] seriesValues = profile.CalculateSeriesWithProfile(input, Resources(true, 1), cancellationToken: cancelled.Token).MainValues.ToArray();
        Assert.Equal(staticValues, seriesValues); // This default interface route deliberately ignores profile/cancellation.
        Assert.Equal(target.Calculate(Candles(input)).MainValues.ToArray(), profile.CalculateWithProfile(Candles(input), null!).MainValues.ToArray());

        decimal?[] missing = Sample(24, "constant");
        missing[20] = null;
        var masked = target.Calculate(Candles(missing));
        Assert.Equal(100m, masked.MainValues[19]);
        Assert.All(masked.MainValues.Skip(20), x => Assert.Null(x));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void CancellationBeforeOrBetweenBarsDoesNotPoisonLaterCalls(bool biweight, bool betweenBars)
    {
        using var cancellation = new CancellationTokenSource();
        var h = new HuberProbe { Period = 20 };
        var b = new BiweightProbe { Period = 20 };
        CoreWindowPriceAverageIndicatorBase target = biweight ? b : h;
        if (betweenBars)
        {
            if (biweight) b.AfterWindow = () => cancellation.Cancel();
            else h.AfterWindow = () => cancellation.Cancel();
        }
        else cancellation.Cancel();
        var candles = Candles(Sample(24, "asymmetric"));
        Assert.Throws<OperationCanceledException>(() =>
            ((IProfileAwareIndicator)target).CalculateWithProfile(candles, Resources(true, 200_000), cancellationToken: cancellation.Token));
        Assert.Equal(betweenBars ? 20 : 0, target.Values.Count);
        h.AfterWindow = null;
        b.AfterWindow = null;
        IIndicatorResult retry = ((IProfileAwareIndicator)target).CalculateWithProfile(candles, Resources(true, 200_000));
        Assert.True(retry.IsSuccessful);
        Assert.Equal(Create(biweight, 20, biweight ? 4.685m : 1.345m).Calculate(candles).MainValues, retry.MainValues);
    }

    [Fact]
    public void StackBridgeAllocatesZeroManagedBytesAndHasIndependentExactReferences()
    {
        var h = new HuberProbe();
        var b = new BiweightProbe();
        decimal[] data = [98m, 99m, 100m, 101m, 102m];
        const int pairsPerBaseline = 32;
        const int pairsPerAllocationWindow = 512;

        decimal SumWindows(int pairs)
        {
            decimal total = 0m;
            for (int i = 0; i < pairs; i++)
            {
                total += h.Window(data, CalculatorLimits.Default.MaxExecutionOps)!.Value;
                total += b.Window(data, CalculatorLimits.Default.MaxExecutionOps)!.Value;
            }

            return total;
        }

        decimal sum = SumWindows(pairsPerBaseline);
        Assert.Equal(6400m, sum);
        decimal measuredSum = 0m;
        Action measure = () => measuredSum = SumWindows(pairsPerAllocationWindow);
        var readings = new long[AllocationProbe.Samples];
        for (int i = 0; i < readings.Length; i++)
        {
            readings[i] = AllocationProbe.InCollectionFreeWindow(measure);
            Assert.Equal(6400m * (pairsPerAllocationWindow / pairsPerBaseline), measuredSum);
        }

        string rawReadings = string.Join(", ", readings);
        Assert.True(readings.All(bytes => bytes >= 0),
            $"Allocation measurement inconclusive (-1: no collection-free window). Readings: [{rawReadings}].");
        long allocated = readings.Min();
        Assert.True(allocated == 0, $"Expected zero allocated bytes. Readings: [{rawReadings}].");
        Assert.Equal(100m, h.Window([100m, 100m, 100m, 1000m], 1));
        Assert.Equal(100m, b.Window([100m, 100m, 100m, 1000m], 1));
        Assert.Equal(3m, h.Window([2m, 4m], 1));
        Assert.Equal(3m, b.Window([2m, 4m], 1));
        h.TuningK = 10m;
        Assert.Equal(3.75m, h.Window([1m, 2m, 4m, 8m], 10_000)); // All weights are one, so the exact arithmetic mean is 15/4.
        _output.WriteLine($"allocatedBytes={allocated}; readings=[{rawReadings}]; pairsPerWindow={pairsPerAllocationWindow}; measuredSum={measuredSum}; symmetricExpected=6400; actual={sum}; absoluteError=0");
    }

    private static CoreWindowPriceAverageIndicatorBase Create(bool biweight, int period, decimal tuning) =>
        biweight ? new CoreBiweightMaIndicator { Period = period, TuningC = tuning, PriceSource = PriceType.Close }
            : new CoreHuberMaIndicator { Period = period, TuningK = tuning, PriceSource = PriceType.Close };

    private static decimal?[] Sample(int count, string shape)
    {
        var result = new decimal?[count];
        for (int i = 0; i < count; i++)
        {
            decimal value = 100m + (i * 37 % 23) / 3m + (i % 11 == 0 ? 50m : 0m);
            result[i] = shape switch
            {
                "constant" or "missing" => 100m,
                "outlier" => i == count - 3 ? 1000m : 100m + i % 5,
                "tiny" => value * 0.000000000000001m,
                "large" => value * 100000000000000000000m,
                _ => value
            };
        }
        if (shape == "missing" && count > 3) { result[0] = null; result[^2] = null; }
        return result;
    }

    private static CoreCandleData[] Candles(IReadOnlyList<decimal?> values) =>
        values.Select((value, i) => value is decimal v
            ? new CoreCandleData(new DateTime(2024, 1, 1).AddDays(i), v, v, v, v, 1000) : null!).ToArray();

    private static ResourceValueWithSource<T> Resource<T>(T value) => new(value, EffectiveResourceSource.PerformanceProfile);

    private static ResolvedPerformanceResources Resources(bool expanded, int ops) => new(
        "fixture", "fixture", Resource(1), Resource(1024L * 1024L * 1024L), Resource(0L),
        Resource(expanded), Resource(ops), Resource(64), Resource(64_000), Resource(2_000),
        Resource(2), Resource(10_000), Resource(1_024));

    private sealed class HuberProbe : CoreHuberMaIndicator
    {
        public Action? AfterWindow { get; set; }
        public decimal? Window(ReadOnlySpan<decimal> values, int ops) => base.Compute(values, ops);
        protected override decimal? Compute(ReadOnlySpan<decimal> values, int ops)
        {
            decimal? result = base.Compute(values, ops);
            AfterWindow?.Invoke();
            return result;
        }
    }

    private sealed class BiweightProbe : CoreBiweightMaIndicator
    {
        public Action? AfterWindow { get; set; }
        public decimal? Window(ReadOnlySpan<decimal> values, int ops) => base.Compute(values, ops);
        protected override decimal? Compute(ReadOnlySpan<decimal> values, int ops)
        {
            decimal? result = base.Compute(values, ops);
            AfterWindow?.Invoke();
            return result;
        }
    }
}
