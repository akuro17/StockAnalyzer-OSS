using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.Rendering;

/// <summary>Input from the existing symbol and session resolvers, not a new normalization of ticker or calendar identity.</summary>
internal sealed record ComparisonRenderSource(
    string CanonicalSymbol,
    ResolvedChartRenderSpec Chart,
    string NativeCurrency,
    ImmutableArray<ComparisonObservation> Observations,
    string? Color = null,
    bool Visible = true);

/// <summary>One shared date/price domain, with original primary/member order and explicit absence per series.</summary>
internal sealed class PreparedNormalizedComparison(
    DateOnly? anchor, ChartNormalizationMode unit, DateOnly[] dates, NormalizedComparisonSeries[] series,
    string? errorCode, IDisposable? lease) : IDisposable
{
    private IDisposable? _lease = lease;

    internal DateOnly? Anchor { get; } = anchor;
    internal ChartNormalizationMode Unit { get; } = unit;
    internal IReadOnlyList<DateOnly> Dates { get; } = Array.AsReadOnly(dates);
    internal IReadOnlyList<NormalizedComparisonSeries> Series { get; } = Array.AsReadOnly(series);
    private readonly Dictionary<int, NormalizedComparisonSeries> _heikinAshi = new();
    internal NormalizedComparisonSeries DisplayMember(int index)
    {
        var raw = Series[index];
        if (raw.Omission is not null || raw.Chart.ChartType != ChartType.HeikinAshi) return raw;
        lock (_heikinAshi)
        {
            if (!_heikinAshi.TryGetValue(index, out var cached))
                _heikinAshi[index] = cached = raw with { Authority = NormalizedComparisonSeries.BuildHeikinAshiAuthority(raw.Authority, raw.WindowEnd) };
            return cached;
        }
    }

    internal string PrimarySymbol => Series[0].CanonicalSymbol;
    internal string? ErrorCode { get; } = errorCode;
    internal int? GapCount(int memberIndex) => Series[memberIndex].Omission.HasValue
        ? null : Dates.Count - Series[memberIndex].VisibleObservationCount;

    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();
}

/// <summary>Internal comparison preparation only. The legacy close-only calculator is not a dependency.</summary>
internal static class ComparisonRenderContract
{
    internal const string NoComparableSeriesCode = "NO_COMPARABLE_SERIES";
    internal const string IncompatibleAxisCode = "INCOMPATIBLE_AXIS_KIND";

    internal static PreparedNormalizedComparison Prepare(
        ImmutableArray<ComparisonRenderSource> orderedSources,
        DateOnly? windowStart, DateOnly? windowEnd,
        IResourceBudgetCoordinator budget,
        ChartNormalizationMode mode = ChartNormalizationMode.Index100,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(budget);
        cancellationToken.ThrowIfCancellationRequested();
        if (orderedSources.IsDefaultOrEmpty)
            throw new ArgumentException("At least one authoritative symbol is required.", nameof(orderedSources));
        if (mode is not (ChartNormalizationMode.Index100 or ChartNormalizationMode.PercentChange))
            throw new ArgumentOutOfRangeException(nameof(mode), "A normalized common axis is required.");
        if (windowStart > windowEnd)
            throw new ArgumentException("The comparison window is reversed.", nameof(windowStart));

        DateOnly? firstVisible = null;
        foreach (ComparisonRenderSource source in orderedSources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source is null || source.Chart is null || string.IsNullOrWhiteSpace(source.CanonicalSymbol)
                || source.Observations.IsDefault)
                throw new ArgumentException("Unresolved symbol, chart, or observation owner.", nameof(orderedSources));

            if (source.Chart.AxisKind != ChartRenderAxisKind.Time
                || source.Chart.ChartType is not (ChartType.Candlestick or ChartType.OHLCBar or ChartType.HeikinAshi
                    or ChartType.Line or ChartType.Area or ChartType.Dot or ChartType.Invisible))
                throw new AiChartRenderException(IncompatibleAxisCode, "Comparison requires a supported time-domain chart type.");

            ValidateSessions(source.Observations, cancellationToken);
            if (!source.Observations.IsEmpty)
            {
                DateOnly date = source.Observations[0].SessionDate;
                if ((!windowEnd.HasValue || date <= windowEnd.Value) && (!firstVisible.HasValue || date < firstVisible.Value))
                    firstVisible = date;
            }
        }

        // Compare already-canonical identities, never infer an alias. Reject before processing any numbers.
        for (int i = 0; i < orderedSources.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int j = 0; j < i; j++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.Equals(orderedSources[i].CanonicalSymbol, orderedSources[j].CanonicalSymbol, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException(
                        $"Duplicate canonical symbol '{orderedSources[j].CanonicalSymbol}' at input positions {j + 1} and {i + 1}.",
                        nameof(orderedSources));
            }
        }

        DateOnly? anchor = windowStart ?? firstVisible;
        long maxVisible = 0;
        if (anchor is { } dateAnchor)
        {
            foreach (ComparisonRenderSource source in orderedSources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (first, last) = Window(source.Observations, dateAnchor, windowEnd);
                maxVisible = checked(maxVisible + last - first);
            }
        }

        // Charge candidate union scratch and compacted dates together, plus the per-symbol result array.
        // Raw immutable histories are borrowed rather than cloned; future prices are not materialized.
        long payload = checked((long)orderedSources.Length * Unsafe.SizeOf<NormalizedComparisonSeries>()
            + maxVisible * 2L * Unsafe.SizeOf<DateOnly>());
        foreach (var source in orderedSources)
            if (source.Chart.ChartType == ChartType.HeikinAshi)
                payload = checked(payload + source.Observations.Length * (long)Unsafe.SizeOf<ComparisonObservation>());
        if (maxVisible > Array.MaxLength || !budget.TryAcquire(payload, out IDisposable? lease) || lease is null)
            throw new AiChartRenderException(ChartTypeSeriesBuilder.LimitExceededCode, "Shared memory budget refused comparison preparation.");

        try
        {
            var members = new NormalizedComparisonSeries[orderedSources.Length];
            var union = new DateOnly[(int)maxVisible];
            int visibleCount = 0;
            for (int i = 0; i < orderedSources.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ComparisonRenderSource source = orderedSources[i];
                var observations = source.Observations;
                PriorObservationComparisonBasis? basis = anchor is { } d ? PriorObservationComparisonBasis.Find(observations, d) : null;
                ComparisonSeriesOmission? omission = basis is null ? ComparisonSeriesOmission.NoObservationAtOrBeforeAnchor
                    : basis.Value.Close <= 0m ? ComparisonSeriesOmission.NonPositiveBase : null;
                var (first, last) = anchor is { } a ? Window(observations, a, windowEnd) : (0, 0);
                if (omission is null)
                {
                    try
                    {
                        for (int j = first; j < last; j++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            CandleData raw = observations[j].Candle;
                            if (!raw.IsValid())
                                throw new ArgumentException($"Invalid OHLCV for '{source.CanonicalSymbol}' on {observations[j].SessionDate:yyyy-MM-dd}.",
                                    nameof(orderedSources));

                            _ = NormalizedComparisonSeries.Rebase(raw, basis!.Value.Close, mode);
                        }
                    }
                    catch (OverflowException)
                    {
                        omission = ComparisonSeriesOmission.NormalizationOverflow;
                    }
                }

                IndicatorColor? customColor = null;
                if (source.Color is not null)
                {
                    if (!ChartBackgroundSpec.TryParse(source.Color, out var parsed) || !parsed.IsCustomOpaqueHex)
                        throw new ArgumentException("Comparison member color must be #RRGGBB.", nameof(orderedSources));
                    customColor = parsed.CustomColor;
                }
                members[i] = new(source.CanonicalSymbol, source.Chart, source.NativeCurrency, basis, omission, first, last, observations, mode, customColor, source.Visible);
                if (omission is null)
                {
                    for (int j = first; j < last; j++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        union[visibleCount++] = observations[j].SessionDate;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            Array.Sort(union, 0, visibleCount);
            int unique = 0;
            for (int i = 0; i < visibleCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (unique == 0 || union[i] != union[unique - 1])
                    union[unique++] = union[i];
            }

            if (unique == 0)
            {
                return new(anchor, mode, Array.Empty<DateOnly>(), members, NoComparableSeriesCode, lease);
            }

            return new(anchor, mode, union.AsSpan(0, unique).ToArray(), members, null, lease);
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static (int First, int Last) Window(ImmutableArray<ComparisonObservation> source, DateOnly start, DateOnly? end)
        => (PriorObservationComparisonBasis.Boundary(source, start, afterEqual: false),
            end.HasValue ? PriorObservationComparisonBasis.Boundary(source, end.Value, afterEqual: true) : source.Length);

    private static void ValidateSessions(ImmutableArray<ComparisonObservation> observations, CancellationToken cancellationToken)
    {
        for (int i = 1; i < observations.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (observations[i - 1].SessionDate >= observations[i].SessionDate)
                throw new ArgumentException("Comparison observations must use strictly increasing resolved session dates.");
        }
    }
}
