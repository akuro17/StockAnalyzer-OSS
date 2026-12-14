using System;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>
/// Shared pre-sync Python environment validation and setup guidance coordinator used across
/// single-ticker and batch market-data synchronization entry points.
/// </summary>
internal static class SyncPreflightHelper
{
    /// <summary>
    /// Checks whether the update pipeline Python environment is ready. When not ready, displays
    /// the setup guidance dialog instead of opening Sync Progress and returns <c>false</c>.
    /// Caller cancellation propagates as <see cref="OperationCanceledException"/> without showing UI.
    /// </summary>
    public static async Task<bool> EnsureSyncEnvironmentOrGuideAsync(
        IPythonService pythonService,
        IDialogService dialogService,
        bool tickerAlreadyRegistered = false,
        Action<bool>? setCheckingState = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pythonService);
        ArgumentNullException.ThrowIfNull(dialogService);

        ct.ThrowIfCancellationRequested();

        setCheckingState?.Invoke(true);
        PythonSyncEnvironmentStatus? status;
        try
        {
            status = await pythonService.CheckUpdatePipelineEnvironmentAsync(ct);
        }
        finally
        {
            setCheckingState?.Invoke(false);
        }

        if (status == null || status.IsReady)
        {
            return true;
        }

        ct.ThrowIfCancellationRequested();
        await dialogService.ShowPythonSyncGuidanceAsync(status, tickerAlreadyRegistered, ct);
        return false;
    }
}
