#nullable enable

using System;
using System.Buffers;
using System.Collections.Immutable;
using System.Threading;
using StockAnalyzer.Core.Models.PairTrading;
using MathVarianceRatioTestResult = StockAnalyzer.Core.MathUtils.VarianceRatioTestResult;
using PairVarianceRatioTestResult = StockAnalyzer.Core.Models.PairTrading.VarianceRatioTestResult;

namespace StockAnalyzer.Core.MathUtils.PairTrading;

/// <summary>
/// Pure Phase 2 auxiliary statistical and structural-break diagnostic kernels:
/// Lo-MacKinlay variance ratio, DFA Hurst exponent, Brown-Durbin-Evans CUSUMSQ,
/// Chow F-test, and Gregory-Hansen (1996) residual-based cointegration test with endogenous break.
/// </summary>
internal static class StructuralBreakKernels
{
    public const int DefaultMaxGregoryHansenSampleSize = 1000;

    private const double VarianceZeroTolerance = 1e-24;
    private const double RecursiveDenominatorTolerance = 1e-15;
    private const double NegativeQuadraticTolerance = -1e-12;
    private const double PivotingZeroTolerance = 1e-12;
    private const double Alpha5Percent = 0.05;
    private const int MinDfaSpreadLength = 33;
    private const int MinCusumSqSampleSize = 6;
    private const int MinChowSubsampleSize = 3;
    private const int GregoryHansenCancellationInterval = 16;

    private const double CusumSqScale1Percent = 1.6276;
    private const double CusumSqScale5Percent = 1.3581;
    private const double CusumSqScale10Percent = 1.2239;

    // Gregory-Hansen (1996) Table 1 asymptotic critical values for m = 1 regressor.
    private const double GhModelCCrit1 = -5.13;
    private const double GhModelCCrit5 = -4.61;
    private const double GhModelCCrit10 = -4.34;

    private const double GhModelCtCrit1 = -5.45;
    private const double GhModelCtCrit5 = -4.99;
    private const double GhModelCtCrit10 = -4.72;

    private const double GhModelCsCrit1 = -5.47;
    private const double GhModelCsCrit5 = -4.95;
    private const double GhModelCsCrit10 = -4.68;

    private static readonly int[] DefaultVrLags = new[] { 2, 5, 10 };

    /// <summary>
    /// Computes Lo-MacKinlay variance ratio diagnostics for each requested aggregation horizon
    /// on the first-differenced spread series Delta S_t, computing first differences and variance once.
    /// Defaults to q in {2, 5, 10} when <paramref name="lags"/> is empty.
    /// </summary>
    internal static ImmutableArray<PairVarianceRatioTestResult> ComputeVarianceRatios(
        ReadOnlySpan<double> spreadSeries,
        ReadOnlySpan<int> lags = default)
    {
        ReadOnlySpan<int> effectiveLags = lags.IsEmpty ? DefaultVrLags : lags;
        for (int i = 0; i < effectiveLags.Length; i++)
        {
            if (effectiveLags[i] < 2)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(lags),
                    effectiveLags[i],
                    "Variance ratio aggregation horizon q must be at least 2.");
            }
        }

        int n = spreadSeries.Length;
        int diffLength = Math.Max(0, n - 1);
        ImmutableArray<PairVarianceRatioTestResult>.Builder builder =
            ImmutableArray.CreateBuilder<PairVarianceRatioTestResult>(effectiveLags.Length);

        if (!AllFinite(spreadSeries))
        {
            for (int i = 0; i < effectiveLags.Length; i++)
            {
                builder.Add(CreateUnassessedVarianceRatio(
                    effectiveLags[i],
                    diffLength,
                    PairTradingReasonCodes.NonFiniteInput));
            }

            return builder.MoveToImmutable();
        }

        if (diffLength == 0)
        {
            for (int i = 0; i < effectiveLags.Length; i++)
            {
                builder.Add(CreateUnassessedVarianceRatio(
                    effectiveLags[i],
                    0,
                    PairTradingReasonCodes.InsufficientSample));
            }

            return builder.MoveToImmutable();
        }

        double[]? diffBuffer = null;
        try
        {
            diffBuffer = ArrayPool<double>.Shared.Rent(diffLength);
            Span<double> diffSpan = diffBuffer.AsSpan(0, diffLength);
            double variance = ComputeFirstDifferencesAndVariance(spreadSeries, diffSpan);

            for (int i = 0; i < effectiveLags.Length; i++)
            {
                builder.Add(ComputeVarianceRatioFromDiffs(diffSpan, variance, n, effectiveLags[i]));
            }

            return builder.MoveToImmutable();
        }
        finally
        {
            if (diffBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(diffBuffer);
            }
        }
    }

    /// <summary>
    /// Computes the Lo-MacKinlay variance ratio test at horizon <paramref name="lagQ"/>
    /// on the first-differenced spread series Delta S_t, delegating to
    /// <see cref="SerialDependenceMath.VarianceRatio(ReadOnlySpan{double}, int)"/>.
    /// Requires spread length n &gt;= 2 * q + 3.
    /// </summary>
    internal static PairVarianceRatioTestResult ComputeVarianceRatio(
        ReadOnlySpan<double> spreadSeries,
        int lagQ)
    {
        if (lagQ < 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lagQ),
                lagQ,
                "Variance ratio aggregation horizon q must be at least 2.");
        }

        int n = spreadSeries.Length;
        int diffLength = Math.Max(0, n - 1);

        if (!AllFinite(spreadSeries))
        {
            return CreateUnassessedVarianceRatio(lagQ, diffLength, PairTradingReasonCodes.NonFiniteInput);
        }

        long minSpreadLength = (2L * lagQ) + 3L;
        if (n < minSpreadLength)
        {
            return CreateUnassessedVarianceRatio(lagQ, diffLength, PairTradingReasonCodes.InsufficientSample);
        }

        double[]? diffBuffer = null;
        try
        {
            diffBuffer = ArrayPool<double>.Shared.Rent(diffLength);
            Span<double> diffSpan = diffBuffer.AsSpan(0, diffLength);
            double variance = ComputeFirstDifferencesAndVariance(spreadSeries, diffSpan);
            return ComputeVarianceRatioFromDiffs(diffSpan, variance, n, lagQ);
        }
        finally
        {
            if (diffBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(diffBuffer);
            }
        }
    }

    private static PairVarianceRatioTestResult ComputeVarianceRatioFromDiffs(
        ReadOnlySpan<double> diffSpan,
        double variance,
        int spreadLength,
        int lagQ)
    {
        int diffLength = diffSpan.Length;
        long minSpreadLength = (2L * lagQ) + 3L;
        if (spreadLength < minSpreadLength)
        {
            return CreateUnassessedVarianceRatio(lagQ, diffLength, PairTradingReasonCodes.InsufficientSample);
        }

        if (!double.IsFinite(variance) || variance <= VarianceZeroTolerance)
        {
            return CreateUnassessedVarianceRatio(lagQ, diffLength, PairTradingReasonCodes.ZeroVariance);
        }

        MathVarianceRatioTestResult raw = SerialDependenceMath.VarianceRatio(diffSpan, lagQ);
        if (!double.IsFinite(raw.VarianceRatio)
            || !double.IsFinite(raw.ZStar)
            || !double.IsFinite(raw.PValue))
        {
            return CreateUnassessedVarianceRatio(lagQ, diffLength, PairTradingReasonCodes.ZeroVariance);
        }

        double clampedPValue = Math.Clamp(raw.PValue, 0.0, 1.0);
        return new PairVarianceRatioTestResult(
            LagQ: lagQ,
            VarianceRatio: HonestValue<double?>.Calculated(raw.VarianceRatio),
            ZStatistic: HonestValue<double?>.Calculated(raw.ZStar),
            PValue: HonestValue<double?>.Calculated(clampedPValue),
            SampleSize: diffLength);
    }

    /// <summary>
    /// Computes the Detrended Fluctuation Analysis (DFA) Hurst exponent on the first-differenced
    /// spread series Delta S_t (alpha &lt; 0.5 indicates mean reversion).
    /// Pre-validates n &gt;= 33, finite inputs, and Var(Delta S) &gt; 1e-24 before invoking
    /// <see cref="HurstMath.DetrendedFluctuationExponent(ReadOnlySpan{double})"/>.
    /// </summary>
    internal static DfaHurstResult ComputeDfaHurst(ReadOnlySpan<double> spreadSeries)
    {
        int n = spreadSeries.Length;
        int diffLength = Math.Max(0, n - 1);

        if (n < MinDfaSpreadLength || !AllFinite(spreadSeries))
        {
            return new DfaHurstResult(
                HonestValue<double?>.Unassessed(PairTradingReasonCodes.DfaInsufficientOrFlatSeries),
                diffLength);
        }

        double[]? diffBuffer = null;
        try
        {
            diffBuffer = ArrayPool<double>.Shared.Rent(diffLength);
            Span<double> diffSpan = diffBuffer.AsSpan(0, diffLength);
            double variance = ComputeFirstDifferencesAndVariance(spreadSeries, diffSpan);

            if (!double.IsFinite(variance) || variance <= VarianceZeroTolerance)
            {
                return new DfaHurstResult(
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.DfaInsufficientOrFlatSeries),
                    diffLength);
            }

            double exponent = HurstMath.DetrendedFluctuationExponent(diffSpan);
            if (!double.IsFinite(exponent))
            {
                return new DfaHurstResult(
                    HonestValue<double?>.Unassessed(PairTradingReasonCodes.DfaInsufficientOrFlatSeries),
                    diffLength);
            }

            return new DfaHurstResult(
                HonestValue<double?>.Calculated(exponent),
                diffLength);
        }
        finally
        {
            if (diffBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(diffBuffer);
            }
        }
    }

    /// <summary>
    /// Computes the Brown-Durbin-Evans (1975) recursive-residual CUSUMSQ test for parameter stability
    /// on the two-parameter OLS regression y_t = alpha + beta * x_t + eps_t.
    /// Requires T &gt;= 6 (m = T - 2 &gt;= 4 recursive residuals).
    /// </summary>
    internal static CusumSqResult ComputeCusumSq(
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX)
    {
        if (seriesY.Length != seriesX.Length)
        {
            throw new ArgumentException("Input series lengths must match for CUSUMSQ test.");
        }

        int n = seriesY.Length;
        if (n < MinCusumSqSampleSize)
        {
            return CreateUnassessedCusumSq(n, PairTradingReasonCodes.InsufficientSample);
        }

        if (!AllFinite(seriesY) || !AllFinite(seriesX))
        {
            return CreateUnassessedCusumSq(n, PairTradingReasonCodes.NonFiniteInput);
        }

        double x0 = seriesX[0];
        double x1 = seriesX[1];
        double dx01 = x1 - x0;
        double det = dx01 * dx01;
        double scale = Math.Max(1.0, x0 * x0 + x1 * x1);
        if (!double.IsFinite(det) || Math.Abs(dx01) <= PivotingZeroTolerance || det <= RecursiveDenominatorTolerance * scale)
        {
            return CreateUnassessedCusumSq(n, PairTradingReasonCodes.CusumSqDegenerateRecursiveResiduals);
        }

        // Exact 2x2 initialization from observations 0 and 1: P_2 = (X_{1:2}' X_{1:2})^-1.
        double beta1 = (seriesY[1] - seriesY[0]) / dx01;
        double beta0 = seriesY[0] - beta1 * x0;
        double p00 = (x0 * x0 + x1 * x1) / det;
        double p01 = -(x0 + x1) / det;
        double p11 = 2.0 / det;

        if (!double.IsFinite(beta0) || !double.IsFinite(beta1)
            || !double.IsFinite(p00) || !double.IsFinite(p01) || !double.IsFinite(p11))
        {
            return CreateUnassessedCusumSq(n, PairTradingReasonCodes.CusumSqDegenerateRecursiveResiduals);
        }

        int m = n - 2;
        double[]? wSqBuffer = null;
        try
        {
            wSqBuffer = ArrayPool<double>.Shared.Rent(m);
            Span<double> wSq = wSqBuffer.AsSpan(0, m);
            double totalWSq = 0.0;

            for (int i = 0; i < m; i++)
            {
                int t = i + 2;
                double xt = seriesX[t];
                double yt = seriesY[t];

                double pred = beta0 + beta1 * xt;
                double err = yt - pred;

                double px0 = p00 + p01 * xt;
                double px1 = p01 + p11 * xt;
                double quad = px0 + xt * px1;
                double denom = 1.0 + quad;

                if (!double.IsFinite(err)
                    || !double.IsFinite(quad)
                    || quad < NegativeQuadraticTolerance
                    || !double.IsFinite(denom)
                    || denom <= RecursiveDenominatorTolerance)
                {
                    return CreateUnassessedCusumSq(n, PairTradingReasonCodes.CusumSqDegenerateRecursiveResiduals);
                }

                double wSquared = (err * err) / denom;
                if (!double.IsFinite(wSquared))
                {
                    return CreateUnassessedCusumSq(n, PairTradingReasonCodes.CusumSqDegenerateRecursiveResiduals);
                }

                wSq[i] = wSquared;
                totalWSq += wSquared;

                // Sherman-Morrison recursive least squares update.
                double k0 = px0 / denom;
                double k1 = px1 / denom;
                beta0 += k0 * err;
                beta1 += k1 * err;
                p00 -= k0 * px0;
                p01 -= k0 * px1;
                p11 -= k1 * px1;
            }

            if (!double.IsFinite(totalWSq) || totalWSq <= VarianceZeroTolerance)
            {
                return CreateUnassessedCusumSq(n, PairTradingReasonCodes.ZeroResidualVariance);
            }

            double cumulative = 0.0;
            double dMax = 0.0;
            for (int i = 0; i < m; i++)
            {
                cumulative += wSq[i];
                double sRatio = cumulative / totalWSq;
                double expectedRatio = (i + 1.0) / m;
                double diff = Math.Abs(sRatio - expectedRatio);
                if (diff > dMax)
                {
                    dMax = diff;
                }
            }

            double critical5 = GetCusumSqCriticalValue(m, Alpha5Percent);
            if (!double.IsFinite(dMax) || !double.IsFinite(critical5))
            {
                return CreateUnassessedCusumSq(n, PairTradingReasonCodes.CusumSqDegenerateRecursiveResiduals);
            }

            bool rejectsAt5 = dMax > critical5;
            return new CusumSqResult(
                MaxStatistic: HonestValue<double?>.Calculated(dMax),
                CriticalValue5Percent: HonestValue<double?>.Calculated(critical5),
                RejectsStabilityAt5Percent: rejectsAt5,
                SampleSize: n);
        }
        finally
        {
            if (wSqBuffer is not null)
            {
                ArrayPool<double>.Shared.Return(wSqBuffer);
            }
        }
    }

    /// <summary>
    /// Computes the Durbin (1969) / Brown-Durbin-Evans (1975) CUSUMSQ critical value
    /// for <paramref name="recursiveResidualCount"/> m &gt;= 4 at 1%, 5%, or 10% significance.
    /// Uses floating-point m_eff = m / 2.0 - 1.0.
    /// </summary>
    internal static double GetCusumSqCriticalValue(int recursiveResidualCount, double significanceLevel = Alpha5Percent)
    {
        if (recursiveResidualCount < 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(recursiveResidualCount),
                recursiveResidualCount,
                "CUSUMSQ requires at least 4 recursive residuals.");
        }

        double numerator = significanceLevel switch
        {
            <= 0.01 + 1e-12 and >= 0.01 - 1e-12 => CusumSqScale1Percent,
            <= 0.05 + 1e-12 and >= 0.05 - 1e-12 => CusumSqScale5Percent,
            <= 0.10 + 1e-12 and >= 0.10 - 1e-12 => CusumSqScale10Percent,
            _ => throw new ArgumentOutOfRangeException(
                nameof(significanceLevel),
                significanceLevel,
                "CUSUMSQ significance level must be 0.01, 0.05, or 0.10."),
        };

        double mEff = recursiveResidualCount / 2.0 - 1.0;
        double root = Math.Sqrt(mEff + 1.0);
        return numerator / (root + 0.12 + 0.11 / root);
    }

    /// <summary>
    /// Computes the Chow F-test for a structural break in the bivariate OLS regression
    /// y_t = alpha + beta * x_t + eps_t at <paramref name="breakIndex"/> (or midpoint T / 2 when omitted).
    /// Throws <see cref="ArgumentOutOfRangeException"/> when an explicit <paramref name="breakIndex"/>
    /// leaves fewer than 3 observations on either side.
    /// </summary>
    internal static ChowTestResult ComputeChowTest(
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        ReadOnlySpan<DateOnly> tradingDates = default,
        int? breakIndex = null)
    {
        if (seriesY.Length != seriesX.Length)
        {
            throw new ArgumentException("Input series lengths must match for Chow F-test.");
        }

        if (!tradingDates.IsEmpty && tradingDates.Length != seriesY.Length)
        {
            throw new ArgumentException("Trading dates length must match series length for Chow F-test.");
        }

        int n = seriesY.Length;
        if (breakIndex.HasValue)
        {
            int idx = breakIndex.Value;
            if (idx < MinChowSubsampleSize || idx > n - MinChowSubsampleSize)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(breakIndex),
                    idx,
                    FormattableString.Invariant(
                        $"Chow break index must satisfy n1 >= {MinChowSubsampleSize} and n2 >= {MinChowSubsampleSize}."));
            }
        }

        if (n < 2 * MinChowSubsampleSize)
        {
            return CreateUnassessedChow(null, n / 2, n, PairTradingReasonCodes.InsufficientSample);
        }

        int k = breakIndex ?? (n / 2);
        DateOnly? breakDate = !tradingDates.IsEmpty ? tradingDates[k] : null;

        if (!AllFinite(seriesY) || !AllFinite(seriesX))
        {
            return CreateUnassessedChow(breakDate, k, n, PairTradingReasonCodes.NonFiniteInput);
        }

        if (!TryComputeSimpleOlsSsr(seriesY, seriesX, out double ssrPooled)
            || !TryComputeSimpleOlsSsr(seriesY.Slice(0, k), seriesX.Slice(0, k), out double ssr1)
            || !TryComputeSimpleOlsSsr(seriesY.Slice(k), seriesX.Slice(k), out double ssr2))
        {
            return CreateUnassessedChow(breakDate, k, n, PairTradingReasonCodes.ZeroVariance);
        }

        double unrestrictedSsr = ssr1 + ssr2;
        if (!double.IsFinite(unrestrictedSsr) || unrestrictedSsr <= VarianceZeroTolerance)
        {
            return CreateUnassessedChow(breakDate, k, n, PairTradingReasonCodes.ZeroResidualVariance);
        }

        double numeratorSsr = Math.Max(0.0, ssrPooled - unrestrictedSsr);
        double df2 = n - 4.0;
        double fStatistic = (numeratorSsr / 2.0) / (unrestrictedSsr / df2);
        if (!double.IsFinite(fStatistic) || fStatistic < 0.0)
        {
            return CreateUnassessedChow(breakDate, k, n, PairTradingReasonCodes.ZeroResidualVariance);
        }

        double pValue;
        if (fStatistic == 0.0)
        {
            pValue = 1.0;
        }
        else
        {
            double x = df2 / (df2 + 2.0 * fStatistic);
            pValue = DslSpecialFunctionsMath.IncBetaDouble(x, df2 / 2.0, 1.0);
        }

        if (!double.IsFinite(pValue))
        {
            return CreateUnassessedChow(breakDate, k, n, PairTradingReasonCodes.ZeroResidualVariance);
        }

        pValue = Math.Clamp(pValue, 0.0, 1.0);
        return new ChowTestResult(
            BreakDate: breakDate,
            BreakIndex: k,
            FStatistic: HonestValue<double?>.Calculated(fStatistic),
            PValue: HonestValue<double?>.Calculated(pValue),
            RejectsStabilityAt5Percent: pValue <= Alpha5Percent,
            SampleSize: n);
    }

    /// <summary>
    /// Computes the Gregory-Hansen (1996) residual-based cointegration test with an endogenous
    /// structural break over trimming range tau in [ceil(0.15 * T), floor(0.85 * T)].
    /// Supports Model C (LevelShift), Model C/T (LevelShiftWithTrend), and Model C/S (RegimeShift).
    /// </summary>
    internal static GregoryHansenResult ComputeGregoryHansen(
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        GregoryHansenModelType model = GregoryHansenModelType.LevelShift,
        ReadOnlySpan<DateOnly> tradingDates = default,
        InformationCriterionMode criterion = InformationCriterionMode.Aic,
        int maxBars = DefaultMaxGregoryHansenSampleSize,
        CancellationToken cancellationToken = default)
    {
        if (seriesY.Length != seriesX.Length)
        {
            throw new ArgumentException("Input series lengths must match for Gregory-Hansen test.");
        }

        if (!tradingDates.IsEmpty && tradingDates.Length != seriesY.Length)
        {
            throw new ArgumentException("Trading dates length must match series length for Gregory-Hansen test.");
        }

        if (!Enum.IsDefined(model))
        {
            throw new ArgumentOutOfRangeException(nameof(model), model, "Unsupported Gregory-Hansen model type.");
        }

        if (!Enum.IsDefined(criterion))
        {
            throw new ArgumentOutOfRangeException(nameof(criterion), criterion, "Unsupported information criterion mode.");
        }

        if (maxBars < PairTradingDefaults.MinGregoryHansenSampleSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBars),
                maxBars,
                FormattableString.Invariant(
                    $"Maximum Gregory-Hansen sample size must be at least {PairTradingDefaults.MinGregoryHansenSampleSize}."));
        }

        int n = seriesY.Length;
        (_, double crit5, _) = GetGregoryHansenCriticalValues(model);

        if (n < PairTradingDefaults.MinGregoryHansenSampleSize || n > maxBars)
        {
            return new GregoryHansenResult(
                Model: model,
                MinAdfStatistic: HonestValue<double?>.Unassessed(PairTradingReasonCodes.GregoryHansenSampleOutOfRange),
                EstimatedBreakDate: null,
                EstimatedBreakIndex: null,
                SelectedLag: 0,
                CriticalValue5Percent: HonestValue<double?>.Calculated(crit5),
                RejectsNullAt5Percent: false,
                SampleSize: n);
        }

        if (!AllFinite(seriesY) || !AllFinite(seriesX))
        {
            return new GregoryHansenResult(
                Model: model,
                MinAdfStatistic: HonestValue<double?>.Unassessed(PairTradingReasonCodes.NonFiniteInput),
                EstimatedBreakDate: null,
                EstimatedBreakIndex: null,
                SelectedLag: 0,
                CriticalValue5Percent: HonestValue<double?>.Calculated(crit5),
                RejectsNullAt5Percent: false,
                SampleSize: n);
        }

        if (!EngleGrangerKernel.TryComputeAdfScratchSizes(
                n,
                includeConstant: false,
                includeTrend: false,
                maxLagOverride: PairTradingDefaults.DefaultGregoryHansenMaxLag,
                out int adfMatrixLength,
                out int adfRhsLength,
                out int adfMaxCols,
                out _))
        {
            return new GregoryHansenResult(
                Model: model,
                MinAdfStatistic: HonestValue<double?>.Unassessed(PairTradingReasonCodes.GregoryHansenSampleOutOfRange),
                EstimatedBreakDate: null,
                EstimatedBreakIndex: null,
                SelectedLag: 0,
                CriticalValue5Percent: HonestValue<double?>.Calculated(crit5),
                RejectsNullAt5Percent: false,
                SampleSize: n);
        }

        int tauStart = (int)Math.Ceiling(0.15 * n);
        int tauEnd = (int)Math.Floor(0.85 * n);
        int cols = model == GregoryHansenModelType.LevelShift ? 3 : 4;

        Span<double> betaStorage = stackalloc double[4];
        Span<double> beta = betaStorage.Slice(0, cols);

        double[]? matrixPool = null;
        double[]? rhsPool = null;
        double[]? residPool = null;
        double[]? adfMatrixPool = null;
        double[]? adfRhsPool = null;
        double[]? adfSolutionPool = null;
        double[]? adfScratchPool = null;

        try
        {
            matrixPool = ArrayPool<double>.Shared.Rent(n * cols);
            rhsPool = ArrayPool<double>.Shared.Rent(n);
            residPool = ArrayPool<double>.Shared.Rent(n);
            adfMatrixPool = ArrayPool<double>.Shared.Rent(adfMatrixLength);
            adfRhsPool = ArrayPool<double>.Shared.Rent(adfRhsLength);
            adfSolutionPool = ArrayPool<double>.Shared.Rent(adfMaxCols);
            adfScratchPool = ArrayPool<double>.Shared.Rent(adfMaxCols);

            Span<double> matrix = matrixPool.AsSpan(0, n * cols);
            Span<double> rhs = rhsPool.AsSpan(0, n);
            Span<double> residuals = residPool.AsSpan(0, n);
            Span<double> adfMatrix = adfMatrixPool.AsSpan(0, adfMatrixLength);
            Span<double> adfRhs = adfRhsPool.AsSpan(0, adfRhsLength);
            Span<double> adfSolution = adfSolutionPool.AsSpan(0, adfMaxCols);
            Span<double> adfScratch = adfScratchPool.AsSpan(0, adfMaxCols);

            bool found = false;
            double bestStat = double.PositiveInfinity;
            int bestTau = -1;
            int bestLag = 0;

            int iter = 0;
            for (int tau = tauStart; tau <= tauEnd; tau++, iter++)
            {
                if ((iter % GregoryHansenCancellationInterval) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                PopulateGregoryHansenDesign(matrix, rhs, seriesY, seriesX, model, tau, n);

                if (!TrySolveLeastSquaresHouseholder(matrix, rhs, n, cols, beta))
                {
                    continue;
                }

                ComputeGregoryHansenResiduals(residuals, seriesY, seriesX, beta, model, tau, n);

                if (EngleGrangerKernel.TryComputeAdfStatisticWithScratch(
                        residuals,
                        includeConstant: false,
                        includeTrend: false,
                        maxLagOverride: PairTradingDefaults.DefaultGregoryHansenMaxLag,
                        criterion: criterion,
                        matrixBuffer: adfMatrix,
                        rhsBuffer: adfRhs,
                        solutionBuffer: adfSolution,
                        scratchBuffer: adfScratch,
                        out double adfStat,
                        out int selectedLag,
                        out _,
                        out _))
                {
                    // Strict inequality preserves smallest tau deterministically on ties.
                    if (!found || adfStat < bestStat)
                    {
                        found = true;
                        bestStat = adfStat;
                        bestTau = tau;
                        bestLag = selectedLag;
                    }
                }
            }

            if (!found)
            {
                return new GregoryHansenResult(
                    Model: model,
                    MinAdfStatistic: HonestValue<double?>.Unassessed(PairTradingReasonCodes.ZeroResidualVariance),
                    EstimatedBreakDate: null,
                    EstimatedBreakIndex: null,
                    SelectedLag: 0,
                    CriticalValue5Percent: HonestValue<double?>.Calculated(crit5),
                    RejectsNullAt5Percent: false,
                    SampleSize: n);
            }

            DateOnly? breakDate = !tradingDates.IsEmpty ? tradingDates[bestTau] : null;
            bool rejectsAt5 = bestStat <= crit5;

            return new GregoryHansenResult(
                Model: model,
                MinAdfStatistic: HonestValue<double?>.Calculated(bestStat),
                EstimatedBreakDate: breakDate,
                EstimatedBreakIndex: bestTau,
                SelectedLag: bestLag,
                CriticalValue5Percent: HonestValue<double?>.Calculated(crit5),
                RejectsNullAt5Percent: rejectsAt5,
                SampleSize: n);
        }
        finally
        {
            if (matrixPool is not null)
            {
                ArrayPool<double>.Shared.Return(matrixPool);
            }

            if (rhsPool is not null)
            {
                ArrayPool<double>.Shared.Return(rhsPool);
            }

            if (residPool is not null)
            {
                ArrayPool<double>.Shared.Return(residPool);
            }

            if (adfMatrixPool is not null)
            {
                ArrayPool<double>.Shared.Return(adfMatrixPool);
            }

            if (adfRhsPool is not null)
            {
                ArrayPool<double>.Shared.Return(adfRhsPool);
            }

            if (adfSolutionPool is not null)
            {
                ArrayPool<double>.Shared.Return(adfSolutionPool);
            }

            if (adfScratchPool is not null)
            {
                ArrayPool<double>.Shared.Return(adfScratchPool);
            }
        }
    }

    /// <summary>
    /// Returns Gregory-Hansen (1996) Table 1 asymptotic critical values (1%, 5%, 10%)
    /// for m = 1 regressor under the specified structural break model.
    /// </summary>
    internal static (double Critical1Percent, double Critical5Percent, double Critical10Percent) GetGregoryHansenCriticalValues(
        GregoryHansenModelType model)
    {
        return model switch
        {
            GregoryHansenModelType.LevelShift => (GhModelCCrit1, GhModelCCrit5, GhModelCCrit10),
            GregoryHansenModelType.LevelShiftWithTrend => (GhModelCtCrit1, GhModelCtCrit5, GhModelCtCrit10),
            GregoryHansenModelType.RegimeShift => (GhModelCsCrit1, GhModelCsCrit5, GhModelCsCrit10),
            _ => throw new ArgumentOutOfRangeException(nameof(model), model, "Unsupported Gregory-Hansen model type."),
        };
    }

    private static void PopulateGregoryHansenDesign(
        Span<double> matrix,
        Span<double> rhs,
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        GregoryHansenModelType model,
        int tau,
        int n)
    {
        // Column-major layout: element (row, col) is at col * n + row.
        int col1Offset = n;
        int col2Offset = 2 * n;
        int col3Offset = 3 * n;

        if (model == GregoryHansenModelType.LevelShift)
        {
            // Model C: [1, phi, x_t]
            for (int t = 0; t < n; t++)
            {
                double phi = t >= tau ? 1.0 : 0.0;
                matrix[t] = 1.0;
                matrix[col1Offset + t] = phi;
                matrix[col2Offset + t] = seriesX[t];
                rhs[t] = seriesY[t];
            }
        }
        else if (model == GregoryHansenModelType.LevelShiftWithTrend)
        {
            // Model C/T: [1, phi, t, x_t]
            for (int t = 0; t < n; t++)
            {
                double phi = t >= tau ? 1.0 : 0.0;
                matrix[t] = 1.0;
                matrix[col1Offset + t] = phi;
                matrix[col2Offset + t] = t + 1.0;
                matrix[col3Offset + t] = seriesX[t];
                rhs[t] = seriesY[t];
            }
        }
        else
        {
            // Model C/S: [1, phi, x_t, x_t * phi]
            for (int t = 0; t < n; t++)
            {
                double phi = t >= tau ? 1.0 : 0.0;
                double xt = seriesX[t];
                matrix[t] = 1.0;
                matrix[col1Offset + t] = phi;
                matrix[col2Offset + t] = xt;
                matrix[col3Offset + t] = xt * phi;
                rhs[t] = seriesY[t];
            }
        }
    }

    private static void ComputeGregoryHansenResiduals(
        Span<double> residuals,
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        ReadOnlySpan<double> beta,
        GregoryHansenModelType model,
        int tau,
        int n)
    {
        double b0 = beta[0];
        double b1 = beta[1];
        double b2 = beta[2];

        if (model == GregoryHansenModelType.LevelShift)
        {
            for (int t = 0; t < n; t++)
            {
                double phi = t >= tau ? 1.0 : 0.0;
                residuals[t] = seriesY[t] - (b0 + b1 * phi + b2 * seriesX[t]);
            }
        }
        else if (model == GregoryHansenModelType.LevelShiftWithTrend)
        {
            double b3 = beta[3];
            for (int t = 0; t < n; t++)
            {
                double phi = t >= tau ? 1.0 : 0.0;
                residuals[t] = seriesY[t] - (b0 + b1 * phi + b2 * (t + 1.0) + b3 * seriesX[t]);
            }
        }
        else
        {
            double b3 = beta[3];
            for (int t = 0; t < n; t++)
            {
                double phi = t >= tau ? 1.0 : 0.0;
                double xt = seriesX[t];
                residuals[t] = seriesY[t] - (b0 + b1 * phi + b2 * xt + b3 * xt * phi);
            }
        }
    }

    private static bool TrySolveLeastSquaresHouseholder(
        Span<double> matrix,
        Span<double> rhs,
        int rows,
        int cols,
        Span<double> solution)
    {
        for (int k = 0; k < cols; k++)
        {
            int colOffset = k * rows;
            double normSq = 0.0;
            for (int i = k; i < rows; i++)
            {
                double val = matrix[colOffset + i];
                normSq += val * val;
            }

            if (!double.IsFinite(normSq) || normSq <= VarianceZeroTolerance)
            {
                return false;
            }

            double norm = Math.Sqrt(normSq);
            double x0 = matrix[colOffset + k];
            double alpha = x0 >= 0.0 ? -norm : norm;
            double v0 = x0 - alpha;
            double vNormSq = v0 * v0 + (normSq - x0 * x0);

            if (!double.IsFinite(vNormSq))
            {
                return false;
            }

            if (vNormSq <= VarianceZeroTolerance)
            {
                matrix[colOffset + k] = alpha;
                continue;
            }

            double factor = 2.0 / vNormSq;
            matrix[colOffset + k] = v0;

            for (int j = k + 1; j < cols; j++)
            {
                int jOffset = j * rows;
                double dot = 0.0;
                for (int i = k; i < rows; i++)
                {
                    dot += matrix[colOffset + i] * matrix[jOffset + i];
                }

                double scale = factor * dot;
                for (int i = k; i < rows; i++)
                {
                    matrix[jOffset + i] -= scale * matrix[colOffset + i];
                }
            }

            double rhsDot = 0.0;
            for (int i = k; i < rows; i++)
            {
                rhsDot += matrix[colOffset + i] * rhs[i];
            }

            double rhsScale = factor * rhsDot;
            for (int i = k; i < rows; i++)
            {
                rhs[i] -= rhsScale * matrix[colOffset + i];
            }

            matrix[colOffset + k] = alpha;
        }

        // Back-substitution on upper-triangular R.
        for (int i = cols - 1; i >= 0; i--)
        {
            double diag = matrix[i * rows + i];
            if (!double.IsFinite(diag) || Math.Abs(diag) <= PivotingZeroTolerance)
            {
                return false;
            }

            double sum = rhs[i];
            for (int j = i + 1; j < cols; j++)
            {
                sum -= matrix[j * rows + i] * solution[j];
            }

            double val = sum / diag;
            if (!double.IsFinite(val))
            {
                return false;
            }

            solution[i] = val;
        }

        return true;
    }

    private static bool TryComputeSimpleOlsSsr(
        ReadOnlySpan<double> seriesY,
        ReadOnlySpan<double> seriesX,
        out double ssr)
    {
        int n = seriesY.Length;
        double sumX = 0.0;
        double sumY = 0.0;
        for (int i = 0; i < n; i++)
        {
            sumX += seriesX[i];
            sumY += seriesY[i];
        }

        double meanX = sumX / n;
        double meanY = sumY / n;

        double sxx = 0.0;
        double sxy = 0.0;
        for (int i = 0; i < n; i++)
        {
            double dx = seriesX[i] - meanX;
            double dy = seriesY[i] - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
        }

        double relativeTol = RecursiveDenominatorTolerance * Math.Max(1.0, n * meanX * meanX);
        if (!double.IsFinite(sxx) || !double.IsFinite(sxy) || sxx <= relativeTol)
        {
            ssr = 0.0;
            return false;
        }

        double slope = sxy / sxx;
        double intercept = meanY - slope * meanX;
        if (!double.IsFinite(slope) || !double.IsFinite(intercept))
        {
            ssr = 0.0;
            return false;
        }

        double sumSq = 0.0;
        for (int i = 0; i < n; i++)
        {
            double r = seriesY[i] - (intercept + slope * seriesX[i]);
            sumSq += r * r;
        }

        if (!double.IsFinite(sumSq))
        {
            ssr = 0.0;
            return false;
        }

        ssr = sumSq;
        return true;
    }

    private static double ComputeFirstDifferencesAndVariance(
        ReadOnlySpan<double> series,
        Span<double> diffs)
    {
        int m = diffs.Length;
        double sum = 0.0;
        for (int i = 0; i < m; i++)
        {
            double d = series[i + 1] - series[i];
            diffs[i] = d;
            sum += d;
        }

        double mean = sum / m;
        double sumSq = 0.0;
        for (int i = 0; i < m; i++)
        {
            double centered = diffs[i] - mean;
            sumSq += centered * centered;
        }

        return sumSq / m;
    }

    private static bool AllFinite(ReadOnlySpan<double> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (!double.IsFinite(values[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static PairVarianceRatioTestResult CreateUnassessedVarianceRatio(
        int lagQ,
        int sampleSize,
        string reason)
    {
        return new PairVarianceRatioTestResult(
            LagQ: lagQ,
            VarianceRatio: HonestValue<double?>.Unassessed(reason),
            ZStatistic: HonestValue<double?>.Unassessed(reason),
            PValue: HonestValue<double?>.Unassessed(reason),
            SampleSize: sampleSize);
    }

    private static CusumSqResult CreateUnassessedCusumSq(int sampleSize, string reason)
    {
        return new CusumSqResult(
            MaxStatistic: HonestValue<double?>.Unassessed(reason),
            CriticalValue5Percent: HonestValue<double?>.Unassessed(reason),
            RejectsStabilityAt5Percent: false,
            SampleSize: sampleSize);
    }

    private static ChowTestResult CreateUnassessedChow(
        DateOnly? breakDate,
        int breakIndex,
        int sampleSize,
        string reason)
    {
        return new ChowTestResult(
            BreakDate: breakDate,
            BreakIndex: breakIndex,
            FStatistic: HonestValue<double?>.Unassessed(reason),
            PValue: HonestValue<double?>.Unassessed(reason),
            RejectsStabilityAt5Percent: false,
            SampleSize: sampleSize);
    }
}
