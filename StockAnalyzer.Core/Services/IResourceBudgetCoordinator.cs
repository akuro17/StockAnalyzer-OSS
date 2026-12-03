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
