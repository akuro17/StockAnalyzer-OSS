using System.Collections.Concurrent;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Models.UI;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.Analysis;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

[Collection("MessengerSharedState")]
public sealed class WorkspaceIndicatorPersistenceTests(ITestOutputHelper output)
{
    private const int DelayMs = 180;
    private static readonly FieldInfo CalculationId = typeof(ChartViewModel).GetField("_indicatorCalcId", BindingFlags.Instance | BindingFlags.NonPublic)!;

    // The real scheduler emits its admission and callback logs at the two distinct transitions.
    private sealed class Trace : ILogger<LayoutSaveScheduler>
    {
        public int Requests, Accepted, Timers, Actions, Commits, Pending, StartedPending, FileEvents, LockChanges, Issues;
        public IDisposable? BeginScope<T>(T state) where T : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<T>(LogLevel level, EventId id, T state, Exception? ex, Func<T, Exception?, string> format)
        {
            var line = format(state, ex);
            if (line.StartsWith("Save layout requested", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref Accepted);
                if (Interlocked.Exchange(ref Pending, 1) == 0) Interlocked.Increment(ref StartedPending);
            }
            if (line.StartsWith("Debounce timer elapsed", StringComparison.Ordinal)) Interlocked.Increment(ref Timers);
        }
    }

    private sealed class Scheduler(LayoutStateStore store, Trace trace) : ILayoutSaveScheduler
    {
        private readonly LayoutSaveScheduler inner = new(store, trace, DelayMs);
        public void RequestSave(LayoutChangeReason reason) { Interlocked.Increment(ref trace.Requests); inner.RequestSave(reason); }
        public void Cancel() { inner.Cancel(); Interlocked.Exchange(ref trace.Pending, 0); }
        public Task ForceSaveImmediateAsync() => inner.ForceSaveImmediateAsync();
        public void RegisterSaveAction(Func<Task> action) => inner.RegisterSaveAction(async () =>
        {
            Interlocked.Exchange(ref trace.Pending, 0);
            Interlocked.Increment(ref trace.Actions);
            await action();
        });
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // Count creation entries from the actual pipeline, including null; never substitute an indicator implementation.
    private sealed class Factory(IndicatorType? excluded = null) : IIndicatorFactory
    {
        public int Entries, Created;
        public ICoreIndicator? Create(IndicatorType type, CoreIndicatorParameterBase? p = null)
        {
            Interlocked.Increment(ref Entries);
            var indicator=type == excluded ? null : IndicatorFactory.Default.Create(type,p);
            if(indicator is not null) Interlocked.Increment(ref Created);
            return indicator;
        }
        public bool IsRegistered(IndicatorType type) => type != excluded && IndicatorFactory.Default.IsRegistered(type);
        public IEnumerable<IndicatorType> GetRegisteredTypes() => IndicatorFactory.Default.GetRegisteredTypes().Where(t => t != excluded);
    }

    private sealed class QueueDispatcher : IDispatcherService
    {
        private readonly ConcurrentQueue<Action> work = new();
        public bool CheckAccess() => true;
        public void VerifyAccess() { }
        public void Post(Action action) => work.Enqueue(action);
        public void Post<T>(Action<T> action, T state) => Post(() => action(state));
        public Task PostAsync(Func<Task> action) => action();
        public Task PostAsync<T>(Func<T,Task> action, T state) => action(state);
        public void Drain() { while (work.TryDequeue(out var action)) action(); }
    }

    private static CoreIndicatorSettings Control()
    {
        var setting = IndicatorFactory.Default.Create(IndicatorType.SMA)!.GetDefaultSettings();
        setting.Id = "registered"; setting.IsEnabled = true;
        return setting;
    }

    private static CoreIndicatorSettings Archived(IndicatorType t, string id, bool enabled)
        => new() { Id = id, TypeEnum = t, IsEnabled = enabled, ParameterObject = t.ToString() == "CupHandle"
            ? new CoreCupHandleParameter { MinCupBars = 19, MinHandleBars = 4, MaxHandleVolumePercent = 79m } : null };

    [Fact]
    public async Task SettingsDialogStillDuplicatesRowsAndRewritesInternalEdgesOnly()
    {
        var parts=MainWindowViewModelFactory.Create(backtestColumnSettingsManager:new Mock<StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager>().Object);
        using var main=parts.Vm;
        var a=Control(); var b=Control(); b.Id="downstream"; b.SourceIndicatorId=a.Id; b.DynamicPeriodIndicatorId="external";
        parts.Dialog.Setup(d=>d.ShowIndicatorSettingsDialogAsync(It.IsAny<IEnumerable<CoreIndicatorSettings>>(),It.IsAny<Action<IEnumerable<CoreIndicatorSettings>>>()))
            .Callback((IEnumerable<CoreIndicatorSettings> _,Action<IEnumerable<CoreIndicatorSettings>> apply)=>apply([a,b])).Returns(Task.CompletedTask);
        await main.ChartViewModel.OpenIndicatorSettingsCommand.ExecuteAsync(null);
        var current=main.ChartViewModel.Indicators;
        Assert.Equal(2,current.Count);Assert.NotEqual(a.Id,current[0].Id);Assert.NotEqual(b.Id,current[1].Id);
        Assert.NotEqual(current[0].Id,current[1].Id);
        Assert.Equal(current[0].Id,current[1].SourceIndicatorId);Assert.Equal("external",current[1].DynamicPeriodIndicatorId);
    }

    private static Dictionary<string,string> Locale(string language)
    {
        using var stream = typeof(LocalizationManager).Assembly.GetManifestResourceStream(string.Format(LocalizationManager.LocaleResourceNameFormat, language))!;
        using var json=JsonDocument.Parse(stream);
        return json.RootElement.EnumerateObject().Where(p=>p.Value.ValueKind==JsonValueKind.String).ToDictionary(p=>p.Name,p=>p.Value.GetString()!,StringComparer.Ordinal);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public async Task SavedGraphsUseSnapshotsAndOrderedLocalizedNotices(string language)
    {
        var folder=Directory.CreateTempSubdirectory("sa-persistence-graph-");
        string file=Path.Combine(folder.FullName,"active.json"), portable=Path.Combine(folder.FullName,"portable.json");
        var locale=Locale(language);
        var registry=new Factory(language=="ja" ? IndicatorType.EMA : null);
        var dispatcher=new QueueDispatcher();
        var store=new LayoutStateStore();
        using var ser=new WorkspaceSerializationService();
        var watchlists=new Mock<IWatchlistManager>();
        watchlists.Setup(w=>w.GetAllProfiles()).Returns([]);
        var coordinator=new WorkspaceCoordinator(store,ser,watchlists.Object,
            Options.Create(new WorkspaceCoordinatorOptions{WorkspacePath=file}),dispatcher,NullLogger<WorkspaceCoordinator>.Instance,indicatorFactory:registry);
        var charts=new List<ChartViewModel>();
        var data=new Mock<IDataService>();
        data.Setup(d=>d.LoadCandlesAsync(It.IsAny<string>(),It.IsAny<TimeFrame>(),It.IsAny<int>())).ReturnsAsync(Array.Empty<CandleData>());
        ChartViewModel Chart()
        {
            var vm=new ChartViewModel(data.Object,new DialogService(),null!,new MockStockAnalyzerSettings(),
                new TimeFrameManager(data.Object),null!,new StockAnalyzer.Core.Theme.ThemeManager(),new MockChartSettingsManager(),
                dispatcher,null,new AnalysisPipelineService(indicatorFactory:registry),messenger:new StrongReferenceMessenger(),indicatorFactory:registry);
            charts.Add(vm); return vm;
        }
        var tabs=new MockPanelTabFactory { CreateTabFunc=id=>id.StartsWith("PanelChart_",StringComparison.Ordinal)
            ? new WorkspaceViewItem{Id=id,ViewModel=Chart()}:null };
        var rig=MainWindowViewModelFactory.Create(dispatcher:dispatcher,stateStore:store,workspaceCoordinator:coordinator,
            serializationService:ser,panelTabFactory:tabs,chartFactory:Chart,realDetachedCharts:true,indicatorFactory:registry,
            configureLocalization:l=>l.Setup(x=>x.GetString(It.IsAny<string>())).Returns((string k)=>locale.GetValueOrDefault(k,k)),
            backtestColumnSettingsManager:new Mock<StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager>().Object);
        using var main=rig.Vm;
        rig.Dialog.Setup(d=>d.ShowSaveFileDialogAsync(It.IsAny<string>(),It.IsAny<string>(),It.IsAny<string>(),It.IsAny<string[]>(),It.IsAny<string?>())).ReturnsAsync(portable);
        rig.Dialog.Setup(d=>d.ShowOpenFileDialogAsync(It.IsAny<string>(),It.IsAny<string[]>())).ReturnsAsync(portable);

        var archived = Enum.GetValues<IndicatorType>().Distinct().Where(t=>!IndicatorFactory.Default.IsRegistered(t)).ToArray();
        var graph=new WorkspaceSettings();
        var sma=Control();
        var ema=IndicatorFactory.Default.Create(IndicatorType.EMA)!.GetDefaultSettings();
        ema.Id="ema"; ema.SourceIndicatorId=sma.Id; ema.SourceOutputSeriesName="Main";
        graph.Indicators=[sma,ema];
        foreach(var t in archived)
        {
            var row=Archived(t,"duplicate",graph.Indicators.Count%2==0);
            row.Timeframe=IndicatorTimeframe.Weekly; row.DynamicPeriodIndicatorId="outside"; row.DynamicPeriodOutputSeriesName="edge";
            row.SourceIndicatorId=sma.Id; row.SourceOutputSeriesName="selected"; row.OutputSeriesName="output";
            row.OverlayPanelId="explicit-panel"; row.Thickness=2.75; row.DisplayName=$"saved {t}";
            graph.Indicators.Add(row);
        }
        var tag=archived.Single(t=>t.ToString()=="CupHandle");
        graph.PanelTabIds["Left"]=["PanelChart_101","PanelChart_102","PanelChart_103"];
        graph.PanelCharts=[new(){TabId="PanelChart_101",IsSyncEnabled=false,Indicators=[Archived(tag,"duplicate",false)]},
            new(){TabId="PanelChart_102",IsSyncEnabled=true},new(){TabId="PanelChart_103",IsSyncEnabled=false}];
        graph.DetachedTabs=[new(){TabId="PanelChart_201",IsIndependent=true,IsSyncEnabled=false,Indicators=[Archived(tag,"duplicate",true)]},
            new(){TabId="PanelChart_202",IsIndependent=false,IsSyncEnabled=true,Indicators=[Archived(tag,"duplicate",false)]},
            new(){TabId="PanelChart_203",IsIndependent=true,IsSyncEnabled=true},
            new(){TabId="PanelChart_204",IsIndependent=false,IsSyncEnabled=false}];
        graph.DetachedTabs[1].Indicators[0].ParameterObject=null;
        if(language=="ja")
        {
            CoreIndicatorSettings ExcludedEma() => new() { TypeEnum=IndicatorType.EMA, Id="injected-only", Timeframe=IndicatorTimeframe.Weekly,
                SourceIndicatorId="external", DisplayName="injected registry EMA", ParameterObject=null };
            graph.PanelCharts[0].Indicators.Add(ExcludedEma());
            graph.DetachedTabs[0].Indicators.Add(ExcludedEma());
            graph.DetachedTabs[1].Indicators.Add(ExcludedEma());
        }

        // Compare original persisted fields, not merely a roundtrip of the final object to itself.
        static string[] RowKeys(IEnumerable<CoreIndicatorSettings> rows)=>rows.Select(s=>JsonSerializer.Serialize(new {
            s.Id,s.TypeEnum,s.IsEnabled,s.Timeframe,s.SourceIndicatorId,s.SourceOutputSeriesName,s.DynamicPeriodIndicatorId,
            s.DynamicPeriodOutputSeriesName,s.OutputSeriesName,s.OverlayPanelId,s.Thickness,s.Color,s.Style,
            Parameter=s.ParameterObject is {} p?JsonSerializer.Serialize<CoreIndicatorParameterBase>(p,WorkspaceSerializationService.SharedJsonOptions):null,
            Name=s.TypeEnum is {} t && IndicatorFactory.Default.IsRegistered(t)?null:s.DisplayName
        })).ToArray();
        void Verify(WorkspaceSettings got)
        {
            Assert.Equal(RowKeys(graph.Indicators),RowKeys(got.Indicators));
            Assert.Equal(graph.PanelCharts.Select(p=>p.TabId),got.PanelCharts.Select(p=>p.TabId));
            Assert.Equal(graph.DetachedTabs.Select(p=>p.TabId),got.DetachedTabs.Select(p=>p.TabId));
            Assert.Equal(RowKeys(graph.PanelCharts[0].Indicators),RowKeys(got.PanelCharts[0].Indicators));
            Assert.Equal(RowKeys(graph.Indicators),RowKeys(got.PanelCharts[1].Indicators));
            Assert.Empty(got.PanelCharts[2].Indicators);
            for(int i=0;i<2;i++) Assert.Equal(RowKeys(graph.DetachedTabs[i].Indicators),RowKeys(got.DetachedTabs[i].Indicators));
            Assert.Equal(RowKeys(graph.Indicators),RowKeys(got.DetachedTabs[2].Indicators));
            Assert.Empty(got.DetachedTabs[3].Indicators);
        }
        string[] ExpectedRows(WorkspaceSettings ws)
        {
            var lines=new List<string>{locale["Banner_UnavailableIndicators"]};
            void Add(string where,List<CoreIndicatorSettings> rows)
            {
                for(int i=0;i<rows.Count;i++)
                    if(rows[i].TypeEnum is {} t && !registry.IsRegistered(t))
                        lines.Add(string.Format(locale["Banner_UnavailableIndicators_Row"],where,i,rows[i].Id,t));
            }
            Add(locale["Banner_UnavailableIndicators_Main"],ws.Indicators);
            for(int i=0;i<ws.PanelCharts.Count;i++) Add(string.Format(locale["Banner_UnavailableIndicators_Panel"],i),ws.PanelCharts[i].Indicators);
            for(int i=0;i<ws.DetachedTabs.Count;i++) Add(string.Format(locale["Banner_UnavailableIndicators_Detached"],i),ws.DetachedTabs[i].Indicators);
            return lines.ToArray();
        }
        void Notice(WorkspaceSettings expected)
        {
            var notice=Assert.Single(main.StatusBanner.Items);
            Assert.Equal(MainWindowViewModel.UnavailableIndicatorsBannerId,notice.Id);
            Assert.Equal(ExpectedRows(expected),notice.Text.Split(Environment.NewLine));
            Assert.Empty(notice.Actions); Assert.Equal(AutoSaveLock.None,store.AutoSaveLock);
        }
        try
        {
            await ser.SaveAsync(graph,file);
            var original=await File.ReadAllBytesAsync(file);
            await coordinator.InitializeWorkspaceAsync(); dispatcher.Drain();
            Notice(graph);
            Assert.Equal(original,await File.ReadAllBytesAsync(file));
            var captured=await coordinator.CaptureCurrentWorkspaceAsync();
            Verify(captured);
            Assert.NotSame(main.ChartViewModel.Indicators[2],captured.Indicators[2]);
            await coordinator.SaveActiveWorkspaceAsync();
            Verify((await ser.LoadAsync(file))!);
            static string[] AllRawRows(JsonElement root) => new[]{root.GetProperty("Indicators").GetRawText()}
                .Concat(new[]{"PanelCharts","DetachedTabs"}.SelectMany(k=>root.GetProperty(k).EnumerateArray().Select(row=>row.GetProperty("Indicators").GetRawText()))).ToArray();
            using var firstDoc=JsonDocument.Parse(await File.ReadAllBytesAsync(file));
            var first=AllRawRows(firstDoc.RootElement);
            await coordinator.SaveActiveWorkspaceAsync();
            using var second=JsonDocument.Parse(await File.ReadAllBytesAsync(file));
            Assert.Equal(first,AllRawRows(second.RootElement));
            Assert.All(first,row=>Assert.DoesNotContain("ErrorMessage",row,StringComparison.OrdinalIgnoreCase));
            await main.SaveWorkspaceCommand.ExecuteAsync(null); dispatcher.Drain();
            var exported=(await ser.ImportPortableAsync(portable))!; Verify(exported);
            await main.LoadWorkspaceCommand.ExecuteAsync(null); dispatcher.Drain();
            Notice(exported); Verify((await ser.LoadAsync(file))!);
            main.PrepareExit(); main.ForceSaveOnShutdown(); Verify((await ser.LoadAsync(file))!);
            var clone=main.ChartViewModel.Indicators[2].Clone();
            Assert.NotEqual(clone.Id,main.ChartViewModel.Indicators[2].Id);
            var detached=main.ChartViewModel.Indicators[2].Snapshot();
            detached.DisplayName="not live";Assert.NotEqual(detached.DisplayName,main.ChartViewModel.Indicators[2].DisplayName);
            // Exercise an actual failing/cancelled apply with an existing visible notice, not just the classifier.
            var createTab=tabs.CreateTabFunc;
            tabs.CreateTabFunc=_=>throw new OperationCanceledException();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>coordinator.ApplyLoadedWorkspaceAsync(exported));
            Assert.DoesNotContain(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.UnavailableIndicatorsBannerId);
            tabs.CreateTabFunc=createTab;
            await coordinator.ApplyLoadedWorkspaceAsync(exported); Notice(exported);
            tabs.CreateTabFunc=_=>throw new InvalidOperationException("test tab factory failure");
            await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ApplyLoadedWorkspaceAsync(exported));
            Assert.DoesNotContain(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.UnavailableIndicatorsBannerId);
            Assert.Contains(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.WorkspaceRestoreBannerId);
            tabs.CreateTabFunc=createTab;
            var lossy=new WorkspaceSettings{Indicators=[Archived(tag,"retained",false),
                new(){TypeEnum=IndicatorType.Rectangle,ParameterObject=new CoreCupHandleParameter()}]};
            await coordinator.ApplyLoadedWorkspaceAsync(lossy);dispatcher.Drain();
            Assert.Equal(AutoSaveLock.RestoreAnomaly,store.AutoSaveLock);
            Assert.Contains(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.UnavailableIndicatorsBannerId);
            Assert.Contains(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.WorkspaceRestoreBannerId);
            output.WriteLine($"{language} archives={archived.Length} main={captured.Indicators.Count}, panel={string.Join(",",captured.PanelCharts.Select(p=>p.Indicators.Count))}, detached={string.Join(",",captured.DetachedTabs.Select(p=>p.Indicators.Count))}, startup rows={ExpectedRows(graph).Length-1} import rows={ExpectedRows(exported).Length-1}.");
        }
        finally { foreach(var chart in charts) chart.Dispose(); folder.Delete(recursive:true); }
    }

    [Fact]
    public async Task ReadOnlyStorageBannerAndLockOutliveArchiveNotice()
    {
        var folder=Directory.CreateTempSubdirectory("sa-readonly-notice-");
        string file=Path.Combine(folder.FullName,"workspace.json");
        var en=Locale("en");
        var status=new StockAnalyzer.Core.Common.DataStorageState(new(false,StockAnalyzer.Core.Common.DataStorageReadOnlyReason.DataRootNotWritable,folder.FullName,null));
        var store=new LayoutStateStore(); var dispatch=new QueueDispatcher();
        var watch=new Mock<IWatchlistManager>(); watch.Setup(w=>w.GetAllProfiles()).Returns([]);
        using var serializer=new WorkspaceSerializationService();
        var coordinator=new WorkspaceCoordinator(store,serializer,watch.Object,Options.Create(new WorkspaceCoordinatorOptions{WorkspacePath=file}),
            dispatch,NullLogger<WorkspaceCoordinator>.Instance,dataStorageState:status);
        var rig=MainWindowViewModelFactory.Create(dispatcher:dispatch,stateStore:store,workspaceCoordinator:coordinator,serializationService:serializer,
            dataStorageState:status,configureLocalization:l=>l.Setup(x=>x.GetString(It.IsAny<string>())).Returns((string k)=>en.GetValueOrDefault(k,k)),
            backtestColumnSettingsManager:new Mock<StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager>().Object);
        using var main=rig.Vm;
        try
        {
            await serializer.SaveAsync(new WorkspaceSettings{Indicators=[Archived(Enum.Parse<IndicatorType>("CupHandle"),"saved",false)]},file);
            var bytes=await File.ReadAllBytesAsync(file);
            await coordinator.InitializeWorkspaceAsync();dispatch.Drain();
            Assert.Equal(AutoSaveLock.StorageReadOnly,store.AutoSaveLock);
            Assert.Contains(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.UnavailableIndicatorsBannerId);
            Assert.Contains(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.StorageReadOnlyBannerId);
            await coordinator.ApplyLoadedWorkspaceAsync(new()); dispatch.Drain();
            Assert.Equal(AutoSaveLock.StorageReadOnly,store.AutoSaveLock);
            Assert.DoesNotContain(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.UnavailableIndicatorsBannerId);
            Assert.Contains(main.StatusBanner.Items,i=>i.Id==MainWindowViewModel.StorageReadOnlyBannerId);
            await coordinator.SaveActiveWorkspaceAsync(); Assert.Equal(bytes,await File.ReadAllBytesAsync(file));
        }
        finally { folder.Delete(recursive:true); }
    }

    [Fact]
    public async Task ProductionSideEffectsAndIdentity()
    {
        var root = Directory.CreateTempSubdirectory("sa-indicator-persistence-");
        var path = Path.Combine(root.FullName, "active.json");
        var probe = Path.Combine(root.FullName, "probe.json");
        var barrier = Path.Combine(root.FullName, "barrier");
        var en = Locale("en");
        var reg = new Factory();
        var archives = Enum.GetValues<IndicatorType>().Distinct().Where(t => !reg.IsRegistered(t)).ToArray();
        Assert.Contains(archives, t => t.ToString() == "CupHandle");
        var archivedType = archives.Single(t => t.ToString() == "CupHandle");
        var trace = new Trace();
        var dispatch = new QueueDispatcher();
        var store = new LayoutStateStore();
        store.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(store.AutoSaveLock)) Interlocked.Increment(ref trace.LockChanges);
            if (e.PropertyName == nameof(store.RestoreIssue)) Interlocked.Increment(ref trace.Issues);
        };
        using var serializer = new WorkspaceSerializationService();
        var calls = new Mock<IWorkspaceSerializationService>();
        calls.Setup(s => s.SaveAsync(It.IsAny<WorkspaceSettings>(), It.IsAny<string>())).Returns(async (WorkspaceSettings s, string p) =>
        {
            Assert.Equal(path, p); await serializer.SaveAsync(s, p); Interlocked.Increment(ref trace.Commits);
        });
        var watch = new Mock<IWatchlistManager>();
        watch.Setup(w => w.GetAllProfiles()).Returns(new List<StockAnalyzer.Core.Models.Watchlist.WatchlistProfile>());
        var coord = new WorkspaceCoordinator(store, calls.Object, watch.Object,
            Options.Create(new WorkspaceCoordinatorOptions { WorkspacePath = path }), dispatch, NullLogger<WorkspaceCoordinator>.Instance);
        var scheduler = new Scheduler(store, trace);
        var data = new Mock<IDataService>();
        var bars = Enumerable.Range(0, 60).Select(i => new CandleData(new DateTime(2024, 1, 1).AddDays(i), 100+i, 102+i, 98+i, 101+i, 400+i)).ToArray();
        data.Setup(d => d.LoadCandlesAsync(It.IsAny<string>(), It.IsAny<TimeFrame>(), It.IsAny<int>())).ReturnsAsync(bars);
        var pipeline = new AnalysisPipelineService(indicatorFactory:reg);
        using var chart = new ChartViewModel(data.Object, new DialogService(), null!, new MockStockAnalyzerSettings(),
            new TimeFrameManager(data.Object), null!, new StockAnalyzer.Core.Theme.ThemeManager(), new MockChartSettingsManager(),
            dispatch, null, pipeline, messenger:new StrongReferenceMessenger(), indicatorFactory:reg);
        var rig = MainWindowViewModelFactory.Create(dispatcher:dispatch, layoutSaveScheduler:scheduler, stateStore:store,
            workspaceCoordinator:coord, serializationService:calls.Object, chartFactory:() => chart,
            configureLocalization: l => l.Setup(x=>x.GetString(It.IsAny<string>())).Returns((string key)=>en.GetValueOrDefault(key,key)),
            backtestColumnSettingsManager:new Mock<StockAnalyzer.Core.Services.Backtest.Configuration.IBacktestColumnSettingsManager>().Object);
        using var vm = rig.Vm;
        var states = new List<string>();
        using var watcher = new FileSystemWatcher(root.FullName) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
        int barrierSeen = 0;
        watcher.Changed += (_, e) => Observe(e.Name);
        watcher.Created += (_, e) => Observe(e.Name);
        watcher.Deleted += (_, e) => Observe(e.Name);
        watcher.Renamed += (_, e) => { Observe(e.OldName); Observe(e.Name); };
        void Observe(string? name)
        {
            if (name == "active.json") Interlocked.Increment(ref trace.FileEvents);
            if (name == "barrier") Interlocked.Increment(ref barrierSeen);
        }
        watcher.EnableRaisingEvents = true;
        async Task Until(Func<bool> predicate)
        {
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (!predicate()) { dispatch.Drain(); if (until.Elapsed.TotalSeconds > 8) throw new TimeoutException("Observer did not reach its positive control."); await Task.Delay(10); }
            dispatch.Drain();
        }
        async Task Quiet()
        {
            dispatch.Drain();
            await Task.Delay(DelayMs * 2 + 120);
            dispatch.Drain();
            int before = Volatile.Read(ref barrierSeen);
            await File.AppendAllTextAsync(barrier, ".");
            await Until(() => Volatile.Read(ref barrierSeen) > before);
        }
        int[] Counters() => [trace.Requests, trace.Accepted, trace.StartedPending, trace.Timers, trace.Actions, calls.Invocations.Count, trace.Commits,
            trace.FileEvents, trace.LockChanges, trace.Issues, (int)CalculationId.GetValue(chart)!, reg.Entries];
        int published=0;
        chart.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(chart.IndicatorResults)) Interlocked.Increment(ref published);};
        string Stamp() => $"{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}:{new FileInfo(path).Length}:{File.GetLastWriteTimeUtc(path).Ticks}";
        async Task<int[]> Measure(string phase, Func<Task> action)
        {
            var before = Counters(); string stamp = Stamp(); int created=reg.Created, publications=published;
            await action(); await Quiet();
            var delta = Counters().Zip(before, (x,y)=>x-y).ToArray();
            output.WriteLine($"{phase}: {string.Join(",",delta)} | realInstances={reg.Created-created} resultPublications={published-publications} | file:{stamp} -> {Stamp()}");
            return delta;
        }
        try
        {
            output.WriteLine($"Unregistered={string.Join(",",archives)}; debounce={DelayMs}ms; columns=requests,accepted,pending,timer,action,serialization,commit,events,lock,issue,chartId,factoryEntry");
            var graph = new WorkspaceSettings { Indicators = [Control(), Archived(archivedType, "archived", true)] };
            await serializer.SaveAsync(graph, path);
            var read = await new WorkspaceTolerantReader().ReadAsync(path);
            Assert.False(read.RequiresAutoSaveLock); Assert.Equal(2, read.Settings!.Indicators.Count);
            await coord.InitializeWorkspaceAsync();
            chart.Candles = bars.Select(b => new CoreCandleData(b.Timestamp,b.Open,b.High,b.Low,b.Close,b.Volume)).ToArray();
            await Until(() => chart.IndicatorResults?.ContainsKey("registered") == true);
            await Quiet();
            var live = chart.Indicators.Single(s => s.Id == "registered");
            var baseline = await Measure("idle", () => Task.CompletedTask);
            Assert.All(baseline, x=>Assert.Equal(0,x));
            string? firstProbeRow = null;
            foreach(var error in new string?[]{null,"temporary","temporary",null})
            {
                long version=live.MathematicalVersion;
                var deltas=await Measure($"error={error ?? "null"}", () => { live.ErrorMessage=error; return Task.CompletedTask; });
                Assert.All(deltas, x=>Assert.Equal(0,x)); Assert.Equal(version,live.MathematicalVersion);
                await serializer.SaveAsync(new WorkspaceSettings{Indicators=[live]},probe);
                using var json=JsonDocument.Parse(await File.ReadAllBytesAsync(probe));
                var row=json.RootElement.GetProperty("Indicators")[0];
                states.Add(row.TryGetProperty("ErrorMessage",out var member)?member.GetRawText():"<absent>");
                firstProbeRow ??= row.GetRawText(); Assert.Equal(firstProbeRow,row.GetRawText());
            }
            var liveArchived=chart.Indicators.Single(s=>s.Id=="archived");
            Assert.Equal("Indicator unavailable (unregistered): CupHandle.",liveArchived.ErrorMessage);
            var inputCopy = liveArchived.Snapshot();
            liveArchived.ErrorMessage=null; inputCopy.ErrorMessage=null;
            var beforeVersion=inputCopy.MathematicalVersion;
            var direct=await Measure("explicit archived calculation", async () =>
            {
                var result=await pipeline.CalculateIndicatorsAsync(chart.Candles,[inputCopy]);
                Assert.Equal("Indicator unavailable (unregistered): CupHandle.",result[inputCopy.Id].ErrorMessage);
                Assert.Equal(result[inputCopy.Id].ErrorMessage,inputCopy.ErrorMessage);
                Assert.Null(liveArchived.ErrorMessage);
                output.WriteLine($"returned={result.ContainsKey(inputCopy.Id)} snapshot={inputCopy.ErrorMessage??"<null>"} live={chart.Indicators.Single(s=>s.Id=="archived").ErrorMessage??"<null>"}");
            });
            Assert.All(direct.Take(11), x=>Assert.Equal(0,x)); Assert.Equal(1,direct[11]); Assert.Equal(beforeVersion,inputCopy.MathematicalVersion);
            var priorVersions = live.MathematicalVersion;
            var positive=await Measure("normal SMA edit",async () =>
            {
                var edited=live.Snapshot(); ((CoreSmaParameter)edited.ParameterObject!).Period=11;
                vm.Receive(new SingleIndicatorSettingsChangedMessage(edited)); dispatch.Drain();
                await Until(()=> trace.Commits>0 && chart.IndicatorResults?.GetValueOrDefault("registered")?.MainValues.LastOrDefault() == 155m);
            });
            var saved=(await serializer.LoadAsync(path))!.Indicators;
            output.WriteLine($"normal edit: saved count={saved.Count}, ID={saved[0].Id}, period={((CoreSmaParameter)saved[0].ParameterObject!).Period}, version {priorVersions}->{chart.Indicators[0].MathematicalVersion}; ErrorMessage={string.Join("|",states)}");
            Assert.Equal("registered", saved[0].Id);
            Assert.Equal(11,((CoreSmaParameter)saved[0].ParameterObject!).Period);
            Assert.True(chart.Indicators[0].MathematicalVersion>priorVersions);
            Assert.All(positive.Take(8), value=>Assert.True(value>0)); Assert.True(positive[10]>0 && positive[11]>0);
            Assert.Equal(AutoSaveLock.None,store.AutoSaveLock);
            int[]? matchedRestore = null;
            foreach(bool mixed in new[]{false,true,true,false})
            {
                var target=new WorkspaceSettings{Indicators=[Control(),mixed?Archived(archivedType,"other",false):new CoreIndicatorSettings{Id="other",TypeEnum=IndicatorType.EMA}]};
                var measured=await Measure($"restore mixed={mixed}",()=>coord.ApplyLoadedWorkspaceAsync(target));
                if (matchedRestore is null) matchedRestore=measured; else Assert.Equal(matchedRestore,measured);
                Assert.Equal(mixed?1:0,vm.StatusBanner.Items.Count(i=>i.Id==MainWindowViewModel.UnavailableIndicatorsBannerId));
                Assert.Equal(AutoSaveLock.None,store.AutoSaveLock);
                output.WriteLine($"banner-items={vm.StatusBanner.Items.Count}");
            }
            await File.WriteAllTextAsync(path,"{\"Indicators\":[{\"TypeEnum\":"+((int)IndicatorType.SMA)+",\"Id\":\"locked-row\"},{\"TypeEnum\":\"missing-invalid-type\"}]}");
            var bad=await new WorkspaceTolerantReader().ReadAsync(path);
            Assert.True(bad.RequiresAutoSaveLock);
            await coord.InitializeWorkspaceAsync(); await Quiet();
            Assert.NotEqual(AutoSaveLock.None,store.AutoSaveLock);
            var lockedRow=chart.Indicators.Single(s=>s.Id=="locked-row");
            var locked=await Measure("locked diagnostic",()=>{ lockedRow.ErrorMessage="locked"; return Task.CompletedTask; });
            Assert.All(locked,x=>Assert.Equal(0,x)); Assert.NotEqual(AutoSaveLock.None,store.AutoSaveLock);
            Assert.All(states,s=>Assert.Equal("<absent>",s));
        }
        finally { watcher.EnableRaisingEvents=false; await scheduler.DisposeAsync(); root.Delete(recursive:true); }
    }
}

