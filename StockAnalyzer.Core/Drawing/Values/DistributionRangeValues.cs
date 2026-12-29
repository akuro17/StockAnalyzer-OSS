using StockAnalyzer.Core.Analysis;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Drawing.Values;

/// <summary>
/// Data-window and MCP calculated values for <c>DistributionRange</c>.
/// All formatting uses <see cref="DrawingValueFormat.Culture"/> (en-US).
/// </summary>
public static class DistributionRangeValues
{
    public const int SampleCountIndex = 0;
    public const int MeanIndex = 1;
    public const int StdDevIndex = 2;
    public const int MedianIndex = 3;
    public const int IqrIndex = 4;
    public const int SkewnessIndex = 5;
    public const int ExcessKurtosisIndex = 6;
    public const int ReferenceDistributionIndex = 7;
    public const int BinCountIndex = 8;
    public const int ValueCount = 9;

    private const string NoValueText = "-";

    public static IReadOnlyList<DrawingCalculatedValue> Calculate(
        DrawingAnchor point1,
        DrawingAnchor point2,
        IReadOnlyList<CoreCandleData>? candles,
        IndicatorColor color,
        DrawingValueOptions options)
    {
        if (candles == null)
        {
            return Array.Empty<DrawingCalculatedValue>();
        }

        var parameters = BuildParameters(options);
        DistributionRangeResult result = DistributionRangeCalculator.Calculate(candles, point1.Time, point2.Time, parameters);
        return FromResult(result, parameters, color);
    }

    /// <summary>
    /// Converts a precomputed <see cref="DistributionRangeResult"/> into the fixed 9-item DataWindow/MCP array.
    /// Used directly by GUI objects to guarantee SSoT numerical and formatting parity.
    /// </summary>
    public static IReadOnlyList<DrawingCalculatedValue> FromResult(
        DistributionRangeResult result,
        DistributionRangeParameters parameters,
        IndicatorColor color)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(parameters);

        var culture = DrawingValueFormat.Culture;
        string scaleFormat = parameters.DataMode == DistributionDataMode.Price ? "F3" : "F6";

        var values = new DrawingCalculatedValue[ValueCount];
        values[SampleCountIndex] = new DrawingCalculatedValue(
            "SampleCount",
            "Samples (N)",
            result.SampleCount,
            result.SampleCount.ToString(culture),
            color);

        values[MeanIndex] = FormatDecimal("Mean", "Mean", result.Mean, scaleFormat, color);
        values[StdDevIndex] = FormatDecimal("StdDev", "StdDev", result.StdDev, scaleFormat, color);
        values[MedianIndex] = FormatDecimal("Median", "Median", result.Median, scaleFormat, color);
        values[IqrIndex] = FormatDecimal("IQR", "IQR", result.Iqr, scaleFormat, color);
        values[SkewnessIndex] = FormatDecimal("Skewness", "Skewness (G1)", result.Skewness, "F3", color);
        values[ExcessKurtosisIndex] = FormatDecimal("ExcessKurtosis", "ExcessKurtosis (G2)", result.ExcessKurtosis, "F3", color);

        string refText = FormatReferenceSummary(result, parameters);
        values[ReferenceDistributionIndex] = new DrawingCalculatedValue(
            "ReferenceDistribution",
            "Reference",
            null,
            refText,
            color);

        int binCount = result.Bins.Count;
        values[BinCountIndex] = new DrawingCalculatedValue(
            "BinCount",
            "Bins",
            binCount > 0 ? binCount : null,
            binCount > 0 ? binCount.ToString(culture) : NoValueText,
            color);

        return values;
    }

    public static IReadOnlyList<DrawingCalculatedValue> FromResult(DistributionRangeExtendedResult result, DistributionRangeParameters p, IndicatorColor color)
    {
        if (result.Window.Count == 0) return Array.Empty<DrawingCalculatedValue>();
        var prefix = FromResult(result.Prefix, p, color);
        var output = new List<DrawingCalculatedValue>(ValueCount + (p.ShowExtendedStatistics ? result.Cells.Count : 0) + (result.Window.IsTruncated ? 1 : 0));
        output.AddRange(prefix);
        if (p.ReferenceDistribution is ReferenceDistributionType.Beta or ReferenceDistributionType.Levy)
            output[ReferenceDistributionIndex] = new("ReferenceDistribution", "Reference", null, result.ReferenceSummary, color);
        if (p.ShowExtendedStatistics)
        {
            for (int i = 0; i < result.Cells.Count; i++)
            {
                string key = DistributionRangeExtendedCalculator.Keys[i];
                var cell = result.Cells[i];
                string text = cell.State switch
                {
                    DistributionStatisticState.Valid when cell.Value.HasValue => cell.Value.Value.ToString(
                        i == DistributionStatisticIndex.LastZScore || (p.DataMode == DistributionDataMode.Price && i >= DistributionStatisticIndex.StdDevP) ? "F3" : "F6", DrawingValueFormat.Culture)
                        + (result.Prefix.IsLowSampleSize ? " (Low N)" : ""),
                    DistributionStatisticState.DomainViolation => "Domain N/A",
                    DistributionStatisticState.FlatSeries => "Flat series",
                    _ => "-"
                };
                output.Add(new(key, key == "EmpiricalCvar" ? "rank CVaR" : key, cell.Value, text, color));
            }
        }
        if (result.Window.IsTruncated)
            output.Add(new("RangeTruncated", "Truncated", result.Window.Count, TruncationText(result.Window), IndicatorColor.FromRgb(230, 159, 0)));
        return output.AsReadOnly();
    }

    public static string TruncationText(StatisticalRangeWindow w) => string.Create(DrawingValueFormat.Culture,
        $"Trunc: {w.Count}/{w.RequestedBars} ({w.EffectiveStartTime:yyyy-MM-dd}..{w.EffectiveEndTime:yyyy-MM-dd})");

    public static DistributionRangeParameters BuildParameters(DrawingValueOptions options) => new()
    {
        DataMode = options.DistributionDataMode,
        PriceSource = options.DistributionPriceSource,
        BinningRule = options.DistributionBinningRule,
        FixedBinCount = options.DistributionFixedBinCount,
        ReferenceDistribution = options.DistributionReferenceDistribution,
        OverrideStudentTDegreesOfFreedom = options.DistributionOverrideStudentTDegreesOfFreedom,
        StudentTDegreesOfFreedom = options.DistributionStudentTDegreesOfFreedom,
        GevShapeParameter = options.DistributionGevShapeParameter,
        BandwidthMultiplier = options.DistributionBandwidthMultiplier,
        OverlayFlags = options.DistributionOverlayFlags,
        ShowExtendedStatistics = options.ShowExtendedStatistics,
        TrimFraction = options.TrimFraction ?? DistributionRangeParameters.DefaultTrimFraction,
        TailConfidence = options.TailConfidence ?? DistributionRangeParameters.DefaultTailConfidence,
        IncludeKde = true
    };

    private static DrawingCalculatedValue FormatDecimal(
        string key,
        string label,
        decimal? value,
        string format,
        IndicatorColor color) => new(
            key,
            label,
            value,
            value.HasValue ? value.Value.ToString(format, DrawingValueFormat.Culture) : NoValueText,
            color);

    private static string FormatReferenceSummary(DistributionRangeResult result, DistributionRangeParameters parameters)
    {
        if (result.ReferenceStatus == ReferenceFitStatus.None || parameters.ReferenceDistribution == ReferenceDistributionType.None)
        {
            return "None";
        }

        if (!string.IsNullOrWhiteSpace(result.ReferenceParameterSummary))
        {
            return result.ReferenceParameterSummary;
        }

        return $"{parameters.ReferenceDistribution} ({result.ReferenceStatus})";
    }

    /// <summary>
    /// Canonical SSoT catalog of canvas-displayable metrics for <c>DistributionRange</c>.
    /// <c>SampleCount</c> (<c>N</c>) is shown in the 1-line canvas header; extended 13 metrics default to <c>IsVisible = false</c>
    /// so enabling <c>ShowExtendedStatistics</c> does not exhaust vertical space and suppress the distribution plot.
    /// </summary>
    public static readonly IReadOnlyList<CanvasMetricDescriptor> CanvasCatalog = new CanvasMetricDescriptor[]
    {
        new("Mean", "Mean", MetricVisualGroup.Summary, true, false),
        new("Median", "Median", MetricVisualGroup.Summary, true, false),
        new("ReferenceDistribution", "Ref", MetricVisualGroup.Summary, true, false),
        new("BinCount", "Bins", MetricVisualGroup.Summary, true, false),
        new("StdDev", "StdDev", MetricVisualGroup.Shape, true, false),
        new("IQR", "IQR", MetricVisualGroup.Shape, true, false),
        new("Skewness", "Skew", MetricVisualGroup.Shape, true, false),
        new("ExcessKurtosis", "Kurt", MetricVisualGroup.Shape, true, false),
        new(nameof(DistributionStatisticIndex.VarianceP), "Var (P)", MetricVisualGroup.Shape, false, true),
        new(nameof(DistributionStatisticIndex.VarianceS), "Var (S)", MetricVisualGroup.Shape, false, true),
        new(nameof(DistributionStatisticIndex.StdDevP), "SD (P)", MetricVisualGroup.Shape, false, true),
        new(nameof(DistributionStatisticIndex.GeometricMean), "Geo Mean", MetricVisualGroup.Summary, false, true),
        new(nameof(DistributionStatisticIndex.HarmonicMean), "Harm Mean", MetricVisualGroup.Summary, false, true),
        new(nameof(DistributionStatisticIndex.LastZScore), "Last Z", MetricVisualGroup.Summary, false, true),
        new(nameof(DistributionStatisticIndex.TrimmedMean), "Trim Mean", MetricVisualGroup.Location, false, true),
        new(nameof(DistributionStatisticIndex.WinsorMean), "Winsor Mean", MetricVisualGroup.Location, false, true),
        new(nameof(DistributionStatisticIndex.HuberLocation), "Huber", MetricVisualGroup.Location, false, true),
        new(nameof(DistributionStatisticIndex.BiweightLocation), "Biweight", MetricVisualGroup.Location, false, true),
        new(nameof(DistributionStatisticIndex.EmpiricalVar), "Emp VaR", MetricVisualGroup.TailRisk, false, true),
        new(nameof(DistributionStatisticIndex.EmpiricalCvar), "rank CVaR", MetricVisualGroup.TailRisk, false, true),
        new(nameof(DistributionStatisticIndex.CornishFisherVar), "CF VaR", MetricVisualGroup.TailRisk, false, true),
    };

    public static string FormatCanvasHeader(DistributionRangeResult result, DistributionRangeParameters parameters, int rangeBars)
    {
        var culture = DrawingValueFormat.Culture;
        string modeText = parameters.DataMode switch
        {
            DistributionDataMode.SimpleReturn => "Simple",
            DistributionDataMode.Price => $"Price ({parameters.PriceSource})",
            _ => "Log Return"
        };

        string header = rangeBars > 0
            ? string.Create(culture, $"{modeText} | Bars: {rangeBars} (N={result.SampleCount})")
            : string.Create(culture, $"{modeText} | N={result.SampleCount}");
        return result.IsLowSampleSize ? header + " (Low N)" : header;
    }

    public static IReadOnlyList<CanvasMetricRow> BuildCanvasRows(
        DistributionRangeResult result,
        DistributionRangeExtendedResult? extended,
        DistributionRangeParameters parameters,
        IReadOnlyList<StockAnalyzer.Core.Models.Drawing.MetricLayoutItemRecord>? layout)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(parameters);

        var normalized = CanvasMetricLayoutHelper.NormalizeLayout(layout, CanvasCatalog);
        var culture = DrawingValueFormat.Culture;
        string scaleFormat = parameters.DataMode == DistributionDataMode.Price ? "F3" : "F6";
        var rows = new List<CanvasMetricRow>(normalized.Count);

        for (int i = 0; i < normalized.Count; i++)
        {
            var entry = normalized[i];
            if (!entry.IsVisible || !CanvasMetricLayoutHelper.TryFindDescriptor(CanvasCatalog, entry.Key, out var desc))
            {
                continue;
            }

            if (desc.IsExtended && (!parameters.ShowExtendedStatistics || extended is null))
            {
                continue;
            }

            if (TryFormatCanvasMetric(desc, result, extended, parameters, scaleFormat, culture, out var row))
            {
                rows.Add(row);
            }
        }

        return rows;
    }

    private static bool TryFormatCanvasMetric(
        CanvasMetricDescriptor desc,
        DistributionRangeResult result,
        DistributionRangeExtendedResult? extended,
        DistributionRangeParameters parameters,
        string scaleFormat,
        System.Globalization.CultureInfo culture,
        out CanvasMetricRow row)
    {
        switch (desc.Key)
        {
            case "Mean":
                row = new(desc.Key, desc.CanvasLabel, result.Mean.HasValue ? result.Mean.Value.ToString(scaleFormat, culture) : NoValueText, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "Median":
                row = new(desc.Key, desc.CanvasLabel, result.Median.HasValue ? result.Median.Value.ToString(scaleFormat, culture) : NoValueText, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "StdDev":
                row = new(desc.Key, desc.CanvasLabel, result.StdDev.HasValue ? result.StdDev.Value.ToString(scaleFormat, culture) : NoValueText, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "IQR":
                row = new(desc.Key, desc.CanvasLabel, result.Iqr.HasValue ? result.Iqr.Value.ToString(scaleFormat, culture) : NoValueText, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "Skewness":
                row = new(desc.Key, desc.CanvasLabel, result.SampleCount >= 4 && result.Skewness.HasValue ? result.Skewness.Value.ToString("F3", culture) : "N/A", desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "ExcessKurtosis":
                row = new(desc.Key, desc.CanvasLabel, result.SampleCount >= 4 && result.ExcessKurtosis.HasValue ? result.ExcessKurtosis.Value.ToString("F3", culture) : "N/A", desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "ReferenceDistribution":
                string refSummary = extended is not null && parameters.ReferenceDistribution is ReferenceDistributionType.Beta or ReferenceDistributionType.Levy
                    ? extended.ReferenceSummary
                    : FormatReferenceSummary(result, parameters);
                row = new(desc.Key, desc.CanvasLabel, refSummary, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            case "BinCount":
                int binCount = result.Bins.Count;
                row = new(desc.Key, desc.CanvasLabel, binCount > 0 ? binCount.ToString(culture) : NoValueText, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
        }

        if (extended is not null)
        {
            for (int i = 0; i < DistributionRangeExtendedCalculator.Keys.Length; i++)
            {
                if (!string.Equals(DistributionRangeExtendedCalculator.Keys[i], desc.Key, StringComparison.Ordinal))
                {
                    continue;
                }

                var cell = extended.Cells[i];
                string text = cell.State switch
                {
                    DistributionStatisticState.Valid when cell.Value.HasValue => cell.Value.Value.ToString(
                        i == DistributionStatisticIndex.LastZScore || (parameters.DataMode == DistributionDataMode.Price && i >= DistributionStatisticIndex.StdDevP) ? "F3" : "F6",
                        culture) + (result.IsLowSampleSize ? " (Low N)" : string.Empty),
                    DistributionStatisticState.DomainViolation => "Domain N/A",
                    DistributionStatisticState.FlatSeries => "Flat series",
                    _ => NoValueText
                };
                row = new(desc.Key, desc.CanvasLabel, text, desc.Group, MetricDisplaySeverity.Neutral);
                return true;
            }
        }

        row = default;
        return false;
    }
}
