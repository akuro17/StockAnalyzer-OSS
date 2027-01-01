using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Constants;

namespace StockAnalyzer.Avalonia.Services;

public sealed class WorkspaceCoordinator : IWorkspaceCoordinator
{
    private readonly IIndicatorFactory _indicatorFactory;
    private readonly LayoutStateStore _stateStore;
    private readonly IWorkspaceSerializationService _serializationService;
    private readonly IWatchlistManager _watchlistManager;
    private readonly IDispatcherService _dispatcherService;
    private readonly ILogger<WorkspaceCoordinator> _logger;
    private readonly string _defaultWorkspacePath;
    private readonly IWorkspaceTolerantReader _tolerantReader;
    private readonly CorruptFilePreserver _filePreserver;
    private readonly IDataStorageState? _dataStorageState;
    private readonly WorkspaceWriteLease? _workspaceLease;

    /// <summary>Test seam overriding <see cref="_filePreserver"/> so throwing or cancelled preservation can be tested deterministically.</summary>
    internal Func<string, string?>? PreserveOverride { get; init; }

    private sealed class PreserveOnceGuard
    {
        public bool Attempted;
    }

    private IWorkspaceLayoutTarget? _viewModel;
    private bool _isBound;

    /// <param name="tolerantReader">Stage 1 of the restore; a default reader when omitted.</param>
    /// <param name="filePreserver">Keeps a copy of a workspace file that is about to be protected; a default preserver when omitted.</param>
    /// <param name="dataStorageState">When it reports a read-only data folder, start-up locks automatic saving (reason StorageReadOnly); omitted = writable.</param>
    public WorkspaceCoordinator(
        LayoutStateStore stateStore,
        IWorkspaceSerializationService serializationService,
        IWatchlistManager watchlistManager,
        IOptions<WorkspaceCoordinatorOptions> options,
        IDispatcherService dispatcherService,
        ILogger<WorkspaceCoordinator> logger,
        IWorkspaceTolerantReader? tolerantReader = null,
        CorruptFilePreserver? filePreserver = null,
        IDataStorageState? dataStorageState = null,
        WorkspaceWriteLease? workspaceLease = null,
        IIndicatorFactory? indicatorFactory = null)
    {
        _dataStorageState = dataStorageState;
        _workspaceLease = workspaceLease;
        _indicatorFactory = indicatorFactory ?? IndicatorFactory.Default;
        _tolerantReader = tolerantReader ?? new WorkspaceTolerantReader();
        _filePreserver = filePreserver ?? new CorruptFilePreserver();
        _stateStore = stateStore ?? throw new ArgumentNullException(nameof(stateStore));
        _serializationService = serializationService ?? throw new ArgumentNullException(nameof(serializationService));
        _watchlistManager = watchlistManager ?? throw new ArgumentNullException(nameof(watchlistManager));
        _dispatcherService = dispatcherService ?? throw new ArgumentNullException(nameof(dispatcherService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        var opt = options?.Value ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(opt.WorkspacePath))
            throw new ArgumentException("WorkspacePath must not be null or whitespace.", nameof(options));

        _defaultWorkspacePath = opt.WorkspacePath;
    }

    public void Bind(IWorkspaceLayoutTarget viewModel)
    {
        if (_isBound)
            throw new InvalidOperationException("WorkspaceCoordinator has already been bound to a target. Re-binding is prohibited.");

        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _isBound = true;
    }

    public async Task InitializeWorkspaceAsync(string? customPath = null)
    {
        if (!_isBound || _viewModel == null)
            throw new InvalidOperationException("WorkspaceCoordinator must be bound to IWorkspaceLayoutTarget before initialization.");

        string targetPath = customPath ?? _defaultWorkspacePath;
        _logger.LogInformation("Starting workspace restoration pipeline. Target Path: {Path}", targetPath);
        _stateStore.LifecycleState = WorkspaceLifecycleState.LoadingWorkspace;

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var preserveGuard = new PreserveOnceGuard();
        try
        {
            // A data folder that cannot be written is decided once at start-up (DataStorageProbe); every default-path save would only fail.
            // Engage synchronously in the owning state before any await so queued saves are blocked immediately.
            if (_dataStorageState is { Current.IsWritable: false })
            {
                _stateStore.EngageStorageReadOnlyLock();
            }

            await ClearUnavailableIndicatorsAsync().ConfigureAwait(false);
            // Stage 1: read the file without touching the screen. Stage 2: apply only what stage 1 produced.
            var read = await _tolerantReader.ReadAsync(targetPath).ConfigureAwait(false);
            await RestoreFromReadAsync(read, targetPath, preserveGuard).ConfigureAwait(false);

            stopwatch.Stop();
            _logger.LogInformation("Workspace restoration finished ({Status}) in {ElapsedMs} ms. Target Path: {Path}", read.Status, stopwatch.ElapsedMilliseconds, targetPath);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Workspace restoration pipeline failed in {ElapsedMs} ms. Falling back to default layout.", stopwatch.ElapsedMilliseconds);

            // Block automatic writes synchronously in the owning state before any await or preservation.
            if (_stateStore.RestoreIssue is null)
            {
                _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.RestoreFailed, null, Array.Empty<WorkspaceLoadWarning>()));
            }
            var copy = TryPreserveOnce(targetPath, preserveGuard);
            if (copy != null)
            {
                _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.RestoreFailed, copy, Array.Empty<WorkspaceLoadWarning>()));
            }
            await ApplyDefaultLayoutSafelyAsync().ConfigureAwait(false);
        }
        finally
        {
            _stateStore.LifecycleState = WorkspaceLifecycleState.Ready;
        }
    }

    /// <summary>Branches on the stage 1 outcome. A file that could not be restored completely is preserved and locks automatic saving.</summary>
    private async Task RestoreFromReadAsync(WorkspaceLoadResult read, string targetPath, PreserveOnceGuard preserveGuard)
    {
        switch (read.Status)
        {
            case WorkspaceReadStatus.Missing:
                _logger.LogWarning("Workspace settings file not found. Applying default layout.");
                await ApplyDefaultLayoutAndTabsAsync().ConfigureAwait(false);
                return;

            case WorkspaceReadStatus.Empty:
                _logger.LogWarning("Workspace settings file is empty. Applying default layout.");
                await ApplyDefaultLayoutAndTabsAsync().ConfigureAwait(false);
                return;

            case WorkspaceReadStatus.Unreadable:
                _logger.LogError("Workspace settings file is unreadable. Applying default layout and protecting the file.");
                _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.PartialRestore, null, read.Warnings));
                if (TryPreserveOnce(targetPath, preserveGuard) is { } unreadableCopy)
                {
                    _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.PartialRestore, unreadableCopy, read.Warnings));
                }
                await ApplyDefaultLayoutAndTabsAsync().ConfigureAwait(false);
                return;

            case WorkspaceReadStatus.NewerSchema:
                // Nothing is loaded and nothing is copied (the file is valid, only newer); saving would downgrade it.
                _logger.LogWarning("Workspace settings file was written by a newer version. Applying default layout and protecting the file.");
                _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.NewerSchema, null, read.Warnings));
                await ApplyDefaultLayoutAndTabsAsync().ConfigureAwait(false);
                return;
        }

        var settings = read.Settings!;
        var unavailable = CollectUnavailableIndicators(settings);
        var warnings = read.Warnings.Concat(WorkspaceSettingsNormalizer.NormalizeForGui(settings, _indicatorFactory)).ToList();

        try
        {
            // Dispatch to UI thread to apply settings deterministically
            await _dispatcherService.PostAsync(static s =>
            {
                s.Coord.RestoreAll(s.Settings);
                if (s.Unavailable.Count != 0) s.Coord._viewModel!.ShowUnavailableIndicators(s.Unavailable);
                return Task.CompletedTask;
            }, (Coord: this, Settings: settings, Unavailable: unavailable)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Stage 1 removes data-caused failures; a view-model failure is still possible. No rollback (screen state cannot be snapshotted):
            // block automatic writes synchronously BEFORE any await or preservation, preserve once, then apply fallback.
            _logger.LogError(ex, "Applying the workspace to the screen failed. Applying default layout and protecting the file.");
            _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.RestoreFailed, null, warnings));
            if (TryPreserveOnce(targetPath, preserveGuard) is { } failedCopy)
            {
                _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.RestoreFailed, failedCopy, warnings));
            }
            await ApplyDefaultLayoutSafelyAsync().ConfigureAwait(false);
            return;
        }

        if (new WorkspaceLoadResult(read.Status, settings, warnings).RequiresAutoSaveLock)
        {
            _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.PartialRestore, null, warnings));
            if (TryPreserveOnce(targetPath, preserveGuard) is { } partialCopy)
            {
                _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.PartialRestore, partialCopy, warnings));
            }
        }
        else if (warnings.Count > 0)
        {
            _logger.LogInformation("Workspace restored with {Count} cosmetic normalisation(s); nothing was lost.", warnings.Count);
        }
    }

    private Task ApplyDefaultLayoutAsync() =>
        _dispatcherService.PostAsync(static coord => { coord.RestoreLayoutSettings(null); return Task.CompletedTask; }, this);

    private async Task ApplyDefaultLayoutSafelyAsync()
    {
        try
        {
            await ApplyDefaultLayoutAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Fallback failure must keep the automatic-save lock engaged and must not trigger a second preservation pass.
            _logger.LogError(ex, "Applying the default fallback layout failed; automatic saving stays locked.");
        }
    }

    private Task ApplyDefaultLayoutAndTabsAsync() =>
        _dispatcherService.PostAsync(static coord =>
        {
            coord.RestoreLayoutSettings(null);
            coord._viewModel?.InitializeDefaultPanelTabs();
            return Task.CompletedTask;
        }, this);

    /// <summary>Copies the original file next to itself at most once per restore. Returns the copy's path, or null on failure/cancellation (the lock stays engaged).</summary>
    private string? TryPreserveOnce(string path, PreserveOnceGuard guard)
    {
        if (guard.Attempted)
        {
            return null;
        }

        guard.Attempted = true;
        try
        {
            if (PreserveOverride is { } overridePreserve)
            {
                return overridePreserve(path);
            }

            return _filePreserver.TryPreserve(path, out var copy) ? copy : null;
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogWarning(ex, "Preserving the original workspace file was cancelled; automatic saving stays locked.");
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Preserving the original workspace file failed; automatic saving stays locked.");
            return null;
        }
    }

    public bool IsAutoSaveLocked => _stateStore.AutoSaveLock != AutoSaveLock.None;

    public async Task SaveActiveWorkspaceAsync(string? customPath = null)
    {
        if (!_isBound || _viewModel == null)
            throw new InvalidOperationException("WorkspaceCoordinator must be bound to IWorkspaceLayoutTarget before saving.");

        bool isAutoSave = customPath == null;
        // Only the default file is protected; a path the user chose explicitly is always written.
        if (isAutoSave && IsAutoSaveLocked)
        {
            _logger.LogDebug("Default workspace save skipped. Automatic saving is locked: {Lock}", _stateStore.AutoSaveLock);
            return;
        }

        await TrySaveAsync(customPath ?? _defaultWorkspacePath, isAutoSave).ConfigureAwait(false);
    }

    public async Task<bool> SaveCurrentStateAndUnlockAsync()
    {
        if (!_isBound || _viewModel == null)
            throw new InvalidOperationException("WorkspaceCoordinator must be bound to IWorkspaceLayoutTarget before saving.");

        // Nothing can be written below a read-only data folder, and the lock cannot be lifted before a restart.
        if (_stateStore.AutoSaveLock == AutoSaveLock.StorageReadOnly)
        {
            _logger.LogWarning("Saving the current state is not possible: the data folder is not writable.");
            return false;
        }

        try
        {
            if (!await TrySaveAsync(_defaultWorkspacePath, isAutoSave: false).ConfigureAwait(false))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // TrySaveAsync already logged it. The lock stays so the file is not left half-trusted.
            _logger.LogWarning(ex, "Saving the current state failed; automatic saving stays locked.");
            return false;
        }

        // Unlock only after the write succeeded, so a failed save never leaves the file unprotected.
        _stateStore.ReleaseAutoSaveLock();
        return true;
    }

    /// <summary>Captures the screen state and writes it to <paramref name="targetPath"/>. False when the lifecycle is not Ready (nothing written).</summary>
    public void GuardExportDestination(string path)
    {
        _workspaceLease?.GuardDestination(path);
        if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(_defaultWorkspacePath), StringComparison.OrdinalIgnoreCase)
            && !DataStorageGuard.IsWritable(_dataStorageState))
            throw new UnauthorizedAccessException("Default workspace storage is read-only.");
    }

    private async Task<bool> TrySaveAsync(string targetPath, bool isAutoSave)
    {
        if (_stateStore.LifecycleState != WorkspaceLifecycleState.Ready)
        {
            _logger.LogWarning("Workspace save requested but LifecycleState is not Ready. Saving is suspended.");
            return false;
        }

        if (isAutoSave && IsAutoSaveLocked)
        {
            _logger.LogDebug("Default workspace save rejected before capture. Automatic saving is locked: {Lock}", _stateStore.AutoSaveLock);
            return false;
        }

        _logger.LogInformation("Capturing active workspace settings. Target Path: {Path}", targetPath);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        WorkspaceSettings settings = new WorkspaceSettings();
        List<CoreIndicatorSettings> indicatorSnapshot = new();

        // Copy snapshot safely on the UI thread to avoid collection concurrent modification
        await _dispatcherService.PostAsync(static s =>
        {
            s.Target.CaptureWorkspaceSettings(s.Settings);

            // Null-safe indicators copy
            var indicators = s.Target.GetIndicators();
            if (indicators != null)
            {
                foreach (var indicator in indicators)
                {
                    var cloned = indicator.Snapshot();
                    if (cloned != null)
                    {
                        s.Snapshot.Add(cloned);
                    }
                }
            }
            s.Settings.Indicators = s.Snapshot;
            return Task.CompletedTask;
        }, (Target: _viewModel!, Settings: settings, Snapshot: indicatorSnapshot));

        try
        {
            if (isAutoSave && IsAutoSaveLocked)
            {
                _logger.LogDebug("Default workspace save rejected at commit admission. Automatic saving is locked: {Lock}", _stateStore.AutoSaveLock);
                return false;
            }

            // Reuse existing serialization service for atomic file replacement
            GuardExportDestination(targetPath);
            await _serializationService.SaveAsync(settings, targetPath).ConfigureAwait(false);
            stopwatch.Stop();
            _logger.LogInformation("Workspace atomically saved to disk in {ElapsedMs} ms. Target Path: {Path}", stopwatch.ElapsedMilliseconds, targetPath);
            return true;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Failed to execute atomic workspace save operation in {ElapsedMs} ms.", stopwatch.ElapsedMilliseconds);
            throw;
        }
    }

    public void ForceSaveSync(WorkspaceSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));

        if (IsAutoSaveLocked)
        {
            _logger.LogInformation("Shutdown workspace save skipped. Automatic saving is locked: {Lock}", _stateStore.AutoSaveLock);
            return;
        }

        try
        {
            GuardExportDestination(_defaultWorkspacePath);
            _serializationService.Save(settings, _defaultWorkspacePath);
        }
        catch (Exception ex) when (ex is IOException ||
                                   ex is UnauthorizedAccessException ||
                                   ex is System.Text.Json.JsonException ||
                                   ex is System.Security.SecurityException)
        {
            _logger.LogError(ex, "Failed to save workspace settings atomically on shutdown. DefaultPath={DefaultPath}", _defaultWorkspacePath);
        }
    }

    private void RestoreLayoutSettings(WorkspaceSettings? settings)
    {
        if (_viewModel == null) return;

        if (settings == null)
        {
            // Centralized defaults safely clamped
            _viewModel.IsLeftPanelVisible = true;
            _viewModel.LeftPanelWidth = LayoutConstants.DefaultLeftWidth;
            _viewModel.IsLeftPanelPinned = true;
            _viewModel.IsRightPanelVisible = true;
            _viewModel.RightPanelWidth = LayoutConstants.DefaultRightWidth;
            _viewModel.IsRightPanelPinned = true;
            _viewModel.IsTopPanelVisible = false;
            _viewModel.TopPanelHeight = LayoutConstants.DefaultTopHeight;
            _viewModel.IsTopPanelPinned = true;
            _viewModel.IsBottomPanelVisible = true;
            _viewModel.BottomPanelHeight = LayoutConstants.DefaultBottomHeight;
            _viewModel.IsBottomPanelPinned = true;

            _viewModel.LeftSelectedTabIndex = 0;
            _viewModel.RightSelectedTabIndex = 0;
            _viewModel.TopSelectedTabIndex = 0;
            _viewModel.BottomSelectedTabIndex = 0;


            return;
        }

        _viewModel.RestoreChartSettings(settings);

        // Centralized boundaries clamping to prevent layout engine freezes
        _viewModel.IsLeftPanelVisible = settings.IsLeftPanelVisible;
        _viewModel.LeftPanelWidth = Math.Clamp(settings.LeftPanelWidth, LayoutConstants.MinPanelWidthClamp, LayoutConstants.MaxPanelWidthClamp);
        _viewModel.IsLeftPanelPinned = settings.IsLeftPanelPinned;

        _viewModel.IsRightPanelVisible = settings.IsRightPanelVisible;
        _viewModel.RightPanelWidth = Math.Clamp(settings.RightPanelWidth, LayoutConstants.MinPanelWidthClamp, LayoutConstants.MaxPanelWidthClamp);
        _viewModel.IsRightPanelPinned = settings.IsRightPanelPinned;

        _viewModel.IsTopPanelVisible = settings.IsTopPanelVisible;
        _viewModel.TopPanelHeight = Math.Clamp(settings.TopPanelHeight, LayoutConstants.MinPanelHeightClamp, LayoutConstants.MaxPanelHeightClamp);
        _viewModel.IsTopPanelPinned = settings.IsTopPanelPinned;

        _viewModel.IsBottomPanelVisible = settings.IsBottomPanelVisible;
        _viewModel.BottomPanelHeight = Math.Clamp(settings.BottomPanelHeight, LayoutConstants.MinPanelHeightClamp, LayoutConstants.MaxPanelHeightClamp);
        _viewModel.IsBottomPanelPinned = settings.IsBottomPanelPinned;

        // Clamping selected tab indices
        var indices = settings.PanelSelectedTabIndices;
        _viewModel.LeftSelectedTabIndex = ClampTabIndex(indices, "Left", _viewModel.LeftPanelTabs.Count);
        _viewModel.RightSelectedTabIndex = ClampTabIndex(indices, "Right", _viewModel.RightPanelTabs.Count);
        _viewModel.TopSelectedTabIndex = ClampTabIndex(indices, "Top", _viewModel.TopPanelTabs.Count);
        _viewModel.BottomSelectedTabIndex = ClampTabIndex(indices, "Bottom", _viewModel.BottomPanelTabs.Count);

        // Restore indicators. Each indicator is healed in isolation so that one corrupted
        // or schema-mismatched entry (e.g. a workspace file saved by a newer build) is
        // skipped and logged rather than throwing out of this method -- which would abort
        // the *entire* workspace restore (ticker, tabs, watchlists included, not just
        // indicators) via InitializeWorkspaceAsync's outer catch/fallback.
        if (settings.Indicators != null)
        {
            var healthyIndicators = new List<CoreIndicatorSettings>();
            foreach (var indicator in settings.Indicators)
            {
                if (indicator == null)
                {
                    _logger.LogWarning("Skipping null indicator entry in workspace settings.");
                    continue;
                }

                try
                {
                    if (!IndicatorAvailability.IsUnregistered(indicator, _indicatorFactory))
                        DefaultCoreIndicatorSettings.AutoHeal(indicator);
                    healthyIndicators.Add(indicator);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to restore indicator {DisplayName} (TypeEnum={TypeEnum}); skipping it.", indicator.DisplayName, indicator.TypeEnum);
                }
            }
            _viewModel.ApplyIndicators(healthyIndicators);
        }
        else
        {
            _viewModel.ApplyIndicators(Array.Empty<CoreIndicatorSettings>());
        }
    }

    private static int ClampTabIndex(Dictionary<string, int>? indices, string key, int tabCount)
    {
        if (tabCount <= 0) return 0;
        if (indices == null || !indices.TryGetValue(key, out int index)) return 0;
        return (index < 0 || index >= tabCount) ? 0 : index;
    }

    /// <summary>
    /// Runs the full restoration sequence in the order required by <see cref="RestoreSelectedTicker"/>
    /// (must precede tab collection restoration). Shared by both restoration entry points
    /// (<see cref="InitializeWorkspaceAsync"/>, <see cref="ApplyLoadedWorkspaceAsync"/>) so the
    /// sequence cannot drift between them.
    /// </summary>
    private void RestoreAll(WorkspaceSettings settings)
    {
        RestoreLayoutSettings(settings);
        RestoreSelectedTicker(settings);
        RestoreTabCollections(settings);
        RestoreDetachedWindows(settings);
        RestoreWatchlistAndColumns(settings);
    }

    private void RestoreSelectedTicker(WorkspaceSettings settings)
    {
        if (_viewModel == null) return;

        // Must run before RestoreTabCollections: Sync-enabled Chart tabs query
        // MainWindowViewModel.SelectedTicker (via CurrentTickerRequestMessage) synchronously
        // during their own restoration. If SelectedTicker has not been restored yet, they
        // fall back to the hardcoded default symbol instead of the persisted ticker.
        if (!string.IsNullOrEmpty(settings.SelectedTicker))
        {
            _viewModel.SelectedTicker = settings.SelectedTicker;
        }
    }

    private void RestoreTabCollections(WorkspaceSettings settings)
    {
        if (_viewModel == null) return;
        _logger.LogDebug("Restoring tab collections from workspace settings...");
        _viewModel.ApplyPanelTabs(settings);
    }

    private void RestoreDetachedWindows(WorkspaceSettings settings)
    {
        if (_viewModel == null) return;
        _logger.LogDebug("Restoring detached windows from workspace settings...");
        _viewModel.RestoreDetachedTabs(settings);
    }

    private void RestoreWatchlistAndColumns(WorkspaceSettings settings)
    {
        if (_viewModel == null) return;
        _logger.LogDebug("Restoring active watchlist selection and column sorts...");

        // SelectedTicker is restored earlier by RestoreSelectedTicker (must run before
        // RestoreTabCollections); see that method for the reason.

        // Initialize Watchlist Manager using injected interface dependency
        if (settings.WatchlistProfiles != null)
        {
            _watchlistManager.Initialize(settings.WatchlistProfiles);
            _viewModel.RefreshTickerListNodes();

            // Must run before ImportFilterSettings: a saved FilterNode's ParentId can point at a
            // custom category or list folder (Add Filter is available on both), and
            // ImportFilterSettings resolves ParentId via FindNodeById(Groups, ...) - if that parent
            // doesn't exist in Groups yet, the filter is silently dropped (and, since it never gets
            // re-attached, is permanently lost on the very next workspace save).
            if (settings.CustomTickerCategories != null)
            {
                _viewModel.ImportCustomTickerCategories(settings.CustomTickerCategories);
            }

            if (settings.TagFilters != null)
            {
                _logger.LogInformation("Restoring {Count} TagFilters from workspace settings.", settings.TagFilters.Count);
                _viewModel.ImportFilterSettings(settings.TagFilters);
            }
            else
            {
                _logger.LogInformation("Workspace settings has no TagFilters to restore.");
            }
        }
        else
        {
            _logger.LogInformation("WatchlistProfiles is null; skipping watchlist/filter restoration.");
        }

        if (settings.SelectedWatchlistId.HasValue)
        {
            var profile = _watchlistManager.GetAllProfiles().FirstOrDefault(p => p.Id == settings.SelectedWatchlistId.Value);
            if (profile != null)
            {
                _viewModel.SelectTickerListNodeById(profile.Id);
            }
        }

        if (!string.IsNullOrEmpty(settings.SelectedTimeframe) &&
            Enum.TryParse<TimeframeType>(settings.SelectedTimeframe, true, out var timeframe))
        {
            _viewModel.SetTimeframe(timeframe); // Directly call timeframe-typed overload to keep type safety
        }

        // Restore TickerList column visibility
        if (settings.TickerListVisibleColumns != null && settings.TickerListVisibleColumns.Count > 0)
        {
            _logger.LogDebug("Restoring {Count} visible columns from workspace settings.", settings.TickerListVisibleColumns.Count);
            _viewModel.SetActiveColumns(settings.TickerListVisibleColumns);
        }

        // Restore TickerList column widths
        if (settings.TickerListColumnWidths != null && settings.TickerListColumnWidths.Count > 0)
        {
            _logger.LogDebug("Restoring {Count} custom column widths from workspace settings.", settings.TickerListColumnWidths.Count);
            _viewModel.ApplyColumnWidths(settings.TickerListColumnWidths);
        }

        // Restore the per-list Column Customization dropdown selections (after the selected list and the
        // Active Columns working set, which the selector snapshots when a template becomes the selected entry)
        // The shared selection is stored first (no apply); the call below then applies the active store.
        _viewModel.RestoreTickerSharedColumnTemplateSelection(settings.TickerListSharedColumnTemplateId);
        _viewModel.RestoreTickerColumnTemplateSelection(settings.TickerListColumnTemplateByList);

        // Restore TickerList sort state
        if (!string.IsNullOrEmpty(settings.TickerListSortColumn))
        {
            _logger.LogDebug("Restoring sort state: {Column} direction={Direction}.", settings.TickerListSortColumn, settings.TickerListSortDirection);
            _viewModel.ApplySortState(settings.TickerListSortColumn, settings.TickerListSortDirection);
        }
    }

    public async Task ApplyLoadedWorkspaceAsync(WorkspaceSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        if (!_isBound || _viewModel == null)
            throw new InvalidOperationException("WorkspaceCoordinator must be bound to IWorkspaceLayoutTarget before applying layout.");

        _logger.LogInformation("Applying pre-loaded workspace settings (SchemaVersion={Version})", settings.SchemaVersion);

        // A file without a watchlist section carries no watchlists; it must not wipe the ones the user has now.
        // Taken over as a NEW list (never the manager's own list) and BEFORE normalising, so the file's selected
        // watchlist is validated against the taken-over profiles.
        List<UnavailableIndicatorRow> unavailable;
        IReadOnlyList<WorkspaceLoadWarning> warnings;
        try
        {
            settings.WatchlistProfiles ??= _watchlistManager.GetAllProfiles().ToList();
            unavailable = CollectUnavailableIndicators(settings);
            warnings = WorkspaceSettingsNormalizer.NormalizeForGui(settings, _indicatorFactory);
        }
        catch
        {
            // No UI apply yet: retire the preceding notice, without turning a preparation failure into a restore lock.
            await ClearUnavailableIndicatorsAsync();
            throw;
        }

        _stateStore.LifecycleState = WorkspaceLifecycleState.LoadingWorkspace;

        try
        {
            await ClearUnavailableIndicatorsAsync();
            await _dispatcherService.PostAsync(static s =>
            {
                s.Coord.RestoreAll(s.Settings);
                if (s.Unavailable.Count != 0) s.Coord._viewModel!.ShowUnavailableIndicators(s.Unavailable);
                return Task.CompletedTask;
            }, (Coord: this, Settings: settings, Unavailable: unavailable));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The screen may be half-applied and cannot be rolled back; keep it from ever being auto-saved over the default file.
            // No preserved copy: the file the user chose is theirs and is untouched.
            _logger.LogError(ex, "Applying the loaded workspace failed; automatic saving is locked.");
            _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.RestoreFailed, null, warnings));
            throw;
        }
        finally
        {
            _stateStore.LifecycleState = WorkspaceLifecycleState.Ready;
        }

        if (warnings.Any(w => w.Severity == WorkspaceWarningSeverity.Lossy))
        {
            _stateStore.EngageAutoSaveLock(new WorkspaceRestoreIssue(WorkspaceRestoreIssueKind.PartialRestore, null, warnings));
        }
        else
        {
            // The user replaced the state on purpose and nothing was lost: the screen is trustworthy again.
            _stateStore.ReleaseAutoSaveLock();
        }
    }

    private Task ClearUnavailableIndicatorsAsync() => _dispatcherService.PostAsync(static target =>
    {
        target.ShowUnavailableIndicators(Array.Empty<UnavailableIndicatorRow>());
        return Task.CompletedTask;
    }, _viewModel!);

    private List<UnavailableIndicatorRow> CollectUnavailableIndicators(WorkspaceSettings settings)
    {
        var rows = new List<UnavailableIndicatorRow>();
        Append(settings.Indicators, null, null);
        if (settings.PanelCharts is { } panels)
            for (int i = 0; i < panels.Count; ++i) Append(panels[i]?.Indicators, i, null);
        if (settings.DetachedTabs is { } tabs)
            for (int i = 0; i < tabs.Count; ++i) Append(tabs[i]?.Indicators, null, i);
        return rows;

        void Append(List<CoreIndicatorSettings>? entries, int? panel, int? detached)
        {
            if (entries is null) return;
            for (int i = 0; i < entries.Count; ++i)
                if (entries[i] is { } row && IndicatorAvailability.IsUnregistered(row, _indicatorFactory))
                    rows.Add(new(panel, detached, i, row.Id, row.TypeEnum!.Value));
        }
    }

    public async Task<WorkspaceSettings> CaptureCurrentWorkspaceAsync()
    {
        if (!_isBound || _viewModel == null)
            throw new InvalidOperationException("WorkspaceCoordinator must be bound to IWorkspaceLayoutTarget before capturing layout.");

        WorkspaceSettings settings = new WorkspaceSettings();
        List<CoreIndicatorSettings> indicatorSnapshot = new();

        await _dispatcherService.PostAsync(static s =>
        {
            s.Target.CaptureWorkspaceSettings(s.Settings);

            var indicators = s.Target.GetIndicators();
            if (indicators != null)
            {
                foreach (var indicator in indicators)
                {
                    var cloned = indicator.Snapshot();
                    if (cloned != null)
                    {
                        s.Snapshot.Add(cloned);
                    }
                }
            }
            s.Settings.Indicators = s.Snapshot;
            return Task.CompletedTask;
        }, (Target: _viewModel!, Settings: settings, Snapshot: indicatorSnapshot));

        return settings;
    }
}
