using System;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.Calculator;

/// <summary>
/// Stage B independent oracle accuracy harness for all 29 DSL v12 math kernels (87 cases = 3 per function).
/// Invokes Stage A MathUtils kernels directly and verifies numerical agreement against Python 3.11.2
/// golden reference data (numpy, scipy, sympy, mpmath, ortools) as well as KKT and algebraic identities.
/// </summary>
public sealed class CalculatorDslV12OracleAccuracyTests
{
    private const int DefaultBudgetOps = 2_000_000;

    private static DslExecutionBudget NewBudget() => DslExecutionBudget.Create(DefaultBudgetOps);

    private static void AssertDoubleArrayClose(double[] expected, ReadOnlySpan<double> actual, double tol, string caseName)
    {
        Assert.True(actual.Length >= expected.Length, $"{caseName}: actual length {actual.Length} < expected {expected.Length}");
        for (int i = 0; i < expected.Length; i++)
        {
            double diff = Math.Abs(actual[i] - expected[i]);
            double scale = Math.Max(1.0, Math.Abs(expected[i]));
            Assert.True(
                double.IsFinite(actual[i]) && diff <= tol * scale,
                $"{caseName}[{i}]: expected {expected[i]:G17}, actual {actual[i]:G17}, diff {diff:E3}, tol {tol * scale:E3}");
        }
    }

    private static void AssertDecimalClose(decimal expected, decimal actual, decimal tol, string caseName)
    {
        decimal diff = Math.Abs(actual - expected);
        decimal scale = Math.Max(1m, Math.Abs(expected));
        Assert.True(
            diff <= tol * scale,
            $"{caseName}: expected {expected}, actual {actual}, diff {diff}, tol {tol * scale}");
    }

    private static void AssertDecimalArrayClose(decimal[] expected, ReadOnlySpan<decimal> actual, decimal tol, string caseName)
    {
        Assert.True(actual.Length >= expected.Length, $"{caseName}: actual length {actual.Length} < expected {expected.Length}");
        for (int i = 0; i < expected.Length; i++)
        {
            AssertDecimalClose(expected[i], actual[i], tol, $"{caseName}[{i}]");
        }
    }

    // ------------------------------------------------------------------
    // Zero-allocation struct functors for CalcGradNd / CalcHessianNd
    // ------------------------------------------------------------------
    private readonly struct OracleScalarFunc : INdScalarFunction
    {
        private readonly int _funcId;

        public OracleScalarFunc(int funcId, int dim)
        {
            _funcId = funcId;
            Dimension = dim;
        }

        public int Dimension { get; }

        public bool TryEvaluate(scoped ReadOnlySpan<double> x, ref DslExecutionBudget budget, out double y)
        {
            if (!budget.TryConsumeOps(4))
            {
                y = double.NaN;
                return false;
            }

            switch (_funcId)
            {
                case 0:
                    y = (x[0] * x[0] * x[0]) - (3.0 * x[0] * x[1] * x[1]) + Math.Sin(x[1]);
                    return double.IsFinite(y);
                case 1:
                    y = (x[0] * x[0]) + (2.0 * x[1] * x[1]) + (3.0 * x[2] * x[2])
                        + (x[0] * x[1]) - (x[1] * x[2]) + Math.Exp(0.5 * x[2]);
                    return double.IsFinite(y);
                case 2:
                    y = (x[0] * x[0] * x[1]) + Math.Cos(x[1] * x[2]) + (x[2] * x[2] * x[2])
                        - (x[3] * x[3]) + Math.Log(1.0 + (x[0] * x[0]) + (x[3] * x[3]));
                    return double.IsFinite(y);
                default:
                    y = double.NaN;
                    return false;
            }
        }
    }

    // ------------------------------------------------------------------
    // Zero-allocation struct functor for OptNlls
    // ------------------------------------------------------------------
    private readonly struct OracleResidualFunc : INdResidualFunction
    {
        private readonly int _funcId;
        private readonly double[] _t;
        private readonly double[] _y;

        public OracleResidualFunc(int funcId, double[] t, double[] y, int paramCount)
        {
            _funcId = funcId;
            _t = t;
            _y = y;
            ParamCount = paramCount;
            ObservationCount = t.Length;
        }

        public int ParamCount { get; }

        public int ObservationCount { get; }

        public bool TryEvaluateResiduals(
            scoped ReadOnlySpan<double> parameters,
            scoped Span<double> residuals,
            ref DslExecutionBudget budget)
        {
            if (!budget.TryConsumeOps(ObservationCount * 2L))
            {
                return false;
            }

            for (int i = 0; i < ObservationCount; i++)
            {
                double ti = _t[i];
                double pred;
                switch (_funcId)
                {
                    case 0:
                        pred = parameters[0] * Math.Exp(-parameters[1] * ti);
                        break;
                    case 1:
                    {
                        double denom = parameters[1] + ti;
                        if (Math.Abs(denom) < 1e-12)
                        {
                            residuals.Fill(double.NaN);
                            return true;
                        }
                        pred = (parameters[0] * ti) / denom;
                        break;
                    }
                    case 2:
                    {
                        if (Math.Abs(parameters[2]) < 1e-12)
                        {
                            residuals.Fill(double.NaN);
                            return true;
                        }
                        double z = (ti - parameters[1]) / parameters[2];
                        pred = parameters[0] * Math.Exp(-0.5 * z * z);
                        break;
                    }
                    default:
                        return false;
                }

                double r = pred - _y[i];
                if (!double.IsFinite(r))
                {
                    residuals.Fill(double.NaN);
                    return true;
                }

                residuals[i] = r;
            }

            return true;
        }
    }

    // ==================================================================
    // 1. LINEAR ALGEBRA (4 functions x 3 = 12 cases)
    // ==================================================================
    [Fact]
    public void MatCovShrinkLw_MatchesOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.MatCovShrinkLwCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.MatCovShrinkLwCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.Cols * tc.Cols];
            MathErrorCode err = DslLinearAlgebraV12Math.MatCovShrinkLw(tc.Obs, tc.Rows, tc.Cols, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedCov, actual, 1e-10, tc.Name);

            for (int i = 0; i < tc.Cols; i++)
            {
                for (int j = i + 1; j < tc.Cols; j++)
                {
                    Assert.True(Math.Abs(actual[i * tc.Cols + j] - actual[j * tc.Cols + i]) <= 1e-12, $"{tc.Name} symmetry");
                }
            }
        }
    }

    [Fact]
    public void MatSqrtm_MatchesOracleAndSquareIdentity_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.MatSqrtmCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.MatSqrtmCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.N * tc.N];
            MathErrorCode err = DslLinearAlgebraV12Math.MatSqrtm(tc.A, tc.N, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.Expected, actual, 1e-9, tc.Name);

            // Verify S * S == A
            double[] sq = new double[tc.N * tc.N];
            for (int i = 0; i < tc.N; i++)
            {
                for (int j = 0; j < tc.N; j++)
                {
                    double sum = 0.0;
                    for (int k = 0; k < tc.N; k++)
                    {
                        sum += actual[i * tc.N + k] * actual[k * tc.N + j];
                    }
                    sq[i * tc.N + j] = sum;
                }
            }
            AssertDoubleArrayClose(tc.A, sq, 1e-9, $"{tc.Name}_SquareIdentity");
        }
    }

    [Fact]
    public void MatLogm_MatchesOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.MatLogmCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.MatLogmCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.N * tc.N];
            MathErrorCode err = DslLinearAlgebraV12Math.MatLogm(tc.A, tc.N, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.Expected, actual, 1e-9, tc.Name);
        }
    }

    [Fact]
    public void MatGeigSymVals_MatchesOracleDescending_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.MatGeigSymValsCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.MatGeigSymValsCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.N];
            MathErrorCode err = DslLinearAlgebraV12Math.MatGeigSymVals(tc.A, tc.B, tc.N, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedDesc, actual, 1e-9, tc.Name);
            for (int i = 1; i < tc.N; i++)
            {
                Assert.True(actual[i - 1] >= actual[i] - 1e-12, $"{tc.Name} descending order");
            }
        }
    }

    // ==================================================================
    // 2. CALCULUS (5 functions x 3 = 15 cases)
    // ==================================================================
    [Fact]
    public void CalcGradNd_MatchesSympyOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.CalcGradNdCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.CalcGradNdCases)
        {
            var budget = NewBudget();
            var fn = new OracleScalarFunc(tc.FuncId, tc.X.Length);
            double[] actual = new double[tc.X.Length];
            MathErrorCode err = DslCalculusV12Math.CalcGradNd(fn, tc.X, tc.H, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedGrad, actual, 1e-7, tc.Name);
        }
    }

    [Fact]
    public void CalcHessianNd_MatchesSympyOracleAndSymmetry_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.CalcHessianNdCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.CalcHessianNdCases)
        {
            var budget = NewBudget();
            int n = tc.X.Length;
            var fn = new OracleScalarFunc(tc.FuncId, n);
            double[] actual = new double[n * n];
            MathErrorCode err = DslCalculusV12Math.CalcHessianNd(fn, tc.X, tc.H, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedHess, actual, 1e-5, tc.Name);
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    Assert.True(Math.Abs(actual[i * n + j] - actual[j * n + i]) <= 1e-9, $"{tc.Name} Hessian symmetry");
                }
            }
        }
    }

    [Fact]
    public void CalcArrTrapz_MatchesExactRationalOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.CalcArrTrapzCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.CalcArrTrapzCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslCalculusV12Math.CalcArrTrapz(tc.Y, tc.X, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-12m, tc.Name);
        }
    }

    [Fact]
    public void CalcArrCumtrapz_MatchesExactRationalOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.CalcArrCumtrapzCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.CalcArrCumtrapzCases)
        {
            var budget = NewBudget();
            decimal[] actual = new decimal[tc.Y.Length];
            MathErrorCode err = DslCalculusV12Math.CalcArrCumtrapz(tc.Y, tc.X, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            Assert.Equal(0m, actual[0]);
            AssertDecimalArrayClose(tc.Expected, actual, 1e-12m, tc.Name);
        }
    }

    [Fact]
    public void CalcSavgolCausal_MatchesScipyOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.CalcSavgolCausalCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.CalcSavgolCausalCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.Y.Length];
            MathErrorCode err = DslCalculusV12Math.CalcSavgolCausal(tc.Y, tc.Window, tc.Poly, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.Expected, actual, 1e-10, tc.Name);
        }
    }

    // ==================================================================
    // 3. STATISTICS & REGRESSION (10 functions x 3 = 30 cases)
    // ==================================================================
    [Fact]
    public void StatPsr_MatchesScipyOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatPsrCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatPsrCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatPsr(tc.Returns, tc.Benchmark, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-9m, tc.Name);
        }
    }

    [Fact]
    public void StatBetaDown_MatchesExactRationalOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatBetaDownCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatBetaDownCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatBetaDown(tc.Asset, tc.Bench, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-12m, tc.Name);
        }
    }

    [Fact]
    public void StatBetaUp_MatchesExactRationalOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatBetaUpCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatBetaUpCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatBetaUp(tc.Asset, tc.Bench, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-12m, tc.Name);
        }
    }

    [Fact]
    public void StatDccCorr_MatchesOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatDccCorrCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatDccCorrCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatDccCorr(tc.R1, tc.R2, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-10m, tc.Name);
        }
    }

    [Fact]
    public void StatMatrixProfile_MatchesOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatMatrixProfileCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatMatrixProfileCases)
        {
            var budget = NewBudget();
            int outLen = tc.Prices.Length - tc.M + 1;
            decimal[] actual = new decimal[outLen];
            MathErrorCode err = DslStatsV12Math.StatMatrixProfile(tc.Prices, tc.M, tc.Fill, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDecimalArrayClose(tc.Expected, actual, 1e-8m, tc.Name);
        }
    }

    [Fact]
    public void StatFrechetDist_MatchesOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatFrechetDistCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatFrechetDistCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatFrechetDist(tc.P, tc.Q, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-12m, tc.Name);
        }
    }

    [Fact]
    public void StatCopulaTCdf_MatchesMpmathPlackettGenzOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatCopulaTCdfCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatCopulaTCdfCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatCopulaTCdf(tc.U, tc.V, tc.Rho, tc.Nu, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-8m, tc.Name);
        }
    }

    [Fact]
    public void StatCopulaClaytonCdf_MatchesMpmathOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatCopulaClaytonCdfCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatCopulaClaytonCdfCases)
        {
            MathResult<decimal> res = DslStatsV12Math.StatCopulaClaytonCdf(tc.U, tc.V, tc.Theta);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-10m, tc.Name);
        }
    }

    [Fact]
    public void StatWasserstein1d_MatchesScipyOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.StatWasserstein1dCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.StatWasserstein1dCases)
        {
            var budget = NewBudget();
            MathResult<decimal> res = DslStatsV12Math.StatWasserstein1d(tc.X, tc.Y, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            AssertDecimalClose(tc.Expected, res.Value, 1e-10m, tc.Name);
        }
    }

    [Fact]
    public void RegLassoFit_MatchesOracleAndKktSubgradient_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.RegLassoFitCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.RegLassoFitCases)
        {
            var budget = NewBudget();
            double[] beta = new double[tc.P + 1];
            MathErrorCode err = DslStatsV12Math.RegLassoFit(tc.X, tc.Y, tc.N, tc.P, tc.Lambda, 1e-10, 2000, beta, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedBeta, beta, 1e-6, tc.Name);

            // Verify KKT subgradient stationarity on actual solution (intercept + slopes)
            double[] resid = new double[tc.N];
            double residSum = 0.0;
            for (int i = 0; i < tc.N; i++)
            {
                double pred = beta[0];
                for (int j = 0; j < tc.P; j++)
                {
                    pred += tc.X[i * tc.P + j] * beta[j + 1];
                }
                resid[i] = pred - tc.Y[i];
                residSum += resid[i];
            }
            Assert.True(Math.Abs(residSum / tc.N) <= 1e-5, $"{tc.Name} KKT intercept");

            for (int j = 0; j < tc.P; j++)
            {
                double gradJ = 0.0;
                for (int i = 0; i < tc.N; i++)
                {
                    gradJ += tc.X[i * tc.P + j] * resid[i];
                }
                gradJ /= tc.N;
                if (Math.Abs(beta[j + 1]) > 1e-8)
                {
                    Assert.True(Math.Abs(gradJ + tc.Lambda * Math.Sign(beta[j + 1])) <= 1e-5, $"{tc.Name} KKT active j={j}");
                }
                else
                {
                    Assert.True(Math.Abs(gradJ) <= tc.Lambda + 1e-5, $"{tc.Name} KKT inactive j={j}");
                }
            }
        }
    }

    // ==================================================================
    // 4. OPTIMIZATION & PORTFOLIO (4 functions x 3 = 12 cases)
    // ==================================================================
    [Fact]
    public void OptQpIneq_MatchesScipyOracleAndFeasibility_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.OptQpIneqCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.OptQpIneqCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.N];
            MathErrorCode err = DslOptimizationV12Math.OptQpIneq(
                tc.H, tc.C, tc.A, tc.B, tc.N, tc.M, tc.NEq, tc.Lb, tc.Ub, 1e-10, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedX, actual, 1e-5, tc.Name);

            // Verify primal feasibility (box, equality, inequality)
            for (int i = 0; i < tc.N; i++)
            {
                Assert.True(actual[i] >= tc.Lb[i] - 1e-6 && actual[i] <= tc.Ub[i] + 1e-6, $"{tc.Name} box[{i}]");
            }
            for (int r = 0; r < tc.M; r++)
            {
                double lhs = 0.0;
                for (int j = 0; j < tc.N; j++)
                {
                    lhs += tc.A[r * tc.N + j] * actual[j];
                }
                if (r < tc.NEq)
                {
                    Assert.True(Math.Abs(lhs - tc.B[r]) <= 1e-6, $"{tc.Name} eq[{r}]");
                }
                else
                {
                    Assert.True(lhs <= tc.B[r] + 1e-6, $"{tc.Name} ineq[{r}]");
                }
            }
        }
    }

    [Fact]
    public void OptNlls_MatchesScipyLmOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.OptNllsCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.OptNllsCases)
        {
            var budget = NewBudget();
            var fn = new OracleResidualFunc(tc.FuncId, tc.T, tc.Y, tc.P0.Length);
            double[] actual = new double[tc.P0.Length];
            MathErrorCode err = DslOptimizationV12Math.OptNlls(fn, tc.P0, 1e-10, 200, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedP, actual, 1e-6, tc.Name);
        }
    }

    [Fact]
    public void PortRiskParity_MatchesOracleAndEulerRiskContribution_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.PortRiskParityCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.PortRiskParityCases)
        {
            var budget = NewBudget();
            double[] w = new double[tc.N];
            MathErrorCode err = DslOptimizationV12Math.PortRiskParity(tc.Cov, tc.N, tc.RiskBudget, 1e-10, w, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedW, w, 1e-6, tc.Name);

            // Verify simplex sum = 1 and Euler risk contributions match target budgets
            double sumW = 0.0;
            double totalVar = 0.0;
            double[] sigmaW = new double[tc.N];
            for (int i = 0; i < tc.N; i++)
            {
                Assert.True(w[i] > 0.0, $"{tc.Name} w[{i}] > 0");
                sumW += w[i];
                double sw = 0.0;
                for (int j = 0; j < tc.N; j++)
                {
                    sw += tc.Cov[i * tc.N + j] * w[j];
                }
                sigmaW[i] = sw;
                totalVar += w[i] * sw;
            }
            Assert.True(Math.Abs(sumW - 1.0) <= 1e-9, $"{tc.Name} sum(w) == 1");
            double budgetSum = 0.0;
            for (int i = 0; i < tc.RiskBudget.Length; i++)
            {
                budgetSum += tc.RiskBudget[i];
            }
            for (int i = 0; i < tc.N; i++)
            {
                double targetRc = tc.RiskBudget.Length == 0 ? 1.0 / tc.N : tc.RiskBudget[i] / budgetSum;
                double rc = (w[i] * sigmaW[i]) / totalVar;
                Assert.True(Math.Abs(rc - targetRc) <= 1e-5, $"{tc.Name} RC[{i}]={rc} vs {targetRc}");
            }
        }
    }

    [Fact]
    public void PortMaxSharpe_MatchesScipyOracleAndConstraints_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.PortMaxSharpeCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.PortMaxSharpeCases)
        {
            var budget = NewBudget();
            double[] w = new double[tc.N];
            MathErrorCode err = DslOptimizationV12Math.PortMaxSharpe(
                tc.Mu, tc.Cov, tc.Rf, tc.N, tc.Lb, tc.Ub, 1e-10, w, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedW, w, 1e-5, tc.Name);

            double sumW = 0.0;
            for (int i = 0; i < tc.N; i++)
            {
                sumW += w[i];
                Assert.True(w[i] >= tc.Lb[i] - 1e-6 && w[i] <= tc.Ub[i] + 1e-6, $"{tc.Name} bounds[{i}]");
            }
            Assert.True(Math.Abs(sumW - 1.0) <= 1e-6, $"{tc.Name} sum(w) == 1");
        }
    }

    // ==================================================================
    // 5. DISCRETE MATH & GRAPHS (6 functions x 3 = 18 cases)
    // ==================================================================
    [Fact]
    public void GraphMstWeight_MatchesScipyOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.GraphMstWeightCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.GraphMstWeightCases)
        {
            var budget = NewBudget();
            MathResult<double> res = DslDiscreteMathV12Math.GraphMstWeight(tc.Adj, tc.N, ref budget);
            Assert.True(res.IsOk, $"{tc.Name}: {res.Error}");
            Assert.True(Math.Abs(res.Value - tc.ExpectedWeight) <= 1e-12, $"{tc.Name}: {res.Value} vs {tc.ExpectedWeight}");
        }
    }

    [Fact]
    public void GraphMstEdges_MatchesDeterministicKruskalOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.GraphMstEdgesCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.GraphMstEdgesCases)
        {
            var budget = NewBudget();
            double[] actual = new double[3 * (tc.N - 1)];
            MathErrorCode err = DslDiscreteMathV12Math.GraphMstEdges(tc.Adj, tc.N, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedEdges, actual, 1e-12, tc.Name);
        }
    }

    [Fact]
    public void GraphShortestPath_MatchesScipyDijkstraOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.GraphShortestPathCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.GraphShortestPathCases)
        {
            var budget = NewBudget();
            double[] actual = new double[tc.N];
            MathErrorCode err = DslDiscreteMathV12Math.GraphShortestPath(tc.Adj, tc.N, tc.Source, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            AssertDoubleArrayClose(tc.ExpectedDist, actual, 1e-12, tc.Name);
        }
    }

    [Fact]
    public void GraphComponents_MatchesScipyCanonicalOracle_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.GraphComponentsCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.GraphComponentsCases)
        {
            var budget = NewBudget();
            int[] actual = new int[tc.N];
            MathErrorCode err = DslDiscreteMathV12Math.GraphComponents(tc.Adj, tc.N, actual, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            Assert.Equal(tc.ExpectedLabels, actual);
        }
    }

    [Fact]
    public void DmExtGcd_MatchesSympyOracleAndBezoutIdentity_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.DmExtGcdCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.DmExtGcdCases)
        {
            MathErrorCode err = DslDiscreteMathV12Math.DmExtGcd(tc.A, tc.B, out long g, out long x, out long y);
            Assert.Equal(MathErrorCode.None, err);
            Assert.Equal(tc.ExpectedG, g);
            Assert.Equal(tc.ExpectedX, x);
            Assert.Equal(tc.ExpectedY, y);
            Int128 lhs = ((Int128)(long)tc.A * x) + ((Int128)(long)tc.B * y);
            Assert.Equal((Int128)g, lhs);
        }
    }

    [Fact]
    public void DmCrt_MatchesSympyOracleAndCongruences_All3Cases()
    {
        Assert.Equal(3, CalculatorDslV12ReferenceData.DmCrtCases.Length);
        foreach (var tc in CalculatorDslV12ReferenceData.DmCrtCases)
        {
            var budget = NewBudget();
            MathErrorCode err = DslDiscreteMathV12Math.DmCrt(tc.Remainders, tc.Moduli, out long x, out long mod, ref budget);
            Assert.Equal(MathErrorCode.None, err);
            Assert.Equal(tc.ExpectedX, x);
            Assert.Equal(tc.ExpectedMod, mod);
            Assert.True(x >= 0 && x < mod, $"{tc.Name} canonical range");
            for (int i = 0; i < tc.Remainders.Length; i++)
            {
                long m = (long)tc.Moduli[i];
                long r = (((long)tc.Remainders[i] % m) + m) % m;
                Assert.Equal(r, x % m);
            }
        }
    }
}
