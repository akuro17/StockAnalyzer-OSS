using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Core.ReadOnly;

internal readonly record struct ParquetFileCacheKey(
    string FullPath,
    long Length,
    long LastWriteTimeUtcTicks,
    string? GenerationId = null);

internal sealed class ParquetFileCacheKeyComparer : IEqualityComparer<ParquetFileCacheKey>
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    public static ParquetFileCacheKeyComparer Instance { get; } = new();

    public bool Equals(ParquetFileCacheKey x, ParquetFileCacheKey y)
        => x.Length == y.Length
           && x.LastWriteTimeUtcTicks == y.LastWriteTimeUtcTicks
           && string.Equals(x.GenerationId, y.GenerationId, StringComparison.Ordinal)
           && PathComparer.Equals(x.FullPath, y.FullPath);

    public int GetHashCode(ParquetFileCacheKey obj)
        => HashCode.Combine(PathComparer.GetHashCode(obj.FullPath), obj.Length, obj.LastWriteTimeUtcTicks, obj.GenerationId);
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

    public static decimal ReadRequiredPriceDecimal(object? raw, string columnName)
    {
        if (raw is null or DBNull)
        {
            throw new InvalidDataException($"Required price column '{columnName}' is null.");
        }

        if (raw is decimal dec)
        {
            return dec;
        }

        if (raw is float f)
        {
            if (!float.IsFinite(f) || Math.Abs((double)f) >= IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude)
            {
                throw new InvalidDataException($"Required price column '{columnName}' has non-finite or out-of-range Float32 value.");
            }

            try
            {
                return Convert.ToDecimal(f);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException($"Required price column '{columnName}' overflowed decimal conversion.", ex);
            }
        }

        if (raw is double d)
        {
            if (!double.IsFinite(d) || Math.Abs(d) >= IndicatorDefaultConstants.MaxDoubleToDecimalMagnitude)
            {
                throw new InvalidDataException($"Required price column '{columnName}' has non-finite or out-of-range Float64 value.");
            }

            try
            {
                return Convert.ToDecimal(d);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException($"Required price column '{columnName}' overflowed decimal conversion.", ex);
            }
        }

        try
        {
            return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            throw new InvalidDataException($"Required price column '{columnName}' could not be converted to decimal.", ex);
        }
    }

    public static long ReadRequiredVolumeInt64(object? raw)
    {
        if (raw is null or DBNull)
        {
            throw new InvalidDataException("Required column 'volume' is null.");
        }

        switch (raw)
        {
            case long l:
                return l;
            case int i:
                return i;
            case short s:
                return s;
            case sbyte sb:
                return sb;
            case byte b:
                return b;
            case ushort us:
                return us;
            case uint ui:
                return ui;
            case ulong ul:
                if (ul > (ulong)long.MaxValue)
                {
                    throw new InvalidDataException("Required column 'volume' exceeds Int64.MaxValue.");
                }
                return (long)ul;
            case float f:
                // Half-open [long.MinValue, 2^63): (float)long.MaxValue rounds up to 2^63, so >= rejects 2^63.
                if (!float.IsFinite(f) || !(f >= (float)long.MinValue && f < (float)long.MaxValue))
                {
                    throw new InvalidDataException("Required column 'volume' has non-finite or out-of-range Float32 value.");
                }
                try
                {
                    return Convert.ToInt64(f);
                }
                catch (OverflowException ex)
                {
                    throw new InvalidDataException("Required column 'volume' overflowed Int64 conversion.", ex);
                }
            case double d:
                // Half-open [long.MinValue, 2^63): (double)long.MaxValue rounds up to 2^63, so >= rejects 2^63.
                if (!double.IsFinite(d) || !(d >= (double)long.MinValue && d < (double)long.MaxValue))
                {
                    throw new InvalidDataException("Required column 'volume' has non-finite or out-of-range Float64 value.");
                }
                try
                {
                    return Convert.ToInt64(d);
                }
                catch (OverflowException ex)
                {
                    throw new InvalidDataException("Required column 'volume' overflowed Int64 conversion.", ex);
                }
            case decimal m:
                if (m < long.MinValue || m > long.MaxValue)
                {
                    throw new InvalidDataException("Required column 'volume' is outside Int64 range.");
                }
                try
                {
                    return Convert.ToInt64(m);
                }
                catch (OverflowException ex)
                {
                    throw new InvalidDataException("Required column 'volume' overflowed Int64 conversion.", ex);
                }
            default:
                try
                {
                    return Convert.ToInt64(raw, CultureInfo.InvariantCulture);
                }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
                {
                    throw new InvalidDataException("Required column 'volume' could not be converted to Int64.", ex);
                }
        }
    }
}
