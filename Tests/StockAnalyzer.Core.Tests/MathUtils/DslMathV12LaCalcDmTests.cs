using System;
using StockAnalyzer.Core.MathUtils;
using Xunit;

namespace StockAnalyzer.Core.Tests.MathUtils;

/// <summary>
/// Stage A unit and reference-accuracy tests for v12 linear algebra (Batch A2),
/// calculus/causal signal (Batch A3), and discrete math/graph (Batch A6) kernels.
/// </summary>
public class DslMathV12LaCalcDmTests
{
    private readonly struct Quadratic2DFunctor : INdScalarFunction
    {
        public int Dimension => 2;

        // f(x, y) = 3 x^2 + 2 x y + 5 y^2 - 4 x + 7 y + 1
        public bool TryEvaluate(scoped ReadOnlySpan<double> x, ref DslExecutionBudget budget, out double y)
        {
            double a = x[0];
            double b = x[1];
            y = (3.0 * a * a) + (2.0 * a * b) + (5.0 * b * b) - (4.0 * a) + (7.0 * b) + 1.0;
            return true;
        }
    }

    // ---- Batch A2: Linear Algebra (4 functions) ----

    [Fact]
    public void MatCovShrinkLw_MatchesLedoitWolfAnalyticalFormula()
    {
        double[] obs =
        {
            1.0, 2.0,
            2.0, 3.0,
            3.0, 5.0,
            4.0, 4.0,
            5.0, 6.0,
        };
        double[] cov = new double[4];
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        MathErrorCode err = DslLinearAlgebraV12Math.MatCovShrinkLw(obs, 5, 2, cov, ref budget);

        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs(cov[0] - 2.0), 0.0, 1e-12);
        Assert.InRange(Math.Abs(cov[1] - 1.1155555555555556), 0.0, 1e-12);
        Assert.InRange(Math.Abs(cov[2] - 1.1155555555555556), 0.0, 1e-12);
        Assert.InRange(Math.Abs(cov[3] - 2.0), 0.0, 1e-12);
    }

    [Fact]
    public void MatSqrtmAndMatLogm_MatchScipyLinalgAndHandleSmallScaleSpd()
    {
        double[] a = { 4.0, 1.0, 1.0, 3.0 };
        double[] s = new double[4];
        double[] l = new double[4];
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        Assert.Equal(MathErrorCode.None, DslLinearAlgebraV12Math.MatSqrtm(a, 2, s, ref budget));
        Assert.InRange(Math.Abs(s[0] - 1.9815776331353154), 0.0, 1e-10);
        Assert.InRange(Math.Abs(s[1] - 0.2708322060941793), 0.0, 1e-10);
        Assert.InRange(Math.Abs(s[2] - 0.2708322060941793), 0.0, 1e-10);
        Assert.InRange(Math.Abs(s[3] - 1.7107454270411362), 0.0, 1e-10);

        Assert.Equal(MathErrorCode.None, DslLinearAlgebraV12Math.MatLogm(a, 2, l, ref budget));
        Assert.InRange(Math.Abs(l[0] - 1.346984922338319), 0.0, 1e-10);
        Assert.InRange(Math.Abs(l[1] - 0.29607457187826797), 0.0, 1e-10);
        Assert.InRange(Math.Abs(l[2] - 0.29607457187826786), 0.0, 1e-10);
        Assert.InRange(Math.Abs(l[3] - 1.0509103504600512), 0.0, 1e-10);

        // Small-scale SPD covariance (1e-13 * I) must succeed without false DomainError
        double[] tiny = { 1e-13, 0.0, 0.0, 1e-13 };
        double[] tinyLog = new double[4];
        Assert.Equal(MathErrorCode.None, DslLinearAlgebraV12Math.MatLogm(tiny, 2, tinyLog, ref budget));
        Assert.InRange(Math.Abs(tinyLog[0] - Math.Log(1e-13)), 0.0, 1e-10);
    }

    [Fact]
    public void MatGeigSymVals_ReturnsDistinctDescendingGeneralizedEigenvaluesAndSupportsDim22()
    {
        double[] a = { 4.0, 1.0, 1.0, 3.0 };
        double[] b = { 2.0, 0.5, 0.5, 3.0 };
        double[] eigs = new double[2];
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        MathErrorCode err = DslLinearAlgebraV12Math.MatGeigSymVals(a, b, 2, eigs, ref budget);

        Assert.Equal(MathErrorCode.None, err);
        Assert.InRange(Math.Abs(eigs[0] - 2.0), 0.0, 1e-10);
        Assert.InRange(Math.Abs(eigs[1] - 0.9565217391304348), 0.0, 1e-10);

        // n = 22 exercises LargeBufferPool<double> path without excessive stackalloc
        const int n = 22;
        double[] a22 = new double[n * n];
        double[] b22 = new double[n * n];
        double[] eigs22 = new double[n];
        for (int i = 0; i < n; i++)
        {
            a22[i * n + i] = i + 1.0;
            b22[i * n + i] = 1.0;
        }

        DslExecutionBudget bLarge = DslExecutionBudget.Create(100_000, DslExecutionBudget.DefaultMaxDepth);
        Assert.Equal(MathErrorCode.None, DslLinearAlgebraV12Math.MatGeigSymVals(a22, b22, n, eigs22, ref bLarge));
        Assert.InRange(Math.Abs(eigs22[0] - 22.0), 0.0, 1e-10);
        Assert.InRange(Math.Abs(eigs22[n - 1] - 1.0), 0.0, 1e-10);
    }

    [Fact]
    public void LinearAlgebraV12_RejectsInvalidMatricesNonSpdAndOverflowDimensions()
    {
        double[] out2x2 = new double[4];

        DslExecutionBudget b1 = DslExecutionBudget.CreateDefault();
        Assert.Equal(MathErrorCode.DomainError, DslLinearAlgebraV12Math.MatSqrtm(new[] { 4.0, 2.0, 0.0, 3.0 }, 2, out2x2, ref b1));

        DslExecutionBudget b2 = DslExecutionBudget.CreateDefault();
        Assert.Equal(MathErrorCode.DomainError, DslLinearAlgebraV12Math.MatLogm(new[] { -1.0, 0.0, 0.0, 2.0 }, 2, out2x2, ref b2));

        DslExecutionBudget b3 = DslExecutionBudget.CreateDefault();
        Assert.Equal(MathErrorCode.DimensionMismatch, DslLinearAlgebraV12Math.MatCovShrinkLw(new[] { 1.0, 2.0 }, 100_000_000, 22, out2x2, ref b3));

        DslExecutionBudget b4 = DslExecutionBudget.CreateDefault();
        Assert.Equal(MathErrorCode.NonFiniteResult, DslLinearAlgebraV12Math.MatSqrtm(new[] { double.NaN, 0.0, 0.0, 1.0 }, 2, out2x2, ref b4));

        DslExecutionBudget zeroBudget = DslExecutionBudget.Create(0, DslExecutionBudget.DefaultMaxDepth);
        Assert.Equal(MathErrorCode.BudgetExceeded, DslLinearAlgebraV12Math.MatCovShrinkLw(new[] { 1.0, 2.0, 3.0, 4.0 }, 2, 2, out2x2, ref zeroBudget));
    }

    // ---- Batch A3: Calculus & Causal Signal (5 functions) ----

    [Fact]
    public void CalcGradNdAndHessianNd_MatchAnalyticalDerivativesAndGuardSteps()
    {
        Quadratic2DFunctor fn = default;
        double[] x = { 2.0, -3.0 };
        double[] grad = new double[2];
        double[] hess = new double[4];
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        // grad = [6x + 2y - 4, 2x + 10y + 7] = [2, -19]
        Assert.Equal(MathErrorCode.None, DslCalculusV12Math.CalcGradNd(fn, x, 0.0, grad, ref budget));
        Assert.InRange(Math.Abs(grad[0] - 2.0), 0.0, 1e-7);
        Assert.InRange(Math.Abs(grad[1] - (-19.0)), 0.0, 1e-7);

        // hess = [[6, 2], [2, 10]]
        Assert.Equal(MathErrorCode.None, DslCalculusV12Math.CalcHessianNd(fn, x, 0.0, hess, ref budget));
        Assert.InRange(Math.Abs(hess[0] - 6.0), 0.0, 1e-5);
        Assert.InRange(Math.Abs(hess[1] - 2.0), 0.0, 1e-5);
        Assert.InRange(Math.Abs(hess[2] - 2.0), 0.0, 1e-5);
        Assert.InRange(Math.Abs(hess[3] - 10.0), 0.0, 1e-5);

        // Out-of-range h and cancellation guard
        Assert.Equal(MathErrorCode.DomainError, DslCalculusV12Math.CalcGradNd(fn, x, 1e-12, grad, ref budget));
        Assert.Equal(MathErrorCode.DomainError, DslCalculusV12Math.CalcGradNd(fn, new[] { 1e12, 0.0 }, 1e-9, grad, ref budget));

        // Exhausted budget
        DslExecutionBudget tiny = DslExecutionBudget.Create(1, DslExecutionBudget.DefaultMaxDepth);
        Assert.Equal(MathErrorCode.BudgetExceeded, DslCalculusV12Math.CalcGradNd(fn, x, 0.0, grad, ref tiny));
    }

    [Fact]
    public void CalcArrTrapzAndCumtrapz_AreExactDecimalAndCausalAndGuardOverflow()
    {
        decimal[] y = { 1m, 3m, 5m, 9m };
        decimal[] x = { 0m, 2m, 5m, 7m };
        decimal[] cum = new decimal[4];
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        MathResult<decimal> trapz = DslCalculusV12Math.CalcArrTrapz(y, x, ref budget);
        Assert.True(trapz.IsOk);
        Assert.Equal(30m, trapz.Value);

        // Unit spacing (x empty): 0.5*(1+3) + 0.5*(3+5) + 0.5*(5+9) = 2 + 4 + 7 = 13
        MathResult<decimal> unitTrapz = DslCalculusV12Math.CalcArrTrapz(y, ReadOnlySpan<decimal>.Empty, ref budget);
        Assert.True(unitTrapz.IsOk);
        Assert.Equal(13m, unitTrapz.Value);

        Assert.Equal(MathErrorCode.None, DslCalculusV12Math.CalcArrCumtrapz(y, x, cum, ref budget));
        Assert.Equal(new[] { 0m, 4m, 16m, 30m }, cum);

        // Non-monotonic x rejected
        Assert.Equal(MathErrorCode.DomainError, DslCalculusV12Math.CalcArrTrapz(y, new[] { 0m, 2m, 2m, 7m }, ref budget).Error);

        // Decimal overflow caught cleanly
        Assert.Equal(
            MathErrorCode.ArithmeticOverflow,
            DslCalculusV12Math.CalcArrTrapz(new[] { decimal.MaxValue, decimal.MaxValue }, ReadOnlySpan<decimal>.Empty, ref budget).Error);
    }

    [Fact]
    public void CalcSavgolCausal_ReproducesPolynomialsAtHighOrderAndIsStrictlyCausal()
    {
        double[] y1 = { 1.0, 4.0, 9.0, 16.0, 25.0, 36.0 };
        double[] y2 = { 1.0, 4.0, 9.0, 16.0, 25.0, 9999.0 };
        double[] out1 = new double[6];
        double[] out2 = new double[6];
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        Assert.Equal(MathErrorCode.None, DslCalculusV12Math.CalcSavgolCausal(y1, 5, 2, out1, ref budget));
        Assert.Equal(MathErrorCode.None, DslCalculusV12Math.CalcSavgolCausal(y2, 5, 2, out2, ref budget));

        for (int i = 0; i < y1.Length; i++)
        {
            Assert.InRange(Math.Abs(out1[i] - y1[i]), 0.0, 1e-10);
        }

        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(out1[i], out2[i]);
        }

        // High-order windowLength=31, polyOrder=6 on exact degree-6 polynomial
        double[] poly6 = new double[31];
        double[] poly6Out = new double[31];
        for (int k = 0; k < 31; k++)
        {
            double t = (k - 15.0) / 15.0;
            poly6[k] = t * t * t * t * t * t;
        }

        Assert.Equal(MathErrorCode.None, DslCalculusV12Math.CalcSavgolCausal(poly6, 31, 6, poly6Out, ref budget));
        Assert.InRange(Math.Abs(poly6Out[30] - 1.0), 0.0, 1e-6);

        // Even window rejected
        Assert.Equal(MathErrorCode.DomainError, DslCalculusV12Math.CalcSavgolCausal(y1, 4, 2, out1, ref budget));
    }

    // ---- Batch A6: Discrete Math & Graph (6 functions) ----

    [Fact]
    public void GraphMstShortestPathAndComponents_MatchScipyCsgraphAndGuardBounds()
    {
        double[] g =
        {
            0, 2, 0, 6, 0,
            2, 0, 3, 8, 5,
            0, 3, 0, 0, 7,
            6, 8, 0, 0, 9,
            0, 5, 7, 9, 0,
        };
        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();

        MathResult<double> mstWeight = DslDiscreteMathV12Math.GraphMstWeight(g, 5, ref budget);
        Assert.True(mstWeight.IsOk);
        Assert.Equal(16.0, mstWeight.Value);

        // Single vertex MST = 0.0; out-of-range n rejected safely without stackalloc crash
        Assert.Equal(0.0, DslDiscreteMathV12Math.GraphMstWeight(new[] { 0.0 }, 1, ref budget).Value);
        Assert.Equal(MathErrorCode.DimensionMismatch, DslDiscreteMathV12Math.GraphMstWeight(g, 1_000_000, ref budget).Error);

        double[] edges = new double[12];
        Assert.Equal(MathErrorCode.None, DslDiscreteMathV12Math.GraphMstEdges(g, 5, edges, ref budget));
        Assert.Equal(new[] { 0.0, 1.0, 2.0, 1.0, 2.0, 3.0, 1.0, 4.0, 5.0, 0.0, 3.0, 6.0 }, edges);

        double[] dist = new double[5];
        Assert.Equal(MathErrorCode.None, DslDiscreteMathV12Math.GraphShortestPath(g, 5, 0, dist, ref budget));
        Assert.Equal(new[] { 0.0, 2.0, 5.0, 6.0, 7.0 }, dist);

        // Overflowing finite edge weights must return NonFiniteResult (not silent -1.0)
        double[] huge = { 0, 1e308, 0, 1e308, 0, 1e308, 0, 1e308, 0 };
        double[] hugeDist = new double[3];
        Assert.Equal(MathErrorCode.NonFiniteResult, DslDiscreteMathV12Math.GraphShortestPath(huge, 3, 0, hugeDist, ref budget));

        // Disconnected graph: 2 components {0,2} and {1,3}
        double[] disc =
        {
            0, 0, 1, 0,
            0, 0, 0, 4,
            1, 0, 0, 0,
            0, 4, 0, 0,
        };
        int[] labels = new int[4];
        Assert.Equal(MathErrorCode.None, DslDiscreteMathV12Math.GraphComponents(disc, 4, labels, ref budget));
        Assert.Equal(new[] { 0, 1, 0, 1 }, labels);

        // Negative weight rejected by GraphComponents
        Assert.Equal(MathErrorCode.DomainError, DslDiscreteMathV12Math.GraphComponents(new[] { 0.0, -1.0, -1.0, 0.0 }, 2, labels, ref budget));

        double[] distDisc = new double[4];
        Assert.Equal(MathErrorCode.None, DslDiscreteMathV12Math.GraphShortestPath(disc, 4, 0, distDisc, ref budget));
        Assert.Equal(new[] { 0.0, -1.0, 1.0, -1.0 }, distDisc);

        Assert.Equal(MathErrorCode.DomainError, DslDiscreteMathV12Math.GraphMstWeight(disc, 4, ref budget).Error);
    }

    [Fact]
    public void DmExtGcdAndDmCrt_MatchSympyExactIntegerResultsAndGuardOverflow()
    {
        Assert.Equal(MathErrorCode.None, DslDiscreteMathV12Math.DmExtGcd(240m, 46m, out long g, out long x, out long y));
        Assert.Equal(2L, g);
        Assert.Equal(2L, (240L * x) + (46L * y));

        Assert.Equal(MathErrorCode.None, DslDiscreteMathV12Math.DmExtGcd(0m, 0m, out long g0, out long x0, out long y0));
        Assert.Equal(0L, g0);
        Assert.Equal(0L, x0);
        Assert.Equal(0L, y0);

        DslExecutionBudget budget = DslExecutionBudget.CreateDefault();
        Assert.Equal(
            MathErrorCode.None,
            DslDiscreteMathV12Math.DmCrt(new[] { 2m, 3m, 2m }, new[] { 3m, 5m, 7m }, out long crtX, out long crtM, ref budget));
        Assert.Equal(23L, crtX);
        Assert.Equal(105L, crtM);

        // Non-coprime consistent system: x === 2 (mod 6), x === 8 (mod 10) => x === 8 (mod 30)
        Assert.Equal(
            MathErrorCode.None,
            DslDiscreteMathV12Math.DmCrt(new[] { 2m, 8m }, new[] { 6m, 10m }, out long ncX, out long ncM, ref budget));
        Assert.Equal(8L, ncX);
        Assert.Equal(30L, ncM);

        // Inconsistent system => DomainError
        Assert.Equal(
            MathErrorCode.DomainError,
            DslDiscreteMathV12Math.DmCrt(new[] { 1m, 2m }, new[] { 4m, 6m }, out _, out _, ref budget));

        // Moduli product exceeding 2^53 - 1 => ArithmeticOverflow
        Assert.Equal(
            MathErrorCode.ArithmeticOverflow,
            DslDiscreteMathV12Math.DmCrt(new[] { 1m, 1m }, new[] { 100_000_007m, 100_000_009m }, out _, out _, ref budget));
    }
}
