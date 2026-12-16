using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Search.Knowledge;

namespace StockAnalyzer.Core.Services.Search.Indexing;

public sealed record SearchIndexRebuildRequest(
    string DataRoot,
    bool Force = false);

public sealed record SearchIndexRebuildResult(
    bool IsSuccess,
    string? ErrorMessage,
    string SearchDirectory,
    int UpdatedMentionEntityCount)
{
    public bool Rebuilt { get; init; }
    public int MetadataRecordCount { get; init; }
    public string? MetadataFingerprint { get; init; }
}

/// <summary>
/// Core-isolated search index maintenance service for --rebuild-search-index.
/// </summary>
public sealed class SearchIndexRebuildService
{
    private readonly SearchMemoryBudgetCoordinator _budget;

    public SearchIndexRebuildService(SearchMemoryBudgetCoordinator? budget = null)
        => _budget = budget ?? new SearchMemoryBudgetCoordinator(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);

    public async Task<SearchIndexRebuildResult> RebuildAsync(SearchIndexRebuildRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.DataRoot) || !Directory.Exists(request.DataRoot))
        {
            return new SearchIndexRebuildResult(false, "Data root directory does not exist.", string.Empty, 0);
        }

        string searchDir = string.Empty;
        try
        {
            searchDir = SearchStoreWriteLease.GetSearchRoot(request.DataRoot);
            string metadata = SearchStoreWriteLease.GetContainedPath(request.DataRoot,
                Path.GetFileName(MarketDataSettings.DefaultMetadataDataPath));
            if (!Directory.Exists(metadata)) return new(false, "Metadata directory does not exist.", searchDir, 0);

            using var pool = new ReadOnlyDuckDbConnectionPool();
            using var layer1 = new DuckDbMetadataSearchSnapshotProvider(pool, metadata, budgetCoordinator: _budget);
            using var layer2 = new ParquetDiskIndexMetadataSnapshotProvider(layer1, pool, metadata,
                allowWrite: true, budgetCoordinator: _budget);
            var (rebuilt, result) = await layer2.RebuildPersistentIndexAsync(searchDir, request.Force, _budget, cancellationToken)
                .ConfigureAwait(false);
            return new(true, null, searchDir, 0)
            {
                Rebuilt = rebuilt,
                MetadataRecordCount = result.IndexedFileCount,
                MetadataFingerprint = result.DirectoryFingerprintSha256,
            };
        }
        catch (KnowledgeSnapshotLimitException)
        {
            return new(false, "LIMIT_EXCEEDED: Metadata search rebuild exceeds the search memory budget.", searchDir, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or DuckDBException)
        {
            return new(false, ex.Message, searchDir, 0);
        }
    }
}