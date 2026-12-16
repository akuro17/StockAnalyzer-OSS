using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using StockAnalyzer.Core.Models.Search;
using StockAnalyzer.Core.Services.Search.Knowledge;

namespace StockAnalyzer.Core.Services.Search.Indexing;

public sealed record KnowledgeImportRequest(
    string SearchDirectory,
    string Kind,
    string? InputPath,
    KnowledgeLayerScope Layer = KnowledgeLayerScope.Base,
    bool SeedCompanyMaster = false,
    int MinRows = 1,
    bool DryRun = false);

public sealed record KnowledgeImportResult(
    bool IsSuccess,
    string? ErrorMessage,
    IReadOnlyDictionary<string, int> ImportedRowCounts,
    bool DryRun)
{
    public bool IsBusy { get; init; }
}

/// <summary>
/// Core-isolated fail-fast atomic Parquet importer for Data/Search/ stores.
/// Performs full pre-validation, min-rows gating, and 2-stage .tmp.parquet -> File.Replace commit.
/// </summary>
public sealed partial class KnowledgeImportService
{
    public Task<KnowledgeImportResult> ImportAsync(KnowledgeImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(request.Kind, "relations", StringComparison.Ordinal))
        {
            return Task.FromResult(Fail($"Import kind '{request.Kind}' is not supported. Only relation CSV or JSONL can be imported.", request.DryRun));
        }

        if (request.SeedCompanyMaster)
        {
            return Task.FromResult(Fail("Company-master seeding is not supported.", request.DryRun));
        }

        if (request.MinRows < 0)
        {
            return Task.FromResult(Fail("MinRows must be >= 0.", request.DryRun));
        }

        if (string.IsNullOrWhiteSpace(request.InputPath))
        {
            return Task.FromResult(Fail("InputPath is required.", request.DryRun));
        }

        if (!Enum.IsDefined(request.Layer))
        {
            return Task.FromResult(Fail("Invalid relation import layer.", request.DryRun));
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var stagedCommits = new List<(string TempPath, string TargetPath)>();

        try
        {
            if (!File.Exists(request.InputPath))
            {
                return Task.FromResult(Fail($"Input file not found: {request.InputPath}", request.DryRun));
            }

            bool isOverride = request.Layer == KnowledgeLayerScope.Override;
            using var stream = new FileStream(request.InputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            // Allow for decoded/scratch text and the verified staging copy, even for ASCII input.
            const long validationCopies = 4;
            long budget = SearchMemoryBudgetCoordinator.TotalHardCapBytes;
            if (stream.Length > budget / validationCopies)
            {
                return Task.FromResult(Fail("Relation input exceeds the search import byte budget.", request.DryRun));
            }

            long maxRows = (budget - stream.Length * validationCopies) / (2 * ParquetKnowledgeSnapshotProvider.RelationRowBytes);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false);
            if (reader.Peek() == '\uFEFF') reader.Read(); // UTF-8 BOM only.
            List<RelationEdge> rows = ReadValidatedRelations(reader,
                string.Equals(Path.GetExtension(request.InputPath), ".csv", StringComparison.OrdinalIgnoreCase),
                isOverride, maxRows, cancellationToken);
            if (rows.Count < request.MinRows)
            {
                return Task.FromResult(Fail($"Relations row count ({rows.Count}) is below min-rows ({request.MinRows}).", request.DryRun));
            }

            counts["relations"] = rows.Count;
            cancellationToken.ThrowIfCancellationRequested();
            if (request.DryRun)
            {
                return Task.FromResult(new KnowledgeImportResult(true, null, counts, true));
            }

            string searchRoot = Path.GetFullPath(request.SearchDirectory);
            using IDisposable? lease = SearchStoreWriteLease.TryAcquire(searchRoot, cancellationToken);
            if (lease is null)
            {
                return Task.FromResult(Fail(SearchStoreWriteLease.BusyMessage, false) with { IsBusy = true });
            }

            string target = SearchStoreWriteLease.GetContainedPath(searchRoot,
                isOverride ? ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName : ParquetKnowledgeSnapshotProvider.RelationsFileName);
            string tmp = SearchStoreWriteLease.GetContainedPath(searchRoot,
                Path.GetFileName(target) + ".tmp." + Guid.NewGuid().ToString("N") + ".parquet");
            stagedCommits.Add((tmp, target));
            WriteRelationsParquet(tmp, rows, isOverride, cancellationToken);
            var (status, staged) = ParquetKnowledgeSnapshotProvider.ReadRelationsFile(tmp, isOverride, cancellationToken);
            if (status != KnowledgeStoreStatus.Ok || staged.Length != rows.Count || !new HashSet<RelationEdge>(rows).SetEquals(staged))
            {
                return Task.FromResult(Fail("Staged relation Parquet verification failed.", false));
            }

            cancellationToken.ThrowIfCancellationRequested();
            SearchStoreWriteLease.GetContainedPath(searchRoot, Path.GetFileName(target));
            if (File.Exists(target))
            {
                File.Replace(tmp, target, null);
            }
            else
            {
                File.Move(tmp, target, overwrite: false);
            }

            return Task.FromResult(new KnowledgeImportResult(true, null, counts, false));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or JsonException or DuckDBException or FormatException or OverflowException)
        {
            return Task.FromResult(Fail(ex.Message, request.DryRun));
        }
        finally
        {
            CleanupTempFiles(stagedCommits);
        }
    }

    private static void WriteRelationsParquet(string tempPath, List<RelationEdge> rows, bool isOverride, CancellationToken cancellationToken)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = isOverride
                ? @"CREATE TABLE t (
                    schema_version INTEGER, from_entity_id VARCHAR, to_entity_id VARCHAR,
                    relation_type VARCHAR, value DECIMAL(28,6), value_unit VARCHAR,
                    as_of DATE, source VARCHAR, confidence DECIMAL(18,6),
                    evidence_snippet VARCHAR, updated_at_utc TIMESTAMP,
                    is_deleted BOOLEAN, tombstone_as_of_max DATE, note VARCHAR);"
                : @"CREATE TABLE t (
                    schema_version INTEGER, from_entity_id VARCHAR, to_entity_id VARCHAR,
                    relation_type VARCHAR, value DECIMAL(28,6), value_unit VARCHAR,
                    as_of DATE, source VARCHAR, confidence DECIMAL(18,6),
                    evidence_snippet VARCHAR, updated_at_utc TIMESTAMP);";
            cmd.ExecuteNonQuery();
        }

        using (var appender = conn.CreateAppender("t"))
        {
            foreach (RelationEdge r in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = appender.CreateRow();
                row.AppendValue(r.SchemaVersion);
                row.AppendValue(r.FromEntityId);
                row.AppendValue(r.ToEntityId);
                row.AppendValue(r.RelationType);
                if (r.Value.HasValue) row.AppendValue(r.Value.Value); else row.AppendNullValue();
                row.AppendValue(r.ValueUnit.ToString().ToLowerInvariant());
                row.AppendValue((DateOnly?)r.AsOf);
                row.AppendValue(r.Source);
                row.AppendValue(r.Confidence);
                if (r.EvidenceSnippet is not null) row.AppendValue(r.EvidenceSnippet); else row.AppendNullValue();
                row.AppendValue(r.UpdatedAtUtc);
                if (isOverride)
                {
                    row.AppendValue(r.IsDeleted);
                    if (r.TombstoneAsOfMax.HasValue) row.AppendValue((DateOnly?)r.TombstoneAsOfMax.Value); else row.AppendNullValue();
                    if (r.Note is not null) row.AppendValue(r.Note); else row.AppendNullValue();
                }
                row.EndRow();
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        string escaped = tempPath.Replace('\\', '/').Replace("'", "''");
        using (var copyCmd = conn.CreateCommand())
        {
            copyCmd.CommandText = $"COPY t TO '{escaped}' (FORMAT PARQUET);";
            copyCmd.ExecuteNonQuery();
        }
    }

    private static void CleanupTempFiles(List<(string TempPath, string TargetPath)> staged)
    {
        foreach ((string tmp, _) in staged)
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best-effort */ }
        }
    }

    private static KnowledgeImportResult Fail(string msg, bool dryRun) =>
        new(false, msg, new Dictionary<string, int>(StringComparer.Ordinal), dryRun);
}