using System;
using System.Numerics;
using StockAnalyzer.Core.Calculator;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Pure, zero-allocation Excel-compatible statistical, financial, rounding, conditional-aggregation,
/// and calendar-date mathematical kernels for DSL v14 (<c>[1092..1119]</c>).
/// D1 kernels operate in checked <see cref="decimal"/> arithmetic; D2 kernels compute internally
/// in IEEE-754 <see cref="double"/> and narrow once through <see cref="DslElementaryMath.NarrowDouble"/>.
/// </summary>
public static class DslExcelCompatMath
{
    internal const int DefaultWeekdayReturnType = 1;
    internal const int DefaultRankOrder = 0;

    private const int MinRoundDigits = -28;
    private const int MinPercentRankSignificance = 1;
    private const int MaxPercentRankSignificance = 10;
    private const int ExcelUnixDayOffset = 25_569;
    private const int MinExcelSerial = 61; // 1900-03-01 (rejects 1900-01-01..1900-02-28 and Lotus fake leap day 60)
    private const int MinUnixExcelSerial = MinExcelSerial - ExcelUnixDayOffset; // -25508
    private const decimal MaxExcelTrimPercent = DecimalRobustLocationMath.MaxAlpha * 2m; // 0.98m

    private enum OlsMetricKind : byte
    {
        Slope = 0,
        Intercept = 1,
        Rsq = 2,
        Forecast = 3,
    }

    // ---- Simple Linear Regression (OLS, [1092..1095], D2) ----

    /// <summary>[1092] Ordinary least squares slope <c>Sxy / Sxx</c> for <c>y</c> on <c>x</c>.</summary>
    public static MathResult<decimal> OlsSlope(
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget)
        => ComputeOls(OlsMetricKind.Slope, 0m, y, x, ref budget);

    /// <summary>[1093] Ordinary least squares intercept <c>mean(y) - slope * mean(x)</c>.</summary>
    public static MathResult<decimal> OlsIntercept(
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget)
        => ComputeOls(OlsMetricKind.Intercept, 0m, y, x, ref budget);

    /// <summary>[1094] Coefficient of determination <c>R^2 = clamp(Sxy^2 / (Sxx * Syy), 0, 1)</c>.</summary>
    public static MathResult<decimal> OlsRsq(
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget)
        => ComputeOls(OlsMetricKind.Rsq, 0m, y, x, ref budget);

    /// <summary>[1095] Ordinary least squares point forecast <c>mean(y) + slope * (xNew - mean(x))</c>.</summary>
    public static MathResult<decimal> OlsForecast(
        decimal xNew,
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget)
        => ComputeOls(OlsMetricKind.Forecast, xNew, y, x, ref budget);

    private static MathResult<decimal> ComputeOls(
        OlsMetricKind kind,
        decimal xNew,
        scoped ReadOnlySpan<decimal> y,
        scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget)
    {
        if (y.Length != x.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        int n = x.Length;
        if (n < 2)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps((long)n * 4L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double sumX = 0.0;
        double sumY = 0.0;
        for (int i = 0; i < n; i++)
        {
            sumX += (double)x[i];
            sumY += (double)y[i];
        }

        double meanX = sumX / n;
        double meanY = sumY / n;

        double sxx = 0.0;
        double syy = 0.0;
        double sxy = 0.0;
        for (int i = 0; i < n; i++)
        {
            double dx = (double)x[i] - meanX;
            double dy = (double)y[i] - meanY;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        if (IsSeriesFlat(sxx, n, meanX))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (kind == OlsMetricKind.Rsq)
        {
            if (IsSeriesFlat(syy, n, meanY))
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            double denom = sxx * syy;
            if (!double.IsFinite(denom) || denom <= 0.0)
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            double rsq = Math.Clamp((sxy * sxy) / denom, 0.0, 1.0);
            return DslElementaryMath.NarrowDouble(rsq);
        }

        double beta1 = sxy / sxx;
        double result = kind switch
        {
            OlsMetricKind.Slope => beta1,
            OlsMetricKind.Intercept => meanY - (beta1 * meanX),
            _ => meanY + (beta1 * ((double)xNew - meanX)),
        };

        return DslElementaryMath.NarrowDouble(result);
    }

    private static bool IsSeriesFlat(double sumSqDev, int n, double mean)
    {
        double popDev = Math.Sqrt(sumSqDev / n);
        double threshold = Math.Max(
            ComparisonSeriesDefaults.FlatWindowDeviationEpsilon,
            WindowMoments.SeriesRelativeFlatEpsilon * Math.Abs(mean));
        return !(popDev >= threshold);
    }

    // ---- Finance & Day-Count ([1096..1098]) ----

    /// <summary>
    /// [1096] Modified internal rate of return using double log-sum-exp aggregation to prevent
    /// intermediate exponential overflow for long cash-flow series.
    /// </summary>
    public static MathResult<decimal> Mirr(
        scoped ReadOnlySpan<decimal> cashFlows,
        decimal financeRate,
        decimal reinvestRate,
        ref DslExecutionBudget budget)
    {
        int n = cashFlows.Length;
        if (n < 2 || financeRate <= -1m || reinvestRate <= -1m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        bool hasPositive = false;
        bool hasNegative = false;
        for (int t = 0; t < n; t++)
        {
            decimal cf = cashFlows[t];
            if (cf > 0m)
            {
                hasPositive = true;
            }
            else if (cf < 0m)
            {
                hasNegative = true;
            }
        }

        if (!hasPositive || !hasNegative)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps((long)n * 2L))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        double log1pFin = DslElementaryMath.Log1pDouble((double)financeRate);
        double log1pReinv = DslElementaryMath.Log1pDouble((double)reinvestRate);
        if (!double.IsFinite(log1pFin) || !double.IsFinite(log1pReinv))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        double maxLogPos = double.NegativeInfinity;
        double maxLogNeg = double.NegativeInfinity;
        for (int t = 0; t < n; t++)
        {
            decimal cf = cashFlows[t];
            if (cf > 0m)
            {
                double lp = Math.Log((double)cf) + ((n - 1 - t) * log1pReinv);
                if (lp > maxLogPos)
                {
                    maxLogPos = lp;
                }
            }
            else if (cf < 0m)
            {
                double ln = Math.Log((double)(-cf)) - (t * log1pFin);
                if (ln > maxLogNeg)
                {
                    maxLogNeg = ln;
                }
            }
        }

        double sumExpPos = 0.0;
        double sumExpNeg = 0.0;
        for (int t = 0; t < n; t++)
        {
            decimal cf = cashFlows[t];
            if (cf > 0m)
            {
                double lp = Math.Log((double)cf) + ((n - 1 - t) * log1pReinv);
                sumExpPos += Math.Exp(lp - maxLogPos);
            }
            else if (cf < 0m)
            {
                double ln = Math.Log((double)(-cf)) - (t * log1pFin);
                sumExpNeg += Math.Exp(ln - maxLogNeg);
            }
        }

        double lnFv = maxLogPos + Math.Log(sumExpPos);
        double lnNegPv = maxLogNeg + Math.Log(sumExpNeg);
        double logMirr = (lnFv - lnNegPv) / (n - 1);
        double raw = DslElementaryMath.Expm1Double(logMirr);
        if (double.IsNaN(raw))
        {
            return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }

        if (double.IsInfinity(raw))
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        return DslElementaryMath.NarrowDouble(raw);
    }

    /// <summary>
    /// [1097] Excel-compatible NPV in checked <see cref="decimal"/> arithmetic (D1),
    /// discounting cash flows starting at <c>t = 1</c>:
    /// <c>sum_(t=1..n) CF_t / (1 + r)^t</c>.
    /// </summary>
    public static MathResult<decimal> XlNpv(
        decimal rate,
        scoped ReadOnlySpan<decimal> cashFlows,
        ref DslExecutionBudget budget)
    {
        int n = cashFlows.Length;
        if (n == 0 || rate <= -1m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(n))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            checked
            {
                decimal u = 1m / (1m + rate);
                decimal acc = 0m;
                for (int t = n - 1; t >= 0; t--)
                {
                    acc = (acc * u) + cashFlows[t];
                }

                decimal pv = acc * u;
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(pv));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1098] Excel-compatible year fraction between two DSL serial dates (<c>1970-01-01 = 0</c>),
    /// swapping arguments if <c>d2 &lt; d1</c> and applying Excel's average-year rule for <c>basis = 1</c>.
    /// </summary>
    public static MathResult<decimal> XlYearFrac(
        decimal d1Raw,
        decimal d2Raw,
        decimal basisRaw,
        ref DslExecutionBudget budget)
    {
        if (!DslQuantAndInfoMath.TryReadSerialDate(d1Raw, out int s1) ||
            !DslQuantAndInfoMath.TryReadSerialDate(d2Raw, out int s2) ||
            !DslMathValidation.TryReadInt32InRange(basisRaw, 0, 4, out int basis))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (s2 < s1)
        {
            (s1, s2) = (s2, s1);
        }

        if (s1 == s2)
        {
            return MathResult<decimal>.Ok(0m);
        }

        if (basis != 1)
        {
            return DslQuantAndInfoMath.YearFrac(s1, s2, basis);
        }

        DslQuantAndInfoMath.CivilFromDays(s1, out int y1, out int m1, out int d1);
        DslQuantAndInfoMath.CivilFromDays(s2, out int y2, out int m2, out int d2);
        long actualDays = (long)s2 - s1;

        try
        {
            checked
            {
                if (y1 == y2)
                {
                    return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero((decimal)actualDays / DslQuantAndInfoMath.DaysInYear(y1)));
                }

                if (y2 == y1 + 1 && (m2 < m1 || (m2 == m1 && d2 <= d1)))
                {
                    bool hasFeb29 = ContainsFeb29Inclusive(s1, s2, y1) || ContainsFeb29Inclusive(s1, s2, y2);
                    decimal denom = hasFeb29 ? 366m : 365m;
                    return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero((decimal)actualDays / denom));
                }

                int yearSpan = y2 - y1 + 1;
                int leapCount = CountLeapYearsInclusive(y1, y2);
                decimal totalYearDays = (365m * yearSpan) + leapCount;
                decimal avgYearDays = totalYearDays / yearSpan;
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero((decimal)actualDays / avgYearDays));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    private static bool ContainsFeb29Inclusive(int s1, int s2, int year)
    {
        if (!DslQuantAndInfoMath.IsLeapYear(year))
        {
            return false;
        }

        int feb29 = DslQuantAndInfoMath.DaysFromCivil(year, 2, 29);
        return feb29 >= s1 && feb29 <= s2;
    }

    private static int CountLeapYearsInclusive(int y1, int y2)
        => LeapYearPrefix(y2) - LeapYearPrefix(y1 - 1);

    private static int LeapYearPrefix(int year)
        => year <= 0 ? 0 : (year / 4) - (year / 100) + (year / 400);

    // ---- Ranking, Percentiles & Robust Trimmed Mean ([1099..1104], D1) ----

    /// <summary>
    /// [1099] Standard 1-based competition ranking (ties receive minimum rank).
    /// Order: <c>0</c> = ascending (default, matching <c>arr_rank</c>), <c>1</c> = descending.
    /// </summary>
    public static MathResult<DslArrayHandle> ArrRankEq(
        scoped ReadOnlySpan<decimal> values,
        decimal orderRaw,
        ref DslExecutionBudget budget,
        ref DslArrayArena arena)
    {
        if (!DslMathValidation.TryReadInt32InRange(orderRaw, 0, 1, out int order))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        }

        int n = values.Length;
        if (!budget.TryConsumeOps(ComputeSortOpsCost(n)))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (!arena.TryAllocate(n, out DslArrayHandle handle, out Span<decimal> result))
        {
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (n == 0)
        {
            return MathResult<DslArrayHandle>.Ok(handle);
        }

        int[]? rentedIndices = n > MathBufferLimits.DecimalStackAllocThreshold
            ? LargeBufferPool<int>.Rent(n)
            : null;
        try
        {
            Span<int> indices = rentedIndices is null
                ? stackalloc int[n]
                : rentedIndices.AsSpan(0, n);
            for (int i = 0; i < n; i++)
            {
                indices[i] = i;
            }

            values.CopyTo(result);
            result.Sort(indices);
            if (order == 1)
            {
                indices.Reverse();
            }

            int start = 0;
            while (start < n)
            {
                int end = start;
                decimal anchor = values[indices[start]];
                while (end + 1 < n && values[indices[end + 1]] == anchor)
                {
                    end++;
                }

                decimal rank = start + 1;
                for (int k = start; k <= end; k++)
                {
                    result[indices[k]] = rank;
                }

                start = end + 1;
            }

            return MathResult<DslArrayHandle>.Ok(handle);
        }
        finally
        {
            if (rentedIndices is not null)
            {
                LargeBufferPool<int>.Return(rentedIndices, clearArray: false);
            }
        }
    }

    /// <summary>
    /// [1100] Inclusive percentage rank (<c>PERCENTRANK.INC</c>) truncated to <paramref name="significanceRaw"/>
    /// fractional digits (<c>MidpointRounding.ToZero</c>).
    /// </summary>
    public static MathResult<decimal> ArrPercentRank(
        scoped ReadOnlySpan<decimal> values,
        decimal x,
        decimal significanceRaw,
        ref DslExecutionBudget budget)
    {
        int n = values.Length;
        if (n < 2 || !DslMathValidation.TryReadInt32InRange(
            significanceRaw,
            MinPercentRankSignificance,
            MaxPercentRankSignificance,
            out int significance))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(ComputeSortOpsCost(n)))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        decimal[]? rented = n > MathBufferLimits.DecimalStackAllocThreshold
            ? LargeBufferPool<decimal>.Rent(n)
            : null;
        try
        {
            Span<decimal> sorted = rented is null
                ? stackalloc decimal[n]
                : rented.AsSpan(0, n);
            values.CopyTo(sorted);
            sorted.Sort();

            if (x < sorted[0] || x > sorted[n - 1])
            {
                return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            }

            decimal rank = 0m;
            bool exactFound = false;
            for (int i = 0; i < n; i++)
            {
                if (sorted[i] == x)
                {
                    rank = (decimal)i / (n - 1);
                    exactFound = true;
                    break;
                }
            }

            if (!exactFound)
            {
                try
                {
                    checked
                    {
                        for (int i = 0; i < n - 1; i++)
                        {
                            if (sorted[i] < x && x < sorted[i + 1])
                            {
                                decimal frac = (x - sorted[i]) / (sorted[i + 1] - sorted[i]);
                                rank = (i + frac) / (n - 1);
                                break;
                            }
                        }
                    }
                }
                catch (OverflowException)
                {
                    return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
                }
            }

            decimal truncated = Math.Round(rank, significance, MidpointRounding.ToZero);
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(truncated));
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<decimal>.Return(rented, clearArray: false);
            }
        }
    }

    /// <summary>[1101] k-th largest value (1-based: <c>k = 1</c> is maximum).</summary>
    public static MathResult<decimal> ArrLarge(
        scoped ReadOnlySpan<decimal> values,
        decimal kRaw,
        ref DslExecutionBudget budget)
        => SelectKthOrderStatistic(values, kRaw, largest: true, ref budget);

    /// <summary>[1102] k-th smallest value (1-based: <c>k = 1</c> is minimum).</summary>
    public static MathResult<decimal> ArrSmall(
        scoped ReadOnlySpan<decimal> values,
        decimal kRaw,
        ref DslExecutionBudget budget)
        => SelectKthOrderStatistic(values, kRaw, largest: false, ref budget);

    private static MathResult<decimal> SelectKthOrderStatistic(
        scoped ReadOnlySpan<decimal> values,
        decimal kRaw,
        bool largest,
        ref DslExecutionBudget budget)
    {
        int n = values.Length;
        if (n < 1 || !DslMathValidation.TryReadInt32InRange(kRaw, 1, n, out int k))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(ComputeSortOpsCost(n)))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        int targetIndex = largest ? n - k : k - 1;
        decimal[]? rented = n > MathBufferLimits.DecimalStackAllocThreshold
            ? LargeBufferPool<decimal>.Rent(n)
            : null;
        try
        {
            Span<decimal> scratch = rented is null
                ? stackalloc decimal[n]
                : rented.AsSpan(0, n);
            values.CopyTo(scratch);

            decimal selected;
            if (n <= MathBufferLimits.StackAllocThreshold)
            {
                selected = OrderStatisticsMath.Select(scratch, targetIndex);
            }
            else
            {
                Array.Sort(rented!, 0, n);
                selected = rented![targetIndex];
            }

            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(selected));
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<decimal>.Return(rented, clearArray: false);
            }
        }
    }

    /// <summary>
    /// [1103] Exclusive percentile (Hyndman-Fan Type-6 / Excel <c>PERCENTILE.EXC</c>), with probability
    /// <paramref name="p"/> first and valid domain <c>1/(n+1) &lt;= p &lt;= n/(n+1)</c>.
    /// </summary>
    public static MathResult<decimal> StatPercentileExc(
        decimal p,
        scoped ReadOnlySpan<decimal> values,
        ref DslExecutionBudget budget)
    {
        int n = values.Length;
        if (n < 1 || p <= 0m || p >= 1m)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        decimal h;
        try
        {
            checked
            {
                h = p * (n + 1);
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }

        if (h < 1m || h > n)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(ComputeSortOpsCost(n)))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        decimal[]? rented = n > MathBufferLimits.DecimalStackAllocThreshold
            ? LargeBufferPool<decimal>.Rent(n)
            : null;
        try
        {
            Span<decimal> sorted = rented is null
                ? stackalloc decimal[n]
                : rented.AsSpan(0, n);
            values.CopyTo(sorted);
            sorted.Sort();

            int k = (int)decimal.Truncate(h);
            decimal frac = h - k;
            if (k >= n)
            {
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(sorted[n - 1]));
            }

            try
            {
                checked
                {
                    decimal lo = sorted[k - 1];
                    decimal hi = sorted[k];
                    decimal result = lo + (frac * (hi - lo));
                    return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(result));
                }
            }
            catch (OverflowException)
            {
                return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
            }
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<decimal>.Return(rented, clearArray: false);
            }
        }
    }

    /// <summary>
    /// [1104] Excel-style two-sided trimmed mean delegating directly to
    /// <see cref="DecimalRobustLocationMath.TrimmedMean"/> with <c>alpha = percent / 2</c>
    /// (<c>0 &lt;= percent &lt;= 0.98</c>).
    /// </summary>
    public static MathResult<decimal> XlTrimMean(
        scoped ReadOnlySpan<decimal> values,
        decimal percent,
        ref DslExecutionBudget budget)
    {
        int n = values.Length;
        if (n < 1 || percent < 0m || percent > MaxExcelTrimPercent)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsumeOps(ComputeSortOpsCost(n)))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        decimal[]? rented = n > MathBufferLimits.DecimalStackAllocThreshold
            ? LargeBufferPool<decimal>.Rent(n)
            : null;
        try
        {
            Span<decimal> scratch = rented is null
                ? stackalloc decimal[n]
                : rented.AsSpan(0, n);
            MathResult<decimal> res = DecimalRobustLocationMath.TrimmedMean(values, percent / 2m, scratch);
            return res.IsOk
                ? MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(res.Value))
                : res;
        }
        finally
        {
            if (rented is not null)
            {
                LargeBufferPool<decimal>.Return(rented, clearArray: false);
            }
        }
    }

    private static long ComputeSortOpsCost(int n)
    {
        if (n <= 1)
        {
            return 1L;
        }

        int log2N = Math.Max(1, BitOperations.Log2((uint)n));
        return (long)n * log2N;
    }

    // ---- Conditional Mask Aggregation & 1D Exact Lookup ([1105..1108], D1) ----

    /// <summary>[1105] Sum of <paramref name="values"/> where <c>mask[i] != 0</c>.</summary>
    public static MathResult<decimal> ArrSumWhere(
        scoped ReadOnlySpan<decimal> values,
        scoped ReadOnlySpan<decimal> mask,
        ref DslExecutionBudget budget)
    {
        if (values.Length != mask.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        int n = values.Length;
        if (!budget.TryConsumeOps(n))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            decimal sum = 0m;
            checked
            {
                for (int i = 0; i < n; i++)
                {
                    if (mask[i] != 0m)
                    {
                        sum += values[i];
                    }
                }
            }

            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(sum));
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>[1106] Count of elements in <paramref name="mask"/> where <c>mask[i] != 0</c>.</summary>
    public static MathResult<decimal> ArrCountWhere(
        scoped ReadOnlySpan<decimal> mask,
        ref DslExecutionBudget budget)
    {
        int n = mask.Length;
        if (!budget.TryConsumeOps(n))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        int count = 0;
        for (int i = 0; i < n; i++)
        {
            if (mask[i] != 0m)
            {
                count++;
            }
        }

        return MathResult<decimal>.Ok(count);
    }

    /// <summary>[1107] Arithmetic mean of <paramref name="values"/> where <c>mask[i] != 0</c> (<c>DomainError</c> when 0 matches).</summary>
    public static MathResult<decimal> ArrAvgWhere(
        scoped ReadOnlySpan<decimal> values,
        scoped ReadOnlySpan<decimal> mask,
        ref DslExecutionBudget budget)
    {
        if (values.Length != mask.Length)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        }

        int n = values.Length;
        if (!budget.TryConsumeOps(n))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        try
        {
            decimal sum = 0m;
            int count = 0;
            checked
            {
                for (int i = 0; i < n; i++)
                {
                    if (mask[i] != 0m)
                    {
                        sum += values[i];
                        count++;
                    }
                }

                if (count == 0)
                {
                    return MathResult<decimal>.Fail(MathErrorCode.DomainError);
                }

                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(sum / count));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    /// <summary>
    /// [1108] Zero-based index of the first element in <paramref name="values"/> equal to <paramref name="target"/>,
    /// or <paramref name="notFoundValue"/> (default <c>-1</c>) if not found.
    /// </summary>
    public static MathResult<decimal> ArrMatchExact(
        decimal target,
        scoped ReadOnlySpan<decimal> values,
        decimal notFoundValue,
        ref DslExecutionBudget budget)
    {
        int n = values.Length;
        if (!budget.TryConsumeOps(n))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        for (int i = 0; i < n; i++)
        {
            if (values[i] == target)
            {
                return MathResult<decimal>.Ok(i);
            }
        }

        return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(notFoundValue));
    }

    // ---- Practical Financial Rounding ([1109..1111], D1) ----

    /// <summary>[1109] Rounds <paramref name="x"/> away from zero to <paramref name="digitsRaw"/> decimal digits (<c>-28..10</c>).</summary>
    public static MathResult<decimal> RoundUp(decimal x, decimal digitsRaw, ref DslExecutionBudget budget)
        => RoundDirectional(x, digitsRaw, awayFromZero: true, ref budget);

    /// <summary>[1110] Rounds <paramref name="x"/> toward zero to <paramref name="digitsRaw"/> decimal digits (<c>-28..10</c>).</summary>
    public static MathResult<decimal> RoundDown(decimal x, decimal digitsRaw, ref DslExecutionBudget budget)
        => RoundDirectional(x, digitsRaw, awayFromZero: false, ref budget);

    private static MathResult<decimal> RoundDirectional(
        decimal x,
        decimal digitsRaw,
        bool awayFromZero,
        ref DslExecutionBudget budget)
    {
        if (!DslMathValidation.TryReadInt32InRange(digitsRaw, MinRoundDigits, ExpressionCalculator.MaxRoundDigits, out int digits))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (x == 0m)
        {
            return MathResult<decimal>.Ok(0m);
        }

        try
        {
            checked
            {
                if (digits >= 0)
                {
                    decimal scale = Pow10(digits);
                    decimal integerPart = decimal.Truncate(x);
                    decimal fracPart = x - integerPart;
                    decimal scaled = fracPart * scale;
                    decimal truncatedScaled = decimal.Truncate(scaled);
                    if (awayFromZero && scaled != truncatedScaled)
                    {
                        truncatedScaled += fracPart > 0m ? 1m : -1m;
                    }

                    decimal rounded = integerPart + (truncatedScaled / scale);
                    return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(rounded));
                }

                decimal factor = Pow10(-digits);
                decimal rem = x % factor;
                decimal q = (x - rem) / factor;
                if (awayFromZero && rem != 0m)
                {
                    q += x > 0m ? 1m : -1m;
                }

                decimal scaledResult = q * factor;
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(scaledResult));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    private static decimal Pow10(int exponent)
    {
        decimal result = 1m;
        for (int i = 0; i < exponent; i++)
        {
            result *= 10m;
        }

        return result;
    }

    /// <summary>[1111] Rounds <paramref name="x"/> to the nearest multiple of <paramref name="multiple"/> (midpoint away from zero).</summary>
    public static MathResult<decimal> Mround(decimal x, decimal multiple, ref DslExecutionBudget budget)
    {
        if (x != 0m && multiple != 0m && Math.Sign(x) != Math.Sign(multiple))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        if (x == 0m || multiple == 0m)
        {
            return MathResult<decimal>.Ok(0m);
        }

        try
        {
            checked
            {
                decimal ratio = x / multiple;
                decimal rounded = decimal.Round(ratio, 0, MidpointRounding.AwayFromZero) * multiple;
                return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(rounded));
            }
        }
        catch (OverflowException)
        {
            return MathResult<decimal>.Fail(MathErrorCode.ArithmeticOverflow);
        }
    }

    // ---- Excel Serial Conversion & Calendar Helpers ([1112..1119], D1) ----

    /// <summary>[1112] Converts an Excel 1900-system serial (<c>&gt;= 61</c>) to DSL Unix serial days (<c>1970-01-01 = 0</c>).</summary>
    public static MathResult<decimal> DateFromExcel(decimal excelSerialRaw, ref DslExecutionBudget budget)
    {
        if (!DslMathValidation.TryReadInt32InRange(
            excelSerialRaw,
            MinExcelSerial,
            DslQuantAndInfoMath.MaxSerialDate + ExcelUnixDayOffset,
            out int excelSerial))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        return MathResult<decimal>.Ok(excelSerial - ExcelUnixDayOffset);
    }

    /// <summary>[1113] Converts a DSL Unix serial day (<c>&gt;= -25508</c>, i.e. <c>1900-03-01</c>) to an Excel 1900-system serial.</summary>
    public static MathResult<decimal> DateToExcel(decimal serialRaw, ref DslExecutionBudget budget)
    {
        if (!DslMathValidation.TryReadInt32InRange(
            serialRaw,
            MinUnixExcelSerial,
            DslQuantAndInfoMath.MaxSerialDate,
            out int serial))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        return MathResult<decimal>.Ok(serial + ExcelUnixDayOffset);
    }

    /// <summary>[1114] Extracts the proleptic Gregorian year (<c>1..9999</c>) from a DSL serial day.</summary>
    public static MathResult<decimal> DateYear(decimal serialRaw, ref DslExecutionBudget budget)
    {
        if (!DslQuantAndInfoMath.TryReadSerialDate(serialRaw, out int serial))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        DslQuantAndInfoMath.CivilFromDays(serial, out int y, out _, out _);
        return MathResult<decimal>.Ok(y);
    }

    /// <summary>[1115] Extracts the month (<c>1..12</c>) from a DSL serial day.</summary>
    public static MathResult<decimal> DateMonth(decimal serialRaw, ref DslExecutionBudget budget)
    {
        if (!DslQuantAndInfoMath.TryReadSerialDate(serialRaw, out int serial))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        DslQuantAndInfoMath.CivilFromDays(serial, out _, out int m, out _);
        return MathResult<decimal>.Ok(m);
    }

    /// <summary>[1116] Extracts the day of month (<c>1..31</c>) from a DSL serial day.</summary>
    public static MathResult<decimal> DateDay(decimal serialRaw, ref DslExecutionBudget budget)
    {
        if (!DslQuantAndInfoMath.TryReadSerialDate(serialRaw, out int serial))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        DslQuantAndInfoMath.CivilFromDays(serial, out _, out _, out int d);
        return MathResult<decimal>.Ok(d);
    }

    /// <summary>
    /// [1117] Day of week for a DSL serial day: <c>1</c> = Sun 1..Sat 7 (default),
    /// <c>2</c> = Mon 1..Sun 7, <c>3</c> = Mon 0..Sun 6.
    /// </summary>
    public static MathResult<decimal> DateWeekday(decimal serialRaw, decimal returnTypeRaw, ref DslExecutionBudget budget)
    {
        if (!DslQuantAndInfoMath.TryReadSerialDate(serialRaw, out int serial) ||
            !DslMathValidation.TryReadInt32InRange(returnTypeRaw, 1, 3, out int returnType))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        int dowSun0 = ((serial % 7) + 11) % 7;
        int result = returnType switch
        {
            1 => dowSun0 + 1,
            2 => ((dowSun0 + 6) % 7) + 1,
            _ => (dowSun0 + 6) % 7,
        };

        return MathResult<decimal>.Ok(result);
    }

    /// <summary>[1118] Adds <paramref name="monthsRaw"/> months to <paramref name="serialRaw"/>, clamping the day to month end.</summary>
    public static MathResult<decimal> DateEdate(decimal serialRaw, decimal monthsRaw, ref DslExecutionBudget budget)
        => ShiftCalendarMonths(serialRaw, monthsRaw, endOfMonth: false, ref budget);

    /// <summary>[1119] Adds <paramref name="monthsRaw"/> months to <paramref name="serialRaw"/> and returns the last day of that month.</summary>
    public static MathResult<decimal> DateEomonth(decimal serialRaw, decimal monthsRaw, ref DslExecutionBudget budget)
        => ShiftCalendarMonths(serialRaw, monthsRaw, endOfMonth: true, ref budget);

    private static MathResult<decimal> ShiftCalendarMonths(
        decimal serialRaw,
        decimal monthsRaw,
        bool endOfMonth,
        ref DslExecutionBudget budget)
    {
        if (!DslQuantAndInfoMath.TryReadSerialDate(serialRaw, out int serial) ||
            !DslMathValidation.TryReadInt32InRange(monthsRaw, int.MinValue, int.MaxValue, out int months))
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        DslQuantAndInfoMath.CivilFromDays(serial, out int y, out int m, out int d);
        long totalMonths = ((long)y * 12L) + (m - 1) + months;
        long targetYearLong = Math.DivRem(totalMonths, 12L, out long targetMonthZeroBased);
        if (targetMonthZeroBased < 0L)
        {
            targetYearLong--;
            targetMonthZeroBased += 12L;
        }

        if (targetYearLong < 1L || targetYearLong > 9999L)
        {
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        }

        if (!budget.TryConsume(1))
        {
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        }

        int targetYear = (int)targetYearLong;
        int targetMonth = (int)targetMonthZeroBased + 1;
        int maxDay = DslQuantAndInfoMath.DaysInMonth(targetYear, targetMonth);
        int targetDay = endOfMonth ? maxDay : Math.Min(d, maxDay);
        return MathResult<decimal>.Ok(DslQuantAndInfoMath.DaysFromCivil(targetYear, targetMonth, targetDay));
    }
}
