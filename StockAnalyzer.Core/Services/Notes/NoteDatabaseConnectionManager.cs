using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>The shared Notes schema state already refused a writable connection.</summary>
public sealed class NoteDatabaseDegradedReadOnlyException : InvalidOperationException
{
    public NoteDatabaseDegradedReadOnlyException() : base("The Notes database is in degraded read-only mode.") { }
}

/// <summary>
/// Resolves the location of and opens WAL-mode connections to the Ticker Note SQLite database
/// (Data\Notes\notes.db). Each call to <see cref="OpenConnectionAsync"/> returns a new, opened
/// connection; SQLite/Microsoft.Data.Sqlite pools the underlying native connections internally,
/// so callers own the returned connection's lifetime (dispose when done).
/// </summary>
public sealed class NoteDatabaseConnectionManager
{
    private readonly string _connectionString;
    private readonly ILogger<NoteDatabaseConnectionManager>? _logger;
    private readonly SemaphoreSlim _walInitLock = new(1, 1);
    private volatile bool _walModeConfirmed;

    public string DatabasePath { get; }

    /// <summary>Name of the notes database in <see cref="DataStorageReadOnlyException.Operation"/>.</summary>
    public const string DatabaseOperation = "NoteDatabase";

    /// <summary>The file name of the notes database: the one definition shared with the read-only MCP source.</summary>
    public const string DatabaseFileName = "notes.db";

    /// <summary>Per-connection SQLite page cache ceiling in KiB (~16 MiB).</summary>
    public const int ConnectionCacheSizeKiB = 16_000;

    /// <summary>Per-connection SQLite busy timeout in milliseconds.</summary>
    public const int ConnectionBusyTimeoutMs = 5_000;

    private readonly IDataStorageState? _dataStorageState;
    private readonly INoteSchemaState? _schemaState;

    /// <summary>Whether a writable Notes connection may be requested in the currently known storage and schema state.</summary>
    public bool IsAvailable => DataStorageGuard.IsWritable(_dataStorageState) && _schemaState?.IsDegradedReadOnly != true;

    /// <param name="logger">Optional logger; falls back to <see cref="NullLogger{T}"/>.</param>
    /// <param name="notesDirectoryOverride">
    /// Optional explicit directory for the database file, used instead of the folder of <see cref="NotesDatabaseLocation.Default"/>.
    /// </param>
    /// <param name="dataStorageState">
    /// Optional; when the data folder is read-only the manager is built <em>unavailable</em>: no folder is created, and every <see cref="OpenConnectionAsync"/> refuses with
    /// <see cref="DataStorageReadOnlyException"/> (the notes feature is switched off, the application still starts). Null means writable.
    /// </param>
    /// <param name="pooling">False for a writer that must not keep a database handle open between calls.</param>
    /// <param name="defaultTimeoutSeconds">How long a statement, the ones run while opening included, is repeated on a locked database;
    /// null keeps the library default.</param>
    /// <param name="schemaState">Optional shared state; an already degraded schema cannot open a writable connection.</param>
    public NoteDatabaseConnectionManager(ILogger<NoteDatabaseConnectionManager>? logger = null, string? notesDirectoryOverride = null, IDataStorageState? dataStorageState = null, bool pooling = true, int? defaultTimeoutSeconds = null, INoteSchemaState? schemaState = null)
    {
        _logger = logger ?? NullLogger<NoteDatabaseConnectionManager>.Instance;
        _dataStorageState = dataStorageState;
        _schemaState = schemaState;

        var notesDirectory = notesDirectoryOverride ?? NotesDatabaseLocation.DefaultDirectory();
        if (IsAvailable)
        {
            Directory.CreateDirectory(notesDirectory);
        }

        DatabasePath = Path.Combine(notesDirectory, DatabaseFileName);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        };
        if (!pooling)
        {
            builder.Pooling = false; // set only when asked, so the default connection string stays as it was
        }

        if (defaultTimeoutSeconds is { } seconds)
        {
            builder.DefaultTimeout = seconds;
        }

        _connectionString = builder.ToString();

        _logger.LogDebug("NoteDatabaseConnectionManager initialized with database path: {DatabasePath}", DatabasePath);
    }

    /// <summary>
    /// Opens a new connection to notes.db, ensuring WAL journal mode is set on the database.
    /// The caller is responsible for disposing the returned connection.
    /// </summary>
    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        DataStorageGuard.ThrowIfReadOnly(_dataStorageState, DatabaseOperation);
        if (_schemaState?.IsDegradedReadOnly == true) throw new NoteDatabaseDegradedReadOnlyException();
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            if (!_walModeConfirmed)
            {
                await EnsureWalModeAsync(connection, ct).ConfigureAwait(false);
            }

            await ApplyConnectionPragmasAsync(connection, ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task ApplyConnectionPragmasAsync(SqliteConnection connection, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.CommandText = string.Create(
            CultureInfo.InvariantCulture,
            $"PRAGMA synchronous=NORMAL; PRAGMA cache_size=-{ConnectionCacheSizeKiB}; PRAGMA temp_store=MEMORY; PRAGMA busy_timeout={ConnectionBusyTimeoutMs};");
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureWalModeAsync(SqliteConnection connection, CancellationToken ct)
    {
        await _walInitLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_walModeConfirmed)
            {
                return;
            }

            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;";
            var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);

            if (result is string mode && string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                _walModeConfirmed = true;
                _logger?.LogDebug("notes.db journal_mode confirmed as WAL.");
            }
            else
            {
                _logger?.LogWarning("notes.db journal_mode reported as {Mode} instead of WAL.", result);
            }
        }
        finally
        {
            _walInitLock.Release();
        }
    }
}
