using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.ReadOnly;

internal readonly record struct ParquetFileCacheKey(
    string FullPath,
    long Length,
    long LastWriteTimeUtcTicks);

internal sealed class ParquetFileCacheKeyComparer : IEqualityComparer<ParquetFileCacheKey>
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static ParquetFileCacheKeyComparer Instance { get; } = new();

    public bool Equals(ParquetFileCacheKey x, ParquetFileCacheKey y)
        => x.Length == y.Length
           && x.LastWriteTimeUtcTicks == y.LastWriteTimeUtcTicks
           && PathComparer.Equals(x.FullPath, y.FullPath);

    public int GetHashCode(ParquetFileCacheKey obj)
        => HashCode.Combine(PathComparer.GetHashCode(obj.FullPath), obj.Length, obj.LastWriteTimeUtcTicks);
}

internal static class DuckDbParquetReadHelper
{
    private const int TransientLockMaxRetries = 3;
    private const int TransientLockBaseDelayMs = 20;

    public static async Task<T> ExecuteReadAsync<T>(
        IReadOnlyParquetConnectionPool? readPool,
        DuckDBConnectionManager? dbManager,
        string lockOperationName,
        string symbol,
        string filePath,
        ILogger logger,
        Func<DbConnection, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken)
    {
        if (readPool is not null)
        {
            for (int attempt = 0; ; attempt++)
            {
                using var lease = await readPool.AcquireLeaseAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    return await operation(lease.Connection, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    lease.MarkFaulted();
                    throw;
                }
                catch (Exception ex) when (attempt < TransientLockMaxRetries && ReadOnlyDuckDbConnectionPool.IsTransientParquetLock(ex, filePath))
                {
                    lease.MarkFaulted();
                    int delayMs = TransientLockBaseDelayMs * (1 << attempt);
                    logger.LogDebug(
                        ex,
                        "Transient Parquet lock while reading {Symbol} ({FilePath}); retrying in {DelayMs}ms (attempt {Attempt}/{MaxRetries}).",
                        symbol, filePath, delayMs, attempt + 1, TransientLockMaxRetries);
                    await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    lease.MarkFaulted();
                    throw;
                }
            }
        }

        if (dbManager is null)
        {
            throw new InvalidOperationException("Either IReadOnlyParquetConnectionPool or DuckDBConnectionManager must be configured.");
        }

        using (await dbManager.AcquireLockAsync(lockOperationName, cancellationToken).ConfigureAwait(false))
        {
            if (dbManager.GetConnection() is not DbConnection dbConnection)
            {
                throw new InvalidOperationException("Connection must be a DbConnection to support async operations.");
            }

            return await operation(dbConnection, cancellationToken).ConfigureAwait(false);
        }
    }

    public static DateOnly ConvertToDateOnly(object rawDate) => rawDate switch
    {
        DateOnly d => d,
        DateTime dt => DateOnly.FromDateTime(dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt),
        DateTimeOffset dto => DateOnly.FromDateTime(dto.UtcDateTime),
        string s when DateOnly.TryParse(s, CultureInfo.InvariantCulture, out var parsed) => parsed,
        string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dtoParsed) => DateOnly.FromDateTime(dtoParsed.UtcDateTime),
        _ => DateOnly.FromDateTime(ConvertToUtcDateTime(rawDate))
    };

    public static DateTime ConvertToUtcDateTime(object rawDateTime)
    {
        DateTime dt = rawDateTime switch
        {
            DateTime d => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d,
            DateTimeOffset dto => dto.UtcDateTime,
            string s when DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) => parsed,
            _ => Convert.ToDateTime(rawDateTime, CultureInfo.InvariantCulture)
        };
        if (dt.Kind == DateTimeKind.Local)
        {
            dt = dt.ToUniversalTime();
        }
        return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
    }

    public static decimal ConvertToDecimal(object rawDecimal) => rawDecimal switch
    {
        decimal d => d,
        _ => Convert.ToDecimal(rawDecimal, CultureInfo.InvariantCulture)
    };

    public static decimal? ReadNullableFloatingOrDecimal(object? raw)
    {
        if (raw is null || raw is DBNull) return null;
        if (raw is decimal dec) return dec;
        if (raw is float f)
        {
            return float.IsFinite(f) && Math.Abs((double)f) < IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude
                ? Convert.ToDecimal(f)
                : null;
        }

        if (raw is double d) return IndicatorCalculationHelper.ToDecimalOrNull(d);
        double converted = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
        return IndicatorCalculationHelper.ToDecimalOrNull(converted);
    }
}
