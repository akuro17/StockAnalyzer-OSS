using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Search;

namespace StockAnalyzer.Avalonia.Services;

/// <inheritdoc cref="ITickerSyncService"/>
public class TickerSyncService : ITickerSyncService
{
    private readonly IPythonService _pythonService;
    private readonly IDialogService _dialogService;
    private readonly IDispatcherService _dispatcherService;
    private readonly IMarketDataProvider? _marketDataProvider;
    private readonly ITimeFrameManager? _timeFrameManager;
    private readonly StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider? _marketBreadthSeriesProvider;
    private readonly IMessenger _messenger;
    private readonly ILogger<TickerSyncService> _logger;
    private readonly StorageFeatureGate _storageGate;
    private readonly IUserSeriesGuard? _userSeriesGuard;
    private readonly IMetadataSearchSnapshotInvalidator? _snapshotInvalidator;
    private readonly IOhlcQuarantineStore? _quarantineStore;
    private int _isPreflightRunning;

    public TickerSyncService(
        IPythonService pythonService,
        IDialogService dialogService,
        IDispatcherService dispatcherService,
        IMarketDataProvider? marketDataProvider = null,
        ITimeFrameManager? timeFrameManager = null,
        IMessenger? messenger = null,
        ILogger<TickerSyncService>? logger = null,
        StockAnalyzer.Core.Common.IDataStorageState? dataStorageState = null,
        StockAnalyzer.Core.Services.Analysis.IMarketBreadthSeriesProvider? marketBreadthSeriesProvider = null,
        IUserSeriesGuard? userSeriesGuard = null,
        IMetadataSearchSnapshotInvalidator? snapshotInvalidator = null,
        IOhlcQuarantineStore? quarantineStore = null)
    {
        _userSeriesGuard = userSeriesGuard;
        _snapshotInvalidator = snapshotInvalidator;
        _quarantineStore = quarantineStore;
        _storageGate = new StorageFeatureGate(dataStorageState);
        _pythonService = pythonService;
        _dialogService = dialogService;
        _dispatcherService = dispatcherService;
        _marketDataProvider = marketDataProvider;
        _timeFrameManager = timeFrameManager;
        _marketBreadthSeriesProvider = marketBreadthSeriesProvider;
        _messenger = messenger ?? WeakReferenceMessenger.Default;
        _logger = logger ?? NullLogger<TickerSyncService>.Instance;
    }

    public Task SyncSingleTickerAsync(string symbol, Func<Task>? onSyncedAsync = null)
        => SyncSingleTickerAsync(symbol, onSyncedAsync, CancellationToken.None);

    public async Task SyncSingleTickerAsync(string symbol, Func<Task>? onSyncedAsync, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(symbol)) return;
        ct.ThrowIfCancellationRequested();

        // An imported user series is never fetched, trimmed or replaced by the vendor sync: say so before the progress window opens (before any bar is deleted).
        if (_userSeriesGuard != null && await _userSeriesGuard.IsUserSeriesAsync(symbol, ct))
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                string.Format(LocalizationManager.Instance["TickerSync_UserSeriesProtected"], symbol));
            return;
        }

        await StartSingleTickerSyncAsync(symbol, onSyncedAsync, ct);
    }

    private async Task StartSingleTickerSyncAsync(string symbol, Func<Task>? onSyncedAsync, CancellationToken ct)
    {
        // The callers are buttons of other windows (chart sync, ticker notes) that do not know the storage state: refuse here, before the
        // progress window opens, and say why instead of letting every item fail with a write error.
        if (!_storageGate.IsAvailable)
        {
            await _dialogService.ShowAlertAsync(
                LocalizationManager.Instance["Dialog_Error"] ?? "Error",
                _storageGate.DisabledToolTip ?? string.Empty);
            return;
        }

        if (Interlocked.CompareExchange(ref _isPreflightRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            bool envReady = await SyncPreflightHelper.EnsureSyncEnvironmentOrGuideAsync(
                _pythonService,
                _dialogService,
                tickerAlreadyRegistered: false,
                ct: ct);

            if (!envReady)
            {
                return;
            }
        }
        finally
        {
            Volatile.Write(ref _isPreflightRunning, 0);
        }

        var syncSession = _dialogService.CreateMultiSyncProgressSession();
        var vm = syncSession.ViewModel;

        var model = new SyncItemModel(symbol, "D1");
        var itemVm = new SyncItemViewModel(model, _dispatcherService);

        var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var progress = new Progress<int>(value =>
        {
            model.UpdateProgress(value, $"Syncing {value}%");
            _dispatcherService.Post(static i => i.UpdateFromModel(), itemVm);
        });
        itemVm.ProgressReporter = progress;

        itemVm.RequestRetry += async (ivm, retryCt) =>
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(sessionCts.Token, retryCt);
            try
            {
                model.MarkSyncing();
                _dispatcherService.Post(static i => i.UpdateFromModel(), ivm);

                int deleteLatestBarsCount = vm.DeleteLatestBarsCount;
                var currentConfig = new SyncSessionConfig(
                    IsTimeSeriesSyncEnabled: vm.IsTimeSeriesSyncEnabled,
                    IsMetadataSyncEnabled: vm.IsMetadataSyncEnabled,
                    IsAutoSyncEnabled: vm.IsAutoSyncEnabled,
                    IsFullHistoryEnabled: vm.IsFullHistoryEnabled,
                    DelayMinSeconds: vm.DelayMinSeconds,
                    DelayMaxSeconds: vm.DelayMaxSeconds,
                    StartSyncPeriodYears: vm.StartSyncPeriodYears,
                    IsForcePeriodDownloadEnabled: vm.IsForcePeriodDownloadEnabled,
                    IsImputeMissingMetadataEnabled: vm.IsImputeMissingMetadataEnabled
                )
                {
                    TrimLatestBarsCount = vm.IsTimeSeriesSyncEnabled ? deleteLatestBarsCount : 0
                };

                if (!currentConfig.IsTimeSeriesSyncEnabled && deleteLatestBarsCount > 0 && _marketDataProvider != null)
                {
                    linkedCts.Token.ThrowIfCancellationRequested();
                    int deleted = await _marketDataProvider.DeleteLatestTickerDataAsync(symbol, deleteLatestBarsCount);
                    _marketDataProvider.InvalidateMetadataCache(symbol);
                    _snapshotInvalidator?.Invalidate();
                    _timeFrameManager?.InvalidateCache(symbol);
                    _marketBreadthSeriesProvider?.ClearCache();
                    linkedCts.Token.ThrowIfCancellationRequested();
                    if (!currentConfig.IsMetadataSyncEnabled && deleted > 0)
                        currentConfig = currentConfig with { PublishedTrimBarsCount = deleted };
                }

                await _pythonService.RunUpdatePipelineAsync(symbol, currentConfig, ivm.ProgressReporter, linkedCts.Token);

                _marketDataProvider?.InvalidateMetadataCache(symbol);
                _snapshotInvalidator?.Invalidate();
                _timeFrameManager?.InvalidateCache(symbol);
                _marketBreadthSeriesProvider?.ClearCache();

                model.MarkComplete();
                _dispatcherService.Post(static i => i.UpdateFromModel(), ivm);

                _messenger.Send(new TickerDataRefreshedMessage(symbol));

                if (onSyncedAsync != null)
                {
                    await _dispatcherService.PostAsync(static callback => callback(), onSyncedAsync);
                }
            }
            catch (Exception ex)
            {
                if (linkedCts.Token.IsCancellationRequested)
                {
                    model.MarkCanceled();
                }
                else
                {
                    _logger.LogError(ex, "Sync failed for {Symbol}", symbol);
                    model.MarkError(ex.Message, (ex as PythonSyncOutcomeException)?.QuarantinedEntry);
                }
                _dispatcherService.Post(static i => i.UpdateFromModel(), ivm);
            }
        };

        vm.AddItem(itemVm);

        Action stopHandler = () => { try { sessionCts.Cancel(); } catch { } };
        Action closeHandler = () => { try { sessionCts.Cancel(); } catch { } };
        Action startHandler = () =>
        {
            if (sessionCts.IsCancellationRequested)
            {
                sessionCts.Dispose();
                sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            }
            if (itemVm.Status != SyncStatus.Completed)
            {
                itemVm.MarkWaiting();
            }
            _ = Task.Run(async () =>
            {
                await _dispatcherService.PostAsync(
                    static state => state.cmd.ExecuteAsync(state.token),
                    (cmd: itemVm.RetryCommand, token: sessionCts.Token)
                );
            }, sessionCts.Token);
        };

        vm.RequestStopAll += stopHandler;
        vm.RequestClose += closeHandler;
        vm.RequestStartAll += startHandler;

        syncSession.Show(_dialogService.GetMainWindowOwner());

        if (vm.IsAutoSyncEnabled)
        {
            startHandler();
        }

        vm.RequestClose += () =>
        {
            vm.RequestStopAll -= stopHandler;
            vm.RequestClose -= closeHandler;
            vm.RequestStartAll -= startHandler;
            try { sessionCts.Cancel(); } catch { }
            sessionCts.Dispose();
        };
    }
}
