using System;
using System.IO;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Fundamentals;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services.Fundamentals;

public sealed class ParquetFundamentalsSourceTests : IDisposable
{
    private readonly string _root = TestDataIsolationBootstrap.NewTempDirectory("ParquetFundamentalsSourceTests");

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

    private static void WriteFactsParquet(string filePath, decimal assetValue, string symbol = "7203-T", int schemaVersion = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(filePath);
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"""
            COPY (
                SELECT
                    CAST({schemaVersion} AS INTEGER) AS schema_version,
                    CAST(1 AS INTEGER) AS mapping_version,
                    '{symbol}' AS symbol,
                    'TotalAssets' AS item,
                    CAST(NULL AS DATE) AS period_start,
                    DATE '2026-03-31' AS period_end,
                    DATE '2026-03-31' AS split_basis_date,
                    CAST({assetValue.ToString(System.Globalization.CultureInfo.InvariantCulture)} AS DECIMAL(28, 4)) AS value,
                    'JPY' AS unit,
                    'Consolidated' AS consolidation,
                    'IFRS' AS standard,
                    'EDINET' AS source,
                    'S100TEST' AS doc_id,
                    '120' AS form,
                    'jpigp_cor:AssetsIFRS' AS element,
                    DATE '2026-06-25' AS filed_date,
                    TIMESTAMP '2026-07-01 12:34:56.789000' AS ingested_at
            ) TO '{escaped}' (FORMAT PARQUET)
            """;
        cmd.ExecuteNonQuery();
    }

    [Fact]
    public async Task LoadFactsAsync_MissingFolderOrFile_ReturnsFileMissingWithoutCreatingDirectory()
    {
        string fundamentalsDir = Path.Combine(_root, "Fundamentals");
        var settings = Options.Create(new MarketDataSettings { FundamentalsDataPath = fundamentalsDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetFundamentalsSource(settings, pool);

        var result = await source.LoadFactsAsync("7203-T");

        Assert.Equal(FundamentalsReadStatus.FileMissing, result.Status);
        Assert.Empty(result.Facts);
        Assert.False(Directory.Exists(fundamentalsDir));
    }

    [Fact]
    public async Task LoadFactsAsync_ReadsDecimalDatesAndInvalidatesCacheOnReplacement()
    {
        string fundamentalsDir = Path.Combine(_root, "Fundamentals");
        string filePath = Path.Combine(fundamentalsDir, "BRK-B.facts.parquet");
        WriteFactsParquet(filePath, 1234567890123.4567m, symbol: "BRK-B");

        var settings = Options.Create(new MarketDataSettings { FundamentalsDataPath = fundamentalsDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetFundamentalsSource(settings, pool);

        var first = await source.LoadFactsAsync("BRK.B");
        Assert.Equal(FundamentalsReadStatus.Read, first.Status);
        var fact = Assert.Single(first.Facts);
        Assert.Equal(1234567890123.4567m, fact.Value);
        Assert.Null(fact.PeriodStart);
        Assert.Equal(new DateOnly(2026, 3, 31), fact.PeriodEnd);
        Assert.Equal(new DateOnly(2026, 6, 25), fact.FiledDate);
        Assert.Equal(DateTimeKind.Utc, fact.IngestedAt.Kind);

        // Cache hit returns identical list instance.
        var cached = await source.LoadFactsAsync("BRK-B");
        Assert.Same(first.Facts, cached.Facts);

        // Replacing the file with new length/timestamp invalidates cache.
        string tmp = filePath + ".tmp";
        WriteFactsParquet(tmp, 9876543210987.6543m, symbol: "BRK-B");
        File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(filePath).AddSeconds(5));
        File.Move(tmp, filePath, overwrite: true);

        var updated = await source.LoadFactsAsync("BRK-B");
        Assert.Equal(FundamentalsReadStatus.Read, updated.Status);
        Assert.Equal(9876543210987.6543m, Assert.Single(updated.Facts).Value);
    }

    [Fact]
    public async Task LoadFactsAsync_CorruptFileAndPathTraversal_HandledSafely()
    {
        string fundamentalsDir = Path.Combine(_root, "Fundamentals");
        Directory.CreateDirectory(fundamentalsDir);
        string corruptPath = Path.Combine(fundamentalsDir, "BAD.facts.parquet");
        await File.WriteAllTextAsync(corruptPath, "not a parquet file");

        var settings = Options.Create(new MarketDataSettings { FundamentalsDataPath = fundamentalsDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetFundamentalsSource(settings, pool);

        var bad = await source.LoadFactsAsync("BAD");
        Assert.Equal(FundamentalsReadStatus.Unreadable, bad.Status);

        var traversal = await source.LoadFactsAsync("../BAD");
        Assert.Equal(FundamentalsReadStatus.FileMissing, traversal.Status);
    }

    [Fact]
    public async Task LoadFactsAsync_UnsupportedSchemaVersion_ReturnsUnreadable()
    {
        string fundamentalsDir = Path.Combine(_root, "Fundamentals");
        string filePath = Path.Combine(fundamentalsDir, "7203-T.facts.parquet");
        WriteFactsParquet(filePath, 1000m, symbol: "7203-T", schemaVersion: FundamentalItemsCatalog.ExpectedSchemaVersion + 1);

        var settings = Options.Create(new MarketDataSettings { FundamentalsDataPath = fundamentalsDir });
        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 2);
        var source = new ParquetFundamentalsSource(settings, pool);

        var result = await source.LoadFactsAsync("7203-T");

        Assert.Equal(FundamentalsReadStatus.Unreadable, result.Status);
        Assert.Empty(result.Facts);
    }
}
