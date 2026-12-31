using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models.HistoryCorrection;

namespace StockAnalyzer.Core.Services.HistoryCorrection;

/// <summary>
/// Read-only raw daily Parquet snapshot reader and diagnostic classifier for History inspection.
/// Never repairs data, never substitutes missing cells, and never mutates quarantine manifests.
/// </summary>
public interface IHistorySourceReader
{
    Task<HistorySourceLoadResult> LoadDailySnapshotAsync(string symbol, CancellationToken cancellationToken = default);
}
