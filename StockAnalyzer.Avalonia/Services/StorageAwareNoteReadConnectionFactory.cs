using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Routes Note query connections to the writable <see cref="NoteDatabaseConnectionManager"/>
/// when storage is writable and the schema is healthy, or strictly to an unpooled
/// <see cref="ReadOnlyNoteConnectionFactory"/> otherwise (read-only Data folder or degraded schema).
/// </summary>
public sealed class StorageAwareNoteReadConnectionFactory : INoteReadConnectionFactory
{
    private readonly NoteDatabaseConnectionManager _connectionManager;
    private readonly INoteSchemaState _schemaState;
    private readonly IDataStorageState? _dataStorageState;
    private readonly ReadOnlyNoteConnectionFactory _readOnlyFactory;

    public StorageAwareNoteReadConnectionFactory(
        NoteDatabaseConnectionManager connectionManager,
        INoteSchemaState schemaState,
        IDataStorageState? dataStorageState = null)
    {
        _connectionManager = connectionManager ?? throw new ArgumentNullException(nameof(connectionManager));
        _schemaState = schemaState ?? throw new ArgumentNullException(nameof(schemaState));
        _dataStorageState = dataStorageState;
        _readOnlyFactory = new ReadOnlyNoteConnectionFactory(_connectionManager.DatabasePath);
    }

    INoteReadConnectionFactory INoteReadConnectionFactory.ForDetailReads => _readOnlyFactory;

    public async ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken cancellationToken = default)
    {
        if (!DataStorageGuard.IsWritable(_dataStorageState) || _schemaState.IsDegradedReadOnly)
        {
            return await _readOnlyFactory.AcquireAsync(cancellationToken).ConfigureAwait(false);
        }

        SqliteConnection connection = await _connectionManager.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            object? scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            long schemaVersion = scalar is long v ? v : Convert.ToInt64(scalar ?? 0L, CultureInfo.InvariantCulture);

            return new NoteReadConnectionLease(
                connection,
                schemaVersion,
                isWritable: true,
                isDatabaseMissing: false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
