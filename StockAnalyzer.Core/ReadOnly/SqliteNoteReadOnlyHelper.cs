using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Shared unpooled read-only connection, SQL canonical ticker expression, and exception mapping for
/// <see cref="SqliteNoteStatusSource"/>, <see cref="SqliteNoteJournalSource"/>, <see cref="SqliteNoteTrashSource"/>,
/// and <see cref="SqliteReadOnlyNoteSource"/>.
/// </summary>
internal static class SqliteNoteReadOnlyHelper
{
    // SQLite primary result codes (https://www.sqlite.org/rescode.html).
    private const int SqliteBusy = 5;
    private const int SqliteLocked = 6;

    // Shares the same lock-wait ceiling as NoteExternalWriteService (5 s by default).
    internal const int ReadOnlyBusyTimeoutMs = NoteDatabaseConnectionManager.ConnectionBusyTimeoutMs;

    internal static int LockWaitSeconds => Math.Max(1, ReadOnlyBusyTimeoutMs / 1000);

    internal static bool IsBusyError(SqliteException error) => error.SqliteErrorCode is SqliteBusy or SqliteLocked;

    /// <summary>SQLite expression mirroring <see cref="Models.TickerSymbol.Canonicalize"/> (<c>Trim().ToUpperInvariant().Replace('.', '-')</c>).</summary>
    public static string CanonicalTickerEqualsSql(string columnName, string parameterName)
        => $"({columnName} IS NOT NULL AND replace(upper(trim({columnName})), '.', '-') = {parameterName})";

    internal static async Task ApplyBusyTimeoutAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var pragmaCommand = connection.CreateCommand();
        pragmaCommand.CommandText = $"PRAGMA busy_timeout = {ReadOnlyBusyTimeoutMs.ToString(CultureInfo.InvariantCulture)};";
        await pragmaCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T> RunAsync<T>(
        string databasePath,
        Func<SqliteConnection, long, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
                DefaultTimeout = LockWaitSeconds,
            }.ToString();

            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ApplyBusyTimeoutAsync(connection, cancellationToken).ConfigureAwait(false);
            long version = await NoteSchemaInitializer.GetUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
            return await operation(connection, version).ConfigureAwait(false);
        }
        catch (DataUnavailableException)
        {
            throw;
        }
        catch (SqliteException error) when (IsBusyError(error))
        {
            throw new DataUnavailableException("The notes database is in use by another writer.", error, isBusy: true);
        }
        catch (Exception error) when (error is SqliteException or IOException or UnauthorizedAccessException or FormatException or InvalidCastException)
        {
            throw new DataUnavailableException("The notes database cannot be read.", error);
        }
    }

    public static Task<long> ExecuteLongScalarAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
        => ExecuteLongScalarAsync(connection, sql, cancellationToken, Array.Empty<(string Name, object Value)>());

    public static async Task<long> ExecuteLongScalarAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach ((string name, object value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        object? scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return scalar is null or DBNull ? 0L : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
    }
}