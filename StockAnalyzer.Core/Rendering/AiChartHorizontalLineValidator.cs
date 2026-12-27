using System;
using System.Collections.Generic;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Single source of truth for horizontal price guide line domain and compatibility validation
/// shared across Core rendering, batch export, and MCP tools.
/// </summary>
public static class AiChartHorizontalLineValidator
{
    /// <summary>
    /// Checks chart compatibility for horizontal price guide lines before rendering or export.
    /// </summary>
    public static bool ValidateCompatibility(
        bool hasComparisonSeries,
        AiChartPrimarySeriesType seriesType,
        ChartNormalizationMode normalization,
        ChartType? chartType,
        PriceScaleType priceScale,
        bool hasRawPercent,
        out string? errorMessage)
    {
        if (hasComparisonSeries)
        {
            errorMessage = "horizontalLines cannot be combined with comparisonSeries.";
            return false;
        }

        if (seriesType == AiChartPrimarySeriesType.None)
        {
            errorMessage = "Horizontal lines require a price series (seriesType cannot be None).";
            return false;
        }

        if (normalization != ChartNormalizationMode.None)
        {
            errorMessage = "Horizontal lines cannot be used when normalize is not None.";
            return false;
        }

        if (chartType == ChartType.RelativePerformance)
        {
            errorMessage = "Horizontal lines are not supported for RelativePerformance charts.";
            return false;
        }

        if (priceScale == PriceScaleType.Percent || hasRawPercent)
        {
            errorMessage = "Horizontal lines cannot be used on a Percent price scale.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Validates an individual <see cref="AiChartHorizontalLine"/> against domain, scale, label, and color invariants.
    /// </summary>
    public static bool ValidateLine(
        AiChartHorizontalLine? line,
        int index,
        PriceScaleType priceScale,
        bool hasManualBounds,
        out string? errorMessage,
        out string? propertyName)
    {
        if (line is null)
        {
            errorMessage = $"horizontalLines[{index}] must not be null.";
            propertyName = null;
            return false;
        }

        if (!BaselineCrossingMath.IsWithinBaselineRange(line.Price))
        {
            errorMessage = $"horizontalLines[{index}].price must be within +/-{BaselineCrossingMath.MaxAbsBaselineValue}.";
            propertyName = "price";
            return false;
        }

        if (!Enum.IsDefined(line.LineStyle))
        {
            errorMessage = $"horizontalLines[{index}].lineStyle is invalid.";
            propertyName = "lineStyle";
            return false;
        }

        if (!Enum.IsDefined(line.OutOfRange))
        {
            errorMessage = $"horizontalLines[{index}].outOfRange is invalid.";
            propertyName = "outOfRange";
            return false;
        }

        if (priceScale == PriceScaleType.Log && line.Price <= 0m)
        {
            errorMessage = $"horizontalLines[{index}].price must be strictly positive on a Log price scale.";
            propertyName = "price";
            return false;
        }

        if (hasManualBounds && line.OutOfRange == AiChartHorizontalLineOutOfRangeMode.ExpandRange)
        {
            errorMessage = $"horizontalLines[{index}].outOfRange='ExpandRange' cannot be combined with manualBounds.";
            propertyName = "outOfRange";
            return false;
        }

        if (line.Label is not null)
        {
            if (line.Label.Length > AiChartImageStyle.HorizontalLineLabelMaxLength)
            {
                errorMessage = $"horizontalLines[{index}].label must not exceed {AiChartImageStyle.HorizontalLineLabelMaxLength} characters.";
                propertyName = "label";
                return false;
            }

            for (int c = 0; c < line.Label.Length; c++)
            {
                if (char.IsControl(line.Label[c]))
                {
                    errorMessage = $"horizontalLines[{index}].label must not contain control characters.";
                    propertyName = "label";
                    return false;
                }
            }
        }

        if (line.ColorHex is not null
            && (!HexColorParser.TryParse(line.ColorHex, out IndicatorColor parsed, out string err) || parsed.A == 0))
        {
            errorMessage = $"horizontalLines[{index}].color is invalid: {err}";
            propertyName = "color";
            return false;
        }

        errorMessage = null;
        propertyName = null;
        return true;
    }

    /// <summary>
    /// Validates chart compatibility and all items in <paramref name="horizontalLines"/>, returning the first failure if any.
    /// </summary>
    public static bool ValidateAll(
        IReadOnlyList<AiChartHorizontalLine>? horizontalLines,
        bool hasComparisonSeries,
        AiChartPrimarySeriesType seriesType,
        ChartNormalizationMode normalization,
        ChartType? chartType,
        PriceScaleType priceScale,
        bool hasRawPercent,
        bool hasManualBounds,
        out string? errorMessage)
    {
        if (horizontalLines is null || horizontalLines.Count == 0)
        {
            errorMessage = null;
            return true;
        }

        if (!ValidateCompatibility(
                hasComparisonSeries,
                seriesType,
                normalization,
                chartType,
                priceScale,
                hasRawPercent,
                out errorMessage))
        {
            return false;
        }

        for (int i = 0; i < horizontalLines.Count; i++)
        {
            if (!ValidateLine(horizontalLines[i], i, priceScale, hasManualBounds, out errorMessage, out _))
            {
                return false;
            }
        }

        errorMessage = null;
        return true;
    }
}
