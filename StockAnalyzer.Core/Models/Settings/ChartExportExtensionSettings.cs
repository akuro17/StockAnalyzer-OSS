using System;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Export;

namespace StockAnalyzer.Core.Models.Settings;

/// <summary>
/// Persisted default preferences for extended chart image export features
/// (transparent background, indicator-only export target, normalization window, and baseline styling).
/// All properties are nullable so omitted values fall back to runtime defaults.
/// </summary>
public sealed record ChartExportExtensionSettings
{
    /// <summary>Minimum allowed value for <see cref="DefaultNormalizationBars"/>.</summary>
    public const int MinNormalizationBars = 2;

    /// <summary>Maximum allowed value for <see cref="DefaultNormalizationBars"/>.</summary>
    public const int MaxNormalizationBars = 5000;

    /// <summary>Default preference for transparent PNG/WebP chart image background.</summary>
    public bool? UseTransparentBackground { get; init; } = null;

    /// <summary>Default export target mode (full chart, selected indicator, or all active indicators).</summary>
    public ChartExportTargetMode? TargetMode { get; init; } = null;

    /// <summary>Default Y-axis scale mode for standalone indicator export ("IndicatorAuto" or "PriceRange").</summary>
    public string? IndicatorYAxisScaleMode { get; init; } = null;

    /// <summary>
    /// Deprecated, reserved user-settings bar count retained only for serialized compatibility.
    /// Values below 2 reset to <c>null</c>; values above 5000 clamp to <c>5000</c>.
    /// MCP tools and CLI export ignore it. Configure <c>AiIntegration:DefaultNormalizationBars</c> or pass explicit <c>barCount</c> instead.
    /// </summary>
    public int? DefaultNormalizationBars { get; init; } = null;

    /// <summary>Default color string for segments above the baseline.</summary>
    public string? BaselineAboveColor { get; init; } = null;

    /// <summary>Default color string for segments below the baseline.</summary>
    public string? BaselineBelowColor { get; init; } = null;

    /// <summary>Default color string for the horizontal baseline guide line.</summary>
    public string? BaselineLineColor { get; init; } = null;

    /// <summary>Default line style for the horizontal baseline guide line ("Solid", "Dashed", or "Dotted").</summary>
    public string? BaselineLineStyle { get; init; } = null;

    /// <summary>
    /// Validates and normalizes all fields: invalid values reset to <c>null</c>, and
    /// <see cref="DefaultNormalizationBars"/> resets values below <c>2</c> to <c>null</c> and clamps values above <c>5000</c> to <c>5000</c>.
    /// </summary>
    public ChartExportExtensionSettings Validate()
    {
        return new ChartExportExtensionSettings
        {
            UseTransparentBackground = UseTransparentBackground,
            TargetMode = TargetMode is { } mode && Enum.IsDefined(mode) ? mode : null,
            IndicatorYAxisScaleMode = NormalizeIndicatorYAxisScaleMode(IndicatorYAxisScaleMode),
            DefaultNormalizationBars = DefaultNormalizationBars switch
            {
                null or < MinNormalizationBars => null,
                > MaxNormalizationBars => MaxNormalizationBars,
                var value => value
            },
            BaselineAboveColor = SanitizeColor(BaselineAboveColor),
            BaselineBelowColor = SanitizeColor(BaselineBelowColor),
            BaselineLineColor = SanitizeColor(BaselineLineColor),
            BaselineLineStyle = NormalizeBaselineLineStyle(BaselineLineStyle)
        };
    }

    private static string? NormalizeIndicatorYAxisScaleMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
        if (trimmed.Equals("IndicatorAuto", StringComparison.OrdinalIgnoreCase))
        {
            return "IndicatorAuto";
        }

        if (trimmed.Equals("PriceRange", StringComparison.OrdinalIgnoreCase))
        {
            return "PriceRange";
        }

        return null;
    }

    private static string? NormalizeBaselineLineStyle(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        ReadOnlySpan<char> trimmed = value.AsSpan().Trim();
        if (trimmed.Equals("Solid", StringComparison.OrdinalIgnoreCase))
        {
            return "Solid";
        }

        if (trimmed.Equals("Dashed", StringComparison.OrdinalIgnoreCase))
        {
            return "Dashed";
        }

        if (trimmed.Equals("Dotted", StringComparison.OrdinalIgnoreCase))
        {
            return "Dotted";
        }

        return null;
    }

    private static string? SanitizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return HexColorParser.TryParse(value, out _, out _)
            ? value.Trim()
            : null;
    }
}
