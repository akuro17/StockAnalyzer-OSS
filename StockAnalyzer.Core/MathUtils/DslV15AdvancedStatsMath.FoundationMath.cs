using System;
using System.Runtime.InteropServices;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>Internal bounded numerical foundations for DSL v15. No public registration.</summary>
internal static partial class DslV15AdvancedStatsMath
{
    private const ulong SymmetryDenominator = (ulong)(1m / (decimal)DslLinearAlgebraMath.SymmetryTolerance);
    private const double PdRelativeTolerance = 1e-14;
    private const int JacobiMaxSweeps = 100;
    private const int CostBlock = DslExecutionBudget.CheapOperationsPerUnit;
    private const int QrPollMask = 63;
    private const int QrMaxColumns = DslLinearAlgebraMath.MaxMatrixDim + 1;
    private const int QrMaxResponses = 4;

    private static bool TryMatrixDimension(decimal raw, out int n)
        => DslMathValidation.TryReadInt32InRange(raw, 1, DslLinearAlgebraMath.MaxMatrixDim, out n);

    private static long Pairs(int n) => (long)n * (n - 1) / 2;

    internal static MathResult<decimal> StatLogSumExp(scoped ReadOnlySpan<decimal> values, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        if (values.IsEmpty || values.Length > DslArrayArena.MaxArrayLength)
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        long raw = values.Length == 1 ? 1 : (CostBlock + 3L) * values.Length + CostBlock;
        if (!budget.TryConsumeOps(raw))
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        if (values.Length == 1)
            return MathResult<decimal>.Ok(DslElementaryMath.NormalizeZero(values[0]));
        return DslStatisticsMath.LogSumExp(values, ref budget);
    }

    internal static MathResult<decimal> MatLogDet(scoped ReadOnlySpan<decimal> a, decimal rawN, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        if (!TryMatrixDimension(rawN, out int n) || a.Length > DslArrayArena.MaxArrayLength)
            return MathResult<decimal>.Fail(MathErrorCode.DomainError);
        long count = checked((long)n * n);
        if (a.Length != count)
            return MathResult<decimal>.Fail(MathErrorCode.DimensionMismatch);

        // Validation's small fixed-width scratch is dead before allocating the matrix.
        MathErrorCode error = ValidateSymmetry(a, n, out double scale, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<decimal>.Fail(error);
        Span<double> lower = stackalloc double[(int)count];
        CopyMirroredLower(a, n, lower, ref budget);
        error = CholeskyLower(lower, n, scale, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<decimal>.Fail(error);
        error = LogDetFromCholesky(lower, n, out double result, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<decimal>.Fail(error);
        if (!budget.TryConsumeOps(7))
            return MathResult<decimal>.Fail(MathErrorCode.BudgetExceeded);
        return DslElementaryMath.NarrowDouble(result);
    }

    // The exact decimal tolerance test must not subtract rounded decimals.
    // Scaling every magnitude by 10^28 is exact. The largest possible
    // difference times 10^10 needs fewer than 225 bits, so four words suffice.
    private static MathErrorCode ValidateSymmetry(scoped ReadOnlySpan<decimal> input, int n,
        out double scale, ref DslExecutionBudget budget)
    {
        scale = 0;
        if (!budget.TryConsumeOps(2L * n * n + 56 + 96 * Pairs(n)))
            return MathErrorCode.BudgetExceeded;
        decimal max = 0;
        for (int i = 0; i < input.Length; i++)
        {
            decimal magnitude = Math.Abs(input[i]);
            if (magnitude > max)
                max = magnitude;
        }

        Span<int> bits = stackalloc int[4];
        DecimalMagnitude threshold = DecimalMagnitude.FromDecimal(max, bits)
            .Add(DecimalMagnitude.FromDecimal(1m, bits));
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < i; j++)
            {
                budget.ThrowIfCancellationRequested();
                decimal lo = input[i * n + j], hi = input[j * n + i];
                if (lo == hi)
                    continue;
                DecimalMagnitude x = DecimalMagnitude.FromDecimal(lo, bits);
                DecimalMagnitude y = DecimalMagnitude.FromDecimal(hi, bits);
                bool sameSign = (lo < 0) == (hi < 0);
                DecimalMagnitude delta = sameSign
                    ? (x.CompareTo(y) >= 0 ? x.Subtract(y) : y.Subtract(x))
                    : x.Add(y);
                if (delta.Multiply(SymmetryDenominator).CompareTo(threshold) > 0)
                    return MathErrorCode.DomainError;
            }
        }
        scale = (double)max;
        return MathErrorCode.None;
    }

    private static void CopyMirroredLower(scoped ReadOnlySpan<decimal> input, int n,
        scoped Span<double> matrix, ref DslExecutionBudget budget)
    {
        for (int i = 0; i < n; i++)
        {
            budget.ThrowIfCancellationRequested();
            for (int j = 0; j < i; j++)
                matrix[i * n + j] = matrix[j * n + i] = (double)input[i * n + j];
            matrix[i * n + i] = (double)input[i * n + i];
        }
    }

    private static MathErrorCode LoadSymmetric(scoped ReadOnlySpan<decimal> input, int n,
        scoped Span<double> matrix, out double scale, ref DslExecutionBudget budget)
    {
        MathErrorCode error = ValidateSymmetry(input, n, out scale, ref budget);
        if (error == MathErrorCode.None)
            CopyMirroredLower(input, n, matrix, ref budget);
        return error;
    }

    /// <summary>Exact nonnegative fixed-width decimal coefficient at common scale 28.
    /// Used only for the symmetry inequality, never for a derived matrix value.</summary>
    private readonly struct DecimalMagnitude
    {
        private const int MaxDecimalScale = 28;
        private const int MaxWordPower = 19;
        private const int WordBits = 64;
        private static readonly UInt128 WordBase = (UInt128)1 << WordBits;

        // Constant dispatch also avoids RuntimeHelpers.CreateSpan field-handle
        // allocation in an unoptimized runtime. Both requested powers are 0..19.
        private static ulong PowerOfTen(int power) => power switch
        {
            0 => 1UL, 1 => 10UL, 2 => 100UL, 3 => 1000UL,
            4 => 10000UL, 5 => 100000UL, 6 => 1000000UL, 7 => 10000000UL,
            8 => 100000000UL, 9 => 1000000000UL, 10 => 10000000000UL,
            11 => 100000000000UL, 12 => 1000000000000UL, 13 => 10000000000000UL,
            14 => 100000000000000UL, 15 => 1000000000000000UL,
            16 => 10000000000000000UL, 17 => 100000000000000000UL,
            18 => 1000000000000000000UL, 19 => 10000000000000000000UL,
            _ => throw new ArgumentOutOfRangeException(nameof(power))
        };

        private readonly ulong _a, _b, _c, _d;
        private DecimalMagnitude(ulong a, ulong b, ulong c, ulong d)
            => (_a, _b, _c, _d) = (a, b, c, d);

        internal static DecimalMagnitude FromDecimal(decimal value, scoped Span<int> bits)
        {
            decimal.GetBits(value, bits);
            int exponent = MaxDecimalScale - ((bits[3] >> 16) & 0xff);
            int firstPower = Math.Min(exponent, MaxWordPower);
            ulong low = unchecked((uint)bits[0]) | ((ulong)unchecked((uint)bits[1]) << 32);
            var coefficient = new DecimalMagnitude(low, unchecked((uint)bits[2]), 0, 0);
            return coefficient.Multiply(PowerOfTen(firstPower))
                .Multiply(PowerOfTen(exponent - firstPower));
        }

        internal DecimalMagnitude Multiply(ulong factor)
        {
            UInt128 a = (UInt128)_a * factor;
            UInt128 b = (UInt128)_b * factor + (a >> WordBits);
            UInt128 c = (UInt128)_c * factor + (b >> WordBits);
            UInt128 d = (UInt128)_d * factor + (c >> WordBits);
            return new DecimalMagnitude(unchecked((ulong)a), unchecked((ulong)b),
                unchecked((ulong)c), unchecked((ulong)d));
        }

        internal DecimalMagnitude Add(DecimalMagnitude other)
        {
            UInt128 a = (UInt128)_a + other._a;
            UInt128 b = (UInt128)_b + other._b + (a >> WordBits);
            UInt128 c = (UInt128)_c + other._c + (b >> WordBits);
            UInt128 d = (UInt128)_d + other._d + (c >> WordBits);
            return new DecimalMagnitude(unchecked((ulong)a), unchecked((ulong)b),
                unchecked((ulong)c), unchecked((ulong)d));
        }

        // Precondition: this >= other. Adding one word base before each
        // subtraction keeps all intermediate UInt128 values nonnegative.
        internal DecimalMagnitude Subtract(DecimalMagnitude other)
        {
            UInt128 a = WordBase + _a - other._a;
            UInt128 b = WordBase + _b - other._b - (1 - (a >> WordBits));
            UInt128 c = WordBase + _c - other._c - (1 - (b >> WordBits));
            UInt128 d = WordBase + _d - other._d - (1 - (c >> WordBits));
            return new DecimalMagnitude(unchecked((ulong)a), unchecked((ulong)b),
                unchecked((ulong)c), unchecked((ulong)d));
        }

        internal int CompareTo(DecimalMagnitude other)
        {
            if (_d != other._d) return _d < other._d ? -1 : 1;
            if (_c != other._c) return _c < other._c ? -1 : 1;
            if (_b != other._b) return _b < other._b ? -1 : 1;
            if (_a != other._a) return _a < other._a ? -1 : 1;
            return 0;
        }
    }

    // In-place lower Cholesky. The caller supplies the original max-absolute
    // scale (or the scale of an explicitly derived symmetric matrix).
    internal static MathErrorCode CholeskyLower(scoped Span<double> lower, int n, double scale,
        ref DslExecutionBudget budget)
    {
        long dots = (long)n * (n - 1) * (n + 1) / 6;
        if (!budget.TryConsumeOps(1 + 4 * dots + (CostBlock + 3L) * n + 2 * Pairs(n) + (long)n * (n + 1) / 2))
            return MathErrorCode.BudgetExceeded;
        double cutoff = PdRelativeTolerance * scale;
        for (int i = 0; i < n; i++)
        {
            budget.ThrowIfCancellationRequested();
            for (int j = 0; j <= i; j++)
            {
                double value = lower[i * n + j];
                if (!double.IsFinite(value))
                    return MathErrorCode.NonFiniteResult;
                for (int k = 0; k < j; k++)
                {
                    value -= lower[i * n + k] * lower[j * n + k];
                    if (!double.IsFinite(value))
                        return MathErrorCode.NonFiniteResult;
                }
                if (i == j)
                {
                    if (value <= 0 || value <= cutoff)
                        return MathErrorCode.DomainError;
                    value = Math.Sqrt(value);
                }
                else
                    value /= lower[j * n + j];
                if (!double.IsFinite(value))
                    return MathErrorCode.NonFiniteResult;
                lower[i * n + j] = value;
            }
        }
        return MathErrorCode.None;
    }

    internal static MathErrorCode LogDetFromCholesky(scoped ReadOnlySpan<double> lower, int n,
        out double result, ref DslExecutionBudget budget)
    {
        result = 0;
        if (!budget.TryConsumeOps((CostBlock + 3L) * n + 2))
            return MathErrorCode.BudgetExceeded;
        for (int i = 0; i < n; i++)
        {
            double term = Math.Log(lower[i * n + i]);
            if (!double.IsFinite(term))
                return MathErrorCode.NonFiniteResult;
            result += term;
            if (!double.IsFinite(result))
                return MathErrorCode.NonFiniteResult;
        }
        result *= 2;
        budget.ThrowIfCancellationRequested();
        return double.IsFinite(result) ? MathErrorCode.None : MathErrorCode.NonFiniteResult;
    }

    internal static MathResult<DslArrayHandle> MatGeigSymVecs(scoped ReadOnlySpan<decimal> a,
        scoped ReadOnlySpan<decimal> b, decimal rawN, ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        budget.ThrowIfCancellationRequested();
        if (!TryMatrixDimension(rawN, out int n) ||
            a.Length > DslArrayArena.MaxArrayLength || b.Length > DslArrayArena.MaxArrayLength)
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DomainError);
        long size = checked((long)n * n);
        if (a.Length != size || b.Length != size)
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.DimensionMismatch);
        int cells = (int)size;
        int length = 3 * cells;
        if (cells <= MathBufferLimits.DecimalStackAllocThreshold && length <= MathBufferLimits.StackAllocThreshold)
        {
            Span<double> work = stackalloc double[length];
            return GeigCore(a, b, n, work, ref budget, ref arena);
        }
        double[] rented = LargeBufferPool<double>.Rent(length);
        try
        {
            return GeigCore(a, b, n, rented.AsSpan(0, length), ref budget, ref arena);
        }
        finally
        {
            LargeBufferPool<double>.Return(rented, clearArray: false);
        }
    }

    private static MathResult<DslArrayHandle> GeigCore(scoped ReadOnlySpan<decimal> a,
        scoped ReadOnlySpan<decimal> b, int n, scoped Span<double> work,
        ref DslExecutionBudget budget, ref DslArrayArena arena)
    {
        int cells = n * n;
        Span<double> lower = work[..cells], c = work.Slice(cells, cells), u = work.Slice(2 * cells, cells);
        MathErrorCode error = LoadSymmetric(a, n, c, out _, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);
        error = LoadSymmetric(b, n, lower, out double scale, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);
        error = CholeskyLower(lower, n, scale, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);

        // L Y=A; C L'=Y; both solved in-place, without computing an inverse.
        error = SolveTriangular(lower, c, n, TriangularSolve.LeftLower, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);
        error = SolveTriangular(lower, c, n, TriangularSolve.RightTranspose, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);
        if (!budget.TryConsumeOps(4 * Pairs(n)))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        for (int i = 0; i < n; i++)
        {
            budget.ThrowIfCancellationRequested();
            for (int j = 0; j < i; j++)
            {
                double average = (c[i * n + j] + c[j * n + i]) / 2;
                if (!double.IsFinite(average))
                    return MathResult<DslArrayHandle>.Fail(MathErrorCode.NonFiniteResult);
                c[i * n + j] = c[j * n + i] = average;
            }
        }
        error = SymmetricJacobi(c, u, n, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);
        error = SolveTriangular(lower, u, n, TriangularSolve.LeftTranspose, ref budget);
        if (error != MathErrorCode.None)
            return MathResult<DslArrayHandle>.Fail(error);

        if (!budget.TryConsumeOps(Pairs(n) + n - 1 + 12L * cells + n))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        for (int i = 1; i < n; i++)
        {
            budget.ThrowIfCancellationRequested();
            // Adjacent swaps retain original column order on exact ties.
            for (int j = i; j > 0 && c[(j - 1) * n + j - 1] > c[j * n + j]; j--)
            {
                (c[(j - 1) * n + j - 1], c[j * n + j]) = (c[j * n + j], c[(j - 1) * n + j - 1]);
                for (int row = 0; row < n; row++)
                    (u[row * n + j - 1], u[row * n + j]) = (u[row * n + j], u[row * n + j - 1]);
            }
        }
        for (int j = 0; j < n; j++)
        {
            budget.ThrowIfCancellationRequested();
            int first = 0;
            double max = 0;
            for (int i = 0; i < n; i++)
            {
                double magnitude = Math.Abs(u[i * n + j]);
                if (magnitude > max)
                {
                    max = magnitude;
                    first = i;
                }
            }
            if (u[first * n + j] < 0)
                for (int i = 0; i < n; i++)
                    u[i * n + j] = -u[i * n + j];
        }

        // L and C are dead. Reuse their bytes for atomic decimal staging before
        // allocating the result in the caller's arena; no partial arena result on failure.
        Span<decimal> staged = MemoryMarshal.Cast<double, decimal>(work[..(2 * cells)]);
        for (int i = 0; i < cells; i++)
        {
            if ((i & QrPollMask) == 0)
                budget.ThrowIfCancellationRequested();
            if (!double.IsFinite(u[i]))
                return MathResult<DslArrayHandle>.Fail(MathErrorCode.NonFiniteResult);
            MathResult<decimal> value = DslElementaryMath.NarrowDouble(u[i]);
            if (!value.IsOk)
                return MathResult<DslArrayHandle>.Fail(value.Error);
            staged[i] = value.Value;
        }
        budget.ThrowIfCancellationRequested();
        if (!arena.TryAllocate(cells, out DslArrayHandle handle, out Span<decimal> result))
            return MathResult<DslArrayHandle>.Fail(MathErrorCode.BudgetExceeded);
        staged.CopyTo(result);
        return MathResult<DslArrayHandle>.Ok(handle);
    }

    private enum TriangularSolve : byte { LeftLower, RightTranspose, LeftTranspose }

    private static MathErrorCode SolveTriangular(scoped ReadOnlySpan<double> l, scoped Span<double> x,
        int n, TriangularSolve mode, ref DslExecutionBudget budget)
    {
        if (!budget.TryConsumeOps(4L * n * Pairs(n) + 2L * n * n))
            return MathErrorCode.BudgetExceeded;
        bool right = mode == TriangularSolve.RightTranspose;
        bool reverse = mode == TriangularSolve.LeftTranspose;
        for (int step = 0; step < n; step++)
        {
            int i = reverse ? n - 1 - step : step;
            for (int j = 0; j < n; j++)
            {
                budget.ThrowIfCancellationRequested();
                int index = right ? j * n + i : i * n + j;
                double value = x[index];
                int begin = reverse ? i + 1 : 0;
                int end = reverse ? n : i;
                for (int k = begin; k < end; k++)
                {
                    double factor = reverse ? l[k * n + i] : l[i * n + k];
                    value -= factor * x[right ? j * n + k : k * n + j];
                    if (!double.IsFinite(value))
                        return MathErrorCode.NonFiniteResult;
                }
                value /= l[i * n + i];
                if (!double.IsFinite(value))
                    return MathErrorCode.NonFiniteResult;
                x[index] = value;
            }
        }
        return MathErrorCode.None;
    }

    private static long JacobiScanRaw(int n) => 3L * n + 4 * Pairs(n) + 3;

    private static MathErrorCode JacobiConverged(scoped ReadOnlySpan<double> c, int n, out bool converged)
    {
        converged = false;
        double max = 0, off = 0;
        for (int i = 0; i < n; i++)
        {
            double diag = c[i * n + i];
            if (!double.IsFinite(diag))
                return MathErrorCode.NonFiniteResult;
            max = Math.Max(max, Math.Abs(diag));
            for (int j = 0; j < i; j++)
            {
                double v = c[i * n + j];
                if (!double.IsFinite(v))
                    return MathErrorCode.NonFiniteResult;
                double a = Math.Abs(v);
                off = Math.Max(off, a);
                max = Math.Max(max, a);
            }
        }
        converged = off <= DslTolerance.MinTol * (1 + max);
        return MathErrorCode.None;
    }

    // Shared by generalized eigenvectors and the state-space PSD check.
    // On success diagonal entries are the eigenvalues, U contains the columns.
    internal static MathErrorCode SymmetricJacobi(scoped Span<double> c, scoped Span<double> u, int n,
        ref DslExecutionBudget budget)
    {
        if (!budget.TryConsumeOps(JacobiScanRaw(n)))
            return MathErrorCode.BudgetExceeded;
        u.Clear();
        for (int i = 0; i < n; i++)
            u[i * n + i] = 1;
        MathErrorCode error = JacobiConverged(c, n, out bool converged);
        if (error != MathErrorCode.None || converged)
            return error;
        long sweepRaw = Pairs(n) * (1 + 6 + 3 * (CostBlock + 1L) + 12L * (2 * n - 2) + 42)
            + JacobiScanRaw(n);
        for (int sweep = 0; sweep < JacobiMaxSweeps; sweep++)
        {
            if (!budget.TryConsumeOps(sweepRaw))
                return MathErrorCode.BudgetExceeded;
            for (int p = 0; p < n - 1; p++)
            {
                for (int q = p + 1; q < n; q++)
                {
                    budget.ThrowIfCancellationRequested();
                    double a = c[p * n + p], b = c[q * n + p], d = c[q * n + q];
                    if (b == 0)
                        continue;
                    double twice = 2 * b, difference = d - a;
                    if (!double.IsFinite(twice) || !double.IsFinite(difference))
                        return MathErrorCode.NonFiniteResult;
                    double theta = Math.Atan2(twice, difference) / 2;
                    double cosine = Math.Cos(theta), sine = Math.Sin(theta);
                    if (!double.IsFinite(theta) || !double.IsFinite(cosine) || !double.IsFinite(sine))
                        return MathErrorCode.NonFiniteResult;

                    // C <- J' C J, with Jpq=sin and Jqp=-sin.
                    double ap = a * cosine - b * sine, aq = a * sine + b * cosine;
                    double bp = b * cosine - d * sine, bq = b * sine + d * cosine;
                    if (!double.IsFinite(ap) || !double.IsFinite(aq) || !double.IsFinite(bp) || !double.IsFinite(bq))
                        return MathErrorCode.NonFiniteResult;
                    double pp = cosine * ap - sine * bp;
                    double pq = cosine * aq - sine * bq;
                    double qq = sine * aq + cosine * bq;
                    if (!double.IsFinite(pp) || !double.IsFinite(pq) || !double.IsFinite(qq))
                        return MathErrorCode.NonFiniteResult;
                    c[p * n + p] = pp;
                    c[p * n + q] = c[q * n + p] = pq;
                    c[q * n + q] = qq;
                    for (int k = 0; k < n; k++)
                    {
                        if (k != p && k != q)
                        {
                            double cp = c[k * n + p], cq = c[k * n + q];
                            double left = cp * cosine - cq * sine, right = cp * sine + cq * cosine;
                            if (!double.IsFinite(left) || !double.IsFinite(right))
                                return MathErrorCode.NonFiniteResult;
                            c[k * n + p] = c[p * n + k] = left;
                            c[k * n + q] = c[q * n + k] = right;
                        }
                        double up = u[k * n + p], uq = u[k * n + q];
                        double newP = up * cosine - uq * sine, newQ = up * sine + uq * cosine;
                        if (!double.IsFinite(newP) || !double.IsFinite(newQ))
                            return MathErrorCode.NonFiniteResult;
                        u[k * n + p] = newP;
                        u[k * n + q] = newQ;
                    }
                }
            }
            budget.ThrowIfCancellationRequested();
            error = JacobiConverged(c, n, out converged);
            if (error != MathErrorCode.None || converged)
                return error;
        }
        return MathErrorCode.ConvergenceFailure;
    }

    // Caller-owned row slabs, with exact logical lengths. This view never joins
    // the slabs or allocates a full Q. The second slab may be empty.
    private ref struct QrRows
    {
        private Span<double> _first;
        private Span<double> _second;
        private readonly int _cols;

        internal QrRows(Span<double> first, Span<double> second, int cols)
        {
            _first = first;
            _second = second;
            _cols = cols;
        }

        internal ref double At(int row, int col)
        {
            int offset = row * _cols + col;
            if (offset < _first.Length)
                return ref _first[offset];
            return ref _second[offset - _first.Length];
        }
    }

    /// <summary>Unpivoted compact QR. Overwrites design with R and reflector tails;
    /// overwrites the first cols response rows with coefficients in column order.
    /// Remaining response rows contain the transformed residual coordinates.
    /// The caller must supply separate scratch storage, not input arrays.</summary>
    internal static MathErrorCode CompactQr(scoped Span<double> first, scoped Span<double> second, int rows, int cols,
        scoped Span<double> responses, int responseCount, ref DslExecutionBudget budget)
    {
        budget.ThrowIfCancellationRequested();
        if (rows < 1 || rows > DslArrayArena.MaxArrayLength || cols < 1 || cols > QrMaxColumns ||
            responseCount < 0 || responseCount > QrMaxResponses || rows < cols)
            return MathErrorCode.DomainError;
        if (first.Length % cols != 0 || second.Length % cols != 0 ||
            (long)first.Length + second.Length != checked((long)rows * cols) ||
            responses.Length != checked((long)rows * responseCount))
            return MathErrorCode.DimensionMismatch;

        if (!budget.TryConsumeOps((long)rows * (cols + responseCount)))
            return MathErrorCode.BudgetExceeded;
        for (int i = 0; i < first.Length; i++)
        {
            if ((i & QrPollMask) == 0)
                budget.ThrowIfCancellationRequested();
            if (!double.IsFinite(first[i]))
                return MathErrorCode.NonFiniteResult;
        }
        for (int i = 0; i < second.Length; i++)
        {
            if ((i & QrPollMask) == 0)
                budget.ThrowIfCancellationRequested();
            if (!double.IsFinite(second[i]))
                return MathErrorCode.NonFiniteResult;
        }
        for (int i = 0; i < responses.Length; i++)
        {
            if ((i & QrPollMask) == 0)
                budget.ThrowIfCancellationRequested();
            if (!double.IsFinite(responses[i]))
                return MathErrorCode.NonFiniteResult;
        }

        long d = cols, r = rows, h = responseCount;
        long s1 = d * (d - 1) / 2, s2 = d * (d - 1) * (2 * d - 1) / 6;
        long raw = d * (6 * r + CostBlock + 9 + (d - 1 + h) * (8 * r - 4))
            - (6 + (8 * r - 4) + 8 * (d - 1 + h)) * s1 + 8 * s2;
        if (!budget.TryConsumeOps(raw))
            return MathErrorCode.BudgetExceeded;

        var x = new QrRows(first, second, cols);
        for (int j = 0; j < cols; j++)
        {
            budget.ThrowIfCancellationRequested();
            double ss = 0;
            for (int i = j; i < rows; i++)
            {
                if ((i & QrPollMask) == 0)
                    budget.ThrowIfCancellationRequested();
                double v = x.At(i, j);
                ss += v * v;
                if (!double.IsFinite(ss))
                    return MathErrorCode.NonFiniteResult;
            }
            double norm = Math.Sqrt(ss);
            if (!double.IsFinite(norm))
                return MathErrorCode.NonFiniteResult;
            if (norm == 0)
                continue;
            double x0 = x.At(j, j);
            double alpha = x0 < 0 ? norm : -norm;
            double head = x0 - alpha;
            double tau = (alpha - x0) / alpha;
            if (!double.IsFinite(head) || !double.IsFinite(tau))
                return MathErrorCode.NonFiniteResult;
            x.At(j, j) = alpha;
            for (int i = j + 1; i < rows; i++)
            {
                if ((i & QrPollMask) == 0)
                    budget.ThrowIfCancellationRequested();
                ref double v = ref x.At(i, j);
                v /= head;
                if (!double.IsFinite(v))
                    return MathErrorCode.NonFiniteResult;
            }

            for (int k = j + 1; k < cols + responseCount; k++)
            {
                budget.ThrowIfCancellationRequested();
                bool rhs = k >= cols;
                int col = rhs ? k - cols : k;
                double dot = rhs ? responses[j * responseCount + col] : x.At(j, col);
                for (int i = j + 1; i < rows; i++)
                {
                    if ((i & QrPollMask) == 0)
                        budget.ThrowIfCancellationRequested();
                    double v = rhs ? responses[i * responseCount + col] : x.At(i, col);
                    dot += x.At(i, j) * v;
                    if (!double.IsFinite(dot))
                        return MathErrorCode.NonFiniteResult;
                }
                dot *= tau;
                if (!double.IsFinite(dot))
                    return MathErrorCode.NonFiniteResult;
                for (int i = j; i < rows; i++)
                {
                    if ((i & QrPollMask) == 0)
                        budget.ThrowIfCancellationRequested();
                    double update = i == j ? dot : x.At(i, j) * dot;
                    ref double target = ref (rhs ? ref responses[i * responseCount + col] : ref x.At(i, col));
                    target -= update;
                    if (!double.IsFinite(target))
                        return MathErrorCode.NonFiniteResult;
                }
            }
        }

        if (!budget.TryConsumeOps(4 * d + 1))
            return MathErrorCode.BudgetExceeded;
        double maximum = 0;
        for (int j = 0; j < cols; j++)
            maximum = Math.Max(maximum, Math.Abs(x.At(j, j)));
        double rankCutoff = DslTolerance.MinTol * maximum;
        for (int j = 0; j < cols; j++)
            if (Math.Abs(x.At(j, j)) <= rankCutoff)
                return MathErrorCode.SingularMatrix;

        if (responseCount > 0 && !budget.TryConsumeOps(h * (4 * Pairs(cols) + 2 * d)))
            return MathErrorCode.BudgetExceeded;
        for (int k = 0; k < responseCount; k++)
        {
            for (int j = cols - 1; j >= 0; j--)
            {
                budget.ThrowIfCancellationRequested();
                double value = responses[j * responseCount + k];
                for (int i = j + 1; i < cols; i++)
                {
                    value -= x.At(j, i) * responses[i * responseCount + k];
                    if (!double.IsFinite(value))
                        return MathErrorCode.NonFiniteResult;
                }
                value /= x.At(j, j);
                if (!double.IsFinite(value))
                    return MathErrorCode.NonFiniteResult;
                responses[j * responseCount + k] = value;
            }
        }
        budget.ThrowIfCancellationRequested();
        return MathErrorCode.None;
    }
}
