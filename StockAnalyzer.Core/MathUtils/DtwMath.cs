using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Threading;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// High-performance DTW (Dynamic Time Warping) distance engine for 1D sequences.
/// Memory: O(min(M, N)) via a 2-row rolling buffer (same pattern as <see cref="FrechetMath"/>).
/// Supports an optional Sakoe-Chiba band constraint.
/// </summary>
public static class DtwMath
{
    /// <summary>Radius value meaning "no Sakoe-Chiba constraint" (full matrix). Mirrored by server.py.</summary>
    public const int UnconstrainedRadius = -1;

    /// <summary>
    /// Calculates the DTW distance between two 1D sequences: sqrt of the accumulated squared
    /// point distance along the optimal warping path. The unconstrained result follows the same definition as
    /// tslearn.metrics.dtw. The banded case for sequences of different lengths uses this project's own linear
    /// diagonal (see <c>sakoeChibaRadius</c>); its cell set has not been verified against tslearn.
    /// The result does not depend on argument order: the shorter sequence always becomes the column dimension,
    /// so the band moves at most one column per row and a warping path always exists for a radius of 1 or more.
    /// Allocates 0 bytes on the GC heap when min(p.Length, q.Length) &lt;= 512.
    /// </summary>
    /// <param name="p">First sequence (expected to be Z-normalized by the caller).</param>
    /// <param name="q">Second sequence (expected to be Z-normalized by the caller).</param>
    /// <param name="sakoeChibaRadius">
    /// Sakoe-Chiba band half-width in index units. <see cref="UnconstrainedRadius"/> (-1) = unconstrained (full matrix);
    /// 0 = diagonal only (Euclidean distance for equal lengths); greater than 0 = row i (of the longer sequence)
    /// allows columns within the radius of floor(i * (shorterLength - 1) / (longerLength - 1)).
    /// Cells outside the band are treated as +infinity.
    /// </param>
    /// <returns>DTW distance (non-negative), or double.NaN if either sequence contains NaN.</returns>
    /// <exception cref="ArgumentException">Either sequence is empty, or the radius is below <see cref="UnconstrainedRadius"/>.</exception>
    public static double Calculate(ReadOnlySpan<double> p, ReadOnlySpan<double> q, int sakoeChibaRadius = UnconstrainedRadius)
    {
        ValidateInputs(p.Length, q.Length, sakoeChibaRadius);

        for (int i = 0; i < p.Length; i++)
        {
            if (double.IsNaN(p[i])) return double.NaN;
        }
        for (int j = 0; j < q.Length; j++)
        {
            if (double.IsNaN(q[j])) return double.NaN;
        }

        return CalculateValidated(p, q, sakoeChibaRadius, CancellationToken.None);
    }

    /// <summary>DTW with an explicit logical matrix budget and request cancellation. Non-finite input returns NaN.</summary>
    public static double CalculateBounded(ReadOnlySpan<double> p, ReadOnlySpan<double> q, int sakoeChibaRadius, CancellationToken cancellationToken)
    {
        ValidateInputs(p.Length, q.Length, sakoeChibaRadius);
        MathBufferLimits.ValidateDtwMatrixBudget(p.Length, q.Length);
        cancellationToken.ThrowIfCancellationRequested();
        if (HasNonfinite(p) || HasNonfinite(q))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return double.NaN;
        }
        return CalculateValidated(p, q, sakoeChibaRadius, cancellationToken);
    }

    internal static bool HasNonfinite(ReadOnlySpan<double> values)
    {
        foreach (double value in values)
            if (!double.IsFinite(value)) return true;
        return false;
    }

    private static void ValidateInputs(int pLength, int qLength, int sakoeChibaRadius)
    {
        if (pLength == 0 || qLength == 0)
        {
            throw new ArgumentException("Input series must not be empty.");
        }

        if (sakoeChibaRadius < UnconstrainedRadius)
        {
            throw new ArgumentException(
                $"Sakoe-Chiba radius must be >= {UnconstrainedRadius} ({UnconstrainedRadius} = unconstrained).",
                nameof(sakoeChibaRadius));
        }
    }

    private static double CalculateValidated(ReadOnlySpan<double> p, ReadOnlySpan<double> q, int sakoeChibaRadius, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (p.Length == 1 && q.Length == 1)
        {
            return Math.Abs(p[0] - q[0]);
        }

        // Ensure q is the shorter sequence (M <= N) for O(min(N, M)) buffer allocation.
        return p.Length < q.Length
            ? CalculateInternal(q, p, sakoeChibaRadius, cancellationToken)
            : CalculateInternal(p, q, sakoeChibaRadius, cancellationToken);
    }

    private static double CalculateInternal(ReadOnlySpan<double> p, ReadOnlySpan<double> q, int radius, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int m = q.Length;

        if (m <= MathBufferLimits.StackAllocThreshold)
        {
            Span<double> prev = stackalloc double[m];
            Span<double> curr = stackalloc double[m];
            return ComputeCore(p, q, radius, prev, curr, cancellationToken);
        }

        double[] pool = LargeBufferPool<double>.Rent(m * 2);
        try
        {
            return ComputeCore(p, q, radius, pool.AsSpan(0, m), pool.AsSpan(m, m), cancellationToken);
        }
        finally
        {
            LargeBufferPool<double>.Return(pool);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double ComputeCore(
        ReadOnlySpan<double> p,
        ReadOnlySpan<double> q,
        int radius,
        Span<double> prev,
        Span<double> curr,
        CancellationToken cancellationToken)
    {
        int n = p.Length;
        int m = q.Length;
        bool banded = radius != UnconstrainedRadius;

        cancellationToken.ThrowIfCancellationRequested();
        // Base row: i = 0 (band center is column 0)
        double d0 = p[0] - q[0];
        prev[0] = d0 * d0;
        for (int j = 1; j < m; j++)
        {
            if (banded && j > radius)
            {
                prev[j] = double.PositiveInfinity;
                continue;
            }

            double d = p[0] - q[j];
            prev[j] = prev[j - 1] + d * d;
        }

        // Subsequent rows: i = 1 .. n-1 (n >= 2 here, so n - 1 > 0)
        for (int i = 1; i < n; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int jStart = 0;
            int jEnd = m - 1;
            if (banded)
            {
                int center = (int)((long)i * (m - 1) / (n - 1));
                jStart = Math.Max(0, center - radius);
                jEnd = Math.Min(m - 1, center + radius);
            }

            curr.Fill(double.PositiveInfinity);
            double pi = p[i];
            for (int j = jStart; j <= jEnd; j++)
            {
                double d = pi - q[j];
                double best = prev[j];
                if (j > 0)
                {
                    best = Math.Min(best, Math.Min(prev[j - 1], curr[j - 1]));
                }

                curr[j] = d * d + best;
            }

            curr.CopyTo(prev);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return Math.Sqrt(prev[m - 1]);
    }
}
