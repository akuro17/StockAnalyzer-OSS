using System;
using System.Buffers;
using System.Threading;

namespace StockAnalyzer.Core.MathUtils;

/// <summary>
/// A robust straight line <c>y = Intercept + Slope * i</c> fitted to a window (<c>i</c> = 0-based offset in the window, <c>0</c> = the oldest bar).
/// <see cref="FittedLast"/> is the line at the newest bar (<c>W - 1</c>); <see cref="ResidualSigma"/> is <c>MadToSigma * median(|e_i - median(e)|)</c> of the residuals <c>e_i = y_i - Intercept - Slope * i</c>.
/// All values are in the unit of the input (price per bar for <see cref="Slope"/>).
/// </summary>
public readonly record struct RobustLine(decimal Slope, decimal Intercept, decimal FittedLast, decimal ResidualSigma);

/// <summary>
/// Theil-Sen and Siegel repeated-median straight-line fits of a window of <see cref="decimal"/> prices (owner decision U-2 = A: price-native statistics lose no precision).
/// <list type="bullet">
/// <item>Theil-Sen: the slope is the median (type 7, so the mean of the two middle values for an even count) of all <c>W (W - 1) / 2</c> pair slopes <c>(y_j - y_i) / (j - i)</c>, <c>i &lt; j</c>.</item>
/// <item>Siegel: <c>m_i = median_{j != i}</c> of the slopes through bar <c>i</c>, slope <c>m = median_i(m_i)</c>.</item>
/// <item>Both: <c>Intercept = median_i(y_i - m i)</c> (the line value at window offset 0, owner decision U-13 = A), <c>FittedLast = Intercept + m (W - 1)</c>.</item>
/// </list>
/// Cost O(W^2) per window: this is why every caller has a measured upper bound for the window (plan task T7): <see cref="MaxWindowLength"/> (the <see cref="TryFit(ReadOnlySpan{decimal}, bool, Span{decimal}, out RobustLine)"/> default, the MCP <c>trendBars</c>, the DSL functions, the flag rails), <c>IndicatorDefaultConstants.TheilSenMaxPeriod</c> (the indicator, every bar of a series is fitted) and <see cref="HardMaxWindowLength"/> (the overload that takes its own limit, one window at a time).
/// Specification: docs/indicators_formulas.md, records indicators_formulas_0594 (subject RobustRegressionMath) and indicators_formulas_0604 (Theil-Sen regression).
/// </summary>
public static class RobustRegressionMath
{
    /// <summary>Shortest window of a line: two points.</summary>
    public const int MinWindowLength = 2;

    /// <summary>
    /// The window limit of <see cref="TryFit(ReadOnlySpan{decimal}, bool, Span{decimal}, out RobustLine)"/> and <see cref="TryTheilSenSlope"/>: the <c>trendBars</c> of the MCP <c>robustTrendSlope</c>
    /// (<c>SeriesSummaryStatistics.MaxRobustTrendBars</c>), the DSL robust functions and the flag rails take this one value. The TheilSenRegression indicator has its own larger bound
    /// (<c>IndicatorDefaultConstants.TheilSenMaxPeriod</c>, 2026-11-27) and passes it to the overload. The pair-slope cost is quadratic; 5,000 bars of a window of 30 calculate in 318 ms (Theil-Sen) and
    /// 382 ms (Siegel) in Release and in 334 / 675 ms in Debug, while 40 already needs 1,097 ms in Debug (Siegel). Owner decision 2026-11-17 (no candidate of the plan's {250, 120, 60} met the
    /// 1,000 ms rule in both modes; probe table in the step log of the plan).
    /// </summary>
    public const int MaxWindowLength = 30;

    /// <summary>
    /// The hard cap of the overload of <see cref="TryFit(ReadOnlySpan{decimal}, bool, Span{decimal}, int, out RobustLine)"/> that takes its own largest window: a call that asks for more is a programming error.
    /// It is for a caller that fits ONE window at a time (the Robust Regression Trend drawing tool); callers that fit every bar of a series keep <see cref="MaxWindowLength"/>.
    /// Measured 2026-11-27 (one fit, Debug / Release, median of runs): a window of 500 takes 16 / 9 ms (Theil-Sen) and 30 / 19 ms (Siegel) and needs 1.9 MB of scratch memory (Theil-Sen; Siegel 31 KB),
    /// 1,000 takes 53 / 35 ms and 96 / 67 ms with 7.7 MB; the time stays under the 100 ms rule up to 1,000 but the quadratic scratch of Theil-Sen reaches the large object heap at 500 and is 8 MB at 1,000,
    /// so the owner limit is 500 (probe table in the step log of the drawing tool follow-up).
    /// </summary>
    public const int HardMaxWindowLength = 500;

    /// <summary>Number of pair slopes of a window, <c>W (W - 1) / 2</c>.</summary>
    public static int PairCount(int windowLength) => (int)((long)windowLength * (windowLength - 1) / 2);

    /// <summary>Elements of <see cref="decimal"/> scratch memory <see cref="TryFit"/> needs for a window of <paramref name="windowLength"/> values.</summary>
    public static int ScratchLength(int windowLength, bool siegel) =>
        (siegel ? (2 * windowLength) - 1 : PairCount(windowLength)) + (2 * windowLength);

    /// <summary>
    /// Fits the line. False when the window is shorter than <see cref="MinWindowLength"/>, longer than <see cref="MaxWindowLength"/>, <paramref name="scratch"/> is shorter than
    /// <see cref="ScratchLength"/>, or a decimal operation overflows. Allocates nothing.
    /// </summary>
    public static bool TryFit(ReadOnlySpan<decimal> window, bool siegel, Span<decimal> scratch, out RobustLine line)
        => TryFitCore(window, siegel, scratch, MaxWindowLength, out line);

    /// <summary>
    /// <see cref="TryFit(ReadOnlySpan{decimal}, bool, Span{decimal}, out RobustLine)"/> with its own largest window. Fits the same line by the same code; only the limit differs: False when the window is longer than
    /// <paramref name="maxWindowLength"/> (data dependent, like the other refusals). <paramref name="scratch"/> may be longer than <see cref="ScratchLength"/> and its content is irrelevant (every element is written before it is read).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWindowLength"/> is below <see cref="MinWindowLength"/> or above <see cref="HardMaxWindowLength"/> (a call error, so no scratch of that size is ever asked for).</exception>
    public static bool TryFit(ReadOnlySpan<decimal> window, bool siegel, Span<decimal> scratch, int maxWindowLength, out RobustLine line)
    {
        if (maxWindowLength < MinWindowLength || maxWindowLength > HardMaxWindowLength)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWindowLength), maxWindowLength, $"The largest window must be {MinWindowLength}..{HardMaxWindowLength}.");
        }

        return TryFitCore(window, siegel, scratch, maxWindowLength, out line);
    }

    private static bool TryFitCore(ReadOnlySpan<decimal> window, bool siegel, Span<decimal> scratch, int maxWindowLength, out RobustLine line)
    {
        line = default;
        int w = window.Length;
        if (w < MinWindowLength || w > maxWindowLength || scratch.Length < ScratchLength(w, siegel))
        {
            return false;
        }

        try
        {
            decimal slope;
            int slopeBufferLength = siegel ? (2 * w) - 1 : PairCount(w);
            if (siegel)
            {
                Span<decimal> row = scratch.Slice(0, w - 1);
                Span<decimal> perBar = scratch.Slice(w - 1, w);
                for (int i = 0; i < w; i++)
                {
                    int count = 0;
                    for (int j = 0; j < w; j++)
                    {
                        if (j != i)
                        {
                            row[count++] = PairSlope(window, i, j);
                        }
                    }

                    perBar[i] = OrderStatisticsMath.Median(row) ?? throw new OverflowException();
                }

                slope = OrderStatisticsMath.Median(perBar) ?? throw new OverflowException();
            }
            else
            {
                Span<decimal> slopes = scratch.Slice(0, slopeBufferLength);
                int count = 0;
                for (int i = 0; i < w - 1; i++)
                {
                    for (int j = i + 1; j < w; j++)
                    {
                        slopes[count++] = (window[j] - window[i]) / (j - i);
                    }
                }

                slope = OrderStatisticsMath.Median(slopes) ?? throw new OverflowException();
            }

            Span<decimal> work = scratch.Slice(slopeBufferLength, w);
            Span<decimal> madScratch = scratch.Slice(slopeBufferLength + w, w);
            for (int i = 0; i < w; i++)
            {
                work[i] = window[i] - (slope * i);
            }

            decimal intercept = OrderStatisticsMath.Median(work) ?? throw new OverflowException();
            for (int i = 0; i < w; i++)
            {
                work[i] = window[i] - (intercept + (slope * i));
            }

            decimal mad = OrderStatisticsMath.MedianAbsoluteDeviation(work, madScratch) ?? throw new OverflowException();
            line = new RobustLine(slope, intercept, intercept + (slope * (w - 1)), OrderStatisticsMath.MadToSigmaDecimal * mad);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    /// Theil-Sen slope of points at strictly increasing integer positions <paramref name="offsets"/> (a window with gaps: a missing bar leaves a gap on the position axis):
    /// the type 7 median of the pair slopes <c>(v_j - v_i) / (x_j - x_i)</c>. For positions 0, 1, 2, ... this is the slope <see cref="TryFit"/> finds. Used by the MCP series summary
    /// (<c>robustTrendSlope</c>). False when fewer than <see cref="MinWindowLength"/> or more than <see cref="MaxWindowLength"/> points, the lengths differ, the positions do not increase,
    /// <paramref name="scratch"/> holds fewer than <see cref="PairCount"/> elements, or a decimal operation overflows. Allocates nothing.
    /// </summary>
    public static bool TryTheilSenSlope(ReadOnlySpan<int> offsets, ReadOnlySpan<decimal> values, Span<decimal> scratch, out decimal slope)
    {
        slope = default;
        int n = values.Length;
        if (offsets.Length != n || n < MinWindowLength || n > MaxWindowLength || scratch.Length < PairCount(n))
        {
            return false;
        }

        try
        {
            int count = 0;
            for (int i = 0; i < n - 1; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    if (offsets[j] <= offsets[i])
                    {
                        return false;
                    }

                    scratch[count++] = (values[j] - values[i]) / (offsets[j] - offsets[i]);
                }
            }

            if (OrderStatisticsMath.Median(scratch.Slice(0, count)) is not { } median)
            {
                return false;
            }

            slope = median;
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static decimal PairSlope(ReadOnlySpan<decimal> window, int i, int j) =>
        i < j ? (window[j] - window[i]) / (j - i) : (window[i] - window[j]) / (i - j);

    private const int ScalableSmallWindowCutoff = 32;
    private const int ScalableSmallCandidateThreshold = 512;
    private const int ScalableExpandedCandidateThreshold = 65_536;
    private const int ScalableMaxBinaryIterations = 128;

    /// <summary>
    /// Scalable O(K * W log W)-time (K &lt;= 128 bounded binary iterations), O(W)-memory exact <see cref="decimal"/> Theil-Sen regression line fit
    /// for arbitrarily large windows without quadratic scratch allocation.
    /// Produces mathematically exact <see cref="decimal"/> median-of-pair-slopes results matching
    /// <see cref="TryFit(ReadOnlySpan{decimal}, bool, Span{decimal}, int, out RobustLine)"/> while honoring <paramref name="cancellationToken"/>.
    /// </summary>
    public static bool TryFitScalableTheilSen(
        ReadOnlySpan<decimal> window,
        out RobustLine line,
        int? maxWindowLength = null,
        CancellationToken cancellationToken = default)
    {
        line = default;
        cancellationToken.ThrowIfCancellationRequested();

        int w = window.Length;
        if (w < MinWindowLength || (maxWindowLength.HasValue && w > maxWindowLength.Value))
        {
            return false;
        }

        if (!TryComputeScalableTheilSenSlopeCore(ReadOnlySpan<int>.Empty, window, out decimal slope, cancellationToken))
        {
            return false;
        }

        decimal[] workArray = ArrayPool<decimal>.Shared.Rent(w);
        decimal[] madArray = ArrayPool<decimal>.Shared.Rent(w);
        try
        {
            Span<decimal> work = workArray.AsSpan(0, w);
            Span<decimal> madScratch = madArray.AsSpan(0, w);
            for (int i = 0; i < w; i++)
            {
                work[i] = window[i] - (slope * i);
            }

            decimal intercept = OrderStatisticsMath.Median(work) ?? throw new OverflowException();
            for (int i = 0; i < w; i++)
            {
                work[i] = window[i] - (intercept + (slope * i));
            }

            decimal mad = OrderStatisticsMath.MedianAbsoluteDeviation(work, madScratch) ?? throw new OverflowException();
            line = new RobustLine(slope, intercept, intercept + (slope * (w - 1)), OrderStatisticsMath.MadToSigmaDecimal * mad);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
        finally
        {
            ArrayPool<decimal>.Shared.Return(madArray);
            ArrayPool<decimal>.Shared.Return(workArray);
        }
    }

    /// <summary>
    /// Scalable O(K * N log N)-time (K &lt;= 128 bounded binary iterations), O(N)-memory exact <see cref="decimal"/> Theil-Sen slope estimator
    /// over strictly increasing integer <paramref name="offsets"/>.
    /// </summary>
    public static bool TryTheilSenSlopeScalable(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        out decimal slope,
        int? maxWindowLength = null,
        CancellationToken cancellationToken = default)
    {
        slope = default;
        cancellationToken.ThrowIfCancellationRequested();

        int n = values.Length;
        if (offsets.Length != n || n < MinWindowLength || (maxWindowLength.HasValue && n > maxWindowLength.Value))
        {
            return false;
        }

        for (int i = 1; i < n; i++)
        {
            if (offsets[i] <= offsets[i - 1])
            {
                return false;
            }
        }

        return TryComputeScalableTheilSenSlopeCore(offsets, values, out slope, cancellationToken);
    }

    private static bool TryComputeScalableTheilSenSlopeCore(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        out decimal slope,
        CancellationToken cancellationToken)
    {
        slope = default;
        int n = values.Length;
        bool useOffsets = !offsets.IsEmpty;

        try
        {
            // Small windows resolve directly via bounded pool scratch (<= 496 pair slopes) for zero rounding ambiguity.
            if (n <= ScalableSmallWindowCutoff)
            {
                int smallPairs = PairCount(n);
                decimal[] directRented = ArrayPool<decimal>.Shared.Rent(smallPairs);
                try
                {
                    Span<decimal> slopes = directRented.AsSpan(0, smallPairs);
                    int idx = 0;
                    for (int i = 0; i < n - 1; i++)
                    {
                        for (int j = i + 1; j < n; j++)
                        {
                            long dx = useOffsets ? (long)offsets[j] - offsets[i] : j - i;
                            slopes[idx++] = (values[j] - values[i]) / dx;
                        }
                    }

                    if (OrderStatisticsMath.Median(slopes) is not { } directMedian)
                    {
                        return false;
                    }

                    slope = directMedian;
                    return true;
                }
                finally
                {
                    ArrayPool<decimal>.Shared.Return(directRented);
                }
            }

            // Convex hull property: every pair slope (y_j - y_i)/(x_j - x_i) lies inside [min consecutive slope, max consecutive slope].
            decimal sLo = decimal.MaxValue;
            decimal sHi = decimal.MinValue;
            for (int i = 0; i < n - 1; i++)
            {
                long dx = useOffsets ? (long)offsets[i + 1] - offsets[i] : 1L;
                decimal localSlope = (values[i + 1] - values[i]) / dx;
                if (localSlope < sLo) sLo = localSlope;
                if (localSlope > sHi) sHi = localSlope;
            }

            if (sLo == sHi)
            {
                slope = sLo;
                return true;
            }

            long totalPairs = (long)n * (n - 1) / 2;
            long k1 = (totalPairs & 1L) == 1L ? totalPairs / 2 : (totalPairs / 2) - 1;
            long k2 = (totalPairs & 1L) == 1L ? k1 : totalPairs / 2;

            decimal[] bBuf = ArrayPool<decimal>.Shared.Rent(n);
            decimal[] bTmp = ArrayPool<decimal>.Shared.Rent(n);
            int[] ordA = ArrayPool<int>.Shared.Rent(n);
            int[] ordB = ArrayPool<int>.Shared.Rent(n);
            decimal[] candSlopes = ArrayPool<decimal>.Shared.Rent(ScalableSmallCandidateThreshold);

            try
            {
                if (!TryFindSlopeByRank(
                    offsets, values, useOffsets, n, k1, totalPairs, sLo, sHi,
                    bBuf.AsSpan(0, n), bTmp.AsSpan(0, n), ordA.AsSpan(0, n), ordB.AsSpan(0, n),
                    candSlopes, cancellationToken, out decimal q1))
                {
                    return false;
                }

                if (k1 == k2)
                {
                    slope = q1;
                    return true;
                }

                if (!TryFindSlopeByRank(
                    offsets, values, useOffsets, n, k2, totalPairs, q1, sHi,
                    bBuf.AsSpan(0, n), bTmp.AsSpan(0, n), ordA.AsSpan(0, n), ordB.AsSpan(0, n),
                    candSlopes, cancellationToken, out decimal q2))
                {
                    return false;
                }

                slope = (0.5m * q1) + (0.5m * q2);
                return true;
            }
            finally
            {
                ArrayPool<decimal>.Shared.Return(candSlopes);
                ArrayPool<int>.Shared.Return(ordB);
                ArrayPool<int>.Shared.Return(ordA);
                ArrayPool<decimal>.Shared.Return(bTmp);
                ArrayPool<decimal>.Shared.Return(bBuf);
            }
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    private static bool TryFindSlopeByRank(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        long targetRank,
        long totalPairs,
        decimal initialLo,
        decimal initialHi,
        Span<decimal> bBuf,
        Span<decimal> bTmp,
        Span<int> ordA,
        Span<int> ordB,
        decimal[] candSlopes,
        CancellationToken cancellationToken,
        out decimal resolvedSlope)
    {
        decimal lo = initialLo;
        decimal hi = initialHi;
        long ltLo = 0;
        long leHi = totalPairs;

        for (int iter = 0; iter < ScalableMaxBinaryIterations; iter++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Only check narrow-bracket candidate enumeration once binary search narrows active pairs to <= 512.
            if (leHi - ltLo <= ScalableSmallCandidateThreshold)
            {
                decimal guard = ComputeDecimalGuardMargin(lo, hi);
                decimal wideLo = lo > decimal.MinValue + guard ? lo - guard : lo;
                decimal wideHi = hi < decimal.MaxValue - guard ? hi + guard : hi;
                CountSlopesAt(offsets, values, useOffsets, n, wideLo, bBuf, bTmp, out long ltWideLo, out _);
                CountSlopesAt(offsets, values, useOffsets, n, wideHi, bBuf, bTmp, out _, out long leWideHi);
                long spanCount = leWideHi - ltWideLo;
                if (spanCount > 0 && spanCount <= ScalableSmallCandidateThreshold && ltWideLo <= targetRank && targetRank < leWideHi)
                {
                    if (TryResolveFromCandidateBand(offsets, values, useOffsets, n, targetRank, wideLo, wideHi, bBuf, ordA, ordB, candSlopes, cancellationToken, out resolvedSlope))
                    {
                        return true;
                    }
                }
            }

            decimal mid = lo + ((hi - lo) / 2m);
            if (mid == lo || mid == hi)
            {
                break;
            }

            CountSlopesAt(offsets, values, useOffsets, n, mid, bBuf, bTmp, out long ltMid, out long leMid);

            if (ltMid <= targetRank && targetRank < leMid)
            {
                return TryResolveTieOrConvergedBand(
                    offsets, values, useOffsets, n, targetRank, mid, mid, hasExactMid: true,
                    bBuf, bTmp, ordA, ordB, candSlopes, cancellationToken, out resolvedSlope);
            }

            if (targetRank < ltMid)
            {
                hi = mid;
                leHi = ltMid;
            }
            else
            {
                lo = mid;
                ltLo = leMid;
            }
        }

        return TryResolveTieOrConvergedBand(
            offsets, values, useOffsets, n, targetRank, lo, hi, hasExactMid: false,
            bBuf, bTmp, ordA, ordB, candSlopes, cancellationToken, out resolvedSlope);
    }

    private static bool TryResolveTieOrConvergedBand(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        long targetRank,
        decimal lo,
        decimal hi,
        bool hasExactMid,
        Span<decimal> bBuf,
        Span<decimal> bTmp,
        Span<int> ordA,
        Span<int> ordB,
        decimal[] candSlopes,
        CancellationToken cancellationToken,
        out decimal resolvedSlope)
    {
        // Case A: exact intercept tie landed on mid; extract true member pair slope from equal run in b(mid).
        if (hasExactMid && TryResolveExactTieAtMid(
            offsets, values, useOffsets, n, targetRank, lo, bBuf, bTmp, ordA, ordB, candSlopes, cancellationToken, out resolvedSlope))
        {
            return true;
        }

        decimal guard = ComputeDecimalGuardMargin(lo, hi);
        decimal wideLo = lo > decimal.MinValue + guard ? lo - guard : lo;
        decimal wideHi = hi < decimal.MaxValue - guard ? hi + guard : hi;

        CountSlopesAt(offsets, values, useOffsets, n, wideLo, bBuf, bTmp, out long ltWideLo, out _);
        CountSlopesAt(offsets, values, useOffsets, n, wideHi, bBuf, bTmp, out _, out long leWideHi);
        long spanCount = leWideHi - ltWideLo;

        if (spanCount <= ScalableSmallCandidateThreshold
            && TryResolveFromCandidateBand(offsets, values, useOffsets, n, targetRank, wideLo, wideHi, bBuf, ordA, ordB, candSlopes, cancellationToken, out resolvedSlope))
        {
            return true;
        }

        // Case B1: expand candidate buffer up to 65,536 elements via pooled memory returned strictly in finally.
        if (spanCount <= ScalableExpandedCandidateThreshold)
        {
            decimal[] expandedCand = ArrayPool<decimal>.Shared.Rent(ScalableExpandedCandidateThreshold);
            try
            {
                if (TryResolveFromCandidateBand(offsets, values, useOffsets, n, targetRank, wideLo, wideHi, bBuf, ordA, ordB, expandedCand, cancellationToken, out resolvedSlope))
                {
                    return true;
                }
            }
            finally
            {
                ArrayPool<decimal>.Shared.Return(expandedCand);
            }
        }

        // Case B2: > 65,536 pairs inside [wideLo, wideHi]; distinguish uniform identical tie vs dense distinct cluster.
        return TryResolveUniformOversizeTie(
            offsets, values, useOffsets, n, targetRank, wideLo, wideHi, bBuf, bTmp, ordA, ordB, candSlopes, cancellationToken, out resolvedSlope);
    }

    private static bool TryResolveExactTieAtMid(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        long targetRank,
        decimal midSlope,
        Span<decimal> bBuf,
        Span<decimal> bTmp,
        Span<int> ordA,
        Span<int> ordB,
        decimal[] candSlopes,
        CancellationToken cancellationToken,
        out decimal exactSlope)
    {
        exactSlope = default;
        long origin = useOffsets ? offsets[0] : 0L;
        for (int i = 0; i < n; i++)
        {
            long x = useOffsets ? (long)offsets[i] - origin : i;
            bBuf[i] = values[i] - (midSlope * x);
            ordA[i] = i;
        }

        SortIndicesByIntercept(ordA, bBuf, ordB, n, out _);

        int collected = 0;
        for (int p = 0; p < n - 1 && collected < candSlopes.Length; p++)
        {
            if (bBuf[ordA[p]] == bBuf[ordA[p + 1]])
            {
                int a = ordA[p];
                int b = ordA[p + 1];
                int i = Math.Min(a, b);
                int j = Math.Max(a, b);
                long dx = useOffsets ? (long)offsets[j] - offsets[i] : j - i;
                decimal sTie = (values[j] - values[i]) / dx;
                if (collected == 0 || sTie != candSlopes[collected - 1])
                {
                    candSlopes[collected++] = sTie;
                }
            }
        }

        for (int idx = 0; idx < collected; idx++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            decimal candidate = candSlopes[idx];
            CountSlopesAt(offsets, values, useOffsets, n, candidate, bBuf, bTmp, out long ltExact, out long leExact);
            if (ltExact <= targetRank && targetRank < leExact)
            {
                exactSlope = candidate;
                return true;
            }
        }

        return false;
    }

    private static bool TryResolveUniformOversizeTie(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        long targetRank,
        decimal wideLo,
        decimal wideHi,
        Span<decimal> bBuf,
        Span<decimal> bTmp,
        Span<int> ordA,
        Span<int> ordB,
        decimal[] candSlopes,
        CancellationToken cancellationToken,
        out decimal exactSlope)
    {
        exactSlope = default;
        int sampleCount = CollectCrossingSlopeSamples(
            offsets, values, useOffsets, n, wideLo, wideHi, bBuf, ordA, ordB, candSlopes, cancellationToken);
        if (sampleCount <= 0)
        {
            return false;
        }

        decimal sFirst = candSlopes[0];
        CountSlopesAt(offsets, values, useOffsets, n, sFirst, bBuf, bTmp, out long ltFirst, out long leFirst);
        if (ltFirst <= targetRank && targetRank < leFirst)
        {
            exactSlope = sFirst;
            return true;
        }

        // Boyer-Moore majority check in case the first crossing pair happened to be a non-tie neighbor in [wideLo, wideHi].
        decimal majority = sFirst;
        int votes = 0;
        for (int i = 0; i < sampleCount; i++)
        {
            if (votes == 0)
            {
                majority = candSlopes[i];
                votes = 1;
            }
            else if (candSlopes[i] == majority)
            {
                votes++;
            }
            else
            {
                votes--;
            }
        }

        if (majority != sFirst)
        {
            CountSlopesAt(offsets, values, useOffsets, n, majority, bBuf, bTmp, out long ltMaj, out long leMaj);
            if (ltMaj <= targetRank && targetRank < leMaj)
            {
                exactSlope = majority;
                return true;
            }
        }

        return false;
    }

    private static decimal ComputeDecimalGuardMargin(decimal lo, decimal hi)
    {
        decimal scale = Math.Max(Math.Abs(lo), Math.Abs(hi));
        return Math.Max(1e-24m, scale * 1e-23m);
    }

    /// <summary>
    /// Counts how many pair slopes (y_j - y_i)/(x_j - x_i) (i &lt; j) are strictly below <paramref name="trialSlope"/>
    /// (<paramref name="ltCount"/>) and less-than-or-equal (<paramref name="leCount"/>) in O(N log N) time
    /// using b_t = y_t - s * x_t without division.
    /// </summary>
    private static void CountSlopesAt(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        decimal trialSlope,
        Span<decimal> b,
        Span<decimal> tmp,
        out long ltCount,
        out long leCount)
    {
        long origin = useOffsets ? offsets[0] : 0L;
        for (int i = 0; i < n; i++)
        {
            long x = useOffsets ? (long)offsets[i] - origin : i;
            b[i] = values[i] - (trialSlope * x);
        }

        ltCount = 0;
        for (int width = 1; width < n; width <<= 1)
        {
            for (int left = 0; left < n; left += 2 * width)
            {
                int mid = Math.Min(left + width, n);
                int right = Math.Min(left + (2 * width), n);
                if (mid >= right)
                {
                    for (int t = left; t < n; t++)
                    {
                        tmp[t] = b[t];
                    }
                    continue;
                }

                int l = left;
                int r = mid;
                int outIdx = left;
                while (l < mid && r < right)
                {
                    // Take left when b[l] <= b[r] so equal intercepts do not count as strict inversions.
                    if (b[l] <= b[r])
                    {
                        tmp[outIdx++] = b[l++];
                    }
                    else
                    {
                        ltCount += mid - l;
                        tmp[outIdx++] = b[r++];
                    }
                }

                while (l < mid) tmp[outIdx++] = b[l++];
                while (r < right) tmp[outIdx++] = b[r++];
            }

            tmp.Slice(0, n).CopyTo(b.Slice(0, n));
        }

        // Exact equal runs in sorted b correspond 1-to-1 to exact ties b_i == b_j.
        long eqCount = 0;
        int runStart = 0;
        while (runStart < n)
        {
            int runEnd = runStart + 1;
            while (runEnd < n && b[runEnd] == b[runStart])
            {
                runEnd++;
            }
            long runLen = runEnd - runStart;
            if (runLen > 1)
            {
                eqCount += runLen * (runLen - 1) / 2;
            }
            runStart = runEnd;
        }

        leCount = ltCount + eqCount;
    }

    /// <summary>
    /// Enumerates exact oracle slopes inside [bandLo, bandHi] when at most <see cref="ScalableSmallCandidateThreshold"/>
    /// inverted pairs separate the intercept orders at <paramref name="bandLo"/> and <paramref name="bandHi"/>.
    /// </summary>
    private static bool TryResolveFromCandidateBand(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        long targetRank,
        decimal bandLo,
        decimal bandHi,
        Span<decimal> bBuf,
        Span<int> orderLo,
        Span<int> tmpOrd,
        decimal[] candSlopes,
        CancellationToken cancellationToken,
        out decimal exactSlope)
    {
        exactSlope = default;

        long origin = useOffsets ? offsets[0] : 0L;

        // 1. Order indices descending-invariant ascending by b(bandLo) = y_i - bandLo * x_i,
        //    and count pairs strictly below bandLo precisely using the SAME MergeSort ordering.
        for (int i = 0; i < n; i++)
        {
            long x = useOffsets ? (long)offsets[i] - origin : i;
            bBuf[i] = values[i] - (bandLo * x);
            orderLo[i] = i;
        }

        // Sort orderLo stably by (bBuf[idx], idx) so later merges count exact pairs where s_ij in (bandLo, bandHi].
        SortIndicesByIntercept(orderLo, bBuf, tmpOrd, n, out long pairsStrictlyBelowBandLo);

        // If bandLo already overshot targetRank due to widening guard, fail softly so caller falls back cleanly.
        if (targetRank < pairsStrictlyBelowBandLo)
        {
            return false;
        }

        // 2. Evaluate b(bandHi) for indices ordered by orderLo:
        //    Any pair (a < b in orderLo) that swaps order under b(bandHi) satisfies (b[right] < b[left] at bandHi)
        //    AND (b[left] <= b[right] at bandLo), meaning its slope lies in [bandLo, bandHi]!
        for (int p = 0; p < n; p++)
        {
            int idx = orderLo[p];
            long x = useOffsets ? (long)offsets[idx] - origin : idx;
            bBuf[idx] = values[idx] - (bandHi * x);
        }

        int candCount = 0;
        long totalBelowBandLoAdjusted = pairsStrictlyBelowBandLo;
        // Count and collect pairs that cross between bandLo-order and bandHi-order via merge sort of orderLo by b(bandHi).
        for (int width = 1; width < n; width <<= 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int left = 0; left < n; left += 2 * width)
            {
                int mid = Math.Min(left + width, n);
                int right = Math.Min(left + (2 * width), n);
                if (mid >= right)
                {
                    for (int t = left; t < n; t++) tmpOrd[t] = orderLo[t];
                    continue;
                }

                int l = left;
                int r = mid;
                int outIdx = left;
                while (l < mid && r < right)
                {
                    int leftIdx = orderLo[l];
                    int rightIdx = orderLo[r];
                    if (bBuf[leftIdx] <= bBuf[rightIdx])
                    {
                        tmpOrd[outIdx++] = orderLo[l++];
                    }
                    else
                    {
                        // rightIdx crossed ahead of all elements remaining in [l .. mid - 1]
                        for (int m = l; m < mid; m++)
                        {
                            int a = orderLo[m];
                            int b = rightIdx;
                            int i = Math.Min(a, b);
                            int j = Math.Max(a, b);
                            long dx = useOffsets ? (long)offsets[j] - offsets[i] : j - i;
                            decimal pairS = (values[j] - values[i]) / dx;
                            if (pairS < bandLo)
                            {
                                // Boundary pair actually strictly below bandLo in exact decimal division
                                totalBelowBandLoAdjusted++;
                            }
                            else
                            {
                                if (candCount >= candSlopes.Length)
                                {
                                    return false;
                                }
                                candSlopes[candCount++] = pairS;
                            }
                        }
                        tmpOrd[outIdx++] = orderLo[r++];
                    }
                }

                while (l < mid) tmpOrd[outIdx++] = orderLo[l++];
                while (r < right) tmpOrd[outIdx++] = orderLo[r++];
            }
            tmpOrd.Slice(0, n).CopyTo(orderLo.Slice(0, n));
        }

        long localRank = targetRank - totalBelowBandLoAdjusted;
        if (localRank < 0 || localRank >= candCount)
        {
            return false;
        }

        Array.Sort(candSlopes, 0, candCount);
        exactSlope = candSlopes[(int)localRank];
        return true;
    }

    private static int CollectCrossingSlopeSamples(
        ReadOnlySpan<int> offsets,
        ReadOnlySpan<decimal> values,
        bool useOffsets,
        int n,
        decimal bandLo,
        decimal bandHi,
        Span<decimal> bBuf,
        Span<int> orderLo,
        Span<int> tmpOrd,
        decimal[] sampleBuffer,
        CancellationToken cancellationToken)
    {
        long origin = useOffsets ? offsets[0] : 0L;
        for (int i = 0; i < n; i++)
        {
            long x = useOffsets ? (long)offsets[i] - origin : i;
            bBuf[i] = values[i] - (bandLo * x);
            orderLo[i] = i;
        }

        SortIndicesByIntercept(orderLo, bBuf, tmpOrd, n, out _);

        for (int p = 0; p < n; p++)
        {
            int idx = orderLo[p];
            long x = useOffsets ? (long)offsets[idx] - origin : idx;
            bBuf[idx] = values[idx] - (bandHi * x);
        }

        int sampleCount = 0;
        for (int width = 1; width < n && sampleCount < sampleBuffer.Length; width <<= 1)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int left = 0; left < n && sampleCount < sampleBuffer.Length; left += 2 * width)
            {
                int mid = Math.Min(left + width, n);
                int right = Math.Min(left + (2 * width), n);
                if (mid >= right)
                {
                    for (int t = left; t < n; t++) tmpOrd[t] = orderLo[t];
                    continue;
                }

                int l = left;
                int r = mid;
                int outIdx = left;
                while (l < mid && r < right)
                {
                    if (bBuf[orderLo[l]] <= bBuf[orderLo[r]])
                    {
                        tmpOrd[outIdx++] = orderLo[l++];
                    }
                    else
                    {
                        int rightIdx = orderLo[r];
                        for (int m = l; m < mid && sampleCount < sampleBuffer.Length; m++)
                        {
                            int a = orderLo[m];
                            int i = Math.Min(a, rightIdx);
                            int j = Math.Max(a, rightIdx);
                            long dx = useOffsets ? (long)offsets[j] - offsets[i] : j - i;
                            decimal pairS = (values[j] - values[i]) / dx;
                            if (pairS >= bandLo && pairS <= bandHi)
                            {
                                sampleBuffer[sampleCount++] = pairS;
                            }
                        }
                        tmpOrd[outIdx++] = orderLo[r++];
                    }
                }

                while (l < mid) tmpOrd[outIdx++] = orderLo[l++];
                while (r < right) tmpOrd[outIdx++] = orderLo[r++];
            }

            if (sampleCount >= sampleBuffer.Length)
            {
                break;
            }
            tmpOrd.Slice(0, n).CopyTo(orderLo.Slice(0, n));
        }

        return sampleCount;
    }

    private static void SortIndicesByIntercept(
        Span<int> indices,
        ReadOnlySpan<decimal> keys,
        Span<int> tmp,
        int n,
        out long strictInversions)
    {
        strictInversions = 0;
        for (int width = 1; width < n; width <<= 1)
        {
            for (int left = 0; left < n; left += 2 * width)
            {
                int mid = Math.Min(left + width, n);
                int right = Math.Min(left + (2 * width), n);
                if (mid >= right)
                {
                    for (int t = left; t < n; t++) tmp[t] = indices[t];
                    continue;
                }

                int l = left;
                int r = mid;
                int outIdx = left;
                while (l < mid && r < right)
                {
                    int li = indices[l];
                    int ri = indices[r];
                    if (keys[li] <= keys[ri])
                    {
                        tmp[outIdx++] = indices[l++];
                    }
                    else
                    {
                        strictInversions += mid - l;
                        tmp[outIdx++] = indices[r++];
                    }
                }

                while (l < mid) tmp[outIdx++] = indices[l++];
                while (r < right) tmp[outIdx++] = indices[r++];
            }

            tmp.Slice(0, n).CopyTo(indices.Slice(0, n));
        }
    }
}
