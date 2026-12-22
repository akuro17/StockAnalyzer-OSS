#nullable enable

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Deterministic 64-bit SplitMix64 PRNG for reproducible placebo pair sampling.
/// </summary>
internal struct SplitMix64
{
    private ulong _state;

    public SplitMix64()
    {
        _state = 0UL;
    }

    public SplitMix64(ulong seed)
    {
        _state = seed;
    }

    internal ulong NextUInt64()
    {
        ulong z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>
    /// Returns a uniformly distributed integer in [0, bound) using unbiased rejection sampling.
    /// </summary>
    internal int NextInt(int bound)
    {
        if (bound <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bound), bound, "Upper bound must be strictly positive.");
        }

        ulong uBound = (ulong)bound;
        ulong threshold = (0UL - uBound) % uBound;
        while (true)
        {
            ulong r = NextUInt64();
            if (r >= threshold)
            {
                return (int)(r % uBound);
            }
        }
    }
}

/// <summary>
/// Pure Deflated Sharpe Ratio (Bailey and Lopez de Prado, 2014) and deterministic
/// peer-universe placebo control utilities.
/// </summary>
internal static class DsrAndPlaceboKernel
{
    private const double EulerMascheroni = 0.5772156649015328606065120900824;
    private const double MinReturnStdDev = 1e-12;
    private const double MinTrialSharpeVariance = 1e-24;
    private const double MinDsrDenominator = 1e-12;
    private const int MinDsrObservations = 4;

    /// <summary>
    /// Computes the Deflated Sharpe Ratio (Bailey and Lopez de Prado, 2014) from daily net returns.
    /// When <paramref name="trialCount"/> is 1, reduces to the Probabilistic Sharpe Ratio (SR_0 = 0)
    /// tagged as <see cref="HonestValueStatus.Parameterized"/> with
    /// <see cref="PairTradingReasonCodes.DsrSingleTrialPsrEquivalent"/>.
    /// </summary>
    internal static DsrResult ComputeDsr(
        ReadOnlySpan<double> dailyNetReturns,
        int? trialCount,
        double? trialSharpeVariance = null,
        ReadOnlySpan<double> validPlaceboDailySharpes = default)
    {
        PairTradingDefaults.ValidateDsrParameters(trialCount, trialSharpeVariance);

        int n = dailyNetReturns.Length;
        WindowMoments moments = default;
        if (n < MinDsrObservations
            || !WindowMoments.TryCompute(dailyNetReturns, FlatWindowRule.Returns, out moments))
        {
            return CreateUnassessedDsr(
                n,
                trialCount,
                trialSharpeVariance,
                PairTradingReasonCodes.ZeroOrInsufficientReturnVariance);
        }

        double stdDev = moments.SampleStandardDeviation;
        double skewness = moments.SampleSkewness;
        double excessKurtosis = moments.SampleExcessKurtosis;
        if (!double.IsFinite(stdDev) || stdDev <= MinReturnStdDev
            || !double.IsFinite(skewness) || !double.IsFinite(excessKurtosis))
        {
            return CreateUnassessedDsr(
                n,
                trialCount,
                trialSharpeVariance,
                PairTradingReasonCodes.ZeroOrInsufficientReturnVariance);
        }

        double observedDailySharpe = moments.Mean / stdDev;
        if (!double.IsFinite(observedDailySharpe))
        {
            return CreateUnassessedDsr(
                n,
                trialCount,
                trialSharpeVariance,
                PairTradingReasonCodes.ZeroOrInsufficientReturnVariance);
        }

        HonestValue<double?> obsSrVal = HonestValue<double?>.Calculated(observedDailySharpe);
        HonestValue<double?> skewVal = HonestValue<double?>.Calculated(skewness);
        HonestValue<double?> kurtVal = HonestValue<double?>.Calculated(excessKurtosis);

        if (!trialCount.HasValue)
        {
            HonestValue<double?> uaTrial = HonestValue<double?>.Unassessed(PairTradingReasonCodes.TrialCountRequired);
            return new DsrResult(
                ObservedDailySharpe: obsSrVal,
                BenchmarkSharpeThreshold: uaTrial,
                DeflatedSharpeRatio: uaTrial,
                SampleSkewness: skewVal,
                SampleExcessKurtosis: kurtVal,
                TrialCount: HonestValue<int?>.Unassessed(PairTradingReasonCodes.TrialCountRequired),
                TrialSharpeVariance: trialSharpeVariance.HasValue
                    ? HonestValue<double?>.Parameterized(trialSharpeVariance.Value)
                    : uaTrial,
                ObservationCount: n);
        }

        int trials = trialCount.Value;
        double denominator = 1.0
            - (skewness * observedDailySharpe)
            + (((excessKurtosis + 2.0) / 4.0) * observedDailySharpe * observedDailySharpe);

        if (trials == 1)
        {
            HonestValue<int?> trialVal = HonestValue<int?>.Parameterized(
                1,
                PairTradingReasonCodes.DsrSingleTrialPsrEquivalent);
            HonestValue<double?> sr0Val = HonestValue<double?>.Parameterized(
                0.0,
                PairTradingReasonCodes.DsrSingleTrialPsrEquivalent);
            HonestValue<double?> varVal = trialSharpeVariance.HasValue
                ? HonestValue<double?>.Parameterized(trialSharpeVariance.Value)
                : HonestValue<double?>.Parameterized(0.0, PairTradingReasonCodes.DsrSingleTrialPsrEquivalent);

            if (!double.IsFinite(denominator) || denominator <= MinDsrDenominator)
            {
                return new DsrResult(
                    ObservedDailySharpe: obsSrVal,
                    BenchmarkSharpeThreshold: sr0Val,
                    DeflatedSharpeRatio: HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidDsrDenominator),
                    SampleSkewness: skewVal,
                    SampleExcessKurtosis: kurtVal,
                    TrialCount: trialVal,
                    TrialSharpeVariance: varVal,
                    ObservationCount: n);
            }

            double zPsr = (observedDailySharpe * Math.Sqrt(n - 1.0)) / Math.Sqrt(denominator);
            double psr = Math.Clamp(SpecialFunctionsMath.NormalCdf(zPsr), 0.0, 1.0);
            if (!double.IsFinite(psr))
            {
                return new DsrResult(
                    ObservedDailySharpe: obsSrVal,
                    BenchmarkSharpeThreshold: sr0Val,
                    DeflatedSharpeRatio: HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidDsrDenominator),
                    SampleSkewness: skewVal,
                    SampleExcessKurtosis: kurtVal,
                    TrialCount: trialVal,
                    TrialSharpeVariance: varVal,
                    ObservationCount: n);
            }

            return new DsrResult(
                ObservedDailySharpe: obsSrVal,
                BenchmarkSharpeThreshold: sr0Val,
                DeflatedSharpeRatio: HonestValue<double?>.Parameterized(
                    psr,
                    PairTradingReasonCodes.DsrSingleTrialPsrEquivalent),
                SampleSkewness: skewVal,
                SampleExcessKurtosis: kurtVal,
                TrialCount: trialVal,
                TrialSharpeVariance: varVal,
                ObservationCount: n);
        }

        // N >= 2: resolve V[SR_hat] from (1) explicit trialSharpeVariance, or (2) valid placebo runs (M_eff >= 2).
        HonestValue<int?> multiTrialVal = HonestValue<int?>.Parameterized(
            trials,
            PairTradingReasonCodes.DsrFromParameterizedTrialCount);

        double resolvedVariance;
        HonestValue<double?> varianceVal;
        if (trialSharpeVariance.HasValue)
        {
            resolvedVariance = trialSharpeVariance.Value;
            varianceVal = HonestValue<double?>.Parameterized(resolvedVariance);
        }
        else if (validPlaceboDailySharpes.Length >= 2)
        {
            double sampleVar = 0.0;
            bool varOk = TryComputeUnbiasedVariance(validPlaceboDailySharpes, out sampleVar);
            if (!varOk || !double.IsFinite(sampleVar) || sampleVar <= MinTrialSharpeVariance)
            {
                HonestValue<double?> uaZeroVar = HonestValue<double?>.Unassessed(
                    PairTradingReasonCodes.ZeroTrialsSharpeVariance);
                return new DsrResult(
                    ObservedDailySharpe: obsSrVal,
                    BenchmarkSharpeThreshold: uaZeroVar,
                    DeflatedSharpeRatio: uaZeroVar,
                    SampleSkewness: skewVal,
                    SampleExcessKurtosis: kurtVal,
                    TrialCount: multiTrialVal,
                    TrialSharpeVariance: uaZeroVar,
                    ObservationCount: n);
            }

            resolvedVariance = sampleVar;
            varianceVal = HonestValue<double?>.Calculated(resolvedVariance);
        }
        else
        {
            HonestValue<double?> uaReqVar = HonestValue<double?>.Unassessed(
                PairTradingReasonCodes.TrialSharpeVarianceRequired);
            return new DsrResult(
                ObservedDailySharpe: obsSrVal,
                BenchmarkSharpeThreshold: uaReqVar,
                DeflatedSharpeRatio: uaReqVar,
                SampleSkewness: skewVal,
                SampleExcessKurtosis: kurtVal,
                TrialCount: multiTrialVal,
                TrialSharpeVariance: uaReqVar,
                ObservationCount: n);
        }

        // Complementary upper-tail quantiles: Phi^-1(1 - q) = -Phi^-1(q) preserves precision up to N = 1e9.
        double z1 = -SpecialFunctionsMath.NormalQuantile(1.0 / trials);
        double z2 = -SpecialFunctionsMath.NormalQuantile(1.0 / (trials * Math.E));
        double sr0 = Math.Sqrt(resolvedVariance)
            * (((1.0 - EulerMascheroni) * z1) + (EulerMascheroni * z2));

        if (!double.IsFinite(sr0))
        {
            HonestValue<double?> uaDenom = HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidDsrDenominator);
            return new DsrResult(
                ObservedDailySharpe: obsSrVal,
                BenchmarkSharpeThreshold: uaDenom,
                DeflatedSharpeRatio: uaDenom,
                SampleSkewness: skewVal,
                SampleExcessKurtosis: kurtVal,
                TrialCount: multiTrialVal,
                TrialSharpeVariance: varianceVal,
                ObservationCount: n);
        }

        HonestValue<double?> sr0Calculated = HonestValue<double?>.Calculated(sr0);
        if (!double.IsFinite(denominator) || denominator <= MinDsrDenominator)
        {
            return new DsrResult(
                ObservedDailySharpe: obsSrVal,
                BenchmarkSharpeThreshold: sr0Calculated,
                DeflatedSharpeRatio: HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidDsrDenominator),
                SampleSkewness: skewVal,
                SampleExcessKurtosis: kurtVal,
                TrialCount: multiTrialVal,
                TrialSharpeVariance: varianceVal,
                ObservationCount: n);
        }

        double zDsr = ((observedDailySharpe - sr0) * Math.Sqrt(n - 1.0)) / Math.Sqrt(denominator);
        double dsr = Math.Clamp(SpecialFunctionsMath.NormalCdf(zDsr), 0.0, 1.0);
        if (!double.IsFinite(dsr))
        {
            return new DsrResult(
                ObservedDailySharpe: obsSrVal,
                BenchmarkSharpeThreshold: sr0Calculated,
                DeflatedSharpeRatio: HonestValue<double?>.Unassessed(PairTradingReasonCodes.InvalidDsrDenominator),
                SampleSkewness: skewVal,
                SampleExcessKurtosis: kurtVal,
                TrialCount: multiTrialVal,
                TrialSharpeVariance: varianceVal,
                ObservationCount: n);
        }

        return new DsrResult(
            ObservedDailySharpe: obsSrVal,
            BenchmarkSharpeThreshold: sr0Calculated,
            DeflatedSharpeRatio: HonestValue<double?>.Calculated(dsr),
            SampleSkewness: skewVal,
            SampleExcessKurtosis: kurtVal,
            TrialCount: multiTrialVal,
            TrialSharpeVariance: varianceVal,
            ObservationCount: n);
    }

    /// <summary>
    /// Computes the deterministic SHA-256 seed from UTF-8 "{PairId}|{startDate}|{endDate}"
    /// using the first 8 bytes interpreted as a big-endian unsigned 64-bit integer.
    /// </summary>
    internal static ulong ComputeDeterministicPlaceboSeed(
        PairCanonicalKey pair,
        DateOnly? startDate,
        DateOnly? endDate)
    {
        ArgumentNullException.ThrowIfNull(pair);

        string startStr = startDate.HasValue
            ? startDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "NONE";
        string endStr = endDate.HasValue
            ? endDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "NONE";
        string key = FormattableString.Invariant($"{pair.PairId}|{startStr}|{endStr}");

        int byteCount = Encoding.UTF8.GetByteCount(key);
        Span<byte> hash = stackalloc byte[32];
        if (byteCount <= 256)
        {
            Span<byte> stackUtf8 = stackalloc byte[byteCount];
            Encoding.UTF8.GetBytes(key.AsSpan(), stackUtf8);
            SHA256.HashData(stackUtf8, hash);
            return BinaryPrimitives.ReadUInt64BigEndian(hash);
        }

        byte[] utf8Pool = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            Span<byte> utf8Span = utf8Pool.AsSpan(0, byteCount);
            Encoding.UTF8.GetBytes(key.AsSpan(), utf8Span);
            SHA256.HashData(utf8Span, hash);
            return BinaryPrimitives.ReadUInt64BigEndian(hash);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(utf8Pool);
        }
    }

    /// <summary>
    /// Normalizes, deduplicates, sorts by <see cref="StringComparer.Ordinal"/>, and constructs
    /// all unordered peer pairs excluding <paramref name="targetPair"/>.
    /// </summary>
    internal static ImmutableArray<PairCanonicalKey> BuildPlaceboUniverse(
        ReadOnlySpan<string> poolSymbols,
        PairCanonicalKey targetPair)
    {
        ArgumentNullException.ThrowIfNull(targetPair);

        if (poolSymbols.IsEmpty)
        {
            return ImmutableArray<PairCanonicalKey>.Empty;
        }

        var unique = new HashSet<string>(StringComparer.Ordinal);
        var sorted = new List<string>(poolSymbols.Length);
        for (int i = 0; i < poolSymbols.Length; i++)
        {
            string raw = poolSymbols[i];
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string normalized = raw.Trim().ToUpperInvariant();
            if (unique.Add(normalized))
            {
                sorted.Add(normalized);
            }
        }

        if (sorted.Count < 2)
        {
            return ImmutableArray<PairCanonicalKey>.Empty;
        }

        sorted.Sort(StringComparer.Ordinal);

        int maxPairs = checked((sorted.Count * (sorted.Count - 1)) / 2);
        ImmutableArray<PairCanonicalKey>.Builder builder =
            ImmutableArray.CreateBuilder<PairCanonicalKey>(maxPairs);

        for (int i = 0; i < sorted.Count; i++)
        {
            for (int j = i + 1; j < sorted.Count; j++)
            {
                PairCanonicalKey candidate = PairCanonicalKey.Create(sorted[i], sorted[j]);
                if (!StringComparer.Ordinal.Equals(candidate.PairId, targetPair.PairId))
                {
                    builder.Add(candidate);
                }
            }
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Samples <paramref name="iterations"/> placebo pairs from <paramref name="universePairs"/>
    /// using partial Fisher-Yates without replacement when U &gt;= M, or independent sampling
    /// with replacement when U &lt; M.
    /// </summary>
    internal static ImmutableArray<PairCanonicalKey> SamplePlaceboPairs(
        ReadOnlySpan<PairCanonicalKey> universePairs,
        int iterations,
        ulong seed)
    {
        if (iterations < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(iterations),
                iterations,
                "Placebo iteration count must be at least 1.");
        }

        int u = universePairs.Length;
        if (u == 0)
        {
            return ImmutableArray<PairCanonicalKey>.Empty;
        }

        var rng = new SplitMix64(seed);
        ImmutableArray<PairCanonicalKey>.Builder builder =
            ImmutableArray.CreateBuilder<PairCanonicalKey>(iterations);

        if (u >= iterations)
        {
            // Partial Fisher-Yates without replacement.
            int[]? indexPool = null;
            try
            {
                indexPool = ArrayPool<int>.Shared.Rent(u);
                Span<int> indices = indexPool.AsSpan(0, u);
                for (int i = 0; i < u; i++)
                {
                    indices[i] = i;
                }

                for (int i = 0; i < iterations; i++)
                {
                    int j = i + rng.NextInt(u - i);
                    (indices[i], indices[j]) = (indices[j], indices[i]);
                    builder.Add(universePairs[indices[i]]);
                }
            }
            finally
            {
                if (indexPool is not null)
                {
                    ArrayPool<int>.Shared.Return(indexPool);
                }
            }
        }
        else
        {
            // Independent sampling with replacement.
            for (int i = 0; i < iterations; i++)
            {
                int idx = rng.NextInt(u);
                builder.Add(universePairs[idx]);
            }
        }

        return builder.MoveToImmutable();
    }

    /// <summary>
    /// Computes the empirical placebo control test result:
    /// p = (1 + count(SR_m &gt;= SR_obs)) / (M_eff + 1), requiring M_eff &gt;= 6.
    /// </summary>
    internal static PlaceboTestResult ComputePlaceboResult(
        HonestValue<double?> observedSharpe,
        ReadOnlySpan<double> validPlaceboSharpes,
        int requestedIterations,
        int universePairCount,
        ulong seedUsed)
    {
        ArgumentNullException.ThrowIfNull(observedSharpe);

        if (universePairCount < PairTradingDefaults.MinPlaceboUniversePairs)
        {
            HonestValue<double?> ua = HonestValue<double?>.Unassessed(
                PairTradingReasonCodes.InsufficientPlaceboUniverse);
            return new PlaceboTestResult(
                ObservedSharpe: observedSharpe,
                EmpiricalPValue: ua,
                RequestedIterations: requestedIterations,
                ValidIterations: validPlaceboSharpes.Length,
                UniversePairCount: universePairCount,
                PlaceboMeanSharpe: ua,
                PlaceboStdDevSharpe: ua,
                SeedUsed: seedUsed);
        }

        if (observedSharpe.Status != HonestValueStatus.Calculated
            || !observedSharpe.Value.HasValue
            || !double.IsFinite(observedSharpe.Value.Value))
        {
            HonestValue<double?> ua = HonestValue<double?>.Unassessed(
                PairTradingReasonCodes.ObservedSharpeUnassessed);
            return new PlaceboTestResult(
                ObservedSharpe: observedSharpe,
                EmpiricalPValue: ua,
                RequestedIterations: requestedIterations,
                ValidIterations: validPlaceboSharpes.Length,
                UniversePairCount: universePairCount,
                PlaceboMeanSharpe: ua,
                PlaceboStdDevSharpe: ua,
                SeedUsed: seedUsed);
        }

        int mEff = validPlaceboSharpes.Length;
        if (mEff < PairTradingDefaults.MinValidPlaceboRuns)
        {
            HonestValue<double?> ua = HonestValue<double?>.Unassessed(
                PairTradingReasonCodes.InsufficientValidPlaceboRuns);
            return new PlaceboTestResult(
                ObservedSharpe: observedSharpe,
                EmpiricalPValue: ua,
                RequestedIterations: requestedIterations,
                ValidIterations: mEff,
                UniversePairCount: universePairCount,
                PlaceboMeanSharpe: ua,
                PlaceboStdDevSharpe: ua,
                SeedUsed: seedUsed);
        }

        double obs = observedSharpe.Value.Value;
        int exceedCount = 0;
        double sum = 0.0;
        for (int i = 0; i < mEff; i++)
        {
            double s = validPlaceboSharpes[i];
            if (!double.IsFinite(s))
            {
                HonestValue<double?> ua = HonestValue<double?>.Unassessed(
                    PairTradingReasonCodes.NonFiniteInput);
                return new PlaceboTestResult(
                    ObservedSharpe: observedSharpe,
                    EmpiricalPValue: ua,
                    RequestedIterations: requestedIterations,
                    ValidIterations: mEff,
                    UniversePairCount: universePairCount,
                    PlaceboMeanSharpe: ua,
                    PlaceboStdDevSharpe: ua,
                    SeedUsed: seedUsed);
            }

            if (s >= obs)
            {
                exceedCount++;
            }

            sum += s;
        }

        double mean = sum / mEff;
        double sumSq = 0.0;
        for (int i = 0; i < mEff; i++)
        {
            double diff = validPlaceboSharpes[i] - mean;
            sumSq += diff * diff;
        }

        double stdDev = Math.Sqrt(sumSq / (mEff - 1));
        double empiricalP = (1.0 + exceedCount) / (mEff + 1.0);

        return new PlaceboTestResult(
            ObservedSharpe: observedSharpe,
            EmpiricalPValue: HonestValue<double?>.Calculated(empiricalP),
            RequestedIterations: requestedIterations,
            ValidIterations: mEff,
            UniversePairCount: universePairCount,
            PlaceboMeanSharpe: HonestValue<double?>.Calculated(mean),
            PlaceboStdDevSharpe: double.IsFinite(stdDev)
                ? HonestValue<double?>.Calculated(stdDev)
                : HonestValue<double?>.Unassessed(PairTradingReasonCodes.ZeroTrialsSharpeVariance),
            SeedUsed: seedUsed);
    }

    private static bool TryComputeUnbiasedVariance(ReadOnlySpan<double> values, out double variance)
    {
        variance = double.NaN;
        int n = values.Length;
        if (n < 2)
        {
            return false;
        }

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            double v = values[i];
            if (!double.IsFinite(v))
            {
                return false;
            }

            sum += v;
        }

        double mean = sum / n;
        double sumSq = 0.0;
        for (int i = 0; i < n; i++)
        {
            double diff = values[i] - mean;
            sumSq += diff * diff;
        }

        variance = sumSq / (n - 1);
        return double.IsFinite(variance);
    }

    private static DsrResult CreateUnassessedDsr(
        int observationCount,
        int? trialCount,
        double? trialSharpeVariance,
        string reason)
    {
        HonestValue<double?> ua = HonestValue<double?>.Unassessed(reason);
        return new DsrResult(
            ObservedDailySharpe: ua,
            BenchmarkSharpeThreshold: ua,
            DeflatedSharpeRatio: ua,
            SampleSkewness: ua,
            SampleExcessKurtosis: ua,
            TrialCount: trialCount.HasValue
                ? HonestValue<int?>.Parameterized(trialCount.Value)
                : HonestValue<int?>.Unassessed(PairTradingReasonCodes.TrialCountRequired),
            TrialSharpeVariance: trialSharpeVariance.HasValue
                ? HonestValue<double?>.Parameterized(trialSharpeVariance.Value)
                : ua,
            ObservationCount: observationCount);
    }
}
