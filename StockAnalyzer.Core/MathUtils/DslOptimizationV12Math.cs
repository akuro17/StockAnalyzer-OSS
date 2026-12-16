using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Pure-C# v12 optimization and portfolio construction kernels for StockAnalyzer DSL
/// (<c>opt_qp_ineq</c>, <c>opt_nlls</c>, <c>port_risk_parity</c>, <c>port_max_sharpe</c>).
/// Zero-allocation on small paths via <c>stackalloc</c>; any scratch workspace exceeding
/// <see cref="MathBufferLimits.StackAllocThreshold"/> (512 doubles) is rented from
/// <see cref="LargeBufferPool{T}"/> with <c>try/finally</c> return for 256 KiB stack safety.
/// </summary>
public static class DslOptimizationV12Math
{
    private const double SymmetryRelTol = 1e-10;
    private const double PsdRelTol = 1e-10;
    private const double SpdRelTol = 1e-10;
    private const int MaxQpAdmmIterations = 2_000;
    private const int QpRhoUpdateInterval = 25;
    private const int MaxQpRefactorizations = 12;
    private const int MaxRuizIterations = 10;
    private const double QpSigma = 1e-6;
    private const double QpInitialRho = 0.1;
    private const double QpMinRho = 1e-6;
    private const double QpMaxRho = 1e6;
    private const double QpEqRhoMultiplier = 1_000.0;
    private const double QpAlpha = 1.6;
    private const double QpInfeasibilityTol = 1e-8;
    public const int MaxNllsParams = 8;
    public const int MaxNllsObservations = 512;
    private const int MinNllsMaxIter = 1;
    private const int MaxNllsMaxIter = 200;
    private const int MaxRiskParitySweeps = 5_000;
    private const double MaxSharpeMinExcessReturn = 1e-12;
    private const double SimplexSumTol = 1e-12;

    /// <summary>
    /// Solves the convex quadratic program:
    /// <c>min 0.5 x^T H x + c^T x</c> subject to <c>A_eq x = b_eq</c> (first <paramref name="nEq"/> rows),
    /// <c>A_ineq x &lt;= b_ineq</c> (remaining <c>m - nEq</c> rows), and <c>lb &lt;= x &lt;= ub</c>
    /// via OSQP-style ADMM with Ruiz equilibration and reduced <c>n x n</c> Cholesky factorization.
    /// </summary>
    public static MathErrorCode OptQpIneq(
        scoped ReadOnlySpan<double> h,
        scoped ReadOnlySpan<double> c,
        scoped ReadOnlySpan<double> a,
        scoped ReadOnlySpan<double> b,
        int n,
        int m,
        int nEq,
        scoped ReadOnlySpan<double> lb,
        scoped ReadOnlySpan<double> ub,
        double tol,
        scoped Span<double> xOut,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxQpVars || m < 0 || m > DslV12MathLimits.MaxQpConstraints || nEq < 0 || nEq > m)
        {
            return MathErrorCode.DomainError;
        }

        if ((long)m * n > 512L)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(lb) || !DslV12MathLimits.TryValidateFinite(ub))
        {
            return MathErrorCode.NonFiniteResult;
        }

        return OptQpIneqCore(h, c, a, b, n, m, nEq, lb, ub, tol, xOut, ref budget);
    }

    /// <summary>
    /// Internal QP solver allowing up to <c>MaxQpConstraints + 1</c> linear rows for homogeneous
    /// <see cref="PortMaxSharpe"/> reformulation while keeping the public <see cref="OptQpIneq"/> cap at 32.
    /// Uses a single contiguous workspace rented from <see cref="LargeBufferPool{T}"/> when total
    /// elements exceed <see cref="MathBufferLimits.StackAllocThreshold"/> (512 doubles).
    /// </summary>
    private static MathErrorCode OptQpIneqCore(
        scoped ReadOnlySpan<double> h,
        scoped ReadOnlySpan<double> c,
        scoped ReadOnlySpan<double> a,
        scoped ReadOnlySpan<double> b,
        int n,
        int m,
        int nEq,
        scoped ReadOnlySpan<double> lb,
        scoped ReadOnlySpan<double> ub,
        double tol,
        scoped Span<double> xOut,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxQpVars || m < 0 || m > DslV12MathLimits.MaxQpConstraints + 1 || nEq < 0 || nEq > m)
        {
            return MathErrorCode.DomainError;
        }

        if ((long)h.Length != (long)n * n ||
            c.Length != n ||
            (long)a.Length != (long)m * n ||
            b.Length != m ||
            lb.Length != n ||
            ub.Length != n ||
            xOut.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(tol))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol)
        {
            return MathErrorCode.DomainError;
        }

        if (!DslV12MathLimits.TryValidateFinite(h) ||
            !DslV12MathLimits.TryValidateFinite(c) ||
            !DslV12MathLimits.TryValidateFinite(a) ||
            !DslV12MathLimits.TryValidateFinite(b))
        {
            return MathErrorCode.NonFiniteResult;
        }

        int boundedBoxCount = 0;
        for (int j = 0; j < n; j++)
        {
            if (double.IsNaN(lb[j]) || double.IsNaN(ub[j]))
            {
                return MathErrorCode.NonFiniteResult;
            }

            if (lb[j] > ub[j])
            {
                return MathErrorCode.DomainError;
            }

            if (!double.IsNegativeInfinity(lb[j]) || !double.IsPositiveInfinity(ub[j]))
            {
                boundedBoxCount++;
            }
        }

        int nn = n * n;
        int mTot = m + boundedBoxCount;

        // Single contiguous workspace: keeps stack usage strictly <= 512 doubles.
        // Layout:
        //   hSym[nn], hScaled[nn], sysMat[nn], cholL[nn], evecs[nn]    (5 * nn)
        //   aFull[mTot * n], aScaled[mTot * n]                         (2 * mTot * n)
        //   evals[n], dCol[n], cScaled[n], colInf[n], x[n], xPrev[n],
        //   xTilde[n], rhs[n], xUnscaled[n]                            (9 * n)
        //   lFull[mTot], uFull[mTot], eRow[mTot], rowInf[mTot],
        //   lScaled[mTot], uScaled[mTot], z[mTot], zPrev[mTot],
        //   zTilde[mTot], yDual[mTot], yPrev[mTot], axUnscaled[mTot],
        //   zUnscaled[mTot], yUnscaled[mTot]                           (14 * mTot)
        int totalWorkLen = (5 * nn) + (2 * mTot * n) + (9 * n) + (14 * mTot);
        double[]? rented = totalWorkLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWorkLen)
            : null;
        try
        {
            Span<double> work = rented != null
                ? rented.AsSpan(0, totalWorkLen)
                : stackalloc double[totalWorkLen];
            int off = 0;
            Span<double> hSym = work.Slice(off, nn); off += nn;
            Span<double> hScaled = work.Slice(off, nn); off += nn;
            Span<double> sysMat = work.Slice(off, nn); off += nn;
            Span<double> cholL = work.Slice(off, nn); off += nn;
            Span<double> evecs = work.Slice(off, nn); off += nn;

            Span<double> aFull = work.Slice(off, mTot * n); off += mTot * n;
            Span<double> aScaled = work.Slice(off, mTot * n); off += mTot * n;

            Span<double> evals = work.Slice(off, n); off += n;
            Span<double> dCol = work.Slice(off, n); off += n;
            Span<double> cScaled = work.Slice(off, n); off += n;
            Span<double> colInf = work.Slice(off, n); off += n;
            Span<double> x = work.Slice(off, n); off += n;
            Span<double> xPrev = work.Slice(off, n); off += n;
            Span<double> xTilde = work.Slice(off, n); off += n;
            Span<double> rhs = work.Slice(off, n); off += n;
            Span<double> xUnscaled = work.Slice(off, n); off += n;

            Span<double> lFull = work.Slice(off, mTot); off += mTot;
            Span<double> uFull = work.Slice(off, mTot); off += mTot;
            Span<double> eRow = work.Slice(off, mTot); off += mTot;
            Span<double> rowInf = work.Slice(off, mTot); off += mTot;
            Span<double> lScaled = work.Slice(off, mTot); off += mTot;
            Span<double> uScaled = work.Slice(off, mTot); off += mTot;
            Span<double> z = work.Slice(off, mTot); off += mTot;
            Span<double> zPrev = work.Slice(off, mTot); off += mTot;
            Span<double> zTilde = work.Slice(off, mTot); off += mTot;
            Span<double> yDual = work.Slice(off, mTot); off += mTot;
            Span<double> yPrev = work.Slice(off, mTot); off += mTot;
            Span<double> axUnscaled = work.Slice(off, mTot); off += mTot;
            Span<double> zUnscaled = work.Slice(off, mTot); off += mTot;
            Span<double> yUnscaled = work.Slice(off, mTot);

            // Small byte mask (mTot <= 49 bytes) fits trivially on stack.
            Span<byte> isEqRow = stackalloc byte[mTot];

            // Symmetrize and verify H is symmetric PSD (scaled by hInf so tiny negative-definite H is rejected).
            double hInf = DslLinearAlgebraMath.ComputeInfinityNorm(h, n, n);
            double symLimit = hInf > 0.0 ? SymmetryRelTol * hInf : 0.0;
            for (int i = 0; i < n; i++)
            {
                hSym[(i * n) + i] = h[(i * n) + i];
                for (int j = i + 1; j < n; j++)
                {
                    double hij = h[(i * n) + j];
                    double hji = h[(j * n) + i];
                    if (Math.Abs(hij - hji) > symLimit)
                    {
                        return MathErrorCode.DomainError;
                    }

                    double avg = 0.5 * (hij + hji);
                    hSym[(i * n) + j] = avg;
                    hSym[(j * n) + i] = avg;
                }
            }

            if (hInf > 0.0)
            {
                MathErrorCode eigErr = DslLinearAlgebraMath.MatEigenSym(hSym, n, evals, evecs, ref budget);
                if (eigErr != MathErrorCode.None)
                {
                    return eigErr;
                }

                // MatEigenSym sorts descending: evals[n - 1] is lambda_min.
                if (evals[n - 1] < -PsdRelTol * hInf)
                {
                    return MathErrorCode.DomainError;
                }
            }

            // Stack active constraints A_tilde = [A; I_bounded] and classify equality rows BEFORE Ruiz scaling.
            aFull.Clear();
            isEqRow.Clear();
            for (int i = 0; i < m; i++)
            {
                int rowOff = i * n;
                for (int j = 0; j < n; j++)
                {
                    aFull[rowOff + j] = a[rowOff + j];
                }

                if (i < nEq)
                {
                    lFull[i] = b[i];
                    uFull[i] = b[i];
                    isEqRow[i] = 1;
                }
                else
                {
                    lFull[i] = double.NegativeInfinity;
                    uFull[i] = b[i];
                }
            }

            int boxRow = m;
            for (int j = 0; j < n; j++)
            {
                if (double.IsNegativeInfinity(lb[j]) && double.IsPositiveInfinity(ub[j]))
                {
                    continue;
                }

                aFull[(boxRow * n) + j] = 1.0;
                lFull[boxRow] = lb[j];
                uFull[boxRow] = ub[j];
                if (!double.IsInfinity(lb[j]) && !double.IsInfinity(ub[j]) && lb[j] == ub[j])
                {
                    isEqRow[boxRow] = 1;
                }
                boxRow++;
            }

            // Ruiz equilibration
            dCol.Fill(1.0);
            eRow.Fill(1.0);
            hSym.CopyTo(hScaled);
            aFull.CopyTo(aScaled);
            c.CopyTo(cScaled);
            double costScale = 1.0;

            long ruizPassOps = ((long)nn) + ((long)mTot * n);
            for (int rIter = 0; rIter < MaxRuizIterations; rIter++)
            {
                if (!budget.TryConsumeOps(ruizPassOps))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                colInf.Clear();
                rowInf.Clear();

                for (int i = 0; i < n; i++)
                {
                    int rowOff = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        double v = Math.Abs(hScaled[rowOff + j]);
                        if (v > colInf[i]) colInf[i] = v;
                    }
                }

                for (int i = 0; i < mTot; i++)
                {
                    int rowOff = i * n;
                    double rMax = 0.0;
                    for (int j = 0; j < n; j++)
                    {
                        double v = Math.Abs(aScaled[rowOff + j]);
                        if (v > rMax) rMax = v;
                        if (v > colInf[j]) colInf[j] = v;
                    }
                    rowInf[i] = rMax;
                }

                double maxDev = 0.0;
                for (int j = 0; j < n; j++)
                {
                    double s = colInf[j] > 1e-12 ? 1.0 / Math.Sqrt(colInf[j]) : 1.0;
                    dCol[j] *= s;
                    colInf[j] = s;
                    double dev = Math.Abs(1.0 - s);
                    if (dev > maxDev) maxDev = dev;
                }

                for (int i = 0; i < mTot; i++)
                {
                    double s = rowInf[i] > 1e-12 ? 1.0 / Math.Sqrt(rowInf[i]) : 1.0;
                    eRow[i] *= s;
                    rowInf[i] = s;
                    double dev = Math.Abs(1.0 - s);
                    if (dev > maxDev) maxDev = dev;
                }

                for (int i = 0; i < n; i++)
                {
                    double si = colInf[i];
                    int rowOff = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        hScaled[rowOff + j] *= si * colInf[j];
                    }
                    cScaled[i] *= si;
                }

                for (int i = 0; i < mTot; i++)
                {
                    double ei = rowInf[i];
                    int rowOff = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        aScaled[rowOff + j] *= ei * colInf[j];
                    }
                }

                double hRowMean = 0.0;
                for (int i = 0; i < n; i++)
                {
                    double rMax = 0.0;
                    int rowOff = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        double v = Math.Abs(hScaled[rowOff + j]);
                        if (v > rMax) rMax = v;
                    }
                    hRowMean += rMax;
                }
                hRowMean /= n;

                double cMax = 0.0;
                for (int j = 0; j < n; j++)
                {
                    double v = Math.Abs(cScaled[j]);
                    if (v > cMax) cMax = v;
                }

                double denom = Math.Max(hRowMean, cMax);
                double gamma = denom > 1e-12 ? 1.0 / denom : 1.0;
                gamma = Math.Clamp(gamma, 1e-4, 1e4);
                costScale *= gamma;
                for (int idx = 0; idx < nn; idx++) hScaled[idx] *= gamma;
                for (int j = 0; j < n; j++) cScaled[j] *= gamma;

                if (maxDev < 1e-4)
                {
                    break;
                }
            }

            for (int i = 0; i < mTot; i++)
            {
                lScaled[i] = double.IsNegativeInfinity(lFull[i]) ? double.NegativeInfinity : eRow[i] * lFull[i];
                uScaled[i] = double.IsPositiveInfinity(uFull[i]) ? double.PositiveInfinity : eRow[i] * uFull[i];
            }

            x.Clear();
            xPrev.Clear();
            z.Clear();
            yDual.Clear();
            yPrev.Clear();

            double rho = QpInitialRho;
            int refactorCount = 0;

            MathErrorCode factErr = FactorQpSystem(hScaled, aScaled, isEqRow, n, mTot, rho, sysMat, cholL, ref budget);
            if (factErr != MathErrorCode.None)
            {
                return factErr == MathErrorCode.BudgetExceeded ? MathErrorCode.BudgetExceeded : MathErrorCode.ConvergenceFailure;
            }

            double epsAbs = tol;
            double epsRel = tol;
            // Calibrated per-iteration ops: linear rows are dense (m * n), box rows are diagonal (boundedBoxCount).
            long iterOps = Math.Max(1L, ((long)nn / 2L) + ((long)m * n) + boundedBoxCount);

            for (int iter = 1; iter <= MaxQpAdmmIterations; iter++)
            {
                if (!budget.TryConsumeOps(iterOps))
                {
                    return MathErrorCode.BudgetExceeded;
                }

                x.CopyTo(xPrev);
                yDual.CopyTo(yPrev);

                for (int j = 0; j < n; j++)
                {
                    rhs[j] = (QpSigma * x[j]) - cScaled[j];
                }

                for (int i = 0; i < mTot; i++)
                {
                    double rhoI = isEqRow[i] != 0 ? rho * QpEqRhoMultiplier : rho;
                    double coeff = (rhoI * z[i]) - yDual[i];
                    int rowOff = i * n;
                    for (int j = 0; j < n; j++)
                    {
                        rhs[j] += aScaled[rowOff + j] * coeff;
                    }
                }

                SolveCholeskyLower(cholL, n, rhs, xTilde);

                for (int i = 0; i < mTot; i++)
                {
                    int rowOff = i * n;
                    double sum = 0.0;
                    for (int j = 0; j < n; j++)
                    {
                        sum += aScaled[rowOff + j] * xTilde[j];
                    }
                    zTilde[i] = sum;
                }

                z.CopyTo(zPrev);

                for (int j = 0; j < n; j++)
                {
                    x[j] = (QpAlpha * xTilde[j]) + ((1.0 - QpAlpha) * x[j]);
                    if (!double.IsFinite(x[j]))
                    {
                        return MathErrorCode.ConvergenceFailure;
                    }
                }

                for (int i = 0; i < mTot; i++)
                {
                    double rhoI = isEqRow[i] != 0 ? rho * QpEqRhoMultiplier : rho;
                    double zRelax = (QpAlpha * zTilde[i]) + ((1.0 - QpAlpha) * zPrev[i]);
                    double v = zRelax + (yDual[i] / rhoI);
                    double zNew = Math.Clamp(v, lScaled[i], uScaled[i]);
                    z[i] = zNew;
                    yDual[i] += rhoI * (zRelax - zNew);
                    if (!double.IsFinite(z[i]) || !double.IsFinite(yDual[i]))
                    {
                        return MathErrorCode.ConvergenceFailure;
                    }
                }

                if (iter % QpRhoUpdateInterval == 0 || iter == MaxQpAdmmIterations)
                {
                    double invCostScale = 1.0 / costScale;
                    for (int j = 0; j < n; j++)
                    {
                        xUnscaled[j] = dCol[j] * x[j];
                    }

                    double priRes = 0.0;
                    double priScale = 0.0;
                    for (int i = 0; i < mTot; i++)
                    {
                        int rowOff = i * n;
                        double ax = 0.0;
                        for (int j = 0; j < n; j++)
                        {
                            ax += aFull[rowOff + j] * xUnscaled[j];
                        }

                        axUnscaled[i] = ax;
                        double zu = z[i] / eRow[i];
                        zUnscaled[i] = zu;
                        yUnscaled[i] = eRow[i] * invCostScale * yDual[i];

                        double r = Math.Abs(ax - zu);
                        if (r > priRes) priRes = r;
                        double axAbs = Math.Abs(ax);
                        if (axAbs > priScale) priScale = axAbs;
                        double zuAbs = Math.Abs(zu);
                        if (zuAbs > priScale) priScale = zuAbs;
                    }

                    double dualRes = 0.0;
                    double dualScale = 0.0;
                    for (int j = 0; j < n; j++)
                    {
                        double hx = 0.0;
                        int hRow = j * n;
                        for (int k = 0; k < n; k++)
                        {
                            hx += hSym[hRow + k] * xUnscaled[k];
                        }

                        double aty = 0.0;
                        for (int i = 0; i < mTot; i++)
                        {
                            aty += aFull[(i * n) + j] * yUnscaled[i];
                        }

                        double r = Math.Abs(hx + c[j] + aty);
                        if (r > dualRes) dualRes = r;
                        double hxAbs = Math.Abs(hx);
                        if (hxAbs > dualScale) dualScale = hxAbs;
                        double cAbs = Math.Abs(c[j]);
                        if (cAbs > dualScale) dualScale = cAbs;
                        double atyAbs = Math.Abs(aty);
                        if (atyAbs > dualScale) dualScale = atyAbs;
                    }

                    double epsPri = epsAbs + (epsRel * priScale);
                    double epsDual = epsAbs + (epsRel * dualScale);

                    if (priRes <= epsPri && dualRes <= epsDual)
                    {
                        for (int j = 0; j < n; j++)
                        {
                            double xv = Math.Clamp(xUnscaled[j], lb[j], ub[j]);
                            if (!double.IsFinite(xv))
                            {
                                return MathErrorCode.NonFiniteResult;
                            }
                            xOut[j] = xv;
                        }

                        return MathErrorCode.None;
                    }

                    // OSQP primal infeasibility certificate check on deltaY = E * (yDual - yPrev).
                    if (iter >= 50)
                    {
                        double dyNorm = 0.0;
                        double supportVal = 0.0;
                        for (int i = 0; i < mTot; i++)
                        {
                            double dy = eRow[i] * (yDual[i] - yPrev[i]);
                            double ady = Math.Abs(dy);
                            if (ady > dyNorm) dyNorm = ady;
                            if (dy > 0.0 && !double.IsPositiveInfinity(uFull[i]))
                            {
                                supportVal += uFull[i] * dy;
                            }
                            else if (dy < 0.0 && !double.IsNegativeInfinity(lFull[i]))
                            {
                                supportVal += lFull[i] * dy;
                            }
                            else if (dy != 0.0)
                            {
                                supportVal = double.PositiveInfinity;
                            }
                        }

                        if (dyNorm > 1e-12 && supportVal < -QpInfeasibilityTol * dyNorm)
                        {
                            double atDyInf = 0.0;
                            for (int j = 0; j < n; j++)
                            {
                                double s = 0.0;
                                for (int i = 0; i < mTot; i++)
                                {
                                    s += aFull[(i * n) + j] * eRow[i] * (yDual[i] - yPrev[i]);
                                }
                                double asVal = Math.Abs(s);
                                if (asVal > atDyInf) atDyInf = asVal;
                            }

                            if (atDyInf <= QpInfeasibilityTol * dyNorm)
                            {
                                return MathErrorCode.ConvergenceFailure;
                            }
                        }
                    }

                    if (refactorCount < MaxQpRefactorizations && priScale > 0.0 && dualScale > 0.0)
                    {
                        double priNorm = priRes / Math.Max(priScale, 1e-12);
                        double dualNorm = dualRes / Math.Max(dualScale, 1e-12);
                        if (priNorm > 1e-15 && dualNorm > 1e-15)
                        {
                            double ratio = Math.Sqrt(priNorm / dualNorm);
                            double newRho = Math.Clamp(rho * ratio, QpMinRho, QpMaxRho);
                            if (newRho > rho * 2.0 || newRho < rho * 0.5)
                            {
                                rho = newRho;
                                refactorCount++;
                                MathErrorCode refactErr = FactorQpSystem(hScaled, aScaled, isEqRow, n, mTot, rho, sysMat, cholL, ref budget);
                                if (refactErr != MathErrorCode.None)
                                {
                                    return refactErr == MathErrorCode.BudgetExceeded
                                        ? MathErrorCode.BudgetExceeded
                                        : MathErrorCode.ConvergenceFailure;
                                }
                            }
                        }
                    }
                }
            }

            return MathErrorCode.ConvergenceFailure;
        }
        finally
        {
            if (rented != null)
            {
                LargeBufferPool<double>.Return(rented);
            }
        }
    }

    private static MathErrorCode FactorQpSystem(
        scoped ReadOnlySpan<double> hScaled,
        scoped ReadOnlySpan<double> aScaled,
        scoped ReadOnlySpan<byte> isEqRow,
        int n,
        int mTot,
        double rho,
        scoped Span<double> sysMat,
        scoped Span<double> cholL,
        ref DslExecutionBudget budget)
    {
        if (!budget.TryConsumeOps((long)mTot * n * n))
        {
            return MathErrorCode.BudgetExceeded;
        }

        int nn = n * n;
        for (int idx = 0; idx < nn; idx++)
        {
            sysMat[idx] = hScaled[idx];
        }

        for (int j = 0; j < n; j++)
        {
            sysMat[(j * n) + j] += QpSigma;
        }

        for (int i = 0; i < mTot; i++)
        {
            double rhoI = isEqRow[i] != 0 ? rho * QpEqRhoMultiplier : rho;
            int rowOff = i * n;
            for (int r = 0; r < n; r++)
            {
                double air = aScaled[rowOff + r];
                if (air == 0.0) continue;
                double scaledAir = rhoI * air;
                int sRow = r * n;
                for (int cIdx = r; cIdx < n; cIdx++)
                {
                    sysMat[sRow + cIdx] += scaledAir * aScaled[rowOff + cIdx];
                }
            }
        }

        for (int r = 0; r < n; r++)
        {
            for (int cIdx = r + 1; cIdx < n; cIdx++)
            {
                sysMat[(cIdx * n) + r] = sysMat[(r * n) + cIdx];
            }
        }

        return DslLinearAlgebraMath.MatChol(sysMat, n, cholL, ref budget);
    }

    private static void SolveCholeskyLower(
        scoped ReadOnlySpan<double> lower,
        int n,
        scoped ReadOnlySpan<double> rhs,
        scoped Span<double> sol)
    {
        for (int i = 0; i < n; i++)
        {
            double sum = rhs[i];
            int rowOff = i * n;
            for (int j = 0; j < i; j++)
            {
                sum -= lower[rowOff + j] * sol[j];
            }
            sol[i] = sum / lower[rowOff + i];
        }

        for (int i = n - 1; i >= 0; i--)
        {
            double sum = sol[i];
            for (int j = i + 1; j < n; j++)
            {
                sum -= lower[(j * n) + i] * sol[j];
            }
            sol[i] = sum / lower[(i * n) + i];
        }
    }

    /// <summary>
    /// Solves nonlinear least squares <c>min_p 0.5 * sum_i r_i(p)^2</c> via Levenberg-Marquardt
    /// with forward-difference Jacobian and Nielsen damping updates using a zero-allocation
    /// <see cref="INdResidualFunction"/> functor.
    /// </summary>
    public static MathErrorCode OptNlls<TFunc>(
        TFunc residualFunc,
        scoped ReadOnlySpan<double> p0,
        double tol,
        int maxIter,
        scoped Span<double> pOut,
        ref DslExecutionBudget budget)
        where TFunc : struct, INdResidualFunction
    {
        int p = residualFunc.ParamCount;
        int m = residualFunc.ObservationCount;
        if (p < 1 || p > MaxNllsParams || m < p || m > MaxNllsObservations)
        {
            return MathErrorCode.DomainError;
        }

        if (p0.Length != p || pOut.Length < p)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(tol))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol || maxIter < MinNllsMaxIter || maxIter > MaxNllsMaxIter)
        {
            return MathErrorCode.DomainError;
        }

        if (!DslV12MathLimits.TryValidateFinite(p0))
        {
            return MathErrorCode.NonFiniteResult;
        }

        int jacLen = m * p;
        int workLen = jacLen + (3 * m);
        double[]? rented = workLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(workLen)
            : null;
        try
        {
            Span<double> work = rented != null
                ? rented.AsSpan(0, workLen)
                : stackalloc double[workLen];
            Span<double> jac = work.Slice(0, jacLen);
            Span<double> r = work.Slice(jacLen, m);
            Span<double> rPert = work.Slice(jacLen + m, m);
            Span<double> rTrial = work.Slice(jacLen + (2 * m), m);

            // p <= 8: auxiliary stackalloc = 3*p*p + 5*p <= 232 doubles (well below 512).
            Span<double> curP = stackalloc double[p];
            Span<double> trialP = stackalloc double[p];
            Span<double> delta = stackalloc double[p];
            Span<double> jtj = stackalloc double[p * p];
            Span<double> damped = stackalloc double[p * p];
            Span<double> cholL = stackalloc double[p * p];
            Span<double> gVec = stackalloc double[p];
            Span<double> negG = stackalloc double[p];

            p0.CopyTo(curP);

            if (!residualFunc.TryEvaluateResiduals(curP, r, ref budget))
            {
                return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
            }

            if (!DslV12MathLimits.TryValidateFinite(r))
            {
                return MathErrorCode.NonFiniteResult;
            }

            double cost = 0.5 * Dot(r, r);
            if (!double.IsFinite(cost))
            {
                return MathErrorCode.NonFiniteResult;
            }

            // Dimensionless Marquardt damping factor (diagonal scaling is applied via diagScale below).
            double lambda = 1e-3;
            double nu = 2.0;
            bool needJacobian = true;
            double sqrtEps = 1.4901161193847656e-8;

            for (int iter = 0; iter < maxIter; iter++)
            {
                if (needJacobian)
                {
                    if (!budget.TryConsumeOps((long)m * p * 2L))
                    {
                        return MathErrorCode.BudgetExceeded;
                    }

                    curP.CopyTo(trialP);
                    for (int j = 0; j < p; j++)
                    {
                        double pj = curP[j];
                        double h = sqrtEps * Math.Max(1.0, Math.Abs(pj));
                        trialP[j] = pj + h;
                        double actualH = trialP[j] - pj;
                        if (!residualFunc.TryEvaluateResiduals(trialP, rPert, ref budget))
                        {
                            return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
                        }

                        trialP[j] = pj;
                        double invH = 1.0 / actualH;
                        for (int i = 0; i < m; i++)
                        {
                            double deriv = (rPert[i] - r[i]) * invH;
                            if (!double.IsFinite(deriv))
                            {
                                return MathErrorCode.NonFiniteResult;
                            }
                            jac[(i * p) + j] = deriv;
                        }
                    }

                    jtj.Clear();
                    gVec.Clear();
                    for (int i = 0; i < m; i++)
                    {
                        double ri = r[i];
                        int jRow = i * p;
                        for (int aIdx = 0; aIdx < p; aIdx++)
                        {
                            double jia = jac[jRow + aIdx];
                            gVec[aIdx] += jia * ri;
                            int hRow = aIdx * p;
                            for (int bIdx = aIdx; bIdx < p; bIdx++)
                            {
                                jtj[hRow + bIdx] += jia * jac[jRow + bIdx];
                            }
                        }
                    }

                    double maxDiag = 0.0;
                    double gInf = 0.0;
                    double maxCos = 0.0;
                    double rNorm = Math.Sqrt(2.0 * cost);
                    for (int aIdx = 0; aIdx < p; aIdx++)
                    {
                        double ag = Math.Abs(gVec[aIdx]);
                        if (ag > gInf) gInf = ag;
                        double d = jtj[(aIdx * p) + aIdx];
                        if (d > maxDiag) maxDiag = d;
                        if (d > 0.0 && rNorm > 0.0)
                        {
                            double cosVal = ag / (Math.Sqrt(d) * rNorm);
                            if (cosVal > maxCos) maxCos = cosVal;
                        }

                        for (int bIdx = aIdx + 1; bIdx < p; bIdx++)
                        {
                            jtj[(bIdx * p) + aIdx] = jtj[(aIdx * p) + bIdx];
                        }
                    }

                    if (maxDiag == 0.0)
                    {
                        if (cost <= tol * tol)
                        {
                            curP.CopyTo(pOut);
                            return MathErrorCode.None;
                        }

                        return MathErrorCode.ConvergenceFailure;
                    }

                    // Scale-aware gradient / cosine orthogonality stopping test (handles noisy and tiny-scale residuals).
                    double gradFloor = rNorm > 0.0 ? tol * Math.Sqrt(maxDiag) * rNorm : tol;
                    if (gInf <= gradFloor || (rNorm > 0.0 && maxCos <= Math.Max(tol, 1e-7)))
                    {
                        curP.CopyTo(pOut);
                        return MathErrorCode.None;
                    }

                    needJacobian = false;
                }
                else
                {
                    if (!budget.TryConsumeOps(((long)p * p) + m))
                    {
                        return MathErrorCode.BudgetExceeded;
                    }
                }

                // Solve (J^T J + lambda * diag(max(J^T J_ii, 1e-12))) delta = -g
                jtj.CopyTo(damped);
                for (int j = 0; j < p; j++)
                {
                    double diagScale = Math.Max(jtj[(j * p) + j], 1e-12);
                    damped[(j * p) + j] += lambda * diagScale;
                    negG[j] = -gVec[j];
                }

                MathErrorCode cholErr = DslLinearAlgebraMath.MatChol(damped, p, cholL, ref budget);
                if (cholErr == MathErrorCode.BudgetExceeded)
                {
                    return MathErrorCode.BudgetExceeded;
                }

                if (cholErr != MathErrorCode.None)
                {
                    lambda *= nu;
                    nu *= 2.0;
                    if (lambda > 1e16 || !double.IsFinite(lambda))
                    {
                        return MathErrorCode.ConvergenceFailure;
                    }
                    continue;
                }

                SolveCholeskyLower(cholL, p, negG, delta);

                double stepInf = 0.0;
                double pInf = 0.0;
                for (int j = 0; j < p; j++)
                {
                    if (!double.IsFinite(delta[j]))
                    {
                        return MathErrorCode.NonFiniteResult;
                    }
                    double ad = Math.Abs(delta[j]);
                    if (ad > stepInf) stepInf = ad;
                    double ap = Math.Abs(curP[j]);
                    if (ap > pInf) pInf = ap;
                    trialP[j] = curP[j] + delta[j];
                }

                if (!residualFunc.TryEvaluateResiduals(trialP, rTrial, ref budget))
                {
                    return DslNumericalAnalysisMath.ResolveFunctorError(in budget);
                }

                if (!DslV12MathLimits.TryValidateFinite(rTrial))
                {
                    lambda *= nu;
                    nu *= 2.0;
                    if (lambda > 1e16 || !double.IsFinite(lambda))
                    {
                        return MathErrorCode.ConvergenceFailure;
                    }
                    continue;
                }

                double trialCost = 0.5 * Dot(rTrial, rTrial);
                double predRed = 0.0;
                for (int j = 0; j < p; j++)
                {
                    double diagScale = Math.Max(jtj[(j * p) + j], 1e-12);
                    predRed += 0.5 * delta[j] * ((lambda * diagScale * delta[j]) - gVec[j]);
                }

                double actualRed = cost - trialCost;
                double gainRatio = predRed > 0.0 ? actualRed / predRed : -1.0;

                if (double.IsFinite(trialCost) && gainRatio > 0.0)
                {
                    trialP.CopyTo(curP);
                    rTrial.CopyTo(r);
                    double prevCost = cost;
                    cost = trialCost;
                    double factor = 1.0 - Math.Pow((2.0 * gainRatio) - 1.0, 3.0);
                    lambda *= Math.Max(1.0 / 3.0, factor);
                    if (lambda < 1e-12) lambda = 1e-12;
                    nu = 2.0;
                    needJacobian = true;

                    bool smallStep = stepInf <= tol * (1.0 + pInf);
                    bool smallRelCost = prevCost > 0.0 && Math.Abs(prevCost - cost) <= tol * tol * prevCost && stepInf <= Math.Sqrt(tol) * (1.0 + pInf);
                    if (smallStep || smallRelCost)
                    {
                        curP.CopyTo(pOut);
                        return MathErrorCode.None;
                    }
                }
                else
                {
                    lambda *= nu;
                    nu *= 2.0;
                    if (lambda > 1e16 || !double.IsFinite(lambda))
                    {
                        return MathErrorCode.ConvergenceFailure;
                    }
                }
            }

            return MathErrorCode.ConvergenceFailure;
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
    /// Computes the Equal Risk Contribution (or custom risk-budget) long-only portfolio weights
    /// via Spinu's (2013) convex coordinate descent formulation on a strictly SPD covariance matrix
    /// (<c>1 &lt;= n &lt;= 16</c>).
    /// </summary>
    public static MathErrorCode PortRiskParity(
        scoped ReadOnlySpan<double> cov,
        int n,
        scoped ReadOnlySpan<double> riskBudget,
        double tol,
        scoped Span<double> weightsOut,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxQpVars)
        {
            return MathErrorCode.DomainError;
        }

        if ((long)cov.Length != (long)n * n || weightsOut.Length < n || (!riskBudget.IsEmpty && riskBudget.Length != n))
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(tol) || !DslV12MathLimits.TryValidateFinite(cov))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol)
        {
            return MathErrorCode.DomainError;
        }

        Span<double> b = stackalloc double[n];
        if (riskBudget.IsEmpty)
        {
            double eq = 1.0 / n;
            b.Fill(eq);
        }
        else
        {
            if (!DslV12MathLimits.TryValidateFinite(riskBudget))
            {
                return MathErrorCode.NonFiniteResult;
            }

            double sumB = 0.0;
            for (int i = 0; i < n; i++)
            {
                if (riskBudget[i] <= 0.0)
                {
                    return MathErrorCode.DomainError;
                }
                sumB += riskBudget[i];
            }

            if (!(sumB > 0.0) || !double.IsFinite(sumB))
            {
                return MathErrorCode.DomainError;
            }

            for (int i = 0; i < n; i++)
            {
                b[i] = riskBudget[i] / sumB;
            }
        }

        int nn = n * n;
        Span<double> symCov = stackalloc double[nn];
        MathErrorCode spdErr = ValidateAndSymmetrizeSpd(cov, n, symCov, ref budget);
        if (spdErr != MathErrorCode.None)
        {
            return spdErr;
        }

        if (n == 1)
        {
            weightsOut[0] = 1.0;
            return MathErrorCode.None;
        }

        Span<double> y = stackalloc double[n];
        for (int i = 0; i < n; i++)
        {
            double diag = symCov[(i * n) + i];
            y[i] = Math.Sqrt(b[i] / diag);
        }

        Span<double> sigmaY = stackalloc double[n];
        long sweepOps = (2L * n * n) + (3L * n);

        for (int sweep = 0; sweep < MaxRiskParitySweeps; sweep++)
        {
            if (!budget.TryConsumeOps(sweepOps))
            {
                return MathErrorCode.BudgetExceeded;
            }

            for (int i = 0; i < n; i++)
            {
                int rowOff = i * n;
                double aii = symCov[rowOff + i];
                double ui = 0.0;
                for (int j = 0; j < n; j++)
                {
                    if (j != i)
                    {
                        ui += symCov[rowOff + j] * y[j];
                    }
                }

                double disc = (ui * ui) + (4.0 * aii * b[i]);
                if (!double.IsFinite(disc) || disc < 0.0)
                {
                    return MathErrorCode.NonFiniteResult;
                }

                double sqrtDisc = Math.Sqrt(disc);
                double yiNew = ui >= 0.0
                    ? (2.0 * b[i]) / (ui + sqrtDisc)
                    : (-ui + sqrtDisc) / (2.0 * aii);
                if (!double.IsFinite(yiNew) || !(yiNew > 0.0))
                {
                    return MathErrorCode.NonFiniteResult;
                }

                y[i] = yiNew;
            }

            double totalRisk = 0.0;
            for (int i = 0; i < n; i++)
            {
                int rowOff = i * n;
                double sy = 0.0;
                for (int j = 0; j < n; j++)
                {
                    sy += symCov[rowOff + j] * y[j];
                }
                sigmaY[i] = sy;
                totalRisk += y[i] * sy;
            }

            if (!(totalRisk > 0.0) || !double.IsFinite(totalRisk))
            {
                return MathErrorCode.NonFiniteResult;
            }

            double maxRcErr = 0.0;
            for (int i = 0; i < n; i++)
            {
                double rc = (y[i] * sigmaY[i]) / totalRisk;
                double err = Math.Abs(rc - b[i]);
                if (err > maxRcErr) maxRcErr = err;
            }

            if (maxRcErr <= tol)
            {
                double sumY = 0.0;
                for (int i = 0; i < n; i++) sumY += y[i];
                for (int i = 0; i < n; i++)
                {
                    weightsOut[i] = y[i] / sumY;
                }
                return MathErrorCode.None;
            }
        }

        return MathErrorCode.ConvergenceFailure;
    }

    /// <summary>
    /// Computes the maximum Sharpe ratio tangency portfolio weights under box bounds
    /// <c>lb &lt;= w &lt;= ub</c> and <c>sum(w) = 1</c> via the Cornuejols-Tutuncu (2006)
    /// homogeneous QP transformation delegated to <see cref="OptQpIneqCore"/>, followed by
    /// exact box-simplex projection.
    /// </summary>
    public static MathErrorCode PortMaxSharpe(
        scoped ReadOnlySpan<double> mu,
        scoped ReadOnlySpan<double> cov,
        double rf,
        int n,
        scoped ReadOnlySpan<double> lb,
        scoped ReadOnlySpan<double> ub,
        double tol,
        scoped Span<double> weightsOut,
        ref DslExecutionBudget budget)
    {
        if (n < 2 || n > DslV12MathLimits.MaxQpVars)
        {
            return MathErrorCode.DomainError;
        }

        if (mu.Length != n || (long)cov.Length != (long)n * n || lb.Length != n || ub.Length != n || weightsOut.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!double.IsFinite(rf) || !double.IsFinite(tol) ||
            !DslV12MathLimits.TryValidateFinite(mu) ||
            !DslV12MathLimits.TryValidateFinite(cov) ||
            !DslV12MathLimits.TryValidateFinite(lb) ||
            !DslV12MathLimits.TryValidateFinite(ub))
        {
            return MathErrorCode.NonFiniteResult;
        }

        if (tol < DslTolerance.MinTol || tol > DslTolerance.MaxTol)
        {
            return MathErrorCode.DomainError;
        }

        double sumLb = 0.0;
        double sumUb = 0.0;
        for (int i = 0; i < n; i++)
        {
            if (lb[i] > ub[i])
            {
                return MathErrorCode.DomainError;
            }
            sumLb += lb[i];
            sumUb += ub[i];
        }

        if (sumLb > 1.0 + SimplexSumTol || sumUb < 1.0 - SimplexSumTol)
        {
            return MathErrorCode.DomainError;
        }

        // Degenerate singleton feasible point when sumLb == 1 or sumUb == 1
        if (Math.Abs(sumLb - 1.0) <= SimplexSumTol)
        {
            for (int i = 0; i < n; i++) weightsOut[i] = lb[i];
            return MathErrorCode.None;
        }

        if (Math.Abs(sumUb - 1.0) <= SimplexSumTol)
        {
            for (int i = 0; i < n; i++) weightsOut[i] = ub[i];
            return MathErrorCode.None;
        }

        int nn = n * n;
        int maxRows = 1 + (2 * n);
        int totalWorkLen = nn + (maxRows * n) + maxRows + (5 * n);
        double[]? rented = totalWorkLen > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<double>.Rent(totalWorkLen)
            : null;
        try
        {
            Span<double> work = rented != null
                ? rented.AsSpan(0, totalWorkLen)
                : stackalloc double[totalWorkLen];
            int off = 0;
            Span<double> symCov = work.Slice(off, nn); off += nn;
            Span<double> aMat = work.Slice(off, maxRows * n); off += maxRows * n;
            Span<double> bVec = work.Slice(off, maxRows); off += maxRows;
            Span<double> excess = work.Slice(off, n); off += n;
            Span<double> yLb = work.Slice(off, n); off += n;
            Span<double> yUb = work.Slice(off, n); off += n;
            Span<double> cZero = work.Slice(off, n); off += n;
            Span<double> ySol = work.Slice(off, n);

            MathErrorCode spdErr = ValidateAndSymmetrizeSpd(cov, n, symCov, ref budget);
            if (spdErr != MathErrorCode.None)
            {
                return spdErr;
            }

            Span<int> order = stackalloc int[n];
            for (int i = 0; i < n; i++)
            {
                excess[i] = mu[i] - rf;
                order[i] = i;
            }

            for (int i = 1; i < n; i++)
            {
                int key = order[i];
                double keyVal = excess[key];
                int j = i - 1;
                while (j >= 0 && excess[order[j]] < keyVal)
                {
                    order[j + 1] = order[j];
                    j--;
                }
                order[j + 1] = key;
            }

            double remaining = 1.0 - sumLb;
            double maxExcess = 0.0;
            for (int i = 0; i < n; i++)
            {
                maxExcess += lb[i] * excess[i];
            }

            for (int k = 0; k < n && remaining > 0.0; k++)
            {
                int idx = order[k];
                double add = Math.Min(remaining, ub[idx] - lb[idx]);
                maxExcess += add * excess[idx];
                remaining -= add;
            }

            if (!(maxExcess > MaxSharpeMinExcessReturn))
            {
                return MathErrorCode.DomainError;
            }

            bool allLbNonNeg = true;
            for (int i = 0; i < n; i++)
            {
                if (lb[i] < 0.0)
                {
                    allLbNonNeg = false;
                    break;
                }
            }

            cZero.Clear();
            for (int j = 0; j < n; j++)
            {
                yLb[j] = lb[j] >= 0.0 ? 0.0 : double.NegativeInfinity;
                yUb[j] = double.PositiveInfinity;
            }

            // Scale equality row by 1 / maxExcess so ||y|| stays O(1) even when maxExcess is small.
            double invMaxExcess = 1.0 / maxExcess;
            for (int j = 0; j < n; j++)
            {
                aMat[j] = excess[j] * invMaxExcess;
            }
            bVec[0] = 1.0;
            int rowCount = 1;

            for (int i = 0; i < n; i++)
            {
                if (lb[i] != 0.0)
                {
                    int rowOff = rowCount * n;
                    for (int j = 0; j < n; j++)
                    {
                        aMat[rowOff + j] = lb[i] - (j == i ? 1.0 : 0.0);
                    }
                    bVec[rowCount] = 0.0;
                    rowCount++;
                }

                if (!(ub[i] == 1.0 && allLbNonNeg))
                {
                    int rowOff = rowCount * n;
                    for (int j = 0; j < n; j++)
                    {
                        aMat[rowOff + j] = (j == i ? 1.0 : 0.0) - ub[i];
                    }
                    bVec[rowCount] = 0.0;
                    rowCount++;
                }
            }

            double qpTol = Math.Max(DslTolerance.MinTol, tol * 0.1);
            MathErrorCode qpErr = OptQpIneqCore(
                symCov,
                cZero,
                aMat.Slice(0, rowCount * n),
                bVec.Slice(0, rowCount),
                n,
                rowCount,
                1,
                yLb,
                yUb,
                qpTol,
                ySol,
                ref budget);
            if (qpErr != MathErrorCode.None)
            {
                return qpErr;
            }

            double kappa = 0.0;
            for (int i = 0; i < n; i++)
            {
                kappa += ySol[i];
            }

            if (!(kappa > 0.0) || !double.IsFinite(kappa))
            {
                return MathErrorCode.ConvergenceFailure;
            }

            for (int i = 0; i < n; i++)
            {
                double wi = ySol[i] / kappa;
                if (!double.IsFinite(wi))
                {
                    return MathErrorCode.NonFiniteResult;
                }
                weightsOut[i] = wi;
            }

            // Exact Euclidean projection onto {w : lb <= w <= ub, sum(w) = 1} via bisection on tau.
            ProjectOntoBoxSimplex(weightsOut.Slice(0, n), lb, ub);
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

    private static void ProjectOntoBoxSimplex(
        scoped Span<double> w,
        scoped ReadOnlySpan<double> lb,
        scoped ReadOnlySpan<double> ub)
    {
        int n = w.Length;
        double lo = double.PositiveInfinity;
        double hi = double.NegativeInfinity;
        for (int i = 0; i < n; i++)
        {
            double lowTau = w[i] - ub[i];
            double highTau = w[i] - lb[i];
            if (lowTau < lo) lo = lowTau;
            if (highTau > hi) hi = highTau;
        }

        for (int iter = 0; iter < 64; iter++)
        {
            double mid = 0.5 * (lo + hi);
            double sum = 0.0;
            for (int i = 0; i < n; i++)
            {
                sum += Math.Clamp(w[i] - mid, lb[i], ub[i]);
            }

            if (sum > 1.0)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        double tau = 0.5 * (lo + hi);
        for (int i = 0; i < n; i++)
        {
            w[i] = Math.Clamp(w[i] - tau, lb[i], ub[i]);
        }
    }

    private static MathErrorCode ValidateAndSymmetrizeSpd(
        scoped ReadOnlySpan<double> matrix,
        int n,
        scoped Span<double> symOut,
        ref DslExecutionBudget budget)
    {
        double infNorm = DslLinearAlgebraMath.ComputeInfinityNorm(matrix, n, n);
        if (!(infNorm > 0.0) || !double.IsFinite(infNorm))
        {
            return MathErrorCode.DomainError;
        }

        double symLimit = SymmetryRelTol * infNorm;
        for (int i = 0; i < n; i++)
        {
            symOut[(i * n) + i] = matrix[(i * n) + i];
            for (int j = i + 1; j < n; j++)
            {
                double aij = matrix[(i * n) + j];
                double aji = matrix[(j * n) + i];
                if (Math.Abs(aij - aji) > symLimit)
                {
                    return MathErrorCode.DomainError;
                }

                double avg = 0.5 * (aij + aji);
                symOut[(i * n) + j] = avg;
                symOut[(j * n) + i] = avg;
            }
        }

        // n <= 16: evals + evecs = n + n*n <= 272 doubles (well below 512).
        Span<double> evals = stackalloc double[n];
        Span<double> evecs = stackalloc double[n * n];
        MathErrorCode eigErr = DslLinearAlgebraMath.MatEigenSym(symOut, n, evals, evecs, ref budget);
        if (eigErr != MathErrorCode.None)
        {
            return eigErr;
        }

        if (evals[n - 1] <= SpdRelTol * infNorm)
        {
            return MathErrorCode.DomainError;
        }

        return MathErrorCode.None;
    }

    private static double Dot(scoped ReadOnlySpan<double> a, scoped ReadOnlySpan<double> b)
    {
        double sum = 0.0;
        for (int i = 0; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }
}
