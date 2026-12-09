using System;
using System.Collections.Generic;
using System.Threading;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>
/// Shared base class for <see cref="CoreIndicatorBase"/>-derived indicators that implement
/// <see cref="IProfileAwareIndicator"/>, consolidating guarded profile execution, series delegation,
/// and synchronous fallback while keeping each indicator's parameter configuration intact.
/// </summary>
public abstract class CoreProfileAwareIndicatorBase : CoreIndicatorBase, IProfileAwareIndicator
{
    public virtual IndicatorResourceMetadata ResourceMetadata => IndicatorResourceMetadata.Default;

    public abstract void ConfigureUnchecked(CoreIndicatorParameterBase parameters);

    public virtual IIndicatorResult CalculateWithProfile(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources resources,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return CalculateGuardedWithProfile(
            candles,
            (c, ct) => CalculateProfileCore(c, resources, warnings, ct),
            cancellationToken,
            warnings);
    }

    public virtual IIndicatorResult CalculateSeriesWithProfile(
        IReadOnlyList<decimal?> series,
        ResolvedPerformanceResources resources,
        IReadOnlyList<decimal?>? dynamicPeriods = null,
        ICollection<string>? warnings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resources);
        return CalculateSeriesViaCandleRunner(series, c => CalculateWithProfile(c, resources, warnings, cancellationToken));
    }

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles)
        => CalculateProfileCore(candles, resources: null, warnings: null, CancellationToken.None);

    protected override IIndicatorResult CalculateCore(IReadOnlyList<CoreCandleData> candles, CancellationToken cancellationToken)
        => CalculateProfileCore(candles, resources: null, warnings: null, cancellationToken);

    protected abstract IIndicatorResult CalculateProfileCore(
        IReadOnlyList<CoreCandleData> candles,
        ResolvedPerformanceResources? resources,
        ICollection<string>? warnings,
        CancellationToken cancellationToken);
}
