using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.HistoryCorrection;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// S5 on-demand Weekly (W1) and Monthly (MN1) regeneration orchestrator from stored Daily (D1) data.
/// Enforces ownership, write-authority, non-healing quarantine checks, full-series validation, and atomic publication.
/// </summary>
public interface IHistoryTimeFrameRegenerationService
{
    bool HasSupportedWriteAuthority();

    Task<HistoryRegenerationResult> RegenerateAsync(
        string symbol,
        string? expectedSourceSha256 = null,
        CancellationToken cancellationToken = default);
}
