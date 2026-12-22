using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services;

/// <summary>
/// Process-wide coordinator that bounds concurrent heavy working-memory allocations across
/// chart indicators, screener scans, and training jobs against <c>0.80 * MaxWorkingMemoryBudgetBytes</c>.
/// </summary>
public interface IResourceBudgetCoordinator
{
    long EffectiveCeilingBytes { get; }
    long CurrentReservedBytes { get; }
    bool TryAcquire(long estimatedBytes, out IDisposable? lease);
    ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default);
}

/// <summary>One read-only host observation, not an admission or availability result.</summary>
public readonly record struct ResourceBudgetObservation(
    long WorkingMemoryBudgetBytes,
    long ReservationCeilingBytes,
    int EffectiveParallelism,
    double HostMemoryShareRatio);

/// <summary>Optional capability; the supplied profile must be this coordinator's read-only host.</summary>
public interface IResourceBudgetObservationSource
{
    bool TryObserve(ReadOnlyPerformanceProfileService host, out ResourceBudgetObservation observation);
}
