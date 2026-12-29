using System;
using System.Numerics;

namespace StockAnalyzer.Core.MathUtils;

internal static partial class DslV15AdvancedStatsMath
{
    private const int InferenceMax = DslArrayArena.MaxArrayLength;
    private const int InferencePollMask = 31;
    private const int QuantileRaw = 512; // bounded Acklam + Cody + Halley helper
    private const double SstFloor = 1e-30;
    private const int TailIterations = 256;
    private const double TailTolerance = 1e-15, TailTiny = 1e-300;
    private const int SignedExactMax = 20;
    private const int SignedDpLength = SignedExactMax * (SignedExactMax + 1) / 2 + 1;
    private const int ArchMaxLag = 16;

    private static MathResult<DslArrayHandle> InferenceFail(MathErrorCode e) => MathResult<DslArrayHandle>.Fail(e);

    // Narrow all four values before allocating. Scalar locals, no staging array.
    private static MathResult<DslArrayHandle> EmitInference(double a, double b, double c, double d,
        ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        if (!budget.TryConsumeOps(40))
            return InferenceFail(MathErrorCode.BudgetExceeded);
        if (!double.IsFinite(a) || !double.IsFinite(b) || !double.IsFinite(c) || !double.IsFinite(d))
            return InferenceFail(MathErrorCode.NonFiniteResult);
        var aa = DslElementaryMath.NarrowDouble(a);
        var bb = DslElementaryMath.NarrowDouble(b);
        var cc = DslElementaryMath.NarrowDouble(c);
        var dd = DslElementaryMath.NarrowDouble(d);
        if (!aa.IsOk) return InferenceFail(aa.Error);
        if (!bb.IsOk) return InferenceFail(bb.Error);
        if (!cc.IsOk) return InferenceFail(cc.Error);
        if (!dd.IsOk) return InferenceFail(dd.Error);
        budget.ThrowIfCancellationRequested();
        if (!arena.TryAllocate(4, out var h, out var output))
            return InferenceFail(MathErrorCode.BudgetExceeded);
        output[0] = aa.Value; output[1] = bb.Value; output[2] = cc.Value; output[3] = dd.Value;
        return MathResult<DslArrayHandle>.Ok(h);
    }

    internal static MathResult<decimal> StatNeweyWestSe(scoped ReadOnlySpan<decimal> x, decimal rawLag,
        ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        int n = x.Length;
        if (n < 2 || n > InferenceMax || !DslMathValidation.TryReadInt32InRange(rawLag, -1, n - 1, out int lag))
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        if (lag == -1)
        {
            if (!budget.TryConsumeOps(3 * CostBlock + 16))
                return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
            lag = Math.Min(n - 1, (int)Math.Floor(4 * Math.Pow(n / 100.0, 2.0 / 9)));
        }
        if (!budget.TryConsumeOps(16L * n + 16))
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        Span<double> e = stackalloc double[n];
        // Subtract an exact decimal anchor before binary64 conversion where possible.
        // This preserves constant input, and small deviations on large prices.
        decimal anchor = x[0];
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
            e[i] = SignedDifference(x[i], anchor);
            sum += e[i];
            if (!double.IsFinite(sum)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }
        double mean = sum / n;
        for (int i = 0; i < n; i++)
        {
            if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
            e[i] -= mean;
            if (!double.IsFinite(e[i])) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }
        long pairs = (long)n + (long)lag * n - (long)lag * (lag + 1) / 2;
        if (!budget.TryConsumeOps(12 * pairs + 16L * (lag + 1) + 48))
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        double gamma0 = 0, omega = 0;
        for (int l = 0; l <= lag; l++)
        {
            budget.ThrowIfCancellationRequested();
            double tally = 0;
            for (int t = l; t < n; t++)
            {
                if ((t & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                tally += e[t] * e[t - l];
                if (!double.IsFinite(tally)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            }
            double gamma = tally / n;
            if (l == 0) gamma0 = omega = gamma;
            else omega += 2 * (1 - (double)l / (lag + 1)) * gamma;
            if (!double.IsFinite(omega)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
        }
        MathErrorCode code = NeweyWestClamp(gamma0, ref omega);
        if (code != MathErrorCode.None) return MathResult<decimal>.Fail(code);
        if (!budget.TryConsumeOps(8)) return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        return DslElementaryMath.NarrowDouble(Math.Sqrt(omega / n));
    }

    internal static MathErrorCode NeweyWestClamp(double gamma0, ref double omega)
    {
        if (!double.IsFinite(gamma0) || !double.IsFinite(omega)) return MathErrorCode.NonFiniteResult;
        if (omega < 0)
        {
            if (omega < -DslTolerance.MinTol * gamma0) return MathErrorCode.DomainError;
            omega = 0;
        }
        return MathErrorCode.None;
    }

    // Same-sign subtraction is representable in decimal. Opposite signs require
    // converting the magnitudes separately. Equal and sign tests are decimal.
    private static double SignedDifference(decimal x, decimal y)
    {
        if (x == y) return 0;
        if ((x < 0) == (y < 0)) return x > y ? (double)(x - y) : -(double)(y - x);
        return (double)x - (double)y;
    }

    internal static MathResult<DslArrayHandle> StatArchLm(scoped ReadOnlySpan<decimal> resid,
        decimal rawLag, ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        int n = resid.Length;
        if (n > InferenceMax || !DslMathValidation.TryReadInt32InRange(rawLag, 1, ArchMaxLag, out int q))
            return InferenceFail(MathErrorCode.DomainError);
        int m = n - q, d = q + 1;
        if (m <= d) return InferenceFail(MathErrorCode.DomainError);
        if (!budget.TryConsumeOps(30L * m + 16)) return InferenceFail(MathErrorCode.BudgetExceeded);
        // Check response before rank, and avoid an inaccurate mean of a constant
        // squared series by summing deviations from the first response.
        double anchor = Square(resid[q]), mean = 0;
        for (int i = q; i < n; i++)
        {
            if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
            mean += Square(resid[i]) - anchor;
            if (!double.IsFinite(mean)) return InferenceFail(MathErrorCode.NonFiniteResult);
        }
        mean /= m;
        double sst = 0;
        for (int i = q; i < n; i++)
        {
            if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
            double delta = Square(resid[i]) - anchor - mean;
            sst += delta * delta;
            if (!double.IsFinite(sst)) return InferenceFail(MathErrorCode.NonFiniteResult);
        }
        if (sst <= SstFloor) return InferenceFail(MathErrorCode.DivisionByZero);

        int firstLength = ((m + 1) / 2) * d, secondLength = m * d - firstLength;
        double[] first = LargeBufferPool<double>.Rent(firstLength);
        try
        {
            double[] second = LargeBufferPool<double>.Rent(secondLength);
            try
            {
                double[] response = LargeBufferPool<double>.Rent(m);
                try
                {
                    return ArchFit(resid, q, sst, first.AsSpan(0, firstLength), second.AsSpan(0, secondLength),
                        response.AsSpan(0, m), ref budget, ref arena);
                }
                finally { LargeBufferPool<double>.Return(response, clearArray: false); }
            }
            finally { LargeBufferPool<double>.Return(second, clearArray: false); }
        }
        finally { LargeBufferPool<double>.Return(first, clearArray: false); }
    }

    private static double Square(decimal v) { double d = (double)v; return d * d; }

    private static MathResult<DslArrayHandle> ArchFit(scoped ReadOnlySpan<decimal> sample, int q, double sst,
        scoped Span<double> first, scoped Span<double> second, scoped Span<double> response,
        ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        int m = response.Length, d = q + 1;
        if (!budget.TryConsumeOps(12L * m * d + 8)) return InferenceFail(MathErrorCode.BudgetExceeded);
        var design = new QrRows(first, second, d);
        for (int i = 0; i < m; i++)
        {
            budget.ThrowIfCancellationRequested();
            response[i] = Square(sample[i + q]);
            design.At(i, 0) = 1;
            for (int j = 1; j <= q; j++) design.At(i, j) = Square(sample[i + q - j]);
        }
        MathErrorCode error = CompactQr(first, second, m, d, response, 1, ref budget);
        if (error != MathErrorCode.None) return InferenceFail(error);
        if (!budget.TryConsumeOps(8L * (m - d) + 32)) return InferenceFail(MathErrorCode.BudgetExceeded);
        double sse = 0;
        for (int i = d; i < m; i++)
        {
            if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
            sse += response[i] * response[i];
            if (!double.IsFinite(sse)) return InferenceFail(MathErrorCode.NonFiniteResult);
        }
        double r2 = 1 - sse / sst;
        if (!double.IsFinite(r2)) return InferenceFail(MathErrorCode.NonFiniteResult);
        if (r2 < -DslTolerance.MinTol || r2 > 1 + DslTolerance.MinTol)
            return InferenceFail(MathErrorCode.DomainError);
        double lm = m * Math.Clamp(r2, 0, 1);
        error = GammaLogQ(q / 2.0, lm / 2, out double logP, ref budget);
        if (error != MathErrorCode.None) return InferenceFail(error);
        if (!budget.TryConsumeOps(2 * CostBlock + 8)) return InferenceFail(MathErrorCode.BudgetExceeded);
        double p = Math.Exp(logP);
        return EmitInference(lm, q, p, logP, ref budget, ref arena);
    }

    // AS R94, Royston (1995), as pinned in R source 5104f148dc449ed756db5dbc564f8950fda057d1.
    // The plan's complete-sample W formula and endpoint rejection govern this implementation.
    private static double ShapiroC1(double t) => t * (.221157 + t * (-.147981 + t * (-2.07119 + t * (4.434685 - 2.706056 * t))));
    private static double ShapiroC2(double t) => t * (.042981 + t * (-.293762 + t * (-1.752461 + t * (5.682633 - 3.582633 * t))));
    private static double ShapiroC3(double t) => .544 + t * (-.39978 + t * (.025054 - 6.714e-4 * t));
    private static double ShapiroC4(double t) => 1.3822 + t * (-.77857 + t * (.062767 - .0020322 * t));
    private static double ShapiroC5(double t) => -1.5861 + t * (-.31082 + t * (-.083751 + .0038915 * t));
    private static double ShapiroC6(double t) => -.4803 + t * (-.082676 + .0030302 * t);

    internal static MathResult<DslArrayHandle> StatShapiroWilk(scoped ReadOnlySpan<decimal> x,
        ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        int n = x.Length;
        if (n < 3 || n > InferenceMax) return InferenceFail(MathErrorCode.DomainError);
        if (!budget.TryConsumeOps(24L * n + 48)) return InferenceFail(MathErrorCode.BudgetExceeded);
        decimal[]? rent = n > MathBufferLimits.DecimalStackAllocThreshold ? LargeBufferPool<decimal>.Rent(n) : null;
        try
        {
            Span<decimal> ordered = rent is null ? stackalloc decimal[n] : rent.AsSpan(0, n);
            x.CopyTo(ordered);
            if (!HeapSort(ordered, false, ref budget)) return InferenceFail(MathErrorCode.BudgetExceeded);
            decimal anchor = ordered[0];
            double mean = 0, ss = 0;
            for (int i = 0; i < n; i++)
            {
                if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                mean += SignedDifference(ordered[i], anchor);
                if (!double.IsFinite(mean)) return InferenceFail(MathErrorCode.NonFiniteResult);
            }
            mean /= n;
            for (int i = 0; i < n; i++)
            {
                if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                double v = SignedDifference(ordered[i], anchor) - mean;
                ss += v * v;
                if (!double.IsFinite(ss)) return InferenceFail(MathErrorCode.NonFiniteResult);
            }
            if (ss <= SstFloor) return InferenceFail(MathErrorCode.DivisionByZero);
            double w;
            if (n == 3)
            {
                if (ordered[0] == ordered[1] || ordered[1] == ordered[2])
                    return InferenceFail(MathErrorCode.DomainError);
                double range = SignedDifference(ordered[2], anchor);
                if (!budget.TryConsumeOps(256)) return InferenceFail(MathErrorCode.BudgetExceeded);
                Span<int> bits = stackalloc int[4];
                var left = ExactSortedGap(ordered[0], ordered[1], bits);
                var right = ExactSortedGap(ordered[1], ordered[2], bits);
                if (left.CompareTo(right) == 0) return InferenceFail(MathErrorCode.DomainError);
                w = range * range / (2 * ss);
            }
            else
            {
                int half = n / 2;
                if (!budget.TryConsumeOps((long)half * (2 * QuantileRaw + 48) + QuantileRaw))
                    return InferenceFail(MathErrorCode.BudgetExceeded);
                double sum = 0;
                for (int i = 1; i <= half; i++)
                {
                    budget.ThrowIfCancellationRequested();
                    double q = ShapiroQuantile(i, n);
                    sum += q * q;
                    if (!double.IsFinite(sum)) return InferenceFail(MathErrorCode.NonFiniteResult);
                }
                sum *= 2;
                double root = Math.Sqrt(sum), rsn = 1 / Math.Sqrt(n), q1 = ShapiroQuantile(1, n);
                double a1 = ShapiroC1(rsn) - q1 / root, a2 = 0;
                double numerator = sum - 2 * q1 * q1, denominator = 1 - 2 * a1 * a1;
                if (n > 5)
                {
                    double q2 = ShapiroQuantile(2, n);
                    a2 = ShapiroC2(rsn) - q2 / root;
                    numerator -= 2 * q2 * q2;
                    denominator -= 2 * a2 * a2;
                }
                double factor = Math.Sqrt(numerator / denominator);
                if (!double.IsFinite(factor) || factor <= 0) return InferenceFail(MathErrorCode.NonFiniteResult);
                double dot = 0;
                for (int i = 1; i <= half; i++)
                {
                    budget.ThrowIfCancellationRequested();
                    double ai = i == 1 ? a1 : i == 2 && n > 5 ? a2 : -ShapiroQuantile(i, n) / factor;
                    dot += ai * SignedDifference(ordered[n - i], ordered[i - 1]);
                    if (!double.IsFinite(dot)) return InferenceFail(MathErrorCode.NonFiniteResult);
                }
                w = dot * dot / ss;
            }
            if (!double.IsFinite(w)) return InferenceFail(MathErrorCode.NonFiniteResult);
            if (w <= 0 || w >= 1) return InferenceFail(MathErrorCode.DomainError);
            if (!budget.TryConsumeOps(4 * QuantileRaw + 64)) return InferenceFail(MathErrorCode.BudgetExceeded);
            double z, p;
            if (n == 3)
            {
                p = 6 / Math.PI * (Math.Asin(Math.Sqrt(w)) - Math.PI / 3);
                if (!(p > 0 && p < 1)) return InferenceFail(MathErrorCode.DomainError);
                z = -SpecialFunctionsMath.NormalQuantile(p);
            }
            else
            {
                double y = DslElementaryMath.Log1pDouble(-w), mu, logSigma;
                if (n <= 11)
                {
                    double arg = -2.273 + .459 * n - y;
                    if (arg <= 0) return InferenceFail(MathErrorCode.DomainError);
                    y = -Math.Log(arg); mu = ShapiroC3(n); logSigma = ShapiroC4(n);
                }
                else
                {
                    double ln = Math.Log(n); mu = ShapiroC5(ln); logSigma = ShapiroC6(ln);
                }
                z = (y - mu) / Math.Exp(logSigma);
                if (!double.IsFinite(z)) return InferenceFail(MathErrorCode.NonFiniteResult);
                p = SpecialFunctionsMath.NormalCdf(-z);
                if (!(p > 0 && p < 1)) return InferenceFail(MathErrorCode.DomainError);
            }
            MathErrorCode error = NormalLogSf(z, out double logP, ref budget);
            if (error != MathErrorCode.None) return InferenceFail(error);
            return EmitInference(w, z, p, logP, ref budget, ref arena);
        }
        finally { if (rent is not null) LargeBufferPool<decimal>.Return(rent, clearArray: false); }
    }

    // Exact endpoint check for an already sorted decimal triple.
    // Reuse the same fixed-width magnitude arithmetic as the MP1 symmetry gate.
    private static DecimalMagnitude ExactSortedGap(decimal lo, decimal hi, scoped Span<int> bits)
    {
        var a = DecimalMagnitude.FromDecimal(lo, bits);
        var b = DecimalMagnitude.FromDecimal(hi, bits);
        if (lo < 0 && hi >= 0) return a.Add(b);
        return hi < 0 ? a.Subtract(b) : b.Subtract(a);
    }

    private static double ShapiroQuantile(int i, int n) => SpecialFunctionsMath.NormalQuantile((i - .375) / (n + .25));

    // One bounded in-place heap sort, either ordinary numeric order or magnitude order.
    private static bool HeapSort<T>(scoped Span<T> data, bool byMagnitude, ref DslExecutionBudget budget) where T : INumber<T>
    {
        int n = data.Length, height = BitOperations.Log2((uint)Math.Max(1, n)) + 1;
        if (!budget.TryConsumeOps(24L * (n / 2 + n) * height + 8L * n + 16)) return false;
        for (int i = n / 2 - 1; i >= 0; i--)
        {
            budget.ThrowIfCancellationRequested();
            Sift(data, i, n, byMagnitude, ref budget);
        }
        for (int i = n - 1; i > 0; i--)
        {
            budget.ThrowIfCancellationRequested();
            (data[0], data[i]) = (data[i], data[0]);
            Sift(data, 0, i, byMagnitude, ref budget);
        }
        return true;
    }

    private static void Sift<T>(scoped Span<T> data, int root, int count, bool byMagnitude,
        ref DslExecutionBudget budget) where T : INumber<T>
    {
        while (root < count / 2)
        {
            budget.ThrowIfCancellationRequested();
            int child = 2 * root + 1;
            if (child + 1 < count && Less(data[child], data[child + 1], byMagnitude)) child++;
            if (!Less(data[root], data[child], byMagnitude)) break;
            (data[root], data[child]) = (data[child], data[root]); root = child;
        }
    }

    private static bool Less<T>(T a, T b, bool byMagnitude) where T : INumber<T>
        => byMagnitude ? T.Abs(a) < T.Abs(b) : a < b;

    internal static MathResult<DslArrayHandle> StatWilcoxonSigned(scoped ReadOnlySpan<decimal> x,
        scoped ReadOnlySpan<decimal> y, ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        int n = x.Length;
        if (n > InferenceMax || y.Length > InferenceMax) return InferenceFail(MathErrorCode.DomainError);
        if (n != y.Length) return InferenceFail(MathErrorCode.DimensionMismatch);
        if (n == 0) return InferenceFail(MathErrorCode.DomainError);
        if (!budget.TryConsumeOps(20L * n + 16)) return InferenceFail(MathErrorCode.BudgetExceeded);
        // Use pool for large n, so nested exact-DP frame never exceeds the stack cap.
        double[]? rent = n > MathBufferLimits.StackAllocThreshold / 2 ? LargeBufferPool<double>.Rent(n) : null;
        try
        {
            Span<double> signed = rent is null ? stackalloc double[n] : rent.AsSpan(0, n);
            int m = 0;
            for (int i = 0; i < n; i++)
            {
                if ((i & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                if (x[i] == y[i]) continue;
                double difference = SignedDifference(x[i], y[i]);
                if (!double.IsFinite(difference)) return InferenceFail(MathErrorCode.NonFiniteResult);
                signed[m++] = difference;
            }
            if (m == 0) return InferenceFail(MathErrorCode.DomainError);
            signed = signed[..m];
            if (!HeapSort(signed, true, ref budget)) return InferenceFail(MathErrorCode.BudgetExceeded);
            if (!budget.TryConsumeOps(24L * m + 96)) return InferenceFail(MathErrorCode.BudgetExceeded);
            double positive = 0, negative = 0, ties = 0;
            for (int i = 0; i < m;)
            {
                budget.ThrowIfCancellationRequested();
                int end = i + 1;
                while (end < m && Math.Abs(signed[end]) == Math.Abs(signed[i]))
                {
                    if ((end & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                    end++;
                }
                int t = end - i;
                ties += (double)t * t * t - t;
                double rank = (i + 1 + end) / 2.0;
                for (int j = i; j < end; j++)
                {
                    if ((j & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                    if (signed[j] > 0) positive += rank; else negative += rank;
                }
                i = end;
            }
            double w = Math.Min(positive, negative), mu = (double)m * (m + 1) / 4;
            double variance = (double)m * (m + 1) * (2 * m + 1) / 24 - ties / 48;
            if (variance <= 0) return InferenceFail(MathErrorCode.DomainError);
            double z = Math.Max(0, Math.Abs(w - mu) - .5) / Math.Sqrt(variance);
            double p, logP;
            if (ties == 0 && m <= SignedExactMax)
            {
                MathErrorCode error = SignedExact(m, (int)w, out p, out logP, ref budget);
                if (error != MathErrorCode.None) return InferenceFail(error);
            }
            else
            {
                MathErrorCode error = NormalLogSf(z, out logP, ref budget);
                if (error != MathErrorCode.None) return InferenceFail(error);
                if (!budget.TryConsumeOps(2 * CostBlock + 8)) return InferenceFail(MathErrorCode.BudgetExceeded);
                logP += Math.Log(2);
                p = Math.Exp(logP);
            }
            return EmitInference(w, z, p, logP, ref budget, ref arena);
        }
        finally { if (rent is not null) LargeBufferPool<double>.Return(rent, clearArray: false); }
    }

    private static MathErrorCode SignedExact(int m, int w, out double p, out double logP, ref DslExecutionBudget budget)
    {
        p = logP = 0;
        if (!budget.TryConsumeOps(SignedDpLength + 12L * m * (m + 1) * (m + 2) / 6 + 12L * m + 64)) return MathErrorCode.BudgetExceeded;
        Span<int> dp = stackalloc int[SignedDpLength];
        dp.Clear(); dp[0] = 1;
        int max = 0;
        for (int rank = 1; rank <= m; rank++)
        {
            budget.ThrowIfCancellationRequested();
            for (int j = max; j >= 0; j--)
            {
                if ((j & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
                dp[j + rank] += dp[j];
            }
            max += rank;
        }
        int count = 0;
        for (int j = 0; j <= w; j++)
        {
            if ((j & InferencePollMask) == 0) budget.ThrowIfCancellationRequested();
            count += dp[j];
        }
        p = Math.Min(1, 2.0 * count / (1 << m));
        logP = Math.Min(0, Math.Log(2.0 * count) - m * Math.Log(2));
        return MathErrorCode.None;
    }

    internal static MathResult<DslArrayHandle> StatDsr(scoped ReadOnlySpan<decimal> returns, decimal numTrials,
        decimal srVar, ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        int n = returns.Length;
        if (n < NormalityAndTailMath.MinTailStatisticCount || n > InferenceMax ||
            numTrials < 1 || decimal.Truncate(numTrials) != numTrials || srVar < 0)
            return InferenceFail(MathErrorCode.DomainError);
        if (!budget.TryConsumeOps(24L * n + 16)) return InferenceFail(MathErrorCode.BudgetExceeded);
        if (!WindowMoments.TryCompute(returns, FlatWindowRule.Returns, out var moments, ref budget))
            return InferenceFail(MathErrorCode.NonFiniteResult);
        if (!budget.TryConsumeOps(QuantileRaw)) return InferenceFail(MathErrorCode.BudgetExceeded);
        double sd = moments.SampleStandardDeviation;
        if (!double.IsFinite(sd)) return InferenceFail(MathErrorCode.NonFiniteResult);
        if (sd <= DslTolerance.MinTol) return InferenceFail(MathErrorCode.DivisionByZero);
        double sr = moments.Mean / sd, skew = moments.SampleSkewness, excess = moments.SampleExcessKurtosis;
        if (!double.IsFinite(sr) || !double.IsFinite(skew) || !double.IsFinite(excess))
            return InferenceFail(MathErrorCode.NonFiniteResult);
        // Deliberately retain legacy StatPsr operation order.
        double radicand = 1.0 - (skew * sr) + (((excess + 2.0) / 4.0) * sr * sr);
        if (!double.IsFinite(radicand)) return InferenceFail(MathErrorCode.NonFiniteResult);
        if (radicand <= DslTolerance.MinTol) return InferenceFail(MathErrorCode.DomainError);
        double benchmark = 0;
        if (numTrials != 1 && srVar != 0)
        {
            if (!budget.TryConsumeOps(2 * QuantileRaw + 96)) return InferenceFail(MathErrorCode.BudgetExceeded);
            double trials = (double)numTrials;
            double q1 = -SpecialFunctionsMath.NormalQuantile(1 / trials);
            budget.ThrowIfCancellationRequested();
            double q2 = -SpecialFunctionsMath.NormalQuantile(1 / (trials * Math.E));
            benchmark = Math.Sqrt((double)srVar) * ((1 - MathConstants.EulerGamma) * q1 + MathConstants.EulerGamma * q2);
        }
        double z = (sr - benchmark) * Math.Sqrt(n - 1.0) / Math.Sqrt(radicand);
        if (!double.IsFinite(benchmark) || !double.IsFinite(z)) return InferenceFail(MathErrorCode.NonFiniteResult);
        double psr = NormalityAndTailMath.ProbabilisticSharpeRatio(sr, benchmark, skew, excess, n);
        MathErrorCode error = NormalLogSf(z, out double logP, ref budget);
        if (error != MathErrorCode.None) return InferenceFail(error);
        return EmitInference(psr, benchmark, sr, logP, ref budget, ref arena);
    }

    internal static MathErrorCode NormalLogSf(double z, out double logP, ref DslExecutionBudget budget)
    {
        logP = 0;
        budget.ThrowIfCancellationRequested();
        if (!double.IsFinite(z)) return MathErrorCode.NonFiniteResult;
        if (!budget.TryConsumeOps(4 * CostBlock + 24)) return MathErrorCode.BudgetExceeded;
        double x = z * z / 2;
        if (!double.IsFinite(x)) return MathErrorCode.NonFiniteResult;
        MathErrorCode error = GammaLogQ(.5, x, out logP, ref budget);
        if (error != MathErrorCode.None) return error;
        logP -= Math.Log(2);
        if (z < 0) logP = DslElementaryMath.Log1pDouble(-Math.Exp(logP));
        return double.IsFinite(logP) ? MathErrorCode.None : MathErrorCode.NonFiniteResult;
    }

    internal static MathErrorCode GammaLogQ(double a, double x, out double logQ, ref DslExecutionBudget budget)
    {
        logQ = 0;
        budget.ThrowIfCancellationRequested();
        if (!double.IsFinite(a) || !double.IsFinite(x)) return MathErrorCode.NonFiniteResult;
        if (a < .5 || a > ArchMaxLag / 2.0 || x < 0) return MathErrorCode.DomainError;
        if (!budget.TryConsumeOps(5 * CostBlock + 80)) return MathErrorCode.BudgetExceeded;
        if (x == 0) return MathErrorCode.None;
        double prefactor = a * Math.Log(x) - x - BocpdMath.LogGamma(a);
        if (!double.IsFinite(prefactor)) return MathErrorCode.NonFiniteResult;
        if (x < a + 1)
        {
            if (!budget.TryConsumeOps(16)) return MathErrorCode.BudgetExceeded;
            double term = 1 / a, sum = term;
            for (int i = 1; i <= TailIterations; i++)
            {
                if (!budget.TryConsumeOps(12)) return MathErrorCode.BudgetExceeded;
                term *= x / (a + i); sum += term;
                if (!double.IsFinite(term) || !double.IsFinite(sum)) return MathErrorCode.NonFiniteResult;
                if (term <= TailTolerance * sum)
                {
                    if (!budget.TryConsumeOps(3 * CostBlock + 24)) return MathErrorCode.BudgetExceeded;
                    logQ = DslElementaryMath.Log1pDouble(-Math.Exp(prefactor + Math.Log(sum)));
                    return double.IsFinite(logQ) ? MathErrorCode.None : MathErrorCode.NonFiniteResult;
                }
            }
        }
        else
        {
            if (!budget.TryConsumeOps(24)) return MathErrorCode.BudgetExceeded;
            double b = x + 1 - a, c = 1e300, d = 1 / b, h = d;
            for (int i = 1; i <= TailIterations; i++)
            {
                if (!budget.TryConsumeOps(32)) return MathErrorCode.BudgetExceeded;
                double an = i * (a - i);
                b += 2; d = 1 / FloorTiny(an * d + b); c = FloorTiny(b + an / c);
                double delta = d * c; h *= delta;
                if (!double.IsFinite(b) || !double.IsFinite(d) || !double.IsFinite(c) ||
                    !double.IsFinite(delta) || !double.IsFinite(h)) return MathErrorCode.NonFiniteResult;
                if (Math.Abs(delta - 1) <= TailTolerance)
                {
                    if (h <= 0) return MathErrorCode.DomainError;
                    if (!budget.TryConsumeOps(CostBlock + 12)) return MathErrorCode.BudgetExceeded;
                    logQ = prefactor + Math.Log(h);
                    return double.IsFinite(logQ) ? MathErrorCode.None : MathErrorCode.NonFiniteResult;
                }
            }
        }
        return MathErrorCode.ConvergenceFailure;
    }

    private static double FloorTiny(double x) => Math.Abs(x) < TailTiny
        ? (x < 0 ? -TailTiny : TailTiny) : x;
}

