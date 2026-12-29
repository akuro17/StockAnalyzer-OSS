using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.MathUtils;

namespace StockAnalyzer.Core.Analysis;

public enum DistributionStatisticState { Valid, InsufficientData, DomainViolation, FlatSeries }

public readonly record struct DistributionStatisticCell(decimal? Value, DistributionStatisticState State, MathErrorCode? KernelError = null);

/// <summary>Stable ordered indices of the thirteen extended statistics.</summary>
public static class DistributionStatisticIndex
{
    public const int VarianceP = 0;
    public const int VarianceS = 1;
    public const int StdDevP = 2;
    public const int GeometricMean = 3;
    public const int HarmonicMean = 4;
    public const int LastZScore = 5;
    public const int TrimmedMean = 6;
    public const int WinsorMean = 7;
    public const int HuberLocation = 8;
    public const int BiweightLocation = 9;
    public const int EmpiricalVar = 10;
    public const int EmpiricalCvar = 11;
    public const int CornishFisherVar = 12;
    public const int Count = 13;
}

/// <summary>Independent of the legacy nine scalar rows. Curve values and cells are owned, never pooled.</summary>
public sealed record DistributionRangeExtendedResult(
    StatisticalRangeWindow Window, DistributionRangeResult Prefix, IReadOnlyList<DistributionStatisticCell> Cells,
    IReadOnlyList<DistributionCurvePoint> Ecdf, ReferenceFitStatus ReferenceStatus, string ReferenceSummary,
    IReadOnlyList<DistributionCurvePoint> ReferenceCurve, decimal? LastObservation)
{
    public DistributionRangeResult DisplayResult() => ReferenceEquals(ReferenceCurve, Prefix.ReferenceCurve) && ReferenceSummary == Prefix.ReferenceParameterSummary
        ? Prefix : new DistributionRangeResult
        {
            SampleCount = Prefix.SampleCount, Mean = Prefix.Mean, StdDev = Prefix.StdDev, Median = Prefix.Median, Iqr = Prefix.Iqr,
            Skewness = Prefix.Skewness, ExcessKurtosis = Prefix.ExcessKurtosis, MinValue = Prefix.MinValue, MaxValue = Prefix.MaxValue,
            BinWidth = Prefix.BinWidth, Bins = Prefix.Bins, KdeCurve = Prefix.KdeCurve,
            ReferenceCurve = ReferenceCurve, ReferenceStatus = ReferenceStatus, ReferenceParameterSummary = ReferenceSummary
        };
}

/// <summary>
/// One histogram bin covering [<see cref="LowerBound"/>, <see cref="UpperBound"/>).
/// </summary>
public readonly record struct DistributionBin(
    decimal LowerBound,
    decimal UpperBound,
    int Count,
    decimal Density,
    decimal NormalizedHeight);

/// <summary>
/// One evaluated probability density point at <see cref="X"/>.
/// </summary>
public readonly record struct DistributionCurvePoint(decimal X, decimal Density);

/// <summary>
/// Complete Core calculation result for a <c>DistributionRange</c>.
/// </summary>
public sealed class DistributionRangeResult
{
    public static DistributionRangeResult Empty { get; } = new()
    {
        ReferenceStatus = ReferenceFitStatus.InsufficientData,
        ReferenceParameterSummary = string.Empty
    };

    public int SampleCount { get; init; }

    public bool IsLowSampleSize => SampleCount < DistributionRangeParameters.LowSampleThreshold;

    public decimal? Mean { get; init; }

    public decimal? StdDev { get; init; }

    public decimal? Median { get; init; }

    public decimal? Iqr { get; init; }

    public decimal? Skewness { get; init; }

    public decimal? ExcessKurtosis { get; init; }

    public decimal? MinValue { get; init; }

    public decimal? MaxValue { get; init; }

    public decimal? BinWidth { get; init; }

    public IReadOnlyList<DistributionBin> Bins { get; init; } = Array.Empty<DistributionBin>();

    public IReadOnlyList<DistributionCurvePoint> KdeCurve { get; init; } = Array.Empty<DistributionCurvePoint>();

    public IReadOnlyList<DistributionCurvePoint> ReferenceCurve { get; init; } = Array.Empty<DistributionCurvePoint>();

    public ReferenceFitStatus ReferenceStatus { get; init; } = ReferenceFitStatus.InsufficientData;

    public string ReferenceParameterSummary { get; init; } = string.Empty;
}
