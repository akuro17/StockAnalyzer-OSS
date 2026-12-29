using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace StockAnalyzer.Core.MathUtils;

internal static partial class DslV15AdvancedStatsMath
{
    private const int StateMax = 4, StateSeriesMax = 250, WideWords = 4;
    // System.Decimal has a minimum positive quantum of 1e-28, exactly 100 times the RTS floor.
    private const decimal SmootherVarianceQuantum = 1e-28m;
    private const int SmootherFloorRatio = 100;
    private const int SmootherExceptionalUnits =
        (DslArrayArena.MaxArrayLength - 1) / (SmootherFloorRatio - 1);

    /// <summary>Non-causal RTS smoother: initX and initP are the prior at observation zero.</summary>
    internal static MathResult<DslArrayHandle> SsmKalman1DSmooth(scoped ReadOnlySpan<decimal> series,
        decimal q, decimal r, decimal initX, decimal initP, ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        int n = series.Length;
        if (n == 0 || n > DslArrayArena.MaxArrayLength || q < 0m || r <= 0m || initP <= 0m)
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        if (!budget.TryConsumeOps(25L * n))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        int lastGainIndex = -1;
        if (n > 1)
        {
            if (!budget.TryConsumeOps(13))
                return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
            lastGainIndex = LastSmootherGainIndex(q, r, initP);
        }
        int length = 4 * n;
        if (n <= MathBufferLimits.DecimalStackAllocThreshold && length <= MathBufferLimits.StackAllocThreshold)
        {
            Span<double> stack = stackalloc double[length];
            return SmoothCore(series, (double)q, (double)r, (double)initX, (double)initP, lastGainIndex, stack, ref budget, ref arena);
        }
        double[] rent = LargeBufferPool<double>.Rent(length);
        try
        {
            return SmoothCore(series, (double)q, (double)r, (double)initX, (double)initP, lastGainIndex,
                rent.AsSpan(0, length), ref budget, ref arena);
        }
        finally { LargeBufferPool<double>.Return(rent, clearArray: false); }
    }

    // Let j=t+1. For q=0, P[j]=initP*r/(r+j*initP). Write both input
    // variances as integral multiples A,B of the decimal quantum.
    // P[j]>1e-30 iff j<100B-B/A iff t<=100B-floor(B/A)-2.
    // For B>5, even A=1 and j=511 satisfy the strict condition.
    // Thus only small values ever need decimal scaling or integer conversion.
    // q>0 implies every P[j] (j>=1) exceeds the floor independently of rounding.
    private static int LastSmootherGainIndex(decimal q, decimal r, decimal initP)
    {
        if (q > 0m || r > SmootherExceptionalUnits * SmootherVarianceQuantum)
            return DslArrayArena.MaxArrayLength - 2;
        int b = (int)(r / SmootherVarianceQuantum);
        int quotient = initP > r ? 0 : b / (int)(initP / SmootherVarianceQuantum);
        return SmootherFloorRatio * b - quotient - 2;
    }

    private static MathResult<DslArrayHandle> SmoothCore(scoped ReadOnlySpan<decimal> series, double q, double r,
        double a, double p, int lastGainIndex, scoped Span<double> work, ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        int n = series.Length;
        Span<double> prediction = work[..n], prior = work.Slice(n, n), state = work.Slice(2 * n, n), variance = work[(3 * n)..];
        for (int t = 0; t < n; t++)
        {
            budget.ThrowIfCancellationRequested();
            prediction[t] = a;
            prior[t] = p;
            double k = p / (p + r);
            a += k * ((double)series[t] - a);
            double u = 1 - k;
            double v = u * u * p + k * k * r;
            p = v + q;
            if (!double.IsFinite(a) || !double.IsFinite(v) || !double.IsFinite(p))
                return MathResult<DslArrayHandle>.Fail(MathErrorCode.NonFiniteResult);
            state[t] = a;
            variance[t] = v;
        }
        if (n > 1 && !budget.TryConsumeOps(23L * (n - 1)))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        double w = variance[^1];
        for (int t = n - 2; t >= 0; t--)
        {
            budget.ThrowIfCancellationRequested();
            double next = prior[t + 1];
            double g = t <= lastGainIndex ? variance[t] / next : 0;
            state[t] += g * (state[t + 1] - prediction[t + 1]);
            double updated = variance[t] + g * g * (w - next);
            if (!double.IsFinite(state[t]) || !double.IsFinite(updated))
                return MathResult<DslArrayHandle>.Fail(MathErrorCode.NonFiniteResult);
            w = Math.Max(0, updated);
        }
        if (!budget.TryConsumeOps(8L * n))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        Span<decimal> staged = MemoryMarshal.Cast<double, decimal>(work[..(2 * n)]);
        for (int i = 0; i < n; i++)
        {
            budget.ThrowIfCancellationRequested();
            var v = DslElementaryMath.NarrowDouble(state[i]);
            if (!v.IsOk) return MathResult<DslArrayHandle>.Fail(v.Error);
            staged[i] = v.Value;
        }
        budget.ThrowIfCancellationRequested();
        if (!arena.TryAllocate(n, out var handle, out Span<decimal> result))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        staged.CopyTo(result);
        return MathResult<DslArrayHandle>.Ok(handle);
    }

    /// <summary>Gaussian total log likelihood. x=0 and P=I are the posterior at time -1.</summary>
    internal static MathResult<decimal> SsmKfLoglik(scoped ReadOnlySpan<decimal> y, decimal rawM,
        scoped ReadOnlySpan<decimal> f, scoped ReadOnlySpan<decimal> h, scoped ReadOnlySpan<decimal> q,
        decimal r, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        if (!DslMathValidation.TryReadInt32InRange(rawM, 1, StateMax, out int m) || y.Length > StateSeriesMax ||
            f.Length > DslArrayArena.MaxArrayLength || h.Length > DslArrayArena.MaxArrayLength ||
            q.Length > DslArrayArena.MaxArrayLength)
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        long cells = checked((long)m * m);
        if (f.Length != cells || h.Length != m || q.Length != cells)
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);
        if (y.IsEmpty || r <= 0m) return MathResult<decimal>.Fail(MathErrorCode.DomainError);

        MathErrorCode e = ValidateSymmetry(q, m, out double scale, ref budget);
        if (e != MathErrorCode.None) return MathResult<decimal>.Fail(e);
        if (scale != 0)
        {
            e = StatePsdCandidate(q, m, scale, out bool positive, out int hint, ref budget);
            if (e != MathErrorCode.None) return MathResult<decimal>.Fail(e);
            e = CertifyStatePsd(q, m, positive, hint, ref budget);
            if (e != MathErrorCode.None) return MathResult<decimal>.Fail(e);
        }
        return StateLoglikCore(y, f, h, q, (double)r, m, ref budget);
    }

    private static MathErrorCode StatePsdCandidate(scoped ReadOnlySpan<decimal> q, int n, double scale,
        out bool positive, out int hint, ref DslExecutionBudget budget)
    {
        positive = false;
        hint = 0;
        int n2 = n * n;
        if (!budget.TryConsumeOps(3L * n2 + n + 1)) return MathErrorCode.BudgetExceeded;
        Span<double> c = stackalloc double[n2], u = stackalloc double[n2];
        CopyMirroredLower(q, n, c, ref budget);
        for (int i = 0; i < n2; i++) c[i] /= scale;
        MathErrorCode e = SymmetricJacobi(c, u, n, ref budget);
        if (e != MathErrorCode.None) return e;
        if (!budget.TryConsumeOps(4L * n + 2)) return MathErrorCode.BudgetExceeded;
        int j = 0;
        for (int i = 1; i < n; i++) if (c[i * n + i] < c[j * n + j]) j = i;
        positive = c[j * n + j] >= -DslLinearAlgebraMath.SymmetryTolerance;
        for (int i = 1; i < n; i++)
            if (Math.Abs(u[i * n + j]) > Math.Abs(u[hint * n + j])) hint = i;
        return MathErrorCode.None;
    }

    // Exact sign of the shifted decimal matrix, not a second eigensolver. The shared Jacobi
    // estimate selects proof order; on the threshold its stopping tolerance cannot certify a sign.
    private static MathErrorCode CertifyStatePsd(scoped ReadOnlySpan<decimal> q, int n, bool positive,
        int hint, ref DslExecutionBudget budget)
    {
        int h = n * (n + 1) / 2, count = 1 << n;
        if (!budget.TryConsumeOps(2L * n * n + (h + 1L) * (29 * 32 + 10) + 36L * h))
            return MathErrorCode.BudgetExceeded;
        decimal scale = 0m;
        foreach (decimal v in q) scale = Math.Max(scale, Math.Abs(v));
        Span<int> bits = stackalloc int[4];
        Span<ulong> a = stackalloc ulong[h * WideWords], s = stackalloc ulong[WideWords];
        ReadMagnitude(scale, s, bits, ref budget);
        uint signs = 0;
        for (int i = 0, slot = 0; i < n; i++)
        for (int j = 0; j <= i; j++, slot++)
        {
            budget.ThrowIfCancellationRequested();
            decimal v = q[i * n + j];
            Span<ulong> words = a.Slice(slot * WideWords, WideWords);
            ReadMagnitude(v, words, bits, ref budget);
            ScaleWords(words, SymmetryDenominator);
            bool neg = v < 0;
            if (i == j)
            {
                if (!neg) AddWords(words, s);
                else
                {
                    neg = CompareWords(words, s) > 0;
                    if (neg) SubWords(words, s, words);
                    else SubWords(s, words, words);
                }
            }
            if (neg) signs |= 1u << slot;
        }
        if (!budget.TryConsumeOps(8L * count * (n + 3) + 16)) return MathErrorCode.BudgetExceeded;
        // Reuse the fixed product and sum buffers for every principal minor.
        Span<ulong> scratch = stackalloc ulong[4 * WideWords * n];
        Span<int> order = stackalloc int[2 * n];
        uint checkedMasks = 0;
        if (positive)
        {
            bool strict = true;
            for (int k = 1; k <= n; k++)
            {
                int mask = (1 << k) - 1;
                MathErrorCode e = PrincipalSign(a, signs, mask, n, scratch, order, out int sign, ref budget);
                if (e != MathErrorCode.None) return e;
                if (sign < 0) return MathErrorCode.DomainError;
                strict &= sign > 0;
                checkedMasks |= 1u << mask;
            }
            if (strict) return MathErrorCode.None;
        }
        for (int pass = 0; pass < 2; pass++)
        for (int mask = 1; mask < count; mask++)
        {
            if (((mask & (1 << hint)) != 0) != (pass == 0) || (checkedMasks & (1u << mask)) != 0)
                continue;
            MathErrorCode e = PrincipalSign(a, signs, mask, n, scratch, order, out int sign, ref budget);
            if (e != MathErrorCode.None) return e;
            if (sign < 0) return MathErrorCode.DomainError;
        }
        return MathErrorCode.None;
    }

    // A signed 96-bit decimal coefficient times 10^(28-scale), stored in four 64-bit words.
    private static void ReadMagnitude(decimal x, scoped Span<ulong> a, scoped Span<int> bits,
        ref DslExecutionBudget budget)
    {
        decimal.GetBits(x, bits);
        a[0] = unchecked((uint)bits[0]) | ((ulong)unchecked((uint)bits[1]) << 32);
        a[1] = unchecked((uint)bits[2]); a[2] = a[3] = 0;
        int scale = (bits[3] >> 16) & 0xff;
        for (int j = scale; j < 28; j++)
        {
            if ((j & 7) == 0) budget.ThrowIfCancellationRequested();
            ScaleWords(a, 10);
        }
    }

    private static void ScaleWords(scoped Span<ulong> a, ulong b)
    {
        UInt128 carry = 0;
        for (int j = 0; j < a.Length; j++)
        {
            UInt128 z = (UInt128)a[j] * b + carry;
            a[j] = unchecked((ulong)z); carry = z >> 64;
        }
    }

    private static int CompareWords(scoped ReadOnlySpan<ulong> a, scoped ReadOnlySpan<ulong> b)
    {
        for (int i = a.Length - 1; i >= 0; --i)
        {
            if (a[i] > b[i]) return 1;
            if (a[i] < b[i]) return -1;
        }
        return 0;
    }

    private static void AddWords(scoped Span<ulong> a, scoped ReadOnlySpan<ulong> b)
    {
        UInt128 carry = 0;
        for (int i = 0; i < b.Length; i++)
        {
            UInt128 v = (UInt128)a[i] + b[i] + carry;
            a[i] = unchecked((ulong)v); carry = v >> 64;
        }
    }

    private static void SubWords(scoped ReadOnlySpan<ulong> a, scoped ReadOnlySpan<ulong> b, scoped Span<ulong> target)
    {
        UInt128 borrow = 0, radix = (UInt128)1 << 64;
        for (int i = 0; i < a.Length; i++)
        {
            UInt128 v = radix + a[i] - b[i] - borrow;
            target[i] = unchecked((ulong)v); borrow = 1 - (v >> 64);
        }
    }

    private static MathErrorCode PrincipalSign(scoped ReadOnlySpan<ulong> a, uint signs, int mask, int n,
        scoped Span<ulong> work, scoped Span<int> order, out int sign, ref DslExecutionBudget budget)
    {
        sign = 0;
        int k = BitOperations.PopCount((uint)mask);
        int permutations = k switch { 1 => 1, 2 => 2, 3 => 6, _ => 24 };
        long termRaw = 12 + 60L * k + 80L * k * (k - 1) + 8L * (k - 1);
        if (!budget.TryConsumeOps(32 + 12L * k + permutations * termRaw + 8L * k + 2))
            return MathErrorCode.BudgetExceeded;
        int words = WideWords * k;
        Span<int> ids = order[..k], permutation = order.Slice(k, k);
        for (int i = 0, j = 0; i < n; i++) if ((mask & (1 << i)) != 0) ids[j++] = i;
        Span<ulong> plus = work.Slice(2 * words, words), minus = work.Slice(3 * words, words);
        plus.Clear(); minus.Clear();
        for (int term = 0; term < permutations; term++)
        {
            budget.ThrowIfCancellationRequested();
            Span<ulong> product = work[..words], next = work.Slice(words, words);
            ids.CopyTo(permutation);
            int code = term;
            bool neg = false;
            for (int j = 0; j < k; j++)
            {
                budget.ThrowIfCancellationRequested();
                int width = k - j, sel = j + code % width;
                code /= width;
                if (sel != j)
                {
                    (permutation[j], permutation[sel]) = (permutation[sel], permutation[j]);
                    neg = !neg;
                }
                int r = Math.Max(ids[j], permutation[j]), c = Math.Min(ids[j], permutation[j]);
                int slot = r * (r + 1) / 2 + c;
                neg ^= ((signs >> slot) & 1) != 0;
                ReadOnlySpan<ulong> factor = a.Slice(slot * WideWords, WideWords);
                if (j == 0) factor.CopyTo(product);
                else
                {
                    next[..(WideWords * (j + 1))].Clear();
                    for (int i = 0; i < WideWords * j; i++)
                    {
                        UInt128 carry = 0;
                        for (int l = 0; l < WideWords; l++)
                        {
                            UInt128 z = (UInt128)product[i] * factor[l] + next[i + l] + carry;
                            next[i + l] = unchecked((ulong)z); carry = z >> 64;
                        }
                        next[i + WideWords] = (ulong)carry;
                    }
                    Span<ulong> old = product; product = next; next = old;
                }
            }
            AddWords(neg ? minus : plus, product);
        }
        sign = CompareWords(plus, minus);
        return MathErrorCode.None;
    }
    private static MathResult<decimal> StateLoglikCore(scoped ReadOnlySpan<decimal> y, scoped ReadOnlySpan<decimal> rawF,
        scoped ReadOnlySpan<decimal> rawH, scoped ReadOnlySpan<decimal> rawQ, double r, int m, ref DslExecutionBudget budget)
    {
        int n2 = m * m;
        if (!budget.TryConsumeOps(CostBlock + 4L * n2 + 3L * m + 2))
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        Span<double> f = stackalloc double[n2], q = stackalloc double[n2], p = stackalloc double[n2],
            b = stackalloc double[n2], temp = stackalloc double[n2], j = stackalloc double[n2];
        Span<double> h = stackalloc double[m], x = stackalloc double[m], a = stackalloc double[m], gain = stackalloc double[m];
        x.Clear(); p.Clear();
        for (int i = 0; i < n2; i++) f[i] = (double)rawF[i];
        for (int i = 0; i < m; i++) { h[i] = (double)rawH[i]; p[i * m + i] = 1; }
        CopyMirroredLower(rawQ, m, q, ref budget);
        double log2Pi = Math.Log(MathConstants.TwoPi), sum = 0;
        if (!budget.TryConsumeOps(y.Length * (16L * m * n2 + 30L * n2 + 20L * m + CostBlock + 22)))
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        for (int t = 0; t < y.Length; t++)
        {
            budget.ThrowIfCancellationRequested();
            if (!StateProduct(f, p, temp, m, false, ref budget) || !StateProduct(temp, f, b, m, true, ref budget))
                return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            for (int i = 0; i < m; i++)
            {
                a[i] = StateDot(f.Slice(i * m, m), x);
                if (!double.IsFinite(a[i])) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
                for (int k = 0; k <= i; k++)
                {
                    int ik = i * m + k, ki = k * m + i;
                    double value = (i == k ? b[ik] : (b[ik] + b[ki]) / 2) + q[ik];
                    if (!double.IsFinite(value)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
                    b[ik] = b[ki] = value;
                }
            }
            for (int i = 0; i < m; i++)
            {
                gain[i] = StateDot(b.Slice(i * m, m), h);
                if (!double.IsFinite(gain[i])) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            }
            double v = (double)y[t] - StateDot(h, a), s = StateDot(h, gain) + r;
            if (!double.IsFinite(v) || !double.IsFinite(s)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            if (s <= 0) return MathResult<decimal>.Fail(MathErrorCode.DomainError);
            sum -= (log2Pi + Math.Log(s) + v * v / s) / 2;
            if (!double.IsFinite(sum)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            for (int i = 0; i < m; i++)
            {
                gain[i] /= s;
                x[i] = a[i] + gain[i] * v;
                if (!double.IsFinite(x[i]) || !double.IsFinite(gain[i])) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
                for (int k = 0; k < m; k++)
                {
                    double value = (i == k ? 1 : 0) - gain[i] * h[k];
                    if (!double.IsFinite(value)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
                    j[i * m + k] = value;
                }
            }
            if (!StateProduct(j, b, temp, m, false, ref budget) || !StateProduct(temp, j, p, m, true, ref budget))
                return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            for (int i = 0; i < m; i++)
            for (int k = 0; k < m; k++)
            {
                ref double value = ref p[i * m + k];
                value += r * gain[i] * gain[k];
                if (!double.IsFinite(value)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
            }
            for (int i = 1; i < m; i++)
            for (int k = 0; k < i; k++)
            {
                int ik = i * m + k, ki = k * m + i;
                double value = (p[ik] + p[ki]) / 2;
                if (!double.IsFinite(value)) return MathResult<decimal>.Fail(MathErrorCode.NonFiniteResult);
                p[ik] = p[ki] = value;
            }
        }
        if (!budget.TryConsumeOps(7)) return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        return DslElementaryMath.NarrowDouble(sum);
    }

    private static double StateDot(scoped ReadOnlySpan<double> left, scoped ReadOnlySpan<double> right)
    {
        double sum = 0;
        for (int i = 0; i < left.Length; i++)
        {
            sum += left[i] * right[i];
            if (!double.IsFinite(sum)) return sum;
        }
        return sum;
    }

    private static bool StateProduct(scoped ReadOnlySpan<double> left, scoped ReadOnlySpan<double> right,
        scoped Span<double> result, int m, bool transpose, ref DslExecutionBudget budget)
    {
        for (int i = 0; i < m; i++)
        {
            budget.ThrowIfCancellationRequested();
            for (int j = 0; j < m; j++)
            {
                double value = 0;
                for (int k = 0; k < m; k++)
                {
                    value += left[i * m + k] * right[transpose ? j * m + k : k * m + j];
                    if (!double.IsFinite(value)) return false;
                }
                result[i * m + j] = value;
            }
        }
        return true;
    }
}
