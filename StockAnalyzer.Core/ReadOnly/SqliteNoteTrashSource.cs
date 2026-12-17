using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Reads metadata of trashed notes (<c>IsDeleted != 0</c>) using a non-pooled read-only connection.
/// Never selects note bodies, and never creates or migrates the database.
/// </summary>
public sealed class SqliteNoteTrashSource : INoteTrashSource
{
    private const string TickerParameter = "$canonicalTicker";
    private const string BaseWhereClause = "IsDeleted != 0";
    private static readonly string TickerWhereClause =
        $"IsDeleted != 0 AND {SqliteNoteReadOnlyHelper.CanonicalTickerEqualsSql("RelatedTicker", TickerParameter)}";

    private readonly string _databasePath;

    public SqliteNoteTrashSource(string databasePath)
    {
        _databasePath = databasePath ?? throw new ArgumentNullException(nameof(databasePath));
    }

    public async Task<NoteTrashPage> ListTrashedAsync(
        int offset,
        int limit,
        string? ticker = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        if (!File.Exists(_databasePath))
        {
            return new NoteTrashPage(0, Array.Empty<TrashedNoteRecord>(), HasMore: false);
        }

        string? canonicalTicker = ticker is null ? null : TickerSymbol.Canonicalize(ticker);
        string whereSql = canonicalTicker is null ? BaseWhereClause : TickerWhereClause;

        return await SqliteNoteReadOnlyHelper.RunAsync(_databasePath, async (connection, version) =>
        {
            if (version < NoteSchemaInitializer.JournalSchemaVersion)
            {
                throw new DataUnavailableException(
                    "The notes database schema is older than version 4.",
                    isSchemaUnsupported: true);
            }

            long totalMatched = canonicalTicker is null
                ? await SqliteNoteReadOnlyHelper.ExecuteLongScalarAsync(
                    connection,
                    $"SELECT COUNT(*) FROM Notes WHERE {whereSql};",
                    cancellationToken).ConfigureAwait(false)
                : await SqliteNoteReadOnlyHelper.ExecuteLongScalarAsync(
                    connection,
                    $"SELECT COUNT(*) FROM Notes WHERE {whereSql};",
                    cancellationToken,
                    (TickerParameter, canonicalTicker)).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT Id, RelatedTicker, CreatedAt, UpdatedAt, CatalystDate
                FROM Notes
                WHERE {whereSql}
                ORDER BY UpdatedAt DESC, Id ASC
                LIMIT $limitPlusOne OFFSET $offset;
                """;
            if (canonicalTicker is not null)
            {
                command.Parameters.AddWithValue(TickerParameter, canonicalTicker);
            }

            command.Parameters.AddWithValue("$limitPlusOne", (long)limit + 1);
            command.Parameters.AddWithValue("$offset", (long)offset);

            var rows = new List<TrashedNoteRecord>(Math.Min(limit + 1, 256));
            await using SqliteDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count == limit)
                {
                    return new NoteTrashPage(totalMatched, rows, HasMore: true);
                }

                rows.Add(new TrashedNoteRecord(
                    NoteId: Guid.Parse(reader.GetString(0)),
                    RelatedTicker: reader.IsDBNull(1) ? null : reader.GetString(1),
                    CreatedAt: NoteRepository.DeserializeDateTime(reader.GetString(2)),
                    UpdatedAt: NoteRepository.DeserializeDateTime(reader.GetString(3)),
                    CatalystDate: reader.IsDBNull(4) ? null : NoteRepository.DeserializeDateTime(reader.GetString(4)).Date));
            }

            return new NoteTrashPage(totalMatched, rows, HasMore: false);
        }, cancellationToken).ConfigureAwait(false);
    }
}