using System;
using System.Collections.Generic;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

internal readonly record struct StagedDailyParquetRow(
    DateOnly Day,
    float? Open,
    float? High,
    float? Low,
    float? Close,
    long? Volume,
    bool IsExisting);

/// <summary>
/// Single shared DuckDB temporary-table Parquet writer for Daily history staging,
/// preserving untouched 9-column corporate-action columns while sorting rows chronologically.
/// </summary>
internal static class HistoryDailyParquetStageWriter
{
    public static async Task WriteAsync(
        DuckDBConnectionManager dbManager,
        string lockName,
        string tempTablePrefix,
        string liveDailyPath,
        bool dailyExisted,
        bool hasNineCols,
        IEnumerable<StagedDailyParquetRow> rows,
        string stagedPath,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dbManager);
        ArgumentNullException.ThrowIfNull(rows);

        using (await dbManager.AcquireLockAsync(lockName, cancellationToken).ConfigureAwait(false))
        {
            var conn = (DbConnection)dbManager.GetConnection();
            string tempTable = $"{tempTablePrefix}_{Guid.NewGuid():N}";
            using (DbCommand createCmd = conn.CreateCommand())
            {
                createCmd.CommandText = hasNineCols
                    ? $"CREATE TEMP TABLE {tempTable} (date DATE, open FLOAT, high FLOAT, low FLOAT, close FLOAT, volume BIGINT, adj_close DOUBLE, dividends DOUBLE, stock_splits DOUBLE);"
                    : $"CREATE TEMP TABLE {tempTable} (date DATE, open FLOAT, high FLOAT, low FLOAT, close FLOAT, volume BIGINT);";
                await createCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                // Preserve untouched corporate-action values for existing rows; leave inserted rows null.
                var actionMap = new Dictionary<DateOnly, (double? AdjClose, double? Dividends, double? StockSplits)>();
                if (hasNineCols && dailyExisted && File.Exists(liveDailyPath))
                {
                    using DbCommand actCmd = conn.CreateCommand();
                    actCmd.CommandText = $"SELECT date, adj_close, dividends, stock_splits FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(liveDailyPath)}')";
                    using DbDataReader ar = await actCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await ar.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (!ar.IsDBNull(0))
                        {
                            DateOnly d = DateOnly.FromDateTime(ar.GetDateTime(0));
                            double? ac = ar.IsDBNull(1) ? null : Convert.ToDouble(ar.GetValue(1));
                            double? div = ar.IsDBNull(2) ? null : Convert.ToDouble(ar.GetValue(2));
                            double? spl = ar.IsDBNull(3) ? null : Convert.ToDouble(ar.GetValue(3));
                            actionMap[d] = (ac, div, spl);
                        }
                    }
                }

                foreach (StagedDailyParquetRow r in rows)
                {
                    using DbCommand ins = conn.CreateCommand();
                    if (hasNineCols)
                    {
                        ins.CommandText = $"INSERT INTO {tempTable} VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?);";
                        AddParam(ins, r.Day.ToDateTime(TimeOnly.MinValue));
                        AddParam(ins, r.Open.HasValue ? r.Open.Value : DBNull.Value);
                        AddParam(ins, r.High.HasValue ? r.High.Value : DBNull.Value);
                        AddParam(ins, r.Low.HasValue ? r.Low.Value : DBNull.Value);
                        AddParam(ins, r.Close.HasValue ? r.Close.Value : DBNull.Value);
                        AddParam(ins, r.Volume.HasValue ? r.Volume.Value : DBNull.Value);
                        if (r.IsExisting && actionMap.TryGetValue(r.Day, out var act))
                        {
                            AddParam(ins, act.AdjClose.HasValue ? act.AdjClose.Value : DBNull.Value);
                            AddParam(ins, act.Dividends.HasValue ? act.Dividends.Value : DBNull.Value);
                            AddParam(ins, act.StockSplits.HasValue ? act.StockSplits.Value : DBNull.Value);
                        }
                        else
                        {
                            AddParam(ins, DBNull.Value);
                            AddParam(ins, DBNull.Value);
                            AddParam(ins, DBNull.Value);
                        }
                    }
                    else
                    {
                        ins.CommandText = $"INSERT INTO {tempTable} VALUES (?, ?, ?, ?, ?, ?);";
                        AddParam(ins, r.Day.ToDateTime(TimeOnly.MinValue));
                        AddParam(ins, r.Open.HasValue ? r.Open.Value : DBNull.Value);
                        AddParam(ins, r.High.HasValue ? r.High.Value : DBNull.Value);
                        AddParam(ins, r.Low.HasValue ? r.Low.Value : DBNull.Value);
                        AddParam(ins, r.Close.HasValue ? r.Close.Value : DBNull.Value);
                        AddParam(ins, r.Volume.HasValue ? r.Volume.Value : DBNull.Value);
                    }
                    await ins.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                using DbCommand copyCmd = conn.CreateCommand();
                copyCmd.CommandText = $"COPY (SELECT * FROM {tempTable} ORDER BY date ASC) TO '{ParquetMarketDataProvider.FormatDuckDbPath(stagedPath)}' (FORMAT PARQUET);";
                await copyCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    using DbCommand dropCmd = conn.CreateCommand();
                    dropCmd.CommandText = $"DROP TABLE IF EXISTS {tempTable};";
                    await dropCmd.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch { }
            }
        }
    }

    private static void AddParam(DbCommand cmd, object value)
    {
        DbParameter p = cmd.CreateParameter();
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
