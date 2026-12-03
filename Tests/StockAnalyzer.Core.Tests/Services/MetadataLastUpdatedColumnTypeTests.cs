#nullable enable
using System;
using System.IO;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Portfolio;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>
/// <c>metadata_last_updated</c> is stored as a naive microsecond timestamp whatever the value is: the Python writer (update_metadata.py,
/// METADATA_LAST_UPDATED_DTYPE) writes the same type, so a null must not turn the column into an integer column of the file.
/// </summary>
[Collection("UserStrategyMetadataRepository MarketDataProvider")]
public sealed class MetadataLastUpdatedColumnTypeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_meta_lastupdated_" + Guid.NewGuid().ToString("N"));
    private readonly string _metadataDir;
    private readonly DuckDBConnectionManager _db = new(NullLogger<DuckDBConnectionManager>.Instance);

    public MetadataLastUpdatedColumnTypeTests()
    {
        _metadataDir = Path.Combine(_root, "Metadata");
        Directory.CreateDirectory(_metadataDir);
        Directory.CreateDirectory(Path.Combine(_root, "Daily"));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, true); } catch { /* best-effort cleanup */ }
    }

    private ParquetMarketDataProvider CreateProvider()
    {
        var settings = Options.Create(new MarketDataSettings
        {
            DailyDataPath = Path.Combine(_root, "Daily"),
            MetadataPath = _metadataDir,
            TickerListPath = Path.Combine(_root, "tickers.json"),
        });
        return new ParquetMarketDataProvider(_db, new Mock<IPythonService>().Object, settings, NullLogger<ParquetMarketDataProvider>.Instance);
    }

    private static (string Type, DateTime? Value) ReadColumn(string path)
    {
        using var connection = new DuckDBConnection("DataSource=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT typeof(metadata_last_updated), metadata_last_updated FROM read_parquet('{ParquetMarketDataProvider.FormatDuckDbPath(path)}')";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetDateTime(1));
    }

    [Fact]
    public async Task SaveMetadata_WithoutATimestamp_WritesATimestampColumnHoldingNull()
    {
        await CreateProvider().SaveMetadataAsync("7203-T", new TickerMetadata("7203-T", "Toyota Motor", "", "Unknown", "Unknown", ""));

        var (type, value) = ReadColumn(Path.Combine(_metadataDir, "7203-T.meta.parquet"));

        Assert.Equal("TIMESTAMP", type);
        Assert.Null(value);
    }

    [Fact]
    public async Task SaveMetadata_WithATimestamp_WritesThatTimestampUnchanged()
    {
        var updated = new DateTime(2026, 11, 1, 12, 30, 45, DateTimeKind.Utc);
        await CreateProvider().SaveMetadataAsync("7203-T", new TickerMetadata("7203-T", "Toyota Motor", "", "Unknown", "Unknown", "") { MetadataLastUpdated = updated });

        var (type, value) = ReadColumn(Path.Combine(_metadataDir, "7203-T.meta.parquet"));

        Assert.Equal("TIMESTAMP", type);
        Assert.Equal(updated, value);
    }
}
