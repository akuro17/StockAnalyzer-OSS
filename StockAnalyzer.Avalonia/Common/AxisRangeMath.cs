using System;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>
/// Pure, zero-allocation mathematical functions for manual Y-axis drag scaling,
/// 2D vertical panning, and logarithmic range sanitization across all <see cref="PriceScaleType"/> modes.
/// </summary>
public static class AxisRangeMath
{
    private static readonly double MinLogPriceBound = Math.Log((double)ChartConstants.MinLogScalePrice);
    private static readonly double MaxLogPriceBound = Math.Log((double)ChartConstants.MaxManualPriceSpan);
    private static readonly double MinSafeLogExpArg = Math.Log(1e-10);
    private static readonly double MaxSafeLogExpArg = Math.Log(1e24);

    /// <summary>
    /// Converts a log-space value via <see cref="Math.Exp"/> clamped to a strictly positive
    /// finite decimal range (<c>[1e-10, 1e24]</c>), returning <paramref name="fallback"/> if conversion fails.
    /// </summary>
    public static decimal ToSafePositiveLogDecimal(double logValue, decimal fallback)
    {
        if (!double.IsFinite(logValue))
        {
            return fallback > 0m ? fallback : ChartConstants.MinLogScalePrice;
        }

        double clamped = Math.Clamp(logValue, MinSafeLogExpArg, MaxSafeLogExpArg);
        decimal? converted = IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(clamped));
        if (converted.HasValue && converted.Value > 0m)
        {
            return converted.Value;
        }

        return fallback > 0m ? fallback : ChartConstants.MinLogScalePrice;
    }

    /// <summary>
    /// Computes a new Y-axis range by scaling <paramref name="initialMin"/>..<paramref name="initialMax"/>
    /// around its midpoint according to vertical pointer displacement <paramref name="deltaY"/>.
    /// Upward drag (<c>deltaY &lt; 0</c>) zooms in (shrinks range); downward drag (<c>deltaY &gt; 0</c>) zooms out.
    /// Returns <c>null</c> when inside the deadzone or on non-finite/overflowing inputs.
    /// </summary>
    public static (decimal Min, decimal Max)? ComputeScaledYRange(
        decimal initialMin,
        decimal initialMax,
        double deltaY,
        double deadzonePx,
        double sensitivity,
        PriceScaleType scaleType)
    {
        if (!double.IsFinite(deltaY) || !double.IsFinite(deadzonePx) || !double.IsFinite(sensitivity))
        {
            return null;
        }

        if (deadzonePx < 0.0 || sensitivity <= 0.0 || Math.Abs(deltaY) < deadzonePx)
        {
            return null;
        }

        if (initialMax <= initialMin)
        {
            return null;
        }

        double effectiveDeltaY = deltaY - Math.CopySign(deadzonePx, deltaY);
        double exponent = effectiveDeltaY * sensitivity;
        if (!double.IsFinite(exponent))
        {
            return null;
        }

        // Clamp exponent so Math.Exp stays finite and well within decimal range.
        exponent = Math.Clamp(exponent, -30.0, 30.0);
        double scaleFactorD = Math.Exp(exponent);

        if (scaleType == PriceScaleType.Log)
        {
            return ComputeLogScaledRange(initialMin, initialMax, scaleFactorD);
        }

        decimal? scaleFactorDec = IndicatorCalculationHelper.ToDecimalOrNull(scaleFactorD);
        if (!scaleFactorDec.HasValue || scaleFactorDec.Value <= 0m)
        {
            return null;
        }

        try
        {
            decimal mid = initialMin + (initialMax - initialMin) / 2m;
            decimal initialHalfSpan = (initialMax - initialMin) / 2m;
            decimal minHalfSpan = Math.Max(
                ChartConstants.MinManualPriceSpanAbs,
                Math.Abs(mid) * ChartConstants.MinManualPriceSpanRel) / 2m;
            decimal maxHalfSpan = ChartConstants.MaxManualPriceSpan / 2m;

            decimal scaledHalfSpan = initialHalfSpan * scaleFactorDec.Value;
            if (scaledHalfSpan < minHalfSpan) scaledHalfSpan = minHalfSpan;
            else if (scaledHalfSpan > maxHalfSpan) scaledHalfSpan = maxHalfSpan;

            decimal newMin = mid - scaledHalfSpan;
            decimal newMax = mid + scaledHalfSpan;
            return newMax > newMin ? (newMin, newMax) : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Computes a new Y-axis range by vertically panning <paramref name="initialMin"/>..<paramref name="initialMax"/>
    /// according to total vertical pointer displacement <paramref name="totalDeltaY"/> relative to drag start.
    /// Maintains 1:1 cursor tracking across <see cref="PriceScaleType.Linear"/>, <see cref="PriceScaleType.Percent"/>,
    /// <see cref="PriceScaleType.Log"/>, and <see cref="PriceScaleType.Inverted"/>.
    /// </summary>
    public static (decimal Min, decimal Max)? ComputePannedYRange(
        decimal initialMin,
        decimal initialMax,
        double totalDeltaY,
        double plotAreaHeight,
        double paddingY,
        PriceScaleType scaleType)
    {
        if (!double.IsFinite(totalDeltaY) || !double.IsFinite(plotAreaHeight) || !double.IsFinite(paddingY))
        {
            return null;
        }

        if (plotAreaHeight <= 0.0 || initialMax <= initialMin)
        {
            return null;
        }

        double availableHeight = plotAreaHeight - (paddingY * 2.0);
        if (availableHeight <= 0.0)
        {
            availableHeight = 1.0;
        }

        double ratioD = totalDeltaY / availableHeight;
        if (!double.IsFinite(ratioD))
        {
            return null;
        }

        if (scaleType == PriceScaleType.Log)
        {
            return ComputeLogPannedRange(initialMin, initialMax, ratioD);
        }

        decimal? ratioDec = IndicatorCalculationHelper.ToDecimalOrNull(ratioD);
        if (!ratioDec.HasValue)
        {
            return null;
        }

        try
        {
            decimal direction = scaleType == PriceScaleType.Inverted ? -1m : 1m;
            decimal span = initialMax - initialMin;
            decimal deltaPrice = direction * span * ratioDec.Value;

            decimal newMin = initialMin + deltaPrice;
            decimal newMax = initialMax + deltaPrice;
            return newMax > newMin ? (newMin, newMax) : null;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sanitizes an existing manual Y range when switching to <see cref="PriceScaleType.Log"/>.
    /// Returns <c>false</c> when the range cannot be represented positively (caller should revert to Auto Fit);
    /// otherwise clamps a non-positive minimum to <see cref="ChartConstants.MinLogScalePrice"/>.
    /// </summary>
    public static bool TrySanitizeForLogScale(
        decimal? minPrice,
        decimal? maxPrice,
        out decimal sanitizedMin,
        out decimal sanitizedMax)
    {
        sanitizedMin = 0m;
        sanitizedMax = 0m;

        if (!minPrice.HasValue || !maxPrice.HasValue)
        {
            return false;
        }

        if (maxPrice.Value <= ChartConstants.MinLogScalePrice || maxPrice.Value <= minPrice.Value)
        {
            return false;
        }

        sanitizedMin = minPrice.Value < ChartConstants.MinLogScalePrice
            ? ChartConstants.MinLogScalePrice
            : minPrice.Value;
        sanitizedMax = maxPrice.Value;
        return sanitizedMax > sanitizedMin;
    }

    private static (decimal Min, decimal Max)? ComputeLogScaledRange(decimal initialMin, decimal initialMax, double scaleFactor)
    {
        if (!TrySanitizeForLogScale(initialMin, initialMax, out decimal safeMin, out decimal safeMax))
        {
            return null;
        }

        double log0 = Math.Log((double)safeMin);
        double log1 = Math.Log((double)safeMax);
        if (!double.IsFinite(log0) || !double.IsFinite(log1) || log1 <= log0)
        {
            return null;
        }

        double logMid = 0.5 * (log0 + log1);
        double halfSpan = Math.Clamp(0.5 * (log1 - log0) * scaleFactor, ChartConstants.MinLogHalfSpan, ChartConstants.MaxLogHalfSpan);

        double newLog0 = logMid - halfSpan;
        double newLog1 = logMid + halfSpan;

        if (newLog0 < MinLogPriceBound)
        {
            newLog0 = MinLogPriceBound;
            newLog1 = Math.Max(MinLogPriceBound + (2.0 * ChartConstants.MinLogHalfSpan), Math.Min(MaxLogPriceBound, newLog1));
        }

        if (newLog1 > MaxLogPriceBound)
        {
            newLog1 = MaxLogPriceBound;
            newLog0 = Math.Min(MaxLogPriceBound - (2.0 * ChartConstants.MinLogHalfSpan), Math.Max(MinLogPriceBound, newLog0));
        }

        decimal? newMin = IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(newLog0));
        decimal? newMax = IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(newLog1));
        if (!newMin.HasValue || !newMax.HasValue || newMin.Value <= 0m || newMax.Value <= newMin.Value)
        {
            return null;
        }

        return (newMin.Value, newMax.Value);
    }

    private static (decimal Min, decimal Max)? ComputeLogPannedRange(decimal initialMin, decimal initialMax, double ratio)
    {
        if (!TrySanitizeForLogScale(initialMin, initialMax, out decimal safeMin, out decimal safeMax))
        {
            return null;
        }

        double log0 = Math.Log((double)safeMin);
        double log1 = Math.Log((double)safeMax);
        double logSpan = log1 - log0;
        if (!double.IsFinite(logSpan) || logSpan <= 0.0)
        {
            return null;
        }

        double deltaLog = ratio * logSpan;
        if (!double.IsFinite(deltaLog))
        {
            return null;
        }

        double newLog0 = log0 + deltaLog;
        double newLog1 = log1 + deltaLog;

        if (newLog0 < MinLogPriceBound)
        {
            newLog0 = MinLogPriceBound;
            newLog1 = Math.Min(MaxLogPriceBound, MinLogPriceBound + logSpan);
        }

        if (newLog1 > MaxLogPriceBound)
        {
            newLog1 = MaxLogPriceBound;
            newLog0 = Math.Max(MinLogPriceBound, MaxLogPriceBound - logSpan);
        }

        decimal? newMin = IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(newLog0));
        decimal? newMax = IndicatorCalculationHelper.ToDecimalOrNull(Math.Exp(newLog1));
        if (!newMin.HasValue || !newMax.HasValue || newMin.Value <= 0m || newMax.Value <= newMin.Value)
        {
            return null;
        }

        return (newMin.Value, newMax.Value);
    }
}
