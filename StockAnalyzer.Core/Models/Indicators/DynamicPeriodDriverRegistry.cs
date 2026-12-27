using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Linq;
using StockAnalyzer.Core.Models.Indicators.Advanced;
using StockAnalyzer.Core.Models.Indicators.Oscillators;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Backtest.Engine;

namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>Exact causal native bar-count outputs, not merely indicator types or units.</summary>
public static class DynamicPeriodDriverRegistry
{
    public static IReadOnlySet<(IndicatorType IndicatorType, string SeriesName)> EligibleSeries { get; } =
        new (IndicatorType, string)[]
        {
            (IndicatorType.HilbertTransform, IndicatorResult.MainSeriesName),
            (IndicatorType.FFTCycle, IndicatorResult.MainSeriesName),
            (IndicatorType.SSACycle, CoreSSACycleIndicator.DominantPeriodSeriesName),
            (IndicatorType.Autocorrelation, CoreAutocorrelationIndicator.DominantPeriodSeriesName),
            (IndicatorType.IFFTInstantaneousPhase, nameof(CoreIfftInstantaneousPhaseIndicator.LocalPeriod))
        }.ToFrozenSet();

    public static bool IsEligible(IndicatorType type, string? seriesName) =>
        seriesName is not null && EligibleSeries.Contains((type, seriesName));

    public static bool HasAnyEligibleSeries(IndicatorType type) =>
        EligibleSeries.Any(pair => pair.IndicatorType == type);
}

internal readonly record struct DynamicPeriodBinding(string DriverId, string SeriesName);

/// <summary>A calculation-local carrier. Nothing here enters persisted settings or a service singleton.</summary>
internal sealed class DynamicPeriodCalculationSettings(
    IReadOnlyList<CoreIndicatorSettings> settings,
    ImmutableDictionary<string, DynamicPeriodBinding> bindings) : IEnumerable<CoreIndicatorSettings>
{
    internal ImmutableDictionary<string, DynamicPeriodBinding> Bindings { get; } = bindings;
    public IEnumerator<CoreIndicatorSettings> GetEnumerator() => settings.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal readonly record struct DynamicPeriodResolution(IReadOnlyList<decimal?> Values, bool Native, string SeriesName)
{
    internal IReadOnlyList<decimal?> CalculatePeriods()
    {
        var smoothed = AdaptiveSmoothingHelper.SmoothDriverSeries(Values);
        return Native ? smoothed : AdaptiveSmoothingHelper.NormalizeDriverSeriesCausal(smoothed);
    }

    internal static DynamicPeriodResolution FromClose(IReadOnlyList<decimal?> values) =>
        new(values, false, nameof(CoreCandleData.Close));
}

internal static class DynamicPeriodSeriesResolver
{
    internal static string? RequestedSeries(CoreIndicatorSettings consumer, CoreIndicatorSettings? driver) =>
        !string.IsNullOrEmpty(consumer.DynamicPeriodOutputSeriesName)
            ? consumer.DynamicPeriodOutputSeriesName : driver?.OutputSeriesName;

    // The producer maps both Period and DominantPeriod to the same source. Resolve the
    // requested name here; actual availability and identity must still be proved on results.
    internal static string CanonicalRequest(CoreIndicatorSettings consumer, CoreIndicatorSettings driver)
    {
        string name = driver.TypeEnum is { } type
            ? IndicatorOutputSeriesResolver.Normalize(type, RequestedSeries(consumer, driver), driver.PriceSource)
            : RequestedSeries(consumer, driver) ?? IndicatorResult.MainSeriesName;
        if (driver.TypeEnum == IndicatorType.Autocorrelation &&
            (name == IndicatorResult.MainSeriesName || name == CoreAutocorrelationIndicator.PeriodSeriesName))
        {
            return CoreAutocorrelationIndicator.DominantPeriodSeriesName;
        }
        return name;
    }

    internal static DynamicPeriodResolution Resolve(CoreIndicatorSettings consumer,
        CoreIndicatorSettings? driver, IIndicatorResult? result, DynamicPeriodBinding? binding,
        Func<IReadOnlyList<decimal?>> close)
    {
        if (result is not { IsSuccessful: true })
            return new(Array.Empty<decimal?>(), false, IndicatorResult.MainSeriesName);

        var type = driver?.TypeEnum;
        string? requested = RequestedSeries(consumer, driver);
        // This guard is independent of consent and precedes any native classification.
        if (type is { } t && BacktestIndicatorEligibility.IsNonCausalSeries(t, requested))
            return DynamicPeriodResolution.FromClose(close());

        bool opted = binding.HasValue && driver is not null &&
            binding.Value.DriverId == driver.Id && binding.Value.SeriesName == CanonicalRequest(consumer, driver);
        if (!opted)
        {
            // Exact legacy resolution, including case-insensitive result lookup and the
            // historical Autocorrelation default/Main redirect.
            var vals = !string.IsNullOrEmpty(requested) ? result.GetSeries(requested) : result.MainValues;
            if (vals.Count == 0 && !string.IsNullOrEmpty(requested) && requested != IndicatorResult.MainSeriesName)
                vals = result.MainValues;
            if (type == IndicatorType.Autocorrelation && (string.IsNullOrEmpty(requested) || requested == IndicatorResult.MainSeriesName))
            {
                var period = result.GetSeries(CoreAutocorrelationIndicator.PeriodSeriesName);
                if (period.Count == 0) period = result.GetSeries(CoreAutocorrelationIndicator.DominantPeriodSeriesName);
                if (period.Count > 0) vals = period;
            }
            return new(vals, AdaptiveSmoothingHelper.IsPeriodNativeDriverType(type), requested ?? IndicatorResult.MainSeriesName);
        }

        string canonical = binding!.Value.SeriesName;
        string normalized = type is { } k
            ? IndicatorOutputSeriesResolver.Normalize(k, requested, driver!.PriceSource)
            : canonical;

        if (type is { } normalizedType && BacktestIndicatorEligibility.IsNonCausalSeries(normalizedType, normalized))
            return DynamicPeriodResolution.FromClose(close());

        IReadOnlyList<decimal?> series;
        bool proven;
        if (type == IndicatorType.Autocorrelation && canonical == CoreAutocorrelationIndicator.DominantPeriodSeriesName &&
            (normalized == IndicatorResult.MainSeriesName || normalized == CoreAutocorrelationIndicator.PeriodSeriesName))
        {
            var period = result.GetSeries(CoreAutocorrelationIndicator.PeriodSeriesName);
            var dominant = result.GetSeries(CoreAutocorrelationIndicator.DominantPeriodSeriesName);
            // Only default/Main requests get the legacy redirect. A specifically
            // selected but absent Period must normalize the ordinary Main fallback.
            series = normalized == IndicatorResult.MainSeriesName && period.Count == 0 ? dominant : period;
            proven = series.Count > 0 && ReferenceEquals(series, dominant);
        }
        else
        {
            series = result.GetSeries(normalized);
            proven = series.Count > 0 && result.SeriesNames.Contains(normalized, StringComparer.Ordinal);
        }

        if (series.Count == 0) return new(result.MainValues, false, IndicatorResult.MainSeriesName);
        return new(series, proven && type is { } eligibleType && driver!.IsEnabled &&
            consumer.Id != driver.Id && consumer.IsEnabled &&
            DynamicPeriodDriverRegistry.IsEligible(eligibleType, canonical), canonical);
    }
}
