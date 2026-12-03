using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>
/// Coarse complexity classification for heavy profile-aware indicators.
/// </summary>
public enum IndicatorComplexityClass
{
    Linear,
    LogLinear,
    RunLengthLinear,
    IterativeRefit,
    Quadratic
}

/// <summary>
/// Resource budget metadata declared by an <see cref="IProfileAwareIndicator"/> implementation.
/// </summary>
public sealed record IndicatorResourceMetadata(
    IndicatorComplexityClass Complexity,
    int BytesPerElement,
    int? SafePeriodHardCap = null)
{
    public static IndicatorResourceMetadata Default { get; } =
        new(IndicatorComplexityClass.Linear, BytesPerElement: 32, SafePeriodHardCap: null);
}

/// <summary>
/// Contract for heavy statistical or spectral indicators capable of running with dynamic resource budgets
/// from <see cref="ResolvedPerformanceResources"/> and emitting non-blocking advisory soft warnings.
/// Existing parameterless <see cref="ICoreIndicator.Calculate(IReadOnlyList{CoreCandleData})"/> retains static limits.
/// </summary>
public interface IProfileAwareIndicator : ICoreIndicator
{
    /// <summary>
    /// Complexity and per-indicator hard cap metadata used during profile budget enforcement.
    /// </summary>
    IndicatorResourceMetadata ResourceMetadata => IndicatorResourceMetadata.Default;

    /// <summary>
    /// Applies parameters without triggering static parameter bounds validation;
    /// dynamic ceiling validation is performed inside <see cref="CalculateWithProfile"/>.
    /// </summary>
    void ConfigureUnchecked(CoreIndicatorParameterBase parameters) => Configure(parameters);

    IIndicatorResult CalculateWithProfile(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a chained series calculation under dynamic <see cref="ResolvedPerformanceResources"/> limits.
    /// Defaults to static <see cref="ICoreIndicator.CalculateSeries"/> for indicators without series profile support.
    /// </summary>
    IIndicatorResult CalculateSeriesWithProfile(
        IReadOnlyList<decimal?> series,
        ResolvedPerformanceResources resources,
        IReadOnlyList<decimal?>? dynamicPeriods = null,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
        => CalculateSeries(series, dynamicPeriods);
}

/// <summary>
/// Shared validation and soft-warning diagnostics helper for <see cref="IProfileAwareIndicator"/> implementations.
/// </summary>
public static class IndicatorDynamicBudgetHelper
{
    /// <summary>
    /// Validates <paramref name="requestedPeriod"/> against the dynamic ceiling in <paramref name="resources"/>
    /// (preserving mathematical floor <paramref name="minPeriod"/>) and records a non-blocking
    /// <see cref="SettingBandValidation"/> warning when exceeding <c>HeavyIndicatorSoftWarningPeriod</c>.
    /// </summary>
    public static bool TryValidatePeriodBudget(
        string indicatorName,
        string parameterName,
        int requestedPeriod,
        int minPeriod,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings,
        out string? errorMessage)
        => TryValidatePeriodBudget(
            indicatorName,
            parameterName,
            requestedPeriod,
            minPeriod,
            resources,
            warnings,
            metadata: null,
            out errorMessage);

    /// <summary>
    /// Validates <paramref name="requestedPeriod"/> against both <paramref name="resources"/> and
    /// any per-indicator <see cref="IndicatorResourceMetadata.SafePeriodHardCap"/>.
    /// </summary>
    public static bool TryValidatePeriodBudget(
        string indicatorName,
        string parameterName,
        int requestedPeriod,
        int minPeriod,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings,
        IndicatorResourceMetadata? metadata,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(resources);
        errorMessage = null;

        int hardMax = Math.Max(minPeriod, resources.MaxIndicatorPeriod.Value);
        if (metadata?.SafePeriodHardCap is int safeCap)
        {
            hardMax = Math.Max(minPeriod, Math.Min(hardMax, safeCap));
        }

        if (requestedPeriod < minPeriod || requestedPeriod > hardMax)
        {
            errorMessage = $"{indicatorName} {parameterName} ({requestedPeriod}) must be between {minPeriod} and dynamic limit {hardMax}.";
            return false;
        }

        int softMax = Math.Clamp(resources.HeavyIndicatorSoftWarningPeriod.Value, minPeriod, hardMax);
        if (warnings is not null && requestedPeriod > softMax)
        {
            var softBand = new SettingBand(minPeriod, hardMax, minPeriod, softMax);
            SettingBandValidation.Check(
                indicatorName,
                parameterName,
                softBand,
                requestedPeriod,
                "bars",
                "large windows increase calculation time and working buffer usage",
                warnings);
        }

        return true;
    }
}
