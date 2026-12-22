using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StockAnalyzer.Core.Models.Settings;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Thread-safe singleton implementation of <see cref="IResourceBudgetCoordinator"/> enforcing
/// <c>sum(ActiveReservations) &lt;= 0.80 * MaxWorkingMemoryBudgetBytes</c>.
/// </summary>
public sealed class ResourceBudgetCoordinator : IResourceBudgetCoordinator, IResourceBudgetObservationSource, IDisposable
{
    public const double BudgetUtilizationRatio = 0.80;

    private readonly object _sync = new();
    private readonly Queue<Waiter> _waiters = new();
    private readonly IPerformanceProfileService? _performanceProfileService;
    private readonly ILogger<ResourceBudgetCoordinator>? _logger;
    private readonly long? _explicitCeilingBytes;
    private long _reservedBytes;
    private bool _disposed;

    public ResourceBudgetCoordinator(
        IPerformanceProfileService? performanceProfileService = null,
        ILogger<ResourceBudgetCoordinator>? logger = null,
        long? explicitCeilingBytes = null)
    {
        if (explicitCeilingBytes is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(explicitCeilingBytes), explicitCeilingBytes, "Explicit ceiling must be positive.");
        }

        _performanceProfileService = performanceProfileService;
        _logger = logger;
        _explicitCeilingBytes = explicitCeilingBytes;

        if (_performanceProfileService is not null)
        {
            _performanceProfileService.ActiveProfileChanged += OnActiveProfileChanged;
        }
    }

    public long EffectiveCeilingBytes
    {
        get
        {
            lock (_sync)
            {
                return ComputeCeilingLocked();
            }
        }
    }

    public long CurrentReservedBytes
    {
        get
        {
            lock (_sync)
            {
                return _reservedBytes;
            }
        }
    }

    public bool TryObserve(ReadOnlyPerformanceProfileService host, out ResourceBudgetObservation observation)
    {
        lock (_sync)
        {
            observation = default;
            if (_disposed || host is null || !ReferenceEquals(_performanceProfileService, host))
                return false;

            // Match the existing coordinator -> profile lock order. Profile change events run after its lock is released.
            var resources = host.ResolveEffectiveResources();
            long budget = resources.MaxWorkingMemoryBudgetBytes.Value;
            int parallelism = resources.EffectiveParallelism.Value;
            if (budget < DynamicResourceBoundsCalculator.MinWorkingMemoryHardBytes || parallelism <= 0)
                return false;
            observation = new(budget, _explicitCeilingBytes ?? CeilingFor(budget), parallelism, host.HostMemoryShareRatio);
            return true;
        }
    }

    public bool TryAcquire(long estimatedBytes, out IDisposable? lease)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(estimatedBytes);

        if (estimatedBytes == 0)
        {
            lease = NoOpLease.Instance;
            return true;
        }

        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            long ceiling = ComputeCeilingLocked();
            if (!FitsRemainingCapacityLocked(estimatedBytes, ceiling))
            {
                lease = null;
                return false;
            }

            _reservedBytes += estimatedBytes;
            lease = new BudgetLease(this, estimatedBytes);
            return true;
        }
    }

    public ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(estimatedBytes);
        cancellationToken.ThrowIfCancellationRequested();

        if (estimatedBytes == 0)
        {
            return new ValueTask<IDisposable>(NoOpLease.Instance);
        }

        Waiter waiter;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            long ceiling = ComputeCeilingLocked();
            if (estimatedBytes > ceiling)
            {
                _logger?.LogWarning(
                    "Rejected working-memory reservation ({EstimatedBytes} bytes) exceeding 80% budget ceiling ({CeilingBytes} bytes).",
                    estimatedBytes,
                    ceiling);
                throw new ResourceBudgetExceededException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Requested working-memory reservation ({estimatedBytes:N0} bytes) exceeds 80% budget ceiling ({ceiling:N0} bytes)."),
                    estimatedBytes,
                    ceiling);
            }

            if (_waiters.Count == 0 && FitsRemainingCapacityLocked(estimatedBytes, ceiling))
            {
                _reservedBytes += estimatedBytes;
                return new ValueTask<IDisposable>(new BudgetLease(this, estimatedBytes));
            }

            waiter = new Waiter(estimatedBytes);
            _waiters.Enqueue(waiter);
        }

        return WaitForReservationAsync(waiter, cancellationToken);
    }

    private async ValueTask<IDisposable> WaitForReservationAsync(Waiter waiter, CancellationToken cancellationToken)
    {
        using var ctr = cancellationToken.Register(
            static state => ((Waiter)state!).TryCancel(),
            waiter);

        try
        {
            return await waiter.Tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private void Release(long reservedBytes)
    {
        lock (_sync)
        {
            _reservedBytes = Math.Max(0L, _reservedBytes - reservedBytes);
            DispatchWaitersLocked();
        }
    }

    private void DispatchWaitersLocked()
    {
        if (_disposed)
        {
            while (_waiters.TryDequeue(out var dropped))
            {
                dropped.Tcs.TrySetException(new ObjectDisposedException(nameof(ResourceBudgetCoordinator)));
            }
            return;
        }

        long ceiling = ComputeCeilingLocked();
        while (_waiters.TryPeek(out var head))
        {
            if (head.Tcs.Task.IsCompleted)
            {
                _waiters.Dequeue();
                continue;
            }

            if (head.Bytes > ceiling)
            {
                _waiters.Dequeue();
                head.Tcs.TrySetException(new ResourceBudgetExceededException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Requested working-memory reservation ({head.Bytes:N0} bytes) exceeds 80% budget ceiling ({ceiling:N0} bytes)."),
                    head.Bytes,
                    ceiling));
                continue;
            }

            if (!FitsRemainingCapacityLocked(head.Bytes, ceiling))
            {
                break;
            }

            _waiters.Dequeue();
            var lease = new BudgetLease(this, head.Bytes);
            if (head.Tcs.TrySetResult(lease))
            {
                _reservedBytes += head.Bytes;
            }
        }
    }

    private void OnActiveProfileChanged(object? sender, PerformanceProfile profile)
    {
        lock (_sync)
        {
            if (!_disposed)
            {
                DispatchWaitersLocked();
            }
        }
    }

    // Active leases survive profile shrink. Check subtraction only after ruling out an already exceeded ceiling.
    private bool FitsRemainingCapacityLocked(long estimatedBytes, long ceiling)
        => _reservedBytes <= ceiling && estimatedBytes <= ceiling - _reservedBytes;

    private long ComputeCeilingLocked()
    {
        if (_explicitCeilingBytes is long explicitLimit)
        {
            return explicitLimit;
        }

        long workingBudget = _performanceProfileService is not null
            ? _performanceProfileService.ResolveEffectiveResources().MaxWorkingMemoryBudgetBytes.Value
            : DynamicResourceBoundsCalculator.CreateBuiltInCatalog(
                PerformanceProfileStartupReader.StartupCapabilitySnapshot ?? HardwareCapabilitySnapshot.CaptureCurrent())[PerformanceProfile.BuiltInStandardId]
                .Parameters.MaxWorkingMemoryBudgetBytes;

        return CeilingFor(workingBudget);
    }

    /// <summary>The ceiling a coordinator derives from a working-memory budget.</summary>
    public static long CeilingFor(long workingBudgetBytes) => Math.Max(1L, (long)(workingBudgetBytes * BudgetUtilizationRatio));

    public void Dispose()
    {
        if (_performanceProfileService is not null)
        {
            _performanceProfileService.ActiveProfileChanged -= OnActiveProfileChanged;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DispatchWaitersLocked();
        }
    }

    private sealed class Waiter
    {
        public Waiter(long bytes) => Bytes = bytes;
        public long Bytes { get; }
        public TaskCompletionSource<IDisposable> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void TryCancel() => Tcs.TrySetCanceled();
    }

    private sealed class BudgetLease : IDisposable
    {
        private readonly ResourceBudgetCoordinator _owner;
        private readonly long _bytes;
        private int _disposed;

        public BudgetLease(ResourceBudgetCoordinator owner, long bytes)
        {
            _owner = owner;
            _bytes = bytes;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Release(_bytes);
            }
        }
    }

    private sealed class NoOpLease : IDisposable
    {
        public static NoOpLease Instance { get; } = new();
        public void Dispose() { }
    }
}
