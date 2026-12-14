using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.ReadOnly;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;
using static StockAnalyzer.Core.Tests.Services.ParquetDataServiceLoadCharacterizationTests;

namespace StockAnalyzer.Core.Tests.Services;

/// <summary>The three outcomes of <see cref="IDataReadStatusSource.LoadCandlesWithStatusAsync"/> and their agreement with the plain load.</summary>
public sealed class ParquetDataServiceReadStatusTests : IDisposable
{
    private readonly ReadOnlyDataTreeFixture _fixture = ReadOnlyDataTreeFixture.Create(Days, Msft);
    private readonly DuckDBConnectionManager _db = new();
    private readonly RecordingLogger _log = new();

    public void Dispose()
    {
        _db.Dispose();
        _fixture.Dispose();
    }

    private ParquetDataService Service() => new(_db, Options.Create(_fixture.Settings), _log);

    private string DailyFile => Path.Combine(_fixture.DailyDirectory, Msft + ".parquet");

    [Theory]
    [InlineData(Kind.Valid, DataReadStatus.Read, Days, 0)]
    [InlineData(Kind.Missing, DataReadStatus.FileMissing, 0, 0)]
    [InlineData(Kind.Corrupt, DataReadStatus.Unreadable, 0, 1)]
    [InlineData(Kind.ZeroBytes, DataReadStatus.Unreadable, 0, 1)]
    [InlineData(Kind.HeaderOnly, DataReadStatus.Read, 0, 0)]   // a file with the columns and no row was read: no bar, not unreadable
    public async Task EachKindOfDailyFileHasItsStatus_AndAnUnreadableOneIsLoggedOnce(Kind kind, DataReadStatus expected, int bars, int errors)
    {
        Prepare(kind, DailyFile);

        DataReadResult result = await Service().LoadCandlesWithStatusAsync(Msft, TimeFrame.D1, 0);

        Assert.Equal(expected, result.Status);
        Assert.Equal(bars, result.Candles.Count);
        Assert.Equal(errors, _log.Errors.Count);
    }

    [Theory]
    [InlineData(Kind.Valid)]
    [InlineData(Kind.Missing)]
    [InlineData(Kind.Corrupt)]
    [InlineData(Kind.ZeroBytes)]
    [InlineData(Kind.HeaderOnly)]
    public async Task TheStatusMethodAndThePlainLoadReturnTheSameBars(Kind kind)
    {
        Prepare(kind, DailyFile);

        DataReadResult withStatus = await Service().LoadCandlesWithStatusAsync(Msft, TimeFrame.D1, 0);
        IReadOnlyList<CandleData> plain = await Service().LoadCandlesAsync(Msft, TimeFrame.D1, 0);

        Assert.Equal(plain, withStatus.Candles);
    }

    [Fact]
    public async Task CancellationIsRethrownNeverReportedAsUnreadable()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Service().LoadCandlesWithStatusAsync(Msft, TimeFrame.D1, 0, cancelled.Token));
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public async Task ACountLimitsTheBarsToTheLatestOnes()
    {
        DataReadResult all = await Service().LoadCandlesWithStatusAsync(Msft, TimeFrame.D1, 0);
        DataReadResult latest = await Service().LoadCandlesWithStatusAsync(Msft, TimeFrame.D1, 5);

        Assert.Equal(all.Candles.Skip(Days - 5).ToList(), latest.Candles);
    }

    [Fact]
    public async Task AFrameThatIsNotStoredAsParquetStillThrows()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().LoadCandlesWithStatusAsync(Msft, TimeFrame.H1, 0));
    }

    [Fact]
    public void ReadRequiredPriceDecimal_RejectsNullNonFiniteAndOverflow()
    {
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(null, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(DBNull.Value, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(float.NaN, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(float.PositiveInfinity, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(float.NegativeInfinity, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(double.NaN, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(7.9e27, "close"));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredPriceDecimal(1e28f, "close"));

        Assert.Equal(123.45m, DuckDbParquetReadHelper.ReadRequiredPriceDecimal(123.45m, "close"));
        Assert.Equal(258.5m, DuckDbParquetReadHelper.ReadRequiredPriceDecimal(258.5f, "close"));
    }

    [Fact]
    public void ReadRequiredVolumeInt64_EnforcesHalfOpenRangeAndRejectsNonFinite()
    {
        // (double)long.MaxValue and (float)long.MaxValue both round up to 2^63, which must be rejected.
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64((double)long.MaxValue));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64((float)long.MaxValue));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64(double.NaN));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64(double.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64(float.NegativeInfinity));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64(ulong.MaxValue));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64(null));
        Assert.Throws<InvalidDataException>(() => DuckDbParquetReadHelper.ReadRequiredVolumeInt64(DBNull.Value));

        Assert.Equal(long.MinValue, DuckDbParquetReadHelper.ReadRequiredVolumeInt64((double)long.MinValue));
        Assert.Equal(long.MinValue, DuckDbParquetReadHelper.ReadRequiredVolumeInt64((float)long.MinValue));
        Assert.Equal(long.MaxValue, DuckDbParquetReadHelper.ReadRequiredVolumeInt64(long.MaxValue));
        Assert.Equal(1500L, DuckDbParquetReadHelper.ReadRequiredVolumeInt64(1500.0));
    }

    [Theory]
    [InlineData("CAST('nan' AS FLOAT)")]
    [InlineData("CAST('inf' AS FLOAT)")]
    [InlineData("CAST('-inf' AS FLOAT)")]
    [InlineData("CAST(1e30 AS FLOAT)")]
    public async Task LoadCandlesWithStatusAsync_WhenFloat32NonFiniteOrOverflow_FailsClosedWithoutFaultingPool(string badOpenSql)
    {
        string badPath = Path.Combine(_fixture.DailyDirectory, "BADF.parquet").Replace("\\", "/");
        using (var connection = new DuckDBConnection("DataSource=:memory:"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $@"
                COPY (
                    SELECT DATE '2024-01-02' AS date,
                           {badOpenSql} AS open,
                           CAST(101.0 AS FLOAT) AS high,
                           CAST(99.0 AS FLOAT) AS low,
                           CAST(100.0 AS FLOAT) AS close,
                           CAST(1000 AS BIGINT) AS volume
                ) TO '{badPath}' (FORMAT PARQUET)";
            command.ExecuteNonQuery();
        }

        using var pool = new ReadOnlyDuckDbConnectionPool(poolSize: 1);
        var pooledService = new ParquetDataService(_db, Options.Create(_fixture.Settings), _log, readPool: pool);

        DataReadResult badResult = await pooledService.LoadCandlesWithStatusAsync("BADF", TimeFrame.D1, 0);
        Assert.Equal(DataReadStatus.Unreadable, badResult.Status);
        Assert.Empty(badResult.Candles);
        Assert.Single(_log.Errors);

        // Pool lease was not faulted by InvalidDataException; subsequent read succeeds immediately.
        DataReadResult goodResult = await pooledService.LoadCandlesWithStatusAsync(Msft, TimeFrame.D1, 0);
        Assert.Equal(DataReadStatus.Read, goodResult.Status);
        Assert.Equal(Days, goodResult.Candles.Count);
    }

    [Fact]
    public async Task LoadCandlesWithStatusAsync_WhenOpenHighLowVolumeAreNull_PreservesFallbackImputation()
    {
        string nullColsPath = Path.Combine(_fixture.DailyDirectory, "NULLS.parquet").Replace("\\", "/");
        using (var connection = new DuckDBConnection("DataSource=:memory:"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $@"
                COPY (
                    SELECT DATE '2024-01-02' AS date,
                           CAST(NULL AS FLOAT) AS open,
                           CAST(NULL AS FLOAT) AS high,
                           CAST(NULL AS FLOAT) AS low,
                           CAST(258.5 AS FLOAT) AS close,
                           CAST(NULL AS BIGINT) AS volume
                ) TO '{nullColsPath}' (FORMAT PARQUET)";
            command.ExecuteNonQuery();
        }

        DataReadResult result = await Service().LoadCandlesWithStatusAsync("NULLS", TimeFrame.D1, 0);
        Assert.Equal(DataReadStatus.Read, result.Status);
        CandleData bar = Assert.Single(result.Candles);
        Assert.Equal(258.5m, bar.Close);
        Assert.Equal(258.5m, bar.Open);
        Assert.Equal(258.5m, bar.High);
        Assert.Equal(258.5m, bar.Low);
        Assert.Equal(0L, bar.Volume);
    }
}
