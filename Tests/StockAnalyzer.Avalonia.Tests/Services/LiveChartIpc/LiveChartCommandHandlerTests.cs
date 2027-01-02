using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Services.LiveChartIpc;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.LiveChartIpc;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.ChartSpec;
using StockAnalyzer.Core.Models.Drawing;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services.LiveChartIpc;

[Collection("ReadOnlyDataRoot")]
public sealed class LiveChartCommandHandlerTests : IClassFixture<StockAnalyzer.Avalonia.Tests.TestHelpers.IsolatedUiDataRootFixture>, IDisposable
{
    private readonly string _tempDir;
    private readonly List<IDisposable> _disposables = new();

    public LiveChartCommandHandlerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"sa_live_ipc_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        for (int i = _disposables.Count - 1; i >= 0; i--)
        {
            _disposables[i].Dispose();
        }

        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    private sealed class OffUiTrackingDispatcher : IDispatcherService
    {
        private readonly object _gate = new();
        private readonly int _ownerThreadId = -1;

        public int PostAsyncCallCount { get; private set; }

        public bool CheckAccess() => Environment.CurrentManagedThreadId == _ownerThreadId;

        public void VerifyAccess()
        {
        }

        public void Post(Action action)
        {
            lock (_gate)
            {
                action();
            }
        }

        public void Post<T>(Action<T> action, T state)
        {
            lock (_gate)
            {
                action(state);
            }
        }

        public Task PostAsync(Func<Task> action)
        {
            PostAsyncCallCount++;
            lock (_gate)
            {
                return action();
            }
        }

        public Task PostAsync<TState>(Func<TState, Task> action, TState state)
        {
            PostAsyncCallCount++;
            lock (_gate)
            {
                return action(state);
            }
        }
    }

    private ChartViewModel CreateChartVm(
        string symbol = "AAPL",
        TimeframeType timeframe = TimeframeType.Daily,
        IChartDrawingRepository? drawingRepository = null,
        IDispatcherService? dispatcher = null)
    {
        var settingsManager = new MockChartSettingsManager();
        settingsManager.UpdatePreview(new GlobalChartSettings { IsSubWindowVisible = false });
        var dataService = new MockDataService();
        var vm = new ChartViewModel(
            dataService,
            new DialogService(),
            null!,
            new MockStockAnalyzerSettings(),
            new TimeFrameManager(dataService),
            null!,
            new Core.Theme.ThemeManager(),
            settingsManager,
            dispatcher ?? new SynchronousDispatcherService(),
            null,
            null!,
            null,
            null,
            null,
            messenger: new StrongReferenceMessenger(),
            drawingRepository: drawingRepository);

        vm.IsSyncEnabled = false;
        vm.Symbol = symbol;
        vm.SelectedTimeFrame = timeframe;
        _disposables.Add(vm);
        return vm;
    }

    private async Task<McpServerSettingsManager> CreateSettingsManagerAsync(bool enabled)
    {
        string path = Path.Combine(_tempDir, $"mcp_{Guid.NewGuid():N}.json");
        var manager = new McpServerSettingsManager(path);
        var settings = new McpServerSettings { EnableLiveChartControl = enabled };
        await manager.SaveAsync(settings);
        return manager;
    }

    private static LiveChartTargetEntry MainEntry(ChartViewModel vm)
        => new(vm, LiveChartTargetKind.MainChart, "Main", null, IsDetached: false, HasDrawingToolbar: true);

    private static LiveChartTargetEntry TabEntry(ChartViewModel vm, string containerId = "Right", bool detached = false)
        => new(vm, LiveChartTargetKind.ChartTab, vm.TabHeaderText, containerId, detached, HasDrawingToolbar: false);

    private static ChartSpecIndicatorEntry MakeIndicator(
        string id,
        IndicatorType type = IndicatorType.SMA,
        bool isEnabled = true,
        string? sourceIndicatorId = null,
        string? dynamicPeriodIndicatorId = null,
        int period = 20)
        => new(
            id,
            type,
            IndicatorTimeframe.SameAsChart,
            PriceType.Close,
            isEnabled,
            sourceIndicatorId,
            null,
            dynamicPeriodIndicatorId,
            null,
            "Main",
            new Dictionary<string, string> { ["Period"] = period.ToString() },
            Array.Empty<uint>());

    [Fact]
    public async Task Settings_MissingJsonKeyDefaultsFalse_AndCloneAndArgsIncludeToken()
    {
        string path = Path.Combine(_tempDir, "legacy.json");
        await File.WriteAllTextAsync(path, "{\"McpServer\":{\"EnableDiscussion\":true}}");

        var manager = new McpServerSettingsManager(path);
        McpServerSettings loaded = await manager.LoadAsync();
        Assert.True(loaded.EnableDiscussion);
        Assert.False(loaded.EnableLiveChartControl);
        Assert.DoesNotContain(McpToolsetProfiles.EnableLiveChartControlToken, loaded.BuildLaunchArgumentList());

        loaded.EnableLiveChartControl = true;
        McpServerSettings clone = loaded.Clone();
        Assert.True(clone.EnableLiveChartControl);
        Assert.Contains(McpToolsetProfiles.EnableLiveChartControlToken, clone.BuildLaunchArgumentList());

        await manager.SaveAsync(clone);
        string savedJson = await File.ReadAllTextAsync(path);
        Assert.Contains("\"EnableLiveChartControl\": true", savedJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"AiIntegration\": {\r\n    \"EnableLiveChartControl\"", savedJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HostService_WhenDisabled_DoesNotStartPipe()
    {
        string pipeName = LiveChartIpcPipeKey.BuildPipeName("test-user", _tempDir, $"off_{Guid.NewGuid():N}"[..20]);
        var settings = await CreateSettingsManagerAsync(enabled: false);
        var vm = CreateChartVm();
        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            new SynchronousDispatcherService());

        using var hostService = new LiveChartIpcHostService(
            handler,
            settings,
            new SynchronousDispatcherService(),
            pipeNameOverride: pipeName);

        hostService.EnsureSynchronized();
        Assert.Equal(LiveChartIpcHostState.Stopped, hostService.HostState);
        Assert.False(await LiveChartIpcPipeClient.ProbeAsync(pipeName, CancellationToken.None, connectTimeoutMs: 150));
    }

    [Fact]
    public async Task Handler_DispatchesOffUiCall_ViaPostAsync()
    {
        var dispatcher = new OffUiTrackingDispatcher();
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var vm = CreateChartVm(dispatcher: dispatcher);
        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            dispatcher);

        LiveChartCommandResponse resp = await handler.HandleAsync(
            new LiveChartCommandRequest(1, "req-disp", "unit-test", LiveChartOperation.GetLiveState),
            CancellationToken.None);

        Assert.True(resp.Ok);
        Assert.True(dispatcher.PostAsyncCallCount >= 1);
    }

    [Fact]
    public async Task Handler_RejectsWhenLiveControlDisabled_TransientShutdownWindow()
    {
        var settings = await CreateSettingsManagerAsync(enabled: false);
        var vm = CreateChartVm();
        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            new SynchronousDispatcherService());

        LiveChartCommandResponse resp = await handler.HandleAsync(
            new LiveChartCommandRequest(1, "req-disabled", "unit-test", LiveChartOperation.GetLiveState),
            CancellationToken.None);

        Assert.False(resp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.LiveControlDisabled, resp.Error!.Code);
    }

    [Fact]
    public async Task Handler_RejectsAdoptionStaleAndEditInProgress()
    {
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var repo = new ChartDrawingRepository();
        var vm = CreateChartVm(symbol: "ZZLIVE-GUARD", drawingRepository: repo);
        var emptyDocs = new Dictionary<ChartDrawingContextType, List<IChartObject>>();
        repo.Save("ZZLIVE-GUARD", TimeframeType.Daily, emptyDocs);
        await vm.LoadDataAsync();

        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            new SynchronousDispatcherService());

        // 1. Adoption != null -> ADOPTION_IN_PROGRESS
        using (var lease = vm.ObjectManager.TryBeginAdoption(
            new DrawingDocumentKey("ZZLIVE-GUARD", TimeframeType.Daily),
            vm.ObjectManager.CurrentContext,
            vm.ObjectManager.Revision,
            CancellationToken.None))
        {
            Assert.NotNull(lease);
            LiveChartCommandResponse resp = await handler.HandleAsync(
                new LiveChartCommandRequest(
                    1,
                    "req-adopt",
                    "unit-test",
                    LiveChartOperation.SetChartContext,
                    PayloadJson: LiveChartIpcWire.SerializePayload(new SetChartContextPayload(ChartType: ChartType.Line))),
                CancellationToken.None);

            Assert.False(resp.Ok);
            Assert.Equal(LiveChartIpcErrorCodes.AdoptionInProgress, resp.Error!.Code);
        }

        // 2. Edit in progress -> EDIT_IN_PROGRESS
        Assert.NotNull(vm.DrawingEditCoordinator);
        DrawingBeginResult begin = vm.DrawingEditCoordinator!.BeginEdit(DrawingOperationKind.SettingsApply);
        Assert.True(begin.IsSuccess);
        try
        {
            LiveChartCommandResponse resp = await handler.HandleAsync(
                new LiveChartCommandRequest(
                    1,
                    "req-edit",
                    "unit-test",
                    LiveChartOperation.SetChartContext,
                    PayloadJson: LiveChartIpcWire.SerializePayload(new SetChartContextPayload(ChartType: ChartType.Line))),
                CancellationToken.None);

            Assert.False(resp.Ok);
            Assert.Equal(LiveChartIpcErrorCodes.EditInProgress, resp.Error!.Code);
        }
        finally
        {
            vm.DrawingEditCoordinator.Cancel(begin.Token);
        }

        // 3. Stale drawings -> CONFLICT_UNSAVED_CHANGES
        // External revision bump makes vm stale without saving from vm.
        repo.Save("ZZLIVE-GUARD", TimeframeType.Daily, emptyDocs);

        Assert.True(vm.CheckDrawingsStale());
        LiveChartCommandResponse staleResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-stale",
                "unit-test",
                LiveChartOperation.SetChartContext,
                PayloadJson: LiveChartIpcWire.SerializePayload(new SetChartContextPayload(ChartType: ChartType.Line))),
            CancellationToken.None);

        Assert.False(staleResp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.ConflictUnsavedChanges, staleResp.Error!.Code);
    }

    [Fact]
    public async Task Handler_RejectsSyncLockedTab_ForSymbolAndTimeFrameOnly()
    {
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var mainVm = CreateChartVm("AAPL");
        var tabVm = CreateChartVm("MSFT");
        tabVm.IsSyncEnabled = true;

        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(mainVm), TabEntry(tabVm) }, false),
            settings,
            new SynchronousDispatcherService());

        LiveChartCommandResponse symResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-sync-sym",
                "unit-test",
                LiveChartOperation.SetChartContext,
                tabVm.InstanceId,
                LiveChartIpcWire.SerializePayload(new SetChartContextPayload(Symbol: "GOOG"))),
            CancellationToken.None);
        Assert.False(symResp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.SyncLockedTab, symResp.Error!.Code);

        LiveChartCommandResponse tfResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-sync-tf",
                "unit-test",
                LiveChartOperation.SetChartContext,
                tabVm.InstanceId,
                LiveChartIpcWire.SerializePayload(new SetChartContextPayload(TimeFrame: TimeFrame.W1))),
            CancellationToken.None);
        Assert.False(tfResp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.SyncLockedTab, tfResp.Error!.Code);

        LiveChartCommandResponse typeResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-sync-type",
                "unit-test",
                LiveChartOperation.SetChartContext,
                tabVm.InstanceId,
                LiveChartIpcWire.SerializePayload(new SetChartContextPayload(ChartType: ChartType.Line))),
            CancellationToken.None);
        Assert.True(typeResp.Ok);
        Assert.Equal(ChartType.Line, tabVm.ChartType);
    }

    [Theory]
    [InlineData(ChartType.ReverseWatch)]
    [InlineData(ChartType.Renko)]
    [InlineData(ChartType.PointAndFigure)]
    [InlineData(ChartType.Kagi)]
    [InlineData(ChartType.ThreeLineBreak)]
    [InlineData(ChartType.RelativePerformance)]
    public async Task Handler_ApplyIndicators_RejectsChartTypesWithoutSupportsIndicators(ChartType chartType)
    {
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var vm = CreateChartVm("AAPL");
        vm.ChartType = chartType;

        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            new SynchronousDispatcherService());

        LiveChartCommandResponse resp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-unsup",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Replace,
                    new[] { MakeIndicator("sma1", IndicatorType.SMA) }))),
            CancellationToken.None);

        Assert.False(resp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.UnsupportedForChartType, resp.Error!.Code);
    }

    [Fact]
    public async Task Handler_AutoSaveLock_SetsAutoSaveEnabledFalseAndEmitsWarning()
    {
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var layoutState = new LayoutStateStore();
        layoutState.EngageStorageReadOnlyLock();

        var vm = CreateChartVm("AAPL");
        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            new SynchronousDispatcherService(),
            layoutState);

        LiveChartCommandResponse resp = await handler.HandleAsync(
            new LiveChartCommandRequest(1, "req-lock", "unit-test", LiveChartOperation.GetLiveState),
            CancellationToken.None);

        Assert.True(resp.Ok);
        Assert.NotNull(resp.Snapshot);
        Assert.False(resp.Snapshot.AutoSaveEnabled);
        Assert.Contains(LiveChartIpcWarnings.AutoSaveLocked, resp.Snapshot.Warnings);
        Assert.True(resp.Snapshot.IsAiOverlaySupported);

        vm.IsSameAxisComparisonEnabled = true;
        LiveChartCommandResponse cmpResp = await handler.HandleAsync(
            new LiveChartCommandRequest(1, "req-cmp", "unit-test", LiveChartOperation.GetLiveState),
            CancellationToken.None);
        Assert.True(cmpResp.Ok);
        Assert.NotNull(cmpResp.Snapshot);
        Assert.False(cmpResp.Snapshot.IsAiOverlaySupported);
    }

    [Fact]
    public async Task Handler_ListChartTargets_DeduplicatesSortsAndDistinguishesInstanceIds()
    {
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var mainVm = CreateChartVm("AAPL");
        var tab1 = CreateChartVm("AAPL");
        var tab2 = CreateChartVm("MSFT");

        Assert.NotEqual(mainVm.InstanceId, tab1.InstanceId);
        Assert.NotEqual(tab1.InstanceId, tab2.InstanceId);

        LiveChartTargetCollection normalized = LiveChartCommandHandler.NormalizeTargets(new[]
        {
            TabEntry(tab2),
            MainEntry(mainVm),
            TabEntry(tab1),
            TabEntry(tab1), // duplicate
        });

        var handler = new LiveChartCommandHandler(
            () => normalized,
            settings,
            new SynchronousDispatcherService());

        LiveChartCommandResponse resp = await handler.HandleAsync(
            new LiveChartCommandRequest(1, "req-list", "unit-test", LiveChartOperation.ListChartTargets),
            CancellationToken.None);

        Assert.True(resp.Ok);
        Assert.NotNull(resp.Targets);
        Assert.Equal(3, resp.Targets.Count);
        Assert.Equal(LiveChartTargetKind.MainChart, resp.Targets[0].Kind);
        Assert.Equal(mainVm.InstanceId, resp.Targets[0].InstanceId);
        Assert.True(resp.Targets[0].HasDrawingToolbar);
        Assert.False(resp.Targets[1].HasDrawingToolbar);
        Assert.False(resp.Targets[2].HasDrawingToolbar);
    }

    [Fact]
    public async Task Handler_ApplyIndicators_SupportsAllModes_FkRemap_EmptyRules_AndCycleRejection()
    {
        var settings = await CreateSettingsManagerAsync(enabled: true);
        var vm = CreateChartVm("AAPL");
        var handler = new LiveChartCommandHandler(
            () => new LiveChartTargetCollection(new[] { MainEntry(vm) }, false),
            settings,
            new SynchronousDispatcherService());

        // Non-Replace with empty list -> INVALID_ARGUMENT
        LiveChartCommandResponse emptyUpsert = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-empty-upsert",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Upsert,
                    Array.Empty<ChartSpecIndicatorEntry>()))),
            CancellationToken.None);
        Assert.False(emptyUpsert.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, emptyUpsert.Error!.Code);

        // Replace with FK dependency (src -> derived)
        var baseInd = MakeIndicator("src", IndicatorType.SMA, period: 14);
        var derivedInd = MakeIndicator("drv", IndicatorType.EMA, sourceIndicatorId: "src", period: 5);
        LiveChartCommandResponse replaceResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-rep",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Replace,
                    new[] { baseInd, derivedInd }))),
            CancellationToken.None);
        Assert.True(replaceResp.Ok, $"{replaceResp.Error?.Code}: {replaceResp.Error?.Message}");
        Assert.Equal(2, vm.Indicators.Count);
        Assert.Equal(vm.Indicators[0].Id, vm.Indicators[1].SourceIndicatorId);

        // Upsert adds a third indicator
        string actualSrcId = vm.Indicators[0].Id;
        LiveChartCommandResponse upsertResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-ups",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Upsert,
                    new[] { MakeIndicator("extra", IndicatorType.RSI, period: 14) }))),
            CancellationToken.None);
        Assert.True(upsertResp.Ok, $"{upsertResp.Error?.Code}: {upsertResp.Error?.Message}");
        Assert.Equal(3, vm.Indicators.Count);

        // Toggle flips IsEnabled on extra
        string actualExtraId = vm.Indicators[2].Id;
        bool beforeEnabled = vm.Indicators[2].IsEnabled;
        LiveChartCommandResponse toggleResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-tog",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Toggle,
                    new[] { MakeIndicator(actualExtraId, IndicatorType.RSI) }))),
            CancellationToken.None);
        Assert.True(toggleResp.Ok, $"{toggleResp.Error?.Code}: {toggleResp.Error?.Message}");
        Assert.Equal(3, vm.Indicators.Count);
        Assert.NotEqual(beforeEnabled, vm.Indicators[2].IsEnabled);

        // Remove drops extra (ChartViewModel.ApplyIndicators clones and assigns fresh Ids on each apply).
        string postToggleExtraId = vm.Indicators[2].Id;
        LiveChartCommandResponse removeResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-rem",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Remove,
                    new[] { MakeIndicator(postToggleExtraId, IndicatorType.RSI) }))),
            CancellationToken.None);
        Assert.True(removeResp.Ok, $"{removeResp.Error?.Code}: {removeResp.Error?.Message}");
        Assert.Equal(2, vm.Indicators.Count);

        // Cycle rejection (a -> b -> a)
        var cycA = MakeIndicator("cyc-a", IndicatorType.SMA, sourceIndicatorId: "cyc-b");
        var cycB = MakeIndicator("cyc-b", IndicatorType.EMA, dynamicPeriodIndicatorId: "cyc-a");
        LiveChartCommandResponse cycResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-cyc",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Replace,
                    new[] { cycA, cycB }))),
            CancellationToken.None);
        Assert.False(cycResp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, cycResp.Error!.Code);

        // Dangling FK rejection
        LiveChartCommandResponse dangleResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-dng",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Replace,
                    new[] { MakeIndicator("only", IndicatorType.SMA, sourceIndicatorId: "missing-id") }))),
            CancellationToken.None);
        Assert.False(dangleResp.Ok);
        Assert.Equal(LiveChartIpcErrorCodes.InvalidArgument, dangleResp.Error!.Code);

        // Replace with empty list clears all indicators
        LiveChartCommandResponse clearResp = await handler.HandleAsync(
            new LiveChartCommandRequest(
                1,
                "req-clear",
                "unit-test",
                LiveChartOperation.ApplyIndicators,
                PayloadJson: LiveChartIpcWire.SerializePayload(new ApplyIndicatorsPayload(
                    LiveChartApplyIndicatorsMode.Replace,
                    Array.Empty<ChartSpecIndicatorEntry>()))),
            CancellationToken.None);
        Assert.True(clearResp.Ok);
        Assert.Empty(vm.Indicators);
        Assert.NotNull(actualSrcId);
    }
}
