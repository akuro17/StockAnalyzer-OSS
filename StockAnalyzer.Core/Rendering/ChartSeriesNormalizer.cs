using System;
using StockAnalyzer.Core.Models;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Normalization mode applied to a drawn candle close series prior to chart rendering.
/// </summary>
public enum ChartNormalizationMode
{
    /// <summary>Raw close prices without normalization (preserves synthetic zero or negative prices as-is).</summary>
    None = 0,

    /// <summary>Indexed to 100 at the first drawn bar: 100 + ((Close - BaseClose) * 100 / BaseClose).</summary>
    Index100 = 1,

    /// <summary>Percentage change relative to the first drawn bar: (Close - BaseClose) * 100 / BaseClose.</summary>
    PercentChange = 2
}

/// <summary>
/// Outcome of normalizing a candle close series into a caller-supplied destination span.
/// </summary>
public readonly record struct ChartNormalizationResult(
    bool IsSuccess,
    int WrittenCount,
    decimal? BaseClose,
    string? FailureCode,
    string? WarningCode)
{
    /// <summary>Creates a successful normalization result.</summary>
    public static ChartNormalizationResult Success(int writtenCount, decimal baseClose, string? warningCode = null)
        => new(true, writtenCount, baseClose, null, warningCode);

    /// <summary>Creates a failed normalization result with a machine-readable failure code.</summary>
    public static ChartNormalizationResult Failure(string failureCode)
        => new(false, 0, null, failureCode, null);
}

/// <summary>
/// Zero-allocation, decimal-precision normalizer for candle close series.
/// </summary>
public static class ChartSeriesNormalizer
{
    /// <summary>Failure code returned when the drawn slice has fewer bars than <c>minBarsToRender</c>.</summary>
    public const string InsufficientBarsCode = "INSUFFICIENT_BARS";

    /// <summary>Failure code returned when the base close is non-positive or an arithmetic overflow occurs.</summary>
    public const string InvalidBaseValueCode = "INVALID_BASE_VALUE";

    /// <summary>Warning code returned when the drawn slice has fewer bars than <c>requestedBarCount</c> while still renderable.</summary>
    public const string InsufficientBarsPartialWarningCode = "INSUFFICIENT_BARS_PARTIAL";

    private const decimal MulSafeThreshold = decimal.MaxValue / 100m;

    /// <summary>
    /// Normalizes the close values of <paramref name="drawn"/> into <paramref name="destination"/> using decimal arithmetic.
    /// When <paramref name="mode"/> is <see cref="ChartNormalizationMode.None"/>, raw close values (including synthetic zero or negative prices) are copied as-is.
    /// When the returned result has <see cref="ChartNormalizationResult.IsSuccess"/> equal to <c>false</c>,
    /// the contents of <paramref name="destination"/> are undefined and must not be read.
    /// </summary>
    public static ChartNormalizationResult Normalize(
        ReadOnlySpan<CandleData> drawn,
        Span<decimal> destination,
        ChartNormalizationMode mode,
        int minBarsToRender,
        int? requestedBarCount)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown chart normalization mode.");
        }

        if (minBarsToRender < AiChartLayoutOptions.DefaultMinBarsToRender)
        {
            throw new ArgumentOutOfRangeException(
                nameof(minBarsToRender),
                minBarsToRender,
                $"Minimum bars to render must be at least {AiChartLayoutOptions.DefaultMinBarsToRender}.");
        }

        if (requestedBarCount is < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(requestedBarCount), requestedBarCount, "Requested bar count must be at least 1 when specified.");
        }

        if (destination.Length < drawn.Length)
        {
            throw new ArgumentException("Destination span length must be at least the drawn span length.", nameof(destination));
        }

        if (drawn.Length < minBarsToRender)
        {
            return ChartNormalizationResult.Failure(InsufficientBarsCode);
        }

        string? warning = requestedBarCount is { } requested && drawn.Length < requested
            ? InsufficientBarsPartialWarningCode
            : null;

        if (mode == ChartNormalizationMode.None)
        {
            for (int i = 0; i < drawn.Length; i++)
            {
                destination[i] = drawn[i].Close;
            }

            return ChartNormalizationResult.Success(drawn.Length, drawn[0].Close, warning);
        }

        decimal baseClose = drawn[0].Close;
        if (baseClose <= 0m)
        {
            return ChartNormalizationResult.Failure(InvalidBaseValueCode);
        }

        try
        {
            checked
            {
                for (int i = 0; i < drawn.Length; i++)
                {
                    decimal diff = drawn[i].Close - baseClose;
                    decimal pct = Math.Abs(diff) <= MulSafeThreshold
                        ? (diff * 100m) / baseClose
                        : (diff / baseClose) * 100m;

                    destination[i] = mode == ChartNormalizationMode.Index100
                        ? 100m + pct
                        : pct;
                }
            }
        }
        catch (OverflowException)
        {
            return ChartNormalizationResult.Failure(InvalidBaseValueCode);
        }

        return ChartNormalizationResult.Success(drawn.Length, baseClose, warning);
    }
}
