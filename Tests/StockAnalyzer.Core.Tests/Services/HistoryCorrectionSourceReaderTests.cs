#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Tests.TestHelpers;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("ChildProcess")]
public sealed class HistoryCorrectionSourceReaderTests : IDisposable
{
    private readonly string _root;
    private readonly MarketDataSettings _settings;
    private readonly IOptions<MarketDataSettings> _options;
    private readonly DuckDBConnectionManager _dbManager;
    private readonly HistorySourceReader _reader;

    public HistoryCorrectionSourceReaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sa_history_corr_core_" + Guid.NewGuid().ToString("N"));
        _settings = new MarketDataSettings
        {
            DailyDataPath = Path.Combine(_root, "Daily"),
            WeeklyDataPath = Path.Combine(_root, "Weekly"),
            MonthlyDataPath = Path.Combine(_root, "Monthly"),
            MetadataPath = Path.Combine(_root, "Metadata"),
            TickerListPath = Path.Combine(_root, "tickers.json"),
        };
        Directory.CreateDirectory(_settings.DailyDataPath!);
        _options = Options.Create(_settings);
        _dbManager = new DuckDBConnectionManager(NullLogger<DuckDBConnectionManager>.Instance);
        _reader = new HistorySourceReader(_options, dbManager: _dbManager);
    }

    public void Dispose()
    {
        _dbManager.Dispose();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch { }
    }

    private string WriteSqlParquet(string symbol, string selectSql)
    {
        string path = Path.Combine(_settings.DailyDataPath!, $"{symbol}.parquet");
        string escaped = ParquetMarketDataProvider.FormatDuckDbPath(path);
        using var conn = new DuckDBConnection("DataSource=:memory:");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"COPY ({selectSql}) TO '{escaped}' (FORMAT PARQUET)";
        cmd.ExecuteNonQuery();
        return path;
    }

    [Fact]
    public async Task LoadDailySnapshotAsync_MixedValidInvalidDuplicateAndMissingClose_MatchesStoreParityAndLeavesFilesUntouched()
    {
        string path = WriteSqlParquet("7203-T", @"
            SELECT * FROM (VALUES
                (TIMESTAMP '2024-01-02 00:00:00', 100.0::FLOAT, 105.0::FLOAT, 95.0::FLOAT, 102.0::FLOAT, 1000.0::DOUBLE),
                (TIMESTAMP '2024-01-03 00:00:00', 100.0::FLOAT, 99.0::FLOAT, 95.0::FLOAT, NULL::FLOAT, 500.0::DOUBLE),
                (TIMESTAMP '2024-01-04 00:00:00', 10.0::FLOAT, 9.0::FLOAT, 8.0::FLOAT, 11.0::FLOAT, 3.0::DOUBLE),
                (TIMESTAMP '2024-01-05 09:00:00', 10.0::FLOAT, 12.0::FLOAT, 9.0::FLOAT, 11.0::FLOAT, 12.5::DOUBLE),
                (TIMESTAMP '2024-01-05 15:00:00', 11.0::FLOAT, 13.0::FLOAT, 10.0::FLOAT, 12.0::FLOAT, -0.4::DOUBLE),
                (NULL::TIMESTAMP, 10.0::FLOAT, 12.0::FLOAT, 9.0::FLOAT, 11.0::FLOAT, 100.0::DOUBLE)
            ) AS t(date, open, high, low, close, volume)");

        byte[] beforeBytes = await File.ReadAllBytesAsync(path);
        string expectedSha = Convert.ToHexString(SHA256.HashData(beforeBytes)).ToLowerInvariant();

        var store = new OhlcQuarantineStore(_dbManager, _options);
        IReadOnlyList<OhlcQuarantineEntry> storeAudit = await store.AuditAllDailyAsync(syncManifest: false);
        OhlcQuarantineEntry storeEntry = Assert.Single(storeAudit);

        HistorySourceLoadResult result = await _reader.LoadDailySnapshotAsync("7203.T");

        Assert.Equal(HistorySourceLoadStatus.Loaded, result.Status);
        HistorySourceSnapshot snapshot = Assert.IsType<HistorySourceSnapshot>(result.Snapshot);
        Assert.Equal("7203-T", snapshot.CanonicalSymbol);
        Assert.Equal(expectedSha, snapshot.Sha256Digest);
        Assert.Equal(6, snapshot.Rows.Count);

        // Store-parity counts exclude DuplicateCalendarDay ambiguity.
        Assert.Equal(storeEntry.InvalidBarCount, snapshot.InvalidBarCount);
        Assert.Equal(storeEntry.NonMonotonicBarCount, snapshot.NonMonotonicBarCount);
        Assert.Equal(storeEntry.ReasonCodes.OrderBy(x => x), snapshot.StoreReasonCodes.OrderBy(x => x));

        // Ambiguity counts track all participants of repeated calendar day 2024-01-05.
        Assert.Equal(2, snapshot.AmbiguousDayRowCount);
        Assert.Equal(1, snapshot.AmbiguousDayGroupCount);
        Assert.Equal(5, snapshot.AbnormalRowCount); // rows 1,2,3,4,5 (row 0 is healthy)

        // Row with null Close remains visible and retains raw O/H/L/V without CandleData substitution.
        HistorySourceRow nullCloseRow = snapshot.Rows[1];
        Assert.Equal(new DateOnly(2024, 1, 3), nullCloseRow.Day);
        Assert.Equal(HistoryCellState.Valid, nullCloseRow.Open.State);
        Assert.Equal(HistoryCellState.Missing, nullCloseRow.Close.State);
        Assert.Contains(HistorySourceReader.NonFiniteOrMissingReasonCode, nullCloseRow.ReasonCodes);

        // Row with HighBelowOpen & HighBelowClose.
        HistorySourceRow badOhlc = snapshot.Rows[2];
        Assert.Contains(nameof(CandleViolationCode.HighBelowOpen), badOhlc.ReasonCodes);
        Assert.Contains(nameof(CandleViolationCode.HighBelowClose), badOhlc.ReasonCodes);

        // First 2024-01-05 row has fractional positive volume 12.5 and is still marked ambiguous.
        HistorySourceRow dup1 = snapshot.Rows[3];
        Assert.True(dup1.IsAmbiguousDay);
        Assert.True(dup1.Volume.HasFractionalRawValue);
        Assert.Equal(12.5m, dup1.Volume.RawDecimalValue);
        Assert.Contains(HistorySourceReader.DuplicateCalendarDayReasonCode, dup1.ReasonCodes);

        // Second 2024-01-05 row has negative fractional raw volume -0.4 -> NegativeVolume + DuplicateCalendarDay.
        HistorySourceRow dup2 = snapshot.Rows[4];
        Assert.True(dup2.IsAmbiguousDay);
        Assert.True(dup2.IsInvalid);
        Assert.True(dup2.Volume.IsNegativeRawVolume);
        Assert.Equal(-0.4m, dup2.Volume.RawDecimalValue);
        Assert.Contains(nameof(CandleViolationCode.NegativeVolume), dup2.ReasonCodes);
        Assert.Contains(HistorySourceReader.DuplicateCalendarDayReasonCode, dup2.ReasonCodes);

        // Undated row counted as invalid.
        HistorySourceRow undated = snapshot.Rows[5];
        Assert.Null(undated.Day);
        Assert.True(undated.IsDateMissingOrUnsupported);
        Assert.True(undated.IsInvalid);

        // Read-only guarantee: no manifest created and Parquet bytes unchanged.
        Assert.False(File.Exists(store.ManifestPath));
        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task LoadDailySnapshotAsync_ContinuousFuturesAllowsNonPositivePrices_WhileEquitiesFlagThem()
    {
        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            _settings.DailyDataPath!,
            "CL=F",
            (new DateTime(2024, 1, 5), -5m, -1m, -6m, -2m, 100L),
            (new DateTime(2024, 1, 6), 0m, 1m, 0m, 0m, 0L));

        ParquetFixtureBuilder.SeedDailyOhlcvBars(
            _settings.DailyDataPath!,
            "AAPL",
            (new DateTime(2024, 1, 5), 0m, 1m, 0m, 0m, 100L));

        HistorySourceLoadResult futures = await _reader.LoadDailySnapshotAsync("CL=F");
        HistorySourceLoadResult equity = await _reader.LoadDailySnapshotAsync("AAPL");

        Assert.Equal(HistorySourceLoadStatus.Loaded, futures.Status);
        Assert.Equal(0, futures.Snapshot!.InvalidBarCount);
        Assert.Equal(0, futures.Snapshot.AbnormalRowCount);

        Assert.Equal(HistorySourceLoadStatus.Loaded, equity.Status);
        Assert.Equal(1, equity.Snapshot!.InvalidBarCount);
        Assert.Contains(nameof(CandleViolationCode.NonPositivePrice), equity.Snapshot.Rows[0].ReasonCodes);
    }

    [Fact]
    public async Task LoadDailySnapshotAsync_EmptyMissingMalformedAndInvalidSymbol_DistinguishStates()
    {
        WriteSqlParquet("EMPTY", "SELECT DATE '2024-01-01' AS date, 1.0::FLOAT AS open, 1.0::FLOAT AS high, 1.0::FLOAT AS low, 1.0::FLOAT AS close, 1::BIGINT AS volume WHERE FALSE");
        WriteSqlParquet("NOCLOSE", "SELECT DATE '2024-01-01' AS date, 1.0::FLOAT AS open, 1.0::FLOAT AS high, 1.0::FLOAT AS low, 1::BIGINT AS volume");
        await File.WriteAllBytesAsync(Path.Combine(_settings.DailyDataPath!, "CORRUPT.parquet"), new byte[] { 1, 2, 3, 4 });

        HistorySourceLoadResult empty = await _reader.LoadDailySnapshotAsync("EMPTY");
        HistorySourceLoadResult missing = await _reader.LoadDailySnapshotAsync("NO_SUCH_TICKER");
        HistorySourceLoadResult malformedCols = await _reader.LoadDailySnapshotAsync("NOCLOSE");
        HistorySourceLoadResult corrupt = await _reader.LoadDailySnapshotAsync("CORRUPT");
        HistorySourceLoadResult formula = await _reader.LoadDailySnapshotAsync("AAPL + MSFT");

        Assert.Equal(HistorySourceLoadStatus.Empty, empty.Status);
        Assert.Empty(empty.Snapshot!.Rows);

        Assert.Equal(HistorySourceLoadStatus.NoData, missing.Status);
        Assert.Null(missing.Snapshot);

        Assert.Equal(HistorySourceLoadStatus.Error, malformedCols.Status);
        Assert.Contains(HistorySourceReader.MalformedColumnsReasonCode, malformedCols.ErrorDetail);

        Assert.Equal(HistorySourceLoadStatus.Error, corrupt.Status);
        Assert.Equal(HistorySourceLoadStatus.Error, formula.Status);
    }

    [Fact]
    public async Task LoadDailySnapshotAsync_NonFinitePriceAndNonMonotonicDuplicateTimestamp_FlaggedCorrectly()
    {
        WriteSqlParquet("NAN", @"
            SELECT * FROM (VALUES
                (DATE '2024-01-05', 'NaN'::FLOAT, 12.0::FLOAT, 9.0::FLOAT, 11.0::FLOAT, 100::BIGINT),
                (DATE '2024-01-05', 10.0::FLOAT, 12.0::FLOAT, 9.0::FLOAT, 11.0::FLOAT, 100::BIGINT)
            ) AS t(date, open, high, low, close, volume)");

        HistorySourceLoadResult result = await _reader.LoadDailySnapshotAsync("NAN");

        Assert.Equal(HistorySourceLoadStatus.Loaded, result.Status);
        HistorySourceSnapshot snapshot = result.Snapshot!;
        Assert.Equal(1, snapshot.InvalidBarCount);
        Assert.Equal(1, snapshot.NonMonotonicBarCount);
        Assert.Equal(2, snapshot.AmbiguousDayRowCount);
        Assert.Equal(2, snapshot.AbnormalRowCount);
        Assert.Equal(HistoryCellState.NonFinite, snapshot.Rows[0].Open.State);
        Assert.Contains(HistorySourceReader.NonFiniteOrMissingReasonCode, snapshot.Rows[0].ReasonCodes);
        Assert.Contains(HistorySourceReader.NonMonotonicReasonCode, snapshot.Rows[1].ReasonCodes);
        Assert.Contains(HistorySourceReader.DuplicateCalendarDayReasonCode, snapshot.Rows[1].ReasonCodes);
    }

    [Fact]
    public async Task LoadDailySnapshotAsync_AllowsValidDailyDirectoryJunction()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string physicalDaily = Path.Combine(_root, "PhysicalSharedDaily");
        Directory.CreateDirectory(physicalDaily);
        string physicalParquet = Path.Combine(physicalDaily, "7203-T.parquet").Replace("\\", "/");
        using (var conn = new DuckDB.NET.Data.DuckDBConnection("DataSource=:memory:"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"COPY (SELECT DATE '2024-01-05' AS date, 10.0::FLOAT AS open, 12.0::FLOAT AS high, 9.0::FLOAT AS low, 11.0::FLOAT AS close, 100::BIGINT AS volume) TO '{physicalParquet}' (FORMAT PARQUET);";
            cmd.ExecuteNonQuery();
        }

        string logicalDaily = Path.Combine(_root, "LogicalDailyJunction");
        var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{logicalDaily}\" \"{physicalDaily}\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        proc?.WaitForExit();
        Assert.Equal(0, proc?.ExitCode);

        var junctionSettings = Options.Create(new StockAnalyzer.Core.Models.MarketDataSettings
        {
            DailyDataPath = logicalDaily,
        });
        using var db = new DuckDBConnectionManager(Microsoft.Extensions.Logging.Abstractions.NullLogger<DuckDBConnectionManager>.Instance);
        var junctionReader = new HistorySourceReader(junctionSettings, dbManager: db);

        HistorySourceLoadResult result = await junctionReader.LoadDailySnapshotAsync("7203-T");

        Assert.Equal(HistorySourceLoadStatus.Loaded, result.Status);
        Assert.NotNull(result.Snapshot);
        Assert.Single(result.Snapshot!.Rows);
        Assert.Equal(11m, result.Snapshot.Rows[0].Close.DecimalValue);
    }
}
