using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services.Export;

namespace StockAnalyzer.Core.Rendering;

/// <summary>
/// Shared Core policy for opt-in VolumeMA overlay routing into the volume panel,
/// pre-calculation safety validation, renderer input validation, and clipping disclosure.
/// </summary>
public static class AiChartVolumeLinePolicy
{
    public const string VolumePanelId = "volume";

    public const string ClippingNote =
        "Part or all of the VolumeMA lines were clipped because values exceeded the volume axis maximum.";

    public const string DisallowedOverridesErrorMessage =
        "'overlayVolumeMA' true requires plain raw-volume VolumeMA inputs without priceSource, chaining, dynamic period, or targetSymbol overrides.";

    public const string MissingVolumeMAErrorMessage =
        "'overlayVolumeMA' true requires at least one VolumeMA entry in 'oscillators'.";

    public static bool IsVolumeMovingAverage(IndicatorType type) => type == IndicatorType.VolumeMA;

    public static bool IsVolumeMovingAverage(string? typeName)
        => Enum.TryParse(typeName, out IndicatorType type) && IsVolumeMovingAverage(type);

    public static int CountPhysicalOscillators(
        IReadOnlyList<ChartBatchIndicatorInput> indicators,
        int overlayCount,
        bool overlayVolumeMA)
        => CountPhysicalOscillators(
            indicators,
            overlayCount,
            overlayVolumeMA,
            static ind => ind.IsOverlay,
            static ind => ind.IndicatorTypeName);

    public static int CountPhysicalOscillators<T>(
        IReadOnlyList<T> indicators,
        int overlayCount,
        bool overlayVolumeMA,
        Func<T, bool> isOverlay,
        Func<T, string?> getTypeName)
    {
        ArgumentNullException.ThrowIfNull(indicators);
        ArgumentNullException.ThrowIfNull(isOverlay);
        ArgumentNullException.ThrowIfNull(getTypeName);

        if (!overlayVolumeMA)
        {
            return Math.Max(0, indicators.Count - overlayCount);
        }

        int count = 0;
        for (int i = overlayCount; i < indicators.Count; i++)
        {
            T item = indicators[i];
            if (!isOverlay(item) && IsVolumeMovingAverage(getTypeName(item)))
            {
                continue;
            }

            count++;
        }

        return count;
    }

    public static bool TryValidateOverlayCompatibility(
        bool includeVolume,
        bool hasComparisonSeries,
        AiChartPreset? preset,
        bool exportIndicatorsSeparately,
        ChartType? chartType,
        AiChartPrimarySeriesType seriesType,
        out string? errorMessage)
    {
        if (!includeVolume)
        {
            errorMessage = "'overlayVolumeMA' true requires effective 'includeVolume' to be true.";
            return false;
        }

        if (hasComparisonSeries
            || preset == AiChartPreset.Sparkline
            || exportIndicatorsSeparately
            || chartType.HasValue
            || seriesType != AiChartPrimarySeriesType.Candlestick)
        {
            errorMessage = "'overlayVolumeMA' true requires a standard Candlestick chart without comparisonSeries, Sparkline, chartType, or exportIndicatorsSeparately.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    public static bool TryValidateRendererCompatibility(
        AiChartPrimarySeriesType seriesType,
        AiChartPreset? preset,
        ChartType? chartType,
        bool hasNativeVolume,
        out string? errorMessage)
    {
        if (seriesType != AiChartPrimarySeriesType.Candlestick)
        {
            errorMessage = $"VolumeLines cannot be included when seriesType is {seriesType}.";
            return false;
        }

        if (preset == AiChartPreset.Sparkline)
        {
            errorMessage = "VolumeLines cannot be combined with Sparkline preset.";
            return false;
        }

        if (chartType.HasValue)
        {
            errorMessage = "VolumeLines cannot be combined with typed chartType.";
            return false;
        }

        if (hasNativeVolume)
        {
            errorMessage = "VolumeLines cannot be combined with native volume geometry.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    public static bool HasDisallowedVolumeInputOverrides(ChartBatchIndicatorInput indicator)
    {
        ArgumentNullException.ThrowIfNull(indicator);

        if (indicator.HasDisallowedVolumeInputOverrides
            || !string.IsNullOrEmpty(indicator.SourceId)
            || !string.IsNullOrEmpty(indicator.SourceSeries)
            || !string.IsNullOrEmpty(indicator.DynamicId)
            || !string.IsNullOrEmpty(indicator.TargetSymbol))
        {
            return true;
        }

        for (int i = 0; i < indicator.StyleHashParameters.Count; i++)
        {
            string key = indicator.StyleHashParameters[i].Key;
            if (string.Equals(key, "input.pricesource", StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, "input.dynamicperiodoutputseriesname", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryValidateOverlayOscillators(
        int startIndex,
        int endExclusive,
        Func<int, bool> isCandidateVolumeMA,
        Func<int, bool> hasDisallowedOverrides,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(isCandidateVolumeMA);
        ArgumentNullException.ThrowIfNull(hasDisallowedOverrides);

        int volumeMACount = 0;
        for (int i = startIndex; i < endExclusive; i++)
        {
            if (!isCandidateVolumeMA(i))
            {
                continue;
            }

            volumeMACount++;
            if (hasDisallowedOverrides(i))
            {
                errorMessage = DisallowedOverridesErrorMessage;
                return false;
            }
        }

        if (volumeMACount == 0)
        {
            errorMessage = MissingVolumeMAErrorMessage;
            return false;
        }

        errorMessage = null;
        return true;
    }

    public static int ResolveVolumeMAPeriod(object? parameterObject)
        => parameterObject is CoreSmaParameter sma ? sma.Period : 20;

    /// <summary>
    /// Validates that the loaded candle window contains no negative volumes and that every <paramref name="period"/>-bar
    /// sliding sum fits within <see cref="long.MaxValue"/> using a decimal running accumulator without per-bar allocations.
    /// </summary>
    public static bool ValidateVolumeWindowForMA(
        IReadOnlyList<CoreCandleData> candles,
        int period,
        CancellationToken cancellationToken,
        out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(candles);
        cancellationToken.ThrowIfCancellationRequested();

        if (period <= 0)
        {
            failureReason = "VolumeMA period must be positive.";
            return false;
        }

        for (int i = 0; i < candles.Count; i++)
        {
            if (candles[i].Volume < 0)
            {
                failureReason = "Volume cannot be negative for VolumeMA calculation.";
                return false;
            }
        }

        if (candles.Count < period)
        {
            failureReason = null;
            return true;
        }

        decimal sum = 0m;
        for (int i = 0; i < period; i++)
        {
            sum += candles[i].Volume;
        }

        if (sum > long.MaxValue)
        {
            failureReason = "Volume sum exceeds Int64 range for VolumeMA calculation.";
            return false;
        }

        for (int i = period; i < candles.Count; i++)
        {
            sum -= candles[i - period].Volume;
            sum += candles[i].Volume;
            if (sum > long.MaxValue)
            {
                failureReason = "Volume sum exceeds Int64 range for VolumeMA calculation.";
                return false;
            }
        }

        failureReason = null;
        return true;
    }

    /// <summary>
    /// Validates <see cref="AiChartImageRequest.VolumeLines"/> before rendering starts.
    /// </summary>
    public static void ValidateVolumeLines(
        IReadOnlyList<AiChartOscillator>? volumeLines,
        bool includeVolume,
        int remainingOscillatorCount,
        int barCount)
    {
        if (volumeLines is null || volumeLines.Count == 0)
        {
            return;
        }

        if (!includeVolume)
        {
            throw new ArgumentException("VolumeLines require IncludeVolume to be true.", nameof(volumeLines));
        }

        if (remainingOscillatorCount + volumeLines.Count > AiChartImageStyle.MaxOscillatorPanels)
        {
            throw new ArgumentException(
                $"Combined oscillator and volume-overlay indicator count ({remainingOscillatorCount + volumeLines.Count}) exceeds the limit {AiChartImageStyle.MaxOscillatorPanels}.",
                nameof(volumeLines));
        }

        for (int i = 0; i < volumeLines.Count; i++)
        {
            AiChartOscillator? line = volumeLines[i];
            if (line is null)
            {
                throw new ArgumentException($"VolumeLines[{i}] must not be null.", nameof(volumeLines));
            }

            if (line.Type != IndicatorType.VolumeMA)
            {
                throw new ArgumentException($"VolumeLines[{i}] ('{line.Id}') must have Type {nameof(IndicatorType.VolumeMA)}.", nameof(volumeLines));
            }

            if (line.HistogramValues is not null)
            {
                throw new ArgumentException($"VolumeLines[{i}] ('{line.Id}') cannot carry histogram values.", nameof(volumeLines));
            }

            if (line.FixedMin.HasValue || line.FixedMax.HasValue || line.IncludeZeroBaseline)
            {
                throw new ArgumentException($"VolumeLines[{i}] ('{line.Id}') cannot override fixed bounds or zero baseline.", nameof(volumeLines));
            }

            if (line.Series is null || line.Series.Count != 1 || line.Series[0] is null
                || !string.Equals(line.Series[0].Name, IndicatorResult.MainSeriesName, StringComparison.Ordinal)
                || line.Series[0].Values is null)
            {
                throw new ArgumentException($"VolumeLines[{i}] ('{line.Id}') must contain exactly one '{IndicatorResult.MainSeriesName}' series.", nameof(volumeLines));
            }

            IReadOnlyList<decimal?> values = line.Series[0].Values;
            if (values.Count != barCount)
            {
                throw new ArgumentException($"VolumeLines[{i}] ('{line.Id}') has {values.Count} values for {barCount} drawn bars.", nameof(volumeLines));
            }

            for (int j = 0; j < values.Count; j++)
            {
                if (values[j] is < 0m)
                {
                    throw new ArgumentException($"VolumeLines[{i}] ('{line.Id}') contains a negative sample at index {j}.", nameof(volumeLines));
                }
            }
        }
    }

    /// <summary>
    /// Returns true if any non-null value across <paramref name="volumeLines"/> is strictly greater than <paramref name="volumeAxisMax"/>.
    /// Equality never triggers clipping.
    /// </summary>
    public static bool HasClippedVolumeLine(IReadOnlyList<AiChartOscillator> volumeLines, decimal volumeAxisMax)
    {
        ArgumentNullException.ThrowIfNull(volumeLines);

        for (int i = 0; i < volumeLines.Count; i++)
        {
            IReadOnlyList<decimal?> values = volumeLines[i].Series[0].Values;
            for (int j = 0; j < values.Count; j++)
            {
                if (values[j] is { } v && v > volumeAxisMax)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
