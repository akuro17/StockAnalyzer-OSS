using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services.ChartSpec;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.ChartSpec;

namespace StockAnalyzer.Avalonia.Services.LiveChartIpc;

/// <summary>
/// Descriptor pairing a live <see cref="ChartViewModel"/> with its hosting surface metadata.
/// </summary>
public sealed record LiveChartTargetEntry(
    ChartViewModel ViewModel,
    LiveChartTargetKind Kind,
    string Title,
    string? ContainerId,
    bool IsDetached,
    bool HasDrawingToolbar);

/// <summary>
/// Snapshot of currently hosted live chart surfaces collected on the UI thread.
/// </summary>
public sealed record LiveChartTargetCollection(
    IReadOnlyList<LiveChartTargetEntry> Entries,
    bool IsTruncated);

/// <summary>
/// UI-thread-marshalled handler for Live Chart IPC Bridge commands.
/// Enforces fail-closed mutation guards, tab InstanceId routing, SupportsIndicators checks,
/// AutoSaveLock warnings, and zero mutation to user drawings or Data/Drawings/.
/// </summary>
public sealed class LiveChartCommandHandler : ILiveChartCommandHandler
{
    private readonly Func<LiveChartTargetCollection> _targetProvider;
    private readonly IMcpServerSettingsManager _settingsManager;
    private readonly IDispatcherService _dispatcherService;
    private readonly LayoutStateStore? _layoutStateStore;
    private readonly IIndicatorFactory? _indicatorFactory;
    private readonly Func<ChartViewModel, CancellationToken, Task>? _aiOverlayRefreshHook;

    public LiveChartCommandHandler(
        Func<LiveChartTargetCollection> targetProvider,
        IMcpServerSettingsManager settingsManager,
        IDispatcherService dispatcherService,
        LayoutStateStore? layoutStateStore = null,
        IIndicatorFactory? indicatorFactory = null,
        Func<ChartViewModel, CancellationToken, Task>? aiOverlayRefreshHook = null)
    {
        _targetProvider = targetProvider ?? throw new ArgumentNullException(nameof(targetProvider));
        _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        _dispatcherService = dispatcherService ?? throw new ArgumentNullException(nameof(dispatcherService));
        _layoutStateStore = layoutStateStore;
        _indicatorFactory = indicatorFactory;
        _aiOverlayRefreshHook = aiOverlayRefreshHook ?? (static (vm, ct) => vm.RefreshAiOverlayAsync(ct));
    }

    /// <summary>
    /// Enumerates the Main Chart, attached panel Chart tabs, and detached Chart tabs.
    /// Must be invoked on the UI thread.
    /// </summary>
    public static LiveChartTargetCollection EnumerateFromMainWindow(
        MainWindowViewModel mainWindow,
        IDetachedTabManager detachedTabManager)
    {
        ArgumentNullException.ThrowIfNull(mainWindow);
        ArgumentNullException.ThrowIfNull(detachedTabManager);

        var raw = new List<LiveChartTargetEntry>();
        raw.Add(new LiveChartTargetEntry(
            mainWindow.ChartViewModel,
            LiveChartTargetKind.MainChart,
            mainWindow.ChartViewModel.TabHeaderText,
            ContainerId: null,
            IsDetached: false,
            HasDrawingToolbar: true));

        AppendPanelTabs(raw, mainWindow.LeftPanelTabs, "Left");
        AppendPanelTabs(raw, mainWindow.RightPanelTabs, "Right");
        AppendPanelTabs(raw, mainWindow.TopPanelTabs, "Top");
        AppendPanelTabs(raw, mainWindow.BottomPanelTabs, "Bottom");

        foreach (WorkspaceViewItem item in detachedTabManager.DetachedTabs)
        {
            if (item.ViewModel is ChartViewModel chartVm)
            {
                raw.Add(new LiveChartTargetEntry(
                    chartVm,
                    LiveChartTargetKind.ChartTab,
                    string.IsNullOrWhiteSpace(item.Title) ? chartVm.TabHeaderText : item.Title,
                    item.ContainerId,
                    IsDetached: true,
                    HasDrawingToolbar: false));
            }
        }

        return NormalizeTargets(raw);
    }

    /// <summary>
    /// Deduplicates by <see cref="ChartViewModel.InstanceId"/>, sorts (MainChart first, then ordinal GUID),
    /// and caps at <see cref="LiveChartIpcLimits.MaxTabCountReported"/>.
    /// </summary>
    public static LiveChartTargetCollection NormalizeTargets(IEnumerable<LiveChartTargetEntry> rawEntries)
    {
        ArgumentNullException.ThrowIfNull(rawEntries);

        var seen = new HashSet<Guid>();
        var deduped = new List<LiveChartTargetEntry>();

        foreach (LiveChartTargetEntry entry in rawEntries)
        {
            if (entry.ViewModel is null || entry.ViewModel.IsDisposed)
            {
                continue;
            }

            if (seen.Add(entry.ViewModel.InstanceId))
            {
                deduped.Add(entry);
            }
        }

        deduped.Sort(static (left, right) =>
        {
            int kindCmp = left.Kind.CompareTo(right.Kind);
            if (kindCmp != 0)
            {
                return kindCmp;
            }

            return string.CompareOrdinal(
                left.ViewModel.InstanceId.ToString("D"),
                right.ViewModel.InstanceId.ToString("D"));
        });

        bool truncated = deduped.Count > LiveChartIpcLimits.MaxTabCountReported;
        if (truncated)
        {
            deduped.RemoveRange(LiveChartIpcLimits.MaxTabCountReported, deduped.Count - LiveChartIpcLimits.MaxTabCountReported);
        }

        return new LiveChartTargetCollection(deduped, truncated);
    }

    public Task<LiveChartCommandResponse> HandleAsync(LiveChartCommandRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        LiveChartError? envelopeError = LiveChartIpcRequestValidator.ValidateEnvelope(request);
        if (envelopeError is not null)
        {
            return Task.FromResult(LiveChartCommandResponse.Failure(request.RequestId ?? string.Empty, envelopeError));
        }

        return RunOnUiThreadAsync(request, cancellationToken);
    }

    private async Task<LiveChartCommandResponse> RunOnUiThreadAsync(LiveChartCommandRequest request, CancellationToken cancellationToken)
    {
        LiveChartCommandResponse? response = null;
        ChartViewModel? overlayRefreshTarget = null;
        IReadOnlyList<ChartViewModel>? overlayRefreshTargets = null;

        if (_dispatcherService.CheckAccess())
        {
            (response, overlayRefreshTarget, overlayRefreshTargets) = ExecuteCoreOnUiThread(request);
        }
        else
        {
            var box = new DispatchState(this, request);
            await _dispatcherService.PostAsync(static s =>
            {
                (s.Response, s.OverlayTarget, s.OverlayTargets) = s.Handler.ExecuteCoreOnUiThread(s.Request);
                return Task.CompletedTask;
            }, box).ConfigureAwait(false);

            response = box.Response;
            overlayRefreshTarget = box.OverlayTarget;
            overlayRefreshTargets = box.OverlayTargets;
        }

        if (response is null)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InternalError, "Live chart command did not produce a response."));
        }

        if (response.Ok && _aiOverlayRefreshHook is not null)
        {
            if (overlayRefreshTargets is not null)
            {
                foreach (ChartViewModel vm in overlayRefreshTargets)
                {
                    await _aiOverlayRefreshHook(vm, cancellationToken).ConfigureAwait(false);
                }
            }
            else if (overlayRefreshTarget is not null)
            {
                await _aiOverlayRefreshHook(overlayRefreshTarget, cancellationToken).ConfigureAwait(false);
            }

            // Re-capture snapshot on UI thread so overlay count/revision reflect the refresh.
            if (request.Operation == LiveChartOperation.SyncAiDrawingsOverlay)
            {
                if (_dispatcherService.CheckAccess())
                {
                    response = CaptureUpdatedSnapshotAfterOverlay(request);
                }
                else
                {
                    var refreshBox = new DispatchState(this, request);
                    await _dispatcherService.PostAsync(static s =>
                    {
                        s.Response = s.Handler.CaptureUpdatedSnapshotAfterOverlay(s.Request);
                        return Task.CompletedTask;
                    }, refreshBox).ConfigureAwait(false);
                    response = refreshBox.Response ?? response;
                }
            }
        }

        return response;
    }

    private sealed class DispatchState
    {
        public DispatchState(LiveChartCommandHandler handler, LiveChartCommandRequest request)
        {
            Handler = handler;
            Request = request;
        }

        public LiveChartCommandHandler Handler { get; }
        public LiveChartCommandRequest Request { get; }
        public LiveChartCommandResponse? Response { get; set; }
        public ChartViewModel? OverlayTarget { get; set; }
        public IReadOnlyList<ChartViewModel>? OverlayTargets { get; set; }
    }

    private (LiveChartCommandResponse Response, ChartViewModel? OverlayTarget, IReadOnlyList<ChartViewModel>? OverlayTargets) ExecuteCoreOnUiThread(
        LiveChartCommandRequest request)
    {
        // Guard 1: transient shutdown window when setting flips true -> false while listening.
        if (!_settingsManager.CurrentSettings.EnableLiveChartControl)
        {
            return (
                LiveChartCommandResponse.Failure(
                    request.RequestId,
                    new LiveChartError(
                        LiveChartIpcErrorCodes.LiveControlDisabled,
                        "Live chart control is disabled in settings.",
                        Hint: LiveChartIpcErrorCodes.AppNotRunningHint)),
                null,
                null);
        }

        LiveChartTargetCollection targets = _targetProvider();

        if (request.Operation == LiveChartOperation.ListChartTargets)
        {
            var infos = new List<LiveChartTargetInfo>(targets.Entries.Count);
            foreach (LiveChartTargetEntry item in targets.Entries)
            {
                infos.Add(BuildTargetInfo(item));
            }

            return (LiveChartCommandResponse.Success(request.RequestId, targets: infos), null, null);
        }

        LiveChartTargetEntry? entry = ResolveTarget(targets.Entries, request.TargetInstanceId);
        if (entry is null || entry.ViewModel.IsDisposed)
        {
            return (
                LiveChartCommandResponse.Failure(
                    request.RequestId,
                    new LiveChartError(
                        LiveChartIpcErrorCodes.TargetNotFound,
                        request.TargetInstanceId.HasValue
                            ? $"No live chart target found for InstanceId '{request.TargetInstanceId.Value:D}'."
                            : "Main Chart target is not available.",
                        nameof(request.TargetInstanceId),
                        "Re-query ListChartTargets after app restart or tab recreation.")),
                null,
                null);
        }

        return request.Operation switch
        {
            LiveChartOperation.GetLiveState => (ExecuteGetLiveState(request, entry, targets.IsTruncated), null, null),
            LiveChartOperation.SetChartContext => (ExecuteSetChartContext(request, entry, targets.IsTruncated), null, null),
            LiveChartOperation.ApplyIndicators => (ExecuteApplyIndicators(request, entry, targets.IsTruncated), null, null),
            LiveChartOperation.ApplyChartSpec => (ExecuteApplyChartSpec(request, entry, targets.IsTruncated), null, null),
            LiveChartOperation.SyncAiDrawingsOverlay => ExecuteSyncAiDrawingsOverlay(request, entry, targets),
            _ => (
                LiveChartCommandResponse.Failure(
                    request.RequestId,
                    new LiveChartError(LiveChartIpcErrorCodes.UnsupportedOperation, $"Operation '{request.Operation}' is not supported.")),
                null,
                null),
        };
    }

    private LiveChartCommandResponse ExecuteGetLiveState(
        LiveChartCommandRequest request,
        LiveChartTargetEntry entry,
        bool isTruncated)
    {
        return BuildSnapshotResponse(request.RequestId, entry, isTruncated);
    }

    private LiveChartCommandResponse ExecuteSetChartContext(
        LiveChartCommandRequest request,
        LiveChartTargetEntry entry,
        bool isTruncated)
    {
        if (!TryDeserializePayload<SetChartContextPayload>(request.PayloadJson, out var payload, out var parseError))
        {
            return LiveChartCommandResponse.Failure(request.RequestId, parseError!);
        }

        if (payload!.Symbol is null && !payload.TimeFrame.HasValue && !payload.ChartType.HasValue && !payload.PriceScale.HasValue)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "At least one context field must be specified."));
        }

        ChartViewModel vm = entry.ViewModel;
        string? trimmedSymbol = null;
        if (payload.Symbol is not null)
        {
            trimmedSymbol = payload.Symbol.Trim();
            var symbolProbe = new ChartSpecV1(
                ChartSpecLimits.CurrentSchemaVersion,
                trimmedSymbol,
                TimeFrame.D1,
                ChartType.Candlestick,
                PriceScaleType.Linear,
                ChartRangeSpec.Causal(ChartSpecLimits.DefaultBarCount),
                new ChartAppearanceSpec(),
                Array.Empty<ChartSpecIndicatorEntry>(),
                Array.Empty<ChartSpecDrawingRef>());

            var symbolCheck = ChartSpecValidator.Validate(symbolProbe);
            if (!symbolCheck.IsSuccess)
            {
                return LiveChartCommandResponse.Failure(
                    request.RequestId,
                    ToValidationError(symbolCheck.OmittedItems, nameof(SetChartContextPayload.Symbol)));
            }
        }

        if (payload.TimeFrame.HasValue && !DataServiceTimeFrames.Supported.Contains(payload.TimeFrame.Value))
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"TimeFrame '{payload.TimeFrame.Value}' is not supported; expected D1, W1, or MN1.",
                    nameof(SetChartContextPayload.TimeFrame)));
        }

        if (payload.ChartType.HasValue && !Enum.IsDefined(payload.ChartType.Value))
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"ChartType '{payload.ChartType.Value}' is not defined.",
                    nameof(SetChartContextPayload.ChartType)));
        }

        if (payload.PriceScale.HasValue && !Enum.IsDefined(payload.PriceScale.Value))
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"PriceScale '{payload.PriceScale.Value}' is not defined.",
                    nameof(SetChartContextPayload.PriceScale)));
        }

        bool changingSymbol = trimmedSymbol is not null && !string.Equals(trimmedSymbol, vm.Symbol, StringComparison.OrdinalIgnoreCase);
        bool changingTimeFrame = payload.TimeFrame.HasValue && payload.TimeFrame.Value != vm.SelectedTimeFrame.ToCoreTimeFrame();

        LiveChartError? blockError = IsChartMutationBlocked(
            entry,
            changingSymbol,
            changingTimeFrame,
            requiresIndicatorSupport: false,
            effectiveChartType: vm.ChartType);

        if (blockError is not null)
        {
            return LiveChartCommandResponse.Failure(request.RequestId, blockError);
        }

        if (trimmedSymbol is not null)
        {
            vm.Symbol = trimmedSymbol;
        }

        if (payload.TimeFrame.HasValue)
        {
            vm.SelectedTimeFrame = payload.TimeFrame.Value.ToTimeframeType();
        }

        if (payload.ChartType.HasValue)
        {
            vm.ChartType = payload.ChartType.Value;
        }

        if (payload.PriceScale.HasValue)
        {
            vm.PriceScale = payload.PriceScale.Value;
        }

        return BuildSnapshotResponse(request.RequestId, entry, isTruncated);
    }

    private LiveChartCommandResponse ExecuteApplyIndicators(
        LiveChartCommandRequest request,
        LiveChartTargetEntry entry,
        bool isTruncated)
    {
        if (!TryDeserializePayload<ApplyIndicatorsPayload>(request.PayloadJson, out var payload, out var parseError))
        {
            return LiveChartCommandResponse.Failure(request.RequestId, parseError!);
        }

        if (!Enum.IsDefined(payload!.Mode))
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, $"Mode '{payload.Mode}' is not supported.", nameof(ApplyIndicatorsPayload.Mode)));
        }

        if (payload.Indicators is null)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Indicators collection must not be null.", nameof(ApplyIndicatorsPayload.Indicators)));
        }

        if (payload.Mode != LiveChartApplyIndicatorsMode.Replace && payload.Indicators.Count == 0)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Indicators must not be empty when mode is '{payload.Mode}'.",
                    nameof(ApplyIndicatorsPayload.Indicators)));
        }

        if (payload.Indicators.Count > ChartSpecLimits.MaxIndicators)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.LimitExceeded,
                    $"Indicator count {payload.Indicators.Count} exceeds limit {ChartSpecLimits.MaxIndicators}.",
                    nameof(ApplyIndicatorsPayload.Indicators)));
        }

        ChartViewModel vm = entry.ViewModel;
        LiveChartError? blockError = IsChartMutationBlocked(
            entry,
            changingSymbol: false,
            changingTimeFrame: false,
            requiresIndicatorSupport: true,
            effectiveChartType: vm.ChartType);

        if (blockError is not null)
        {
            return LiveChartCommandResponse.Failure(request.RequestId, blockError);
        }

        LiveChartError? payloadIdError = ValidateNoDuplicateIds(payload.Indicators);
        if (payloadIdError is not null)
        {
            return LiveChartCommandResponse.Failure(request.RequestId, payloadIdError);
        }

        ChartSpecProjectionResult<ChartSpecV1> currentCapture = CaptureCurrentSpec(vm);
        if (!currentCapture.IsSuccess || currentCapture.Value is null)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InternalError, "Unable to capture current chart specification for indicator merge."));
        }

        if (!TryMergeIndicators(payload.Mode, currentCapture.Value.Indicators, payload.Indicators, out List<ChartSpecIndicatorEntry> merged, out LiveChartError? mergeError))
        {
            return LiveChartCommandResponse.Failure(request.RequestId, mergeError!);
        }

        if (merged.Count > ChartSpecLimits.MaxIndicators)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.LimitExceeded,
                    $"Resulting indicator count {merged.Count} exceeds limit {ChartSpecLimits.MaxIndicators}."));
        }

        LiveChartError? graphError = ValidateIndicatorGraph(merged);
        if (graphError is not null)
        {
            return LiveChartCommandResponse.Failure(request.RequestId, graphError);
        }

        if (merged.Count == 0)
        {
            vm.ApplyIndicators(Array.Empty<CoreIndicatorSettings>());
            return BuildSnapshotResponse(request.RequestId, entry, isTruncated);
        }

        var candidateSpec = currentCapture.Value with
        {
            Indicators = merged,
            Drawings = Array.Empty<ChartSpecDrawingRef>(),
        };

        ChartSpecProjectionResult<WorkspaceSettings> projected = WorkspaceChartSpecAdapter.ToWorkspaceSettings(
            candidateSpec,
            mode: ChartSpecProjectionMode.Strict,
            indicatorFactory: _indicatorFactory);

        if (!projected.IsSuccess || projected.Value is null)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                ToValidationError(projected.OmittedItems, nameof(ApplyIndicatorsPayload.Indicators)));
        }

        vm.ApplyIndicators(projected.Value.Indicators);
        return BuildSnapshotResponse(request.RequestId, entry, isTruncated);
    }

    private LiveChartCommandResponse ExecuteApplyChartSpec(
        LiveChartCommandRequest request,
        LiveChartTargetEntry entry,
        bool isTruncated)
    {
        if (!TryDeserializePayload<ApplyChartSpecPayload>(request.PayloadJson, out var payload, out var parseError))
        {
            return LiveChartCommandResponse.Failure(request.RequestId, parseError!);
        }

        if (payload!.Spec is null)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Spec must not be null.", nameof(ApplyChartSpecPayload.Spec)));
        }

        ChartSpecV1 spec = payload.Spec;
        ChartSpecProjectionResult<ChartSpecV1> validation = ChartSpecValidator.Validate(spec);
        if (!validation.IsSuccess)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                ToValidationError(validation.OmittedItems, nameof(ApplyChartSpecPayload.Spec)));
        }

        ChartViewModel vm = entry.ViewModel;
        bool changingSymbol = !string.Equals(spec.Symbol.Trim(), vm.Symbol, StringComparison.OrdinalIgnoreCase);
        bool changingTimeFrame = spec.TimeFrame != vm.SelectedTimeFrame.ToCoreTimeFrame();
        bool requiresIndicators = spec.Indicators.Count > 0;

        LiveChartError? blockError = IsChartMutationBlocked(
            entry,
            changingSymbol,
            changingTimeFrame,
            requiresIndicatorSupport: requiresIndicators,
            effectiveChartType: spec.ChartType);

        if (blockError is not null)
        {
            return LiveChartCommandResponse.Failure(request.RequestId, blockError);
        }

        if (requiresIndicators)
        {
            LiveChartError? dupError = ValidateNoDuplicateIds(spec.Indicators);
            if (dupError is not null)
            {
                return LiveChartCommandResponse.Failure(request.RequestId, dupError);
            }

            LiveChartError? graphError = ValidateIndicatorGraph(spec.Indicators);
            if (graphError is not null)
            {
                return LiveChartCommandResponse.Failure(request.RequestId, graphError);
            }
        }

        ChartSpecProjectionResult<WorkspaceSettings> projected = WorkspaceChartSpecAdapter.ToWorkspaceSettings(
            spec,
            mode: ChartSpecProjectionMode.Strict,
            indicatorFactory: _indicatorFactory);

        if (!projected.IsSuccess || projected.Value is null)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                ToValidationError(projected.OmittedItems, nameof(ApplyChartSpecPayload.Spec)));
        }

        WorkspaceSettings ws = projected.Value;
        vm.Symbol = ws.SelectedTicker;
        vm.SelectedTimeFrame = spec.TimeFrame.ToTimeframeType();
        vm.ChartType = spec.ChartType;
        vm.PriceScale = spec.PriceScale;
        if (ws.MaxCandleCount > 0)
        {
            vm.MaxCandleCount = ws.MaxCandleCount;
        }

        vm.ApplyIndicators(ws.Indicators);
        return BuildSnapshotResponse(request.RequestId, entry, isTruncated);
    }

    private (LiveChartCommandResponse Response, ChartViewModel? OverlayTarget, IReadOnlyList<ChartViewModel>? OverlayTargets) ExecuteSyncAiDrawingsOverlay(
        LiveChartCommandRequest request,
        LiveChartTargetEntry entry,
        LiveChartTargetCollection targets)
    {
        bool allTabs = false;
        if (!string.IsNullOrWhiteSpace(request.PayloadJson))
        {
            if (!TryDeserializePayload<SyncAiDrawingsOverlayPayload>(request.PayloadJson, out var payload, out var parseError))
            {
                return (LiveChartCommandResponse.Failure(request.RequestId, parseError!), null, null);
            }

            allTabs = payload!.AllTabs;
        }

        LiveChartCommandResponse response = BuildSnapshotResponse(request.RequestId, entry, targets.IsTruncated);
        if (allTabs)
        {
            var vms = targets.Entries.Select(e => e.ViewModel).ToArray();
            return (response, null, vms);
        }

        return (response, entry.ViewModel, null);
    }

    private LiveChartCommandResponse CaptureUpdatedSnapshotAfterOverlay(LiveChartCommandRequest request)
    {
        LiveChartTargetCollection targets = _targetProvider();
        LiveChartTargetEntry? entry = ResolveTarget(targets.Entries, request.TargetInstanceId);
        if (entry is null || entry.ViewModel.IsDisposed)
        {
            return LiveChartCommandResponse.Failure(
                request.RequestId,
                new LiveChartError(LiveChartIpcErrorCodes.TargetNotFound, "Target chart was disposed during AI overlay sync."));
        }

        return BuildSnapshotResponse(request.RequestId, entry, targets.IsTruncated);
    }

    /// <summary>
    /// Fail-closed mutation guard evaluated strictly on the UI thread (Section 4.4).
    /// Uses <see cref="ChartTypeCapabilities.SupportsIndicators"/> (never <c>CanToggleIndicators</c>).
    /// </summary>
    public LiveChartError? IsChartMutationBlocked(
        LiveChartTargetEntry entry,
        bool changingSymbol,
        bool changingTimeFrame,
        bool requiresIndicatorSupport,
        ChartType effectiveChartType)
    {
        if (!_settingsManager.CurrentSettings.EnableLiveChartControl)
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.LiveControlDisabled,
                "Live chart control is disabled in settings.",
                Hint: LiveChartIpcErrorCodes.AppNotRunningHint);
        }

        ChartViewModel vm = entry.ViewModel;
        if (vm.IsDisposed)
        {
            return new LiveChartError(LiveChartIpcErrorCodes.TargetNotFound, "Target chart has been disposed.");
        }

        if (vm.ObjectManager.Adoption is not null)
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.AdoptionInProgress,
                "Remote mutation rejected while AI drawing adoption is in progress.");
        }

        if (vm.CheckDrawingsStale())
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.ConflictUnsavedChanges,
                "Remote mutation rejected because the chart drawing document has unsaved external changes.");
        }

        if (vm.IsDrawingEditInProgress)
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.EditInProgress,
                "Remote mutation rejected while a drawing edit transaction is in progress.");
        }

        if (entry.Kind == LiveChartTargetKind.ChartTab
            && vm.IsSyncEnabled
            && (changingSymbol || changingTimeFrame))
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.SyncLockedTab,
                "Cannot change Symbol or TimeFrame on a Chart tab while sync is enabled.");
        }

        if (requiresIndicatorSupport && !ChartTypeCapabilitiesRegistry.Get(effectiveChartType).SupportsIndicators)
        {
            return new LiveChartError(
                LiveChartIpcErrorCodes.UnsupportedForChartType,
                $"Indicators are not supported for chart type '{effectiveChartType}'.");
        }

        return null;
    }

    private LiveChartTargetInfo BuildTargetInfo(LiveChartTargetEntry entry)
    {
        ChartViewModel vm = entry.ViewModel;
        LiveChartError? block = IsChartMutationBlocked(
            entry,
            changingSymbol: false,
            changingTimeFrame: false,
            requiresIndicatorSupport: false,
            effectiveChartType: vm.ChartType);

        return new LiveChartTargetInfo(
            vm.InstanceId,
            entry.Kind,
            entry.Title,
            entry.ContainerId,
            entry.IsDetached,
            vm.IsSyncEnabled,
            vm.Symbol,
            vm.SelectedTimeFrame.ToCoreTimeFrame(),
            vm.ChartType,
            entry.HasDrawingToolbar,
            IsBlocked: block is not null,
            BlockedReasonCode: block?.Code);
    }

    private LiveChartCommandResponse BuildSnapshotResponse(
        string requestId,
        LiveChartTargetEntry entry,
        bool isTruncated)
    {
        ChartViewModel vm = entry.ViewModel;
        ChartSpecProjectionResult<ChartSpecV1> capture = CaptureCurrentSpec(vm);
        if (!capture.IsSuccess || capture.Value is null)
        {
            return LiveChartCommandResponse.Failure(
                requestId,
                new LiveChartError(
                    LiveChartIpcErrorCodes.InternalError,
                    "Failed to capture live chart specification.",
                    Details: capture.OmittedItems.Select(o => $"{o.ReasonCode}: {o.Message}").Take(LiveChartIpcLimits.MaxErrorsReturned).ToArray()));
        }

        var warnings = new List<string>();
        bool autoSaveLocked = _layoutStateStore is not null && _layoutStateStore.AutoSaveLock != AutoSaveLock.None;
        if (autoSaveLocked)
        {
            warnings.Add(LiveChartIpcWarnings.AutoSaveLocked);
        }

        if (isTruncated)
        {
            warnings.Add(LiveChartIpcWarnings.TargetListTruncated);
        }

        StockAnalyzer.Avalonia.Drawing.AiOverlaySceneSnapshot overlaySnapshot = vm.AiOverlayStore.CurrentSnapshot;
        if (overlaySnapshot.IsLimitExceeded)
        {
            warnings.Add(LiveChartIpcWarnings.AiOverlayObjectLimitExceeded);
        }

        LiveChartTargetInfo targetInfo = BuildTargetInfo(entry);
        var snapshot = new LiveChartSnapshot(
            DateTime.UtcNow,
            targetInfo,
            capture.Value,
            IsAdoptionInProgress: vm.ObjectManager.Adoption is not null,
            IsDrawingsStale: vm.CheckDrawingsStale(),
            IsDrawingEditInProgress: vm.IsDrawingEditInProgress,
            DrawingObjectRevision: vm.ObjectManager.Revision,
            DrawingBaseRevision: vm.DrawingBaseRevision,
            AiOverlayObjectCount: overlaySnapshot.PendingRecords.Count,
            AiOverlayRevision: overlaySnapshot.AiDocumentRevision,
            IsAiOverlaySupported: !vm.IsSameAxisComparisonEnabled,
            AutoSaveEnabled: !autoSaveLocked,
            Warnings: warnings);

        return LiveChartCommandResponse.Success(requestId, snapshot: snapshot);
    }

    private static ChartSpecProjectionResult<ChartSpecV1> CaptureCurrentSpec(ChartViewModel vm)
    {
        var ws = new WorkspaceSettings
        {
            SchemaVersion = WorkspaceSettings.CurrentSchemaVersion,
            SelectedTicker = vm.Symbol,
            SelectedTimeframe = vm.SelectedTimeFrame.ToString(),
            ChartType = vm.ChartType.ToString(),
            MaxCandleCount = vm.MaxCandleCount > 0 ? vm.MaxCandleCount : ChartSpecLimits.DefaultBarCount,
            Indicators = vm.Indicators.ToList(),
        };

        ChartSpecProjectionResult<ChartSpecV1> result = AvaloniaWorkspaceChartSpecBridge.CaptureSpec(
            ws,
            vm.ObjectManager,
            vm.LayerService.GetAllLayers().ToList());

        if (!result.IsSuccess || result.Value is null)
        {
            return result;
        }

        return ChartSpecProjectionResult<ChartSpecV1>.Success(
            result.Value with { PriceScale = vm.PriceScale },
            result.OmittedItems);
    }

    private static LiveChartTargetEntry? ResolveTarget(
        IReadOnlyList<LiveChartTargetEntry> entries,
        Guid? targetInstanceId)
    {
        if (!targetInstanceId.HasValue)
        {
            return entries.FirstOrDefault(e => e.Kind == LiveChartTargetKind.MainChart);
        }

        Guid targetId = targetInstanceId.Value;
        foreach (LiveChartTargetEntry entry in entries)
        {
            if (entry.ViewModel.InstanceId == targetId)
            {
                return entry;
            }
        }

        return null;
    }

    private static void AppendPanelTabs(
        List<LiveChartTargetEntry> target,
        IEnumerable<WorkspaceViewItem> items,
        string containerId)
    {
        foreach (WorkspaceViewItem item in items)
        {
            if (item.ViewModel is ChartViewModel chartVm)
            {
                target.Add(new LiveChartTargetEntry(
                    chartVm,
                    LiveChartTargetKind.ChartTab,
                    string.IsNullOrWhiteSpace(item.Title) ? chartVm.TabHeaderText : item.Title,
                    containerId,
                    IsDetached: false,
                    HasDrawingToolbar: false));
            }
        }
    }

    private static bool TryDeserializePayload<T>(
        string? payloadJson,
        out T? payload,
        out LiveChartError? error) where T : class
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            payload = null;
            error = new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Payload JSON is required for this operation.");
            return false;
        }

        try
        {
            payload = LiveChartIpcWire.DeserializePayload<T>(payloadJson);
            error = null;
            return true;
        }
        catch (LiveChartWireException ex)
        {
            payload = null;
            string code = ex.Problem == LiveChartWireProblem.DuplicateKey
                ? LiveChartIpcErrorCodes.InvalidArgument
                : LiveChartIpcErrorCodes.WireError;
            error = new LiveChartError(code, ex.Message);
            return false;
        }
    }

    private static LiveChartError? ValidateNoDuplicateIds(IReadOnlyList<ChartSpecIndicatorEntry> indicators)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (ChartSpecIndicatorEntry entry in indicators)
        {
            if (entry is null)
            {
                return new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Indicator entry must not be null.");
            }

            if (!string.IsNullOrEmpty(entry.Id) && !seen.Add(entry.Id))
            {
                return new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Duplicate indicator Id '{entry.Id}'.",
                    nameof(ApplyIndicatorsPayload.Indicators));
            }
        }

        return null;
    }

    private static bool TryMergeIndicators(
        LiveChartApplyIndicatorsMode mode,
        IReadOnlyList<ChartSpecIndicatorEntry> existing,
        IReadOnlyList<ChartSpecIndicatorEntry> incoming,
        out List<ChartSpecIndicatorEntry> merged,
        out LiveChartError? error)
    {
        merged = new List<ChartSpecIndicatorEntry>(existing.Count + incoming.Count);
        error = null;

        switch (mode)
        {
            case LiveChartApplyIndicatorsMode.Replace:
                merged.AddRange(incoming);
                return true;

            case LiveChartApplyIndicatorsMode.Upsert:
                merged.AddRange(existing);
                var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < merged.Count; i++)
                {
                    if (!string.IsNullOrEmpty(merged[i].Id))
                    {
                        indexById[merged[i].Id] = i;
                    }
                }

                foreach (ChartSpecIndicatorEntry entry in incoming)
                {
                    if (!string.IsNullOrEmpty(entry.Id) && indexById.TryGetValue(entry.Id, out int existingIndex))
                    {
                        merged[existingIndex] = entry;
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(entry.Id))
                        {
                            indexById[entry.Id] = merged.Count;
                        }

                        merged.Add(entry);
                    }
                }

                return true;

            case LiveChartApplyIndicatorsMode.Remove:
                var removeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (ChartSpecIndicatorEntry entry in incoming)
                {
                    if (string.IsNullOrEmpty(entry.Id))
                    {
                        error = new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Remove mode requires non-empty indicator Id.");
                        return false;
                    }

                    removeIds.Add(entry.Id);
                }

                foreach (ChartSpecIndicatorEntry item in existing)
                {
                    if (!removeIds.Contains(item.Id))
                    {
                        merged.Add(item);
                    }
                }

                return true;

            case LiveChartApplyIndicatorsMode.Toggle:
                merged.AddRange(existing);
                var toggleMap = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < merged.Count; i++)
                {
                    if (!string.IsNullOrEmpty(merged[i].Id))
                    {
                        toggleMap[merged[i].Id] = i;
                    }
                }

                foreach (ChartSpecIndicatorEntry entry in incoming)
                {
                    if (string.IsNullOrEmpty(entry.Id) || !toggleMap.TryGetValue(entry.Id, out int idx))
                    {
                        error = new LiveChartError(
                            LiveChartIpcErrorCodes.InvalidArgument,
                            $"Toggle mode target indicator Id '{entry.Id}' was not found.");
                        return false;
                    }

                    merged[idx] = merged[idx] with { IsEnabled = !merged[idx].IsEnabled };
                }

                return true;

            default:
                error = new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, $"Unsupported indicator mode '{mode}'.");
                return false;
        }
    }

    private static LiveChartError? ValidateIndicatorGraph(IReadOnlyList<ChartSpecIndicatorEntry> indicators)
    {
        var byId = new Dictionary<string, ChartSpecIndicatorEntry>(StringComparer.Ordinal);
        foreach (ChartSpecIndicatorEntry entry in indicators)
        {
            if (entry is null)
            {
                return new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, "Indicator entry must not be null.");
            }

            if (!string.IsNullOrEmpty(entry.Id) && !byId.TryAdd(entry.Id, entry))
            {
                return new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, $"Duplicate indicator Id '{entry.Id}'.");
            }
        }

        // Check dangling foreign-key references.
        foreach (ChartSpecIndicatorEntry entry in indicators)
        {
            if (!string.IsNullOrEmpty(entry.SourceIndicatorId) && !byId.ContainsKey(entry.SourceIndicatorId))
            {
                return new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Indicator '{entry.Id}' references missing SourceIndicatorId '{entry.SourceIndicatorId}'.");
            }

            if (!string.IsNullOrEmpty(entry.DynamicPeriodIndicatorId) && !byId.ContainsKey(entry.DynamicPeriodIndicatorId))
            {
                return new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Indicator '{entry.Id}' references missing DynamicPeriodIndicatorId '{entry.DynamicPeriodIndicatorId}'.");
            }
        }

        // Three-color DFS cycle detection (0 = unvisited, 1 = visiting, 2 = visited).
        var color = new Dictionary<string, int>(byId.Count, StringComparer.Ordinal);
        foreach (string id in byId.Keys)
        {
            if (HasCycle(id, byId, color))
            {
                return new LiveChartError(
                    LiveChartIpcErrorCodes.InvalidArgument,
                    $"Indicator dependency cycle detected involving '{id}'.");
            }
        }

        return null;
    }

    private static bool HasCycle(
        string id,
        IReadOnlyDictionary<string, ChartSpecIndicatorEntry> byId,
        Dictionary<string, int> color)
    {
        if (color.TryGetValue(id, out int state))
        {
            return state == 1;
        }

        color[id] = 1;
        ChartSpecIndicatorEntry entry = byId[id];

        if (!string.IsNullOrEmpty(entry.SourceIndicatorId) && HasCycle(entry.SourceIndicatorId, byId, color))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(entry.DynamicPeriodIndicatorId) && HasCycle(entry.DynamicPeriodIndicatorId, byId, color))
        {
            return true;
        }

        color[id] = 2;
        return false;
    }

    private static LiveChartError ToValidationError(
        IReadOnlyList<ChartSpecUnsupportedItem> items,
        string? parameter = null)
    {
        var details = items
            .Take(LiveChartIpcLimits.MaxErrorsReturned)
            .Select(i => $"{i.ReasonCode} ({i.Id}): {i.Message}")
            .ToArray();

        string message = details.Length > 0 ? details[0] : "Validation failed.";
        return new LiveChartError(LiveChartIpcErrorCodes.InvalidArgument, message, parameter, Details: details);
    }
}
