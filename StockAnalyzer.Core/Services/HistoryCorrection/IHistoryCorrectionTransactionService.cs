using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.HistoryCorrection;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Saves History corrections via the exclusive storage broker when active, or locally via atomic Parquet swap
/// with per-symbol undo backup when operating in standard writable local desktop mode.
/// </summary>
public interface IHistoryCorrectionTransactionService
{
    bool HasManagedSaveAuthority();

    bool CanSaveLocallyOrManaged();

    bool HasUndoBackup(string symbol);

    Task<HistoryCorrectionSaveResult> SaveAsync(
        HistoryCorrectionPlan plan,
        string? clientSessionId = null,
        CancellationToken cancellationToken = default);

    Task<HistoryCorrectionSaveResult> SaveInlineEditsAsync(
        string symbol,
        IReadOnlyList<HistoryInlineRowEdit> edits,
        CancellationToken cancellationToken = default);

    Task<HistoryCorrectionSaveResult> RestoreBackupAsync(
        string symbol,
        CancellationToken cancellationToken = default);
}
