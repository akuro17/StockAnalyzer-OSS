using System;
using System.IO;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Fundamentals;

public sealed class ParquetSplitDividendSourceTests : IDisposable
{
    private readonly string _root = TestDataIsolationBootstrap.NewTempDirectory("ParquetSplitDividendTests");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task LoadHistoryAsync_PreservesNullsZeroAndNanDistinctly()
    {
        string dailyDir = Path.Combine(_root, "Daily");
        Directory.CreateDirectory(dailyDir);
        string filePath = Path.Combine(dailyDir, "TEST.parquet");
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(filePath);

        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                COPY (
                    SELECT * FROM (VALUES
                        (DATE '2025-01-02', CAST(100.0 AS FLOAT), CAST(100.0 AS FLOAT), CAST(100.0 AS FLOAT), CAST(100.0 AS FLOAT), CAST(1000 AS BIGINT), CAST(100.0 AS DOUBLE), CAST(0.0 AS DOUBLE), CAST(0.0 AS DOUBLE)),
                        (DATE '2025-01-03', CAST(101.0 AS FLOAT), CAST(101.0 AS FLOAT), CAST(101.0 AS FLOAT), CAST(101.0 AS FLOAT), CAST(1000 AS BIGINT), CAST(101.0 AS DOUBLE), CAST(NULL AS DOUBLE), CAST(2.0 AS DOUBLE)),
                        (DATE '2025-01-04', CAST(50.5 AS FLOAT), CAST(50.5 AS FLOAT), CAST(50.5 AS FLOAT), CAST(50.5 AS FLOAT), CAST(1000 AS BIGINT), CAST(50.5 AS DOUBLE), CAST(1.5 AS DOUBLE), CAST('NaN' AS DOUBLE))
                    ) AS t(date, open, high, low, close, volume, adj_close, dividends, stock_splits)
                ) TO '{escaped}' (FORMAT PARQUET)
                """;
            cmd.ExecuteNonQuery();
        }

        var settings = Options.Create(new MarketDataSettings { DailyDataPath = dailyDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetSplitDividendSource(settings, pool);

        var history = await source.LoadHistoryAsync("TEST");
        Assert.True(history.Exists);
        Assert.True(history.IsReadable);
        Assert.Equal(3, history.Rows.Count);

        Assert.Equal(0m, history.Rows[0].Dividends);
        Assert.Equal(0m, history.Rows[0].StockSplits);
        Assert.Equal(100m, history.Rows[0].Close);

        Assert.Null(history.Rows[1].Dividends);
        Assert.Equal(2m, history.Rows[1].StockSplits);

        Assert.Equal(1.5m, history.Rows[2].Dividends);
        Assert.Null(history.Rows[2].StockSplits);
    }

    [Fact]
    public async Task LoadHistoryAsync_LegacySixColumnFile_ReturnsNullActionsOnEveryRow()
    {
        string dailyDir = Path.Combine(_root, "Daily");
        Directory.CreateDirectory(dailyDir);
        string filePath = Path.Combine(dailyDir, "LEGACY.parquet");
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(filePath);

        using (var conn = new DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                COPY (
                    SELECT DATE '2025-01-02' AS date, CAST(100.0 AS FLOAT) AS open, CAST(102.0 AS FLOAT) AS high,
                           CAST(99.0 AS FLOAT) AS low, CAST(101.0 AS FLOAT) AS close, CAST(500 AS BIGINT) AS volume
                ) TO '{escaped}' (FORMAT PARQUET)
                """;
            cmd.ExecuteNonQuery();
        }

        var settings = Options.Create(new MarketDataSettings { DailyDataPath = dailyDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetSplitDividendSource(settings, pool);

        var history = await source.LoadHistoryAsync("LEGACY");
        Assert.True(history.Exists);
        var row = Assert.Single(history.Rows);
        Assert.Equal(101m, row.Close);
        Assert.Null(row.Dividends);
        Assert.Null(row.StockSplits);
    }

    [Fact]
    public async Task LoadHistoryAsync_MissingFile_ReturnsMissing()
    {
        string dailyDir = Path.Combine(_root, "Daily");
        Directory.CreateDirectory(dailyDir);
        var settings = Options.Create(new MarketDataSettings { DailyDataPath = dailyDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetSplitDividendSource(settings, pool);

        var history = await source.LoadHistoryAsync("UNKNOWN");
        Assert.False(history.Exists);
        Assert.Empty(history.Rows);
    }
}
