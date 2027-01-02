using System.Threading;
using System.Threading.Tasks;

namespace StockAnalyzer.Core.LiveChartIpc;

/// <summary>
/// Application-layer command handler invoked by <see cref="LiveChartIpcPipeHost"/> for each validated request.
/// </summary>
public interface ILiveChartCommandHandler
{
    /// <summary>
    /// Executes a single live chart IPC command and returns a structured response envelope.
    /// </summary>
    Task<LiveChartCommandResponse> HandleAsync(LiveChartCommandRequest request, CancellationToken cancellationToken);
}
