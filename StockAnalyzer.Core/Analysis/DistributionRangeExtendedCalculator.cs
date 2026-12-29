using System.Globalization;
using static StockAnalyzer.Core.Analysis.DistributionStatisticIndex;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.MathUtils;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Core.Analysis;

public static class DistributionRangeExtendedCalculator
{
    internal static readonly string[] Keys = [nameof(VarianceP), nameof(VarianceS), nameof(StdDevP), nameof(GeometricMean), nameof(HarmonicMean), nameof(LastZScore),
        nameof(TrimmedMean), nameof(WinsorMean), nameof(HuberLocation), nameof(BiweightLocation), nameof(EmpiricalVar), nameof(EmpiricalCvar), nameof(CornishFisherVar)];
    private const int MaxOps = StatisticalRangeWindow.MaximumBars * 256;
    private const decimal LevyMedianFactor = .454936423119572m;
    private const decimal LevySupportFloor = .000000000000001m;
    private static DistributionStatisticCell Missing(DistributionStatisticState state, MathErrorCode? error = null) => new(null, state, error);
    private static DistributionStatisticCell Domain(MathErrorCode e = MathErrorCode.DomainError) => Missing(DistributionStatisticState.DomainViolation, e);
    private static DistributionStatisticCell Cell(decimal? v) => v.HasValue ? new(v, DistributionStatisticState.Valid) : Domain(MathErrorCode.NonFiniteResult);
    private static DistributionStatisticCell Number(double v) => Cell(IndicatorCalculationHelper.ToDecimalOrNull(v));
    private static DistributionStatisticCell Number(MathResult<double> r) => r.IsOk ? Number(r.Value) : Domain(r.Error);
    private static DistributionStatisticCell Number(MathResult<decimal> r) => r.IsOk ? Cell(r.Value) : Domain(r.Error);

    public static DistributionRangeExtendedResult CalculateExtended(IReadOnlyList<CoreCandleData>? bars, DateTime a, DateTime b,
        DistributionRangeParameters parameters, DateTime? asOf = null, int? operationLimit = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var p = parameters.Normalize();
        var w = StatisticalRangeWindow.Resolve(bars, a, b, asOf);
        bool newFit = p.ReferenceDistribution is ReferenceDistributionType.Beta or ReferenceDistributionType.Levy;
        var prefix = DistributionRangeCalculator.Calculate(w, newFit ? p with { ReferenceDistribution = ReferenceDistributionType.None } : p);
        // Dispersion is defined for every legacy sample with N >= 2, including flat windows.
        // Skewness and excess kurtosis may legitimately be missing for flat or short samples.
        if ((prefix.SampleCount != 0 && (prefix.Mean is null || prefix.Median is null || prefix.MinValue is null || prefix.MaxValue is null))
            || (prefix.SampleCount >= 2 && (prefix.StdDev is null || prefix.Iqr is null)))
            throw new OverflowException("The legacy sample is outside the decimal range.");
        var cells = new DistributionStatisticCell[Count];
        var ecdf = Array.Empty<DistributionCurvePoint>();
        var fitCurve = prefix.ReferenceCurve;
        var fitStatus = prefix.ReferenceStatus;
        string fitText = prefix.ReferenceParameterSummary;
        decimal? last = null;
        decimal[]? rd = null, rs = null;
        double[]? rv = null;
        try
        {
            int cap = w.Count;
            Span<decimal> d = cap <= MathBufferLimits.DecimalStackAllocThreshold ? stackalloc decimal[cap] : (rd = LargeBufferPool<decimal>.Rent(cap)).AsSpan(0, cap);
            Span<double> v = cap <= MathBufferLimits.StackAllocThreshold ? stackalloc double[cap] : (rv = LargeBufferPool<double>.Rent(cap)).AsSpan(0, cap);
            int n = Extract(w, p, d, v, out bool representable);
            bool price = p.DataMode == DistributionDataMode.Price;
            bool logInvalid = p.DataMode == DistributionDataMode.LogReturn && cap >= 2 && n == 0;
            bool low = n < 2;
            var state = logInvalid || !representable || n != prefix.SampleCount ? DistributionStatisticState.DomainViolation :
                low ? DistributionStatisticState.InsufficientData : DistributionStatisticState.Valid;
            var moments = default(WindowMoments);
            if (state == DistributionStatisticState.Valid)
                state = !WindowMoments.TryComputeCancellable(v[..n], price ? FlatWindowRule.Series : FlatWindowRule.Returns, out moments, cancellationToken)
                    ? DistributionStatisticState.DomainViolation : moments.IsFlat ? DistributionStatisticState.FlatSeries : DistributionStatisticState.Valid;
            if (state != DistributionStatisticState.Valid)
            {
                Array.Fill(cells, Missing(state));
                bool nonpositive = false, invalidBetaSupport = false, invalidLevySupport = false;
                for (int i = 0; i < n; i++)
                {
                    nonpositive |= d[i] <= 0m;
                    invalidBetaSupport |= d[i] <= 0m || d[i] >= 1m;
                    invalidLevySupport |= d[i] <= LevySupportFloor;
                }
                // Required support is tested before flatness, but a row below its minimum remains insufficient.
                if (n >= 2 && nonpositive) cells[GeometricMean] = cells[HarmonicMean] = Domain();
                if (price && n >= 2) cells[EmpiricalVar] = cells[EmpiricalCvar] = cells[CornishFisherVar] = Domain();
                if (n < NormalityAndTailMath.MinTailStatisticCount && !low && !price)
                    cells[CornishFisherVar] = Missing(DistributionStatisticState.InsufficientData);
                if (newFit)
                {
                    fitStatus = state switch { DistributionStatisticState.InsufficientData => ReferenceFitStatus.InsufficientData,
                        DistributionStatisticState.FlatSeries => ReferenceFitStatus.FlatSeries, _ => ReferenceFitStatus.DomainViolation };
                    if (n >= 2 && ((p.ReferenceDistribution == ReferenceDistributionType.Beta && invalidBetaSupport)
                        || (p.ReferenceDistribution == ReferenceDistributionType.Levy && invalidLevySupport)))
                        fitStatus = ReferenceFitStatus.DomainViolation;
                    fitText = fitStatus switch { ReferenceFitStatus.FlatSeries => "Flat series", ReferenceFitStatus.DomainViolation => "Domain N/A", _ => "-" };
                }
            }
            else
            {
                d = d[..n]; v = v[..n];
                last = d[^1];
                Span<decimal> scratch = n <= MathBufferLimits.DecimalStackAllocThreshold ? stackalloc decimal[n] : (rs = LargeBufferPool<decimal>.Rent(n)).AsSpan(0, n);
                var budget = DslExecutionBudget.Create(Math.Clamp(operationLimit ?? MaxOps, 0, MaxOps), DslExecutionBudget.DefaultMaxDepth, cancellationToken);
                cells[VarianceP] = Number(moments.PopulationVariance);
                cells[VarianceS] = Number(moments.M2 / (n - 1));
                cells[StdDevP] = Number(Math.Sqrt(moments.PopulationVariance));
                cells[GeometricMean] = Number(DslStatisticsMath.GeometricMean(d));
                cells[HarmonicMean] = Number(DslStatisticsMath.HarmonicMean(d));
                cells[LastZScore] = Number((v[^1] - moments.Mean) / moments.SampleStandardDeviation);
                cells[TrimmedMean] = Number(DecimalRobustLocationMath.TrimmedMean(d, p.TrimFraction, scratch));
                cells[WinsorMean] = Number(DecimalRobustLocationMath.WinsorMean(d, p.TrimFraction, scratch));
                cells[HuberLocation] = Number(DslRobustStatisticsMath.HuberLocation(v, ref budget, maxLength: StatisticalRangeWindow.MaximumBars));
                cells[BiweightLocation] = Number(DslRobustStatisticsMath.BiweightLocation(v, ref budget, maxLength: StatisticalRangeWindow.MaximumBars));
                cancellationToken.ThrowIfCancellationRequested();
                if (price) cells[EmpiricalVar] = cells[EmpiricalCvar] = cells[CornishFisherVar] = Domain();
                else
                {
                    d.CopyTo(scratch);
                    cells[EmpiricalVar] = Cell(-OrderStatisticsMath.QuantileType7(scratch, 1m - p.TailConfidence));
                    // 2000 bars cap the kernel's internal decimal stack scratch (at most 1999 returns); do not raise without pooling the kernel.
                    cells[EmpiricalCvar] = Number(DslQuantAndInfoMath.EmpiricalCvar(d, p.TailConfidence));
                    cells[CornishFisherVar] = n < NormalityAndTailMath.MinTailStatisticCount ? Missing(DistributionStatisticState.InsufficientData)
                        : NormalityAndTailMath.TryCornishFisherValueAtRisk(in moments, (double)p.TailConfidence, out _, out double q) && double.IsFinite(q)
                            ? Number(-q) : Domain(MathErrorCode.NonFiniteResult);
                }
                if (newFit || (p.OverlayFlags & DistributionOverlayFlags.CdfCurve) != 0)
                {
                    d.CopyTo(scratch);
                    scratch.Sort();
                    if ((p.OverlayFlags & DistributionOverlayFlags.CdfCurve) != 0)
                        ecdf = BuildEcdf(scratch);
                    if (newFit)
                        (fitStatus, fitText, fitCurve) = Fit(scratch, in moments, p.ReferenceDistribution);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(w, prefix, Array.AsReadOnly(cells), Array.AsReadOnly(ecdf), fitStatus, fitText, fitCurve, last);
        }
        finally
        {
            LargeBufferPool<decimal>.Return(rd); LargeBufferPool<decimal>.Return(rs); LargeBufferPool<double>.Return(rv);
        }
    }

    private static int Extract(StatisticalRangeWindow w, DistributionRangeParameters p, Span<decimal> d, Span<double> v, out bool representable)
    {
        var walker = new RangePriceWalker(p.PriceSource);
        int n = 0;
        decimal? previous = null;
        representable = true;
        for (int i = 0; i < w.Count; i++)
        {
            var bar = w[i];
            decimal current = walker.Next(in bar);
            if (p.DataMode == DistributionDataMode.Price) { d[n] = current; v[n++] = (double)current; }
            else if (previous is { } prev && prev != 0m)
            {
                if (p.DataMode == DistributionDataMode.LogReturn)
                {
                    if (prev > 0m && current > 0m)
                    {
                        double log = Math.Log((double)current / (double)prev);
                        if (IndicatorCalculationHelper.ToDecimalOrNull(log) is { } val) { d[n] = val; v[n++] = log; }
                        else representable = false;
                    }
                }
                else
                {
                    try { decimal r = (current - prev) / prev; d[n] = r; v[n++] = (double)r; }
                    catch (OverflowException) { representable = false; }
                }
            }
            previous = current;
        }
        return n;
    }

    private static decimal Grid(decimal min, decimal max, int j)
    {
        const int end = DistributionRangeParameters.CurveSamplePoints - 1;
        if (j == 0) return min;
        if (j == end) return max;
        try { return min + (max - min) * j / end; }
        catch (OverflowException) { decimal f = (decimal)j / end; return (1m - f) * min + f * max; }
    }

    private static DistributionCurvePoint[] BuildEcdf(ReadOnlySpan<decimal> sorted)
    {
        var points = new DistributionCurvePoint[DistributionRangeParameters.CurveSamplePoints];
        int count = 0;
        for (int j = 0; j < points.Length; j++)
        {
            decimal x = Grid(sorted[0], sorted[^1], j);
            while (count < sorted.Length && sorted[count] <= x) count++;
            points[j] = new(x, (decimal)count / sorted.Length);
        }
        return points;
    }

    private static (ReferenceFitStatus, string, IReadOnlyList<DistributionCurvePoint>) Fit(Span<decimal> sorted, in WindowMoments m, ReferenceDistributionType type)
    {
        static (ReferenceFitStatus, string, IReadOnlyList<DistributionCurvePoint>) Invalid() => (ReferenceFitStatus.DomainViolation, "Domain N/A", Array.Empty<DistributionCurvePoint>());
        try
        {
            decimal a, b = 0m;
            bool beta = type == ReferenceDistributionType.Beta;
            if (beta)
            {
                double var = m.M2 / (m.Count - 1), bound = m.Mean * (1d - m.Mean);
                if (sorted[0] <= 0m || sorted[^1] >= 1m || !(var > 0d && var < bound)) return Invalid();
                double t = bound / var - 1d;
                if (IndicatorCalculationHelper.ToDecimalOrNull(m.Mean * t) is not { } alpha || alpha <= 0m
                    || IndicatorCalculationHelper.ToDecimalOrNull((1d - m.Mean) * t) is not { } betaShape || betaShape <= 0m) return Invalid();
                a = alpha; b = betaShape;
            }
            else
            {
                if (sorted[0] <= LevySupportFloor) return Invalid();
                int middle = sorted.Length / 2;
                decimal med = (sorted.Length & 1) != 0 ? sorted[middle] : sorted[middle - 1] / 2m + sorted[middle] / 2m;
                a = med * LevyMedianFactor;
                if (a <= 0m) return Invalid();
            }
            var points = new DistributionCurvePoint[DistributionRangeParameters.CurveSamplePoints];
            for (int j = 0; j < points.Length; j++)
            {
                decimal x = Grid(sorted[0], sorted[^1], j);
                var density = beta ? DslProbabilityDistributionsMath.BetaPdf(x, a, b) : DslProbabilityDistributionsMath.LevyPdf(x, 0m, a);
                if (!density.IsOk || density.Value < 0m) return Invalid();
                points[j] = new(x, density.Value);
            }
            string summary = beta ? string.Create(CultureInfo.InvariantCulture, $"Beta(a={a:G29}, b={b:G29})")
                : string.Create(CultureInfo.InvariantCulture, $"Levy(mu=0, c={a:G29})");
            return (ReferenceFitStatus.Fitted, summary, Array.AsReadOnly(points));
        }
        catch (OverflowException) { return Invalid(); }
    }
}
