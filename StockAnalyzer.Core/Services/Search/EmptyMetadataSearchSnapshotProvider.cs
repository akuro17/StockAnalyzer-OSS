using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services.Search;

/// <summary>
/// No-op metadata search snapshot provider returning <see cref="MetadataSearchSnapshot.Empty"/>
/// with <see cref="MetadataSnapshotIndexStatus.UnavailableEmpty"/> and <c>BuiltAtUtc == null</c>.
/// </summary>
public sealed class EmptyMetadataSearchSnapshotProvider : IMetadataSearchSnapshotProvider
{
    public Task<MetadataSearchSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(MetadataSearchSnapshot.Empty);
    }

    public Task StreamLongTextChunksAsync(
        IReadOnlyCollection<string> canonicalSymbols,
        Func<IReadOnlyDictionary<string, TickerLongTextProjection>, CancellationToken, Task> onChunkAsync,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }
}
