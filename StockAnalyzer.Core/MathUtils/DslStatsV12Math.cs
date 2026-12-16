using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Pure-C# v12 statistics, econometrics, copula, time-series similarity, and regularized regression
/// kernels for StockAnalyzer DSL (<c>stat_psr</c>, <c>stat_beta_down</c>, <c>stat_beta_up</c>,
/// <c>stat_dcc_corr</c>, <c>stat_matrix_profile</c>, <c>stat_frechet_dist</c>,
/// <c>stat_copula_t_cdf</c>, <c>stat_copula_clayton_cdf</c>, <c>stat_wasserstein_1d</c>,
/// <c>reg_lasso_fit</c>).
/// Zero-allocation on small paths via <c>stackalloc</c>; any scratch workspace exceeding
/// <see cref="MathBufferLimits.StackAllocThreshold"/> (512 doubles) is rented from
/// <see cref="LargeBufferPool{T}"/> with <c>try/finally</c> return for 256 KiB stack safety.
/// </summary>
public static class DslStatsV12Math
{
    private const double MinPsrStdDev = 1e-12;
    private const double MinPsrRadicand = 1e-12;
    private const double FlatSubsequenceRelEpsilon = 1e-12;
    private const double FlatSubsequenceAbsFloor = 1e-300;
    private const double StompCancellationFactor = 1e6;
    private const int StompRefreshInterval = 32;
    private const double LassoZeroGramEpsilon = 1e-24;
    private const double CopulaTQuadratureTol = 1e-10;
    private const decimal CopulaTGaussianFallbackNu = 10_000m;
    private const decimal CopulaClaytonSmallTheta = 1e-6m;
    private const decimal CopulaClaytonLargeTheta = 10_000m;
    private const decimal CopulaGaussMaxAbsRho = 0.9999999m;
    private const int MinLassoMaxIter = 1;
    private const int MaxLassoMaxIter = 5_000;

    /// <summary>
    /// Computes the Probabilistic Sharpe Ratio <c>PSR(SR*)</c> for a window of per-bar returns
    /// (<c>returns.Length &gt;= 4</c>, non-annualized).
    /// </summary>
    public static MathResult<decimal> StatPsr(
        scoped ReadOnlySpan<double> returns,
        double srBenchmark,
        ref DslExecutionBudget budget)
    {
        int n = returns.Length;
        if (n < NormalityAndTailMath.MinTailStatisticCount)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!double.IsFinite(srBenchmark) || !DslV12MathLimits.TryValidateFinite(returns))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (!budget.TryConsumeOps((long)n * 4L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (!WindowMoments.TryCompute(returns, FlatWindowRule.Returns, out WindowMoments moments))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        double sampleStd = moments.SampleStandardDeviation;
        if (!double.IsFinite(sampleStd))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (sampleStd <= MinPsrStdDev)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DivisionByZero);
        }

        double sr = moments.Mean / sampleStd;
        double skew = moments.SampleSkewness;
        double excessKurt = moments.SampleExcessKurtosis;
        if (!double.IsFinite(sr) || !double.IsFinite(skew) || !double.IsFinite(excessKurt))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        double radicand = 1.0 - (skew * sr) + (((excessKurt + 2.0) / 4.0) * sr * sr);
        if (!double.IsFinite(radicand))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (radicand <= MinPsrRadicand)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        double psr = NormalityAndTailMath.ProbabilisticSharpeRatio(sr, srBenchmark, skew, excessKurt, n);
        return DslElementaryMath.NarrowDouble(psr);
    }

    /// <summary>
    /// Exact decimal downside conditional beta (<c>bench &lt; 0</c>, excluding zero benchmark bars),
    /// aligned with <see cref="AsymmetricRiskMath.ConditionalBeta"/>.
    /// </summary>
    public static MathResult<decimal> StatBetaDown(
        scoped ReadOnlySpan<decimal> asset,
        scoped ReadOnlySpan<decimal> bench,
        ref DslExecutionBudget budget)
        => ComputeConditionalBeta(asset, bench, BenchmarkRegime.Down, ref budget);

    /// <summary>
    /// Exact decimal upside conditional beta (<c>bench &gt; 0</c>, excluding zero benchmark bars),
    /// aligned with <see cref="AsymmetricRiskMath.ConditionalBeta"/>.
    /// </summary>
    public static MathResult<decimal> StatBetaUp(
        scoped ReadOnlySpan<decimal> asset,
        scoped ReadOnlySpan<decimal> bench,
        ref DslExecutionBudget budget)
        => ComputeConditionalBeta(asset, bench, BenchmarkRegime.Up, ref budget);

    private static MathResult<decimal> ComputeConditionalBeta(
        scoped ReadOnlySpan<decimal> asset,
        scoped ReadOnlySpan<decimal> bench,
        BenchmarkRegime regime,
        ref DslExecutionBudget budget)
    {
        if (asset.Length != bench.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        int n = asset.Length;
        if (n < AsymmetricRiskMath.MinConditionalBetaCount)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps((long)n * 2L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            int count = 0;
            decimal sumAsset = 0m;
            decimal sumBench = 0m;
            for (int i = 0; i < n; i++)
            {
                decimal bVal = bench[i];
                bool inRegime = regime == BenchmarkRegime.Down ? bVal < 0m : bVal > 0m;
                if (inRegime)
                {
                    count++;
                    sumAsset += asset[i];
                    sumBench += bVal;
                }
            }

            if (count < AsymmetricRiskMath.MinConditionalBetaCount)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            decimal meanAsset = sumAsset / count;
            decimal meanBench = sumBench / count;
            decimal cross = 0m;
            decimal benchSquares = 0m;
            for (int i = 0; i < n; i++)
            {
                decimal bVal = bench[i];
                bool inRegime = regime == BenchmarkRegime.Down ? bVal < 0m : bVal > 0m;
                if (inRegime)
                {
                    decimal db = bVal - meanBench;
                    cross += (asset[i] - meanAsset) * db;
                    benchSquares += db * db;
                }
            }

            decimal sampleVar = benchSquares / (count - 1m);
            if (sampleVar <= ReturnStatistics.DecimalVarianceEpsilon)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            decimal beta = cross / benchSquares;
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(beta));
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// Computes the Engle (2002) 1-step-ahead conditional correlation <c>Q_{t|t-1}</c> at the end
    /// of the return windows <paramref name="r1"/> and <paramref name="r2"/>, delegating to
    /// <see cref="GrangerDccMath.ComputeDccCorrelation"/>.
    /// </summary>
    public static MathResult<decimal> StatDccCorr(
        scoped ReadOnlySpan<double> r1,
        scoped ReadOnlySpan<double> r2,
        ref DslExecutionBudget budget)
    {
        if (r1.Length != r2.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        int n = r1.Length;
        if (n < 4)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!DslV12MathLimits.TryValidateFinite(r1) || !DslV12MathLimits.TryValidateFinite(r2))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (!budget.TryConsumeOps((long)n * 4L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double rho = GrangerDccMath.ComputeDccCorrelation(r1, r2);
        return DslElementaryMath.NarrowDouble(rho);
    }

    /// <summary>
    /// Computes the causal Left Matrix Profile (STOMP-left with periodic refresh and cancellation fallback)
    /// of <paramref name="prices"/> with subsequence length <paramref name="m"/>
    /// (<c>4 &lt;= m &lt;= n / 2</c>, <c>n &lt;= 384</c>).
    /// Prefix-invariant: <c>output[i]</c> depends solely on <c>prices[0 .. i + m - 1]</c>.
    /// Entries with no valid left candidate (<c>i &lt;= floor(m / 4)</c>) or flat windows receive <paramref name="fill"/>.
    /// </summary>
    public static MathErrorCode StatMatrixProfile(
        scoped ReadOnlySpan<double> prices,
        int m,
        decimal fill,
        scoped Span<decimal> output,
        ref DslExecutionBudget budget)
    {
        int n = prices.Length;
        if (n > DslV12MathLimits.MaxMatrixProfileLength)
        {
            return MathErrorCode.BudgetExceeded;
        }

        if (n < 8 || m < 4 || m > n / 2)
        {
            return MathErrorCode.DomainError;
        }

        int outLen = n - m + 1;
        if (output.Length < outLen)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(prices))
        {
            return MathErrorCode.NonFiniteResult;
        }

        // Charge upfront for O(outLen * m) causal window statistics (2 passes per window).
        if (!budget.TryConsumeOps((long)outLen * m * 2L))
        {
            return MathErrorCode.BudgetExceeded;
        }

        int zEx = m / 4;
        decimal normalizedFill = DslElementaryMath.NormalizeZero(fill);
        int totalWorkLen = n + (3 * outLen);

        double[]? rented = totalWorkLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWorkLen)
            : null;
        try
        {
            Span<double> work = rented != null
                ? rented.AsSpan(0, totalWorkLen)
                : stackalloc double[totalWorkLen];
            Span<double> shifted = work.Slice(0, n);
            Span<double> means = work.Slice(n, outLen);
            Span<double> sigmas = work.Slice(n + outLen, outLen);
            Span<double> qt = work.Slice(n + (2 * outLen), outLen);

            // Shift by prices[0] (strictly causal) to reduce cancellation on large price levels.
            double anchor = prices[0];
            for (int k = 0; k < n; k++)
            {
                double v = prices[k] - anchor;
                if (!double.IsFinite(v))
                {
                    return MathErrorCode.NonFiniteResult;
                }
                shifted[k] = v;
            }

            double invM = 1.0 / m;
            for (int i = 0; i < outLen; i++)
            {
                double sum = 0.0;
                for (int u = 0; u < m; u++)
                {
                    sum += shifted[i + u];
                }

                double mu = sum * invM;
                double varSum = 0.0;
                for (int u = 0; u < m; u++)
                {
                    double d = shifted[i + u] - mu;
                    varSum += d * d;
                }

                double sigma = Math.Sqrt(varSum * invM);
                if (!double.IsFinite(mu) || !double.IsFinite(sigma))
                {
                    return MathErrorCode.NonFiniteResult;
                }

                means[i] = mu;
                sigmas[i] = sigma;
            }

            output[0] = normalizedFill;

            for (int i = 1; i < outLen; i++)
            {
                if (!budget.TryConsumeOps((long)(2 * i) + m))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                bool refreshRow = (i % StompRefreshInterval) == 0;
                if (refreshRow)
                {
                    for (int j = 0; j < i; j++)
                    {
                        double dot = 0.0;
                        for (int u = 0; u < m; u++)
                        {
                            dot += shifted[i + u] * shifted[j + u];
                        }
                        qt[j] = dot;
                    }
                }
                else
                {
                    double xEnter = shifted[i + m - 1];
                    double xLeave = shifted[i - 1];
                    for (int j = i - 1; j >= 1; j--)
                    {
                        qt[j] = qt[j - 1] - (xLeave * shifted[j - 1]) + (xEnter * shifted[j + m - 1]);
                    }

                    double dot0 = 0.0;
                    for (int u = 0; u < m; u++)
                    {
                        dot0 += shifted[i + u] * shifted[u];
                    }
                    qt[0] = dot0;
                }

                int maxJ = i - zEx - 1;
                double meanI = means[i];
                double sigmaI = sigmas[i];
                double flatTolI = Math.Max(FlatSubsequenceAbsFloor, FlatSubsequenceRelEpsilon * (Math.Abs(meanI) + Math.Abs(anchor)));
                if (maxJ < 0 || sigmaI <= flatTolI)
                {
                    output[i] = normalizedFill;
                    continue;
                }

                double bestDist = double.PositiveInfinity;
                for (int j = 0; j <= maxJ; j++)
                {
                    double meanJ = means[j];
                    double sigmaJ = sigmas[j];
                    double flatTolJ = Math.Max(FlatSubsequenceAbsFloor, FlatSubsequenceRelEpsilon * (Math.Abs(meanJ) + Math.Abs(anchor)));
                    if (sigmaJ <= flatTolJ)
                    {
                        continue;
                    }

                    double denom = m * sigmaI * sigmaJ;
                    double rawNum = qt[j] - (m * meanI * meanJ);
                    double corr;
                    if (Math.Abs(qt[j]) > StompCancellationFactor * denom)
                    {
                        // Direct causal centered dot product avoids catastrophic cancellation on trending series.
                        double centeredDot = 0.0;
                        for (int u = 0; u < m; u++)
                        {
                            centeredDot += (shifted[i + u] - meanI) * (shifted[j + u] - meanJ);
                        }
                        corr = centeredDot / denom;
                    }
                    else
                    {
                        corr = rawNum / denom;
                    }

                    if (!double.IsFinite(corr))
                    {
                        return MathErrorCode.NonFiniteResult;
                    }

                    corr = Math.Clamp(corr, -1.0, 1.0);
                    double dist = Math.Sqrt(Math.Max(0.0, 2.0 * m * (1.0 - corr)));
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                    }
                }

                if (double.IsPositiveInfinity(bestDist))
                {
                    output[i] = normalizedFill;
                }
                else
                {
                    MathErrorCode narrowErr = DslV12MathLimits.TryNarrowToDecimal(bestDist, out decimal dVal);
                    if (narrowErr != MathErrorCode.None)
                    {
                        return narrowErr;
                    }

                    output[i] = dVal;
                }
            }

            return MathErrorCode.None;
        }
        finally
        {
            if (rented != null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    /// <summary>
    /// Computes the 1D Discrete Frechet Distance between <paramref name="p"/> and <paramref name="q"/>
    /// (<c>p.Length * q.Length &lt;= 65,536</c>), delegating to <see cref="FrechetMath.CalculateDiscreteFrechetDistance"/>.
    /// </summary>
    public static MathResult<decimal> StatFrechetDist(
        scoped ReadOnlySpan<double> p,
        scoped ReadOnlySpan<double> q,
        ref DslExecutionBudget budget)
    {
        if (p.Length == 0 || q.Length == 0)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        long cells = (long)p.Length * q.Length;
        if (cells > DslV12MathLimits.MaxFrechetGridCells)
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (!DslV12MathLimits.TryValidateFinite(p) || !DslV12MathLimits.TryValidateFinite(q))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (!budget.TryConsumeOps(cells))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double dist = FrechetMath.CalculateDiscreteFrechetDistance(p, q);
        return DslElementaryMath.NarrowDouble(dist);
    }

    /// <summary>
    /// Evaluates the bivariate Student-t copula CDF <c>C_t(u, v; rho, nu)</c> via the exact
    /// Plackett-Genz 1D integral identity with cancellation-free <c>phi</c> substitution and
    /// <see cref="DslQuadratureMath.QuadGk21{TFunc}"/>.
    /// </summary>
    public static MathResult<decimal> StatCopulaTCdf(
        decimal u,
        decimal v,
        decimal rho,
        decimal nu,
        ref DslExecutionBudget budget)
    {
        if (u < 0m || u > 1m || v < 0m || v > 1m || rho <= -1m || rho >= 1m || nu <= 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (u == 0m || v == 0m)
        {
            return MathResult<decimal>.Ok(0m);
        }

        if (u == 1m)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(v));
        }

        if (v == 1m)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(u));
        }

        if (nu > CopulaTGaussianFallbackNu)
        {
            if (Math.Abs(rho) >= CopulaGaussMaxAbsRho)
            {
                decimal clampedRho = rho > 0m ? CopulaGaussMaxAbsRho - 1e-7m : -(CopulaGaussMaxAbsRho - 1e-7m);
                return DslProbabilityDistributionsMath.CopulaGaussCdf(u, v, clampedRho);
            }

            return DslProbabilityDistributionsMath.CopulaGaussCdf(u, v, rho);
        }

        MathResult<decimal> huRes = DslProbabilityDistributionsMath.StudentTIcdf(u, nu, ref budget);
        if (!huRes.IsOk)
        {
            return huRes;
        }

        MathResult<decimal> kvRes = DslProbabilityDistributionsMath.StudentTIcdf(v, nu, ref budget);
        if (!kvRes.IsOk)
        {
            return kvRes;
        }

        double h = (double)huRes.Value;
        double k = (double)kvRes.Value;
        double dRho = (double)rho;
        double dNu = (double)nu;
        double ud = (double)u;
        double vd = (double)v;

        double lowerBound = Math.Max(0.0, ud + vd - 1.0);
        double upperBound = Math.Min(ud, vd);
        double quadTol = Math.Max(DslTolerance.MinTol, CopulaTQuadratureTol * Math.Min(1.0, upperBound));

        double cdf;
        if (dRho >= 0.0)
        {
            // Substitute phi = pi/2 - theta in [0, 2 * asin(sqrt(0.5 * (1 - rho)))] to avoid pi/2 - asin(rho) cancellation.
            double phiMax = 2.0 * Math.Asin(Math.Sqrt(0.5 * (1.0 - dRho)));
            var integrand = new CopulaTUpperPhiIntegrand(h, k, dNu);
            MathResult<double> integral = DslQuadratureMath.QuadGk21(
                integrand,
                0.0,
                phiMax,
                quadTol,
                ref budget);
            if (!integral.IsOk)
            {
                return MathResult<decimal>.Fail(integral.Error);
            }

            cdf = upperBound - integral.Value;
        }
        else
        {
            // Substitute phi = theta + pi/2 in [0, 2 * asin(sqrt(0.5 * (1 + rho)))] to avoid cancellation near rho -> -1.
            double phiMax = 2.0 * Math.Asin(Math.Sqrt(0.5 * (1.0 + dRho)));
            var integrand = new CopulaTLowerPhiIntegrand(h, k, dNu);
            MathResult<double> integral = DslQuadratureMath.QuadGk21(
                integrand,
                0.0,
                phiMax,
                quadTol,
                ref budget);
            if (!integral.IsOk)
            {
                return MathResult<decimal>.Fail(integral.Error);
            }

            cdf = lowerBound + integral.Value;
        }

        if (!double.IsFinite(cdf))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        return DslElementaryMath.NarrowDouble(Math.Clamp(cdf, lowerBound, upperBound));
    }

    /// <summary>
    /// Evaluates the bivariate Clayton copula CDF <c>C(u, v; theta)</c> for <c>theta &gt;= 0</c>
    /// with overflow-safe log-space evaluation and second-order small-theta asymptotics.
    /// </summary>
    public static MathResult<decimal> StatCopulaClaytonCdf(decimal u, decimal v, decimal theta)
    {
        if (u < 0m || u > 1m || v < 0m || v > 1m || theta < 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (u == 0m || v == 0m)
        {
            return MathResult<decimal>.Ok(0m);
        }

        if (u == 1m)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(v));
        }

        if (v == 1m)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(u));
        }

        double ud = (double)u;
        double vd = (double)v;
        double lowerBound = Math.Max(0.0, ud + vd - 1.0);
        double upperBound = Math.Min(ud, vd);

        if (theta == 0m)
        {
            return DslElementaryMath.NarrowDouble(Math.Clamp(ud * vd, lowerBound, upperBound));
        }

        if (theta > CopulaClaytonLargeTheta)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(u <= v ? u : v));
        }

        double th = (double)theta;
        double lnU = Math.Log(ud);
        double lnV = Math.Log(vd);

        double cdf;
        if (theta < CopulaClaytonSmallTheta)
        {
            // Second-order expansion in theta: preserves full binary64 precision near theta -> 0.
            double prod = lnU * lnV;
            double corr = (th * prod) * (1.0 - (0.5 * th * (lnU + lnV + prod)));
            cdf = ud * vd * (1.0 + corr);
        }
        else
        {
            double a = -th * lnU;
            double b = -th * lnV;
            double mMax = Math.Max(a, b);
            double sumTerm = Math.Exp(a - mMax) + Math.Exp(b - mMax) - Math.Exp(-mMax);
            if (!(sumTerm > 0.0) || !double.IsFinite(sumTerm))
            {
                return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            }

            double logCdf = -(mMax + Math.Log(sumTerm)) / th;
            cdf = Math.Exp(logCdf);
        }

        if (!double.IsFinite(cdf))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        return DslElementaryMath.NarrowDouble(Math.Clamp(cdf, lowerBound, upperBound));
    }

    /// <summary>
    /// Computes the exact 1D 1-Wasserstein (Earth Mover's) distance between empirical distributions
    /// <paramref name="x"/> and <paramref name="y"/> via two-pointer empirical CDF integration.
    /// </summary>
    public static MathResult<decimal> StatWasserstein1d(
        scoped ReadOnlySpan<double> x,
        scoped ReadOnlySpan<double> y,
        ref DslExecutionBudget budget)
    {
        int n = x.Length;
        int m = y.Length;
        if (n == 0 || m == 0)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!DslV12MathLimits.TryValidateFinite(x) || !DslV12MathLimits.TryValidateFinite(y))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        long sortOps = ((long)n * 10L) + ((long)m * 10L) + n + m;
        if (!budget.TryConsumeOps(sortOps))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        int totalLen = n + m;
        double[]? rented = totalLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalLen)
            : null;
        try
        {
            Span<double> work = rented != null
                ? rented.AsSpan(0, totalLen)
                : stackalloc double[totalLen];
            Span<double> sx = work.Slice(0, n);
            Span<double> sy = work.Slice(n, m);
            x.CopyTo(sx);
            y.CopyTo(sy);
            sx.Sort();
            sy.Sort();

            int i = 0;
            int j = 0;
            double invN = 1.0 / n;
            double invM = 1.0 / m;
            double prevT = sx[0] <= sy[0] ? sx[0] : sy[0];
            double dist = 0.0;

            while (i < n || j < m)
            {
                double nextT;
                if (i < n && j < m)
                {
                    nextT = sx[i] <= sy[j] ? sx[i] : sy[j];
                }
                else if (i < n)
                {
                    nextT = sx[i];
                }
                else
                {
                    nextT = sy[j];
                }

                double dt = nextT - prevT;
                if (dt > 0.0)
                {
                    double fx = i * invN;
                    double fy = j * invM;
                    dist += Math.Abs(fx - fy) * dt;
                    if (double.IsNaN(dist))
                    {
                        return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
                    }

                    if (double.IsInfinity(dist))
                    {
                        return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
                    }
                }

                while (i < n && sx[i] <= nextT)
                {
                    i++;
                }

                while (j < m && sy[j] <= nextT)
                {
                    j++;
                }

                prevT = nextT;
            }

            return DslElementaryMath.NarrowDouble(dist);
        }
        finally
        {
            if (rented != null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    /// <summary>
    /// Fits L1-penalized linear regression (Lasso) minimizing
    /// <c>(1 / (2n)) ||y - beta_0 * 1 - X * beta||_2^2 + lambda * ||beta||_1</c>
    /// via precomputed Gram matrix and deterministic cyclic coordinate descent.
    /// Writes <c>[beta_0, beta_1, ..., beta_p]</c> into <paramref name="betaOut"/>.
    /// </summary>
    public static MathErrorCode RegLassoFit(
        scoped ReadOnlySpan<double> x,
        scoped ReadOnlySpan<double> y,
        int n,
        int p,
        double lambda,
        double tol,
        int maxIter,
        scoped Span<double> betaOut,
        ref DslExecutionBudget budget)
    {
        if (n < 2 || p < 1 || p > DslLinearAlgebraMath.MaxMatrixDim)
        {
            return MathErrorCode.DomainError;
        }

        if (y.Length != n || (long)x.Length != (long)n * p || betaOut.Length < p + 1)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(lambda) || !double.IsFinite(tol))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (lambda <= 0.0 || tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol || maxIter < MinLassoMaxIter || maxIter > MaxLassoMaxIter)
        {
            return MathErrorCode.DomainError;
        }

        if (!DslV12MathLimits.TryValidateFinite(x) || !DslV12MathLimits.TryValidateFinite(y))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (!budget.TryConsumeOps((long)n * p * p))
        {
            return MathErrorCode.BudgetExceeded;
        }

        // p <= 16: total stackalloc = p*p + 3*p <= 304 doubles (well below 512).
        Span<double> meanX = stackalloc double[p];
        meanX.Clear();
        double meanY = 0.0;
        for (int i = 0; i < n; i++)
        {
            meanY += y[i];
            int rowOff = i * p;
            for (int j = 0; j < p; j++)
            {
                meanX[j] += x[rowOff + j];
            }
        }

        double invN = 1.0 / n;
        meanY *= invN;
        for (int j = 0; j < p; j++)
        {
            meanX[j] *= invN;
            if (!double.IsFinite(meanX[j]))
            {
                return MathErrorCode.NonFiniteResult;
            }
        }

        if (!double.IsFinite(meanY))
        {
            return MathErrorCode.NonFiniteResult;
        }

        Span<double> gram = stackalloc double[p * p];
        Span<double> cVec = stackalloc double[p];
        gram.Clear();
        cVec.Clear();

        for (int i = 0; i < n; i++)
        {
            double yc = y[i] - meanY;
            int rowOff = i * p;
            for (int j = 0; j < p; j++)
            {
                double xj = x[rowOff + j] - meanX[j];
                cVec[j] += xj * yc;
                int gRow = j * p;
                for (int k = j; k < p; k++)
                {
                    gram[gRow + k] += xj * (x[rowOff + k] - meanX[k]);
                }
            }
        }

        for (int j = 0; j < p; j++)
        {
            cVec[j] *= invN;
            if (!double.IsFinite(cVec[j]))
            {
                return MathErrorCode.NonFiniteResult;
            }

            int gRow = j * p;
            for (int k = j; k < p; k++)
            {
                double v = gram[gRow + k] * invN;
                if (!double.IsFinite(v))
                {
                    return MathErrorCode.NonFiniteResult;
                }

                gram[gRow + k] = v;
                gram[(k * p) + j] = v;
            }
        }

        Span<double> beta = stackalloc double[p];
        beta.Clear();

        bool converged = false;
        long iterOps = ((long)p * p) + p;
        for (int iter = 0; iter < maxIter; iter++)
        {
            if (!budget.TryConsumeOps(iterOps))
            {
                return MathErrorCode.BudgetExceeded;
            }

            double maxDelta = 0.0;
            double maxAbsBeta = 0.0;
            for (int j = 0; j < p; j++)
            {
                int gRow = j * p;
                double gjj = gram[gRow + j];
                if (gjj <= LassoZeroGramEpsilon)
                {
                    beta[j] = 0.0;
                    continue;
                }

                double oldBj = beta[j];
                double dot = 0.0;
                for (int k = 0; k < p; k++)
                {
                    if (k != j)
                    {
                        dot += gram[gRow + k] * beta[k];
                    }
                }

                double rj = cVec[j] - dot;
                double newBj = SoftThreshold(rj, lambda) / gjj;
                if (!double.IsFinite(newBj))
                {
                    return MathErrorCode.NonFiniteResult;
                }

                beta[j] = newBj;
                double delta = Math.Abs(newBj - oldBj);
                if (delta > maxDelta)
                {
                    maxDelta = delta;
                }

                double absBj = Math.Abs(newBj);
                if (absBj > maxAbsBeta)
                {
                    maxAbsBeta = absBj;
                }
            }

            double stopLimit = maxAbsBeta > 0.0 ? tol * maxAbsBeta : tol * 1e-12;
            if (maxDelta <= stopLimit)
            {
                converged = true;
                break;
            }
        }

        if (!converged)
        {
            return MathErrorCode.ConvergenceFailure;
        }

        double intercept = meanY;
        for (int j = 0; j < p; j++)
        {
            intercept -= meanX[j] * beta[j];
        }

        if (!double.IsFinite(intercept))
        {
            return MathErrorCode.NonFiniteResult;
        }

        betaOut[0] = intercept;
        for (int j = 0; j < p; j++)
        {
            betaOut[j + 1] = beta[j];
        }

        return MathErrorCode.None;
    }

    private static double SoftThreshold(double z, double lambda)
    {
        if (z > lambda)
        {
            return z - lambda;
        }

        if (z < -lambda)
        {
            return z + lambda;
        }

        return 0.0;
    }

    /// <summary>
    /// Cancellation-free Plackett-Genz integrand in <c>phi = pi/2 - theta</c> on <c>[0, phiMax]</c>
    /// for <c>rho &gt;= 0</c>: <c>cos(theta) = sin(phi)</c>, <c>1 + sin(theta) = 2 * cos(phi/2)^2</c>.
    /// </summary>
    private readonly struct CopulaTUpperPhiIntegrand : IScalarFunction
    {
        private readonly double _h;
        private readonly double _k;
        private readonly double _nu;

        public CopulaTUpperPhiIntegrand(double h, double k, double nu)
        {
            _h = h;
            _k = k;
            _nu = nu;
        }

        public bool TryEvaluate(double phi, ref DslExecutionBudget budget, out double value)
        {
            if (!budget.TryConsumeOps(8L))
            {
                value = double.NaN;
                return false;
            }

            double sinPhi = Math.Sin(phi);
            double cosHalf = Math.Cos(0.5 * phi);
            if (Math.Abs(sinPhi) < 1e-15)
            {
                if (Math.Abs(_h - _k) < 1e-15)
                {
                    double q0 = (_h * _h) / _nu;
                    value = Math.Pow(1.0 + q0, -0.5 * _nu) / (2.0 * Math.PI);
                    return double.IsFinite(value);
                }

                value = 0.0;
                return true;
            }

            double diff = _h - _k;
            double onePlusSinTheta = 2.0 * cosHalf * cosHalf;
            double q = (((diff * diff) / (sinPhi * sinPhi)) + ((2.0 * _h * _k) / onePlusSinTheta)) / _nu;
            if (q < 0.0)
            {
                q = 0.0;
            }

            value = Math.Pow(1.0 + q, -0.5 * _nu) / (2.0 * Math.PI);
            return double.IsFinite(value);
        }
    }

    /// <summary>
    /// Cancellation-free Plackett-Genz integrand in <c>phi = theta + pi/2</c> on <c>[0, phiMax]</c>
    /// for <c>rho &lt; 0</c>: <c>cos(theta) = sin(phi)</c>, <c>1 - sin(theta) = 2 * cos(phi/2)^2</c>.
    /// </summary>
    private readonly struct CopulaTLowerPhiIntegrand : IScalarFunction
    {
        private readonly double _h;
        private readonly double _k;
        private readonly double _nu;

        public CopulaTLowerPhiIntegrand(double h, double k, double nu)
        {
            _h = h;
            _k = k;
            _nu = nu;
        }

        public bool TryEvaluate(double phi, ref DslExecutionBudget budget, out double value)
        {
            if (!budget.TryConsumeOps(8L))
            {
                value = double.NaN;
                return false;
            }

            double sinPhi = Math.Sin(phi);
            double cosHalf = Math.Cos(0.5 * phi);
            if (Math.Abs(sinPhi) < 1e-15)
            {
                if (Math.Abs(_h + _k) < 1e-15)
                {
                    double q0 = (_h * _h) / _nu;
                    value = Math.Pow(1.0 + q0, -0.5 * _nu) / (2.0 * Math.PI);
                    return double.IsFinite(value);
                }

                value = 0.0;
                return true;
            }

            double sum = _h + _k;
            double oneMinusSinTheta = 2.0 * cosHalf * cosHalf;
            double q = (((sum * sum) / (sinPhi * sinPhi)) - ((2.0 * _h * _k) / oneMinusSinTheta)) / _nu;
            if (q < 0.0)
            {
                q = 0.0;
            }

            value = Math.Pow(1.0 + q, -0.5 * _nu) / (2.0 * Math.PI);
            return double.IsFinite(value);
        }
    }
}
