using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Avalonia.Drawing;

/// <summary>
/// Immutable snapshot of analytical data inspected at a specific chart coordinate/timestamp for the Information tool.
/// Conforms to DataWindow presentation values, including ticker symbol and chart-type-specific metrics.
/// </summary>
public sealed record ChartInformationSnapshot(
    DateTime Timestamp,
    CandleInformation? Candle,
    IReadOnlyList<IndicatorInformationItem> Indicators,
    IReadOnlyList<DrawingInformationItem> Drawings,
    string? Symbol = null,
    SpecializedChartInformation? Specialized = null,
    ChartType? ActiveChartType = null
);

/// <summary>
/// Chart-type-specific market data fields and visibility flags matching the Data tab.
/// </summary>
public sealed record SpecializedChartInformation(
    bool IsOpenVisible = true,
    bool IsHighVisible = true,
    bool IsLowVisible = true,
    bool IsCloseVisible = true,
    bool IsVolumeVisible = true,
    string ThreeLineBreakCountText = "",
    string KagiMoveText = "",
    string ReversalPriceText = "",
    string RenkoCountText = "",
    string UpdatePriceText = "",
    string PointAndFigureBoxCountText = "",
    string ReverseWatchValueText = "",
    string ReverseWatchVolumeText = "",
    string TrendReversalDateText = "",
    string TrendUpdateDateText = "",
    string TrendDaysText = ""
);

/// <summary>
/// Price and volume information for the inspected candlestick.
/// </summary>
public sealed record CandleInformation(
    string DateText,
    string OpenText,
    string HighText,
    string LowText,
    string CloseText,
    string VolumeText,
    string YesterdayChangeText,
    string YesterdayChangeRatioText,
    IndicatorColor YesterdayChangeColor
);

/// <summary>
/// Metric value for an active technical indicator at the inspected bar.
/// </summary>
public sealed record IndicatorInformationItem(
    string Name,
    string FormattedValue,
    IndicatorColor Color,
    string? ItemKey = null
)
{
    public string ResolvedItemKey => string.IsNullOrEmpty(ItemKey) ? Name : ItemKey;
}

/// <summary>
/// Metric value for a visible drawing tool at the inspected bar.
/// </summary>
public sealed record DrawingInformationItem(
    string DisplayName,
    string MetricLabel,
    string FormattedValue,
    IndicatorColor Color,
    string? FullLabel = null,
    string? ItemKey = null
)
{
    public string FullLabel { get; init; } = FullLabel ?? $"{DisplayName} - {MetricLabel}";
    public string ResolvedItemKey => string.IsNullOrEmpty(ItemKey) ? FullLabel : ItemKey;
}
