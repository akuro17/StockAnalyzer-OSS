namespace StockAnalyzer.Core.Models.Rendering;

/// <summary>
/// Identifies which edge of the chart plot area an axis, tick series, projection badge,
/// or crosshair label belongs to.
/// </summary>
public enum AxisEdge
{
    Right = 0,
    Left = 1,
    Bottom = 2,
    Top = 3
}

/// <summary>
/// Immutable scale specification for an optional secondary axis (such as the left Y-axis or top X-axis).
/// </summary>
/// <param name="MinValue">Minimum data value of the axis range.</param>
/// <param name="MaxValue">Maximum data value of the axis range.</param>
/// <param name="ScaleType">Geometric projection mode (<see cref="PriceScaleType.Percent"/> projects linearly).</param>
/// <param name="IsVisible">Whether ticks, axis line, and crosshair labels for this edge are active.</param>
/// <param name="IsPercentage">When true and <paramref name="ReferenceValue"/> is null, values are already percentages; when <paramref name="ReferenceValue"/> is provided, values are converted relative to it.</param>
/// <param name="ReferenceValue">Optional baseline value used to compute percentage change when <paramref name="IsPercentage"/> or <see cref="PriceScaleType.Percent"/> is active.</param>
/// <param name="Prefix">Optional text prefix prepended to formatted tick/crosshair labels.</param>
/// <param name="FixedDecimalPlaces">Optional fixed decimal precision; when null, precision is derived from tick step or defaults to 2.</param>
public readonly record struct AxisScaleSpec(
    decimal MinValue,
    decimal MaxValue,
    PriceScaleType ScaleType = PriceScaleType.Linear,
    bool IsVisible = true,
    bool IsPercentage = false,
    decimal? ReferenceValue = null,
    string? Prefix = null,
    int? FixedDecimalPlaces = null
);
