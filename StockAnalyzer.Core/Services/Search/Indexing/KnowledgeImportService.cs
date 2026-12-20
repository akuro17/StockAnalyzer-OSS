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
    // Per-instance seams exercise filesystem failure boundaries deterministically, never global state.
    private readonly Action<string>? _stagedForVerification;
    private readonly Func<string, string>? _backupFileName;
    private readonly Action<bool>? _observePublication;

    public KnowledgeImportService() { }

    internal KnowledgeImportService(Action<string>? stagedForVerification,
        Func<string, string>? backupFileName = null, Action<bool>? observePublication = null)
    {
        _stagedForVerification = stagedForVerification;
        _backupFileName = backupFileName;
        _observePublication = observePublication;
    }

    public Task<KnowledgeImportResult> ImportAsync(KnowledgeImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(ImportCore(request, safe: false, allowEmptyReplacement: false, inputFormat: null,
            cancellationToken, out _));
    }

    public Task<KnowledgeSafeImportResult> ImportSafelyAsync(KnowledgeSafeImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        KnowledgeImportResult result = ImportCore(new(request.SearchDirectory, request.Kind, request.InputPath, request.Layer,
            request.SeedCompanyMaster, request.MinRows, request.DryRun), safe: true,
            request.AllowEmptyReplacement, request.InputFormat, cancellationToken, out string? backupFileName);
        if (result.IsSuccess && !result.DryRun) _observePublication?.Invoke(true);
        return Task.FromResult(new KnowledgeSafeImportResult(result)
        {
            BackupFileName = backupFileName,
        });
    }

    private KnowledgeImportResult ImportCore(KnowledgeImportRequest request, bool safe,
        bool allowEmptyReplacement, string? inputFormat, CancellationToken cancellationToken, out string? backupFileName)
    {
        backupFileName = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (inputFormat is not (null or KnowledgeSafeImportRequest.CsvFormat or KnowledgeSafeImportRequest.JsonlFormat))
        {
            return Fail("InputFormat must be csv or jsonl.", request.DryRun);
        }

        if (!string.Equals(request.Kind, "relations", StringComparison.Ordinal))
        {
            return Fail($"Import kind '{request.Kind}' is not supported. Only relation CSV or JSONL can be imported.", request.DryRun);
        }

        if (request.SeedCompanyMaster)
        {
            return Fail("Company-master seeding is not supported.", request.DryRun);
        }

        if (request.MinRows < 0)
        {
            return Fail("MinRows must be >= 0.", request.DryRun);
        }

        if (string.IsNullOrWhiteSpace(request.InputPath))
        {
            return Fail("InputPath is required.", request.DryRun);
        }

        if (!Enum.IsDefined(request.Layer))
        {
            return Fail("Invalid relation import layer.", request.DryRun);
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        string? ownedStage = null;
        IDisposable? lease = null;
        string? backupPath = null;

        try
        {
            if (!File.Exists(request.InputPath))
            {
                return Fail($"Input file not found: {request.InputPath}", request.DryRun);
            }

            bool isOverride = request.Layer == KnowledgeLayerScope.Override;
            using var stream = new FileStream(request.InputPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            // Allow for decoded/scratch text and the verified staging copy, even for ASCII input.
            const long validationCopies = 4;
            long budget = SearchMemoryBudgetCoordinator.TotalHardCapBytes;
            if (stream.Length > budget / validationCopies)
            {
                return Fail("Relation input exceeds the search import byte budget.", request.DryRun);
            }

            long maxRows = (budget - stream.Length * validationCopies) / (2 * ParquetKnowledgeSnapshotProvider.RelationRowBytes);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, throwOnInvalidBytes: true), detectEncodingFromByteOrderMarks: false);
            if (reader.Peek() == '\uFEFF') reader.Read(); // UTF-8 BOM only.
            List<RelationEdge> rows = ReadValidatedRelations(reader,
                inputFormat == KnowledgeSafeImportRequest.CsvFormat
                    || (inputFormat is null && string.Equals(Path.GetExtension(request.InputPath), ".csv", StringComparison.OrdinalIgnoreCase)),
                isOverride, maxRows, cancellationToken);
            if (rows.Count < request.MinRows)
            {
                return Fail($"Relations row count ({rows.Count}) is below min-rows ({request.MinRows}).", request.DryRun);
            }

            if (safe && rows.Count == 0 && !(request.MinRows == 0 && allowEmptyReplacement))
            {
                return Fail("Empty relations require both --min-rows 0 and --allow-empty-replacement.", request.DryRun);
            }

            counts["relations"] = rows.Count;
            cancellationToken.ThrowIfCancellationRequested();
            if (request.DryRun)
            {
                return new KnowledgeImportResult(true, null, counts, true);
            }

            string searchRoot = Path.GetFullPath(request.SearchDirectory);
            lease = SearchStoreWriteLease.TryAcquire(searchRoot, cancellationToken);
            if (lease is null)
            {
                return Fail(SearchStoreWriteLease.BusyMessage, false) with { IsBusy = true };
            }

            string target = SearchStoreWriteLease.GetContainedPath(searchRoot,
                isOverride ? ParquetKnowledgeSnapshotProvider.RelationsOverrideFileName : ParquetKnowledgeSnapshotProvider.RelationsFileName);
            string tmp = SearchStoreWriteLease.GetContainedPath(searchRoot,
                Path.GetFileName(target) + ".tmp." + Guid.NewGuid().ToString("N") + ".parquet");
            if (safe)
            {
                // Claim the stage without overwriting any existing file. DuckDB writes to our own file.
                using var claim = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                ownedStage = tmp;
            }
            else
            {
                ownedStage = tmp;
            }
            WriteRelationsParquet(tmp, rows, isOverride, cancellationToken);
            if (safe) _stagedForVerification?.Invoke(tmp);
            var (status, staged) = ParquetKnowledgeSnapshotProvider.ReadRelationsFile(tmp, isOverride, cancellationToken);
            if (status != KnowledgeStoreStatus.Ok || staged.Length != rows.Count || !new HashSet<RelationEdge>(rows).SetEquals(staged))
            {
                return Fail("Staged relation Parquet verification failed.", false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            SearchStoreWriteLease.GetContainedPath(searchRoot, Path.GetFileName(target));
            // Test observer: false before publication, true after a successful safe commit.
            _observePublication?.Invoke(false);
            if (File.Exists(target))
            {
                if (safe)
                {
                    string backupName = _backupFileName?.Invoke(Path.GetFileName(target))
                        ?? Path.GetFileName(target) + ".bak."
                            + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture)
                            + "." + Guid.NewGuid().ToString("N");
                    backupPath = SearchStoreWriteLease.GetContainedPath(searchRoot, backupName);
                    // Never overwrite a previously retained backup, including directory collisions.
                    if (PathExists(backupPath))
                    {
                        backupPath = null;
                        return Fail("The import backup destination already exists.", false);
                    }
                }

                if (safe) cancellationToken.ThrowIfCancellationRequested();
                File.Replace(tmp, target, backupPath);
            }
            else
            {
                if (safe) cancellationToken.ThrowIfCancellationRequested();
                File.Move(tmp, target, overwrite: false);
            }

            // The atomic commit is the success boundary. Cancellation afterward is not rollback.
            backupFileName = backupPath is null ? null : Path.GetFileName(backupPath);
            ownedStage = null;
            return new KnowledgeImportResult(true, null, counts, false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or JsonException or DuckDBException or FormatException or OverflowException)
        {
            string message = ex.Message;
            if (backupPath is not null)
            {
                // An ambiguous failure can leave a recovery copy. Never remove or restore it here.
                backupFileName = File.Exists(backupPath) ? Path.GetFileName(backupPath) : null;
                message += backupFileName is null
                    ? $" Check backup candidate {Path.GetFileName(backupPath)} before retrying."
                    : $" Retained import backup: {backupFileName}. Manual verification required.";
            }

            return Fail(message, request.DryRun);
        }
        finally
        {
            if (ownedStage is not null)
            {
                try { File.Delete(ownedStage); } catch { /* best-effort; never touch backups */ }
            }

            lease?.Dispose();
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

    private static bool PathExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static KnowledgeImportResult Fail(string msg, bool dryRun) =>
        new(false, msg, new Dictionary<string, int>(StringComparer.Ordinal), dryRun);
}