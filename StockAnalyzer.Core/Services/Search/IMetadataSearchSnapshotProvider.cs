using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services.Search;

/// <summary>
/// Long-text columns streamed on demand when the resident metadata snapshot is in
/// <see cref="MetadataLongTextMode.CompactEvicted"/> mode.
/// </summary>
public sealed record TickerLongTextProjection(
    string? LongBusinessSummary,
    string? Reminder,
    string? NotesCache);

/// <summary>
/// Pure read-only provider of immutable metadata search snapshots and bounded-memory
/// streaming projections for long-text metadata columns.
/// </summary>
public interface IMetadataSearchSnapshotProvider
{
    Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams long-text columns (<c>long_business_summary</c>, <c>reminder</c>, <c>notes</c>)
    /// for the specified canonical symbols in bounded chunks without acquiring the snapshot build
    /// gate and without writing back to the resident cache.
    /// </summary>
    Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams long-text columns in bounded chunks and optionally notifies the caller of canonical
    /// symbols whose metadata files could not be read during streaming.
    /// </summary>
    Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        Action<IReadOnlyCollection<string>>? onUnreadableSymbols,
        CancellationToken cancellationToken = default)
        => StreamLongTextChunksAsync(canonicalSymbols, onChunkAsync, cancellationToken);
}
