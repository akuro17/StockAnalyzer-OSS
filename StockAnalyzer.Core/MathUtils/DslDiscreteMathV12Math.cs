using System;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// Stage A v12 discrete-mathematics and graph kernels (<c>graph_mst_weight</c>,
/// <c>graph_mst_edges</c>, <c>graph_shortest_path</c>, <c>graph_components</c>,
/// <c>dm_ext_gcd</c>, <c>dm_crt</c>).
/// </summary>
public static class DslDiscreteMathV12Math
{
    /// <summary>
    /// Computes the total minimum spanning tree weight of a connected undirected weighted graph
    /// represented by a symmetric <c>n x n</c> non-negative adjacency matrix (<c>0</c> = no edge,
    /// <c>1 &lt;= n &lt;= 22</c>; non-negative diagonal self-loops are ignored).
    /// Returns <see cref="MathErrorCode.DomainError"/> if disconnected or invalid.
    /// </summary>
    public static MathResult<double> GraphMstWeight(
        scoped ReadOnlySpan<double> adjacency,
        int n,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxGraphNodes)
        {
            return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
        }

        if (n == 1)
        {
            if (adjacency.Length < 1)
            {
                return MathResult<double>.Fail(MathErrorCode.DimensionMismatch);
            }

            if (!double.IsFinite(adjacency[0]))
            {
                return MathResult<double>.Fail(MathErrorCode.NonFiniteResult);
            }

            if (adjacency[0] < 0.0)
            {
                return MathResult<double>.Fail(MathErrorCode.DomainError);
            }

            if (!budget.TryConsume(1))
            {
                return MathResult<double>.Fail(MathErrorCode.BudgetExceeded);
            }

            return MathResult<double>.Ok(0.0);
        }

        MathErrorCode err = RunKruskalMst(adjacency, n, Span<double>.Empty, out double totalWeight, ref budget);
        if (err != MathErrorCode.None)
        {
            return MathResult<double>.Fail(err);
        }

        return MathResult<double>.Ok(totalWeight);
    }

    /// <summary>
    /// Computes the deterministic minimum spanning tree edge list as a flat array of length
    /// <c>3 * (n - 1)</c> formatted as <c>[u0, v0, w0, u1, v1, w1, ...]</c> with <c>u &lt; v</c>,
    /// sorted by <c>(weight, u, v)</c>. Requires <c>2 &lt;= n &lt;= 22</c> and a connected graph
    /// (non-negative diagonal self-loops are ignored).
    /// </summary>
    public static MathErrorCode GraphMstEdges(
        scoped ReadOnlySpan<double> adjacency,
        int n,
        scoped Span<double> edgesOut,
        ref DslExecutionBudget budget)
    {
        if (n < 2 || n > DslV12MathLimits.MaxGraphNodes)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (edgesOut.Length < 3 * (n - 1))
        {
            return MathErrorCode.DimensionMismatch;
        }

        return RunKruskalMst(adjacency, n, edgesOut, out _, ref budget);
    }

    /// <summary>
    /// Computes single-source shortest-path distances from <paramref name="source"/> to all <paramref name="n"/>
    /// vertices via Dijkstra's algorithm on a non-negative <c>n x n</c> adjacency matrix
    /// (<c>0</c> = no edge for <c>i != j</c>, <c>1 &lt;= n &lt;= 22</c>).
    /// Unreachable vertices receive <c>-1.0</c>; <c>distancesOut[source] = 0.0</c>.
    /// </summary>
    public static MathErrorCode GraphShortestPath(
        scoped ReadOnlySpan<double> adjacency,
        int n,
        int source,
        scoped Span<double> distancesOut,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxGraphNodes)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = n * n;
        if (adjacency.Length < nn || distancesOut.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (source < 0 || source >= n)
        {
            return MathErrorCode.DomainError;
        }

        if (!DslV12MathLimits.TryValidateFinite(adjacency.Slice(0, nn)))
        {
            return MathErrorCode.NonFiniteResult;
        }

        for (int i = 0; i < nn; i++)
        {
            if (adjacency[i] < 0.0)
            {
                return MathErrorCode.DomainError;
            }
        }

        if (!budget.TryConsumeOps(nn))
        {
            return MathErrorCode.BudgetExceeded;
        }

        Span<double> dist = stackalloc double[n];
        Span<bool> visited = stackalloc bool[n];
        for (int i = 0; i < n; i++)
        {
            dist[i] = double.PositiveInfinity;
            visited[i] = false;
        }

        dist[source] = 0.0;

        for (int iter = 0; iter < n; iter++)
        {
            int u = -1;
            double best = double.PositiveInfinity;
            for (int i = 0; i < n; i++)
            {
                if (!visited[i] && dist[i] < best)
                {
                    best = dist[i];
                    u = i;
                }
            }

            if (u < 0)
            {
                break;
            }

            visited[u] = true;
            int rowOff = u * n;
            for (int v = 0; v < n; v++)
            {
                if (v == u || visited[v])
                {
                    continue;
                }

                double w = adjacency[rowOff + v];
                if (w > 0.0)
                {
                    double alt = best + w;
                    if (!double.IsFinite(alt))
                    {
                        return MathErrorCode.NonFiniteResult;
                    }

                    if (alt < dist[v])
                    {
                        dist[v] = alt;
                    }
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            double d = dist[i];
            if (double.IsPositiveInfinity(d))
            {
                distancesOut[i] = -1.0;
            }
            else if (!double.IsFinite(d))
            {
                return MathErrorCode.NonFiniteResult;
            }
            else
            {
                distancesOut[i] = d;
            }
        }

        return MathErrorCode.None;
    }

    /// <summary>
    /// Computes deterministic 0-based undirected connected component labels for a non-negative <c>n x n</c>
    /// adjacency matrix (<c>adj[i,j] &gt; 0 || adj[j,i] &gt; 0</c> denotes an undirected edge).
    /// Component IDs are assigned in ascending order of each component's smallest vertex index.
    /// </summary>
    public static MathErrorCode GraphComponents(
        scoped ReadOnlySpan<double> adjacency,
        int n,
        scoped Span<int> labelsOut,
        ref DslExecutionBudget budget)
    {
        if (n < 1 || n > DslV12MathLimits.MaxGraphNodes)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = n * n;
        if (adjacency.Length < nn || labelsOut.Length < n)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(adjacency.Slice(0, nn)))
        {
            return MathErrorCode.NonFiniteResult;
        }

        for (int i = 0; i < nn; i++)
        {
            if (adjacency[i] < 0.0)
            {
                return MathErrorCode.DomainError;
            }
        }

        if (!budget.TryConsumeOps(nn))
        {
            return MathErrorCode.BudgetExceeded;
        }

        for (int i = 0; i < n; i++)
        {
            labelsOut[i] = -1;
        }

        Span<int> queue = stackalloc int[n];
        int nextLabel = 0;

        for (int start = 0; start < n; start++)
        {
            if (labelsOut[start] >= 0)
            {
                continue;
            }

            int label = nextLabel++;
            int head = 0;
            int tail = 0;
            labelsOut[start] = label;
            queue[tail++] = start;

            while (head < tail)
            {
                int u = queue[head++];
                int uRow = u * n;
                for (int v = 0; v < n; v++)
                {
                    if (labelsOut[v] >= 0 || v == u)
                    {
                        continue;
                    }

                    if (adjacency[uRow + v] > 0.0 || adjacency[v * n + u] > 0.0)
                    {
                        labelsOut[v] = label;
                        queue[tail++] = v;
                    }
                }
            }
        }

        return MathErrorCode.None;
    }

    /// <summary>
    /// Computes the exact extended Euclidean algorithm (<c>a * x + b * y = g</c>, <c>g &gt;= 0</c>)
    /// using <see cref="Int128"/> arithmetic for 53-bit exact integers.
    /// For <c>(0, 0)</c>, returns <c>(g = 0, x = 0, y = 0)</c>.
    /// </summary>
    public static MathErrorCode DmExtGcd(
        decimal aRaw,
        decimal bRaw,
        out long g,
        out long x,
        out long y)
    {
        g = 0L;
        x = 0L;
        y = 0L;

        if (!DslV12MathLimits.TryReadInt53Exact(aRaw, out long a) ||
            !DslV12MathLimits.TryReadInt53Exact(bRaw, out long b))
        {
            return MathErrorCode.DomainError;
        }

        if (a == 0L && b == 0L)
        {
            return MathErrorCode.None;
        }

        ExtendedGcdInt128(a, b, out Int128 g128, out Int128 x128, out Int128 y128);
        if (g128 < 0)
        {
            g128 = -g128;
            x128 = -x128;
            y128 = -y128;
        }

        Int128 limit = DslV12MathLimits.MaxInt53Exact;
        if (g128 > limit || Int128.Abs(x128) > limit || Int128.Abs(y128) > limit)
        {
            return MathErrorCode.ArithmeticOverflow;
        }

        g = (long)g128;
        x = (long)x128;
        y = (long)y128;
        return MathErrorCode.None;
    }

    /// <summary>
    /// Solves the generalized Chinese Remainder Theorem system <c>x === remainders[i] (mod moduli[i])</c>
    /// using exact <see cref="Int128"/> arithmetic, returning canonical <c>0 &lt;= xOut &lt; modOut</c>
    /// where <c>modOut = lcm(moduli)</c>. Supports non-coprime consistent moduli.
    /// </summary>
    public static MathErrorCode DmCrt(
        scoped ReadOnlySpan<decimal> remainders,
        scoped ReadOnlySpan<decimal> moduli,
        out long xOut,
        out long modOut,
        ref DslExecutionBudget budget)
    {
        xOut = 0L;
        modOut = 0L;

        if (remainders.Length < 1)
        {
            return MathErrorCode.DomainError;
        }

        if (remainders.Length != moduli.Length)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!budget.TryConsumeOps(remainders.Length))
        {
            return MathErrorCode.BudgetExceeded;
        }

        Int128 limit = DslV12MathLimits.MaxInt53Exact;
        Int128 curR = 0;
        Int128 curM = 1;

        for (int i = 0; i < remainders.Length; i++)
        {
            if (!DslV12MathLimits.TryReadInt53Exact(remainders[i], out long rVal) ||
                !DslV12MathLimits.TryReadInt53Exact(moduli[i], out long mVal) ||
                mVal <= 0L)
            {
                return MathErrorCode.DomainError;
            }

            Int128 m = mVal;
            Int128 r = ((Int128)rVal % m + m) % m;

            ExtendedGcdInt128(curM, m, out Int128 g, out Int128 s, out _);
            Int128 diff = r - curR;
            if (diff % g != 0)
            {
                return MathErrorCode.DomainError;
            }

            Int128 mOverG = m / g;
            if (curM > limit / mOverG)
            {
                return MathErrorCode.ArithmeticOverflow;
            }

            Int128 nextM = curM * mOverG;
            Int128 step = ((diff / g) % mOverG + mOverG) % mOverG;
            Int128 sMod = (s % mOverG + mOverG) % mOverG;
            Int128 k = (step * sMod) % mOverG;
            curR = (curR + curM * k) % nextM;
            if (curR < 0)
            {
                curR += nextM;
            }

            curM = nextM;
        }

        if (curM > limit || curR > limit)
        {
            return MathErrorCode.ArithmeticOverflow;
        }

        xOut = (long)curR;
        modOut = (long)curM;
        return MathErrorCode.None;
    }

    private static MathErrorCode RunKruskalMst(
        scoped ReadOnlySpan<double> adjacency,
        int n,
        scoped Span<double> edgesOut,
        out double totalWeight,
        ref DslExecutionBudget budget)
    {
        totalWeight = 0.0;
        if (n < 2 || n > DslV12MathLimits.MaxGraphNodes)
        {
            return MathErrorCode.DimensionMismatch;
        }

        int nn = n * n;
        if (adjacency.Length < nn)
        {
            return MathErrorCode.DimensionMismatch;
        }

        if (!DslV12MathLimits.TryValidateFinite(adjacency.Slice(0, nn)))
        {
            return MathErrorCode.NonFiniteResult;
        }

        int maxEdges = (n * (n - 1)) / 2;
        Span<int> edgeU = stackalloc int[maxEdges];
        Span<int> edgeV = stackalloc int[maxEdges];
        Span<double> edgeW = stackalloc double[maxEdges];
        int edgeCount = 0;

        for (int i = 0; i < n; i++)
        {
            if (adjacency[i * n + i] < 0.0)
            {
                return MathErrorCode.DomainError;
            }

            for (int j = i + 1; j < n; j++)
            {
                double w1 = adjacency[i * n + j];
                double w2 = adjacency[j * n + i];
                if (w1 < 0.0 || w2 < 0.0)
                {
                    return MathErrorCode.DomainError;
                }

                double scale = Math.Max(1.0, Math.Max(w1, w2));
                if (Math.Abs(w1 - w2) > DslLinearAlgebraMath.SymmetryTolerance * scale)
                {
                    return MathErrorCode.DomainError;
                }

                double w = 0.5 * (w1 + w2);
                if (w > 0.0)
                {
                    edgeU[edgeCount] = i;
                    edgeV[edgeCount] = j;
                    edgeW[edgeCount] = w;
                    edgeCount++;
                }
            }
        }

        if (edgeCount < n - 1)
        {
            return MathErrorCode.DomainError;
        }

        if (!budget.TryConsumeOps((long)edgeCount * n))
        {
            return MathErrorCode.BudgetExceeded;
        }

        // Deterministic insertion sort by (weight, u, v); maxEdges <= 231
        for (int i = 1; i < edgeCount; i++)
        {
            int ku = edgeU[i];
            int kv = edgeV[i];
            double kw = edgeW[i];
            int j = i - 1;
            while (j >= 0 && IsEdgeGreater(edgeW[j], edgeU[j], edgeV[j], kw, ku, kv))
            {
                edgeU[j + 1] = edgeU[j];
                edgeV[j + 1] = edgeV[j];
                edgeW[j + 1] = edgeW[j];
                j--;
            }

            edgeU[j + 1] = ku;
            edgeV[j + 1] = kv;
            edgeW[j + 1] = kw;
        }

        Span<int> parent = stackalloc int[n];
        Span<int> rank = stackalloc int[n];
        for (int i = 0; i < n; i++)
        {
            parent[i] = i;
            rank[i] = 0;
        }

        bool writeEdges = !edgesOut.IsEmpty;
        int picked = 0;
        double sum = 0.0;
        for (int e = 0; e < edgeCount && picked < n - 1; e++)
        {
            int ru = FindRoot(parent, edgeU[e]);
            int rv = FindRoot(parent, edgeV[e]);
            if (ru == rv)
            {
                continue;
            }

            if (rank[ru] < rank[rv])
            {
                parent[ru] = rv;
            }
            else if (rank[ru] > rank[rv])
            {
                parent[rv] = ru;
            }
            else
            {
                parent[rv] = ru;
                rank[ru]++;
            }

            if (writeEdges)
            {
                int outOff = picked * 3;
                edgesOut[outOff] = edgeU[e];
                edgesOut[outOff + 1] = edgeV[e];
                edgesOut[outOff + 2] = edgeW[e];
            }

            sum += edgeW[e];
            picked++;
        }

        if (picked != n - 1)
        {
            return MathErrorCode.DomainError;
        }

        if (!double.IsFinite(sum))
        {
            return MathErrorCode.NonFiniteResult;
        }

        totalWeight = sum;
        return MathErrorCode.None;
    }

    private static bool IsEdgeGreater(double w1, int u1, int v1, double w2, int u2, int v2)
    {
        if (w1 != w2)
        {
            return w1 > w2;
        }

        if (u1 != u2)
        {
            return u1 > u2;
        }

        return v1 > v2;
    }

    private static int FindRoot(Span<int> parent, int x)
    {
        while (parent[x] != x)
        {
            parent[x] = parent[parent[x]];
            x = parent[x];
        }

        return x;
    }

    private static void ExtendedGcdInt128(Int128 a, Int128 b, out Int128 g, out Int128 x, out Int128 y)
    {
        Int128 oldR = a;
        Int128 r = b;
        Int128 oldS = 1;
        Int128 s = 0;
        Int128 oldT = 0;
        Int128 t = 1;

        while (r != 0)
        {
            Int128 q = oldR / r;
            Int128 nextR = oldR - q * r;
            oldR = r;
            r = nextR;

            Int128 nextS = oldS - q * s;
            oldS = s;
            s = nextS;

            Int128 nextT = oldT - q * t;
            oldT = t;
            t = nextT;
        }

        g = oldR;
        x = oldS;
        y = oldT;
    }
}
