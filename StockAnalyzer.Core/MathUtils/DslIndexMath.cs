using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Pure, zero-allocation equity index and model-free volatility mathematical kernels for DSL v13
/// (<c>idx_*</c>, indices <c>[1080..1091]</c>).
/// D1 functions use checked <see cref="decimal"/> arithmetic with <see cref="DslElementaryMath.NormalizeZero"/>;
/// D2 functions compute internally in IEEE-754 <see cref="double"/> and narrow once through
/// <see cref="DslElementaryMath.NarrowDouble"/>.
/// </summary>
public static class DslIndexMath
{
    /// <summary>
    /// [1080] Adjusts an index divisor for constituent market-capitalization changes using ratio-first
    /// checked <see cref="decimal"/> arithmetic (<c>old_divisor * (new_total_mcap / old_total_mcap)</c>).
    /// </summary>
    public static MathResult<decimal> IdxDivisorAdjust(
        decimal oldDivisor,
        decimal oldTotalMcap,
        decimal newTotalMcap,
        ref DslExecutionBudget budget)
    {
        if (oldDivisor <= 0m || oldTotalMcap <= 0m || newTotalMcap <= 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(1L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            checked
            {
                decimal ratio = newTotalMcap / oldTotalMcap;
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(oldDivisor * ratio));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1081] Redistributes non-negative raw constituent weights using iterative water-filling
    /// subject to <c>0 &lt;= w_i &lt;= max_weight</c> and <c>sum(w_i) = 1</c>.
    /// </summary>
    public static MathResult<DslArrayHandle> IdxCapWeights(
        scoped ReadOnlySpan<decimal> rawWeights,
        decimal maxWeight,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int n = rawWeights.Length;
        if (n > arena.EffectiveMaxArrayLength)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n < 1 || maxWeight <= 0m || maxWeight > 1m)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        decimal totalRaw = 0m;
        try
        {
            checked
            {
                if ((decimal)n * maxWeight < 1m)
                {
                    return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
                }

                for (int i = 0; i < n; i++)
                {
                    decimal r = rawWeights[i];
                    if (r < 0m)
                    {
                        return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
                    }

                    totalRaw += r;
                }
            }
        }
        catch (OverflowException)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (totalRaw <= 0m)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(n))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> w))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        byte[]? rented = n > MathBufferLimits.StackAllocThreshold
            ? LargeBufferPool<byte>.Rent(n)
            : null;
        Span<byte> capped = rented is not null
            ? rented.AsSpan(0, n)
            : stackalloc byte[n];

        try
        {
            capped.Clear();
            checked
            {
                for (int i = 0; i < n; i++)
                {
                    w[i] = rawWeights[i] / totalRaw;
                }

                int cappedCount = 0;
                decimal cappedSum = 0m;

                for (int pass = 0; pass < n; pass++)
                {
                    if (!budget.TryConsumeOps(n))
                    {
                        arena.RestoreCursor(savedCursor);
                        return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
                    }

                    int newlyCapped = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (capped[i] == 0 && w[i] >= maxWeight)
                        {
                            capped[i] = 1;
                            w[i] = maxWeight;
                            cappedCount++;
                            cappedSum += maxWeight;
                            newlyCapped++;
                        }
                    }

                    if (newlyCapped == 0)
                    {
                        break;
                    }

                    decimal remainingMass = 1m - cappedSum;
                    if (remainingMass < 0m)
                    {
                        remainingMass = 0m;
                    }

                    int uncappedCount = n - cappedCount;
                    if (uncappedCount == 0)
                    {
                        break;
                    }

                    decimal uncappedRawSum = 0m;
                    for (int i = 0; i < n; i++)
                    {
                        if (capped[i] == 0)
                        {
                            uncappedRawSum += rawWeights[i];
                        }
                    }

                    if (uncappedRawSum <= 0m)
                    {
                        decimal equalShare = remainingMass / uncappedCount;
                        for (int i = 0; i < n; i++)
                        {
                            if (capped[i] == 0)
                            {
                                w[i] = equalShare;
                            }
                        }

                        break;
                    }

                    for (int i = 0; i < n; i++)
                    {
                        if (capped[i] == 0)
                        {
                            w[i] = rawWeights[i] == 0m
                                ? 0m
                                : remainingMass * (rawWeights[i] / uncappedRawSum);
                        }
                    }
                }

                decimal sumW = 0m;
                for (int i = 0; i < n; i++)
                {
                    sumW += w[i];
                }

                decimal diff = 1m - sumW;
                if (diff != 0m)
                {
                    int bestIdx = -1;
                    decimal bestWeight = -1m;
                    for (int k = 0; k < n; k++)
                    {
                        if (capped[k] == 0)
                        {
                            decimal candidate = w[k] + diff;
                            if (candidate >= 0m && candidate <= maxWeight && w[k] > bestWeight)
                            {
                                bestWeight = w[k];
                                bestIdx = k;
                            }
                        }
                    }

                    if (bestIdx >= 0)
                    {
                        w[bestIdx] += diff;
                    }
                    else
                    {
                        for (int k = 0; k < n; k++)
                        {
                            decimal candidate = w[k] + diff;
                            if (candidate >= 0m && candidate <= maxWeight)
                            {
                                w[k] = candidate;
                                break;
                            }
                        }
                    }
                }

                for (int i = 0; i < n; i++)
                {
                    w[i] = DslElementaryMath.NormalizeZero(w[i]);
                }
            }

            return MathResult<DslArrayHandle>.Ok(handle);
        }
        catch (OverflowException)
        {
            arena.RestoreCursor(savedCursor);
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.ArithmeticOverflow);
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<byte>.Return(rented, clearArray: true);
            }
        }
    }

    /// <summary>
    /// [1082] Computes post-return drifted constituent weights
    /// <c>w_i * (1 + R_i) / sum_j(w_j * (1 + R_j))</c> under long-only constraints without residual dust absorption.
    /// </summary>
    public static MathResult<DslArrayHandle> IdxWeightDriftReturn(
        scoped ReadOnlySpan<decimal> weights,
        scoped ReadOnlySpan<decimal> periodReturns,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int n = weights.Length;
        if (n != periodReturns.Length)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (n > arena.EffectiveMaxArrayLength)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n < 1)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        decimal sumW = 0m;
        decimal denom = 0m;
        try
        {
            checked
            {
                for (int i = 0; i < n; i++)
                {
                    decimal w = weights[i];
                    decimal r = periodReturns[i];
                    if (w < 0m || r < -1m)
                    {
                        return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
                    }

                    sumW += w;
                    denom += w * (1m + r);
                }
            }
        }
        catch (OverflowException)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (sumW <= 0m || denom <= 0m)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(2L * n))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            checked
            {
                for (int i = 0; i < n; i++)
                {
                    dst[i] = DslElementaryMath.NormalizeZero((weights[i] * (1m + periodReturns[i])) / denom);
                }
            }

            return MathResult<DslArrayHandle>.Ok(handle);
        }
        catch (OverflowException)
        {
            arena.RestoreCursor(savedCursor);
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1083] Computes continuous-compounded equity index futures fair value with discrete dividends:
    /// <c>(spot - sum_i(D_i * exp(-r * t_i))) * exp(r * T)</c>.
    /// </summary>
    public static MathResult<decimal> IdxFuturesFvDiv(
        decimal spot,
        decimal r,
        decimal T,
        scoped ReadOnlySpan<decimal> divAmounts,
        scoped ReadOnlySpan<decimal> divTimes,
        ref DslExecutionBudget budget,
        int maxArrayLength = DslArrayArena.MaxArrayLength)
    {
        int m = divAmounts.Length;
        if (m != divTimes.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (m > maxArrayLength)
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (spot <= 0m || T < 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        for (int i = 0; i < m; i++)
        {
            if (divAmounts[i] < 0m || divTimes[i] <= 0m || divTimes[i] > T)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }
        }

        if (!budget.TryConsumeOps(Math.Max(1L, m * 4L)))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double rD = (double)r;
        double td = (double)T;
        double pvDiv = 0.0;
        for (int i = 0; i < m; i++)
        {
            double disc = Math.Exp(-rD * (double)divTimes[i]);
            if (!double.IsFinite(disc))
            {
                return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
            }

            pvDiv += (double)divAmounts[i] * disc;
            if (!double.IsFinite(pvDiv))
            {
                return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
            }
        }

        double adjSpot = (double)spot - pvDiv;
        if (double.IsNaN(adjSpot))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (!double.IsFinite(adjSpot))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (adjSpot <= 0.0)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        double expRT = Math.Exp(rD * td);
        if (!double.IsFinite(expRT))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        return DslElementaryMath.NarrowDouble(adjSpot * expRT);
    }

    /// <summary>
    /// [1084] Computes simple-interest equity index futures fair value with discrete dividends:
    /// <c>spot * (1 + r * T) - sum_i(D_i * (1 + r * (T - t_i)))</c>.
    /// </summary>
    public static MathResult<decimal> IdxFuturesFvDivSimple(
        decimal spot,
        decimal r,
        decimal T,
        scoped ReadOnlySpan<decimal> divAmounts,
        scoped ReadOnlySpan<decimal> divTimes,
        ref DslExecutionBudget budget,
        int maxArrayLength = DslArrayArena.MaxArrayLength)
    {
        int m = divAmounts.Length;
        if (m != divTimes.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (m > maxArrayLength)
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (spot <= 0m || T < 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        for (int i = 0; i < m; i++)
        {
            if (divAmounts[i] < 0m || divTimes[i] <= 0m || divTimes[i] > T)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }
        }

        decimal simpleFactor;
        try
        {
            checked
            {
                simpleFactor = 1m + r * T;
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (simpleFactor <= 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(Math.Max(1L, m)))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            checked
            {
                decimal fv = spot * simpleFactor;
                for (int i = 0; i < m; i++)
                {
                    fv -= divAmounts[i] * (1m + r * (T - divTimes[i]));
                }

                if (fv <= 0m)
                {
                    return MathResult<decimal>.Fail(MathErrorCode.DomainError);
                }

                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(fv));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1085] Computes implied discrete dividend present value <c>spot - futures * exp(-r * T)</c>;
    /// negative results (squeeze / backwardation) are permitted.
    /// </summary>
    public static MathResult<decimal> IdxImpliedDivPv(
        decimal spot,
        decimal futures,
        decimal r,
        decimal T,
        ref DslExecutionBudget budget)
    {
        if (spot <= 0m || futures <= 0m || T < 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(4L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double x = -(double)r * (double)T;
        double fD = (double)futures;
        double pv;
        if (Math.Abs(x) < 0.5)
        {
            pv = (double)(spot - futures) - (fD * DslElementaryMath.Expm1Double(x));
        }
        else
        {
            double expX = Math.Exp(x);
            if (!double.IsFinite(expX))
            {
                return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
            }

            pv = (double)spot - (fD * expX);
        }

        return DslElementaryMath.NarrowDouble(pv);
    }

    /// <summary>
    /// [1086] Computes annualized logarithmic calendar roll carry <c>ln(f2 / f1) / (T2 - T1)</c>
    /// using <see cref="DslElementaryMath.Log1pDouble"/> near unity.
    /// </summary>
    public static MathResult<decimal> IdxCalendarRollCarry(
        decimal f1,
        decimal T1,
        decimal f2,
        decimal T2,
        ref DslExecutionBudget budget)
    {
        if (f1 <= 0m || f2 <= 0m || T1 < 0m || T2 <= T1)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(4L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double dt;
        try
        {
            checked
            {
                dt = (double)(T2 - T1);
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        double rel = (double)(f2 - f1) / (double)f1;
        double logRatio = Math.Abs(rel) < 0.5
            ? DslElementaryMath.Log1pDouble(rel)
            : Math.Log((double)f2 / (double)f1);

        return DslElementaryMath.NarrowDouble(logRatio / dt);
    }

    /// <summary>
    /// [1087] Computes cumulative total-return index levels from price levels and dividend points
    /// using division-first arithmetic <c>TR_t = TR_{t-1} * ((PR_t + D_t) / PR_{t-1})</c>.
    /// </summary>
    public static MathResult<DslArrayHandle> IdxTotalReturnPoints(
        scoped ReadOnlySpan<decimal> priceLevels,
        scoped ReadOnlySpan<decimal> divPoints,
        decimal baseTr,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int n = priceLevels.Length;
        if (n != divPoints.Length)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (n > arena.EffectiveMaxArrayLength)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n < 1 || baseTr <= 0m)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        for (int i = 0; i < n; i++)
        {
            if (priceLevels[i] <= 0m || divPoints[i] < 0m)
            {
                return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
            }
        }

        if (!budget.TryConsumeOps(n))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            checked
            {
                dst[0] = DslElementaryMath.NormalizeZero(baseTr);
                for (int t = 1; t < n; t++)
                {
                    decimal ratio = (priceLevels[t] + divPoints[t]) / priceLevels[t - 1];
                    dst[t] = DslElementaryMath.NormalizeZero(dst[t - 1] * ratio);
                }
            }

            return MathResult<DslArrayHandle>.Ok(handle);
        }
        catch (OverflowException)
        {
            arena.RestoreCursor(savedCursor);
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1088] Computes cumulative total-return index levels from price levels and period dividend yields
    /// <c>TR_t = TR_{t-1} * ((PR_t / PR_{t-1}) + y_t)</c>.
    /// </summary>
    public static MathResult<DslArrayHandle> IdxTotalReturnYield(
        scoped ReadOnlySpan<decimal> priceLevels,
        scoped ReadOnlySpan<decimal> periodYields,
        decimal baseTr,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        int n = priceLevels.Length;
        if (n != periodYields.Length)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (n > arena.EffectiveMaxArrayLength)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n < 1 || baseTr <= 0m)
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        for (int i = 0; i < n; i++)
        {
            if (priceLevels[i] <= 0m || periodYields[i] < 0m)
            {
                return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
            }
        }

        if (!budget.TryConsumeOps(n))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        int savedCursor = arena.Cursor;
        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> dst))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            checked
            {
                dst[0] = DslElementaryMath.NormalizeZero(baseTr);
                for (int t = 1; t < n; t++)
                {
                    decimal factor = (priceLevels[t] / priceLevels[t - 1]) + periodYields[t];
                    dst[t] = DslElementaryMath.NormalizeZero(dst[t - 1] * factor);
                }
            }

            return MathResult<DslArrayHandle>.Ok(handle);
        }
        catch (OverflowException)
        {
            arena.RestoreCursor(savedCursor);
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1089] Computes the CBOE VIX-style implied forward index level
    /// <c>F = K* + exp(r * T) * (C* - P*)</c> at the strike minimizing <c>|C_i - P_i|</c>.
    /// </summary>
    public static MathResult<decimal> IdxVixForward(
        scoped ReadOnlySpan<decimal> strikes,
        scoped ReadOnlySpan<decimal> callMids,
        scoped ReadOnlySpan<decimal> putMids,
        decimal r,
        decimal T,
        ref DslExecutionBudget budget,
        int maxArrayLength = DslArrayArena.MaxArrayLength)
    {
        int n = strikes.Length;
        if (n != callMids.Length || n != putMids.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (n > maxArrayLength)
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n < 1 || T <= 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        int bestIdx = 0;
        decimal bestDiff = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal k = strikes[i];
            decimal c = callMids[i];
            decimal p = putMids[i];
            if (k <= 0m || (i > 0 && k <= strikes[i - 1]) || c < 0m || p < 0m)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            decimal diff = Math.Abs(c - p);
            if (i == 0 || diff < bestDiff)
            {
                bestDiff = diff;
                bestIdx = i;
            }
        }

        if (!budget.TryConsumeOps(n))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double expRT = Math.Exp((double)r * (double)T);
        if (!double.IsFinite(expRT))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        double raw = (double)strikes[bestIdx] + expRT * (double)(callMids[bestIdx] - putMids[bestIdx]);
        if (double.IsNaN(raw))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (!double.IsFinite(raw))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (raw <= 0.0)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        return DslElementaryMath.NarrowDouble(raw);
    }

    /// <summary>
    /// [1090] Computes CBOE VIX-style model-free annualized variance <c>sigma^2</c> (decimal fraction).
    /// </summary>
    public static MathResult<decimal> IdxMfVariance(
        scoped ReadOnlySpan<decimal> strikes,
        scoped ReadOnlySpan<decimal> otmMids,
        decimal forward,
        decimal r,
        decimal T,
        ref DslExecutionBudget budget,
        int maxArrayLength = DslArrayArena.MaxArrayLength)
    {
        int n = strikes.Length;
        if (n != otmMids.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (n > maxArrayLength)
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n < 2 || T <= 0m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        int k0Idx = -1;
        for (int i = 0; i < n; i++)
        {
            decimal k = strikes[i];
            decimal q = otmMids[i];
            if (k <= 0m || (i > 0 && k <= strikes[i - 1]) || q < 0m)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            if (k <= forward)
            {
                k0Idx = i;
            }
        }

        if (k0Idx < 0 || forward > strikes[n - 1])
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(n * 4L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double expRT = Math.Exp((double)r * (double)T);
        if (!double.IsFinite(expRT))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            decimal dkDec = i == 0
                ? strikes[1] - strikes[0]
                : (i == n - 1 ? strikes[n - 1] - strikes[n - 2] : strikes[i + 1] - strikes[i - 1]);
            double dk = i > 0 && i < n - 1 ? (double)dkDec * 0.5 : (double)dkDec;
            double ki = (double)strikes[i];
            sum += (dk / ki) * ((double)otmMids[i] / ki);
            if (!double.IsFinite(sum))
            {
                return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
            }
        }

        double scaledSum = 2.0 * expRT * sum;
        if (!double.IsFinite(scaledSum))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        decimal k0Dec = strikes[k0Idx];
        double adj = (double)(forward - k0Dec) / (double)k0Dec;
        double raw = (scaledSum - adj * adj) / (double)T;
        if (double.IsNaN(raw))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (!double.IsFinite(raw))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (raw <= 0.0)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        return DslElementaryMath.NarrowDouble(raw);
    }

    /// <summary>
    /// [1091] Interpolates constant-maturity annualized variance <c>sigma^2</c> (decimal fraction)
    /// linearly in total variance <c>sigma^2 * T</c> across <c>T1 &lt;= target_T &lt;= T2</c>.
    /// </summary>
    public static MathResult<decimal> IdxVixInterp(
        decimal var1,
        decimal T1,
        decimal var2,
        decimal T2,
        decimal targetT,
        ref DslExecutionBudget budget)
    {
        if (var1 < 0m || var2 < 0m || T1 <= 0m || T1 >= T2 || targetT < T1 || targetT > T2)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(1L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (targetT == T1)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(var1));
        }

        if (targetT == T2)
        {
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(var2));
        }

        try
        {
            checked
            {
                decimal w1 = var1 * T1;
                decimal w2 = var2 * T2;
                decimal dt = T2 - T1;
                decimal wTarget = (w1 * (T2 - targetT) + w2 * (targetT - T1)) / dt;
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(wTarget / targetT));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }
}
