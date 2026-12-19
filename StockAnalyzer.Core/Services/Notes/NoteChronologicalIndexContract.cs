using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>Shared definitions and metadata-only inspection for the optional v5 chronological indexes.</summary>
internal static class NoteChronologicalIndexContract
{
    internal readonly record struct Definition(string Name, string CreateSql, bool TickerScoped);

    internal enum Match
    {
        Missing,
        Compatible,
        Incompatible,
    }

    private const string ActiveNewestName = "IX_Notes_Active_Newest_Keyset";
    private const string TickerNewestName = "IX_Notes_CanonicalTicker_Newest";

    internal static readonly Definition ActiveNewest = new(ActiveNewestName,
        "CREATE INDEX " + ActiveNewestName + " ON Notes(CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0;",
        TickerScoped: false);
    internal static readonly Definition TickerNewest = new(TickerNewestName,
        "CREATE INDEX " + TickerNewestName + " ON Notes(CanonicalTicker, CreatedAtUtcTicks DESC, Id DESC) WHERE IsDeleted = 0 AND CanonicalTicker IS NOT NULL;",
        TickerScoped: true);

    // SQLite identifier case folding is ASCII-only. Unicode regex case folding would also accept
    // a distinct quoted column such as CanonicalTic\u212Aer.
    private static readonly Regex Predicate = new(
        """\A\s*where\s+(?:isdeleted|"isdeleted"|\[isdeleted\]|`isdeleted`)\s*=\s*0(?:\s+(?<ticker>and\s+(?:canonicalticker|"canonicalticker"|\[canonicalticker\]|`canonicalticker`)\s+is\s+not\s+null))?\s*;?\s*\z""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static async Task<Match> InspectAsync(
        SqliteConnection connection, SqliteTransaction transaction, Definition index, CancellationToken ct)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT s.tbl_name, s.sql, i."unique", i.origin, i.partial
            FROM sqlite_schema s
            LEFT JOIN pragma_index_list('Notes') i ON i.name = s.name
            WHERE s.name = $name COLLATE NOCASE AND s.type IN ('index', 'table', 'view');
            """;
        command.Parameters.AddWithValue("$name", index.Name);
        using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return Match.Missing;
            if (!string.Equals(reader.GetString(0), "Notes", StringComparison.OrdinalIgnoreCase) || reader.IsDBNull(1) ||
                reader.IsDBNull(2) || reader.GetInt64(2) != 0 || reader.GetString(3) != "c" || reader.GetInt64(4) != 1)
                return Match.Incompatible;

            string sql = reader.GetString(1);
            int keyListEnd = sql.IndexOf(')');
            if (keyListEnd < 0) return Match.Incompatible;
            var match = Predicate.Match(FoldAsciiPredicate(sql, keyListEnd + 1));
            if (!match.Success || match.Groups["ticker"].Success != index.TickerScoped)
                return Match.Incompatible;
        }

        command.CommandText = "SELECT name, \"desc\", coll FROM pragma_index_xinfo($name) WHERE \"key\" = 1 ORDER BY seqno;";
        using var columns = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if ((index.TickerScoped && !await ReadExpectedKeyAsync("CanonicalTicker", descending: false).ConfigureAwait(false)) ||
            !await ReadExpectedKeyAsync("CreatedAtUtcTicks", descending: true).ConfigureAwait(false) ||
            !await ReadExpectedKeyAsync("Id", descending: true).ConfigureAwait(false) ||
            await columns.ReadAsync(ct).ConfigureAwait(false))
            return Match.Incompatible;

        return Match.Compatible;

        async Task<bool> ReadExpectedKeyAsync(string column, bool descending) =>
            await columns.ReadAsync(ct).ConfigureAwait(false) && !columns.IsDBNull(0) &&
            string.Equals(columns.GetString(0), column, StringComparison.OrdinalIgnoreCase) &&
            columns.GetBoolean(1) == descending && string.Equals(columns.GetString(2), "BINARY", StringComparison.OrdinalIgnoreCase);
    }

    private static string FoldAsciiPredicate(string sql, int offset) =>
        string.Create(sql.Length - offset, (Sql: sql, Offset: offset), static (destination, state) =>
        {
            state.Sql.AsSpan(state.Offset).CopyTo(destination);
            for (int i = 0; i < destination.Length; i++)
            {
                if (destination[i] is >= 'A' and <= 'Z')
                    destination[i] = char.ToLowerInvariant(destination[i]);
            }
        });
}
