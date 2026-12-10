using System.Data.Common;
using System.Globalization;

namespace StockAnalyzer.Core.Services.UserSeries;

/// <summary>
/// Builds the daily file of a merged user series inside DuckDB. The bars that were already stored are copied from the old file as stored (their <c>float</c> values are never
/// decoded to <c>decimal</c> and encoded again: <c>Convert.ToDecimal(float)</c> keeps seven significant digits, so that round trip can move a stored value by one step), the incoming
/// bars come from the file the shared writer produced. Pure SQL helpers: no lock is taken here; the caller holds the DuckDB lock around each call.
/// </summary>
internal static class UserSeriesParquetSplice
{
    private const string Columns = "date, open, high, low, close, volume";

    /// <summary>The columns of a daily file written by <see cref="TimeFrameParquetGenerator.WriteTimeFrameParquetAsync"/>, in order, as DuckDB names their types.</summary>
    private static readonly (string Name, string Type)[] ExpectedSchema =
    {
        ("date", "DATE"), ("open", "FLOAT"), ("high", "FLOAT"), ("low", "FLOAT"), ("close", "FLOAT"), ("volume", "BIGINT"),
    };

    /// <summary>What the result file is made of.</summary>
    /// <param name="ExistingPath">The stored daily file; null for a new series (the result is then the incoming file itself and nothing is spliced).</param>
    /// <param name="IncomingPath">The file with the incoming bars (already re-dated and filtered by the merge).</param>
    /// <param name="ResultPath">The file to write.</param>
    /// <param name="ShiftFromDate">The first stored date that moves later (null when nothing moves).</param>
    /// <param name="ShiftDays">By how many calendar days the stored bars from <paramref name="ShiftFromDate"/> on move later.</param>
    /// <param name="DropStoredDatesOfIncoming">True when a stored bar whose date the incoming file also holds is left out (the overwrite policy).</param>
    internal sealed record SplicePlan(string? ExistingPath, string IncomingPath, string ResultPath, DateTime? ShiftFromDate, int ShiftDays, bool DropStoredDatesOfIncoming);

    /// <summary>Writes the result file (ordered by date, ZSTD like every daily file).</summary>
    public static async Task WriteResultAsync(DbConnection connection, SplicePlan plan, CancellationToken cancellationToken)
    {
        string incoming = ParquetMarketDataProvider.FormatDuckDbPath(plan.IncomingPath);
        var parts = new List<string>();
        if (plan.ExistingPath is not null)
        {
            string existing = ParquetMarketDataProvider.FormatDuckDbPath(plan.ExistingPath);
            const string valid = "close IS NOT NULL AND date IS NOT NULL";
            string drop = plan.DropStoredDatesOfIncoming ? $" AND date NOT IN (SELECT date FROM read_parquet('{incoming}'))" : string.Empty;
            if (plan.ShiftFromDate is { } from && plan.ShiftDays > 0)
            {
                string threshold = UserSeriesCellParser.FormatDay(from);
                string days = plan.ShiftDays.ToString(CultureInfo.InvariantCulture);
                parts.Add($"SELECT {Columns} FROM read_parquet('{existing}') WHERE {valid} AND date < CAST('{threshold}' AS DATE)");

                // The shifted date is built as CAST(date + integer AS DATE): adding an INTERVAL would turn the column into a TIMESTAMP and the result would no longer be a daily file.
                parts.Add(
                    $"SELECT CAST(date + CAST({days} AS INTEGER) AS DATE) AS date, open, high, low, close, volume FROM read_parquet('{existing}') " +
                    $"WHERE {valid} AND date >= CAST('{threshold}' AS DATE)");
            }
            else
            {
                parts.Add($"SELECT {Columns} FROM read_parquet('{existing}') WHERE {valid}{drop}");
            }
        }

        parts.Add($"SELECT {Columns} FROM read_parquet('{incoming}')");

        string result = ParquetMarketDataProvider.FormatDuckDbPath(plan.ResultPath);
        using DbCommand command = connection.CreateCommand();
        command.CommandText =
            $"COPY (SELECT {Columns} FROM ({string.Join(" UNION ALL ", parts)}) ORDER BY date) TO '{result}' (FORMAT PARQUET, COMPRESSION ZSTD);";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True when the file has exactly the columns and types of a daily file (in particular <c>date</c> is a DATE, not a TIMESTAMP).</summary>
    public static async Task<bool> HasDailySchemaAsync(DbConnection connection, string parquetPath, CancellationToken cancellationToken)
    {
        using DbCommand command = connection.CreateCommand();
        command.CommandText = $"SELECT column_name, column_type FROM (DESCRIBE SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(parquetPath)}'));";
        using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        int index = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (index >= ExpectedSchema.Length
                || !string.Equals(reader.GetString(0), ExpectedSchema[index].Name, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(reader.GetString(1), ExpectedSchema[index].Type, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            index++;
        }

        return index == ExpectedSchema.Length;
    }
}
