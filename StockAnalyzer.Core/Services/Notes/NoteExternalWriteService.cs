using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    NotFound, InTrash, Conflict, Forbidden, ImageTokenViolation, SchemaNotReady, Busy, Unavailable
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

    /// <summary>True when the Note was created through this service. False when the database is absent or too old to record it.</summary>
    /// <exception cref="DataUnavailableException">The database cannot be read now.</exception>
    Task<bool> IsExternallyCreatedAsync(Guid id, CancellationToken ct = default);
}

/// <summary>
/// The write path for external writers. It never creates the database or migrates its schema (the application does both), never removes a
/// row, never touches attachments, and observes cancellation only before the commit: once committed, the caller is told it succeeded.
/// </summary>
public sealed class NoteExternalWriteService : INoteExternalWriteService
{
    internal const string CreateOperation = "create";
    internal const string UpdateOperation = "update";
    internal const string DeleteOperation = "delete";

    // SQLite primary result codes (https://www.sqlite.org/rescode.html).
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;
    private const int SqliteConstraint = 19;

    // The stored copy of a replaced row keeps non-ASCII text as it is; it is never rendered as HTML.
    private static readonly JsonSerializerOptions JournalJsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly NotesDatabaseLocation _location;
    private readonly NoteWriteSettings _settings;
    private readonly ILogger<NoteExternalWriteService> _logger;

    public NoteExternalWriteService(NotesDatabaseLocation location, NoteWriteSettings settings, ILogger<NoteExternalWriteService>? logger = null)
    {
        _location = location ?? throw new ArgumentNullException(nameof(location));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? NullLogger<NoteExternalWriteService>.Instance;
    }

    public Task<NoteWriteResult> CreateAsync(NoteCreateRequest request, string? clientName, CancellationToken ct = default)
        => WriteAsync(async (connection, transaction) =>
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

    public Task<NoteWriteResult> UpdateAsync(NoteUpdateRequest request, string? clientName, CancellationToken ct = default)
        => WriteAsync(async (connection, transaction) =>
        {
            var old = await NoteRepository.ReadByIdAsync(connection, transaction, request.NoteId, ct).ConfigureAwait(false);
            if (old is null) return Failed(NoteWriteStatus.NotFound);
            if (old.IsDeleted) return Failed(NoteWriteStatus.InTrash);
            if (!await MayModifyAsync(connection, transaction, old.Id, ct).ConfigureAwait(false)) return Failed(NoteWriteStatus.Forbidden);
            if (request.Body is not null && !ImageTokenIds(request.Body).SetEquals(ImageTokenIds(old.Body))) return Failed(NoteWriteStatus.ImageTokenViolation);

            var updated = NoteDerivedFields.Apply(old with
            {
                Body = request.Body ?? old.Body,
                RelatedTicker = Merge(request, NoteClearFields.RelatedTicker, request.RelatedTicker, old.RelatedTicker),
                CatalystDate = Merge(request, NoteClearFields.CatalystDate, request.CatalystDate, old.CatalystDate),
                ChartAnchorDate = Merge(request, NoteClearFields.ChartAnchorDate, request.ChartAnchorDate, old.ChartAnchorDate),
                ChartTimeframe = Merge(request, NoteClearFields.ChartTimeFrame, request.ChartTimeframe, old.ChartTimeframe),
            });

            // Nothing to change succeeds whatever revision is given, so repeating an update is harmless.
            if (SameEditableValues(updated, old)) return new NoteWriteResult(NoteWriteStatus.Unchanged, old);
            if (!string.Equals(request.ExpectedRevision, NoteRevision.Of(old), StringComparison.Ordinal)) return Failed(NoteWriteStatus.Conflict);

            await NoteRepository.UpdateNoteKeepingPinAsync(connection, transaction, updated, DateTime.Now, ct).ConfigureAwait(false);
            await AddJournalRowAsync(connection, transaction, old.Id, UpdateOperation, clientName, old.RelatedTicker, updated.RelatedTicker, old, ct).ConfigureAwait(false);
            return await StoredAsync(connection, transaction, NoteWriteStatus.Updated, old.Id, ct).ConfigureAwait(false);
        }, ct);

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

    public async Task<bool> IsExternallyCreatedAsync(Guid id, CancellationToken ct = default)
    {
        if (!File.Exists(_location.DatabasePath))
        {
            return false;
        }

        try
        {
            await using var connection = await OpenReadOnlyAsync(ct).ConfigureAwait(false);
            if (await NoteSchemaInitializer.GetUserVersionAsync(connection, null, ct).ConfigureAwait(false) < NoteSchemaInitializer.CurrentSchemaVersion)
            {
                return false;
            }

            return await IsCreatedHereAsync(connection, null, id, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException)
        {
            throw new DataUnavailableException("The notes database cannot be read.", error);
        }
    }

    /// <summary>Runs one write in an immediate transaction on an existing database of exactly the current schema, and maps the failures.</summary>
    private async Task<NoteWriteResult> WriteAsync(Func<SqliteConnection, SqliteTransaction, Task<NoteWriteResult>> operation, CancellationToken ct)
    {
        try
        {
            // Checked before the connection manager exists: opening through it would create the folder and the file.
            if (!File.Exists(_location.DatabasePath))
            {
                return Failed(NoteWriteStatus.SchemaNotReady);
            }

            // The version is read before the manager opens the database, because opening it switches the journal mode: a database that is
            // refused must stay as it was.
            await using (var probe = await OpenReadOnlyAsync(ct).ConfigureAwait(false))
            {
                if (await NoteSchemaInitializer.GetUserVersionAsync(probe, null, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
                {
                    return Failed(NoteWriteStatus.SchemaNotReady);
                }
            }

            var connections = new NoteDatabaseConnectionManager(notesDirectoryOverride: Path.GetDirectoryName(_location.DatabasePath), pooling: false,
                defaultTimeoutSeconds: LockWaitSeconds);
            using var connection = await connections.OpenConnectionAsync(ct).ConfigureAwait(false);
            using var transaction = connection.BeginTransaction(deferred: false);
            // Read again under the write lock: the version can change between the probe above and this transaction.
            if (await NoteSchemaInitializer.GetUserVersionAsync(connection, transaction, ct).ConfigureAwait(false) != NoteSchemaInitializer.CurrentSchemaVersion)
            {
                return Failed(NoteWriteStatus.SchemaNotReady);
            }

            var result = await operation(connection, transaction).ConfigureAwait(false);
            if (result.Status is NoteWriteStatus.Created or NoteWriteStatus.Updated or NoteWriteStatus.Deleted)
            {
                ct.ThrowIfCancellationRequested();
                transaction.Commit();
            }

            return result;
        }
        catch (SqliteException error)
        {
            _logger.LogWarning("Note write failed with SQLite error {Code}.", error.SqliteErrorCode);
            return Failed(error.SqliteErrorCode switch
            {
                SqliteBusy or SqliteLocked => NoteWriteStatus.Busy,
                SqliteConstraint => NoteWriteStatus.Conflict,
                _ => NoteWriteStatus.Unavailable,
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or JsonException)
        {
            _logger.LogWarning("Note write failed: {Error}.", error.GetType().Name);
            return Failed(NoteWriteStatus.Unavailable);
        }
    }

    // The library repeats a locked statement until this time limit (30 s by default), long past the database's own busy timeout. The
    // same value for both lets a caller learn after a few seconds that another writer holds the database.
    private static int LockWaitSeconds => NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs / 1000;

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

    private static HashSet<Guid> ImageTokenIds(string body)
        => NoteImageTokenExtractor.Tokenize(body).Where(token => token.AttachmentId.HasValue).Select(token => token.AttachmentId!.Value).ToHashSet();

    private static string? Merge(NoteUpdateRequest request, string field, string? supplied, string? stored)
        => request.ClearFields.Contains(field) ? null : supplied ?? stored;

    private static T? Merge<T>(NoteUpdateRequest request, string field, T? supplied, T? stored) where T : struct
        => request.ClearFields.Contains(field) ? null : supplied ?? stored;

    private static bool Matches(Note stored, NoteCreateRequest request) =>
        string.Equals(stored.Body, request.Body, StringComparison.Ordinal)
        && string.Equals(stored.RelatedTicker, request.RelatedTicker, StringComparison.Ordinal)
        && stored.CatalystDate?.Date == request.CatalystDate?.Date
        && stored.ChartAnchorDate == request.ChartAnchorDate
        && stored.ChartTimeframe == request.ChartTimeframe;

    private static bool SameEditableValues(Note left, Note right) =>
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
        services.TryAddSingleton<INoteExternalWriteService, NoteExternalWriteService>();
        return services;
    }
}
