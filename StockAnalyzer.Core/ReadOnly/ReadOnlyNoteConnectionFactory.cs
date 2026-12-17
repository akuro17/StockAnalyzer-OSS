using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Unpooled, strictly read-only <see cref="INoteReadConnectionFactory"/> for MCP and degraded GUI
/// browsing. Never creates directories or files and maps SQLite errors to <see cref="DataUnavailableException"/>.
/// </summary>
public sealed class ReadOnlyNoteConnectionFactory : INoteReadConnectionFactory
{
    private readonly string _databasePath;

    public ReadOnlyNoteConnectionFactory(string? databasePath = null)
    {
        _databasePath = string.IsNullOrWhiteSpace(databasePath)
            ? Path.Combine(NotesDatabaseLocation.DefaultDirectory(), NoteDatabaseConnectionManager.DatabaseFileName)
            : databasePath;
    }

    public async ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_databasePath))
        {
            return new NoteReadConnectionLease(
                connection: null,
                schemaVersion: 0,
                isWritable: false,
                isDatabaseMissing: true);
        }

        SqliteConnection? connection = null;
        try
        {
            int lockWaitSeconds = Math.Max(1, (int)Math.Ceiling(NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs / 1000.0));
            string connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = _databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = lockWaitSeconds,
            }.ToString();

            connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using (SqliteCommand pragma = connection.CreateCommand())
            {
                pragma.CommandText = $"PRAGMA busy_timeout = {NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs.ToString(CultureInfo.InvariantCulture)};";
                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            long schemaVersion = await NoteSchemaInitializer.GetUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
            var lease = new NoteReadConnectionLease(
                connection: connection,
                schemaVersion: schemaVersion,
                isWritable: false,
                isDatabaseMissing: false);
            connection = null;
            return lease;
        }
        catch (DataUnavailableException)
        {
            throw;
        }
        catch (SqliteException error) when (SqliteNoteReadOnlyHelper.IsBusyError(error))
        {
            throw new DataUnavailableException("The notes database is in use by another writer.", error, isBusy: true);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or FormatException or InvalidCastException)
        {
            throw new DataUnavailableException("The notes database cannot be read.", error);
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
