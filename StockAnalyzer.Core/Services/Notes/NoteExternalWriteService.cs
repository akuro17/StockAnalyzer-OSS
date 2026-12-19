using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Notes;
using StockAnalyzer.Core.ReadOnly;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>How a write requested from outside the GUI process ended.</summary>
public enum NoteWriteStatus
{
    Created, AlreadyExists, Updated, Unchanged, Deleted, AlreadyDeleted,
    NotFound, InTrash, Conflict, Forbidden, ImageTokenViolation, InvalidArgument, SchemaNotReady, Busy, Unavailable
}

/// <param name="Note">The stored Note for the successful statuses (<see cref="NoteWriteStatus.Created"/> to <see cref="NoteWriteStatus.AlreadyDeleted"/>), otherwise null.</param>
public sealed record NoteWriteResult(NoteWriteStatus Status, Note? Note);

/// <param name="NoteId">The caller's id, so that a retry after a lost answer does not create a duplicate; null for a new id.</param>
public sealed record NoteCreateRequest(Guid? NoteId, string Body, string? RelatedTicker, DateTime? CatalystDate, DateTime? ChartAnchorDate, TimeFrame? ChartTimeframe);

/// <summary>A partial update: a null value keeps the stored one; <paramref name="ClearFields"/> (names from <see cref="NoteClearFields"/>) sets fields to null.</summary>
public sealed record NoteUpdateRequest(Guid NoteId, string ExpectedRevision, string? Body, string? RelatedTicker, DateTime? CatalystDate, DateTime? ChartAnchorDate, TimeFrame? ChartTimeframe, IReadOnlySet<string> ClearFields);

/// <summary>The fields an update can clear.</summary>
public static class NoteClearFields
{
    public const string RelatedTicker = "relatedTicker";
    public const string CatalystDate = "catalystDate";
    public const string ChartAnchorDate = "chartAnchorDate";
    public const string ChartTimeFrame = "chartTimeFrame";
}

/// <param name="AllowModifyAppNotes">False (default): only Notes created through this service can be updated or deleted.</param>
public sealed record NoteWriteSettings(bool AllowModifyAppNotes = false)
{
    public const string SectionName = "AiIntegration:NotesWrite";
}

/// <summary>Writes Notes from a process other than the application. Every change is recorded in the journal the application applies.</summary>
public interface INoteExternalWriteService
{
    Task<NoteWriteResult> CreateAsync(NoteCreateRequest request, string? clientName, CancellationToken ct = default);

    Task<NoteWriteResult> UpdateAsync(NoteUpdateRequest request, string? clientName, CancellationToken ct = default);

    Task<NoteWriteResult> SoftDeleteAsync(Guid id, string expectedRevision, string? clientName, CancellationToken ct = default);

    /// <summary>True when the current Notes schema records a create through this service. False when the database is absent or its schema is not the current version.</summary>
    /// <exception cref="DataUnavailableException">The database cannot be read now.</exception>
    Task<bool> IsExternallyCreatedAsync(Guid id, CancellationToken ct = default);
}

/// <summary>
/// The write path for external writers. It never creates the database or migrates its schema (the application does both), never removes a
/// row, never touches attachments, and observes cancellation only before the commit: once committed, the caller is told it succeeded.
/// </summary>
public sealed class NoteExternalWriteService : INoteExternalWriteService, INoteBulkWriteService
{
    internal const string CreateOperation = "create";
    internal const string UpdateOperation = "update";
    internal const string DeleteOperation = "delete";

    // SQLite primary result codes (https://www.sqlite.org/rescode.html).
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteConstraint = 19;
    private const int CooperativeConnectionTimeoutSeconds = 1;
    private const int ImmediateLockPollIntervalMs = 50;

    // The stored copy of a replaced row keeps non-ASCII text as it is; it is never rendered as HTML.
    private static readonly JsonSerializerOptions JournalJsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly NotesDatabaseLocation _location;
    private readonly NoteWriteSettings _settings;
    private readonly ILogger<NoteExternalWriteService> _logger;

    // Test-only scheduling seam for one read; does not expose the connection or transaction.
    internal Func<CancellationToken, Task>? AfterOwnershipVersionReadAsync { get; set; }

    public NoteExternalWriteService(NotesDatabaseLocation location, NoteWriteSettings settings, ILogger<NoteExternalWriteService>? logger = null)
    {
        _location = location ?? throw new ArgumentNullException(nameof(location));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? NullLogger<NoteExternalWriteService>.Instance;
    }

    public Task<NoteWriteResult> CreateAsync(NoteCreateRequest request, string? clientName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Encoding.UTF8.GetByteCount(request.Body) > NoteRepository.BodyHardLimitUtf8Bytes)
        {
            return Task.FromResult(Failed(NoteWriteStatus.InvalidArgument));
        }

        return WriteAsync(async (connection, transaction) =>
        {
            var id = request.NoteId ?? Guid.NewGuid();
            var existing = await NoteRepository.ReadByIdAsync(connection, transaction, id, ct).ConfigureAwait(false);
            if (existing is not null)
            {
                bool isRepeat = !existing.IsDeleted
                    && await IsCreatedHereAsync(connection, transaction, id, ct).ConfigureAwait(false)
                    && Matches(existing, request);
                return isRepeat ? new NoteWriteResult(NoteWriteStatus.AlreadyExists, existing) : Failed(NoteWriteStatus.Conflict);
            }

            // No Note has the id but this service created one with it: it was deleted for good, and must not come back under that id.
            if (request.NoteId is not null && await IsCreatedHereAsync(connection, transaction, id, ct).ConfigureAwait(false))
            {
                return Failed(NoteWriteStatus.Conflict);
            }

            var now = DateTime.Now;
            var note = NoteDerivedFields.Apply(new Note(id, request.Body, now, now)
            {
                RelatedTicker = request.RelatedTicker,
                CatalystDate = request.CatalystDate,
                ChartAnchorDate = request.ChartAnchorDate,
                ChartTimeframe = request.ChartTimeframe,
            });
            await NoteRepository.InsertNoteAsync(connection, transaction, note, ct).ConfigureAwait(false);
            await AddJournalRowAsync(connection, transaction, id, CreateOperation, clientName, null, note.RelatedTicker, null, ct).ConfigureAwait(false);
            return await StoredAsync(connection, transaction, NoteWriteStatus.Created, id, ct).ConfigureAwait(false);
        }, ct);
    }

    public Task<NoteWriteResult> UpdateAsync(NoteUpdateRequest request, string? clientName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Body is not null && Encoding.UTF8.GetByteCount(request.Body) > NoteRepository.BodyHardLimitUtf8Bytes)
        {
            return Task.FromResult(Failed(NoteWriteStatus.InvalidArgument));
        }

        return WriteAsync(async (connection, transaction) =>
        {
            var old = await NoteRepository.ReadByIdAsync(connection, transaction, request.NoteId, ct).ConfigureAwait(false);
            if (old is null) return Failed(NoteWriteStatus.NotFound);
            if (old.IsDeleted) return Failed(NoteWriteStatus.InTrash);
            if (!await MayModifyAsync(connection, transaction, old.Id, ct).ConfigureAwait(false)) return Failed(NoteWriteStatus.Forbidden);
            if (request.Body is not null && !ImageTokenIds(request.Body).SetEquals(ImageTokenIds(old.Body))) return Failed(NoteWriteStatus.ImageTokenViolation);

            var updated = NoteDerivedFields.Apply(old with
            {
                Body = request.Body ?? old.Body,
                RelatedTicker = Merge(request.ClearFields, NoteClearFields.RelatedTicker, request.RelatedTicker, old.RelatedTicker),
                CatalystDate = Merge(request.ClearFields, NoteClearFields.CatalystDate, request.CatalystDate, old.CatalystDate),
                ChartAnchorDate = Merge(request.ClearFields, NoteClearFields.ChartAnchorDate, request.ChartAnchorDate, old.ChartAnchorDate),
                ChartTimeframe = Merge(request.ClearFields, NoteClearFields.ChartTimeFrame, request.ChartTimeframe, old.ChartTimeframe),
            });

            // Nothing to change succeeds whatever revision is given, so repeating an update is harmless.
            if (SameEditableValues(updated, old)) return new NoteWriteResult(NoteWriteStatus.Unchanged, old);
            if (!string.Equals(request.ExpectedRevision, NoteRevision.Of(old), StringComparison.Ordinal)) return Failed(NoteWriteStatus.Conflict);

            await NoteRepository.UpdateNoteKeepingPinAsync(connection, transaction, updated, DateTime.Now, ct).ConfigureAwait(false);
            await AddJournalRowAsync(connection, transaction, old.Id, UpdateOperation, clientName, old.RelatedTicker, updated.RelatedTicker, old, ct).ConfigureAwait(false);
            return await StoredAsync(connection, transaction, NoteWriteStatus.Updated, old.Id, ct).ConfigureAwait(false);
        }, ct);
    }

    public Task<NoteWriteResult> SoftDeleteAsync(Guid id, string expectedRevision, string? clientName, CancellationToken ct = default)
        => WriteAsync(async (connection, transaction) =>
        {
            var old = await NoteRepository.ReadByIdAsync(connection, transaction, id, ct).ConfigureAwait(false);
            if (old is null) return Failed(NoteWriteStatus.NotFound);
            if (!await MayModifyAsync(connection, transaction, id, ct).ConfigureAwait(false)) return Failed(NoteWriteStatus.Forbidden);
            if (old.IsDeleted) return new NoteWriteResult(NoteWriteStatus.AlreadyDeleted, old);
            if (!string.Equals(expectedRevision, NoteRevision.Of(old), StringComparison.Ordinal)) return Failed(NoteWriteStatus.Conflict);

            await NoteRepository.SetIsDeletedAsync(connection, transaction, id, isDeleted: true, ct).ConfigureAwait(false);
            await AddJournalRowAsync(connection, transaction, id, DeleteOperation, clientName, old.RelatedTicker, null, old, ct).ConfigureAwait(false);
            return await StoredAsync(connection, transaction, NoteWriteStatus.Deleted, id, ct).ConfigureAwait(false);
        }, ct);

    public Task<NoteBulkResult> UpsertAsync(NoteBulkRequest request, string? clientName, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.DryRun)
        {
            return RunReadOnlyAsync(
                connection => ExecuteBulkAsync(connection, transaction: null, request, clientName, ct),
                status => BulkServiceFailure(request, status),
                ct);
        }

        return RunInTransactionAsync(
            (connection, transaction) => ExecuteBulkAsync(connection, transaction, request, clientName, ct),
            static result => result.Committed,
            status => BulkServiceFailure(request, status),
            ct);
    }

    public async Task<bool> IsExternallyCreatedAsync(Guid id, CancellationToken ct = default)
    {
        if (!File.Exists(_location.DatabasePath))
        {
            return false;
        }

        try
        {
            await using var connection = await OpenReadOnlyAsync(ct).ConfigureAwait(false);
            // Both reads must describe one snapshot even if a separate process commits a schema
            // change in between. A deferred transaction on this read-only handle takes no writer slot.
            await using var snapshot = connection.BeginTransaction(deferred: true);
            if (await NoteSchemaInitializer.GetUserVersionAsync(connection, snapshot, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
            {
                return false;
            }

            if (AfterOwnershipVersionReadAsync is { } afterVersion)
                await afterVersion(ct).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            return await IsCreatedHereAsync(connection, snapshot, id, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new DataUnavailableException("The notes database cannot be read.", error);
        }
    }

    /// <summary>Runs one write in an immediate transaction on an existing database of exactly the current schema, and maps the failures.</summary>
    private Task<NoteWriteResult> WriteAsync(Func<SqliteConnection, SqliteTransaction, Task<NoteWriteResult>> operation, CancellationToken ct)
        => RunInTransactionAsync(
            operation,
            static result => result.Status is NoteWriteStatus.Created or NoteWriteStatus.Updated or NoteWriteStatus.Deleted,
            Failed,
            ct);

    private async Task<T> RunInTransactionAsync<T>(
        Func<SqliteConnection, SqliteTransaction, Task<T>> operation,
        Func<T, bool> shouldCommit,
        Func<NoteWriteStatus, T> mapFailure,
        CancellationToken ct)
    {
        try
        {
            // Checked before the connection manager exists: opening through it would create the folder and the file.
            if (!File.Exists(_location.DatabasePath))
            {
                return mapFailure(NoteWriteStatus.SchemaNotReady);
            }

            // The version is read before the manager opens the database, because opening it switches the journal mode: a database that is
            // refused must stay as it was.
            await using (var probe = await OpenReadOnlyAsync(ct).ConfigureAwait(false))
            {
                if (await NoteSchemaInitializer.GetUserVersionAsync(probe, null, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
                {
                    return mapFailure(NoteWriteStatus.SchemaNotReady);
                }
            }

            // Use 1s (not 0, which Microsoft.Data.Sqlite treats as infinite timeout) so lock polling cancels cooperatively.
            var connections = new NoteDatabaseConnectionManager(notesDirectoryOverride: Path.GetDirectoryName(_location.DatabasePath), pooling: false,
                defaultTimeoutSeconds: CooperativeConnectionTimeoutSeconds);
            using var connection = await connections.OpenConnectionAsync(ct).ConfigureAwait(false);
            using var transaction = await BeginImmediateTransactionAsync(connection, ct).ConfigureAwait(false);
            // Read again under the write lock: the version can change between the probe above and this transaction.
            if (await NoteSchemaInitializer.GetUserVersionAsync(connection, transaction, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
            {
                return mapFailure(NoteWriteStatus.SchemaNotReady);
            }

            var result = await operation(connection, transaction).ConfigureAwait(false);
            if (shouldCommit(result))
            {
                ct.ThrowIfCancellationRequested();
                transaction.Commit();
            }

            return result;
        }
        catch (SqliteException error)
        {
            return MapSqliteException(error, mapFailure);
        }
        catch (Exception error) when (IsUnavailableException(error))
        {
            return MapUnavailableException(error, mapFailure);
        }
    }

    private async Task<T> RunReadOnlyAsync<T>(
        Func<SqliteConnection, Task<T>> operation,
        Func<NoteWriteStatus, T> mapFailure,
        CancellationToken ct)
    {
        try
        {
            if (!File.Exists(_location.DatabasePath))
            {
                return mapFailure(NoteWriteStatus.SchemaNotReady);
            }

            await using var connection = await OpenReadOnlyAsync(ct).ConfigureAwait(false);
            if (await NoteSchemaInitializer.GetUserVersionAsync(connection, null, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
            {
                return mapFailure(NoteWriteStatus.SchemaNotReady);
            }

            return await operation(connection).ConfigureAwait(false);
        }
        catch (SqliteException error)
        {
            return MapSqliteException(error, mapFailure);
        }
        catch (Exception error) when (IsUnavailableException(error))
        {
            return MapUnavailableException(error, mapFailure);
        }
    }

    private T MapSqliteException<T>(SqliteException error, Func<NoteWriteStatus, T> mapFailure)
    {
        _logger.LogWarning("Note write failed with SQLite error {Code}.", error.SqliteErrorCode);
        return mapFailure(error.SqliteErrorCode switch
        {
            SqliteBusy or SqliteLocked => NoteWriteStatus.Busy,
            SqliteConstraint => NoteWriteStatus.Conflict,
            _ => NoteWriteStatus.Unavailable,
        });
    }

    private static bool IsUnavailableException(Exception error)
        => error is IOException or UnauthorizedAccessException or FormatException or JsonException;

    private T MapUnavailableException<T>(Exception error, Func<NoteWriteStatus, T> mapFailure)
    {
        _logger.LogWarning("Note write failed: {Error}.", error.GetType().Name);
        return mapFailure(NoteWriteStatus.Unavailable);
    }

    private async Task<NoteBulkResult> ExecuteBulkAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        NoteBulkRequest request,
        string? clientName,
        CancellationToken ct)
    {
        var itemResults = new List<NoteBulkItemResult>(request.Items.Count);
        for (int index = 0; index < request.Items.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var item = request.Items[index];
            if (item.PreValidationErrorCode is not null)
            {
                itemResults.Add(new NoteBulkItemResult(
                    index,
                    item.NoteId,
                    NoteBulkItemStatus.Failed,
                    ErrorCode: item.PreValidationErrorCode));
                continue;
            }

            if (Encoding.UTF8.GetByteCount(item.Body) > NoteRepository.BodyHardLimitUtf8Bytes)
            {
                itemResults.Add(new NoteBulkItemResult(
                    index,
                    item.NoteId,
                    NoteBulkItemStatus.Failed,
                    Reason: $"Note body exceeds the maximum allowed {NoteRepository.BodyHardLimitUtf8Bytes} UTF-8 bytes.",
                    ErrorCode: NoteBulkWire.ErrorCodes.InvalidArgument));
                continue;
            }

            var existing = await NoteRepository.ReadByIdAsync(connection, transaction, item.NoteId, ct).ConfigureAwait(false);
            bool createdHere = await IsCreatedHereAsync(connection, transaction, item.NoteId, ct).ConfigureAwait(false);
            bool mayModify = existing is null || _settings.AllowModifyAppNotes || createdHere;
            var decision = NoteBulkPlanner.Decide(existing, createdHere, mayModify, item, request.AllowOverwriteWithoutRevision);

            itemResults.Add(await MaterializeBulkDecisionAsync(
                connection,
                transaction,
                index,
                item,
                existing,
                decision,
                request.DryRun,
                clientName,
                ct).ConfigureAwait(false));
        }

        bool hasRejected = itemResults.Any(r => r.Status is NoteBulkItemStatus.Conflict or NoteBulkItemStatus.Forbidden or NoteBulkItemStatus.Failed);
        if (!request.DryRun && request.Mode == NoteBulkMode.Atomic && hasRejected)
        {
            for (int i = 0; i < itemResults.Count; i++)
            {
                if (itemResults[i].Status is NoteBulkItemStatus.Created or NoteBulkItemStatus.Updated)
                {
                    itemResults[i] = new NoteBulkItemResult(
                        itemResults[i].Index,
                        itemResults[i].NoteId,
                        NoteBulkItemStatus.RolledBack);
                }
            }
        }

        var summary = SummarizeBulk(itemResults);
        bool committed = !request.DryRun
            && (summary.Created + summary.Updated > 0)
            && (request.Mode != NoteBulkMode.Atomic || (summary.Conflict + summary.Forbidden + summary.Failed == 0));

        return new NoteBulkResult(
            committed ? NoteWriteStatus.Updated : NoteWriteStatus.Unchanged,
            request.DryRun,
            request.Mode,
            committed,
            summary,
            itemResults);
    }

    private static async Task<NoteBulkItemResult> MaterializeBulkDecisionAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        int index,
        NoteBulkItem item,
        Note? existing,
        NoteBulkDecision decision,
        bool dryRun,
        string? clientName,
        CancellationToken ct)
    {
        switch (decision.Kind)
        {
            case NoteBulkDecisionKind.Created:
                if (dryRun)
                {
                    return new NoteBulkItemResult(index, item.NoteId, NoteBulkItemStatus.Created);
                }

                var now = DateTime.Now;
                var created = NoteDerivedFields.Apply(new Note(item.NoteId, item.Body, now, now)
                {
                    RelatedTicker = item.RelatedTicker,
                    CatalystDate = item.CatalystDate,
                    ChartAnchorDate = item.ChartAnchorDate,
                    ChartTimeframe = item.ChartTimeframe,
                });
                await NoteRepository.InsertNoteAsync(connection, transaction!, created, ct).ConfigureAwait(false);
                await AddJournalRowAsync(connection, transaction!, item.NoteId, CreateOperation, clientName, null, created.RelatedTicker, null, ct).ConfigureAwait(false);
                var storedCreated = (await NoteRepository.ReadByIdAsync(connection, transaction, item.NoteId, ct).ConfigureAwait(false))!;
                return new NoteBulkItemResult(
                    index,
                    item.NoteId,
                    NoteBulkItemStatus.Created,
                    Revision: NoteRevision.Of(storedCreated),
                    UpdatedAt: storedCreated.UpdatedAt,
                    ContentSha256: ComputeContentSha256(storedCreated.Body));

            case NoteBulkDecisionKind.Updated:
                if (dryRun)
                {
                    return new NoteBulkItemResult(index, item.NoteId, NoteBulkItemStatus.Updated);
                }

                var merged = decision.MergedNote!;
                await NoteRepository.UpdateNoteKeepingPinAsync(connection, transaction!, merged, DateTime.Now, ct).ConfigureAwait(false);
                await AddJournalRowAsync(connection, transaction!, item.NoteId, UpdateOperation, clientName, existing!.RelatedTicker, merged.RelatedTicker, existing, ct).ConfigureAwait(false);
                var storedUpdated = (await NoteRepository.ReadByIdAsync(connection, transaction, item.NoteId, ct).ConfigureAwait(false))!;
                return new NoteBulkItemResult(
                    index,
                    item.NoteId,
                    NoteBulkItemStatus.Updated,
                    Revision: NoteRevision.Of(storedUpdated),
                    UpdatedAt: storedUpdated.UpdatedAt,
                    ContentSha256: ComputeContentSha256(storedUpdated.Body));

            case NoteBulkDecisionKind.Unchanged:
                return dryRun
                    ? new NoteBulkItemResult(index, item.NoteId, NoteBulkItemStatus.Unchanged)
                    : new NoteBulkItemResult(
                        index,
                        item.NoteId,
                        NoteBulkItemStatus.Unchanged,
                        Revision: NoteRevision.Of(existing!),
                        UpdatedAt: existing!.UpdatedAt,
                        ContentSha256: ComputeContentSha256(existing!.Body));

            case NoteBulkDecisionKind.Conflict:
                return new NoteBulkItemResult(index, item.NoteId, NoteBulkItemStatus.Conflict, Reason: decision.Reason);

            case NoteBulkDecisionKind.Forbidden:
                return new NoteBulkItemResult(index, item.NoteId, NoteBulkItemStatus.Forbidden);

            case NoteBulkDecisionKind.InvalidArgument:
                return new NoteBulkItemResult(index, item.NoteId, NoteBulkItemStatus.Failed, Reason: decision.Reason, ErrorCode: NoteBulkWire.ErrorCodes.InvalidArgument);

            default:
                throw new ArgumentOutOfRangeException(nameof(decision.Kind), decision.Kind, null);
        }
    }

    private static NoteBulkSummary SummarizeBulk(IReadOnlyList<NoteBulkItemResult> results)
    {
        int created = 0, updated = 0, unchanged = 0, rolledBack = 0, conflict = 0, forbidden = 0, failed = 0;
        foreach (var result in results)
        {
            switch (result.Status)
            {
                case NoteBulkItemStatus.Created: created++; break;
                case NoteBulkItemStatus.Updated: updated++; break;
                case NoteBulkItemStatus.Unchanged: unchanged++; break;
                case NoteBulkItemStatus.RolledBack: rolledBack++; break;
                case NoteBulkItemStatus.Conflict: conflict++; break;
                case NoteBulkItemStatus.Forbidden: forbidden++; break;
                case NoteBulkItemStatus.Failed: failed++; break;
            }
        }

        return new NoteBulkSummary(results.Count, created, updated, unchanged, rolledBack, conflict, forbidden, failed);
    }

    private static NoteBulkResult BulkServiceFailure(NoteBulkRequest request, NoteWriteStatus status)
        => new(status, request.DryRun, request.Mode, Committed: false, new NoteBulkSummary(0, 0, 0, 0, 0, 0, 0, 0), Array.Empty<NoteBulkItemResult>());

    private static string ComputeContentSha256(string body)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

    // The library repeats a locked statement until this time limit (30 s by default), long past the database's own busy timeout. The
    // same value for both lets a caller learn after a few seconds that another writer holds the database.
    private static int LockWaitSeconds => NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs / 1000;

    private static async Task<SqliteTransaction> BeginImmediateTransactionAsync(SqliteConnection connection, CancellationToken ct)
    {
        // Poll with short cancellable delays instead of letting SQLite sleep inside native busy_timeout,
        // so MCP tool timeouts and client cancellations complete cooperatively without detaching a zombie thread.
        await SetBusyTimeoutAsync(connection, 0, ct).ConfigureAwait(false);
        TimeSpan maxWait = TimeSpan.FromSeconds(LockWaitSeconds);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
                connection.DefaultTimeout = LockWaitSeconds;
                await SetBusyTimeoutAsync(connection, NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs, ct).ConfigureAwait(false);
                return transaction;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is SqliteBusy or SqliteLocked)
            {
                if (Stopwatch.GetElapsedTime(started) >= maxWait)
                {
                    throw;
                }

                await Task.Delay(ImmediateLockPollIntervalMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task SetBusyTimeoutAsync(SqliteConnection connection, int timeoutMs, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout={timeoutMs};";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenReadOnlyAsync(CancellationToken ct)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _location.DatabasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = LockWaitSeconds,
        }.ToString();
        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static NoteWriteResult Failed(NoteWriteStatus status) => new(status, null);

    private static async Task<NoteWriteResult> StoredAsync(SqliteConnection connection, SqliteTransaction transaction, NoteWriteStatus status, Guid id, CancellationToken ct)
        => new(status, await NoteRepository.ReadByIdAsync(connection, transaction, id, ct).ConfigureAwait(false));

    private async Task<bool> MayModifyAsync(SqliteConnection connection, SqliteTransaction transaction, Guid id, CancellationToken ct)
        => _settings.AllowModifyAppNotes || await IsCreatedHereAsync(connection, transaction, id, ct).ConfigureAwait(false);

    private static async Task<bool> IsCreatedHereAsync(SqliteConnection connection, SqliteTransaction? transaction, Guid id, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM NoteExternalChanges WHERE NoteId = $id AND Operation = $operation);";
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$operation", CreateOperation);
        return Convert.ToInt64(await command.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 0;
    }

    private static async Task AddJournalRowAsync(SqliteConnection connection, SqliteTransaction transaction, Guid noteId, string operation, string? clientName,
        string? tickerBefore, string? tickerAfter, Note? rowBefore, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO NoteExternalChanges (NoteId, Operation, ClientName, ChangedAt, TickerBefore, TickerAfter, RowBeforeJson)
            VALUES ($noteId, $operation, $clientName, $changedAt, $tickerBefore, $tickerAfter, $rowBeforeJson);
            """;
        command.Parameters.AddWithValue("$noteId", noteId.ToString());
        command.Parameters.AddWithValue("$operation", operation);
        command.Parameters.AddWithValue("$clientName", (object?)clientName ?? DBNull.Value);
        command.Parameters.AddWithValue("$changedAt", NoteRepository.SerializeDateTime(DateTime.Now));
        command.Parameters.AddWithValue("$tickerBefore", (object?)tickerBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("$tickerAfter", (object?)tickerAfter ?? DBNull.Value);
        command.Parameters.AddWithValue("$rowBeforeJson", rowBefore is null ? DBNull.Value : JsonSerializer.Serialize(rowBefore, JournalJsonOptions));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static HashSet<Guid> ImageTokenIds(string body)
        => NoteImageTokenExtractor.Tokenize(body).Where(token => token.AttachmentId.HasValue).Select(token => token.AttachmentId!.Value).ToHashSet();

    internal static string? Merge(IReadOnlySet<string> clearFields, string field, string? supplied, string? stored)
        => clearFields.Contains(field) ? null : supplied ?? stored;

    internal static T? Merge<T>(IReadOnlySet<string> clearFields, string field, T? supplied, T? stored) where T : struct
        => clearFields.Contains(field) ? null : supplied ?? stored;

    private static bool Matches(Note stored, NoteCreateRequest request) =>
        string.Equals(stored.Body, request.Body, StringComparison.Ordinal)
        && string.Equals(stored.RelatedTicker, request.RelatedTicker, StringComparison.Ordinal)
        && stored.CatalystDate?.Date == request.CatalystDate?.Date
        && stored.ChartAnchorDate == request.ChartAnchorDate
        && stored.ChartTimeframe == request.ChartTimeframe;

    internal static bool SameEditableValues(Note left, Note right) =>
        string.Equals(left.Body, right.Body, StringComparison.Ordinal)
        && string.Equals(left.RelatedTicker, right.RelatedTicker, StringComparison.Ordinal)
        && left.CatalystDate?.Date == right.CatalystDate?.Date
        && left.ChartAnchorDate == right.ChartAnchorDate
        && left.ChartTimeframe == right.ChartTimeframe;
}

/// <summary>Opt-in registration of the external write path. Deliberately not part of the read-only composition.</summary>
public static class NoteWritingServiceCollectionExtensions
{
    public static IServiceCollection AddStockAnalyzerNoteWriting(this IServiceCollection services)
    {
        services.TryAddSingleton(_ => NotesDatabaseLocation.Default());
        services.TryAddSingleton(new NoteWriteSettings());
        services.TryAddSingleton<NoteExternalWriteService>();
        services.TryAddSingleton<INoteExternalWriteService>(sp => sp.GetRequiredService<NoteExternalWriteService>());
        services.TryAddSingleton<INoteBulkWriteService>(sp => sp.GetRequiredService<NoteExternalWriteService>());
        return services;
    }
}
