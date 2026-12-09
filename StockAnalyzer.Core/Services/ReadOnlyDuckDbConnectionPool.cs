using System;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DuckDB.NET.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Bounded pool of independent in-memory <see cref="DuckDBConnection"/> instances initialized with <c>SET threads=1;</c>.
/// Eliminates contention between parallel chart/screener reads and background <see cref="DuckDBConnectionManager"/> work while
/// preventing oversubscription inside DuckDB.
/// </summary>
public sealed class ReadOnlyDuckDbConnectionPool : IReadOnlyParquetConnectionPool
{
    public const int MinDefaultPoolSize = 2;
    public const int MaxDefaultPoolSize = 8;

    private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
    private readonly object _gateSync = new();
    private readonly ConcurrentStack<DuckDBConnection> _idleConnections = new();
    private readonly ILogger<ReadOnlyDuckDbConnectionPool> _logger;
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly bool _hasExplicitPoolSize;
    private int _targetPoolSize;
    private int _activeLeases;
    private int _disposed;

    public ReadOnlyDuckDbConnectionPool(
        ILogger<ReadOnlyDuckDbConnectionPool>? logger = null,
        int? poolSize = null,
        IPerformanceProfileService? performanceProfileService = null)
    {
        _logger = logger ?? NullLogger<ReadOnlyDuckDbConnectionPool>.Instance;
        _hasExplicitPoolSize = poolSize.HasValue;
        double shareRatio = ResolveHostShareRatio(performanceProfileService);
        int effectiveSize = poolSize
            ?? (performanceProfileService is not null
                ? ResolveProfilePoolSize(
                    performanceProfileService.ResolveEffectiveResources(),
                    performanceProfileService.CapabilitySnapshot.ProcessorCount,
                    shareRatio)
                : ResolveDefaultPoolSize());
        ArgumentOutOfRangeException.ThrowIfLessThan(effectiveSize, 1);
        _targetPoolSize = effectiveSize;

        if (!_hasExplicitPoolSize && performanceProfileService is not null)
        {
            _performanceProfileService = performanceProfileService;
            _performanceProfileService.ActiveProfileChanged += OnActiveProfileChanged;
        }

        _logger.LogDebug("ReadOnlyDuckDbConnectionPool initialized with PoolSize={PoolSize}.", effectiveSize);
    }

    public int PoolSize => Volatile.Read(ref _targetPoolSize);

    /// <summary>
    /// Computes the default pool size: <c>min(8, max(2, processorCount / 2))</c>.
    /// </summary>
    public static int ResolveDefaultPoolSize(int? processorCountOverride = null)
    {
        int cores = Math.Max(1, processorCountOverride ?? Environment.ProcessorCount);
        return Math.Min(MaxDefaultPoolSize, Math.Max(MinDefaultPoolSize, cores / 2));
    }

    /// <summary>
    /// Derives DuckDB read-pool capacity from active <see cref="ResolvedPerformanceResources"/> capped at
    /// <c>min(32, max(MaxDefaultPoolSize, cores))</c> while preserving <see cref="MinDefaultPoolSize"/>.
    /// </summary>
    public static int ResolveProfilePoolSize(
        ResolvedPerformanceResources resources,
        int? processorCountOverride = null)
        => ResolveProfilePoolSize(resources, processorCountOverride, DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio);

    /// <summary>
    /// Derives DuckDB read-pool capacity from active <see cref="ResolvedPerformanceResources"/> capped at
    /// <c>max(MinDefaultPoolSize, floor(min(32, max(MaxDefaultPoolSize, cores)) * hostMemoryShareRatio))</c>
    /// so shared host deployments enforce proportional DuckDB connection ceilings.
    /// </summary>
    public static int ResolveProfilePoolSize(
        ResolvedPerformanceResources resources,
        int? processorCountOverride,
        double hostMemoryShareRatio)
    {
        ArgumentNullException.ThrowIfNull(resources);
        double ratio = double.IsFinite(hostMemoryShareRatio)
            ? Math.Clamp(hostMemoryShareRatio, DynamicResourceBoundsCalculator.MinHostMemoryShareRatio, DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio)
            : DynamicResourceBoundsCalculator.DefaultReadOnlyHostMemoryShareRatio;
        int cores = Math.Max(1, processorCountOverride ?? Environment.ProcessorCount);
        int standaloneCap = Math.Min(32, Math.Max(MaxDefaultPoolSize, cores));
        int maxCap = Math.Max(MinDefaultPoolSize, (int)Math.Floor(standaloneCap * ratio));
        return Math.Clamp(resources.EffectiveParallelism.Value / 2, MinDefaultPoolSize, maxCap);
    }

    private static double ResolveHostShareRatio(IPerformanceProfileService? performanceProfileService)
        => performanceProfileService is ReadOnlyPerformanceProfileService readOnly
            ? readOnly.HostMemoryShareRatio
            : DynamicResourceBoundsCalculator.MaxHostMemoryShareRatio;

    /// <summary>
    /// Returns <see langword="true"/> only for transient file-sharing locks on an existing Parquet file (Win32 sharing/access locks or
    /// matching DuckDB file-open lock errors), never for missing files or corrupt Parquet payloads.
    /// </summary>
    internal static bool IsTransientParquetLock(Exception error, string filePath)
    {
        ArgumentNullException.ThrowIfNull(error);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        if (TransientFileLockRetry.IsTransientLock(error))
        {
            return true;
        }

        if (error is DuckDBException duckEx)
        {
            return ContainsLockMessage(duckEx.Message)
                || (duckEx.InnerException is { } inner && TransientFileLockRetry.IsTransientLock(inner));
        }

        return false;
    }

    private static bool ContainsLockMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        return message.Contains("file is already open", StringComparison.OrdinalIgnoreCase)
            || message.Contains("cannot open file", StringComparison.OrdinalIgnoreCase)
            || message.Contains("used by another process", StringComparison.OrdinalIgnoreCase)
            || message.Contains("sharing violation", StringComparison.OrdinalIgnoreCase)
            || message.Contains("permission denied", StringComparison.OrdinalIgnoreCase);
    }

    public async ValueTask<IReadOnlyDbConnectionLease> AcquireLeaseAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await AcquireSlotAsync(cancellationToken).ConfigureAwait(false);

        bool handedOut = false;
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

            DuckDBConnection? connection = null;
            while (_idleConnections.TryPop(out var candidate))
            {
                if (candidate.State == ConnectionState.Open)
                {
                    connection = candidate;
                    break;
                }

                SafeDispose(candidate);
            }

            if (connection is null)
            {
                connection = new DuckDBConnection("DataSource=:memory:");
                try
                {
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = "SET threads=1;";
                    await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    SafeDispose(connection);
                    throw;
                }
            }

            var lease = new PooledLease(this, connection);
            handedOut = true;
            return lease;
        }
        finally
        {
            if (!handedOut)
            {
                ReleaseSlot();
            }
        }
    }

    private ValueTask AcquireSlotAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource<bool> tcs;
        lock (_gateSync)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);
            if (_activeLeases < _targetPoolSize)
            {
                _activeLeases++;
                return ValueTask.CompletedTask;
            }

            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Enqueue(tcs);
        }

        return WaitForSlotAsync(tcs, cancellationToken);
    }

    private async ValueTask WaitForSlotAsync(TaskCompletionSource<bool> tcs, CancellationToken cancellationToken)
    {
        using var ctr = cancellationToken.Register(
            static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(),
            tcs);

        try
        {
            await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private void ReturnConnection(DuckDBConnection connection, bool faulted)
    {
        try
        {
            int target = Volatile.Read(ref _targetPoolSize);
            if (faulted || Volatile.Read(ref _disposed) != 0 || connection.State != ConnectionState.Open || _idleConnections.Count >= target)
            {
                SafeDispose(connection);
            }
            else
            {
                _idleConnections.Push(connection);
            }
        }
        finally
        {
            ReleaseSlot();
        }
    }

    private void ReleaseSlot()
    {
        lock (_gateSync)
        {
            _activeLeases = Math.Max(0, _activeLeases - 1);
            DispatchWaitersLocked();
        }
    }

    private void DispatchWaitersLocked()
    {
        if (_disposed != 0)
        {
            while (_waiters.TryDequeue(out var canceled))
            {
                canceled.TrySetException(new ObjectDisposedException(nameof(ReadOnlyDuckDbConnectionPool)));
            }
            return;
        }

        while (_activeLeases < _targetPoolSize && _waiters.TryDequeue(out var next))
        {
            if (next.TrySetResult(true))
            {
                _activeLeases++;
            }
        }
    }

    private void OnActiveProfileChanged(object? sender, PerformanceProfile profile)
    {
        if (_hasExplicitPoolSize || Volatile.Read(ref _disposed) != 0 || _performanceProfileService is null)
        {
            return;
        }

        int updatedSize = ResolveProfilePoolSize(
            _performanceProfileService.ResolveEffectiveResources(),
            _performanceProfileService.CapabilitySnapshot.ProcessorCount,
            ResolveHostShareRatio(_performanceProfileService));

        lock (_gateSync)
        {
            if (_disposed != 0)
            {
                return;
            }

            _targetPoolSize = updatedSize;
            DispatchWaitersLocked();
        }

        while (_idleConnections.Count > updatedSize && _idleConnections.TryPop(out var extra))
        {
            SafeDispose(extra);
        }
    }

    private static void SafeDispose(DuckDBConnection connection)
    {
        try
        {
            connection.Dispose();
        }
        catch (Exception)
        {
            // Disposal best-effort for faulted native connection.
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_performanceProfileService is not null)
        {
            _performanceProfileService.ActiveProfileChanged -= OnActiveProfileChanged;
        }

        lock (_gateSync)
        {
            DispatchWaitersLocked();
        }

        while (_idleConnections.TryPop(out var conn))
        {
            SafeDispose(conn);
        }
    }

    private sealed class PooledLease : IReadOnlyDbConnectionLease
    {
        private readonly ReadOnlyDuckDbConnectionPool _pool;
        private readonly DuckDBConnection _connection;
        private int _returned;
        private bool _faulted;

        public PooledLease(ReadOnlyDuckDbConnectionPool pool, DuckDBConnection connection)
        {
            _pool = pool;
            _connection = connection;
        }

        public DbConnection Connection => _connection;

        public void MarkFaulted() => _faulted = true;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _returned, 1) != 0)
            {
                return;
            }

            _pool.ReturnConnection(_connection, _faulted);
        }
    }
}
