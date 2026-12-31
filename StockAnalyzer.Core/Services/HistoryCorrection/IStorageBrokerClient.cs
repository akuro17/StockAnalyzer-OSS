using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.HistoryCorrection;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Unprivileged client interface for communicating with the isolated storage broker authority.
/// </summary>
public interface IStorageBrokerClient
{
    Task<StorageBrokerSnapshotInfo> GetSnapshotInfoAsync(CancellationToken cancellationToken = default);

    Task<StorageBrokerPreviewResult> PreviewHistoryCorrectionAsync(
        StorageBrokerPreviewRequest request,
        CancellationToken cancellationToken = default);

    Task<StorageBrokerConsentSummary> FetchConsentSummaryAsync(
        string previewId,
        CancellationToken cancellationToken = default);

    Task<StorageBrokerTransactionResult> CommitHistoryCorrectionAsync(
        StorageBrokerCommitRequest request,
        CancellationToken cancellationToken = default);

    Task<StorageBrokerTransactionResult> ExecuteClassBOperationAsync(
        StorageBrokerClassBRequest request,
        CancellationToken cancellationToken = default);

    Task<StorageBrokerTransactionResult> GetTransactionStatusAsync(
        string transactionId,
        CancellationToken cancellationToken = default);
}
