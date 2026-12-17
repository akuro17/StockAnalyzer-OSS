#nullable enable

using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.PairTrading;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Read-only source of raw daily market bars (including optional corporate action columns)
/// for pair-trading dual price reconstruction.
/// </summary>
public interface IPairRawBarSource
{
    /// <summary>
    /// Reads daily raw bars for the specified symbol ordered by ascending trading date,
    /// optionally bounded to the inclusive date interval [<paramref name="startDate"/>, <paramref name="endDate"/>].
    /// </summary>
    Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
        string symbol,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads strict pricing input from a single attested revision. Implementations without an approved
    /// complete source must refuse. Do not combine the two legacy read methods to fabricate a proof.
    /// </summary>
    ValueTask<PairAttestedRawBarRead> ReadAttestedPairRawBarsAsync(
        string symbol,
        DateOnly? endDate,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new PairAttestedRawBarRead(PairAttestedReadStatus.Unavailable));

    /// <summary>
    /// Computes the cumulative product of strictly positive stock split factors occurring
    /// strictly after <paramref name="afterDateExclusive"/> without returning future OHLC,
    /// dividend, or date series to callers.
    /// Returns <c>1m</c> when the symbol file or <c>stock_splits</c> column is unavailable.
    /// </summary>
    Task<decimal> GetPostDateSplitMultiplierAsync(
        string symbol,
        DateOnly afterDateExclusive,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(1m);
}

/// <summary>
/// Null-object <see cref="IPairRawBarSource"/> implementation that always returns an empty bar array.
/// </summary>
public sealed class EmptyPairRawBarSource : IPairRawBarSource
{
    private EmptyPairRawBarSource()
    {
    }

    public static EmptyPairRawBarSource Instance { get; } = new();

    public Task<ImmutableArray<PairRawBar>> ReadPairRawBarsAsync(
        string symbol,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken cancellationToken = default)
    {
        if (startDate is { } start && endDate is { } end && start > end)
        {
            throw new ArgumentException("startDate must be less than or equal to endDate.", nameof(startDate));
        }

        return Task.FromResult(ImmutableArray<PairRawBar>.Empty);
    }

    public Task<decimal> GetPostDateSplitMultiplierAsync(
        string symbol,
        DateOnly afterDateExclusive,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(1m);
}
