using System;
using System.Globalization;
using Avalonia;
using StockAnalyzer.Core;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Rendering;

namespace StockAnalyzer.Avalonia.Views.Chart.Renderers;

/// <summary>
/// Single source of truth for numeric axis projection, nice-step calculation, and value formatting
/// shared across 4-edge axes (<see cref="AxisRenderer"/>, <see cref="AxisLabelRenderer"/>,
/// <see cref="CrosshairRenderer"/>, and <see cref="GridRenderer"/>).
/// Uses <see cref="ChartConstants.AxisPaddingX"/> and <see cref="ChartConstants.AxisPaddingY"/>
/// to stay pixel-synchronized with <see cref="Drawing.GenericCoordinateTransform"/>.
/// </summary>
internal static class AxisScaleMath
{
    /// <summary>
    /// Resolves the effective Y scale mode for indicator sub-panels from the main chart's scale
    /// and the <c>InvertOscillator</c> user setting.
    /// </summary>
    public static PriceScaleType ResolveSubPanelScaleType(PriceScaleType mainPriceScale, bool invertOscillator)
        => (mainPriceScale == PriceScaleType.Inverted && invertOscillator)
            ? PriceScaleType.Inverted
            : PriceScaleType.Linear;

    /// <summary>
    /// Maps a data value onto a screen Y coordinate within <paramref name="area"/> according to <paramref name="spec"/>.
    /// Returns <see cref="float.NaN"/> when the area height is non-positive, the range is degenerate, or a
    /// logarithmic value is non-positive (never throws on boundary inputs).
    /// </summary>
    /// <remarks>
    /// <see cref="PriceScaleType.Percent"/> uses linear geometric projection identical to
    /// <see cref="Drawing.GenericCoordinateTransform"/>; percentage display conversion is handled separately in
    /// <see cref="FormatSpecValue"/>.
    /// </remarks>
    public static float ValueToScreenY(decimal value, Rect area, AxisScaleSpec spec)
    {
        if (area.Height <= 0 || spec.MaxValue <= spec.MinValue) return float.NaN;

        double paddingY = ChartConstants.AxisPaddingY;
        double availableHeight = area.Height - (paddingY * 2.0);
        if (availableHeight <= 0) availableHeight = 1.0;

        double offsetY = area.Top + area.Height - paddingY;

        if (spec.ScaleType == PriceScaleType.Log)
        {
            if (spec.MinValue <= 0m || value <= 0m) return float.NaN;

            double logMin = Math.Log((double)spec.MinValue);
            double logMax = Math.Log((double)spec.MaxValue);
            double logRange = logMax - logMin;
            if (!double.IsFinite(logRange) || logRange <= 0.0) return float.NaN;

            double scaleY = availableHeight / logRange;
            double logVal = Math.Log((double)value);
            double y = offsetY - (logVal - logMin) * scaleY;
            return double.IsFinite(y) ? (float)y : float.NaN;
        }

        decimal range = spec.MaxValue - spec.MinValue;
        double linearScaleY = availableHeight / (double)range;

        double resultY = spec.ScaleType == PriceScaleType.Inverted
            ? (area.Top + paddingY) + (double)(value - spec.MinValue) * linearScaleY
            : offsetY - (double)(value - spec.MinValue) * linearScaleY;

        return double.IsFinite(resultY) ? (float)resultY : float.NaN;
    }

    /// <summary>
    /// Maps a screen Y coordinate inside <paramref name="area"/> back to a data value under <paramref name="spec"/>.
    /// Returns <c>null</c> when the area height is non-positive, the range is degenerate, or a logarithmic
    /// inverse yields a non-finite or <see cref="decimal"/>-overflowing value.
    /// </summary>
    public static decimal? TryScreenYToValue(double screenY, Rect area, AxisScaleSpec spec)
    {
        if (!double.IsFinite(screenY) || area.Height <= 0 || spec.MaxValue <= spec.MinValue) return null;

        double paddingY = ChartConstants.AxisPaddingY;
        double availableHeight = area.Height - (paddingY * 2.0);
        if (availableHeight <= 0) availableHeight = 1.0;

        double offsetY = area.Top + area.Height - paddingY;

        if (spec.ScaleType == PriceScaleType.Log)
        {
            if (spec.MinValue <= 0m) return null;

            double logMin = Math.Log((double)spec.MinValue);
            double logMax = Math.Log((double)spec.MaxValue);
            double logRange = logMax - logMin;
            if (!double.IsFinite(logRange) || logRange <= 0.0) return null;

            double scaleY = availableHeight / logRange;
            double logVal = logMin + (offsetY - screenY) / scaleY;
            double expVal = Math.Exp(logVal);
            return ToSafeDecimal(expVal);
        }

        decimal range = spec.MaxValue - spec.MinValue;
        double linearScaleY = availableHeight / (double)range;
        if (!double.IsFinite(linearScaleY) || linearScaleY <= 0.0) return null;

        double delta = spec.ScaleType == PriceScaleType.Inverted
            ? (screenY - (area.Top + paddingY)) / linearScaleY
            : (offsetY - screenY) / linearScaleY;

        decimal? deltaDec = ToSafeDecimal(delta);
        if (!deltaDec.HasValue) return null;

        try
        {
            return spec.MinValue + deltaDec.Value;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Maps a numeric data value onto a horizontal screen X coordinate within <paramref name="area"/>
    /// using <see cref="ChartConstants.AxisPaddingX"/>.
    /// Returns <see cref="float.NaN"/> when bounds or logarithmic inputs are invalid.
    /// </summary>
    public static float ValueToScreenX(decimal value, Rect area, AxisScaleSpec spec)
    {
        if (area.Width <= 0 || spec.MaxValue <= spec.MinValue) return float.NaN;

        double paddingX = ChartConstants.AxisPaddingX;
        double availableWidth = area.Width - (paddingX * 2.0);
        if (availableWidth <= 0) availableWidth = 1.0;

        double originX = area.Left + paddingX;

        if (spec.ScaleType == PriceScaleType.Log)
        {
            if (spec.MinValue <= 0m || value <= 0m) return float.NaN;

            double logMin = Math.Log((double)spec.MinValue);
            double logMax = Math.Log((double)spec.MaxValue);
            double logRange = logMax - logMin;
            if (!double.IsFinite(logRange) || logRange <= 0.0) return float.NaN;

            double scaleX = availableWidth / logRange;
            double x = originX + (Math.Log((double)value) - logMin) * scaleX;
            return double.IsFinite(x) ? (float)x : float.NaN;
        }

        decimal range = spec.MaxValue - spec.MinValue;
        double linearScaleX = availableWidth / (double)range;
        double resultX = spec.ScaleType == PriceScaleType.Inverted
            ? (area.Right - paddingX) - (double)(value - spec.MinValue) * linearScaleX
            : originX + (double)(value - spec.MinValue) * linearScaleX;

        return double.IsFinite(resultX) ? (float)resultX : float.NaN;
    }

    /// <summary>
    /// Maps a horizontal screen X coordinate inside <paramref name="area"/> back to a data value under <paramref name="spec"/>.
    /// </summary>
    public static decimal? TryScreenXToValue(double screenX, Rect area, AxisScaleSpec spec)
    {
        if (!double.IsFinite(screenX) || area.Width <= 0 || spec.MaxValue <= spec.MinValue) return null;

        double paddingX = ChartConstants.AxisPaddingX;
        double availableWidth = area.Width - (paddingX * 2.0);
        if (availableWidth <= 0) availableWidth = 1.0;

        double originX = area.Left + paddingX;

        if (spec.ScaleType == PriceScaleType.Log)
        {
            if (spec.MinValue <= 0m) return null;

            double logMin = Math.Log((double)spec.MinValue);
            double logMax = Math.Log((double)spec.MaxValue);
            double logRange = logMax - logMin;
            if (!double.IsFinite(logRange) || logRange <= 0.0) return null;

            double scaleX = availableWidth / logRange;
            double logVal = logMin + (screenX - originX) / scaleX;
            return ToSafeDecimal(Math.Exp(logVal));
        }

        decimal range = spec.MaxValue - spec.MinValue;
        double linearScaleX = availableWidth / (double)range;
        if (!double.IsFinite(linearScaleX) || linearScaleX <= 0.0) return null;

        double delta = spec.ScaleType == PriceScaleType.Inverted
            ? ((area.Right - paddingX) - screenX) / linearScaleX
            : (screenX - originX) / linearScaleX;

        decimal? deltaDec = ToSafeDecimal(delta);
        if (!deltaDec.HasValue) return null;

        try
        {
            return spec.MinValue + deltaDec.Value;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Formats a value according to <paramref name="spec"/> using <see cref="CultureInfo.InvariantCulture"/>.
    /// </summary>
    /// <remarks>
    /// Percentage contract:
    /// <list type="bullet">
    /// <item>When <see cref="AxisScaleSpec.ReferenceValue"/> is non-null and non-zero, <paramref name="value"/> is treated as a raw metric and converted via <c>(value - reference) / reference * 100</c> with a <c>%</c> suffix.</item>
    /// <item>When <see cref="AxisScaleSpec.ReferenceValue"/> is null and (<see cref="AxisScaleSpec.IsPercentage"/> or <see cref="AxisScaleSpec.ScaleType"/> is <see cref="PriceScaleType.Percent"/>), <paramref name="value"/> is already a percentage value and is formatted directly with a <c>%</c> suffix.</item>
    /// </list>
    /// </remarks>
    public static string FormatSpecValue(decimal value, AxisScaleSpec spec, decimal step = 0m)
    {
        bool isPctMode = spec.IsPercentage || spec.ScaleType == PriceScaleType.Percent;
        int decimals = spec.FixedDecimalPlaces.HasValue
            ? Math.Clamp(spec.FixedDecimalPlaces.Value, 0, 6)
            : (isPctMode ? 2 : (step > 0m ? GetDecimalPlaces(step) : 2));

        decimal displayValue = value;
        if (spec.ReferenceValue is { } reference && reference != 0m)
        {
            displayValue = (value - reference) / reference * 100m;
            isPctMode = true;
        }

        string format = isPctMode
            ? decimals switch
            {
                0 => "+0;-0;0",
                1 => "+0.0;-0.0;0.0",
                2 => "+0.00;-0.00;0.00",
                3 => "+0.000;-0.000;0.000",
                4 => "+0.0000;-0.0000;0.0000",
                5 => "+0.00000;-0.00000;0.00000",
                _ => "+0.000000;-0.000000;0.000000"
            }
            : decimals switch
            {
                0 => "F0",
                1 => "F1",
                2 => "F2",
                3 => "F3",
                4 => "F4",
                5 => "F5",
                _ => "F6"
            };

        string formatted = displayValue.ToString(format, CultureInfo.InvariantCulture);
        string prefix = spec.Prefix ?? string.Empty;
        if (isPctMode)
        {
            return string.IsNullOrEmpty(prefix)
                ? string.Concat(formatted, "%")
                : string.Concat(prefix, formatted, "%");
        }

        return string.IsNullOrEmpty(prefix)
            ? formatted
            : string.Concat(prefix, formatted);
    }

    /// <summary>
    /// Computes a human-readable 1/2/5/10 power-of-ten step size for grid and axis ticks.
    /// </summary>
    public static decimal CalculateNiceStep(decimal roughStep)
    {
        if (roughStep == 0m) return 1m;

        double mag = Math.Floor(Math.Log10((double)roughStep));
        decimal powerOf10 = (decimal)Math.Pow(10, mag);
        decimal normalized = roughStep / powerOf10;

        decimal niceStep;
        if (normalized < 1.5m) niceStep = 1m;
        else if (normalized < 3m) niceStep = 2m;
        else if (normalized < 7m) niceStep = 5m;
        else niceStep = 10m;

        return niceStep * powerOf10;
    }

    /// <summary>
    /// Returns the decimal scale of <paramref name="step"/> clamped to [0, 6] (2 when non-positive).
    /// </summary>
    public static int GetDecimalPlaces(decimal step)
    {
        if (step <= 0m) return 2;

        Span<int> bits = stackalloc int[4];
        decimal.GetBits(step, bits);
        int scale = (bits[3] >> 16) & 0x7F;
        return Math.Clamp(scale, 0, 6);
    }

    private static decimal? ToSafeDecimal(double value)
    {
        if (!double.IsFinite(value) || value > (double)decimal.MaxValue || value < (double)decimal.MinValue)
        {
            return null;
        }

        try
        {
            return (decimal)value;
        }
        catch (OverflowException)
        {
            return null;
        }
    }
}
