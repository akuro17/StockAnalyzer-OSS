using StockAnalyzer.Core.Services;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models.UI;
using System.Linq;
using System;
using System.IO;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>
/// Reproduces (with the real ChartViewModel + real ChartDrawingRepository) the "switch symbol
/// away and back loses drawings" bug reported after Task 2, to get objective evidence of the
/// root cause per sa_minimal_fix's Step 1 ("prefer executable reproduction... do not attempt a
/// second-guess fix without evidence").
/// </summary>
[Collection("ReadOnlyDataRoot")]
public class ChartViewModelDrawingPersistenceTests : IClassFixture<IsolatedUiDataRootFixture>, IDisposable
{
    private const string TickerA = "ZZTEST-DRAWA";
    private const string TickerB = "ZZTEST-DRAWB";
    private const string TickerC = "ZZTEST-DISP";
    private const string TickerD = "ZZTEST-DRAWD";
    private readonly ChartDrawingRepository _sharedRepository = new();
    private readonly ChartViewModel _sut;
    private bool _sutDisposedByTest;

    public ChartViewModelDrawingPersistenceTests()
    {
        var settingsManager = new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
        settingsManager.UpdatePreview(new StockAnalyzer.Core.Models.Settings.GlobalChartSettings { IsSubWindowVisible = false });

        _sut = CreateChartViewModel(settingsManager, new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger());
    }

    private ChartViewModel CreateChartViewModel(
        StockAnalyzer.Avalonia.Services.MockChartSettingsManager settingsManager,
        CommunityToolkit.Mvvm.Messaging.IMessenger messenger,DrawingDocumentSessionStore? sessions=null,bool realDispatcher=false)
    {
        return new ChartViewModel(
            new StockAnalyzer.Avalonia.Services.MockDataService(),
            new StockAnalyzer.Avalonia.Services.DialogService(),
            null!, // strategyFactory
            new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings(),
            new StockAnalyzer.Core.Services.TimeFrameManager(new StockAnalyzer.Avalonia.Services.MockDataService()),
            null!, // marketStructureService
            new StockAnalyzer.Core.Theme.ThemeManager(),
            settingsManager,
            realDispatcher ? new StockAnalyzer.Avalonia.Services.DispatcherService() : new SynchronousDispatcherService(),
            null,  // predictionService
            null!, // analysisPipelineService
            null,  // marketDataProvider
            null,  // pythonService
            null,  // comparisonDataAligner
            messenger: messenger,
            drawingRepository: _sharedRepository,sessionStore:sessions
        );
    }

    public void Dispose()
    {
        if (!_sutDisposedByTest) _sut.Dispose();
        foreach (var ticker in new[] { TickerA, TickerB, TickerC, TickerD })
        {
            var dir = PathDiscovery.ResolveDataPath(null, "Data/Drawings");
            var path = Path.Combine(dir, $"{ticker}.{TimeframeType.Daily}.json");
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // Clean-up grace period for fire-and-forget writes that have no awaitable handle and no observable effect (see the tests that use it).
    private static readonly TimeSpan QueuedSaveDrainDelay = TimeSpan.FromMilliseconds(ChartConstants.DataLoadDebounceDelay + 350);

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData("switch")] [InlineData("timeframe")] [InlineData("type")]
    [InlineData("delete")] [InlineData("restore")] [InlineData("close")]
    [InlineData("failed-save")] [InlineData("cancel")] [InlineData("other-tab")]
    public async Task AdoptionB1_RealTabOwnsDecisionAndReplaysOnlyCurrentRequest(string scenario)
    {
        _sut.Symbol=TickerA; await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        var root=Path.Combine(Path.GetTempPath(),"sa_ai_tab_"+Guid.NewGuid().ToString("N"));
        using var before=new System.Threading.ManualResetEventSlim(false);
        using var resume=new System.Threading.ManualResetEventSlim(false);
        using var cancel=new System.Threading.CancellationTokenSource();
        try
        {
            using var seed=new StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService(root);
            var source=Guid.NewGuid();var stamp=new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc);
            var op=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,source,nameof(HorizontalLineObject),PanelKey.Main,
                DrawingCoordinateKind.UtcTime,new[]{DrawingStoredPoint.CreateUtc(stamp,100m)},null,
                new AiEvidenceMetadata("fixture","B1",Array.Empty<string>(),null,false,stamp,stamp));
            Assert.Equal(AiDrawingWriteStatus.Succeeded,(await seed.ApplyBatchAsync(TickerA,TimeFrame.D1,
                DrawingContextNames.Standard,0,"Mcp",new[]{op})).Status);
            using var writer=new StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService(root){BeforeAtomicSwap=()=>{
                before.Set();if(!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
                if(scenario=="failed-save")throw new IOException("injected decision failure");
            }};
            var key=new DrawingDocumentKey(TickerA,TimeframeType.Daily);
            var manager=_sut.ObjectManager;
            var coordinator=_sut.DrawingEditCoordinator;Assert.Equal(key,coordinator!.Key);
            var service=new AiDrawingAdoptionService(writer);
            Task<AiDrawingAdoptionOutcome>? run = null;
            // Let the real Avalonia dispatcher process registration without blocking its UI thread.
            try
            {
                run = service.AdoptToUserLayerAsync(TickerA,TimeFrame.D1,DrawingContextNames.Standard,source,manager,cancellationToken:cancel.Token);
                await Task.Run(()=>Assert.True(before.Wait(TimeSpan.FromSeconds(15))));
            var copy=Assert.Single(manager.Objects);
            var oldRevision=manager.Revision;
            var selections=new System.Collections.Generic.List<string>();
            _sut.PropertyChanged+=(_,ev)=>{if(ev.PropertyName==nameof(_sut.Symbol)) selections.Add(_sut.Symbol);};
            Task? explicitLoad=null;
            try
            {
                _sut.PersistCurrentDrawings();_sut.FlushPendingDrawings();
                switch(scenario)
                {
                    case "switch": _sut.Symbol=TickerB;_sut.Symbol=TickerC;explicitLoad=_sut.LoadDataAsync();break;
                    case "timeframe":_sut.SelectedTimeFrame=TimeframeType.Weekly;break;
                    case "type":_sut.ChartType=ChartType.Line;break;
                    case "delete":
                        var deleted=coordinator.ExecuteEdit(DrawingOperationKind.Delete,()=>manager.RemoveObject(copy.Id));
                        Assert.False(deleted.IsSuccess);break;
                    case "restore":
                        manager.LoadSnapshot(new(){[ChartDrawingContextType.Standard]=new()});break;
                    case "close":_sut.Symbol=TickerB;_sut.Dispose();_sutDisposedByTest=true;break;
                    case "failed-save":_sut.SelectedTimeFrame=TimeframeType.Weekly;break;
                    case "cancel":cancel.Cancel();break;
                    case "other-tab":
                        var s=new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
                        using(var other=CreateChartViewModel(s,new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger()))
                        {other.Symbol=TickerD;await ChartViewModelTestWaits.AwaitLoadsAsync(other);Assert.Equal(TickerD,other.Symbol);}
                        break;
                }
                Assert.Equal(0,PersistedObjectCount(TickerA));Assert.Equal(TickerA,_sut.Symbol);
                Assert.Equal(TimeframeType.Daily,_sut.SelectedTimeFrame);Assert.Same(coordinator,_sut.DrawingEditCoordinator);
                Assert.Equal(ChartDrawingContextType.Standard,manager.CurrentContext);
                Assert.Same(copy,manager.GetObject(copy.Id));Assert.Equal(oldRevision,manager.Revision);Assert.Empty(selections);
                Assert.Equal(1,(await seed.ReadSnapshotAsync(TickerA,TimeFrame.D1,4)).Document!.Revision);
            }
            finally{resume.Set();}
            bool canceled=scenario is "close" or "cancel", failed=scenario=="failed-save";
            if(canceled) await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await run);
            else Assert.Equal(!failed,(await run).IsSuccess);
            if(explicitLoad is not null)await explicitLoad;
            await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
            var final=await seed.ReadSnapshotAsync(TickerA,TimeFrame.D1,4);
            Assert.Equal(canceled||failed?1:2,final.Document!.Revision);Assert.Equal(canceled||failed?1:2,final.Audit.Count);
            if(scenario=="switch"){ Assert.Equal(new[]{TickerC},selections);Assert.Equal(TickerC,_sut.Symbol); }
            if(scenario is "timeframe" or "failed-save")Assert.Equal(TimeframeType.Weekly,_sut.SelectedTimeFrame);
            if(scenario=="type")Assert.Equal(ChartDrawingContextType.Linear,manager.CurrentContext);
            if(scenario is "close" or "cancel" or "failed-save")Assert.Equal(0,PersistedObjectCount(TickerA));
            else if(scenario=="delete")
            { Assert.Null(manager.GetObject(copy.Id));await ChartViewModelTestWaits.EventuallyAsync(()=>Assert.Equal(0,PersistedObjectCount(TickerA))); }
            else
            {
                Assert.Equal(1,PersistedObjectCount(TickerA));
                if(scenario=="restore")Assert.Null(manager.GetObject(copy.Id));
            }
            if(scenario=="close")Assert.DoesNotContain(TickerB,selections);
            }
            finally { resume.Set(); if (run is not null) { try { await run; } catch { } } }
        }
        finally { resume.Set(); if(Directory.Exists(root)) Directory.Delete(root,true); }
    }

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData("cancel-after-commit")] [InlineData("close-after-commit")]
    [InlineData("reverse-edit")] [InlineData("second-tab-same-key")]
    public async Task AdoptionB1_OwnershipAndPostCommitCancellation(string mode)
    {
        var settings=new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
        var sessions=new DrawingDocumentSessionStore();
        using var tab=CreateChartViewModel(settings,new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger(),sessions,true);
        using var other=CreateChartViewModel(settings,new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger(),sessions,true);
        tab.Symbol=TickerA;other.Symbol=TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(tab,other);
        var id=Guid.NewGuid();var root=Path.Combine(Path.GetTempPath(),"sa_ai_owner_"+Guid.NewGuid().ToString("N"));
        var now=new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc);
        try
        {
            using var s=new StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService(root);
            var op=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,id,nameof(HorizontalLineObject),PanelKey.Main,
                DrawingCoordinateKind.UtcTime,new[]{DrawingStoredPoint.CreateUtc(now,100m)},null,
                new AiEvidenceMetadata("fixture","owner",Array.Empty<string>(),null,false,now,now));
            Assert.Equal(AiDrawingWriteStatus.Succeeded,(await s.ApplyBatchAsync(TickerA,TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{op})).Status);
            if(mode=="reverse-edit")
            {
                var prior=other.DrawingEditCoordinator!.BeginEdit(DrawingOperationKind.Add);
                Assert.True(prior.IsSuccess);
                try
                {
                    var rejected=await new AiDrawingAdoptionService(s).AdoptToUserLayerAsync(TickerA,TimeFrame.D1,DrawingContextNames.Standard,id,tab.ObjectManager);
                    Assert.False(rejected.IsSuccess);Assert.Empty(tab.ObjectManager.Objects);
                    Assert.Equal(1,(await s.ReadSnapshotAsync(TickerA,TimeFrame.D1,2)).Document!.Revision);
                    Assert.Equal(0,PersistedObjectCount(TickerA));
                }
                finally{other.DrawingEditCoordinator.Cancel(prior.Token);}
                return;
            }
            using var cancel=new System.Threading.CancellationTokenSource();
            using var resume=new System.Threading.ManualResetEventSlim();
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var disk=new StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService(root){BeforeAtomicSwap=()=>{
                entered.TrySetResult(); if(!resume.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException();
            }};
            var run=new AiDrawingAdoptionService(disk).AdoptToUserLayerAsync(TickerA,TimeFrame.D1,
                DrawingContextNames.Standard,id,tab.ObjectManager,cancellationToken:cancel.Token);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                if(mode=="second-tab-same-key")
                {
                    var denied=await new AiDrawingAdoptionService(s).AdoptToUserLayerAsync(TickerA,TimeFrame.D1,DrawingContextNames.Standard,id,other.ObjectManager);
                    Assert.False(denied.IsSuccess);Assert.Empty(other.ObjectManager.Objects);
                    Assert.Equal(0,PersistedObjectCount(TickerA));
                }
                else
                {
                    resume.Set();
                    // Hold only the fixture's dispatcher turn. The disk worker must finish and
                    // publish rev2 before the later cancel/close; UI confirmation cannot yet run.
                    var published=Task.Run(async()=>
                    {
                        var deadline=DateTime.UtcNow.AddSeconds(12);
                        while(DateTime.UtcNow<deadline)
                        {
                            try{if((await s.ReadDocumentAsync(TickerA,TimeFrame.D1))?.Revision==2)return true;}
                            catch(StockAnalyzer.Core.ReadOnly.DataUnavailableException){}
                            await Task.Delay(5);
                        }
                        return false;
                    }).GetAwaiter().GetResult();
                    Assert.True(published);
                    if(mode=="close-after-commit")tab.Dispose();else cancel.Cancel();
                }
            }
            finally{resume.Set(); try { await run; } catch { }}
            var finished=await run;Assert.True(finished.IsSuccess,finished.ErrorMessage);
            var final=await s.ReadSnapshotAsync(TickerA,TimeFrame.D1,4);
            Assert.Equal(2,final.Document!.Revision);Assert.Equal(2,final.Audit.Count);
            Assert.Equal(finished.AdoptedUserObjectId,final.Document.Contexts[0].Objects[0].AdoptedUserObjectId);
            Assert.Equal(1,PersistedObjectCount(TickerA));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    // Only controls the parent's async UI hops (not the real chart's dispatcher or the disk).
    private sealed class ParentDispatcher : IDispatcherService
    {
        private readonly DispatcherService _ui=new();
        internal readonly System.Collections.Concurrent.ConcurrentQueue<Action> Posts=new();
        public void Post(Action a)=>Posts.Enqueue(a);
        public void Post<T>(Action<T> a,T state)=>Post(()=>a(state));
        public Task PostAsync(Func<Task> a)=>_ui.PostAsync(a);
        public Task PostAsync<T>(Func<T,Task> a,T state)=>_ui.PostAsync(a,state);
        public bool CheckAccess()=>_ui.CheckAccess();
        public void VerifyAccess()=>_ui.VerifyAccess();
        internal void Drain(){VerifyAccess();while(Posts.TryDequeue(out var a))a();}
    }

    private static MainWindowViewModel HostRealChart(ChartViewModel chart,ParentDispatcher ui,Mock<ILayoutSaveScheduler> scheduler)
    {
        var dialog=Mock.Of<IDialogService>();
        var watch=new Mock<IWatchlistManager>();watch.Setup(w=>w.GetAllProfiles()).Returns(new System.Collections.Generic.List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var core=new Mock<ICoreServicesFacade>{DefaultValue=DefaultValue.Mock};core.SetupGet(c=>c.WatchlistManager).Returns(watch.Object);
        var list=new TickerListViewModel(core.Object.MarketDataProvider,core.Object.PythonService,new StrongReferenceMessenger(),ui,watch.Object,
            new PortfolioManager(),dialog,new TickerImportService(NullLogger<TickerImportService>.Instance),Mock.Of<IChartSettingsManager>(),NullLogger<TickerListViewModel>.Instance);
        var views=new Mock<IWorkspaceViewModelFacade>();views.SetupGet(x=>x.TickerList).Returns(list);
        views.SetupGet(x=>x.DataWindow).Returns(new DataWindowViewModel(chart));views.SetupGet(x=>x.Sidebar).Returns(new DrawingToolSidebarViewModel(chart));
        views.SetupGet(x=>x.DrawingObjects).Returns(new DrawingObjectsViewModel(chart,ui));
        var windows=new Mock<IWindowManagementService>{DefaultValue=DefaultValue.Mock};
        return new MainWindowViewModel(dialog,views.Object,Mock.Of<StockAnalyzer.Core.Theme.IThemeManager>(),ui,Mock.Of<ILocalizationService>(),
            core.Object,windows.Object,Mock.Of<IDetachedTabManager>(),NullLogger<MainWindowViewModel>.Instance,new LayoutStateStore(null,null),scheduler.Object,
            Mock.Of<IWorkspaceCoordinator>(),Mock.Of<IWorkspaceSerializationService>(),()=>chart);
    }

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData("selected","success")] [InlineData("set-frame","failure")]
    [InlineData("ticker-parent-first","success")] [InlineData("ticker-child-first","cancel")]
    [InlineData("frame-parent-first","success")] [InlineData("frame-child-first","failure")]
    [InlineData("note","success")] [InlineData("retired-note","success")] [InlineData("obsolete-note","failure")]
    [InlineData("superseded-load","success")] [InlineData("closed-load","success")] [InlineData("independent","success")]
    public async Task AdoptionB1_ParentBoundary_WholeRequest(string path,string decision)
    {
        var settings=new MockChartSettingsManager();
        using var tab=CreateChartViewModel(settings,WeakReferenceMessenger.Default,new DrawingDocumentSessionStore(),true);
        var parentUi=new ParentDispatcher();var scheduler=new Mock<ILayoutSaveScheduler>();
        using var parent=HostRealChart(tab,parentUi,scheduler);
        Assert.Same(tab,parent.ChartViewModel);
        parent.SelectedTicker=TickerA;parentUi.Drain();await ChartViewModelTestWaits.AwaitLoadsAsync(tab);
        parentUi.Drain();scheduler.Invocations.Clear();
        Assert.Equal(TickerA,parent.SelectedTicker);Assert.NotEmpty(tab.Candles);
        var changes=new System.Collections.Generic.List<string?>();var childChanges=new System.Collections.Generic.List<string>();
        parent.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(parent.SelectedTicker))changes.Add(parent.SelectedTicker);};
        tab.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(tab.Symbol))childChanges.Add(tab.Symbol);};
        var spy=new object();var broadcasts=new System.Collections.Generic.List<string>();
        WeakReferenceMessenger.Default.Register<TickerSelectedMessage>(spy,(_,m)=>broadcasts.Add(m.Value));
        var root=Path.Combine(Path.GetTempPath(),"sa_ai_parent_"+Guid.NewGuid().ToString("N"));
        using var resume=new System.Threading.ManualResetEventSlim();
        using var token=new System.Threading.CancellationTokenSource();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var now=new DateTime(2026,12,1,0,0,0,DateTimeKind.Utc);
            using var seed=new StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService(root);
            var id=Guid.NewGuid();
            var op=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,id,nameof(HorizontalLineObject),PanelKey.Main,DrawingCoordinateKind.UtcTime,
                new[]{DrawingStoredPoint.CreateUtc(now,100m)},null,new AiEvidenceMetadata("fixture","parent",Array.Empty<string>(),null,false,now,now));
            Assert.Equal(AiDrawingWriteStatus.Succeeded,(await seed.ApplyBatchAsync(TickerA,TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{op})).Status);
            using var writer=new StockAnalyzer.Core.Services.Drawing.AiDrawingWriteService(root){BeforeAtomicSwap=()=>{
                entered.TrySetResult();if(!resume.Wait(TimeSpan.FromSeconds(15)))throw new TimeoutException();
                if(decision=="failure")throw new IOException("decision failed");
            }};
            var run=new AiDrawingAdoptionService(writer).AdoptToUserLayerAsync(TickerA,TimeFrame.D1,DrawingContextNames.Standard,id,tab.ObjectManager,cancellationToken:token.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var beforeLoad=tab.LoadDataCommand.ExecutionTask;int beforeStart=tab.VisibleStartIndex;
            var ticker=new TickerSelectedMessage(TickerB);var frame=new ChartTimeframeChangedMessage(new object(),TimeframeType.Weekly);
            bool note=path.Contains("note") || path.EndsWith("load",StringComparison.Ordinal);
            var jump=new NoteChartJumpRequestedMessage(TickerB,DateTime.MinValue.AddYears(100),TimeFrame.W1);
            using var peer=path=="independent"?CreateChartViewModel(settings,WeakReferenceMessenger.Default,new DrawingDocumentSessionStore(),true):null;
            if(peer is not null){peer.Symbol=TickerD;await ChartViewModelTestWaits.AwaitLoadsAsync(peer);}
            try
            {
                switch(path)
                {
                    case "selected":parent.SelectedTicker=TickerD;parent.SelectedTicker=TickerB;break;
                    case "set-frame":parent.SetTimeframe(TimeframeType.Weekly);break;
                    case "ticker-parent-first":parent.Receive(ticker);tab.Receive(ticker);break;
                    case "ticker-child-first":tab.Receive(ticker);parent.Receive(ticker);break;
                    case "frame-parent-first":parent.Receive(frame);tab.Receive(frame);break;
                    case "frame-child-first":tab.Receive(frame);parent.Receive(frame);break;
                    case "independent":WeakReferenceMessenger.Default.Send(ticker);Assert.Equal(TickerB,peer!.Symbol);break;
                    default:
                        parent.Receive(jump);
                        if(path=="retired-note")parent.Dispose();
                        if(path=="obsolete-note")parent.SelectedTicker=TickerC;
                        break;
                }
                parentUi.Drain();
                Assert.Equal(TickerA,parent.SelectedTicker);Assert.Equal(TickerA,tab.Symbol);
                Assert.Equal(TimeframeType.Daily,parent.SelectedTimeframe);Assert.Equal(TimeframeType.Daily,tab.SelectedTimeFrame);
                Assert.Empty(changes);Assert.Empty(childChanges);Assert.Equal(path=="independent"?1:0,broadcasts.Count);
                Assert.Empty(scheduler.Invocations);Assert.Same(beforeLoad,tab.LoadDataCommand.ExecutionTask);
                Assert.Equal(beforeStart,tab.VisibleStartIndex);Assert.Equal(0,PersistedObjectCount(TickerA));
                Assert.Equal(1,(await seed.ReadSnapshotAsync(TickerA,TimeFrame.D1,3)).Document!.Revision);
                if(decision=="cancel")token.Cancel();
            } finally{resume.Set(); try { await run; } catch { }}
            if(decision=="cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await run);
            else Assert.Equal(decision=="success",(await run).IsSuccess);
            await ChartViewModelTestWaits.AwaitLoadsAsync(tab);
            if(note && path is not ("obsolete-note" or "retired-note"))
            {
                // Both the timeframe mirror and the actual completed-load anchor hop must already
                // be queued; checking just "any post" could miss an unobserved stale continuation.
                await ChartViewModelTestWaits.EventuallyAsync(()=>Assert.True(parentUi.Posts.Count>=2));
                if(path=="superseded-load") {parent.SelectedTicker=TickerC;await ChartViewModelTestWaits.AwaitLoadsAsync(tab);}
                if(path=="closed-load") parent.Dispose();
                tab.VisibleStartIndex=3;
                if(path=="note")
                    await ChartViewModelTestWaits.EventuallyAsync(()=>{parentUi.Drain();Assert.Equal(0,tab.VisibleStartIndex);});
                else {parentUi.Drain();Assert.Equal(3,tab.VisibleStartIndex);}
            }
            parentUi.Drain();await ChartViewModelTestWaits.AwaitLoadsAsync(tab);
            var expectedTicker=path.Contains("frame") || path=="retired-note"?TickerA:path is "obsolete-note" or "superseded-load"?TickerC:TickerB;
            Assert.Equal(expectedTicker,parent.SelectedTicker);Assert.Equal(expectedTicker,tab.Symbol);
            var expectedFrame=path.Contains("frame") || (note && path is not ("obsolete-note" or "retired-note"))?TimeframeType.Weekly:TimeframeType.Daily;
            Assert.Equal(expectedFrame,tab.SelectedTimeFrame);
            if(!note || path is "obsolete-note" or "retired-note")Assert.Equal(expectedFrame,parent.SelectedTimeframe);
            if(path is "selected" or "ticker-child-first" or "ticker-parent-first" or "independent")
            {Assert.Equal(new[]{TickerB},changes);Assert.Equal(new[]{TickerB},childChanges);}
            if(path=="selected")Assert.Equal(new[]{TickerB},broadcasts);
            if(path.StartsWith("ticker-")){Assert.Empty(broadcasts);scheduler.Verify(s=>s.ForceSaveImmediateAsync(),Times.Once);}
            if(path.Contains("frame") || path=="selected")scheduler.Verify(s=>s.RequestSave(LayoutChangeReason.SelectionChanged),Times.Once);
            if(path=="obsolete-note"){Assert.DoesNotContain(TickerB,changes);Assert.DoesNotContain(TickerB,childChanges);}
            var result=await seed.ReadSnapshotAsync(TickerA,TimeFrame.D1,3);
            Assert.Equal(decision=="success"?2:1,result.Document!.Revision);Assert.Equal(decision=="success"?2:1,result.Audit.Count);
            Assert.Equal(decision=="success"?1:0,PersistedObjectCount(TickerA));
        }
        finally{resume.Set();WeakReferenceMessenger.Default.UnregisterAll(spy);if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private int PersistedObjectCount(string ticker)
        => _sharedRepository.Load(ticker, TimeframeType.Daily)?.GetValueOrDefault(ChartDrawingContextType.Standard)?.Count ?? 0;

    [Fact]
    public async Task SwitchingSymbolAwayAndBack_PreservesDrawing()
    {
        _sut.Symbol = TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));
        _sut.ObjectManager.AddObject(trendLine);
        // No wait: AddObject alone persists nothing; the drawing is written by the awaited "save the outgoing drawings" step of the switch below.

        _sut.Symbol = TickerB;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        Assert.Empty(_sut.ObjectManager.Objects);

        _sut.Symbol = TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        Assert.Single(_sut.ObjectManager.Objects);
    }

    /// <summary>
    /// MainWindowViewModel.SelectedTicker's setter sets ChartViewModel.Symbol (which itself
    /// triggers OnSymbolChanged -> LoadDataCommand.ExecuteAsync) AND THEN explicitly calls
    /// ChartViewModel.LoadDataCommand.ExecuteAsync(null) again on the next line. This test
    /// mimics that double-fire (rather than only setting Symbol, as the test above does) to
    /// check whether the redundant second command invocation is what causes the reported
    /// data-loss bug.
    /// </summary>
    [Fact]
    public async Task SwitchingSymbolAwayAndBack_ViaDoubleFirePattern_PreservesDrawing()
    {
        _sut.Symbol = TickerA;
        _ = _sut.LoadDataCommand.ExecuteAsync(null);
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));
        _sut.ObjectManager.AddObject(trendLine);
        // No wait: AddObject alone persists nothing; the drawing is written by the awaited "save the outgoing drawings" step of the switch below.

        _sut.Symbol = TickerB;
        _ = _sut.LoadDataCommand.ExecuteAsync(null);
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        Assert.Empty(_sut.ObjectManager.Objects);

        _sut.Symbol = TickerA;
        _ = _sut.LoadDataCommand.ExecuteAsync(null);
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        Assert.Single(_sut.ObjectManager.Objects);
    }

    /// <summary>
    /// Reproduces the second reported bug: a drawing restored from a pre-existing file (as if
    /// loaded right after an app restart), deleted via Shift+Click (ObjectManager.RemoveObject,
    /// which fires the fire-and-forget PersistCurrentDrawings save), then the user immediately
    /// (no settle delay, unlike the tests above) switches symbol away and back. If the delete's
    /// fire-and-forget write races the switch-away's write, the old (pre-delete) content could
    /// resurface.
    /// </summary>
    [Fact]
    public async Task DeleteThenImmediatelySwitchSymbolAwayAndBack_KeepsDrawingDeleted()
    {
        // Pre-seed a file, as if it was saved in a previous session before this restart.
        var repo = new ChartDrawingRepository();
        var seeded = new System.Collections.Generic.Dictionary<ChartDrawingContextType, System.Collections.Generic.List<IChartObject>>
        {
            [ChartDrawingContextType.Standard] = new System.Collections.Generic.List<IChartObject>
            {
                new TrendLineObject(new ChartPoint(new DateTime(2024, 1, 1), 10m), new ChartPoint(new DateTime(2024, 1, 2), 12m))
            }
        };
        await repo.SaveAsync(TickerA, TimeframeType.Daily, seeded);

        _sut.Symbol = TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        Assert.Single(_sut.ObjectManager.Objects); // restored from the seeded file

        var toDelete = _sut.ObjectManager.Objects[0];
        _sut.ObjectManager.RemoveObject(toDelete.Id); // Shift+Click delete path
        // No wait here: switch immediately, before the fire-and-forget save necessarily lands.

        _sut.Symbol = TickerB;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        Assert.Empty(_sut.ObjectManager.Objects);

        _sut.Symbol = TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut); // the load that would restore the stale drawing has completed, so "empty" below is a real result

        Assert.Empty(_sut.ObjectManager.Objects); // must stay deleted, not resurrect the seeded drawing
    }

    /// <summary>
    /// Task 3: Dispose() (called when the app shuts down, via the DI container disposing every
    /// resolved ChartViewModel) must synchronously flush any not-yet-persisted drawing to disk,
    /// since PersistCurrentDrawings' fire-and-forget Save() could otherwise be abandoned mid-write
    /// if the process exits before its background Task.Run completes.
    /// </summary>
    [Fact]
    public async Task Dispose_FlushesPendingDrawingSynchronously_WithoutWaitingForFireAndForgetSave()
    {
        _sut.Symbol = TickerC;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));
        _sut.ObjectManager.AddObject(trendLine);
        // No wait: Dispose() must flush this synchronously, not rely on the fire-and-forget save.

        _sut.Dispose();
        _sutDisposedByTest = true;

        var repo = new ChartDrawingRepository();
        var restored = repo.Load(TickerC, TimeframeType.Daily);
        Assert.NotNull(restored);
        Assert.Single(restored![ChartDrawingContextType.Standard]);

        // Let AddObject's own fire-and-forget auto-save (redundant with, but racing, the
        // explicit Dispose() flush above) land before the fixture deletes TickerC's file,
        // so it can't resurrect the file after cleanup and leak into a later test run.
        // The queued write has no awaitable handle and its effect (the file already exists from the flush) cannot be observed, so this is a bounded
        // grace period for CLEAN-UP only: it asserts nothing, so a slow run can at worst leave a stray file, never fail this test.
        await Task.Delay(QueuedSaveDrainDelay);
    }

    /// <summary>
    /// Bug (reported after Task 3): drawing on a ticker and restarting without switching symbol
    /// first loses the drawing, but switching once first preserves it. Root cause: the shutdown
    /// flush only ran from ChartViewModel.Dispose(), which depends on the DI container's
    /// cascading disposal during desktop.ShutdownRequested - not guaranteed to run/complete before
    /// the process exits. MainWindowViewModel.ForceSaveOnShutdown() (which runs deterministically
    /// during Window.OnClosing, the same proven-reliable path already used for workspace/
    /// DetachedTabs persistence) now calls this method directly, without disposing the
    /// ChartViewModel. This test proves FlushPendingDrawings() persists synchronously on its own
    /// and leaves the ChartViewModel fully usable afterward (Window.OnClosing can be cancelled by
    /// other logic, so the view model must not be torn down as a side effect of the flush).
    /// </summary>
    [Fact]
    public async Task FlushPendingDrawings_PersistsWithoutDisposing_AndViewModelRemainsUsable()
    {
        _sut.Symbol = TickerC;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));
        _sut.ObjectManager.AddObject(trendLine);
        // No wait: FlushPendingDrawings() must persist this synchronously on its own, exactly
        // as MainWindowViewModel.ForceSaveOnShutdown() calls it - not by falling through to
        // Dispose(), which is not invoked here.

        _sut.FlushPendingDrawings();

        var repo = new ChartDrawingRepository();
        var restored = repo.Load(TickerC, TimeframeType.Daily);
        Assert.NotNull(restored);
        Assert.Single(restored![ChartDrawingContextType.Standard]);

        // The view model must remain fully usable after the flush (Window.OnClosing can still be
        // cancelled elsewhere), unlike Dispose() which tears it down: switching symbol still
        // works and correctly loads/persists via the normal path.
        _sut.Symbol = TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        Assert.Empty(_sut.ObjectManager.Objects);

        // AddObject's own fire-and-forget auto-save is queued too; clean-up grace period only (see Dispose_FlushesPendingDrawingSynchronously...), it asserts nothing.
        await Task.Delay(QueuedSaveDrainDelay);
    }

    /// <summary>
    /// Reported (2026-08-11): "Angle Tool isn't saved" - then, on further testing, "several other
    /// tools aren't restored either, while others are" (i.e. not tool-specific). Real-app
    /// diagnostic logging (docs/sa_angle_debug) showed the actual cause: a second
    /// ChartViewModel instance (e.g. a synced panel chart - IsSyncEnabled defaults to true, so a
    /// ticker selection is broadcast to and independently reloaded by every synced chart) can load
    /// the same ticker+timeframe before the instance holding the real drawing has saved it,
    /// getting an empty read back. That second instance's own "save the previous owner's state
    /// before switching away" step (LoadDataInternalAsync) then persists its empty snapshot,
    /// clobbering the first instance's real content - observed as a rapid alternating sequence of
    /// populated/empty saves to the same file, empty landing last. This test reproduces exactly
    /// that with two real ChartViewModel instances sharing one ChartDrawingRepository.
    /// </summary>
    [Fact]
    public async Task SecondChartViewModelInstance_RacingSameTickerWithoutEverSeeingRealContent_DoesNotClobberFirstInstancesDrawing()
    {
        var settingsManager = new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
        settingsManager.UpdatePreview(new StockAnalyzer.Core.Models.Settings.GlobalChartSettings { IsSubWindowVisible = false });
        var panel = CreateChartViewModel(settingsManager, new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger());
        try
        {
            // Both instances load TickerD before anything has ever been drawn on it (matches the
            // race: the panel's own Load never observes real content for this key).
            _sut.Symbol = TickerD;
            await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
            panel.Symbol = TickerD;
            await ChartViewModelTestWaits.AwaitLoadsAsync(panel);

            // Draw on the "main" instance only.
            var trendLine = new TrendLineObject(
                new ChartPoint(new DateTime(2024, 1, 1), 10m),
                new ChartPoint(new DateTime(2024, 1, 2), 12m));
            if (_sut.DrawingEditCoordinator != null)
            {
                _sut.DrawingEditCoordinator.ExecuteEdit(StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add, () => _sut.ObjectManager.AddObject(trendLine));
            }
            else
            {
                _sut.ObjectManager.AddObject(trendLine);
                _sut.PersistCurrentDrawings();
            }
            await ChartViewModelTestWaits.EventuallyAsync(() => Assert.Equal(1, PersistedObjectCount(TickerD))); // let the main instance's fire-and-forget save land on disk

            // The panel instance redundantly re-runs its load for the same (unchanged) symbol -
            // e.g. a spurious re-sync ping - which still triggers LoadDataInternalAsync's
            // "save previous owner" step using the panel's own (still empty) ObjectManager.
            _ = panel.LoadDataCommand.ExecuteAsync(null);
            await ChartViewModelTestWaits.AwaitLoadsAsync(panel);

            // A fresh instance loading TickerD (simulating an app restart) must still see the
            // drawing from the main instance, not the panel's clobbering empty save.
            var afterRestart = CreateChartViewModel(settingsManager, new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger());
            try
            {
                afterRestart.Symbol = TickerD;
                await ChartViewModelTestWaits.AwaitLoadsAsync(afterRestart);
                Assert.Single(afterRestart.ObjectManager.Objects);
            }
            finally
            {
                afterRestart.Dispose();
            }
        }
        finally
        {
            panel.Dispose();
        }
    }

    [Fact]
    public async Task SyncFromManager_PruningDormantLayer_PersistsCleanedFileToDisk()
    {
        var seededPayload = new ChartDrawingPayload
        {
            Objects = new System.Collections.Generic.Dictionary<ChartDrawingContextType, System.Collections.Generic.List<IChartObject>>
            {
                [ChartDrawingContextType.Standard] = new System.Collections.Generic.List<IChartObject>()
            },
            Layers = new System.Collections.Generic.Dictionary<ChartDrawingContextType, System.Collections.Generic.List<DrawingLayerRecord>>
            {
                [ChartDrawingContextType.Standard] = new System.Collections.Generic.List<DrawingLayerRecord>
                {
                    new DrawingLayerRecord(Guid.NewGuid(), "Main Layer", PanelKey.Main, isVisible: true, isEditLocked: false, Array.Empty<Guid>()),
                    new DrawingLayerRecord(Guid.NewGuid(), "Dormant Layer", PanelKey.Indicator("dormant-ind-1"), isVisible: true, isEditLocked: false, Array.Empty<Guid>())
                }
            }
        };

        await _sharedRepository.SavePayloadAsync(TickerD, TimeframeType.Daily, seededPayload);

        _sut.Symbol = TickerD;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        using var objectsVm = new DrawingObjectsViewModel(_sut, new SynchronousDispatcherService());
        objectsVm.SyncFromManager();

        // The cleaned file is written by a fire-and-forget save, so the disk state is awaited by condition (a positive one: "the file now holds one layer").
        await ChartViewModelTestWaits.EventuallyAsync(() =>
        {
            Assert.Single(objectsVm.Layers);
            Assert.Equal(PanelKey.Main, objectsVm.Layers[0].Panel);

            var reloaded = _sharedRepository.LoadPayload(TickerD, TimeframeType.Daily);
            Assert.NotNull(reloaded);
            Assert.Single(reloaded!.Layers[ChartDrawingContextType.Standard]);
            Assert.Equal(PanelKey.Main, reloaded.Layers[ChartDrawingContextType.Standard][0].Panel);
        });
    }

    [Fact]
    public async Task SyntheticSymbol_DrawingCommitAndPersistCurrentDrawings_KeepsDrawingInMemoryAndDoesNotSave()
    {
        const string syntheticSymbol = "7203-T / 7267-T";
        _sut.Symbol = syntheticSymbol;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));

        Assert.NotNull(_sut.DrawingEditCoordinator);
        var result = _sut.DrawingEditCoordinator!.ExecuteEdit(
            StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add,
            () => _sut.ObjectManager.AddObject(trendLine));

        Assert.True(result.IsSuccess);
        _sut.PersistCurrentDrawings();

        Assert.Single(_sut.ObjectManager.Objects);
        Assert.True(_sut.DrawingEditCoordinator.CanUndo);
        Assert.Null(_sharedRepository.Load(syntheticSymbol, TimeframeType.Daily));
    }

    [Fact]
    public async Task SyntheticSymbol_SameKeyReload_PreservesTransientDrawingsInMemory()
    {
        const string syntheticSymbol = "7203-T / 7267-T";
        _sut.Symbol = syntheticSymbol;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));

        Assert.NotNull(_sut.DrawingEditCoordinator);
        var result = _sut.DrawingEditCoordinator!.ExecuteEdit(
            StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add,
            () => _sut.ObjectManager.AddObject(trendLine));
        Assert.True(result.IsSuccess);
        Assert.Single(_sut.ObjectManager.Objects);

        _ = _sut.LoadDataCommand.ExecuteAsync(null);
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        Assert.Single(_sut.ObjectManager.Objects);
        Assert.True(_sut.DrawingEditCoordinator.CanUndo);
        Assert.Null(_sharedRepository.Load(syntheticSymbol, TimeframeType.Daily));
    }

    [Fact]
    public async Task SyntheticSymbol_SwitchingAwayAndBack_DiscardsTransientDrawingsAndResetsHistory()
    {
        const string syntheticSymbol = "7203-T / 7267-T";
        _sut.Symbol = syntheticSymbol;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        var trendLine = new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m),
            new ChartPoint(new DateTime(2024, 1, 2), 12m));

        Assert.NotNull(_sut.DrawingEditCoordinator);
        var result = _sut.DrawingEditCoordinator!.ExecuteEdit(
            StockAnalyzer.Core.Models.Drawing.DrawingOperationKind.Add,
            () => _sut.ObjectManager.AddObject(trendLine));
        Assert.True(result.IsSuccess);
        Assert.Single(_sut.ObjectManager.Objects);

        _sut.Symbol = TickerA;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);
        Assert.Empty(_sut.ObjectManager.Objects);

        _sut.Symbol = syntheticSymbol;
        await ChartViewModelTestWaits.AwaitLoadsAsync(_sut);

        Assert.Empty(_sut.ObjectManager.Objects);
        Assert.NotNull(_sut.DrawingEditCoordinator);
        Assert.False(_sut.DrawingEditCoordinator!.CanUndo);

        _sut.FlushPendingDrawings();
        Assert.Null(_sharedRepository.Load(syntheticSymbol, TimeframeType.Daily));
    }
}
