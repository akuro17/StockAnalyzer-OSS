#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public sealed class ParquetMetadataUnknownColumnPreservationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_meta_unknown_" + Guid.NewGuid().ToString("N"));
    private readonly string _dailyDir;
    private readonly string _metadataDir;
    private readonly DuckDBConnectionManager _db = new(NullLogger<DuckDBConnectionManager>.Instance);
    private readonly ParquetMarketDataProvider? _previousRepoProvider = UserStrategyMetadataRepository.MarketDataProvider;
    private readonly string? _previousSignalsDir = UserStrategyMetadataRepository.SignalBundlesDirectory;

    public ParquetMetadataUnknownColumnPreservationTests()
    {
        _dailyDir = Path.Combine(_root, "Daily");
        _metadataDir = Path.Combine(_root, "Metadata");
        Directory.CreateDirectory(_dailyDir);
        Directory.CreateDirectory(_metadataDir);
    }

    public void Dispose()
    {
        UserStrategyMetadataRepository.MarketDataProvider = _previousRepoProvider;
        UserStrategyMetadataRepository.SignalBundlesDirectory = _previousSignalsDir;
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best-effort cleanup */ }
    }

    private ParquetMarketDataProvider CreateProvider()
    {
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = _dailyDir,
            MetadataPath = _metadataDir,
            TickerListPath = Path.Combine(_root, "tickers.json"),
        });
        return new ParquetMarketDataProvider(_db, new Mock<IPythonService>().Object, settings, NullLogger<ParquetMarketDataProvider>.Instance);
    }

    private static void ExecuteDuckDbCopy(string path, string selectSql, params object?[] parameters)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"COPY ({selectSql}) TO '{ParquetMarketDataProvider.FormatDuckDbPath(path)}' (FORMAT PARQUET)";
        foreach (object? value in parameters)
        {
            var p = cmd.CreateParameter();
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }

        cmd.ExecuteNonQuery();
    }

    private static (Dictionary<string, string> Types, Dictionary<string, object?> Values, int RowCount) ReadParquetRowAndSchema(string path)
    {
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT * FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}')";
        using var reader = cmd.ExecuteReader();

        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            string colName = reader.GetName(i);
            types[colName] = reader.GetDataTypeName(i);
        }

        int rowCount = 0;
        while (reader.Read())
        {
            rowCount++;
            if (rowCount == 1)
            {
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    string colName = reader.GetName(i);
                    values[colName] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
            }
        }

        return (types, values, rowCount);
    }

    [Fact]
    public async Task SaveMetadataAsync_PreservesTypedUnknownColumnsNullsAndSpecialIdentifiers()
    {
        string path = Path.Combine(_metadataDir, "6758-T.meta.parquet");
        var extUpdated = new DateTime(2026, 12, 7, 1, 2, 3, DateTimeKind.Utc);
        ExecuteDuckDbCopy(
            path,
            $@"
                SELECT
                    'Sony Group'::VARCHAR AS short_name,
                    'Sony Group Corp'::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    'Technology'::VARCHAR AS sector,
                    'Consumer Electronics'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    1::BIGINT AS metadata_version,
                    0.08::DOUBLE AS return_on_equity,
                    NULL::TIMESTAMP AS metadata_last_updated,
                    'edinet'::VARCHAR AS metadata_source,
                    0.292::DOUBLE AS {ParquetMarketDataProvider.FormatDuckDbIdentifier("tax-rate")},
                    42::BIGINT AS {ParquetMarketDataProvider.FormatDuckDbIdentifier("my \"col\"")},
                    true::BOOLEAN AS {ParquetMarketDataProvider.FormatDuckDbIdentifier("space col")},
                    NULL::DOUBLE AS ext_nullable_double,
                    ?::TIMESTAMP AS ext_timestamp
            ",
            extUpdated);

        var provider = CreateProvider();
        var updatedMeta = new TickerMetadata("Sony Group Updated", "Sony Group Corp", "JP", "Technology", "Consumer Electronics", "JPY")
        {
            ReturnOnEquity = 12.5m,
            MetadataLastUpdated = new DateTime(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc)
        };

        await provider.SaveMetadataAsync("6758-T", updatedMeta);

        var (types, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal("Sony Group Updated", values["short_name"]);
        Assert.Equal(2L, Convert.ToInt64(values["metadata_version"]));
        Assert.Equal("edinet", values["metadata_source"]);
        Assert.Equal(0.292, Convert.ToDouble(values["tax-rate"]), 6);
        Assert.Equal(42L, Convert.ToInt64(values["my \"col\""]));
        Assert.Equal(true, Convert.ToBoolean(values["space col"]));
        Assert.True(types.ContainsKey("ext_nullable_double"));
        Assert.Null(values["ext_nullable_double"]);
        Assert.Equal(extUpdated, (DateTime)values["ext_timestamp"]!);
    }

    [Fact]
    public async Task GetMetadataAsync_WhenMetadataLastUpdatedIsNull_DoesNotAutoSaveOrUpgradeVersion()
    {
        string path = Path.Combine(_metadataDir, "7203-T.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    'Toyota Motor'::VARCHAR AS short_name,
                    'Toyota Motor Corp'::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    'Consumer Cyclical'::VARCHAR AS sector,
                    'Auto Manufacturers'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    1::BIGINT AS metadata_version,
                    0.11::DOUBLE AS return_on_equity,
                    NULL::TIMESTAMP AS metadata_last_updated,
                    'edinet'::VARCHAR AS metadata_source,
                    'annual_only'::VARCHAR AS ttm_method
            ");

        byte[] originalBytes = await File.ReadAllBytesAsync(path);
        var provider = CreateProvider();
        var loaded = await provider.GetMetadataAsync("7203-T");

        Assert.Equal(11m, loaded.ReturnOnEquity);
        Assert.Null(loaded.MetadataLastUpdated);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(path));
        Assert.False(File.Exists(path + ".tmp"));

        var (_, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal(1L, Convert.ToInt64(values["metadata_version"]));
        Assert.Null(values["metadata_last_updated"]);
        Assert.Equal("edinet", values["metadata_source"]);
        Assert.Equal("annual_only", values["ttm_method"]);
    }

    [Fact]
    public async Task SaveStrategyMetadataAsync_PreservesUnknownColumns()
    {
        string path = Path.Combine(_metadataDir, "8058-T.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    'Mitsubishi Corp'::VARCHAR AS short_name,
                    'Mitsubishi Corp'::VARCHAR AS long_name,
                    'JP'::VARCHAR AS region,
                    'Industrials'::VARCHAR AS sector,
                    'Trading'::VARCHAR AS industry,
                    'JPY'::VARCHAR AS currency,
                    2::BIGINT AS metadata_version,
                    9.5::DOUBLE AS return_on_equity,
                    '2026-12-07 00:00:00'::TIMESTAMP AS metadata_last_updated,
                    'edinet_zero_confirmed'::VARCHAR AS debt_source
            ");

        var provider = CreateProvider();
        await provider.SaveStrategyMetadataAsync("8058-T", 2500m, 3000m, 2200m, null, null, null, "watch", reminder: "earnings");

        var (_, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal("watch", values["notes"]);
        Assert.Equal("earnings", values["reminder"]);
        Assert.Equal("edinet_zero_confirmed", values["debt_source"]);
    }

    [Fact]
    public async Task SaveMetadataAsync_PreservesUnknownColumnsFromLegacyDotAliasAndRemovesDotFileAfterCommit()
    {
        string legacyDotPath = Path.Combine(_metadataDir, "BRK.B.meta.parquet");
        string canonicalPath = Path.Combine(_metadataDir, "BRK-B.meta.parquet");
        ExecuteDuckDbCopy(
            legacyDotPath,
            @"
                SELECT
                    'Berkshire Hathaway'::VARCHAR AS short_name,
                    'Berkshire Hathaway Inc.'::VARCHAR AS long_name,
                    'US'::VARCHAR AS region,
                    'Financial Services'::VARCHAR AS sector,
                    'Insurance'::VARCHAR AS industry,
                    'USD'::VARCHAR AS currency,
                    2::BIGINT AS metadata_version,
                    '2026-12-07 00:00:00'::TIMESTAMP AS metadata_last_updated,
                    'edgar'::VARCHAR AS metadata_source,
                    0.202::DOUBLE AS effective_tax_rate
            ");

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("BRK-B", new TickerMetadata("Berkshire Hathaway", "Berkshire Hathaway Inc.", "US", "Financial Services", "Insurance", "USD"));

        Assert.True(File.Exists(canonicalPath));
        Assert.False(File.Exists(legacyDotPath));

        var (_, values, rowCount) = ReadParquetRowAndSchema(canonicalPath);
        Assert.Equal(1, rowCount);
        Assert.Equal("edgar", values["metadata_source"]);
        Assert.Equal(0.202, Convert.ToDouble(values["effective_tax_rate"]), 6);
    }

    [Fact]
    public async Task SaveMetadataAsync_WhenExistingFileHasZeroRows_EmitsUpdatedKnownRowAndTypedNullUnknownColumns()
    {
        string path = Path.Combine(_metadataDir, "9983-T.meta.parquet");
        ExecuteDuckDbCopy(
            path,
            @"
                SELECT
                    short_name,
                    metadata_source,
                    ext_double
                FROM (
                    SELECT
                        'x'::VARCHAR AS short_name,
                        'edinet'::VARCHAR AS metadata_source,
                        1.0::DOUBLE AS ext_double
                ) t
                WHERE 1 = 0
            ");

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("9983-T", new TickerMetadata("Fast Retailing", "Fast Retailing Co.", "JP", "Consumer Cyclical", "Apparel", "JPY"));

        var (types, values, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal("Fast Retailing", values["short_name"]);
        Assert.True(types.ContainsKey("metadata_source"));
        Assert.True(types.ContainsKey("ext_double"));
        Assert.Null(values["metadata_source"]);
        Assert.Null(values["ext_double"]);
    }

    [Fact]
    public async Task SaveMetadataAsync_WhenExistingFileIsCorrupt_FailsClosedAndLeavesExistingFilesIntact()
    {
        string canonicalPath = Path.Combine(_metadataDir, "9984-T.meta.parquet");
        byte[] corruptBytes = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02 };
        await File.WriteAllBytesAsync(canonicalPath, corruptBytes);

        var provider = CreateProvider();
        await provider.SaveMetadataAsync("9984-T", new TickerMetadata("SoftBank", "SoftBank Group", "JP", "Communication Services", "Telecom", "JPY"));

        Assert.True(File.Exists(canonicalPath));
        Assert.Equal(corruptBytes, await File.ReadAllBytesAsync(canonicalPath));
        Assert.Empty(Directory.GetFiles(_metadataDir, "*.tmp"));
    }

    [Fact]
    public async Task KnownMetadataColumns_MatchesExactColumnSetWrittenForFreshMetadataFile()
    {
        string path = Path.Combine(_metadataDir, "6501-T.meta.parquet");
        var provider = CreateProvider();
        await provider.SaveMetadataAsync("6501-T", new TickerMetadata("Hitachi", "Hitachi Ltd.", "JP", "Industrials", "Conglomerates", "JPY"));

        var (types, _, rowCount) = ReadParquetRowAndSchema(path);
        Assert.Equal(1, rowCount);
        Assert.Equal(ParquetMarketDataProvider.KnownMetadataColumns.Count, types.Count);
        foreach (string col in types.Keys)
        {
            Assert.Contains(col, ParquetMarketDataProvider.KnownMetadataColumns);
        }

        Assert.Equal("VARCHAR", types["short_name"], ignoreCase: true);
        Assert.Equal("DOUBLE", types["current_price"], ignoreCase: true);
        Assert.Equal("DOUBLE", types["return_on_equity"], ignoreCase: true);
        Assert.Equal("BIGINT", types["full_time_employees"], ignoreCase: true);
        Assert.Equal("BOOLEAN", types["is_long"], ignoreCase: true);
        Assert.Equal("VARCHAR", types["notes"], ignoreCase: true);
        Assert.Equal("TIMESTAMP", types["metadata_last_updated"], ignoreCase: true);
    }

    [Fact]
    public async Task SaveMetadataAsync_ConcurrentSaves_DoNotLeaveTempFilesOrLosePersistence()
    {
        var provider = CreateProvider();
        var tasks = new Task[6];
        for (int i = 0; i < tasks.Length; i++)
        {
            int idx = i;
            tasks[i] = provider.SaveMetadataAsync(
                "AAPL",
                new TickerMetadata($"Apple-{idx}", "Apple Inc.", "US", "Technology", "Consumer Electronics", "USD", 200m + idx, 199m + idx)
                {
                    ReturnOnEquity = 15.5m + idx,
                    FullTimeEmployees = 160000L + idx,
                    IsLong = idx % 2 == 0,
                    MetadataLastUpdated = new DateTime(2026, 12, 8, 12, 0, idx, DateTimeKind.Utc)
                });
        }

        await Task.WhenAll(tasks);

        Assert.Empty(Directory.GetFiles(_metadataDir, "*.tmp"));
        var loaded = await provider.GetMetadataAsync("AAPL");
        Assert.StartsWith("Apple-", loaded.ShortName, StringComparison.Ordinal);
        Assert.NotNull(loaded.ReturnOnEquity);
        Assert.NotNull(loaded.FullTimeEmployees);
    }

    [Fact]
    public async Task GetMetadataAsync_DifferentMiddleColumnsWithSameCountAndEndpoints_DoesNotReuseStaleColumnMap()
    {
        string pathA = Path.Combine(_metadataDir, "COLMAPA.meta.parquet");
        string pathB = Path.Combine(_metadataDir, "COLMAPB.meta.parquet");

        ExecuteDuckDbCopy(
            pathA,
            @"
                SELECT
                    'Alpha'::VARCHAR AS short_name,
                    12.5::DOUBLE AS return_on_equity,
                    'first_extra'::VARCHAR AS col_x,
                    'Alpha Corp'::VARCHAR AS long_name
            ");

        ExecuteDuckDbCopy(
            pathB,
            @"
                SELECT
                    'Beta'::VARCHAR AS short_name,
                    'second_extra'::VARCHAR AS col_y,
                    34.5::DOUBLE AS return_on_equity,
                    'Beta Corp'::VARCHAR AS long_name
            ");

        var provider = CreateProvider();
        var metaA = await provider.GetMetadataAsync("COLMAPA");
        var metaB = await provider.GetMetadataAsync("COLMAPB");

        Assert.Equal(1250m, metaA.ReturnOnEquity);
        Assert.Equal(3450m, metaB.ReturnOnEquity);
    }
}
