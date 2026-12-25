using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Models.Watchlist;

namespace StockAnalyzer.Core.Drawing.Values;

/// <summary>
/// Visualization mode for <c>RelativePerformanceLine</c>.
/// </summary>
public enum RelativePerformanceDisplayMode
{
    Line = 0,
    Bar = 1
}

/// <summary>
/// Comparison window direction for Rate-of-Change Bar Mode.
/// </summary>
public enum RelativePerformanceBarDirection
{
    Forward = 0,
    Backward = 1
}

/// <summary>
/// SSoT defaults and validation bounds for <c>RelativePerformanceLine</c>.
/// </summary>
public static class RelativePerformanceLineDefaults
{
    public const int DefaultPreLinePeriodBars = 20;
    public const int DefaultPostLinePeriodBars = 20;
    public const int MinPeriodBars = 0;
    public const int MaxPeriodBars = 5000;

    public const int DefaultSelfLookbackPeriodBars = 20;
    public const int MinSelfLookbackPeriodBars = 1;
    public const int MaxSelfLookbackPeriodBars = 5000;

    public const int DefaultRateOfChangePeriodBars = 20;
    public const int MinRateOfChangePeriodBars = 1;
    public const int MaxRateOfChangePeriodBars = 5000;

    // Decimal mirrors for XAML {x:Static} bindings
    public const decimal MinPeriodBarsDecimal = MinPeriodBars;
    public const decimal MaxPeriodBarsDecimal = MaxPeriodBars;
    public const decimal DefaultPreLinePeriodBarsDecimal = DefaultPreLinePeriodBars;
    public const decimal DefaultPostLinePeriodBarsDecimal = DefaultPostLinePeriodBars;
    public const decimal MinSelfLookbackPeriodBarsDecimal = MinSelfLookbackPeriodBars;
    public const decimal MaxSelfLookbackPeriodBarsDecimal = MaxSelfLookbackPeriodBars;
    public const decimal DefaultSelfLookbackPeriodBarsDecimal = DefaultSelfLookbackPeriodBars;
    public const decimal MinRateOfChangePeriodBarsDecimal = MinRateOfChangePeriodBars;
    public const decimal MaxRateOfChangePeriodBarsDecimal = MaxRateOfChangePeriodBars;
    public const decimal DefaultRateOfChangePeriodBarsDecimal = DefaultRateOfChangePeriodBars;

    /// <summary>
    /// Minimum symmetric half-span (%) for Line and Bar scales to prevent division by zero when all values are 0%.
    /// </summary>
    public const decimal MinPercentSpan = 1.0m;

    /// <summary>
    /// Vertical headroom multiplier applied to the visible maximum absolute percentage in Line mode.
    /// </summary>
    public const decimal HeadroomMultiplier = 1.08m;

    /// <summary>
    /// Maximum comparison target count shared with Relative Performance settings.
    /// </summary>
    public const int MaxComparisonTargets = WatchlistConstants.MaxRelativePerformanceTargets;

    /// <summary>
    /// Maximum total plotted series (primary symbol + comparison targets).
    /// </summary>
    public const int MaxPlotSeries = 1 + MaxComparisonTargets;
}

/// <summary>
/// Immutable parameter snapshot passed to <see cref="RelativePerformanceLineValues.Calculate"/>.
/// </summary>
public sealed record RelativePerformanceLineOptions(
    RelativePerformanceDisplayMode DisplayMode = RelativePerformanceDisplayMode.Line,
    bool ShowPreLine = true,
    int PreLinePeriodBars = RelativePerformanceLineDefaults.DefaultPreLinePeriodBars,
    bool ShowPostLine = true,
    int PostLinePeriodBars = RelativePerformanceLineDefaults.DefaultPostLinePeriodBars,
    int SelfLookbackPeriodBars = RelativePerformanceLineDefaults.DefaultSelfLookbackPeriodBars,
    int RateOfChangePeriodBars = RelativePerformanceLineDefaults.DefaultRateOfChangePeriodBars,
    RelativePerformanceBarDirection BarDirection = RelativePerformanceBarDirection.Forward,
    IReadOnlyList<string>? ComparisonSymbols = null);

/// <summary>
/// One normalized percentage trajectory across offsets <c>[-PreBars .. +PostBars]</c>.
/// </summary>
public sealed record RelativePerformanceLineSeries(
    string Symbol,
    string DisplayLabel,
    int ColorSlotIndex,
    bool IsSelfLag,
    bool HasValidBase,
    decimal?[] Values);

/// <summary>
/// One evaluated target in Rate-of-Change Bar Mode.
/// </summary>
public sealed record RelativePerformanceBarItem(
    string Symbol,
    string DisplayLabel,
    int ColorSlotIndex,
    bool IsSelfLag,
    decimal? ChangePercent,
    bool IsOutOfRangeOrMissing);

/// <summary>
/// Immutable headless calculation result for <c>RelativePerformanceLine</c>.
/// </summary>
public sealed record RelativePerformanceLineResult(
    bool IsValid,
    bool IsSelfComparisonMode,
    RelativePerformanceDisplayMode DisplayMode,
    RelativePerformanceBarDirection BarDirection,
    int RateOfChangePeriodBars,
    string PrimarySymbol,
    int AnchorTimelineIndex,
    int AnchorOffsetIndex,
    int PreBars,
    int PostBars,
    DateTime?[] PlotTimestamps,
    IReadOnlyList<RelativePerformanceLineSeries> LineSeries,
    IReadOnlyList<RelativePerformanceBarItem> BarItems,
    IReadOnlyList<RelativePerformanceBarItem> MissingBarItems,
    string BarContextLabel)
{
    public static readonly RelativePerformanceLineResult Empty = new(
        IsValid: false,
        IsSelfComparisonMode: true,
        DisplayMode: RelativePerformanceDisplayMode.Line,
        BarDirection: RelativePerformanceBarDirection.Forward,
        RateOfChangePeriodBars: RelativePerformanceLineDefaults.DefaultRateOfChangePeriodBars,
        PrimarySymbol: string.Empty,
        AnchorTimelineIndex: -1,
        AnchorOffsetIndex: 0,
        PreBars: 0,
        PostBars: 0,
        PlotTimestamps: Array.Empty<DateTime?>(),
        LineSeries: Array.Empty<RelativePerformanceLineSeries>(),
        BarItems: Array.Empty<RelativePerformanceBarItem>(),
        MissingBarItems: Array.Empty<RelativePerformanceBarItem>(),
        BarContextLabel: string.Empty);
}
