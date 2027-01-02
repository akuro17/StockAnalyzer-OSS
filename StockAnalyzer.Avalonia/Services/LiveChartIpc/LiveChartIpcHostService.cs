using System;
using System.ComponentModel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Discussion;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;

namespace StockAnalyzer.Avalonia.Services.LiveChartIpc;

/// <summary>
/// Manages the single-instance Live Chart IPC Named Pipe host inside StockAnalyzer.Avalonia.
/// Does not claim a pipe or lock file while <c>McpServer.EnableLiveChartControl</c> is false.
/// </summary>
public sealed class LiveChartIpcHostService : IDisposable
{
    private readonly ILiveChartCommandHandler _handler;
    private readonly IMcpServerSettingsManager _settingsManager;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<LiveChartIpcHostService> _logger;
    private readonly string _pipeName;
    private readonly object _sync = new();

    private LiveChartIpcPipeHost? _host;
    private bool _disposed;

    public LiveChartIpcHostService(
        ILiveChartCommandHandler handler,
        IMcpServerSettingsManager settingsManager,
        IDispatcherService dispatcherService,
        IOptions<MarketDataSettings>? marketDataSettings = null,
        ILogger<LiveChartIpcHostService>? logger = null,
        string? pipeNameOverride = null)
    {
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _dispatcherService = dispatcherService ?? throw new ArgumentNullException(nameof(dispatcherService));
        _logger = logger ?? NullLogger<LiveChartIpcHostService>.Instance;

        if (!string.IsNullOrWhiteSpace(pipeNameOverride))
        {
            _pipeName = pipeNameOverride;
        }
        else
        {
            string resolvedDataPath = DiscussionSharingKey.ResolveDataFolder(marketDataSettings?.Value.DailyDataPath);
            _pipeName = LiveChartIpcPipeKey.BuildPipeName(Environment.UserName, resolvedDataPath);
        }

        _settingsManager.PropertyChanged += OnSettingsPropertyChanged;
    }

    public string PipeName => _pipeName;

    public LiveChartIpcHostState HostState
    {
        get
        {
            lock (_sync)
            {
                return _host?.State ?? LiveChartIpcHostState.Stopped;
            }
        }
    }

    /// <summary>
    /// Synchronizes pipe hosting state with the current <c>McpServer.EnableLiveChartControl</c> setting.
    /// </summary>
    public void EnsureSynchronized()
    {
        LiveChartIpcPipeHost? hostToDispose = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            bool enabled = _settingsManager.CurrentSettings.EnableLiveChartControl;
            if (!enabled)
            {
                hostToDispose = _host;
                _host = null;
            }
            else if (_host is null)
            {
                LiveChartIpcPipeHost? claimed = LiveChartIpcPipeHost.TryClaim(
                    _pipeName,
                    _dispatcherService.CheckAccess,
                    ex => _logger.LogWarning(ex, "Live Chart IPC host encountered an unexpected error on pipe '{PipeName}'.", _pipeName));
                if (claimed is null)
                {
                    _logger.LogWarning(
                        "Live Chart IPC pipe '{PipeName}' is already owned by another StockAnalyzer.Avalonia instance; skipping IPC hosting in this process.",
                        _pipeName);
                    return;
                }

                claimed.Start(_handler);
                _host = claimed;
                _logger.LogInformation("Live Chart IPC host started on pipe '{PipeName}'.", _pipeName);
            }
        }

        if (hostToDispose is not null)
        {
            hostToDispose.Dispose();
            _logger.LogInformation("Live Chart IPC host stopped on pipe '{PipeName}'.", _pipeName);
        }
    }

    public void Stop()
    {
        LiveChartIpcPipeHost? hostToDispose;
        lock (_sync)
        {
            hostToDispose = _host;
            _host = null;
        }

        hostToDispose?.Dispose();
    }

    public void Dispose()
    {
        LiveChartIpcPipeHost? hostToDispose;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _settingsManager.PropertyChanged -= OnSettingsPropertyChanged;
            hostToDispose = _host;
            _host = null;
        }

        hostToDispose?.Dispose();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName)
            || string.Equals(e.PropertyName, nameof(IMcpServerSettingsManager.CurrentSettings), StringComparison.Ordinal))
        {
            EnsureSynchronized();
        }
    }
}
