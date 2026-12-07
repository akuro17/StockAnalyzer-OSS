using System;
using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.Services.Backtest.Rebalance;

/// <summary>
/// Pure-Core service executing periodic rebalance backtests over point-in-time screener conditions and multi-key rankings.
/// </summary>
public interface IRebalanceBacktestService
{
    Task<RebalanceBacktestResult> RunAsync(
        RebalanceBacktestRequest request,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);
}
