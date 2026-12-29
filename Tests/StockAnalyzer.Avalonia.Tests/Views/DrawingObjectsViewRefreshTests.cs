using StockAnalyzer.Core.Services;
using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using StockAnalyzer.Avalonia.Drawing.Serialization;
using StockAnalyzer.Core.Drawing;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services.ChartSpec;
using SkiaSharp;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using StockAnalyzer.Avalonia.Drawing;
using StockAnalyzer.Avalonia.Services.Drawing;
using StockAnalyzer.Avalonia.Tests.Services;
using StockAnalyzer.Avalonia.Tests.TestHelpers;
using StockAnalyzer.Avalonia.ViewModels;
using StockAnalyzer.Avalonia.Views;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Drawing;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// Wiring of the drawing objects list: the pointer entering the panel must bring a stale tab up to date
/// before any row command can target objects that another tab already replaced.
/// </summary>
[Collection("ReadOnlyDataRoot")]
public class DrawingObjectsViewRefreshTests : IClassFixture<IsolatedUiDataRootFixture>, IDisposable
{
    private const string Ticker = "ZZTEST-LISTWIRE";
    private readonly ChartDrawingRepository _repository = new();
    private readonly DrawingDocumentSessionStore _sessionStore = new();
    private readonly ChartViewModel _tabA;
    private readonly ChartViewModel _tabB;

    public DrawingObjectsViewRefreshTests()
    {
        _tabA = CreateTab();
        _tabB = CreateTab();
    }

    // Text declarations carry stroke color and width, not theme ink or paper. TextObject captures
    // those two colors on construction. This collection is non-parallel; restore both after each case.
    private sealed class DeclarationPalette : IDisposable
    {
        private static readonly System.Reflection.PropertyInfo Ink = typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.MainTextSkColor))!;
        private static readonly System.Reflection.PropertyInfo Paper = typeof(DrawingThemeContext).GetProperty(nameof(DrawingThemeContext.AppBackgroundColor))!;
        private readonly SKColor _ink = DrawingThemeContext.MainTextSkColor;
        private readonly global::Avalonia.Media.Color _paper = DrawingThemeContext.AppBackgroundColor;

        public DeclarationPalette()
        {
            Ink.SetValue(null, SKColors.Black);
            Paper.SetValue(null, global::Avalonia.Media.Colors.White);
        }

        public void Dispose()
        {
            Ink.SetValue(null, _ink);
            Paper.SetValue(null, _paper);
        }
    }

    private ChartViewModel CreateTab()
    {
        var settingsManager = new StockAnalyzer.Avalonia.Services.MockChartSettingsManager();
        settingsManager.UpdatePreview(new StockAnalyzer.Core.Models.Settings.GlobalChartSettings { IsSubWindowVisible = false });
        return new ChartViewModel(
            new StockAnalyzer.Avalonia.Services.MockDataService(),
            new StockAnalyzer.Avalonia.Services.DialogService(),
            null!,
            new StockAnalyzer.Avalonia.Services.MockStockAnalyzerSettings(),
            new StockAnalyzer.Core.Services.TimeFrameManager(new StockAnalyzer.Avalonia.Services.MockDataService()),
            null!,
            new StockAnalyzer.Core.Theme.ThemeManager(),
            settingsManager,
            new SynchronousDispatcherService(),
            null,
            null!,
            null,
            null,
            null,
            messenger: new CommunityToolkit.Mvvm.Messaging.StrongReferenceMessenger(),
            drawingRepository: _repository,
            sessionStore: _sessionStore);
    }

    public void Dispose()
    {
        _tabA.Dispose();
        _tabB.Dispose();
        var dir = PathDiscovery.ResolveDataPath(null, "Data/Drawings");
        var path = Path.Combine(dir, $"{Ticker}.{TimeframeType.Daily}.json");
        foreach (var file in new[] { path, path + ChartDrawingRepository.ConflictFileSuffix, path + ".tmp" })
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [global::Avalonia.Headless.XUnit.AvaloniaTheory]
    [InlineData("T",true)] [InlineData("install-0",true)] [InlineData("C",true)]
    [InlineData("corrupt",true)] [InlineData("T",false)] [InlineData("switch",true)] [InlineData("inflight-switch",true)] [InlineData("cold-M",true)] [InlineData("busy",true)]
    public async Task GroupManualRecovery_SelectedZeroBothSidesAndRefusals(string phase,bool writable)
    {
        string symbol="XR"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        _tabA.Symbol=symbol;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        var key=new DrawingDocumentKey(symbol,TimeframeType.Daily);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var u));
        string safe=Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException();
        Assert.StartsWith(Path.GetFullPath(safe)+Path.DirectorySeparatorChar,Path.GetFullPath(u),StringComparison.OrdinalIgnoreCase);
        string dir=Path.GetDirectoryName(u)!;using var ai=new Core.Services.Drawing.AiDrawingWriteService(Path.Combine(dir,"AI"));
        var p=DrawingStoredPoint.CreateViewportNormalized(.3m,.5m);
        var declaration=DrawingDeclaration.CaptureText(p,"pending proposal",new());var id=Guid.NewGuid();
        var create=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,id,TypeName:declaration.TypeName,
            Evidence:new("fixture","recover",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:declaration);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await ai.ApplyBatchAsync(symbol,TimeFrame.D1,"Standard",0,"Mcp",new[]{create})).Status);
        string d=Path.Combine(dir,"AI",symbol+".Daily.ai.json"),l=Path.Combine(dir,"AI","audit",symbol+".Daily.audit.jsonl");
        byte[] doc=File.ReadAllBytes(d),log=File.ReadAllBytes(l);
        byte[] User(string title)
        {var obj=new DrawingObjectRecord(Guid.NewGuid(),"TextObject",PanelKey.Main,p.Kind,null,null,DrawingDeclaration.CaptureText(p,title,new()));
         return System.Text.Encoding.UTF8.GetBytes(DrawingDocumentCodec.SerializeToJson(new(2,key,7,new[]{new DrawingContextState("Standard",null,new[]{obj})})));}
        byte[] old=User("old"),next=User("new");File.WriteAllBytes(u,old);
        var tx=GroupAdoptionFileTransaction.FromUserPath(u);var stop=phase is "switch" or "corrupt" or "inflight-switch"?"T":phase=="cold-M"?"install-0":phase=="busy"?"T":phase;
        tx.Boundary=x=>{if(x==stop)throw new IOException("fixture stop");};
        Assert.ThrowsAny<IOException>(()=>tx.Guard(()=>{tx.CommitUnderGuard(new(GroupAdoptionFileTransaction.Image.For(old),next,GroupAdoptionFileTransaction.Image.For(doc),doc,GroupAdoptionFileTransaction.Image.For(log),log));return true;}));
        if(phase=="corrupt"){File.Move(u+".group-adopt.swap.tmp",u+".group-adopt.swap");File.WriteAllText(u+".group-adopt.swap","invalid");}
        var ui=new StockAnalyzer.Avalonia.Services.DispatcherService();
        using var vm=new DrawingObjectsViewModel(ui,aiSource:ai,aiAdoption:new(ai,ui),storage:new DataStorageState(new(writable,writable?DataStorageReadOnlyReason.None:DataStorageReadOnlyReason.DataRootNotWritable,safe,null)));
        using var cold=phase=="cold-M"?CreateTab():null;
        if(cold is not null){cold.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(cold);}
        var active=cold??_tabA;
        vm.SetChartViewModel(active);var view=new DrawingObjectsView{DataContext=vm};var win=new Window{Content=view,Width=500,Height=750};win.Show();
        try {
            view.FindControl<Expander>("AiCandidateSection")!.IsExpanded=true;
            var recover=view.FindControl<Button>("RecoverAiGroup")!;
            var original=Directory.GetFiles(dir,Path.GetFileName(u)+".group-adopt.*").ToDictionary(x=>x,x=>Convert.ToBase64String(File.ReadAllBytes(x)));
            await vm.ReadCandidatesCommand.ExecuteAsync(null);
            Assert.Null(vm.SelectedAiCandidate);Assert.Empty(vm.AiCandidates);Assert.False(vm.AdoptCandidateCommand.CanExecute(null));
            Assert.Equal(writable,vm.RecoverGroupCommand.CanExecute(null));
            foreach(var item in original)Assert.Equal(item.Value,Convert.ToBase64String(File.ReadAllBytes(item.Key)));
            if(phase=="switch"){vm.SetChartViewModel(_tabB);Assert.False(vm.RecoverGroupCommand.CanExecute(null));return;}
            if(!writable)return;
            if(phase=="busy")
            {
                var s=_sessionStore.GetOrCreate(key);Assert.True(s.TryAcquireEdit(out var owner));
                try{await vm.RecoverGroupCommand.ExecuteAsync(null);foreach(var x in original)Assert.Equal(x.Value,Convert.ToBase64String(File.ReadAllBytes(x.Key)));Assert.Empty(vm.AiCandidates);}
                finally{s.ReleaseEdit(owner);}return;
            }
            if(phase=="inflight-switch")
            {
                var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var release=new System.Threading.ManualResetEventSlim();
                var peer=Task.Run(()=>tx.Guard(()=>{held.SetResult();if(!release.Wait(TimeSpan.FromSeconds(8))) throw new TimeoutException();return true;}));
                await held.Task.WaitAsync(TimeSpan.FromSeconds(8));
                var operating=vm.RecoverGroupCommand.ExecuteAsync(null);
                Assert.False(operating.IsCompleted);vm.SetChartViewModel(_tabB);release.Set();await peer;await operating;
                Assert.False(vm.RecoverGroupCommand.CanExecute(null));Assert.Empty(vm.AiCandidates);
                foreach(var item in original)Assert.Equal(item.Value,Convert.ToBase64String(File.ReadAllBytes(item.Key)));
                return;
            }
            win.UpdateLayout();global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(recover)).Invoke();
            global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();await vm.RecoverGroupCommand.ExecutionTask!;
            if(phase=="corrupt"){Assert.True(File.Exists(u+".group-adopt.swap"));Assert.Empty(vm.AiCandidates);return;}
            Assert.Equal(phase=="C"?next:old,File.ReadAllBytes(u));Assert.Equal(doc,File.ReadAllBytes(d));Assert.Equal(log,File.ReadAllBytes(l));
            Assert.Equal(phase=="C"?"new":"old",Assert.IsType<TextObject>(Assert.Single(active.ObjectManager.Objects)).Text);
            Assert.Equal(7,_sessionStore.GetOrCreate(key).CurrentDocument!.Value.Revision);
            Assert.Equal(id,Assert.Single(vm.AiCandidates).ObjectId);Assert.Null(vm.SelectedAiCandidate);
            Assert.False(vm.RecoverGroupCommand.CanExecute(null));Assert.Empty(Directory.GetFiles(dir,Path.GetFileName(u)+".group-adopt.*"));
        }finally {win.Close();}
    }

    [AvaloniaFact]
    public async Task GroupSession_PublicationAndDuplicateRetryAreAtomic()
    {
        string symbol="XG"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();_tabA.Symbol=symbol;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var u));
        var prefix=Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("Isolated root required.");
        Assert.StartsWith(Path.GetFullPath(prefix)+Path.DirectorySeparatorChar,Path.GetFullPath(u),StringComparison.OrdinalIgnoreCase);
        var root=Guid.NewGuid();var id=Guid.NewGuid();var key=new DrawingDocumentKey(symbol,TimeframeType.Daily);
        using var ai=new Core.Services.Drawing.AiDrawingWriteService(Path.Combine(Path.GetDirectoryName(u)!,"AI"));
        var session=_sessionStore.GetOrCreate(key);
        int published=0;session.DocumentChanged+=(_,d)=>
        {
            published++;
            var ctx=d.Contexts.Single(x=>x.ContextName=="Standard");
            var leaf=Assert.Single(ctx.Objects);Assert.True(session.TryGetRuntimeId(leaf.ObjectId,out var rid));
            Assert.True(session.TryGetPersistentId(rid,out var pid));Assert.Equal(leaf.ObjectId,pid);
            Assert.Same(_tabA.ObjectManager.GetObject(rid),Assert.Single(_tabA.ObjectManager.Objects));
            Assert.False(session.IsDirty); Assert.True(File.Exists(u));Assert.NotNull(ctx.TransformedGroups);
        };
        var txt=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateViewportNormalized(.3m,.5m),"atomic",new());
        var g=new DrawingDeclaration("group",System.Text.Json.JsonSerializer.SerializeToElement(new{name="Group",domain="NormalizedScreenOverlay",
            transform=new{pivotX=0,pivotY=0,translateX=0,translateY=0,rotationDeg=0,scaleX=1,scaleY=1},children=new[]{new{childId=id,isSubgroup=false,domain="NormalizedScreenOverlay"}}}));
        AiDrawingWriteOperation Op(Guid i,DrawingDeclaration value)=>new(AiDrawingOperationKind.Create,i,TypeName:value.TypeName,
            Evidence:new("fixture","atomic",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:value);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await ai.ApplyBatchAsync(symbol,TimeFrame.D1,"Standard",0,"Mcp",new[]{Op(id,txt),Op(root,g)})).Status);
        var adopt=new AiDrawingAdoptionService(ai);
        var first=await adopt.AdoptToUserLayerAsync(symbol,TimeFrame.D1,"Standard",root,_tabA.ObjectManager);
        Assert.True(first.IsSuccess,first.ErrorMessage);Assert.Equal(1,published);Assert.Equal(first.AdoptedUserObjectId,session.CurrentDocument!.Value.Contexts.Single(c=>c.ContextName=="Standard").TransformedGroups![0].Group.GroupId);
        string[] files={u,Path.Combine(Path.GetDirectoryName(u)!,"AI",symbol+".Daily.ai.json"),Path.Combine(Path.GetDirectoryName(u)!,"AI","audit",symbol+".Daily.audit.jsonl")};
        string[] Images()=>files.Select(x=>Convert.ToBase64String(File.ReadAllBytes(x))).ToArray();
        var before=Images();var retry=await adopt.AdoptToUserLayerAsync(symbol,TimeFrame.D1,"Standard",root,_tabA.ObjectManager);
        Assert.False(retry.IsSuccess);Assert.Equal(first.AdoptedUserObjectId,retry.AdoptedUserObjectId);Assert.Equal(before,Images());Assert.Equal(1,published);
    }

    [AvaloniaFact]
    public async Task GroupExternalProposal_RealPickerToSceneAndImage()
    {
        using var palette = new DeclarationPalette();
        string? external=Environment.GetEnvironmentVariable("SA_GROUP_STDIO_E2E_SYMBOL");
        string symbol=external??("XD"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant());
        _tabA.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var u));
        string directory=Path.GetFullPath(Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("isolated fixture required"));
        Assert.StartsWith(directory+Path.DirectorySeparatorChar,Path.GetFullPath(u),StringComparison.OrdinalIgnoreCase);Assert.False(File.Exists(u));
        using var ai=new Core.Services.Drawing.AiDrawingWriteService(Path.Combine(Path.GetDirectoryName(u)!,"AI"));
        if(external is null)
        {
            var ids=new[]{Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid()};var p=DrawingStoredPoint.CreateViewportNormalized(.4m,.45m);
            var text=DrawingDeclaration.CaptureText(p,"FLg",new(){RotationDegrees=19,FontSizePx=18});
            var path=DrawingDeclaration.CapturePath(new(){Commands=new[]{VectorPathCommand.MoveTo(VectorPathPoint.Viewport(.3,.4)),VectorPathCommand.ArcTo(.12,.1,20,false,true,VectorPathPoint.Viewport(.7,.55))}});
            var group=new DrawingDeclaration("group",System.Text.Json.JsonSerializer.SerializeToElement(new{name="fixture",domain="NormalizedScreenOverlay",transform=new{pivotX=.5,pivotY=.5,translateX=0,translateY=0,rotationDeg=23,scaleX=1.5,scaleY=-.7},children=ids.Take(2).Select(id=>new{childId=id,isSubgroup=false,domain="NormalizedScreenOverlay"})}));
            var ops=new[]{text,path,group}.Select((d,i)=>new AiDrawingWriteOperation(AiDrawingOperationKind.Create,ids[i],TypeName:d.TypeName,Evidence:new("fixture","group",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:d)).ToArray();
            Assert.Equal(AiDrawingWriteStatus.Succeeded,(await ai.ApplyBatchAsync(symbol,TimeFrame.D1,"Standard",0,"Mcp",ops)).Status);
        }
        var ui=new StockAnalyzer.Avalonia.Services.DispatcherService();using var list=new DrawingObjectsViewModel(ui,aiSource:ai,aiAdoption:new(ai,ui));list.SetChartViewModel(_tabA);
        var view=new DrawingObjectsView{DataContext=list};var w=new Window{Content=view,Width=520,Height=740};w.Show();
        try
        {
            view.FindControl<Expander>("AiCandidateSection")!.IsExpanded=true;
            void Click(string name){w.UpdateLayout();global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();var b=view.FindControl<Button>(name)!;Assert.True(b.IsEffectivelyEnabled);
                ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(b)).Invoke();global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();}
            Click("ReadAiCandidates");await list.ReadCandidatesCommand.ExecutionTask!;
            var rows=(await ai.ReadSnapshotAsync(symbol,TimeFrame.D1,32)).Item1!.Contexts.Single().Objects;
            var root=rows.Single(r=>r.Declaration?.Key=="group").ObjectId;
            view.FindControl<ComboBox>("AiCandidatePicker")!.SelectedItem=list.AiCandidates.Single(r=>r.ObjectId==root);
            Click("AdoptAiCandidate");await list.AdoptCandidateCommand.ExecutionTask!;
            var state=DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(u));var ctx=state.Contexts.Single(c=>c.ContextName=="Standard");
            Assert.Equal(2,ctx.Objects.Count);var graph=Assert.Single(ctx.TransformedGroups!);
            Assert.Equal(root,graph.AdoptionLineage.SourceAiObjectId);Assert.Equal(2,graph.Group.Children.Count);
            _tabB.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabB);
            Assert.True(LayeredDrawingSceneFactory.TryBuildSnapshotScene(_tabB.ObjectManager,_tabB.LayerService,null,false,out var scene,out _));
            var app=WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();var wks=new Core.Models.Settings.WorkspaceSettings{Name="E2E",SelectedTicker=symbol,SelectedTimeframe="Daily",MaxCandleCount=30,ChartType="Candlestick"};
            var spec=WorkspaceChartSpecAdapter.FromWorkspace(wks,app,drawings:state,options:new(WidthPx:400,HeightPx:240,IncludeSavedDrawings:true)).Value!;
            var json=Core.Models.ChartSpec.ChartSpecJsonOptions.Create();
            var round=System.Text.Json.JsonSerializer.Deserialize<Core.Models.ChartSpec.ChartSpecV1>(System.Text.Json.JsonSerializer.Serialize(spec,json),json)!;
            var bars=Enumerable.Range(0,30).Select(i=>new CandleData(new DateTime(2026,1,2,0,0,0,DateTimeKind.Utc).AddDays(i),100,110,90,105,100)).ToArray();
            var projection=ChartSpecImageProjector.Project(round,bars,app);Assert.True(projection.IsSuccess);var request=projection.Value!.Request;
            Assert.Equal(2,request.Drawings!.Count);Assert.NotEmpty(AiChartImageRenderer.Render(request).Png);
            using var gui=new SKBitmap(256,192);using var raster=new SKBitmap(256,192);using var cg=new SKCanvas(gui);using var ci=new SKCanvas(raster);cg.Clear(SKColors.Transparent);ci.Clear(SKColors.Transparent);
            scene!.RenderPanel(cg,PanelKey.Main,new ScreenSpaceCoordinateTransform(256,192));
            var placed=AiChartImageRenderer.DrawGroupedSaved(ci,new(AiChartPanelKind.Price,0,192),new(0,0,256,192,0,100,30),request.Drawings,SKColors.Black,default,bars);
            Assert.Equal(2,placed.Count);Assert.True(gui.Pixels.Count(px=>px.Alpha>0)>50);Assert.Equal(gui.Pixels,raster.Pixels);
        }
        finally{w.Close();}
    }

    [AvaloniaFact]
    public async Task GroupManualTriplet_RealPickerNestedGroupAndRepoReload()
    {
        string symbol="XG"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant(); _tabA.Symbol=symbol;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var file));
        string root=Path.GetFullPath(Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("Fixture required"));
        Assert.StartsWith(root+Path.DirectorySeparatorChar,Path.GetFullPath(file),StringComparison.OrdinalIgnoreCase);
        using var svc=new Core.Services.Drawing.AiDrawingWriteService(Path.Combine(Path.GetDirectoryName(file)!,"AI"));
        var ui=new StockAnalyzer.Avalonia.Services.DispatcherService();
        using var list=new DrawingObjectsViewModel(ui,aiSource:svc,aiAdoption:new(svc,ui));list.SetChartViewModel(_tabA);
        var view=new DrawingObjectsView{DataContext=list};var w=new Window{Content=view,Width=500,Height=750};w.Show();
        try
        {
            view.FindControl<Expander>("AiCandidateSection")!.IsExpanded=true;
            var rootId=Guid.NewGuid();var sub=Guid.NewGuid();var leaf=Guid.NewGuid();var curve=Guid.NewGuid();
            DrawingDeclaration G(params (Guid Id,bool Group)[] children)=>new("group",System.Text.Json.JsonSerializer.SerializeToElement(new {
                name="Nested",domain="NormalizedScreenOverlay",transform=new{pivotX=0,pivotY=0,translateX=.05,translateY=.12,rotationDeg=5,scaleX=.9,scaleY=.8},
                children=children.Select(x=>new{childId=x.Id,isSubgroup=x.Group,domain="NormalizedScreenOverlay"}).ToArray()}));
            var a=DrawingStoredPoint.CreateViewportNormalized(.1234567890123456789012345678m,.32m);
            AiDrawingWriteOperation Op(Guid id,DrawingDeclaration d)=>new(AiDrawingOperationKind.Create,id,TypeName:d.TypeName,
                Evidence:new("fixture","group",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:d);
            var ops=new[]{Op(leaf,DrawingDeclaration.CaptureText(a,"label",new())),Op(curve,DrawingDeclaration.CaptureFreehand(new[]{a,DrawingStoredPoint.CreateViewportNormalized(.8m,.7m)},StrokeSmoothingSettings.Default)),
                Op(sub,G((leaf,false))),Op(rootId,G((sub,true),(curve,false)))};
            var create=await svc.ApplyBatchAsync(symbol,TimeFrame.D1,"Standard",0,"Mcp",ops);
            Assert.True(create.Status==AiDrawingWriteStatus.Succeeded,create.Message);
            void Click(string name){w.UpdateLayout();global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var button=view.FindControl<Button>(name)!;Assert.True(button.IsEffectivelyEnabled);
                ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();}
            Click("ReadAiCandidates");await list.ReadCandidatesCommand.ExecutionTask!;
            view.FindControl<ComboBox>("AiCandidatePicker")!.SelectedItem=list.AiCandidates.Single(r=>r.ObjectId==rootId);
            Click("AdoptAiCandidate");await list.AdoptCandidateCommand.ExecutionTask!;
            var (doc,audit)=await svc.ReadSnapshotAsync(symbol,TimeFrame.D1,32);
            Assert.True(doc!.Revision==2,list.AiCandidateStatus);
            Assert.Equal(new[]{rootId,sub,leaf,curve},audit.Where(x=>x.Operation=="Adopt").Select(x=>x.ObjectId!.Value));
            var records=doc.Contexts.Single().Objects;Assert.All(records,r=>Assert.Equal(AiDrawingAdoptionStatus.Adopted,r.AdoptionStatus));
            var ids=records.ToDictionary(r=>r.ObjectId,r=>r.AdoptedUserObjectId!.Value);Assert.Equal(4,ids.Values.Distinct().Count());
            var at=Assert.Single(records.Select(r=>r.DecisionAtUtc!.Value).Distinct());Assert.All(audit.Where(a=>a.Operation=="Adopt"),a=>Assert.Equal(at,a.TimestampUtc));
            var read=DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(file));var ctx=read.Contexts.Single(c=>c.ContextName=="Standard");
            Assert.Equal(2,ctx.Objects.Count);Assert.Equal(2,ctx.TransformedGroups!.Count);
            Assert.Equal(new[]{ids[sub],ids[curve]},ctx.TransformedGroups[0].Group.Children.Select(ch=>ch.ChildId));
            Assert.Equal(ids[leaf],Assert.Single(ctx.TransformedGroups[1].Group.Children).ChildId);
            foreach(var l in ctx.TransformedGroups.Select(g=>g.AdoptionLineage).Concat(ctx.Objects.Select(o=>o.StoredLineage!)))
            {Assert.Equal(1,l.SourceAiRevision);Assert.Equal(at,l.AdoptedAtUtc);Assert.Equal(ids[l.SourceAiObjectId],l.AdoptedUserObjectId);}
            Assert.Equal(2,_tabA.ObjectManager.Count);
            _tabB.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabB);
            var text=Assert.Single(_tabB.ObjectManager.Objects.OfType<TextObject>());text.Text="edited group";_tabB.PersistCurrentDrawings();
            var payload=_repository.LoadPayload(symbol,TimeframeType.Daily);Assert.NotNull(payload);
            try { var saved=DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(file)).Contexts.Single(c=>c.ContextName=="Standard");
                Assert.Equal(2,saved.TransformedGroups!.Count); Assert.Equal("edited group",saved.Objects.Single(o=>o.ObjectId==ids[leaf]).Declaration!.Text); }
            finally {foreach(var o in payload!.Objects.Values.SelectMany(x=>x).OfType<IDisposable>()) o.Dispose();}
        }
        finally{w.Close();}
    }

    [AvaloniaTheory]
    [InlineData("path")] [InlineData("freehand")] [InlineData("text")]
    public async Task ManualCandidate_RealViewUserFileAndImage(string kind)
    {
        using var palette = new DeclarationPalette();
        string symbol="XT"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        _tabA.Symbol=symbol;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var userFile));
        string root=Path.GetFullPath(Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("Isolated fixture required"));
        Assert.StartsWith(root+Path.DirectorySeparatorChar,Path.GetFullPath(userFile),StringComparison.OrdinalIgnoreCase);
        using var source=new Core.Services.Drawing.AiDrawingWriteService(root);
        var ui=new StockAnalyzer.Avalonia.Services.DispatcherService();
        using var list=new DrawingObjectsViewModel(ui,aiSource:source,aiAdoption:new(source,ui)); list.SetChartViewModel(_tabA);
        var view=new DrawingObjectsView{DataContext=list};
        var win=new Window{Content=view,Width=500,Height=720};win.Show();
        void Layout(){win.UpdateLayout();AvaloniaHeadlessPlatform.ForceRenderTimerTick();global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();}
        void Click(Button button){Layout();Assert.True(button.IsEffectivelyEnabled);
            ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(button)).Invoke();Layout();}
        try
        {
            var section=view.FindControl<Expander>("AiCandidateSection")!;Assert.False(section.IsExpanded);section.IsExpanded=true;Layout();
            var read=view.FindControl<Button>("ReadAiCandidates")!;var adopt=view.FindControl<Button>("AdoptAiCandidate")!;
            var picker=view.FindControl<ComboBox>("AiCandidatePicker")!;
            var id=Guid.NewGuid();
            var a=DrawingStoredPoint.CreateViewportNormalized(.1234567890123456789012345678m,.5m);
            var b=DrawingStoredPoint.CreateViewportNormalized(.8m,.75m);
            var d=kind switch
            {
                "path"=>DrawingDeclaration.CapturePath(new(){Commands=new[]{VectorPathCommand.MoveTo(VectorPathPoint.Viewport(.1,.2)),VectorPathCommand.LineTo(VectorPathPoint.Viewport(.8,.9))}}),
                "freehand"=>DrawingDeclaration.CaptureFreehand(new[]{a,b},Core.Drawing.StrokeSmoothingSettings.Default),
                _=>DrawingDeclaration.CaptureText(a,"label"+char.ConvertFromUtf32(0x10ffff),new(){FontFamily="Missing_EXT19a_Font",FontSizePx=16})
            };
            var created=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,id,TypeName:d.TypeName,
                Evidence:new("fixture","view",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:d);
            Assert.Equal(AiDrawingWriteStatus.Succeeded,(await source.ApplyBatchAsync(symbol,TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{created})).Status);
            Assert.Empty(list.AiCandidates);Assert.Empty(list.Items);Assert.False(adopt.IsEffectivelyEnabled);
            Click(read);await list.ReadCandidatesCommand.ExecutionTask!;Layout();
            Assert.Equal(id,Assert.Single(list.AiCandidates).ObjectId);Assert.Empty(list.Items);
            picker.SelectedIndex=0;Layout();Click(adopt);await list.AdoptCandidateCommand.ExecutionTask!;Layout();
            var (doc,audit)=await source.ReadSnapshotAsync(symbol,TimeFrame.D1,20);
            var ai=Assert.Single(doc!.Contexts.Single().Objects);Assert.Equal(AiDrawingAdoptionStatus.Adopted,ai.AdoptionStatus);
            Assert.Equal(2,doc.Revision);Assert.NotNull(ai.DecisionAtUtc);Assert.Equal(id,ai.ObjectId);
            Assert.Contains(audit,e=>e.BeforeRevision==1&&e.AfterRevision==2&&e.ObjectId==id);
            var obj=Assert.Single(_tabA.ObjectManager.Objects);Assert.Equal(ai.AdoptedUserObjectId,obj.Id);Assert.NotEqual(id,obj.Id);
            Assert.Single(list.Items);Assert.False(adopt.IsEffectivelyEnabled);Assert.Empty(list.AiCandidates);
            Assert.True(File.Exists(userFile)); var initial=File.ReadAllText(userFile);
            using(var envelope=System.Text.Json.JsonDocument.Parse(initial))
                Assert.True(envelope.RootElement.TryGetProperty("version",out var v)&&v.GetInt32()==DrawingDocumentState.CurrentSchemaVersion,
                    "Real user save did not write V2 declaration: "+string.Join(",",envelope.RootElement.EnumerateObject().Select(p=>p.Name)));
            var initialState=DrawingDocumentCodec.DeserializeFromJson(initial);
            var initialRecord=Assert.Single(initialState.Contexts.SelectMany(c=>c.Objects));
            Assert.Equal(obj.Id,initialRecord.ObjectId);Assert.Equal(System.Text.Json.JsonSerializer.Serialize(d.Source),System.Text.Json.JsonSerializer.Serialize(initialRecord.Declaration!.Source));
            obj.Color=global::Avalonia.Media.Colors.Magenta;obj.Thickness=4;obj.IsSelected=false;
            if(obj is TextObject text)text.Text+="!";
            _tabA.PersistCurrentDrawings(); var payload=_repository.LoadPayload(symbol,TimeframeType.Daily); Assert.NotNull(payload);
            var row=Assert.Single(payload!.Objects[ChartDrawingContextType.Standard]);
            try
            {
                Assert.Equal(obj.Color,row.Color);Assert.Equal(4,row.Thickness);
                var state=DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(userFile));
                var record=Assert.Single(state.Contexts.SelectMany(c=>c.Objects));Assert.Equal(initialRecord.ObjectId,record.ObjectId);
                Assert.Equal(d.Controls,record.Declaration!.Controls);
                var w=new Core.Models.Settings.WorkspaceSettings{Name="Typed",SelectedTicker=symbol,SelectedTimeframe="Daily",MaxCandleCount=30,ChartType="Candlestick"};
                var snap=WorkspaceChartSpecAdapter.CreateDefaultAppearanceSnapshot();
                var spec=WorkspaceChartSpecAdapter.FromWorkspace(w,snap,drawings:state,options:new(WidthPx:400,HeightPx:240,IncludeSavedDrawings:true)).Value!;
                var candles=Enumerable.Range(0,30).Select(i=>new Core.Models.CandleData(new DateTime(2025,1,1,0,0,0,DateTimeKind.Utc).AddDays(i),100,110,90,105,100)).ToArray();
                var projection=ChartSpecImageProjector.Project(spec,candles,snap);Assert.True(projection.IsSuccess);
                var drawing=Assert.Single(projection.Value!.Request.Drawings!);
                var rendered=AiChartImageRenderer.Render(projection.Value.Request);Assert.NotEmpty(rendered.Png);
                using var gui=new SKBitmap(256,192);using var raster=new SKBitmap(256,192);using var gc=new SKCanvas(gui);using var ic=new SKCanvas(raster);
                gc.Clear(SKColors.Transparent);ic.Clear(SKColors.Transparent);row.IsSelected=false;row.Render(gc,new ScreenSpaceCoordinateTransform(256,192));
                var placement=DrawingDeclarationRenderer.Draw(0,ic,drawing.Declaration!,drawing.Points,new(0,0,256,192,0m,100m,30),
                    new(0,0,256,192),null,PriceScaleType.Linear,userPaint:drawing.UserPaint);
                Assert.Contains(gui.Pixels,p=>p==SKColors.Magenta);Assert.Equal(gui.Pixels,raster.Pixels);
                if(row is TextObject t)
                {Assert.Contains(0x10ffff,placement.FontReport!.MissingCodePointsSample);Assert.True(placement.FontReport.MissingGlyphCount>0);
                    Assert.Equal(t.LastFontReport!.MissingGlyphCount,placement.FontReport.MissingGlyphCount);}
            }
            finally{foreach(var x in payload.Objects.Values.SelectMany(v=>v).OfType<IDisposable>())x.Dispose();}
        }
        finally{win.Close();}
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task TypedPersistence_ProtectsMixedAssetsAndNeverReportsFailedWrite(bool denyReplace)
    {
        string symbol="XM"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();_tabA.Symbol=symbol;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var file));
        var root=Path.GetFullPath(Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("Isolated fixture required"));
        Assert.StartsWith(root+Path.DirectorySeparatorChar,Path.GetFullPath(file),StringComparison.OrdinalIgnoreCase);
        var a=new ChartPoint(new DateTime(2025,1,1,0,0,0,DateTimeKind.Utc),10);
        var b=new ChartPoint(a.Time.AddDays(1),12);var one=new TrendLineObject(a,b);var two=new TrendLineObject(b,new(a.Time.AddDays(2),9));
        Assert.True(_tabA.ObjectManager.AddObject(one));Assert.True(_tabA.ObjectManager.AddObject(two));
        Assert.Equal(LinkResult.Ok,_tabA.ObjectManager.LinkObjects(one.Id,new[]{two.Id}));
        Assert.True(_tabA.LayerService.CreateLayer(PanelKey.Main,"preserved layer").IsSuccess);
        var layer=_tabA.LayerService.GetActiveLayerId(PanelKey.Main)!.Value;
        foreach(var id in new[]{one.Id,two.Id}){if(_tabA.LayerService.IsObjectRegistered(id))_tabA.LayerService.MoveObjectToLayer(id,layer);
            else _tabA.LayerService.AddObjectToLayer(id,PanelKey.Main,layer);}
        _tabA.PersistCurrentDrawings();var beforeRead=_repository.LoadPayload(symbol,TimeframeType.Daily);Assert.NotNull(beforeRead);
        var before=File.ReadAllBytes(file);
        using(var legacy=System.Text.Json.JsonDocument.Parse(before))
        {Assert.True(legacy.RootElement.TryGetProperty("SchemaVersion",out var version));Assert.Equal(1,version.GetInt32());Assert.False(legacy.RootElement.TryGetProperty("adoptedDocument",out _));}
        Assert.Equal(before,File.ReadAllBytes(file));
        using var source=new Core.Services.Drawing.AiDrawingWriteService(root);var idAI=Guid.NewGuid();
        var d=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateViewportNormalized(.1234567890123456789012345678m,.5m),"typed",new());
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await source.ApplyBatchAsync(symbol,TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{
            new AiDrawingWriteOperation(AiDrawingOperationKind.Create,idAI,TypeName:d.TypeName,
                Evidence:new("fixture","mixed",Array.Empty<string>(),null,false,DateTime.UtcNow,DateTime.UtcNow),Declaration:d)})).Status);
        if(denyReplace && !OperatingSystem.IsWindows())return; // File-delete sharing is a Windows contract.
        AiDrawingAdoptionOutcome outcome;
        using(var hold=denyReplace?new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read):null)
            outcome=await new AiDrawingAdoptionService(source).AdoptToUserLayerAsync(symbol,TimeFrame.D1,DrawingContextNames.Standard,idAI,_tabA.ObjectManager);
        if(denyReplace)
        { Assert.False(outcome.IsSuccess);Assert.Contains("could not be confirmed",outcome.ErrorMessage);Assert.Equal(before,File.ReadAllBytes(file));Assert.NotNull(_repository.LoadPayload(symbol,TimeframeType.Daily));return; }
        Assert.True(outcome.IsSuccess,outcome.ErrorMessage);Assert.Equal(idAI,outcome.Lineage!.SourceAiObjectId);Assert.Equal(outcome.AdoptedUserObjectId,outcome.Lineage.AdoptedUserObjectId);
        void Check(DrawingDocumentState state)
        {
            var ctx=Assert.Single(state.Contexts,c=>c.ContextName==DrawingContextNames.Standard);
            Assert.Equal(3,ctx.Objects.Count);Assert.Contains(ctx.Objects,r=>r.ObjectId==one.Id&&r.Points[0].YValue==10);
            Assert.Contains(ctx.Objects,r=>r.ObjectId==two.Id&&r.Points[0].YValue==12);
            Assert.Contains(ctx.Objects,r=>r.ObjectId==outcome.AdoptedUserObjectId&&r.Declaration!.Controls[0].XValue==.1234567890123456789012345678m);
            var saved=Assert.Single(ctx.Layers,l=>l.LayerId==layer);Assert.Equal("preserved layer",saved.Name);
            Assert.Contains(one.Id,saved.ObjectIds);Assert.Contains(two.Id,saved.ObjectIds);
            var link=Assert.Single(ctx.LinkGroups);Assert.Equal(one.Id,link.ParentObjectId);Assert.Equal(two.Id,Assert.Single(link.ChildObjectIds));
        }
        Check(DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(file)));
        _tabB.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabB);
        var fresh=Assert.Single(_tabB.ObjectManager.Objects.OfType<TextObject>());fresh.Text="reloaded edit";_tabB.PersistCurrentDrawings();
        _repository.LoadPayload(symbol,TimeframeType.Daily);var committed=File.ReadAllBytes(file);var state=DrawingDocumentCodec.DeserializeFromJson(System.Text.Encoding.UTF8.GetString(committed));
        Check(state);Assert.Equal("reloaded edit",state.Contexts.SelectMany(c=>c.Objects).Single(x=>x.Declaration!=null).Declaration!.Text);
        var conflict=_repository.SavePayloadIfCurrent(symbol,TimeframeType.Daily,new ChartDrawingPayload{AdoptedDocument=state},0);
        Assert.False(conflict.IsAccepted);await conflict.Completion;Assert.Equal(committed,File.ReadAllBytes(file));
    }

    [AvaloniaTheory] [InlineData(false)] [InlineData(true)]
    public async Task ImmutableLineage_RealCasUserDiskReloadAndReeditAreIdentical(bool useView)
    {
        string symbol="XL"+Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        _tabA.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        Assert.True(_repository.TryResolveDocumentPath(symbol,TimeframeType.Daily,out var file));
        var root=Path.GetFullPath(Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable)??throw new InvalidOperationException("Isolated fixture required"));
        Assert.StartsWith(root+Path.DirectorySeparatorChar,Path.GetFullPath(file),StringComparison.OrdinalIgnoreCase);
        var instant=new DateTime(2026,10,11,12,13,14,DateTimeKind.Utc).AddTicks(1234567);
        using var source=new Core.Services.Drawing.AiDrawingWriteService(root){UtcNowProvider=()=>instant};
        var proposal=Guid.NewGuid();var declaration=DrawingDeclaration.CaptureText(DrawingStoredPoint.CreateViewportNormalized(.25m,.5m),"one",new());
        var op=new AiDrawingWriteOperation(AiDrawingOperationKind.Create,proposal,TypeName:declaration.TypeName,
            Evidence:new("fixture","lineage",Array.Empty<string>(),null,false,instant,instant),Declaration:declaration);
        Assert.Equal(AiDrawingWriteStatus.Succeeded,(await source.ApplyBatchAsync(symbol,TimeFrame.D1,DrawingContextNames.Standard,0,"Mcp",new[]{op})).Status);
        Guid user;var service=new AiDrawingAdoptionService(source);
        if(useView)
        {
            using var list=new DrawingObjectsViewModel(new StockAnalyzer.Avalonia.Services.DispatcherService(),aiSource:source,aiAdoption:service);
            list.SetChartViewModel(_tabA);var view=new DrawingObjectsView{DataContext=list};
            var win=new Window{Content=view,Width=500,Height=720};win.Show();
            try
            {
                view.FindControl<Expander>("AiCandidateSection")!.IsExpanded=true;win.UpdateLayout();
                void Click(string name)
                {
                    var button=view.FindControl<Button>(name)!;Assert.True(button.IsEffectivelyEnabled);
                    ((global::Avalonia.Automation.Provider.IInvokeProvider)global::Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(button)).Invoke();
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
                Click("ReadAiCandidates");await list.ReadCandidatesCommand.ExecutionTask!;
                Assert.Equal(proposal,Assert.Single(list.AiCandidates).ObjectId);
                view.FindControl<ComboBox>("AiCandidatePicker")!.SelectedIndex=0;global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Click("AdoptAiCandidate");await list.AdoptCandidateCommand.ExecutionTask!;
                user=Assert.Single(_tabA.ObjectManager.Objects).Id;
            }
            finally{win.Close();}
        }
        else
        {
            var outcome=await service.AdoptToUserLayerAsync(symbol,TimeFrame.D1,DrawingContextNames.Standard,proposal,_tabA.ObjectManager);
            Assert.True(outcome.IsSuccess,outcome.ErrorMessage);user=outcome.AdoptedUserObjectId!.Value;
            Assert.Equal(new AdoptionLineage(proposal,1,instant,user),outcome.Lineage);
        }
        var expected=new AdoptionLineage(proposal,1,instant,user);
        var (ai,audit)=await source.ReadSnapshotAsync(symbol,TimeFrame.D1,10);
        var decision=Assert.Single(ai!.Contexts.Single().Objects);
        Assert.Equal(instant,decision.DecisionAtUtc);Assert.Equal(user,decision.AdoptedUserObjectId);
        var entry=Assert.Single(audit,x=>x.Operation=="Adopt");Assert.Equal(instant,entry.TimestampUtc);
        Assert.Equal(expected.SourceAiRevision,entry.BeforeRevision);Assert.Equal(expected.SourceAiObjectId,entry.ObjectId);
        AdoptionLineage Persisted()
        {
            using var json=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
            var record=json.RootElement.GetProperty("contexts").EnumerateArray().SelectMany(c=>c.GetProperty("objects").EnumerateArray()).Single();
            Assert.Equal(user,record.GetProperty("objectId").GetGuid());
            Assert.False(record.GetProperty("styleAndParameters").TryGetProperty("adoptionLineage",out _));
            return System.Text.Json.JsonSerializer.Deserialize<AdoptionLineage>(record.GetProperty("adoptionLineage").GetRawText(),
                new System.Text.Json.JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
        }
        Assert.Equal(expected,Persisted());
        _tabB.Symbol=symbol;await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabB);
        var restored=Assert.Single(_tabB.ObjectManager.Objects.OfType<TextObject>());Assert.Equal("one",restored.Text);
        restored.Text="two";restored.Points[0]=new(restored.Points[0].Time,.75m);_tabB.PersistCurrentDrawings();_repository.LoadPayload(symbol,TimeframeType.Daily);
        Assert.Equal(expected,Persisted());
        var updated=DrawingDocumentCodec.DeserializeFromJson(File.ReadAllText(file));
        Assert.Equal("two",updated.Contexts.SelectMany(c=>c.Objects).Single().Declaration!.Text);
        // Old V2 stays readable without a lineage, and the absent member is not emitted.
        var oldObj=new TextObject(default);DrawingDocumentCodec.RestoreDeclaration(oldObj,declaration);
        var mgr=new ChartObjectManager();mgr.AddObject(oldObj);
        var oldJson=DrawingDocumentCodec.SerializeToJson(DrawingDocumentCodec.Capture(mgr,new("MSFT",TimeframeType.Daily),1));
        Assert.DoesNotContain("adoptionLineage",oldJson,StringComparison.OrdinalIgnoreCase);
        using var oldDoc=DrawingDocumentCodec.Materialize(DrawingDocumentCodec.DeserializeFromJson(oldJson));Assert.Single(oldDoc.Objects[ChartDrawingContextType.Standard]);mgr.Clear();
    }

    [AvaloniaFact]
    public async Task PointerEntered_RefreshesStaleTabAndRebuildsTheList()
    {
        _tabA.Symbol = Ticker;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabA);
        _tabB.Symbol = Ticker;
        await StockAnalyzer.Avalonia.Tests.ViewModels.ChartViewModelTestWaits.AwaitLoadsAsync(_tabB);

        var list = new DrawingObjectsViewModel(_tabB, new StockAnalyzer.Avalonia.Services.DispatcherService());
        var view = new DrawingObjectsView { DataContext = list };

        _tabA.ObjectManager.AddObject(new TrendLineObject(
            new ChartPoint(new DateTime(2024, 1, 1), 10m), new ChartPoint(new DateTime(2024, 1, 2), 12m)));
        _tabA.PersistCurrentDrawings();
        Assert.Empty(_tabB.ObjectManager.Objects);

        view.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, view, new global::Avalonia.Input.Pointer(0, PointerType.Mouse, true),
            view, new global::Avalonia.Point(1, 1), 0, new PointerPointProperties(), KeyModifiers.None) { Source = view });

        Assert.Single(_tabB.ObjectManager.Objects);
        Assert.Single(list.Items);
    }
}
