using System;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils;

/// <summary>
/// Stage A Step 3 standalone kernel unit tests for Batches A4 (Stats 10) and A5 (Opt 4):
/// <see cref="DslStatsV12Math"/> and <see cref="DslOptimizationV12Math"/>.
/// </summary>
public sealed class DslMathV12StatsOptTests
{
    private readonly struct ExponentialResidualFunc : INdResidualFunction
    {
        private readonly double[] _xs;
        private readonly double[] _ys;

        public ExponentialResidualFunc(double[] xs, double[] ys)
        {
            _xs = xs;
            _ys = ys;
        }

        public int ParamCount => 2;

        public int ObservationCount => _xs.Length;

        public bool TryEvaluateResiduals(
            scoped ReadOnlySpan<double> parameters,
            scoped Span<double> residuals,
            ref DslExecutionBudget budget)
        {
            if (!budget.TryConsumeOps(_xs.Length * 4L))
            {
                return false;
            }

            double a = parameters[0];
            double b = parameters[1];
            for (int i = 0; i < _xs.Length; i++)
            {
                double val = (a * Math.Exp(b * _xs[i])) - _ys[i];
                if (!double.IsFinite(val))
                {
                    return false;
                }
                residuals[i] = val;
            }

            return true;
        }
    }

    // ---- Batch A4: Stats (10 functions) ----

    [Fact]
    public void StatPsr_MatchesOracleReference_ZeroAndNonZeroBenchmark()
    {
        double[] returns = [0.02, -0.01, 0.03, 0.015, -0.005, 0.025, 0.01, -0.02, 0.035, 0.005];
        var budget = DslExecutionBudget.Create(10_000);

        MathResult<decimal> psr0 = DslStatsV12Math.StatPsr(returns, 0.0, ref budget);
        Assert.True(psr0.IsOk);
        Assert.InRange(Math.Abs((double)psr0.Value - 0.937603930739298), 0.0, 1e-10);

        MathResult<decimal> psr2 = DslStatsV12Math.StatPsr(returns, 0.2, ref budget);
        Assert.True(psr2.IsOk);
        Assert.InRange(Math.Abs((double)psr2.Value - 0.843298169525771), 0.0, 1e-10);
    }

    [Fact]
    public void StatPsr_RejectsShortFlatAndNonFiniteInputs()
    {
        var budget = DslExecutionBudget.Create(10_000);
        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatPsr([0.01, 0.02, 0.03], 0.0, ref budget).Error);
        Assert.Equal(MathErrorCode.DivisionByZero, DslStatsV12Math.StatPsr([0.01, 0.01, 0.01, 0.01], 0.0, ref budget).Error);
        Assert.Equal(MathErrorCode.NonFiniteResult, DslStatsV12Math.StatPsr([0.01, double.NaN, 0.02, 0.03], 0.0, ref budget).Error);
    }

    [Fact]
    public void StatBetaDownAndUp_ExactDecimalMatchesOracleAndRejectsInvalid()
    {
        decimal[] asset = [0.04m, -0.03m, 0.02m, -0.05m, 0.01m, -0.01m, 0.06m, -0.02m, 0.03m, 0.00m];
        decimal[] bench = [0.02m, -0.02m, 0.01m, -0.04m, 0.00m, -0.01m, 0.03m, -0.03m, 0.04m, 0.00m];
        var budget = DslExecutionBudget.Create(10_000);

        MathResult<decimal> down = DslStatsV12Math.StatBetaDown(asset, bench, ref budget);
        Assert.True(down.IsOk);
        Assert.Equal(1.1m, down.Value);

        MathResult<decimal> up = DslStatsV12Math.StatBetaUp(asset, bench, ref budget);
        Assert.True(up.IsOk);
        Assert.Equal(0.5m, up.Value);

        Assert.Equal(MathErrorCode.DimensionMismatch, DslStatsV12Math.StatBetaDown([0.01m, 0.02m, 0.03m], [0.01m, 0.02m], ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatBetaDown([0.01m, 0.02m, 0.03m], [0.01m, 0.02m, 0.03m], ref budget).Error);
    }

    [Fact]
    public void StatDccCorr_ComputesBoundedConditionalCorrelationAndRejectsInvalid()
    {
        double[] r1 = [0.01, -0.02, 0.015, -0.005, 0.02, -0.01, 0.03, -0.015, 0.01, 0.005];
        double[] r2 = [0.012, -0.018, 0.01, -0.004, 0.025, -0.012, 0.028, -0.01, 0.008, 0.006];
        var budget = DslExecutionBudget.Create(10_000);

        MathResult<decimal> rho = DslStatsV12Math.StatDccCorr(r1, r2, ref budget);
        Assert.True(rho.IsOk);
        Assert.InRange(rho.Value, -1m, 1m);
        Assert.True(rho.Value > 0.5m);

        Assert.Equal(MathErrorCode.DimensionMismatch, DslStatsV12Math.StatDccCorr(r1, r2.AsSpan(0, 8), ref budget).Error);
        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatDccCorr([0.01, 0.02, 0.03], [0.01, 0.02, 0.03], ref budget).Error);
        Assert.Equal(MathErrorCode.NonFiniteResult, DslStatsV12Math.StatDccCorr([0.01, double.NaN, 0.02, 0.03], [0.01, 0.02, 0.03, 0.04], ref budget).Error);
    }

    [Fact]
    public void StatMatrixProfile_IsCausalPrefixInvariantAndDetectsExactRepeat()
    {
        double[] prices = [100, 102, 105, 101, 99, 103, 104, 98, 100, 102, 105, 101, 107, 109];
        int m = 4;
        int outLen = prices.Length - m + 1;
        decimal[] fullOut = new decimal[outLen];
        var budget = DslExecutionBudget.Create(10_000);

        MathErrorCode err = DslStatsV12Math.StatMatrixProfile(prices, m, -1m, fullOut, ref budget);
        Assert.Equal(MathErrorCode.None, err);

        Assert.Equal(-1m, fullOut[0]);
        Assert.Equal(-1m, fullOut[1]);
        Assert.InRange(fullOut[8], 0m, 1e-6m);

        double[] mutated = (double[])prices.Clone();
        mutated[12] = 999.0;
        mutated[13] = -500.0;
        decimal[] mutatedOut = new decimal[outLen];
        Assert.Equal(MathErrorCode.None, DslStatsV12Math.StatMatrixProfile(mutated, m, -1m, mutatedOut, ref budget));
        for (int i = 0; i <= 8; i++)
        {
            Assert.Equal(fullOut[i], mutatedOut[i]);
        }

        double[] tooLong = new double[385];
        decimal[] tooLongOut = new decimal[382];
        Assert.Equal(MathErrorCode.BudgetExceeded, DslStatsV12Math.StatMatrixProfile(tooLong, 4, 0m, tooLongOut, ref budget));
    }

    [Fact]
    public void StatFrechetDist_ComputesExactDistanceAndEnforcesCellCap()
    {
        var budget = DslExecutionBudget.Create(10_000);
        MathResult<decimal> dist = DslStatsV12Math.StatFrechetDist([0.0, 1.0, 2.0], [0.0, 2.0, 2.0, 3.0], ref budget);
        Assert.True(dist.IsOk);
        Assert.Equal(1m, dist.Value);

        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatFrechetDist(ReadOnlySpan<double>.Empty, [1.0], ref budget).Error);

        double[] big = new double[257];
        Assert.Equal(MathErrorCode.BudgetExceeded, DslStatsV12Math.StatFrechetDist(big, big, ref budget).Error);
    }

    [Fact]
    public void StatCopulaTCdf_MatchesPlackettOracleAndBoundaries()
    {
        var budget = DslExecutionBudget.Create(10_000);

        MathResult<decimal> c1 = DslStatsV12Math.StatCopulaTCdf(0.3m, 0.7m, 0.5m, 3m, ref budget);
        Assert.True(c1.IsOk);
        Assert.InRange(Math.Abs((double)c1.Value - 0.259640419013409), 0.0, 1e-8);

        MathResult<decimal> c2 = DslStatsV12Math.StatCopulaTCdf(0.2m, 0.4m, -0.6m, 2m, ref budget);
        Assert.True(c2.IsOk);
        Assert.InRange(Math.Abs((double)c2.Value - 0.028954325618175), 0.0, 1e-8);

        MathResult<decimal> c3 = DslStatsV12Math.StatCopulaTCdf(0.5m, 0.5m, 0.5m, 10m, ref budget);
        Assert.True(c3.IsOk);
        Assert.InRange(Math.Abs((double)c3.Value - (1.0 / 3.0)), 0.0, 1e-9);

        Assert.Equal(0m, DslStatsV12Math.StatCopulaTCdf(0m, 0.7m, 0.5m, 3m, ref budget).Value);
        Assert.Equal(0.7m, DslStatsV12Math.StatCopulaTCdf(1m, 0.7m, 0.5m, 3m, ref budget).Value);
        Assert.True(DslStatsV12Math.StatCopulaTCdf(0.4m, 0.6m, 0.3m, 20_000m, ref budget).IsOk);
        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatCopulaTCdf(0.5m, 0.5m, 1m, 3m, ref budget).Error);
    }

    [Fact]
    public void StatCopulaClaytonCdf_MatchesOracleAndAsymptoticLimits()
    {
        MathResult<decimal> c1 = DslStatsV12Math.StatCopulaClaytonCdf(0.3m, 0.7m, 2m);
        Assert.True(c1.IsOk);
        Assert.InRange(Math.Abs((double)c1.Value - 0.286864902505703), 0.0, 1e-10);

        MathResult<decimal> c2 = DslStatsV12Math.StatCopulaClaytonCdf(0.2m, 0.5m, 0.5m);
        Assert.True(c2.IsOk);
        Assert.InRange(Math.Abs((double)c2.Value - 0.142369177776293), 0.0, 1e-10);

        Assert.Equal(0.21m, DslStatsV12Math.StatCopulaClaytonCdf(0.3m, 0.7m, 0m).Value);
        Assert.Equal(0.3m, DslStatsV12Math.StatCopulaClaytonCdf(0.3m, 0.7m, 20_000m).Value);
        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatCopulaClaytonCdf(0.3m, 0.7m, -0.1m).Error);
    }

    [Fact]
    public void StatWasserstein1d_MatchesScipyOracle()
    {
        var budget = DslExecutionBudget.Create(10_000);
        MathResult<decimal> w = DslStatsV12Math.StatWasserstein1d([1.0, 2.0, 5.0], [2.0, 3.0, 4.0, 6.0], ref budget);
        Assert.True(w.IsOk);
        Assert.InRange(Math.Abs((double)w.Value - 1.25), 0.0, 1e-12);
        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.StatWasserstein1d(ReadOnlySpan<double>.Empty, [1.0], ref budget).Error);
    }

    [Fact]
    public void RegLassoFit_MatchesOracleAndSatisfiesKktSubgradient()
    {
        double[] x =
        [
            1.0, 2.0, 0.5,
            2.0, 1.0, -0.5,
            3.0, 4.0, 1.0,
            4.0, 3.0, 0.2,
            5.0, 5.0, -0.3,
            6.0, 7.0, 0.8,
            7.0, 6.0, -0.1,
            8.0, 9.0, 0.4,
        ];
        double[] y = [3.5, 4.8, 7.2, 8.9, 10.5, 13.1, 14.8, 17.2];
        double[] betaOut = new double[4];
        var budget = DslExecutionBudget.Create(10_000);
        const double lambda = 0.5;

        MathErrorCode err = DslStatsV12Math.RegLassoFit(x, y, 8, 3, lambda, 1e-10, 2_000, betaOut, ref budget);
        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs(betaOut[0] - 1.562305025997), 0.0, 1e-6);
        Assert.InRange(Math.Abs(betaOut[1] - 1.64098787), 0.0, 1e-6);
        Assert.InRange(Math.Abs(betaOut[2] - 0.22772964), 0.0, 1e-6);
        Assert.Equal(0.0, betaOut[3], 1e-12);

        // Verify KKT subgradient optimality: (1/n) X_j^T (y - beta0 - X*beta)
        for (int j = 0; j < 3; j++)
        {
            double grad = 0.0;
            for (int i = 0; i < 8; i++)
            {
                double pred = betaOut[0] + (x[(i * 3) + 0] * betaOut[1]) + (x[(i * 3) + 1] * betaOut[2]) + (x[(i * 3) + 2] * betaOut[3]);
                grad += x[(i * 3) + j] * (y[i] - pred);
            }
            grad /= 8.0;

            if (Math.Abs(betaOut[j + 1]) > 1e-12)
            {
                Assert.InRange(Math.Abs(grad - (Math.Sign(betaOut[j + 1]) * lambda)), 0.0, 1e-6);
            }
            else
            {
                Assert.True(Math.Abs(grad) <= lambda + 1e-6);
            }
        }

        Assert.Equal(MathErrorCode.DomainError, DslStatsV12Math.RegLassoFit(x, y, 8, 3, 0.0, 1e-8, 1000, betaOut, ref budget));
    }

    // ---- Batch A5: Optimization & Portfolio (4 functions) ----

    [Fact]
    public void OptQpIneq_MatchesOracleHandlesInfeasibleAndRespectsBudget()
    {
        double[] h = [2.0, 0.5, 0.5, 1.0];
        double[] c = [-1.0, -0.5];
        double[] a = [1.0, 1.0, 1.0, 0.0];
        double[] b = [1.0, 0.7];
        double[] lb = [0.0, 0.0];
        double[] ub = [1.0, 1.0];
        double[] xOut = new double[2];
        var budget = DslExecutionBudget.Create(10_000);

        MathErrorCode err = DslOptimizationV12Math.OptQpIneq(h, c, a, b, 2, 2, 1, lb, ub, 1e-7, xOut, ref budget);
        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs(xOut[0] - 0.5), 0.0, 1e-5);
        Assert.InRange(Math.Abs(xOut[1] - 0.5), 0.0, 1e-5);
        Assert.InRange(Math.Abs((xOut[0] + xOut[1]) - 1.0), 0.0, 1e-5);

        // Reject tiny negative-definite Hessian
        double[] tinyNeg = [-1e-11, 0.0, 0.0, -1e-11];
        Assert.Equal(MathErrorCode.DomainError, DslOptimizationV12Math.OptQpIneq(tinyNeg, c, a, b, 2, 2, 1, lb, ub, 1e-6, xOut, ref budget));

        // Infeasible linear constraint: x0 + x1 = 5 while 0 <= x <= 1
        double[] bInfeas = [5.0, 0.7];
        Assert.Equal(MathErrorCode.ConvergenceFailure, DslOptimizationV12Math.OptQpIneq(h, c, a, bInfeas, 2, 2, 1, lb, ub, 1e-6, xOut, ref budget));

        // Budget exhaustion propagates BudgetExceeded
        var tinyBudget = DslExecutionBudget.Create(2);
        Assert.Equal(MathErrorCode.BudgetExceeded, DslOptimizationV12Math.OptQpIneq(h, c, a, b, 2, 2, 1, lb, ub, 1e-7, xOut, ref tinyBudget));
    }

    [Fact]
    public void OptNlls_MatchesScipyLmOnExponentialCurveFit()
    {
        double[] xs = [0.0, 1.0, 2.0, 3.0, 4.0];
        double[] ys = [2.0, 3.3, 5.4, 9.0, 14.8];
        var func = new ExponentialResidualFunc(xs, ys);
        double[] pOut = new double[2];
        var budget = DslExecutionBudget.Create(10_000);

        MathErrorCode err = DslOptimizationV12Math.OptNlls(func, [1.0, 0.3], 1e-10, 100, pOut, ref budget);
        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs(pOut[0] - 1.99473617), 0.0, 1e-5);
        Assert.InRange(Math.Abs(pOut[1] - 0.50115252), 0.0, 1e-5);

        var tinyBudget = DslExecutionBudget.Create(1);
        Assert.Equal(MathErrorCode.BudgetExceeded, DslOptimizationV12Math.OptNlls(func, [1.0, 0.3], 1e-10, 100, pOut, ref tinyBudget));
    }

    [Fact]
    public void PortRiskParity_MatchesOracleAndCustomRiskBudget()
    {
        double[] cov =
        [
            0.04, 0.01, 0.005,
            0.01, 0.09, 0.015,
            0.005, 0.015, 0.16,
        ];
        double[] w = new double[3];
        var budget = DslExecutionBudget.Create(10_000);

        MathErrorCode err = DslOptimizationV12Math.PortRiskParity(cov, 3, ReadOnlySpan<double>.Empty, 1e-9, w, ref budget);
        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs((w[0] + w[1] + w[2]) - 1.0), 0.0, 1e-9);
        Assert.InRange(Math.Abs(w[0] - 0.46385179), 0.0, 1e-6);
        Assert.InRange(Math.Abs(w[1] - 0.29984392), 0.0, 1e-6);
        Assert.InRange(Math.Abs(w[2] - 0.23630429), 0.0, 1e-6);

        // Custom risk budget [0.5, 0.3, 0.2]
        double[] customB = [0.5, 0.3, 0.2];
        Assert.Equal(MathErrorCode.None, DslOptimizationV12Math.PortRiskParity(cov, 3, customB, 1e-9, w, ref budget));
        Assert.InRange(Math.Abs((w[0] + w[1] + w[2]) - 1.0), 0.0, 1e-9);
        Assert.True(w[0] > w[1] && w[1] > w[2]);
    }

    [Fact]
    public void PortMaxSharpe_MatchesOracleRespectsBindingBoundsAndRejectsInfeasible()
    {
        double[] mu = [0.08, 0.12, 0.15];
        double[] cov =
        [
            0.04, 0.01, 0.005,
            0.01, 0.09, 0.015,
            0.005, 0.015, 0.16,
        ];
        double[] lb = [0.0, 0.0, 0.0];
        double[] ub = [1.0, 1.0, 1.0];
        double[] w = new double[3];
        var budget = DslExecutionBudget.Create(10_000);

        MathErrorCode err = DslOptimizationV12Math.PortMaxSharpe(mu, cov, 0.02, 3, lb, ub, 1e-7, w, ref budget);
        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs((w[0] + w[1] + w[2]) - 1.0), 0.0, 1e-6);
        Assert.InRange(Math.Abs(w[0] - 0.43484001), 0.0, 1e-4);
        Assert.InRange(Math.Abs(w[1] - 0.31309796), 0.0, 1e-4);
        Assert.InRange(Math.Abs(w[2] - 0.25206203), 0.0, 1e-4);

        // Binding upper bound ub[0] = 0.25 -> must strictly satisfy w[0] <= 0.25 and sum(w) == 1
        double[] tightUb = [0.25, 0.80, 0.80];
        Assert.Equal(MathErrorCode.None, DslOptimizationV12Math.PortMaxSharpe(mu, cov, 0.02, 3, lb, tightUb, 1e-7, w, ref budget));
        Assert.InRange(Math.Abs((w[0] + w[1] + w[2]) - 1.0), 0.0, 1e-9);
        Assert.True(w[0] <= 0.25 + 1e-12);

        // rf above all mu -> max excess return <= 0 -> DomainError
        Assert.Equal(MathErrorCode.DomainError, DslOptimizationV12Math.PortMaxSharpe(mu, cov, 0.20, 3, lb, ub, 1e-6, w, ref budget));
    }
}
