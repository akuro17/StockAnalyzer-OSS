using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services.Notes;

namespace StockAnalyzer.Core.ReadOnly;

/// <summary>
/// Reads <c>NoteExternalChanges</c> forward in <c>Seq</c> order using a non-pooled read-only connection.
/// Never selects <c>RowBeforeJson</c> or note bodies, and never creates or migrates the database.
/// </summary>
public sealed class SqliteNoteJournalSource : INoteJournalSource
{
    private const string TickerParameter = "$canonicalTicker";
    private static readonly string TickerWhereClause =
        $" AND ({SqliteNoteReadOnlyHelper.CanonicalTickerEqualsSql("TickerBefore", TickerParameter)} OR {SqliteNoteReadOnlyHelper.CanonicalTickerEqualsSql("TickerAfter", TickerParameter)})";

    private readonly string _databasePath;

    public SqliteNoteJournalSource(string databasePath)
    {
        _databasePath = databasePath ?? throw new ArgumentNullException(nameof(databasePath));
    }

    public async Task<NoteJournalPage> ListChangesAsync(
        long afterSeq,
        int limit,
        bool onlyPending = false,
        string? ticker = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(afterSeq);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        if (!File.Exists(_databasePath))
        {
            return new NoteJournalPage(0, Array.Empty<NoteExternalChangeRecord>(), HasMore: false);
        }

        string? canonicalTicker = ticker is null ? null : TickerSymbol.Canonicalize(ticker);

        return await SqliteNoteReadOnlyHelper.RunAsync(_databasePath, async (connection, version) =>
        {
            if (version < NoteSchemaInitializer.JournalSchemaVersion)
            {
                throw new DataUnavailableException(
                    "The notes database schema is older than version 4 and has no change journal.",
                    isSchemaUnsupported: true);
            }

            long latestSeq = await SqliteNoteReadOnlyHelper.ExecuteLongScalarAsync(
                connection,
                "SELECT COALESCE(MAX(Seq), 0) FROM NoteExternalChanges;",
                cancellationToken).ConfigureAwait(false);

            var sql = new StringBuilder(
                "SELECT Seq, NoteId, Operation, ClientName, ChangedAt, TickerBefore, TickerAfter, IsApplied FROM NoteExternalChanges WHERE Seq > $afterSeq");
            if (onlyPending)
            {
                sql.Append(" AND IsApplied = 0");
            }

            if (canonicalTicker is not null)
            {
                sql.Append(TickerWhereClause);
            }

            sql.Append(" ORDER BY Seq ASC LIMIT $limitPlusOne;");

            await using var command = connection.CreateCommand();
            command.CommandText = sql.ToString();
            command.Parameters.AddWithValue("$afterSeq", afterSeq);
            command.Parameters.AddWithValue("$limitPlusOne", (long)limit + 1);
            if (canonicalTicker is not null)
            {
                command.Parameters.AddWithValue(TickerParameter, canonicalTicker);
            }

            var rows = new List<NoteExternalChangeRecord>(Math.Min(limit + 1, 256));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count == limit)
                {
                    return new NoteJournalPage(latestSeq, rows, HasMore: true);
                }

                rows.Add(new NoteExternalChangeRecord(
                    Seq: reader.GetInt64(0),
                    NoteId: Guid.Parse(reader.GetString(1)),
                    Operation: reader.GetString(2),
                    ClientName: reader.IsDBNull(3) ? null : reader.GetString(3),
                    ChangedAt: NoteRepository.DeserializeDateTime(reader.GetString(4)),
                    TickerBefore: reader.IsDBNull(5) ? null : reader.GetString(5),
                    TickerAfter: reader.IsDBNull(6) ? null : reader.GetString(6),
                    IsApplied: reader.GetInt64(7) != 0));
            }

            return new NoteJournalPage(latestSeq, rows, HasMore: false);
        }, cancellationToken).ConfigureAwait(false);
    }
}